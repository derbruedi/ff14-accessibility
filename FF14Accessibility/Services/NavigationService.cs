using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using LuminaENpcResident = Lumina.Excel.Sheets.ENpcResident;
using LuminaGatheringPoint = Lumina.Excel.Sheets.GatheringPoint;
using CSGameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
// Aliased, not imported wholesale: that namespace carries its own ObjectKind,
// which would collide with the Dalamud one used throughout this file.
using Treasure = FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure;

namespace FF14Accessibility.Services;

/// <summary>
/// Language-independent identity of an object-browser category. Used for all
/// category logic (which browse mode, which object kinds); the spoken label is
/// looked up separately via <see cref="AccessibilityStrings.CategoryLabel"/> so
/// switching announcement language never changes behaviour.
/// </summary>
internal enum NavCategory
{
    All,
    Npcs,
    Merchants,
    Enemies,
    // Verbuendete: alles, was auf der Seite des Spielers kaempft - Trust-Trupp,
    // Duty-Support-NPCs, Gruppe/Allianz, Karfunkel, Fee, Begleitchocobo. Siehe
    // CombatSide.
    Allies,
    Players,
    Objects,
    // Inhalte: Tueren, die in einen Dungeon, eine Pruefung, einen Raid oder eine
    // PvP-Instanz fuehren. Eigene Kategorie und nicht nur ein Wort innerhalb von
    // Objekte, weil eine Tuer ein ZIEL ist - nur diese aufzaehlen zu koennen ist
    // der Punkt. Siehe DungeonSide.
    Duties,
    QuestNpcs,
    QuestObjects,
    QuestEnemies,
    GatheringNodes,
    Fates,
    // Events: gerade laufende Festivals, ein Startort je Gebiet plus die
    // FATE-Orte, die ein Quest-Skript dieser Phase nennt. Siehe EventAreaService.
    EventAreas,
    // Jagdziele: die noch offenen Monster des aktuellen Jagdtagebuch-Rangs.
    // Kommt weder aus der Objekttabelle noch aus der Zone - Quelle sind
    // Jagdtagebuch-Fortschritt und Kartenmarker, siehe HuntingLogService.
    HuntingTargets,
    // Dasselbe fuer das Jagdtagebuch der Staatlichen Gesellschaft: eigener
    // Block, eigener Rang, eigener Fortschritt. Eine ZWEITE Kategorie und keine
    // gemischte Liste, weil beide Tagebuecher unabhaengig voneinander laufen -
    // wer einen Kill sucht, muss wissen, fuer welches Buch er zaehlt.
    GrandCompanyHunt,
    // Blaumagie: die Zauber, die dem Spieler noch fehlen, mit dem Ort, an dem
    // sie zu holen sind. Wie die Jagdziele eine Kategorie aus SHEETS statt aus
    // der Objekttabelle - und aus demselben Grund: die Frage ist "wo muss ich
    // hin", nicht "was steht hier".
    //
    // ABSICHTLICHER UNTERSCHIED ZU DEN JAGDZIELEN: dort fuehrt die Liste zum
    // MONSTER, hier nur zum ORT. Das Spiel fuehrt fuer Blaumagie keine
    // Zuordnung Zauber -> Monster (gegen alle drei Aoz-Sheets geprueft, siehe
    // AozSpellSourceService); wer ankommt, muss den Traeger selbst suchen -
    // dafuer ist die Kategorie "Gegner" einen Tastendruck entfernt.
    BlueMagic,
    // Bestienbuch: fehlende Bestien mit Fundort (XBMPet PlaceName → Karte).
    // Wie Blaumagie nur bei aktivem Bestienbändiger; Numpad3 läuft zum Gebiet
    // bzw. zum lebenden Exemplar, wenn der Pet-Name in der Objekttabelle steht.
    Beastmaster,
    FishingSpots,
    // Dungeonliste: JEDER Eingang zu Dungeon, Pruefung oder Raid im Spiel, nach
    // Stufe sortiert - nicht nur die Tuer in Sichtweite (das ist Duties). Quelle
    // sind die Sheets, deshalb steht hier auch das Ziel drei Zonen weiter, und
    // Numpad3 fuehrt wie bei den Quests ueber die Zonenuebergaenge dorthin. Siehe
    // DutyEntranceService.
    WorldDuties,
    // Dungeon: die Stationen des Wegs durch die Instanz, in Laufreihenfolge.
    // Einzige Kategorie, die NICHT nach Entfernung sortiert - die Reihenfolge ist
    // ihr ganzer Zweck. Quelle sind Pfaddateien im Konfigurationsordner, siehe
    // DungeonRouteService.
    DungeonRoute,
    Aetherytes,
    // Windäther: fehlende Quellen bekannter Gebiete, plus Feldquellen im
    // Gebiet, in dem der Spieler steht. Verdeckte Namen bleiben stumm.
    // Siehe AetherWalkList.
    AetherCurrents,
    QuestGoals,
    AcceptableQuests,
    Levequests,
    Waypoints,
    // [Tiefes Gewoelbe] Nur INNERHALB eines Tiefen Gewoelbes angeboten, wo sie den Weltsatz
    // vollstaendig ersetzen - siehe DeepDungeonCategories. Fallen bekommen keine
    // eigene Kategorie: das Spiel fuehrt eine aufgedeckte Falle als BattleNpc, sie
    // steht also bereits unter Gegner.
    DeepTreasure,
    DeepCairns,
    DeepRooms,
}

/// <summary>A world object picked in the object browser, so walking to it does
/// not depend on the game accepting it as a target.</summary>
/// <param name="ObjectId">GameObjectId, to refresh the position before walking.</param>
/// <param name="Name">Spoken name, for the "walking to X" announcement.</param>
/// <param name="Position">World position at selection time (fallback once the
/// object has left the object table, e.g. after a zone reload).</param>
public sealed record ObjectDestination(ulong ObjectId, string Name, Vector3 Position,
    ObjectKind Kind = ObjectKind.None);

public sealed class NavigationService
{
    private readonly IClientState _clientState;
    private readonly IObjectTable _objectTable;
    private readonly ITargetManager _targetManager;
    private readonly TolkService _tolk;
    private readonly BeaconService _beacon;
    // Wohin man aus einer Gefahrenflaeche heraus muss - hat Vorrang auf dem
    // Peil-Ton (siehe TryDriveEscapeBeacon).
    private readonly EscapeRouteService _escape;
    private readonly CueService _cue;
    private readonly QuestMarkerService _questMarkers;
    private readonly PlacesService _places;
    private readonly FishingService _fishing;
    private readonly GatheringService _gathering;
    private readonly FateService _fates;
    private readonly EventAreaService _eventAreas;
    private readonly RouteService _routes;
    private readonly ShopNpcService _shops;
    private readonly HuntingLogService _huntingLog;
    // Die echten Umrisse eines benannten Gebiets - die Kartenbeschriftung ist
    // nur EIN Punkt davon, siehe AreaRangeService.
    private readonly AreaRangeService _areaRanges;
    private readonly AozSpellSourceService _aozSources;
    private readonly XbmPetSourceService _xbmSources;
    private readonly DutyEntranceService _dutyEntrances;
    private readonly DungeonRouteService _dungeonRoute;
    private readonly LevequestEnemyService _leveEnemies;
    private readonly ObjectNameService _objectNames;
    private readonly ObjectMemoryService _memory;
    private readonly EnemyMarkerService _enemyMarkers;
    private readonly Configuration _config;
    private readonly IDataManager _data;
    // Only read for the movement mode, which decides whether turning the
    // character or turning the camera is what actually steers manual walking.
    private readonly IGameConfig _gameConfig;
    private readonly IPluginLog _log;

    // Aktuell verfolgtes Ziel
    private IGameObject? _trackedObject;
    private string? _trackedName;

    public NavigationService(
        IClientState clientState,
        IObjectTable objectTable,
        ITargetManager targetManager,
        TolkService tolk,
        BeaconService beacon,
        EscapeRouteService escape,
        CueService cue,
        QuestMarkerService questMarkers,
        PlacesService places,
        FishingService fishing,
        GatheringService gathering,
        FateService fates,
        EventAreaService eventAreas,
        RouteService routes,
        ShopNpcService shops,
        HuntingLogService huntingLog,
        AreaRangeService areaRanges,
        AozSpellSourceService aozSources,
        XbmPetSourceService xbmSources,
        DutyEntranceService dutyEntrances,
        DungeonRouteService dungeonRoute,
        LevequestEnemyService leveEnemies,
        ObjectNameService objectNames,
        ObjectMemoryService memory,
        EnemyMarkerService enemyMarkers,
        Configuration config,
        IDataManager data,
        IGameConfig gameConfig,
        IPluginLog log)
    {
        _gameConfig = gameConfig;
        _clientState = clientState;
        _objectTable = objectTable;
        _targetManager = targetManager;
        _tolk = tolk;
        _beacon = beacon;
        _escape = escape;
        _cue = cue;
        _questMarkers = questMarkers;
        _places = places;
        _fishing = fishing;
        _gathering = gathering;
        _fates = fates;
        _eventAreas = eventAreas;
        _routes = routes;
        _shops = shops;
        _huntingLog = huntingLog;
        _areaRanges = areaRanges;
        _aozSources = aozSources;
        _xbmSources = xbmSources;
        _dutyEntrances = dutyEntrances;
        _dungeonRoute = dungeonRoute;
        _leveEnemies = leveEnemies;
        _objectNames = objectNames;
        _memory = memory;
        _enemyMarkers = enemyMarkers;
        _config = config;
        _data = data;
        _log = log;
    }

    private ulong _lastSeenTargetId;   // hard/soft target id from the previous frame
    private ulong _lastSeenHardTargetId; // hard target only (Tab/F1-F12/F/click), for marker priority
    private ulong _ownSelectionId;     // CycleObject announced this id itself already

    /// <summary>
    /// Set by the plugin before <see cref="Update"/>. While true, and while no
    /// walk or auto-walk owns the tone, <see cref="UpdateTargetBeacon"/> leaves
    /// the beacon open so the Blunderville guide can feed it afterwards.
    /// </summary>
    public bool HoldBeacon { get; set; }

    /// <summary>True on a frame where an AoE escape owns the beacon.</summary>
    public bool EscapeBeaconActive { get; private set; }

    /// <summary>
    /// Announces the game target whenever it changes: name, kind, distance,
    /// direction. This makes the game's own targeting keys (Tab, F1-F12, F)
    /// usable without sight. Called every frame from Plugin.OnFrameworkUpdate.
    /// Also drives the walk guide (beacon every frame, speech every 2 s).
    /// </summary>
    public void Update(bool announceTargetChanges)
    {
        EscapeBeaconActive = false;
        // Route preview runs independently of the walk guide (async pathfind).
        PollPreviewTask();

        // LocalPlayer.TargetObject does NOT track UI targeting (verified in-game
        // 2026-07-10: Tab-target set, property stayed null) - ITargetManager does.
        var player = _objectTable.LocalPlayer;
        if (player == null)
        {
            _lastSeenTargetId = 0;
            // Zonenwechsel oder Logout: es gibt keine Richtung mehr, auf die der
            // Ton zeigen koennte. Ohne das laeuft er mit dem letzten Stand weiter,
            // waehrend der Ladebildschirm liegt. Stop statt Idle - auf einem
            // Ladebildschirm hat auch das Geraet nichts offen zu haben (siehe
            // UpdateTargetBeacon).
            if (_beacon.IsRunning) _beacon.Stop();
            if (_walkGuideActive)
            {
                // Player gone (logout/zone change) - the tracked object is
                // invalid now, so end the guide instead of beeping stale data.
                StopWalkGuide();
                _tolk.SpeakInterrupt(AccessibilityStrings.WalkGuideEnded);
                _log.Info("[Nav] Gehhilfe: beendet, Spieler nicht mehr verfügbar.");
            }
            return;
        }

        PollMapFlag(player);
        PollHuntTargetInRange(player);
        PollAimAtSelection();

        // Der Gewoelbe-Leser laeuft vor der Satzwahl: IsActive muss schon den
        // Frame sehen, in dem die Ebene beginnt. Poll schreibt nur ins Log.
        if (DeepDungeon != null)
            DeepDungeon.Poll(player);

        // Welt, Instanz und Gewoelbe tauschen den ganzen Satz. Der Index des
        // anderen Satzes wuerde sonst auf eine Kategorie zeigen, die es hier
        // nicht gibt. Die Ansage gibt es nur an der Instanzgrenze: dort ist der
        // kurze Satz neu, und Quest-Ziele steht absichtlich vorn.
        var browserSet = LiveBrowserSet();
        var territoryId = _clientState.TerritoryType;
        if (_appliedBrowserSet != browserSet)
        {
            var leftInstance = _appliedBrowserSet == BrowserSet.Instance
                               && browserSet == BrowserSet.World;
            var enteredInstance = browserSet == BrowserSet.Instance;
            _appliedBrowserSet = browserSet;
            _orderedCategories = null;
            ClearMarkerSelection();
            _ = Categories;
            _log.Info($"[Nav] Kategoriensatz gewechselt: {BrowserSetName(browserSet)}.");
            if (enteredInstance)
                _tolk.SpeakInterrupt(AccessibilityStrings.CategorySetInstance(CurrentCategoryLabel));
            else if (leftInstance)
                _tolk.SpeakInterrupt(AccessibilityStrings.CategorySetWorld(CurrentCategoryLabel));
        }
        else if (browserSet == BrowserSet.Instance
                 && territoryId != 0
                 && _instanceBrowserTerritory != 0
                 && territoryId != _instanceBrowserTerritory)
        {
            // Zwei Auftragskampf-Gebiete hintereinander, zum Beispiel Tiefer Wald
            // und danach Nordwald. Der Satz bleibt, die alte Auswahl gehoert
            // aber zum vorigen Gebiet.
            ClearMarkerSelection();
            _log.Info($"[Nav] Instanzgebiet gewechselt: {_instanceBrowserTerritory} -> {territoryId}.");
            _tolk.SpeakInterrupt(AccessibilityStrings.CategorySetInstance(CurrentCategoryLabel));
        }

        if (territoryId != 0)
            _instanceBrowserTerritory = territoryId;

        // "Most recent choice wins": acquiring a game target with the game's OWN
        // keys (Tab, F1-F12, F, mouse click) drops any object-browser marker
        // still selected from earlier (a quest goal, waypoint, aetheryte or
        // fishing spot). Without this, Numpad3 kept walking to that stale marker
        // instead of the enemy just targeted in combat (user 2026-07-26) - the
        // marker is checked BEFORE the game target in TryResolveMarkerDestination.
        //
        // HARD target only (ITargetManager.Target): SoftTarget churns as the
        // player passes NPCs, and an ambient soft target must never wipe a marker
        // the player just picked. Browser enemy/NPC selections set the hard target
        // too, but flag themselves via _ownSelectionId - those are left alone
        // (their categories carry no marker anyway, so this is only belt-and-braces).
        var hardTargetId = _targetManager.Target?.GameObjectId ?? 0;
        if (hardTargetId != _lastSeenHardTargetId)
        {
            _lastSeenHardTargetId = hardTargetId;
            if (hardTargetId != 0 && hardTargetId != _ownSelectionId
                && (SelectedQuestDestination != null || SelectedPlaceDestination != null
                    || SelectedObjectDestination != null || SelectedHuntTarget != null
                    || SelectedBlueMagicTarget != null
                    || SelectedBeastTarget != null
                    || SelectedDutyEntrance != null))
            {
                _log.Info($"[Nav] Spiel-Ziel {hardTargetId:X} anvisiert - verwerfe Browser-Markerauswahl, Numpad3 läuft zum Ziel.");
                SelectedQuestDestination = null;
                SelectedPlaceDestination = null;
                SelectedObjectDestination = null;
                SelectedHuntTarget = null;
                SelectedBlueMagicTarget = null;
                SelectedBeastTarget = null;
                SelectedDutyEntrance = null;
                SelectedDungeonStep = null;
            }
        }

        // Announce only when the ACTUAL target changes. V4.24 compared against
        // the id CycleObject WANTED to set - when the game rejected the set
        // (SetHardTarget returns bool, log 2026-07-10 16:39), every N press
        // re-announced the old stuck target.
        var target = _targetManager.Target ?? _targetManager.SoftTarget;
        var targetId = target?.GameObjectId ?? 0;
        if (targetId != _lastSeenTargetId)
        {
            _lastSeenTargetId = targetId;
            var isOwnSelection = targetId != 0 && targetId == _ownSelectionId;
            if (isOwnSelection) _ownSelectionId = 0;

            // No mod tone on targeting an enemy: the GAME already plays one
            // (user report 2026-07-18) - a second blip on top of it is noise,
            // not information. The spoken announcement below stays.
            if (target != null && announceTargetChanges && !isOwnSelection)
            {
                var distance = Vector3.Distance(player.Position, target.Position);
                // Die Farbe steht VOR dem Namen, wie in Sku: sie ist das, was
                // zwei gleichnamige Gegner ueberhaupt erst auseinanderhaelt, und
                // sie muss deshalb gehoert werden, bevor der Name kommt. Wer
                // keine traegt (kein Gegner, nicht im Kampf), bekommt hier eine
                // leere Zeichenkette und die Ansage klingt wie bisher.
                var text = $"{AccessibilityStrings.TargetPrefix}{_enemyMarkers.SpokenPrefix(target)}" +
                           $"{DescribeObject(target)}, " +
                           $"{FormatDistance(distance)}, {CalculateDirection(player, target.Position)}" +
                           $"{DescribeTargetHp(target)}{DescribeTamed(target)}" +
                           $"{DescribePartyPosition(target)}." + AccessibilityStrings.TargetHeight(target.Position.Y - player.Position.Y);
                _log.Info($"[Nav] Zielwechsel: {text} (id={target.GameObjectId:X}, kind={target.ObjectKind})");
                _tolk.SpeakInterrupt(text);
            }
        }

        // Die Flucht aus einer Gefahrenflaeche hat Vorrang vor allem anderen -
        // vor der Gehhilfe und vor dem anvisierten Ziel. Wer in einer Flaeche
        // steht, hat genau eine Aufgabe, und der Ton, der ihn zu einem Erzbrocken
        // fuehrt, hilft ihm dabei nicht.
        //
        // Vorrang statt zweitem Ton: es gibt nur EIN Peil-Signal, zwei
        // gleichzeitig waeren nicht auseinanderzuhalten. Der Warnton
        // (AoeWarningService) laeuft daneben weiter - der ist ein monaurales
        // Brummen und deshalb bewusst nicht mit dem Peil-Ton zu verwechseln.
        if (TryDriveEscapeBeacon(player))
        {
            EscapeBeaconActive = true;
            BeaconProbe(player, "Flucht");
            return;
        }

        if (_walkGuideActive) WalkGuideFrame(player);
        else UpdateTargetBeacon(player);
        BeaconProbe(player, _walkGuideActive ? "Gehhilfe" : "Ziel");
    }

#if DEBUG
    private string _lastBeaconProbe = string.Empty;

    /// <summary>
    /// Schreibt mit, WER den Peil-Ton gerade fuettert und was dabei herauskommt.
    /// Gebaut fuer zwei Meldungen des Users vom 2026-08-23: *"der ton stoppt
    /// nicht wenn man die gehhilfe aus macht"* und *"wenn man sich ausrichtet
    /// passt der ton sich nicht an"*.
    ///
    /// <para>
    /// Die beiden Fragen, die das Log beantworten soll:
    ///   1. STOPPT ER NICHT? Dann zeigt `still=False`, obwohl `quelle=Ziel` und
    ///      `laeuft=False` - also niemand mehr fuettert, aber die Ausgabe steht
    ///      nicht auf stumm. Genau dort sitzt das nicht angekommene `Idle()`.
    ///   2. PASST ER SICH NICHT AN? Dann bleibt `rot` konstant, waehrend sich
    ///      der Spieler dreht - der Beweis, dass die FIGUR stehen bleibt und nur
    ///      die KAMERA sich dreht (`MoveMode` 0). `dirH` daneben zeigt, ob die
    ///      Kamera die Bewegung mitgemacht hat, die die Figur nicht machte.
    /// </para>
    ///
    /// <para>
    /// Nur bei Zustandswechsel. Frueher zusaetzlich einmal/Sekunde als Heartbeat —
    /// das hat das Dalamud-Log dauerhaft mit identischen Zeilen geflutet
    /// (User 2026-09-06: „Meldung die nicht weg geht“), auch wenn der Peil-Ton
    /// aus und nichts laeuft (`offen=False laeuft=False`).
    /// </para>
    /// </summary>
    private void BeaconProbe(IGameObject player, string quelle)
    {
        var dirH = FacingService.CameraFacing();
        var zeile = $"quelle={quelle} still={_beacon.DebugSilent?.ToString() ?? "-"} " +
                    $"eingerastet={_beacon.DebugAligned} offen={_beacon.IsRunning} " +
                    $"schluessel={_beacon.DebugTargetKey:X} gehhilfe={_walkGuideActive} " +
                    $"laeuft={AutoWalk?.IsWalking.ToString() ?? "-"} " +
                    $"rot={player.Rotation:F3} dirH={dirH?.ToString("F3") ?? "-"} " +
                    $"kameraAb={(dirH is { } d ? Normalise180((player.Rotation - d) * (180.0 / Math.PI)) : double.NaN):F1}";

        if (zeile == _lastBeaconProbe) return;
        _lastBeaconProbe = zeile;
        _log.Info($"[BeaconProbe] {zeile}");
    }
#else
    private void BeaconProbe(IGameObject player, string quelle) { }
#endif

    /// <summary>
    /// Fuehrt den Peil-Ton auf den sicheren Punkt, solange der Spieler in einer
    /// Gefahrenflaeche steht. True, wenn die Flucht den Ton uebernommen hat -
    /// dann laeuft in diesem Frame nichts anderes mehr auf dem Ton.
    ///
    /// Der Fluchtton haengt bewusst NICHT am Schalter fuer den Ziel-Peil-Ton:
    /// wer die Zielpeilung abschaltet, will keine Erzbrocken angepeilt bekommen -
    /// er hat damit nicht auf die Warnung verzichtet, in welche Richtung er dem
    /// Einschlag entkommt. Sein Schalter ist der der AoE-Warnung, zu der er
    /// gehoert (siehe CombatService).
    ///
    /// Findet die Suche keinen sicheren Punkt, schweigt der Ton, statt
    /// irgendwohin zu zeigen - aber er gibt den Ton auch nicht an die Gehhilfe
    /// zurueck, solange die Gefahr laeuft: eine Wegweisung mitten in einer
    /// Flaeche wuerde als "hier lang ist es sicher" gehoert.
    /// </summary>
    private bool TryDriveEscapeBeacon(IGameObject player)
    {
        if (!_escape.InDanger) return false;

        if (_escape.SafeSpot is not { } spot)
        {
            _beacon.Start();
            _beacon.Idle();
            return true;
        }

        _beacon.Start();
        var distance = Distance2D(player.Position, spot);
        // targetKey konstant: der Fluchtpunkt darf sich verschieben, ohne dass
        // der Ton jedes Mal neu ansetzt. Er wird nur EINMAL neu angesetzt,
        // naemlich wenn die Flucht den Ton uebernimmt - dafuer sorgt der
        // Schluesselwechsel gegenueber dem vorherigen Ziel von selbst.
        _beacon.Update(RelativeAngle(player, spot), distance, BeaconKind.Escape,
                       arrived: false, targetKey: EscapeBeaconKey);
        return true;
    }

    /// <summary>Eigener Schluessel fuer den Fluchtton, damit der Wechsel von und
    /// zu ihm den Ton sauber neu ansetzt (siehe BeaconService.Update).</summary>
    private const ulong EscapeBeaconKey = ulong.MaxValue;

    // ── Peil-Ton auf das anvisierte Ziel ──
    //
    // Wunsch des Users (2026-08-19): der Ton soll je nach Zielart anders klingen,
    // mit der Entfernung leiser werden und verstummen, sobald man richtig
    // ausgerichtet steht (Aufzuege, Plattformen). Die ganze Signallogik sitzt in
    // BeaconService; hier wird nur beantwortet: WORAUF zielt er gerade?
    //
    // ZWEI QUELLEN:
    //   Gehhilfe AN  -> WalkGuideFrame fuettert den Ton. Sie kennt den naechsten
    //                   WEGPUNKT, also die Richtung, in die man wirklich laufen
    //                   muss, und sie kann auch auf eine blosse Position zeigen.
    //   Gehhilfe AUS -> diese Methode, und NUR auf ein anvisiertes Ziel. Eine
    //                   Auswahl im Browser allein loest keinen Ton aus.
    private void UpdateTargetBeacon(IGameObject player)
    {
        if (!_config.TargetBeaconEnabled)
        {
            if (_beacon.IsRunning) _beacon.Stop();
            return;
        }

        // DER TON GEHOERT ZUM LAUFEN, NICHT ZUM ANVISIEREN.
        //
        // Bis v5.89 hing diese Methode an nichts weiter als "es ist etwas
        // anvisiert" - die Vorgabe des Users vom 2026-08-19 ("die toene fuer
        // getrackte sachen sollen auch kommen wenn die gehhilfe aus ist aber dann
        // nur wenn was anvisiert ist"). Im Kampf ist aber IMMER etwas anvisiert,
        // und damit lief der Ton dauerhaft ueber allem. Rueckmeldung aus der
        // Spielerschaft 2026-08-23: *"now its all on every time and you hear it
        // over everything"*. Der User hat die Vorgabe daraufhin gekippt
        // (2026-08-23): der Ton laeuft nur noch, solange wirklich ein Lauf laeuft.
        //
        // Vor 9ec2f24 speiste AUSSCHLIESSLICH die Gehhilfe den Ton (nachgesehen in
        // 9ec2f24^: `if (_walkGuideActive) WalkGuideFrame(player);` ohne
        // else-Zweig). Der Auto-Lauf kommt hier bewusst dazu: auch er ist ein
        // bewusst ausgeloester Vorgang mit Anfang und Ende, also kein
        // Dauerzustand - genau der Unterschied, ueber den sich die Spieler
        // beschwert haben.
        //
        // STOP, NICHT IDLE - und das ist eine Korrektur von heute Vormittag.
        //
        // `Idle()` schaltet nur stumm und LAESST DAS AUDIOGERAET OFFEN. Das war
        // richtig, solange der Ton bei jedem anvisierten Ziel lief: dann kam der
        // naechste Ton im Sekundentakt, und Auf- und Zumachen kostete nur einen
        // hoerbaren Aussetzer. Seit der Ton an einen LAUF gebunden ist, ist das
        // Gegenteil richtig - bis zum naechsten Lauf vergehen Minuten, und ein
        // offener Ausgabestrom schiebt die ganze Zeit Stille durch die Soundkarte.
        //
        // GEMESSEN 2026-08-23: nach dem Ende der Gehhilfe stand die Sonde eine
        // Minute lang auf `still=True offen=True` - stumm, aber offen. Der User
        // meldete waehrenddessen *"er verschwindet nicht beim ausmachen"*. Ein
        // offener Strom rauscht je nach Soundkarte hoerbar; das ist die einzige
        // Erklaerung, die dazu passt, dass die Software stumm ist und trotzdem
        // etwas zu hoeren war.
        //
        // Der Aussetzer beim naechsten Start ist verkraftbar: ein Lauf beginnt
        // ohnehin mit einer gesprochenen Ansage, hinter der das Geraet aufgeht.
        if (AutoWalk is not { IsWalking: true })
        {
            if (HoldBeacon) return;
            if (_beacon.IsRunning) _beacon.Stop();
            return;
        }

        if (!TryGetBeaconTarget(out var position, out var kind, out var targetKey))
        {
            // Kein Ziel: schweigen, aber das Audiogeraet offen lassen - beim
            // Durchblaettern wechselt das Ziel im Sekundentakt.
            if (_beacon.IsRunning) _beacon.Idle();
            return;
        }

        _beacon.Start();   // folgenlos, wenn schon offen
        // 2D: Hoehe zaehlt weder fuer die Drehung noch fuer "stehe ich drauf",
        // und Markerpositionen fuehren ohnehin keine (Y = 0).
        var distance = Distance2D(player.Position, position);
        _beacon.Update(RelativeAngle(player, position), distance, kind,
                       arrived: distance <= AutoWalkService.StopRange, targetKey: targetKey);
    }

    /// <summary>
    /// Worauf der Peil-Ton zeigt, solange die Gehhilfe AUS ist: auf das
    /// anvisierte Ziel - und nur darauf.
    ///
    /// Vorgabe des Users (2026-08-19): *"die toene fuer getrackte sachen sollen
    /// auch kommen wenn die gehhilfe aus ist aber dann nur wenn was anvisiert
    /// ist"*. Eine blosse Auswahl im Objekt-Browser reicht also NICHT. Der
    /// Unterschied ist hoerbar und gewollt: der Browser blaettert im
    /// Sekundentakt durch die Umgebung, und jeder Schritt wuerde sonst einen
    /// neuen Dauerton starten. Anvisieren ist die bewusste Entscheidung "DAS da".
    ///
    /// FOLGE, die im Blick bleiben muss: was das Spiel nicht anvisieren laesst
    /// (Quest-Requisiten, Kartenmarker, Quest- und Inhalts-Ziele, die gar kein
    /// Objekt sind), bekommt hier keinen Ton. Fuer die ist die Gehhilfe der Weg -
    /// sie fuehrt den Ton auf eine Position, ganz ohne anvisiertes Objekt.
    ///
    /// KEIN SOFT-TARGET: das wandert beim Vorbeilaufen von NPC zu NPC, und der
    /// Ton wuerde die Stimme wechseln, ohne dass der Spieler etwas getan haette.
    /// </summary>
    private bool TryGetBeaconTarget(out Vector3 position, out BeaconKind kind, out ulong targetKey)
    {
        position = default;
        kind = BeaconKind.Object;
        targetKey = 0;

        if (_targetManager.Target is not { } target) return false;

        // Verschwundenes Ziel: der Ton hoert auf (Vorgabe des Users 2026-08-19).
        // Normalerweise raeumt das Spiel selbst auf und setzt das Ziel auf null -
        // IsValid ist das Netz darunter, denn ein Zeiger auf ein entladenes
        // Objekt liefert sonst eine Position, die niemand mehr besetzt.
        if (!target.IsValid()) return false;

        // Erlegter Gegner: fuer den Spieler ist er weg, auch solange die Leiche
        // noch anvisiert bleibt. Die Pruefung gilt NUR fuer Lebewesen - was
        // IsDead an einer Tuer oder Truhe bedeutet, ist nicht gemessen, und eine
        // Tuer, die sich faelschlich fuer tot haelt, waere ein stummer Ton ohne
        // Erklaerung.
        if (target.ObjectKind is ObjectKind.BattleNpc or ObjectKind.Pc && target.IsDead) return false;

        position = target.Position;
        kind = BeaconKindForObject(target);
        // Die Objekt-Id ist die Kennung: wird ein anderes Ziel anvisiert, bricht
        // der Ton fuer das alte ab, statt mitten im Takt die Stimme zu wechseln.
        targetKey = target.GameObjectId;
        return true;
    }

    /// <summary>
    /// Die Stimme, mit der ein Objekt gepeilt wird. Gegner und Verbuendete sind
    /// beide BattleNpc - getrennt wird ueber <see cref="CombatSide"/>, dieselbe
    /// Unterscheidung, die auch die Kategorien Gegner und Verbuendete benutzen;
    /// ein Trupp-Kollege darf nicht wie eine Warnung klingen.
    /// </summary>
    private BeaconKind BeaconKindForObject(IGameObject obj) => obj.ObjectKind switch
    {
        ObjectKind.BattleNpc     => CombatSide.IsAlly(obj) ? BeaconKind.Npc : BeaconKind.Enemy,
        ObjectKind.EventNpc      => BeaconKind.Npc,
        ObjectKind.Pc            => BeaconKind.Npc,
        ObjectKind.GatheringPoint => BeaconKind.Gathering,
        ObjectKind.Aetheryte     => BeaconKind.Aetheryte,
        // Eine Inhalts-Tuer sieht in der Objekttabelle aus wie jedes andere
        // EventObj - erst das Sheet sagt, dass sie in einen Dungeon fuehrt.
        ObjectKind.EventObj      => DungeonSide.Describe(obj, _data, _log) != null
                                        ? BeaconKind.DutyEntrance
                                        : BeaconKind.Object,
        _                        => BeaconKind.Object,
    };

    // ── Objekt-Browser: mit einer Taste durch Objekte in der Nähe blättern ──

    internal static readonly ObjectKind[] AllBrowseKinds =
    {
        ObjectKind.EventNpc, ObjectKind.BattleNpc, ObjectKind.Pc,
        ObjectKind.EventObj, ObjectKind.Treasure,
        ObjectKind.GatheringPoint, ObjectKind.Aetheryte,
        // HousingEventObject (kind 12) is the game's own class for the usable
        // furniture in the housing wards. Without it the browser was blind to
        // things standing in plain sight and fully targetable - measured with
        // /acc objprobe in Mist (2026-08-15): "Chocobo-Stall" 12,5 m away,
        // "Mogry-Briefkasten" 11 m, "Dodo-Diarium-Pult" 36 m, all named by the
        // game itself and all zielbar=True. The user went looking for the
        // chocobo stable and the browser did not have it.
        ObjectKind.HousingEventObject,
    };

    // Kinds == null marks the marker categories (quest objectives and map
    // waypoints): they browse positions, not ObjectTable game objects.
    // The category is identified by the language-independent NavCategory key,
    // NOT by its spoken label, so switching announcement language (/acc lang)
    // never breaks the category logic. The label is resolved for speech only,
    // via AccessibilityStrings.CategoryLabel.
    private static readonly (NavCategory Cat, ObjectKind[]? Kinds)[] WorldCategories =
    {
        (NavCategory.All,             AllBrowseKinds),
        (NavCategory.Npcs,            new[] { ObjectKind.EventNpc }),
        // Merchants: the same NPCs, kept to those the game links to a shop sheet
        // (ShopNpcService) - see GetCategoryObjects.
        (NavCategory.Merchants,       new[] { ObjectKind.EventNpc }),
        (NavCategory.Enemies,         new[] { ObjectKind.BattleNpc }),
        // Verbuendete: dieselben Objektarten wie Gegner, plus Pc, in
        // GetCategoryObjects von CombatSide getrennt - ein Dungeon-Trupp ist
        // BattleNpc, solange er aus Trust/Duty-Support besteht, und Pc, sobald es
        // echte Mitspieler sind. Der Browser muss beides unter einer Kategorie
        // finden.
        (NavCategory.Allies,          new[] { ObjectKind.BattleNpc, ObjectKind.Pc }),
        (NavCategory.Players,         new[] { ObjectKind.Pc }),
        // HousingEventObject only here and in "Alles", not in the quest variants:
        // furniture is never what a quest marker points at, and adding it there
        // would only widen a scan that exists to narrow one.
        (NavCategory.Objects,         new[] { ObjectKind.EventObj, ObjectKind.Treasure, ObjectKind.HousingEventObject }),
        // Inhalte: dieselbe Form wie Haendler oben - eine Objektart, eingeengt
        // durch eine Nachschlage-Klasse, die die spieleigenen Sheets liest.
        // Treasure fehlt mit Absicht: eine Inhalts-Tuer ist immer ein EventObj,
        // Schatztruhen wuerden den Scan nur verbreitern.
        (NavCategory.Duties,          new[] { ObjectKind.EventObj }),
        // Quest-only variants of the three categories above (user request
        // 2026-08-02). Same object kinds, but restricted to what the current
        // quest markers point at - see IsQuestOnlyCategory / GetCategoryObjects.
        (NavCategory.QuestNpcs,       new[] { ObjectKind.EventNpc }),
        (NavCategory.QuestObjects,    new[] { ObjectKind.EventObj, ObjectKind.Treasure }),
        (NavCategory.QuestEnemies,    new[] { ObjectKind.BattleNpc }),
        // Sammelpunkte: keine Objekttabellen-Kategorie mehr (V6.00). Quelle ist
        // GatheringService (Zonen-Layout statt geladener Objekte), gefiltert auf
        // die AKTIVE Sammlerklasse und kartenuebergreifend - siehe
        // IsGatheringSpotCategory / CycleGatheringDestination.
        (NavCategory.GatheringNodes,  null),
        // FATEs kommen aus dem FateManager (FateService), nicht aus der ObjectTable:
        // FATEs stehen NIE im Aufgaben-Journal - reine Welt-Ereignisse, die das Spiel
        // nur hier und auf der Karte fuehrt. Position speist den Numpad3-Auto-Lauf.
        (NavCategory.Fates,           null),
        // Events: Yo-kai-Zonen und Collab-Event-FATE-Spawns.
        (NavCategory.EventAreas,      null),
        // Jagdziele: was der aktuelle Rang des Jagdtagebuchs noch verlangt, mit
        // dem Gebiet, in dem das Monster lebt. Wie die Quest-Ziele auch dann,
        // wenn es in einer anderen Zone liegt - dort fuehrt Numpad3 zum
        // Uebergang statt ins Leere.
        (NavCategory.HuntingTargets,  null),
        // Jagdziele der Staatlichen Gesellschaft: gleiche Quelle, gleicher Weg,
        // nur ein anderer Block des Jagdtagebuchs. Steht direkt daneben, weil es
        // dieselbe Frage beantwortet - nur fuer das andere Buch.
        (NavCategory.GrandCompanyHunt, null),
        // Blaumagie: die noch fehlenden Zauber mit ihrem Fundort. Quelle sind
        // die Aoz-Sheets plus die Freischaltfrage ans Spiel, nicht die
        // ObjectTable - genau wie bei den Jagdzielen daneben, und aus demselben
        // Grund: ein Zauber, dessen Ort drei Zonen weiter liegt, steht in keiner
        // Objektliste. Siehe AozSpellSourceService.
        (NavCategory.BlueMagic,       null),
        // Bestien: fehlende Einträge des Bestienbuchs mit Fundort. Quelle
        // XBMPet + XBMManager.IsPetUnlocked — siehe XbmPetSourceService.
        (NavCategory.Beastmaster,     null),
        // Angelplätze kommen aus dem FishingSpot-Sheet (FishingService), nicht aus
        // der ObjectTable: das Sheet kennt ALLE Angelplätze der Zone (das Spiel
        // streamt Angel-Löcher als Objekt erst in ~100 m ein, als Suche nach "wo
        // kann ich angeln" nutzlos) - genau wie bei den Ätheryten (User 2026-07-25).
        (NavCategory.FishingSpots,    null),
        // Dungeonliste: kommt aus DutyEntranceService (Sheets), nicht aus der
        // ObjectTable. Genau das ist der Punkt - die Kategorie "Inhalte" darueber
        // kennt nur geladene Tueren, diese kennt jede Tuer der Welt samt Stufe.
        (NavCategory.WorldDuties,     null),
        // Dungeon: kommt aus einer Pfaddatei (DungeonRouteService), nicht aus der
        // ObjectTable und nicht aus den Sheets. Steht direkt hinter den beiden
        // Tuer-Kategorien, weil es die Fortsetzung derselben Frage ist: erst
        // hinein, dann hindurch.
        (NavCategory.DungeonRoute,    null),
        // Ätheryten kommen aus den Kartendaten (PlacesService), nicht aus der
        // ObjectTable: die Marker kennen ALLE Ätheryten + Aethernet-Splitter
        // der Zone, die Objektsuche nur die in ~100 m (User-Wunsch 2026-07-13).
        (NavCategory.Aetherytes,      null),
        // Windäther: gleiche Bauart wie die Ätheryten daneben, nur dass die
        // Punkte fehlende Strömungen sind und auch in einer anderen Zone liegen.
        (NavCategory.AetherCurrents,  null),
        (NavCategory.QuestGoals,      null),
        (NavCategory.AcceptableQuests,null),
        // Freibriefe: giver NPCs (Levemete) + objectives of accepted leves, both
        // from the Map singleton (QuestMarkerService), not the ObjectTable - the
        // markers know the NPC and the task spot even out of streaming range.
        (NavCategory.Levequests,      null),
        (NavCategory.Waypoints,       null),
    };

