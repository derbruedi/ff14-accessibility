using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Data.Files;
using Lumina.Excel.Sheets;

namespace FF14Accessibility.Services;

/// <summary>
/// TEMPORARY - remove after the crossover event "Der Pfad der Flammen" (ends
/// 2026-12-09). The user asked for this automation on 2026-11-27 and said it goes
/// out again when the event is over.
///
/// The telescope ("Snipe") mini-game asks the player to look through a scope and
/// left-click one spot in the picture (system message 2026-11-27 14:10:01: "...
/// indem du mit der linken Maustaste einen einzelnen Bereich auswählst"). That is
/// pure sight. This handler clicks the spot for the player: while the game's
/// <c>Snipe</c> addon is visible, the route preview key (Strg+Numpad5) projects the target's world position to
/// the screen and sends a real left click there. The game still runs its own hit
/// test; the mod only moves the mouse.
///
/// Where the target comes from (all game data, nothing hard-coded):
/// <list type="bullet">
/// <item>Sheet <c>Snipe</c>: each row is one telescope task; <c>SnipeData[].DataEventNPC</c>
/// holds the layout instance ids of its targets. Row 59 is "Suche nach
/// Auffälligkeiten!" with target 10155408.</item>
/// <item>The current zone's <c>planevent.lgb</c>: instance 10155408 is an EventNPC on
/// layer <c>SNP_QST_FesSxt101</c> at (433.20, -64.43, 194.55) in territory 145
/// (offline Lumina dump 2026-11-27).</item>
/// </list>
/// The row is chosen by "has a target in this zone's layout"; if several rows
/// qualify, the objective text shown in the Snipe addons picks one.
///
/// UNVERIFIED AT RUNTIME (first test pending): whether
/// <c>Control.ViewProjectionMatrix</c> (what Dalamud's WorldToScreen uses) is the
/// telescope view, and whether the hit test reads the cursor position. Every press
/// logs the full chain under [Snipe] so the first test settles both.
/// </summary>
public sealed unsafe class SnipeAutoHandler
{
    private readonly IGameGui      _gameGui;
    private readonly IDataManager  _data;
    private readonly IClientState  _clientState;
    private readonly IObjectTable  _objects;
    private readonly TolkService   _tolk;
    private readonly IPluginLog    _log;

    private bool  _wasOpen;
    private int   _nextTarget;
    private uint  _resolvedTerritory;
    private string _resolvedObjective = "";
    private List<(uint InstanceId, Vector3 Position)> _targets = new();

    /// <summary>Creates the handler; it stays idle until the Snipe addon opens.</summary>
    public SnipeAutoHandler(IGameGui gameGui, IDataManager data, IClientState clientState,
        IObjectTable objects, TolkService tolk, IPluginLog log)
    {
        _gameGui     = gameGui;
        _data        = data;
        _clientState = clientState;
        _objects     = objects;
        _tolk        = tolk;
        _log         = log;
    }

    /// <summary>True while the game's telescope view (addon <c>Snipe</c>) is visible.</summary>
    public bool IsOpen
    {
        get
        {
            var ptr = _gameGui.GetAddonByName("Snipe");
            return !ptr.IsNull && ((AtkUnitBase*)(nint)ptr)->IsVisible;
        }
    }

    /// <summary>Per-frame: announces the telescope opening and resets state on close.</summary>
    public void Update()
    {
        var open = IsOpen;
        AdvanceClick();
        if (_steering)
        {
            if (open) SteerStep();
            else StopSteering("Fernrohr geschlossen");
        }
        if (open && _wasOpen) ProbeCameraChange();
        if (open == _wasOpen) return;
        _wasOpen = open;
        _nextTarget = 0;
        _resolvedTerritory = 0;
        _lastProbe = "";
        _log.Info($"[Snipe] Fernrohr {(open ? "offen" : "geschlossen")}.");
        if (open)
        {
            _tolk.Speak(AccessibilityStrings.SnipeOpened);
            ResolveTargets();
            LogCameraState("geoeffnet");
        }
    }

    // ── Camera audit probe (first test 2026-11-27: the Control VP projection put
    // the target 1.5 screen heights below the view and did not move between two
    // readings; unknown which camera follows the telescope). Remove with the class.

    private string _lastProbe = "";
    private DateTime _lastProbeAt;

