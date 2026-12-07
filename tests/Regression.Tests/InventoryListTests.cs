using System.Reflection;
using Dalamud.Plugin.Services;
using FF14Accessibility;
using FF14Accessibility.Services;

namespace Regression.Tests;

[Collection("Language")]
public sealed class InventoryListTests : IDisposable
{
    private readonly LanguageMode _previous = Loc.Mode;
    public InventoryListTests() => Loc.Mode = LanguageMode.English;
    public void Dispose() => Loc.Mode = _previous;

    private static InventoryBrowseItem Item(uint category, string group, string name, uint container, int slot, uint id)
        => new(InventoryBrowse.CategoryGroupKey(category), InventoryBrowse.CategorySortBase + category,
            group, name, 1, false, false, id, false, "", container, slot, id);

    [Fact]
    public void OpeningSpeaksTheCategoriesNotAnItem()
    {
        var f = new Fixture(); f.Tick();
        var text = Assert.Single(f.Speech);
        Assert.Contains("categories: 2", text);
        Assert.Contains("Medicine, 2 items", text);
        Assert.DoesNotContain("Potion", text);
    }

    [Fact]
    public void ZeroEntersAndPlusReturnsToTheCategory()
    {
        var f = new Fixture(); f.Tick();
        f.Enter();
        Assert.StartsWith("Medicine. Ether", f.Speech.Last());
        f.Press(0x66); Assert.Contains("Potion", f.Speech.Last());
        f.Release(); f.Press(0x6B);
        Assert.Contains("Medicine, 2 items", f.Speech.Last());
    }

    [Fact]
    public void SevenAndNineSwitchTheCategoryInsideTheList()
    {
        var f = new Fixture(); f.Tick(); f.Enter();
        f.Press(0x69);
        Assert.Contains("Stone, 1 items", f.Speech.Last());
        Assert.Contains("Copper Ore", f.Speech.Last());
    }

    [Fact]
    public void ZeroOnAnItemAsksTheGameMenuForThatPhysicalSlot()
    {
        var f = new Fixture(); f.Tick(); f.Enter();
        f.Press(0x66); f.Release();
        f.Press(0x60);
        Assert.Equal(7, f.Access.Requested!.Slot);
        Assert.Equal(48u, f.Access.Requested.Container);
        // While the game menu is waiting the list keeps the keys but does nothing.
        Assert.True(f.Service.OwnsInput);
        f.Access.ContextVisible = true; f.Tick();
        Assert.False(f.Service.OwnsInput);
    }

    [Fact]
    public void SoldItemLeavesTheEmptyCategoryAndKeepsTheOther()
    {
        var f = new Fixture(); f.Tick(); f.Press(0x62); f.Release(); f.Enter();
        Assert.Contains("Copper Ore", f.Speech.Last());
        f.Access.Items.RemoveAll(i => i.Name == "Copper Ore");
        f.Now = f.Now.AddSeconds(1); f.Tick();
        Assert.Contains("Medicine, 2 items", f.Speech.Last());
    }

    [Theory]
    [InlineData(false, false, false, "InventoryGrid")]
    [InlineData(true, true, false, "InventoryGrid")]
    [InlineData(true, false, true, "InventoryGrid")]
    [InlineData(true, false, false, "Shop")]
    [InlineData(true, false, false, "ArmouryBoard")]
    [InlineData(true, false, false, null)]
    public void OtherWindowsTypingAndFocusLossKeepTheirKeyboard(bool active, bool typing, bool menu, string? focus)
    {
        var f = new Fixture(); f.Tick(); f.Keys.Down[0x62] = true;
        f.Tick(active, typing, menu, focus);
        Assert.False(f.Service.HandleKeys(false));
        Assert.True(f.Keys.Down[0x62]);
    }

    [Fact]
    public void SwitchedOffLeavesTheBagToTheGame()
    {
        var f = new Fixture { Enabled = false }; f.Tick();
        Assert.Empty(f.Speech);
        Assert.False(f.Service.OwnsInput);
    }

    [Fact]
    public void DeleteClosesTheInventoryWindow()
    {
        var f = new Fixture(); f.Tick();
        f.Press(0x2E);
        Assert.Equal(1, f.Access.CloseCount);
    }

    private sealed class Fixture
    {
        internal readonly Access Access = new();
        internal readonly ShopQuantityTests.KeyStateProxy Keys;
        internal readonly List<string> Speech = [];
        internal readonly InventoryListService Service;
        internal DateTime Now = new(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);
        internal bool Enabled = true;

        internal Fixture()
        {
            var keys = DispatchProxy.Create<IKeyState, ShopQuantityTests.KeyStateProxy>();
            Keys = (ShopQuantityTests.KeyStateProxy)(object)keys;
            var log = NavigationStopTests.Proxy.Of<IPluginLog>(_ => null);
            Service = new(Access, keys, log, () => true, Speech.Add, () => Now, () => Enabled);
        }

        internal void Tick(bool active = true, bool typing = false, bool menu = false, string? focus = "InventoryGrid")
            => Service.Update(active, typing, menu, focus);
        internal void Press(int key) { Keys.Down[key] = true; Tick(); Service.HandleKeys(false); }
        internal void Release() { Array.Clear(Keys.Down); Tick(); }
        internal void Enter() { Press(0x60); Release(); }
    }

    private sealed class Access : IInventoryListAccess
    {
        public InventoryListWindow Window { get; set; } = new(100, 16);
        public bool ContextVisible { get; set; }
        internal int CloseCount;
        internal InventoryBrowseItem? Requested;
        internal List<InventoryBrowseItem> Items =
        [
            Item(44, "Medicine", "Potion", 48, 7, 4551),
            Item(44, "Medicine", "Ether", 0, 2, 4555),
            Item(48, "Stone", "Copper Ore", 1, 3, 5106),
        ];
        public List<InventoryBrowseItem> Collect() => [.. Items];
        public string Describe(InventoryBrowseItem item) => item.Name + " description";
        public InventoryContextResult OpenContext(InventoryBrowseItem item)
        { Requested = item; return InventoryContextResult.Opened; }
        public void Close() { CloseCount++; Window = default; }
    }
}