    /// <summary>
    /// [Tiefes Gewoelbe] Der Kategoriensatz INNERHALB eines Gewoelbes. Er ersetzt den Weltsatz
    /// vollstaendig, solange der Spieler in einem Gewoelbe ist.
    ///
    /// Eine Ebene enthaelt genau diese Arten von Dingen; sich durch sechzehn
    /// Weltkategorien - Angelplaetze, Freibriefe, Aetheryten - zu blaettern, um sie zu
    /// erreichen, sind fuenfzehn Tastendruecke Rauschen.
    ///
    /// ALLES bleibt drin, mit Absicht: nichts darf unerreichbar werden, nur weil keine
    /// Regel darauf gepasst hat. Was die Einordnung nicht erkennt, ist genau einen
    /// Tastendruck entfernt - wie zuvor.
    /// </summary>
    private static readonly (NavCategory Cat, ObjectKind[]? Kinds)[] DeepDungeonCategories =
    {
        (NavCategory.All,          AllBrowseKinds),
        // Raeume kommen vom Content-Director, nicht aus der Objekttabelle - siehe
        // DeepDungeonFloor. Kinds == null markiert das, wie bei den Markern auch.
        (NavCategory.DeepRooms,    null),
        // Schaetze nehmen ObjectKind.Treasure zusaetzlich zu EventObj: jede bisher
        // gemessene Gewoelbe-Truhe ist ein EventObj, aber eine Truhe, die das Spiel
        // unter seiner eigenen Truhen-Art fuehrt, darf nie aus der Kategorie fallen.
        (NavCategory.DeepTreasure, new[] { ObjectKind.EventObj, ObjectKind.Treasure }),
        (NavCategory.DeepCairns,   new[] { ObjectKind.EventObj }),
        (NavCategory.Enemies,      new[] { ObjectKind.BattleNpc }),
        // Verbuendete: dieselben Arten wie im Weltsatz - BattleNpc, solange der Trupp
        // aus Trust/Duty-Support besteht, Pc, sobald es echte Mitspieler sind. Der
        // Filter in GetCategoryObjects bleibt unveraendert: CombatSide.IsAlly sagt nur
        // dann ja, wenn das SPIEL etwas als Begleiter oder Gruppenmitglied fuehrt, und
        // eine Ebene, auf der man allein ist, antwortet damit von selbst mit "0".
        //
        // SIE WIRD AUCH LEER ANGEBOTEN, anders als Schaetze oder Leuchten, weil "ist
        // jemand bei mir?" eine echte Frage ist, deren leere Antwort ebenfalls echt
        // ist. Dafuer war nichts zu tun: IsCategoryAvailable kennt fuer Verbuendete
        // keine Regel und laesst sie deshalb stehen.
        //
        // Nachgetragen 2026-08-21 beim Merge von PR #6. Der hatte sie ausgelassen,
        // solange NavCategory.Allies noch einem anderen offenen PR gehoerte - jener
        // (#3, "Zwei neue Objekt-Kategorien") liegt seit dem 10.08. in main.
        (NavCategory.Allies,       new[] { ObjectKind.BattleNpc, ObjectKind.Pc }),
    };

    /// <summary>
    /// Der gerade gueltige Kategoriensatz. Der Wechsel wird in <see cref="Update"/>
    /// erkannt; die Begrenzung hier ist nur eine Absicherung, damit ein Index aus
    /// einem anderen Satz nie ausserhalb liest.
    ///
    /// SEIT 2026-08-26 GEHT DER SATZ DURCH DIE REIHENFOLGE DES SPIELERS: er darf
    /// die Kategorien im Einstellungsmenue sortieren und einzelne ganz
    /// abschalten (siehe <see cref="ListOrder"/> und Configuration).
    ///
    /// GECACHT, und das ist kein vorschnelles Optimieren: diese Property wird von
    /// einem Dutzend anderer Properties gelesen, die ihrerseits in jedem Frame
    /// laufen. Ohne Cache sortierte und filterte die Mod die Liste mehrfach pro
    /// Frame, obwohl sich das Ergebnis nur beim Umsortieren aendert. Der
    /// Konfigurations-Stempel sagt genau das an - siehe Configuration.OrderStamp.
    /// </summary>
    private (NavCategory Cat, ObjectKind[]? Kinds)[] Categories
    {
        get
        {
            var set = LiveBrowserSet();
            if (_orderedCategories == null || _orderedSet != set || _orderedStamp != _config.OrderStamp)
                RebuildCategoryOrder(set);

            if (_categoryIndex >= _orderedCategories!.Length) _categoryIndex = 0;
            return _orderedCategories;
        }
    }

    /// <summary>
    /// Baut den sortierten und gefilterten Kategoriensatz neu.
    ///
    /// Setzt den Browser dabei auf die erste Kategorie zurueck. Der Index zeigt
    /// nach einer Umsortierung sonst auf eine ANDERE Kategorie als vorher, ohne
    /// dass irgendetwas das sagt - der Spieler drueckt Bild-ab und bekommt einen
    /// Gegenstand aus einer Kategorie, die er nie gewaehlt hat. Von vorn
    /// anzufangen ist der einzige Zustand, der nach dem Umsortieren noch stimmt.
    /// </summary>
    private void RebuildCategoryOrder(BrowserSet set)
    {
        var (source, order, hidden) = CategoryLists(set);

        _orderedCategories = ListOrder.Apply(source, CategoryKey, order, hidden).ToArray();
        _orderedSet = set;
        _orderedStamp = _config.OrderStamp;
        _categoryIndex = 0;
        _cycleIndex = -1;

        _log.Info($"[Browser] Kategoriensatz neu geordnet ({BrowserSetName(set)}): " +
                  $"{_orderedCategories.Length} von {source.Length} sichtbar.");
    }

    /// <summary>Welcher Satz gerade gilt, und welche gespeicherte Reihenfolge dazu gehoert.</summary>
    private ((NavCategory Cat, ObjectKind[]? Kinds)[] Source, List<string> Order, List<string> Hidden) CategoryLists(BrowserSet set)
        => set switch
        {
            BrowserSet.Deep => (DeepDungeonCategories, _config.DeepCategoryOrder, _config.DeepCategoryHidden),
            BrowserSet.Instance => (InstanceCategorySet.Entries, _config.InstanceCategoryOrder, _config.InstanceCategoryHidden),
            _ => (WorldCategories, _config.ObjectCategoryOrder, _config.ObjectCategoryHidden),
        };

    private enum BrowserSet { World, Instance, Deep }

    /// <summary>Gewoelbe schlaegt Instanz, Instanz schlaegt Welt.
    /// Territorium 0 ist der Ladebildschirm: der letzte Satz bleibt, sonst
    /// sagt der Wechsel kurz "Welt" und gleich darauf wieder "Instanz".</summary>
    private BrowserSet LiveBrowserSet()
    {
        if (DeepDungeon?.IsActive == true) return BrowserSet.Deep;
        if (_clientState.TerritoryType == 0)
            return _appliedBrowserSet ?? BrowserSet.World;
        return IsClosedInstanceTerritory() ? BrowserSet.Instance : BrowserSet.World;
    }

    private static string BrowserSetName(BrowserSet set) => set switch
    {
        BrowserSet.Deep => "Gewölbe",
        BrowserSet.Instance => "Instanz",
        _ => "Welt",
    };

    /// <summary>
    /// Liest das aktuelle Territorium einmal je Zonenwechsel. Eine fehlende Zeile
    /// oder ein wurfender Aufruf laesst die Weltliste stehen: ohne Lesen duerfen
    /// Kategorien nicht verschwinden.
    /// </summary>
    private bool IsClosedInstanceTerritory()
    {
        var territoryId = _clientState.TerritoryType;
        if (territoryId == 0) return false;
        if (territoryId == _instanceTerritoryId) return _instanceTerritoryClosed;

        _instanceTerritoryId = territoryId;
        _instanceTerritoryClosed = ReadClosedInstance(territoryId);
        return _instanceTerritoryClosed;
    }

    private bool ReadClosedInstance(uint territoryId)
    {
        try
        {
            var sheet = _data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>();
            if (sheet == null || !sheet.TryGetRow(territoryId, out var row))
            {
                _log.Info($"[Browser] Territorium {territoryId} nicht im Blatt. Weltsatz.");
                return false;
            }

            var questBattle = row.QuestBattle.RowId;
            uint contentType = 0;
            var cfcId = row.ContentFinderCondition.RowId;
            if (cfcId != 0)
            {
                var conditions = _data.GetExcelSheet<Lumina.Excel.Sheets.ContentFinderCondition>();
                if (conditions != null && conditions.TryGetRow(cfcId, out var condition))
                    contentType = condition.ContentType.RowId;
            }

            var closed = InstanceCategorySet.Applies(questBattle, contentType);
            _log.Info($"[Browser] Territorium {territoryId}: Questkampf={questBattle}, " +
                      $"Inhaltsart={contentType}, Satz={(closed ? "Instanz" : "Welt")}.");
            return closed;
        }
        catch (Exception ex)
        {
            _log.Warning(ex, $"[Browser] Territorium {territoryId} nicht lesbar. Weltsatz.");
            return false;
        }
    }

    /// <summary>Der gespeicherte Schluessel einer Kategorie: der Enum-NAME, nie
    /// sein Zahlenwert und nie die gesprochene Beschriftung. Beides aendert sich -
    /// der Zahlenwert, sobald jemand einen Wert einfuegt, die Beschriftung mit
    /// "/acc lang".</summary>
    private static string CategoryKey((NavCategory Cat, ObjectKind[]? Kinds) entry) => entry.Cat.ToString();

    /// <summary>Der gerade gueltige Kategoriensatz fuer das Einstellungsmenue:
    /// sortiert wie der Spieler es festgelegt hat, aber NICHTS ausgeblendet - eine
    /// abgeschaltete Kategorie muss erreichbar bleiben, sonst kann er sie nie
    /// wieder einschalten.</summary>
    internal List<NavCategory> OrderableCategories
    {
        get
        {
            var (source, order, _) = CategoryLists(LiveBrowserSet());
            return ListOrder.Sort(source, CategoryKey, order).ConvertAll(static e => e.Cat);
        }
    }

    /// <summary>Ob gerade der Gewoelbe-Satz gilt. Das Einstellungsmenue sagt es im
    /// Titel, damit der Spieler weiss, welche Liste er umsortiert.</summary>
    internal bool DeepCategorySetActive => LiveBrowserSet() == BrowserSet.Deep;

    /// <summary>Ob gerade der Instanz-Satz gilt. Eigene Reihenfolge, siehe
    /// <see cref="Configuration.InstanceCategoryOrder"/>.</summary>
    internal bool InstanceCategorySetActive => LiveBrowserSet() == BrowserSet.Instance;

    /// <summary>Die gesprochene Beschriftung einer Kategorie, in der aktiven
    /// Sprache. Oeffentlich, weil das Einstellungsmenue dieselben Namen braucht,
    /// die der Browser ansagt - zwei Namensquellen fuer dieselbe Kategorie waeren
    /// genau die Art Abweichung, die niemand bemerkt.</summary>
    internal static string CategoryLabelOf(NavCategory cat) => cat switch
    {
        NavCategory.DeepRooms    => AccessibilityStrings.DeepCategoryRooms,
        NavCategory.DeepTreasure => AccessibilityStrings.DeepCategoryTreasure,
        NavCategory.DeepCairns   => AccessibilityStrings.DeepCategoryCairns,
        _                        => AccessibilityStrings.CategoryLabel(cat),
    };

    /// <summary>
    /// [Tiefes Gewoelbe] Der Gewoelbe-Leser, oder null, solange er nicht gesetzt ist - dann verhaelt sich
    /// diese Datei exakt wie in der offenen Welt. Eine Property statt eines
    /// Konstruktor-Arguments, damit die Signatur unveraendert bleibt.
    /// </summary>
    public DeepDungeonNav? DeepDungeon { get; set; }

    /// <summary>
    /// Der Auto-Lauf, oder null solange er nicht gesetzt ist. Gebraucht wird davon
    /// genau eine Auskunft: laeuft gerade einer? Sie entscheidet, ob der Peil-Ton
    /// ueberhaupt spielen darf (siehe <see cref="UpdateTargetBeacon"/>).
    ///
    /// Eine Property statt eines Konstruktor-Arguments, weil Plugin.cs diesen
    /// Dienst frueher baut als den Auto-Lauf - dieselbe Bauordnung wie bei
    /// <see cref="DeepDungeon"/>. Bleibt sie null, schweigt der Ton ausserhalb der
    /// Gehhilfe; das ist die stillere und damit die sichere Richtung.
    /// </summary>
    public AutoWalkService? AutoWalk { get; set; }

    /// <summary>
    /// Der Heilmonitor, nur fuer die Gruppennummer an der Zielansage gebraucht
    /// (siehe <see cref="DescribePartyPosition"/>). Property und nicht
    /// Konstruktor-Argument aus demselben Grund wie bei <see cref="AutoWalk"/>:
    /// Plugin.cs baut die Navigation frueher als den Monitor. Bleibt sie null,
    /// entfaellt nur die Nummer.
    /// </summary>
    public PartyMonitorService? PartyMonitor { get; set; }

    /// <summary>
    /// Fehlende Windätherquellen. Plugin.cs setzt das, nachdem der Fensterleser
    /// steht: die Navigation wird früher gebaut. Das Argument ist die
    /// Territorien-Id, mit der Num3 den Zonenwechsel prüft. Null heißt, die
    /// Liste ist nicht angebunden.
    /// </summary>
    internal Func<uint, AetherWalkReport>? AetherWalks { get; set; }

    /// <summary>Der sortierte und gefilterte Kategoriensatz, oder null solange er
    /// noch nie gebraucht wurde. Siehe <see cref="Categories"/>.</summary>
    private (NavCategory Cat, ObjectKind[]? Kinds)[]? _orderedCategories;

    /// <summary>Fuer welchen Satz <see cref="_orderedCategories"/> gebaut wurde.</summary>
    private BrowserSet _orderedSet;

    /// <summary>Der Satz, den <see cref="Update"/> dem Spieler schon angesagt hat.
    /// Null bis zum ersten Frame mit einem Spieler.</summary>
    private BrowserSet? _appliedBrowserSet;

    /// <summary>Letztes Territorium, fuer das der Instanz-Satz schon galt.
    /// 0 heisst: noch keins gesehen.</summary>
    private uint _instanceBrowserTerritory;

    /// <summary>Territorium, fuer das <see cref="_instanceTerritoryClosed"/> gilt.
    /// 0 heisst: noch nicht gelesen.</summary>
    private uint _instanceTerritoryId;

    /// <summary>Ob das gecachte Territorium den kurzen Instanz-Satz bekommt.</summary>
    private bool _instanceTerritoryClosed;

    /// <summary>Der Konfigurations-Stempel, mit dem <see cref="_orderedCategories"/>
    /// gebaut wurde. Startet auf einem Wert, den kein gespeicherter Stempel treffen
    /// kann, damit der erste Zugriff in jedem Fall neu baut.</summary>
    private int _orderedStamp = int.MinValue;

    /// <summary>The spoken label of the current category, in the active language.</summary>
    private string CurrentCategoryLabel => CategoryLabelOf(Categories[_categoryIndex].Cat);

    /// <summary>[Tiefes Gewoelbe] Ob der Browser gerade auf der Raumliste steht.</summary>
    private bool IsDeepRoomCategory => Categories[_categoryIndex].Cat == NavCategory.DeepRooms;

    private bool IsQuestCategory           => Categories[_categoryIndex].Cat == NavCategory.QuestGoals;
    private bool IsQuestObjectCategory     => Categories[_categoryIndex].Cat == NavCategory.QuestObjects;
    private bool IsUnacceptedQuestCategory => Categories[_categoryIndex].Cat == NavCategory.AcceptableQuests;
    private bool IsLevequestCategory       => Categories[_categoryIndex].Cat == NavCategory.Levequests;
    private bool IsPlacesCategory          => Categories[_categoryIndex].Cat == NavCategory.Waypoints;
    private bool IsAetheryteCategory       => Categories[_categoryIndex].Cat == NavCategory.Aetherytes;
    private bool IsAetherCategory          => Categories[_categoryIndex].Cat == NavCategory.AetherCurrents;
    private bool IsFishingCategory         => Categories[_categoryIndex].Cat == NavCategory.FishingSpots;
    private bool IsFateCategory            => Categories[_categoryIndex].Cat == NavCategory.Fates;
    private bool IsEventAreaCategory       => Categories[_categoryIndex].Cat == NavCategory.EventAreas;
    private bool IsHuntingCategory         => Categories[_categoryIndex].Cat == NavCategory.HuntingTargets;
    private bool IsCompanyHuntCategory     => Categories[_categoryIndex].Cat == NavCategory.GrandCompanyHunt;
    private bool IsBlueMagicCategory       => Categories[_categoryIndex].Cat == NavCategory.BlueMagic;
    private bool IsBeastmasterCategory     => Categories[_categoryIndex].Cat == NavCategory.Beastmaster;
    private bool IsWorldDutyCategory       => Categories[_categoryIndex].Cat == NavCategory.WorldDuties;
    private bool IsDungeonRouteCategory    => Categories[_categoryIndex].Cat == NavCategory.DungeonRoute;
    private bool IsGatheringSpotCategory   => Categories[_categoryIndex].Cat == NavCategory.GatheringNodes;

    /// <summary>The quest destination selected via the browser, or null.</summary>
    public QuestDestination? SelectedQuestDestination { get; private set; }

    /// <summary>
    /// The map waypoint selected via the browser (Wegpunkte category), or
    /// null. Position is 2D (Y=0, map data has no height) - Plugin.cs
    /// resolves the walkable height via navmesh before the auto-walk.
    /// </summary>
    public PlaceDestination? SelectedPlaceDestination { get; private set; }

    /// <summary>
    /// The hunting log target selected via the browser (Jagdziele category), or
    /// null. Its position is the AREA the monster lives in, taken from the map
    /// marker - 2D like every other marker, and in another zone it is only the
    /// direction of travel, so Plugin.cs routes it over the zone transitions
    /// exactly like a cross-zone quest goal.
    /// </summary>
    /// <remarks>Das Zuruecksetzen nimmt den Suchlauf mit: die Auswahl wird an
    /// fuenf Stellen verworfen (Kategoriewechsel, Spielziel, Gewoelbe-Wechsel
    /// ...), und ein Suchlauf, der eine davon ueberlebt, fuehrt Numpad3
    /// anschliessend durch das Gebiet eines Monsters, das gar nicht mehr
    /// gewaehlt ist.</remarks>
    public HuntingTarget? SelectedHuntTarget
    {
        get => _selectedHuntTarget;
        private set
        {
            _selectedHuntTarget = value;
            if (value == null) _huntSearch = null;
        }
    }

    private HuntingTarget? _selectedHuntTarget;

    // ── Areal absuchen: der Weg zu einem Monster, das noch niemand sieht ──
    //
    // WARUM ES DAS GIBT (User 2026-09-02: "ich fliege in die gegend wo die
    // viecher sein sollen aber da sind sie nicht"). Das Jagdtagebuch nennt als
    // Lebensraum ein GEBIET, und die Karte kennt dafuer nur ihre Beschriftung -
    // einen Punkt. "Sandtor" besteht in Wahrheit aus sechs Teilstuecken ueber
    // rund 500 mal 400 Meter, und die Beschriftung liegt an deren Rand, 230
    // Meter vom Amalj'aa-Feldlager entfernt, das zum selben Gebiet gehoert. Wer
    // zur Beschriftung laeuft, steht im richtigen Gebiet und trotzdem nirgends.
    //
    // Spawnpunkte legt der Spielclient nicht ab (Feldlayouts 141 und 145,
    // 2026-10-07: null Kampf-NPCs; das Level-Blatt verbindet Typ 9 mit der
    // falschen Tabelle). Steht das Monster in der Standortliste, faehrt die
    // Mod dorthin. Sonst bleiben die Teilstuecke des Gebiets, und ein lebendes
    // Exemplar in der Objekttabelle gewinnt, sobald das Spiel es geladen hat.
    private sealed class HuntSearch
    {
        public required string MonsterName { get; init; }
        public required uint TerritoryId { get; init; }
        public required List<AreaPart> Parts { get; init; }
        /// <summary>True when <see cref="Parts"/> came from the spawn list.
        /// Those points have no height and are spoken as Standorte.</summary>
        public bool FromSpawns { get; init; }
        /// <summary>How many list rows were known when this search was built.
        /// A later download with a different count rebuilds the search.</summary>
        public int SpawnRowsSeen { get; init; }
        public int Index { get; set; }
        /// <summary>Ob fuer dieses Monster schon gemeldet wurde, dass eines in
        /// Reichweite steht - sonst wiederholt sich die Meldung im Sekundentakt.</summary>
        public bool Announced { get; set; }

        /// <summary>GameObjectId of the specimen we already redirected the walk
        /// toward, or 0. Cleared when the specimen leaves the object table so a
        /// later sighting can retarget again.</summary>
        public ulong RetargetedId { get; set; }
    }

    private HuntSearch? _huntSearch;

    /// <summary>
    /// Wired by the plugin to <see cref="AutoWalkService.RetargetToObject"/> so a
    /// hunting specimen that appears mid-search pulls the walk off a MapRange
    /// centre onto the live monster. Null until the plugin finishes wiring.
    /// </summary>
    public Action<IGameObject, string>? OnHuntSpecimenFound { get; set; }

    /// <summary>Community spawn list. Null leaves every hunt on the area search.</summary>
    public HuntSpawnCatalog? HuntSpawns { get; set; }

    /// <summary>True while the selected hunt is walking spawn points rather than
    /// area centres. The points carry no height.</summary>
    public bool HuntSearchFromSpawns => _huntSearch?.FromSpawns == true;

    /// <summary>Wie nah man einem Teilstueck gewesen sein muss, damit der
    /// naechste Tastendruck zum naechsten weitergeht. Bewusst grosszuegig: es
    /// geht nicht darum, einen Punkt zu treffen, sondern darum, dass das Spiel
    /// die Gegend um ihn herum geladen hat.</summary>
    private const float HuntPartReached = 30f;

    /// <summary>
    /// Das Teilstueck des Lebensraums, das der Auto-Lauf als naechstes anfahren
    /// soll, oder null wenn es fuer dieses Ziel keine Gebietsdaten gibt (dann
    /// bleibt es beim Kartenmarker wie bisher). Schaltet selbst weiter, sobald
    /// der Spieler am aktuellen Teilstueck war - so fuehrt wiederholtes Numpad3
    /// durch das Gebiet, statt immer wieder an dieselbe Stelle.
    /// </summary>
    public (Vector3 Position, string Name, int Index, int Count)? NextHuntSearchPart(Vector3 playerPosition,
                                                                                 bool advance = true)
    {
        var search = _huntSearch;
        if (search == null || search.Parts.Count == 0) return null;

        if (advance && search.Index < search.Parts.Count
            && Distance2D(playerPosition, search.Parts[search.Index].Centre) <= HuntPartReached)
        {
            search.Index++;
            _log.Info($"[Jagd] Teilstueck erreicht, weiter zu {search.Index + 1} von {search.Parts.Count}.");
        }

        // Alles abgefahren: von vorn. Ein Monster kann in der Zwischenzeit an
        // einer Stelle stehen, an der eben keines stand - Stillstand waere hier
        // die schlechteste Auskunft.
        var index = search.Index < search.Parts.Count ? search.Index : 0;
        if (advance) search.Index = index;

        var part = search.Parts[index];
        return (part.Centre, part.SpotName, index + 1, search.Parts.Count);
    }

    /// <summary>
    /// Leaves the current search point behind because it has no reachable floor.
    /// The next <see cref="NextHuntSearchPart"/> call returns the following point.
    /// Returns false on the last point, so one key press cannot wrap back onto
    /// the point that just failed.
    /// </summary>
    public bool SkipUnwalkableHuntPart()
    {
        var search = _huntSearch;
        if (search == null || search.Parts.Count == 0) return false;
        if (search.Index < 0 || search.Index + 1 >= search.Parts.Count) return false;

        search.Index++;
        _log.Info($"[Jagd] Punkt ohne Boden, weiter zu {search.Index + 1} von {search.Parts.Count}.");
        return true;
    }

    /// <summary>
    /// Baut den Suchlauf fuer ein Jagdziel auf. Steht das Monster in der
    /// Standortliste, sind das die Punkte, der naechste zum Spieler zuerst.
    /// Sonst die Teilstuecke des Lebensraums, vom Kartenmarker aus, dazu der
    /// Marker selbst wenn er noch fehlt. Die Markersortierung gilt nur fuer
    /// das Gebiet, damit ein naher Bahnhof nicht den Block verdeckt
    /// (gemessen Kohlenstaub 2026-09-19).
    /// </summary>
    private void BuildHuntSearch(HuntingTarget target, Vector3 playerPosition)
    {
        _huntSearch = null;
        if (!HuntTargetInZone(target) || target.TerritoryId == 0) return;

        var (spawns, spawnSource) = target.MapId != 0 && HuntSpawns != null
            ? HuntSpawns.FindWithSource(target.BNpcNameId, target.TerritoryId)
            : (Array.Empty<HuntSpawnPoint>(), string.Empty);
        if (!HuntSpawnCatalog.TrySelectParts(
                spawns,
                (x, y) => _places.MapCoordToWorldOnMap(target.MapId, x, y),
                playerPosition,
                () => AreaParts(target, playerPosition),
                out var parts,
                out var fromSpawns,
                NoteSpawn))
            return;

        _huntSearch = new HuntSearch
        {
            MonsterName = target.MonsterName,
            TerritoryId = target.TerritoryId,
            Parts = parts,
            FromSpawns = fromSpawns,
            SpawnRowsSeen = spawns.Count,
        };
        if (fromSpawns)
        {
            _log.Info($"[Jagd] '{target.MonsterName}' {parts.Count} Standorte ({spawnSource}), " +
                      $"naechster {Distance2D(playerPosition, parts[0].Centre):F0} m.");
            return;
        }

        _log.Info($"[Jagd] '{target.MonsterName}' in '{target.AreaName}': {parts.Count} Teilstuecke, " +
                  $"naechstes '{parts[0].SpotName}' {Distance2D(playerPosition, parts[0].Centre):F0} m " +
                  $"(Sortierung {(target.Position != null ? "Kartenmarker" : "Spieler")}).");

        void NoteSpawn(HuntSpawnPoint spawn, Vector3 world)
        {
            // Teamcraft points carry no world Z (NaN) - nothing to cross-check.
            if (float.IsNaN(spawn.WorldZ) || MathF.Abs(world.Z - spawn.WorldZ) <= 5f) return;
            _log.Info($"[Jagd] Standort-Kontrolle '{target.MonsterName}' " +
                      $"Karte {spawn.MapX:0.0}/{spawn.MapY:0.0}: Welt-Z {world.Z:F1}, Liste {spawn.WorldZ:F1}.");
        }
    }

    /// <summary>Rebuilds the hunt search once the player is in the habitat zone,
    /// or once the spawn list arrives after the target was chosen. A search for
    /// the same monster and the same row count is left alone, so walking on
    /// does not jump back to the first point.</summary>
    public void EnsureHuntSearch(HuntingTarget target, Vector3 playerPosition)
    {
        if (!HuntTargetInZone(target) || target.TerritoryId == 0) return;
        var rows = target.MapId != 0
            ? HuntSpawns?.Find(target.BNpcNameId, target.TerritoryId).Count ?? 0
            : 0;
        var current = _huntSearch;
        if (current != null
            && current.MonsterName == target.MonsterName
            && current.TerritoryId == target.TerritoryId
            && current.SpawnRowsSeen == rows)
            return;
        BuildHuntSearch(target, playerPosition);
    }

    private bool HuntTargetInZone(HuntingTarget target)
    {
        if (target.MapId != 0 && _clientState.MapId != 0)
            return target.MapId == _clientState.MapId;
        return target.InCurrentZone;
    }

    /// <summary>Area centres for a hunt that has no spawn-list row. Marker
    /// first, so a nearby station does not outrank the habitat the log named.</summary>
    private List<AreaPart> AreaParts(HuntingTarget target, Vector3 playerPosition)
    {
        var sortFrom = target.Position ?? playerPosition;
        var parts = _areaRanges.GetParts(target.TerritoryId, target.AreaPlaceNameId,
                                         target.AreaName, sortFrom);
        if (target.Position is { } marker
            && !parts.Any(p => Distance2D(p.Centre, marker) <= HuntPartReached))
        {
            parts.Add(new AreaPart(marker, target.AreaName, 0f));
            // Named-before-unnamed for Block habitats must survive re-sort: empty
            // SpotName ranks after named ones, then distance to the marker.
            parts.Sort((a, b) =>
            {
                var an = a.SpotName.Length == 0 ? 1 : 0;
                var bn = b.SpotName.Length == 0 ? 1 : 0;
                if (an != bn) return an.CompareTo(bn);
                return Distance2D(sortFrom, a.Centre).CompareTo(Distance2D(sortFrom, b.Centre));
            });
        }

        return parts;
    }

    /// <summary>
    /// Meldet, sobald ein Exemplar des gewaehlten Jagdziels in die
    /// Objekttabelle kommt - das ist der Moment, auf den der ganze Suchlauf
    /// hinauslaeuft, und ohne Ansage bemerkt ihn ein blinder Spieler nicht.
    /// Laeuft aus <see cref="Update"/>, aber nur einmal pro Sekunde: die
    /// Objekttabelle nach jedem Frame nach einem Namen zu durchsuchen waere
    /// Arbeit fuer nichts.
    /// </summary>
    private void PollHuntTargetInRange(IGameObject player)
    {
        var hunt = SelectedHuntTarget;
        var beast = SelectedBeastTarget;
        if (hunt == null && beast == null) return;
        var search = _huntSearch;
        if (search == null) return;
        if (Environment.TickCount64 - _lastHuntPoll < 1000) return;
        _lastHuntPoll = Environment.TickCount64;

        var monsterName = hunt?.MonsterName ?? beast!.Name;
        var live = hunt != null
            ? _huntingLog.FindNearestLive(monsterName)
            : _xbmSources.FindNearestLive(monsterName);
        if (live == null)
        {
            // Wieder ausser Sicht: die naechste Ankunft soll erneut melden und
            // den Lauf wieder umbiegen koennen.
            search.Announced = false;
            search.RetargetedId = 0;
            return;
        }

        var distance = Distance2D(player.Position, live.Position);
        if (!search.Announced)
        {
            search.Announced = true;
            _log.Info($"[Jagd] '{monsterName}' in Reichweite: {distance:F0} m.");
            _tolk.SpeakInterrupt(AccessibilityStrings.HuntingTargetInRange(
                monsterName, FormatDistance(distance), CalculateDirection(player, live.Position)));
        }

        // Areal-Suche laeuft zu MapRange-Mittelpunkten (Bahnhof, Beschriftung),
        // nicht zu Spawns. Sobald die Objekttabelle ein Exemplar hat, gehoert der
        // Lauf dorthin - dasselbe, was Numpad3 beim Start schon tut
        // (User 2026-09-19: Bahnhof anlaufen, Monster nicht da).
        if (search.RetargetedId == live.GameObjectId) return;
        search.RetargetedId = live.GameObjectId;
        TargetFromBrowser(live);
        OnHuntSpecimenFound?.Invoke(live, monsterName);
    }

    private long _lastHuntPoll;

    /// <summary>
    /// Der im Browser gewaehlte Blaumagie-Zauber, damit Numpad3 zu seinem Ort
    /// laufen kann. Wie <see cref="SelectedHuntTarget"/> auch dann gesetzt, wenn
    /// der Ort in einer anderen Zone liegt - dann fuehrt der Lauf zum Uebergang.
    /// </summary>
    public AozSpellTarget? SelectedBlueMagicTarget { get; private set; }

    /// <summary>
    /// Die im Browser gewählte Bestie, damit Numpad3 zu ihrem Fundort (oder
    /// zum lebenden Exemplar) laufen kann — analog zu
    /// <see cref="SelectedBlueMagicTarget"/>.
    /// </summary>
    public XbmPetTarget? SelectedBeastTarget
    {
        get => _selectedBeastTarget;
        private set
        {
            _selectedBeastTarget = value;
            // Suchlauf gehört zur Auswahl: ohne Bestie keinen Areal-Lauf.
            if (value == null && _selectedHuntTarget == null) _huntSearch = null;
        }
    }

    private XbmPetTarget? _selectedBeastTarget;

    /// <summary>
    /// Der Inhalts-Eingang, den der Browser in der Dungeonliste gewaehlt hat,
    /// oder null. Seine Position ist die feste Stelle der Tuer aus den Sheets -
    /// VOLLE 3D, anders als bei Kartenmarkern; liegt sie in einer anderen Zone,
    /// fuehrt Plugin.cs Numpad3 wie bei einem Quest-Ziel ueber die Zonenuebergaenge.
    /// </summary>
    public DutyEntrance? SelectedDutyEntrance { get; private set; }

    /// <summary>
    /// Die Station des Dungeon-Wegs, die der Browser gewaehlt hat, oder null.
    ///
    /// <para>
    /// Sie hat KEIN Spielobjekt, mit Absicht: eine Station ist ein Ort aus einer
    /// Datei, und der Auto-Lauf soll auch dorthin fuehren, wo gerade nichts
    /// geladen ist - genau wie bei Quest-Zielen und Aetheryten. Plugin.cs nimmt
    /// deshalb die Position, nicht das Ziel.
    /// </para>
    /// </summary>
    public DungeonStep? SelectedDungeonStep { get; private set; }

    /// <summary>
    /// The world object selected via the browser (the plain object categories),
    /// or null. Kept SEPARATELY from the game target because the browser also
    /// lists objects the game refuses to target - quest props like the silk
    /// spools of "Eigensinnige Sylphe" are announced fine, but the hard target
    /// does not stick, and the auto-walk (which reads the game target) then had
    /// nothing to walk to (user report 2026-08-02: "Kein Ziel ausgewählt").
    /// Position is the object's own world position, refreshed by Plugin.cs from
    /// the object table at key-press time.
    /// </summary>
    public ObjectDestination? SelectedObjectDestination { get; private set; }

    /// <summary>Search radius for the object browser, in yalms/meters.</summary>
    private const float CycleRange = 100f;

    /// <summary>How far a live node may sit from the selected gathering spot and
    /// still count as the same spot. Both sides are exact world coordinates
    /// (ExportedGatheringPoint sheet and the object table), so this only has to
    /// absorb that one GatheringPointBase can cover a small cluster of separate
    /// nodes - the same reach the marker categories use for their map-pixel
    /// coarse markers (<see cref="MarkerObjectMatchRange"/>).</summary>
    private const float GatherSpotMatchRange = 15f;

    /// <summary>How far a dungeon station's object may sit from the station's
    /// recorded point. The path files carry the position the player walks to,
    /// not the object; the recorded point IS the lever (UNVERIFIED assumption -
    /// if it turns out to sit at a safe stand-off instead, the aim stays without
    /// effect), so 10 m is generous enough for the recording's coarseness and
    /// short enough not to reach the next interactive thing in the same room.
    /// </summary>
    private const float DungeonStepMatchRange = 10f;

    /// <summary>
    /// The gathering spot the "Sammelpunkte" category is steering to, as its own
    /// selection: that category browses sheet DATA (also across zones), so there
    /// is no game object in it - the node only exists once the player is close
    /// enough for the engine to stream it in. Hence the spot's identity (base id
    /// + position) is kept here, and <see cref="ResolveSelectionObject"/> fetches
    /// the object once it is there.
    /// </summary>
    private (uint BaseId, Vector3 Position, string Name)? _selectedGatherSpot;

    /// <summary>The object <see cref="PollAimAtSelection"/> has already aimed at
    /// for the current selection; 0 while it has not (yet) aimed. Kept so the
    /// aim happens once per arrival instead of every frame - see there.</summary>
    private ulong _aimedAtId;
    private long _nextSelectionAimTick;

    private int _categoryIndex;
    private int _cycleIndex = -1;

    /// <summary>Vergisst die laufende Browser-Auswahl. Ein Satzwechsel wuerde sie
    /// sonst auf eine Kategorie zeigen lassen, die es im neuen Satz nicht gibt.</summary>
    private void ClearMarkerSelection()
    {
        _categoryIndex = 0;
        _cycleIndex = -1;
        SelectedQuestDestination = null;
        SelectedPlaceDestination = null;
        SelectedObjectDestination = null;
        SelectedHuntTarget = null;
        SelectedBlueMagicTarget = null;
        SelectedBeastTarget = null;
        SelectedDutyEntrance = null;
        SelectedDungeonStep = null;
        _selectedGatherSpot = null;
    }

    /// <summary>Switches to the next object category and announces its object count.</summary>
    public void NextCategory() => CycleCategory(+1);

    /// <summary>Switches to the previous object category and announces its object count.</summary>
    public void PreviousCategory() => CycleCategory(-1);

