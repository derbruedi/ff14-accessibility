using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace FF14Accessibility.Services;

internal readonly record struct InventoryListWindow(nint Address, ushort Id);

internal interface IInventoryListAccess
{
    InventoryListWindow Window { get; }
    bool ContextVisible { get; }
    List<InventoryBrowseItem> Collect();
    string Describe(InventoryBrowseItem item);
    InventoryContextResult OpenContext(InventoryBrowseItem item);
    void Close();
}

/// <summary>
/// Owns browsing keys while the game's inventory window (I) is focused, the
/// same way <see cref="ArmouryListService"/> does for the Armoury Chest:
/// categories first, 0 opens one, Plus returns. 0 on an item opens the game's
/// own item menu (at a shop that menu offers Sell). Items are never moved.
/// Switched off by <see cref="Configuration.InventoryCategoryList"/>.
/// </summary>
public sealed class InventoryListService
{
    internal static readonly int[] Keys = [0x68, 0x26, 0x62, 0x28, 0x65, 0x0C, 0x66, 0x27,
        0x60, 0x64, 0x25, 0x6E, 0x2E, 0x67, 0x24, 0x69, 0x21, 0x23, 0x6B];

    /// <summary>
    /// Addons that count as "the inventory has keyboard focus". The three bag
    /// windows plus their grid children; the grid names are the ones the
    /// focus reader logged for the bag cursor (dalamud.log 2026-12-05/06).
    /// </summary>
    internal static readonly HashSet<string> FocusAddons = new(StringComparer.Ordinal)
    {
        "Inventory", "InventoryLarge", "InventoryExpansion",
        "InventoryGrid", "InventoryGrid0", "InventoryGrid1", "InventoryGrid2", "InventoryGrid3",
        "InventoryGrid0E", "InventoryGrid1E", "InventoryGrid2E", "InventoryGrid3E",
        "InventoryGridCrystal",
    };

    private readonly IInventoryListAccess _access;
    private readonly Func<bool> _loggedIn;
    private readonly Func<bool> _enabled;
    private readonly Action<string> _speak;
    private readonly Func<DateTime> _clock;
    private readonly IKeyState _keys;
    private readonly IPluginLog _log;
    private readonly MenuInput _input;
    private readonly InventoryListModel _model = new();
    private InventoryListWindow _owner;
    private DateTime _refreshAt;
    private DateTime _contextDeadline;
    private InventoryBrowseItem? _requested;
    private bool _sawContext;
    private bool _announced;
    private bool _wasBrowsing;
    private bool _confirmHeld;
    private bool _waiting;
    private string? _loggedFocus;

    public InventoryListService(IGameGui gui, IClientState client, IKeyState keys,
        InventoryService inventory, TolkService tolk, Configuration config, IPluginLog log)
        : this(new InventoryListAccess(gui, inventory), keys, log, () => client.IsLoggedIn,
            text => tolk.SpeakInterrupt(text), () => DateTime.UtcNow, () => config.InventoryCategoryList) { }

    internal InventoryListService(IInventoryListAccess access, IKeyState keys, IPluginLog log,
        Func<bool> loggedIn, Action<string> speak, Func<DateTime> clock, Func<bool>? enabled = null)
    {
        _access = access; _keys = keys; _log = log; _loggedIn = loggedIn;
        _speak = speak; _clock = clock;
        _enabled = enabled ?? (() => true);
        _input = new MenuInput(keys, log, Keys);
    }

    /// <summary>True while a bag window is visible and the list is switched on.</summary>
    public bool IsOpen => _owner.Address != 0;

    /// <summary>True while the list reads and moves on the keys.</summary>
    public bool IsBrowsing { get; private set; }

    /// <summary>True while the list owns the numpad (browsing or waiting for the item menu).</summary>
    public bool OwnsInput => IsBrowsing || _waiting;

