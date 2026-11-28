using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using NAudio.Wave;

namespace FF14Accessibility.Services;

/// <summary>
/// Plays short one-shot audio cues (not the continuous walk-guide beacon):
/// waypoint reached and final arrival during the walk guide, ability-ready,
/// and per-resource job-gauge ready tones.
/// The output device is opened lazily on the first cue and kept open; the
/// provider feeds silence between cues.
///
/// There is deliberately NO cue for targeting an enemy: the game plays its own
/// sound for that, and doubling it up added noise instead of information
/// (removed 2026-07-18 on user report).
/// </summary>
public sealed class CueService : IDisposable
{
    private readonly Configuration _config;
    private readonly GennySounds _sounds;
    private readonly IPluginLog _log;

    private WaveOutEvent? _output;
    private CueSampleProvider? _provider;
    private bool _audioFailed;   // stop retrying after the device refused once

    public CueService(Configuration config, GennySounds sounds, IPluginLog log)
    {
        _config = config;
        _sounds = sounds;
        _log = log;
    }

    /// <summary>Whether the "Neu" files are chosen and loaded. When they are
    /// chosen but missing, the plugin has said so at startup and the classic
    /// bell plays instead, so no cue goes silent.</summary>
    private bool UseFiles => _config.SoundSet == SoundSet.Genny && _sounds.Available;

    /// <summary>A finished clip from the "Neu" set, played as it is; null for the classic bell.</summary>
    private SampledCue? Fixed(string name) =>
        UseFiles && _sounds.Clip(name) is { } clip ? new SampledCue(clip, 1f, null, 0f, 0) : null;

    /// <summary>The gauge pair in the "Neu" set: the role's instrument struck at
    /// both notes, the second one slot later - the same rhythm as the classic cue.</summary>
    private SampledCue? GaugePair(GaugeReadyCueId cue, float note1, float note2)
    {
        if (!UseFiles) return null;
        var role = GaugeReadyCues.Role(cue);
        if (_sounds.Gauge(role, note1) is not { } first || _sounds.Gauge(role, note2) is not { } second)
            return null;
        return new SampledCue(first.Clip, first.Rate, second.Clip, second.Rate, CueSampleProvider.NoteSlotSamples);
    }

    /// <summary>
    /// Walk-guide waypoint reached: one short steady high note, kept clear of
    /// the beacon range (220-880 Hz) and the rising enemy cue. Centered and
    /// non-positional on purpose - the player is standing on the waypoint.
    /// </summary>
    public void PlayWaypointTone()
    {
        if (!GameWindowFocus.IsActive) return;
        if (_config.RouteCueVolume <= 0f) return;
        if (!EnsureOutput()) return;
        _provider!.Trigger(_config.RouteCueVolume, 1175f, 1175f, 0f, Fixed("cue_waypoint"));
    }

    /// <summary>
    /// Walk-guide final arrival: a falling two-note blip (mirror of the enemy
    /// cue) so "done" sounds distinct from "next waypoint".
    /// </summary>
    public void PlayArrivalTone()
    {
        if (!GameWindowFocus.IsActive) return;
        if (_config.RouteCueVolume <= 0f) return;
        if (!EnsureOutput()) return;
        _provider!.Trigger(_config.RouteCueVolume, 988f, 659f, 0f, Fixed("cue_arrival"));
    }

    /// <summary>
    /// Ability off cooldown: a short RISING two-note blip (G5 -> C6). Rising =
    /// "available", deliberately distinct from the waypoint (steady) and arrival
    /// (falling) cues so a ready skill is unmistakable. Non-positional.
    /// </summary>
    public void PlaySkillReadyTone()
    {
        if (!GameWindowFocus.IsActive) return;
        if (_config.SkillReadyCueVolume <= 0f) return;
        if (!EnsureOutput()) return;
        _provider!.Trigger(_config.SkillReadyCueVolume, 784f, 1047f, 0f, Fixed("cue_skill_ready"));
    }

    /// <summary>
    /// Job-gauge resource became available. Each <see cref="GaugeReadyCueId"/>
    /// has its own rising pair so resources are distinguishable by ear. Several
    /// edges in one frame enqueue and play back-to-back.
    /// </summary>
    public void PlayGaugeReadyTone(GaugeReadyCueId cue)
    {
        if (!GameWindowFocus.IsActive) return;
        if (_config.GaugeCueVolume <= 0f) return;
        if (!EnsureOutput()) return;
        var (n1, n2) = GaugeReadyCues.Notes(cue);
        _provider!.Enqueue(_config.GaugeCueVolume, n1, n2, 0f, GaugePair(cue, n1, n2));
    }

