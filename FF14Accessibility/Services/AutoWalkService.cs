using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace FF14Accessibility.Services;

/// <summary>
/// Automatic walking via the external vnavmesh plugin: vnavmesh computes a path
/// on the walkable-surface mesh and steers the character, this service decides
/// when a walk starts, when it is over, and what the player is told.
///
/// The whole design follows three facts decompiled from the installed
/// vnavmesh.dll (2026-08-10), each of which broke the previous implementation:
///
/// 1. A path request is ASYNCHRONOUS and does not cancel the running path.
///    <c>AsyncMoveRequest.MoveTo</c> only queues a task; the old path keeps
///    steering until <c>Update</c> hands the result to <c>FollowPath.Move</c>.
///    So right after a start, "is a path running" still describes the PREVIOUS
///    walk. Reading it then produced instant bogus "arrived/ended" verdicts
///    (log 2026-08-10 08:05:05: ended 52 ms after start, 499 m short).
///
/// 2. vnavmesh restarts itself. With <c>StopOnStuck</c> + <c>RetryOnStuck</c>
///    (both on in the user's config) <c>FollowPath</c> calls <c>Stop()</c> after
///    <c>StuckTimeoutMs</c> without movement and immediately re-queues the same
///    destination. "Path is running" therefore blinks false once a second while
///    the character is wedged - it is NOT an end-of-walk signal. Every such gap
///    must be debounced (<see cref="PathEndDebounceS"/>).
///
/// 3. The last waypoint is fiction. <c>NavmeshQuery.PathfindMesh</c> appends the
///    requested destination to the result unconditionally, reachable or not.
///    When a zone's mesh falls apart into unconnected islands, vnavmesh happily
///    returns a path whose final hop is hundreds of metres through solid rock,
///    and then shoves the character against the mesh edge forever (log
///    2026-08-10 08:04:24-08:05:55: 91 retries, one per second, in silence).
///
/// Consequences for this service: it stops the running path BEFORE starting its
/// own, it never trusts a single frame's status, it always calls Path.Stop when
/// it ends a walk, and it keeps watching for a while afterwards because a
/// pathfind already in flight can revive a stopped walk (see <see cref="_guardUntil"/>).
/// </summary>
public sealed class AutoWalkService : IDisposable
{
    /// <summary>Stop this close to the destination, in yalms/meters (interaction range).
    /// Public so a position-based walk to a browsed object stops as close as the
    /// walk to a game target would (Plugin.TryResolveMarkerDestination).</summary>
    public const float StopRange = 2.5f;

    /// <summary>
    /// Counts as arrived this far beyond the requested stop range. Frame slack
    /// only - the position is read once per frame, so a running character is
    /// already a little past what we measured.
    ///
    /// WAS 1.5 m, and that was wrong in both its reasoning and its effect. The
    /// comment claimed the character "coasts a little PAST" the range; measured,
    /// it stops SHORT (log 2026-08-21 22:11:03, walk to Rudererquartier with
    /// stopRange 1.0: vnavmesh gave up at 2.4 m, we announced "Ziel erreicht",
    /// and three interaction attempts answered "Falsche Aktion oder Ziel"). With
    /// the old slack the restart 700 ms later ended after 18 ms without a single
    /// step, because the very first frame already counted as arrival.
    ///
    /// A too-generous slack does not just misreport - it disables everything
    /// below it: the "mesh ends here" branch, the stall branch and the trail
    /// crossing are all downstream of this check and were never reached.
    /// </summary>
    private const float ArrivalSlack = 0.3f;

    /// <summary>
    /// How often one walk may re-request a path after vnavmesh went quiet short
    /// of the destination. Kept low on purpose: where the mesh genuinely ends,
    /// retrying cannot help, and the player is better served by the honest
    /// "this is as far as the walkable path goes" than by silent looping.
    /// </summary>
    private const int MaxReengages = 2;

    /// <summary>Re-request only while we actually got closer than the previous
    /// attempt got - otherwise the walk is stuck rather than merely short.</summary>
    private const float ReengageProgress = 0.5f;

    /// <summary>A walk is only over once "no path running and none computing" has
    /// held this long. Shorter than vnavmesh's own 1 s stuck-retry cycle would
    /// mistake its self-restart for the end of the walk (see fact 2 above).</summary>
    private const double PathEndDebounceS = 1.6;

    /// <summary>No path has appeared this long after the request - treat it as
    /// "no route". Covers pathfind time on large zones with room to spare.</summary>
    private const double StartTimeoutS = 6.0;

    /// <summary>
    /// Same for a FLIGHT, but as an emergency brake rather than a verdict: what
    /// decides is <c>NavmeshIpc.PathfindInProgress</c>, and this only caps how long
    /// we believe it.
    ///
    /// <para>WHY IT IS SEVEN TIMES <see cref="StartTimeoutS"/>: the voxel search
    /// through open air is not the mesh search. Measured on 2026-09-01 (log
    /// 21:11-21:13) over 814 to 894 m: 24.8 s, 21.6 s, 18.9 s, 20.7 s. The 6 s of
    /// <see cref="StartTimeoutS"/> declared every one of them a failure while
    /// vnavmesh was still working - and the flight path then arrived twenty
    /// seconds later, steering against the ground walk that had been started in
    /// the meantime.</para>
    /// </summary>
    private const double FlightStartTimeoutS = 45.0;

    /// <summary>A flight search running longer than this gets said out loud, once.
    /// Short hops finish well below it and stay silent - the sentence exists for
    /// the twenty-second waits, where silence is indistinguishable from a
    /// crash.</summary>
    private const double FlightSearchNoticeS = 3.0;

    /// <summary>The character has not moved this long while a path claims to run:
    /// wedged on geometry, or shoved against the edge of the mesh towards a
    /// destination the mesh cannot reach.</summary>
    private const double StallS = 4.0;

    /// <summary>Counts as real movement (below this is jitter against geometry).</summary>
    private const float MovementEpsilon = 0.5f;

    /// <summary>
    /// Getting no closer to the destination for this long, with only the appended
    /// destination left as a waypoint, means the mesh ends here. Needed next to
    /// the stall check because being shoved at an unreachable point makes the
    /// character skid a little every retry, which keeps resetting the stall timer
    /// (log 2026-08-10 18:31:26: 12 s of shoving before the stall check fired).
    /// </summary>
    private const double NoApproachS = 2.5;

    /// <summary>Getting at least this much closer counts as progress.</summary>
    private const float ApproachEpsilon = 1f;

    /// <summary>
    /// Only judge "no approach" while still this far outside the stop range. On
    /// the final straight a walk legitimately spends a moment without closing in
    /// (rounding an obstacle), and there the normal stall check is the right tool.
    /// </summary>
    private const float NoApproachMinDistance = 20f;

    /// <summary>Counts as "reached the far end of the trail". Wider than the
    /// normal arrival slack: the recording ends wherever the player happened to
    /// stand, and the point of a crossing is being on the other side, not on a
    /// particular metre of it. Capped per crossing by <see cref="TrailArrival"/>.</summary>
    private const float TrailArrivalRange = 4f;

    /// <summary>Grace period before an empty waypoint list counts as the end of
    /// the trail - FollowPath prunes points it deems already reached on its first
    /// update, so the list can look empty for a frame right after the handover.</summary>
    private const double TrailSettleS = 0.5;

    /// <summary>After ending a walk, keep vetoing revivals this long: a pathfind
    /// that was already computing when we stopped still gets handed to FollowPath
    /// and would walk off unsupervised (fact 1).</summary>
    private const double StopGuardS = 3.0;

    /// <summary>
    /// Hard end of the guard window when a pathfind is STILL running at the end of
    /// <see cref="StopGuardS"/>.
    ///
    /// <para>WHY THE THREE SECONDS ARE NOT ENOUGH ANY MORE: they were measured
    /// against mesh searches, which finish in well under a second. A voxel search
    /// through open air takes 19 to 25 s (2026-09-01). Its result is handed to
    /// FollowPath whether or not anybody is still waiting for it - so a guard that
    /// has already expired lets through exactly the path it exists to catch, and
    /// the character flies off unsupervised half a minute after the walk ended.
    /// </para>
    ///
    /// <para>Capped rather than open-ended: the guard stops EVERY path, including
    /// one another plugin legitimately started. Waiting out our own search is
    /// right; blocking the movement of the whole game is not.</para>
    /// </summary>
    private const double StopGuardMaxS = 60.0;

    /// <summary>
    /// How far the last REAL waypoint may sit from the destination before the path
    /// counts as cut short (see <see cref="TryBridgePartialPath"/>). Measured
    /// against <c>_stopRange</c>, because a walk with a stop range asks vnavmesh
    /// for a path that ends inside that radius on purpose
    /// (<c>NavmeshManager.QueryPath</c> hands <c>range</c> to
    /// <c>GoalRadiusHeuristic</c>) - so "ends within the stop range" is a complete
    /// path, not a short one.
    ///
    /// <para>
    /// UNCERTAIN, and deliberately generous: string pulling puts that last point on
    /// a polygon edge, and how far the edge sits from the destination has not been
    /// measured for a path that DOES arrive. Too small a value would call a good
    /// path broken and send the walk to a bridge it does not need. The measured
    /// broken case is 3,6 m short against a stop range of 0,5 m (log 2026-08-22),
    /// so 2 m separates the two cases with room on both sides. The counter-test at
    /// a border WITHOUT a gap is what confirms it.
    /// </para>
    /// </summary>
    private const float PathShortfallSlack = 2f;

    /// <summary>
    /// A cut-short path whose real end brings the character less than this much
    /// closer to the destination is no walk at all: it ends where the player
    /// already stands. Walking it only shoves the character against the mesh edge
    /// until the stall check gives up four seconds later - after the route preview
    /// had announced the appended jump as a route (Aimebert, Dravanian Forelands,
    /// log 2026-11-28 00:15: "8 Meter nach Osten, dabei 16 Meter aufwaerts" for a
    /// path that ended 0 m from the start). Mod-internal threshold: any value
    /// clearly above string-pulling jitter (decimetres) and clearly below a walk
    /// worth taking works.
    /// </summary>
    private const float DeadEndMinGain = 3f;

    /// <summary>Box around the destination in which the unreachable-path
    /// diagnosis looks for a mesh polygon (half extents, metres). Small on
    /// purpose: it answers "does the target itself stand on walkable mesh", not
    /// "is there mesh somewhere nearby" - vnavmesh's own start/end snap already
    /// uses 5 m / 5 m (NavmeshQuery.FindNearestMeshPoly defaults).</summary>
    private const float DestinationMeshProbeXZ = 2f;
    private const float DestinationMeshProbeY = 3f;

    /// <summary>How close the walk to a bridge's near end has to get. Must stay
    /// under <c>MeshBridgeService.EntryRange</c>, or the walk would end outside the
    /// entry and the crossing would refuse to start.</summary>
    private const float BridgeEntryStopRange = 1.5f;

    /// <summary>
    /// From how far above the destination the mesh counts as a DIFFERENT storey
    /// rather than the ground the destination stands on
    /// (<see cref="TryStepOutFromUnderCeiling"/>).
    /// <para>
    /// Measured case, Coerthas Central Highlands, quest "Auf der Flucht"
    /// (2026-08-23): the NPC Wedge stands under a bridge at y 229,15, and the
    /// nearest mesh at his coordinates is the bridge DECK at y 231,8 - 2,6 m above
    /// him. The headroom underneath is 1,25 m, and vnavmesh drops any floor with
    /// less than <c>AgentHeight</c> = 2 m of clearance (NavmeshBuilder.cs:73/221),
    /// which is why no mesh exists down there at all. Anything under 1,5 m is
    /// ordinary unevenness - a kerb, a root, a sloping floor - and must not
    /// trigger a detour.
    /// </para>
    /// </summary>
    private const float CeilingClearance = 1.5f;

    /// <summary>How far from the destination the substitute point on the
    /// destination's own level may sit. Beyond that the walk would end somewhere
    /// the player cannot relate to the target any more; saying "I cannot get
    /// there" is the more honest answer. User's call, 2026-08-23.</summary>
    private const float CeilingDetourRadius = 15f;

    /// <summary>Horizontal box for the question "what does the mesh look like AT
    /// the destination". Deliberately tight: this asks about the destination's own
    /// spot, not its neighbourhood.</summary>
    private const float CeilingProbeXZ = 2f;

    /// <summary>Vertical box for that same question - the value
    /// <see cref="ResolveFloorPoint"/> uses, so both read the same mesh.</summary>
    private const float CeilingProbeY = 10f;

    /// <summary>Abstand der Suchringe um das Ziel, und zugleich - halbiert - das
    /// XZ-Halbmass jeder einzelnen Ringabfrage, damit zwischen zwei Ringen keine
    /// Luecke bleibt.</summary>
    private const float CeilingRingStep = 2.5f;

    /// <summary>Speichen je Suchring. Acht reichen fuer einen zusammenhaengenden
    /// Boden; am gemessenen Fall trafen zwei davon (2026-08-23). Jede Speiche ist
    /// eine Netzabfrage, und die ganze Suche laeuft nur an, wenn ueber dem Ziel
    /// tatsaechlich etwas liegt - im gewoehnlichen Lauf kostet sie nichts.</summary>
    private const int CeilingSpokes = 8;

    /// <summary>From which height difference a dead end gets called out as one:
    /// "the target is above you". Same 1,5 m as <see cref="CeilingClearance"/> and
    /// for the same reason - below that it is a kerb or a slope, and naming it
    /// would turn every ordinary stop into a height report.</summary>
    private const float LedgeAnnounceRise = 1.5f;

    // ── Fliegen ──────────────────────────────────────────────────────
    // Ein Flug ist kein schnellerer Lauf, sondern ein anderer Suchraum: vnavmesh
    // sucht dann im Voxel-Volumen der Luft statt auf der Gehflaeche (siehe
    // NavmeshIpc.MoveCloseTo). Damit sind Netzluecken, Steilhaenge und
    // Hoehenspruenge - die Ursache fast jeder abgebrochenen Strecke in diesem
    // Dienst - schlicht kein Thema mehr.
    //
    // ANGESTOSSEN WIRD EIN FLUG NICHT VON HIER. Der Spieler ruft sein Reittier
    // selbst und hebt selbst ab; dieser Dienst stellt nur fest, dass die Figur in
    // der Luft ist, und nimmt dann den richtigen Suchraum (siehe ShouldFly).
    // Damit merkt niemand, der noch nicht fliegen kann, ueberhaupt etwas davon.

    /// <summary>Wie oft der Sinkflug neu angestossen wird. vnavmesh wirft seine
    /// eigene Punktliste weg, sobald sein Steckenbleib-Zaehler zuschlaegt (siehe
    /// <see cref="NavmeshIpc.MoveAlong"/>), und ein erneutes Setzen kostet
    /// nichts.</summary>
    private const double DescendRepathS = 0.5;

    /// <summary>Wie weit seitlich nach dem Boden unter der Figur gesucht wird.
    /// Eng gehalten: gefragt ist der Boden GENAU hier, nicht der in der
    /// Nachbarschaft.</summary>
    private const float DescendProbeXZ = 3f;

    /// <summary>Wie tief das Sinkziel gelegt wird, wenn das Netz hier keinen Boden
    /// kennt (ueber Wasser, ueber einer Schlucht). Das Spiel stoppt den Sinkflug
    /// am Boden von selbst - ein zu tiefes Ziel schadet also nicht, ein zu hohes
    /// laesst die Figur schweben.</summary>
    private const float DescendFallback = 50f;

    /// <summary>Wie lange nach dem Absteigen noch gewartet wird, bevor die
    /// Ankunft gesprochen wird. Der Fall aus <see cref="LandingHeight"/> dauert
    /// einen Moment, und "angekommen und gelandet" waere mitten im Fall gelogen.
    /// </summary>
    private const double LandingSettleS = 1.5;

    /// <summary>
    /// Nach dieser Zeit wird die Ankunft auch dann gemeldet, wenn die Figur noch
    /// auf dem Reittier sitzt.
    /// <para>
    /// UNVERZICHTBAR: Absteigen kann dauerhaft verweigert werden - im Kampf, in
    /// einer Szene, waehrend eines Zaubers. Ohne Frist bliebe der Lauf ewig in
    /// <see cref="Phase.Landing"/> haengen, der Spieler hoerte NIE, dass er
    /// angekommen ist, und <see cref="IsActive"/> unterdrueckte weiter die
    /// Ziel-Ansagen. Ein Spieler, der auf dem Reittier am Ziel steht, ist besser
    /// dran als einer, dem niemand sagt, dass er da ist.
    /// </para>
    /// </summary>
    private const double LandingTimeoutS = 6.0;

    private enum Phase
    {
        /// <summary>Nothing running.</summary>
        Idle,
        /// <summary>Path requested, waiting for vnavmesh to deliver it.</summary>
        Starting,
        /// <summary>Our path is steering the character.</summary>
        Walking,
        /// <summary>Driving a recorded trail over a gap in the mesh (see
        /// <see cref="TryTakeTrail"/>), with vnavmesh's pathfinding out of the loop.</summary>
        TrailWalking,
        /// <summary>Am Ziel angekommen, aber noch in der Luft: absteigen und den
        /// Fall abwarten, bevor die Ankunft gesprochen wird.</summary>
        Landing,
        /// <summary>The path is cut short; looking for a chain of measured
        /// crossings (<see cref="BridgePlanner"/>). The partial path keeps
        /// walking meanwhile - it leads the right way or nowhere.</summary>
        Planning,
        /// <summary>Walk over; suppressing late revivals (see <see cref="StopGuardS"/>).</summary>
        Guarding,
    }

