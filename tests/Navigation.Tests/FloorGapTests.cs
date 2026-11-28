using System.Numerics;
using FF14Accessibility.Services;

namespace Navigation.Tests;

public class FloorGapTests
{
    private static readonly Vector3 Cellar = new(455.9f, 158.3f, -546.2f);
    private static readonly Vector3 Upstairs = new(462.7f, 164.3f, -547.9f);

    [Fact]
    public void OtherStoreyKeepsTheRealHeight()
    {
        var kept = FloorGap.KeepRealHeight(Cellar, Upstairs);
        Assert.Equal(Cellar, kept);
        Assert.False(FloorGap.IsSameFloorArrival(Upstairs, kept, stopRange: 1f, slack: 0.3f));
    }

    [Fact]
    public void StandingAboveALowerTargetIsNotArrival()
    {
        var player = new Vector3(Cellar.X + 0.4f, Upstairs.Y, Cellar.Z);
        Assert.False(FloorGap.IsSameFloorArrival(player, Cellar, stopRange: 1f, slack: 0.3f));
        Assert.True(FloorGap.IsOtherStorey(player.Y, Cellar.Y));
    }

    [Fact]
    public void SameFloorSnapStillCountsAsArrival()
    {
        var real = new Vector3(10f, 5f, 10f);
        var mesh = new Vector3(10.4f, 5.2f, 10.1f);
        var kept = FloorGap.KeepRealHeight(real, mesh);
        Assert.Equal(mesh, kept);
        var player = new Vector3(10.5f, 5.2f, 10.2f);
        Assert.True(FloorGap.IsSameFloorArrival(player, kept, stopRange: 1f, slack: 0.3f));
    }

    [Fact]
    public void MissingMeshKeepsTheRealPoint()
    {
        Assert.Equal(Cellar, FloorGap.KeepRealHeight(Cellar, null));
    }

    [Fact]
    public void SillDoesNotReachTheDestinationFloor()
    {
        Assert.False(FloorGap.ReachesDestinationFloor(standY: 164.3f, destinationY: 158.3f, floorY: 161.0f));
        Assert.False(FloorGap.ReachesDestinationFloor(standY: 164.3f, destinationY: 158.3f, floorY: 164.1f));
        Assert.True(FloorGap.ReachesDestinationFloor(standY: 164.3f, destinationY: 158.3f, floorY: 157.6f));
    }

    [Fact]
    public void DescentIsTheCurrentFloorPointBesideTheOpening()
    {
        var floor = new Vector3(450f, 164.2f, -550f);
        var farFloor = new Vector3(470f, 164.2f, -530f);
        var opening = new FloorGap.FloorHole(new Vector3(451f, 164.2f, -550.5f), 157.8f);
        var sill = new FloorGap.FloorHole(new Vector3(449f, 164.2f, -549f), 161f);
        var unreachableHole = new FloorGap.FloorHole(new Vector3(430f, 164.2f, -540f), 157.5f);

        var chosen = FloorGap.ChooseDescent(164.2f, Cellar, new[] { floor, farFloor }, new[] { sill, unreachableHole, opening }, linkMetres: 2f);
        Assert.Equal(floor, chosen);
    }

    [Fact]
    public void OpeningWithoutANearbyFloorIsNotADescent()
    {
        var floor = new Vector3(450f, 164.2f, -550f);
        var hole = new FloorGap.FloorHole(new Vector3(440f, 164.2f, -540f), 157.5f);
        Assert.Null(FloorGap.ChooseDescent(164.2f, Cellar, new[] { floor }, new[] { hole }, linkMetres: 2f));
    }

    [Fact]
    public void SlopeAboveADroppedMeshBeatsTheBottom()
    {
        var marker = new Vector3(381.7f, -66.8f, 700.9f);
        var bottom = new Vector3(381.6f, -71.9f, 699.3f);
        var plaza = new Vector3(382.2f, -69.2f, 694.8f);
        var roof = new Vector3(381.7f, -60.0f, 700.9f);
        var chosen = FloorGap.ChooseNearerHeight(marker, bottom, new[] { bottom, roof, plaza });
        Assert.Equal(plaza, chosen);
    }

    [Fact]
    public void NoHigherSampleKeepsTheFallenPoint()
    {
        var marker = new Vector3(381.7f, -66.8f, 700.9f);
        var bottom = new Vector3(381.6f, -71.9f, 699.3f);
        var chosen = FloorGap.ChooseNearerHeight(marker, bottom, new[] { bottom });
        Assert.Equal(bottom, chosen);
    }
}
