using Dalamud.Game.ClientState.Objects.Enums;

namespace FF14Accessibility.Services;

/// <summary>
/// The short object-browser list used inside a closed instance.
///
/// Measured on the installed German sheets, 2026-10-20. Quest 65975
/// "Mut und Wahnsinn" is fought in territories 239 (Tiefer Wald, quest battle 9)
/// and 240 (Nordwald, quest battle 10). Both rows have
/// <c>TerritoryType.QuestBattle</c> set and <c>ContentFinderCondition.ContentType</c> 0.
/// All 192 quest-battle territories are the same shape, so the zone name matches
/// the open world while the territory id does not. The world category list then
/// offers hunts, FATEs, fishing and aether currents, and the goal sits near the end.
///
/// A second sheet column covers the other closed duties:
/// <c>ContentFinderCondition.ContentType</c> 2 dungeon, 3 guildhest, 4 trial,
/// 5 raid, 7 quest battle, 9 treasure hunt, 27 masked carnivale, 28 ultimate,
/// 30 variant or criterion, 37 chaotic alliance raid.
/// Deep dungeon (21) keeps its own list. Eureka (26), Diadem (16 and 23),
/// Bozja field (29), the Gold Saucer (19), PvP (6) and the Occult Crescent (38)
/// stay on the world list, because those places still use the world categories.
/// </summary>
internal static class InstanceCategorySet
{
    /// <summary>
    /// True when this territory should offer only the short list.
    /// A quest-battle row wins even when its content type is 0.
    /// </summary>
    internal static bool Applies(uint questBattleId, uint contentTypeId)
    {
        if (questBattleId != 0) return true;
        return contentTypeId is 2 or 3 or 4 or 5 or 7 or 9 or 27 or 28 or 30 or 37;
    }

    /// <summary>
    /// Shipped order. Quest goals are first: that is the way to the objective.
    /// "Alles" stays last so an object the rules did not name is still one key away.
    /// The dungeon route is offered only where a path file exists; that filter
    /// lives in <c>NavigationService</c>, not here.
    /// </summary>
    internal static readonly (NavCategory Cat, ObjectKind[]? Kinds)[] Entries =
    {
        (NavCategory.QuestGoals,    null),
        (NavCategory.Enemies,       new[] { ObjectKind.BattleNpc }),
        (NavCategory.QuestEnemies,  new[] { ObjectKind.BattleNpc }),
        (NavCategory.Npcs,          new[] { ObjectKind.EventNpc }),
        (NavCategory.QuestNpcs,     new[] { ObjectKind.EventNpc }),
        (NavCategory.Objects,       new[] { ObjectKind.EventObj, ObjectKind.Treasure, ObjectKind.HousingEventObject }),
        (NavCategory.QuestObjects,  new[] { ObjectKind.EventObj, ObjectKind.Treasure }),
        (NavCategory.Allies,        new[] { ObjectKind.BattleNpc, ObjectKind.Pc }),
        (NavCategory.Players,       new[] { ObjectKind.Pc }),
        (NavCategory.DungeonRoute,  null),
        (NavCategory.All,           NavigationService.AllBrowseKinds),
    };
}