    private readonly IObjectTable _objectTable;
    private readonly ITargetManager _targetManager;
    private readonly IClientState _clientState;
    private readonly TolkService _tolk;
    private readonly Configuration _config;
    private readonly PlacesService _places;
    private readonly RouteService _routes;
    private readonly TrailService _trails;
    /// <summary>Gemessene Netzluecken. Optional - ohne den Dienst verhaelt sich der
    /// Lauf genau wie vorher, es wird nur keine Bruecke angeboten.</summary>
    private readonly MeshBridgeService? _bridges;
    /// <summary>Der Vorwaerts-Impuls in eine Zonengrenze. NACH dem Konstruktor
    /// gesetzt, weil der Handler dieselbe vnavmesh-Verbindung braucht, die dieser
    /// Dienst erst selbst aufbaut (<see cref="Navmesh"/>). Optional wie die
    /// Bruecken - fehlt er, endet der Lauf wie bisher mit der ehrlichen Ansage.</summary>
    public ZoneTransitionHandler? Transitions { private get; set; }
    /// <summary>Names what blocks the way when the walk gets wedged. NACH dem
    /// Konstruktor gesetzt, wie <see cref="Transitions"/>. Optional - fehlt er,
    /// bleibt die Ansage die bisherige, vage aber ehrliche.</summary>
    public ObstacleService? Obstacles { private get => _obstacles; set => _obstacles = value; }
    private ObstacleService? _obstacles;
    private readonly ObjectNameService _objectNames;
    private readonly IPluginLog _log;
    private readonly NavmeshIpc _nav;

    /// <summary>[Tiefes Gewoelbe] Die eine Tuer zu vnavmesh, geteilt statt ein zweites Mal geoeffnet - das
    /// Tiefe Gewoelbe braucht Nav.Rebuild bei einem Ebenenwechsel. Nur lesend; jeder
    /// Aufruf laeuft weiterhin durch die Absicherungen von NavmeshIpc.</summary>
    public NavmeshIpc Navmesh => _nav;

    private Phase _phase = Phase.Idle;
    private int _reengageCount;          // re-requests spent on the current walk
    private float _reengageBestDistance; // closest approach when we last re-requested
    private DateTime _startedAt;
    private DateTime _guardUntil;

    /// <summary>Latest point the guard may be extended to while a pathfind is still
    /// running - see <see cref="StopGuardMaxS"/>.</summary>
    private DateTime _guardHardUntil;

    private bool _guardWarned;          // late revival reported once per walk

    private ulong _targetId;            // 0 for position destinations (quest markers)
    private string _targetName = string.Empty;
    private Vector3 _destPosition;      // refreshed from the object each frame if _targetId != 0
    private Vector3? _faceAt;           // look here on arrival; the walk point can be beside it

    /// <summary>
    /// Where the character should look when a walk ends. The loaded object
    /// wins over the mesh point beside it, then the plain destination.
    /// </summary>
    private Vector3 LookGoal(Vector3 fallback)
    {
        if (_faceAt is { } face) return face;
        if (_targetId != 0)
        {
            var obj = _objectTable.FirstOrDefault(o => o.GameObjectId == _targetId);
            if (obj != null) return obj.Position;
        }
        return fallback;
    }
    private float _stopRange = StopRange;
    private ushort _startTerritory;

    private Vector3 _lastPosition;      // where the character last actually moved
    private DateTime _lastMoveAt;
    private DateTime _pathQuietSince;   // when "no path, no pathfind" started holding
    private bool _pathQuiet;
    private float _lastProgressDistance;
    private float _bestDistance;        // closest we have been to the destination
    private DateTime _lastApproachAt;   // when that last improved
    private bool _routeSpoken;
    private int _lastWaypointCount;     // remaining hops at the last check
    private DateTime _lastDiagAt;

    // Spur-Etappe (siehe TryTakeTrail / TrailWalkingUpdate)
    private Vector3 _trailEnd;
    private int _trailWaypointsSeen;    // highest waypoint count seen on our own list
    private DateTime _trailStartedAt;
    private float _trailLength;         // along the driven point list, see TrailArrival
    private readonly HashSet<string> _usedTrails = new();

    /// <summary>
    /// How close to <see cref="_trailEnd"/> counts as across, for THIS crossing.
    ///
    /// <para>
    /// A recorded trail runs for dozens of metres and <see cref="TrailArrivalRange"/>
    /// fits it. A measured bridge is a metre or two, and there the flat 4 m is
    /// longer than the whole crossing: the character may enter from up to
    /// <c>MeshBridgeService.EntryRange</c> = 4 m away, so "arrived at the far end"
    /// is already true at the handover frame. Measured 2026-08-24 in Mor Dhona -
    /// 18 ms between "fahre Bruecke" and "Spur zu Ende", not a step taken, after
    /// which ordinary pathfinding took the walk 83 m around the long way and left
    /// the player back under the target.
    /// </para>
    ///
    /// <para>
    /// Half the crossing is the honest cap: it can never hold at the start, and it
    /// still leaves the second half as slack. Falls back to the flat range while no
    /// length is known.
    /// </para>
    /// </summary>
    /// <summary>Set for the mill door, whose far end has to be reached closely.
    /// Half of a 7 m crossing would stop in the doorway.</summary>
    private float? _trailArrivalOverride;

    private float TrailArrival =>
        _trailArrivalOverride
        ?? (_trailLength > 0f ? MathF.Min(TrailArrivalRange, _trailLength * 0.5f) : TrailArrivalRange);

    /// <summary>Length along a driven point list - the distance the character has
    /// to cover, not the straight line from first to last.</summary>
    private static float PathLength(IReadOnlyList<Vector3> points)
    {
        var total = 0f;
        for (var i = 1; i < points.Count; i++) total += Vector3.Distance(points[i - 1], points[i]);
        return total;
    }

    /// <summary>
    /// "This is as far as the walkable ground goes" - naming the height difference
    /// whenever the remaining gap is largely a vertical one.
    ///
    /// <para>
    /// Every place a walk gives up short of its target goes through here, and it
    /// has to: the flat wording sends the player looking on their own level, and a
    /// target on a ledge is never found that way. Measured in Mor Dhona on
    /// 2026-08-24 - "noch 12 Meter nach Nordwesten" while the quest object sat
    /// 12,4 m straight up a rock face.
    /// </para>
    /// </summary>
    private string MeshEndsMessage(Vector3 position, float distance)
    {
        var direction = RouteService.CompassWord(position, _destPosition);
        var rise = _destPosition.Y - position.Y;
        return MathF.Abs(rise) >= LedgeAnnounceRise
            ? AccessibilityStrings.WalkMeshEndsBelowOrAbove(distance, direction, rise)
            : AccessibilityStrings.WalkMeshEndsHere(distance, direction);
    }

    /// <summary>What a fresh walk says. A floor gap never uses the ordinary
    /// "walking to the target" line: that line is what the player hears as arrival later.</summary>
    private string StartSpeech(string name, float ceilingDetour)
    {
        if (_millDoorReal != null)
            return AccessibilityStrings.MillDoorApproach(name);

        if (_floorGapReal is { } real)
        {
            var rise = real.Y - (_objectTable.LocalPlayer?.Position.Y ?? real.Y);
            return _floorGapDescent
                ? AccessibilityStrings.WalkingToDescent(name) + AccessibilityStrings.TargetHeight(rise)
                : AccessibilityStrings.WalkingToNoStoreyLink(name, rise);
        }

        return _ceilingDestination != null
            ? AccessibilityStrings.WalkingToBelowLedge(name, ceilingDetour)
            : AccessibilityStrings.WalkingTo(name);
    }

    /// <summary>
    /// End of a walk whose real target is on another storey. Names that target.
    /// "Ziel erreicht" is the wrong sentence on this floor.
    /// </summary>
    private string GapEndSpeech(string name, Vector3 position, Vector3 real)
    {
        var rise = real.Y - position.Y;
        if (_floorGapDescent)
        {
            var remaining = Vector3.Distance(position, _destPosition);
            if (remaining <= _stopRange + ArrivalSlack)
            {
                var flat = Vector2.Distance(new Vector2(position.X, position.Z), new Vector2(real.X, real.Z));
                return AccessibilityStrings.DescentHere(name, flat, RouteService.CompassWord(position, real), rise);
            }

            // The opening was measured, but the mesh stopped before it.
            return AccessibilityStrings.WalkMeshEndsHere(remaining, RouteService.CompassWord(position, _destPosition))
                   + AccessibilityStrings.TargetHeight(rise);
        }

        var across = Vector2.Distance(new Vector2(position.X, position.Z), new Vector2(real.X, real.Z));
        return AccessibilityStrings.NoStoreyLinkMeasured(name, across, RouteService.CompassWord(position, real), rise);
    }

    /// <summary>Mesh-end speech, unless this walk is only the approach on the current floor.</summary>
    private string ShortStopSpeech(Vector3 position, float distance) =>
        _floorGapReal is { } real
            ? GapEndSpeech(_targetName, position, real)
            : MeshEndsMessage(position, distance) + RecordTrailHint(position);

    /// <summary>
    /// Where the walkable mesh ends short of the goal, the remedy in the player's
    /// own hands is a self-walked trail (<see cref="TrailService"/>): the mesh
    /// cannot be changed from outside vnavmesh (docs/game-api.md, "Warum das
    /// Wegenetz NICHT alle Wege kennt"). Names the configured key. Silent when a
    /// usable trail already exists here - it was just taken or just failed, and
    /// asking for another recording would be wrong then.
    /// </summary>
    private string RecordTrailHint(Vector3 position)
    {
        if (string.IsNullOrEmpty(_config.KeyRecordTrail)) return string.Empty;
        return _trails.FindUsableTrail(position, _destPosition, out _) != null
            ? string.Empty
            : AccessibilityStrings.RecordTrailHint(AccessibilityStrings.SpokenKeyLabel(_config.KeyRecordTrail));
    }

    // Bruecken-Etappe (siehe MeshBridgeService): der Lauf geht zuerst zum
    // diesseitigen Ende der Luecke, faehrt sie dann ab und nimmt danach das
    // eigentliche Ziel wieder auf.
    /// <summary>Zielt der Lauf auf eine Zonengrenze? Dann darf am Ende der
    /// Vorwaerts-Impuls laufen (ZoneTransitionHandler) - bei jedem anderen Ziel
    /// waere blindes Anschieben sinnlos, weil dort nichts ausgeloest wird.</summary>
    private bool _destinationIsTransition;

    /// <summary>True when the destination height came from 2D map data, not from
    /// a game object or a Level-sheet point. Kept across continuations of the
    /// same order (trail crossings, flight fallback); every new order sets it.</summary>
    private bool _destinationHeightIsGuess;

    private IReadOnlyList<Vector3>? _pendingCrossing;
    private string _pendingCrossingName = string.Empty;
    private Vector3? _crossingDestination;
    private float _crossingStopRange;
    /// <summary>Whether this walk's path has already been examined for being cut
    /// short (<see cref="TryBridgePartialPath"/>). Once per walk: the check ends in
    /// a second walk, and letting that one check again would be a loop.</summary>
    private bool _partialPathChecked;

    /// <summary>The running bridge search (<see cref="Phase.Planning"/>), and the
    /// shortfall of the path that started it - needed when no chain exists.</summary>
    private BridgePlanner? _planner;
    private float _planShortfall;

    /// <summary>Crossings still to come after the one being walked to or driven.
    /// Empty for every walk that needs at most one.</summary>
    private readonly Queue<BridgeLeg> _remainingLegs = new();

    /// <summary>How far short of the destination this walk's path really ends,
    /// when <see cref="TryBridgePartialPath"/> found it cut short with no bridge
    /// and the partial path is still worth walking. Null for a path that arrives.
    /// The route preview uses it to leave out vnavmesh's appended jump and say
    /// up front that the mesh does not reach the target.</summary>
    private float? _pathShortfall;

    /// <summary>Where the player actually wanted to go, when the walk was diverted
    /// to a substitute point beside it (<see cref="TryStepOutFromUnderCeiling"/>).
    /// Null for every ordinary walk. Kept so arrival can face the real target and
    /// say how far off it still is - the substitute point is the mesh's answer,
    /// not the player's question.</summary>
    private Vector3? _ceilingDestination;

    /// <summary>The point the player asked for, when it sits on another storey
    /// than the walk. Null for an ordinary walk. Arrival must not call that
    /// walk "Ziel erreicht": the character is still on this floor.</summary>
    private Vector3? _floorGapReal;

    /// <summary>True when a collision ray found an opening from this floor down
    /// to <see cref="_floorGapReal"/>. False when the floor was measured and no
    /// such opening exists. Meaningful only while <see cref="_floorGapReal"/> is set.</summary>
    private bool _floorGapDescent;

    /// <summary>Real quest target while the walk is still going to the mill door.
    /// Null once the straight piece has started, and for every other walk.</summary>
    private Vector3? _millDoorReal;

    /// <summary>Stop range and target id to restore after the straight door piece.</summary>
    private float _millDoorStop;

    private ulong _millDoorTargetId;

    /// <summary>The running trail is the mill door. When it ends, the real target
    /// is walked again, including the floor measurement. A recorded trail must not
    /// do that: fresh would clear the trails already used.</summary>
    private bool _millDoorResume;

    /// <summary>The straight piece already finished for this order. A fresh walk
    /// started by the player clears it. The continuation after the door does not.</summary>
    private bool _millDoorDone;

    /// <summary>The running trail is the recorded fight stand. Height counts.
    /// The mesh is not asked.</summary>
    private bool _recordedLower;

    /// <summary>Quest target restored after the recorded fight stand is reached.</summary>
    private Vector3 _recordedLowerQuest;

    private float _recordedLowerStop;

    private ulong _recordedLowerTargetId;

    // ── Zustand des laufenden Fluges ─────────────────────────────────

    /// <summary>Ob DIESER Lauf ein Flug ist. Steuert drei Dinge: den
    /// <c>fly</c>-Parameter der Wegsuche, das Ueberspringen aller
    /// Netzlücken-Umwege (Bruecken, Spuren, Vorsprung-Umleitung - im Luftraum
    /// gibt es die Probleme nicht, die sie loesen) und die Landung am Ziel.</summary>
    private bool _flying;

    /// <summary>
    /// Dieser Auftrag hat das Fliegen schon versucht und es hat nicht getragen.
    ///
    /// <para>
    /// UNVERZICHTBAR, weil jeder Rueckfall auf den Bodenweg ueber
    /// <see cref="Begin"/> laeuft - und Begin fragt als Erstes wieder
    /// <see cref="ShouldFly"/>. Nach einem gescheiterten Aufstieg sitzt die Figur
    /// dann aber auf dem Reittier, die Antwort waere also erneut "ja" und der Lauf
    /// liefe im Kreis: Flugpfad, Frist, Rueckfall, Flugpfad. Der Riegel faellt
    /// erst mit dem naechsten Tastendruck des Spielers
    /// (<see cref="Toggle"/>/<see cref="ToggleToPosition"/>).
    /// </para>
    /// </summary>
    private bool _flightDeclined;

    /// <summary>Ob <see cref="AccessibilityStrings.FlightPathSearching"/> fuer den
    /// laufenden Auftrag schon gesprochen wurde. Einmal pro Auftrag, nicht pro
    /// Frame - siehe <see cref="FlightSearchNoticeS"/>.</summary>
    private bool _flightSearchAnnounced;

    /// <summary>Wann das Absteigen ausgeloest wurde (<see cref="Phase.Landing"/>).</summary>
    private DateTime _landingSince;

    /// <summary>Was nach der Landung gesprochen wird. Ein Flug endet nicht nur am
    /// Ziel - er kann auch unterwegs aufgeben - und in beiden Faellen muss die
    /// Figur erst herunter, bevor die Auskunft stimmt.</summary>
    private string _landingMessage = string.Empty;
    private string _landingReason = string.Empty;

    /// <summary>Wann der Sinkflug zuletzt gesetzt wurde (<see cref="DescendRepathS"/>).</summary>
    private DateTime _lastDescendAt = DateTime.MinValue;

    /// <summary>Whether an auto-walk is currently running. Plugin.cs suppresses
    /// automatic target-change announcements while this is true - passing NPCs
    /// grab the soft target every few steps and each one would be announced
    /// with distance and direction (user feedback 2026-07-10).</summary>
    public bool IsActive => _phase is Phase.Starting or Phase.Walking
                                   or Phase.TrailWalking or Phase.Landing;

    /// <summary>
    /// Kennt die Flugbedingungen des Spiels und ruft das Reittier. NACH dem
    /// Konstruktor gesetzt, wie <see cref="Transitions"/> und <see cref="Obstacles"/>.
    /// Optional: fehlt er, laeuft jeder Lauf genau wie bisher am Boden.
    /// </summary>
    public FlightService? Flight { private get => _flight; set => _flight = value; }
    private FlightService? _flight;

    /// <summary>Whether the follow mode is currently running (see <see cref="ToggleFollow"/>).</summary>
    public bool IsFollowing => _following;

    /// <summary>
    /// Whether the character is being moved by this service at all - a walk to a
    /// destination OR follow mode. The two are separate states (<see cref="IsActive"/>
    /// and <see cref="IsFollowing"/>) because they end differently; for anything
    /// that only cares "are the feet moving", asking for both separately is an
    /// invitation to forget one.
    ///
    /// <para>
    /// NavigationService gates the beacon on this: the tone belongs to walking, and
    /// a walk the player did not start is not one they need steering for.
    /// </para>
    /// </summary>
    public bool IsWalking => IsActive || IsFollowing;

    /// <summary>
    /// Switches an active auto-walk onto a live object (hunting-log specimen that
    /// appeared during areal search). Position is refreshed each frame via
    /// <c>GameObjectId</c>. Silent when nothing is walking — the caller already
    /// announced the sighting. <paramref name="fresh"/> stays false so the
    /// "walking to …" line is not repeated on top of that announcement.
    /// </summary>
    public void RetargetToObject(IGameObject obj, string name)
    {
        if (!IsActive) return;
        StopFollowQuiet();
        _flightDeclined = false;
        Begin(obj.Position, name, StopRange, obj.GameObjectId, fresh: false);
        _log.Info($"[Nav] Auto-Lauf: umgebogen auf lebendes '{name}' (id={obj.GameObjectId:X}).");
    }

    public AutoWalkService(
        IDalamudPluginInterface pluginInterface,
        IObjectTable objectTable,
        ITargetManager targetManager,
        IClientState clientState,
        TolkService tolk,
        Configuration config,
        PlacesService places,
        RouteService routes,
        TrailService trails,
        MeshBridgeService? bridges,
        ObjectNameService objectNames,
        IPluginLog log)
    {
        _objectTable = objectTable;
        _bridges = bridges;
        _targetManager = targetManager;
        _clientState = clientState;
        _tolk = tolk;
        _config = config;
        _places = places;
        _routes = routes;
        _trails = trails;
        _objectNames = objectNames;
        _log = log;
        _nav = new NavmeshIpc(pluginInterface, log);
    }

