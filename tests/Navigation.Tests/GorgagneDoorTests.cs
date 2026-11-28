using System.Numerics;
using FF14Accessibility.Services;

namespace Navigation.Tests;

public class GorgagneDoorTests
{
    private static readonly Vector3 Cellar = GorgagneDoor.Trigger;
    private static readonly Vector3 UpstairsPast = new(462.7f, 164.3f, -547.9f);
    private static readonly Vector3 Leader = new(459.16f, 162.51f, -524.65f);

    [Fact]
    public void OutsidePlayerUsesTheDoor()
    {
        var player = new Vector3(450f, 163f, -500f);
        Assert.True(GorgagneDoor.NeedsCrossing(397, player, Cellar));
        var points = GorgagneDoor.StraightPoints(player);
        Assert.Equal(GorgagneDoor.Outside, points[0]);
        Assert.Equal(GorgagneDoor.Inside, points[1]);
        Assert.True(points[0].Y > 160f);
        Assert.True(points[1].Y > 160f);
    }

    [Fact]
    public void PlayerAlreadyPastTheDoorSkipsIt()
    {
        Assert.True(GorgagneDoor.IsPastDoor(UpstairsPast));
        Assert.False(GorgagneDoor.NeedsCrossing(397, UpstairsPast, Cellar));
        Assert.True(GorgagneDoor.WalkLowerPoint(397, UpstairsPast, Cellar));
    }

    [Fact]
    public void OutsidePlayerTakesTheDoorBeforeTheFightPoint()
    {
        var player = new Vector3(450f, 163f, -500f);
        Assert.False(GorgagneDoor.WalkLowerPoint(397, player, Cellar));
        Assert.True(GorgagneDoor.NeedsCrossing(397, player, Cellar));
    }

    [Fact]
    public void LowerFloorDoesNotWalkTheFightPointAgain()
    {
        var player = new Vector3(GorgagneDoor.Lower.X, GorgagneDoor.Lower.Y, GorgagneDoor.Lower.Z);
        Assert.False(GorgagneDoor.WalkLowerPoint(397, player, Cellar));
    }

    [Fact]
    public void UpstairsAboveTheFightIsNotAtTheRecordedPoint()
    {
        var above = new Vector3(GorgagneDoor.Lower.X, GorgagneDoor.Inside.Y, GorgagneDoor.Lower.Z);
        Assert.True(FloorGap.IsOtherStorey(above.Y, GorgagneDoor.Lower.Y));
        Assert.True(Vector3.Distance(above, GorgagneDoor.Lower) > GorgagneDoor.EntryMetres);
        Assert.True(GorgagneDoor.WalkLowerPoint(397, above, Cellar));
    }

    [Fact]
    public void CellarFloorDoesNotUseTheDoor()
    {
        var player = new Vector3(455.6f, 157.4f, -546.2f);
        Assert.False(GorgagneDoor.NeedsCrossing(397, player, Cellar));
    }

    [Fact]
    public void OtherTerritoryIsLeftAlone()
    {
        var player = new Vector3(450f, 164f, -500f);
        Assert.False(GorgagneDoor.NeedsCrossing(141, player, Cellar));
    }

    [Fact]
    public void LeaderIsNotThisTrigger()
    {
        Assert.False(GorgagneDoor.Serves(397, Leader));
    }

    [Fact]
    public void SpanGoesStraightInside()
    {
        var player = GorgagneDoor.Outside;
        Assert.True(GorgagneDoor.OnRecordedSpan(player));
        var points = GorgagneDoor.StraightPoints(player);
        Assert.Single(points);
        Assert.Equal(GorgagneDoor.Inside, points[0]);
    }

    [Fact]
    public void InsidePointDoesNotStartAnotherCrossing()
    {
        Assert.True(GorgagneDoor.IsPastDoor(GorgagneDoor.Inside));
        Assert.False(GorgagneDoor.NeedsCrossing(397, GorgagneDoor.Inside, Cellar));
    }

    [Fact]
    public void StoppingShortOfTheInsidePointDoesNotLoop()
    {
        var almostInside = GorgagneDoor.Inside + new Vector3(0f, 0f, GorgagneDoor.EntryMetres);
        Assert.True(GorgagneDoor.IsPastDoor(almostInside));
        Assert.False(GorgagneDoor.NeedsCrossing(397, almostInside, Cellar));
    }

    [Fact]
    public void FarToTheSideIsNotYetInside()
    {
        var player = new Vector3(GorgagneDoor.Inside.X + 25f, GorgagneDoor.Inside.Y, GorgagneDoor.Inside.Z - 2f);
        Assert.False(GorgagneDoor.IsPastDoor(player));
        Assert.True(GorgagneDoor.NeedsCrossing(397, player, Cellar));
        Assert.False(GorgagneDoor.OnRecordedSpan(player));
    }

    [Fact]
    public void FightStartsInsideTheSheetVolume()
    {
        var ice = new Vector3(457.35800f, 157.36600f, -546.34900f);
        var fire = new Vector3(454.88699f, 157.36600f, -545.89099f);
        Assert.True(Vector3.Distance(ice, GorgagneDoor.Lower) < GorgagneDoor.FightRadius);
        Assert.True(Vector3.Distance(fire, GorgagneDoor.Lower) < GorgagneDoor.FightRadius);

        var outside = GorgagneDoor.Lower + new Vector3(5f, 0f, 0f);
        Assert.True(Vector3.Distance(outside, GorgagneDoor.Lower) > GorgagneDoor.FightRadius);

        var upstairs = new Vector3(GorgagneDoor.Lower.X, GorgagneDoor.Inside.Y, GorgagneDoor.Lower.Z);
        Assert.True(Vector3.Distance(upstairs, GorgagneDoor.Lower) > GorgagneDoor.FightRadius);
    }

