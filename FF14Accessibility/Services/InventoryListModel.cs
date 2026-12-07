namespace FF14Accessibility.Services;

/// <summary>
/// Cursor state of the window-driven inventory list: categories first, the
/// items of one category inside. Groups come from <see cref="InventoryBrowse.Group"/>,
/// so the category order and names are the same as in the Ctrl+F3 menu.
/// A row identifies a physical slot, never a displayed index.
/// </summary>
internal sealed class InventoryListModel
{
    internal IReadOnlyList<InventoryBrowseGroup> Groups { get; private set; } = [];
    internal int GroupCursor { get; private set; }
    internal int ItemCursor { get; private set; }
    internal bool InsideGroup { get; private set; }

    internal InventoryBrowseGroup? CurrentGroup => Groups.Count == 0 ? null : Groups[GroupCursor];

    internal InventoryBrowseItem? Selected
        => InsideGroup && CurrentGroup is { Items.Count: > 0 } group ? group.Items[ItemCursor] : null;

    /// <summary>
    /// Replaces the snapshot and keeps the cursor on the same category and the
    /// same physical slot. True when what the cursor would say has changed.
    /// </summary>
    internal bool Replace(IEnumerable<InventoryBrowseItem> items)
    {
        var before = SpeechKey();
        var previousKey = CurrentGroup?.Key;
        var previous = Selected;
        var wasInside = InsideGroup;

        Groups = InventoryBrowse.Group(items);
        var kept = -1;
        if (previousKey != null)
        {
            for (var index = 0; index < Groups.Count; index++)
                if (Groups[index].Key == previousKey) { kept = index; break; }
        }

        GroupCursor = Groups.Count == 0 ? 0
            : kept >= 0 ? kept
            : Math.Clamp(GroupCursor, 0, Groups.Count - 1);

        if (wasInside && kept >= 0)
        {
            var rows = Groups[kept].Items;
            var same = -1;
            if (previous != null)
            {
                for (var index = 0; index < rows.Count; index++)
                    if (SameAddress(rows[index], previous)) { same = index; break; }
            }
            ItemCursor = same >= 0 ? same : Math.Clamp(ItemCursor, 0, Math.Max(0, rows.Count - 1));
        }
        else
        {
            // The opened category is gone (last item sold or moved). Back to
            // the category list rather than silently into a neighbour.
            InsideGroup = false;
            ItemCursor = 0;
        }

        return before != SpeechKey();
    }

    internal void Enter()
    {
        if (Groups.Count == 0) return;
        InsideGroup = true;
        ItemCursor = 0;
    }

    internal void Leave() => InsideGroup = false;

    internal void MoveGroup(int direction)
    {
        if (Groups.Count == 0 || direction == 0) return;
        GroupCursor = (GroupCursor + direction + Groups.Count) % Groups.Count;
        ItemCursor = 0;
    }

    internal void EndGroup(bool last)
    {
        if (Groups.Count == 0) return;
        GroupCursor = last ? Groups.Count - 1 : 0;
        ItemCursor = 0;
    }

    internal void Move(int direction)
    {
        if (CurrentGroup is not { Items.Count: > 0 } group || direction == 0) return;
        ItemCursor = (ItemCursor + direction + group.Items.Count) % group.Items.Count;
    }

    internal void End(bool last)
    {
        if (CurrentGroup is not { Items.Count: > 0 } group) return;
        ItemCursor = last ? group.Items.Count - 1 : 0;
    }

    /// <summary>Inside a category: jumps to the first item of the neighbouring category.</summary>
    internal void SwitchGroup(int direction)
    {
        if (Groups.Count == 0 || direction == 0) return;
        MoveGroup(direction);
        InsideGroup = true;
    }

    internal void Clear()
    {
        Groups = []; GroupCursor = 0; ItemCursor = 0; InsideGroup = false;
    }

    internal static bool SameAddress(InventoryBrowseItem a, InventoryBrowseItem b)
        => a.Container == b.Container && a.Slot == b.Slot && a.ItemId == b.ItemId && a.IsHq == b.IsHq;

    private string SpeechKey()
    {
        if (CurrentGroup is not { } group) return "empty";
        if (!InsideGroup) return $"g|{GroupCursor}|{Groups.Count}|{group.Key}|{group.Name}|{group.Items.Count}";
        var item = Selected;
        return $"i|{group.Key}|{ItemCursor}|{group.Items.Count}|{item?.Container}|{item?.Slot}|{item?.ItemId}|{item?.Label}";
    }
}