    // ── Höhen auf dem Netz suchen ────────────────────────────────────

    /// <summary>
    /// [Tiefes Gewoelbe] Legt einen Punkt auf eine Stelle, die auf dem Netz auch wirklich ERREICHBAR ist -
    /// nicht bloss auf die naechstgelegene Stelle darauf.
    ///
    /// Der aufgezeichnete Punkt eines Gewoelbe-Raumes ist der Ursprung des Raum-Moduls in
    /// der Layout-Datei des Spiels und kann in einer Wand oder einem Pfeiler liegen.
    /// NearestPoint gaebe bereitwillig einen Netzpunkt auf der ANDEREN Seite dieser Wand
    /// zurueck, und der Lauf endet dann einen Raum entfernt davor. NearestPointReachable
    /// stellt vnavmesh die staerkere Frage, der Zielpunkt liegt also dort, wo der Spieler
    /// hinkommt, und die Wegsuche findet die Tuer von selbst.
    ///
    /// Faellt auf <see cref="ResolveFloorPoint"/> zurueck, das jedes andere Ziel im Plugin
    /// benutzt - ein Netz, das die staerkere Frage nicht beantworten kann, laesst das
    /// Verhalten also genau so, wie es war.
    /// </summary>
    public Vector3? ResolveReachablePoint(Vector3 approximate)
    {
        if (!_nav.IsReady) return null;

        var reachable = _nav.NearestPointReachable(approximate, 20f, 10f);
        if (reachable.HasValue)
        {
            _log.Info($"[Orte] NearestPointReachable ({Fmt(approximate)}) -> ({Fmt(reachable.Value)})");
            return reachable;
        }
        return ResolveFloorPoint(approximate);
    }

    /// <summary>
    /// Is there reachable mesh RIGHT HERE? Same question as
    /// <see cref="ResolveReachablePoint"/>, but with a tight search radius and no
    /// fallback, so a point standing in scenery answers null instead of being
    /// shifted metres away. Used to sort candidates (see ZoneBorderService); the
    /// wide-radius version above is for resolving a destination that is already
    /// settled.
    /// </summary>
    public Vector3? ProbeReachable(Vector3 point, float halfExtentXZ, float halfExtentY)
        => _nav.IsReady ? _nav.NearestPointReachable(point, halfExtentXZ, halfExtentY) : null;

    /// <summary>
    /// Ziel unter einem Vorsprung: liefert den naechsten Netzpunkt auf ZIELHOEHE,
    /// wenn an der Zielstelle selbst nur das Stockwerk darueber im Netz steht.
    /// Antwortet false fuer jeden gewoehnlichen Lauf.
    ///
    /// <para>
    /// WARUM DAS NOETIG IST. Die Wegsuche bekommt die rohe Zielposition und sucht
    /// sich das raeumlich naechstgelegene Polygon dazu - Hoehe zaehlt dabei wie
    /// jede andere Richtung. Steht das Ziel unter einer Bruecke, in einer
    /// Unterfuehrung oder in einem Keller, ist das naechste Polygon die Decke
    /// DARUEBER, und der Lauf endet oben statt unten. Gemessen am 2026-08-23 in
    /// Coerthas: der Quest-NPC Wedge steht unter einer Bruecke, das Netz an seinen
    /// Koordinaten liegt 2,6 m ueber ihm, und der Auto-Lauf setzte den Spieler
    /// aufs Bruecken-Deck. Er konnte den NPC von dort weder erreichen noch sehen,
    /// warum.
    /// </para>
    ///
    /// <para>
    /// DIE UMLEITUNG GREIFT NUR, wenn alle drei Bedingungen zutreffen: an der
    /// Zielstelle liegt Netz, es liegt mindestens <see cref="CeilingClearance"/>
    /// ueber dem Ziel, und im Umkreis von <see cref="CeilingDetourRadius"/> gibt es
    /// Netz auf Zielhoehe. Ein Ziel, das legitim erhoeht steht (Podest, Mauerkrone)
    /// oder das gar kein Netz in der Naehe hat, faellt durch alle drei und laeuft
    /// unveraendert weiter wie bisher.
    /// </para>
    /// </summary>
    /// <param name="destination">Die rohe Zielposition, wie der Aufrufer sie kennt.</param>
    /// <param name="ground">Der Ersatzpunkt auf Zielhoehe.</param>
    /// <param name="lift">Wie hoch das Netz an der Zielstelle ueber dem Ziel liegt.</param>
    /// <remarks>Oeffentlich, weil die Gehhilfe (<see cref="NavigationService"/>)
    /// dieselbe Frage stellt: sie fuehrt den Spieler zu Fuss zum selben Punkt, den
    /// der Auto-Lauf ansteuern wuerde, und duerfte ihn nicht aufs Dach schicken,
    /// nur weil er diesmal selbst laeuft.</remarks>
    public bool TryStepOutFromUnderCeiling(Vector3 destination, out Vector3 ground, out float lift)
    {
        ground = default;
        lift = 0f;
        if (!_nav.IsReady) return false;

        // Was liegt an der Zielstelle auf dem Netz?
        if (_nav.NearestPoint(destination, CeilingProbeXZ, CeilingProbeY) is not { } above) return false;

        lift = above.Y - destination.Y;
        if (lift < CeilingClearance) return false;   // Netz auf Zielhoehe: nichts zu tun

        // DAS HOEHENFENSTER FILTERT NICHT. Naheliegend waere jetzt eine einzige
        // Abfrage mit weitem XZ und duenner Hoehenscheibe. Sie liefert das falsche
        // Ergebnis, offline gegen den Netz-Cache gemessen (2026-08-23): mit
        // Halbmass 15 m / 1,5 m um Wedge kam wieder das Bruecken-Deck 2,65 m ueber
        // ihm heraus. Grund ist Detours FindNearestPoly - das Halbmass sucht
        // KANDIDATEN-Polygone ueber deren Bounding-Box aus, und ein geneigtes
        // Deck-Polygon reicht mit seiner Box in die Scheibe hinein; danach gewinnt
        // schlicht der raeumlich naechste Punkt, und das ist die Decke.
        //
        // Verlaesslich ist nur die Pruefung am ERGEBNIS. Also den Abfragepunkt
        // selbst verschieben: Ringe um das Ziel, und jede Antwort, die nicht auf
        // Zielhoehe liegt, wird verworfen. Von innen nach aussen, der erste Ring
        // mit Treffern gewinnt - der naechstgelegene Boden ist der, von dem aus der
        // Spieler das Ziel noch erreichen kann.
        for (var radius = CeilingRingStep; radius <= CeilingDetourRadius + 0.01f; radius += CeilingRingStep)
        {
            var best = default(Vector3?);
            var bestDistance = float.MaxValue;

            for (var spoke = 0; spoke < CeilingSpokes; spoke++)
            {
                var angle = spoke * 2f * MathF.PI / CeilingSpokes;
                var probe = destination + new Vector3(MathF.Sin(angle) * radius, 0f, MathF.Cos(angle) * radius);

                if (_nav.NearestPoint(probe, CeilingRingStep / 2f, CeilingClearance) is not { } hit) continue;

                var rise = MathF.Abs(hit.Y - destination.Y);
                if (rise > CeilingClearance) continue;   // wieder ein Stockwerk daneben

                // Hoehenunterschied zaehlt wie Weg, statt wie in der Luftlinie nur
                // quadratisch einzugehen. Am gemessenen Fall entscheidet genau das:
                // ein Punkt auf der Boeschung 1,05 m ueber dem NPC lag 3,99 m weit,
                // der Punkt auf SEINER Ebene 4,05 m - die Luftlinie haette also die
                // Boeschung gewaehlt, obwohl der Spieler von dort ueber eine Stufe
                // hinweg mit ihm reden muesste. Von der Ebene aus ist es bestaetigt
                // gegangen (2026-08-23).
                var flat = Vector2.Distance(new Vector2(destination.X, destination.Z), new Vector2(hit.X, hit.Z));
                var cost = flat + rise;
                if (cost >= bestDistance) continue;
                bestDistance = cost;
                best = hit;
            }

            if (best is { } found)
            {
                ground = found;
                return true;
            }
        }

        // Netz nur ueber dem Ziel, keines auf seiner Hoehe: der Lauf geht wie bisher
        // dorthin, wo die Wegsuche hinfuehrt. Die Zeile steht trotzdem im Log - sie
        // ist der Unterschied zwischen "unerklaerlich oben gelandet" und einer
        // Stelle, an der man nachmessen kann.
        _log.Info($"[Vorsprung] Ziel ({Fmt(destination)}) liegt {lift:F1} m unter dem Netz, " +
                  $"aber im Umkreis von {CeilingDetourRadius:F0} m gibt es keinen Boden auf Zielhoehe.");
        return false;
    }

    /// <summary>How far around the destination the floor is measured, in metres.
    /// Covers one building. A drop further away is a different place.</summary>
    private const float DescentRadius = 16f;

    /// <summary>Grid step for that measurement. Narrower than a stair opening
    /// would miss it; wider than this starts to skip a single flight of stairs.</summary>
    private const float DescentStep = 1.5f;

    /// <summary>A measured opening counts only when a current-floor mesh point
    /// stands this close to it. Farther than that, the opening is not a place
    /// the player can walk to.</summary>
    private const float DescentLinkMetres = 2f;

    /// <summary>
    /// When <paramref name="destination"/> is on another storey, picks a point on
    /// the player's current floor. Returns false when both points already share
    /// a storey: the caller keeps the ordinary walk.
    /// </summary>
    /// <param name="walkTo">Where Numpad 3 may walk. A reachable higher floor when the
    /// marker floats above a slope. Never the floating point itself.</param>
    /// <param name="descentFound">True only when a collision ray hit the destination
    /// floor beside a current-floor mesh point.</param>
    public bool TryApproachOnThisFloor(Vector3 player, Vector3 destination, out Vector3 walkTo, out bool descentFound)
    {
        walkTo = player;
        descentFound = false;
        if (!_nav.IsReady) return false;
        if (!FloorGap.IsOtherStorey(player.Y, destination.Y)) return false;

        // A point the mesh can already reach at the destination's own height is an
        // ordinary walk: a hill, a ramp, a platform. The author ground-walk calls
        // pass the destination through unchanged. Only a reachable answer on
        // another storey, with mesh at the destination that the player cannot
        // reach, is the disconnected floor (territory 397).
        var onLevel = _nav.NearestPointReachable(destination, 2f, FloorGap.StoreyMetres);
        if (onLevel is { } level && !FloorGap.IsOtherStorey(level.Y, destination.Y))
            return false;

        var wide = _nav.NearestPointReachable(destination, 20f, 10f);
        if (wide is not { } other || !FloorGap.IsOtherStorey(other.Y, destination.Y))
            return false;

        var standY = player.Y;
        var goingDown = destination.Y < standY;
        // The wide answer dropped under a marker that floats above the slope.
        // That is not an unreachable upper floor, but walking to the drop puts
        // the player further from the marker than the ground they are on.
        var floatAboveMesh = !goingDown && FloorGap.IsOtherStorey(other.Y, destination.Y) && other.Y < destination.Y;
        if (!DestinationFloorIsUnreachable(destination) && !floatAboveMesh)
            return false;

        var floors = new List<Vector3>();
        var holes = new List<FloorGap.FloorHole>();
        var started = DateTime.UtcNow;

        if (goingDown)
        {
            try
            {
                MeasureFloorOpenings(destination, standY, floors, holes);
            }
            catch (Exception ex)
            {
                // The collision scene is a game API. A failed read is not a floor.
                _log.Warning(ex, "[Abgang] Kollisionsabfrage fehlgeschlagen");
                holes.Clear();
            }
        }

        var chosen = FloorGap.ChooseDescent(standY, destination, floors, holes, DescentLinkMetres);
        if (chosen is { } walk)
        {
            var reachable = _nav.NearestPointReachable(walk, DescentLinkMetres, FloorGap.StoreyMetres);
            if (reachable is { } ok && !FloorGap.IsOtherStorey(ok.Y, standY))
            {
                walkTo = ok;
                descentFound = true;
                _log.Info($"[Abgang] Oeffnung zur Zielhoehe {destination.Y:F1}, " +
                          $"Laufpunkt ({Fmt(ok)}), {holes.Count} Treffer, " +
                          $"{(DateTime.UtcNow - started).TotalMilliseconds:F0} ms.");
                return true;
            }

            _log.Info($"[Abgang] Oeffnung bei ({Fmt(walk)}) liegt nicht auf dem erreichbaren Boden.");
        }

        // Up a slope the nearest mesh point is the bottom. A sample closer to
        // the marker's height is the place the talk can reach.
        if (!goingDown)
        {
            var nearer = ClosestHeightStand(destination, other);
            if (FloorGap.IsOtherStorey(nearer.Y, other.Y))
            {
                walkTo = nearer;
                _log.Info($"[Hoehe] Ziel ({Fmt(destination)}) liegt ueber dem Netz ({Fmt(other)}). " +
                          $"Stand naeher an der Hoehe: ({Fmt(nearer)}).");
                return true;
            }
        }

        var approach = _nav.NearestPoint(new Vector3(destination.X, standY, destination.Z), 8f, FloorGap.StoreyMetres)
                    ?? _nav.NearestPointReachable(new Vector3(destination.X, standY, destination.Z), 20f, FloorGap.StoreyMetres);
        if (approach is not { } point || FloorGap.IsOtherStorey(point.Y, standY))
        {
            // No point on this floor near the target. Returning the player's own
            // position here made the caller announce "already there" while the
            // target was hundreds of metres away. The ordinary walk is the honest
            // answer: the mesh path either reaches it or reports the gap.
            _log.Info($"[Abgang] Keine Oeffnung auf Zielhoehe {destination.Y:F1} und kein Laufpunkt " +
                      $"auf dieser Ebene nahe am Ziel - normaler Lauf.");
            return false;
        }

        walkTo = point;
        _log.Info($"[Abgang] Keine Oeffnung auf Zielhoehe {destination.Y:F1}. " +
                  $"Laufpunkt ({Fmt(walkTo)}), Bodenpunkte {floors.Count}, " +
                  $"{(DateTime.UtcNow - started).TotalMilliseconds:F0} ms.");
        return true;
    }

    /// <summary>
    /// Samples a ring around <paramref name="destination"/> and keeps the mesh
    /// point closest to that height. The centre query is the fallen point the
    /// caller already has; rings catch the slope above it.
    /// </summary>
    private Vector3 ClosestHeightStand(Vector3 destination, Vector3 fallen)
    {
        var samples = new List<Vector3>();
        for (var radius = 2f; radius <= DescentRadius; radius += 2f)
        {
            for (var spoke = 0; spoke < 8; spoke++)
            {
                var angle = spoke * 2f * MathF.PI / 8f;
                var probe = destination + new Vector3(MathF.Sin(angle) * radius, 0f, MathF.Cos(angle) * radius);
                if (_nav.NearestPointReachable(probe, 2f, 8f) is { } hit)
                    samples.Add(hit);
            }
        }

        return FloorGap.ChooseNearerHeight(destination, fallen, samples);
    }

    /// <summary>
    /// True when some mesh sits on the destination storey and none of it is reachable.
    /// A single query can answer with the storey above, because the mesh search
    /// uses polygon bounds. The result height is what counts, same as the overhang check.
    /// </summary>
    private bool DestinationFloorIsUnreachable(Vector3 destination)
    {
        var found = FloorAt(destination, destination);
        for (var spoke = 0; spoke < 4 && !found; spoke++)
        {
            var angle = spoke * MathF.PI / 2f;
            var probe = destination + new Vector3(MathF.Sin(angle) * 3f, 0f, MathF.Cos(angle) * 3f);
            found = FloorAt(probe, destination);
        }

        if (!found) return false;

        var reachable = _nav.NearestPointReachable(destination, 8f, FloorGap.StoreyMetres);
        return reachable is not { } point || FloorGap.IsOtherStorey(point.Y, destination.Y);
    }

    private bool FloorAt(Vector3 probe, Vector3 destination)
    {
        if (_nav.NearestPoint(probe, 2f, FloorGap.StoreyMetres) is not { } hit) return false;
        return !FloorGap.IsOtherStorey(hit.Y, destination.Y);
    }

    /// <summary>
    /// Grid around the destination. A cell whose mesh is on this floor is walkable.
    /// A cell without that mesh is asked for its first floor. The ray does not
    /// continue through the boards.
    /// </summary>
    private void MeasureFloorOpenings(Vector3 destination, float standY, List<Vector3> floors, List<FloorGap.FloorHole> holes)
    {
        var steps = (int)MathF.Ceiling(DescentRadius / DescentStep);
        for (var iz = -steps; iz <= steps; iz++)
        for (var ix = -steps; ix <= steps; ix++)
        {
            var x = destination.X + ix * DescentStep;
            var z = destination.Z + iz * DescentStep;
            var dx = x - destination.X;
            var dz = z - destination.Z;
            if (dx * dx + dz * dz > DescentRadius * DescentRadius) continue;

            ClassifyFloorProbe(new Vector3(x, standY, z), standY, destination.Y, DescentStep * 0.5f, floors, holes);
        }
    }

    /// <summary>
    /// A probe on this floor is walkable. A probe without that mesh is asked for
    /// its first floor. The ray does not continue through the boards.
    /// </summary>
    private void ClassifyFloorProbe(
        Vector3 probe, float standY, float destinationY, float meshRadius,
        List<Vector3> floors, List<FloorGap.FloorHole> holes)
    {
        var mesh = _nav.NearestPoint(probe, meshRadius, FloorGap.StoreyMetres);
        if (mesh is { } onFloor
            && !FloorGap.IsOtherStorey(onFloor.Y, standY)
            && Vector2.Distance(new Vector2(onFloor.X, onFloor.Z), new Vector2(probe.X, probe.Z)) <= meshRadius)
        {
            floors.Add(onFloor);
            return;
        }

        if (FloorDropProbe.FirstFloorY(probe, destinationY) is { } floorY)
            holes.Add(new FloorGap.FloorHole(probe, floorY));
    }