    [Fact]
    public void RecordedStairGoesNorthBeforeItDrops()
    {
        Assert.Equal(12, GorgagneDoor.Stair.Length);
        Assert.True(Vector3.Distance(GorgagneDoor.Stair[0], GorgagneDoor.Inside) < 1f);

        var north = GorgagneDoor.Stair[1];
        Assert.True(north.Z < GorgagneDoor.Inside.Z - 15f);
        Assert.False(FloorGap.IsOtherStorey(north.Y, GorgagneDoor.Inside.Y));

        var end = GorgagneDoor.Stair[^1];
        Assert.True(FloorGap.IsOtherStorey(GorgagneDoor.Inside.Y, end.Y));
        Assert.True(Vector3.Distance(end, GorgagneDoor.Lower) < GorgagneDoor.FightRadius);
        Assert.True(end.Y < GorgagneDoor.Stair[1].Y - 5f);
    }

    [Fact]
    public void InsidePointStartsTheStairNorthOfTheDoor()
    {
        var points = GorgagneDoor.StairFrom(GorgagneDoor.Inside);
        Assert.Equal(11, points.Count);
        Assert.Equal(GorgagneDoor.Stair[1], points[0]);
        Assert.Equal(GorgagneDoor.Stair[^1], points[^1]);
    }

    [Fact]
    public void UpstairsAboveTheFightDoesNotSkipTheStair()
    {
        var above = new Vector3(GorgagneDoor.Stair[^1].X, GorgagneDoor.Inside.Y, GorgagneDoor.Stair[^1].Z);
        var points = GorgagneDoor.StairFrom(above);
        Assert.Equal(GorgagneDoor.Stair[0], points[0]);
        Assert.True(points[0].Z > GorgagneDoor.Stair[1].Z);
        Assert.True(GorgagneDoor.WalkLowerPoint(397, above, Cellar));
    }

    [Fact]
    public void LowerStandIsTheNextRecordedPoint()
    {
        Assert.True(FloorGap.IsOtherStorey(GorgagneDoor.Inside.Y, GorgagneDoor.Lower.Y));
        var flat = Vector2.Distance(
            new Vector2(GorgagneDoor.Inside.X, GorgagneDoor.Inside.Z),
            new Vector2(GorgagneDoor.Lower.X, GorgagneDoor.Lower.Z));
        Assert.InRange(flat, 3f, 6f);
        Assert.True(GorgagneDoor.Serves(397, GorgagneDoor.Lower));
        Assert.False(FloorGap.IsOtherStorey(GorgagneDoor.Lower.Y, Cellar.Y));
    }

    [Fact]
    public void RecordedDescentIsOnlyUpstairsAtThisTrigger()
    {
        Assert.True(GorgagneDoor.IsRecordedDescent(397, Cellar, GorgagneDoor.Inside.Y));
        Assert.False(GorgagneDoor.IsRecordedDescent(397, Cellar, GorgagneDoor.Lower.Y));
        Assert.False(GorgagneDoor.IsRecordedDescent(397, Leader, GorgagneDoor.Inside.Y));
        Assert.False(GorgagneDoor.IsRecordedDescent(141, Cellar, GorgagneDoor.Inside.Y));
    }

    [Fact]
    public void DescentProbesStayOnTheRecordedLine()
    {
        const float standY = 164.3f;
        var probes = GorgagneDoor.DescentProbes(standY);
        Assert.InRange(probes.Count, 9, 48);

        var start = new Vector2(GorgagneDoor.Inside.X, GorgagneDoor.Inside.Z);
        var end = new Vector2(GorgagneDoor.Lower.X, GorgagneDoor.Lower.Z);
        var delta = end - start;
        var length = delta.Length();
        var forward = delta / length;
        var side = new Vector2(-forward.Y, forward.X);
        foreach (var probe in probes)
        {
            Assert.Equal(standY, probe.Y);
            var offset = new Vector2(probe.X, probe.Z) - start;
            var along = Vector2.Dot(offset, forward);
            var lateral = MathF.Abs(Vector2.Dot(offset, side));
            Assert.InRange(along, -GorgagneDoor.DescentSideMetres - 0.01f, length + GorgagneDoor.DescentSideMetres + 0.01f);
            Assert.True(lateral <= GorgagneDoor.DescentSideMetres + 0.01f);
        }

        Assert.Contains(probes, p => Vector2.Distance(new Vector2(p.X, p.Z), start) <= GorgagneDoor.DescentStepMetres);
        Assert.Contains(probes, p => Vector2.Distance(new Vector2(p.X, p.Z), end) <= GorgagneDoor.DescentStepMetres);
    }

    [Fact]
    public void RecordedLinePrefersTheOpeningNextToTheInsideStand()
    {
        var nearDoor = new Vector3(GorgagneDoor.Inside.X, 164.2f, GorgagneDoor.Inside.Z - 1f);
        var aboveFight = new Vector3(GorgagneDoor.Lower.X, 164.2f, GorgagneDoor.Lower.Z);
        var holes = new[]
        {
            new FloorGap.FloorHole(nearDoor, GorgagneDoor.Lower.Y),
            new FloorGap.FloorHole(aboveFight, GorgagneDoor.Lower.Y),
        };
        var floors = new[] { nearDoor, aboveFight };

        var firstDrop = FloorGap.ChooseDescent(
            164.2f, Cellar, floors, holes, linkMetres: 2f, preferNear: GorgagneDoor.Inside);
        Assert.Equal(nearDoor, firstDrop);

        var oldPick = FloorGap.ChooseDescent(164.2f, Cellar, floors, holes, linkMetres: 2f);
        Assert.Equal(aboveFight, oldPick);
    }
}