    /// <summary>Logs the camera state whenever it changed (throttled), so player input in the telescope shows up.</summary>
    private void ProbeCameraChange()
    {
        if ((DateTime.UtcNow - _lastProbeAt).TotalMilliseconds < 400) return;
        var snapshot = CameraSummary(rounded: true);
        if (snapshot == _lastProbe) return;
        _lastProbe = snapshot;
        _lastProbeAt = DateTime.UtcNow;
        LogCameraState("bewegt");
    }

    /// <summary>Both camera layers in one line: game camera (direction, zoom) and scene/render camera (what is drawn).</summary>
    private string CameraSummary(bool rounded)
    {
        var f = rounded ? "F2" : "F3";
        var sb = new System.Text.StringBuilder();
        var gameMgr = FFXIVClientStructs.FFXIV.Client.Game.Control.CameraManager.Instance();
        if (gameMgr != null)
        {
            sb.Append($"spielKam aktiv={gameMgr->ActiveCameraIndex} vorher={gameMgr->PreviousCameraIndex}");
            var cam = gameMgr->GetActiveCamera();
            if (cam != null)
                sb.Append($" dirH={cam->DirH.ToString(f)} dirV={cam->DirV.ToString(f)} dist={cam->Distance.ToString(f)} fov={cam->FoV.ToString(f)} "
                          + $"modus={cam->ControlMode} zoom={cam->ZoomMode}");
            if (gameMgr->Camera != null && gameMgr->Camera != cam)
                sb.Append($" | haupt dirH={gameMgr->Camera->DirH.ToString(f)} dirV={gameMgr->Camera->DirV.ToString(f)} fov={gameMgr->Camera->FoV.ToString(f)}");
        }
        var sceneMgr = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CameraManager.Instance();
        if (sceneMgr != null)
        {
            var sc = sceneMgr->CurrentCamera;
            sb.Append($" | szene idx={sceneMgr->CameraIndex}");
            if (sc != null)
            {
                sb.Append($" pos=({sc->Position.X.ToString(f)},{sc->Position.Y.ToString(f)},{sc->Position.Z.ToString(f)})"
                          + $" blick=({sc->LookAtVector.X.ToString(f)},{sc->LookAtVector.Y.ToString(f)},{sc->LookAtVector.Z.ToString(f)})");
                if (sc->RenderCamera != null) sb.Append($" renderFov={sc->RenderCamera->FoV.ToString(f)}");
            }
        }
        return sb.ToString();
    }

    /// <summary>Logs the camera state plus the target as seen by both projections.</summary>
    private void LogCameraState(string reason)
    {
        var line = $"[Snipe] Kamera ({reason}): {CameraSummary(rounded: false)}";
        if (_targets.Count > 0) line += " | " + DescribeTargetViews(_targets[_nextTarget % _targets.Count].Position);
        _log.Info(line);
    }

    /// <summary>
    /// The target through the Control VP matrix and through the scene camera's own
    /// view x projection, plus the angle between the scene camera's look direction
    /// and the direction to the target.
    /// </summary>
    private static string DescribeTargetViews(Vector3 world)
    {
        var device = Device.Instance();
        if (device == null) return "kein Device";
        var parts = new List<string>();
        if (Project(world, device, out var vp, out var vpFront))
            parts.Add($"controlVP=({vp.X:F0},{vp.Y:F0}) vorne={vpFront}");

        var sceneMgr = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CameraManager.Instance();
        var sc = sceneMgr != null ? sceneMgr->CurrentCamera : null;
        if (sc != null && sc->RenderCamera != null)
        {
            Matrix4x4 view = sc->ViewMatrix;
            Matrix4x4 proj = sc->RenderCamera->ProjectionMatrix;
            var clip = Vector4.Transform(new Vector4(world, 1f), view * proj);
            if (MathF.Abs(clip.W) > float.Epsilon)
            {
                var front = clip.W > 0f;
                clip *= MathF.Abs(1f / clip.W);
                parts.Add($"szeneVP=({0.5f * device->Width * (clip.X + 1f):F0},{0.5f * device->Height * (1f - clip.Y):F0}) vorne={front}");
            }

            var pos = new Vector3(sc->Position.X, sc->Position.Y, sc->Position.Z);
            var look = new Vector3(sc->LookAtVector.X, sc->LookAtVector.Y, sc->LookAtVector.Z) - pos;
            var toTarget = world - pos;
            if (look.LengthSquared() > 1e-6f && toTarget.LengthSquared() > 1e-6f)
            {
                var cos = Vector3.Dot(Vector3.Normalize(look), Vector3.Normalize(toTarget));
                parts.Add($"winkelZumZiel={MathF.Acos(Math.Clamp(cos, -1f, 1f)) * 180f / MathF.PI:F1}° "
                          + $"zielHoehe={MathF.Asin(Math.Clamp(Vector3.Normalize(toTarget).Y, -1f, 1f)) * 180f / MathF.PI:F1}° "
                          + $"blickHoehe={MathF.Asin(Math.Clamp(Vector3.Normalize(look).Y, -1f, 1f)) * 180f / MathF.PI:F1}°");
            }
        }
        return string.Join(" ", parts);
    }

