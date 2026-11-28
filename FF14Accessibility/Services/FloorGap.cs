using System.Numerics;

namespace FF14Accessibility.Services;

/// <summary>
/// A destination on another storey must not be replaced by the nearest reachable
/// mesh point, and standing on that other storey is not an arrival.
/// </summary>
/// <remarks>
/// Measured in territory 397, Gorgagne Mills: the quest trigger keeps its own Y,
/// and the walkable meshes of the two floors do not connect (0 ramp polygons).
/// <c>NearestPointReachable</c> then answers a point on the floor above, inside
/// the stop range, and Numpad 3 says the target was reached.
/// The 1.5 m limit is the same one as <c>CeilingClearance</c>,
/// <c>LedgeAnnounceRise</c> and <see cref="AccessibilityStrings.TargetHeight"/>.
/// </remarks>
internal static class FloorGap
{
    /// <summary>Height difference that counts as another storey, in metres.</summary>
    public const float StoreyMetres = 1.5f;

    public static bool IsOtherStorey(float realY, float otherY)
        => MathF.Abs(otherY - realY) >= StoreyMetres;

    /// <summary>
    /// Keeps <paramref name="real"/> when the reachable mesh point is on another
    /// storey. A same-storey snap is unchanged. No mesh answer keeps the real point.
    /// </summary>
    public static Vector3 KeepRealHeight(Vector3 real, Vector3? reachable)
    {
        if (reachable is not { } mesh) return real;
        return IsOtherStorey(real.Y, mesh.Y) ? real : mesh;
    }

    /// <summary>
    /// Arrival is only on the destination's own storey, and only inside the stop range.
    /// A point 6 m below is not reached by standing above it, however small the
    /// horizontal gap is.
    /// </summary>
    public static bool IsSameFloorArrival(Vector3 player, Vector3 destination, float stopRange, float slack)
    {
        if (IsOtherStorey(player.Y, destination.Y)) return false;
        return Vector3.Distance(player, destination) <= stopRange + slack;
    }

    /// <summary>
    /// The first floor under a sample reaches the destination storey.
    /// The floor the player is already standing on does not. A sill or tread
    /// that stops short of the destination storey does not either.
    /// </summary>
    public static bool ReachesDestinationFloor(float standY, float destinationY, float floorY)
    {
        if (!IsOtherStorey(standY, destinationY)) return false;
        if (!IsOtherStorey(standY, floorY)) return false;
        return MathF.Abs(floorY - destinationY) <= StoreyMetres;
    }

    /// <summary>
    /// One opening whose first floor is <paramref name="FloorY"/>, probed at <paramref name="Probe"/>.
    /// </summary>
    public readonly record struct FloorHole(Vector3 Probe, float FloorY);

    /// <summary>
    /// Walk point on the current floor, next to the opening that reaches the
    /// destination and closest to that destination. An opening with no current-floor
    /// mesh within <paramref name="linkMetres"/> is ignored: that is a ledge the
    /// player cannot step to. A sill that never reaches the destination storey is ignored.
    /// <paramref name="preferNear"/> keeps the destination height and picks the
    /// opening closest to that point instead. The recorded mill line uses the
    /// inside stand, so the first drop wins over the lip above the fight.
    /// </summary>
    public static Vector3? ChooseDescent(
        float standY, Vector3 destination,
        IReadOnlyList<Vector3> currentFloor, IReadOnlyList<FloorHole> holes, float linkMetres,
        Vector3? preferNear = null)
    {
        var prefer = preferNear ?? destination;
        Vector3? best = null;
        var bestGoal = float.MaxValue;
        foreach (var hole in holes)
        {
            if (!ReachesDestinationFloor(standY, destination.Y, hole.FloorY)) continue;

            Vector3? near = null;
            var nearDistance = float.MaxValue;
            foreach (var floor in currentFloor)
            {
                if (IsOtherStorey(floor.Y, standY)) continue;
                var distance = Vector2.Distance(new Vector2(floor.X, floor.Z), new Vector2(hole.Probe.X, hole.Probe.Z));
                if (distance > linkMetres || distance >= nearDistance) continue;
                nearDistance = distance;
                near = floor;
            }

            if (near is not { } walk) continue;
            var goal = Vector2.Distance(new Vector2(walk.X, walk.Z), new Vector2(prefer.X, prefer.Z));
            if (goal >= bestGoal) continue;
            bestGoal = goal;
            best = walk;
        }

        return best;
    }

    /// <summary>
    /// The mesh point that fell to a lower floor is not a place to stand when
    /// another sample is closer to the destination height. A roof above the
    /// destination is ignored. Among equal heights, the sample nearer the
    /// destination wins.
    /// </summary>
    /// <remarks>
    /// Moglin in territory 400, 2026-10-31: the marker sits at Y −66.8 and
    /// <c>NearestPointReachable</c> answered the slope bottom at Y −71.9,
    /// five metres under the NPC. The plaza behind the player, about Y −69,
    /// is closer to that height. Standing on the bottom made every NPC read
    /// as several metres up, and the game refused the talk.
    /// </remarks>
    public static Vector3 ChooseNearerHeight(Vector3 destination, Vector3 fallen, IReadOnlyList<Vector3> samples)
    {
        var best = fallen;
        var bestGap = MathF.Abs(fallen.Y - destination.Y);
        var bestFlat = Flat(fallen, destination);
        foreach (var hit in samples)
        {
            if (hit.Y < fallen.Y + 0.5f) continue;
            if (hit.Y > destination.Y + StoreyMetres) continue;
            var gap = MathF.Abs(hit.Y - destination.Y);
            var flat = Flat(hit, destination);
            if (gap + 0.5f < bestGap || (gap <= bestGap && flat < bestFlat))
            {
                best = hit;
                bestGap = gap;
                bestFlat = flat;
            }
        }

        return best;
    }

    private static float Flat(Vector3 point, Vector3 destination)
        => Vector2.Distance(new Vector2(point.X, point.Z), new Vector2(destination.X, destination.Z));
}
