using System.Numerics;

namespace FF14Accessibility.Services;

/// <summary>
/// The mill door in territory 397, on the upper floor.
/// Two recorded stand points, about 7 m apart, outside then inside.
/// The navmesh does not connect them. The lower floor is not part of this crossing.
/// </summary>
/// <remarks>
/// Points recorded for the Gorgagne Mills step and checked on 2026-09-21.
/// Outside (454.76, 164.27, -535.00), inside (454.91, 164.31, -542.17).
/// Decreasing Z is north, so the straight piece runs north on one floor.
/// The fight starts at Level 5853266, the quest's EVENTRANGE0, radius 3.80 m.
/// Sheet read 2026-10-23: (455.89001, 158.32800, -546.21002), event 67140.
/// From inside the door the mesh does connect. The ground path recorded on
/// 2026-10-23 12:31 goes north to the stair, down, then south to the fight.
/// Numpad 3 replays that list after the door. Standing upstairs is not arrival.
/// The two enemies stand inside the volume: ice 4383 at Level 5887477 and
/// fire 4384 at Level 5887478. They are not clicked.
/// </remarks>
internal static class GorgagneDoor
{
    public const ushort TerritoryId = 397;

    /// <summary>How close the walk has to get to a door point before the next piece.</summary>
    public const float EntryMetres = 1.5f;

    /// <summary>
    /// Horizontal distance at which a destination still counts as this trigger.
    /// The event range, the map pin and the fight stand sit a few metres apart.
    /// The expedition leader further south does not.
    /// </summary>
    public const float TriggerMatchMetres = 12f;

    /// <summary>How far to the side of the inside point still counts as this building.</summary>
    public const float InsideSideMetres = 15f;

    /// <summary>Still this far south of the inside point means the door is not behind the player.</summary>
    public const float ThroughSlackMetres = 1f;

    /// <summary>
    /// Arrival at the inside point stops up to <see cref="EntryMetres"/> short.
    /// This slack covers that stop, so the next walk does not take the door again.
    /// </summary>
    public const float PastSlackMetres = 2f;

    public static readonly Vector3 Outside = new(454.75964f, 164.27075f, -535.00354f);

    public static readonly Vector3 Inside = new(454.9128f, 164.30827f, -542.1735f);

    /// <summary>
    /// Centre of the walk-in volume where the fight starts. Level 5853266.
    /// About 4 m north and 6 m down from <see cref="Inside"/>.
    /// The walk does not aim here in a straight line. It ends on <see cref="Stair"/>.
    /// Arrival still has to be on the lower storey, inside <see cref="FightRadius"/>.
    /// </summary>
    public static readonly Vector3 Lower = new(455.89001f, 158.32800f, -546.21002f);

    /// <summary>Level 5853266 radius. Entering this volume starts the fight.</summary>
    public const float FightRadius = 3.8f;

    /// <summary>
    /// Ground points from inside the door to the fight stand.
    /// Recorded 2026-10-23 12:31, territory 397, pathfind, not flying.
    /// North along the upper floor, down the stair, then south.
    /// The duplicate final point from that log is omitted.
    /// The last point is the combat stand inside <see cref="Lower"/>.
    /// </summary>
    public static readonly Vector3[] Stair =
    {
        new(454.9f, 164.31f, -542.04f),
        new(456f, 164.5f, -561.5f),
        new(455.75f, 164.5f, -563.25f),
        new(454.75f, 164.5f, -567f),
        new(453.25f, 164.5f, -567.25f),
        new(452f, 163.75f, -567.25f),
        new(448f, 161.75f, -566.75f),
        new(447.75f, 161.5f, -565.5f),
        new(448f, 161f, -565.25f),
        new(454.25f, 157.5f, -563.25f),
        new(454.75f, 157.5f, -562.25f),
        new(455.6516f, 157.40831f, -546.16815f),
    };

    /// <summary>How far apart the descent samples sit along the recorded line.</summary>
    public const float DescentStepMetres = 0.75f;

    /// <summary>
    /// How far to the side of the recorded line a sample still belongs to it.
    /// Also how far the samples run past each end, so the stair mouth is included.
    /// </summary>
    public const float DescentSideMetres = 1.5f;

    /// <summary>The quest trigger this door serves. Territory 397, real trigger height.</summary>
    public static readonly Vector3 Trigger = new(455.89001f, 158.32800f, -546.21002f);

    public static bool Serves(ushort territory, Vector3 destination)
    {
        if (territory != TerritoryId) return false;
        var dx = destination.X - Trigger.X;
        var dz = destination.Z - Trigger.Z;
        return dx * dx + dz * dz <= TriggerMatchMetres * TriggerMatchMetres;
    }

    /// <summary>
    /// The player is already on the upper floor, north of the inside point,
    /// and still beside this building. The door is behind them.
    /// </summary>
    public static bool IsPastDoor(Vector3 player)
    {
        if (FloorGap.IsOtherStorey(player.Y, Inside.Y)) return false;
        if (player.Z > Inside.Z + PastSlackMetres) return false;
        return MathF.Abs(player.X - Inside.X) <= InsideSideMetres;
    }