    /// <summary>Call once per frame before key handling.</summary>
    public void Update(bool active, bool typing, bool otherMenu, string? focusedAddon)
    {
        _input.Poll();
        // The Num0 that opened the item menu belongs to us until key-up, so
        // holding it cannot confirm the first command of the game menu.
        if (_confirmHeld)
        {
            if (!_input.Down(0x60)) _confirmHeld = false;
            else _keys[0x60] = false;
        }

        var window = _access.Window;
        if (!_loggedIn() || window.Address == 0 || !_enabled()) { Reset(); return; }
        if (_owner != window) { Reset(); _owner = window; }

        // Audit probe: which addon the game reports as focused while the bag
        // is open. Decides whether the list may take the keys.
        if (focusedAddon != _loggedFocus)
        {
            _loggedFocus = focusedAddon;
            _log.Info($"[InventoryList] Focused addon with bag open: '{focusedAddon ?? "(none)"}'.");
        }

        var now = _clock();
        var context = _access.ContextVisible;
        var failure = false;
        if (_requested != null)
        {
            if (!context && _sawContext) { _requested = null; _sawContext = false; _refreshAt = default; }
            else if (context) _sawContext = true;
            else if (now >= _contextDeadline) { _requested = null; _refreshAt = default; failure = true; }
        }

        var available = active && !typing && !otherMenu
            && focusedAddon != null && FocusAddons.Contains(focusedAddon);
        IsBrowsing = available && _requested == null && !context;
        _waiting = available && _requested != null && !context;

        var changed = false;
        if (now >= _refreshAt || (IsBrowsing && _input.JustAny(Keys)))
        {
            _refreshAt = now.AddMilliseconds(500);
            changed = _model.Replace(_access.Collect());
        }

        if (IsBrowsing && (!_wasBrowsing || !_announced || changed))
        {
            if (!_announced)
            {
                _announced = true;
                _log.Info($"[InventoryList] Opened: {_model.Groups.Count} categories.");
                _speak(Opened());
            }
            else ReadSelected();
        }
        if (failure && active) _speak(AccessibilityStrings.InventoryContextFailed);
        _wasBrowsing = IsBrowsing;
    }

    /// <summary>Handles one frame of list keys. True when the keys were used.</summary>
    public bool HandleKeys(bool modifiers)
    {
        if (!OwnsInput || modifiers) return false;
        _input.ConsumeAll();
        if (_waiting) return true;
        if (_input.JustAny(0x6E, 0x2E))
        {
            _access.Close(); Reset(); _speak(AccessibilityStrings.MenuClosed);
        }
        else if (!_model.InsideGroup) HandleGroupKeys();
        else HandleItemKeys();
        return true;
    }

    private void HandleGroupKeys()
    {
        if (_input.JustAny(0x68, 0x26, 0x64, 0x25, 0x67, 0x24)) { _model.MoveGroup(-1); _speak(GroupText()); }
        else if (_input.JustAny(0x62, 0x28, 0x66, 0x27, 0x69, 0x21)) { _model.MoveGroup(1); _speak(GroupText()); }
        else if (_input.Just(0x23)) { _model.EndGroup(true); _speak(GroupText()); }
        else if (_input.JustAny(0x65, 0x0C)) _speak(GroupText());
        else if (_input.Just(0x60))
        {
            _confirmHeld = true;
            if (_model.CurrentGroup is not { } group) { _speak(AccessibilityStrings.MenuEmpty); return; }
            _model.Enter();
            _log.Info($"[InventoryList] Category {group.Key} '{group.Name}', {group.Items.Count} items.");
            _speak(group.Name + ". " + SelectionText());
        }
    }

    private void HandleItemKeys()
    {
        if (_input.Just(0x6B)) { _model.Leave(); _speak(GroupText()); }
        else if (_input.JustAny(0x68, 0x26, 0x64, 0x25)) { _model.Move(-1); ReadSelected(); }
        else if (_input.JustAny(0x62, 0x28, 0x66, 0x27)) { _model.Move(1); ReadSelected(); }
        else if (_input.JustAny(0x67, 0x24)) SwitchGroup(-1);
        else if (_input.JustAny(0x69, 0x21)) SwitchGroup(1);
        else if (_input.Just(0x23)) { _model.End(true); ReadSelected(); }
        else if (_input.JustAny(0x65, 0x0C)) ReadSelected(description: true);
        else if (_input.Just(0x60)) { _confirmHeld = true; OpenSelectedMenu(); }
    }

    /// <summary>Speaks the current row; with <paramref name="description"/> the full item text.</summary>
    public void ReadSelected(bool description = false)
    {
        if (description && _model.Selected is { } item)
        {
            // Read the live slot again: the row may have changed since the last refresh.
            _model.Replace(_access.Collect());
            if (_model.Selected is { } fresh && InventoryListModel.SameAddress(fresh, item))
            {
                _speak(AccessibilityStrings.MenuEntry(_access.Describe(fresh),
                    _model.ItemCursor + 1, _model.CurrentGroup!.Items.Count));
                return;
            }
        }
        _speak(SelectionText());
    }

