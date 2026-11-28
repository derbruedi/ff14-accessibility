using FF14Accessibility.Services;

namespace Navigation.Tests;

public class InstanceCategorySetTests
{
    [Fact]
    public void ProofOfMightUsesTheShortSet()
    {
        // Quest 65975 "Mut und Wahnsinn". Territories 239 and 240.
        // Measured 2026-10-20: quest battle 9 and 10, content type 0.
        Assert.True(InstanceCategorySet.Applies(9, 0));
        Assert.True(InstanceCategorySet.Applies(10, 0));
    }

    [Fact]
    public void OpenAreasStayOnTheWorldSet()
    {
        Assert.False(InstanceCategorySet.Applies(0, 0));
        Assert.False(InstanceCategorySet.Applies(0, 6));
        Assert.False(InstanceCategorySet.Applies(0, 16));
        Assert.False(InstanceCategorySet.Applies(0, 19));
        Assert.False(InstanceCategorySet.Applies(0, 21));
        Assert.False(InstanceCategorySet.Applies(0, 23));
        Assert.False(InstanceCategorySet.Applies(0, 26));
        Assert.False(InstanceCategorySet.Applies(0, 29));
        Assert.False(InstanceCategorySet.Applies(0, 38));
    }

    [Fact]
    public void ClosedDutiesUseTheShortSet()
    {
        foreach (var contentType in new uint[] { 2, 3, 4, 5, 7, 9, 27, 28, 30, 37 })
            Assert.True(InstanceCategorySet.Applies(0, contentType));
    }

    [Fact]
    public void ShortSetStartsWithTheGoalAndOmitsWorldNoise()
    {
        var cats = new List<NavCategory>();
        foreach (var entry in InstanceCategorySet.Entries)
            cats.Add(entry.Cat);

        Assert.Equal(NavCategory.QuestGoals, cats[0]);
        Assert.Equal(NavCategory.All, cats[^1]);
        Assert.Contains(NavCategory.Enemies, cats);
        Assert.Contains(NavCategory.Npcs, cats);
        Assert.Contains(NavCategory.Objects, cats);
        Assert.Contains(NavCategory.Allies, cats);
        Assert.DoesNotContain(NavCategory.HuntingTargets, cats);
        Assert.DoesNotContain(NavCategory.GrandCompanyHunt, cats);
        Assert.DoesNotContain(NavCategory.Fates, cats);
        Assert.DoesNotContain(NavCategory.EventAreas, cats);
        Assert.DoesNotContain(NavCategory.AetherCurrents, cats);
        Assert.DoesNotContain(NavCategory.Aetherytes, cats);
        Assert.DoesNotContain(NavCategory.GatheringNodes, cats);
        Assert.DoesNotContain(NavCategory.FishingSpots, cats);
        Assert.DoesNotContain(NavCategory.WorldDuties, cats);
        Assert.DoesNotContain(NavCategory.Duties, cats);
        Assert.DoesNotContain(NavCategory.Levequests, cats);
        Assert.DoesNotContain(NavCategory.Waypoints, cats);
        Assert.DoesNotContain(NavCategory.Merchants, cats);
        Assert.DoesNotContain(NavCategory.AcceptableQuests, cats);
        Assert.DoesNotContain(NavCategory.BlueMagic, cats);
        Assert.DoesNotContain(NavCategory.Beastmaster, cats);
    }
}