    /// <summary>
    /// On the short recorded line between the two stand points.
    /// From here the next step is straight to the inside point.
    /// A player off to the side still walks to the outside point on the mesh.
    /// </summary>
    public static bool OnRecordedSpan(Vector3 player)
    {
        if (FloorGap.IsOtherStorey(player.Y, Outside.Y)) return false;
        var west = MathF.Min(Outside.X, Inside.X) - 2f;
        var east = MathF.Max(Outside.X, Inside.X) + 2f;
        if (player.X < west || player.X > east) return false;
        var south = Outside.Z + EntryMetres;
        var north = Inside.Z + ThroughSlackMetres;
        return player.Z <= south && player.Z > north;
    }

    /// <summary>
    /// This walk should use the door before the real target.
    /// Already on the target's own storey, or already past the door, stays a normal walk.
    /// </summary>
    public static bool NeedsCrossing(ushort territory, Vector3 player, Vector3 destination)
    {
        if (!Serves(territory, destination)) return false;
        if (!FloorGap.IsOtherStorey(player.Y, destination.Y)) return false;
        return !IsPastDoor(player);
    }

    /// <summary>
    /// Points for the straight piece. On the recorded span, only the inside point.
    /// Otherwise the outside point first, then the inside point.
    /// </summary>
    public static Vector3[] StraightPoints(Vector3 player)
        => OnRecordedSpan(player) ? new[] { Inside } : new[] { Outside, Inside };

    /// <summary>
    /// Index of the first <see cref="Stair"/> point the player has not already
    /// reached on that point's own floor. A lower point is not "reached" while
    /// the player is still upstairs, even when the ground position matches.
    /// </summary>
    public static int StairStart(Vector3 player)
    {
        var start = 0;
        for (var i = 0; i < Stair.Length; i++)
        {
            if (FloorGap.IsOtherStorey(player.Y, Stair[i].Y))
                continue;
            var dx = player.X - Stair[i].X;
            var dz = player.Z - Stair[i].Z;
            if (dx * dx + dz * dz <= EntryMetres * EntryMetres)
                start = i + 1;
        }

        return start >= Stair.Length ? Stair.Length - 1 : start;
    }

    /// <summary>The stair from <see cref="StairStart"/> through the fight stand.</summary>
    public static List<Vector3> StairFrom(Vector3 player)
    {
        var start = StairStart(player);
        var points = new List<Vector3>(Stair.Length - start);
        for (var i = start; i < Stair.Length; i++)
            points.Add(Stair[i]);
        return points;
    }

    /// <summary>
    /// The door is already behind the player. The next recorded coordinate is
    /// the stair to the fight stand. Still outside, the door comes first.
    /// </summary>
    public static bool WalkLowerPoint(ushort territory, Vector3 player, Vector3 destination)
    {
        if (!IsRecordedDescent(territory, destination, player.Y)) return false;
        return !NeedsCrossing(territory, player, destination);
    }

    /// <summary>
    /// This destination is the recorded cellar step, and the player is still on
    /// the upper floor where the inside stand was written down.
    /// </summary>
    public static bool IsRecordedDescent(ushort territory, Vector3 destination, float standY)
    {
        if (!Serves(territory, destination)) return false;
        if (FloorGap.IsOtherStorey(standY, Inside.Y)) return false;
        return FloorGap.IsOtherStorey(standY, destination.Y);
    }

    /// <summary>
    /// Sample positions on the player's floor, along the line from the inside
    /// stand to the fight stand. Three across: the line, and one step to each side.
    /// </summary>
    public static List<Vector3> DescentProbes(float standY)
    {
        var probes = new List<Vector3>();
        var start = new Vector2(Inside.X, Inside.Z);
        var end = new Vector2(Lower.X, Lower.Z);
        var delta = end - start;
        var length = delta.Length();
        if (length < 0.01f)
        {
            AddCross(probes, start, new Vector2(1f, 0f), standY);
            return probes;
        }

        var forward = delta / length;
        var side = new Vector2(-forward.Y, forward.X);
        var from = -DescentSideMetres;
        var to = length + DescentSideMetres;
        var count = (int)MathF.Ceiling((to - from) / DescentStepMetres);
        for (var i = 0; i <= count; i++)
        {
            var along = MathF.Min(from + i * DescentStepMetres, to);
            AddCross(probes, start + forward * along, side, standY);
        }

        return probes;
    }

    private static void AddCross(List<Vector3> probes, Vector2 center, Vector2 side, float standY)
    {
        probes.Add(At(center, standY));
        probes.Add(At(center + side * DescentSideMetres, standY));
        probes.Add(At(center - side * DescentSideMetres, standY));
    }

    private static Vector3 At(Vector2 xz, float y) => new(xz.X, y, xz.Y);
}
