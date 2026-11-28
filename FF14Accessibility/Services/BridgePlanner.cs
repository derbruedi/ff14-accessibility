using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;

namespace FF14Accessibility.Services;

/// <summary>
/// Finds a chain of measured crossings (<see cref="MeshBridgeService"/>) that
/// takes the player from the surface they stand on to the destination's surface:
/// onto a ledge, off it again, or through several gaps in a row.
///
/// <para>
/// WHY ASK VNAVMESH INSTEAD OF COMPARING DISTANCES. The first bridge stage
/// matched a crossing when the destination lay within a radius behind it. That
/// cannot leave a ledge (the destination is far away), cannot chain, and it
/// cannot tell the two sides of a cliff apart. The only honest answer to "are
/// these two points on connected ground" is a path query: Recast's FindPath has
/// no node limit and returns a PARTIAL path exactly when no connection exists
/// (ilspycmd 2026-11-28, see AutoWalkService.HandleUnbridgedShortPath). The
/// seed-based <c>Query.Mesh.NearestPointReachable</c> was tried as the test and
/// is wrong for it: it answers "reachable from vnavmesh's seeds", so on a ledge
/// it calls a target next to the player unreachable (log 2026-11-28 11:05:33).
/// </para>
///
/// <para>
/// Breadth-first over legs, so the chain with the fewest crossings wins. Each
/// "connected?" is one <c>Nav.Pathfind</c> query, polled per frame through
/// <see cref="Step"/> - the planner never blocks the framework thread.
/// </para>
/// </summary>
internal sealed class BridgePlanner
{
    /// <summary>More crossings than this in one walk is not a plan anyone measured.</summary>
    private const int MaxLegs = 4;

    /// <summary>Planning longer than this means vnavmesh is busy or stuck; give up
    /// honestly rather than leave the walk hanging.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly NavmeshIpc _nav;
    private readonly IReadOnlyList<BridgeLeg> _legs;
    private readonly Vector3 _start;
    private readonly Vector3 _goal;
    private readonly float _goalSlack;
    private readonly float _entrySlack;
    private readonly IPluginLog _log;
    private readonly IEnumerator<bool> _run;
    private readonly DateTime _startedAt = DateTime.UtcNow;

    private bool _lastConnected;

    /// <summary>The chain once <see cref="Step"/> returned true; null when there is none.</summary>
    public List<BridgeLeg>? Result { get; private set; }

    /// <param name="goalSlack">How close the path's real end must come to the
    /// destination to count as arriving (the walk's stop range plus slack).</param>
    /// <param name="entrySlack">The same for reaching a crossing's near end.</param>
    public BridgePlanner(NavmeshIpc nav, IReadOnlyList<BridgeLeg> legs, Vector3 start, Vector3 goal,
                         float goalSlack, float entrySlack, IPluginLog log)
    {
        _nav = nav;
        _legs = legs;
        _start = start;
        _goal = goal;
        _goalSlack = goalSlack;
        _entrySlack = entrySlack;
        _log = log;
        _run = Run().GetEnumerator();
    }

    /// <summary>Advances the search. True once it is finished (see <see cref="Result"/>).</summary>
    public bool Step()
    {
        if (DateTime.UtcNow - _startedAt > Timeout)
        {
            _log.Warning($"[Bruecke] Planer: nach {Timeout.TotalSeconds:F0} s ohne Antwort abgebrochen.");
            Result = null;
            return true;
        }
        return !_run.MoveNext();
    }

    private IEnumerable<bool> Run()
    {
        var frontier = new Queue<(Vector3 At, List<BridgeLeg> Chain)>();
        frontier.Enqueue((_start, new List<BridgeLeg>()));
        var used = new HashSet<int>();

        while (frontier.Count > 0)
        {
            var (at, chain) = frontier.Dequeue();

            // The start itself is known NOT to reach the goal - that is why we
            // are planning. Every other node is the far end of a crossing.
            if (chain.Count > 0)
            {
                foreach (var pending in Connected(at, _goal, _goalSlack)) yield return pending;
                if (_lastConnected)
                {
                    Result = chain;
                    _log.Info($"[Bruecke] Planer: Kette gefunden - {string.Join(" -> ", chain.ConvertAll(l => l.Name))}.");
                    yield break;
                }
            }

            if (chain.Count >= MaxLegs) continue;

            for (var i = 0; i < _legs.Count; i++)
            {
                if (used.Contains(i)) continue;
                foreach (var pending in Connected(at, _legs[i].From, _entrySlack)) yield return pending;
                if (!_lastConnected) continue;

                used.Add(i);
                frontier.Enqueue((_legs[i].To, new List<BridgeLeg>(chain) { _legs[i] }));
            }
        }

        _log.Info($"[Bruecke] Planer: keine Kette aus {_legs.Count} Bruecken-Richtungen fuehrt zum Ziel.");
        Result = null;
    }

    /// <summary>
    /// Asks vnavmesh for a path <paramref name="from"/> -> <paramref name="to"/>
    /// and sets <see cref="_lastConnected"/>: the second-to-last entry is where
    /// Recast really got to (the last is the appended request, NavmeshQuery.
    /// PathfindMesh), so the path connects when that point is within
    /// <paramref name="slack"/> of the target. Yields while the query runs.
    /// </summary>
    private IEnumerable<bool> Connected(Vector3 from, Vector3 to, float slack)
    {
        _lastConnected = false;
        var task = _nav.Pathfind(from, to);
        if (task == null)
        {
            _log.Warning("[Bruecke] Planer: vnavmesh nimmt keine Wegabfrage an.");
            yield break;
        }

        while (!task.IsCompleted) yield return false;

        if (task.Status != TaskStatus.RanToCompletion)
        {
            _log.Warning($"[Bruecke] Planer: Wegabfrage {Fmt(from)} -> {Fmt(to)} fehlgeschlagen " +
                         $"({task.Exception?.GetBaseException().Message ?? task.Status.ToString()}).");
            yield break;
        }

        var path = task.Result;
        var reached = path.Count >= 2 ? path[^2] : from;
        var gap = Vector3.Distance(reached, to);
        _lastConnected = path.Count > 0 && gap <= slack;
        _log.Info($"[Bruecke] Planer: {Fmt(from)} -> {Fmt(to)}: {path.Count} Wegpunkte, " +
                  $"endet {gap:F1} m davor (erlaubt {slack:F1}) - {(_lastConnected ? "verbunden" : "getrennt")}.");
    }

    private static string Fmt(Vector3 v) => $"({v.X:F1}|{v.Y:F1}|{v.Z:F1})";
}