    /// <summary>
    /// Route preview key while the telescope is open: click the next target. Returns false
    /// (key not handled) when the telescope is closed.
    /// </summary>
    public bool TryFire()
    {
        if (!IsOpen) return false;

        // A second press while the scope is turning stops it.
        if (_steering)
        {
            StopSteering("Taste");
            _tolk.SpeakInterrupt(AccessibilityStrings.SnipeSteerStopped);
            return true;
        }

        if (_resolvedTerritory != _clientState.TerritoryType || _targets.Count == 0)
            ResolveTargets();
        if (_targets.Count == 0)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.SnipeNoTarget);
            return true;
        }

        var index = _nextTarget % _targets.Count;
        var (instanceId, world) = _targets[index];
        LogCameraState("taste");

        var device = Device.Instance();
        if (device == null || !Project(world, device, out var screen, out var inFront))
        {
            _log.Warning("[Snipe] Projektion nicht möglich (Device oder Control fehlt).");
            _tolk.SpeakInterrupt(AccessibilityStrings.SnipeClickFailed);
            return true;
        }
        var inView = inFront && screen.X > 0 && screen.X < device->Width && screen.Y > 0 && screen.Y < device->Height;
        _log.Info($"[Snipe] Ziel {index + 1}/{_targets.Count} inst={instanceId} welt=({world.X:F2},{world.Y:F2},{world.Z:F2}) "
                  + $"bild=({screen.X:F1},{screen.Y:F1}) vorne={inFront} imBild={inView} geraet={device->Width}x{device->Height}");
        LogObjectsNear(world);

        if (_clickStage != 0)
        {
            _log.Info("[Snipe] Klick läuft noch, Taste ignoriert.");
            return true;
        }

        if (!InCenter(device, screen, inFront))
        {
            // User wish 2026-12-06: the mod turns the scope itself instead of
            // telling the player which way to turn.
            StartSteering(world);
            return true;
        }

        ClickTarget(device, screen, index);
        return true;
    }

    // Log 2026-12-06: clicks on the target away from the middle of the view
    // reached the game and did nothing. With the target turned to the centre
    // (bild=639,375 of 1280x720), the same mouse click closed the scope 24 ms
    // later and the game reported the objective done. 4 % is a chosen tolerance.
    private static bool InCenter(Device* device, Vector2 screen, bool inFront)
        => inFront
           && MathF.Abs(screen.X - device->Width * 0.5f) < device->Width * 0.04f
           && MathF.Abs(screen.Y - device->Height * 0.5f) < device->Height * 0.04f;

    private void ClickTarget(Device* device, Vector2 screen, int index)
    {
        if (!ClickAt(device, screen))
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.SnipeClickFailed);
            return;
        }
        _nextTarget++;
        _tolk.SpeakInterrupt(AccessibilityStrings.SnipeClicked(index + 1, _targets.Count));
    }

    // ── Auto-aim (user wish 2026-12-06) ─────────────────────────────────────
    //
    // WORKAROUND: the clean path would be to set the scope's direction through
    // the game, but FFXIVClientStructs has no Snipe struct (see game-api.md,
    // "Fernrohr-Minispiel"), so there is nothing to write to. Instead the mod
    // holds the game's own arrow keys, as a player would, and watches the scene
    // camera (whose projection matched the screen in the 2026-12-06 log). Which
    // arrow turns which way is not documented, so each axis is measured on the
    // first press. User approved full automation for this temporary handler.

    private const ushort VkLeft = 0x25, VkUp = 0x26, VkRight = 0x27, VkDown = 0x28;
    private static readonly TimeSpan SteerTimeout   = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CalibrateAfter = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan StuckWindow    = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan SettleTime     = TimeSpan.FromMilliseconds(250);
    private const float MinProgressDeg = 0.3f;

    private bool _steering;
    private Vector3 _steerTarget;
    private DateTime _steerStarted;
    private ushort _heldKey;
    private DateTime _heldSince;
    private float _heldStartAngle;
    private int _heldAxis = -1;          // 0 = yaw, 1 = pitch
    private readonly int[] _axisSign = new int[2];  // +1: "positive" key raises the angle, -1: lowers it, 0: unknown
    private DateTime _progressAt;
    private float _progressError;
    private DateTime _settleUntil;

    private void StartSteering(Vector3 world)
    {
        _steering = true;
        _steerTarget = world;
        _steerStarted = DateTime.UtcNow;
        _settleUntil = default;
        _axisSign[0] = _axisSign[1] = 0;
        _progressAt = default;
        _log.Info("[Snipe] Automatisches Ausrichten gestartet.");
        _tolk.SpeakInterrupt(AccessibilityStrings.SnipeSteering);
    }

    private void StopSteering(string reason)
    {
        ReleaseKey();
        if (_steering) _log.Info($"[Snipe] Ausrichten beendet: {reason}.");
        _steering = false;
        _heldAxis = -1;
    }

    /// <summary>Releases a held arrow key. Safe to call at any time (also on plugin unload).</summary>
    public void ReleaseKeys() => StopSteering("Plugin beendet");

    private void SteerStep()
    {
        var now = DateTime.UtcNow;
        if (now - _steerStarted > SteerTimeout)
        {
            StopSteering("Zeit abgelaufen");
            _tolk.SpeakInterrupt(AccessibilityStrings.SnipeSteerTimeout);
            return;
        }

        // Ctrl from the Ctrl+Numpad5 press may still be down; Ctrl+arrow could be
        // another game binding. Wait until all modifiers are up.
        if (ModifierDown()) { ReleaseKey(); return; }

        var device = Device.Instance();
        var sceneMgr = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CameraManager.Instance();
        var sc = sceneMgr != null ? sceneMgr->CurrentCamera : null;
        if (device == null || sc == null || !Project(_steerTarget, device, out var screen, out var inFront))
        {
            StopSteering("keine Kamera");
            _tolk.SpeakInterrupt(AccessibilityStrings.SnipeClickFailed);
            return;
        }

        if (InCenter(device, screen, inFront))
        {
            ReleaseKey();
            if (_settleUntil == default) { _settleUntil = now + SettleTime; return; }
            if (now < _settleUntil) return;
            _log.Info($"[Snipe] Ausgerichtet nach {(now - _steerStarted).TotalSeconds:F1} s, bild=({screen.X:F0},{screen.Y:F0}).");
            _steering = false;
            ClickTarget(device, screen, _nextTarget % Math.Max(1, _targets.Count));
            return;
        }
        _settleUntil = default;

        var pos = new Vector3(sc->Position.X, sc->Position.Y, sc->Position.Z);
        var look = new Vector3(sc->LookAtVector.X, sc->LookAtVector.Y, sc->LookAtVector.Z) - pos;
        var to = _steerTarget - pos;
        if (look.LengthSquared() < 1e-6f || to.LengthSquared() < 1e-6f) return;
        var (lookYaw, lookPitch) = Angles(look);
        var (toYaw, toPitch) = Angles(to);
        var yawErr = WrapDeg(toYaw - lookYaw);
        var pitchErr = toPitch - lookPitch;

        // Turn the axis with the larger error first; small leftovers follow.
        var axis = MathF.Abs(yawErr) >= MathF.Abs(pitchErr) ? 0 : 1;
        var error = axis == 0 ? yawErr : pitchErr;
        var current = axis == 0 ? lookYaw : lookPitch;

        // Stuck: no progress on the total error for a while (scope limit or keys
        // that do not move the scope).
        var total = MathF.Abs(yawErr) + MathF.Abs(pitchErr);
        if (_progressAt == default || total < _progressError - MinProgressDeg)
        {
            _progressAt = now;
            _progressError = total;
        }
        else if (now - _progressAt > StuckWindow)
        {
            _log.Info($"[Snipe] Kein Fortschritt: gierFehler={yawErr:F1}° neigFehler={pitchErr:F1}° vorzeichen=({_axisSign[0]},{_axisSign[1]}).");
            StopSteering("festgefahren");
            // Direction words from the screen projection, as the old hint did.
            var h = !inFront ? 0 : screen.X < 0 ? -1 : screen.X > device->Width ? 1 : 0;
            var v = !inFront ? 0 : screen.Y < 0 ? -1 : screen.Y > device->Height ? 1 : 0;
            _tolk.SpeakInterrupt(AccessibilityStrings.SnipeSteerStuck(
                AccessibilityStrings.SnipeDirection(!inFront, h, v), (int)MathF.Round(MathF.Max(MathF.Abs(yawErr), MathF.Abs(pitchErr)))));
            return;
        }

        // Calibrate the axis being held: after a short hold, the measured change
        // tells which way the "positive" key turns.
        if (_heldAxis == axis && _heldKey != 0 && _axisSign[axis] == 0 && now - _heldSince > CalibrateAfter)
        {
            var delta = axis == 0 ? WrapDeg(current - _heldStartAngle) : current - _heldStartAngle;
            if (MathF.Abs(delta) > MinProgressDeg)
            {
                var pressedPositive = _heldKey == PositiveKey(axis);
                _axisSign[axis] = (delta > 0) == pressedPositive ? 1 : -1;
                _log.Info($"[Snipe] Achse {(axis == 0 ? "seitlich" : "hoch/runter")} gemessen: Taste 0x{_heldKey:X2} änderte um {delta:F2}°, vorzeichen={_axisSign[axis]}.");
            }
        }

        var wantIncrease = error > 0;
        var sign = _axisSign[axis] == 0 ? 1 : _axisSign[axis];   // unknown: try the positive key first
        var key = (wantIncrease == (sign > 0)) ? PositiveKey(axis) : NegativeKey(axis);
        if (key != _heldKey) PressKey(key, axis, current);
    }

    // Guesses only for the first try; the measurement above corrects them.
    private static ushort PositiveKey(int axis) => axis == 0 ? VkLeft : VkUp;
    private static ushort NegativeKey(int axis) => axis == 0 ? VkRight : VkDown;

    /// <summary>Yaw (degrees, atan2(x, z)) and pitch (degrees, up positive) of a direction.</summary>
    private static (float Yaw, float Pitch) Angles(Vector3 dir)
    {
        var n = Vector3.Normalize(dir);
        return (MathF.Atan2(n.X, n.Z) * 180f / MathF.PI, MathF.Asin(Math.Clamp(n.Y, -1f, 1f)) * 180f / MathF.PI);
    }

    private static float WrapDeg(float a)
    {
        while (a > 180f) a -= 360f;
        while (a < -180f) a += 360f;
        return a;
    }

    private void PressKey(ushort vk, int axis, float currentAngle)
    {
        ReleaseKey();
        if (!SendKey(vk, down: true)) return;
        _heldKey = vk;
        _heldAxis = axis;
        _heldSince = DateTime.UtcNow;
        _heldStartAngle = currentAngle;
        _log.Info($"[Snipe] Taste 0x{vk:X2} gedrückt (Achse {(axis == 0 ? "seitlich" : "hoch/runter")}).");
    }

    private void ReleaseKey()
    {
        if (_heldKey == 0) return;
        SendKey(_heldKey, down: false);
        _heldKey = 0;
    }

    private bool SendKey(ushort vk, bool down)
    {
        var input = new KEYINPUT_WRAPPER
        {
            type = INPUT_KEYBOARD,
            ki = new KEYBDINPUT
            {
                wVk = vk,
                wScan = (ushort)MapVirtualKey(vk, MAPVK_VK_TO_VSC),
                dwFlags = KEYEVENTF_EXTENDEDKEY | (down ? 0u : KEYEVENTF_KEYUP),
            },
        };
        var sent = SendInput(1, new[] { input }, Marshal.SizeOf<KEYINPUT_WRAPPER>());
        if (sent != 1)
        {
            _log.Warning($"[Snipe] SendInput Taste 0x{vk:X2} {(down ? "runter" : "hoch")} fehlgeschlagen, Fehler {Marshal.GetLastWin32Error()}.");
            return false;
        }
        return true;
    }

    private static bool ModifierDown()
        => (GetAsyncKeyState(0x11) & 0x8000) != 0 || (GetAsyncKeyState(0x10) & 0x8000) != 0
           || (GetAsyncKeyState(0x12) & 0x8000) != 0;

    /// <summary>
    /// World position to the game's render surface (origin top-left, Device
    /// Width x Height). Same math as Dalamud's <c>GameGui.WorldToScreen</c>
    /// (ilspycmd 2026-11-27: <c>Control.Instance()->ViewProjectionMatrix</c>, then
    /// perspective divide), minus its ImGui viewport offset, which this project
    /// cannot reference and which the click needs removed anyway.
    /// </summary>
    private static bool Project(Vector3 world, Device* device, out Vector2 screen, out bool inFront)
    {
        screen = default;
        inFront = false;
        var control = FFXIVClientStructs.FFXIV.Client.Game.Control.Control.Instance();
        if (control == null) return false;

        var clip = Vector4.Transform(new Vector4(world, 1f), control->ViewProjectionMatrix);
        if (MathF.Abs(clip.W) < float.Epsilon) return false;
        inFront = clip.W > 0f;
        clip *= MathF.Abs(1f / clip.W);
        screen = new Vector2(0.5f * device->Width * (clip.X + 1f), 0.5f * device->Height * (1f - clip.Y));
        return true;
    }

    /// <summary>
    /// Maps a position in the game's render surface (Device Width x Height, origin
    /// top-left) to desktop coordinates of the game window and sends one left click.
    /// Scales by client-rect / render size in case the two differ.
    /// </summary>
    private bool ClickAt(Device* device, Vector2 renderPos)
    {
        var hwnd = (nint)device->hWnd;
        if (hwnd == 0 || !GetClientRect(hwnd, out var rect) || device->Width == 0 || device->Height == 0)
        {
            _log.Warning($"[Snipe] Kein Fensterrechteck (hwnd=0x{hwnd:X}).");
            return false;
        }

        var sx = (rect.Right - rect.Left) / (float)device->Width;
        var sy = (rect.Bottom - rect.Top) / (float)device->Height;
        var pt = new POINT { X = (int)MathF.Round(renderPos.X * sx), Y = (int)MathF.Round(renderPos.Y * sy) };
        var client = pt;
        if (!ClientToScreen(hwnd, ref pt))
        {
            _log.Warning("[Snipe] ClientToScreen fehlgeschlagen.");
            return false;
        }

        if (!SetCursorPos(pt.X, pt.Y))
        {
            _log.Warning($"[Snipe] SetCursorPos({pt.X},{pt.Y}) fehlgeschlagen, Fehler {Marshal.GetLastWin32Error()}.");
            return false;
        }

        _log.Info($"[Snipe] Maus gesetzt: client=({client.X},{client.Y}) desktop=({pt.X},{pt.Y}) "
                  + $"clientRect={rect.Right - rect.Left}x{rect.Bottom - rect.Top} skala=({sx:F3},{sy:F3}), Klick in {HoverFrames} Bildern.");
        _clickStage = HoverFrames;
        return true;
    }

    // WORKAROUND (user-approved 2026-11-27): the first build sent cursor move and
    // button press in the same instant; the game played its click sound but never
    // registered the target. No source tells when the Snipe hit test samples the
    // cursor (FFXIVClientStructs has no Snipe struct), so the click is split like
    // a human's: move, let a few frames render with the cursor on the target,
    // then press, then release one frame later. Hypothesis, not verified.
    private const int HoverFrames = 3;
    private int _clickStage;   // >1: frames left to hover, 1: press now, 0: idle, -1: release now

    /// <summary>Advances a pending click by one frame. Called from <see cref="Update"/>.</summary>
    private void AdvanceClick()
    {
        if (_clickStage == 0) return;
        if (_clickStage > 1) { _clickStage--; return; }

        var press = _clickStage == 1;
        var inputs = new INPUT[1];
        inputs[0].type = INPUT_MOUSE;
        inputs[0].mi.dwFlags = press ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP;
        var sent = SendInput(1, inputs, Marshal.SizeOf<INPUT>());
        GetCursorPos(out var now);
        _log.Info($"[Snipe] Maustaste {(press ? "runter" : "hoch")} bei desktop=({now.X},{now.Y}) gesendet={sent}/1");
        if (sent != 1)
            _log.Warning($"[Snipe] SendInput fehlgeschlagen, Fehler {Marshal.GetLastWin32Error()}.");
        _clickStage = press ? -1 : 0;
    }

    /// <summary>
    /// Finds the active Snipe row's targets in the current zone's planevent.lgb.
    /// Static game data, so the result is kept until the zone changes or the
    /// telescope closes.
    /// </summary>
    private void ResolveTargets()
    {
        _targets = new();
        _resolvedTerritory = _clientState.TerritoryType;

        var territory = _data.GetExcelSheet<TerritoryType>().GetRowOrDefault(_resolvedTerritory);
        var bg = territory?.Bg.ExtractText() ?? "";
        var cut = bg.IndexOf("/level/", StringComparison.Ordinal);
        if (cut < 0)
        {
            _log.Warning($"[Snipe] Gebiet {_resolvedTerritory}: kein Level-Pfad (Bg='{bg}').");
            return;
        }

        var lgbPath = $"bg/{bg[..cut]}/level/planevent.lgb";
        var lgb = _data.GetFile<LgbFile>(lgbPath);
        if (lgb == null)
        {
            _log.Warning($"[Snipe] {lgbPath} nicht lesbar.");
            return;
        }

        var layout = new Dictionary<uint, Vector3>();
        foreach (var layer in lgb.Layers)
            foreach (var obj in layer.InstanceObjects)
            {
                var t = obj.Transform.Translation;
                layout[obj.InstanceId] = new Vector3(t.X, t.Y, t.Z);
            }

        var candidates = new List<(uint RowId, string Objective, List<(uint, Vector3)> Targets)>();
        foreach (var row in _data.GetExcelSheet<Snipe>())
        {
            var found = new List<(uint, Vector3)>();
            foreach (var data in row.SnipeData)
                if (data.DataEventNPC != 0 && layout.TryGetValue(data.DataEventNPC, out var pos))
                    found.Add((data.DataEventNPC, pos));
            if (found.Count > 0) candidates.Add((row.RowId, row.Objective0.ExtractText(), found));
        }

        _log.Info($"[Snipe] Gebiet {_resolvedTerritory} ({lgbPath}): Kandidaten "
                  + string.Join(" | ", candidates.Select(c => $"#{c.RowId} '{c.Objective}' ziele={c.Targets.Count}")));

        if (candidates.Count > 1)
        {
            var shown = ReadSnipeAddonTexts();
            _log.Info($"[Snipe] Fenstertexte: {string.Join(" | ", shown)}");
            var matching = candidates.Where(c => c.Objective.Length > 0 && shown.Any(s => s.Contains(c.Objective))).ToList();
            if (matching.Count != 1)
            {
                _log.Warning($"[Snipe] Aufgabe nicht eindeutig ({matching.Count} Treffer über den Fenstertext).");
                return;
            }
            candidates = matching;
        }

        if (candidates.Count == 1)
        {
            _resolvedObjective = candidates[0].Objective;
            _targets = candidates[0].Targets;
            _log.Info($"[Snipe] Aktiv: #{candidates[0].RowId} '{_resolvedObjective}', {_targets.Count} Ziel(e).");
            ProbeSnipeRow(candidates[0].RowId, bg[..cut]);
        }
    }

    /// <summary>
    /// Audit probe (2026-12-06): clicks on the layout point of the DataEventNPC
    /// reached the game but triggered nothing. Dumps every field of the active
    /// Snipe row and finds each non-zero id in all of the zone's layout files,
    /// so the log shows whether the real hit target is another instance
    /// (e.g. LGBTargetMarker). Remove with the class.
    /// </summary>
    private void ProbeSnipeRow(uint rowId, string bgBase)
    {
        try
        {
            var row = _data.GetExcelSheet<Snipe>().GetRow(rowId);
            var ids = new HashSet<uint>();
            var fields = new List<string>();
            foreach (var prop in typeof(Snipe).GetProperties())
            {
                var value = prop.GetValue(row);
                if (value is System.Collections.IEnumerable list && value is not string)
                {
                    var index = 0;
                    foreach (var entry in list)
                    {
                        if (entry is Lumina.Text.ReadOnly.ReadOnlySeString text)
                        {
                            fields.Add($"{prop.Name}[{index++}]='{text.ExtractText()}'");
                            continue;
                        }
                        var parts = entry.GetType().GetProperties()
                            .Select(p => $"{p.Name}={FormatValue(p.GetValue(entry), ids)}");
                        fields.Add($"{prop.Name}[{index++}]{{{string.Join(", ", parts)}}}");
                    }
                }
                else fields.Add($"{prop.Name}={FormatValue(value, ids)}");
            }
            _log.Info($"[Snipe] Zeile #{rowId}: {string.Join(" | ", fields)}");

            foreach (var file in new[] { "planevent", "planmap", "planlive", "planner", "bg", "sound", "vfx" })
            {
                var lgb = _data.GetFile<LgbFile>($"bg/{bgBase}/level/{file}.lgb");
                if (lgb == null) continue;
                foreach (var layer in lgb.Layers)
                    foreach (var obj in layer.InstanceObjects)
                    {
                        if (!ids.Contains(obj.InstanceId)) continue;
                        var t = obj.Transform.Translation;
                        var sc = obj.Transform.Scale;
                        _log.Info($"[Snipe] Layout-Treffer id={obj.InstanceId} datei={file}.lgb ebene='{layer.Name}' "
                                  + $"art={obj.AssetType} name='{obj.Name}' pos=({t.X:F2},{t.Y:F2},{t.Z:F2}) "
                                  + $"skala=({sc.X:F2},{sc.Y:F2},{sc.Z:F2}) objekt={obj.Object}");
                    }
            }
        }
        catch (Exception ex)
        {
            // Reflection over a Lumina row plus file reads: log, never break the scope handling.
            _log.Error($"[Snipe] Zeilen-Probe fehlgeschlagen: {ex.Message}");
        }
    }

    private static string FormatValue(object? value, HashSet<uint> ids)
    {
        switch (value)
        {
            case null: return "null";
            case uint u: if (u > 1000) ids.Add(u); return u.ToString();
            case int i: if (i > 1000) ids.Add((uint)i); return i.ToString();
            case Lumina.Text.ReadOnly.ReadOnlySeString s: return $"'{s.ExtractText()}'";
        }
        // RowRef<T>: show its RowId.
        var rowIdProp = value.GetType().GetProperty("RowId");
        if (rowIdProp?.GetValue(value) is uint rid)
        {
            if (rid > 1000) ids.Add(rid);
            return $"#{rid}";
        }
        return value.ToString() ?? "";
    }

    /// <summary>All text nodes of the Snipe addons, to tell apart several telescope tasks in one zone.</summary>
    private List<string> ReadSnipeAddonTexts()
    {
        var texts = new List<string>();
        foreach (var name in new[] { "SnipeTitle", "SnipeTodo", "Snipe" })
        {
            var ptr = _gameGui.GetAddonByName(name);
            if (ptr.IsNull) continue;
            var addon = (AtkUnitBase*)(nint)ptr;
            for (var i = 0; i < addon->UldManager.NodeListCount; i++)
            {
                var node = addon->UldManager.NodeList[i];
                if (node == null || node->Type != NodeType.Text) continue;
                var text = ((AtkTextNode*)node)->NodeText.ToString();
                if (!string.IsNullOrWhiteSpace(text)) texts.Add(text);
            }
        }
        return texts;
    }

    /// <summary>Probe for the first test: what game objects exist near the layout point.</summary>
    private void LogObjectsNear(Vector3 world)
    {
        var near = _objects
            .Where(o => Vector3.Distance(o.Position, world) < 15f)
            .Select(o => $"'{o.Name}' art={o.ObjectKind} dataId={o.BaseId} pos=({o.Position.X:F1},{o.Position.Y:F1},{o.Position.Z:F1}) "
                         + $"radius={o.HitboxRadius:F1} sichtbar={o.IsTargetable}")
            .ToList();
        _log.Info($"[Snipe] Objekte bis 15 m am Ziel: {(near.Count == 0 ? "keine" : string.Join(" | ", near))}");
    }

    // ── Win32 ──────────────────────────────────────────────────────────────

    private const uint INPUT_MOUSE          = 0;
    private const uint INPUT_KEYBOARD       = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP      = 0x0002;
    private const uint MAPVK_VK_TO_VSC      = 0;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP   = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public nint dwExtraInfo;
    }

    // INPUT is a union of MOUSEINPUT / KEYBDINPUT / HARDWAREINPUT; MOUSEINPUT is
    // the largest member, so this layout has the correct size on x64.
    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public nint dwExtraInfo;
    }

    // Same size as INPUT (the union is as large as MOUSEINPUT), keyboard member at offset 8.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct KEYINPUT_WRAPPER
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public KEYBDINPUT ki;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, KEYINPUT_WRAPPER[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetClientRect(nint hWnd, out RECT rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ClientToScreen(nint hWnd, ref POINT point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);
}
