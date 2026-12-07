using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Plugin.Services;

namespace FF14Accessibility.Services;

/// <summary>
/// Known gaps in vnavmesh's walkable mesh, and the short crossing that mends each
/// one. Same idea as a recorded trail (<see cref="TrailService"/>) - drive a fixed
/// list of points with vnavmesh's pathfinding out of the loop - but the points do
/// not come from the player walking them.
///
/// <para>
/// WHY THEY CANNOT COME FROM WALKING. A recorded trail asks the player to walk the
/// gap once. That works for a sighted player and not for ours: *"ich kann das nicht
/// selber ablaufen weil ich den weg nicht weiss deswegen nutze ich ja vnavmesh weil
/// ich nichts sehe"*. So the gaps get measured offline instead, with
/// <c>tools/navmesh-gaps</c>, straight out of the mesh vnavmesh already built.
/// </para>
///
/// <para>
/// WHY THE GAPS EXIST, read off vnavmesh's build code:
/// <c>NavmeshBuilder.cs:74</c> derives <c>walkableRadius = ceil(AgentRadius /
/// CellSize)</c> = 2 cells and <c>RcAreas.ErodeWalkableArea</c> shaves that off
/// every edge, so anything narrower than a metre stops being walkable. The two
/// built-in repairs both require at least 1,5 m of drop and are off by default.
/// vnavmesh calls the remedy <c>AreaId.Shortcut</c> - "walking through a gap that
/// recast thinks is too narrow" - and fixes such places by hand, one
/// <c>LinkPoints</c> per crossing. This table is the same fix on our side of the
/// fence, because a patched vnavmesh may not be redistributed (it ships without a
/// licence).
/// </para>
///
/// <para>
/// NOTHING IN HERE IS GUESSED. Every entry names how it was measured. A crossing is
/// only added once the geometry at that spot has been checked with
/// <c>tools/zone-probe</c> - two surfaces half a metre apart are sometimes a
/// gangplank and sometimes a railing, and generating links from geometry alone is
/// exactly what locked the player onto a plateau in V5.78.
/// </para>
/// </summary>
public sealed class MeshBridgeService
{
    /// <summary>How close the character has to be to the near end before the
    /// crossing is driven. The caller walks there normally first (the near end is
    /// on the reachable side by definition), so this only absorbs the stop range.</summary>
    private const float EntryRange = 4f;

    private readonly IClientState _clientState;
    private readonly IPluginLog _log;

    public MeshBridgeService(IClientState clientState, IPluginLog log)
    {
        _clientState = clientState;
        _log = log;
    }

    /// <summary>
    /// One measured gap. <see cref="BothWays"/> is false for a step DOWN that is
    /// too high to climb back: such a crossing is only ever offered From -> To.
    /// Which crossings a walk needs is no longer decided here by distance; the
    /// walk asks vnavmesh which surfaces really connect (<see cref="BridgePlanner"/>).
    /// </summary>
    private readonly record struct Bridge(
        ushort Territory,
        string Name,
        Vector3 From,
        Vector3 To,
        bool BothWays,
        string Evidence);