    /// <summary>
    /// Preview a gauge ready tone from the options menu. Uses the configured
    /// volume, or a quiet floor when the volume is off so the player can still
    /// learn the mapping. Clears any queued combat cues so the sample is alone.
    /// Returns false when audio could not start.
    /// </summary>
    public bool PlayGaugeReadyPreview(GaugeReadyCueId cue)
    {
        if (!GameWindowFocus.IsActive) return false;
        if (!EnsureOutput()) return false;
        var vol = _config.GaugeCueVolume > 0f ? _config.GaugeCueVolume : 0.35f;
        var (n1, n2) = GaugeReadyCues.Notes(cue);
        _provider!.Trigger(vol, n1, n2, 0f, GaugePair(cue, n1, n2));
        return true;
    }

    /// <summary>
    /// Peil-Ton eingerastet: EIN kurzer heller Doppelschlag auf derselben Note
    /// (880 Hz), oberhalb des ganzen Peil-Tonvorrats (330-784 Hz) und dadurch
    /// nicht mit ihm zu verwechseln.
    ///
    /// WARUM ES DEN TON GEBEN MUSS: der Peil-Ton schweigt, sobald die Ausrichtung
    /// stimmt. Fuer einen blinden Spieler ist Stille aber nicht von "kaputt",
    /// "Ziel verloren" oder "Ton aus" zu unterscheiden. Dieser eine Schlag beim
    /// Uebergang von falsch auf richtig ist der Beweis, dass absichtlich
    /// geschwiegen wird. Er haengt an derselben Lautstaerke wie die uebrigen
    /// Wegtoene.
    /// </summary>
    public void PlayAlignedTone()
    {
        if (!GameWindowFocus.IsActive) return;
        if (_config.RouteCueVolume <= 0f) return;
        if (!EnsureOutput()) return;
        _provider!.Trigger(_config.RouteCueVolume, 880f, 880f, 0f, Fixed("cue_aligned"));
    }

    /// <summary>
    /// Free-walk bump: short dull thud when the character runs into an NPC,
    /// player, or solid scenery. Frequencies sit below the AoE/beacon bands so
    /// the hit is unmistakable as "solid contact", not navigation.
    /// </summary>
    public void PlayBumpTone()
    {
        if (!GameWindowFocus.IsActive) return;
        if (_config.MovementCueVolume <= 0f) return;
        if (!EnsureOutput()) return;
        _provider!.Trigger(_config.MovementCueVolume, 180f, 140f, 0f, Fixed("cue_bump"));
    }

    /// <summary>
    /// Free-walk: rising cue when the ground ahead is a jump/climb step
    /// (about 1.5 m higher or a mesh gap).
    /// </summary>
    public void PlayJumpAheadTone()
    {
        if (!GameWindowFocus.IsActive) return;
        if (_config.MovementCueVolume <= 0f) return;
        if (!EnsureOutput()) return;
        _provider!.Trigger(_config.MovementCueVolume, 520f, 700f, 0f, Fixed("cue_jump_ahead"));
    }

    /// <summary>
    /// Free-walk: falling cue shortly before a drop of about 1.5 m or more.
    /// </summary>
    public void PlayDropAheadTone()
    {
        if (!GameWindowFocus.IsActive) return;
        if (_config.MovementCueVolume <= 0f) return;
        if (!EnsureOutput()) return;
        _provider!.Trigger(_config.MovementCueVolume, 400f, 260f, 0f, Fixed("cue_drop_ahead"));
    }

    /// <summary>
    /// Position relative to the target changed (front / flank / rear). Queued,
    /// not triggered: a position tone must not cut off a skill-ready or gauge
    /// cue that is still playing.
    /// </summary>
    public void PlayPositionalTone(PositionalZone zone)
    {
        if (!GameWindowFocus.IsActive) return;
        if (_config.PositionalToneVolume <= 0f) return;
        if (!EnsureOutput()) return;
        var (n1, n2, pan) = PositionalNotes(zone);
        _provider!.Enqueue(_config.PositionalToneVolume, n1, n2, pan, Fixed(PositionalFile(zone)));
    }

    /// <summary>
    /// Preview one position tone from the options menu. Uses a quiet floor when
    /// the volume is off so the mapping can still be learned. Returns false when
    /// audio could not start.
    /// </summary>
    public bool PlayPositionalPreview(PositionalZone zone)
    {
        if (!GameWindowFocus.IsActive) return false;
        if (!EnsureOutput()) return false;
        var vol = _config.PositionalToneVolume > 0f ? _config.PositionalToneVolume : 0.35f;
        var (n1, n2, pan) = PositionalNotes(zone);
        _provider!.Trigger(vol, n1, n2, pan, Fixed(PositionalFile(zone)));
        return true;
    }