    private string SelectionText()
    {
        if (!_model.InsideGroup) return GroupText();
        if (_model.CurrentGroup is not { } group || _model.Selected is not { } item)
            return AccessibilityStrings.MenuEmpty;
        return AccessibilityStrings.MenuEntry(item.Label, _model.ItemCursor + 1, group.Items.Count);
    }

    private string Opened()
        => AccessibilityStrings.MenuOpened(AccessibilityStrings.InventoryListTitle(_model.Groups.Count))
            + " " + AccessibilityStrings.InventoryListShortHelp + " " + SelectionText();

    private string GroupText()
    {
        if (_model.CurrentGroup is not { } group) return AccessibilityStrings.MenuEmpty;
        return AccessibilityStrings.MenuEntry(AccessibilityStrings.InventoryCategoryRow(
            group.Name, group.Items.Count), _model.GroupCursor + 1, _model.Groups.Count);
    }

    private void SwitchGroup(int direction)
    {
        _model.SwitchGroup(direction);
        if (_model.CurrentGroup is not { } group) { _speak(AccessibilityStrings.MenuEmpty); return; }
        _speak(AccessibilityStrings.InventoryCategoryRow(group.Name, group.Items.Count) + ". " + SelectionText());
    }

    private void OpenSelectedMenu()
    {
        if (_model.Selected is not { } expected) { ReadSelected(); return; }
        InventoryContextResult result;
        try
        {
            result = _access.OpenContext(expected);
        }
        catch (Exception ex)
        {
            // External game call (AgentInventoryContext): log and report, never silent.
            _log.Error($"[InventoryList] Item menu failed: {ex.Message}");
            result = InventoryContextResult.Failed;
        }

        if (result is InventoryContextResult.Opened or InventoryContextResult.Pending)
        {
            _requested = expected; _sawContext = false; _contextDeadline = _clock().AddSeconds(2);
            _log.Info($"[InventoryList] Native item menu requested: {expected.Container}/{expected.Slot}, item={expected.ItemId}.");
            return;
        }

        _refreshAt = default;
        _speak(result switch
        {
            InventoryContextResult.Changed => AccessibilityStrings.InventoryContextChanged,
            InventoryContextResult.NoOwner => AccessibilityStrings.InventoryContextNoWindow,
            _ => AccessibilityStrings.InventoryContextFailed,
        });
    }

    private void Reset()
    {
        _owner = default; _model.Clear(); _requested = null; _sawContext = false;
        _announced = false; _wasBrowsing = false; _waiting = false;
        IsBrowsing = false; _refreshAt = default; _loggedFocus = null;
    }
}

internal sealed unsafe class InventoryListAccess(IGameGui gui, InventoryService inventory) : IInventoryListAccess
{
    private static readonly string[] BagAddons = ["Inventory", "InventoryLarge", "InventoryExpansion"];

    public InventoryListWindow Window
    {
        get
        {
            foreach (var name in BagAddons)
            {
                var bag = Visible(name);
                if (bag != null) return new((nint)bag, bag->Id);
            }
            return default;
        }
    }

    public bool ContextVisible => Visible("ContextMenu") != null;

    public List<InventoryBrowseItem> Collect() => inventory.CollectBrowseItems(withDetail: false);

    public string Describe(InventoryBrowseItem item) => inventory.DescribeBrowseDetail(item);

    public InventoryContextResult OpenContext(InventoryBrowseItem item) => inventory.OpenItemMenu(item);

    public void Close()
    {
        // The same main command the I key sends. It toggles, so it is sent
        // only while a bag window is actually visible.
        if (Window.Address == 0) return;
        var ui = UIModule.Instance();
        if (ui != null) ui->ExecuteMainCommand(InventoryContextMenu.InventoryMainCommand);
    }

    private AtkUnitBase* Visible(string name)
    {
        var ptr = gui.GetAddonByName(name);
        var addon = ptr.IsNull ? null : (AtkUnitBase*)(nint)ptr;
        return addon != null && addon->IsVisible ? addon : null;
    }
}
