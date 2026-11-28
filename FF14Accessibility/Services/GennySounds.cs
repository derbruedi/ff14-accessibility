using System;
using System.Collections.Generic;
using System.IO;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace FF14Accessibility.Services;

/// <summary>Which set of sounds the mod plays (options menu).</summary>
public enum SoundSet
{
    /// <summary>The original sounds: one synthesized bell (<see cref="ToneSynth"/>)
    /// for every cue, told apart by pitch only.</summary>
    Classic = 0,

    /// <summary>Rendered sound files (assets/sounds, made with genny, see
    /// tools/genny-sounds/build_sounds.py): every cue has its own instrument.</summary>
    Genny = 1,
}

/// <summary>
/// The rendered sound files of the "Neu" set, loaded once at startup, plus the
/// table of which file belongs to which cue.
///
/// <para>
/// WHY FILES AND NOT MORE SYNTHESIS: before this set every cue - waypoint,
/// arrival, skill ready, gauge, beacon, HP/MP, position - was the same
/// <see cref="ToneSynth"/> bell at a different pitch, and the user reported
/// that they all sounded alike (2026-11-28). The files give each cue its own
/// instrument; where the pitch itself carries information (beacon direction,
/// gauge ladder, HP/MP glide) the file is one struck note at a known
/// reference pitch and the players re-pitch it (<see cref="SampleVoice"/>).
/// </para>
///
/// <para>
/// The reference pitches here MUST match tools/genny-sounds/build_sounds.py,
/// which renders the files. A file that is missing makes <see cref="LoadError"/>
/// non-null; the plugin announces that once and every player then falls back to
/// the classic synthesis, so the cue is still heard.
/// </para>
/// </summary>
public sealed class GennySounds
{
    /// <summary>Sample rate of every file (genny batch "sr").</summary>
    public const int Rate = 44100;

    private readonly Dictionary<string, float[]> _clips = new(StringComparer.Ordinal);

    /// <summary>Why the set could not be loaded, or null when every file is there.</summary>
    public string? LoadError { get; }

    /// <summary>Whether the files are loaded and usable.</summary>
    public bool Available => LoadError == null;

    /// <summary>Beacon voice per target kind: file and the pitch it was rendered
    /// at - the kind's base pitch in <c>BeaconService.VoiceFor</c>.</summary>
    private static readonly Dictionary<BeaconKind, (string File, float ReferenceHz)> BeaconFiles = new()
    {
        [BeaconKind.Escape]       = ("beacon_escape", 247f),
        [BeaconKind.Enemy]        = ("beacon_enemy", 330f),
        [BeaconKind.DutyEntrance] = ("beacon_duty", 392f),
        [BeaconKind.Transition]   = ("beacon_transition", 440f),
        [BeaconKind.Npc]          = ("beacon_npc", 494f),
        [BeaconKind.Quest]        = ("beacon_quest", 523f),
        [BeaconKind.Object]       = ("beacon_object", 587f),
        [BeaconKind.Gathering]    = ("beacon_gathering", 659f),
        [BeaconKind.Aetheryte]    = ("beacon_aetheryte", 784f),
    };

    /// <summary>Reference pitches of the gauge files (C5, F#5, C6, F6). The ladder
    /// runs C5..F6 and its 1.25x fallback reaches about A6 (GaugeReadyCues.Notes),
    /// so the nearest reference is never more than half an octave away.</summary>
    private static readonly float[] GaugeReferences = { 523.25f, 739.99f, 1046.5f, 1396.91f };

    /// <summary>The fixed (not re-pitched) files and the AoE loops, by name.</summary>
    private static readonly string[] FixedFiles =
    {
        "cue_waypoint", "cue_arrival", "cue_skill_ready", "cue_aligned", "cue_bump",
        "cue_jump_ahead", "cue_drop_ahead", "pos_front", "pos_flank", "pos_rear", "pos_none",
        "vital_hp", "vital_mp", "aoe_bright", "aoe_soft", "aoe_deep", "aoe_wave",
    };

    /// <summary>Pitch the HP / MP files were rendered at (VitalsService voices).</summary>
    public const float VitalHpReferenceHz = 1046f;
    /// <summary>See <see cref="VitalHpReferenceHz"/>.</summary>
    public const float VitalMpReferenceHz = 494f;