    /// <summary>
    /// Notes per zone, kept in the low register (196-440 Hz) that none of the
    /// other cues use as a pair: front a steady G4, flanks a rising fourth on
    /// the enemy's side of the stereo field, rear a falling C4 -> G3, "no
    /// positionals" a steady C4.
    /// </summary>
    private static (float Note1, float Note2, float Pan) PositionalNotes(PositionalZone zone) => zone switch
    {
        PositionalZone.Front      => (392f, 392f, 0f),
        PositionalZone.FlankLeft  => (330f, 440f, -0.8f),
        PositionalZone.FlankRight => (330f, 440f, 0.8f),
        PositionalZone.Rear       => (262f, 196f, 0f),
        _                         => (262f, 262f, 0f),
    };

    /// <summary>Whether the "Neu" sound files are loaded.</summary>
    public bool SoundFilesAvailable => _sounds.Available;

    /// <summary>
    /// Plays the arrival cue in the CURRENT sound set, as the confirmation of a
    /// sound-set choice in the options menu - the sound itself is the answer.
    /// Uses a quiet floor when the walk cues are muted. Returns false when audio
    /// could not start; the caller must then say the choice in words.
    /// </summary>
    public bool PlaySoundSetPreview()
    {
        if (!GameWindowFocus.IsActive) return false;
        if (!EnsureOutput()) return false;
        var vol = _config.RouteCueVolume > 0f ? _config.RouteCueVolume : 0.35f;
        _provider!.Trigger(vol, 988f, 659f, 0f, Fixed("cue_arrival"));
        return true;
    }

    /// <summary>"Neu" clip per zone: the same steel-tongue family for all four,
    /// carrying the classic pitch gestures; the flank side comes from the pan.</summary>
    private static string PositionalFile(PositionalZone zone) => zone switch
    {
        PositionalZone.Front      => "pos_front",
        PositionalZone.FlankLeft  => "pos_flank",
        PositionalZone.FlankRight => "pos_flank",
        PositionalZone.Rear       => "pos_rear",
        _                         => "pos_none",
    };

    /// <summary>Opens the audio output once and keeps it. Returns false if unavailable.</summary>
    private bool EnsureOutput()
    {
        if (_output != null) return true;
        if (_audioFailed) return false;

        // try-catch: external audio API - the output device can be missing,
        // disabled or claimed exclusively. A missing cue must never disrupt
        // gameplay, so we log once, give up, and stay silent.
        try
        {
            _provider = new CueSampleProvider();
            _output = new WaveOutEvent { DesiredLatency = 80 };
            _output.Init(_provider);
            _output.Play();
            return true;
        }
        catch (Exception ex)
        {
            _audioFailed = true;
            _log.Error(ex, "[Cue] Audio-Ausgabe konnte nicht starten - Ziel-Ton deaktiviert.");
            _output?.Dispose();
            _output = null;
            _provider = null;
            return false;
        }
    }

    public void Dispose()
    {
        try { _output?.Dispose(); }
        catch (Exception ex) { _log.Error(ex, "[Cue] Fehler beim Stoppen der Audio-Ausgabe"); }
        _output = null;
        _provider = null;
    }
}

/// <summary>
/// One cue of the "Neu" sound set: a first clip from the start, and optionally a
/// second clip <see cref="SecondOffset"/> samples later. Each plays at its own
/// rate (1 = as recorded). A class, not a struct, so the playback thread always
/// sees a whole cue: the reference is swapped in one write.
/// </summary>
internal sealed record SampledCue(float[] First, float FirstRate, float[]? Second, float SecondRate, int SecondOffset)
{
    /// <summary>Output samples until both clips have run out.</summary>
    public int TotalSamples => Math.Max(
        (int)Math.Ceiling(First.Length / (double)FirstRate),
        Second == null ? 0 : SecondOffset + (int)Math.Ceiling(Second.Length / (double)SecondRate));
}

/// <summary>
/// Generates one-shot cues on the NAudio playback thread. Outputs silence until
/// <see cref="Trigger"/> or <see cref="Enqueue"/> queues a cue. A classic cue is
/// two struck bell-notes (warm crystalline timbre, exponential ring-out via
/// <see cref="ToneSynth"/>) whose frequencies the caller picks per cue; a cue of
/// the "Neu" set (<see cref="SampledCue"/>) plays its clips instead. The trigger
/// fields are written from the framework thread and read on the audio thread.
/// <see cref="Enqueue"/> plays cues back-to-back when several gauge edges fire
/// in one frame.
/// </summary>
internal sealed class CueSampleProvider : ISampleProvider
{
    private const int Rate = 44100;
    private const int NoteSamples = Rate * 260 / 1000;      // 260 ms slot per note
    private const int TotalSamples = NoteSamples * 2;        // two notes per cue
    private const int AttackSamples = Rate * 4 / 1000;       // 4 ms click-free onset
    private const float DecayTauSamples = Rate * 80 / 1000f; // ~80 ms ring per note