    /// <summary>
    /// Measured crossings. Coordinates are world coordinates, exactly as
    /// navmeshgaps prints them.
    /// </summary>
    private static readonly Bridge[] Bridges =
    {
        // New Gridania -> Tiefer Wald. The whole border area hangs off a 36-polygon
        // island; from the player's 1466-polygon surface every one of the nine
        // border candidates answers "mesh here, but no route" (measured
        // 2026-08-22 with navmeshgaps --from/--at against the player's own cache).
        // From the island, all of them AND the trigger box centre are reachable.
        // Between the two surfaces: 1,46 m, no height difference at all.
        // zone-probe at the spot shows level ground - the barrels that stop the
        // walk sit further south, at Z 152,4-154,0.
        new(132, "Tor zum Tiefen Wald",
            new Vector3(153.75f, -12.75f, 160.25f),
            new Vector3(155.00f, -12.75f, 161.00f),
            true,   // level ground both sides (drop 0,00 m)
            "navmeshgaps 2026-08-22: surface 1 (1466) <-> surface 47 (36), gap 1,46 m, drop 0,00 m"),

        // Mor Dhona -> the rock ramp above the scrap camp. Quest objects from three
        // different quests sit up there (QST_GaiUsc601/604/605), the highest at
        // Y 14,9; the mesh knows the whole ramp as a 26-polygon surface running from
        // Y 4,2 to Y 14,0, and it hangs off the player's 15578-polygon ground at
        // exactly one place. The step there is 0,75 m - a mere 25 cm over vnavmesh's
        // own AgentMaxClimb of 0,50 m (NavmeshSettings.cs:25), which is why recast
        // cut it. zone-probe at the spot shows bare rock with collision
        // (l1f1_t1_roc1d.pcb, 1,6 m away) and no railing; the nearest fence stands
        // 7,6 m off.
        //
        // Reach covers the ramp AND the small plateau that hangs off its far end:
        // the quest object "Untersuchungsort fuer Stoerkommando" at
        // (-174,9|10,8|-603,8) is 32,0 m from the far end. Crossing here does not
        // reach that plateau by itself - it is another 3,00 m drop down from the
        // ramp - but it gets the walk to the ramp instead of leaving it 12 m below
        // on the ground, which is where it ended before.
        new(156, "Aufstieg zum Felsplateau",
            new Vector3(-159.75f, 3.50f, -632.25f),
            new Vector3(-159.75f, 4.25f, -631.25f),
            true,   // a 0,75 m step that is walked UP in game; down is no harder
            "navmeshgaps 2026-08-24: surface 0 (15578) <-> surface 30 (26), gap 1,00 m, drop 0,75 m"),

        // Dravanisches Vorland -> the ledge Aimebert stands on (NPC 1011932, quest
        // "Der Retter der Chocobos"). Measured 2026-11-28 with navmeshgaps --from
        // the player's own stuck spot (679,1|-40,2|-268,5) against the cache
        // written that night: Aimebert's spot is mesh, but on a detached
        // 230-polygon surface (97 x 91 m, Y -25,5 to -20,8). Its closest approach
        // to the player's 52957-polygon ground is a 3,75 m step DOWN at
        // (681,0|-20,0|-324,5) -> (681,0|-23,8|-324,2), 0,25 m across. vnavmesh
        // generates no drop-down links (GenerateEdgeClimbLinks off, see
        // docs/game-api.md), which is the whole gap. zone-probe at the edge: only
        // the rock it is made of (d2f1_t0_rok04.pcb, collision), no fence or
        // railing within 8 m.
        //
        // Where to look came from a hint, the numbers did not: Questionable's
        // route for this quest walks this way with its navmesh switched off. Its
        // data is "All Rights Reserved" and is NOT copied here - both end points
        // below were picked on our own measurement and checked: From 2,5 m back
        // from the edge on the main ground (ACCEPTED from the stuck spot), To
        // 2,9 m onto the ledge (snaps to the detached surface, 0,06 m off), so the
        // straight line steps over the edge instead of stopping on it.
        //
        // ONE WAY by nature: a 3,75 m step is a drop, not a climb, so the way back
        // is never sent up the rock. Walked in game 2026-11-28 (log 11:04:48:
        // the character dropped onto the ledge).
        new(398, "Abstieg zu Aimeberts Felsvorsprung",
            new Vector3(681.0f, -19.7f, -327.0f),
            new Vector3(681.0f, -23.7f, -321.5f),
            false,
            "navmeshgaps 2026-11-28: surface 52957 polys <-> surface 230 polys, gap 0,25 m, drop 3,75 m"),

        // ...and the way back OFF that ledge, which the mesh does not have either
        // (navmeshgaps --from Aimebert: the main ground REJECTED). Two measured
        // steps, both found by navmeshgaps d2f1 --drop 25 --gap 2 on 2026-11-28:
        //  1. ledge (surface 13, 230 polys) -> a lower strip (surface 45, 134 polys,
        //     Y -42,2 to -28,0): 3,75 m step down at (670,00|-24,25|-328,50) ->
        //     (670,75|-28,00|-328,75), 0,79 m across. zone-probe 6 m around: one
        //     CollisionBox (pushPlayerOut) centred at (667,4|-29,3|-327,6), half
        //     size 1,3 x 2,8 x 1,0 - its top sits at about Y -26,5, 2 m BELOW the
        //     start point and on the far side of the line, so the line does not
        //     touch it. End points checked with navmeshgaps --at: From on the
        //     ledge (ACCEPTED from Aimebert), To snaps to the 134-poly strip.
        //  2. lower strip <-> main ground: 1,25 m gap, only 0,25 m of height, at
        //     (706,75|-39,50|-246,25) <-> (706,75|-39,75|-245,00). Erosion, not a
        //     cliff - walkable both ways. zone-probe 6 m around: nothing. End
        //     points: From on the strip (134 polys), To on the main ground.
        // NOT YET WALKED IN GAME. The southeast edge (Questionable leaves this way)
        // is 14,5 m above the ground below over ~5 m - left alone: whether that
        // fall is safe is in no data we can read.
        new(398, "Abstieg von Aimeberts Felsvorsprung",
            new Vector3(667.5f, -24.4f, -328.4f),
            new Vector3(672.8f, -28.1f, -329.0f),
            false,
            "navmeshgaps 2026-11-28: surface 230 polys -> surface 134 polys, gap 0,79 m, drop 3,75 m"),
        new(398, "Spalt unterhalb von Aimeberts Felsvorsprung",
            new Vector3(706.75f, -39.3f, -248.0f),
            new Vector3(706.75f, -39.6f, -243.4f),
            true,
            "navmeshgaps 2026-11-28: surface 134 polys <-> surface 52957 polys, gap 1,25 m, drop 0,25 m"),

        // Wallende Nebel, Moghome. The auto-walk to quest NPCs Müßig-Mogry
        // (NPC 1013424) and Hampel-Mogry (NPC 1013421) ended "no connection"
        // (log 2026-11-28 14:54-14:56). navmeshgaps d2f3 --targets --from the
        // stuck spot (-479,5|48,5|424,2), cache v0 of that day: the player's
        // ground is a 32462-polygon surface; both NPCs stand on detached ones.
        //  1. Müßig-Mogry and Fleiß-Mogry (NPC 1013429): 579-polygon surface
        //     (127 x 131 m, Y 48,5 to 61,5). Closest approach (-478,0|49,8|426,2)
        //     -> (-479,8|50,2|426,0), 1,77 m across, +0,50 m - within vnavmesh's
        //     AgentMaxClimb, so walkable both ways if the ground is there.
        //  2. Hampel-Mogry: 354-polygon surface (86 x 83 m, Y 51,5 to 69,8).
        //     Closest approach (-383,8|59,0|352,8) -> (-384,5|59,0|352,8),
        //     0,75 m across, level - erosion of a narrow walkway, by its shape.
        // zone-probe 400, 6 m around each: only rock (d2f3_t1_rock3.pcb), no
        // fence, no CollisionBox. zone-probe cannot show model geometry, so that
        // a walkway really spans the gap is NOT proven - only that nothing blocks.
        // End points checked with navmeshgaps --at: each From ACCEPTED from the
        // stuck spot, each To snaps to its detached surface (0,05 / 0,76 m off).
        // NOT YET WALKED IN GAME.
        new(400, "Steg zu Müßig-Mogry",
            new Vector3(-476.5f, 49.8f, 426.4f),
            new Vector3(-481.5f, 50.2f, 425.8f),
            true,
            "navmeshgaps 2026-11-28: surface 32462 polys <-> surface 579 polys, gap 1,77 m, drop 0,50 m"),
        new(400, "Steg zu Hampel-Mogry",
            new Vector3(-382.0f, 60.3f, 352.8f),
            new Vector3(-386.5f, 59.8f, 352.8f),
            true,
            "navmeshgaps 2026-11-28: surface 32462 polys <-> surface 354 polys, gap 0,75 m, drop 0,00 m"),
    };

    /// <summary>
    /// Every crossing in the current territory as a directed leg - both
    /// directions for a <see cref="Bridge.BothWays"/> gap, the downward one only
    /// for a drop. Empty outside the territories that have measured gaps.
    /// </summary>
    public IReadOnlyList<BridgeLeg> Legs()
    {
        var territory = (ushort)_clientState.TerritoryType;
        var legs = new List<BridgeLeg>();
        foreach (var bridge in Bridges)
        {
            if (bridge.Territory != territory) continue;
            legs.Add(new BridgeLeg(bridge.Name, bridge.From, bridge.To, bridge.Evidence));
            if (bridge.BothWays)
                legs.Add(new BridgeLeg(bridge.Name, bridge.To, bridge.From, bridge.Evidence));
        }
        return legs;
    }

    /// <summary>Is the character close enough to the near end to drive the crossing?</summary>
    public static bool AtEntry(Vector3 position, Vector3 entry)
        => Vector3.Distance(position, entry) <= EntryRange;
}

/// <summary>One crossing in one direction: drive the straight line From -> To,
/// with vnavmesh's pathfinding out of the loop.</summary>
public sealed record BridgeLeg(string Name, Vector3 From, Vector3 To, string Evidence);
