using System.Numerics;
using FF14Accessibility.Services;

namespace Navigation.Tests;

/// <summary>
/// The map icon is not the crystal, and a pasted map coordinate has no height.
/// Moglingen, territory 400, measured 2026-10-31.
/// </summary>
public class WalkSeedTests
{
    private static readonly Vector3 Icon = new(267.4f, 0f, 585.3f);
    private static readonly Vector3 Crystal = new(259.2f, -37.7f, 596.9f);
    private static readonly Vector3 Border = new(10f, -5f, 20f);

    [Fact]
    public void LoadedCrystalWinsOverTheMapIcon()
    {
        var seed = PlaceDestination.WalkSeed(Icon, Crystal, border: null, playerY: -42f);
        Assert.Equal(Crystal, seed);
    }

    [Fact]
    public void MissingCrystalUsesThePlayersHeight()
    {
        var seed = PlaceDestination.WalkSeed(Icon, crystal: null, border: null, playerY: -42f);
        Assert.Equal(new Vector3(Icon.X, -42f, Icon.Z), seed);
    }

    [Fact]
    public void BorderWinsOverTheCrystal()
    {
        var seed = PlaceDestination.WalkSeed(Icon, Crystal, Border, playerY: -42f);
        Assert.Equal(Border, seed);
    }

    [Fact]
    public void CrystalAboveTheFloorLooksUp()
    {
        var feet = new Vector3(257.1f, -41.5f, 594.3f);
        var crystal = new Vector3(259.2f, -37.7f, 596.9f);
        var pitch = FacingService.PitchFor(feet, crystal, min: -1.48f, max: 0.78f);
        Assert.NotNull(pitch);
        Assert.True(pitch > 0f);
        Assert.InRange(pitch!.Value, 0f, 0.78f);
    }

    [Fact]
    public void SameFloorStillAimsAtThePoint()
    {
        var from = new Vector3(0f, 5f, 0f);
        var to = new Vector3(0f, 5.2f, 8f);
        var pitch = FacingService.PitchFor(from, to, min: -1.48f, max: 0.78f);
        Assert.NotNull(pitch);
        Assert.True(pitch > 0f);
        Assert.True(pitch < 0.1f);
    }

    [Fact]
    public void TargetBelowLooksDown()
    {
        var from = new Vector3(0f, 10f, 0f);
        var to = new Vector3(0f, 2f, 4f);
        var pitch = FacingService.PitchFor(from, to, min: -1.48f, max: 0.78f);
        Assert.NotNull(pitch);
        Assert.True(pitch < 0f);
    }

    [Fact]
    public void ClipboardSeedDoesNotStartAtSeaLevel()
    {
        var mapPoint = new Vector3(257.1f, 0f, 592.1f);
        var seed = PlaceDestination.WalkSeed(mapPoint, crystal: null, border: null, playerY: -42f);
        Assert.Equal(mapPoint.X, seed.X);
        Assert.Equal(-42f, seed.Y);
        Assert.Equal(mapPoint.Z, seed.Z);
    }
}