    /// <summary>
    /// Resolves the walkable height for a 2D map position (map markers carry
    /// no Y). Uses the given height as the search origin. Returns null if
    /// vnavmesh is missing/not ready or no floor exists near the point.
    /// </summary>
    public Vector3? ResolveFloorPoint(Vector3 approximate)
    {
        if (!_nav.IsReady) return null;

        // Prefer NearestPoint with a bounded vertical extent: it stays near the
        // given height instead of dropping to a lower floor. 10 m XZ covers
        // markers a little off the path, 10 m Y catches small level changes
        // without falling through to a floor tens of metres below.
        var nearest = _nav.NearestPoint(approximate, 10f, 10f);
        if (nearest.HasValue)
        {
            _log.Info($"[Orte] NearestPoint ({Fmt(approximate)}) -> ({Fmt(nearest.Value)})");
            return nearest;
        }

        // Second pass with a tall column: 2D markers use the PLAYER's height as
        // reference, but a target hundreds of metres away can sit on very
        // different ground (log 2026-07-13: aetheryte 0.5 km off failed with the
        // +-10 m box). NearestPoint returns the point CLOSEST to the input, so
        // with several levels the one nearest the reference height still wins -
        // unlike PointOnFloor's blind down-cast (bridge trap, V4.41).
        nearest = _nav.NearestPoint(approximate, 10f, 100f);
        if (nearest.HasValue)
        {
            _log.Info($"[Orte] NearestPoint (hohe Säule) ({Fmt(approximate)}) -> ({Fmt(nearest.Value)})");
            return nearest;
        }

        // Last resort when no mesh sits near the height at all.
        var floor = _nav.PointOnFloor(approximate, 5f);
        _log.Info($"[Orte] NearestPoint leer, PointOnFloor ({Fmt(approximate)}) -> " +
                  (floor.HasValue ? $"({Fmt(floor.Value)})" : "null"));
        return floor;
    }

    /// <summary>
    /// Resolves a fishing spot's WATER-CENTRE position to the nearest walkable
    /// bank you can cast from. Fishing spots sit in the middle of the water where
    /// no mesh exists, so the generic <see cref="ResolveFloorPoint"/> either finds
    /// nothing or snaps to a lakebed far below. Here we search a WIDE horizontal
    /// area (banks can be tens of metres from the centre) but a THIN vertical slab
    /// around the player's height, so the result is the bank at water level.
    /// </summary>
    public Vector3? ResolveNearestBank(Vector3 waterCentre)
    {
        if (!_nav.IsReady) return null;

        var bank = _nav.NearestPoint(waterCentre, 75f, 8f);
        _log.Info($"[Angeln] Ufer: NearestPoint ({Fmt(waterCentre)}) -> " +
                  (bank.HasValue ? $"({Fmt(bank.Value)})" : "null"));
        return bank;
    }

    // ── Auto-Lauf starten und beenden ────────────────────────────────

