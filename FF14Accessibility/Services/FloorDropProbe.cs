using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;

namespace FF14Accessibility.Services;

/// <summary>
/// Reads the first floor under a point from the game's collision scene.
/// </summary>
/// <remarks>
/// WORKAROUND: the walk mesh has no polygon that connects the two floors
/// (territory 397 cache: 0 ramp polygons; vnavmesh drops floors with less than
/// 2 m clearance). The clean path would be that connecting polygon. It is not
/// in the mesh, so the floor is read from <c>BGCollisionModule</c>, the same
/// ray the AoE check already uses.
/// Only the first floor hit counts. Continuing through the boards would mark
/// every point on this storey as a way down.
/// </remarks>
internal static class FloorDropProbe
{
    /// <summary>How far above the sample the ray starts, so it does not begin inside the floor.</summary>
    private const float StartAbove = 0.4f;

    /// <summary>
    /// Y of the first floor below <paramref name="sample"/>, down to the destination
    /// storey plus one storey of margin. Null when the scene is missing, the ray
    /// hits nothing, or the hit is not a floor.
    /// </summary>
    internal static unsafe float? FirstFloorY(Vector3 sample, float destinationY)
    {
        var drop = sample.Y - destinationY;
        if (drop < FloorGap.StoreyMetres) return null;

        var framework = Framework.Instance();
        if (framework == null || framework->BGCollisionModule == null
            || framework->BGCollisionModule->ShuttingDown
            || framework->BGCollisionModule->LoadInProgressCounter != 0)
            return null;

        var length = drop + FloorGap.StoreyMetres;
        var origin = sample + new Vector3(0f, StartAbove, 0f);
        if (!BGCollisionModule.RaycastMaterialFilter(origin, -Vector3.UnitY, out var hit, length))
            return null;
        return AoeEscapePath.GroundPoint(hit)?.Y;
    }
}