    /// <summary>Steps the category index by <paramref name="direction"/> (wrapping)
    /// and announces the new category with its object count.</summary>
    private void CycleCategory(int direction)
    {
        var n = Categories.Length;
        _categoryIndex = ((_categoryIndex + direction) % n + n) % n;

        // Skip categories that make no sense right now (gathering nodes while
        // playing a fighting class). Bounded by n so a fully unavailable set
        // can never spin forever.
        for (var guard = 0; guard < n && !IsCategoryAvailable(_categoryIndex); guard++)
            _categoryIndex = ((_categoryIndex + (direction >= 0 ? 1 : -1)) % n + n) % n;

        _cycleIndex = -1;
        SelectedQuestDestination = null;
        SelectedPlaceDestination = null;
        SelectedObjectDestination = null;
        SelectedHuntTarget = null;
        SelectedBlueMagicTarget = null;
        SelectedBeastTarget = null;
        SelectedDutyEntrance = null;
        SelectedDungeonStep = null;
        _selectedGatherSpot = null;

        if (IsQuestCategory || IsUnacceptedQuestCategory)
        {
            var label = CurrentCategoryLabel;
            var dests = GetQuestDestinations(IsUnacceptedQuestCategory);
            var here = dests.Count(d => d.InCurrentZone);
            var away = dests.Count - here;
            _tolk.SpeakInterrupt(AccessibilityStrings.CategoryQuestCount(label, here, away));
            return;
        }

        if (IsQuestObjectCategory)
        {
            var objects = GetCategoryObjects().Count;
            var triggers = _questMarkers.GetEventRangeDestinations().Count;
            _tolk.SpeakInterrupt(AccessibilityStrings.CategoryQuestObjectCount(objects, triggers));
            return;
        }

        if (IsLevequestCategory)
        {
            // Deduplicated list, so the spoken count matches what the player
            // actually cycles through (the raw markers are mostly dupes).
            var leves = GetLevequestDestinations();
            var givers = leves.Count(d => d.Role == QuestMarkerRole.LeveGiver);
            var goals  = leves.Count(d => d.Role == QuestMarkerRole.LeveObjective);
            // Enemies exist only while a leve is actually running - see
            // GetLevequestEnemies; outside that this is 0 and stays unspoken.
            var enemies = _objectTable.LocalPlayer is { } p ? GetLevequestEnemies(p).Count : 0;
            if (givers == 0 && goals == 0 && enemies == 0)
            {
                var running = _leveEnemies.GetRunningLeve();
                if (running != null)
                {
                    _tolk.SpeakInterrupt(AccessibilityStrings.CategoryLevequestRunningNoEnemies(
                        running.LeveName, running.Objective));
                    return;
                }
                var accepted = _leveEnemies.GetAcceptedLeveNames();
                if (accepted.Count > 0)
                {
                    _tolk.SpeakInterrupt(AccessibilityStrings.CategoryLevequestAcceptedOnly(
                        string.Join(", ", accepted)));
                    return;
                }
            }
            _tolk.SpeakInterrupt(AccessibilityStrings.CategoryLevequestCount(givers, goals, enemies));
            return;
        }

        if (IsPlacesCategory)
        {
            var places = _places.GetPlaces();
            var exits = places.Count(p => p.IsZoneTransition);
            _tolk.SpeakInterrupt(AccessibilityStrings.CategoryWaypointCount(places.Count, exits));
            return;
        }

        if (IsAetheryteCategory)
        {
            var aetherytes = _places.GetPlaces().Count(IsAetherytePlace);
            _tolk.SpeakInterrupt(AccessibilityStrings.CategoryAetheryteCount(aetherytes));
            return;
        }

        if (IsAetherCategory)
        {
            SpeakAetherCategory();
            return;
        }

        if (IsFishingCategory)
        {
            var spots = _fishing.GetSpotsInCurrentZone().Count;
            _tolk.SpeakInterrupt(AccessibilityStrings.CategoryFishingCount(spots));
            return;
        }

        if (IsGatheringSpotCategory)
        {
            var spots = _gathering.GetSpotsAcrossZones();
            var here = spots.Count(s => s.InCurrentZone);
            var upNow = spots.Count(s => s.Spot.CurrentlyUp);
            _tolk.SpeakInterrupt(AccessibilityStrings.CategoryGatheringSpotCount(spots.Count, here, upNow));
            return;
        }

        if (IsFateCategory)
        {
            var fates = _fates.GetActiveFates();
            var preparing = fates.Count(f => f.IsPreparing);
            _tolk.SpeakInterrupt(AccessibilityStrings.CategoryFateCount(fates.Count - preparing, preparing));
            return;
        }

        if (IsEventAreaCategory)
        {
            var areas = _eventAreas.GetAreasSorted();
            var here = areas.Count(a => a.InCurrentZone);
            _tolk.SpeakInterrupt(AccessibilityStrings.CategoryTimedEventCount(areas.Count, here));
            return;
        }

        if (IsHuntingCategory)
        {
            var targets = _huntingLog.GetOpenTargets();
            var here = targets.Count(t => t.InCurrentZone);
            var rank = _huntingLog.GetClassHuntRank() ?? 0;
            _tolk.SpeakInterrupt(AccessibilityStrings.CategoryHuntingCount(rank, targets.Count, here));
            return;
        }

        if (IsCompanyHuntCategory)
        {
            // Der NAME der Gesellschaft steht mit in der Kopfansage. Er ist die
            // Gegenprobe der einzigen Zuordnung, die hier vom Spielstand abhaengt:
            // haette die Mod die falsche Gesellschaft erkannt, liste sie stumm
            // deren Monster - so ist es beim ersten Tastendruck hoerbar.
            // Der Jagd-Rang dazu: nach einem Gesellschafts-Aufstieg springt das
            // Tagebuch oft auf Rang 2/3; alte Rang-1-Kills zaehlen dann nicht
            // mehr (User 2026-09-20).
            var targets = _huntingLog.GetOpenGrandCompanyTargets();
            var here = targets.Count(t => t.InCurrentZone);
            var rank = _huntingLog.GetGrandCompanyHuntRank() ?? 0;
            _tolk.SpeakInterrupt(AccessibilityStrings.CategoryCompanyHuntCount(
                _huntingLog.GetGrandCompanyName(), rank, targets.Count, here));
            return;
        }

        if (IsBlueMagicCategory)
        {
            // Zwei Zahlen wie bei den Jagdzielen: wie viele fehlen insgesamt,
            // und wie viele davon in DIESER Zone zu holen sind. Die zweite
            // beantwortet "kann ich hier gerade etwas erledigen".
            var missing = _aozSources.GetMissing();
            var here = missing.Count(t => t.Kind == AozSourceKind.World && t.MapId == _clientState.MapId);
            _tolk.SpeakInterrupt(AccessibilityStrings.CategoryBlueMagicCount(missing.Count, here));
            return;
        }

        if (IsBeastmasterCategory)
        {
            var missing = _xbmSources.GetMissingInBookOrder();
            var here = missing.Count(t => t.MapId != 0 && t.MapId == _clientState.MapId);
            _tolk.SpeakInterrupt(AccessibilityStrings.CategoryBeastmasterCount(missing.Count, here));
            return;
        }

        if (IsDungeonRouteCategory)
        {
            // Die zweite Zahl ist die Station, bei der das naechste Blaettern
            // einsteigt - nicht die Listenlaenge noch einmal. Sie beantwortet
            // "wie weit bin ich", und das ist beim Durchqueren die Frage.
            var steps = _dungeonRoute.GetStepsForCurrentZone();
            if (steps.Count == 0)
            {
                _tolk.SpeakInterrupt(AccessibilityStrings.NoDungeonRoute);
                return;
            }

            // Ohne Spielerfigur gibt es kein "wo bin ich" - dann nennt die
            // Kopfansage die erste Station statt zu schweigen.
            var resume = _objectTable.LocalPlayer is { } me ? NextDungeonStepIndex(steps, me) : 0;
            _tolk.SpeakInterrupt(AccessibilityStrings.CategoryDungeonCount(steps.Count, steps[resume].Number));
            return;
        }

        if (IsWorldDutyCategory)
        {
            // Zwei Zahlen, weil sie zwei verschiedene Fragen beantworten: wie
            // lang die Liste ist, und wie viel davon der Spieler heute betreten
            // darf. Bleibt die Freischaltfrage unbeantwortet, wird nur gezaehlt.
            var entries  = _dutyEntrances.GetReachableSorted();
            var unlocked = 0;
            var known    = false;
            // Eine Schleife, nicht zwei: die Freischaltfrage geht in eine
            // Spielfunktion, und sie zweimal pro Eintrag zu stellen waere der
            // doppelte Preis fuer dieselbe Antwort.
            foreach (var entry in entries)
            {
                var state = _dutyEntrances.IsUnlocked(entry.ContentId);
                if (state == null) continue;
                known = true;
                if (state == true) unlocked++;
            }
            _tolk.SpeakInterrupt(known
                ? AccessibilityStrings.CategoryWorldDutyCount(entries.Count, unlocked)
                : AccessibilityStrings.CategoryObjectCount(CurrentCategoryLabel, entries.Count));
            return;
        }

        // [Tiefes Gewoelbe] Die Raumliste wird aus dem Content-Director gezaehlt, nicht aus der
        // Objekttabelle - sie antwortet also auch dort, wo nichts geladen ist, und
        // genau dafuer gibt es sie.
        if (IsDeepRoomCategory)
        {
            var rooms = DeepDungeon?.RoomRows(_objectTable.LocalPlayer?.EntityId ?? 0).Count ?? 0;
            _tolk.SpeakInterrupt(AccessibilityStrings.CategoryObjectCount(CurrentCategoryLabel, rooms));
            return;
        }

        var count = GetCategoryObjects().Count;
        _tolk.SpeakInterrupt(AccessibilityStrings.CategoryObjectCount(CurrentCategoryLabel, count));
    }

