using FF14Accessibility.Services;

namespace Regression.Tests;

public sealed class QuestRewardSpeechTests
{
    [Fact]
    public void NamedRewardWithoutIconGetsStats()
    {
        Assert.True(QuestRewardSpeech.NameNeedsStats("JournalResult", iconPathSpoke: false));
        Assert.True(QuestRewardSpeech.NameNeedsStats("JournalRewardItem", iconPathSpoke: false));
    }

    [Fact]
    public void IconPathAndOtherWindowsStayUntouched()
    {
        Assert.False(QuestRewardSpeech.NameNeedsStats("JournalRewardItem", iconPathSpoke: true));
        Assert.False(QuestRewardSpeech.NameNeedsStats("JournalResult", iconPathSpoke: true));
        Assert.False(QuestRewardSpeech.NameNeedsStats("Shop", iconPathSpoke: false));
        Assert.False(QuestRewardSpeech.NameNeedsStats(null, iconPathSpoke: false));
    }

    [Fact]
    public void StatsFollowTheNameInInventoryOrder()
    {
        var spoken = QuestRewardSpeech.WithStats(
            "Titan-Bastardschwert",
            "Titan-Bastardschwert, Haupthand",
            "Zweihänder",
            "Stufe 58, tragbar, Gegenstandsstufe 60, Schaden 48",
            ", für Ritter",
            "");

        Assert.Equal(
            "Titan-Bastardschwert, Haupthand, Zweihänder, Stufe 58, tragbar, Gegenstandsstufe 60, Schaden 48, für Ritter",
            spoken);
    }

    [Fact]
    public void MissingLabelKeepsTheVisibleName()
    {
        Assert.Equal(
            "Titan-Axt, Axt",
            QuestRewardSpeech.WithStats("Titan-Axt", "", "Axt", "", "", ""));
    }
}
