"""Builds the genny batch for the mod's "Neu" sound set and renders it.

Every sound the mod plays except speech gets its OWN instrument here, so no two
cues share a timbre (user request 2026-11-28: "damit sie nicht alle gleich
klingen"). Before this set, every cue was the same synthesized bell
(ToneSynth) at a different pitch.

Two kinds of files:
  * FIXED   - a finished gesture (one or two notes, a click, a whoosh). The mod
              plays it as it is, only volume and stereo position change.
  * PITCHED - one struck note at a known reference pitch. The mod re-pitches it
              at runtime (playback rate = wanted Hz / reference Hz), because the
              pitch itself carries information there (beacon direction, gauge
              ladder, HP/MP glide). The reference pitches below MUST match the
              tables in FF14Accessibility/Services/GennySounds.cs.

Usage (from the repo root, genny installed in tools/_genny_venv):
    tools/_genny_venv/Scripts/python.exe tools/genny-sounds/build_sounds.py
Writes tools/genny-sounds/sounds.json and renders into
FF14Accessibility/assets/sounds/.
"""

import json
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
OUT_REL = "FF14Accessibility/assets/sounds"   # relative: sounds.json is committed
OUT_DIR = ROOT / OUT_REL
SPEC = Path(__file__).with_name("sounds.json")
GENNY = ROOT / "tools" / "_genny_venv" / "Scripts" / "genny.exe"

# A short room, the same for every tonal cue: enough to round the attack, too
# little to smear a cue into the next one.
ROOM = {"type": "reverb", "mix": 0.12, "size": 0.3}


def mono(fx):
    """Reverb makes stereo; the mod pans every cue itself, so fold it back."""
    return fx + [{"type": "mono"}]


def struck(out, inst, hz, dur=0.12, vel=0.8, length=0.6, params=None):
    """One note at a reference pitch, cut to `length` seconds with a fade."""
    layer = {"type": "synth", "inst": inst, "notes": f"{hz}hz", "dur": dur, "vel": vel}
    if params:
        layer["params"] = params
    return {
        "out": out,
        "duration": length,
        "layers": [layer],
        "fx": mono([ROOM, {"type": "fade", "out": 0.06}]),
    }


def gesture(out, inst, steps, length=0.7, params=None):
    """A short melodic gesture (two notes), played as it is."""
    layer = {"type": "seq", "inst": inst, "steps": steps}
    if params:
        layer["params"] = params
    return {
        "out": out,
        "duration": length,
        "layers": [layer],
        "fx": mono([ROOM, {"type": "fade", "out": 0.06}]),
    }


def sustained_loop(out, inst, hz, fx=None, seconds=3.0):
    """A held note made seamlessly loopable (AoE alarm)."""
    return {
        "out": out,
        "duration": seconds,
        "loop": 0.25,
        "layers": [{"type": "synth", "inst": inst, "notes": f"{hz}hz", "dur": seconds + 0.6, "vel": 0.7}],
        "fx": mono(fx or []),
    }


sounds = []

# ── Beacon: one instrument per target kind, struck at the kind's base pitch ──
# (BeaconService.VoiceFor). The mod lowers it up to half an octave for "behind".
BEACON = [
    ("beacon_escape", "timpani", 247),
    ("beacon_enemy", "muted_guitar", 330),
    ("beacon_duty", "harpsichord", 392),
    ("beacon_transition", "steel_drum", 440),
    ("beacon_npc", "guitar", 494),
    ("beacon_quest", "vibraphone", 523),
    ("beacon_object", "kalimba", 587),
    ("beacon_gathering", "marimba", 659),
    ("beacon_aetheryte", "glass", 784),
]
for name, inst, hz in BEACON:
    sounds.append(struck(f"{name}.wav", inst, hz, length=0.55))