    /// <summary>
    /// Selects the next/previous object of the current category (sorted by
    /// distance), sets it as the real game target and announces it.
    /// </summary>
    public void CycleObject(int direction)
    {
        var player = _objectTable.LocalPlayer;
        if (player == null) return;

        if (IsQuestCategory || IsUnacceptedQuestCategory)
        {
            CycleQuestDestination(direction, player, IsUnacceptedQuestCategory);
            return;
        }

        if (IsQuestObjectCategory)
        {
            CycleQuestObjectOrTrigger(direction, player);
            return;
        }

        if (IsLevequestCategory)
        {
            CycleLevequestDestination(direction, player);
            return;
        }

        if (IsPlacesCategory || IsAetheryteCategory)
        {
            CyclePlaceDestination(direction, player, aetherytesOnly: IsAetheryteCategory);
            return;
        }

        if (IsAetherCategory)
        {
            CycleAetherDestination(direction, player);
            return;
        }

        if (IsFishingCategory)
        {
            CycleFishingDestination(direction, player);
            return;
        }

        if (IsGatheringSpotCategory)
        {
            CycleGatheringDestination(direction, player);
            return;
        }

        if (IsFateCategory)
        {
            CycleFateDestination(direction, player);
            return;
        }

        if (IsEventAreaCategory)
        {
            CycleEventAreaDestination(direction, player);
            return;
        }

        if (IsHuntingCategory)
        {
            CycleHuntTarget(direction, player, _huntingLog.GetOpenTargets(),
                            AccessibilityStrings.NoHuntingTargets);
            return;
        }

        if (IsCompanyHuntCategory)
        {
            CycleHuntTarget(direction, player, _huntingLog.GetOpenGrandCompanyTargets(),
                            AccessibilityStrings.NoCompanyHuntTargets);
            return;
        }

        if (IsBlueMagicCategory)
        {
            CycleBlueMagicTarget(direction, player);
            return;
        }

        if (IsBeastmasterCategory)
        {
            CycleBeastmasterTarget(direction, player);
            return;
        }

        if (IsWorldDutyCategory)
        {
            CycleWorldDuty(direction, player);
            return;
        }

        if (IsDungeonRouteCategory)
        {
            CycleDungeonStep(direction, player);
            return;
        }

        if (IsDeepRoomCategory)
        {
            CycleDeepRoom(direction, player);
            return;
        }

        var objects = GetCategoryObjects();
        if (objects.Count == 0)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.NoObjectsInRange(CurrentCategoryLabel, CycleRange));
            return;
        }

        var count = objects.Count;
        _cycleIndex = BrowserTargetSelection.NextIndex(_cycleIndex, direction, count);
        var obj = objects[_cycleIndex];

        // Suppress the target-change announcer: we announce with position info here.
        _ownSelectionId = BrowserTargetSelection.Select(_targetManager, obj) ? obj.GameObjectId : 0;

        // Remember the pick independently of the game target. Objects the game
        // will not target (quest props) are still listed and announced here, and
        // walking to them must not depend on a target that does not stick.
        //
        // The RESOLVED name is stored, not the raw one: the auto-walk announces
        // this string later, and for a gathering node the raw name is empty -
        // which is why Numpad 3 used to say "Laufe zu Unbenannt" right after the
        // browser had correctly said "Erzader, Stufe 20" (user 2026-08-08).
        SelectedObjectDestination = new ObjectDestination(
            obj.GameObjectId,
            obj.ObjectKind == ObjectKind.GatheringPoint
                ? DescribeGatheringPoint(obj)
                : _objectNames.Describe(obj),
            obj.Position, obj.ObjectKind);
        AimAt(player, obj.Position);

        // Audit probe: the game may REFUSE the change (SetHardTarget returns
        // bool, Dalamud discards it; rejections seen in log 2026-07-10 16:39
        // - cause unknown). Without this check F would silently turn the
        // player towards the OLD target.
        var actualId = _targetManager.Target?.GameObjectId ?? 0;
        var rejected = actualId != obj.GameObjectId;
        if (rejected)
            _log.Info($"[Nav] Target-Set ABGELEHNT: wollte {obj.GameObjectId:X} " +
                      $"({obj.Name.TextValue}), ist weiterhin {actualId:X}");

        var distance = Vector3.Distance(player.Position, obj.Position);

        LogGatheringNodeState(obj, distance);

        // Gathering nodes: the type and required level ARE the useful content
        // ("Erzader, Stufe 20"); their object name is usually empty and the
        // kind ("Sammelpunkt") would just repeat the category.
        // In the merchant category the SHOP KIND replaces the generic "NPC":
        // the player already knows they are cycling NPCs, what they need is
        // whether this one sells for gil or trades for tokens.
        string description;
        if (IsMerchantCategory)
        {
            // Same shape as DescribeObject: ordinal on the name, visited mark
            // last - a market row holds several NPCs with one name too.
            var label = $"{NpcPrefix(obj)}{_objectNames.Describe(obj)}";
            description = label + _memory.NumberSuffix(obj, label)
                        + $", {AccessibilityStrings.ShopKindWord(_shops.KindOf(obj.BaseId))}"
                        + _memory.VisitedSuffix(obj);
        }
        else if (IsDutyCategory && DungeonSide.Describe(obj, _data, _log) is { } duty)
        {
            // Genau dieselbe Form wie beim Haendler eine Zeile hoeher: in der
            // Kategorie Inhalte ersetzt der INHALT das nichtssagende "Objekt". Er
            // muss es auch, denn jede dieser Tueren heisst im Spiel "Eingang" - ohne
            // den Namen des Inhalts sind 30 Tueren im Gebiet 30 mal dasselbe Wort.
            var label = _objectNames.Describe(obj);
            description = label + _memory.NumberSuffix(obj, label)
                        + $", {AccessibilityStrings.DutyEntrance(duty.Name, duty.ContentType, duty.Level, duty.TypeName)}"
                        + _memory.VisitedSuffix(obj);
        }
        else
        {
            description = DescribeObject(obj);
        }

        // Position goes LAST: the name is what the user is listening for, the
        // counter only tells them how far they have cycled (user wish
        // 2026-07-19). The rejection warning stays at the very end.
        // Stufe und HP NUR wenn das Spiel die Anvisierung angenommen hat: nur dann
        // ist die Ziel-Leiste gefuellt, und nur dann saehe ein sehender Spieler die
        // Werte. Bei einer Ablehnung (ausser Reichweite, Sichtlinie unterbrochen)
        // bleibt es beim bisherigen Hinweis "nicht anvisiert" - ohne Werte, die auf
        // dem Bildschirm nirgends stehen.
        var stats = (rejected ? string.Empty : DescribeTargetHp(obj)) + DescribeTamed(obj);
        // Auch beim Durchblättern die Farbe voranstellen. Ohne das bliebe genau
        // der Weg farblos, auf dem der Spieler seine Gegner ueberhaupt findet:
        // eine Browser-Auswahl visiert selbst an und unterdrueckt deshalb die
        // Zielwechsel-Ansage weiter oben (_ownSelectionId).
        var text = $"{_enemyMarkers.SpokenPrefix(obj)}{description}, " +
                   $"{FormatDistance(distance)}, " +
                   $"{CalculateDirection(player, obj.Position)}" +
                   $"{stats}, " +
                   $"{AccessibilityStrings.Counter(_cycleIndex + 1, count)}." +
                   AccessibilityStrings.TargetHeight(obj.Position.Y - player.Position.Y) +
                   (rejected ? AccessibilityStrings.NotTargetedSuffix : "");
        _log.Info($"[Nav] Auswahl: {text} (id={obj.GameObjectId:X})");
        _tolk.SpeakInterrupt(text);
    }

    // ── [Tiefes Gewoelbe] Durch die Raeume der aktuellen Ebene blaettern ──

    /// <summary>
    /// Blaettert durch die Raeume der aktuellen Ebene.
    ///
    /// Die Zeilen werden bei JEDEM Druck neu gelesen, weil ein Raum, den der Spieler
    /// gerade aufgedeckt hat, in der Liste auftauchen muss, ohne dass er die Kategorie
    /// verlassen und neu betreten muss.
    /// </summary>
    private void CycleDeepRoom(int direction, IGameObject player)
    {
        var rows = DeepDungeon?.RoomRows(player.EntityId)
                   ?? new List<DeepDungeonNav.RoomRow>();
        if (rows.Count == 0)
        {
            SelectedObjectDestination = null;
            _tolk.SpeakInterrupt(AccessibilityStrings.DeepNoRooms);
            return;
        }

        var count = rows.Count;
        _cycleIndex = BrowserTargetSelection.NextIndex(_cycleIndex, direction, count);
        var row = rows[_cycleIndex];

        // Ein Raum, in dem der Spieler schon war, IST ein Laufziel: die Tuer, durch die
        // er hereingekommen ist. Der Director gibt Raeumen keine Koordinaten, der
        // einzige begehbare Punkt ist also einer, auf dem der Spieler beobachtet wurde.
        //
        // DIE PLATZHALTER-ID IST TRAGEND. Der Objekt-Zweig in Plugin.cs beginnt mit
        // `if ((Target?.GameObjectId ?? 0) == obj.ObjectId) return None;` - bei einer Id
        // von 0 und nichts anvisiertem vergleicht das 0 mit 0, gibt den Lauf an den
        // Ziel-Pfad zurueck, und der Raum wird stillschweigend nie angelaufen.
        // ulong.MaxValue kann weder auf ein echtes Objekt noch auf ein leeres Ziel
        // passen, also laeuft der Positions-Zweig, die Objektsuche geht ins Leere, und
        // der gemerkte Punkt wird benutzt.
        SelectedObjectDestination = row.Walkable is { } point
            ? new ObjectDestination(ulong.MaxValue, AccessibilityStrings.DeepRoomName(row.Index), point)
            : null;
        if (row.Walkable is { } room) AimAt(player, room);

        // Entfernung und Richtung, in derselben Form und Reihenfolge wie in jeder
        // anderen Kategorie - der Raum hat jetzt eine echte Position, es gibt also
        // keinen Grund, ihn anders anzusagen als ein Objekt.
        var where = row.Walkable is { } dest
            ? $", {FormatDistance(Vector3.Distance(player.Position, dest))}"
              + $", {CalculateDirection(player, dest)}"
            : string.Empty;

        var text = $"{row.Text}{where}, {AccessibilityStrings.Counter(_cycleIndex + 1, count)}.";
        _log.Info($"[Nav] Raum-Auswahl: {text} (Ziel {(row.Walkable?.ToString() ?? "keins")})");
        _tolk.SpeakInterrupt(text);
    }

    // ── Quest-Objekte: live EventObjs + EventRange-Auslöser ──────────

    /// <summary>
    /// Cycles Quest objects as a merged list: live EventObjs/Treasures the
    /// markers, nameplates or sheets flag, plus Type-49 volumes that sit
    /// near a map pin. A quest-battle walk-in with no pin is a quest goal,
    /// not an entry here. Ranges are not in the ObjectTable — they become
    /// <see cref="SelectedQuestDestination"/> so Numpad 3 walks into the
    /// small circle (same path as Quest goals).
    /// </summary>
    private void CycleQuestObjectOrTrigger(int direction, IGameObject player)
    {
        var live = GetCategoryObjects();
        var ranges = _questMarkers.GetEventRangeDestinations();

        // Unified distance order so the nearest thing — object or trigger —
        // comes first regardless of kind.
        var entries = new List<(float Dist, bool IsRange, int Index)>(live.Count + ranges.Count);
        for (var i = 0; i < live.Count; i++)
            entries.Add((Vector3.Distance(player.Position, live[i].Position), false, i));
        for (var i = 0; i < ranges.Count; i++)
            entries.Add((Vector3.Distance(player.Position, ranges[i].Position), true, i));
        entries.Sort((a, b) => a.Dist.CompareTo(b.Dist));

        if (entries.Count == 0)
        {
            SelectedQuestDestination = null;
            SelectedObjectDestination = null;
            _tolk.SpeakInterrupt(AccessibilityStrings.NoQuestObjectsOrTriggers);
            return;
        }

        var count = entries.Count;
        _cycleIndex = BrowserTargetSelection.NextIndex(_cycleIndex, direction, count);
        var pick = entries[_cycleIndex];

        if (pick.IsRange)
        {
            var dest = ranges[pick.Index];
            SelectedObjectDestination = null;
            _ownSelectionId = 0;
            SelectedQuestDestination = dest;
            AimAt(player, dest.Position);

            var story = AccessibilityStrings.QuestKindPrefix(dest.Kind);
            var level = dest.Level > 0 ? AccessibilityStrings.LevelPrefix(dest.Level) : string.Empty;
            var height = TriggerHeight(dest, player);
            var text = $"{AccessibilityStrings.LeveRolePrefix(QuestMarkerRole.QuestTrigger)}" +
                       $"{level}{story}{dest.QuestName}, " +
                       $"{FormatDistance(pick.Dist)}, {CalculateDirection(player, dest.Position)}" +
                       $"{GoalCircleHint(dest, player)}. {height}" +
                       $"{AccessibilityStrings.Counter(_cycleIndex + 1, count)}.";
            _log.Info($"[Nav] Quest-Auslöser: {text}");
            _tolk.SpeakInterrupt(text);
            return;
        }

        // Live object — same announcement path as the ordinary object browser.
        SelectedQuestDestination = null;
        var obj = live[pick.Index];
        _ownSelectionId = BrowserTargetSelection.Select(_targetManager, obj) ? obj.GameObjectId : 0;
        SelectedObjectDestination = new ObjectDestination(
            obj.GameObjectId,
            _objectNames.Describe(obj),
            obj.Position, obj.ObjectKind);
        AimAt(player, obj.Position);

        var actualId = _targetManager.Target?.GameObjectId ?? 0;
        var rejected = actualId != obj.GameObjectId;
        if (rejected)
            _log.Info($"[Nav] Target-Set ABGELEHNT: wollte {obj.GameObjectId:X} " +
                      $"({obj.Name.TextValue}), ist weiterhin {actualId:X}");

        var description = DescribeObject(obj);
        var textObj = $"{description}, {FormatDistance(pick.Dist)}, " +
                      $"{CalculateDirection(player, obj.Position)}" +
                      (rejected ? AccessibilityStrings.NotTargetedSuffix : string.Empty) +
                      $". {AccessibilityStrings.Counter(_cycleIndex + 1, count)}.";
        _log.Info($"[Nav] Quest-Objekt: {textObj}");
        _tolk.SpeakInterrupt(textObj);
    }

    // ── Quest-Ziele: durch Marker der angenommenen Quests blättern ──

    private void CycleQuestDestination(int direction, IGameObject player, bool unaccepted)
    {
        var dests = GetQuestDestinations(unaccepted);
        if (dests.Count == 0)
        {
            SelectedQuestDestination = null;
            _tolk.SpeakInterrupt(unaccepted
                ? AccessibilityStrings.NoAcceptableQuests
                : AccessibilityStrings.NoQuestGoals);
            return;
        }

        var count = dests.Count;
        _cycleIndex = BrowserTargetSelection.NextIndex(_cycleIndex, direction, count);
        var dest = dests[_cycleIndex];
        SelectedQuestDestination = dest;
        if (dest.InCurrentZone) AimAt(player, dest.Position);

        // Marker tooltip often carries the objective ("Mit X sprechen") -
        // append it when it adds information beyond the quest name.
        var detail = !string.IsNullOrWhiteSpace(dest.Detail) && dest.Detail != dest.QuestName
            ? $" {dest.Detail}."
            : string.Empty;

        // Speak every known kind, including side quests, so the marker conveys
        // the journal category that a sighted player can see.
        var story = AccessibilityStrings.QuestKindPrefix(dest.Kind);

        // The list is level-ordered, so the level has to be audible - otherwise
        // the order is a silent rule the player cannot act on. Omitted when the
        // game gave us no level rather than announcing a made-up "Stufe 0".
        var level = dest.Level > 0 ? AccessibilityStrings.LevelPrefix(dest.Level) : string.Empty;

        // Was die Quest laut Quest-Blatt freischaltet - die Frage, die sich bei
        // ANNEHMBAREN Quests stellt ("welche davon geben mir etwas?"). Bei
        // angenommenen Quests bleibt sie weg: dort hat die Spielerin die
        // Freischaltung ohnehin schon in der Hand.
        var unlock = unaccepted && dest.Unlock.Length > 0 ? $", {dest.Unlock}" : string.Empty;

        // Current objective ("what is still missing", e.g. "Aurelias erlegen 0/3")
        // from the on-screen quest tracker. Only tracked quests have one; the
        // marker tooltip stays as a fallback for the rest.
        var objectives = _questMarkers.GetQuestObjectives();
        var todo = objectives.TryGetValue(dest.QuestName, out var obj) && !string.IsNullOrWhiteSpace(obj)
            ? $", {obj}"
            : string.Empty;

        // A battle walk-in is a goal, not a map pin. The same prefix the
        // quest-object list used for a trigger tells them which it is.
        var role = dest.Role == QuestMarkerRole.QuestTrigger
            ? AccessibilityStrings.LeveRolePrefix(dest.Role)
            : string.Empty;

        string text;
        if (dest.InCurrentZone)
        {
            var height = TriggerHeight(dest, player);
            text = $"{role}{level}{story}{dest.QuestName}{unlock}{todo}, " +
                   $"{FormatDistance(Vector3.Distance(player.Position, dest.Position))}, " +
                   $"{CalculateDirection(player, dest.Position)}" +
                   $"{GoalCircleHint(dest, player)}. {height}{detail}";
        }
        else
        {
            // Blind players cannot read the world map: name the target zone
            // and the transition that leads there (BFS over the map graph).
            var zone = _places.GetMapName(dest.MapId);
            var hop  = _places.FindFirstHopToMap(dest.MapId, out var hops);
            text = $"{role}{level}{story}{dest.QuestName}{unlock}{todo}, " +
                   (string.IsNullOrEmpty(zone) ? AccessibilityStrings.InAnotherArea : AccessibilityStrings.InArea(zone));
            if (hop != null)
            {
                text += AccessibilityStrings.RouteViaHop(
                    hop.Name,
                    FormatDistance(Distance2D(player.Position, hop.Position)),
                    CalculateDirection(player, hop.Position),
                    hops - 1);
                text += AccessibilityStrings.NumpadWalksToTransition;
            }
            text += detail;
        }
        // Counter last, after the route hints - see CycleObject.
        text += $" {AccessibilityStrings.Counter(_cycleIndex + 1, count)}.";
        _log.Info($"[Quest] Auswahl: {text}");
        _tolk.SpeakInterrupt(text);
    }

    // ── FATEs: aktive Welt-Ereignisse der Zone anlaufen ──
    //
    // FATEs are always in the current zone (FateManager only holds this zone's),
    // so a FATE destination is modelled as an in-zone QuestDestination and flows
    // through the SAME downstream path (SelectedQuestDestination -> Numpad3
    // auto-walk, walk guide) unchanged - no separate steering needed.
    private void CycleFateDestination(int direction, IGameObject player)
    {
        var fates = _fates.GetActiveFates()
            .OrderBy(f => Vector3.Distance(player.Position, f.Position))
            .ToList();
        if (fates.Count == 0)
        {
            SelectedQuestDestination = null;
            _tolk.SpeakInterrupt(AccessibilityStrings.NoFatesInZone);
            return;
        }

        var count = fates.Count;
        _cycleIndex = BrowserTargetSelection.NextIndex(_cycleIndex, direction, count);
        var fate = fates[_cycleIndex];

        // Reuse the quest destination path: the FATE is in the current zone with a
        // full 3D world position, so it resolves and walks like any in-zone quest
        // goal. Radius 0 -> the default stop range lands the player near the FATE
        // centre, well inside its participation circle.
        SelectedQuestDestination = new QuestDestination(
            QuestName: fate.Name,
            Detail: string.Empty,
            Position: fate.Position,
            Radius: 0f,
            TerritoryTypeId: (ushort)_clientState.TerritoryType,
            MapId: 0,
            InCurrentZone: true,
            // A FATE is not a quest, so no kind is spoken - the FATE announcement
            // below already says what it is.
            Kind: QuestKind.Unknown,
            Level: fate.Level);
        AimAt(player, fate.Position);

        // Name first, then level, then progress (user choice 2026-07-31), then
        // position - the same "content first, counter last" order as the other
        // cyclers.
        var text = $"{AccessibilityStrings.FateEntry(fate.Name, fate.Level, fate.Progress, fate.IsPreparing)}, " +
                   $"{FormatDistance(Vector3.Distance(player.Position, fate.Position))}, " +
                   $"{CalculateDirection(player, fate.Position)}. " +
                   $"{AccessibilityStrings.Counter(_cycleIndex + 1, count)}.";
        _log.Info($"[Fate] Auswahl: {text} (id={fate.FateId})");
        _tolk.SpeakInterrupt(text);
    }

    // ── Events: Start der laufenden Festivals und ihre benannten FATE-Orte ──
    private void CycleEventAreaDestination(int direction, IGameObject player)
    {
        var areas = _eventAreas.GetAreasSorted();
        if (areas.Count == 0)
        {
            SelectedQuestDestination = null;
            _tolk.SpeakInterrupt(AccessibilityStrings.NoTimedEvents);
            return;
        }

        var count = areas.Count;
        _cycleIndex = BrowserTargetSelection.NextIndex(_cycleIndex, direction, count);
        var (dest, inCurrentZone) = areas[_cycleIndex];

        SelectedQuestDestination = new QuestDestination(
            QuestName: $"{dest.EventName}, {dest.ZoneName}",
            Detail: string.Empty,
            Position: dest.Position,
            Radius: 0f,
            TerritoryTypeId: (ushort)dest.TerritoryId,
            MapId: dest.MapId,
            InCurrentZone: inCurrentZone,
            Kind: QuestKind.Unknown,
            Level: 0);
        if (inCurrentZone) AimAt(player, dest.Position);

        string text;
        if (inCurrentZone)
        {
            var hasPos = dest.Position != Vector3.Zero;
            text = AccessibilityStrings.TimedEventEntry(dest.EventName, dest.ZoneName);
            if (hasPos)
            {
                text += $", {FormatDistance(Distance2D(player.Position, dest.Position))}, " +
                        $"{CalculateDirection(player, dest.Position)}";
            }
            text += ".";
            if (dest.Hint.Length > 0) text += $" {dest.Hint}";
        }
        else
        {
            PlaceDestination? hop = null;
            var hops = 0;
            if (dest.MapId != 0)
                hop = _places.FindFirstHopToMap(dest.MapId, out hops);

            text = $"{AccessibilityStrings.TimedEventEntry(dest.EventName, dest.ZoneName)}, " +
                   AccessibilityStrings.InArea(dest.ZoneName);
            if (hop != null)
            {
                text += AccessibilityStrings.RouteViaHop(
                    hop.Name,
                    FormatDistance(Distance2D(player.Position, hop.Position)),
                    CalculateDirection(player, hop.Position),
                    hops - 1);
                text += AccessibilityStrings.NumpadWalksToTransition;
            }
            if (dest.Hint.Length > 0) text += $" {dest.Hint}";
        }

        text += $" {AccessibilityStrings.Counter(_cycleIndex + 1, count)}.";
        _log.Info(
            $"[Events] Auswahl: {text} terr={dest.TerritoryId} " +
            $"pos=({dest.Position.X:F1}|{dest.Position.Z:F1})");
        _tolk.SpeakInterrupt(text);
    }

    // ── Freibriefe: Geber-NPCs + Ziele angenommener Leves ──
    //
    // Both come from the same Map markers as regular quests, so a leve
    // destination is a QuestDestination and flows into the SAME downstream path
    // (SelectedQuestDestination -> Numpad3 auto-walk, walk guide, cross-zone
    // routing) unchanged. The only leve-specific bit is the spoken ROLE prefix
    // (giver NPC vs. objective) so the player knows which they are walking to.

    /// <summary>Leve destinations, in-zone first, then nearest by walk distance;
    /// within that givers before objectives so "where do I pick one up" is
    /// audible before "where do I go with the one I have".
    ///
    /// The game emits SEVERAL marker entries per leve, all pointing at the SAME
    /// spot (log 2026-07-28: one leve gave 3-4 identical positions), so the raw
    /// list is mostly dupes - a blind player would cycle through the same leve at
    /// the same place again and again. Collapse to one entry per (role, name,
    /// rounded position): identical spots merge, but two different leves that
    /// happen to share a spot stay separate (distinct names), and givers at
    /// different locations stay separate (distinct positions).</summary>
    private List<QuestDestination> GetLevequestDestinations()
    {
        var player = _objectTable.LocalPlayer;
        if (player == null) return new List<QuestDestination>();

        // Live map markers first (GuildLeveAssignmentMarkers + LevequestMarkers).
        // Drop objective markers for leves that are ready for turn-in or failed
        // (LeveWork.Sequence 255 / 3) — same rule as the sheet fallback.
        var rawMap = _questMarkers.GetLevequestDestinations();
        var fromMap = rawMap
            .Where(m => m.Role != QuestMarkerRole.LeveObjective
                        || _leveEnemies.IsLeveObjectiveActiveByName(m.QuestName))
            .ToList();
        // Audit probe (2026-11-30): name every objective marker the filter drops,
        // together with the raw LeveWork state of all accepted leves, so the
        // Sequence values behind a drop are measured instead of assumed.
        var dropped = rawMap
            .Where(m => m.Role == QuestMarkerRole.LeveObjective && !fromMap.Contains(m))
            .Select(m => m.QuestName)
            .Distinct()
            .ToList();
        if (dropped.Count > 0)
            _log.Info($"[Leve] Ziel-Marker verworfen: {string.Join(", ", dropped.Select(n => $"'{n}'"))}. " +
                      $"Angenommen: {_leveEnemies.DescribeAcceptedLeves()}");
        var fromSheet = _leveEnemies.GetSheetDestinations(_clientState.TerritoryType);
        var combined = new List<QuestDestination>(fromMap);
        foreach (var sheetDest in fromSheet)
        {
            // Givers: same spot as a map Levemete marker → skip (map label wins,
            // e.g. "Gildenfreibriefe"). Objectives: also match name so two leves
            // that share a LevelStart stay separate.
            var covered = fromMap.Any(m =>
                m.Role == sheetDest.Role
                && (int)MathF.Round(m.Position.X) == (int)MathF.Round(sheetDest.Position.X)
                && (int)MathF.Round(m.Position.Z) == (int)MathF.Round(sheetDest.Position.Z)
                && (sheetDest.Role == QuestMarkerRole.LeveGiver
                    || string.Equals(m.QuestName, sheetDest.QuestName, StringComparison.Ordinal)));
            if (!covered) combined.Add(sheetDest);
        }

        var ordered = combined
            .OrderByDescending(d => d.InCurrentZone)
            .ThenBy(d => d.Role == QuestMarkerRole.LeveGiver ? 0 : 1)
            .ThenBy(d => EffectiveWalkDistance(player.Position, d))
            .ThenBy(d => d.QuestName, StringComparer.Ordinal);

        var seen = new HashSet<(QuestMarkerRole, string, int, int)>();
        var result = new List<QuestDestination>();
        foreach (var d in ordered)
        {
            // Round to whole metres so float jitter never splits one real spot.
            var key = (d.Role, d.QuestName, (int)MathF.Round(d.Position.X), (int)MathF.Round(d.Position.Z));
            if (seen.Add(key)) result.Add(d);
        }
        return result;
    }

    /// <summary>
    /// The live enemies of the RUNNING levequest, nearest first.
    ///
    /// Why they belong in this category at all (user request 2026-08-18): a leve
    /// marker points at the AREA the task happens in, not at the monsters. A
    /// sighted player then sees the enemies standing there; a blind player stood
    /// in the circle with nothing left to steer by. The enemies of the leve are
    /// the actual destination, so they are offered right where the leve is.
    ///
    /// HOW a leve monster is told apart from ordinary wildlife: the object carries
    /// the event id of the leve director that spawned it (GameObject.EventId), and
    /// the wildlife around it carries 0. See LevequestEnemyService.BelongsToLeve
    /// for the two measurements this rests on.
    ///
    /// The dead ends before that are written down so they are not tried again
    /// (logs 2026-08-18):
    ///   (a) Species matching finds nothing reliable. Leve 528 slot 0 names
    ///       BNpcName 1096 "streunender Dodo", but seventeen wild Dodos in the
    ///       same zone carry the slot's BNpcBase 339 as well.
    ///   (b) The director's own EventObjects set is EMPTY on a running leve.
    ///   (c) GetEventHandlersImpl reports one zone-wide handler for every monster,
    ///       leve spawn and wildlife alike - never the director.
    /// The nameplate icon (71244 on both leve spawns that were measured) is NOT
    /// used here: it is the game's "this is a task target" marker in general, so
    /// it says nothing about WHICH task. It is what already carries these monsters
    /// into the quest-enemy category.
    ///
    /// The species list still runs, but only to decide WHOSE fields get dumped
    /// into the log - if the event-id link ever misses, the next decision comes
    /// off a field dump instead of another pick.
    ///
    /// Dead monsters are dropped: a corpse is not a destination.
    /// </summary>
    private List<(IGameObject Obj, LeveEnemySpec? Spec)> GetLevequestEnemies(IGameObject player)
    {
        var leve = _leveEnemies.GetRunningLeve();
        if (leve == null) return new List<(IGameObject, LeveEnemySpec?)>();

        var owned = new HashSet<nint>(leve.EventObjectAddresses);

        var result = new List<(IGameObject Obj, LeveEnemySpec? Spec, float Dist)>();
        var candidates = new List<(string Trace, float Dist)>();
        // Spawns of a leve that is NOT the one we matched: the entry number in
        // the event id differs. Either another player's leve stands next to ours
        // (then ignoring them is right), or our assumption that director and
        // monster share the entry number is wrong (then this line says so).
        var foreignLeve = new List<(string Trace, float Dist)>();

        foreach (var obj in _objectTable)
        {
            if (obj.ObjectKind != ObjectKind.BattleNpc) continue;
            if (obj is IBattleChara { CurrentHp: 0 }) continue;

            var dist = Vector3.Distance(player.Position, obj.Position);
            var spec = leve.Enemies.FirstOrDefault(e => e.BaseId == obj.BaseId);
            var mine = _leveEnemies.BelongsToLeve(
                           obj.Address, leve.DirectorEventId, out var objEventId, out var anyLeve)
                    || owned.Contains(obj.Address);

            if (mine)
            {
                result.Add((obj, spec, dist));
                continue;
            }

            if (anyLeve)
                foreignLeve.Add(($"'{obj.Name.TextValue}' {dist:F0}m EventId={objEventId} " +
                                 $"(Eintrag {(ushort)objEventId})", dist));

            // Same species, but not bound to our leve: exactly the case that has
            // to be readable in the log if the link ever stops working.
            if (spec != null)
                candidates.Add(($"'{obj.Name.TextValue}' {dist:F0}m " +
                                _leveEnemies.DescribeObjectFields(obj.Address), dist));
        }

        // Only the nearest few, and only when the picture changed - seventeen
        // full field dumps on every keypress would bury the log.
        candidates.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        foreignLeve.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        var todos = _leveEnemies.GetTodoLines(leve.DirectorAddress);
        // Wer von ihnen schon gezaehmt ist, steht mit im Trace. Das ist die
        // Gegenprobe zu der einen Annahme, die DescribeTamed offen laesst: ist
        // die Statusliste auch fuer nicht anvisierte Gegner gefuellt, stehen hier
        // waehrend eines Fang-Freibriefs Ids; bleibt die Zahl bei 0, obwohl das
        // Spiel "ist bereits zahm" sagt, ist sie es nicht.
        var tamed = result.FindAll(e => TameRank(e.Obj) == TameRankTamed)
                          .ConvertAll(e => $"{e.Obj.GameObjectId:X}");
        var agitated = result.FindAll(e => TameRank(e.Obj) == TameRankAgitated)
                             .ConvertAll(e => $"{e.Obj.GameObjectId:X}");

        var trace = $"[Leve] Gegner des laufenden Freibriefs '{leve.LeveName}': {result.Count} gefunden, " +
                    $"davon {tamed.Count} schon gezaehmt" +
                    (tamed.Count > 0 ? $" ({string.Join(", ", tamed)})" : "") +
                    $", {agitated.Count} aufgestachelt" +
                    (agitated.Count > 0 ? $" ({string.Join(", ", agitated)})" : "") + " " +
                    $"(Director-EventId {leve.DirectorEventId}, Eintrag {(ushort)leve.DirectorEventId}, " +
                    $"{leve.EventObjectAddresses.Count} Director-Objekte). " +
                    $"Aufgabenzeilen: {(todos.Count > 0 ? string.Join(" / ", todos) : "keine")}. " +
                    $"Spawns eines FREMDEN Freibriefs: " +
                    (foreignLeve.Count > 0
                        ? string.Join(" | ", foreignLeve.GetRange(0, Math.Min(4, foreignLeve.Count)).ConvertAll(c => c.Trace))
                        : "keine") + ". " +
                    $"Naechste Artgenossen ohne Freibrief-Bindung: " +
                    (candidates.Count > 0
                        ? string.Join(" | ", candidates.GetRange(0, Math.Min(3, candidates.Count)).ConvertAll(c => c.Trace))
                        : "keine");
        if (trace != _lastLeveEnemyTrace)
        {
            _lastLeveEnemyTrace = trace;
            _log.Info(trace);
        }

        // Nach BRAUCHBARKEIT fuer einen Fang, darin unveraendert nach Entfernung:
        // erst die, die gerade zaehlen, dann die aufgestachelten, zuletzt die
        // schon gezaehmten. Ein sehender Spieler ueberspringt die beiden hinteren
        // Gruppen mit einem Blick; ohne diese Reihung muesste ein blinder Spieler
        // sich durch sie hindurchblaettern, um den naechsten zu finden, der noch
        // zaehlt (elf Kobalos fuer vier Faenge im Log 2026-08-21).
        //
        // Sie fallen bewusst NICHT aus der Liste. Beide Zustaende sind
        // voruebergehend - das Spiel kennt sogar eine eigene Meldung dafuer, dass
        // einer endet ("... ist nicht mehr zahm", LogMessage 1809) - und ein
        // Gegner, den das Plugin faelschlich verschwiegen haette, waere ohne
        // Ansage nicht mehr auffindbar. Hinten in der Liste, mit dem Grund
        // dahinter, ist er beides: aus dem Weg und noch da.
        return result
            .OrderBy(e => TameRank(e.Obj))
            .ThenBy(e => e.Dist)
            .Select(e => (e.Obj, e.Spec))
            .ToList();
    }

    // Last leve-enemy diagnosis written, so a held key does not repeat it.
    private string _lastLeveEnemyTrace = string.Empty;

    private void CycleLevequestDestination(int direction, IGameObject player)
    {
        // Enemies of the running leve come FIRST: while a leve runs they are the
        // task, and the giver one is walking away from is not.
        var enemies = GetLevequestEnemies(player);
        var dests = GetLevequestDestinations();
        var count = enemies.Count + dests.Count;
        if (count == 0)
        {
            SelectedQuestDestination = null;
            SelectedObjectDestination = null;
            var running = _leveEnemies.GetRunningLeve();
            if (running != null)
            {
                _tolk.SpeakInterrupt(AccessibilityStrings.CategoryLevequestRunningNoEnemies(
                    running.LeveName, running.Objective));
                return;
            }
            var accepted = _leveEnemies.GetAcceptedLeveNames();
            _tolk.SpeakInterrupt(accepted.Count > 0
                ? AccessibilityStrings.CategoryLevequestAcceptedOnly(string.Join(", ", accepted))
                : AccessibilityStrings.NoLevequests);
            return;
        }

        _cycleIndex = BrowserTargetSelection.NextIndex(_cycleIndex, direction, count);
        if (_cycleIndex < enemies.Count)
        {
            AnnounceLevequestEnemy(enemies[_cycleIndex], player, count);
            return;
        }

        var dest = dests[_cycleIndex - enemies.Count];
        SelectedQuestDestination = dest;
        if (dest.InCurrentZone) AimAt(player, dest.Position);
        // A marker is not an object: drop a leve enemy picked a keypress ago, or
        // Numpad 3 would still steer at the monster.
        SelectedObjectDestination = null;

        // Role tells the player what this destination IS: the Levemete to accept
        // a leve, or the spot to carry an accepted one out (user request).
        var role = AccessibilityStrings.LeveRolePrefix(dest.Role);
        // Marker tooltip often names the actual objective ("Mit X sprechen");
        // append only when it adds something beyond the leve name.
        var detail = !string.IsNullOrWhiteSpace(dest.Detail) && dest.Detail != dest.QuestName
            ? $" {dest.Detail}."
            : string.Empty;
        var level = dest.Level > 0 ? AccessibilityStrings.LevelPrefix(dest.Level) : string.Empty;

        string text;
        if (dest.InCurrentZone)
        {
            text = $"{role}{level}{dest.QuestName}, " +
                   $"{FormatDistance(Vector3.Distance(player.Position, dest.Position))}, " +
                   $"{CalculateDirection(player, dest.Position)}" +
                   $"{GoalCircleHint(dest, player)}.{detail}";
        }
        else
        {
            // Leve in another zone: name the target zone and the transition that
            // leads there (same BFS route the quest category uses).
            var zone = _places.GetMapName(dest.MapId);
            var hop  = _places.FindFirstHopToMap(dest.MapId, out var hops);
            text = $"{role}{level}{dest.QuestName}, " +
                   (string.IsNullOrEmpty(zone) ? AccessibilityStrings.InAnotherArea : AccessibilityStrings.InArea(zone));
            if (hop != null)
            {
                text += AccessibilityStrings.RouteViaHop(
                    hop.Name,
                    FormatDistance(Distance2D(player.Position, hop.Position)),
                    CalculateDirection(player, hop.Position),
                    hops - 1);
                text += AccessibilityStrings.NumpadWalksToTransition;
            }
            text += detail;
        }
        text += $" {AccessibilityStrings.Counter(_cycleIndex + 1, count)}.";
        _log.Info($"[Leve] Auswahl: {text}");
        _tolk.SpeakInterrupt(text);
    }

    /// <summary>
    /// Height sentence for a walk-in trigger. Map pins are not included:
    /// their Y is not a floor. Empty when the player is already on that storey.
    /// </summary>
    private static string TriggerHeight(QuestDestination dest, IGameObject player)
    {
        if (dest.Role != QuestMarkerRole.QuestTrigger) return string.Empty;
        var height = AccessibilityStrings.TargetHeight(dest.Position.Y - player.Position.Y);
        return height.Length == 0 ? string.Empty : height.TrimStart() + " ";
    }

    /// <summary>
    /// Says whether the player stands INSIDE the marker's goal circle, and how
    /// far the edge still is when they do not.
    ///
    /// The distance alone is not usable information: "Gefräßige Puks, 75 Meter"
    /// leaves open whether that is inside or outside, because the circle is 50 m
    /// wide (MarkerInfo.Radius, measured 2026-08-18 - leve goals in La Noscea
    /// carry r=50). A sighted player reads that circle straight off the map.
    /// Numpad 3 walks to the CENTRE (same stop range as point markers); this
    /// hint still reports rim distance while browsing.
    ///
    /// Empty for point markers (radius 0) - there the plain distance already is
    /// the whole truth.
    /// </summary>
    private string GoalCircleHint(QuestDestination dest, IGameObject player)
    {
        if (dest.Radius <= 0f) return string.Empty;

        var dist = Vector3.Distance(player.Position, dest.Position);
        return dist <= dest.Radius
            ? AccessibilityStrings.InsideGoalCircle
            : AccessibilityStrings.ToGoalCircle(FormatDistance(dist - dest.Radius));
    }

    /// <summary>
    /// Announces one enemy of the running leve and makes it the pick.
    ///
    /// Same two steps as the ordinary object browser, and for the same reasons:
    /// the game target so the player can attack it right away, and
    /// SelectedObjectDestination so Numpad 3 still walks there when the game
    /// refuses the target (out of range, line of sight). SelectedQuestDestination
    /// is cleared because the walk key checks it FIRST - left standing, it would
    /// send the player to the leve marker while the announcement named a monster.
    /// </summary>
    private void AnnounceLevequestEnemy(
        (IGameObject Obj, LeveEnemySpec? Spec) entry, IGameObject player, int count)
    {
        var (obj, spec) = entry;

        SelectedQuestDestination = null;

        _ownSelectionId = BrowserTargetSelection.Select(_targetManager, obj) ? obj.GameObjectId : 0;

        SelectedObjectDestination = new ObjectDestination(
            obj.GameObjectId, _objectNames.Describe(obj), obj.Position, obj.ObjectKind);
        AimAt(player, obj.Position);

        var actualId = _targetManager.Target?.GameObjectId ?? 0;
        var rejected = actualId != obj.GameObjectId;
        if (rejected)
            _log.Info($"[Leve] Target-Set ABGELEHNT: wollte {obj.GameObjectId:X} " +
                      $"({obj.Name.TextValue}), ist weiterhin {actualId:X}");

        // Level and HP only when the game accepted the target: only then is the
        // target bar filled, and only then would a sighted player see the values.
        var stats = (rejected ? string.Empty : DescribeTargetHp(obj)) + DescribeTamed(obj);
        var wanted = spec is { Required: > 0 }
            ? AccessibilityStrings.LeveEnemyWanted((int)spec.Required)
            : string.Empty;

        var text = $"{AccessibilityStrings.LeveRolePrefix(QuestMarkerRole.LeveEnemy)}" +
                   $"{_objectNames.Describe(obj)}{wanted}, " +
                   $"{FormatDistance(Vector3.Distance(player.Position, obj.Position))}, " +
                   $"{CalculateDirection(player, obj.Position)}" +
                   $"{stats}, " +
                   $"{AccessibilityStrings.Counter(_cycleIndex + 1, count)}." +
                   (rejected ? AccessibilityStrings.NotTargetedSuffix : "");
        _log.Info($"[Leve] Auswahl: {text} (id={obj.GameObjectId:X})");
        _tolk.SpeakInterrupt(text);
    }

    // ── Karten-Markierung: neue Flagge ansagen ──

    // Last flag position seen, so only a NEW or MOVED flag speaks. Null means
    // "no flag in this map" - re-entering the map re-arms the announcement.
    private Vector3? _lastFlagPosition;

    /// <summary>
    /// Announces a newly placed map flag ("Neue Markierung, 120 Meter,
    /// Nordosten"). In a party the flag is the moment everyone is expected to
    /// react, and a blind player cannot see it appear on the map. Compass
    /// bearing on purpose: the flag is a destination to plan around, not a
    /// steering instruction (see route-guidance guide, section 4).
    /// </summary>
    private void PollMapFlag(IGameObject player)
    {
        var flag = _places.GetFlagMarker();
        if (flag == null)
        {
            _lastFlagPosition = null;
            return;
        }

        // A flag re-placed on nearly the same spot is not news. The threshold
        // also absorbs the millimetre rounding SetFlagMapMarker applies.
        if (_lastFlagPosition != null
            && Distance2D(_lastFlagPosition.Value, flag.Position) < 1f) return;

        _lastFlagPosition = flag.Position;

        var distance = Distance2D(player.Position, flag.Position);
        var compass  = RouteService.CompassWord(player.Position, flag.Position);
        _log.Info($"[Nav] Neue Karten-Markierung: pos={flag.Position.X:F1}/{flag.Position.Z:F1} " +
                  $"dist={distance:F1} {compass}");

        if (!_config.AnnounceMapFlag) return;
        _tolk.SpeakInterrupt(AccessibilityStrings.NewFlagMarker(FormatDistance(distance), compass));
    }

    // ── Wegpunkte: durch die Karten-Symbole des Gebiets blättern ──

    /// <summary>Horizontal distance (map data has no height).</summary>
    private static float Distance2D(Vector3 a, Vector3 b)
    {
        var dx = a.X - b.X;
        var dz = a.Z - b.Z;
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    private void CyclePlaceDestination(int direction, IGameObject player, bool aetherytesOnly = false)
    {
        var places = _places.GetPlaces()
            .Where(p => !aetherytesOnly || IsAetherytePlace(p))
            .OrderBy(p => Distance2D(player.Position, p.Position))
            .ToList();
        if (places.Count == 0)
        {
            SelectedPlaceDestination = null;
            _tolk.SpeakInterrupt(aetherytesOnly
                ? AccessibilityStrings.NoAetherytesFound
                : AccessibilityStrings.NoWaypointsFound);
            return;
        }

        var count = places.Count;
        _cycleIndex = BrowserTargetSelection.NextIndex(_cycleIndex, direction, count);
        var place = places[_cycleIndex];

        // The map icon is not the crystal. Speak and remember the loaded
        // object, or the walk stops on the icon (Moglingen, 14.2 m, 2026-10-31).
        var crystal = MatchAetheryteObject(place);
        var targeted = crystal != null && TryTargetMarkerObject(place);
        if (crystal != null)
            place = place with { Position = crystal.Position };
        SelectedPlaceDestination = place;
        AimAt(player, place.Position);

        var text = $"{place.Name}, {AccessibilityStrings.PlaceKindLabel(place.TypeLabel)}, " +
                   $"{FormatDistance(Distance2D(player.Position, place.Position))}, " +
                   $"{CalculateDirection(player, place.Position)}, " +
                   $"{AccessibilityStrings.Counter(_cycleIndex + 1, count)}." +
                   (targeted ? " " + AccessibilityStrings.MarkerTargeted : string.Empty);
        _log.Info($"[Orte] Auswahl: {text} pos=({place.Position.X:F1}|{place.Position.Z:F1})");
        _tolk.SpeakInterrupt(text);
    }

    // Windäther: fehlende Quellen. Dieselbe Zone zuerst. Feldquellen dort
    // stehen nach Entfernung, die nächste vorn. Num3 benutzt SelectedQuestDestination.
    private void SpeakAetherCategory()
    {
        var report = ReadAetherWalks();
        if (report == null || !report.Readable)
        {
            _tolk.SpeakInterrupt($"{CurrentCategoryLabel}. {AccessibilityStrings.AetherProgressUnread}");
            return;
        }

        var here = 0;
        var away = 0;
        var territory = _clientState.TerritoryType;
        foreach (var target in report.Targets)
        {
            if (target.TerritoryId == territory) here++;
            else away++;
        }

        _tolk.SpeakInterrupt(here == 0 && away == 0
            ? AccessibilityStrings.NoAetherWalks
            : AccessibilityStrings.CategoryAetherCount(here, away));
    }

    private void CycleAetherDestination(int direction, IGameObject player)
    {
        SelectedPlaceDestination = null;
        var report = ReadAetherWalks();
        if (report == null || !report.Readable)
        {
            SelectedQuestDestination = null;
            _tolk.SpeakInterrupt($"{CurrentCategoryLabel}. {AccessibilityStrings.AetherProgressUnread}");
            return;
        }

        var targets = report.Targets;
        if (targets.Count == 0)
        {
            SelectedQuestDestination = null;
            _tolk.SpeakInterrupt(AccessibilityStrings.NoAetherWalks);
            return;
        }

        _cycleIndex = BrowserTargetSelection.NextIndex(_cycleIndex, direction, targets.Count);
        var target = targets[_cycleIndex];
        var inZone = target.TerritoryId == _clientState.TerritoryType;
        SelectedQuestDestination = new QuestDestination(
            QuestName: target.Name,
            Detail: target.ZoneName,
            Position: target.Position,
            Radius: 0f,
            TerritoryTypeId: target.TerritoryId,
            MapId: target.MapId,
            InCurrentZone: inZone,
            Kind: QuestKind.Unknown,
            Level: 0);
        if (inZone) AimAt(player, target.Position);

        string text;
        if (inZone)
        {
            text = $"{target.Name}, " +
                   $"{FormatDistance(Distance2D(player.Position, target.Position))}, " +
                   $"{CalculateDirection(player, target.Position)}.";
        }
        else
        {
            text = $"{target.Name}, {AccessibilityStrings.InArea(target.ZoneName)}";
            var hop = _places.FindFirstHopToMap(target.MapId, out var hops);
            if (hop != null)
            {
                text += AccessibilityStrings.RouteViaHop(
                    hop.Name,
                    FormatDistance(Distance2D(player.Position, hop.Position)),
                    CalculateDirection(player, hop.Position),
                    hops - 1);
                text += AccessibilityStrings.NumpadWalksToTransition;
            }
        }

        text += $" {AccessibilityStrings.Counter(_cycleIndex + 1, targets.Count)}.";
        _log.Info($"[Aether] Lauf {_cycleIndex + 1}/{targets.Count} Territorium={target.TerritoryId} Karte={target.MapId} hier={inZone}");
        _tolk.SpeakInterrupt(text);
    }

    private AetherWalkReport? ReadAetherWalks()
        => AetherWalks?.Invoke(_clientState.TerritoryType);

    // ── Angelplätze: durch die Angel-Löcher des Gebiets blättern ──
    //
    // Spots come from the static FishingSpot sheet (FishingService), sorted
    // nearest-first. Like the aetheryte/waypoint categories a spot is just a
    // named position, so it flows into the SAME walk guide / auto-walk via
    // SelectedPlaceDestination - no separate steering path needed. The required
    // fishing level is spoken so the player knows if the spot is usable yet.
    private void CycleFishingDestination(int direction, IGameObject player)
    {
        var spots = _fishing.GetSpotsInCurrentZone();
        if (spots.Count == 0)
        {
            SelectedPlaceDestination = null;
            _tolk.SpeakInterrupt(AccessibilityStrings.NoFishingSpots);
            return;
        }

        var count = spots.Count;
        _cycleIndex = BrowserTargetSelection.NextIndex(_cycleIndex, direction, count);
        var spot = spots[_cycleIndex];

        // Reuse PlaceDestination so the existing walk guide picks it up unchanged.
        // IsWaterSpot only for raw water-centre spots (snap to nearest bank);
        // hand-verified override coordinates are already the exact castable spot,
        // so they walk straight there like a map flag (spot.IsExact).
        SelectedPlaceDestination = new PlaceDestination(
            spot.Name, AccessibilityStrings.FishingSpotType, spot.Position,
            IsZoneTransition: false, TargetMapId: 0, IsWaterSpot: !spot.IsExact);
        AimAt(player, spot.Position);

        var text = AccessibilityStrings.FishingSpotEntry(spot.Name, spot.Level) + ", " +
                   $"{FormatDistance(Distance2D(player.Position, spot.Position))}, " +
                   $"{CalculateDirection(player, spot.Position)}, " +
                   $"{AccessibilityStrings.Counter(_cycleIndex + 1, count)}.";
        _log.Info($"[Fish] Auswahl: {text} pos=({spot.Position.X:F1}|{spot.Position.Z:F1})");
        _tolk.SpeakInterrupt(text);
    }

    // ── Sammelpunkte: Minenarbeiter/Gaertner-Knoten, kartenuebergreifend ──
    //
    // Spots come from GatheringService (zone LAYOUT, not the object table), so
    // the category answers even for nodes the game has not spawned yet - the
    // same "what is THERE, not just what is loaded" idea as the hunting log and
    // world duties. In-zone entries are a full 3D position like a FATE; entries
    // in another zone are modelled exactly like a cross-zone quest goal
    // (TerritoryTypeId/MapId set, InCurrentZone=false), so Numpad3 and the walk
    // guide route to the map transition first without any change to Plugin.cs -
    // same downstream path FATEs and quest goals already use.
    private void CycleGatheringDestination(int direction, IGameObject player)
    {
        var spots = _gathering.GetSpotsAcrossZones();
        if (spots.Count == 0)
        {
            SelectedQuestDestination = null;
            _selectedGatherSpot = null;
            _tolk.SpeakInterrupt(AccessibilityStrings.NoGatheringSpotsJob);
            return;
        }

        var count = spots.Count;
        _cycleIndex = BrowserTargetSelection.NextIndex(_cycleIndex, direction, count);
        var (spot, territoryId, mapId, inCurrentZone) = spots[_cycleIndex];

        SelectedQuestDestination = new QuestDestination(
            QuestName: GatheringService.ShortTypeName(spot.TypeName),
            Detail: string.Empty,
            Position: spot.Position,
            Radius: 0f,
            TerritoryTypeId: (ushort)territoryId,
            MapId: mapId,
            InCurrentZone: inCurrentZone,
            // Kein Freibrief/keine Quest - wie bei FATEs bleibt der Kind-Vorsatz
            // stumm, die Ansage unten sagt selbst, was es ist.
            Kind: QuestKind.Unknown,
            Level: spot.Level);
        if (inCurrentZone) AimAt(player, spot.Position);

        var typeName = GatheringService.ShortTypeName(spot.TypeName);

        // Die Auswahl zusaetzlich als FUNDSTELLE merken (Basis-Id + Position,
        // nicht als Objekt - siehe _selectedGatherSpot).
        _selectedGatherSpot = (spot.GatheringPointBaseId, spot.Position, typeName);

        var level = AccessibilityStrings.LevelPrefix(spot.Level);
        var status = AccessibilityStrings.GatheringSpotStatus(spot.CurrentlyUp);
        string text;
        if (inCurrentZone)
        {
            text = $"{typeName}, {level}{status}, " +
                   $"{FormatDistance(Distance2D(player.Position, spot.Position))}, " +
                   $"{CalculateDirection(player, spot.Position)}.";
        }
        else
        {
            var zone = _places.GetMapName(mapId);
            var hop  = _places.FindFirstHopToMap(mapId, out var hops);
            text = $"{typeName}, {level}{status}, " +
                   (string.IsNullOrEmpty(zone) ? AccessibilityStrings.InAnotherArea : AccessibilityStrings.InArea(zone));
            if (hop != null)
            {
                text += AccessibilityStrings.RouteViaHop(
                    hop.Name,
                    FormatDistance(Distance2D(player.Position, hop.Position)),
                    CalculateDirection(player, hop.Position),
                    hops - 1);
                text += AccessibilityStrings.NumpadWalksToTransition;
            }
        }
        text += $" {AccessibilityStrings.Counter(_cycleIndex + 1, count)}.";
        _log.Info($"[Gather] Auswahl: {text} pos=({spot.Position.X:F1}|{spot.Position.Z:F1}) Zone={territoryId} live={spot.CurrentlyUp}");
        _tolk.SpeakInterrupt(text);

        // Erst NACH der Ansage: der Versuch visiert an und meldet sich, und ein
        // SpeakInterrupt danach schnitte ihn ab. Wer schon an der Stelle steht,
        // hat das Ziel damit direkt auf sich.
        PollAimAtSelection();
    }

    // ── Jagdziele: was der aktuelle Rang noch verlangt ──
    //
    // Targets come from the hunting log (HuntingLogService), not the object
    // table: the log knows what is still missing even when the monster is three
    // zones away, and THAT is the question this category answers. Same shape as
    // the quest goals - in-zone first, cross-zone routed over the transitions -
    // because it is the same problem: a named place a blind player cannot see
    // on the map.
    // ── Blaumagie: welche Zauber fehlen noch, und wo sind sie zu holen ──
    //
    // Gleiche Bauart wie die Jagdziele darunter, mit zwei bewussten
    // Unterschieden:
    //
    // 1. Die Liste fuehrt zum ORT, nicht zum Monster. Das Spiel fuehrt fuer
    //    Blaumagie keine Zuordnung Zauber -> Monster (siehe
    //    AozSpellSourceService), und ein erfundener Monstername waere schlimmer
    //    als keiner. Wer im richtigen Gebiet steht, sucht den Traeger ueber die
    //    Kategorie "Gegner" - genau das sagt die Ansage dann auch.
    //
    // 2. Sortiert wird nach der REIHENFOLGE DES ZAUBERBUCHS, nicht nach
    //    Entfernung (Wunsch des Users 2026-09-02). Die Liste ist damit mit dem
    //    Buch abgleichbar und ordnet sich nicht bei jedem Zonenwechsel neu. Was
    //    in dieser Zone zu holen ist, sagt die Kopfansage der Kategorie.
    private void CycleBlueMagicTarget(int direction, IGameObject player)
    {
        var targets = _aozSources.GetMissingInBookOrder();
        if (targets.Count == 0)
        {
            SelectedBlueMagicTarget = null;
            _tolk.SpeakInterrupt(AccessibilityStrings.NoBlueMagicTargets);
            return;
        }

        var count = targets.Count;
        _cycleIndex = BrowserTargetSelection.NextIndex(_cycleIndex, direction, count);
        var target = targets[_cycleIndex];
        SelectedBlueMagicTarget = target;

        // Name und Nummer zuerst - das ist der Zauber, um den es geht.
        var text = AccessibilityStrings.BlueMagicEntry(target.SpellName, target.Number);

        switch (target.Kind)
        {
            case AozSourceKind.World when target.MapId == _clientState.MapId:
                // Schon am Ziel. Es gibt hier NICHTS Feineres zu nennen: das
                // Sheet fuehrt nur das Gebiet, keinen Unterort - anders als das
                // Jagdtagebuch, das den Lebensraum kennt. Also ehrlich sagen,
                // dass der Weg zu Ende ist und die Suche beim Spieler liegt.
                text += ", " + AccessibilityStrings.BlueMagicHere;
                break;

            case AozSourceKind.World:
                // Andere Zone: benennen und die Zahl der Zonenwechsel dazu -
                // dieselbe Auskunft wie bei den Jagdzielen, denn ein blinder
                // Spieler kann "Yanxia" nicht auf der Karte nachschlagen.
                var hops = _places.GetHopDistances();
                text += ", " + (hops.TryGetValue(target.MapId, out var h)
                    ? AccessibilityStrings.InAreaWithHops(target.PlaceName, h)
                    : AccessibilityStrings.InArea(target.PlaceName));
                break;

            case AozSourceKind.Duty:
                // Instanz: der Name der Instanz ist die ganze Auskunft, dorthin
                // fuehrt der Eingang. Ob der Spieler sie freigeschaltet hat,
                // beantwortet das Spiel - und wenn es schweigt, schweigt auch
                // die Ansage.
                text += ", " + AccessibilityStrings.BlueMagicInDuty(target.PlaceName);
                var unlocked = target.InstanceContentId != 0
                    ? _dutyEntrances.IsUnlocked(target.InstanceContentId)
                    : null;
                if (unlocked == false) text += ", " + AccessibilityStrings.DutyLocked;
                break;

            default:
                // Karneval-Belohnung oder Startzauber: das Spiel nennt keinen
                // Ort. Nicht erfinden.
                text += ", " + AccessibilityStrings.BlueMagicNoPlace;
                break;
        }

        _log.Info($"[AozZiel] {_cycleIndex + 1}/{count}: Nr. {target.Number} '{target.SpellName}' " +
                  $"{target.Kind} '{target.PlaceName}' Map={target.MapId} Inhalt={target.InstanceContentId}");
        _tolk.SpeakInterrupt(AccessibilityStrings.MenuPosition(text, _cycleIndex + 1, count));
    }

    /// <summary>
    /// Blaettert durch fehlende Bestien in Buchreihenfolge. Wie Blaumagie nach
    /// Nummer; mit Untergebiet/Wegpunkt wenn das Jagdtagebuch in derselben Zone
    /// einen Habitat nennt oder der Fundort selbst ein Marker ist.
    /// </summary>
    private void CycleBeastmasterTarget(int direction, IGameObject player)
    {
        var targets = _xbmSources.GetMissingInBookOrder();
        if (targets.Count == 0)
        {
            SelectedBeastTarget = null;
            _tolk.SpeakInterrupt(AccessibilityStrings.NoBeastmasterTargets);
            return;
        }

        var count = targets.Count;
        _cycleIndex = BrowserTargetSelection.NextIndex(_cycleIndex, direction, count);
        var target = targets[_cycleIndex];
        SelectedBeastTarget = target;
        BuildBeastSearch(target, player.Position);

        var text = AccessibilityStrings.BeastmasterEntry(target.Name, target.Number);
        var live = target.MapId == _clientState.MapId
            ? _xbmSources.FindNearestLive(target.Name)
            : null;
        var inZone = target.MapId != 0 && target.MapId == _clientState.MapId;

        if (live != null)
        {
            text += ", " + AccessibilityStrings.HuntingMonsterNearby + ", " +
                    $"{FormatDistance(Distance2D(player.Position, live.Position))}, " +
                    $"{CalculateDirection(player, live.Position)}.";
            if (_huntSearch != null) _huntSearch.Announced = true;
            AimAt(player, live.Position);
        }
        else if (inZone && NextHuntSearchPart(player.Position) is { } part && part.Count > 1)
        {
            var habitat = AccessibilityStrings.BeastmasterArea(target.AreaName);
            text += ", " + (habitat.Length > 0 ? habitat + ", " : string.Empty) +
                    AccessibilityStrings.HuntingSearchPart(
                        part.Name, part.Index, part.Count,
                        FormatDistance(Distance2D(player.Position, part.Position)),
                        CalculateDirection(player, part.Position));
            AimAt(player, part.Position);
        }
        else if (inZone && target.Position is { } pos)
        {
            var habitat = AccessibilityStrings.BeastmasterArea(target.AreaName);
            text += ", " + (habitat.Length > 0 ? habitat + ", " : string.Empty) +
                    $"{FormatDistance(Distance2D(player.Position, pos))}, " +
                    $"{CalculateDirection(player, pos)}.";
            AimAt(player, pos);
        }
        else if (inZone)
        {
            text += ", " + AccessibilityStrings.BeastmasterHere;
        }
        else if (target.MapId != 0)
        {
            var hops = _places.GetHopDistances();
            var zonePart = hops.TryGetValue(target.MapId, out var h)
                ? AccessibilityStrings.InAreaWithHops(target.ZoneName, h)
                : AccessibilityStrings.InArea(target.ZoneName);
            var habitat = AccessibilityStrings.BeastmasterArea(target.AreaName);
            text += ", " + (habitat.Length > 0 ? habitat + " " + zonePart : zonePart);
        }
        else
        {
            text += ", " + AccessibilityStrings.BeastmasterNoPlace;
        }

        _log.Info($"[XbmZiel] {_cycleIndex + 1}/{count}: Nr. {target.Number} '{target.Name}' " +
                  $"zone='{target.ZoneName}' area='{target.AreaName}' Map={target.MapId} " +
                  $"live={(live != null)}");
        _tolk.SpeakInterrupt(AccessibilityStrings.MenuPosition(text, _cycleIndex + 1, count));
    }

    /// <summary>
    /// Arealsuche für eine Bestie — gleiche Bauart wie
    /// <see cref="BuildHuntSearch"/>, eigener Einstieg weil die Quelle
    /// <see cref="XbmPetTarget"/> ist.
    /// </summary>
    private void BuildBeastSearch(XbmPetTarget target, Vector3 playerPosition)
    {
        _huntSearch = null;
        if (target.MapId == 0 || target.MapId != _clientState.MapId || target.TerritoryId == 0)
            return;
        if (target.AreaPlaceNameId == 0 && target.Position == null)
            return;

        var sortFrom = target.Position ?? playerPosition;
        var parts = target.AreaPlaceNameId != 0
            ? _areaRanges.GetParts(target.TerritoryId, target.AreaPlaceNameId,
                                   target.AreaName, sortFrom)
            : [];

        if (target.Position is { } marker
            && !parts.Any(p => Distance2D(p.Centre, marker) <= HuntPartReached))
        {
            parts.Add(new AreaPart(marker, target.AreaName, 0f));
            parts.Sort((a, b) =>
            {
                var an = a.SpotName.Length == 0 ? 1 : 0;
                var bn = b.SpotName.Length == 0 ? 1 : 0;
                if (an != bn) return an.CompareTo(bn);
                return Distance2D(sortFrom, a.Centre).CompareTo(Distance2D(sortFrom, b.Centre));
            });
        }

        if (parts.Count == 0) return;

        _huntSearch = new HuntSearch
        {
            MonsterName = target.Name,
            TerritoryId = target.TerritoryId,
            Parts = parts,
        };
        _log.Info($"[XbmZiel] '{target.Name}' in '{target.AreaName}': {parts.Count} Teilstücke, " +
                  $"nächstes '{parts[0].SpotName}' {Distance2D(playerPosition, parts[0].Centre):F0} m.");
    }

    /// <summary>
    /// Blaettert durch eine Jagdtagebuch-Liste. Nimmt die Liste als Argument,
    /// weil es zwei davon gibt - die der Klasse und die der Staatlichen
    /// Gesellschaft. Sie sind bis auf die Quelle identisch, und genau so
    /// muessen sie sich auch anhoeren.
    /// </summary>
    /// <param name="open">Die offenen Ziele des jeweiligen Tagebuchs.</param>
    /// <param name="emptyMessage">Was gesagt wird, wenn nichts mehr offen ist.</param>
    private void CycleHuntTarget(int direction, IGameObject player,
                                 List<HuntingTarget> open, string emptyMessage)
    {
        // A monster the game currently has loaded outranks every marker: the
        // habitat marker is the middle of an area, the live specimen is the
        // thing to walk to and kill (user request 2026-08-17 - "das er direkt
        // zum monster läuft und nicht nur in das gebiet"). Looked up once per
        // entry here so the list can be ordered by it AND the announcement can
        // name the real distance.
        var targets = open
            .Select(t => (Target: t, Live: _huntingLog.FindNearestLive(t.MonsterName)))
            .OrderByDescending(x => x.Live != null)
            .ThenBy(x => x.Live != null ? Distance2D(player.Position, x.Live.Position) : float.MaxValue)
            .ThenByDescending(x => x.Target.InCurrentZone)
            .ThenBy(x => x.Target.Position is { } p ? Distance2D(player.Position, p) : float.MaxValue)
            .ThenBy(x => x.Target.MonsterName, StringComparer.Ordinal)
            .ToList();

        if (targets.Count == 0)
        {
            SelectedHuntTarget = null;
            _tolk.SpeakInterrupt(emptyMessage);
            return;
        }

        var count = targets.Count;
        _cycleIndex = BrowserTargetSelection.NextIndex(_cycleIndex, direction, count);
        var (target, live) = targets[_cycleIndex];
        SelectedHuntTarget = target;
        // Der Suchlauf gehoert zum gewaehlten Ziel: bei jedem Wechsel neu, sonst
        // fuehrt Numpad3 durch das Gebiet des vorigen Monsters.
        BuildHuntSearch(target, player.Position);

        // Name plus what is still missing - the kill count is the whole point of
        // the entry, and without it the list cannot be prioritised.
        var text = AccessibilityStrings.HuntingTargetEntry(
            target.MonsterName, target.Killed, target.Required);

        if (live != null)
        {
            // Standing right there: the area name would only be noise, and the
            // numbers must be the ones that lead to the monster.
            text += ", " + AccessibilityStrings.HuntingMonsterNearby + ", " +
                    $"{FormatDistance(Distance2D(player.Position, live.Position))}, " +
                    $"{CalculateDirection(player, live.Position)}.";
            if (_huntSearch != null) _huntSearch.Announced = true;   // schon gesagt
            AimAt(player, live.Position);
        }
        else if (target.InCurrentZone && NextHuntSearchPart(player.Position) is { } part
                 && (part.Count > 1 || HuntSearchFromSpawns))
        {
            // Das Gebiet besteht aus mehreren Stuecken. Die Zahl gehoert in die
            // Ansage, denn sie ist der Unterschied zwischen "dort ist es" und
            // "dort faengt die Suche an" - und ohne sie klingt eine
            // Entfernungsangabe wie die zum Monster (User 2026-09-02).
            // Ein einzelner Standort aus der Liste ist derselbe Fall: die
            // Kartenbeschriftung waere wieder das falsche Ziel.
            var habitat = AccessibilityStrings.HuntingArea(target.AreaName);
            var distance = FormatDistance(Distance2D(player.Position, part.Position));
            var facing = CalculateDirection(player, part.Position);
            var piece = HuntSearchFromSpawns
                ? AccessibilityStrings.HuntingSpawnSite(part.Index, part.Count, distance, facing)
                : AccessibilityStrings.HuntingSearchPart(
                    part.Name, part.Index, part.Count, distance, facing);
            text += ", " + (habitat.Length > 0 ? habitat + ", " : string.Empty) + piece;
            AimAt(player, part.Position);
        }
        else if (target.InCurrentZone && target.Position is { } pos)
        {
            // Gleiche Stelle wie im Zweig fuer andere Zonen unten (PR #8): ohne
            // Lebensraum liefert HuntingArea "", und das feste ", " dahinter
            // ergab zwei Kommas hintereinander (", , 30 Meter"). Das Trennzeichen
            // muss mit dem Satzteil verschwinden, den es trennen soll.
            var habitat = AccessibilityStrings.HuntingArea(target.AreaName);
            text += ", " + (habitat.Length > 0 ? habitat + ", " : string.Empty) +
                    $"{FormatDistance(Distance2D(player.Position, pos))}, " +
                    $"{CalculateDirection(player, pos)}.";
            AimAt(player, pos);
        }
        else
        {
            // Another zone: name it, then the transition that leads there. The
            // area alone would be useless - a blind player cannot look up where
            // "Sommerfurt" is.
            var zone = string.IsNullOrEmpty(target.ZoneName)
                ? AccessibilityStrings.InAnotherArea
                : AccessibilityStrings.InArea(target.ZoneName);
            // HuntingArea is empty when the log names no habitat. The separator
            // has to go away with it, otherwise the sentence opens on a gap.
            var habitat = AccessibilityStrings.HuntingArea(target.AreaName);
            text += ", " + (habitat.Length > 0 ? habitat + " " + zone : zone);

            var hop = _places.FindFirstHopToMap(target.MapId, out var hops);
            if (hop != null)
            {
                text += AccessibilityStrings.RouteViaHop(
                    hop.Name,
                    FormatDistance(Distance2D(player.Position, hop.Position)),
                    CalculateDirection(player, hop.Position),
                    hops - 1);
                text += AccessibilityStrings.NumpadWalksToTransition;
            }
        }

        text += $" {AccessibilityStrings.Counter(_cycleIndex + 1, count)}.";
        _log.Info($"[Jagd] Auswahl: {text}");
        _tolk.SpeakInterrupt(text);
    }

    // ── Dungeonliste: jede Tuer der Welt, nach Stufe ──
    //
    // Der Gegenentwurf zur Kategorie "Inhalte": die zeigt, was hier steht, diese
    // zeigt, was es GIBT. Deshalb kommt sie aus den Sheets (DutyEntranceService)
    // und nicht aus der Objekttabelle, und deshalb ist die Reihenfolge die Stufe
    // und nicht die Entfernung - der User will wissen, was als naechstes dran
    // ist, nicht was zufaellig in der Naehe liegt (Wunsch 2026-08-19).
    private void CycleWorldDuty(int direction, IGameObject player)
    {
        var entries = _dutyEntrances.GetReachableSorted();
        if (entries.Count == 0)
        {
            SelectedDutyEntrance = null;
            _tolk.SpeakInterrupt(AccessibilityStrings.NoWorldDuties);
            return;
        }

        var count = entries.Count;
        _cycleIndex = BrowserTargetSelection.NextIndex(_cycleIndex, direction, count);
        var entry = entries[_cycleIndex];
        SelectedDutyEntrance = entry;

        // Name, Art und Stufe in genau der Form, die die Kategorie "Inhalte"
        // schon spricht - dieselbe Sache darf nicht zweimal anders klingen.
        var text = AccessibilityStrings.DutyEntrance(entry.Name, entry.ContentType, entry.Level, entry.TypeName);

        // Die Sperre steht frueh im Satz: sie entscheidet, ob der Rest den
        // Spieler ueberhaupt interessiert.
        if (_dutyEntrances.IsUnlocked(entry.ContentId) == false)
            text += ", " + AccessibilityStrings.DutyLocked;

        if (entry.TerritoryTypeId == _clientState.TerritoryType)
        {
            AimAt(player, entry.Position);
            text += $", {FormatDistance(Vector3.Distance(player.Position, entry.Position))}, " +
                    $"{CalculateDirection(player, entry.Position)}.";
        }
        else
        {
            // Andere Zone: erst wohin, dann ueber welchen Uebergang - genau wie
            // bei Quest- und Jagdzielen, denn es ist dieselbe Frage.
            var zone = string.IsNullOrEmpty(entry.ZoneName)
                ? AccessibilityStrings.InAnotherArea
                : AccessibilityStrings.InArea(entry.ZoneName);
            text += ", " + zone;

            var hop = _places.FindFirstHopToMap(entry.MapId, out var hops);
            if (hop != null)
            {
                text += AccessibilityStrings.RouteViaHop(
                    hop.Name,
                    FormatDistance(Distance2D(player.Position, hop.Position)),
                    CalculateDirection(player, hop.Position),
                    hops - 1);
                text += AccessibilityStrings.NumpadWalksToTransition;
            }
            else
            {
                // Kein Uebergang dorthin: das ist eine Auskunft und wird gesagt.
                // Zu schweigen hiesse, den Spieler eine Taste druecken zu lassen,
                // die nichts tun kann.
                text += ", " + AccessibilityStrings.DutyNoWalkingRoute;
            }
        }

        text += $" {AccessibilityStrings.Counter(_cycleIndex + 1, count)}.";
        _log.Info($"[Inhalte] Auswahl: {text}");
        _tolk.SpeakInterrupt(text);
    }

    // ── Dungeon: die Stationen des Wegs, in Laufreihenfolge ──
    //
    // DIE EINZIGE KATEGORIE OHNE ENTFERNUNGSSORTIERUNG, und das ist ihr Zweck.
    // Ueberall sonst ist "das Naechste" die beste Antwort, weil der Spieler
    // waehlt, wohin er will. Hier waehlt er es nicht - der Dungeon gibt die
    // Reihenfolge vor, und eine nach Naehe sortierte Liste zerstoert genau die
    // Auskunft, wegen der es die Kategorie gibt (Wunsch 2026-08-29: "so das man
    // sie nach der reie ablaufen kann").
    private void CycleDungeonStep(int direction, IGameObject player)
    {
        var steps = _dungeonRoute.GetStepsForCurrentZone();
        if (steps.Count == 0)
        {
            SelectedDungeonStep = null;
            _tolk.SpeakInterrupt(AccessibilityStrings.NoDungeonRoute);
            return;
        }

        var count = steps.Count;

        // DER EINSTIEG IST DIE NAECHSTE STATION, NICHT DIE ERSTE. Wer auf halber
        // Strecke steht und die Kategorie oeffnet, will dort weitermachen, wo er
        // ist - sonst blaettert er sich jedes Mal durch den halben Dungeon, den
        // er schon hinter sich hat. Ab dem zweiten Druck laeuft die Liste dann
        // stur der Reihe nach, weil nur das eine Reihenfolge ist.
        _cycleIndex = _cycleIndex < 0
            ? NextDungeonStepIndex(steps, player)
            : BrowserTargetSelection.NextIndex(_cycleIndex, direction, count);

        var step = steps[_cycleIndex];
        SelectedDungeonStep = step;
        AimAt(player, step.Position);

        var text = AccessibilityStrings.DungeonStepEntry(
            step.Number,
            count,
            AccessibilityStrings.DungeonStepKindWord(step.Kind),
            step.Name,
            FormatDistance(Vector3.Distance(player.Position, step.Position)),
            CalculateDirection(player, step.Position));

        // Das Ende wird gesagt, weil es eine Auskunft ist: der Weg hoert hier
        // auf, es kommt nichts mehr. Ein stilles Umbrechen auf Station 1 waere
        // dieselbe Ansage wie ein weiterer Schritt.
        if (step.Number == count) text += " " + AccessibilityStrings.DungeonRouteEnd;

        _log.Info($"[Dungeon] Auswahl: {text}");
        _tolk.SpeakInterrupt(text);
    }

    /// <summary>
    /// Bei welcher Station der Browser einsteigt: der naechstgelegenen.
    ///
    /// <para>
    /// WARUM DIE NAECHSTGELEGENE UND NICHT "DIE ERSTE NOCH NICHT BESUCHTE": das
    /// Plugin sieht den Fortschritt des Dungeons nicht. Es weiss nicht, welcher
    /// Boss gefallen ist. Was es sieht, ist wo der Spieler STEHT, und in einem
    /// Dungeon, der linear durchlaufen wird, ist die naechste Station zugleich
    /// die, an der er gerade arbeitet. Das ist eine Naeherung und sie steht hier,
    /// damit sie beim ersten Fehlgriff nicht gesucht werden muss.
    /// </para>
    ///
    /// <para>
    /// DIE HOEHE ZAEHLT VOLL MIT, anders als bei den Kartenmarkern: Dungeons sind
    /// gestapelt. Zwei Stationen koennen auf der Karte uebereinander liegen und
    /// dreissig Meter Treppe auseinander - eine 2D-Naehe waehlte dort die falsche.
    /// </para>
    /// </summary>
    private static int NextDungeonStepIndex(IReadOnlyList<DungeonStep> steps, IGameObject player)
    {
        var best = 0;
        var bestDistance = float.MaxValue;

        for (var i = 0; i < steps.Count; i++)
        {
            var distance = Vector3.Distance(player.Position, steps[i].Position);
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            best = i;
        }

        return best;
    }

    /// <summary>
    /// Quest objectives, nearest first. In-zone markers come first, sorted by
    /// straight-line distance. Cross-zone markers follow, sorted by the walking
    /// distance to the transition that leads there (that is what a blind player
    /// actually walks to, so "nearest" stays meaningful across zones).
    /// <paramref name="unaccepted"/> switches to acceptable-quest markers.
    /// </summary>
    private List<QuestDestination> GetQuestDestinations(bool unaccepted)
    {
        var player = _objectTable.LocalPlayer;
        if (player == null) return new List<QuestDestination>();

        var source = unaccepted
            ? _questMarkers.GetUnacceptedDestinations()
            : _questMarkers.GetDestinations();

        // Level is the primary order within a zone (user request 2026-07-18):
        // it answers "which of these can I actually do next?", which distance
        // never did. Reachability still wins over it - a level-appropriate quest
        // three zones away is not the next thing to walk to. Unknown levels (0)
        // sort last so they never masquerade as level 1.
        var ordered = source
            .OrderByDescending(d => d.InCurrentZone)
            .ThenBy(d => d.Level == 0 ? int.MaxValue : d.Level)
            .ThenBy(d => EffectiveWalkDistance(player.Position, d))
            .ThenBy(d => d.QuestName, StringComparer.Ordinal);

        // Cross-zone markers of the SAME quest all funnel to the same transition,
        // so they announce an identical long routing sentence ("1 von 3 ... 2 von
        // 3", all the same; log 2026-07-12). Collapse them to one entry per
        // (quest, target map) - the nearest survives thanks to the sort. In-zone
        // markers stay separate: each is a distinct, individually reachable spot.
        var result = new List<QuestDestination>();
        var seenAway = new HashSet<(string, uint)>();
        foreach (var d in ordered)
        {
            if (!d.InCurrentZone && !seenAway.Add((d.QuestName, d.MapId))) continue;
            result.Add(d);
        }
        return result;
    }

    /// <summary>
    /// Distance used to rank a quest marker: the straight-line distance for
    /// in-zone markers, or the distance to the first transition on the route
    /// for cross-zone markers (float.MaxValue when no route is found, so
    /// unreachable ones sort last).
    /// </summary>
    private float EffectiveWalkDistance(Vector3 playerPos, QuestDestination dest)
    {
        if (dest.InCurrentZone)
            return Vector3.Distance(playerPos, dest.Position);

        var hop = _places.FindFirstHopToMap(dest.MapId, out _);
        return hop != null ? Distance2D(playerPos, hop.Position) : float.MaxValue;
    }

    private static bool IsAetherytePlace(PlaceDestination p) =>
        p.TypeLabel is "Ätheryt" or "Aethernet";

    /// <summary>How far the real object may sit from its map marker and still
    /// count as the same thing. Map marker coordinates come from map PIXELS, so
    /// they are a few metres coarse; 15 m absorbs that without reaching the next
    /// aethernet shard, which never stands that close to its aetheryte.</summary>
    private const float MarkerObjectMatchRange = 15f;

    /// <summary>
    /// The loaded crystal behind this map icon, or null. The icon and the
    /// crystal are not the same point. See <see cref="PlaceDestination.WalkSeed"/>.
    /// </summary>
    public Vector3? LoadedAetherytePosition(PlaceDestination place)
        => MatchAetheryteObject(place)?.Position;

    /// <summary>Nearest loaded aetheryte within <see cref="MarkerObjectMatchRange"/>
    /// of the marker, or null when the crystal is not streamed in.</summary>
    private Dalamud.Game.ClientState.Objects.Types.IGameObject? MatchAetheryteObject(PlaceDestination place)
    {
        if (!IsAetherytePlace(place)) return null;

        return _objectTable
            .Where(o => o.ObjectKind == ObjectKind.Aetheryte)
            .Select(o => (Obj: o, Gap: Distance2D(o.Position, place.Position)))
            .Where(x => x.Gap <= MarkerObjectMatchRange)
            .OrderBy(x => x.Gap)
            .Select(x => x.Obj)
            .FirstOrDefault();
    }

    /// <summary>
    /// Targets the actual game object behind a map marker, when the game has it
    /// loaded. The marker categories browse map DATA - there is no object in
    /// them - so standing at an aetheryte left the player unable to use it
    /// (user report 2026-08-07: "konnte auch hinlaufen aber er wird nicht
    /// markiert so das ich in nutzen kann"). Interacting needs a target, and the
    /// object is in the table once we are close enough for it to be streamed in.
    ///
    /// Silent when nothing is found: browsing a list of aetherytes across the
    /// whole zone would otherwise comment on every distant one. Returns true
    /// only when the game accepted the target - it can refuse (see CycleObject).
    /// </summary>
    private bool TryTargetMarkerObject(PlaceDestination place)
    {
        var match = MatchAetheryteObject(place);
        if (match == null) return false;

        var accepted = TargetFromBrowser(match);
        _log.Info($"[Orte] Objekt zum Marker '{place.Name}': id={match.GameObjectId:X}, " +
                  $"{Distance2D(match.Position, place.Position):F1} m vom Marker, anvisiert={accepted}");
        return accepted;
    }

    /// <summary>
    /// Aims the game at the object behind the current browser selection, as soon
    /// as the game has it loaded.
    ///
    /// Three categories steer by POSITION and never set a game target of their
    /// own: "Sammelpunkte" (sheet data, see <see cref="CycleGatheringDestination"/>),
    /// the quest goals (map markers) and the dungeon stations (path files). The
    /// player walks to the spot, and the target the interact key then uses is
    /// whatever the game finds nearest - at a cluster a neighbouring node, at a
    /// quest goal the enemy standing closer (user report 2026-09-11: pressing 0
    /// at a chosen spot aimed at the other mine, the enemy instead of the quest
    /// NPC, the wrong lever).
    ///
    /// Runs every frame, but only ADOPTS a target, and only once per arrival: it
    /// does not reach for its own aim again and again, which would fight the
    /// player the moment they deliberately pick a different node.
    ///
    /// In combat a target with a will of its own wins - there the player is
    /// fighting, and a browse selection from seconds ago is not her intent any
    /// more. Out of combat the selection wins instead: at a gather spot the
    /// enemy or NPC in the target window is the game's own pick from the Confirm
    /// key, and refusing to touch it left the player aimed at the wrong thing
    /// until she pressed Escape (msg 9198). See <see cref="IsInCombat"/>.
    /// </summary>
    private void PollAimAtSelection()
    {
        var candidate = ResolveSelectionObject();
        if (candidate == null)
        {
            // Out of reach or not streamed in yet. The latch goes with it: come
            // back later and the aim happens again.
            _aimedAtId = 0;
            return;
        }

        var current = _targetManager.Target;
        if (current != null && current.GameObjectId == candidate.GameObjectId)
        {
            _aimedAtId = candidate.GameObjectId;
            return;
        }

        if (_aimedAtId == candidate.GameObjectId) return;
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (now < _nextSelectionAimTick) return;
        _nextSelectionAimTick = now + System.Diagnostics.Stopwatch.Frequency / 4;

        // Whatever the player picked themselves stays picked - but only while it
        // matters. Out of combat the browser selection IS the player's pick: the
        // target sitting there came from the game, not from her. Measured
        // 2026-09-12 (msg 9198): at a chosen gather spot the Confirm key handed
        // her the nearest enemy or NPC, this rule read that as "something with a
        // will of its own", the mod stayed quiet - and the aim only happened
        // after Escape cleared the target again. In combat that enemy or NPC
        // target really is hers, so it stays untouched.
        if (current != null && !IsWorldProp(current) && IsInCombat()) return;

        var accepted = TargetFromBrowser(candidate);
        _aimedAtId = accepted ? candidate.GameObjectId : 0;
        _log.Info($"[Nav] Ziel zur Auswahl: id={candidate.GameObjectId:X} " +
                  $"({candidate.Name.TextValue}), anvisiert={accepted}");
        // Only when the game took it: a refused target is not something the
        // player can act on, and saying so would just be noise on the way.
        if (accepted)
            _tolk.Speak(AccessibilityStrings.AimedAt(
                candidate.ObjectKind == ObjectKind.GatheringPoint
                    ? DescribeGatheringPoint(candidate)
                    : _objectNames.Describe(candidate)));
    }

    /// <summary>
    /// The object the current browser selection stands for, or null while it has
    /// none: a spot whose node is not loaded, a quest marker that only names an
    /// area (<c>TargetBaseId</c> 0), a dungeon station that is nothing to
    /// interact with (waypoint, boss arena, jump).
    /// </summary>
    private IGameObject? ResolveSelectionObject()
    {
        // Retain the exact live browser pick; do not substitute a nearby enemy
        // or another nest with the same name.
        if (SelectedObjectDestination is { } selected)
            return BrowserTargetSelection.FindExact(_objectTable, selected.ObjectId);

        // Sammelstelle: exakt ueber die Basis-Id des Knotens plus Naehe - eine
        // Basis-Id deckt einen kleinen Schwarm einzelner Knoten ab.
        if (_selectedGatherSpot is { } spot)
        {
            var gpSheet = _data.GetExcelSheet<LuminaGatheringPoint>();
            if (gpSheet == null) return null;
            return NearestObject(spot.Position, GatherSpotMatchRange,
                obj => obj.ObjectKind == ObjectKind.GatheringPoint
                       && gpSheet.TryGetRow(obj.BaseId, out var gp)
                       && gp.GatheringPointBase.RowId == spot.BaseId,
                // Ein abgebauter Platz derselben Basis darf den nutzbaren Knoten
                // nicht verdecken (gemessen 2026-08-09: nur lebende Knoten sind
                // zielbar).
                prefer: o => o.IsTargetable);
        }

        // Dungeon-Station: die Wege-Dateien tragen eine Position, kein Objekt.
        // Der aufgezeichnete Punkt IST der Hebel bzw. die Truhe; naeher als der
        // naechste Hebel im selben Raum kommt man an die Zuordnung nicht heran.
        if (SelectedDungeonStep is { } step)
        {
            var kind = step.Kind switch
            {
                DungeonStepKind.Interact  => ObjectKind.EventObj,
                DungeonStepKind.Treasure  => ObjectKind.Treasure,
                _                         => (ObjectKind?)null,
            };
            if (kind == null) return null;
            return NearestObject(step.Position, DungeonStepMatchRange,
                obj => obj.ObjectKind == kind.Value,
                prefer: o => o.IsTargetable);
        }

        // Quest-Ziel: ueber den Spiel-Link Marker -> Level.Object (TargetBaseId),
        // eingegrenzt auf die Objektart, die Level.Type nennt.
        if (SelectedQuestDestination is { InCurrentZone: true, TargetBaseId: > 0 } dest)
        {
            var expected = ExpectedObjectKind(dest.TargetLevelType);
            return NearestObject(dest.Position, MarkerObjectMatchRange,
                obj => obj.BaseId == dest.TargetBaseId
                       && (expected == null || obj.ObjectKind == expected.Value),
                prefer: o => o.IsTargetable);
        }

        return null;
    }

    /// <summary>Level sheet Type -> the ObjectTable kind carrying it. Only the
    /// three types a quest marker can point at (docs/game-api.md, "Level.Type"):
    /// 8 = ENpcBase, 9 = BNpcBase, 45 = EObj. Anything else returns null and the
    /// search stays kind-agnostic: a wider match on a verified BaseId is still
    /// better than excluding the right object by a guessed kind.</summary>
    private static ObjectKind? ExpectedObjectKind(byte levelType) => levelType switch
    {
        8  => ObjectKind.EventNpc,
        9  => ObjectKind.BattleNpc,
        45 => ObjectKind.EventObj,
        _  => null,
    };

    /// <summary>
    /// Nearest object matching <paramref name="match"/> within
    /// <paramref name="range"/> of a point, or null.
    ///
    /// <paramref name="prefer"/> breaks ties between candidates that are all
    /// matches: one that satisfies it beats one that does not, whatever the
    /// distance. Distance is 2D for the same reason as at the map markers - the
    /// sheet's Y is not the object's.
    /// </summary>
    private IGameObject? NearestObject(Vector3 position, float range,
        Func<IGameObject, bool> match, Func<IGameObject, bool>? prefer = null)
    {
        IGameObject? best = null;
        var bestGap = range;
        var bestPreferred = false;

        foreach (var obj in _objectTable)
        {
            if (obj == null || !match(obj)) continue;

            var gap = Distance2D(obj.Position, position);
            if (gap > bestGap) continue;

            var preferred = prefer?.Invoke(obj) ?? false;
            if (best != null && (preferred != bestPreferred ? !preferred : gap >= bestGap))
                continue;

            best = obj;
            bestGap = gap;
            bestPreferred = preferred;
        }

        return best;
    }

    /// <summary>World props with no will of their own - the things a selection
    /// can point at. NPCs, enemies and players are deliberately not among them:
    /// targeting those is the player's decision.</summary>
    /// <summary>
    /// Whether the player is in combat, read from her own status flags - the
    /// same field <c>CombatService</c> uses. Decides whether a target with a
    /// will of its own outranks the browser selection (see
    /// <see cref="PollAimAtSelection"/>).
    /// </summary>
    private bool IsInCombat()
        => _objectTable.LocalPlayer is { } me
           && (me.StatusFlags & StatusFlags.InCombat) != 0;

    private static bool IsWorldProp(IGameObject obj) => obj.ObjectKind
        is ObjectKind.GatheringPoint
        or ObjectKind.EventObj
        or ObjectKind.Treasure
        or ObjectKind.HousingEventObject;

    /// <summary>
    /// Targets an object ON BEHALF of the browser and reports whether the game
    /// accepted it (it can refuse - see CycleObject).
    ///
    /// The id is flagged as our own first: without that the target watcher in
    /// <see cref="Update"/> would read the change as "the player targeted
    /// something else" and drop the very browser selection this targeting came
    /// from.
    /// </summary>
    public bool TargetFromBrowser(IGameObject obj)
    {
        _ownSelectionId = BrowserTargetSelection.Select(_targetManager, obj) ? obj.GameObjectId : 0;
        if (_objectTable.LocalPlayer is { } player)
            AimAt(player, obj.Position);
        return (_targetManager.Target?.GameObjectId ?? 0) == obj.GameObjectId;
    }

    /// <summary>
    /// Turns character and camera toward a point that was just chosen.
    /// A position of zero is an empty sheet slot, not a place to look.
    /// </summary>
    private void AimAt(IGameObject player, Vector3 point)
    {
        if (point == Vector3.Zero) return;
        FacingService.FaceTowards(player, point);
    }

    public bool HasWorldObjectConfirmSelection()
    {
        // A fresh explicit prop choice owns Confirm even in combat or after a
        // rejected target set. Letting generic Confirm through could attack the
        // enemy still left in the target window instead of the chosen nest.
        if (SelectedObjectDestination?.Kind is ObjectKind.EventObj or ObjectKind.Treasure
            or ObjectKind.GatheringPoint or ObjectKind.Aetheryte) return true;
        if (IsInCombat() && _targetManager.Target is { } combatTarget
            && !BrowserTargetSelection.IsWorldObject(combatTarget)) return false;
        var candidate = ResolveSelectionObject() ?? _targetManager.Target ?? _targetManager.SoftTarget;
        return BrowserTargetSelection.IsWorldObject(candidate)
            || !IsInCombat() && (SelectedQuestDestination is { TargetLevelType: 45 }
                || _selectedGatherSpot != null);
    }

    public unsafe void ConfirmSelectedWorldObject()
    {
        var candidate = ResolveSelectionObject() ?? _targetManager.Target ?? _targetManager.SoftTarget;
        // Missing explicit selections cannot fall back to the game's target.
        if (SelectedObjectDestination is { } selected)
            candidate = BrowserTargetSelection.FindExact(_objectTable, selected.ObjectId);
        else if (SelectedQuestDestination is { TargetLevelType: 45 } || _selectedGatherSpot != null)
            candidate = ResolveSelectionObject();
        var system = FFXIVClientStructs.FFXIV.Client.Game.Control.TargetSystem.Instance();
        var hardBefore = _targetManager.Target?.GameObjectId ?? 0;
        // The sight check uses where the camera looks, not where the path stopped.
        // Turn first, from wherever the player is standing.
        if (candidate != null && _objectTable.LocalPlayer is { } me)
            FacingService.FaceTowards(me, candidate.Position);
        var inView = system != null && candidate != null
            ? system->IsObjectInViewRange((CSGameObject*)candidate.Address)
            : false;
        var request = system != null && candidate != null
            ? BrowserTargetSelection.ConfirmWorldObject(_targetManager, candidate,
                obj => system->InteractWithObject((CSGameObject*)obj.Address, checkLineOfSight: true))
            : default;
        var hardAfter = _targetManager.Target?.GameObjectId ?? 0;
        var distance = candidate != null && _objectTable.LocalPlayer is { } player
            ? Vector3.Distance(player.Position, candidate.Position) : float.NaN;
        _log.Info($"[Nav] World-object Confirm: object={candidate?.GameObjectId ?? 0:X}, " +
                  $"kind={candidate?.ObjectKind}, targetable={candidate?.IsTargetable}, distance={distance:F1}, " +
                  $"targetAccepted={request.TargetAccepted}, interactionRequested={request.Requested}, " +
                  $"inView={inView}, nativeResult={request.NativeResult:X}, hardBefore={hardBefore:X}, hardAfter={hardAfter:X}");
        if (request.Requested)
        {
            if (hardAfter == candidate!.GameObjectId) _ownSelectionId = hardAfter;
            return;
        }
        var name = SelectedObjectDestination?.Name ?? SelectedQuestDestination?.QuestName
            ?? (candidate == null ? CurrentCategoryLabel : _objectNames.Describe(candidate));
        _tolk.SpeakInterrupt(candidate == null
            ? AccessibilityStrings.SelectedObjectMissing(name)
            : !candidate.IsTargetable
                ? AccessibilityStrings.SelectedObjectUnavailable(name)
                : AccessibilityStrings.WorldObjectInteractionUnavailable);
    }

    /// <summary>
    /// Whether a category is worth offering right now. Only the gathering
    /// category is conditional: as a fighting class it is dead weight in the
    /// rotation (user request 2026-07-19 - "soll sie nur sichtbar sein wenn die
    /// klasse auf minenarbeiter steht").
    ///
    /// It stays available while a gathering class is active EVEN IF nothing is
    /// in range - otherwise a miner could not check "is there anything here?",
    /// and an empty answer is a real answer. Nodes in range also keep it
    /// available regardless of class, so the filter can never hide something
    /// that actually exists.
    /// </summary>
    private bool IsCategoryAvailable(int index)
    {
        // Fishing spots are static per zone: show the category only where the
        // zone actually has any (no clutter in waterless zones), regardless of
        // the active class - a blind player wants to find the water BEFORE
        // switching to fisher, just like aetherytes are always shown.
        if (Categories[index].Cat == NavCategory.FishingSpots)
            return _fishing.GetSpotsInCurrentZone().Count > 0;

        // Freibriefe only where the game actually reports leve markers (a giver
        // NPC nearby or an accepted leve) - no empty "0 Freibriefe" in zones
        // without any. An empty answer inside the category is still a real
        // answer once it IS offered, exactly like the gathering category.
        //
        // A running leve also keeps the category available on its own: its
        // enemies are in it, and they must never become unreachable just because
        // the marker list happens to be empty at that moment.
        //
        // Accepted-but-not-running (QuestManager.LeveQuests) likewise: after a
        // failed leve the map markers clear while the leve stays held (log
        // 2026-09-21 Angenommen 661, 0 Marker) — without this check the
        // category vanished entirely.
        if (Categories[index].Cat == NavCategory.Levequests)
            return _questMarkers.GetLevequestDestinations().Count > 0
                || _leveEnemies.GetRunningLeve() != null
                || _leveEnemies.HasAcceptedLeve();

        // FATEs only where the zone actually has an active/preparing one - no
        // empty "0 FATEs" category in zones without any (same rule as fishing
        // spots and leves).
        if (Categories[index].Cat == NavCategory.Fates)
            return _fates.GetActiveFates().Count > 0;

        // Events nur, solange das Spiel ein Festival eingeschaltet hat und dazu
        // ein Startquest mit Ort existiert. Abgelaufene Festivals fallen aus
        // GameMain.ActiveFestivals und damit aus der Liste.
        if (Categories[index].Cat == NavCategory.EventAreas)
            return _eventAreas.Count > 0;

        // Jagdziele nur, solange der Rang noch etwas verlangt: Klassen ohne
        // Jagdtagebuch (Handwerker, Jobs nach ARR) und ein fertig gejagter Rang
        // liefern beide eine leere Liste, und eine leere Kategorie ist im
        // Durchblättern nur ein Tastendruck Rauschen (Regel wie oben).
        if (Categories[index].Cat == NavCategory.HuntingTargets)
            return _huntingLog.GetOpenTargets().Count > 0;

        // Dieselbe Regel fuer das Tagebuch der Staatlichen Gesellschaft. Es
        // faellt zusaetzlich weg, solange der Spieler keiner Gesellschaft
        // angehoert - das ist bis zur Stufe-20-Story jeder Charakter, und eine
        // Kategorie, die er noch gar nicht haben KANN, ist reines Rauschen.
        if (Categories[index].Cat == NavCategory.GrandCompanyHunt)
            return _huntingLog.GetOpenGrandCompanyTargets().Count > 0;

        // Blaumagie NUR, solange der Spieler auch Blaumagier SPIELT - und nur
        // solange ihm ueberhaupt Zauber fehlen.
        //
        // Die Klassenpruefung ist die wichtigere der beiden. Ohne sie bekaeme
        // jeder Spieler eine Kategorie mit 124 Eintraegen, denn wer den Job
        // nicht hat, hat auch keinen Zauber freigeschaltet - alles gilt dann als
        // "fehlt". Und sie fragt die AKTIVE Klasse, nicht den Besitz des Jobs:
        // Blaumagie-Zauber lernt man nur, waehrend man Blaumagier ist, also ist
        // die Liste fuer einen Weissmagier auch dann Rauschen, wenn er den Job
        // irgendwo liegen hat. Gleiche Regel wie bei Angelplaetzen und
        // Jagdzielen: eine Kategorie, die gerade nichts beantworten kann, ist im
        // Durchblaettern nur ein Tastendruck Rauschen.
        if (Categories[index].Cat == NavCategory.BlueMagic)
            return IsBlueMageActive() && _aozSources.GetMissing().Count > 0;

        // Bestien nur bei aktivem Bestienbändiger und solange Einträge fehlen.
        // Ohne Job-Filter gälte alles als „fehlt“ — Rauschen wie bei Blaumagie.
        if (Categories[index].Cat == NavCategory.Beastmaster)
            return IsBeastmasterActive() && _xbmSources.GetMissingInBookOrder().Count > 0;

        // Dungeon nur, wo fuer diese Zone ueberhaupt ein Weg hinterlegt ist. Das
        // ist die grosse Mehrheit der Zonen NICHT - in der offenen Welt waere die
        // Kategorie sonst in jedem Durchblaettern ein Tastendruck Rauschen, und
        // zwar einer, der nie etwas antworten kann (Regel wie bei Angelplaetzen).
        if (Categories[index].Cat == NavCategory.DungeonRoute)
            return _dungeonRoute.GetStepsForCurrentZone().Count > 0;

        // Sammelpunkte (V6.00): NUR sichtbar, solange Minenarbeiter/Botaniker
        // aktiv ist - Angler ist hier bewusst aussen vor (siehe GatheringService,
        // Angelplaetze bleiben ihre eigene, zonenlokale Kategorie). Verschaerfung
        // gegenueber der alten Objekttabellen-Regel unten (die auch bei Kaempfern
        // zeigte, sofern ein Knoten geladen war): der User wollte die Kategorie
        // fuer Nicht-Sammler ganz weg, nicht nur leer.
        if (Categories[index].Cat == NavCategory.GatheringNodes)
            return IsGatheringSpotClass() && _gathering.GetSpotsAcrossZones().Count > 0;

        // Windäther nur, wenn das Spiel das Menü Windätherquellen freigegeben hat.
        // Die leere Liste bleibt danach stehen. Gesperrt wird sie nur übersprungen.
        if (Categories[index].Cat == NavCategory.AetherCurrents)
            return IsAetherMenuUnlocked();

        var kinds = Categories[index].Kinds;
        if (kinds == null || !kinds.Contains(ObjectKind.GatheringPoint)) return true;
        return IsGatheringClass() || GetObjectsOfKinds(kinds).Count > 0;
    }

    // MainCommand row 67 on the installed sheets, 2026-10-17: German
    // "Windätherquellen", English "Aether Currents", category 4 (Travel).
    private const uint AetherCurrentMainCommand = 67;

    // Last answer from IsMainCommandUnlocked, so the log writes one line per change.
    private bool? _aetherMenuUnlocked;
    private bool _aetherMenuFailed;

    /// <summary>
    /// True only after the game has unlocked the Aether Currents main-menu command.
    /// A missing module or a failed call hides the category. The answer is logged
    /// when it changes. A failed call is logged once.
    /// </summary>
    private unsafe bool IsAetherMenuUnlocked()
    {
        if (_aetherMenuFailed) return false;
        try
        {
            var ui = UIModule.Instance();
            if (ui == null)
            {
                NoteAetherMenu(null);
                return false;
            }

            var unlocked = ui->IsMainCommandUnlocked(AetherCurrentMainCommand);
            NoteAetherMenu(unlocked);
            return unlocked;
        }
        catch (Exception ex)
        {
            _aetherMenuFailed = true;
            _log.Warning(ex, "[Aether] IsMainCommandUnlocked fehlgeschlagen. Kategorie bleibt verborgen.");
            return false;
        }
    }

    private void NoteAetherMenu(bool? unlocked)
    {
        if (_aetherMenuUnlocked == unlocked) return;
        _aetherMenuUnlocked = unlocked;
        if (unlocked == null)
        {
            _log.Info($"[Aether] Hauptkommando {AetherCurrentMainCommand} nicht lesbar. Kategorie verborgen.");
            return;
        }

        _log.Info($"[Aether] Hauptkommando {AetherCurrentMainCommand} freigeschaltet={(unlocked.Value ? "ja" : "nein")} " +
                  $"-> Kategorie {(unlocked.Value ? "sichtbar" : "verborgen")}.");
    }

    // Last class the check logged, so the probe writes one line per change.
    private uint _lastLoggedClassJob = uint.MaxValue;

    /// <summary>
    /// True while the player is on a gathering class (miner, botanist, fisher).
    ///
    /// ASSUMPTION, marked as such: ClassJob.DohDolJobIndex (sbyte @106,
    /// ilspycmd-verified to EXIST) is >= 0 for the Hand/Land classes and
    /// negative otherwise. The actual VALUES live in game data that cannot be
    /// read offline, so the class name, its abbreviation and both index fields
    /// are logged on every class change - the first in-game test settles it.
    /// If the assumption is wrong, nothing breaks silently: the category also
    /// stays available whenever nodes are in range.
    /// </summary>
    private bool IsGatheringClass()
    {
        var player = _objectTable.LocalPlayer;
        if (player == null) return false;

        var job = player.ClassJob.ValueNullable;
        if (job == null) return false;

        var isGatherer = job.Value.DohDolJobIndex >= 0 && job.Value.BattleClassIndex < 0;

        if (player.ClassJob.RowId != _lastLoggedClassJob)
        {
            _lastLoggedClassJob = player.ClassJob.RowId;
            _log.Info($"[Gather] Klasse: '{job.Value.Name.ExtractText()}' " +
                      $"({job.Value.Abbreviation.ExtractText()}, RowId={player.ClassJob.RowId}) " +
                      $"DohDolJobIndex={job.Value.DohDolJobIndex} " +
                      $"BattleClassIndex={job.Value.BattleClassIndex} " +
                      $"-> Sammler={isGatherer}");
        }

        return isGatherer;
    }

    /// <summary>
    /// True only for Miner/Botanist - the two classes GatheringService actually
    /// has node data for (mining/quarrying/logging/harvesting). Deliberately
    /// narrower than <see cref="IsGatheringClass"/> (which also covers Fisher):
    /// the Sammelpunkte category is class-specific per the user's V6.00
    /// request, and Fisher's spots are its own, separate FishingSpots category.
    /// </summary>
    private bool IsGatheringSpotClass()
    {
        var job = _objectTable.LocalPlayer?.ClassJob.RowId;
        return job is GatheringService.JobMiner or GatheringService.JobBotanist;
    }

    /// <summary>
    /// Ob der Spieler GERADE Blaumagier ist.
    ///
    /// <para>
    /// Die Klassen-Id kommt aus den Sheets (siehe
    /// <see cref="AozSpellSourceService.BlueMageJobId"/>), nicht als Zahl im
    /// Code. Gibt sie 0 zurueck, weil die Ableitung nicht eindeutig war, bleibt
    /// die Kategorie verborgen - lieber nichts anbieten als das Falsche.
    /// </para>
    /// </summary>
    private bool IsBlueMageActive()
    {
        var job = _aozSources.BlueMageJobId;
        if (job == 0) return false;

        var player = _objectTable.LocalPlayer;
        if (player == null) return false;

        var isBlue = player.ClassJob.RowId == job;
        if (player.ClassJob.RowId != _lastLoggedBlueMageJob)
        {
            _lastLoggedBlueMageJob = player.ClassJob.RowId;
            _log.Info($"[AozZiel] Klasse {player.ClassJob.RowId} " +
                      $"('{player.ClassJob.ValueNullable?.Name.ExtractText()}') " +
                      $"gegen Blaumagier {job} -> Kategorie {(isBlue ? "sichtbar" : "verborgen")}.");
        }
        return isBlue;
    }

    // Zuletzt geloggte Klasse, damit die Zeile oben einmal pro Wechsel kommt und
    // nicht in jedem Frame (gleiche Bauart wie _lastLoggedClassJob daneben).
    private uint _lastLoggedBlueMageJob = uint.MaxValue;

    /// <summary>
    /// True, wenn der Spieler gerade Bestienbändiger spielt. Job-Id aus dem
    /// ClassJob-Sheet (Abkürzung BST), nicht hartcodiert.
    /// </summary>
    private bool IsBeastmasterActive()
    {
        var job = _xbmSources.BeastmasterJobId;
        if (job == 0) return false;

        var player = _objectTable.LocalPlayer;
        if (player == null) return false;

        var isBst = player.ClassJob.RowId == job;
        if (player.ClassJob.RowId != _lastLoggedBeastJob)
        {
            _lastLoggedBeastJob = player.ClassJob.RowId;
            _log.Info($"[XbmZiel] Klasse {player.ClassJob.RowId} " +
                      $"('{player.ClassJob.ValueNullable?.Name.ExtractText()}') " +
                      $"gegen Bestienbändiger {job} -> Kategorie {(isBst ? "sichtbar" : "verborgen")}.");
        }
        return isBst;
    }

    private uint _lastLoggedBeastJob = uint.MaxValue;

    /// <summary>Objects of the given kinds within browse range, distance-sorted.</summary>
    private List<IGameObject> GetObjectsOfKinds(ObjectKind[] kinds)
    {
        var player = _objectTable.LocalPlayer;
        if (player == null) return new List<IGameObject>();

        var inRange = _objectTable
            .Where(o => o.GameObjectId != player.GameObjectId
                        && kinds.Contains(o.ObjectKind)
                        && Vector3.Distance(player.Position, o.Position) <= CycleRange)
            .OrderBy(o => Vector3.Distance(player.Position, o.Position))
            .ToList();

        TrackGatheringAvailability(inRange, player);

        var listed = inRange.Where(IsWorthBrowsing).ToList();

        // One line per key press, and only when something was actually dropped:
        // it shows in the log how much the filter takes off the list: nameless
        // extras, emptied chests, and currently unavailable gathering/quest
        // props (see IsWorthBrowsing).
        if (listed.Count != inRange.Count)
            _log.Info($"[Nav] Browser: {listed.Count} von {inRange.Count} Objekten " +
                      $"({inRange.Count - listed.Count} nicht nutzbar ausgeblendet).");

        return listed;
    }

    /// <summary>
    /// Whether an object belongs in the browser list at all.
    ///
    /// The rule is about NAMES, and it has to be asked per OBJECT. It used to be
    /// asked per CATEGORY: gathering nodes have no name of their own, so the
    /// check was skipped whenever the category contained them - and the "Alles"
    /// category contains them, which switched the filter off for everything in
    /// it. That is why the log showed bare announcements like ", Objekt, 24
    /// Meter, 7 von 68" (user report + log 2026-08-08 00:40): dozens of scenery
    /// extras were padding the list with entries the player cannot identify.
    ///
    /// What stays:
    ///  - gathering nodes the game lets you TARGET (their type and level ARE the
    ///    description, see DescribeGatheringPoint),
    ///  - targetable event props, including quest objects,
    ///  - other objects with a speakable name, the object's own or the sheets' one,
    ///  - nameless things the game lets you TARGET: the game marks those as
    ///    interactive, so hiding them could hide something usable. They are
    ///    announced as "Objekt ohne Namen" rather than as a blank.
    ///
    /// GATHERING NODES ARE NO LONGER EXEMPT FROM THE TARGETABLE TEST (user report
    /// 2026-08-09: "es gibt welche wo ich abbauen kann und wo nicht"). They used
    /// to pass unconditionally, and the browser therefore offered places where
    /// nothing stands. MEASURED that day with [GatherProbe]: of 16 nodes listed
    /// in one spot exactly ONE was targetable (TargetableStatus=123, the
    /// ObjectTargetableFlags.IsTargetable bit set, RenderFlags=None) - and that
    /// was the one the player could work. The other fifteen all read
    /// TargetableStatus=248/120 without that bit and RenderFlags=128, i.e. the
    /// game neither draws nor offers them. DISTANCE IS NOT THE CAUSE: two of the
    /// dead ones were measured from 2 m.
    ///
    /// This is parity, not a filter that removes game information: the game holds
    /// every possible placement of an area as an object but only ever raises a
    /// few. A sighted player sees the ones that are drawn; the browser now lists
    /// the same set. STILL UNMEASURED is whether a LIVE node reads as targetable
    /// from far away - see TrackGatheringAvailability, which logs exactly that.
    ///
    /// What goes: nameless AND untargetable - background extras, scenery, and
    /// invisible trigger spots. In the measured sample (log 2026-08-06, 38
    /// objects nearby) all 25 nameless ones were untargetable, and none of them
    /// had a name in the game's sheets either. A sighted player has no name for
    /// them and cannot interact with them; announcing them is noise, not parity.
    ///
    /// QUEST STATE IS DELIBERATELY NOT A CRITERION (tried and reverted the same
    /// day, 2026-08-08). Hiding props of unaccepted quests emptied whole
    /// categories - "0 von 4 (ausgeblendet: 4 fremde Quest)" where the player
    /// had been using one of them minutes earlier. The user named the reason:
    /// an object does not only exist for its quest, you can act on it
    /// independently. EObj.Data records that an object ALSO appears in a quest,
    /// nothing more. Showing one object too many costs a key press; hiding one
    /// costs the player their objective.
    /// </summary>
    private bool IsWorthBrowsing(IGameObject o)
        => !IsEmptiedTreasure(o)
           // A named event prop can remain loaded after it has been used.
           // Use the game's current availability, not quest ownership/name or
           // visit history. It returns automatically if the game enables it.
           && (o.ObjectKind is ObjectKind.GatheringPoint or ObjectKind.EventObj
               ? o.IsTargetable
               : _objectNames.Resolve(o) != null || o.IsTargetable);

    /// <summary>
    /// True once a treasure chest has been dealt with, so the browser can drop
    /// it (user wish 2026-08-09: "objekte die man aufhebt in dungeons sollten
    /// aus der liste verschwinden"). Measured case in the log of 2026-08-09
    /// 00:19:35 - "Schatztruhe 2, Schatz, schon besucht, 2 Meter, 1 von 26",
    /// still occupying a list slot after the player had been there.
    ///
    /// THE GAME KEEPS THIS STATE ITSELF, so nothing is reconstructed here:
    /// <c>Treasure.State</c> (FFXIVClientStructs, field offset 416) runs
    /// Unopened -> Opening -> Opened -> Unk3 -> FadingOut -> FadedOut. Anything
    /// past Unopened means the chest is done with; the object lingers in the
    /// table for a while afterwards purely to play its fade-out.
    ///
    /// State rather than the parallel <c>Flags.Opened</c>: the struct's own
    /// remarks call the two overlapping, and Flags is documented as being set
    /// inconsistently ("sometimes when fading starts, sometimes when fading is
    /// complete"), while the state sequence is ordered and covers Opening as
    /// well - by then the outcome is already decided.
    ///
    /// ONLY the browser list is filtered. Targeting the chest with the game's
    /// own keys still announces it: the game lets you target it, so staying
    /// silent there would hide something the player deliberately selected.
    /// </summary>
    private unsafe bool IsEmptiedTreasure(IGameObject o)
    {
        if (o.ObjectKind != ObjectKind.Treasure || o.Address == nint.Zero) return false;

        var treasure = (Treasure*)o.Address;
        if (treasure->State == Treasure.TreasureState.Unopened) return false;

        // One line per chest that drops out, not one per key press: the state is
        // read on every browse and would otherwise flood the log.
        if (_reportedEmptyTreasures.Add(o.GameObjectId))
            _log.Info($"[Nav] Schatztruhe {o.GameObjectId:X} ist '{treasure->State}' - " +
                      "faellt aus der Browser-Liste.");
        return true;
    }

    // Chests already reported as emptied, so the log line above stays a one-off.
    // Never cleared - this service has no zone-change hook, and adding one for a
    // log-deduplication set would be the wrong trade. It holds one 8-byte id per
    // chest the player empties in a session; the browse behaviour does not read
    // it at all.
    private readonly HashSet<ulong> _reportedEmptyTreasures = new();

    /// <summary>
    /// Debug probe: logs EVERY nearby ObjectTable entry within 60 m - including
    /// the ones the normal browser hides (empty name, untargetable) - with kind,
    /// name, DataId, distance and world position. Used to find out how the game
    /// represents things that are audible but not in the browser list, e.g. the
    /// humming quest-battle circle / duty-entrance portal at Quiverons Pfarrhaus.
    /// Bound to the UI-dump key (Strg+F5) and to /acc objprobe. Announces the
    /// count so the blind user knows the dump ran; the detail goes to the log
    /// ([ObjProbe]).
    ///
    /// Also logs NamePlateIconId and EventId per object. That is the groundwork
    /// for the requested "quest targets only" filter (user 2026-08-02): the
    /// nameplate icon is exactly the marker a SIGHTED player sees floating above
    /// a quest giver, so filtering by it gives the same information rather than a
    /// reconstruction. Which icon number means what is undocumented - this probe
    /// is how it gets measured instead of guessed.
    /// </summary>
    public unsafe void DumpNearbyObjects()
    {
        var player = _objectTable.LocalPlayer;
        if (player == null)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.ObjectProbeNoPlayer);
            return;
        }

        var near = _objectTable
            .Where(o => o.GameObjectId != player.GameObjectId
                        && Vector3.Distance(player.Position, o.Position) <= 60f)
            .OrderBy(o => Vector3.Distance(player.Position, o.Position))
            .ToList();

        _log.Info($"[ObjProbe] === {near.Count} Objekte in 60 m, Spieler @ {player.Position} ===");
        foreach (var o in near)
        {
            var name = string.IsNullOrWhiteSpace(o.Name.TextValue) ? "<leer>" : o.Name.TextValue;
            var dist = Vector3.Distance(player.Position, o.Position);
            // Nameplate icon + event id straight from the game struct
            // (GameObject.NamePlateIconId @272, EventId @244 - ilspycmd 2026-08-02).
            var native = (CSGameObject*)o.Address;
            var icon   = native != null ? native->NamePlateIconId : 0;
            var evt    = native != null ? native->EventId.Id : 0;
            // Friend/foe probe fields (2026-10): SubKind, StatusFlags bits the
            // browser cares about, NamePlateColorType, and CombatSide result.
            var subKind = o is IBattleNpc bn ? bn.BattleNpcKind.ToString() : "-";
            var flags = o is ICharacter ch ? ch.StatusFlags : (StatusFlags)0;
            var plate = CombatSide.NamePlateColorType(o);
            var ally = CombatSide.IsAlly(o);
            var enemy = CombatSide.IsEnemy(o);
            _log.Info(
                $"[ObjProbe] {dist,6:0.0}m {o.ObjectKind,-14} " +
                $"DataId={o.BaseId} name='{name}' zielbar={o.IsTargetable} " +
                $"icon={icon} event={evt} " +
                $"sub={subKind} plate={plate} " +
                $"hostile={flags.HasFlag(StatusFlags.Hostile)} " +
                $"combat={flags.HasFlag(StatusFlags.InCombat)} " +
                $"party={flags.HasFlag(StatusFlags.PartyMember)} " +
                $"alliance={flags.HasFlag(StatusFlags.AllianceMember)} " +
                $"ally={ally} enemy={enemy} " +
                $"pos={o.Position} id={o.GameObjectId:X}");
        }

        _tolk.SpeakInterrupt(AccessibilityStrings.ObjectProbeSaved(near.Count));

        DumpHousingPlot();
        DumpMapMarkers();
        _eventAreas.DumpActiveEvents();
    }

    /// <summary>
    /// Debug probe for the open question behind "kann man die Eingänge
    /// benennen?" (user 2026-08-15). A housing ward holds several doors that all
    /// share DataId 2002737 and the single word "Eingang" - four of them within
    /// 50 m in the measured dump - so the name identifies nothing. What a
    /// sighted player reads there is the PLOT, and the plot is what has to come
    /// from somewhere.
    ///
    /// What the game offers is asked here rather than assumed. HousingManager
    /// (ilspycmd on the installed FFXIVClientStructs.dll, 2026-08-15) exposes
    /// GetCurrentWard / GetCurrentPlot / GetCurrentDivision / GetCurrentRoom /
    /// GetCurrentHouseId - every one of them phrased as CURRENT, i.e. about
    /// where the PLAYER stands, not about an object one can point at. There is
    /// no "which plot does this door belong to".
    ///
    /// So the probe logs those values continuously while the player walks. Two
    /// outcomes, and they lead to different features:
    ///  - the values change as one crosses onto a plot: then the plot number is
    ///    real, live game state, and the door can be named the moment the player
    ///    is on the plot ("Eingang, Parzelle 23").
    ///  - they stay put outside: then the game genuinely does not track plots
    ///    per position out there, and naming individual doors from a distance
    ///    would have to be reconstructed - which is exactly what this project
    ///    does not do.
    /// Either way the answer is measured before anything is built on it.
    /// </summary>
    private unsafe void DumpHousingPlot()
    {
        var housing = FFXIVClientStructs.FFXIV.Client.Game.HousingManager.Instance();
        if (housing == null)
        {
            _log.Info("[PlotProbe] HousingManager.Instance() ist null - keine Wohngebiets-Zone.");
            return;
        }

        _log.Info($"[PlotProbe] ward={housing->GetCurrentWard()} plot={housing->GetCurrentPlot()} " +
                  $"division={housing->GetCurrentDivision()} room={housing->GetCurrentRoom()} " +
                  $"hausId={housing->GetCurrentHouseId().Id} " +
                  $"draussen={housing->IsOutside()} drinnen={housing->IsInside()} " +
                  $"art={housing->GetCurrentHousingTerritoryType()}");
    }

    /// <summary>
    /// Debug probe: logs the game's DYNAMIC map markers from
    /// AgentMap.EventMarkers (per FFXIVClientStructs doc: FateManager,
    /// EventFramework and SequentialEvent). Dungeons run on the EventFramework /
    /// Director system, so the current OBJECTIVE marker (the glowing on-screen
    /// waypoint) is expected here - the overworld QuestMarkers only carry the
    /// dungeon ENTRANCE (log 2026-07-23: Sastasha marker sat in map 31, not in
    /// the instance). Logs each marker's position, icon and tooltip plus the
    /// player position so a real dungeon run confirms BOTH the source and the
    /// coordinate system (world vs. map pixels) before anything is built on it.
    /// Runs alongside DumpNearbyObjects on the UI-dump key (Strg+F5).
    /// </summary>
    public unsafe void DumpMapMarkers()
    {
        var agent = AgentMap.Instance();
        if (agent == null)
        {
            _log.Info("[MarkerProbe] AgentMap.Instance() ist null.");
            return;
        }

        var terr   = _clientState.TerritoryType;
        var player = _objectTable.LocalPlayer;
        var ppos   = player != null ? player.Position : default;
        _log.Info($"[MarkerProbe] === terr={terr} Spieler=({ppos.X:F1}|{ppos.Y:F1}|{ppos.Z:F1}) ===");

        long eventCount = 0;
        var markers = agent->EventMarkers;
        for (var i = 0L; i < markers.LongCount; i++)
        {
            var m  = markers[i];
            var tt = m.TooltipString != null ? m.TooltipString->ToString() : string.Empty;
            _log.Info($"[MarkerProbe] Event[{i}] pos=({m.Position.X:F1}|{m.Position.Y:F1}|{m.Position.Z:F1}) " +
                      $"icon={m.IconId} r={m.Radius:F1} terr={m.TerritoryTypeId} map={m.MapId} " +
                      $"lvlId={m.LevelId} tt='{tt}'");
            eventCount++;
        }
        _log.Info($"[MarkerProbe] EventMarkers gesamt: {eventCount}");

        // MiniMapMarkers: the minimap icons. The dungeon OBJECTIVE (glowing
        // waypoint) is expected here. Position is MAP PIXELS (short X/Y), not
        // world coords - convert later like PlacesService does. Subtext often
        // carries the label. DataType/DataKey identify the marker source.
        var mini      = agent->MiniMapMarkers;
        var miniCount = agent->MiniMapMarkerCount;
        _log.Info($"[MarkerProbe] MiniMapMarkers: Count={miniCount} (Span {mini.Length})");
        for (var i = 0; i < mini.Length; i++)
        {
            var m   = mini[i];
            if (m.MapMarker.IconId == 0 && m.DataType == 0) continue; // empty slot
            var sub = m.MapMarker.Subtext.ToString();
            _log.Info($"[MarkerProbe] Mini[{i}] type={m.DataType} key={m.DataKey} " +
                      $"icon={m.MapMarker.IconId} X={m.MapMarker.X} Y={m.MapMarker.Y} sub='{sub}'");
        }

        // Waypoint category (PlacesService, static Lumina MapMarker sheet of the
        // current map). Log each entry with its resolved WORLD position so a
        // dungeon run shows whether these are useful in-instance points or the
        // overworld markers of the underlying map (which would sit outside the
        // dungeon mesh and explain why they cannot be walked to).
        var places = _places.GetPlaces();
        _log.Info($"[MarkerProbe] Wegpunkte (PlacesService): {places.Count}");
        foreach (var p in places)
            _log.Info($"[MarkerProbe] Ort '{p.Name}' ({p.TypeLabel}) " +
                      $"welt=({p.Position.X:F1}|{p.Position.Z:F1})");

        _tolk.SpeakInterrupt(AccessibilityStrings.MarkerProbeSaved(eventCount, miniCount, places.Count));
    }

    // ── Sammelpunkte (Minenarbeiter / Gärtner) ──────────────────────
    //
    // Data path, all ilspycmd-verified (2026-07-19):
    //   GameObject.DataId -> Sheet "GatheringPoint"
    //   .GatheringPointBase -> "GatheringPointBase"
    //   .GatheringType -> "GatheringType".Name  (localised: Erzader, Steinbruch,
    //                                            Fällpunkt, Erntepunkt, ...)
    //   .GatheringLevel (byte @36)              (required gathering level)
    // The type name is READ, never derived from an id we made up: GatheringType
    // has no class column, so any "0 = miner" table would be our invention.
    private readonly Dictionary<uint, (string Type, int Level)> _gatheringCache = [];
    private bool _gatheringNamesRussian;

    /// <summary>
    /// Type and required level of a gathering node, or null when the id is not
    /// in the sheet. Cached per DataId - the sheet lookup must not run per frame.
    /// </summary>
    private (string Type, int Level)? GetGatheringInfo(uint dataId)
    {
        if (_gatheringNamesRussian != Loc.IsRussian)
        {
            _gatheringCache.Clear();
            _gatheringNamesRussian = Loc.IsRussian;
        }
        if (_gatheringCache.TryGetValue(dataId, out var hit))
            return hit.Type.Length == 0 ? null : hit;

        var sheet = _data.GetExcelSheet<Lumina.Excel.Sheets.GatheringPoint>();
        if (sheet == null || !sheet.TryGetRow(dataId, out var row))
        {
            _gatheringCache[dataId] = (string.Empty, 0);
            return null;
        }

        var baseRow = row.GatheringPointBase.ValueNullable;
        if (baseRow == null)
        {
            _gatheringCache[dataId] = (string.Empty, 0);
            return null;
        }

        var typeName = baseRow.Value.GatheringType.ValueNullable is { } gatherType
            ? RussianGameText.Name(_data, gatherType, x => x.Name) : string.Empty;
        var level    = baseRow.Value.GatheringLevel;
        var info     = (Type: typeName, Level: (int)level);
        _gatheringCache[dataId] = info;

        _log.Info($"[Gather] DataId={dataId}: Typ='{typeName}' Stufe={level}");
        return typeName.Length == 0 ? null : info;
    }

    /// <summary>
    /// Describes a gathering node for the announcement: "Erzader, Stufe 20".
    /// Falls back to the object's own name, then to a plain "Sammelpunkt" -
    /// never to an invented type.
    /// </summary>
    private string DescribeGatheringPoint(IGameObject obj)
    {
        // BaseId, not DataId: Dalamud renamed it, the old name is deprecated.
        var info = GetGatheringInfo(obj.BaseId);
        var name = obj.Name.TextValue;

        if (info == null)
            return ObjectNameService.IsSpeakable(name) ? name : AccessibilityStrings.GatheringNodeFallback;

        return AccessibilityStrings.GatheringNodeDesc(info.Value.Type, info.Value.Level);
    }

    // Per node, the last availability the game reported. Only CHANGES are logged,
    // so the probe below stays quiet while the answer stays the same.
    private readonly Dictionary<ulong, bool> _gatherAvailability = [];

    /// <summary>
    /// Logs a line whenever the game changes its mind about whether a gathering
    /// node can be worked - and stays silent while the answer holds.
    ///
    /// This watches the ONE thing the filter in <see cref="IsWorthBrowsing"/> rests
    /// on but that is not yet measured. Measured on 2026-08-09: a live node at 9 m
    /// was targetable while fifteen dead placements were not, two of them read
    /// from 2 m - so distance is not what makes a node untargetable. NOT measured
    /// is the other direction: whether a LIVE node already reads as targetable
    /// from 60-80 m. If it does not, the filter hides usable nodes from the search
    /// instead of only hiding empty ground, and this probe is how that shows: a
    /// node flipping to targetable as the player walks up leaves BOTH distances in
    /// the log, and the flip distance is the answer.
    /// </summary>
    private unsafe void TrackGatheringAvailability(List<IGameObject> inRange, IGameObject player)
    {
#if DEBUG
        foreach (var o in inRange)
        {
            if (o.ObjectKind != ObjectKind.GatheringPoint || o.Address == nint.Zero) continue;

            var usable = o.IsTargetable;
            if (_gatherAvailability.TryGetValue(o.GameObjectId, out var previous) && previous == usable)
                continue;
            _gatherAvailability[o.GameObjectId] = usable;

            var go = (CSGameObject*)o.Address;
            _log.Info($"[GatherProbe] Wechsel: id={o.GameObjectId:X} BaseId={o.BaseId} " +
                      $"nutzbar={usable} TargetableStatus={go->TargetableStatus} " +
                      $"RenderFlags={go->RenderFlags} " +
                      $"Entfernung={Vector3.Distance(player.Position, o.Position):F1}");
        }
#endif
    }

    /// <summary>
    /// Debug probe for the user report of 2026-08-09: "es gibt welche wo ich
    /// abbauen kann und wo nicht" - the browser offers gathering nodes the game
    /// will not let the player work.
    ///
    /// The browser lists EVERY node in range on purpose: <see cref="IsWorthBrowsing"/>
    /// passes ObjectKind.GatheringPoint through unconditionally, without ever
    /// asking whether this placement is currently usable. Which state separates a
    /// workable node from a dead one is NOT answerable from the sheets - it is
    /// runtime state - so every per-object field the game keeps is logged and one
    /// real walk settles it:
    ///  - IsTargetable / TargetableStatus (ObjectTargetableFlags, ilspycmd-verified
    ///    2026-08-09: bit IsTargetable = 2) - the game's own "can you address this".
    ///  - RenderFlags (VisibilityFlags: Model = 2) and Visibility - whether the
    ///    node is drawn at all.
    ///  - EventState - the byte the game sets via GameObject.SetEventState.
    ///  - The raw object name: a live node was called 'Nutzbaum' in the log of
    ///    12:40, while the browser entries carried no name of their own.
    /// No announcement is derived from any of this yet - guessing which field
    /// means "unusable" and hiding nodes on that guess could hide workable ones.
    /// </summary>
    private unsafe void LogGatheringNodeState(IGameObject obj, float distance)
    {
#if DEBUG
        if (obj.ObjectKind != ObjectKind.GatheringPoint || obj.Address == nint.Zero) return;

        var go = (CSGameObject*)obj.Address;
        _log.Info($"[GatherProbe] id={obj.GameObjectId:X} BaseId={obj.BaseId} " +
                  $"Name='{obj.Name.TextValue}' Anvisierbar={obj.IsTargetable} " +
                  $"TargetableStatus={go->TargetableStatus} RenderFlags={go->RenderFlags} " +
                  $"Visibility={go->Visibility} EventState={go->EventState} " +
                  $"Entfernung={distance:F1}");
#endif
    }

    /// <summary>
    /// "&lt;role&gt;, &lt;name&gt;, &lt;kind&gt;" for an object - the identifying part of
    /// every announcement, without distance or direction.
    ///
    /// ONE method for browser and target-change announcement on purpose: the two
    /// used to build this text separately and disagreed about the same object -
    /// the browser said "Erzader, Stufe 20" where the target announcement said
    /// "Unbenannt" (user report 2026-08-08).
    ///
    /// Two cases drop the kind word instead of appending it:
    ///  - gathering nodes, where the type IS the description and ", Sammelpunkt"
    ///    would only repeat it,
    ///  - nameless objects, where the stand-in already names the kind and the
    ///    result would read "Objekt ohne Namen, Objekt".
    /// </summary>
    /// <remarks>
    /// The ordinal goes on the NAME ("Truhe 2, Schatz"), the visited mark at the
    /// very end ("..., Schatz, schon besucht"). Both are asked for the label the
    /// player actually hears, so numbering separates exactly what sounds alike -
    /// two props called "Zielort für Narben im Wald" are one group, while the
    /// same "Zielort" serving another quest is not.
    /// </remarks>
    /// <summary>
    /// Haengt die Gruppennummer an, wenn das Ziel ein Gruppenmitglied ist und der
    /// Heilmonitor laeuft: ", Gruppe 3".
    ///
    /// <para>
    /// Das ist zugleich die einzige GEGENPROBE, die der Spieler selbst machen
    /// kann. Der Monitor ruft Nummern, die zugleich die Zieltasten sind - stimmen
    /// sie nicht, ruft er zur falschen Person. Nachsehen kann man das nicht, die
    /// Gruppenliste steht auf dem Bildschirm. Also: F3 druecken und hoeren, ob
    /// "Gruppe 3" kommt. Genau dieser Abgleich hat 2026-09-01 gefehlt, als die
    /// Nummern nicht zu den F-Tasten passten.
    /// </para>
    ///
    /// <para>
    /// Nur bei eingeschaltetem Monitor, damit die Ansage nicht jeden, der ohne
    /// ihn spielt, mit einer Zahl behelligt, die ihm nichts sagt.
    /// </para>
    /// </summary>
    private string DescribePartyPosition(IGameObject obj)
    {
        if (PartyMonitor == null) return string.Empty;
        var position = PartyMonitor.PositionOf(obj.EntityId);
        return position > 0 ? AccessibilityStrings.PartyPositionSuffix(position) : string.Empty;
    }

    private string DescribeObject(IGameObject obj)
    {
        if (obj.ObjectKind == ObjectKind.GatheringPoint)
        {
            var node = DescribeGatheringPoint(obj);
            return node + _memory.NumberSuffix(obj, node) + _memory.VisitedSuffix(obj);
        }

        // [Tiefes Gewoelbe] Eine Truhe nennt ihre FARBE, wo das Spiel eine gibt - im spieleigenen
        // Wort dafuer ("Silberne Schatztruhe", Addon 10421). Die Farbe kommt aus der
        // Daten-Id des Objekts selbst und NICHT daraus, es mit dem Truhen-Array des
        // Directors zu paaren: dieses Array enthaelt nur die entdeckten und noch nicht
        // geoeffneten Truhen, "jeder Eintrag ist silbern" hiess also nie "jede Truhe
        // hier ist silbern". Eine Truhe, deren Farbe nicht belegt ist, behaelt die
        // schlichte "Schatztruhe" des Spiels - es geht nichts verloren und es wird
        // nichts behauptet. Siehe DeepDungeonNav.
        var name = (DeepDungeon != null && DeepDungeon.IsActive && DeepDungeon.IsCoffer(obj)
                        ? DeepDungeon.ColourOf(obj)
                        : null)
                   ?? _objectNames.Resolve(obj);
        var label = name == null
            ? $"{NpcPrefix(obj)}{AccessibilityStrings.UnnamedOfKind(obj.ObjectKind)}"
            : $"{NpcPrefix(obj)}{name}{_objectNames.Qualifier(obj)}";

        // The kind word stays omitted for nameless objects - the stand-in names
        // the kind already, and "Objekt ohne Namen 2, Objekt" reads twice.
        //
        // Fuer einen SPIELER tritt seine KLASSE an die Stelle des Wortes
        // "Spieler": in der Kategorie Spieler weiss der Hoerer ohnehin, dass dort
        // Spieler stehen, und in der Kategorie Verbuendete ist die Klasse die
        // eigentliche Auskunft ("wer laeuft hier mit", Spielerwunsch 2026-09-13).
        // Meldet das Spiel keine Klasse, bleibt es beim alten Wort - es wird
        // nichts behauptet (siehe PlayerInfo).
        string kindWord;
        if (name == null) kindWord = string.Empty;
        else if (PlayerInfo.IsPlayer(obj) && PlayerInfo.JobName(_data, obj) is { Length: > 0 } job)
            kindWord = $", {job}";
        else kindWord = $", {DescribeKind(obj.ObjectKind)}";

        return label + _memory.NumberSuffix(obj, label) + kindWord + _memory.VisitedSuffix(obj);
    }

    private List<IGameObject> GetCategoryObjects()
    {
        var kinds = Categories[_categoryIndex].Kinds;
        if (kinds == null) return new List<IGameObject>();

        var objects = GetObjectsOfKinds(kinds);

        if (IsMerchantCategory)
        {
            // The link NPC -> shop belongs to the game (ENpcBase.ENpcData); we
            // only ask it. Every hit is logged with the id and the sheet name so
            // a walk through a market district shows whether the list is right.
            var merchants = new List<IGameObject>();
            var trace = new List<(string, uint, ShopKind)>();
            foreach (var o in objects)
            {
                var kind = _shops.KindOf(o.BaseId);
                if (kind == ShopKind.None) continue;
                merchants.Add(o);
                trace.Add((o.Name.TextValue, o.BaseId, kind));
            }
            _shops.LogMerchants(trace, objects.Count);
            return merchants;
        }

        // Freund/Feind. Bis hierher ist "Gegner" schlicht ObjectKind.BattleNpc, und
        // das ist auch der Trust-Trupp, der Karfunkel und das Begleitchocobo (User im
        // Dungeon: *"everything in combat drops into the enemies category"*).
        // CombatSide entscheidet das ausschliesslich an spieleigenen Feldern und nur
        // in EINE Richtung: es nimmt etwas aus Gegner heraus, wenn das Spiel es selbst
        // als Begleiter oder Gruppenmitglied fuehrt. Ein Mob, ueber den das Spiel
        // nichts sagt, bleibt Gegner - ein nicht gepullter Mob kann also nicht aus der
        // Liste fallen.
        var cat = Categories[_categoryIndex].Cat;
        if (cat == NavCategory.Enemies)
            return objects.Where(CombatSide.IsEnemy).ToList();
        if (cat == NavCategory.Allies)
            return objects.Where(CombatSide.IsAlly).ToList();

        // Inhalte: dieselbe Form wie der Haendler-Block oben. Die Verbindung Objekt ->
        // Inhalt gehoert dem Spiel (EObj.Data -> InstanceContentGuide ->
        // ContentFinderCondition); wir fragen sie nur ab. Ein Objekt, dessen Daten sich
        // nicht aufloesen lassen, steht schlicht nicht in dieser Liste und behaelt
        // seinen Platz unter Objekte - es kann also nichts verloren gehen.
        if (cat == NavCategory.Duties)
            return objects.Where(o => DungeonSide.Describe(o, _data, _log) != null).ToList();

        // [Tiefes Gewoelbe] Die beiden Objekt-Kategorien. Beide ordnen nach den
        // spieleigenen WORTEN fuer die Dinge ein (Addon 10113 fuer eine Truhe,
        // 10418/10419 fuer die beiden Leuchten), gelesen aus den Sheets in der Sprache
        // des Clients - siehe DeepDungeonNav. Jede hier verworfene Truhe wird mit ihrer
        // Daten-Id protokolliert, denn "ist ueberhaupt je eine bronzene erschienen?"
        // ist eine Frage, die das Log beantworten koennen muss.
        if (cat == NavCategory.DeepTreasure && DeepDungeon != null)
        {
            var coffers = objects.Where(DeepDungeon.IsCoffer).ToList();
            DeepDungeon.LogCofferPass(objects, coffers);
            return coffers;
        }
        if (cat == NavCategory.DeepCairns && DeepDungeon != null)
            return objects.Where(DeepDungeon.IsCairn).ToList();

        if (!IsQuestOnlyCategory) return objects;

        // Quest-only category: four independent links, all owned by the game.
        //  (1) MARKER: what the quest markers point at, resolved over the Level
        //      sheet to the object's data-sheet id (see GetQuestObjectIds).
        //      Covers active objectives, including enemies without a nameplate.
        //  (2) NAMEPLATE: the icon the game draws above the object's head - the
        //      very "!" a sighted player sees. Covers acceptable quests whose
        //      giver has no marker of its own in this zone.
        //  (3) SHEET: EObj.Data / an EOBJECT script argument, or a type-45 Level
        //      row named by the accepted quest's QuestBattle in this territory.
        //      A search pin of type 51 has Object 0, so (1) misses the prop even
        //      when the sheet already names the quest (log 2026-10-15).
        //      This adds to the quest list. It does not remove the prop from
        //      Objekte. Quest state is still not a reason to hide something.
        //  (4) BATTLE SCRIPT: an enemy kind the running quest battle's script
        //      names itself. The detonators of "Den Kodex im Herzen" have no
        //      icon and no marker, so (1) and (2) found 0 (log 2026-12-03).
        //      Only for what the game counts as an enemy: such a script may also
        //      name the allies it spawns. A destroyed one is no destination.
        // An object counts when at least one says yes. Link (3) is only
        // applied to event objects: a battle enemy is not a quest object.
        // The order stays the one of GetObjectsOfKinds: nearest first.
        var questIds = _questMarkers.GetQuestObjectIds();
        var sheetIds = kinds.Contains(ObjectKind.EventObj)
            ? _questMarkers.GetLinkedObjectIds()
            : new HashSet<uint>();
        var enemyIds = cat == NavCategory.QuestEnemies
            ? _questMarkers.GetLinkedEnemyIds()
            : new HashSet<uint>();
        var byScript = 0;
        var byMarker = 0;
        var byIcon   = 0;
        var bySheet  = 0;
        var iconTrace = new List<string>();

        var filtered = new List<IGameObject>();
        foreach (var o in objects)
        {
            var fromMarker = questIds.Contains(o.BaseId);
            var icon       = NamePlateIcon(o);
            var fromIcon   = !string.IsNullOrEmpty(AccessibilityStrings.QuestMarkerHint(icon));
            var fromSheet  = o.ObjectKind == ObjectKind.EventObj && sheetIds.Contains(o.BaseId);
            var fromScript = enemyIds.Contains(o.BaseId)
                             && CombatSide.IsEnemy(o)
                             && o is not IBattleChara { CurrentHp: 0 };

            if (icon != 0) iconTrace.Add($"{o.Name.TextValue}={icon}");
            if (fromMarker) byMarker++;
            if (fromIcon) byIcon++;
            if (fromSheet) bySheet++;
            if (fromScript) byScript++;
            if (fromMarker || fromIcon || fromSheet || fromScript) filtered.Add(o);
        }

        // The icon list is what refines QuestMarkerHint's ranges from real data -
        // only non-zero icons, so this stays short.
        _log.Info($"[Nav] {CurrentCategoryLabel}: {filtered.Count} von {objects.Count} Objekten " +
                  $"(per Marker {byMarker}, per Symbol {byIcon}, per Blatt {bySheet}, per Kampfskript {byScript}; " +
                  $"{questIds.Count} Ids aus Markern, {sheetIds.Count} aus dem Blatt, " +
                  $"{enemyIds.Count} aus dem Kampfskript). " +
                  $"Symbole: {(iconTrace.Count > 0 ? string.Join(", ", iconTrace) : "keine")}");
        return filtered;
    }

    /// <summary>
    /// The icon the game draws above an object's head, 0 when it draws none.
    /// This is exactly what a sighted player sees, so it is READ, never derived
    /// from quest state. GameObject.NamePlateIconId @272 (ilspycmd-verified
    /// 2026-08-02).
    /// </summary>
    private unsafe uint NamePlateIcon(IGameObject obj)
        => obj.Address == 0 ? 0u : ((CSGameObject*)obj.Address)->NamePlateIconId;

    /// <summary>Whether the current category shows only quest-related objects.</summary>
    private bool IsQuestOnlyCategory => Categories[_categoryIndex].Cat
        is NavCategory.QuestNpcs or NavCategory.QuestObjects or NavCategory.QuestEnemies;

    /// <summary>Whether the current category shows only shop keepers.</summary>
    private bool IsMerchantCategory => Categories[_categoryIndex].Cat == NavCategory.Merchants;

    /// <summary>Whether the current category shows only duty entrances.</summary>
    private bool IsDutyCategory => Categories[_categoryIndex].Cat == NavCategory.Duties;

    // ── Gehhilfe: manuell laufen, geführt von Beacon + Ansagen ──
    // Seit V4.63 pfadbasiert: Beacon und Richtungsansagen verfolgen den
    // NÄCHSTEN Wegpunkt der vnavmesh-Route (Nav.Pathfind, reine Abfrage ohne
    // Auto-Bewegung), nicht mehr die Luftlinie zum Endziel - um eine Ecke
    // zeigt der Ton auf die Ecke statt in die Wand. Ohne vnavmesh/Route läuft
    // die alte Luftlinien-Führung weiter. Design: docs-de/ideen/
    // ff14-route-guidance-guide.md + docs/manuelle-navigation-konzept.md.

    private bool _walkGuideActive;
    private ulong _walkTargetId;              // 0 = fixed-position destination (marker)
    private string _walkTargetName = string.Empty;
    private Vector3 _walkDestPosition;        // fixed position, or refreshed from the object
    private float _walkArrivalRange = ArrivalDistance;
    private DateTime _lastGuideTick = DateTime.MinValue;

    /// <summary>Wohin der Spieler eigentlich wollte, wenn die Gehhilfe auf einen
    /// Ersatzpunkt daneben umgeleitet hat, weil das Ziel unter einem Vorsprung
    /// steht (<see cref="AutoWalkService.TryStepOutFromUnderCeiling"/>). Null bei
    /// jeder gewoehnlichen Fuehrung.</summary>
    private Vector3? _walkCeilingDestination;

    /// <summary>Real target when the guide was pointed at another storey.
    /// Arrival must not say the quest was reached.</summary>
    private Vector3? _walkFloorGapReal;

    /// <summary>True when the guide is walking to a measured opening. See <see cref="_walkFloorGapReal"/>.</summary>
    private bool _walkFloorGapDescent;

    /// <summary>Real target while the guide is aimed at the mill door. Null otherwise.</summary>
    private Vector3? _walkMillDoorReal;

    /// <summary>Arrival range of the real target, restored after the door.</summary>
    private float _walkMillDoorArrival;

    /// <summary>True once the guide is on the straight piece through the door.</summary>
    private bool _walkMillDoorStraight;

    /// <summary>The guide is following the recorded mill stair, not a measured opening.</summary>
    private bool _walkRecordedLower;

    /// <summary>Index into <see cref="GorgagneDoor.Stair"/> while <see cref="_walkRecordedLower"/> is set.</summary>
    private int _walkStairIndex;

    // Route state. A null route = straight-line guidance (the pre-V4.63 mode).
    private List<Vector3>? _route;
    private int _routeCursor;
    private Vector3 _routeDest;               // destination the active route was computed for
    private Task<List<Vector3>>? _routeTask;  // pending Nav.Pathfind (polled, never awaited)
    private bool _routeTaskIsReroute;
    private DateTime _routeRequestedAt;
    private bool _computeAnnounced;
    private DateTime _lastRerouteAt = DateTime.MinValue;

    /// <summary>
    /// V5.97 Etappen-Strategie: gesetzt, waehrend die aktive Route zu einem
    /// ZWISCHENZIEL faehrt (nicht zum eigentlichen Gehhilfe-Ziel), weil das
    /// Netz dort weit vor dem echten Ziel endet. <see cref="_routeDest"/> ist in
    /// diesem Fall die Etappe, <see cref="_walkDestPosition"/> bleibt das echte
    /// Ziel unveraendert - beim Erreichen der Etappe (Route erschoepft, siehe
    /// AdvancePastReachedWaypoints) wird stattdessen NICHT angekommen, sondern
    /// automatisch die naechste Etappe (oder, ist das Netz jetzt nah genug am
    /// Ziel, der Rest direkt) angefordert.
    /// </summary>
    private bool _stagingActive;

    /// <summary>Verhindert Etappen-Endlosschleifen: eine Etappe, die keinen
    /// spuerbaren Fortschritt zum echten Ziel gebracht hat (z.B. weil
    /// NearestPointReachable erneut denselben Randpunkt liefert), fuehrt statt
    /// einer weiteren Etappe direkt in den Luftlinien-Fallback.</summary>
    private Vector3? _lastStagePoint;

    /// <summary>Ob "Ziel weit entfernt, führe in Etappen" fuer den laufenden
    /// Lauf schon gesagt wurde - nur einmal, auch wenn mehrere Etappen folgen.</summary>
    private bool _stageAnnounced;

    // Netzende-Erkennung (siehe Konstanten unten).
    private Vector3 _guideLastPosition;
    private DateTime _guideLastMoveAt;
    private float _guideBestDistance;
    private DateTime _guideLastApproachAt;
    /// <summary>Stimme des Peil-Tons fuer das aktuelle Gehhilfe-Ziel.</summary>
    private BeaconKind _walkBeaconKind = BeaconKind.Object;

    /// <summary>
    /// Kennung des laufenden Gehhilfe-Ziels fuer den Peil-Ton. Eine laufende
    /// Nummer und nicht die Objekt-Id, weil die Gehhilfe auch auf blosse
    /// Positionen zeigt (Marker, Zonenuebergaenge) - und weil zweimal dieselbe
    /// Tuer hintereinander trotzdem zwei getrennte Laeufe sind.
    /// </summary>
    private ulong _walkBeaconKey;

    /// <summary>
    /// Vergibt die Kennungen aus <see cref="_walkBeaconKey"/>. Startet weit
    /// oberhalb jeder Objekt-Id, damit eine Gehhilfe-Kennung nie zufaellig mit
    /// der Id eines anvisierten Ziels zusammenfaellt - sonst bliebe genau der
    /// Uebergang zwischen beiden unbemerkt, den der Neustart abfangen soll.
    /// </summary>
    private static ulong _walkBeaconKeyCounter = 1UL << 60;

    private bool _guideMeshEndAnnounced;

    /// <summary>
    /// Das zuletzt ANGESAGTE Segment-Ende, oder null am Anfang eines Laufs.
    /// Verhindert, dass dieselbe Etappe mehrfach gesprochen wird: seit die
    /// Ansage das Segment-Ende nennt statt des naechsten Rohpunkts, passiert der
    /// Spieler mehrere Wegpunkte, die alle auf DENSELBEN Zielpunkt zeigen -
    /// ohne diesen Merker kaeme bei jedem davon dieselbe Zeile
    /// (Log 13:18: "4 Meter, suedwestlich" und "3 Meter, suedwestlich" in
    /// 150 ms Abstand).
    /// </summary>
    private Vector3? _lastSpokenLeg;

    /// <summary>Arrival distance for the walk guide, in yalms/meters.</summary>
    private const float ArrivalDistance = 3f;

    /// <summary>A route waypoint counts as reached within this radius: exact
    /// arrival is impossible on foot and funnel corners sit tight against
    /// walls - too small strands the cursor at a corner already turned.</summary>
    private const float WaypointReachRadius = 3f;

    /// <summary>How many waypoints beyond the cursor the skip-ahead checks.</summary>
    private const int SkipAheadLookahead = 3;

    /// <summary>Re-pathfind when the player is this far off the current route
    /// segment (exploring, dodging, knockbacks) or the destination moved.</summary>
    private const float DriftRerouteDistance = 10f;

    private const double RerouteMinIntervalS = 3;

    // ── Netzende erkennen (V5.81, aus dem Auto-Lauf übernommen) ──
    // vnavmesh hängt die angeforderte Zielkoordinate JEDEM Ergebnis an, auch
    // einer unerreichbaren (Fakt 3 im Kopf von AutoWalkService). Hängt der
    // Führungspunkt an genau diesem Punkt, ist der begehbare Weg zu Ende, und
    // die Gehhilfe hat den Spieler bisher trotzdem dorthin geschickt
    // (Log 2026-08-10 19:32:36-19:32:56: 30 s "0,5 Kilometer, geradeaus" bei
    // unveränderten 469,5 m).

    /// <summary>Keine Annäherung so lange trotz Bewegung: das Netz endet hier.
    /// Großzügiger als die 2,5 s des Auto-Laufs, weil ein Mensch sich beim
    /// Laufen dreht, ausweicht und tastet - der Auto-Lauf hält stur Kurs.</summary>
    private const double GuideNoApproachS = 5;

    /// <summary>So viel näher zählt als Annäherung (darunter ist es Rauschen).</summary>
    private const float GuideApproachEpsilon = 1f;

    /// <summary>Nur so weit außerhalb der Ankunftsreichweite urteilen: auf den
    /// letzten Metern ist eine Weile ohne Annäherung normal (um ein Hindernis
    /// herum), und dort führt die Luftlinie ohnehin richtig.</summary>
    private const float GuideNoApproachMinDistance = 20f;

    /// <summary>Zählt als echte Bewegung (darunter Zittern an der Geometrie).</summary>
    private const float GuideMovementEpsilon = 0.5f;

    /// <summary>Nur urteilen, solange der Spieler gerade wirklich läuft.
    /// Stillstand beweist nichts: er kann kämpfen oder im Menü sein.</summary>
    private const double GuideMovingWindowS = 1.0;

    // Spoken cadence: route mode speaks on EVENTS (waypoint reached) with a
    // slow reassurance repeat between them; the straight-line fallback has no
    // events and keeps the old 2 s rhythm.
    private const double RouteSpeakIntervalS = 5;
    private const double StraightSpeakIntervalS = 2;

    /// <summary>Whether the walk guide is currently running (Plugin.cs decides
    /// between "switch off" and "start towards a marker destination").</summary>
    public bool IsWalkGuideActive => _walkGuideActive;

    /// <summary>
    /// Toggles the walk guide for the current game target: audio beacon
    /// (pitch + pan encode the direction, updated every frame) plus spoken
    /// guidance until arrival. The player walks manually (F turns towards
    /// the guide tone, W/R runs) - no movement is injected.
    /// </summary>
    public void ToggleWalkGuide()
    {
        if (_walkGuideActive)
        {
            StopWalkGuide();
            _tolk.SpeakInterrupt(AccessibilityStrings.WalkGuideOff);
            _log.Info("[Nav] Gehhilfe: manuell ausgeschaltet.");
            return;
        }

        var target = _targetManager.Target ?? _targetManager.SoftTarget;
        if (target == null)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.NoTargetSelectN);
            return;
        }

        _walkBeaconKind = BeaconKindForObject(target);
        StartWalkGuide(target.GameObjectId, target.Name.TextValue, target.Position, ArrivalDistance);
    }

    /// <summary>
    /// Starts the walk guide towards a fixed world position - quest markers
    /// and map waypoints have no game object to target (mirrors the auto-walk;
    /// user request 2026-07-15: reach marker destinations manually too). The
    /// position must already sit on the walkable mesh (Plugin.cs resolves the
    /// height). Callers turn a running guide off before starting a new one.
    /// </summary>
    public void StartWalkGuideToPosition(Vector3 position, string name, float arrivalRange)
    {
        // Die Stimme kommt aus der Browser-Auswahl, die diesen Lauf ausgeloest
        // hat: der Aufrufer loest genau diese Auswahl gerade in eine Position
        // auf, also ist sie hier noch gueltig. Fuehrt der Weg in eine andere
        // Zone, ist das Laufziel ein Uebergang - und der klingt dann auch wie
        // einer, nicht wie das Ziel dahinter.
        _walkBeaconKind = SelectedQuestDestination is { } q && q.TerritoryTypeId != _clientState.TerritoryType
                       || SelectedDutyEntrance is { } d && d.TerritoryTypeId != _clientState.TerritoryType
                       || SelectedHuntTarget is { InCurrentZone: false }
                       // Blaumagie-Weltziel in einer anderen Zone: das Laufziel
                       // ist dann der Uebergang, nicht das Gebiet dahinter.
                       || SelectedBlueMagicTarget is { Kind: AozSourceKind.World } bm
                          && bm.MapId != _clientState.MapId
            ? BeaconKind.Transition
            : BeaconKindForSelection();
        StartWalkGuide(0, name, position, MathF.Max(ArrivalDistance, arrivalRange));
    }

    /// <summary>Die Stimme der aktuellen Browser-Auswahl, ohne Zonen- oder Positionspruefung.</summary>
    private BeaconKind BeaconKindForSelection()
    {
        if (SelectedQuestDestination != null) return BeaconKind.Quest;
        if (SelectedHuntTarget != null) return BeaconKind.Enemy;
        // Blaumagie: bei einem Instanz-Zauber ist das Laufziel die Tuer, also
        // klingt es auch wie eine. Ein Weltziel in dieser Zone hat gar kein
        // Laufziel (das Sheet fuehrt nur das Gebiet), es kommt hier nie an.
        if (SelectedBlueMagicTarget is { Kind: AozSourceKind.Duty }) return BeaconKind.DutyEntrance;
        if (SelectedDutyEntrance != null) return BeaconKind.DutyEntrance;
        if (SelectedPlaceDestination is { } p)
            return p.IsZoneTransition ? BeaconKind.Transition
                 : p.TypeLabel is "Ätheryt" or "Aethernet" ? BeaconKind.Aetheryte
                 : p.IsWaterSpot ? BeaconKind.Gathering
                 : BeaconKind.Object;
        return BeaconKind.Object;
    }

    /// <summary>One line when the guide starts. A floor gap must not sound like
    /// the quest itself is the point being reached.</summary>
    private string GuideStartSpeech(float ceilingDetour)
    {
        if (_walkMillDoorReal != null)
            return _walkMillDoorStraight
                ? AccessibilityStrings.MillDoorStraight(_walkTargetName)
                : AccessibilityStrings.MillDoorApproach(_walkTargetName);

        if (_walkRecordedLower)
            return AccessibilityStrings.MillStair(_walkTargetName);

        if (_walkFloorGapReal is { } real)
        {
            var rise = real.Y - (_objectTable.LocalPlayer?.Position.Y ?? real.Y);
            return _walkFloorGapDescent
                ? AccessibilityStrings.WalkingToDescent(_walkTargetName) + AccessibilityStrings.TargetHeight(rise)
                : AccessibilityStrings.WalkingToNoStoreyLink(_walkTargetName, rise);
        }

        return _walkCeilingDestination != null
            ? AccessibilityStrings.WalkGuideOnBelowLedge(_walkTargetName, ceilingDetour)
            : AccessibilityStrings.WalkGuideOn(_walkTargetName);
    }

    private void StartWalkGuide(ulong targetId, string name, Vector3 destination, float arrivalRange)
    {
        // Steht das Ziel unter etwas Begehbarem, fuehrt der Peil-Ton sonst aufs
        // Dach darueber - der Ton kennt nur einen Punkt, und die Wegsuche macht aus
        // dem Ziel dasselbe Bruecken-Deck wie beim Auto-Lauf. Dieselbe Frage, damit
        // beide Wege am selben Fleck ankommen.
        var ceilingDetour = 0f;
        _walkCeilingDestination = null;
        _walkFloorGapReal = null;
        _walkFloorGapDescent = false;
        _walkMillDoorReal = null;
        _walkMillDoorStraight = false;
        _walkRecordedLower = false;
        _walkStairIndex = 0;
        var guidePlayer = _objectTable.LocalPlayer;
        if (guidePlayer != null
            && GorgagneDoor.NeedsCrossing((ushort)_clientState.TerritoryType, guidePlayer.Position, destination))
        {
            _walkMillDoorReal = destination;
            _walkMillDoorArrival = arrivalRange;
            var atDoor = GorgagneDoor.OnRecordedSpan(guidePlayer.Position)
                         || Vector3.Distance(guidePlayer.Position, GorgagneDoor.Outside) <= GorgagneDoor.EntryMetres;
            destination = atDoor ? GorgagneDoor.Inside : GorgagneDoor.Outside;
            _walkMillDoorStraight = atDoor;
            arrivalRange = GorgagneDoor.EntryMetres;
            targetId = 0;
            _log.Info($"[Tuer] Gehhilfe: {name} hinter der Muehlentuer. Fuehre nach " +
                      $"({destination.X:F1}|{destination.Y:F1}|{destination.Z:F1}), gerade={atDoor}.");
        }
        else if (guidePlayer != null
                 && GorgagneDoor.WalkLowerPoint((ushort)_clientState.TerritoryType, guidePlayer.Position, destination))
        {
            _walkRecordedLower = true;
            _walkStairIndex = GorgagneDoor.StairStart(guidePlayer.Position);
            destination = GorgagneDoor.Stair[_walkStairIndex];
            arrivalRange = _walkStairIndex == GorgagneDoor.Stair.Length - 1
                ? GorgagneDoor.FightRadius
                : GorgagneDoor.EntryMetres;
            targetId = 0;
            _log.Info($"[Treppe] Gehhilfe: {name}, Punkt {_walkStairIndex + 1} von {GorgagneDoor.Stair.Length} " +
                      $"({destination.X:F1}|{destination.Y:F1}|{destination.Z:F1}).");
        }
        else if (AutoWalk is { } walk && guidePlayer != null
            && walk.TryApproachOnThisFloor(guidePlayer.Position, destination, out var floorWalk, out var descent))
        {
            _log.Info($"[Abgang] Gehhilfe: {name} liegt auf einer anderen Etage " +
                      $"({destination.Y:F1}). Fuehre zu ({floorWalk.X:F1}|{floorWalk.Y:F1}|{floorWalk.Z:F1}), " +
                      $"Oeffnung={descent}.");
            _walkFloorGapReal = destination;
            _walkFloorGapDescent = descent;
            destination = floorWalk;
            targetId = 0;
        }
        else if (AutoWalk is { } ceilingWalk && ceilingWalk.TryStepOutFromUnderCeiling(destination, out var ground, out var lift))
        {
            ceilingDetour = Vector3.Distance(destination, ground);
            _log.Info($"[Vorsprung] Gehhilfe: {name} ({destination.X:F1}|{destination.Y:F1}|{destination.Z:F1}) liegt " +
                      $"{lift:F1} m unter dem Netz - fuehre stattdessen zu " +
                      $"({ground.X:F1}|{ground.Y:F1}|{ground.Z:F1}), {ceilingDetour:F1} m daneben.");
            _walkCeilingDestination = destination;
            destination = ground;
            // Sonst zoege WalkGuideFrame die Objektposition jeden Frame zurueck.
            targetId = 0;
        }

        _walkGuideActive = true;
        _walkBeaconKey = ++_walkBeaconKeyCounter;
        _walkTargetId = targetId;
        _walkTargetName = name;
        _walkDestPosition = destination;
        _walkArrivalRange = arrivalRange;
        // Not MinValue: an immediate first repeat would interrupt the
        // "Gehhilfe an" line and the route preview (V4.42 lesson: competing
        // interrupt-speakers cut each other off).
        _lastGuideTick = DateTime.UtcNow;
        ClearRoute();
        ResetApproachTracking(_objectTable.LocalPlayer?.Position ?? destination, destination);
        _guideMeshEndAnnounced = false;
        _beacon.Start();
        // Eine Zeile, nicht zwei: ein zweiter Interrupt direkt danach schnitte die
        // erste ab (V4.42).
        _tolk.SpeakInterrupt(GuideStartSpeech(ceilingDetour));
        _log.Info($"[Nav] Gehhilfe: gestartet zu {name} (id={targetId:X}, ankunft={arrivalRange:F1})");

        var player = _objectTable.LocalPlayer;
        if (_walkMillDoorStraight)
            _log.Info("[Tuer] Gehhilfe: geradeaus, ohne Wegenetz.");
        else if (_config.WalkGuideRouteMode && player != null)
            RequestRoute(player.Position, isReroute: false);
        else if (!_config.WalkGuideRouteMode)
            _log.Info("[Nav] Gehhilfe: Routen-Modus per Config aus, Luftlinie.");
    }

    private void StopWalkGuide()
    {
        _walkGuideActive = false;
        // Stop, nicht Idle: mit dem Ende der Gehhilfe endet der Ton, und bis zum
        // naechsten Lauf vergehen Minuten - das Geraet hat solange nichts offen zu
        // haben. Die alte Begruendung ("im naechsten Frame uebernimmt der
        // Ziel-Peilton") gilt nicht mehr, seit der Ton an einen LAUF gebunden ist
        // und nicht mehr an ein anvisiertes Ziel. Ausfuehrlich steht das an der
        // gleichlautenden Stelle in UpdateTargetBeacon.
        //
        // Hier UND dort, obwohl das Gatter es im naechsten Frame ohnehin taete:
        // "aus" muss im selben Moment aus sein, in dem es der Spieler ausschaltet.
        _beacon.Stop();
        ClearRoute();
    }

    private void ClearRoute()
    {
        _route = null;
        _routeCursor = 0;
        // Der naechste Lauf faengt frisch an: sonst schwiege seine erste Etappe,
        // wenn sie zufaellig dorthin zeigt wie die letzte des vorigen.
        _lastSpokenLeg = null;
        _routeTask = null;
        _computeAnnounced = false;
        _stagingActive = false;
        _lastStagePoint = null;
        _stageAnnounced = false;
    }

    /// <summary>Stops the walk guide without announcement (the auto-walk takes over the beacon).</summary>
    public void StopWalkGuideQuiet()
    {
        if (!_walkGuideActive) return;
        StopWalkGuide();
        _log.Info("[Nav] Gehhilfe: durch Auto-Lauf abgelöst.");
    }

    /// <summary>
    /// Queues a pathfind from <paramref name="from"/> to the current guide
    /// destination, or to <paramref name="stageTarget"/> when a V5.97 stage
    /// (Zwischenziel) is being routed instead of the real destination. Falls
    /// back to straight-line guidance (with one spoken notice on the initial
    /// request) when vnavmesh is unavailable.
    /// </summary>
    private void RequestRoute(Vector3 from, bool isReroute, Vector3? stageTarget = null)
    {
        if (_routeTask != null) return; // one pending query at a time

        // Tolerance = the range the guide itself calls "arrived". Guide targets
        // are map markers and object positions, which routinely sit a little off
        // the walkable surface; without this the query insists on the exact
        // point and returns nothing, and the guide drops to straight-line mode
        // for a destination it could perfectly well have routed to. A stage
        // target already sits ON the mesh (NearestPointReachable), so it needs
        // no tolerance.
        var task = stageTarget is { } stage
            ? _routes.RequestPath(from, stage, 0f)
            : _routes.RequestPath(from, _walkDestPosition, _walkArrivalRange);
        if (task == null)
        {
            if (!isReroute)
            {
                _tolk.Speak(AccessibilityStrings.NoNavmeshStraightLine);
                _log.Info("[Nav] Gehhilfe: Nav.Pathfind nicht verfügbar, Luftlinien-Modus.");
            }
            return;
        }
        _routeTask = task;
        _routeTaskIsReroute = isReroute;
        _pendingStageTarget = stageTarget;
        _routeRequestedAt = DateTime.UtcNow;
        _lastRerouteAt = DateTime.UtcNow;
    }

    /// <summary>Set right before a stage pathfind is queued, consumed by
    /// <see cref="PollRouteTask"/> once it completes - a stage route's
    /// <see cref="_routeDest"/> is the stage point, not the real destination.</summary>
    private Vector3? _pendingStageTarget;

    /// <summary>Adopts a finished pathfind: initial routes speak the compass
    /// preview, re-routes stay quiet unless the immediate direction changed.</summary>
    private void PollRouteTask(IGameObject player)
    {
        var task = _routeTask;
        if (task == null) return;
        if (!task.IsCompleted)
        {
            // Explain a noticeably long computation once (fresh zones can
            // still be building mesh tiles).
            if (!_computeAnnounced && (DateTime.UtcNow - _routeRequestedAt).TotalSeconds > 1)
            {
                _computeAnnounced = true;
                _tolk.Speak(AccessibilityStrings.ComputingRoute);
            }
            return;
        }
        _routeTask = null;
        _computeAnnounced = false;

        List<Vector3>? waypoints = null;
        if (task.IsCompletedSuccessfully)
            waypoints = task.Result;
        else
            _log.Warning("[Nav] Gehhilfe: Pathfind-Task nicht erfolgreich: " +
                         (task.Exception?.GetBaseException().Message ?? "abgebrochen"));

        if (waypoints == null || waypoints.Count == 0)
        {
            // No route (separate mesh islands, jump-only gaps): keep the old
            // route if this was a re-route, otherwise guide straight-line.
            if (_route == null && !_routeTaskIsReroute)
            {
                _tolk.Speak(AccessibilityStrings.NoPathStraightLine(_places.BuildNoPathHint(_walkDestPosition)));
                _log.Info("[Nav] Gehhilfe: kein Weg gefunden, Luftlinien-Modus.");
            }
            return;
        }

        // Kompass, wie alles Gesprochene seit 2026-08-23. Fuer den Vergleich
        // "hat sich die Richtung geaendert?" ist er sogar der bessere Massstab:
        // die relative Angabe wechselte schon, wenn der Spieler sich nur drehte,
        // ohne dass die Route eine andere geworden waere.
        // Segment-Ende, wie Ton und Ausricht-Taste (siehe CurrentGuidePoint) -
        // sonst meldet ein Re-Routing eine Richtung, die der Ton nicht zeigt.
        var previousDirection = _route != null && _routeCursor < _route.Count
            ? RouteService.CompassAdjective(
                  player.Position,
                  _route[RouteService.SegmentEndIndex(player.Position, _route, _routeCursor)])
            : null;

        _route = waypoints;
        _routeCursor = 0;
        // V5.97: eine Etappen-Route zielt auf das Zwischenziel, nicht auf das
        // echte Gehhilfe-Ziel - _walkDestPosition bleibt unveraendert, damit
        // Ankunfts-/Netzende-Pruefungen weiter gegen das ECHTE Ziel urteilen.
        var stage = _pendingStageTarget;
        _pendingStageTarget = null;
        _stagingActive = stage.HasValue;
        _routeDest = stage ?? _walkDestPosition;
        var approachTarget = stage ?? _walkDestPosition;
        // The first waypoint is the start position - skip everything already in reach.
        AdvancePastReachedWaypoints(player, announce: false);
        // A fresh route deserves a fresh verdict: judging approach against the
        // old route's best distance would condemn a detour that starts by
        // walking away from the destination.
        ResetApproachTracking(player.Position, approachTarget);

        if (stage.HasValue)
        {
            // Etappen-Ansage statt Routen-Vorschau: die Etappe selbst ist kein
            // Ort, den der Spieler kennt oder wissen muss ("Weg zu (x|y|z)"
            // waere sinnlos) - eine einzige Zeile genuegt, der Ton fuehrt den
            // Rest. NUR EINMAL PRO LAUF (nicht bei jeder weiteren Etappe) -
            // sonst meldete ein Fernziel mit drei Netzluecken dieselbe Zeile
            // dreimal, ohne dass sich fuer den Spieler etwas geaendert haette.
            if (!_routeTaskIsReroute && !_stageAnnounced)
            {
                _stageAnnounced = true;
                _tolk.SpeakInterrupt(AccessibilityStrings.WalkGuideStaging);
            }
            _log.Info($"[Nav] Gehhilfe: Etappen-Route zu ({_routeDest.X:F0}|{_routeDest.Y:F0}|{_routeDest.Z:F0}), " +
                      $"{waypoints.Count} Wegpunkte, echtes Ziel noch " +
                      $"{Vector3.Distance(_routeDest, _walkDestPosition):F0} m entfernt.");
        }
        else if (!_routeTaskIsReroute)
        {
            // A "route" that is nothing but the appended destination is not a
            // route at all (see the mesh-end constants above). Announcing it
            // produced "Weg zu Infame Informanten, 466 Meter: 466 Meter nach
            // Süden" for a corridor that does not exist (log 2026-08-10
            // 19:32:31). Stay QUIET rather than claim "no path": on open ground
            // a genuine straight run looks exactly the same from here, and
            // CheckMeshEnd tells the truth as soon as the player actually walks.
            if (RouteIsOnlyAppendedDestination(Vector3.Distance(player.Position, _walkDestPosition)))
                _log.Info("[Nav] Gehhilfe: Route besteht nur aus dem angehängten Ziel - keine Routen-Vorschau.");
            else
                _tolk.Speak(_routes.DescribeRoute(_walkTargetName, waypoints));
        }
        else if (_route != null && _routeCursor < _route.Count)
        {
            // Guide rule: after a quiet re-route speak one line ONLY when the
            // immediate direction actually changed.
            var newDirection = RouteService.CompassAdjective(
                player.Position,
                _route[RouteService.SegmentEndIndex(player.Position, _route, _routeCursor)]);
            if (newDirection != previousDirection)
                _tolk.SpeakInterrupt(AccessibilityStrings.NewRoute(newDirection));
            _log.Info($"[Nav] Gehhilfe: Route neu berechnet ({waypoints.Count} Wegpunkte).");
        }
    }

    /// <summary>Runs every frame while the walk guide is active.</summary>
    private void WalkGuideFrame(IGameObject player)
    {
        // Destination refresh: objects move (NPCs); marker positions are fixed.
        if (_walkTargetId != 0)
        {
            var obj = _objectTable.FirstOrDefault(o => o.GameObjectId == _walkTargetId);
            if (obj == null)
            {
                StopWalkGuide();
                _tolk.SpeakInterrupt(AccessibilityStrings.WalkTargetLost);
                _log.Info($"[Nav] Gehhilfe: Ziel {_walkTargetId:X} nicht mehr in der ObjectTable.");
                return;
            }
            _walkDestPosition = obj.Position;
        }

        var distance = Vector3.Distance(player.Position, _walkDestPosition);
        // The last stair point can sit inside the arrival radius while the
        // character is still a storey above it. That is not the fight.
        var stairAbove = _walkRecordedLower
            && _walkStairIndex >= GorgagneDoor.Stair.Length - 1
            && FloorGap.IsOtherStorey(player.Position.Y, GorgagneDoor.Stair[^1].Y);
        if (distance <= _walkArrivalRange && !stairAbove)
        {
            // The mill door is not the quest. Keep the guide and aim it at the
            // next piece. An arrival tone here would say the quest was reached.
            if (_walkMillDoorReal is { } doorReal)
            {
                if (_walkMillDoorStraight || GorgagneDoor.IsPastDoor(player.Position))
                {
                    var name = _walkTargetName;
                    var range = _walkMillDoorArrival;
                    _walkMillDoorReal = null;
                    _walkMillDoorStraight = false;
                    StartWalkGuide(0, name, doorReal, range);
                    return;
                }

                _walkDestPosition = GorgagneDoor.Inside;
                _walkArrivalRange = GorgagneDoor.EntryMetres;
                _walkMillDoorStraight = true;
                _walkTargetId = 0;
                ClearRoute();
                ResetApproachTracking(player.Position, GorgagneDoor.Inside);
                _guideMeshEndAnnounced = false;
                _lastGuideTick = DateTime.UtcNow;
                FacingService.FaceTowards(player, GorgagneDoor.Inside);
                _tolk.SpeakInterrupt(AccessibilityStrings.MillDoorStraight(_walkTargetName));
                _log.Info("[Tuer] Gehhilfe: geradeaus durch die Tuer.");
                return;
            }

            if (_walkRecordedLower && _walkStairIndex < GorgagneDoor.Stair.Length - 1)
            {
                _walkStairIndex++;
                var next = GorgagneDoor.Stair[_walkStairIndex];
                _walkDestPosition = next;
                _walkArrivalRange = _walkStairIndex == GorgagneDoor.Stair.Length - 1
                    ? GorgagneDoor.FightRadius
                    : GorgagneDoor.EntryMetres;
                _walkTargetId = 0;
                ClearRoute();
                ResetApproachTracking(player.Position, next);
                _guideMeshEndAnnounced = false;
                _lastGuideTick = DateTime.UtcNow;
                FacingService.FaceTowards(player, next);
                _log.Info($"[Treppe] Gehhilfe: Punkt {_walkStairIndex + 1} von {GorgagneDoor.Stair.Length}.");
                return;
            }

            _walkRecordedLower = false;
            StopWalkGuide();
            _cue.PlayArrivalTone();

            // Umgeleitet, weil das Ziel unter einem Vorsprung steht: der Weg ist zu
            // Ende, das Ziel aber noch ein Stueck weiter. Wie beim Auto-Lauf sagt
            // die Ansage beides, und gedreht wird aufs echte Ziel.
            if (_walkCeilingDestination is { } real)
            {
                var gap = Vector3.Distance(player.Position, real);
                var bearing = RouteService.CompassWord(player.Position, real);
                _tolk.SpeakInterrupt(AccessibilityStrings.ArrivedBelowLedge(_walkTargetName, gap, bearing));
                FacingService.FaceTowards(player, real);
                _log.Info($"[Nav] Gehhilfe: unter dem Vorsprung angekommen, dist={distance:F1}, " +
                          $"Ziel noch {gap:F1} m nach {bearing}.");
                return;
            }

            if (_walkFloorGapReal is { } gapTarget)
            {
                var rise = gapTarget.Y - player.Position.Y;
                var flat = Vector2.Distance(
                    new Vector2(player.Position.X, player.Position.Z),
                    new Vector2(gapTarget.X, gapTarget.Z));
                var bearing = RouteService.CompassWord(player.Position, gapTarget);
                _tolk.SpeakInterrupt(_walkFloorGapDescent
                    ? AccessibilityStrings.DescentHere(_walkTargetName, flat, bearing, rise)
                    : AccessibilityStrings.NoStoreyLinkMeasured(_walkTargetName, flat, bearing, rise));
                FacingService.FaceTowards(player, gapTarget);
                _log.Info($"[Nav] Gehhilfe: andere Etage, dist={distance:F1}, Oeffnung={_walkFloorGapDescent}.");
                return;
            }

            _tolk.SpeakInterrupt(AccessibilityStrings.TargetReached(_walkTargetName));
            // Same promise as the auto-walk: arriving means standing there AND
            // facing it, so walking forward or interacting just works. On the way
            // the beacon stays in charge of the direction - the player steers.
            FacingService.FaceTowards(player, _walkDestPosition);
            _log.Info($"[Nav] Gehhilfe: Ziel erreicht, dist={distance:F1}");
            return;
        }

        var now = DateTime.UtcNow;
        TrackApproach(player.Position, distance, now);

        PollRouteTask(player);

        if (_route != null)
        {
            AdvancePastReachedWaypoints(player, announce: true);
            CheckReroute(player);
            CheckMeshEnd(player, distance, now);
        }

        // V5.97 Etappen-Strategie: die Etappe selbst wurde eben durchlaufen
        // (AdvancePastReachedWaypoints hat _route auf null gesetzt, weil ihr
        // letzter Wegpunkt erreicht ist) - das echte Ziel ist laut der
        // Ankunftspruefung oben aber noch weit weg. Statt jetzt auf
        // Luftlinie zu fallen (die ueber die naechste, noch unbekannte
        // Netzluecke ohnehin falsch zeigen wuerde), wird sofort die naechste
        // Etappe angefordert - lautlos, denn "Ziel weit entfernt" wurde schon
        // bei der ersten Etappe gesagt.
        if (_route == null && _stagingActive && _routeTask == null)
        {
            _stagingActive = false;
            _log.Info("[Nav] Gehhilfe: Etappe erreicht, fordere naechste Etappe/Rest-Route an.");
            RequestStagedRoute(player.Position, isReroute: false);
        }

        // DER PEILPUNKT IST DAS SEGMENT-ENDE, NICHT DER NAECHSTE ROHE WEGPUNKT.
        //
        // Vorher sprang er bei jedem passierten Wegpunkt weiter, und weil der
        // naechste woanders liegt, riss die Ausrichtung jedes Mal auf: einrasten,
        // drei Meter laufen, ausrasten, neu ausrichten. Gemessen 2026-08-23 an
        // einer Route mit 5 Wegpunkten auf 72 m - `rot` blieb dabei unveraendert,
        // es lag also nie am Spieler. Jetzt zeigt der Ton dorthin, wo der Weg
        // wirklich abbiegt (siehe RouteService.SegmentEndIndex); dieselbe Route
        // hat damit 2 Peilpunkte statt 5.
        //
        // DER TON REISST DABEI NICHT AB, und das ist Bedingung des Users:
        // `targetKey` bleibt ueber die ganze Gehhilfe `_walkBeaconKey`. Nur ein
        // WECHSEL dieses Schluessels laesst BeaconService den Takt abbrechen und
        // neu ansetzen - ein wandernder Peilpunkt unter demselben Schluessel
        // veraendert lediglich Winkel und Lautstaerke, fortlaufend und ohne Luecke.
        var guidePoint = _route != null && _routeCursor < _route.Count
            ? _route[RouteService.SegmentEndIndex(player.Position, _route, _routeCursor)]
            : _walkDestPosition;
        var guideDist = Vector3.Distance(player.Position, guidePoint);
        var relAngle = RelativeAngle(player, guidePoint);
        // LAUTSTAERKE NACH DEM PEILPUNKT, NICHT NACH DER RESTSTRECKE - geaendert
        // 2026-08-23 auf Vorschlag des Users ("vielleicht sollten wir die
        // Entfernung ueber die Wegpunkte machen").
        //
        // Vorher stand hier `distance`, also der Weg bis zum ZIEL, mit der
        // Begruendung "Wegpunkte sind immer nah, der Ton waere sonst dauernd
        // laut". Was dabei uebersehen wurde, zeigt das Log vom 15:27:
        //     dist=10,0  zielDist=701,0  relAngle=0
        // Der Peilpunkt lag 10 m entfernt, gerechnet wurde mit 701 m - und bei
        // der Entfernung greift die Untergrenze von 15 % aus
        // BeaconService.Update. Auf einer langen Route ist der Ton damit ueber
        // die gesamte Strecke praktisch stumm, genau dort, wo man ihn am
        // laengsten braucht. Der User meldete es als *"beim Laufen hab ich jetzt
        // keinen Ton, es sei denn das Ziel ist weiter weg"*.
        //
        // Das alte Gegenargument traegt nicht: der Ton ist ohnehin NUR hoerbar,
        // wenn die Ausrichtung nicht stimmt (sonst schweigt er). Laut ist er
        // also genau dann, wenn eine Korrektur faellig ist - das ist kein
        // Uebermass, sondern der Zweck. Wie weit es noch ist, sagt die Sprache.
        //
        // `arrived` bleibt bewusst am ZIEL haengen: es beantwortet "bin ich da",
        // und das entscheidet die Reststrecke, nicht der naechste Knick.
        _beacon.Update(relAngle, guideDist, _walkBeaconKind,
                       arrived: distance <= _walkArrivalRange, targetKey: _walkBeaconKey);

        // Reassurance repeat between waypoint events; the beacon carries the
        // direction continuously in the frames between. After the mesh ended we
        // keep the slower route cadence: the straight-line rhythm exists for
        // short final approaches, and at 469 m remaining it would repeat the
        // same line every 2 s with nothing new to say.
        var interval = _route != null || _guideMeshEndAnnounced ? RouteSpeakIntervalS : StraightSpeakIntervalS;
        if ((DateTime.UtcNow - _lastGuideTick).TotalSeconds < interval) return;
        _lastGuideTick = DateTime.UtcNow;

        // Gesprochen wird die Himmelsrichtung, gefuehrt wird ueber den Ton. Der
        // Ton steht direkt darueber und bekommt weiter relAngle - das ist die
        // Arbeitsteilung seit 2026-08-23: die Sprache sagt, WO der Wegpunkt
        // liegt, der Ton sagt, ob man richtig steht.
        _tolk.SpeakInterrupt($"{FormatDistance(guideDist)}, " +
                             $"{RouteService.CompassAdjective(player.Position, guidePoint)}" +
                             $"{VerticalHint(player, guidePoint)}.");
        _log.Info($"[Nav] Gehhilfe: dist={guideDist:F1} zielDist={distance:F1} relAngle={relAngle:F0} " +
                  $"wp={_routeCursor}/{_route?.Count ?? 0} rot={player.Rotation:F2}");
    }

    /// <summary>
    /// Turns the player to where the walk guide is steering, once per press.
    /// Without a walk guide, only reads the current game target's position;
    /// neither the character nor the camera is turned in that case.
    /// Built for MANUAL walking: the guide says "24 Meter, leicht rechts", but
    /// finding that heading by ear costs time at every corner.
    /// <para>
    /// BOTH the character rotation and the camera direction are set, because
    /// which of the two steers walking depends on the movement mode - standard
    /// walks where the CAMERA looks, legacy where the CHARACTER looks - and the
    /// structs do not say which is active. The mode is logged so the first press
    /// settles it and the loser can be dropped afterwards.
    /// </para>
    /// <para>
    /// The character angle is exact: the blick vector is (sin, cos) in XZ, so the
    /// target rotation is atan2(dx, dz) - the same convention
    /// <see cref="RelativeAngle"/> is built on and that was verified in-game
    /// 2026-07-10. The camera field <c>Camera.DirH</c> (ilspycmd 2026-08-12) is
    /// set to the SAME angle, which ASSUMES both use one convention. That
    /// assumption is not verified yet, which is why the log prints the camera's
    /// own DirH next to the character rotation BEFORE anything is written: one
    /// press with the camera behind the player shows whether the two agree.
    /// </para>
    /// </summary>
    public unsafe void FaceGuideDirection()
    {
        var player = _objectTable.LocalPlayer;
        if (player == null) return;

        var guidePoint = CurrentGuidePoint;
        if (guidePoint == null)
        {
            // Reading a target needs no route and must never change facing.
            AnnounceSelectedTargetDirection();
            return;
        }

        var target = guidePoint.Value;
        var dx = target.X - player.Position.X;
        var dz = target.Z - player.Position.Z;
        if (Math.Abs(dx) < 0.01f && Math.Abs(dz) < 0.01f)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.FaceAlreadyThere);
            return;
        }

        var targetRotation = (float)Math.Atan2(dx, dz);
        var distance       = Vector3.Distance(player.Position, target);

        // Movement mode: 0 = standard (camera-relative), 1 = legacy - read from
        // the game's own config rather than assumed.
        var moveMode = _gameConfig.UiControl.TryGetUInt("MoveMode", out var mm) ? (int)mm : -1;

        var camera  = CameraManager.Instance();
        var gameCam = camera != null ? camera->Camera : null;
        var dirHBefore = gameCam != null ? gameCam->DirH : float.NaN;

        _log.Info($"[Face] vorher: rot={player.Rotation:F3} dirH={dirHBefore:F3} " +
                  $"ziel={targetRotation:F3} dist={distance:F1} moveMode={moveMode}");

        // Shared with the automatic turn on arrival (AutoWalkService) so both keep
        // writing the same two fields with the same convention.
        FacingService.FaceTowards(player, target);

        _log.Info($"[Face] nachher: rot={((CSGameObject*)player.Address)->Rotation:F3} " +
                  $"dirH={(gameCam != null ? gameCam->DirH : float.NaN):F3}");

        _tolk.SpeakInterrupt(AccessibilityStrings.FaceAligned(FormatDistance(distance)));
    }

    /// <summary>Reads the current hard/soft target without tracking, routing or turning.</summary>
    private void AnnounceSelectedTargetDirection()
    {
        var target = _targetManager.Target ?? _targetManager.SoftTarget;
        if (target == null)
        {
            _log.Info("[Nav] Numpad5: no guide, browser destination, game target or active walk");
            _tolk.SpeakInterrupt(AccessibilityStrings.FaceNoRoute);
            return;
        }

        var name = _enemyMarkers.SpokenPrefix(target) + _objectNames.Describe(target);
        AnnounceDestinationDirection(name, target.Position);
        _log.Info($"[Nav] Numpad5 game target: id={target.GameObjectId:X}, no turn");
    }

    /// <summary>Reads a destination without moving, targeting or starting navigation.
    /// Map markers have no reliable altitude, so read their horizontal distance only.</summary>
    public void AnnounceDestinationDirection(string name, Vector3 position, bool heightIsGuess = false)
    {
        var player = _objectTable.LocalPlayer;
        if (player == null) return;
        var distance = heightIsGuess
            ? Distance2D(player.Position, position)
            : Vector3.Distance(player.Position, position);
        var sameHorizontalPosition = Distance2D(player.Position, position) < 1f;
        var direction = sameHorizontalPosition
            ? AccessibilityStrings.TargetSameHorizontalPosition
            : CalculateDirection(player, position);
        _tolk.SpeakInterrupt(AccessibilityStrings.TargetDirection(
            name, FormatDistance(distance), direction) +
            (heightIsGuess ? "" : AccessibilityStrings.TargetHeight(position.Y - player.Position.Y)));
        _log.Info($"[Nav] Numpad5 destination read: '{name}', dist={distance:F1}, heightIsGuess={heightIsGuess}, no turn");
    }

    /// <summary>
    /// Where the walk guide is currently steering - das Ende des laufenden
    /// Segments, solange eine Route existiert, sonst das Ziel selbst. Null, wenn
    /// keine Gehhilfe laeuft.
    ///
    /// <para>
    /// ES MUSS DERSELBE PUNKT SEIN, AUF DEN DER TON ZEIGT. Als der Ton am
    /// 2026-08-23 auf das Segment-Ende umgestellt wurde, blieb diese Property auf
    /// dem naechsten ROHEN Wegpunkt stehen - und damit drehte die Ausricht-Taste
    /// (Numpad5) den Spieler in eine andere Richtung, als der Ton anzeigte. Der
    /// Ton wurde nach dem Ausrichten folgerichtig nicht still, weil der Spieler
    /// nach der Drehung tatsaechlich falsch stand. Gemeldet vom User noch am
    /// selben Tag: *"wenn ich mich mit Numpad5 automatisch ausrichte geht der Ton
    /// nicht mit"*.
    /// </para>
    ///
    /// <para>
    /// MERKSATZ: Ton, gesprochene Richtung und Ausricht-Taste beantworten
    /// dieselbe Frage - "wo geht es lang". Sie muessen aus derselben Quelle
    /// kommen; drei Antworten auf eine Frage sind fuer einen blinden Spieler
    /// nicht auseinanderzuhalten.
    /// </para>
    /// </summary>
    private Vector3? CurrentGuidePoint
    {
        get
        {
            if (!_walkGuideActive) return null;
            if (_route == null || _routeCursor >= _route.Count) return _walkDestPosition;

            // Ohne Spieler kein Segment - dann bleibt der Rohpunkt die ehrlichste
            // Auskunft, denn das Segment beginnt bei der Spielerposition.
            var player = _objectTable.LocalPlayer;
            return player == null
                ? _route[_routeCursor]
                : _route[RouteService.SegmentEndIndex(player.Position, _route, _routeCursor)];
        }
    }

    /// <summary>
    /// Moves the route cursor. A waypoint within <see cref="WaypointReachRadius"/>
    /// counts as reached (cue + fresh spoken leg). Skip-ahead advances SILENTLY
    /// when the player is already within reach of a later waypoint or clearly
    /// closer to the next one than the current corner is - a player who cuts a
    /// corner must not be told to walk backwards. After the last waypoint the
    /// guide homes in on the destination directly.
    /// </summary>
    private void AdvancePastReachedWaypoints(IGameObject player, bool announce)
    {
        var route = _route;
        if (route == null) return;

        var advanced = false;
        var genuineReach = false;

        while (_routeCursor < route.Count)
        {
            if (Vector3.Distance(player.Position, route[_routeCursor]) <= WaypointReachRadius)
            {
                _routeCursor++;
                advanced = true;
                genuineReach = true;
                continue;
            }

            // Skip-ahead (a): within reach of a LATER waypoint - jump past it.
            var skipTo = -1;
            var lookEnd = Math.Min(route.Count, _routeCursor + 1 + SkipAheadLookahead);
            for (var i = _routeCursor + 1; i < lookEnd; i++)
            {
                if (Vector3.Distance(player.Position, route[i]) <= WaypointReachRadius)
                    skipTo = i + 1;
            }
            if (skipTo > 0)
            {
                _routeCursor = skipTo;
                advanced = true;
                continue;
            }

            // Skip-ahead (b): measurably closer to the NEXT waypoint than the
            // current one is - the corner was cut, drop the corner point.
            if (_routeCursor + 1 < route.Count
                && Vector3.Distance(player.Position, route[_routeCursor + 1]) + 1f
                   < Vector3.Distance(route[_routeCursor], route[_routeCursor + 1]))
            {
                _routeCursor++;
                advanced = true;
                continue;
            }

            break;
        }

        if (_routeCursor >= route.Count)
        {
            // All waypoints consumed: home in on the destination directly.
            // The arrival cue/announcement stays with the target-arrival check.
            _route = null;
            _log.Info("[Nav] Gehhilfe: letzter Wegpunkt passiert, Zielanflug.");
            return;
        }

        if (advanced && announce)
        {
            // NUR AN ECHTEN ABBIEGUNGEN, nicht an jedem Rohpunkt. Der Ton peilt
            // seit 2026-08-23 das Segment-Ende an (siehe WalkGuideFrame), und die
            // Sprache muss denselben Punkt meinen - sonst nennt sie eine Richtung,
            // die der Ton gar nicht zeigt.
            //
            // Es loest ausserdem dasselbe Uebermass wie beim Ton: im Log vom
            // 13:18 kamen "4 Meter, suedwestlich" und "3 Meter, suedwestlich"
            // innerhalb von 150 ms nacheinander - zweimal dieselbe Richtung, weil
            // zwei Rohpunkte in derselben Richtung lagen.
            var next = route[RouteService.SegmentEndIndex(player.Position, route, _routeCursor)];
            var dist = Vector3.Distance(player.Position, next);
            var sameLeg = _lastSpokenLeg is { } last
                          && Vector3.DistanceSquared(last, next) < 0.01f;
            _lastSpokenLeg = next;

            if (!sameLeg)
            {
                if (genuineReach) _cue.PlayWaypointTone();
                _tolk.SpeakInterrupt($"{FormatDistance(dist)}, " +
                                     $"{RouteService.CompassAdjective(player.Position, next)}" +
                                     $"{VerticalHint(player, next)}.");
                // (FormatDistance/CompassAdjective/VerticalHint are all language-aware.)
            }
            _lastGuideTick = DateTime.UtcNow;
            _log.Info($"[Nav] Gehhilfe: Wegpunkt {(genuineReach ? "erreicht" : "übersprungen")}, " +
                      $"weiter zu {_routeCursor + 1}/{route.Count}, dist={dist:F1}");
        }
    }

    /// <summary>
    /// Re-pathfinds quietly when the player drifted off the current route
    /// segment (exploring, dodging mobs, knockbacks) or the destination itself
    /// moved (wandering NPCs). The guide follows the player, it does not scold.
    /// </summary>
    private void CheckReroute(IGameObject player)
    {
        var route = _route;
        if (route == null || _routeTask != null) return;
        if ((DateTime.UtcNow - _lastRerouteAt).TotalSeconds < RerouteMinIntervalS) return;

        var destMoved = Vector3.Distance(_walkDestPosition, _routeDest) > DriftRerouteDistance;
        var segStart = route[_routeCursor > 0 ? _routeCursor - 1 : 0];
        var drift = DistanceToSegment2D(player.Position, segStart, route[_routeCursor]);
        if (!destMoved && drift <= DriftRerouteDistance) return;

        _log.Info($"[Nav] Gehhilfe: Re-Routing (drift={drift:F1}, zielBewegt={destMoved}).");
        RequestRoute(player.Position, isReroute: true);
    }

    /// <summary>Starts the movement/approach bookkeeping over (guide start, new route).</summary>
    private void ResetApproachTracking(Vector3 playerPosition, Vector3 destination)
    {
        _guideLastPosition = playerPosition;
        _guideLastMoveAt = DateTime.UtcNow;
        _guideBestDistance = Vector3.Distance(playerPosition, destination);
        _guideLastApproachAt = DateTime.UtcNow;
    }

    /// <summary>Records whether the player is walking at all, and whether the
    /// destination is getting closer. Both are needed to tell "the mesh ends
    /// here" apart from "the player is standing still".</summary>
    private void TrackApproach(Vector3 playerPosition, float distance, DateTime now)
    {
        if (Vector3.Distance(playerPosition, _guideLastPosition) >= GuideMovementEpsilon)
        {
            _guideLastPosition = playerPosition;
            _guideLastMoveAt = now;
        }

        if (distance <= _guideBestDistance - GuideApproachEpsilon)
        {
            _guideBestDistance = distance;
            _guideLastApproachAt = now;
        }
    }

    /// <summary>
    /// True when the only waypoint left is the destination vnavmesh appends to
    /// every path whether it is reachable or not - i.e. the walkable corridor is
    /// used up and what remains is a wish. Restricted to distant destinations:
    /// close by, a one-waypoint route is simply the last hop.
    /// </summary>
    private bool RouteIsOnlyAppendedDestination(float distance)
    {
        var route = _route;
        if (route == null || route.Count == 0) return false;
        if (_routeCursor < route.Count - 1) return false;       // real waypoints still ahead
        if (distance <= _walkArrivalRange + GuideNoApproachMinDistance) return false;
        // Guards against a target that walked off since the pathfind: then the
        // last waypoint is the OLD destination, not the appended current one.
        return Vector3.Distance(route[^1], _walkDestPosition) <= _walkArrivalRange;
    }

    /// <summary>
    /// The mesh ends here: nothing is left but the appended destination, the
    /// player IS walking, and they are getting no closer. Before dropping to
    /// straight-line guidance, V5.97 tries a STAGE (Zwischenziel): a reachable
    /// mesh point projected towards the real destination. Only a genuine
    /// straight-line fallback (no stage point found, or the previous stage made
    /// no progress) says so and keeps pointing straight-line - stopping would
    /// only take the guidance away from someone who may well find their own way
    /// down.
    /// </summary>
    private void CheckMeshEnd(IGameObject player, float distance, DateTime now)
    {
        if (_guideMeshEndAnnounced) return;
        if (!RouteIsOnlyAppendedDestination(distance)) return;
        // Standing still proves nothing - the player may be fighting or reading
        // a menu. Only someone actively walking who still gets no closer does.
        if ((now - _guideLastMoveAt).TotalSeconds > GuideMovingWindowS) return;
        if ((now - _guideLastApproachAt).TotalSeconds <= GuideNoApproachS) return;

        if (distance >= _config.WalkGuideStageMinDistance
            && RequestStagedRoute(player.Position, isReroute: false))
        {
            // A stage was found and queued (PollRouteTask speaks "Ziel weit
            // entfernt, führe in Etappen" once it resolves) - the mesh-end
            // notice stays silent, because staging IS the answer to "the mesh
            // ended here", not a fallback that needs explaining on top of it.
            _route = null;
            return;
        }

        _guideMeshEndAnnounced = true;
        _route = null;   // straight-line guidance from here on
        var direction = RouteService.CompassWord(player.Position, _walkDestPosition);
        _log.Info($"[Nav] Gehhilfe: keine Annäherung seit {GuideNoApproachS:F1} s am angehängten Ziel, " +
                  $"dist={distance:F1} - Netz endet hier, weiter in Luftlinie.");
        _tolk.SpeakInterrupt(AccessibilityStrings.GuideMeshEndsHere(distance, direction));
        _lastGuideTick = now;
    }

    /// <summary>
    /// V5.97 Etappen-Strategie: sucht einen erreichbaren Netzpunkt in Richtung
    /// des echten Ziels und fordert dorthin eine Route an. Tastet von
    /// <see cref="Configuration.WalkGuideStageMaxProbe"/> Metern entlang der
    /// Luftlinie abwaerts vor (halbierend), bis <c>NearestPointReachable</c>
    /// einen Punkt liefert, der spuerbar naeher am echten Ziel liegt als die
    /// vorherige Etappe - sonst (kein Fortschritt, z.B. am Rand einer
    /// abgeschlossenen Netz-Insel) wird NICHT erneut gestaged, das ist der
    /// Signal fuer den Luftlinien-Fallback in <see cref="CheckMeshEnd"/>.
    /// </summary>
    private bool RequestStagedRoute(Vector3 from, bool isReroute)
    {
        var nav = AutoWalk?.Navmesh;
        if (nav == null || !nav.IsReady) return false;

        var toDestination = _walkDestPosition - from;
        var totalDist = toDestination.Length();
        if (totalDist < 1f) return false;
        var direction = toDestination / totalDist;

        var probe = MathF.Min(_config.WalkGuideStageMaxProbe, totalDist);
        Vector3? found = null;
        // Halbiert, bis eine Mindestschrittweite unterschritten wird - vier bis
        // fuenf Versuche reichen, um von "ganze Etappe frei" bis "kaum ein Stueck
        // frei" (Sackgasse) abzudecken, ohne bei jedem Frame zehn IPC-Anfragen zu
        // stellen.
        while (probe >= 5f)
        {
            var candidate = from + direction * probe;
            found = nav.NearestPointReachable(candidate, 8f, 15f);
            if (found.HasValue) break;
            probe /= 2f;
        }
        if (!found.HasValue) return false;

        var stage = found.Value;
        // Fortschritts-Wache: eine Etappe, die nicht naeher am echten Ziel liegt
        // als die vorherige, ist keine Etappe - vermeidet ein Pendeln zwischen
        // zwei Punkten am selben Netzrand.
        if (_lastStagePoint is { } last
            && Vector3.Distance(stage, _walkDestPosition) >= Vector3.Distance(last, _walkDestPosition) - 1f)
        {
            _log.Info($"[Nav] Gehhilfe: Etappenpunkt ({stage.X:F0}|{stage.Z:F0}) bringt keinen Fortschritt " +
                      $"gegenueber der vorigen Etappe - Luftlinien-Fallback.");
            return false;
        }

        _lastStagePoint = stage;
        _log.Info($"[Nav] Gehhilfe: Etappenpunkt gefunden bei {probe:F0}/{totalDist:F0} m " +
                  $"({stage.X:F0}|{stage.Y:F0}|{stage.Z:F0}).");
        RequestRoute(from, isReroute, stageTarget: stage);
        return true;
    }

    /// <summary>", aufwärts"/", abwärts" when the guide point sits clearly above
    /// or below the player (stairs, ramps) - plain Y arithmetic on route data.</summary>
    private static string VerticalHint(IGameObject player, Vector3 point)
    {
        var dy = point.Y - player.Position.Y;
        return dy > 1.5f ? AccessibilityStrings.VerticalUp : dy < -1.5f ? AccessibilityStrings.VerticalDown : string.Empty;
    }

    /// <summary>2D point-to-segment distance on XZ (Y is noisy across slopes).</summary>
    private static float DistanceToSegment2D(Vector3 p, Vector3 a, Vector3 b)
    {
        float px = p.X - a.X, pz = p.Z - a.Z;
        float bx = b.X - a.X, bz = b.Z - a.Z;
        var lenSq = bx * bx + bz * bz;
        var t = lenSq > 0f ? Math.Clamp((px * bx + pz * bz) / lenSq, 0f, 1f) : 0f;
        float dx = px - t * bx, dz = pz - t * bz;
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    // ── Routen-Vorschau: Weg ansagen, ohne zu laufen (Strg+Numpad3) ──

    private Task<List<Vector3>>? _previewTask;
    private string _previewName = string.Empty;
    private Vector3 _previewDest;

    /// <summary>
    /// Speaks the turn-by-turn route to a destination without walking:
    /// pathfind, announce, discard. Lets the player build a mental map before
    /// choosing between auto-walk and the manual walk guide.
    /// </summary>
    public void PreviewRoute(Vector3 position, string name)
    {
        var player = _objectTable.LocalPlayer;
        if (player == null) return;

        // Same tolerance as the walk guide, for the same reason: the preview
        // should describe the way there even when the marker itself is a metre
        // off the mesh. It only ever speaks a route - nothing walks on this.
        var task = _routes.RequestPath(player.Position, position, ArrivalDistance);
        if (task == null)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.NoNavmeshPlugin);
            return;
        }
        _previewTask = task;
        _previewName = name;
        _previewDest = position;
        _tolk.SpeakInterrupt(AccessibilityStrings.ComputingRouteTo(name));
    }

    /// <summary>Route preview to the current game target.</summary>
    public void PreviewRouteToTarget()
    {
        var target = _targetManager.Target ?? _targetManager.SoftTarget;
        if (target == null)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.NoTargetSelectN);
            return;
        }
        PreviewRoute(target.Position, target.Name.TextValue);
    }

    /// <summary>Polled every frame from Update (the pathfind runs async).</summary>
    private void PollPreviewTask()
    {
        var task = _previewTask;
        if (task == null || !task.IsCompleted) return;
        _previewTask = null;

        List<Vector3>? waypoints = null;
        if (task.IsCompletedSuccessfully)
            waypoints = task.Result;
        else
            _log.Warning("[Route] Vorschau-Pathfind nicht erfolgreich: " +
                         (task.Exception?.GetBaseException().Message ?? "abgebrochen"));

        if (waypoints == null || waypoints.Count == 0)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.NoPathTo(_previewName, _places.BuildNoPathHint(_previewDest)));
            return;
        }
        _tolk.SpeakInterrupt(_routes.DescribeRoute(_previewName, waypoints));
    }

    /// <summary>", Stufe N, HP X Prozent" fuer Ziele mit Lebenspunkten, sonst "".
    /// Wird sowohl beim Anvisieren ueber die Spieltaste als auch beim Blaettern im
    /// Objekt-Browser angehaengt - vorher kannte nur der erste Weg die HP.</summary>
    private static string DescribeTargetHp(IGameObject target)
    {
        if (target is IBattleChara bc && bc.MaxHp > 0)
            return AccessibilityStrings.TargetLevelHpFragment(bc.Level, bc.CurrentHp, bc.MaxHp);
        return string.Empty;
    }

    /// <summary>
    /// Der Status, den ein bereits gezaehmter Gegner traegt.
    ///
    /// GEMESSEN, nicht geraten (dalamud.log 2026-08-21, Freibrief "Im Namen des
    /// Fortschritts"): um 09:35:51 weist das Spiel einen Beruhigen-Versuch mit
    /// "Der Pyrit-Kobalos ist bereits zahm." ab; zehn Sekunden spaeter liest die
    /// Fang-Sonde an genau diesem Ziel "Status: 213:'Besänftigung'".
    ///
    /// IM SHEET BESTAETIGT (Lumina, installierte Spieldaten, 2026-08-21):
    /// Zeile 213 heisst DE "Besänftigung" / EN "Pacification" und beschreibt sich
    /// selbst als "Zahm und greift nicht mehr an." / "The target is pacified and
    /// will no longer attack." Sie ist die EINZIGE Zeile des ganzen Sheets mit
    /// dem Symbol 216301 - die drei anderen Zeilen, die englisch ebenfalls
    /// "Pacification" heissen (6, 620, 5188), sind der Spieler-Debuff "Pacem"
    /// ("Waffenfertigkeiten können nicht eingesetzt werden", Symbol 215017) und
    /// koennen deshalb nicht mit dieser verwechselt werden.
    ///
    /// Auf die Id geprueft und nicht auf den Text: der Name steht in der Sprache
    /// des Clients, die Id nicht.
    ///
    /// DASS DAS FUER JEDEN FANG GILT und nicht nur fuer den einen gemessenen
    /// Freibrief, ist im Sheet nachgesehen (Spielerfrage 2026-08-21, "kann man
    /// das verallgemeinern"): das Spiel fuehrt GENAU EINE Zaehm-Mechanik. Im
    /// LogMessage-Sheet stehen ihre Meldungen als geschlossener Block 1805-1809
    /// ("... wurde gezähmt. (/)", "... konnte nicht gezähmt werden und verfällt
    /// in Raserei.", "... ist bereits zahm.", "... ist in Raserei verfallen und
    /// lässt sich nicht beruhigen.", "... ist nicht mehr zahm"), und daneben
    /// liegen die beiden EINZIGEN Anleitungen dazu: 1837 fuer das Emote
    /// "Beruhigen" und 1838 fuer den Schluesselgegenstand. Zwei Wege hinein,
    /// eine Mechanik dahinter - und im Status-Sheet gibt es dazu nur dieses eine
    /// Paar.
    ///
    /// UNBELEGT BLEIBT genau ein Glied: dass auch der Weg ueber den
    /// Schluesselgegenstand (1838) denselben Status setzt. Gemessen ist nur der
    /// Emote-Weg. Da es keinen zweiten "zahm"-Status gibt, waere ein eigener
    /// Zustand fuer jenen Weg allerdings ein Sonderfall ohne Zeile im Sheet.
    /// </summary>
    private const uint TamedStatusId = 213;

    /// <summary>
    /// Der Status eines Gegners, an dem ein Besaenftigen MISSLUNGEN ist.
    ///
    /// Zeile 214 liegt im Sheet direkt neben 213 und gehoert sichtbar zu ihr:
    /// DE "Aufstachelung" / EN "Agitation", "Nach misslungener Besänftigung noch
    /// wilder als zuvor." / "Excited by failed pacification. Attack power and
    /// attack magic potency are enhanced." Symbol 216302 gegen 216301 - das Paar
    /// der Fang-Mechanik.
    ///
    /// WARUM ER MITGESPROCHEN WIRD: fuer den Spieler ist er genauso eine Absage
    /// wie "schon zahm", nur aus dem anderen Grund - das Spiel sagt dazu "ist in
    /// Raserei verfallen und lässt sich nicht beruhigen" (LogMessage 1808). Wer
    /// das nicht weiss, laeuft hin und verbraucht einen Versuch an einem Gegner,
    /// der gerade gar nicht zu fangen ist. Und er schlaegt dabei haerter zu.
    /// </summary>
    private const uint AgitatedStatusId = 214;

    /// <summary>
    /// ", schon gezaehmt", wenn der Gegner den Besaenftigungs-Status traegt.
    ///
    /// WARUM (Spielerwunsch 2026-08-21): ein Fang-Freibrief laesst mehr Gegner
    /// stehen, als er verlangt - "Im Namen des Fortschritts" bot elf Pyrit-Kobalos
    /// fuer vier Faenge. Ein gezaehmter verschwindet nicht, verliert keine HP und
    /// heisst weiter genauso; im Log vom 2026-08-21 ist der Spieler deshalb
    /// dreimal zu einem gelaufen, den er schon hatte, und hat es erst an der
    /// Abweisung "ist bereits zahm" gemerkt. Ein sehender Spieler sieht das
    /// Symbol ueber dem Gegner stehen, bevor er losgeht.
    ///
    /// BEWUSST NICHT hinter dem "Ziel angenommen"-Gatter, hinter dem Stufe und
    /// HP stehen: jene beiden stehen in der ZIEL-LEISTE, die bei einer Ablehnung
    /// leer bleibt. Der Besaenftigungs-Status haengt am Gegner selbst und ist
    /// ueber seinem Kopf zu sehen, ohne ihn anzuvisieren.
    ///
    /// ANNAHME, die erst der Test im Spiel bestaetigen kann: dass die
    /// Statusliste auch fuer einen Gegner gefuellt ist, der NICHT anvisiert ist.
    /// Trifft sie nicht zu, spricht die Ansage schlicht nichts - falsch wird sie
    /// dadurch nicht. Der Log-Trace der Freibrief-Gegner schreibt den Zustand je
    /// Gegner mit, dort ist es abzulesen.
    /// </summary>
    private static string DescribeTamed(IGameObject target) => TameRank(target) switch
    {
        TameRankTamed    => AccessibilityStrings.AlreadyTamed,
        TameRankAgitated => AccessibilityStrings.Agitated,
        _                => string.Empty,
    };

    // Wie brauchbar ein Gegner fuer einen Fang gerade ist - kleiner ist besser.
    // Nicht als Enum, weil der Wert unmittelbar als Sortierschluessel dient.
    private const int TameRankReady    = 0;   // nichts im Weg
    private const int TameRankAgitated = 1;   // gerade nicht, spaeter wieder
    private const int TameRankTamed    = 2;   // erledigt, zaehlt nicht noch einmal

    /// <summary>
    /// Der Fang-Zustand eines Gegners als Rang.
    ///
    /// Die Reihenfolge ist die der BRAUCHBARKEIT, nicht die der Schwere: ein
    /// aufgestachelter Gegner kommt VOR einen gezaehmten, weil seine Absage
    /// voruebergehend ist (der Status laeuft ab) und er danach wieder zaehlt -
    /// waehrend ein gezaehmter bereits gezaehlt HAT.
    ///
    /// Nur BattleChara fuehren eine Statusliste; alles andere ist damit immer
    /// <see cref="TameRankReady"/> und faellt aus Ansage und Sortierung heraus.
    /// </summary>
    private static int TameRank(IGameObject target)
    {
        if (target is not IBattleChara bc) return TameRankReady;

        foreach (var status in bc.StatusList)
        {
            // Zahm schlaegt aufgestachelt: sollte ein Gegner wider Erwarten
            // beides tragen, ist "schon erledigt" die Auskunft, die den Spieler
            // davon abhaelt, es noch einmal zu versuchen.
            if (status.StatusId == TamedStatusId) return TameRankTamed;
        }

        foreach (var status in bc.StatusList)
            if (status.StatusId == AgitatedStatusId) return TameRankAgitated;

        return TameRankReady;
    }

    /// <summary>Ob der Gegner den Besaenftigungs-Status traegt.</summary>
    private static bool IsTamed(IGameObject target) => TameRank(target) == TameRankTamed;

    /// <summary>
    /// Leading description for an NPC, spoken BEFORE the name (user request): its
    /// role/title from the ENpcResident sheet ("Marktverwalter", "Wächter" ...)
    /// and whether it currently offers a quest (the "!" nameplate marker a sighted
    /// player sees, from NamePlateIconId). Returns a trailing ", " so callers can
    /// place it in front of the name; "" for non-NPCs / nothing to add.
    /// </summary>
    private unsafe string NpcPrefix(IGameObject obj)
    {
        if (obj.ObjectKind != ObjectKind.EventNpc && obj.ObjectKind != ObjectKind.BattleNpc)
            return string.Empty;

        var parts = new List<string>();

        if (_data.GetExcelSheet<LuminaENpcResident>().TryGetRow(obj.BaseId, out var npc))
        {
            var title = npc.Title.ExtractText();
            if (!string.IsNullOrWhiteSpace(title)) parts.Add(title);
        }

        var iconId = NamePlateIcon(obj);
        var quest  = DescribeQuestMarker(iconId);
        if (!string.IsNullOrEmpty(quest))
        {
            parts.Add(quest);
            _log.Info($"[Nav] NPC {obj.Name.TextValue}: NamePlateIconId={iconId} -> '{quest}'");
        }

        return parts.Count > 0 ? string.Join(", ", parts) + ", " : string.Empty;
    }

    /// <summary>
    /// Maps a nameplate icon id to a quest hint. Ranges are the standard FFXIV
    /// quest markers; the exact id is logged so the mapping can be refined from
    /// real data (available "!" vs. active vs. ready-to-turn-in).
    /// </summary>
    private static string DescribeQuestMarker(uint iconId) => AccessibilityStrings.QuestMarkerHint(iconId);

    private static string DescribeKind(ObjectKind kind) => AccessibilityStrings.ObjectKindName(kind);

    // Ziel per Name setzen (NPC oder Spielername)
    public bool SetTarget(string name)
    {
        var obj = _objectTable
            .FirstOrDefault(o => o.Name.TextValue.Contains(name, StringComparison.OrdinalIgnoreCase));

        if (obj == null)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.TargetNotFound(name));
            return false;
        }

        _trackedObject = obj;
        _trackedName = obj.Name.TextValue;
        _tolk.SpeakInterrupt(AccessibilityStrings.Tracking(_trackedName));
        return true;
    }

    // Aktuell anvisiertes Spielziel übernehmen
    public void SetTargetFromGameTarget()
    {
        var target = _targetManager.Target ?? _targetManager.SoftTarget;
        if (target == null)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.NoGameTarget);
            return;
        }

        _trackedObject = target;
        _trackedName = target.Name.TextValue;
        _tolk.SpeakInterrupt(AccessibilityStrings.Tracking(_trackedName));
    }

    public void ClearTarget()
    {
        _trackedObject = null;
        _trackedName = null;
        _tolk.SpeakInterrupt(AccessibilityStrings.TrackingStopped);
    }

    // Auf Tastendruck: Richtung und Distanz ansagen
    public void AnnounceDirection()
    {
        var player = _objectTable.LocalPlayer;
        if (player == null) return;

        // Ziel aktualisieren falls es sich bewegt hat
        if (_trackedObject != null)
        {
            _trackedObject = _objectTable.FirstOrDefault(o => o.GameObjectId == _trackedObject.GameObjectId)
                             ?? _trackedObject;
        }

        if (_trackedObject == null)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.NoTargetTracked);
            return;
        }

        var playerPos = player.Position;
        var targetPos = _trackedObject.Position;
        var distance = Vector3.Distance(playerPos, targetPos);

        var direction = CalculateDirection(player, targetPos);
        var distanceText = FormatDistance(distance);

        // _trackedName is set in lockstep with _trackedObject (checked non-null above).
        _tolk.SpeakInterrupt(AccessibilityStrings.TargetDirection(_trackedName!, distanceText, direction));
    }

    // Alle nahen NPCs/Spieler auflisten
    public void AnnounceNearbyObjects(float maxDistance = 30f)
    {
        var player = _objectTable.LocalPlayer;
        if (player == null) return;

        var nearby = _objectTable
            .Where(o => o.GameObjectId != player.GameObjectId
                        && !string.IsNullOrWhiteSpace(o.Name.TextValue)
                        && Vector3.Distance(player.Position, o.Position) <= maxDistance)
            .OrderBy(o => Vector3.Distance(player.Position, o.Position))
            .Take(5)
            .ToList();

        if (nearby.Count == 0)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.NoNearbyObjects);
            return;
        }

        var parts = nearby.Select(o =>
        {
            var dist = Vector3.Distance(player.Position, o.Position);
            return $"{o.Name.TextValue} {FormatDistance(dist)}";
        });

        _tolk.SpeakInterrupt(AccessibilityStrings.NearbyList(string.Join(", ", parts)));
    }

    /// <summary>
    /// Die gesprochene Richtung zu <paramref name="targetPos"/> - seit 2026-08-23
    /// eine HIMMELSRICHTUNG ("östlich"), nicht mehr "links"/"rechts".
    ///
    /// <para>
    /// Entscheidung des Users 2026-08-23, nachdem links und rechts vertauscht
    /// waren. Der Punkt ist nicht der behobene Dreher, sondern die Fehlerklasse:
    /// eine relative Angabe haengt an der Blickrichtung (und bei `MoveMode` 0
    /// zusaetzlich an der Kamera), eine Himmelsrichtung faellt allein aus der
    /// Positionsdifferenz. Sie KANN nicht auf die falsche Seite zeigen.
    /// Arbeitsteilung seither: die Sprache sagt, WO es liegt (absolut), der
    /// Peil-Ton fuehrt die Ausrichtung (relativ, Stereo) - siehe
    /// <see cref="RouteService.CompassAdjective"/>.
    /// </para>
    ///
    /// <para>
    /// <paramref name="caller"/> is filled in by the compiler and only used by
    /// the debug probe, so every direction announcement (object browser, quest
    /// goals, target change, /acc nav) can be traced back to its source in the
    /// log without a game target being required.
    /// </para>
    /// </summary>
    private string CalculateDirection(IGameObject player, Vector3 targetPos,
                                      [CallerMemberName] string caller = "")
    {
        if (Distance2D(player.Position, targetPos) < 1f)
            return AccessibilityStrings.TargetSameHorizontalPosition;
        var word = RouteService.CompassAdjective(player.Position, targetPos);
        // Weiter berechnet, aber nur noch fuer die Sonde: sie misst die Seite,
        // an der der PEIL-TON haengt, und der bleibt relativ.
        var angle = RelativeAngle(player, targetPos);
#if DEBUG
        var dx = targetPos.X - player.Position.X;
        var dz = targetPos.Z - player.Position.Z;

        // FIGUR GEGEN KAMERA - die Frage betrifft jetzt nur noch den PEIL-TON.
        //
        // Die gesprochene Richtung (`wort`) ist seit 2026-08-23 eine
        // Himmelsrichtung und haengt an gar keiner Blickrichtung mehr. Der Ton
        // aber schon: seine Stereoseite ist sin(relAngle), und `relAngle` rechnet
        // gegen `player.Rotation`, also gegen die FIGUR - waehrend die Bewegung
        // bei `MoveMode` 0 der KAMERA folgt (gemessen 2026-08-22).
        //
        // Deshalb stehen figurWort und kameraWort weiter nebeneinander: wo sie
        // sich unterscheiden, zieht der Ton auf eine andere Seite, als das Laufen
        // sie hinbringt. `kameraAb` sagt, wie weit beide auseinanderstehen.
        var figurWort = DirectionText(angle);
        var camFacing = FacingService.CameraFacing();
        var camAngle  = camFacing is { } cf
            ? Normalise180((cf - Math.Atan2(dx, dz)) * (180.0 / Math.PI))
            : double.NaN;
        var camWord   = double.IsNaN(camAngle) ? "?" : DirectionText(camAngle);
        var camOffset = camFacing is { } cf2
            ? Normalise180((player.Rotation - cf2) * (180.0 / Math.PI))
            : double.NaN;
        var moveMode  = _gameConfig.UiControl.TryGetUInt("MoveMode", out var mm) ? (int)mm : -1;

        _log.Info($"[NavDirProbe] {caller}: rot={player.Rotation:F3} dx={dx:F2} dz={dz:F2} " +
                  $"gesprochen='{word}' | tonWinkel={angle:F1} figurWort='{figurWort}' " +
                  $"kamera={camFacing?.ToString("F3") ?? "-"} " +
                  $"kameraWinkel={camAngle:F1} kameraWort='{camWord}' kameraAb={camOffset:F1} " +
                  $"moveMode={moveMode} {(figurWort != camWord ? "ABWEICHUNG" : "gleich")}");
#endif
        return word;
    }

    // Relativer Winkel Spieler-Blickrichtung -> Ziel: 0° = geradeaus,
    // positiv = rechts, negativ = links (so liest es RelativeDirection).
    //
    // DAS VORZEICHEN WAR BIS 2026-08-23 VERDREHT - links und rechts kamen
    // vertauscht heraus. Der Fehler traf ALLES, was hier hängt: die
    // Richtungsansagen, die Gehhilfe und den Peil-Ton (dessen Stereoseite ist
    // sin(relAngle)). Genau deshalb meldeten die Spieler beides zusammen als
    // falsch - es war nie ein Ton- und ein Sprachfehler, sondern dieser eine.
    //
    // WARUM ES VERDREHT WAR, hergeleitet aus der Konvention, auf der dieselbe
    // Datei schon beruhte:
    //   - Blickvektor = (sin(rot), cos(rot)) in XZ, verifiziert aus Live-Log
    //     2026-07-10 (Details: docs/game-api.md).
    //   - Norden ist -Z, Osten +X. Steht so in RouteService.SectorOf
    //     (atan2(dx, -dz), 0 = Norden) und speist die Himmelsrichtungsansagen.
    //   - Daraus folgt zwingend: rot = 0 blickt nach +Z, also nach SÜDEN
    //     (HeadingSector(0) = SectorOf(0, 1) = atan2(0, -1) = 180° = Süden).
    // Ein Ziel im Osten (dx > 0) ergab mit `atan2 - rot` ein PLUS, also
    // "rechts". Wer nach Süden blickt, hat Osten aber LINKS. Darum steht die
    // Differenz jetzt andersherum.
    //
    // Der Beacon-Hörtest vom 2026-07-10, auf den sich der alte Kommentar hier
    // berief, hat das Vorzeichen NICHT abgesichert - er kann die Seite nur
    // bestätigt haben, wenn dabei nach Norden geblickt wurde, denn nur dann
    // fallen beide Vorzeichen zusammen. In-game gemessen und gemeldet vom User
    // 2026-08-23: *"wenn ich nach links laufe wird weniger und nach rechts mehr,
    // links und rechts ist vertauscht"*.
    //
    // Gegengerechnet an fünf Lagen (Blick Süd/Ziel Ost -> links, Blick Süd/Ziel
    // West -> rechts, Ziel voraus -> geradeaus, Ziel hinten -> hinten, Blick
    // Ost/Ziel Süd -> rechts).
    internal static double RelativeAngle(IGameObject player, Vector3 targetPos)
    {
        var playerPos = player.Position;
        var dx = targetPos.X - playerPos.X;
        var dz = targetPos.Z - playerPos.Z;

        return Normalise180((player.Rotation - Math.Atan2(dx, dz)) * (180.0 / Math.PI));
    }

    /// <summary>Folds an angle in DEGREES into [-180, 180], so "left" and "right"
    /// stay on the sides they belong to across the seam.</summary>
    private static double Normalise180(double degrees)
    {
        if (degrees > 180) degrees -= 360;
        if (degrees < -180) degrees += 360;
        return degrees;
    }

    private static string DirectionText(double relativeAngle) =>
        AccessibilityStrings.RelativeDirection(relativeAngle);

    private static string FormatDistance(float distance) =>
        AccessibilityStrings.FormatDistance(distance);
}
