#if DEBUG
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace FF14Accessibility.Services;

/// <summary>
/// Debug-Sonde: wo springt der Spieler ab, wo landet er?
///
/// <para>
/// ANLASS (2026-11-28, Wallende Nebel, Müßig-Mogry): die Fläche des NPCs hängt
/// nur über einen Absatz nach OBEN am Hauptgelände (navmeshgaps: 1,25 m quer,
/// +2,25 m, oder 1,77 m quer, +0,5 m). Geradeaus laufen scheiterte an beiden
/// Stellen; der Spieler kam von Hand mit einem Sprung hoch. Für eine Brücke
/// mit Sprung braucht es Absprung- und Landepunkt - gemessen, nicht geraten.
/// </para>
///
/// <para>
/// OFFEN UND HIER GEMESSEN: Dalamud kennt <c>ConditionFlag.Jumping</c> und
/// <c>Jumping61</c>, beide mit derselben Beschreibung. Welcher von beiden bei
/// einem gewöhnlichen Sprung zu Fuß gesetzt wird, steht in keiner Quelle -
/// darum werden beide einzeln protokolliert.
/// </para>
///
/// <para>
/// Läuft immer mit, ohne Befehl: der Absprung ist das Ereignis. Absprungpunkt
/// ist die letzte Position VOR dem ersten Sprung-Zustand (die Figur steht da
/// noch auf dem Boden). Nur Log, keine Ansage. Nach Abschluss des Features
/// löschen (Konvention, siehe die übrigen Sonden).
/// </para>
/// </summary>
public sealed class JumpProbe
{
    private readonly IObjectTable _objectTable;
    private readonly IClientState _clientState;
    private readonly ICondition _condition;
    private readonly IPluginLog _log;

    private bool _wasJumping;
    private bool _wasJumping61;
    private bool _airborne;
    private Vector3 _lastGrounded;
    private float _lastGroundedRotation;
    private bool _haveGrounded;
    private float _peakY;
    private DateTime _takeOffAt;

    /// <summary>Creates the probe; it starts measuring on the first frame.</summary>
    public JumpProbe(IObjectTable objectTable, IClientState clientState, ICondition condition, IPluginLog log)
    {
        _objectTable = objectTable;
        _clientState = clientState;
        _condition = condition;
        _log = log;
    }

    /// <summary>Call once per frame. Logs every edge of either jump flag plus
    /// take-off, peak and landing positions.</summary>
    public void Update()
    {
        var player = _objectTable.LocalPlayer;
        if (player == null) return;

        var jumping = _condition[ConditionFlag.Jumping];
        var jumping61 = _condition[ConditionFlag.Jumping61];
        var pos = player.Position;

        if (jumping != _wasJumping || jumping61 != _wasJumping61)
        {
            _log.Info($"[Sprungsonde] Jumping={jumping} Jumping61={jumping61} " +
                      $"pos=({pos.X:F2}|{pos.Y:F2}|{pos.Z:F2}) rot={player.Rotation:F3} " +
                      $"gebiet={_clientState.TerritoryType}");
            _wasJumping = jumping;
            _wasJumping61 = jumping61;
        }

        var inAir = jumping || jumping61;
        if (inAir && !_airborne)
        {
            _airborne = true;
            _takeOffAt = DateTime.UtcNow;
            _peakY = pos.Y;
            if (_haveGrounded)
                _log.Info($"[Sprungsonde] Absprung von ({_lastGrounded.X:F2}|{_lastGrounded.Y:F2}|{_lastGrounded.Z:F2}) " +
                          $"rot={_lastGroundedRotation:F3}");
        }
        else if (inAir)
        {
            if (pos.Y > _peakY) _peakY = pos.Y;
        }
        else if (_airborne)
        {
            _airborne = false;
            var rise = pos.Y - _lastGrounded.Y;
            var across = new Vector2(pos.X - _lastGrounded.X, pos.Z - _lastGrounded.Z).Length();
            _log.Info($"[Sprungsonde] Landung bei ({pos.X:F2}|{pos.Y:F2}|{pos.Z:F2}) rot={player.Rotation:F3}, " +
                      $"{across:F2} m quer, {rise:+0.00;-0.00} m Hoehe, Scheitel {_peakY - _lastGrounded.Y:F2} m, " +
                      $"{(DateTime.UtcNow - _takeOffAt).TotalSeconds:F2} s in der Luft");
        }

        if (!inAir)
        {
            _lastGrounded = pos;
            _lastGroundedRotation = player.Rotation;
            _haveGrounded = true;
        }
    }
}
#endif