# ── Walk and movement cues: finished gestures ──
sounds += [
    # Waypoint reached: one clear high note (was 1175 Hz steady).
    gesture("cue_waypoint.wav", "glockenspiel", "D6:0.2@0.6", length=0.5),
    # Final arrival: falling pair (was 988 -> 659 Hz).
    gesture("cue_arrival.wav", "celesta", "B5:0.16 E5:0.4", length=0.8),
    # Ability ready: rising pair (was 784 -> 1047 Hz).
    gesture("cue_skill_ready.wav", "bell", "G5:0.12 C6:0.3", length=0.7, params={"bright": 0.6}),
    # Beacon locked on: a mechanical "ka-chak" - it snaps into place.
    {"out": "cue_aligned.wav", "layers": [{"type": "sfx", "kind": "solenoid",
     "params": {"size": 0.15, "metal": 0.4, "thump": 0.3, "bounce": 0.5}}], "fx": [{"type": "mono"}]},
    # Bumped into something: dull wooden box thud.
    {"out": "cue_bump.wav", "layers": [{"type": "drum", "kind": "cajon", "params": {"stroke": "bass"}}],
     "fx": [{"type": "mono"}]},
    # Step up ahead: short rising jump sweep.
    {"out": "cue_jump_ahead.wav", "layers": [{"type": "sfx", "kind": "jump",
     "params": {"start": 350, "end": 800, "dur": 0.16}}], "fx": [{"type": "lowpass", "cutoff": 3000}, {"type": "mono"}]},
    # Drop ahead: falling air whoosh.
    {"out": "cue_drop_ahead.wav", "layers": [{"type": "sfx", "kind": "whoosh",
     "params": {"dur": 0.35, "low": 250, "high": 2500, "direction": "down"}}], "fx": [{"type": "mono"}]},
]

# ── Position relative to the enemy: one family (steel tongue drum), the old
# pitch gestures kept so the mapping stays learnable. Stereo side at runtime. ──
sounds += [
    gesture("pos_front.wav", "steel_tongue", "G4:0.3", length=0.6),
    gesture("pos_flank.wav", "steel_tongue", "E4:0.13 A4:0.3", length=0.7),
    gesture("pos_rear.wav", "steel_tongue", "C4:0.13 G3:0.3", length=0.7),
    gesture("pos_none.wav", "steel_tongue", "C4:0.3@0.6", length=0.6),
]

# ── Job gauge ready: one instrument per role, re-pitched along the ladder
# (GaugeReadyCues, C5..F6, plus the 1.25x fallback above the ladder top, so
# up to about A6). Four reference notes keep every re-pitch within half an
# octave. ──
GAUGE_ROLES = [("tank", "pizzicato"), ("melee", "koto"), ("caster", "music_box"), ("healer", "harp")]
GAUGE_REFS = [523.25, 739.99, 1046.5, 1396.91]
for role, inst in GAUGE_ROLES:
    for hz in GAUGE_REFS:
        sounds.append(struck(f"gauge_{role}_{int(round(hz))}.wav", inst, hz, length=0.45, vel=0.75))

# ── HP / MP: one struck note each at the old base pitch; the mod glides it and
# adds the critical-HP pulse at runtime. ──
sounds += [
    struck("vital_hp.wav", "ocarina", 1046, dur=0.14, vel=0.7, length=0.3),
    struck("vital_mp.wav", "fm_epiano", 494, dur=0.14, vel=0.7, length=0.3),
]

# ── AoE alarm: one seamless loop per selectable tone (AoeWarnTones.VoiceFor). ──
sounds += [
    sustained_loop("aoe_bright.wav", "organ", 660),
    sustained_loop("aoe_soft.wav", "warm_pad", 300),
    sustained_loop("aoe_deep.wav", "cello", 120),
    sustained_loop("aoe_wave.wav", "choir", 300, fx=[{"type": "tremolo", "rate": 2.0, "depth": 0.5}]),
]

batch = {
    "out_dir": OUT_REL,
    "sr": 44100,
    "normalize": -3.0,
    "sounds": sounds,
}

# Every file is brought to the same perceived loudness. Peak normalisation alone
# left a 16 dB spread (genny info, 2026-11-28: the jump sweep at -5.7, the
# locking click at -21.6) - the mod's volume sliders would then mean something
# different for every cue. Short transients cannot reach the target by gain
# alone without clipping, so a limiter catches their peak.
TARGET_LOUDNESS = -14.0
MAX_BOOST_DB = 12.0


def level(path):
    info = json.loads(subprocess.run([str(GENNY), "info", str(path), "--json"],
                                     capture_output=True, text=True, check=True).stdout)[0]
    gain = min(TARGET_LOUDNESS - info["loudness"], MAX_BOOST_DB)
    tmp = path.with_suffix(".tmp.wav")
    subprocess.run([str(GENNY), "fx", str(path), "--fx", f"gain:db={gain:.2f}",
                    "--fx", "limiter:ceiling=-1", "-o", str(tmp)], check=True, capture_output=True)
    tmp.replace(path)
    print(f"{path.name}: {info['loudness']:.1f} -> gain {gain:+.1f} dB")


SPEC.write_text(json.dumps(batch, indent=2), encoding="utf-8")
OUT_DIR.mkdir(parents=True, exist_ok=True)
result = subprocess.run([str(GENNY), "render", str(SPEC), "--quiet", "--strict"], cwd=ROOT)
if result.returncode != 0:
    sys.exit(result.returncode)
for sound in sounds:
    level(OUT_DIR / sound["out"])