    /// <summary>Loads every file from <paramref name="directory"/> (assets/sounds
    /// next to the plugin DLL). Never throws; a failure ends up in <see cref="LoadError"/>.</summary>
    public GennySounds(string directory)
    {
        // try-catch: file IO and the WAV reader are external. A broken install
        // must leave the plugin running on the classic sounds, not take it down.
        try
        {
            var names = new List<string>(FixedFiles);
            foreach (var (file, _) in BeaconFiles.Values) names.Add(file);
            foreach (var role in Enum.GetValues<GaugeRole>())
                foreach (var hz in GaugeReferences)
                    names.Add(GaugeFile(role, hz));

            foreach (var name in names)
                _clips[name] = ReadMono(Path.Combine(directory, name + ".wav"));
        }
        catch (Exception ex)
        {
            _clips.Clear();
            LoadError = ex.Message;
        }
    }

    /// <summary>Number of loaded files (for the startup log).</summary>
    public int Count => _clips.Count;

    /// <summary>A fixed clip by file name (without extension), or null when the set is not loaded.</summary>
    public float[]? Clip(string name) => _clips.TryGetValue(name, out var clip) ? clip : null;

    /// <summary>The beacon voice for a target kind, or null when the set is not loaded.</summary>
    public (float[] Clip, float ReferenceHz)? Beacon(BeaconKind kind)
    {
        var (file, hz) = BeaconFiles.TryGetValue(kind, out var entry) ? entry : BeaconFiles[BeaconKind.Object];
        return _clips.TryGetValue(file, out var clip) ? (clip, hz) : null;
    }

    /// <summary>
    /// The gauge clip for a role whose reference is nearest to <paramref name="hz"/>,
    /// and the playback rate that turns it into <paramref name="hz"/>. Null when
    /// the set is not loaded.
    /// </summary>
    public (float[] Clip, float Rate)? Gauge(GaugeRole role, float hz)
    {
        var best = GaugeReferences[0];
        foreach (var reference in GaugeReferences)
            if (MathF.Abs(MathF.Log2(hz / reference)) < MathF.Abs(MathF.Log2(hz / best)))
                best = reference;
        return _clips.TryGetValue(GaugeFile(role, best), out var clip) ? (clip, hz / best) : null;
    }

    private static string GaugeFile(GaugeRole role, float hz) =>
        $"gauge_{role.ToString().ToLowerInvariant()}_{(int)MathF.Round(hz)}";

    private static float[] ReadMono(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException($"Klangdatei fehlt: {path}", path);

        using var reader = new WaveFileReader(path);
        if (reader.WaveFormat.SampleRate != Rate)
            throw new InvalidDataException($"{Path.GetFileName(path)}: {reader.WaveFormat.SampleRate} Hz statt {Rate} Hz");

        ISampleProvider provider = reader.ToSampleProvider();
        if (provider.WaveFormat.Channels > 1)
            provider = new StereoToMonoSampleProvider(provider);

        var all = new List<float>(Rate);
        var chunk = new float[4096];
        int read;
        while ((read = provider.Read(chunk, 0, chunk.Length)) > 0)
            for (var i = 0; i < read; i++) all.Add(chunk[i]);
        return all.ToArray();
    }
}

/// <summary>Which instrument a gauge cue uses in the "Neu" set: one per role,
/// so a resource sounds like its job's family.</summary>
public enum GaugeRole
{
    /// <summary>Tanks.</summary>
    Tank,
    /// <summary>Melee DPS.</summary>
    Melee,
    /// <summary>Physical ranged and casters.</summary>
    Caster,
    /// <summary>Healers, and Summoner/Arcanist (same section of the cue list).</summary>
    Healer,
}

/// <summary>
/// One clip playing at a variable rate, with linear interpolation. A rate of 1
/// plays it as recorded, 2 an octave higher and twice as fast. Pure value type,
/// allocation-free - safe on the NAudio playback thread.
/// </summary>
internal struct SampleVoice
{
    private float[]? _clip;
    private double _position;

    /// <summary>Whether the voice is still sounding.</summary>
    public readonly bool Active => _clip != null;

    /// <summary>Starts <paramref name="clip"/> from the beginning.</summary>
    public void Start(float[] clip)
    {
        _clip = clip;
        _position = 0;
    }

    /// <summary>Silences the voice at once.</summary>
    public void Stop() => _clip = null;

    /// <summary>Next output sample, advancing by <paramref name="rate"/> source
    /// samples. Returns 0 once the clip has run out.</summary>
    public float Next(double rate)
    {
        var clip = _clip;
        if (clip == null) return 0f;

        var index = (int)_position;
        if (index >= clip.Length - 1)
        {
            _clip = null;
            return 0f;
        }

        var frac = (float)(_position - index);
        var value = clip[index] + (clip[index + 1] - clip[index]) * frac;
        _position += rate;
        return value;
    }
}
