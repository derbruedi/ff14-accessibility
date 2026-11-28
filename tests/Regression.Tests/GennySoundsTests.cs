using FF14Accessibility.Services;
using Xunit;

namespace Regression.Tests;

/// <summary>
/// The "Neu" sound set (assets/sounds, rendered by tools/genny-sounds/build_sounds.py).
/// A missing or mismatched file would only show up in game as a cue that falls
/// back to the classic bell - which a blind player cannot tell from "working".
/// These tests load the real files and drive every player with them.
/// </summary>
public class GennySoundsTests
{
    private static string AssetDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "FF14Accessibility", "assets", "sounds")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "FF14Accessibility", "assets", "sounds");
    }

    private static GennySounds Load()
    {
        var sounds = new GennySounds(AssetDir());
        Assert.True(sounds.Available, sounds.LoadError);
        return sounds;
    }

    [Fact]
    public void Every_file_of_the_table_loads()
    {
        var sounds = Load();
        Assert.Equal(Directory.GetFiles(AssetDir(), "*.wav").Length, sounds.Count);
    }

    [Fact]
    public void Every_beacon_kind_has_its_own_clip()
    {
        var sounds = Load();
        var clips = new HashSet<float[]>(ReferenceEqualityComparer.Instance);
        foreach (var kind in Enum.GetValues<BeaconKind>())
        {
            var voice = sounds.Beacon(kind);
            Assert.NotNull(voice);
            Assert.True(clips.Add(voice!.Value.Clip), $"{kind} shares a clip");
        }
    }

    [Fact]
    public void Gauge_ladder_is_never_repitched_by_more_than_half_an_octave()
    {
        var sounds = Load();
        foreach (var cue in Enum.GetValues<GaugeReadyCueId>())
        {
            var (n1, n2) = GaugeReadyCues.Notes(cue);
            foreach (var hz in new[] { n1, n2 })
            {
                var gauge = sounds.Gauge(GaugeReadyCues.Role(cue), hz);
                Assert.NotNull(gauge);
                Assert.InRange(MathF.Abs(MathF.Log2(gauge!.Value.Rate)), 0f, 0.5f);
            }
        }
    }

    [Fact]
    public void Gauge_roles_follow_the_enum_sections()
    {
        Assert.Equal(GaugeRole.Tank, GaugeReadyCues.Role(GaugeReadyCueId.Beast));
        Assert.Equal(GaugeRole.Tank, GaugeReadyCues.Role(GaugeReadyCueId.Ammo));
        Assert.Equal(GaugeRole.Melee, GaugeReadyCues.Role(GaugeReadyCueId.Chakra));
        Assert.Equal(GaugeRole.Melee, GaugeReadyCues.Role(GaugeReadyCueId.SerpentFollowUp));
        Assert.Equal(GaugeRole.Caster, GaugeReadyCues.Role(GaugeReadyCueId.SoulVoice));
        Assert.Equal(GaugeRole.Caster, GaugeReadyCues.Role(GaugeReadyCueId.MadeenPortrait));
        Assert.Equal(GaugeRole.Healer, GaugeReadyCues.Role(GaugeReadyCueId.Lily));
        Assert.Equal(GaugeRole.Healer, GaugeReadyCues.Role(GaugeReadyCueId.AllGems));
    }

    [Fact]
    public void Missing_directory_reports_instead_of_throwing()
    {
        var sounds = new GennySounds(Path.Combine(Path.GetTempPath(), "no-such-sound-dir-" + Guid.NewGuid()));
        Assert.False(sounds.Available);
        Assert.NotNull(sounds.LoadError);
        Assert.Null(sounds.Clip("cue_waypoint"));
    }

    private static float Peak(float[] buffer) => buffer.Max(MathF.Abs);

    [Fact]
    public void Sampled_cue_sounds_and_its_second_clip_strikes()
    {
        var sounds = Load();
        var clip = sounds.Gauge(GaugeRole.Melee, 523.25f)!.Value.Clip;
        var cue = new SampledCue(clip, 1f, clip, 1.5f, CueSampleProvider.NoteSlotSamples);
        var provider = new CueSampleProvider();
        provider.Trigger(1f, 0f, 0f, 0f, cue);

        var buffer = new float[cue.TotalSamples * 2];
        provider.Read(buffer, 0, buffer.Length);

        var first = buffer.Take(CueSampleProvider.NoteSlotSamples * 2).ToArray();
        var second = buffer.Skip(CueSampleProvider.NoteSlotSamples * 2).Take(2000).ToArray();
        Assert.True(Peak(first) > 0.1f, "first clip silent");
        Assert.True(Peak(second) > 0.1f, "second clip silent");
    }

    [Fact]
    public void Retriggered_cue_starts_again_from_its_first_sample()
    {
        var sounds = Load();
        var cue = new SampledCue(sounds.Clip("cue_arrival")!, 1f, null, 0f, 0);
        var provider = new CueSampleProvider();
        provider.Trigger(1f, 0f, 0f, 0f, cue);
        provider.Read(new float[2000], 0, 2000);

        provider.Trigger(1f, 0f, 0f, 0f, cue);
        var buffer = new float[2];
        provider.Read(buffer, 0, 2);
        Assert.Equal(cue.First[0], buffer[0], 5);
    }

    [Fact]
    public void Beacon_clip_strikes_every_pulse()
    {
        var sounds = Load();
        var voice = sounds.Beacon(BeaconKind.Escape)!.Value;
        var provider = new BeaconSampleProvider
        {
            Volume = 1f, PeriodSeconds = 0.9f, PulseCount = 3,
            Clip = voice.Clip, ClipReferenceHz = voice.ReferenceHz, Frequency = voice.ReferenceHz,
        };

        var frames = 44100 * 9 / 10;
        var buffer = new float[frames * 2];
        provider.Read(buffer, 0, buffer.Length);

        // Each pulse starts 150 ms after the previous one; right after each
        // strike the level must jump back up.
        foreach (var start in new[] { 0, 6615, 13230 })
            Assert.True(Peak(buffer.Skip(start * 2).Take(2000).ToArray()) > 0.1f, $"pulse at {start} silent");
    }

    [Fact]
    public void Vital_clip_sounds_and_ends_inside_its_slot()
    {
        var sounds = Load();
        var provider = new VitalsSampleProvider();
        provider.Enqueue(1046f, 0f, 1f, 0.2f, 1.122f, false, sounds.Clip("vital_hp"), GennySounds.VitalHpReferenceHz);

        var slot = 44100 * 150 / 1000;
        var buffer = new float[(slot + 500) * 2];
        provider.Read(buffer, 0, buffer.Length);

        Assert.True(Peak(buffer.Take(slot * 2).ToArray()) > 0.1f);
        Assert.Equal(0f, Peak(buffer.Skip(slot * 2).ToArray()));
    }

    [Fact]
    public void Aoe_loop_holds_past_the_end_of_its_file()
    {
        var sounds = Load();
        var loop = sounds.Clip("aoe_soft")!;
        var provider = new AoeAlarmSampleProvider { Active = true, Volume = 1f, Loop = loop };

        var buffer = new float[loop.Length + 44100];
        provider.Read(buffer, 0, buffer.Length);

        Assert.True(Peak(buffer.Skip(loop.Length).ToArray()) > 0.1f, "alarm went silent after one pass");
    }

    [Fact]
    public void Sample_voice_rate_two_runs_twice_as_fast()
    {
        var clip = Enumerable.Range(0, 1000).Select(i => i / 1000f).ToArray();
        var voice = new SampleVoice();
        voice.Start(clip);
        var count = 0;
        while (voice.Active && count < 5000)
        {
            voice.Next(2.0);
            count++;
        }
        Assert.InRange(count, 499, 501);
    }
}