    /// <summary>Length of one note slot - where a sampled pair strikes its second note.</summary>
    public const int NoteSlotSamples = NoteSamples;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);

    private readonly object _gate = new();
    private readonly Queue<(float Volume, float Note1, float Note2, float Pan, SampledCue? Sampled)> _queue = new();

    private volatile float _volume;
    private volatile float _note1 = 988f;
    private volatile float _note2 = 1319f;
    private volatile float _pan;       // -1 = left only, 0 = centre, 1 = right only
    private volatile SampledCue? _sampled;
    private volatile int _total = TotalSamples;
    private volatile int _remaining;   // samples left to play; 0 = silent

    // Bumped by StartCue as its LAST write. The playback thread keeps its own
    // position and resets it when the token changes: computing the position as
    // _total - _remaining could mix the old cue's remainder with the new cue's
    // length while both are being written, and a sampled cue would then miss
    // the exact sample its clip starts on.
    private volatile int _startToken;
    private int _seenToken;
    private int _pos;

    private double _phase;
    private SampleVoice _first;
    private SampleVoice _second;

    /// <summary>Queues a single cue at the given volume (0..1) and note
    /// frequencies, or the clips of <paramref name="sampled"/> when given. Clears
    /// any pending queue and restarts immediately. <paramref name="pan"/> places
    /// the cue in the stereo field (-1 left, 0 centre, 1 right).</summary>
    public void Trigger(float volume, float note1, float note2, float pan = 0f, SampledCue? sampled = null)
    {
        lock (_gate)
        {
            _queue.Clear();
            StartCue(volume, note1, note2, pan, sampled);
        }
    }

    /// <summary>Append a cue. Starts immediately when idle; otherwise plays after
    /// the current cue (and any already queued) finishes.</summary>
    public void Enqueue(float volume, float note1, float note2, float pan = 0f, SampledCue? sampled = null)
    {
        lock (_gate)
        {
            if (_remaining <= 0 && _queue.Count == 0)
            {
                StartCue(volume, note1, note2, pan, sampled);
                return;
            }

            _queue.Enqueue((Math.Clamp(volume, 0f, 1f), note1, note2, pan, sampled));
        }
    }

    private void StartCue(float volume, float note1, float note2, float pan, SampledCue? sampled)
    {
        _volume = Math.Clamp(volume, 0f, 1f);
        _note1 = note1;
        _note2 = note2;
        _pan = Math.Clamp(pan, -1f, 1f);
        _phase = 0;
        _sampled = sampled;
        _total = sampled?.TotalSamples ?? TotalSamples;
        _remaining = _total;
        _startToken++;
    }

    private void TryStartNext()
    {
        lock (_gate)
        {
            if (_remaining > 0) return;
            if (_queue.Count == 0) return;
            var next = _queue.Dequeue();
            StartCue(next.Volume, next.Note1, next.Note2, next.Pan, next.Sampled);
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        var frames = count / 2;
        for (var i = 0; i < frames; i++)
        {
            var sample = 0f;
            if (_remaining <= 0)
                TryStartNext();

            var remaining = _remaining;
            if (remaining > 0)
            {
                var token = _startToken;
                if (token != _seenToken) { _seenToken = token; _pos = 0; }
                var pos = _pos++;
                var sampled = _sampled;
                if (sampled != null)
                {
                    // Both clips are (re)started at their offsets, so a Trigger
                    // that replaces a running cue begins cleanly from its start.
                    if (pos == 0) { _first.Start(sampled.First); _second.Stop(); }
                    if (sampled.Second != null && pos == sampled.SecondOffset) _second.Start(sampled.Second);
                    sample = (_first.Next(sampled.FirstRate) + _second.Next(sampled.SecondRate)) * _volume;
                }
                else
                {
                    var inNote = pos % NoteSamples;
                    // Re-strike at each note boundary. The pluck envelope is 0 at the
                    // strike instant, so resetting the phase here stays click-free.
                    if (inNote == 0) _phase = 0;

                    var freq = pos < NoteSamples ? _note1 : _note2;
                    var env = ToneSynth.PluckEnvelope(inNote, AttackSamples, DecayTauSamples);
                    _phase += 2.0 * Math.PI * freq / Rate;
                    if (_phase > 2.0 * Math.PI) _phase -= 2.0 * Math.PI;
                    sample = ToneSynth.Timbre(_phase, env) * env * _volume;
                }
                _remaining = remaining - 1;
            }

            // Linear pan: the far side fades, the near side stays at full level,
            // so a centred cue (pan 0) is exactly what it was before.
            var pan = _pan;
            buffer[offset + 2 * i]     = sample * (pan > 0f ? 1f - pan : 1f);
            buffer[offset + 2 * i + 1] = sample * (pan < 0f ? 1f + pan : 1f);
        }
        return frames * 2;
    }
}