    /// <summary>Starts the auto-walk to the current game target, or stops a running one.</summary>
    public void Toggle()
    {
        StopFollowQuiet();   // a one-shot walk cancels a running follow (shared vnavmesh)

        if (IsActive)
        {
            Finish(AccessibilityStrings.AutoWalkStopped, "vom Spieler gestoppt");
            return;
        }

        var target = _targetManager.Target ?? _targetManager.SoftTarget;
        if (target == null)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.NoTargetSelectN);
            return;
        }

        // Describe, not Name.TextValue. The raw name is empty for a whole class
        // of objects and is sometimes a bare icon glyph, which the speaker
        // sanitizes away - in the housing wards that produced "Laufe zu ." with
        // no object at all in it (log 2026-08-15 15:56, garden bed 40000591).
        // Describe is the one place that knows the sheet names, the icon-named
        // objects and the honest "Objekt ohne Namen" stand-in.
        // Neuer Auftrag des Spielers, also neuer Flugversuch. Der Riegel wird HIER
        // geloest und nicht in Begin: der Rueckfall auf den Bodenweg ruft Begin
        // selbst wieder auf, und dort geloest waere er wirkungslos.
        _flightDeclined = false;
        _millDoorDone = false;
        // A game object carries its real height.
        _destinationHeightIsGuess = false;

        Begin(target.Position, _objectNames.Describe(target), StopRange, target.GameObjectId);
    }

    /// <summary>
    /// Starts the auto-walk to a fixed world position (quest markers and waypoints
    /// have no game object to target), or stops a running one. The caller passes
    /// the final stop range: tight for locations so the player arrives on the spot,
    /// tighter still for zone transitions so they trigger. The position should
    /// already be snapped onto the walkable mesh.
    /// </summary>
    /// <param name="heightIsGuess">True when the height came from 2D map data
    /// (places, map pins, pasted coordinates). Such a height is not evidence of
    /// another storey, so the floor-gap handling is skipped.</param>
    public void ToggleToPosition(Vector3 position, string name, float stopRange, bool isZoneTransition = false,
                                 Vector3? faceAt = null, bool heightIsGuess = false)
    {
        _destinationIsTransition = isZoneTransition;
        _destinationHeightIsGuess = heightIsGuess;
        StopFollowQuiet();

        if (IsActive)
        {
            Finish(AccessibilityStrings.AutoWalkStopped, "vom Spieler gestoppt");
            return;
        }

        _flightDeclined = false;   // neuer Auftrag, neuer Flugversuch - siehe Toggle
        _millDoorDone = false;
        Begin(position, name, stopRange, 0, faceAt: faceAt);
    }

    /// <summary>
    /// Requests the path and enters <see cref="Phase.Starting"/>. Stops whatever
    /// vnavmesh was doing FIRST: a leftover path (quite possibly a stuck-retry
    /// cycle re-arming itself once a second) would otherwise both steer the
    /// character and make our own status reads describe the wrong walk.
    /// </summary>
    /// <param name="fresh">False when this is the continuation of a walk that was
    /// interrupted by a trail crossing: the "walking to X" line would repeat, and
    /// the trails already used must stay used so a crossing cannot be taken in a
    /// loop.</param>
    /// <param name="leg">A crossing to walk to and drive first; the walk then
    /// continues to <paramref name="destination"/>. Only for continuations.</param>
    private void Begin(Vector3 destination, string name, float stopRange, ulong targetId, bool fresh = true,
                       Vector3? faceAt = null, BridgeLeg? leg = null)
    {
        var player = _objectTable.LocalPlayer;
        if (player == null) return;

        if (fresh)
        {
            // A fresh order replaces the previous look-at. Continuations keep it,
            // or a trail crossing would forget the crystal.
            _faceAt = faceAt;
            _usedTrails.Clear();
            _reengageCount = 0;
            _reengageBestDistance = float.MaxValue;
            _millDoorReal = null;
            _millDoorResume = false;
            _recordedLower = false;
            _trailArrivalOverride = null;
            _remainingLegs.Clear();
            _planner = null;
        }

        if (!_nav.IsReady)
        {
            // Absent plugin and "mesh still building" are different problems and
            // get different advice; LastCallFailed tells them apart.
            var progress = _nav.BuildProgress;
            if (_nav.LastCallFailed)
            {
                _log.Warning("[Nav] Auto-Lauf: vnavmesh antwortet nicht (Plugin installiert und aktiv?)");
                _tolk.SpeakInterrupt(AccessibilityStrings.AutoWalkUnavailable);
            }
            else
            {
                _tolk.SpeakInterrupt(progress >= 0
                    ? AccessibilityStrings.MeshStillLoading(progress * 100)
                    : AccessibilityStrings.MeshNotReady);
            }
            return;
        }

        // Ab hier ist der Lauf ein Bodenlauf, bis BeginFlightPath etwas anderes
        // sagt. Ohne diese Zeile bliebe das Flug-Flag eines vorherigen Laufs
        // stehen und der naechste Bodenlauf ueberspraenge alle Netzlücken-Umwege.
        _flying = false;

        // Fliegt der Spieler gerade? Dann den Flugpfad nehmen. Die Frage faellt
        // HIER, vor allem anderen: ein Flug ueberspringt die Vorsprung-Umleitung,
        // die Bruecken und die Spuren gleich mit, weil die alle Loesungen fuer
        // Probleme des Bodennetzes sind, die es im Luftraum nicht gibt.
        if (fresh && ShouldFly())
        {
            BeginFlightPath(destination, name, stopRange, targetId);
            return;
        }

        // Steht das Ziel unter etwas Begehbarem? Dann ist der Punkt, den die
        // Wegsuche daraus machen wuerde, das Stockwerk darueber. BEVOR die
        // Entfernung geprueft wird: von der Bruecke aus ist das Ziel wenige Meter
        // weit weg, und "du bist schon da" waere die falscheste aller Auskuenfte
        // fuer jemanden, der oben steht und unten hin will.
        // Eine ganze Etage ist kein Vorsprung. Der Lauf bleibt auf diesem Boden
        // und sagt nicht, das Ziel sei erreicht.
        var ceilingDetour = 0f;
        if (fresh)
        {
            _ceilingDestination = null;
            _floorGapReal = null;
            _floorGapDescent = false;
            // The mill door is a same-floor gap in front of the other-storey target.
            // Measuring the drop first would aim at the upper floor inside the house,
            // which this mesh does not connect to the outside.
            if (!_millDoorDone
                && GorgagneDoor.NeedsCrossing((ushort)_clientState.TerritoryType, player.Position, destination))
            {
                _millDoorReal = destination;
                _millDoorStop = stopRange;
                _millDoorTargetId = targetId;
                _log.Info($"[Tuer] {name} ({Fmt(destination)}) liegt hinter der Muehlentuer. " +
                          $"Erst nach ({Fmt(GorgagneDoor.Outside)}), dann geradeaus nach ({Fmt(GorgagneDoor.Inside)}).");
                if (GorgagneDoor.OnRecordedSpan(player.Position)
                    || Vector3.Distance(player.Position, GorgagneDoor.Outside) <= GorgagneDoor.EntryMetres)
                {
                    _targetName = name;
                    StartMillDoorStraight(player.Position);
                    return;
                }

                destination = GorgagneDoor.Outside;
                stopRange = GorgagneDoor.EntryMetres;
                targetId = 0;
            }
            else if (GorgagneDoor.WalkLowerPoint((ushort)_clientState.TerritoryType, player.Position, destination))
            {
                _targetName = name;
                StartRecordedLower(player.Position, destination, stopRange, targetId);
                return;
            }
            // A guessed height is not another storey. Sonnenwind (Western Thanalan,
            // 2026-11-11): map height 30.8, player on 45.0, 568 m away - the
            // floor search found no opening and walked the player to where they
            // stood, eight times "already there".
            else if (!_destinationHeightIsGuess
                     && TryApproachOnThisFloor(player.Position, destination, out var floorWalk, out var descent))
            {
                _floorGapReal = destination;
                _floorGapDescent = descent;
                destination = floorWalk;
                targetId = 0;
            }
            else if (TryStepOutFromUnderCeiling(destination, out var ground, out var lift))
            {
                ceilingDetour = Vector3.Distance(destination, ground);
                _log.Info($"[Vorsprung] {name} ({Fmt(destination)}) liegt {lift:F1} m unter dem Netz - " +
                          $"laufe stattdessen zu ({Fmt(ground)}), {ceilingDetour:F1} m daneben.");
                _ceilingDestination = destination;
                destination = ground;
                // Sonst zoege WalkingUpdate die Objektposition jeden Frame zurueck
                // und der Lauf zielte wieder auf den Punkt unter dem Vorsprung.
                targetId = 0;
            }
        }

        var distance = Vector3.Distance(player.Position, destination);
        // A walk to a crossing is not at its target just because the target is
        // close: Aimebert stood 4 m above the player, on the far side of the step.
        if (leg == null && distance <= stopRange)
        {
            // Already there - starting a walk would be a no-op the player has to
            // wait out, and vnavmesh would report an immediate end that reads
            // like a failure. Another storey is not "already there".
            _log.Info($"[Nav] Auto-Lauf: schon am Ziel {name} (dist={distance:F1} <= {stopRange:F1}).");
            // Standing there is not the same as facing it: without this the player
            // is at the door and still looking at a wall.
            if (_floorGapReal is { } real)
            {
                // The walk point is here. _destPosition still belongs to the previous
                // walk, so the height is read from the real target directly.
                var rise = real.Y - player.Position.Y;
                var flat = Vector2.Distance(new Vector2(player.Position.X, player.Position.Z), new Vector2(real.X, real.Z));
                var bearing = RouteService.CompassWord(player.Position, real);
                FacingService.FaceTowards(player, real);
                _tolk.SpeakInterrupt(_floorGapDescent
                    ? AccessibilityStrings.DescentHere(name, flat, bearing, rise)
                    : AccessibilityStrings.NoStoreyLinkMeasured(name, flat, bearing, rise));
                return;
            }

            // The mesh stop is not the crystal. Moglingen's floor point sits a
            // few metres beside the object, so facing that point looks away
            // from it (log 2026-10-31, then "Du kannst das Ziel nicht sehen.").
            FacingService.FaceTowards(player, LookGoal(destination));
            _tolk.SpeakInterrupt(AccessibilityStrings.AlreadyAtTarget(name));
            return;
        }

        // Crossings are decided in ONE place now: TryBridgePartialPath, from the
        // path vnavmesh actually returns, through BridgePlanner. The seed-based
        // pre-check that used to sit here (Query.Mesh.NearestPointReachable)
        // answers "reachable from vnavmesh's seeds", not "from the player": it is
        // silent in zones without seeds (Neu-Gridania, 2026-08-22) and wrong on a
        // detached ledge, where it sent the player back up to the bridge twice
        // (log 2026-11-28 11:05:33 and 11:42:33, Aimebert).
        var crossing = default(IReadOnlyList<Vector3>);
        var crossingName = string.Empty;
        var walkTo = destination;
        var walkStopRange = stopRange;
        if (leg != null)
        {
            crossing = new[] { leg.From, leg.To };
            crossingName = leg.Name;
            walkTo = leg.From;
            walkStopRange = BridgeEntryStopRange;
            distance = Vector3.Distance(player.Position, walkTo);
            _log.Info($"[Nav] Auto-Lauf: {name} - erst zur Bruecke '{leg.Name}' ({Fmt(leg.From)}), " +
                      $"danach noch {_remainingLegs.Count} weitere. {leg.Evidence}");
        }

        _nav.Stop();

        if (!_nav.MoveCloseTo(walkTo, walkStopRange))
        {
            _tolk.SpeakInterrupt(_nav.LastCallFailed
                ? AccessibilityStrings.AutoWalkUnavailable
                : AccessibilityStrings.PathfindBusy);
            return;
        }

        _pendingCrossing = crossing;
        _pendingCrossingName = crossingName;
        _crossingDestination = crossing != null ? destination : null;
        _crossingStopRange = stopRange;

        _targetId = crossing != null ? 0 : targetId;   // the bridge entry is not the target object
        _targetName = name;
        _destPosition = walkTo;
        _stopRange = walkStopRange;
        _startTerritory = (ushort)_clientState.TerritoryType;

        _phase = Phase.Starting;
        _startedAt = DateTime.UtcNow;
        _lastPosition = player.Position;
        _lastMoveAt = _startedAt;
        _lastProgressDistance = distance;
        _bestDistance = distance;
        _lastApproachAt = _startedAt;
        _lastDiagAt = _startedAt;
        _pathQuiet = false;
        _routeSpoken = false;
        _pathShortfall = null;
        _guardWarned = false;
        _lastWaypointCount = 0;
        // Only a fresh walk may go looking for a bridge. A continuation is already
        // ON one (or came off one), and re-checking would send it back.
        _partialPathChecked = !fresh || crossing != null;

        _log.Info($"[Nav] Auto-Lauf: gestartet zu {name} (id={targetId:X}, stopRange={stopRange:F1}, " +
                  $"dist={distance:F1}, neu={fresh})");
        if (fresh)
            _tolk.SpeakInterrupt(StartSpeech(name, ceilingDetour));
    }

    // ── Fliegen ──────────────────────────────────────────────────────

    /// <summary>
    /// Whether this walk should be a flight: ONLY when the player is already in
    /// the air, having summoned a mount and taken off themselves.
    ///
    /// <para>
    /// USER'S CALL, 2026-09-01, replacing a version in which the plugin summoned a
    /// mount and took off by itself: "mach das mal so das man das reittier manuell
    /// rufen muss und selber los fliegen muss denn so bekommen leute die noch
    /// nicht fliegen koennen keine probleme". Whoever cannot fly yet never touches
    /// any of this - their walk is exactly the walk it was before V5.96.
    /// </para>
    ///
    /// <para>
    /// It also disposes of a question this plugin could not answer. Whether the
    /// character is ALLOWED to fly here would have needed
    /// <c>IsAetherCurrentZoneComplete</c>, whose behaviour in the base game's zones
    /// was never measured - they all share aether current set 19, yet have no
    /// currents to collect. A character who IS airborne has settled that question
    /// by being airborne. The game is the authority, not our prediction.
    /// </para>
    ///
    /// <para>
    /// No distance threshold either: in the air a ground path is not slower, it is
    /// WRONG. vnavmesh would steer along the walkable surface far below and drive
    /// the mount through whatever stands in between.
    /// </para>
    /// </summary>
    private bool ShouldFly()
    {
        if (_flight == null) return false;
        if (!_config.AutoWalkFlyEnabled) return false;
        // Schon versucht, hat nicht getragen - siehe _flightDeclined.
        if (_flightDeclined) return false;

        // Die eine Bedingung. Am Boden wird gelaufen, ohne Wenn und Aber.
        if (!_flight.IsInFlight) return false;

        // Baut vnavmesh hier ueberhaupt einen Luftraum? Ohne Volumen antwortet
        // PathfindVolume mit einer leeren Liste und der Lauf stuende still. Diese
        // Pruefung bleibt, weil sie NICHT den Spieler betrifft, sondern das
        // Wegenetz - fliegen darf er hier nachweislich, er tut es ja gerade.
        if (!_flight.HasFlightRoutes)
        {
            _log.Info("[Flug] Spieler fliegt, aber vnavmesh baut fuer dieses Gebiet " +
                      "kein Flugvolumen - laufe.");
            return false;
        }

        return true;
    }

    /// <summary>
    /// Requests the FLYING path and enters <see cref="Phase.Starting"/>.
    ///
    /// <para>
    /// Deliberately much shorter than <see cref="Begin"/>: bridges, recorded trails
    /// and the under-an-overhang detour all exist to work around holes in the
    /// WALKABLE mesh, and the voxel volume has none of those holes. Running them
    /// on a flight would send it to a ground bridge it does not need.
    /// </para>
    /// </summary>
    private void BeginFlightPath(Vector3 destination, string name, float stopRange, ulong targetId)
    {
        var player = _objectTable.LocalPlayer;
        if (player == null) { Finish(null, "Spieler weg"); return; }

        var distance = Vector3.Distance(player.Position, destination);

        _nav.Stop();

        if (!_nav.MoveCloseTo(destination, stopRange, fly: true))
        {
            // WARUM HIER UNTERSCHIEDEN WIRD: "abgelehnt" hat zwei ganz
            // verschiedene Bedeutungen. AsyncMoveRequest.MoveTo gibt false zurueck,
            // solange eine Suche laeuft ("Pathfinding task is in progress...", im
            // Log vom 2026-09-01 viermal). Diesen Fall auf den Bodenweg umzuleiten
            // war falsch: die alte Suche rechnet weiter, liefert ihren Pfad und
            // steuert dann gegen den Bodenlauf. Ein Abbruch ist nicht moeglich,
            // also wird gewartet statt ausgewichen.
            if (_nav.PathfindInProgress)
            {
                _log.Info("[Flug] Wegsuche laeuft noch - neuer Auftrag nicht angenommen.");
                _tolk.SpeakInterrupt(AccessibilityStrings.PathSearchStillBusy);
                Finish(null, "Wegsuche belegt");
                return;
            }

            // Es rechnet nichts - die Ablehnung kam also nicht aus der
            // Warteschlange, sondern vnavmesh ist nicht erreichbar. Zu Fuss weiter
            // statt schweigend stehen: der Spieler hat einen Lauf angefordert,
            // nicht einen Flug.
            _log.Info("[Flug] Wegsuche abgelehnt - laufe stattdessen.");
            _tolk.SpeakInterrupt(AccessibilityStrings.NoFlightPathWalkingInstead);
            _flying = false;
            _flightDeclined = true;
            Begin(destination, name, stopRange, targetId);
            return;
        }

        _flying = true;

        // Ein Flug nimmt keine Bruecke und keine Spur - siehe oben.
        _pendingCrossing = null;
        _crossingDestination = null;
        _ceilingDestination = null;
        _partialPathChecked = true;

        _targetId = targetId;
        _targetName = name;
        _destPosition = destination;
        _stopRange = stopRange;
        _startTerritory = (ushort)_clientState.TerritoryType;

        _phase = Phase.Starting;
        _startedAt = DateTime.UtcNow;
        _lastPosition = player.Position;
        _lastMoveAt = _startedAt;
        _lastProgressDistance = distance;
        _bestDistance = distance;
        _lastApproachAt = _startedAt;
        _lastDiagAt = _startedAt;
        _pathQuiet = false;
        _routeSpoken = false;
        _pathShortfall = null;
        _guardWarned = false;
        _lastWaypointCount = 0;
        _flightSearchAnnounced = false;

        _log.Info($"[Flug] Flugpfad angefordert zu {name} ({Fmt(destination)}), " +
                  $"dist={distance:F1}, stopRange={stopRange:F1}.");
        _tolk.SpeakInterrupt(AccessibilityStrings.FlyingTo(name));
    }

    /// <summary>
    /// Lands at the destination and announces the arrival once the character is
    /// down.
    ///
    /// <para>
    /// Dismounting is the landing: the game sets the character down and they drop,
    /// which FFXIV does without fall damage. It is only issued once the ground is
    /// within <see cref="LandingHeight"/>, so the drop is a landing rather than a
    /// long unexplained fall - the flight path ends at the destination's own floor
    /// point, so that is normally true on the first frame.
    /// </para>
    /// </summary>
    /// <summary>
    /// Ends a flight by putting the character on the ground first. ALWAYS the way
    /// a flight ends, whether it arrived or gave up: leaving the player hovering
    /// would be the one state in which none of the things they flew there to do
    /// are possible.
    /// </summary>
    private void EnterLanding(string message, string reason)
    {
        // KEIN Path.Stop hier. Der Sinkflug ist das Landen (siehe LandingUpdate),
        // und ein Stopp liesse die Figur genau in dem steuerlosen Schweben, aus
        // dem sie herunter soll. Gestoppt wird erst, wenn sie am Boden steht.
        _phase = Phase.Landing;
        _lastDescendAt = DateTime.MinValue;   // sofort sinken, nicht erst im Takt
        _landingSince = DateTime.UtcNow;
        _landingMessage = message;
        _landingReason = reason;
        _log.Info($"[Flug] Lande ({reason}).");
    }

    /// <summary>
    /// A flight gave up short of its destination: land, and say how far is left.
    ///
    /// <para>
    /// Takes the place of the recorded trails, the bridges and the re-request for a
    /// flight - all three answer holes in the walkable mesh, and none of them
    /// applies in the air. What is left is the honest report, and it must not use
    /// the ground wording: "this is as far as the walkable path goes" would be
    /// plainly false a hundred metres up.
    /// </para>
    /// </summary>
    /// <returns>True when this was a flight and the landing has taken over.</returns>
    private bool EndFlightShort(Vector3 position, float distance, string reason)
    {
        if (!_flying) return false;

        var direction = RouteService.CompassWord(position, _destPosition);
        var rise = _destPosition.Y - position.Y;
        EnterLanding(AccessibilityStrings.FlightEndedRemaining(distance, direction, rise),
                     $"Flug abgebrochen: {reason}, dist={distance:F1}");
        return true;
    }

    private void LandingUpdate()
    {
        var player = _objectTable.LocalPlayer;
        if (player == null) { Finish(null, "Spieler weg"); return; }

        var elapsed = (DateTime.UtcNow - _landingSince).TotalSeconds;

        // ── 1. Noch in der Luft: SINKEN, nicht absteigen ─────────────────────
        //
        // GEMESSEN 2026-09-01 (Log 18:26:42 bis 18:27:59): "Absteigen" wird in
        // der Luft angenommen und tut NICHTS. GetActionStatus meldete 0,
        // UseAction gab True zurueck - und die Figur blieb zwoelf Aufrufe lang
        // aufgesessen. In FFXIV gibt es dafuer auch keine API: die ganze
        // Assembly kennt ausser MountContainer.DismountTimer nichts zum Thema
        // Landen. Gelandet wird, indem man nach unten FLIEGT, bis die Figur
        // aufsetzt - das ist die Spielmechanik, und sie ist die einzige.
        //
        // Der alte Ablauf konnte das gar nicht: EnterLanding rief Path.Stop, die
        // Figur schwebte danach steuerlos, und dagegen half kein Absteigen.
        if (_flight is { IsInFlight: true } && elapsed < LandingSettleS + LandingTimeoutS)
        {
            Descend(player.Position);
            return;
        }

        // ── 2. Am Boden: absteigen ───────────────────────────────────────────
        if (_flight is { IsMounted: true })
        {
            // Erst jetzt den Sinkflug einstellen - sonst schiebt FollowPath die
            // Figur weiter gegen den Boden, waehrend sie absteigen soll.
            _nav.Stop();

            if (elapsed < LandingTimeoutS)
            {
                _flight.TryDismount();
                return;
            }

            // Absteigen kommt dauerhaft nicht durch (Kampf, Szene, laufender
            // Zauber). Die Ankunft trotzdem melden: ein Spieler, der aufgesessen
            // am Ziel steht, ist besser dran als einer, dem niemand sagt, dass er
            // da ist.
            _log.Info($"[Flug] Absteigen nach {LandingTimeoutS:F0} s nicht durchgekommen - " +
                      "melde die Ankunft trotzdem.");
            Finish(_landingMessage, _landingReason + ", noch aufgesessen");
            FacingService.FaceTowards(player, LookGoal(_destPosition));
            return;
        }

        // ── 3. Abgestiegen ───────────────────────────────────────────────────
        _nav.Stop();
        Finish(_landingMessage, _landingReason);
        FacingService.FaceTowards(player, LookGoal(_destPosition));
    }

    /// <summary>
    /// Steers the mount straight down until the game sets the character on the
    /// ground. The one way to land in FFXIV - see the measurement in
    /// <see cref="LandingUpdate"/>.
    ///
    /// <para>
    /// Uses <c>Path.MoveTo</c> with <c>fly: true</c> rather than a pathfind: the
    /// target is a point directly below the character, and asking the voxel search
    /// for a route to it would answer "you are already there". With
    /// <c>fly: true</c> the waypoint only counts as reached once the HEIGHT
    /// matches too (<c>FollowPath.IgnoreDeltaY</c> stays false), so the descent
    /// keeps being driven all the way down.
    /// </para>
    ///
    /// <para>Re-issued on an interval, not every frame: vnavmesh drops its own
    /// waypoint list when its stuck-retry fires (see the caution on
    /// <see cref="NavmeshIpc.MoveAlong"/>), and re-arming it costs nothing.</para>
    /// </summary>
    private void Descend(Vector3 position)
    {
        var now = DateTime.UtcNow;
        if (now - _lastDescendAt < TimeSpan.FromSeconds(DescendRepathS)) return;
        _lastDescendAt = now;

        // Der Boden unter der Figur. Kennt das Netz hier keinen (ueber Wasser,
        // ueber einer Schlucht), wird ein Punkt weit darunter angesteuert - das
        // Spiel stoppt den Sinkflug am Boden von selbst, ein zu tiefes Ziel
        // schadet also nicht, ein zu hohes laesst die Figur schweben.
        var ground = _nav.PointOnFloor(position, DescendProbeXZ);
        var target = ground ?? position with { Y = position.Y - DescendFallback };

        // Senkrecht: X und Z der Figur behalten. Der Lauf ist am Ziel angekommen,
        // waagerecht ist also nichts mehr zu tun, und ein schraeger Sinkflug
        // truege sie wieder davon weg.
        target = target with { X = position.X, Z = position.Z };

        _log.Info($"[Flug] Sinkflug nach ({Fmt(target)}), " +
                  $"Hoehe darueber {position.Y - target.Y:F1} m, Boden bekannt={ground.HasValue}.");
        _nav.MoveAlong(new List<Vector3> { target }, fly: true);
    }

    /// <summary>
    /// Ends the walk: clears vnavmesh's path, announces <paramref name="spoken"/>
    /// (null for silent) and enters the guard phase. ALWAYS the way a walk ends -
    /// the previous implementation had exits that only dropped their own tracking
    /// and left vnavmesh steering (log 2026-08-10: a minute of unsupervised
    /// shoving after "Auto-Lauf beendet").
    /// </summary>
    private void Finish(string? spoken, string reason)
    {
        _nav.Stop();
        _phase = Phase.Guarding;
        _guardUntil = DateTime.UtcNow.AddSeconds(StopGuardS);
        _guardHardUntil = DateTime.UtcNow.AddSeconds(StopGuardMaxS);
        _log.Info($"[Nav] Auto-Lauf: beendet ({reason}).");
        if (spoken != null) _tolk.SpeakInterrupt(spoken);
    }

    /// <summary>
    /// Lands the character on the spot, without a walk being involved. For the
    /// flight the player flew themselves: there is no landing key in FFXIV, one
    /// descends until the character sets down, and doing that blind means holding
    /// a key and guessing when the ground arrives.
    ///
    /// <para>Runs through the same <see cref="Phase.Landing"/> as the end of an
    /// auto-flight, so there is exactly one landing procedure in this service, not
    /// two that can drift apart.</para>
    /// </summary>
    public void LandNow()
    {
        var player = _objectTable.LocalPlayer;
        if (player == null) return;

        if (_flight is not { IsMounted: true })
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.NotFlying);
            return;
        }

        StopFollowQuiet();
        if (IsActive) Finish(null, "Landung angefordert");

        // Am Fleck landen: das Ziel IST die eigene Stelle, damit die Ansage danach
        // keine Restentfernung zu einem Ziel erfindet, das es hier nicht gibt.
        _destPosition = player.Position;
        _targetName = string.Empty;
        _flying = true;

        _log.Info("[Flug] Landung auf Anforderung des Spielers.");
        _tolk.SpeakInterrupt(AccessibilityStrings.Landing);
        EnterLanding(AccessibilityStrings.Landed, "vom Spieler angefordert");
    }

    /// <summary>Stops a running auto-walk without any announcement (e.g. when the
    /// manual walk guide takes over).</summary>
    public void StopQuiet()
    {
        if (IsActive) Finish(null, "still gestoppt");
    }

    // ── Jede Frame: Aufsicht über den laufenden Weg ──────────────────

    /// <summary>Watches the running walk. Called every frame from Plugin.OnFrameworkUpdate.</summary>
    public void Update()
    {
        // Runs even when no walk is active: the player wants to know when the
        // navmesh finishes loading, precisely BECAUSE they cannot walk yet.
        MonitorMeshBuild();
        MonitorHousingMesh();

        if (_following) { FollowUpdate(); return; }

        switch (_phase)
        {
            case Phase.Guarding: GuardUpdate(); return;
            case Phase.Starting: StartingUpdate(); return;
            case Phase.Walking:  WalkingUpdate(); return;
            case Phase.TrailWalking: TrailWalkingUpdate(); return;
            case Phase.Planning: PlanningUpdate(); return;
            case Phase.Landing:  LandingUpdate(); return;
            default: return;
        }
    }

    /// <summary>
    /// Waits for vnavmesh to deliver OUR path. Since <see cref="Begin"/> cleared
    /// the old one, a running path here is ours. Nothing is judged before it
    /// exists - that mistake produced instant "ended, 499 m remaining" verdicts.
    /// </summary>
    private void StartingUpdate()
    {
        var player = _objectTable.LocalPlayer;
        if (player == null) { Finish(null, "Spieler weg"); return; }

        if (_nav.IsRunning)
        {
            // The path exists - but does it reach the destination? Asked here
            // because this is the one frame where the whole list is still present.
            // Not for a flight: the check hunts for a gap in the WALKABLE mesh and
            // would answer about ground the flight never touches.
            if (!_flying && TryBridgePartialPath(player)) return;

            EnterWalking();
            return;
        }

        var waited = (DateTime.UtcNow - _startedAt).TotalSeconds;

        // ── Der Flug wartet, solange vnavmesh rechnet ─────────────────────────
        //
        // WAS HIER FRUEHER FALSCH WAR (gemessen 2026-09-01, Log 21:11-21:13): die
        // Frist unten galt auch fuer den Flug, und sie war um ein Vielfaches zu
        // kurz. Die Voxel-Suche brauchte fuer 814 bis 894 m zwischen 18,9 und
        // 24,8 s, wurde nach 6 s fuer gescheitert erklaert - und lief trotzdem
        // weiter. Es gibt keinen Abbruch: Nav.PathfindCancelAll laedt in
        // Wahrheit das ganze Wegenetz neu (IPCProvider:25). Der Flugpfad kam also
        // zwanzig Sekunden spaeter doch noch an und steuerte gegen den
        // Bodenlauf, der inzwischen gestartet war. Das war das Haengen.
        //
        // Statt der Uhr entscheidet jetzt vnavmeshs eigene Auskunft. Die Frist
        // bleibt nur als Notbremse.
        if (_flying)
        {
            var searching = _nav.PathfindInProgress;

            // Nach ein paar Sekunden einmal sagen, dass gewartet wird. Kurze
            // Strecken kommen hier nie an - deren Suche ist laengst durch.
            if (searching && !_flightSearchAnnounced && waited > FlightSearchNoticeS)
            {
                _flightSearchAnnounced = true;
                _log.Info($"[Flug] Wegsuche laeuft seit {waited:F1} s - Ansage an den Spieler.");
                _tolk.Speak(AccessibilityStrings.FlightPathSearching);
            }

            // Es rechnet noch: warten. Die alten StartTimeoutS bleiben als
            // Mindestgeduld, damit ein einzelner Frame zwischen "Suche fertig"
            // und "Pfad steht" nicht als Fehlschlag durchgeht.
            if (waited <= FlightStartTimeoutS && (searching || waited <= StartTimeoutS))
                return;

            // Notbremse: es rechnet IMMER noch. Kein Rueckfall auf den Bodenweg -
            // die Suche laeuft ja weiter und wuerde genau da hineinsteuern, wo
            // der Bodenlauf gerade angefangen hat. Lieber ehrlich abbrechen.
            if (searching)
            {
                _log.Info($"[Flug] Wegsuche laeuft nach {waited:F0} s immer noch - " +
                          $"Abbruch ohne Bodenweg, ein Abbruch der Suche ist nicht moeglich.");
                _flying = false;
                _flightDeclined = true;
                Finish(AccessibilityStrings.FlightSearchTooSlow, "Flugsuche zu langsam");
                return;
            }

            // Die Suche ist durch und hat nichts geliefert. JETZT ist der Bodenweg
            // die richtige Antwort - und er kann gefahrlos starten, weil nichts
            // mehr rechnet, was ihm spaeter dazwischenfahren koennte.
            _log.Info($"[Flug] Kein Flugpfad zu {_targetName} nach {waited:F1} s - laufe stattdessen.");
            _tolk.SpeakInterrupt(AccessibilityStrings.NoFlightPathWalkingInstead);
            _flying = false;
            _flightDeclined = true;
            _phase = Phase.Idle;
            Begin(_destPosition, _targetName, _stopRange, _targetId);
            return;
        }

        // Still computing is fine; only give up once nothing is coming.
        if (waited <= StartTimeoutS) return;

        // After a re-request, "no route at all" would be the wrong story: we walked
        // most of the way and are standing a few metres short. Tell the player what
        // is actually true - how far, in which direction - and face it.
        if (_reengageCount > 0)
        {
            var remainingDistance = Vector3.Distance(player.Position, _destPosition);
            _log.Info($"[Nav] Auto-Lauf: Nachfassen brachte keinen Weg mehr, dist={remainingDistance:F1}.");
            Finish(ShortStopSpeech(player.Position, remainingDistance), "Nachfassen ohne Weg");
            FacingService.FaceTowards(player, LookGoal(_destPosition));
            return;
        }

        _log.Info($"[Nav] Auto-Lauf: kein Weg zu {_targetName} (id={_targetId:X}) gefunden.");
        Finish(AccessibilityStrings.NoPathTo(_targetName, _places.BuildNoPathHint(_destPosition)), "kein Weg");
    }

    private void WalkingUpdate()
    {
        var player = _objectTable.LocalPlayer;
        if (player == null) { Finish(null, "Spieler weg"); return; }

        // Zone transition succeeded: walking to a transition put the player into a
        // new area. This is the real "arrived" signal for cross-zone walks -
        // vnavmesh's own path never reports it (the destination is on the far side).
        if ((ushort)_clientState.TerritoryType != _startTerritory)
        {
            Finish(AccessibilityStrings.ArrivedNewZone, $"Gebiet {_startTerritory} -> {_clientState.TerritoryType}");
            return;
        }

        // Moving objects (NPCs) update their destination; markers are fixed.
        if (_targetId != 0)
        {
            var obj = _objectTable.FirstOrDefault(o => o.GameObjectId == _targetId);
            if (obj != null) _destPosition = obj.Position;
        }

        var now = DateTime.UtcNow;
        var distance = Vector3.Distance(player.Position, _destPosition);
        var waypoints = _nav.Waypoints;
        var remaining = waypoints.Count;

        // Arrival is decided on distance, not on vnavmesh going quiet: its path
        // goes quiet for a second on every stuck-retry too.
        if (distance <= _stopRange + ArrivalSlack)
        {
            // Ein Flug endet ueber dem Ziel - erst absteigen, dann melden. In der
            // Luft laesst sich weder reden noch sammeln noch kaempfen, "Ziel
            // erreicht" waere dort also die halbe Wahrheit.
            if (_flying)
            {
                EnterLanding(AccessibilityStrings.FlightArrived(_targetName),
                             $"Flug angekommen, dist={distance:F1}");
                return;
            }

            // At the outside stand of the mill door. The straight piece is next.
            // This is not the quest.
            if (_millDoorReal != null)
            {
                StartMillDoorStraight(player.Position);
                return;
            }

            // Arrived at the near end of a measured gap: drive across it, then pick
            // the real destination back up. Not an arrival for the player - they
            // asked to go somewhere else and are not there yet.
            if (_pendingCrossing != null && TryTakeCrossing(player.Position)) return;

            // Umgeleitet, weil das Ziel unter einem Vorsprung steht: angekommen ist
            // der Lauf, das Ziel aber ein paar Meter weiter. Beides gehoert in die
            // Ansage, sonst steht der Spieler scheinbar grundlos daneben.
            if (_ceilingDestination is { } real)
            {
                var gap = Vector3.Distance(player.Position, real);
                var bearing = RouteService.CompassWord(player.Position, real);
                Finish(AccessibilityStrings.ArrivedBelowLedge(_targetName, gap, bearing),
                       $"angekommen unter Vorsprung, dist={distance:F1}, Ziel {gap:F1} m");
                // Auf das ECHTE Ziel drehen, nicht auf den Ersatzpunkt: dorthin geht
                // der naechste Schritt des Spielers.
                FacingService.FaceTowards(player, real);
                return;
            }

            // Andere Etage: am Laufpunkt angekommen ist nicht am Quest-Ziel angekommen.
            if (_floorGapReal is { } gapTarget)
            {
                Finish(GapEndSpeech(_targetName, player.Position, gapTarget),
                       $"andere Etage, dist={distance:F1}");
                FacingService.FaceTowards(player, gapTarget);
                return;
            }

            // Order matters: Finish stops vnavmesh first, THEN we turn. vnavmesh's
            // FollowPath owns an OverrideCamera while it steers, so a turn issued
            // before the stop can be taken straight back off us.
            Finish(AccessibilityStrings.TargetReached(_targetName), $"angekommen, dist={distance:F1}");
            // Standing next to a thing while looking away is the same as not having
            // arrived for a player who cannot glance around - and in the game's
            // standard camera-relative movement it decides where "forward" goes.
            // _faceAt is the object itself when the walk stopped on the mesh beside it.
            FacingService.FaceTowards(player, LookGoal(_destPosition));
            return;
        }

        SpeakRoutePreviewOnce(player.Position, waypoints);
        LogDiagnostics(player.Position, distance, waypoints, now);

        // Own movement, not distance to the destination: a detour legitimately
        // moves away from the target for a while (false abort right after start,
        // log 2026-07-13 01:08).
        if (Vector3.Distance(player.Position, _lastPosition) >= MovementEpsilon)
        {
            _lastPosition = player.Position;
            _lastMoveAt = now;
        }

        if (distance <= _bestDistance - ApproachEpsilon)
        {
            _bestDistance = distance;
            _lastApproachAt = now;
        }

        // Being shoved at the appended destination (fact 3): the only waypoint
        // left IS that destination, and we are getting no closer to it. Checked
        // separately from the stall timer because every stuck-retry skids the
        // character a little, which resets that timer and dragged the verdict out
        // to 12 s. Restricted to targets still far away - near the destination a
        // pause without progress is just a walk rounding an obstacle.
        if (remaining <= 1
            && distance > _stopRange + NoApproachMinDistance
            && (now - _lastApproachAt).TotalSeconds > NoApproachS)
        {
            _log.Info($"[Nav] Auto-Lauf: keine Annäherung seit {NoApproachS:F1} s bei restWp={remaining}, " +
                      $"dist={distance:F1} - Netz endet hier.");
            if (EndFlightShort(player.Position, distance, "keine Annäherung")) return;
            if (TryTakeTrail(player.Position)) return;
            Finish(ShortStopSpeech(player.Position, distance), "Netz endet hier (keine Annäherung)");
            FacingService.FaceTowards(player, LookGoal(_destPosition));
            return;
        }

        // Not moving while a path claims to run. Two causes, one remedy, but the
        // player deserves to know which: with a single waypoint left we are being
        // shoved at the appended destination the mesh cannot reach (fact 3), so
        // the mesh ends here; otherwise we are wedged on geometry.
        if ((now - _lastMoveAt).TotalSeconds > StallS)
        {
            var meshEnds = remaining <= 1;
            _log.Info($"[Nav] Auto-Lauf: keine Bewegung seit {StallS:F0} s, dist={distance:F1}, " +
                      $"restWp={remaining}, Netzende={meshEnds}");
            if (EndFlightShort(player.Position, distance, "steht in der Luft")) return;
            // A trail is tried for BOTH stall causes now, not just for the mesh
            // edge. Being wedged on geometry is precisely the case a recorded
            // trail exists for, and skipping the lookup here meant a player who
            // had already walked the way once still got "Ich stecke fest"
            // (user 2026-08-15, FC plot in Mist: the walk stalled 12,6 m short
            // with restWp=2, so the mesh-edge branch never ran).
            if (TryTakeTrail(player.Position)) return;
            if (TryNudgeIntoTransition(distance)) return;
            var direction = RouteService.CompassWord(player.Position, _destPosition);
            // Wedged on geometry is the "ich laufe gegen etwas" case - so say what
            // that something is when it can be named. The mesh-edge case is a
            // different story (nothing is in the way, the ground simply stops) and
            // keeps its own wording.
            var blocker = meshEnds ? null : _obstacles?.DescribeBlocker(player.Position, _destPosition);
            Finish(meshEnds
                    ? ShortStopSpeech(player.Position, distance)
                    : blocker != null
                        ? AccessibilityStrings.StuckBehind(blocker, distance) + TrailHint()
                        : AccessibilityStrings.StuckRemaining(distance) + TrailHint(),
                meshEnds ? "Netz endet hier" : "festgesteckt");
            // Every ending except a zone change leaves the player facing the goal:
            // whatever the message says, walking forward has to act on it. (A zone
            // change is excluded because the destination belongs to the old zone.)
            FacingService.FaceTowards(player, LookGoal(_destPosition));
            return;
        }

        // End of path - but only when it HOLDS. vnavmesh clears its waypoints for
        // a moment on every stuck-retry (once a second in the user's config), and
        // a single-frame read of that gap used to end the walk on the spot.
        var idle = !_nav.IsRunning && !_nav.PathfindInProgress;
        if (idle && !_pathQuiet)
        {
            _pathQuiet = true;
            _pathQuietSince = now;
        }
        else if (!idle)
        {
            _pathQuiet = false;
        }

        if (_pathQuiet && (now - _pathQuietSince).TotalSeconds >= PathEndDebounceS)
        {
            _log.Info($"[Nav] Auto-Lauf: Pfad zu Ende, dist={distance:F1}, restWp={remaining}");
            if (EndFlightShort(player.Position, distance, "Flugpfad zu Ende")) return;
            if (TryTakeTrail(player.Position)) return;
            if (TryReengage(distance)) return;
            if (TryNudgeIntoTransition(distance)) return;
            var rise = _destPosition.Y - player.Position.Y;
            Finish(ShortStopSpeech(player.Position, distance),
                   $"Pfad zu Ende ohne Ankunft, Hoehe {rise:+0.0;-0.0;0.0}");
            // Turn towards the destination even though we did not reach it: the
            // message names the remaining distance and direction, and walking
            // forward should act on exactly that. After Finish, see above.
            FacingService.FaceTowards(player, LookGoal(_destPosition));
            return;
        }

        _lastWaypointCount = remaining;
        SpeakProgress(distance);
    }

    /// <summary>
    /// vnavmesh went quiet while we are still outside the stop range. Requests
    /// the path once more instead of declaring the walk over.
    ///
    /// <para>
    /// Why this is needed at all: vnavmesh stops short for reasons that are none
    /// of the player's business - its own stuck-retry gave up, the last stretch
    /// rounds an obstacle, the destination sits at the rim of a polygon. Measured
    /// case (log 2026-08-21 22:11:04): 2.4 m short, and the fresh request found a
    /// four-waypoint route around whatever was in the way. So a second attempt is
    /// not a hack, it is the answer to a transient refusal.
    /// </para>
    ///
    /// <para>
    /// Bounded twice, because a retry that cannot succeed is worse than an honest
    /// message: at most <see cref="MaxReengages"/> attempts per walk, and only
    /// while each attempt got us measurably closer than the last
    /// (<see cref="ReengageProgress"/>). Where the mesh truly ends, the second
    /// condition fails immediately and the caller falls through to
    /// "this is as far as the walkable path goes".
    /// </para>
    /// </summary>
    private bool TryReengage(float distance)
    {
        if (_reengageCount >= MaxReengages) return false;
        if (distance <= _stopRange) return false;
        if (distance > _reengageBestDistance - ReengageProgress)
        {
            _log.Info($"[Nav] Auto-Lauf: Nachfassen uebersprungen - keine Annaeherung seit dem letzten " +
                      $"Versuch (dist={distance:F1}, vorher={_reengageBestDistance:F1}).");
            return false;
        }

        _reengageCount++;
        _reengageBestDistance = distance;
        _log.Info($"[Nav] Auto-Lauf: Nachfassen {_reengageCount}/{MaxReengages} bei dist={distance:F1} " +
                  $"(stopRange={_stopRange:F1}).");

        // fresh:false keeps the "Laufe zu X" line and the used trails intact -
        // this is the same walk continuing, not a new one.
        Begin(_destPosition, _targetName, _stopRange, _targetId, fresh: false);
        return _phase == Phase.Starting;
    }

    // ── Spur-Etappe: über eine Lücke, die das Netz nicht kennt ───────

    /// <summary>
    /// Called wherever the walk has established that the mesh ends here. Looks for
    /// a trail the player recorded themselves and, if one fits, drives it with
    /// <c>Path.MoveTo</c> - a fixed point list, no pathfinding involved, which is
    /// the only way past a gap Recast does not know about.
    ///
    /// Each trail is used at most once per walk: after the crossing the normal
    /// walk resumes, and if THAT one ends at the mesh edge again, offering the
    /// same crossing would just loop.
    /// </summary>
    /// <summary>
    /// Appended to the stuck message inside a housing ward, where being wedged
    /// has a known cause and a known remedy - but only when no trail of ours has
    /// been recorded here yet, otherwise it would nag someone who already did it.
    ///
    /// MEASURED (2026-08-15), and the first reading of it was WRONG - kept here
    /// because the wrong turn is instructive. The two cached meshes for Mist,
    /// built thirteen days apart, were byte-identical (same SHA256, 543568
    /// bytes), which looked like proof that player-placed structures never enter
    /// the mesh at all. A forced `/vnav rebuild` disproved it on the spot: the
    /// file grew to 652058 bytes, a fifth more geometry, and the walk that had
    /// been shoving the character into an FC fence returned a five-waypoint
    /// route around it. Houses DO enter the mesh.
    ///
    /// What actually happens (hypothesis, marked as such - it fits every
    /// measurement but was not observed directly): vnavmesh builds on entering
    /// the zone, and the log has the zone change at 14:43:47 with the mesh file
    /// written at 14:44:04 - seventeen seconds later, while the game is still
    /// streaming the houses in. The result is a mesh of the empty ward, and
    /// NavmeshManager.GetCacheKey is
    /// {bg}__{filter}__{festivals}__{zoneSGs} (decompiled), which carries
    /// nothing about plots - so nothing ever invalidates that stale mesh again.
    /// Hence the advice is to rebuild, not to record a trail.
    /// </summary>
    private string TrailHint()
    {
        unsafe
        {
            // Instance() alone is not "in a housing ward": it answered non-null in
            // the Dravanian Forelands and the stuck message told the player about
            // houses there (log 2026-11-28 11:04:56). The ward itself is what
            // MonitorHousingMesh checks too - CurrentTerritory is only set inside one.
            var housing = FFXIVClientStructs.FFXIV.Client.Game.HousingManager.Instance();
            if (housing == null || housing->CurrentTerritory == null)
                return string.Empty;
        }

        return _trails.FindUsableTrail(_lastPosition, _destPosition, out _) != null
            ? string.Empty
            : AccessibilityStrings.HousingFenceHint;
    }

    /// <summary>
    /// The path vnavmesh just handed us stops short of the destination - so the
    /// destination is not reachable, whatever the reachability query said. Looks
    /// for a measured crossing and re-aims the walk at its near end.
    ///
    /// <para>
    /// WHY THE PATH IS READ INSTEAD OF THE QUERY. NearestPointReachable is blind in
    /// any zone without flood-fill seeds, Neu-Gridania among them - see the note at
    /// the reachability check in <see cref="Begin"/>. Recast answers the same
    /// question honestly on its own: for an unreachable goal <c>DtNavMeshQuery.
    /// FindPath</c> returns a PARTIAL path, ending at the edge of the surface the
    /// character is standing on.
    /// </para>
    ///
    /// <para>
    /// WHY THE LAST WAYPOINT IS SKIPPED. vnavmesh appends the requested destination
    /// to the result unconditionally - <c>res.Add(new(endPos.RecastToSystem()))</c>
    /// in BOTH branches of <c>NavmeshQuery.PathfindMesh</c>, with the clamp to the
    /// last polygon commented out right above it. So the final entry is a wish, not
    /// a place the path goes; it is the one BEFORE it that says how far Recast
    /// actually got. (Same invented endpoint that made the walk report arrivals it
    /// never made, V5.78.)
    /// </para>
    /// </summary>
    /// <returns>True when the walk has been re-aimed at a crossing and this frame
    /// is done; false to carry on with the path as it is.</returns>
    private bool TryBridgePartialPath(IGameObject player)
    {
        if (_partialPathChecked) return false;
        _partialPathChecked = true;

        var position = player.Position;
        var waypoints = _nav.Waypoints;
        // One entry is the appended destination and nothing else - no path at all.
        // Two or more: the second-to-last is where Recast really stopped.
        var shortfall = waypoints.Count >= 2
            ? Vector3.Distance(waypoints[^2], _destPosition)
            : Vector3.Distance(position, _destPosition);

        if (shortfall <= _stopRange + PathShortfallSlack)
        {
            _log.Info($"[Bruecke] Weg reicht bis zum Ziel (letzter echter Wegpunkt {shortfall:F1} m " +
                      $"davor, erlaubt {_stopRange + PathShortfallSlack:F1} m) - keine Bruecke noetig.");
            return false;
        }

        _log.Info($"[Bruecke] Weg endet {shortfall:F1} m vor {_targetName} " +
                  $"({waypoints.Count} Wegpunkte, stopRange {_stopRange:F1}) - Ziel ist nicht erreichbar.");
        LogUnreachableDiagnosis(waypoints.Count >= 2 ? waypoints[^2] : position);

        var legs = _bridges?.Legs() ?? Array.Empty<BridgeLeg>();
        if (legs.Count == 0)
            return HandleUnbridgedShortPath(player, shortfall);

        // Search a chain of crossings. The partial path keeps walking while the
        // queries run (a few frames): it leads towards the target or nowhere.
        _planShortfall = shortfall;
        _planner = new BridgePlanner(_nav, legs, position, _destPosition,
                                     _stopRange + PathShortfallSlack, BridgeEntryStopRange + PathShortfallSlack, _log);
        _phase = Phase.Planning;
        _log.Info($"[Bruecke] Suche eine Bruecken-Kette ({legs.Count} Richtungen in diesem Gebiet).");
        return true;
    }

    /// <summary>
    /// Polls the bridge search. A chain: walk to its first crossing, the rest
    /// follow one by one (<see cref="_remainingLegs"/>). None: exactly what an
    /// unbridged short path always got (<see cref="HandleUnbridgedShortPath"/>).
    /// </summary>
    private void PlanningUpdate()
    {
        var player = _objectTable.LocalPlayer;
        if (player == null) { Finish(null, "Spieler weg"); return; }

        var planner = _planner;
        if (planner == null || !planner.Step()) return;
        _planner = null;

        if (planner.Result is { Count: > 0 } chain)
        {
            _remainingLegs.Clear();
            for (var i = 1; i < chain.Count; i++) _remainingLegs.Enqueue(chain[i]);
            Begin(_destPosition, _targetName, _stopRange, _targetId, fresh: false, leg: chain[0]);
            return;
        }

        if (HandleUnbridgedShortPath(player, _planShortfall)) return;
        EnterWalking();
    }

    /// <summary>The path is ours and steering: hand over to <see cref="WalkingUpdate"/>.</summary>
    private void EnterWalking()
    {
        _phase = Phase.Walking;
        _lastMoveAt = DateTime.UtcNow;
        _pathQuiet = false;
        _log.Info($"[Nav] Auto-Lauf: Pfad steht ({_nav.NumWaypoints} Wegpunkte), laufe.");
    }

    /// <summary>
    /// The path is cut short and no measured gap covers it. Two cases:
    /// <list type="bullet">
    /// <item>The partial path still brings the character noticeably closer: walk
    /// it, it gets as close as the mesh allows. The route preview then leaves out
    /// the appended jump and says the mesh does not reach the target
    /// (<see cref="_pathShortfall"/>), and the end of the walk says the honest
    /// remaining distance.</item>
    /// <item>It ends where the player stands (<see cref="DeadEndMinGain"/>): say
    /// so at once instead of shoving the character against the mesh edge. A
    /// recorded trail from here is still tried first.</item>
    /// </list>
    ///
    /// <para>
    /// WHY "CUT SHORT" MEANS "NO CONNECTION", NOT "SEARCH GAVE UP" (ilspycmd
    /// 2026-11-28 on the installed vnavmesh.dll and its DotRecast.Detour.dll):
    /// <c>DtNavMeshQuery.FindPath</c> loops until its open list is empty, and its
    /// <c>DtNodePool</c> has no capacity limit (a Dictionary plus a growing List).
    /// The only early exit is <c>GoalRadiusHeuristic</c> reaching the stop range -
    /// a success. A partial result therefore means Recast searched every polygon
    /// connected to the start and none of them leads to the target.
    /// </para>
    ///
    /// <para>
    /// Left on the old behaviour: zone transitions (the stall path may still nudge
    /// into the border), the mill door (its own staged walk) and destinations whose
    /// height is a guess from 2D map data (the 3D shortfall would partly be the
    /// guess, and "target 16 m above" would be invented).
    /// </para>
    /// </summary>
    /// <returns>True when the walk was ended or handed to a trail.</returns>
    private bool HandleUnbridgedShortPath(IGameObject player, float shortfall)
    {
        var position = player.Position;
        var distance = Vector3.Distance(position, _destPosition);
        var gain = distance - shortfall;

        if (gain >= DeadEndMinGain || _destinationIsTransition || _millDoorReal != null || _destinationHeightIsGuess)
        {
            _log.Info($"[Bruecke] Keine gemessene Luecke passt - laufe den Teilweg trotzdem " +
                      $"({gain:F1} m Annaeherung, Uebergang={_destinationIsTransition}, " +
                      $"Hoehe geschaetzt={_destinationHeightIsGuess}).");
            _pathShortfall = shortfall;
            return false;
        }

        if (TryTakeTrail(position)) return true;

        _log.Info($"[Bruecke] Teilweg bringt nur {gain:F1} m - Lauf sofort beendet, " +
                  "statt die Figur gegen die Netzkante zu schieben.");
        var speech = _floorGapReal != null
            ? ShortStopSpeech(position, distance)
            : AccessibilityStrings.NoMeshConnection(_targetName, distance, RouteService.CompassWord(position, _destPosition))
              + AccessibilityStrings.TargetHeight(_destPosition.Y - position.Y)
              + RecordTrailHint(position);
        Finish(speech, "kein durchgehender Weg");
        // After Finish, as everywhere: vnavmesh owns the camera while it steers.
        FacingService.FaceTowards(player, LookGoal(_destPosition));
        return true;
    }

    /// <summary>
    /// Log-only diagnosis of an unreachable destination: does the target stand on
    /// walkable mesh that is merely not connected to the player's surface (an
    /// island - typically a ledge reached over a slope steeper than 55 degrees or
    /// a step above 0,5 m), or beside the mesh altogether? Both need a recorded
    /// trail, but they are different findings when a place is reported.
    /// </summary>
    /// <param name="reach">The last REAL waypoint - where Recast actually got.</param>
    private void LogUnreachableDiagnosis(Vector3 reach)
    {
        var onMesh = _nav.NearestPoint(_destPosition, DestinationMeshProbeXZ, DestinationMeshProbeY);
        var reachText = $"echtes Wegende ({Fmt(reach)}), Ziel ({Fmt(_destPosition)}), " +
                        $"Hoehe Ziel minus Wegende {_destPosition.Y - reach.Y:+0.0;-0.0;0.0} m";

        if (_nav.LastCallFailed)
            _log.Warning($"[Bruecke] Diagnose: vnavmesh-Abfrage NearestPoint nicht erreichbar - {reachText}.");
        else if (onMesh is { } point)
            _log.Info($"[Bruecke] Diagnose: Ziel steht auf dem Netz (Netzpunkt ({Fmt(point)}), " +
                      $"{Vector3.Distance(point, _destPosition):F1} m daneben), aber auf einer Flaeche ohne " +
                      $"Verbindung zum Standort - {reachText}.");
        else
            _log.Info($"[Bruecke] Diagnose: kein Netzpunkt im Umkreis {DestinationMeshProbeXZ:F0} m / " +
                      $"Hoehe {DestinationMeshProbeY:F0} m ums Ziel - das Ziel steht neben dem begehbaren Netz - {reachText}.");
    }

    /// <summary>
    /// Walks the recorded mill-door line with no pathfinding. The mesh walk to
    /// the outside point has already finished, or the player is already on that line.
    /// Afterwards the real target is walked again, including the floor measurement.
    /// </summary>
    private void StartMillDoorStraight(Vector3 position)
    {
        if (_millDoorReal is not { } real)
            return;

        var points = GorgagneDoor.StraightPoints(position);
        _nav.Stop();
        if (!_nav.MoveAlong(new List<Vector3>(points)))
        {
            _log.Warning("[Tuer] Gerade Strecke konnte nicht gestartet werden.");
            _millDoorReal = null;
            Finish(AccessibilityStrings.MillDoorBlocked, "Tuer geradeaus nicht gestartet");
            return;
        }

        _destPosition = real;
        _stopRange = _millDoorStop;
        _targetId = _millDoorTargetId;
        _millDoorReal = null;
        _millDoorResume = true;
        _trailEnd = GorgagneDoor.Inside;
        _trailLength = PathLength(points);
        _trailArrivalOverride = GorgagneDoor.EntryMetres;
        _trailWaypointsSeen = points.Length;
        _trailStartedAt = DateTime.UtcNow;
        _phase = Phase.TrailWalking;
        _lastPosition = position;
        _lastMoveAt = _trailStartedAt;
        _startTerritory = (ushort)_clientState.TerritoryType;

        _log.Info($"[Tuer] Geradeaus ({Fmt(points[0])}) -> ({Fmt(GorgagneDoor.Inside)}), danach ({Fmt(real)}).");
        _tolk.SpeakInterrupt(AccessibilityStrings.MillDoorStraight(_targetName));
    }

    /// <summary>
    /// Walks the recorded mill stair on the ground. The door has already been
    /// crossed, or the player is already past it. The list is the pathfind from
    /// 2026-10-23 12:31: north, down, then south to the fight stand.
    /// Arrival requires that stand's own storey.
    /// </summary>
    private void StartRecordedLower(Vector3 position, Vector3 quest, float stopRange, ulong targetId)
    {
        var points = GorgagneDoor.StairFrom(position);
        var end = points[^1];
        _nav.Stop();
        // Ground, not fly. FollowPath refuses to move when the next point is
        // even slightly higher and the character is not mounted. The top of this
        // stair rises about 0.2 m. Ground mode follows each point on the floor.
        // The arrival check below still refuses the upper storey.
        if (!_nav.MoveAlong(points, fly: false))
        {
            _log.Warning("[Treppe] Aufgezeichnete Treppe konnte nicht gestartet werden.");
            Finish(AccessibilityStrings.RecordedPointBlocked(_targetName), "Treppe nicht gestartet");
            return;
        }

        _recordedLowerQuest = quest;
        _recordedLowerStop = stopRange;
        _recordedLowerTargetId = targetId;
        _recordedLower = true;
        _destPosition = end;
        _stopRange = GorgagneDoor.FightRadius;
        _targetId = 0;
        _trailEnd = end;
        _trailLength = PathLength(points);
        _trailArrivalOverride = GorgagneDoor.FightRadius;
        _trailWaypointsSeen = points.Count;
        _trailStartedAt = DateTime.UtcNow;
        _phase = Phase.TrailWalking;
        _lastPosition = position;
        _lastMoveAt = _trailStartedAt;
        _startTerritory = (ushort)_clientState.TerritoryType;

        _log.Info($"[Treppe] {points.Count} Punkte nach ({Fmt(end)}).");
        _tolk.SpeakInterrupt(AccessibilityStrings.MillStair(_targetName));
    }

    /// <summary>
    /// Drives a measured gap crossing (see <see cref="MeshBridgeService"/>) and
    /// hands the walk back to the real destination on the far side. Reuses the
    /// trail stage wholesale - same problem, same driving, only the points come
    /// from an offline measurement instead of a recording.
    /// </summary>
    private bool TryTakeCrossing(Vector3 position)
    {
        var crossing = _pendingCrossing;
        var destination = _crossingDestination;
        if (crossing == null || destination == null) return false;

        // Clear first: whatever happens next, this crossing has had its turn. A
        // second attempt would be a loop, and a loop is worse than an honest stop.
        _pendingCrossing = null;
        _crossingDestination = null;

        if (!MeshBridgeService.AtEntry(position, crossing[0]))
        {
            _log.Info($"[Nav] Auto-Lauf: Bruecke '{_pendingCrossingName}' nicht genommen - " +
                      $"{Vector3.Distance(position, crossing[0]):F1} m vom Einstieg entfernt.");
            return false;
        }

        _nav.Stop();
        if (!_nav.MoveAlong(new List<Vector3>(crossing)))
        {
            _log.Warning($"[Nav] Auto-Lauf: Bruecke '{_pendingCrossingName}' konnte nicht gestartet werden.");
            return false;
        }

        // From here the trail stage runs the show, and when it ends it calls Begin
        // with _destPosition - so that has to be the REAL destination now.
        _destPosition = destination.Value;
        _stopRange = _crossingStopRange;
        _trailEnd = crossing[^1];
        _trailLength = PathLength(crossing);
        _trailWaypointsSeen = crossing.Count;
        _trailStartedAt = DateTime.UtcNow;
        _phase = Phase.TrailWalking;
        _lastPosition = position;
        _lastMoveAt = _trailStartedAt;

        _log.Info($"[Nav] Auto-Lauf: fahre Bruecke '{_pendingCrossingName}' " +
                  $"({Fmt(crossing[0])} -> {Fmt(crossing[^1])}), danach weiter zu {Fmt(destination.Value)}.");
        _tolk.SpeakInterrupt(AccessibilityStrings.BridgeCrossing(_pendingCrossingName));
        return true;
    }

    /// <summary>
    /// The walk ran out short of a ZONE LINE. Standing next to one does nothing,
    /// so the last couple of metres are driven straight in - the trigger box fires
    /// on entry, measured with ZoneExitProbe on 2026-08-22.
    ///
    /// <para>
    /// Only for zone transitions, and only over a short distance: pushing blindly
    /// at anything else is either pointless or grinds the character into whatever
    /// stopped the walk. The handler itself refuses beyond its own limit and gives
    /// up as soon as nothing moves.
    /// </para>
    /// </summary>
    private bool TryNudgeIntoTransition(float distance)
    {
        if (!_destinationIsTransition || Transitions == null) return false;

        // Finish first, then push: vnavmesh's FollowPath holds the movement
        // override while it steers, and a push issued before the stop is taken
        // straight back off us (same ordering the arrival turn needs).
        Finish(null, $"Uebergang: schiebe die letzten {distance:F1} m");
        if (Transitions.Nudge(_destPosition, _targetName)) return true;

        // Refused - too far to walk in blind. Say the honest thing instead.
        var direction = RouteService.CompassWord(_objectTable.LocalPlayer?.Position ?? _destPosition, _destPosition);
        _tolk.SpeakInterrupt(AccessibilityStrings.WalkMeshEndsHere(distance, direction));
        var player = _objectTable.LocalPlayer;
        if (player != null) FacingService.FaceTowards(player, LookGoal(_destPosition));
        return true;
    }

    private bool TryTakeTrail(Vector3 position)
    {
        var points = _trails.FindUsableTrail(position, _destPosition, out var name);
        if (points == null || _usedTrails.Contains(name)) return false;

        _nav.Stop();
        if (!_nav.MoveAlong(points))
        {
            _log.Warning("[Nav] Auto-Lauf: Spur konnte nicht gestartet werden.");
            return false;
        }

        _usedTrails.Add(name);
        _trailEnd = points[^1];
        _trailLength = PathLength(points);
        _trailWaypointsSeen = points.Count;
        _trailStartedAt = DateTime.UtcNow;
        _phase = Phase.TrailWalking;
        _lastPosition = position;
        _lastMoveAt = _trailStartedAt;

        _log.Info($"[Nav] Auto-Lauf: nehme Spur '{name}' mit {points.Count} Punkten, Ende ({Fmt(_trailEnd)}).");
        _tolk.SpeakInterrupt(AccessibilityStrings.TrailTaking(name));
        return true;
    }

    /// <summary>
    /// Watches the trail crossing. Two things end it, and they are told apart
    /// because they mean different things to the player: arriving at the far end
    /// (walk continues normally), or vnavmesh taking the wheel back. The latter
    /// happens when the figure stalls for half a second - FollowPath then drops
    /// our point list and re-routes to its last point over the mesh that has no
    /// connection (OnStuck + RetryOnStuck, decompiled). The tell is the waypoint
    /// count GROWING: our own list only ever shrinks.
    /// </summary>
    private void TrailWalkingUpdate()
    {
        var player = _objectTable.LocalPlayer;
        if (player == null) { Finish(null, "Spieler weg"); return; }

        var now = DateTime.UtcNow;
        var remaining = _nav.NumWaypoints;
        var toEnd = Vector3.Distance(player.Position, _trailEnd);

        // Two independent tells that vnavmesh took the wheel back, because either
        // alone can miss: a re-route over the zone yields MORE waypoints than our
        // list, a re-route straight at the point yields fewer - but it always
        // starts with a pathfind, and our own crossing never runs one.
        if (remaining > _trailWaypointsSeen || _nav.PathfindInProgress)
        {
            _log.Warning($"[Nav] Auto-Lauf: Spur verloren, vnavmesh routet selbst " +
                         $"(restWp={remaining}, vorher {_trailWaypointsSeen}, wegsuche={_nav.PathfindInProgress}).");
            var recorded = _recordedLower;
            var door = _millDoorResume;
            _recordedLower = false;
            _millDoorResume = false;
            _trailArrivalOverride = null;
            Finish(recorded ? AccessibilityStrings.RecordedPointBlocked(_targetName)
                    : door ? AccessibilityStrings.MillDoorBlocked
                    : AccessibilityStrings.TrailLost,
                   "Spur von vnavmesh überschrieben");
            return;
        }
        _trailWaypointsSeen = remaining;

        // Arrival at the far end, or the list simply ran out: either way the
        // crossing is behind us and the normal walk takes over from here. The
        // empty-list case is only trusted after a moment: FollowPath drops
        // waypoints it considers already reached in its first update.
        var arrived = toEnd <= TrailArrival
            || (remaining == 0 && (now - _trailStartedAt).TotalSeconds > TrailSettleS);
        // The loose trail range can be met while still above the far end - and on
        // a crossing that DROPS, that is the moment the character is in the air.
        // Handing over then started the next pathfind mid-fall: vnavmesh snapped
        // the start to the ground above, routed 272 m around and pushed the
        // character into the rock below the ledge (log 2026-11-28 11:04:48,
        // Aimebert bridge, "Spur zu Ende" 0,44 s after the start at 3,4 m). The far
        // end only counts on its own height; the stall check below still ends a
        // crossing that never gets there.
        if (FloorGap.IsOtherStorey(player.Position.Y, _trailEnd.Y))
            arrived = false;
        if (arrived)
        {
            _log.Info($"[Nav] Auto-Lauf: Spur zu Ende (dist zum Spur-Ende={toEnd:F1}, " +
                      $"Ankunftsmass={TrailArrival:F1}, Spurlaenge={_trailLength:F1}, restWp={remaining}), " +
                      "normaler Lauf geht weiter.");
            var recorded = _recordedLower;
            var resumeDoor = _millDoorResume;
            _recordedLower = false;
            _millDoorResume = false;
            _trailArrivalOverride = null;
            _nav.Stop();
            if (recorded)
            {
                if (FloorGap.IsOtherStorey(player.Position.Y, _trailEnd.Y))
                {
                    Finish(AccessibilityStrings.RecordedPointBlocked(_targetName),
                           "Punkt nicht auf seiner Hoehe");
                    return;
                }

                var quest = _recordedLowerQuest;
                var stop = _recordedLowerStop;
                var id = _recordedLowerTargetId;
                _millDoorDone = true;
                Begin(quest, _targetName, stop, id, fresh: true);
                return;
            }

            if (resumeDoor)
            {
                // The door ends on the upper floor. The next recorded coordinate
                // is the stair down to the fight. _millDoorDone keeps the
                // continuation from walking back out to the door.
                _millDoorDone = true;
                StartRecordedLower(player.Position, _destPosition, _stopRange, _targetId);
                return;
            }

            // More crossings in the chain: walk to the next one. Said once at the
            // next crossing itself (BridgeCrossing), not here as well.
            if (_remainingLegs.Count > 0)
            {
                Begin(_destPosition, _targetName, _stopRange, _targetId, fresh: false, leg: _remainingLegs.Dequeue());
                return;
            }

            _tolk.SpeakInterrupt(AccessibilityStrings.TrailFinished);
            Begin(_destPosition, _targetName, _stopRange, _targetId, fresh: false);
            return;
        }

        if (Vector3.Distance(player.Position, _lastPosition) >= MovementEpsilon)
        {
            _lastPosition = player.Position;
            _lastMoveAt = now;
        }

        // Wedged on the crossing itself. Not the same as the check above: there
        // vnavmesh took over, here nothing moves at all (movement disabled,
        // combat, a ledge the recording glossed over).
        if ((now - _lastMoveAt).TotalSeconds > StallS)
        {
            _log.Info($"[Nav] Auto-Lauf: auf der Spur festgesteckt, noch {toEnd:F1} m bis zum Spur-Ende.");
            var recordedStuck = _recordedLower;
            var doorStuck = _millDoorResume;
            _recordedLower = false;
            _millDoorResume = false;
            _trailArrivalOverride = null;
            Finish(recordedStuck ? AccessibilityStrings.RecordedPointBlocked(_targetName)
                    : doorStuck ? AccessibilityStrings.MillDoorBlocked
                    : AccessibilityStrings.TrailLost,
                   "auf der Spur festgesteckt");
        }
    }

    /// <summary>
    /// After a walk ends: a pathfind that was already in flight when we stopped
    /// still gets handed to FollowPath, and vnavmesh's own stuck-retry re-arms
    /// the same way - either would walk the character off with nobody watching.
    /// Stop it again, and say so once, because unexplained movement is worse than
    /// no movement for someone who cannot see it.
    /// </summary>
    private void GuardUpdate()
    {
        // EXCEPTION, and it is the whole reason the forward nudge did nothing:
        // TryNudgeIntoTransition calls Finish() FIRST (the nudge has to be issued
        // after vnavmesh lets go of the movement override) and starts the push
        // milliseconds later. The guard then sees a running path and cannot tell
        // it apart from a stray one - so it stopped the very push the same walk
        // had just started. Measured in the log of 2026-08-22: nudge at
        // 17:50:00.550, "nachlaufender Pfad abgeraeumt" at .561, "keine Bewegung"
        // at 17:50:01.766, four times over.
        //
        // Nothing is left unwatched while the push runs: the handler limits itself
        // to 3 s and gives up after 1,2 s without movement, and it always calls
        // Path.Stop when it ends. The guard window is pushed out so the FULL
        // guard still follows AFTER the push - a pathfind that was in flight when
        // the walk stopped can still land while the push is under way.
        if (Transitions is { IsActive: true })
        {
            _guardUntil = DateTime.UtcNow.AddSeconds(StopGuardS);
            return;
        }

        if (DateTime.UtcNow >= _guardUntil)
        {
            // Die Frist ist um - aber es rechnet noch. Ein Ergebnis, das jetzt
            // kommt, geht ungefragt an FollowPath (AsyncMoveRequest.Update:50),
            // und der Guard ist genau dagegen gebaut. Bei einer Flugsuche liegen
            // zwischen Ende und Ergebnis gemessene 19 bis 25 s, also ein
            // Vielfaches von StopGuardS - ohne dieses Nachschieben fliegt die
            // Figur eine halbe Minute nach dem Abbruch unbeaufsichtigt los.
            if (_nav.PathfindInProgress && DateTime.UtcNow < _guardHardUntil)
            {
                _guardUntil = DateTime.UtcNow.AddSeconds(StopGuardS);
                return;
            }

            _phase = Phase.Idle;
            return;
        }

        if (!_nav.IsRunning) return;

        _nav.Stop();
        if (_guardWarned) return;
        _guardWarned = true;
        _log.Info("[Nav] Auto-Lauf: nachlaufender Pfad nach dem Ende abgeräumt.");
    }

    /// <summary>
    /// Speaks the route preview once the path exists (user request 2026-07-15).
    /// The player's own position is passed along: vnavmesh's waypoint list starts
    /// at the first hop, so measuring only between waypoints dropped the whole
    /// leg from the character to the path - a 454 m walk was announced as
    /// "practically there" (log 2026-08-10 08:04:45).
    /// </summary>
    private void SpeakRoutePreviewOnce(Vector3 playerPosition, IReadOnlyList<Vector3> waypoints)
    {
        if (_routeSpoken || waypoints.Count == 0) return;
        _routeSpoken = true;

        var last = waypoints[^1];
        _log.Info($"[Nav] Pfad: {waypoints.Count} Wegpunkte, letzter->Ziel={Vector3.Distance(last, _destPosition):F1} m. " +
                  $"Route: {string.Join(" -> ", waypoints.Select(w => $"({Fmt(w)})"))}");

        // A "route" consisting only of the appended destination is not a route at
        // all - vnavmesh found no corridor and just handed the wish back (fact 3).
        // Announcing it produced "Weg zu X, 411 Meter: 411 Meter nach Osten" for a
        // walk that could not take a single step (log 2026-08-10 18:31:21). Stay
        // quiet; the no-approach check speaks the truth a moment later.
        if (waypoints.Count <= 1 &&
            Vector3.Distance(playerPosition, _destPosition) > _stopRange + NoApproachMinDistance)
        {
            _log.Info("[Nav] Pfad besteht nur aus dem angehängten Ziel - keine Routen-Vorschau.");
            return;
        }

        // Cut short (TryBridgePartialPath): the last entry is vnavmesh's appended
        // wish, not a place the path goes. Describing it announced a climb that
        // does not exist ("8 Meter nach Osten, dabei 16 Meter aufwaerts", log
        // 2026-11-28 00:15). Describe only the real part and say that it ends short.
        if (_pathShortfall is { } shortfall && waypoints.Count >= 2)
        {
            var real = waypoints.Take(waypoints.Count - 1).ToList();
            _tolk.Speak(_routes.DescribeRoute(_targetName, real, playerPosition)
                        + AccessibilityStrings.RouteEndsShort(shortfall));
            return;
        }

        // Queued, not interrupting, so it follows "Laufe zu ...".
        _tolk.Speak(_routes.DescribeRoute(_targetName, waypoints, playerPosition));
    }

    /// <summary>
    /// Spoken progress, tied to distance covered rather than the clock: one line
    /// per configured step, so a short hop stays silent and a long run reports a
    /// handful of times. Originally every 3 s, which turned a long walk into a
    /// wall of "noch X Meter" (report 2026-07-18). 0 turns it off.
    /// </summary>
    private void SpeakProgress(float distance)
    {
        var step = _config.AutoWalkProgressStep;
        if (step <= 0 || distance > _lastProgressDistance - step) return;

        _lastProgressDistance = distance;
        _tolk.SpeakInterrupt(AccessibilityStrings.StillToGo(distance));
    }

    private void LogDiagnostics(Vector3 position, float distance, IReadOnlyList<Vector3> waypoints, DateTime now)
    {
        if ((now - _lastDiagAt).TotalSeconds < 1) return;
        _lastDiagAt = now;

        var next = waypoints.Count > 0 ? waypoints[0] : default;
        var distNext = waypoints.Count > 0 ? Vector3.Distance(position, next) : -1f;
        _log.Info($"[NavDiag] pos=({Fmt(position)}) distZiel={distance:F1} restWp={waypoints.Count} " +
                  $"nextWp=({Fmt(next)}) distNextWp={distNext:F1}");
    }

    private static string Fmt(Vector3 v) => $"{v.X:F1}|{v.Y:F1}|{v.Z:F1}";

    // ── Wegenetz-Aufbau mitverfolgen ─────────────────────────────────

    private float _lastMeshProgress = -1f;   // -1 = kein Aufbau läuft
    private int _lastSpokenMeshStep = -1;    // last announced 20 % step (0..4)
    private DateTime _lastMeshRetryLog;

    /// <summary>
    /// Announces the navmesh build in 20 % steps and reports when it is done
    /// (user request 2026-07-18). Without it the player has no way to tell "still
    /// loading" from "broken" - the auto-walk simply refuses to start.
    ///
    /// vnavmesh semantics (NavmeshManager, decompiled 2026-07-18): LoadTaskProgress
    /// is -1 while no build runs, 0 when one starts, grows to 1, and returns to -1
    /// when the task ends - so completion shows up as the drop back to -1, and only
    /// Nav.IsReady tells success from cancellation. Cache-served loads can finish
    /// so fast that no intermediate step is seen; then only start and finish speak.
    ///
    /// Never latches off: the plugin can load a second before vnavmesh does, and
    /// an early failed read used to disable the announcement for the whole session
    /// (log 2026-08-09 21:31).
    /// </summary>
    /// <summary>
    /// Rebuilds the zone's navmesh once per visit to a housing ward, as soon as
    /// the game reports the ward loaded.
    ///
    /// WHY THIS IS NEEDED (measured 2026-08-15, Mist). vnavmesh builds its mesh
    /// when the zone loads: the log has the zone change at 14:43:47 and the mesh
    /// file written at 14:44:04. The houses are still streaming in at that point,
    /// so the mesh describes an EMPTY ward - and nothing ever corrects it,
    /// because NavmeshManager.GetCacheKey is
    /// {bg}__{filter}__{festivals}__{zoneSGs} (decompiled) and carries nothing
    /// about plots. The player then gets walked straight into fences: the path
    /// to a chocobo stable came back as a single waypoint on the destination
    /// (i.e. a straight line) and the character stood still for four seconds.
    /// After a forced rebuild the same walk returned a five-waypoint route
    /// around the obstacles and arrived, and the cached file grew from 543568 to
    /// 652058 bytes. The houses are in the mesh - they were just too late for it.
    ///
    /// THE TRIGGER IS THE GAME'S OWN SIGNAL, not a guessed delay:
    /// <c>HousingManager.CurrentTerritory->IsLoaded()</c>. A timer would have to
    /// be tuned to a stranger's connection; this asks the client whether the ward
    /// is up. Should it ever turn true too early - which would show as a rebuild
    /// that changes nothing - the log line below records the moment it fired, so
    /// the next measurement starts from a fact rather than from a suspicion.
    ///
    /// Once per zone visit. A rebuild costs real time (~10 s here, with the
    /// progress announcements the player hears anyway), so repeating it while
    /// someone walks around their own ward would be worse than the problem.
    /// </summary>
    private unsafe void MonitorHousingMesh()
    {
        var territory = (ushort)_clientState.TerritoryType;
        if (territory != _housingMeshTerritory)
        {
            _housingMeshTerritory = territory;
            _housingMeshRebuilt = false;
        }

        if (_housingMeshRebuilt) return;

        var housing = FFXIVClientStructs.FFXIV.Client.Game.HousingManager.Instance();
        if (housing == null) return;                       // not a housing zone at all

        var ward = housing->CurrentTerritory;
        if (ward == null || !ward->IsLoaded()) return;     // houses not up yet

        // Do not cut into a build that is already running - vnavmesh would only
        // cancel and restart it, and the player would hear the progress twice.
        if (_nav.BuildProgress >= 0f) return;

        _housingMeshRebuilt = true;

        if (!_nav.Rebuild())
        {
            _log.Warning("[Nav] Wohngebiet: Neubau angefordert, aber vnavmesh antwortet nicht.");
            return;
        }

        _log.Info($"[Nav] Wohngebiet {territory}: Netz wird neu gebaut, sobald die Haeuser stehen " +
                  "(HousingTerritory.IsLoaded=True).");
        _tolk.SpeakInterrupt(AccessibilityStrings.HousingMeshRebuilding);
    }

    private ushort _housingMeshTerritory;
    private bool _housingMeshRebuilt;

    private void MonitorMeshBuild()
    {
        if (!_config.AnnounceMeshProgress) return;

        var progress = _nav.BuildProgress;
        if (_nav.LastCallFailed)
        {
            // vnavmesh not up yet (or gone). Keep trying, but log at most once a minute.
            if ((DateTime.UtcNow - _lastMeshRetryLog).TotalSeconds >= 60)
            {
                _lastMeshRetryLog = DateTime.UtcNow;
                _log.Info("[Nav] Wegenetz-Fortschritt noch nicht lesbar, versuche es weiter.");
            }
            return;
        }

        var wasBuilding = _lastMeshProgress >= 0f;
        var isBuilding = progress >= 0f;
        _lastMeshProgress = progress;

        // On the title screen and in character select vnavmesh also builds a
        // short mesh (~30 ms) for the territory of the last played character -
        // TerritoryType still reads that zone there (log 2026-10-10 14:28: 133,
        // IsLoggedIn=False, no LocalPlayer). Without a character nobody can walk,
        // so the progress is tracked but not spoken. LocalPlayer and not
        // IsLoggedIn: Dalamud only reports the login once LocalPlayer exists, and
        // the in-game build started 0.4-0.8 s after that (13:09, 14:29).
        var announce = _objectTable.LocalPlayer != null;

        if (isBuilding)
        {
            if (!wasBuilding)
            {
                _lastSpokenMeshStep = 0;   // step 0 counts as spoken, so 0 % stays quiet
                _log.Info($"[Nav] Wegenetz-Aufbau gestartet. (Spieler={announce}{(announce ? "" : ", Ansage unterdrueckt")})");
                if (announce) _tolk.SpeakInterrupt(AccessibilityStrings.MeshLoading);
                return;
            }

            var step = (int)(progress * 5); // 0..4 = 0/20/40/60/80 %
            if (step > _lastSpokenMeshStep && step < 5)
            {
                _lastSpokenMeshStep = step;
                _log.Info($"[Nav] Wegenetz-Aufbau: {step * 20} % (progress={progress:F2})");
                if (announce) _tolk.SpeakInterrupt(AccessibilityStrings.MeshPercent(step * 20));
            }
            return;
        }

        if (!wasBuilding) return;

        _lastSpokenMeshStep = -1;
        var ready = _nav.IsReady;
        _log.Info($"[Nav] Wegenetz-Aufbau beendet, bereit={ready} (Spieler={announce}{(announce ? "" : ", Ansage unterdrueckt")})");
        if (announce) _tolk.SpeakInterrupt(ready ? AccessibilityStrings.MeshReady : AccessibilityStrings.MeshAborted);
    }

    // ── Ziel folgen (kontinuierlich) ─────────────────────────────────
    //
    // Unlike the one-shot walk - which computes ONE path and stops on arrival -
    // follow keeps re-issuing the path to the target's CURRENT position, so the
    // character trails a moving player and stops when they stop (user request
    // 2026-07-26). FFXIV has no plugin-callable native "follow" (verified against
    // FFXIVClientStructs: MoveController carries no follow field), so this is
    // rebuilt on vnavmesh - the same engine the auto-walk uses.

    private bool _following;
    private ulong _followTargetId;
    private string _followName = string.Empty;
    private ushort _followStartTerritory;
    private Vector3 _lastFollowDest;
    private DateTime _lastFollowPathAt;

    /// <summary>Trail distance in yalms: stop this far behind the target.</summary>
    private const float FollowDistance = 3f;
    /// <summary>Only re-path once the target has drifted this far from the last
    /// commanded destination - keeps a slow target from re-pathing every frame.</summary>
    private const float FollowRepathMove = 1.5f;
    /// <summary>Minimum seconds between re-paths (throttle for vnavmesh).</summary>
    private const double FollowRepathIntervalS = 0.4;

    /// <summary>
    /// Starts following the current game target, or stops a running follow. The
    /// character trails the target at <see cref="FollowDistance"/> and halts when
    /// the target halts; a second key press ends it. Mutually exclusive with the
    /// one-shot auto-walk (each cancels the other).
    /// </summary>
    public void ToggleFollow()
    {
        if (_following)
        {
            StopFollow(announce: true);
            return;
        }

        if (IsActive) Finish(null, "Folgen übernimmt");

        var target = _targetManager.Target ?? _targetManager.SoftTarget;
        if (target == null)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.FollowNoTarget);
            return;
        }
        if (target.GameObjectId == (_objectTable.LocalPlayer?.GameObjectId ?? 0))
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.FollowSelf);
            return;
        }

        _following = true;
        _followTargetId = target.GameObjectId;
        // Same reason as in Toggle: an emptiness check waves through names that
        // hold nothing speakable (icon glyphs, "?"), and it never reaches the
        // sheets. Describe already covers the empty case with UnnamedOfKind.
        _followName = _objectNames.Describe(target);
        _followStartTerritory = (ushort)_clientState.TerritoryType;
        _lastFollowDest = default;         // force the first path immediately
        _lastFollowPathAt = DateTime.MinValue;
        _log.Info($"[Nav] Folgen: gestartet -> {_followName} (id={_followTargetId:X})");
        _tolk.SpeakInterrupt(AccessibilityStrings.Following(_followName));
    }

    private void StopFollow(bool announce)
    {
        if (!_following) return;
        _following = false;
        _nav.Stop();
        // Same guard as the one-shot walk: a pathfind in flight would revive it.
        _phase = Phase.Guarding;
        _guardUntil = DateTime.UtcNow.AddSeconds(StopGuardS);
        _guardHardUntil = DateTime.UtcNow.AddSeconds(StopGuardMaxS);
        _guardWarned = false;
        _log.Info("[Nav] Folgen: gestoppt.");
        if (announce) _tolk.SpeakInterrupt(AccessibilityStrings.FollowStopped);
    }

    /// <summary>Ends a running follow without announcement (e.g. when a walk takes over).</summary>
    public void StopFollowQuiet() => StopFollow(announce: false);

    /// <summary>Runs every frame while follow is active: re-issues the path toward
    /// the target's current position and ends when the target vanishes, the player
    /// leaves, or the zone changes.</summary>
    private void FollowUpdate()
    {
        var player = _objectTable.LocalPlayer;
        if (player == null) { StopFollow(announce: false); return; }

        if ((ushort)_clientState.TerritoryType != _followStartTerritory)
        {
            _log.Info("[Nav] Folgen: Gebiet gewechselt, beende.");
            StopFollow(announce: false);
            _tolk.SpeakInterrupt(AccessibilityStrings.FollowStoppedZone);
            return;
        }

        var target = _objectTable.FirstOrDefault(o => o.GameObjectId == _followTargetId);
        if (target == null)
        {
            _log.Info($"[Nav] Folgen: Ziel {_followTargetId:X} nicht mehr da, beende.");
            StopFollow(announce: false);
            _tolk.SpeakInterrupt(AccessibilityStrings.FollowTargetGone(_followName));
            return;
        }

        var dest = target.Position;
        var distance = Vector3.Distance(player.Position, dest);
        var now = DateTime.UtcNow;

        // Nothing to do while already within trail distance - let the target pull
        // away first (the character stops when the target stops).
        if (distance <= FollowDistance + 0.5f) return;

        if ((now - _lastFollowPathAt).TotalSeconds < FollowRepathIntervalS) return;
        if (_nav.PathfindInProgress) return;

        // Re-path when the target drifted enough OR the previous path already
        // finished (idle but still beyond trail distance - the target walked off).
        if (Vector3.Distance(dest, _lastFollowDest) < FollowRepathMove && _nav.IsRunning) return;

        if (!_nav.MoveCloseTo(dest, FollowDistance))
        {
            if (!_nav.LastCallFailed) return;   // pathfind busy: just try again next frame
            _log.Warning("[Nav] Folgen: vnavmesh antwortet nicht, breche ab");
            StopFollow(announce: false);
            _tolk.SpeakInterrupt(AccessibilityStrings.FollowAbortedUnavailable);
            return;
        }

        _lastFollowDest = dest;
        _lastFollowPathAt = now;
    }

    public void Dispose()
    {
        StopFollowQuiet();
        StopQuiet();
    }
}
