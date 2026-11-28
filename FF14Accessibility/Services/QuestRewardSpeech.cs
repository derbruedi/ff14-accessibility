namespace FF14Accessibility.Services;

/// <summary>
/// Speech for a quest-reward choice whose name is already on the node.
/// The icon resolver never sees those rows, so the stat line has to be
/// attached from the item name. JournalResult slots stay on the icon path:
/// that window moves the focus by itself.
/// </summary>
internal static class QuestRewardSpeech
{
    /// <summary>
    /// True when this focus is a named reward and the icon path said nothing.
    /// JournalResult is the turn-in window. Its choice icons carry the name only
    /// as a tooltip (dump 2026-10-31 16:16). JournalRewardItem is the older grid.
    /// </summary>
    public static bool NameNeedsStats(string? addonName, bool iconPathSpoke)
        => !iconPathSpoke && addonName is "JournalResult" or "JournalRewardItem";

    /// <summary>
    /// Same order as an inventory slot: name, category, then the values
    /// (level, wearability, item level, damage or defence, attributes).
    /// </summary>
    public static string WithStats(string visibleName, string label, string basics, string gear, string owners, string gearset)
    {
        var spoken = label.Length > 0 ? label : visibleName;
        if (basics.Length > 0) spoken = $"{spoken}, {basics}";
        if (gear.Length > 0) spoken = $"{spoken}, {gear}";
        return spoken + owners + gearset;
    }
}
