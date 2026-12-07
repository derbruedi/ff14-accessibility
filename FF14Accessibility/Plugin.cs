using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.GamePad;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Command;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FF14Accessibility.Native;
using FF14Accessibility.Services;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace FF14Accessibility;

public sealed partial class Plugin : IDalamudPlugin
{
    [PluginService] private IDalamudPluginInterface PluginInterface { get; init; } = null!;
    [PluginService] private ICommandManager         CommandManager  { get; init; } = null!;
    [PluginService] private IClientState            ClientState     { get; init; } = null!;
    [PluginService] private IObjectTable            ObjectTable     { get; init; } = null!;
    [PluginService] private IChatGui                ChatGui         { get; init; } = null!;
    [PluginService] private IGameGui                GameGui         { get; init; } = null!;
    [PluginService] private IAddonLifecycle         AddonLifecycle  { get; init; } = null!;
    [PluginService] private IPluginLog              Log             { get; init; } = null!;
    [PluginService] private IKeyState               KeyState        { get; init; } = null!;
    [PluginService] private IFramework              Framework       { get; init; } = null!;
    [PluginService] private IGamepadState           GamepadState    { get; init; } = null!;
    [PluginService] private ITargetManager          TargetManager   { get; init; } = null!;
    [PluginService] private IDataManager            DataManager     { get; init; } = null!;
    // Gruppenliste fuer den Heilmonitor: Length + Indexer liefern bis zu 8
    // Mitglieder mit CurrentHP/MaxHP/ClassJob (Dalamud.Plugin.Services.IPartyList).
    [PluginService] private IPartyList              PartyList       { get; init; } = null!;
    // Zwei Nutzer, ein Dienst: [Chat-Puffer] LogTabFilterN sagt, welchen Filtersatz
    // ein Chat-Register benutzt; NavigationService liest denselben Dienst fuer den
    // Bewegungsmodus, der entscheidet, ob beim manuellen Laufen die Figur oder die
    // Kamera steuert.
    [PluginService] private IGameConfig             GameConfig      { get; init; } = null!;
    [PluginService] private IGameInventory          GameInventory   { get; init; } = null!;
    [PluginService] private IToastGui               ToastGui        { get; init; } = null!;
    [PluginService] private IGameInteropProvider    Interop         { get; init; } = null!;
    // IGameConfig steht weiter oben - drei Nutzer, eine Deklaration (Chat-Filter,
    // Bewegungsmodus). PR #6 brachte eine zweite mit, die hier entfallen ist.
    // [Tiefes Gewoelbe] Loest die Makros in Sheet-Texten so auf, wie das Spiel es tut. Die
    // Pomander-Beschreibungen brauchen das: dort steckt das Wort fuer eine Ebene in
    // einem Switch-Makro, und ExtractText() allein wirft es weg (siehe DeepDungeonText).
    [PluginService] private ISeStringEvaluator      SeStringEval    { get; init; } = null!;
    // [Job-Anzeige] Die job-eigene Ressourcenleiste (Beschwoerer: Primae +
    // Aetherfluss). Dalamud liest sie fertig aus, es wird hier nichts
    // nachgerechnet.
    [PluginService] private IJobGauges              JobGauges       { get; init; } = null!;
    // [Fliegen] Aufgesessen, in der Luft, mitten in der Beschwoerung - der
    // Zustand, an dem der Flug-Auto-Lauf haengt (siehe FlightService).
    [PluginService] private ICondition              Condition       { get; init; } = null!;

    private readonly Configuration      _config;
    private readonly TolkService        _tolk;
    private readonly BeaconService      _beacon;
    private readonly EscapeRouteService _escape;
    private readonly CueService         _cue;
    private readonly GennySounds        _sounds;
    private readonly CooldownService    _cooldown;
    private readonly ReadyAnnouncementBatch _readyAnnouncements = new();
    private readonly JobGaugeService    _jobGauge;
    private readonly DutyActionService  _dutyActions;
    private readonly NocturneWarpService _nocturneWarp;
    private readonly BlundervilleGuideService _blunderville;
    private readonly HotbarService      _hotbar;
    private readonly InventoryService   _inventoryReader;
    private readonly ArmouryTransferService _armouryTransfer;
    private readonly ArmouryListService _armouryList;
    private readonly InventoryListService _inventoryList;
    // Sagt, welcher Gegenstand WIRKLICH im Platz unter dem Cursor liegt -
    // ueber Behaelter und Platznummer statt ueber das Symbol.
    private readonly ItemSlotService    _itemSlots;
    private readonly LootRollService    _lootRolls;
    private CharacterProfileHandler?    _profileCursor;
    private readonly EquipmentService   _equipment;
    private readonly GearInfoService    _gearInfo;
    // [Ausruestungs-Vergleich] Sagt das Vergleichsfenster des Spiels an.
    private readonly ItemCompareService _itemCompare;
    private readonly QuestMarkerService _questMarkers;
    private readonly QuestObjectiveAnnouncer _questObjectives;
    private readonly PenumbraIpc _penumbra;
    private readonly ModSwitchService _mods;
    private readonly PlacesService      _places;
    private readonly FishingService     _fishing;
    private readonly FateService        _fates;
    private readonly EventAreaService   _eventAreas;
    private readonly GatheringService   _gathering;
    private readonly GatherLogService   _gatherLog;
    private readonly BestiaryService    _bestiary;
    private readonly HuntingLogService  _huntingLog;
    private readonly AreaRangeService   _areaRanges;
    private readonly AozSpellSourceService _aozSources;
    private readonly XbmPetSourceService _xbmSources;
    private readonly DutyEntranceService _dutyEntrances;
    private readonly DungeonRouteService _dungeonRoute;
    // Fuellt den Ordner, aus dem der Dienst darueber liest. Getrennt, weil das
    // eine ein Leser ohne jeden Netzzugriff ist und das andere ein Netzzugriff
    // ohne jedes Spielwissen.
    private readonly DungeonPathDownloadService _dungeonPaths;
    // Jagdstandorte. Die Datei liegt nur auf diesem Rechner. Ohne sie bleibt
    // die Gebietssuche.
    private readonly HuntSpawnCatalog _huntSpawns;
    private readonly HuntSpawnDownloadService _huntSpawnDownload;
    // [Aktualisierung] Holt eine neue Fassung aus dem GitHub-Release und schreibt
    // sie in den eigenen Ordner. Braucht den Pfad der eigenen DLL, weil er ueber
    // beides entscheidet: wohin geschrieben wird und ob ueberhaupt (nur ein
    // DevPlugin-Ordner gehoert uns - siehe UpdateService.CanSelfUpdate).
    private readonly UpdateService _updates;
    // Bricht einen laufenden Download beim Entladen ab - ohne das haelt ein
    // haengender Request das Plugin ueber sein Ende hinaus am Leben.
    private readonly CancellationTokenSource _shutdown = new();
#if DEBUG
    private readonly LiftProbe _liftProbe;
    private readonly ZoneExitProbe _zoneExitProbe;
    private readonly CollisionProbe _collisionProbe;
    private readonly ActionSignalProbe _actionProbe;
    private readonly FlightProbe _flightProbe;
    private readonly AozNotebookProbe _aozProbe;
    private readonly BeastmasterGaugeProbe _bstGaugeProbe;
    private readonly JumpProbe _jumpProbe;
#endif
    private readonly ZoneBorderService _zoneBorders;
    private readonly LevequestEnemyService _leveEnemies;
    private readonly DirectorTodoService _directorTodos;
    private readonly DutyGuidanceService _dutyGuidance;
    private readonly RouteService       _routes;
    private readonly ShopNpcService     _shops;
    private readonly ObjectNameService  _objectNames;
    private readonly ObstacleService    _obstacles;
    private readonly MovementAudioService _movementAudio;
    private readonly FlightService      _flight;
    private readonly ObjectMemoryService _objectMemory;
    private readonly EnemyMarkerService _enemyMarkers;
    private readonly NavigationService  _navigation;
    private readonly AutoWalkService    _autoWalk;
    private readonly MeshBridgeService  _bridges;
    private readonly ZoneTransitionHandler _transitions;
    private readonly TrailService       _trails;
    private readonly CharaMakeReader    _charaMake;
    private readonly UIReaderService    _uiReader;
    // [Synthese-Fenster] Das laufende Handwerk vorlesen: Qualitaet, HQ-Chance,
    // Fortschritt, Haltbarkeit. Der Fokus-Leser liest das Fenster nur, wenn der
    // Fokus sich BEWEGT - beim Handwerk liegt der auf der Hotbar, deshalb war das
    // Fenster bisher stumm, waehrend sich die Balken aenderten.
    private readonly SynthesisService _synthesis;
    // [Handwerker-Notizbuch] Die Frage, die das Spiel nur fuer das ausgewaehlte
    // Rezept beantwortet: was ist mit dem Beutelinhalt jetzt machbar.
    private readonly RecipeCraftService _recipeCraft;
    private readonly ChatReaderService  _chatReader;
    private readonly MessageHistoryService _history;
    // DIE BEIDEN CHATSYSTEME LAUFEN NEBENEINANDER, und der Schalter im
    // Optionsmenue entscheidet nur, welches spricht und welches die Tasten
    // bekommt (Configuration.UseLegacyChatSystem). Beide Nachlesen werden immer
    // gefuellt, damit ein Umschalten mitten in der Sitzung keine Luecke
    // hinterlaesst - der Spieler soll die zwei ja vergleichen koennen.
    private readonly LegacyChatHistoryService _legacyHistory;
    private readonly LegacyChatReaderService  _legacyChatReader;
    // Gehoert zum alten System: Enter schreibt in den Kanal, dessen Nachlese
    // gerade gelesen wurde (v5.67). PR #5 hatte das mitgeloescht.
    private readonly ChatChannelService _chatChannel;
    // [Chat-Absender] Kontextmenü / Anvisieren aus der Nachlese-Zeile.
    private readonly ChatPlayerService _chatPlayer;
    // [Chat-Puffer] Die eigenen Filterzeilen und Register des Spiels. Der Chat-Leser
    // fragt sie, welche Register eine eingehende Zeile zeigen wuerden.
    private readonly GameChatFilters    _chatFilters;
    // [Chat-Puffer] Liest, welches Chat-Register das Spiel anzeigt, und schaltet es
    // auf den beiden Registertasten ueber die spieleigene ChangeTab um.
    private readonly ChatTabControl     _chatTabs;
    // [Chat-Puffer] Laedt den vom SPIEL gespeicherten Chatverlauf einmalig und still
    // in die Puffer zurueck, damit ein Plugin-Neustart den Verlauf nicht verliert.
    private readonly ChatBackfill       _chatBackfill;
    // [Chat-Puffer] Puffer, die das aktive Register anbietet - wiederverwendet, damit
    // die Blaettertaste nicht bei jedem Druck eine Liste anlegt.
    private readonly List<int>          _offeredChannels = new();
    // [Chat-Puffer] Zuletzt angesagtes Chat-Register. int.MinValue = in dieser
    // Sitzung noch keines gesehen, der erste Wert wird still uebernommen.
    private int _announcedChatTab = int.MinValue;
    // [Einstellungsmenue] Das gesprochene Menue und seine Tastenabfrage.
    private readonly SpokenMenu         _menu;
    private readonly MenuInput          _menuInput;
    private readonly MenuInput          _shopQuantityInput;
    private readonly MenuInput          _systemVolumeInput;
    private readonly MenuInput          _tableInput;
    private readonly OptionsMenu        _options;
    private readonly ToastService       _toasts;
    private readonly CombatService      _combat;
    private readonly GroundTargetService _ground;
    // TEMPORARY: telescope auto-click for the event "Der Pfad der Flammen" (ends 2026-12-09).
    private readonly SnipeAutoHandler   _snipe;
    private readonly AoeWarningService  _aoeWarn;
    private readonly AoeAutoTurnService _aoeAutoTurn;
    // [Warnstimme] Zweiter Sprachkanal fuer die vier Kampfwarnungen.
    private readonly WarningVoiceService _warnVoice;
    // Position to the targeted enemy (front / flank / rear), own SAPI voice.
    private readonly PositionalVoiceService _positionalVoice;
    private readonly PositionalService _positional;
    // [Chatstimme] Eigener Sprachkanal fuer den Chat, je Kanal mit eigener Stimme.
    private readonly ChatVoiceService _chatVoice;
    private readonly VitalsService      _vitals;
    private readonly PartyMonitorService _partyMonitor;
    private readonly HeadingService     _heading;
    private readonly EmoteService       _emote;
    private readonly KeybindService     _keybinds;
    private readonly DalamudPluginsService _dalamudPlugins;
    private readonly TooltipService _tooltips;
    private readonly TripleTriadService _tripleTriad;
    // ── [Tiefes Gewoelbe] ──
    private readonly DeepDungeonText    _deepText;
    private readonly DeepDungeonState   _deepState;
    private readonly DeepDungeonRoomMap _deepRoomMap;
    private readonly DeepDungeonFloor   _deepFloor;
    private readonly DeepDungeonNav     _deepNav;
    private readonly DeepDungeonPanel   _deepPanel;

    // Single source of truth for the version: log line AND spoken announcement
    // derive from these (they diverged once - spoken 4.1 vs logged 4.2).
    // 5.86 macht das Jagdtagebuch benutzbar: die Rang-Zeilen sagen endlich, was
    // sie sind, und der Objekt-Browser fuehrt zu den Monstern, die der aktuelle
    // Rang noch verlangt - auch in andere Gebiete.
    // 6.08.8: Tastenliste im Belegen-Menü: Beschreibung nach „Taste X, Skill“.
    // 6.08.12: Mitstreiter-Fenster (Buddy) — Zusammenfassung + Reiter.
    // 6.08.7: Aktionsleisten-Vorlesen nannte Beschreibungen — zurückgenommen,
    // gemeint war die Tastenliste im Zuweisungsmenü.
    // 6.08.6: Skill-Belegen liest die ActionTransient-Beschreibung nach dem Namen
    // (Dwell + Speak ohne Interrupt, wie ActionMenu).
    // 6.08.118: Im Ok/Abbrechen-Fenster bleibt Numpad0 beim Spiel. Ein Druck reicht.
    // 6.08.117: Spiel beenden lässt Num0, Einfg und Enter für das Halten des Spiels liegen.
    // 6.08.116: Spielerhandel sagt Partner, Gegenstände, Gil und Bestätigung.
    // 6.08.115: Jagdstandorte laden von einem echten Commit. Der Lauf nimmt einen erreichbaren Boden und überspringt Punkte ohne Netz.
    // 6.08.113: Jagdziele laufen zum Standort aus der Spawn-Liste. Ohne Eintrag bleibt die Gebietssuche.
    // 6.08.112: Stolperville sagt ohne Wegenetz die Laufrichtung der fünf Strecken.
    // 6.08.111: Ohne offenes Inventar öffnet 0 zuerst das Inventar des Spiels (Hauptbefehl 10) und dann das Menü.
    // 6.08.110: Im Kategorie-Inventar öffnet 0 das Spielmenü des Fachs. Beim Händler hängt es am Shop.
    // 6.08.109: Arsenaltruhe öffnet mit den Klassen. 0 öffnet eine Klasse, Plus zurück.
    // 6.08.108: Events nennen zusätzlich die FATE-Orte aus dem Quest-Skript FATE0..n.
    // 6.08: Events = Yo-kai-Zonen (+ Collab-Event-FATEs ab 2026-09-24).
    // 6.07: Event-Gebiete (AdventEvent/MoonFaire/SpecialFate + planevent.lgb).
    // Craft-Kategorie (Rezepte) bleibt lokal und ist in diesem öffentlichen Stand nicht enthalten.
    // 6.08.18 lokal: Chat-Absender Kontextmenü (Strg+Umschalt+BildAuf) + Numpad3-Ziel.
    // 6.08.19: Charakterauswahl — eine Ansage (Name, Job, Ort) statt Scan-Sturm.
    // 6.08.20: Mitstreiter-Taste (PR 27 Port) — Strg+Umschalt+C öffnet/vorliest.
    // 6.08.146: Installer kopiert Unterordner (Klänge), Inventar-Kategorienliste, Quest-Gegner aus dem Kampfskript, Fernrohr.
    // 6.08.145: Klangsatz Neu (genny), Brücken-Ketten, kein Weg wird sofort gesagt.
    // 6.08.144: PR 52 Lage zum Gegner und PR 53 Arsenal-Schalter.
    // 6.08.143: JournalResult-Auswahl nennt Stufe und Werte zum Tooltip-Namen.
    // 6.08.142: Benannte Quest-Auswahl nennt Stufe und Werte, nicht nur den Namen.
    // 6.08.141: Ein Ziel über dem Hang läuft zum höheren Boden, nicht ins Tal.
    // 6.08.140: Jedes Laufziel und jedes Anvisieren schaut auf den Punkt.
    // 6.08.139: Ankunft und Benutzen schauen zum Ätheryten, auch nach oben.
    // 6.08.138: Ätheryt-Lauf zum geladenen Kristall. Koordinaten-Suche startet auf Spielerhöhe.
    // 6.08.136: Numpad 3 läuft nach der Tür die aufgezeichnete Treppe. Erst Norden, dann hinunter.
    // 6.08.135: Der Kampf beginnt in Level 5853266, Radius 3,80 m. Dahin läuft die Quest.
    // 6.08.133: Der Abgang wird auf der eingetragenen Linie gemessen.
    //           Innenpunkt der Mühle bis zum Kampfstand. Kein Treppenpunkt in der Datei.
    // 6.08.132: Gorgagne-Tür, nur das gerade Stück auf dem oberen Boden.
    //           Danach bleibt der gemessene Abgang. Kein Weg nach unten aus der Datei.
    // 6.08.131: Quest-Auslöser auf einer anderen Etage behält die echte Höhe.
    //           Numpad 3 läuft zum gemessenen Abgang und sagt dort nicht "Ziel erreicht".
    // 6.08.129: Beschwörer sagt eine Primae nur, wenn sie jetzt beschworen werden kann.
    // 6.08.128: Windäther-Kategorie erst, wenn das Menü Windätherquellen frei ist.
    private const string PluginVersion    = "6.08.146";
    // Der Tag nennt, was diese Fassung MITBRINGT, nicht woher sie stammt: die
    // russische Schicht auf dem Stand des Autors 6.08.35 (Auftragstext im
    // Quest-Tracker des Autors, siehe package-Schritt).
    private const string PluginVersionTag = "RU / DE / EN";

    public Plugin()
    {
        _config     = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        if (_config.Version < 2)
        {
            // V4.21: the old defaults F1-F12 all collide with the game's own
            // targeting keys (live keybind dump 2026-07-10) - move to free keys.
            _config.ResetKeysToDefaults();
            _config.Version = 2;
            PluginInterface.SavePluginConfig(_config);
        }
        if (_config.Version < 3)
        {
            // V4.56: move the level readout off Umschalt+F12 onto Strg+L (L=Level).
            // Targeted migration so other key customisations are preserved.
            if (_config.KeyLevelExp == "Umschalt+F12") _config.KeyLevelExp = "Strg+L";
            _config.Version = 3;
            PluginInterface.SavePluginConfig(_config);
        }
        if (_config.Version < 4)
        {
            // V4.58: move the HP/MP readout off Strg+F12 onto Strg+H (H=Health).
            // bare H is MENU_CRAFT in-game, Strg+H is free (live keybind dump).
            if (_config.KeyCombatStatus == "Strg+F12") _config.KeyCombatStatus = "Strg+H";
            _config.Version = 4;
            PluginInterface.SavePluginConfig(_config);
        }
        if (_config.Version < 5)
        {
            // V4.61: Strg+Alt+N is NVDA's own start-NVDA hotkey (user report) and
            // Alt+N is the game's beginner chat - category-back takes over
            // Strg+Umschalt+N (Umschalt = backwards, matching N/Umschalt+N), the
            // walk guide moves next to the auto-walk key (Numpad3 combos are free).
            // Order matters: free up the walk guide key before assigning it.
            if (_config.KeyWalkGuide == "Strg+Umschalt+N") _config.KeyWalkGuide = "Umschalt+Numpad3";
            if (_config.KeyCategoryPrev == "Strg+Alt+N") _config.KeyCategoryPrev = "Strg+Umschalt+N";
            _config.Version = 5;
            PluginInterface.SavePluginConfig(_config);
        }
        if (_config.Version < 6)
        {
            // V4.64: Umschalt+Numpad3 never reached the plugin - with NumLock on,
            // Windows turns Shift+numpad-digit into the NAVIGATION key (Numpad3
            // -> PageDown, shift artificially released), so the walk guide was
            // untriggerable since V4.61 (log 2026-07-16, see Configuration.cs).
            // Only Ctrl+numpad combos arrive reliably. Order matters: free up
            // Strg+Numpad3 (route preview) before handing it to the walk guide.
            if (_config.KeyRoutePreview == "Strg+Numpad3") _config.KeyRoutePreview = "Strg+Numpad5";
            if (_config.KeyWalkGuide == "Umschalt+Numpad3") _config.KeyWalkGuide = "Strg+Numpad3";
            _config.Version = 6;
            PluginInterface.SavePluginConfig(_config);
        }
        if (_config.Version < 7)
        {
            // V5.25: Strg+H opened the crafting log ON TOP of the HP readout.
            // Log-verified 2026-07-19 (19:19:00.837 'HP 100 Prozent' -> .850
            // RecipeNote opens and its announcement cuts the HP one off): the
            // game acts on the BASE key H (MENU_CRAFT) and ignores the Ctrl
            // modifier here. Only a key the game leaves unbound entirely is
            // safe, so the readout moves to Ctrl+Delete.
            if (_config.KeyCombatStatus == "Strg+H") _config.KeyCombatStatus = "Strg+Entf";
            _config.Version = 7;
            PluginInterface.SavePluginConfig(_config);
        }
        if (_config.Version < 8)
        {
            // V5.31: N-Familie freigeraeumt (N wird kuenftig anders gebraucht).
            // Objekt-Browser zieht auf die Bild-Tasten: Unterkategorien auf
            // Bild-auf/Bild-ab, Kategorien auf Strg+Bild-auf/-ab. Bare Bild-
            // auf/-ab ueberschneiden sich mit CAMERA_ZOOMIN/ZOOMOUT (Keybind-
            // Dump), der Zoom ist aber rein visuell und fuer blindes Spiel
            // folgenlos (User bestaetigt 2026-07-22); das Plugin verbraucht die
            // Taste nicht. Nur unveraenderte Standardwerte migrieren, damit eine
            // eigene Belegung nie ueberschrieben wird.
            if (_config.KeyNextObject   == "N")               _config.KeyNextObject   = "BildAb";
            if (_config.KeyPrevObject   == "Umschalt+N")      _config.KeyPrevObject   = "BildAuf";
            if (_config.KeyCategory     == "Strg+N")          _config.KeyCategory     = "Strg+BildAb";
            if (_config.KeyCategoryPrev == "Strg+Umschalt+N") _config.KeyCategoryPrev = "Strg+BildAuf";
            _config.Version = 8;
            PluginInterface.SavePluginConfig(_config);
        }
        if (_config.Version < 9)
        {
            // V5.48: bare "." now opens the mount notebook in-game (MENU_MOUNT),
            // colliding with the "read newer message" key. Move the chat-reread
            // pair onto Umschalt+BildAuf/-Ab (older=up, newer=down). Umschalt+Bild
            // is free both in-game (game binds only bare PRIOR/NEXT) and plugin-
            // side. Only migrate untouched defaults so custom bindings survive.
            if (_config.KeyChatReadOlder == ",") _config.KeyChatReadOlder = "Umschalt+BildAuf";
            if (_config.KeyChatReadNewer == ".") _config.KeyChatReadNewer = "Umschalt+BildAb";
            _config.Version = 9;
            PluginInterface.SavePluginConfig(_config);
        }
        if (_config.Version < 10)
        {
            // V5.49: Strg+, / Strg+. still triggered the mount notebook - the game
            // acts on the BASE key "." (MENU_MOUNT) and ignores the Ctrl modifier
            // (same trap as H/MENU_CRAFT in V5.25, user-confirmed in-game). Move the
            // category pair onto Strg+Umschalt+BildAuf/-Ab, keeping the whole
            // Nachlese/nav family on the Bild cluster (bare=objects, Strg=obj-category,
            // Umschalt=reread, Strg+Umschalt=chat-category). Only untouched defaults.
            if (_config.KeyChatCatPrev == "Strg+,") _config.KeyChatCatPrev = "Strg+Umschalt+BildAuf";
            if (_config.KeyChatCatNext == "Strg+.") _config.KeyChatCatNext = "Strg+Umschalt+BildAb";
            _config.Version = 10;
            PluginInterface.SavePluginConfig(_config);
        }
        if (_config.Version < 11)
        {
            // V5.50: user prefers the chat-category pair on Alt+BildAuf/-Ab (frees
            // the Strg+Umschalt chord). Alt+Bild is unbound in-game (Alt binds only
            // with letters for chat commands). Only migrate the V10 default so a
            // custom binding survives.
            if (_config.KeyChatCatPrev == "Strg+Umschalt+BildAuf") _config.KeyChatCatPrev = "Alt+BildAuf";
            if (_config.KeyChatCatNext == "Strg+Umschalt+BildAb")  _config.KeyChatCatNext = "Alt+BildAb";
            _config.Version = 11;
            PluginInterface.SavePluginConfig(_config);
        }
        if (_config.Version < 12)
        {
            // V5.89: die Sonderaktionen lagen einen halben Tag lang auf
            // Strg+Numpad7/9/1. Der User hat gemeldet, dass diese Kombis bei ihm
            // nicht ankommen - waehrend Strg+Numpad3 sehr wohl funktioniert, es
            // also keine allgemeine Strg-Schwaeche ist. Diese Fassung war nie
            // veroeffentlicht, aber eine Sitzung mit Hot-Reload kann die alten
            // Werte schon gespeichert haben. Nur die damaligen Vorgaben werden
            // umgezogen, eine eigene Belegung bleibt stehen.
            if (_config.KeyDutyAction1    == "Strg+Numpad7") _config.KeyDutyAction1    = "Umschalt+F10";
            if (_config.KeyDutyAction2    == "Strg+Numpad9") _config.KeyDutyAction2    = "Umschalt+F11";
            if (_config.KeyDutyActionList == "Strg+Numpad1") _config.KeyDutyActionList = "Strg+Umschalt+F8";
            _config.Version = 12;
            PluginInterface.SavePluginConfig(_config);
        }
        if (_config.Version < 13)
        {
            // Heilmonitor: der Cluster Strg+Umschalt+F* ist dem Monitor zweimal
            // unter den Fuessen weggewachsen. Zuerst lag er auf F7/F8, die das
            // Projekt dann selbst an Aufgabenliste und Sonderaktionen vergeben
            // hat; danach auf F10/F11, und F10 ging in V5.95 an die Job-Anzeige.
            // Eine Doppelbelegung faellt blind nicht auf - die Taste tut dann
            // einfach nichts oder zwei Dinge zugleich. Deshalb wandern beide auf
            // F11/F12, die letzten freien Plaetze des Clusters. Nur die alten
            // Vorgaben werden umgezogen, eine eigene Belegung bleibt stehen.
            if (_config.KeyPartyMonitor == "Strg+Umschalt+F7" || _config.KeyPartyMonitor == "Strg+Umschalt+F10")
                _config.KeyPartyMonitor = "Strg+Umschalt+F11";
            if (_config.KeyPartyRoster  == "Strg+Umschalt+F8" || _config.KeyPartyRoster  == "Strg+Umschalt+F11")
                _config.KeyPartyRoster  = "Strg+Umschalt+F12";
            _config.Version = 13;
            PluginInterface.SavePluginConfig(_config);
        }
        if (_config.Version < 14)
        {
            // ItemCompare und PartyRoster lagen beide auf Strg+Umschalt+F12.
            // Die Zeile hing kurz in Version 13, die bei vielen schon gelaufen
            // war — deshalb eigener Schritt, sonst blieb ItemCompare auf F12.
            if (_config.KeyItemCompare == "Strg+Umschalt+F12")
                _config.KeyItemCompare = "Strg+Umschalt+Einfg";
            _config.Version = 14;
            PluginInterface.SavePluginConfig(_config);
        }
        if (_config.MigrateFollowTargetKey())
            PluginInterface.SavePluginConfig(_config);

        // Language for all mod announcements (Auto = follow Windows). Must be set
        // before the first Speak below.
        Loc.Mode = _config.Language;
        Loc.TranslateItemsAndActions = _config.TranslateItemsAndActions;

        DateTime? displayFrame = null;
        var harmoniaIsLoaded = false;
        bool HarmoniaLoaded()
        {
            // A sheet-name index can visit thousands of rows in one frame.
            // Enumerate the installed plugins only once during that frame.
            var frame = Framework.LastUpdateUTC;
            if (displayFrame != frame)
            {
                displayFrame = frame;
                harmoniaIsLoaded = PluginInterface.InstalledPlugins.Any(p => p.InternalName == "HarmoniaEngine" && p.IsLoaded);
            }
            return harmoniaIsLoaded;
        }
        var displayText = new NativeGameDisplayText(DataManager, () => Framework.IsInFrameworkUpdateThread && HarmoniaLoaded(), Log);
        GameDisplayText.Configure(DataManager, displayText.Read, HarmoniaLoaded);

        TolkNative.Initialize(PluginInterface.AssemblyLocation.DirectoryName!);
        // Das Dalamud-Log ist eine wachsende Datei (heute 4,7 MB im eigenen
        // Testlauf) und wird als Ringpuffer gehalten: die Zeile, die ein
        // Spieler braucht, kann zwischen zwei Starts herausgerollt sein. Fuer
        // Meldungen wie "Skill-Liste gebaut" wird deshalb ein eigenes, kleines
        // Log im Plugin-Ordner gefuehrt, neben dem Plugin selbst.
        PluginFileLog.Open(PluginInterface.AssemblyLocation.DirectoryName!, PluginVersion);
        _tolk       = new TolkService(Log);
        // Cue VOR Beacon: der Peil-Ton braucht ihn fuer den Einrast-Ton, der
        // erklaert, warum er beim richtigen Stand schweigt.
        // Klangsatz "Neu" (assets/sounds): einmal geladen, von allen Tonquellen
        // geteilt. Fehlt er, wird das gesagt - die Toene laufen dann klassisch.
        _sounds       = new GennySounds(System.IO.Path.Combine(
                            PluginInterface.AssemblyLocation.DirectoryName!, "assets", "sounds"));
        if (_sounds.Available)
            Log.Info($"[Klang] Klangsatz Neu geladen: {_sounds.Count} Dateien.");
        else
        {
            Log.Error($"[Klang] Klangsatz Neu nicht ladbar: {_sounds.LoadError}");
            if (_config.SoundSet == SoundSet.Genny)
                _tolk.Speak(AccessibilityStrings.SoundSetMissing);
        }
        _cue          = new CueService(_config, _sounds, Log);
        _beacon       = new BeaconService(_config, _tolk, _cue, _sounds, Log);
        _gearInfo     = new GearInfoService(DataManager, Log);
        // [Ausruestungs-Vergleich] Braucht nur das Fenster und die Sprachausgabe;
        // _gearInfo liefert die vollen Klassennamen, weil das Fenster selbst nur
        // die Abkuerzungsliste fuehrt ("ARC BRD").
        _itemCompare  = new ItemCompareService(GameGui, _tolk, _gearInfo, Log);
        // Wohin man aus einer Gefahrenflaeche heraus laufen muss. Vor der
        // Navigation angelegt, weil die den Peil-Ton fuehrt und die Flucht
        // darauf Vorrang hat; der Kampf fuettert sie mit den Flaechen.
        _escape       = new EscapeRouteService(PluginInterface, Log);
        _keybinds     = new KeybindService(_tolk, Log);
        // Inventory first: the hotbar menu reads the carried items from it.
        var descriptions = new GameDescriptionService(DataManager, SeStringEval, Log);
        _inventoryReader = new InventoryService(GameInventory, DataManager, ClientState, _config, _tolk, Log, descriptions, _gearInfo);
        _inventoryReader.UseGameGui(GameGui);
        _inventoryReader.ConfirmKeyIsDown = vk => vk is >= 0 and < 256 && _keyWasDown[vk];
        // Braucht nur das Item-Sheet: die Antwort kommt aus dem Detail-Agenten
        // des Spiels, den Fokus-Knoten holt er sich selbst (siehe ItemSlotService).
        _itemSlots       = new ItemSlotService(DataManager, Interop, Log);
        _hotbar       = new HotbarService(DataManager, ClientState, Framework, _gearInfo, _keybinds, _inventoryReader, _tolk, Log, descriptions, SeStringEval);
        _lootRolls    = new LootRollService(DataManager, ClientState, GameGui, _config, _gearInfo, _tolk, Log);
        _equipment    = new EquipmentService(GameInventory, _inventoryReader, DataManager, _gearInfo, _tolk, Log);
        var questObjects = new QuestObjectCatalog(DataManager, Log);
        _questMarkers = new QuestMarkerService(ClientState, DataManager, Log, questObjects: questObjects);
        _questObjectives = new QuestObjectiveAnnouncer(AddonLifecycle, _questMarkers, _tolk, Log)
        {
            IsEnabled = () => _config.AnnounceQuestObjectiveChanges,
            Suppress = () => !ClientState.IsLoggedIn || _textInputActive || _menu?.IsOpen == true,
        };
        _penumbra = new PenumbraIpc(PluginInterface, Log);
        _mods = new ModSwitchService(_penumbra, _config, Log);
        _places       = new PlacesService(DataManager, ClientState, Log);
        _fishing      = new FishingService(ObjectTable, ClientState, DataManager, _places, _tolk, _config, PluginInterface, Log);
        _fates        = new FateService(ClientState);
        _gathering    = new GatheringService(ObjectTable, ClientState, DataManager, _places, _tolk, Log);
        _eventAreas   = new EventAreaService(ClientState, DataManager, _places, Log);
        _bestiary     = new BestiaryService(DataManager, Log);
        _huntingLog   = new HuntingLogService(DataManager, ObjectTable, ClientState, _places, Log);
        // Die echten Umrisse der benannten Gebiete aus dem Zonen-Layout: die
        // Karte kennt fuer ein Gebiet nur ihre Beschriftung, das Layout kennt
        // alle seine Teilstuecke. Der Jagd-Suchlauf haengt daran.
        _areaRanges   = new AreaRangeService(DataManager, Log);
        // Alle Dungeon-, Pruefungs- und Raid-Eingaenge der WELT mit Stufe und Ort,
        // fuer die Browser-Kategorie "Alle Inhalte" (Spielerwunsch 2026-08-19:
        // *"eine kategorie wo man zu den dungeons laufen kann ... nach stufe
        // sortiert ... map uebergreifend hinlaufen"*). Braucht _places fuer die
        // Zonenrouten und muss deshalb dahinter stehen.
        _dutyEntrances = new DutyEntranceService(DataManager, ClientState, _places, Log);
        // Blaumagie als Wegweiser: welche Zauber fehlen, und wo sie zu holen sind.
        // Braucht _places fuer die Karten-Aufloesung, sonst nur die Sheets.
        _aozSources   = new AozSpellSourceService(DataManager, _places, Log);
        // Bestienbuch als Wegweiser: fehlende Bestien + Fundort (XBMPet/XBMManager).
        _xbmSources   = new XbmPetSourceService(_places, ObjectTable, DataManager, Log);
#if DEBUG
        // Misst am Aufzug, was ein Aufzug ueberhaupt ist - siehe LiftProbe.
        _liftProbe = new LiftProbe(ObjectTable, TargetManager, _tolk, Log);
        // Misst am Zonenwechsel, ob ExitRange.Scale das Halb- oder das Vollmass ist -
        // siehe ZoneExitProbe. Braucht keinen Startbefehl: der Wechsel ist das Ereignis.
        _zoneExitProbe = new ZoneExitProbe(ClientState, ObjectTable, DataManager, Log);
        // Beantwortet, ob die Absperrung am Tor zum Tiefen Wald gerade STEHT -
        // siehe CollisionProbe. Aus dem laufenden Layout, nicht aus der .lgb.
        _collisionProbe = new CollisionProbe(ObjectTable, ClientState, _tolk, Log);
        // Misst Absprung und Landung von Hand - Grundlage fuer Bruecken mit Sprung,
        // siehe JumpProbe. Laeuft ohne Befehl mit.
        _jumpProbe = new JumpProbe(ObjectTable, ClientState, Condition, Log);
        // Misst, welches Spiel-Signal ehrlich sagt, ob eine Aktion einsetzbar ist -
        // Grundlage fuer die Job-Anzeigen UND die Kombo-Ansage, siehe ActionSignalProbe.
        _actionProbe = new ActionSignalProbe(DataManager, TargetManager, JobGauges, _tolk, Log);
        // Bestienbaendiger: wo liegt TP / Instinkt? Kein BSTGauge in Dalamud —
        // siehe BeastmasterGaugeProbe.
        _bstGaugeProbe = new BeastmasterGaugeProbe(ObjectTable, _tolk, Log);
#endif
        // Echte Zonengrenzen statt Kartensymbol - nur als Zielgeber, siehe ZoneBorderService.
        _zoneBorders = new ZoneBorderService(DataManager, ClientState, Log);
        // Gegner des gerade LAUFENDEN Freibriefs, für die Freibrief-Kategorie
        // des Objekt-Browsers (Spielerwunsch 2026-08-18).
        _leveEnemies  = new LevequestEnemyService(DataManager, Log);
        // Die Aufgabenliste, die ein sehender Spieler am Bildschirmrand liest -
        // fuer Freibrief, Dungeon und FATE gleichermassen (Spielerwunsch
        // 2026-08-18, aufgekommen bei der Freibrief-Suche).
        _directorTodos = new DirectorTodoService(Log);
        // Neue Auftragssätze und der Kartenpunkt. Dieselbe Option wie der
        // Quest-Tracker. Die erste Messung nach dem Login bleibt stumm.
        _dutyGuidance = new DutyGuidanceService(
            _directorTodos, _questMarkers, ObjectTable, ClientState, _tolk, Log)
        {
            IsEnabled = () => _config.AnnounceQuestObjectiveChanges,
            Suppress = () => !ClientState.IsLoggedIn || _textInputActive || _menu?.IsOpen == true,
        };
        _routes       = new RouteService(PluginInterface, Log);
        _shops        = new ShopNpcService(DataManager, Log);
        // Shared by browser, target announcement, auto-walk and follow so all
        // four call the same object by the same name (user report 2026-08-08).
        _objectNames  = new ObjectNameService(DataManager, questObjects);
        // Die Stationen des Wegs DURCH eine Instanz, in Reihenfolge - der
        // Gegenentwurf zu allen anderen Kategorien, die nach Naehe sortieren
        // (Spielerwunsch 2026-08-29: *"eine kategorie die sich dungeon nennt so
        // das man sie nach der reie ablaufen kann"*). Braucht _objectNames, weil
        // eine Station nur ihre DataId mitbringt und der Name aus dem Sheet kommt.
        _dungeonRoute = new DungeonRouteService(PluginInterface, ClientState, _objectNames, Log);
        _dungeonPaths = new DungeonPathDownloadService(Log);
        _huntSpawns = new HuntSpawnCatalog();
        // Mitgelieferte Teamcraft-Standorte: fuellen die Luecken der
        // heruntergeladenen Liste und tragen allein, wenn der Download fehlt.
        var bundledHunts = _huntSpawns.LoadFallback(HuntSpawnCatalog.ReadBundledTeamcraft());
        if (bundledHunts == 0)
        {
            Log.Error("[Jagd] Mitgelieferte Teamcraft-Standorte fehlen im Plugin (Build-Fehler?).");
            _tolk.Speak(AccessibilityStrings.HuntSpawnsFailed);
        }
        else
            Log.Info($"[Jagd] {bundledHunts} mitgelieferte Teamcraft-Standorte geladen.");
        _huntSpawnDownload = new HuntSpawnDownloadService(Log);
        _updates = new UpdateService(Log, PluginInterface.AssemblyLocation.FullName);
        // Tells apart several objects sharing one name and remembers where the
        // player has been - a dungeon's four "Truhe" (user wish 2026-08-08).
        _objectMemory = new ObjectMemoryService(ObjectTable, ClientState, Log);
        // Farb-Rufnamen fuer die Gegner im Kampf. VOR der Navigation, weil deren
        // Zielansage die Farbe vor den Namen setzt (siehe EnemyMarkerService).
        _enemyMarkers = new EnemyMarkerService(ObjectTable, DataManager, _config, Log);
        _navigation   = new NavigationService(ClientState, ObjectTable, TargetManager, _tolk, _beacon, _escape, _cue, _questMarkers, _places, _fishing, _gathering, _fates, _eventAreas, _routes, _shops, _huntingLog, _areaRanges, _aozSources, _xbmSources, _dutyEntrances, _dungeonRoute, _leveEnemies, _objectNames, _objectMemory, _enemyMarkers, _config, DataManager, GameConfig, Log);
        _navigation.HuntSpawns = _huntSpawns;
        _gatherLog    = new GatherLogService(DataManager, ClientState, _places, Log);
        // Selbst abgelaufene Spuren über Lücken im Wegenetz - der Auto-Lauf
        // greift darauf zurück, wo das Netz endet (siehe TrailService).
        _trails     = new TrailService(PluginInterface, ObjectTable, ClientState, _tolk, _config, Log);
        // Gemessene Netzluecken und der Vorwaerts-Impuls in eine Zonengrenze.
        // Beide werden VOR dem Auto-Lauf gebaut, weil er sie benutzt; beide sind
        // dort optional, der Lauf laeuft ohne sie unveraendert weiter.
        _bridges     = new MeshBridgeService(ClientState, Log);
        _autoWalk   = new AutoWalkService(PluginInterface, ObjectTable, TargetManager, ClientState, _tolk, _config, _places, _routes, _trails, _bridges, _objectNames, Log);
        // Jagd: erscheint ein Exemplar waehrend der Areal-Suche, den Lauf vom
        // MapRange-Mittelpunkt auf das lebende Monster umbiegen (Numpad3 macht
        // das schon beim Start; ohne diesen Haken blieb der Suchlauf am Bahnhof).
        _navigation.OnHuntSpecimenFound = (obj, name) =>
        {
            if (!_autoWalk.IsActive) return;
            _autoWalk.RetargetToObject(obj, name);
        };
        // Erst jetzt: der Handler teilt sich die vnavmesh-Verbindung des Auto-Laufs,
        // statt eine zweite zu oeffnen.
        // Sagt, WAS im Weg steht, wenn ein Lauf sich festfaehrt - Wesen beim Namen,
        // Kulisse als das, was sie ist. Der Unterschied entscheidet, was der
        // Spieler tut: ein Spieler geht gleich weiter, eine Absperrung nie.
        _obstacles   = new ObstacleService(ObjectTable, _objectNames, Log);
        _autoWalk.Obstacles = _obstacles;
        // Freilauf-Anstoß und Kantentöne (Sprung/Absturz). Nach ObstacleService und
        // AutoWalk, weil er beide braucht; vor dem Framework-Tick verdrahtet.
        _movementAudio = new MovementAudioService(
            ObjectTable, Condition, _obstacles, _autoWalk.Navmesh, _cue, _config, Log,
            () => _autoWalk.IsActive || _autoWalk.IsFollowing);
        // Fliegen (V5.96): kennt die Flugbedingungen des Spiels und ruft das
        // Reittier. Wie die beiden Nachbarn optional - fehlt er, laeuft jeder Lauf
        // am Boden, genau wie vorher.
        _flight      = new FlightService(ClientState, Condition, DataManager, Log);
        _autoWalk.Flight = _flight;
#if DEBUG
        // Erst hier, nicht oben bei den uebrigen Sonden: sie misst das Urteil
        // DIESES Dienstes mit, muss ihn also schon haben.
        _flightProbe = new FlightProbe(ClientState, Condition, DataManager, _flight, _tolk, Log);
#endif
        _transitions = new ZoneTransitionHandler(ObjectTable, ClientState, _autoWalk.Navmesh, _tolk, _obstacles, Log);
        _autoWalk.Transitions = _transitions;
        // Der Peil-Ton spielt nur, solange ein Lauf laeuft - dafuer muss der
        // Navigationsdienst den Auto-Lauf fragen koennen. Auch das erst hier: er
        // wird ein paar Zeilen weiter oben gebaut, lange bevor es einen Auto-Lauf
        // gibt (siehe NavigationService.AutoWalk).
        _navigation.AutoWalk = _autoWalk;
        // Static, so it needs its log handed over once. Without it the turn still
        // happens, only the follow-up measurement in FacingService.Tick stays mute.
        FacingService.Configure(Log);
        // Die Konfiguration wegen der eigenen Reihenfolge der Nachlese-Kategorien
        // (User-Wunsch 2026-08-26): welcher Puffer wann drankommt und welcher gar
        // nicht, steht dort - siehe Configuration.ChatBufferOrder.
        _history    = new MessageHistoryService(_tolk, _config);
        // Die alte Nachlese laeuft parallel mit. Sie wird nur von den beiden
        // Chat-Lesern und dem Spiegel unten gefuellt - ausser dem Sprecher braucht
        // sie nur die Konfiguration, aus demselben Grund wie die neue.
        _legacyHistory = new LegacyChatHistoryService(_tolk, _config);
        // WAS DIE ALTE NACHLESE SONST NICHT SEHEN WUERDE: Dialogfenster und
        // System-Meldungen kommen aus dem UIReader, die Erfahrungspunkte aus dem
        // CombatService, und alle drei kennen nur den NEUEN Dienst. Der Spiegel
        // reicht genau diese Zeilen hinueber. Die Chat-Zeilen selbst laufen NICHT
        // hier durch (mirror: false im Chat-Leser) - die archiviert der alte Leser
        // mit seiner eigenen Kategorie-Zuordnung, sonst staende jede Zeile zweimal
        // im alten Verlauf.
        _history.Mirror = (key, text, partner) =>
        {
            var category = key == MessageHistoryService.DialogueKey
                ? LegacyChatHistoryService.Category.Dialogue
                : LegacyChatHistoryService.Category.System;
            _legacyHistory.Add(category, text, partner);
        };
        // Must exist before the UI reader: that one asks it for the labels of
        // icon buttons, which carry no text of their own.
        _tooltips   = new TooltipService(Interop, Log);
        // Charaktererstellung, Schritt Aussehen. Faehrt sich selbst ueber Update()
        // und liefert dem Fokus-Leser an einer Stelle den Satz zur Kategorie bzw.
        // zum Waehler-Eintrag.
        _charaMake  = new CharaMakeReader(ObjectTable, DataManager, GameGui, _tolk, Log, _tooltips);
        _uiReader   = new UIReaderService(AddonLifecycle, GameGui, _tolk, Log, ObjectTable, _inventoryReader, _gearInfo, _bestiary, _huntingLog, _history, _config, DataManager, _tooltips, _charaMake, _lootRolls, _itemSlots, _gatherLog, descriptions);
        _navigation.AetherWalks = territory => _uiReader.MissingAetherWalks(territory);
        _armouryTransfer = new ArmouryTransferService(DataManager, ClientState, GameGui, _uiReader, _tolk, Log);
        _armouryList = new ArmouryListService(GameGui, ClientState, KeyState, _inventoryReader, _gearInfo, _tolk, _config, Log);
        _inventoryList = new InventoryListService(GameGui, ClientState, KeyState, _inventoryReader, _tolk, _config, Log);
        _chatPlayer = new ChatPlayerService(ObjectTable, DataManager, GameGui, _navigation, _tolk, Log);
        _synthesis   = new SynthesisService(GameGui, _tolk, Log, ObjectTable);
        // [Handwerker-Notizbuch] Die Frage, die das Spiel nur fuer das ausgewaehlte
        // Rezept beantwortet: was ist mit dem Beutelinhalt jetzt herstellbar. Der
        // Bestandsleser liefert die Mengen, die Sheets die fehlenden Kristall-Ids.
        _recipeCraft = new RecipeCraftService(_inventoryReader, DataManager, GameGui, Log);
#if DEBUG
        // Teilt sich den Leser mit dem Fenster-Leser: dort haengen die geladenen
        // Sheet-Tabellen des Zauberbuchs.
        _aozProbe   = new AozNotebookProbe(_uiReader.AozNotebook, _aozSources, _tolk, Log);
#endif
        // [Chat-Puffer] Vor dem Chat-Leser gebaut, der sie fragt, welche Register eine
        // eingehende Zeile zeigen wuerden. Die aus den Sheets abgeleiteten Tabellen
        // entstehen hier; der LIVE-Zustand wird erst bei Bedarf gelesen, denn weder das
        // Log-Modul noch die Filterkonfiguration existieren, bevor der Spieler in einer
        // Welt ist.
        _chatFilters = new GameChatFilters(DataManager, GameConfig, Log);
        // [Chat-Puffer] Liest, welches Register das Spiel zeigt, und schaltet es auf den
        // beiden Registertasten ueber ChangeTab um - die spieleigene Funktion, dieselbe,
        // die auch der Registerknopf ausloest. Die Blaetterliste des Plugins folgt genau
        // diesem einen Index, es gibt also genau EINE Vorstellung von "aktuelles
        // Register", und sie gehoert dem Spiel.
        _chatTabs = new ChatTabControl(GameGui, Log);
        // [Chat-Puffer] Die Blaetterliste = die Kanaele, die das AKTIVE Register
        // eingeschaltet hat. Als Praedikat uebergeben und nicht als Liste, damit sie im
        // Moment des Tastendrucks aus den Live-Filterbytes des Spiels beantwortet wird -
        // eine frueher gebaute Liste waere eine zwischengespeicherte Kopie genau des
        // Zustands, dem hier gefolgt werden soll.
        //
        // Die drei Puffer, die keine Kanaele sind (Dialoge, eigene Meldungen, der
        // Sammelpuffer), gehoeren zu keinem Register und werden daher von keinem
        // verborgen.
        _history.BufferOffered = key =>
        {
            // Der "Alles"-Puffer eines Registers gehoert zu genau EINEM Register, wird
            // also von diesem und von keinem anderen angeboten - dafuer ist keine
            // Filterabfrage noetig, der Schluessel traegt die Antwort schon. Zuerst
            // geprueft, weil die beiden Praefixe verschieden sind und nur einer davon
            // die Filterbytes braucht.
            if (key.StartsWith(MessageHistoryService.TabKeyPrefix, StringComparison.Ordinal))
            {
                var active = _chatTabs.ActiveTabIndex;
                if (active < 0) return true;   // Chatlog nicht lesbar: nichts verbergen
                return key == MessageHistoryService.TabKey(active);
            }

            if (!key.StartsWith(MessageHistoryService.ChannelKeyPrefix, StringComparison.Ordinal)) return true;
            var tab = _chatTabs.ActiveTabIndex;
            if (tab < 0) return true;          // Chatlog nicht lesbar: nichts verbergen
            if (_chatFilters.ChannelsInTab(tab, _offeredChannels) != ChatFilterState.Ready)
                return true;
            foreach (var channel in _offeredChannels)
                if (MessageHistoryService.ChannelKey(channel) == key) return true;
            return false;
        };
        // [Chatstimme] Vor beiden Lesern gebaut, die ihre Zeilen darueber sagen.
        _chatVoice = new ChatVoiceService(_config, _tolk, Log, _chatFilters);
        // Erst jetzt: der Fenster-Leser wird weit oben gebaut, und die NPC-Dialoge
        // muessen dieselbe Stimme nehmen wie ihr Chat-Echo (siehe
        // ChatVoiceService.SpeakDialogueWindow).
        _uiReader.ChatVoice = _chatVoice;
        _chatReader = new ChatReaderService(ChatGui, _tolk, _config, _history, ObjectTable, Log, _chatFilters,
                                            () => !_config.UseLegacyChatSystem, _chatVoice);
        // Der alte Leser haengt an derselben Chat-Quelle. Er archiviert immer und
        // spricht nur, solange das alte System eingeschaltet ist - genau
        // spiegelbildlich zum neuen, so dass zu jedem Zeitpunkt genau EINER von
        // beiden redet.
        _legacyChatReader = new LegacyChatReaderService(ChatGui, _tolk, _config, _legacyHistory, ObjectTable, Log,
                                                        () => _config.UseLegacyChatSystem, _chatVoice);
        _chatChannel = new ChatChannelService(_legacyHistory, _tolk, Log);
        // [Chat-Puffer] Direkt nach dem Leser gebaut, dessen Archivweg und dessen Zaehler
        // gelaufener Nachrichten es beide braucht. Es tut nichts, solange das Log-Modul
        // und der Filterzustand nicht lesbar sind - also bis einige Sekunden nach einer
        // Anmeldung, und sofort nach einem Neuladen des Plugins, dem Fall, fuer den es da
        // ist.
        _chatBackfill = new ChatBackfill(_chatReader, _history, _chatFilters, Log);
        _toasts     = new ToastService(ToastGui, TargetManager, _tolk, _config, Log);
        _aoeWarn    = new AoeWarningService(_config, _sounds, Log);
        _warnVoice  = new WarningVoiceService(_config, Log);
        _combat     = new CombatService(ObjectTable, TargetManager, GameGui, DataManager, _tolk, _config, _history, _aoeWarn, _escape, _warnVoice, _leveEnemies, Log, descriptions);
        _positionalVoice = new PositionalVoiceService(_config, Log);
        _positional = new PositionalService(ObjectTable, TargetManager, DataManager, _positionalVoice, _cue, _tolk, _config, Log);
        _ground     = new GroundTargetService(TargetManager, descriptions, _tolk, Log);
        _snipe      = new SnipeAutoHandler(GameGui, DataManager, ClientState, ObjectTable, _tolk, Log);
        _aoeAutoTurn = new AoeAutoTurnService(_config, ObjectTable, ClientState, Condition, _combat, Log, _warnVoice, _tolk);
        _cooldown   = new CooldownService(ClientState, DataManager, _cue, _config, Log, ObjectTable);
        _jobGauge   = new JobGaugeService(JobGauges, ObjectTable, DataManager, _tolk, _cue, _config, Log);
        _dutyActions = new DutyActionService(DataManager, _tolk, _cue, _config, Log);
        _nocturneWarp = new NocturneWarpService(
            ClientState, ObjectTable, TargetManager, _cue, _config, Log);
        _blunderville = new BlundervilleGuideService(
            ClientState, ObjectTable, _tolk, _beacon, _config, Log);
        _vitals     = new VitalsService(ObjectTable, _config, _sounds, Log);
        // Die Zahlwoerter des Heilmonitors liegen als fertige Klangdateien neben
        // der Plugin-DLL (assets\partymonitor), uebernommen aus Sku.
        _partyMonitor = new PartyMonitorService(
            PartyList, ObjectTable, DataManager, _config, Log,
            System.IO.Path.Combine(
                PluginInterface.AssemblyLocation.Directory?.FullName ?? string.Empty,
                "assets", "partymonitor"));
        // Erst jetzt: die Zielansage haengt die Gruppennummer an, und der Monitor
        // wird nach der Navigation gebaut (siehe NavigationService.PartyMonitor).
        _navigation.PartyMonitor = _partyMonitor;
        _heading    = new HeadingService(ObjectTable, _tolk, _config, Log);
        _emote      = new EmoteService(DataManager, ClientState, _tolk, Log);
        _dalamudPlugins = new DalamudPluginsService(PluginInterface, _tolk, Log);
        _tripleTriad = new TripleTriadService(GameGui, _tolk, Log);
        // [Einstellungsmenue] Ein gesprochenes Menue, ueber den Nummernblock bedient.
        // Es speichert ueber dasselbe SavePluginConfig wie die Schaltbefehle, sofort bei
        // jeder Aenderung.
        // _heading: das Umschalten der Himmelsrichtung muss den Dienst neu einnorden,
        // sonst sagt er beim Wiedereinschalten die Richtung an, in die der Spieler
        // ohnehin schon schaut.
        // _chatFilters: der Chat-Abschnitt des Menues IST die Registerliste des Spiels,
        // also fragt er denselben Leser wie der Chat-Router.
        _menu       = new SpokenMenu(_tolk, Log);
        _menuInput  = new MenuInput(KeyState, Log, SpokenMenu.AllKeys());
        _shopQuantityInput = new MenuInput(KeyState, Log, UIReaderService.ShopQuantityKeys);
        _systemVolumeInput = new MenuInput(KeyState, Log, UIReaderService.ShopQuantityKeys);
        _tableInput = new MenuInput(KeyState, Log, UIReaderService.TableKeys);
        _options    = new OptionsMenu(_config, () => PluginInterface.SavePluginConfig(_config),
                                      _tolk, Log, _heading, _chatFilters, _aoeWarn, _warnVoice, _positionalVoice, _chatVoice, _cue,
                                      // [Reihenfolge] Die drei Dienste, die die
                                      // sortierbaren Listen fuehren. Alle drei sind
                                      // hier oben schon gebaut.
                                      _navigation, _legacyHistory, _history,
                                      // [Dungeon-Wege] Der Leser nennt dem Menue den
                                      // Bestand; das Laden selbst gibt das Menue an
                                      // das Plugin zurueck, weil dort der
                                      // Spiel-Thread und die Konfiguration liegen.
                                      _dungeonRoute, FetchDungeonPaths,
                                      // [Aktualisierung] Dasselbe Muster: der Dienst
                                      // sagt dem Menue, was er weiss; die beiden
                                      // Handlungen gehen ans Plugin zurueck.
                                      _updates, CheckForUpdate, InstallUpdate);

        // ── [Tiefes Gewoelbe] ──────────────────────────────────────────
        // Jede Beschreibung geht durch DeepDungeonText: der Sheet-Text traegt Makros
        // (darunter das Wort, das das jeweilige Gewoelbe fuer eine Ebene benutzt), die
        // ExtractText() wegwirft - der Auswerter des Spiels loest sie auf.
        _deepText    = new DeepDungeonText(SeStringEval, Log);
        // Die ebenenweiten Zustaende. Ein Gewoelbe fuehrt seine Verbote und seine
        // Pomander-Wirkungen auf dem Content-Director, NICHT in der StatusList des
        // Spielers - dafuer braucht es einen eigenen Leser.
        _deepState   = new DeepDungeonState(DataManager, Log, _deepText);
        // Die Ebene selbst - ihre Raeume und ihre Truhen - aus demselben Director.
        _deepRoomMap = new DeepDungeonRoomMap(DataManager, Log);
        _deepFloor   = new DeepDungeonFloor(DataManager, Log, _deepState, _deepRoomMap, ClientState);
        _deepNav     = new DeepDungeonNav(DataManager, Log, _objectNames, _deepFloor, _tolk, _config, ObjectTable);
        // Als Property uebergeben, damit NavigationService seine Signatur behaelt.
        _navigation.DeepDungeon = _deepNav;
        // Der aufgezeichnete Punkt eines Raumes ist der Ursprung seines Moduls in der
        // Layout-Datei und kann in einer Wand liegen; ResolveReachablePoint legt ihn auf
        // eine Stelle, die auch erreichbar ist. Ohne diese Zuweisung wird der Rohpunkt
        // benutzt, und der Lauf endet an der Wand.
        _deepNav.Walk = _autoWalk;
        // Damit ein Raumpunkt auf Netz gelegt werden kann, das der Spieler wirklich
        // erreicht: der Cache-Schluessel von vnavmesh kennt die Ebene nicht, jede Ebene
        // nach der ersten wuerde sonst auf den Waenden der vorigen laufen.
        _deepNav.Mesh = new DeepDungeonMesh(_deepFloor, _autoWalk.Navmesh, Log);
        _deepPanel   = new DeepDungeonPanel(DataManager, Log, _deepState, ObjectTable, _deepText);
        // Der Fokus-Leser benennt die Plaetze, die nur Symbole sind; die Ebene liefert
        // dem Ergebnisschirm seine Gegenprobe. Beide als Property, aus demselben Grund.
        _uiReader.DeepDungeonPanel = _deepPanel;
        _profileCursor = new CharacterProfileHandler(GameGui, _tolk, _tooltips, Log);
        _uiReader.CharacterProfile = _profileCursor;
        _uiReader.DeepDungeonFloor = _deepFloor;

        RegisterCommands();
        Framework.Update += OnFrameworkUpdate;
        ClientState.Login += OnLogin;

        // Already in the world when the plugin loads (hot reload, /xlplugins):
        // the HUD is long built, so no quiet period is needed - but the flag has
        // to be primed the same way for a normal login that follows.
        if (ClientState.IsLoggedIn)
            Log.Info("[Accessibility] Beim Laden bereits eingeloggt - keine Anmelde-Ruhephase noetig.");

        Log.Info($"FF14 Accessibility Plugin V{PluginVersion} [{PluginVersionTag}] geladen.");
        _tolk.Speak(AccessibilityStrings.VersionReady(PluginVersion));

        // [Dungeon-Wege] Einmal beim Start, und nur wenn der Ordner LEER ist.
        // Entschieden wird am Inhalt des Ordners, nicht an einem gespeicherten
        // Merker: ein Merker, der "schon geholt" behauptet, waehrend der Ordner
        // leer ist (geloescht, neuer Rechner, fehlgeschlagenes Entpacken), liesse
        // die Kategorie genau so lautlos verschwinden wie in v5.94.
        if (_config.DungeonPathsAutoDownload && _dungeonRoute.CountPathFiles() == 0)
            BeginDungeonPathFetch(announceStart: false);

        // [Jagdstandorte] Einmal, und nur wenn die Datei fehlt. Eine vorhandene
        // Datei wird gelesen, auch wenn das Netz aus ist. Erfolg bleibt im Log.
        var huntFile = Path.Combine(PluginInterface.GetPluginConfigDirectory(),
                                    HuntSpawnCatalog.FolderName, HuntSpawnCatalog.FileName);
        if (File.Exists(huntFile))
        {
            if (_huntSpawns.TryLoad(huntFile, out var huntPoints, out var huntError))
                Log.Info($"[Jagd] {huntPoints} Standorte aus der gespeicherten Liste.");
            else
            {
                Log.Error($"[Jagd] Standortliste unlesbar: {huntError}");
                _tolk.Speak(AccessibilityStrings.HuntSpawnsFailed);
            }
        }
        else
            BeginHuntSpawnFetch();
    }

    // ── [Dungeon-Wege] ────────────────────────────────────────────────

    /// <summary>Vom Optionsmenue ausgeloest: laedt die Wegdateien neu, mit
    /// gesprochener Quittung schon beim Start.</summary>
    private void FetchDungeonPaths() => BeginDungeonPathFetch(announceStart: true);

    /// <summary>
    /// Startet den Download und meldet das Ergebnis.
    ///
    /// <para>
    /// DIE RUECKKEHR AUF DEN SPIEL-THREAD IST PFLICHT, nicht Vorsicht: aus dem
    /// Fortsetzungs-Thread heraus wuerden hier der Screenreader, die
    /// Konfiguration und der Cache des Lesers angefasst, und keines der drei ist
    /// dafuer gebaut. <c>RunOnFrameworkThread</c> ist der Weg, den Dalamud dafuer
    /// anbietet.
    /// </para>
    ///
    /// <para>
    /// Kein <c>await</c> hier, also auch keine unbeobachtete Ausnahme: der
    /// Dienst faengt selbst und liefert den Fehlschlag als Ergebnis.
    /// </para>
    /// </summary>
    private void BeginDungeonPathFetch(bool announceStart)
    {
        if (_dungeonPaths.IsRunning) return;
        if (announceStart) _tolk.SpeakInterrupt(AccessibilityStrings.DungeonPathsFetching);

        _ = Task.Run(async () =>
        {
            var result = await _dungeonPaths.FetchAsync(_dungeonRoute.PathFolder, _shutdown.Token)
                                            .ConfigureAwait(false);

            // Das Plugin wird gerade entladen: hier ist NICHTS mehr anzufassen -
            // weder der Screenreader noch die Konfiguration, und der Sprung auf
            // den Spiel-Thread selbst wuerde auf ein abgebautes Framework laufen.
            if (_shutdown.IsCancellationRequested) return;

            try
            {
                await Framework.RunOnFrameworkThread(() =>
                {
                    if (!result.Ok)
                    {
                        // Auch der stille Start meldet den FEHLSCHLAG. Ein Spieler,
                        // der spaeter im Dungeon keine Kategorie findet, soll
                        // wissen, dass es daran lag - und nicht am Dungeon.
                        _tolk.Speak(AccessibilityStrings.DungeonPathsFailed);
                        return;
                    }

                    // Erst der Cache, dann die Ansage: der Leser haelt den leeren
                    // Ordner sonst bis zum naechsten Zonenwechsel fest, und die
                    // Kategorie bliebe trotz gemeldetem Erfolg aus.
                    _dungeonRoute.Reload();
                    _config.DungeonPathsLastFetch = DateTime.Now.ToString("yyyy-MM-dd");
                    PluginInterface.SavePluginConfig(_config);
                    _tolk.Speak(AccessibilityStrings.DungeonPathsFetched(result.Files));
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Der Sprung auf den Spiel-Thread ist ein Dalamud-Aufruf und kann
                // im Entlade-Rennen doch noch werfen. Unbeobachtet duerfte die
                // Ausnahme nicht bleiben - sie beendete sonst irgendwann den
                // Finalizer-Thread.
                Log.Error($"[Dungeon] Ergebnis des Downloads nicht zustellbar: {ex.Message}");
            }
        });
    }

    /// <summary>
    /// Fetches the hunt spawn list when the cache file is missing. Success is
    /// logged. Failure is spoken once, and hunts keep the area search.
    /// </summary>
    private void BeginHuntSpawnFetch()
    {
        if (_huntSpawnDownload.IsRunning) return;
        var file = Path.Combine(PluginInterface.GetPluginConfigDirectory(),
                                HuntSpawnCatalog.FolderName, HuntSpawnCatalog.FileName);

        _ = Task.Run(async () =>
        {
            var result = await _huntSpawnDownload.FetchAsync(file, _shutdown.Token).ConfigureAwait(false);
            if (_shutdown.IsCancellationRequested) return;

            try
            {
                await Framework.RunOnFrameworkThread(() =>
                {
                    if (!result.Ok)
                    {
                        if (result.Error != "abgebrochen")
                            _tolk.Speak(AccessibilityStrings.HuntSpawnsFailed);
                        return;
                    }

                    if (!_huntSpawns.TryLoad(file, out var count, out var error))
                    {
                        Log.Error($"[Jagd] Standortliste nach dem Laden unbrauchbar: {error}");
                        _tolk.Speak(AccessibilityStrings.HuntSpawnsFailed);
                        return;
                    }

                    Log.Info($"[Jagd] {count} Standorte geladen.");
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Error($"[Jagd] Ergebnis des Standort-Downloads nicht zustellbar: {ex.Message}");
            }
        });
    }

    // ── [Aktualisierung] ──────────────────────────────────────────────────────

    /// <summary>
    /// Fragt GitHub nach einer neueren Fassung und sagt das Ergebnis an.
    ///
    /// <para>Dieselbe Bauweise wie <see cref="BeginDungeonPathFetch"/>: der Dienst
    /// faengt selbst, die Antwort kehrt ueber
    /// <c>Framework.RunOnFrameworkThread</c> zurueck, weil von dort aus der
    /// Screenreader angefasst wird.</para>
    /// </summary>
    private void CheckForUpdate()
    {
        if (_updates.IsRunning) return;
        _tolk.SpeakInterrupt(AccessibilityStrings.UpdateChecking);

        _ = Task.Run(async () =>
        {
            var result = await _updates.CheckAsync(_shutdown.Token).ConfigureAwait(false);
            if (_shutdown.IsCancellationRequested) return;

            try
            {
                await Framework.RunOnFrameworkThread(() =>
                {
                    if (!result.Ok)
                    {
                        _tolk.Speak(AccessibilityStrings.UpdateFailed);
                        return;
                    }

                    _tolk.Speak(result.IsNewer
                        ? AccessibilityStrings.UpdateAvailable(result.RemoteVersion)
                        : AccessibilityStrings.UpdateUpToDate(result.LocalVersion));
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Error($"[Update] Ergebnis der Abfrage nicht zustellbar: {ex.Message}");
            }
        });
    }

    /// <summary>
    /// Spielt die zuletzt gefundene Fassung ein.
    ///
    /// <para>
    /// WARUM NICHT IM KAMPF UND NICHT WAEHREND EINER LAUFSTRECKE: geschriebene
    /// Plugin-DLL heisst Neuladen durch Dalamud, und ein Neuladen nimmt in dem
    /// Moment alles mit - Tastenbelegung, Ansagen, den laufenden Weg. Wer gerade
    /// kaempft oder unterwegs ist, stuende ohne Vorwarnung ohne Plugin da und
    /// koennte den Grund nicht sehen. Die paar Sekunden Aufschub sind billiger
    /// als diese Ueberraschung.
    /// </para>
    ///
    /// <para>
    /// NACH DEM ERFOLG WIRD NICHTS MEHR ANGEFASST. Die Ansage geht raus, bevor
    /// Dalamud in etwa einer halben Sekunde neu laedt und diese Assembly mitnimmt
    /// (LocalDevPlugin.OnFileChanged). Alles, was danach noch liefe, liefe auf
    /// einem Plugin, das es nicht mehr gibt.
    /// </para>
    /// </summary>
    private void InstallUpdate()
    {
        if (_updates.IsRunning) return;

        var pending = _updates.LastCheck;
        if (pending is not { Ok: true, IsNewer: true, DownloadUrl: not null })
        {
            // Ohne Fund gibt es nichts einzuspielen. Kann der Spieler ueber das
            // Menue nicht ausloesen (die Zeile erscheint nur nach einem Fund),
            // aber ein stiller Fehlschlag waere hier die schlechteste Auskunft.
            _tolk.SpeakInterrupt(AccessibilityStrings.UpdateFailed);
            return;
        }

        if (Condition[ConditionFlag.InCombat] || _autoWalk.IsActive || _autoWalk.IsFollowing)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.UpdateBusyNow);
            return;
        }

        var version = pending.RemoteVersion;
        _tolk.SpeakInterrupt(AccessibilityStrings.UpdateInstalling(version));

        _ = Task.Run(async () =>
        {
            var result = await _updates.InstallAsync(pending.DownloadUrl, _shutdown.Token)
                                       .ConfigureAwait(false);
            if (_shutdown.IsCancellationRequested) return;

            try
            {
                await Framework.RunOnFrameworkThread(() =>
                {
                    if (result.Ok)
                    {
                        _tolk.Speak(AccessibilityStrings.UpdateInstalledRestarting(version));
                        return;
                    }

                    _tolk.Speak(result.BlockedFiles.Count > 0
                        ? AccessibilityStrings.UpdateNeedsInstaller
                        : AccessibilityStrings.UpdateFailed);
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Error($"[Update] Ergebnis des Einspielens nicht zustellbar: {ex.Message}");
            }
        });
    }

    private void RegisterCommands()
    {
        // /acc nav  â†’ Richtung zum Ziel
        // /acc set  â†’ Aktuelles Spielziel verfolgen
        // /acc near â†’ Objekte in der Nähe
        // /acc stop â†’ Sprache stoppen
        // /acc diag â†’ Diagnosedatei auf den Desktop (Fehlerbericht)
        CommandManager.AddHandler("/acc", new CommandInfo(OnCommand)
        {
            HelpMessage = "FF14 Accessibility: nav, set, near, translate, aoeturn, mods, fps, perform, spawn, keys, diag, stop, help"
        });
    }

    /// <summary>
    /// Writes the skill menu's current contents plus the plugin's own log to a
    /// single file on the desktop.
    /// <para>
    /// Why a named command instead of only the hidden log: a report from a blind
    /// player has to be one action, not a walk through install folders. The user
    /// types <c>/acc diag</c>, hears the path, and attaches that file.
    /// </para>
    /// </summary>
    private void WriteDiagnosticsFile()
    {
        _tolk.SpeakInterrupt(AccessibilityStrings.DiagnoseRunning);

        // Log only, as it was: the actual skill list is written by the Hotbar
        // service into the same file, so the report carries both halves.
        var entries = _hotbar.WriteSkillDiagnostics();

        var path = PluginFileLog.CopyToDesktop("FF14Accessibility-Diagnose.txt");
        if (path == null)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.DiagnoseFailed);
            return;
        }

        // The class name, not the internal job id: a blind player comparing our
        // number against what the game calls their class cannot be asked to
        // translate "11" into "Goldsmith" (build 6.08.39 logged exactly that).
        var className = ObjectTable.LocalPlayer is { } me
            ? PlayerInfo.JobName(DataManager, me)
            : string.Empty;
        if (className.Length == 0) className = _hotbar.SkillCount.ToString();

        _tolk.SpeakInterrupt(AccessibilityStrings.DiagnoseSaved(className, path, entries));
    }

    private void ReadCraftOrCurrentFocus()
    {
        if (_synthesis.IsWindowOpen())
            _tolk.SpeakInterrupt(_synthesis.DescribeNow());
        else
            _uiReader.ReadCurrentFocus();
    }

    private void OnCommand(string command, string args)
    {
        var trimmed = args.Trim();

        var autoTurnReply = AoeAutoTurn.HandleCommand(trimmed, _config,
            () => PluginInterface.SavePluginConfig(_config));
        if (autoTurnReply != null)
        {
            _tolk.SpeakInterrupt(autoTurnReply);
            return;
        }

        var translationReply = GameTextTranslation.HandleCommand(trimmed, _config,
            () => PluginInterface.SavePluginConfig(_config));
        if (translationReply != null)
        {
            _tolk.SpeakInterrupt(translationReply);
            return;
        }

        // "dump" nimmt einen optionalen Addon-Namen â€” muss vor dem switch geprüft werden
        if (trimmed.StartsWith("dump", StringComparison.OrdinalIgnoreCase))
        {
            var dumpArg = trimmed.Length > 4 ? trimmed[4..].Trim() : string.Empty;
            _uiReader.DumpAddon(dumpArg);
            return;
        }

        // "trail loeschen <nr>" nimmt eine Nummer - vor dem switch prüfen.
        // Die Nummer ist die aus "/acc trails", also pro Gebiet gezählt.
        if (trimmed.StartsWith("trail ", StringComparison.OrdinalIgnoreCase))
        {
            var arg = trimmed[6..].Trim();
            var parts = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 &&
                (parts[0].Equals("del", StringComparison.OrdinalIgnoreCase) ||
                 parts[0].Equals("loesch", StringComparison.OrdinalIgnoreCase) ||
                 parts[0].Equals("löschen", StringComparison.OrdinalIgnoreCase)) &&
                int.TryParse(parts[1], out var number))
            {
                _trails.DeleteTrail(number);
            }
            else
            {
                _tolk.SpeakInterrupt(AccessibilityStrings.TrailCommandHelp);
            }
            return;
        }

        // "lang" nimmt ein Sprach-Argument (de/en/auto) - vor dem switch prüfen
        if (trimmed.StartsWith("lang", StringComparison.OrdinalIgnoreCase))
        {
            var langArg = trimmed.Length > 4 ? trimmed[4..].Trim() : string.Empty;
            SetLanguage(langArg);
            return;
        }

        if (TryHandleModsCommand(trimmed)) return;

        if (trimmed.StartsWith("spawn", StringComparison.OrdinalIgnoreCase))
        {
            var lines = _huntingLog.DumpSpawnProbe();
            _tolk.SpeakInterrupt(lines > 0
                ? AccessibilityStrings.SpawnProbeResult(lines)
                : AccessibilityStrings.SpawnProbeFailed);
            return;
        }

        switch (trimmed.ToLower())
        {
            case "nav":
                _navigation.AnnounceDirection();
                break;
            case "set":
                _navigation.SetTargetFromGameTarget();
                break;
            case "clear":
                _navigation.ClearTarget();
                break;
            case "near":
                _navigation.AnnounceNearbyObjects(_config.NearbyDistance);
                break;
            case "stop":
                _aoeAutoTurn.Cancel();
                _warnVoice.Silence();
                _tolk.Silence();
                _chatVoice.Silence();
                break;
            case "status":
                _combat.AnnounceStatus();
                break;
            case "ui":
                ReadCraftOrCurrentFocus();
                break;
            case "win":
                _uiReader.AnnounceActiveWindow();
                break;
            case "keys":
                _keybinds.DumpKeybinds(GetPluginKeys());
                break;
            case "fps": case "кадры": case "кадров":
            case "bilder": case "frames": case "bildrate":
                AnnounceFrameRate();
                break;
            case "auftritt": case "perform": case "выступление": case "выступлен":
                _uiReader.DumpPerformanceDetail();
                break;
            case "spur": case "речь": case "запись":
            case "sprache": case "spurtrace":
                ToggleSpeechTrace();
                break;
            // Russian aliases: the whole interface is Russian, so a blind player
            // should not have to switch keyboard layout mid-report (she asked
            // for exactly this on 2026-09-26).
            case "diag":
            case "diagnose":
            case "диаг":
            case "диагностика":
                WriteDiagnosticsFile();
                break;
            case "fish":
                _fishing.AnnounceSpotsInCurrentZone();
                break;
            case "fishobj":
                _fishing.ProbeNearbyObjects();
                break;
            case "fishhere":
                _fishing.CaptureHere();
                break;
            case "gather":
                _gathering.AnnounceSpotsInCurrentZone();
                break;
#if DEBUG
            case "gatherlogprobe":
                _tolk.SpeakInterrupt(_gatherLog.Probe());
                break;
#endif
            // Die Handwerks-Probe hat bewusst KEINEN eigenen Befehl: sie laeuft
            // in /acc diag mit. Ein DEBUG-gegateter Befehl existiert in der
            // Release-Auslieferung nicht - 6.08.48 hat genau das getan und der
            // Spieler bekam "Unbekannter Befehl" (siehe ProbeCraftDescriptions).
            case "gathergo":
                GatherWalkToNearest();
                break;
            case "soundtest":
                SoundTest();
                break;
            case "crossbar":
                _hotbar.ToggleSkillMenu(controllerMode: true);
                break;
            // The same skill menu without the bar picker: for keyboard hotbars
            // the game already knows the key, so choosing a bar first is a step
            // that leads nowhere (her report 2026-09-26).
            case "skills":
            case "умения":
                _hotbar.OpenSkillMenuDirect();
                break;
            case "crossread":
                _hotbar.ReadCrossHotbar();
                break;
            // Das Synthese-Fenster auf Anforderung: dieselben Zahlen noch einmal,
            // mit Gegenstand, Schritt und laufenden Effekten.
            case "synthese":
            case "synthesis":
                _tolk.SpeakInterrupt(_synthesis.DescribeNow());
                break;
            // Dasselbe wie die Taste im offenen Notizbuch, nur zum Tippen: was
            // ist mit dem Beutelinhalt jetzt herstellbar.
            case "craftable":
            case "machbar":
                _tolk.SpeakInterrupt(_recipeCraft.DescribeCraftableFromBag(
                    AccessibilityStrings.SpokenKeyLabel(_config.KeyTakeHqMaterials)));
                break;

            case "trails":
                _trails.AnnounceTrails();
                break;
            // Das ganze Kampffeld auf einmal: wie viele Gegner, welche Farbe ist
            // wer, und wer davon auf einem selbst. Als BEFEHL und nicht als
            // Taste, weil im Plugin keine freie Taste mehr ist - Strg+F*,
            // Umschalt+F* und Strg+Umschalt+F* sind zu zwoelft belegt, und von
            // den Strg+Numpad-Kombis kommen bei diesem Spieler nur 0, 3 und 5 an
            // (docs/game-api.md, Korrektur 2026-08-19), die ebenfalls vergeben
            // sind. Eine Doppelbelegung waere schlimmer als ein Befehl.
            case "gegner":
            case "enemies":
                _tolk.SpeakInterrupt(_enemyMarkers.DescribeField());
                break;
            // Mitgliedschaft vs. Agent-Tab vs. RankData-Slots — wenn Kategorie
            // und Bestiarium verschiedene Gesellschaften nennen (User 2026-09-20).
            case "huntprobe":
            case "jagdsond":
                _tolk.SpeakInterrupt(_huntingLog.ProbeHuntingLog());
                break;
#if DEBUG
            // Objekt-Sonde per Befehl: auf Strg+F5 kommt sie nur ans Ruder, wenn
            // KEIN Fenster offen ist (der Menü-Dump gewinnt dort) - in der freien
            // Welt mit sichtbaren HUD-Addons war sie praktisch nicht auslösbar.
            case "objprobe":
                _navigation.DumpNearbyObjects();
                break;
            // Misst, warum ein Gegenstand nicht auf der Leiste landet: loggt den
            // Slot-Zustand nach JEDEM Schritt und probiert die Alternativen durch.
            case "hotbarprobe":
                _hotbar.ProbeItemAssignment();
                break;
            // Beantwortet "komme ich schon ins Tiefe Gewoelbe?" aus dem Spiel
            // selbst, statt es aus Quest-Wissen zu raten.
            case "deepdungeon":
                ProbeDeepDungeonUnlock();
                break;
            // Aufzug/Plattform: misst, ob man draufsteht und mitfaehrt, statt es
            // aus Geometrie zu raten (Frage des Users 2026-08-19).
            case "lift":
            case "liftprobe":
                _liftProbe.Start();
                break;
            // Steht die Absperrung am Tor gerade? Liest das laufende Layout statt
            // der .lgb, weil QST_-Layer nach Questfortschritt geschaltet werden.
            case "coll":
            case "collprobe":
                _collisionProbe.Dump();
                break;
            // Welches Signal sagt ehrlich "jetzt einsetzbar"? Schnappschuss aller
            // Leisten-Aktionen mit Status, Leuchten, Ressourcen und Kombo.
            case "ap":
            case "actionprobe":
                _actionProbe.Dump();
                break;
            // Traegt IsAetherCurrentZoneComplete auch fuer die Gebiete des
            // Grundspiels? Die eine Flugbedingung, die keine Quelle beantwortet -
            // siehe FlightProbe.
            case "flyprobe":
                _flightProbe.Dump();
                break;
            // Zauberbuch der Blaumagie: Schnappschuss aller 16 Kacheln, 24
            // Plaetze und des Detail-Feldes. Klaert die drei Fragen, die der
            // Quellcode offen laesst - siehe AozNotebookProbe.
            case "aoz":
            case "aozprobe":
                _aozProbe.Dump();
                break;
            // Bestienbaendiger-Jobanzeige: Rohbytes + Addon-Kandidaten + Status.
            // Collect erst nach Messung — siehe BeastmasterGaugeProbe.
            case "bst":
            case "bstprobe":
                _bstGaugeProbe.Dump();
                break;
#endif
            case "cooldowns":
            case "cd":
                ToggleSkillReady();
                break;
            // Fliegen beim Auto-Lauf: umschalten, und dabei sagen, ob es hier
            // ueberhaupt geht. Der Grund gehoert zum Schalter, nicht in jeden
            // Lauf - in einer Stadt waere er sonst bei jedem Numpad3 zu hoeren.
            case "fly":
            case "fliegen":
                ToggleFlying();
                break;
            // Landen. FF14 hat dafuer KEINE Taste - man sinkt, bis die Figur
            // aufsetzt (gemessen 2026-09-01: "Absteigen" wirkt in der Luft
            // nicht). Blind heisst das: eine Taste halten und raten, wann der
            // Boden kommt. Das nimmt der Befehl ab.
            case "land":
            case "landen":
                _autoWalk.LandNow();
                break;
            case "help":
                AnnounceHelp();
                break;
            default:
                _tolk.SpeakInterrupt(AccessibilityStrings.UnknownCommand);
                break;
        }
    }

#if DEBUG
    /// <summary>
    /// Answers "can I enter a deep dungeon yet?" from the game's own unlock state
    /// (UIState.IsInstanceContentUnlocked, ilspycmd 2026-08-14) instead of guessing
    /// from quest knowledge. The four entry contents and their names come from the
    /// offline sheet dump of the same day (ContentFinderCondition, ContentType
    /// "Tiefe Gewölbe"); only the FIRST tier of each dungeon is asked, since that
    /// is the one an entry requires.
    /// </summary>
    private unsafe void ProbeDeepDungeonUnlock()
    {
        (uint Id, string Name)[] entries =
        {
            (60001, "Palast der Toten"),
            (60021, "Himmelssäule"),
            (60031, "Eureka Orthos"),
            (60041, "Pilgers Pfad"),
        };

        var parts = new List<string>();
        foreach (var (id, name) in entries)
        {
            bool open;
            // External game call resolved by signature: report the failure instead
            // of turning it into a silent "locked".
            try
            {
                open = FFXIVClientStructs.FFXIV.Client.Game.UI.UIState.IsInstanceContentUnlocked(id);
            }
            catch (Exception ex)
            {
                Log.Error($"[DeepDungeon] Abfrage für {name} ({id}) fehlgeschlagen: {ex.Message}");
                continue;
            }

            Log.Info($"[DeepDungeon] {name} (Inhalt {id}): freigeschaltet={open}");
            if (open) parts.Add(name);
        }

        var msg = parts.Count > 0
            ? $"Freigeschaltet: {string.Join(", ", parts)}."
            : "Kein Tiefes Gewölbe freigeschaltet.";
        Log.Info($"[DeepDungeon] {msg}");
        _tolk.SpeakInterrupt(msg);
    }
#endif

    /// <summary>
    /// Handles "/acc lang &lt;de|en|auto&gt;": switches the announcement language,
    /// persists it in the config so it survives a restart, and confirms the new
    /// setting spoken in the language just chosen. An unknown/empty argument
    /// speaks the usage hint and changes nothing.
    /// </summary>
    private void SetLanguage(string arg)
    {
        var mode = Loc.ParseArg(arg);
        if (mode is null)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.LanguageUsage);
            return;
        }

        _config.Language = mode.Value;
        Loc.Mode = mode.Value;                 // take effect immediately for the confirmation below
        PluginInterface.SavePluginConfig(_config);

        // Name the resolved language; "auto" also reports which one Windows picked.
        var languageName = Loc.IsRussian ? AccessibilityStrings.LanguageRussian
                         : Loc.IsGerman ? AccessibilityStrings.LanguageGerman
                         : AccessibilityStrings.LanguageEnglish;
        _tolk.SpeakInterrupt(mode.Value == LanguageMode.Auto
            ? AccessibilityStrings.LanguageAuto(languageName)
            : AccessibilityStrings.LanguageSet(languageName));
    }

    /// <summary>
    /// All plugin hotkeys from the config as (function, key label, VK code) â€”
    /// input for the keybind conflict check (/acc keys).
    /// </summary>
    private List<(string Function, string KeyName, int VirtualKey, bool Ctrl, bool Shift, bool Alt)> GetPluginKeys()
    {
        var keys = new List<(string, string, int, bool, bool, bool)>();
        foreach (var (function, keyName) in new[]
        {
            ("Hilfe",             _config.KeyHelp),
            ("Nächstes Objekt",   _config.KeyNextObject),
            ("Vorheriges Objekt", _config.KeyPrevObject),
            ("Kategorie",         _config.KeyCategory),
            ("Kategorie zurück",  _config.KeyCategoryPrev),
            ("Gehhilfe",          _config.KeyWalkGuide),
            ("Auto-Lauf",         _config.KeyAutoWalk),
            ("Ziel folgen",       _config.KeyFollowTarget),
            ("Routen-Vorschau",   _config.KeyRoutePreview),
            ("Zur Wegrichtung drehen", _config.KeyFaceWaypoint),
            ("Zu Koordinaten",    _config.KeyGotoCoords),
            ("Koordinaten kopieren", _config.KeyCopyCoords),
            ("Menü vorlesen",  _config.KeyReadUI),
            ("Чтение по строкам", _config.KeyReadTable),
            ("Sprache stopp",  _config.KeySilence),
            ("Kampfstatus",    _config.KeyCombatStatus),
            ("Ziel-HP",        _config.KeyTargetStatus),
            ("Lage zum Gegner", _config.KeyPositional),
            ("SP-Stand",       _config.KeySpStatus),
            ("Wirkungen",      _config.KeyStatusEffects),
            ("Spielermenue",   _config.KeyPlayerMenu),
            ("Himmelsrichtung an/aus", _config.KeyToggleHeading),
            ("Flächenwarnung an/aus", _config.KeyToggleAoeWarning),
            ("Peil-Ton an/aus", _config.KeyToggleBeacon),
            ("Sonderaktion 1", _config.KeyDutyAction1),
            ("Sonderaktion 2", _config.KeyDutyAction2),
            ("Sonderaktionen ansagen", _config.KeyDutyActionList),
            ("Heilmonitor an/aus", _config.KeyPartyMonitor),
            ("Gruppe mit Nummern", _config.KeyPartyRoster),
            ("UI-Dump",        _config.KeyDumpUI),
            ("Aktives Fenster", _config.KeyWhereAmI),
            ("Aktionsleiste",  _config.KeyReadHotbar),
            ("Inventar",       _config.KeyReadInventory),
            ("Gil",            _config.KeyReadGil),
            ("Alle Ausrüstungsteile in Arsenaltruhe legen", _config.KeyMoveToArmoury),
            ("Количество покупки", _config.KeyShopQuantity),
            ("Stufe",          _config.KeyLevelExp),
            ("Erholungsbonus", _config.KeyRestedStatus),
            ("Chocobo-Rang",   _config.KeyChocoboRank),
            ("Mitstreiter-Fenster", _config.KeyCompanionWindow),
            ("Emote weiter",   _config.KeyEmoteNext),
            ("Emote zurück",   _config.KeyEmotePrev),
            ("Emote ausführen", _config.KeyEmoteDo),
            ("Bestiarium, im Rezeptbuch herstellbar", _config.KeyBestiary),
            ("HQ-Materialien im Rezeptbuch übernehmen", _config.KeyTakeHqMaterials),
            ("Benachrichtigung", _config.KeyNotification),
            ("Ausrüstung",     _config.KeyReadEquipment),
            ("Ausrüstung vergleichen", _config.KeyItemCompare),
            ("Beste Ausrüstung", _config.KeyEquipBest),
            ("Zufälliges Aussehen", _config.KeyRandomLook),
            ("Skill-Menü",     _config.KeySkillMenu),
            ("Job-Anzeige",    _config.KeyJobGauge),
            ("Nachlese Kategorie zurück", _config.KeyChatCatPrev),
            ("Nachlese Kategorie vor",    _config.KeyChatCatNext),
            ("Nachlese älter", _config.KeyChatReadOlder),
            ("Nachlese neuer", _config.KeyChatReadNewer),
            // [Chat-Puffer] Mit in der Konfliktpruefung, damit ein Patch, der eine
            // dieser Kombis belegt, im Keybind-Dump auffaellt statt im Spiel.
            ("Nachlese Anfang", _config.KeyChatReadOldest),
            ("Nachlese Ende",   _config.KeyChatReadNewest),
            ("Chat-Registerkarte zurück", _config.KeyChatTabPrev),
            ("Chat-Registerkarte vor",    _config.KeyChatTabNext),
            ("Chat-Absender Menü",        _config.KeyChatPlayerMenu),
            ("Einstellungen",   _config.KeyOptionsMenu), // [Einstellungsmenue]
            ("Plugin-Liste weiter",  _config.KeyPluginsNext),
            ("Plugin-Liste zurück",  _config.KeyPluginsPrev),
            ("Plugin-Einstellungen", _config.KeyPluginsConfig),
            ("Kartenspiel Brett", _config.KeyReadBoard),
            ("Kartenspiel Hand",  _config.KeyReadHand),
            ("Spur aufzeichnen",  _config.KeyRecordTrail),
            ("Aufgabenliste",     _config.KeyReadTasks),
        })
        {
            var parsed = ParseKeySpec(keyName);
            if (parsed.Vk >= 0)
                keys.Add((function, keyName, parsed.Vk, parsed.Ctrl, parsed.Shift, parsed.Alt));
        }
        return keys;
    }

    /// <summary>
    /// Die EINE Tabelle, die einen Konfigurationsnamen ("Pos1") auf seinen
    /// Windows-Tastencode abbildet.
    ///
    /// <para>
    /// Hier stand bis 2026-08-24 eine ZWEITE, handgeschriebene Kopie, und die war
    /// unvollstaendig: sie kannte als Buchstaben nur N, H und L und kein Pos1.
    /// <see cref="ParseKeySpec"/> schlug in dieser Kopie nach, <see cref="KeyNames"/>
    /// wurde nur fuer das Einstellungsmenue benutzt - mit dem Ergebnis, dass
    /// "Strg+F" (Tiefes Gewoelbe), "Umschalt+Pos1" und "Alt+Pos1" beim Laden als
    /// "Unbekannte Tastenangabe" verworfen wurden und im Spiel einfach nichts taten.
    /// Der Kommentar in KeyNames.cs behauptete schon damals, ParseKeySpec lese dort
    /// nach; jetzt stimmt das wieder.
    /// </para>
    ///
    /// <para>
    /// WARUM DIE DOPPELUNG TOEDLICH WAR und nicht bloss unschoen: die Tabelle
    /// entscheidet zweimal. <see cref="UpdateKeyEdges"/> verfolgt NUR die Tasten
    /// darin, und <see cref="ParseKeySpec"/> loest nur Namen daraus auf. Eine Taste,
    /// die fehlt, hat also weder eine Flanke noch einen Code - sie kann gar nicht
    /// ausloesen, und der Spieler hoert kein Wort darueber.
    /// </para>
    ///
    /// <para>
    /// Warum eine bestimmte Taste gewaehlt wurde (welche das Spiel belegt, welche
    /// der Keybind-Dump frei zeigt), steht bei der jeweiligen Belegung in
    /// <see cref="Configuration"/> - nicht hier. Diese Tabelle kennt nur Namen und
    /// Codes und darf ruhig mehr Tasten fuehren, als belegt sind.
    /// </para>
    /// </summary>
    private static Dictionary<string, int> KeyNameToVK => KeyNames.NameToVk;

    private readonly bool[] _keyWasDown     = new bool[256];
    private readonly bool[] _keyJustPressed = new bool[256];

    // Parsed key specs ("Strg+Umschalt+N" -> VK + modifiers); Vk=-1 caches invalid specs
    // so a broken config entry logs only once instead of every frame.
    private readonly Dictionary<string, (int Vk, bool Ctrl, bool Shift, bool Alt)> _keySpecCache =
        new(StringComparer.OrdinalIgnoreCase);

    // Edge detection once per frame and per VK: multiple bindings can share one
    // physical key (N, Strg+N, ...) and must all see the same "just pressed" edge.
    private readonly HashSet<int> _warnedInvalidVk = new();

    private void UpdateKeyEdges()
    {
        foreach (var vk in KeyNameToVK.Values)
        {
            // Dalamud's IKeyState only tracks keys the game itself indexes;
            // reading an unsupported VK throws. Guard so a key the game does
            // not track (verify comma/period at runtime) never crashes the
            // frame - it just stays unpressed, logged once for diagnosis.
            if (!KeyState.IsVirtualKeyValid(vk))
            {
                if (_warnedInvalidVk.Add(vk))
                    Log.Warning($"Taste VK 0x{vk:X2} wird von Dalamud/dem Spiel nicht getrackt - Belegung bleibt wirkungslos.");
                _keyJustPressed[vk] = false;
                _keyWasDown[vk] = false;
                continue;
            }
            var down = KeyState[(Dalamud.Game.ClientState.Keys.VirtualKey)vk];
            _keyJustPressed[vk] = down && !_keyWasDown[vk];
            _keyWasDown[vk] = down;
        }
    }

    private (int Vk, bool Ctrl, bool Shift, bool Alt) ParseKeySpec(string keySpec)
    {
        if (_keySpecCache.TryGetValue(keySpec, out var cached)) return cached;

        var parsed = (Vk: -1, Ctrl: false, Shift: false, Alt: false);

        // The key name "+" is the same character as the modifier separator, so a
        // plain Split() swallows it: "+" leaves no parts at all and "Strg++"
        // leaves only "Strg". That silently disabled the follow key (V5.57 to
        // V5.73). Peel a trailing "+" off as the key name, split only the rest.
        var spec = keySpec.Trim();
        string keyName;
        string modifierPart;
        if (spec.EndsWith('+'))
        {
            keyName      = "+";
            modifierPart = spec[..^1];
        }
        else
        {
            var cut      = spec.LastIndexOf('+');
            keyName      = cut < 0 ? spec : spec[(cut + 1)..].Trim();
            modifierPart = cut < 0 ? string.Empty : spec[..cut];
        }

        var parts = modifierPart.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var valid = keyName.Length > 0;
        for (var i = 0; valid && i < parts.Length; i++)
        {
            switch (parts[i].ToLowerInvariant())
            {
                case "strg" or "ctrl":      parsed.Ctrl  = true; break;
                case "umschalt" or "shift": parsed.Shift = true; break;
                case "alt":                 parsed.Alt   = true; break;
                default:                    valid        = false; break;
            }
        }
        if (valid && KeyNameToVK.TryGetValue(keyName, out var vk))
            parsed.Vk = vk;
        else
            Log.Warning($"Unbekannte Tastenangabe in der Konfiguration: '{keySpec}'");

        _keySpecCache[keySpec] = parsed;
        return parsed;
    }

    private readonly NativeButtonKeyOwnership _nativeButtonKeys = new();
    private static readonly int[] NativeButtonConfirmVks = [0x60, 0x2D, 0x0D]; // Num0, Insert, Enter

    private void SuppressOwnedNativeButtonHold()
    {
        foreach (var vk in NativeButtonConfirmVks)
            if (_nativeButtonKeys.Suppress(vk, _keyWasDown[vk]))
                KeyState[(Dalamud.Game.ClientState.Keys.VirtualKey)vk] = false;
    }

    private void ClaimNativeButtonConfirmKeys()
    {
        foreach (var vk in NativeButtonConfirmVks)
            if (_keyWasDown[vk])
            {
                _nativeButtonKeys.Claim(vk);
                KeyState[(Dalamud.Game.ClientState.Keys.VirtualKey)vk] = false;
            }
    }

    private bool _yesNoNativeHold;
    private int _yesNoNativeHoldVk;
    private bool _yesNoHoldNeedsReleaseSpeech;
    internal bool YesNoHoldNeedsReleaseSpeech => _yesNoHoldNeedsReleaseSpeech;

    private void PollYesNoNativeHold()
    {
        if (!_yesNoNativeHold) return;
        if (!ApplyYesNoHoldPoll(_uiReader.YesNoHoldWatchStillOpen())) return;
        _tolk.SpeakInterrupt(AccessibilityStrings.YesNoKeepHolding);
        Log.Info("[NativeButton] SelectYesno hold released early; the window stayed open.");
    }

    /// <summary>True when the key came up and the same dialog is still open.
    /// A closed dialog claims the key until it is released.</summary>
    internal bool ApplyYesNoHoldPoll(bool dialogOpen)
    {
        if (!_yesNoNativeHold) return false;
        var down = _keyWasDown[_yesNoNativeHoldVk];
        if (dialogOpen && down) return false;
        _yesNoNativeHold = false;
        if (dialogOpen)
        {
            _yesNoHoldNeedsReleaseSpeech = true;
            return true;
        }
        if (!down) return false;
        _nativeButtonKeys.Claim(_yesNoNativeHoldVk);
        KeyState[(Dalamud.Game.ClientState.Keys.VirtualKey)_yesNoNativeHoldVk] = false;
        return false;
    }

    internal void BeginYesNoNativeHold(int vk)
    {
        _yesNoNativeHold = true;
        _yesNoNativeHoldVk = vk;
        _yesNoHoldNeedsReleaseSpeech = false;
        if (_uiReader != null) _uiReader.ArmYesNoHoldWatch();
        if (Log != null) Log.Info("[NativeButton] SelectYesno hold left for the game");
    }

    /// <summary>Hold focus leaves Num0 or Insert down. Any other focused
    /// answer consumes the tap and claims it until release.</summary>
    internal bool TakeYesNoConfirmKey(bool holdFocused)
    {
        var num = IsJustPressed("Numpad0");
        var insert = IsJustPressed("Einfg");
        if (!num && !insert) return false;
        if (holdFocused)
        {
            BeginYesNoNativeHold(num ? 0x60 : 0x2D);
            return true;
        }
        if (num) IsJustPressed("Numpad0", consume: true);
        if (insert) IsJustPressed("Einfg", consume: true);
        ClaimNativeButtonConfirmKeys();
        return true;
    }

    /// <summary>True while Enter must stay down for the game's hold timer.
    /// The caller must not evaluate the consuming Enter check in that case.</summary>
    internal bool TryLeaveEnterForYesNoHold(bool ownsEnter, bool menuOpen, bool skillMenuOpen, bool holdFocused)
    {
        if (_yesNoNativeHold && _yesNoNativeHoldVk == 0x0D) return true;
        if (!ownsEnter || menuOpen || skillMenuOpen || !holdFocused) return false;
        if (!IsJustPressed("Return")) return false;
        BeginYesNoNativeHold(0x0D);
        return true;
    }

    /// <summary>Ok or Cancel is the game's own choice. Numpad0 is the game's
    /// OK, so one press stays with the game.</summary>
    internal bool LeaveGameOkOnYesNo()
    {
        if (!IsJustPressed("Numpad0") && !IsJustPressed("Einfg")) return false;
        if (Log != null) Log.Info("[NativeButton] SelectYesno Ok left for the game");
        return true;
    }

    internal bool ConsumeOrdinaryEnter(bool ownsEnter)
    {
        var pressed = IsJustPressed("Return", consume: ownsEnter);
        if (pressed && ownsEnter) ClaimNativeButtonConfirmKeys();
        return pressed;
    }

    private bool IsJustPressed(string keySpec, bool allowTextInput = false, bool consume = false)
    {
        // While a game text field has focus (chat, search box, name entry, ...)
        // every keystroke belongs to that field. Standing down here suppresses
        // ALL mod hotkeys at once - typing an "n" writes "n" instead of cycling
        // nearby objects, arrow keys move the text cursor, Return sends the
        // message (user 2026-07-25). The game's own IsTextInputActive is the
        // authority on when a field is receiving input. The per-frame Update()
        // calls in OnFrameworkUpdate do NOT go through here, so the walk guide,
        // beacon and focus reader keep working while typing.
        if (_textInputActive && !allowTextInput) return false;

        var (vk, ctrl, shift, alt) = ParseKeySpec(keySpec);
        if (vk < 0 || (!_keyJustPressed[vk] && (!consume || !_keyWasDown[vk]))) return false;
        // Exact modifier match: bare "N" must NOT fire while Alt is held,
        // because the game binds Alt+N (Neulingschat) itself.
        if (KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.CONTROL] != ctrl
            || KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.SHIFT] != shift
            || KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.MENU] != alt) return false;

        // An owning command consumes its chord, including held frames. Text
        // input and other modifiers still pass through.
        if (consume && _keyWasDown[vk])
            KeyState[(Dalamud.Game.ClientState.Keys.VirtualKey)vk] = false;
        return _keyJustPressed[vk];
    }

    // Numpad keys that drive the modal assignment menu. All are game-bound
    // (8/2=move, 0=OK, comma=cancel), so they are swallowed while the menu is
    // open. VKs: NUMPAD8=0x68, NUMPAD2=0x62, NUMPAD0=0x60, DECIMAL=0x6E.
    // NUMPAD4=0x64 / NUMPAD6=0x66 step through the source lists once a key has
    // been picked; they are game-bound too (turn left/right), so they join the
    // swallow list - the menu ignores them in the key step, but the game must
    // not see them there either.
    private static readonly int[] SkillMenuVks = { 0x68, 0x62, 0x60, 0x6E, 0x64, 0x66, 0x65 };

    // NUMPAD8=0x68, NUMPAD2=0x62, NUMPAD0=0x60.
    private static readonly int[] ProfileCursorVks = { 0x68, 0x62 };

    /// <summary>
    /// Character window, Profile tab: NUM8/NUM2 walk the tab's lines instead
    /// of only toggling between its two buttons (user decision 2026-10-06, see
    /// CharacterProfileHandler). Active only while the game's focus is inside
    /// the tab, so title list and rank window keep their own navigation.
    /// NUM0 is swallowed on plain text lines only; on a button line it reaches
    /// the game and presses that button.
    /// </summary>
    private void HandleProfileCursorKeys()
    {
        if (_profileCursor == null || !_profileCursor.IsActive) return;

        if (IsJustPressed("Numpad8"))      _profileCursor.Move(-1);
        else if (IsJustPressed("Numpad2")) _profileCursor.Move(+1);

        foreach (var vk in ProfileCursorVks)
        {
            var key = (Dalamud.Game.ClientState.Keys.VirtualKey)vk;
            if (KeyState.IsVirtualKeyValid(vk) && KeyState[key])
                KeyState[key] = false;
        }
        if (_profileCursor.IsOnTextLine && KeyState[(Dalamud.Game.ClientState.Keys.VirtualKey)0x60])
            KeyState[(Dalamud.Game.ClientState.Keys.VirtualKey)0x60] = false;
    }

    /// <summary>
    /// While the modal assignment menu is open (key first, then what goes on
    /// it), the numpad drives it and the game must not see those keys (they are
    /// movement / OK / cancel). Acts on the
    /// fresh "just pressed" edge (computed by UpdateKeyEdges before this runs),
    /// then forces every menu key up in KeyState so a held key never leaks
    /// movement or a confirm to the game between edges. No-op while closed, so
    /// the numpad works normally the rest of the time.
    /// </summary>
    private void HandleSkillMenuKeys()
    {
        if (!_hotbar.IsSkillMenuOpen) return;

        // Bare presses only (IsJustPressed already requires no modifiers here).
        if (IsJustPressed("Numpad8"))          _hotbar.SkillMenuBrowse(-1);
        else if (IsJustPressed("Numpad2"))     _hotbar.SkillMenuBrowse(+1);
        else if (IsJustPressed("Numpad4"))     _hotbar.SkillMenuSwitchSource(-1);
        else if (IsJustPressed("Numpad6"))     _hotbar.SkillMenuSwitchSource(+1);
        else if (IsJustPressed("Numpad0"))     _hotbar.SkillMenuConfirm();
        else if (IsJustPressed("Numpad5"))     _hotbar.SkillMenuRepeatEntry();
        else if (IsJustPressed("NumpadKomma")) _hotbar.SkillMenuBack();

        // Swallow the keys from the game for as long as the menu is open.
        foreach (var vk in SkillMenuVks)
        {
            var key = (Dalamud.Game.ClientState.Keys.VirtualKey)vk;
            if (KeyState.IsVirtualKeyValid(vk) && KeyState[key])
                KeyState[key] = false;
        }
    }

    /// <summary>
    /// On a Stolperville course, turns onto the locked line. Otherwise turns
    /// towards the walk guide's next waypoint. Without either, only reads the
    /// selected target. Takes the key away from the game in every case.
    /// <para>
    /// Bare NUMPAD5 is CAMERA_FOCUS in the keybind dump. The user chose to give
    /// that up (it is purely visual) because NUMPAD5 carries the raised dot and
    /// is found blind. Since the binding stays live in the game, the key is
    /// swallowed like the skill menu does it - otherwise every turn would also
    /// recentre the camera and fight the direction just set.
    /// </para>
    /// </summary>
    private void HandleFaceWaypointKey()
    {
        // Numpad 5 belongs to the assignment menu while it is open.
        if (_hotbar.IsSkillMenuOpen) return;
        if (!IsJustPressed(_config.KeyFaceWaypoint)) return;

        if (_blunderville.Align())
        {
            // The course owns the key for the whole stretch. Do not fall through
            // to a hunt destination or the game target.
        }
        else if (_navigation.IsWalkGuideActive)
        {
            _navigation.FaceGuideDirection();
        }
        else
        {
            // A browser selection can be a map position, not a game target.
            // Reading it must not start a walk, retarget a monster or advance
            // the hunt search. Use the same selection order as Numpad3.
            switch (TryResolveDestinationReadout(out var position, out var name, out _,
                        out var heightIsGuess, out _))
            {
                case MarkerResolve.Resolved:
                    _navigation.AnnounceDestinationDirection(name, position, heightIsGuess);
                    break;
                case MarkerResolve.None:
                    _navigation.FaceGuideDirection();
                    break;
                case MarkerResolve.Failed:
                    break; // The selected destination's specific reason was read.
            }
        }

        const int vkNumpad5 = 0x65;
        var key = (Dalamud.Game.ClientState.Keys.VirtualKey)vkNumpad5;
        if (KeyState.IsVirtualKeyValid(vkNumpad5) && KeyState[key]) KeyState[key] = false;
    }

    /// <summary>
    /// Reads two map coordinates (e.g. "24.1 21.0", "X: 24,1 Y: 21,0",
    /// "24.1, 21.0") from the WINDOWS CLIPBOARD, converts them to a world
    /// position on the current map and walks there via the auto-walk. The
    /// clipboard is used on purpose: NVDA cannot read the game chat or an ImGui
    /// text field, so the user copies the coords from anywhere readable
    /// (a message, a wiki, or Notepad they typed into) and presses one key.
    /// </summary>
    private void GotoClipboardCoords()
    {
        string clip;
        try
        {
            clip = ReadClipboardText();
        }
        catch (System.Exception ex)
        {
            Log.Warning($"[Goto] Zwischenablage nicht lesbar: {ex.Message}");
            _tolk.SpeakInterrupt(AccessibilityStrings.ClipboardUnreadable);
            return;
        }

        var coords = ParseMapCoords(clip);
        if (coords == null)
        {
            Log.Info($"[Goto] Keine Koordinaten in der Zwischenablage: '{clip}'");
            _tolk.SpeakInterrupt(AccessibilityStrings.NoCoordsInClipboard);
            return;
        }

        var (mapX, mapY) = coords.Value;
        var approx = _places.MapCoordToWorld(mapX, mapY);
        if (approx == null)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.MapUnknownConvert);
            return;
        }

        // Map coordinates have no height. Y=0 is sea level and picks the floor
        // closest to it. Pasting 27.7 / 34.4 in the Churning Mists snapped to a
        // ledge at Y 11.5 and a 681 m detour (log 2026-10-31). Start at the
        // player's height, the same way a map-place walk already does.
        var playerY = ObjectTable.LocalPlayer?.Position.Y ?? 0f;
        var seed = PlaceDestination.WalkSeed(approx.Value, crystal: null, border: null, playerY);
        var floor = _autoWalk.ResolveFloorPoint(seed) ?? seed;
        var name  = AccessibilityStrings.CoordsName(mapX, mapY);
        Log.Info($"[Goto] {name} -> Welt {approx.Value.X:0.0}/{approx.Value.Z:0.0}, Boden {floor.Y:0.0}");
        _tolk.SpeakInterrupt(AccessibilityStrings.WalkingToCoords(mapX, mapY));

        // Fresh start every time: stop a running walk first, then head out.
        if (_autoWalk.IsActive) _autoWalk.StopQuiet();
        // Pasted map coordinates have no height of their own.
        _autoWalk.ToggleToPosition(floor, name, 2.5f, heightIsGuess: true);
    }

    /// <summary>Walks to the nearest gathering spot the active job can work
    /// (/acc gathergo). The spot list comes from the zone's LGB layout, so it
    /// reaches clusters anywhere on the map, not only loaded ones.</summary>
    private void GatherWalkToNearest()
    {
        var spot = _gathering.GetNearestSpot();
        if (spot == null)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.NoGatheringSpotsJob);
            return;
        }

        var floor = _autoWalk.ResolveFloorPoint(spot.Position) ?? spot.Position;
        var name  = AccessibilityStrings.GatheringSpotName(spot.Level);
        Log.Info($"[Gather] Laufe zu Base={spot.GatheringPointBaseId} '{spot.TypeName}' " +
                 $"Welt=({spot.Position.X:F1}|{spot.Position.Z:F1}) Boden Y={floor.Y:F1}");
        _tolk.SpeakInterrupt(AccessibilityStrings.WalkingTo(name));

        _navigation.StopWalkGuideQuiet();
        if (_autoWalk.IsActive) _autoWalk.StopQuiet();
        _autoWalk.ToggleToPosition(floor, name, 3f);
    }

    /// <summary>
    /// When Numpad0 (game OK) is pressed and a ContextMenu row has focus but no
    /// list selection, select that row so the game can confirm it. Never swallows
    /// Numpad0 — quest accept and other OK actions must reach the game
    /// (regression 2026-09-21 after swallowing).
    /// </summary>
    private void PrepareContextMenuForGameOk()
    {
        if (!IsJustPressed("Numpad0")) return;
        _uiReader.EnsureFocusedContextMenuSelected();
    }

    /// <summary>
    /// Extracts the first two decimal numbers from arbitrary text as map
    /// coordinates. Accepts dot or comma decimals ("24.1" / "24,1") and any
    /// separators around them. Returns null if fewer than two numbers are found
    /// or they are outside the plausible map-coordinate range (1..60).
    /// </summary>
    private static (float X, float Y)? ParseMapCoords(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var matches = System.Text.RegularExpressions.Regex.Matches(text, @"\d+(?:[.,]\d+)?");
        if (matches.Count < 2) return null;

        var nums = new List<float>(2);
        foreach (System.Text.RegularExpressions.Match m in matches)
        {
            var normalized = m.Value.Replace(',', '.');
            if (float.TryParse(normalized, System.Globalization.NumberStyles.Float,
                               System.Globalization.CultureInfo.InvariantCulture, out var v))
                nums.Add(v);
            if (nums.Count == 2) break;
        }

        if (nums.Count < 2) return null;
        if (nums[0] is < 1f or > 60f || nums[1] is < 1f or > 60f) return null;
        return (nums[0], nums[1]);
    }

    /// <summary>
    /// Reads the player's current map coordinates (the in-game 1..~42 values)
    /// and puts them on the clipboard as "X, Y". A sighted player reads these
    /// off the minimap to share their location ("I'm at 24.1, 21.0"); the blind
    /// player cannot, so one key copies them ready to paste into a chat message
    /// or a tell. The reverse direction of <see cref="GotoClipboardCoords"/> -
    /// the "X, Y" format it writes is exactly what that method parses back.
    /// </summary>
    private void CopyCurrentCoords()
    {
        var player = ObjectTable.LocalPlayer;
        if (player == null)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.PositionUnknown);
            return;
        }

        var coords = _places.WorldToMapCoord(player.Position);
        if (coords == null)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.MapUnknownCoords);
            return;
        }

        var (mapX, mapY) = coords.Value;
        // Clipboard text uses invariant '.' decimals so the values paste cleanly
        // into chat and round-trip through GotoClipboardCoords' parser.
        var inv  = System.Globalization.CultureInfo.InvariantCulture;
        var text = $"{mapX.ToString("0.0", inv)}, {mapY.ToString("0.0", inv)}";

        bool ok;
        try
        {
            ok = WriteClipboardText(text);
        }
        catch (System.Exception ex)
        {
            Log.Warning($"[CopyCoords] Zwischenablage nicht schreibbar: {ex.Message}");
            _tolk.SpeakInterrupt(AccessibilityStrings.ClipboardNotWritable);
            return;
        }

        if (!ok)
        {
            Log.Warning("[CopyCoords] Zwischenablage konnte nicht geoeffnet/beschrieben werden.");
            _tolk.SpeakInterrupt(AccessibilityStrings.ClipboardNotWritable);
            return;
        }

        Log.Info($"[CopyCoords] Koordinaten {text} kopiert (Welt {player.Position.X:0.0}/{player.Position.Z:0.0}).");
        _tolk.SpeakInterrupt(AccessibilityStrings.CoordsCopied(mapX, mapY));
    }

    /// <summary>
    /// Mitstreiter window key: closed → open through the game's main command;
    /// open → re-read the existing Buddy summary. ICommandManager only dispatches
    /// plugin commands, so ProcessCommand("/companion") never reached the game.
    /// </summary>
    private unsafe void ToggleCompanionWindow()
    {
        if (_uiReader.IsCompanionWindowOpen)
        {
            _companionOpenPending = false;
            _uiReader.AnnounceCompanionWindow();
            return;
        }

        try
        {
            var ui = UIModule.Instance();
            if (ui == null)
            {
                Log.Warning("[Buddy] UIModule.Instance() ist null");
                _tolk.SpeakInterrupt(AccessibilityStrings.CompanionOpenFailed);
                return;
            }
            // MainCommand sheet row 42 is Companion. Execute the same game action
            // as the main menu, without routing a text command through Dalamud.
            ui->ExecuteMainCommand(42);
            _companionOpenPending = true;
            _companionOpenUntil = DateTime.UtcNow.AddSeconds(2);
            Log.Info("[Buddy] ExecuteMainCommand(42) angefordert");
            _tolk.Speak(AccessibilityStrings.CompanionOpening);
        }
        catch (Exception ex)
        {
            _companionOpenPending = false;
            Log.Warning($"[Buddy] Hauptkommando fehlgeschlagen: {ex.Message}");
            _tolk.SpeakInterrupt(AccessibilityStrings.CompanionOpenFailed);
        }
    }

    private bool _companionOpenPending;
    private DateTime _companionOpenUntil;

    private void CheckCompanionWindowOpen()
    {
        if (!_companionOpenPending) return;
        if (_uiReader.IsCompanionWindowOpen)
        {
            _companionOpenPending = false;
            Log.Info("[Buddy] Fenster nach Hauptkommando sichtbar");
        }
        else if (DateTime.UtcNow >= _companionOpenUntil)
        {
            _companionOpenPending = false;
            Log.Warning("[Buddy] Fenster nach Hauptkommando nicht sichtbar");
            _tolk.SpeakInterrupt(AccessibilityStrings.CompanionOpenFailed);
        }
    }

    /// <summary>
    /// [Tiefes Gewoelbe] Sagt, in welchem Gewoelbe der Spieler ist, auf welcher Ebene davon, und was
    /// diese Ebene gerade mit ihm macht.
    ///
    /// DIE EBENE ist die eine Zahl, in der der ganze Lauf gemessen wird, und das Spiel
    /// nennt sie nur beilaeufig. DIE WIRKUNGEN stehen NICHT in der StatusList des
    /// Spielers - ein Gewoelbe fuehrt seine ebenenweiten Zustaende, seine Verbote und
    /// seine Pomander-Wirkungen auf dem Content-Director, und ein Effekt-Leser, der nur
    /// die StatusList kennt, sieht davon nichts (siehe DeepDungeonState fuer die
    /// Messung, die das belegt).
    ///
    /// Beides auf einer Taste, weil es eine Frage ist: "wo stecke ich, und was liegt
    /// gerade auf mir". Laeuft nichts, wird auch nichts angehaengt - die Taste antwortet
    /// dann einfach mit der Ebene, statt "keine Wirkungen" zu sagen.
    ///
    /// Unterbrechend, wie jede andere Antwort auf eine gedrueckte Taste: der Spieler
    /// wartet darauf. Ausserhalb eines Gewoelbes sagt sie das, statt still zu bleiben -
    /// siehe AccessibilityStrings.DeepFloorOutside.
    /// </summary>
    private void AnnounceDeepFloor()
    {
        var line = _deepFloor.DescribeFloor();
        if (line == null)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.DeepFloorOutside);
            return;
        }

        // Nur die NAMEN, und die sind alle vom Spiel. Die Beschreibung dazu steht im
        // Fenster Charakterinfo an dem Platz, zu dem sie gehoert (Strg+F10 dort).
        var effects = _deepState.CollectEffects();
        if (effects.Count > 0)
        {
            var rows = new List<string>(effects.Count);
            foreach (var effect in effects)
                rows.Add(AccessibilityStrings.DeepEffectRow(effect.Kind, effect.Name));
            line += ". " + string.Join(", ", rows);
        }

        _tolk.SpeakInterrupt(line);
    }

    /// <summary>
    /// Says which effects are on the player right now, with their remaining time -
    /// the question "is my Sneak still up" asked at the moment it matters.
    ///
    /// On a key and never automatic, on purpose: effects come and go by the second
    /// in combat, and a line at every change would talk over the fight.
    ///
    /// The names come from the Status sheet (the client translates them itself) and
    /// NOT from the buff bar: that one carries only the countdown as a text node,
    /// never the name (see UIReaderService.StatusBarSpamAddons).
    ///
    /// The DESCRIPTION comes from the same sheet row, so it is the client's own
    /// tooltip wording in the client's own language - what a sighted player reads
    /// when hovering the icon. Effects without one (plain counters) keep name and
    /// time only: nothing is invented here to fill the gap.
    /// </summary>
    private void AnnounceStatusEffects()
    {
        if (ObjectTable.LocalPlayer is not IBattleChara player)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.StatusEffectsNoPlayer);
            return;
        }

        var rows = new List<string>();
        foreach (var status in player.StatusList)
        {
            if (status.StatusId == 0) continue;

            var effect = status.GameData.ValueNullable;
            var name = effect?.Name.ExtractText().Trim() ?? string.Empty;
            if (name.Length == 0) continue;

            var description = FlattenEffectText(effect?.Description.ExtractText() ?? string.Empty);

            // Param is LOGGED, not spoken: the Dalamud doc calls it only "the
            // parameter value of the status", and what it carries per status
            // (stack count? potency?) is not measured. Speaking it would announce
            // a number whose meaning we do not know.
            Log.Info($"[Wirkungen] {status.StatusId}:'{name}' Param={status.Param} " +
                     $"Rest={status.RemainingTime:0.0}s Desc='{description}'");

            var row = name;
            var seconds = (int)status.RemainingTime;
            if (seconds > 0) row += AccessibilityStrings.StatusEffectTimeLeft(seconds);
            row = AccessibilityStrings.StatusEffectDescription(row, description);

            rows.Add(row);
        }

        if (rows.Count == 0)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.StatusEffectsNone);
            return;
        }

        _tolk.SpeakInterrupt(AccessibilityStrings.StatusEffectsHeader(rows.Count)
                             + ". " + string.Join(". ", rows));
    }

    /// <summary>Collapses line breaks and runs of blanks in a sheet description to
    /// one spoken line, so the effect row stays a single sentence.</summary>
    private static string FlattenEffectText(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var flat = text.Replace('\r', ' ').Replace('\n', ' ');
        while (flat.Contains("  ", StringComparison.Ordinal))
            flat = flat.Replace("  ", " ", StringComparison.Ordinal);
        return flat.Trim();
    }

    /// <summary>
    /// Reads out the task list of whatever is running - levequest, duty, FATE.
    /// These are the lines a sighted player has permanently in the corner of the
    /// screen; without them a blind player cannot tell what the content is
    /// asking for, nor how far they have got (user request 2026-08-18).
    ///
    /// On the key, the full list including counters, plus the closest in-zone
    /// quest map pin. Counters stay on the key: a kill must not talk over the
    /// fight. <see cref="DutyGuidanceService"/> speaks only when the instruction
    /// text changes, or when that pin moves to a new place.
    ///
    /// The line TEXT is the game's own wording and is passed through untouched -
    /// only the progress behind it is put into words here.
    /// </summary>
    private void AnnounceActiveTasks()
    {
        var tasks = _directorTodos.GetActiveTasks();
        if (tasks.Count == 0)
        {
            var pinOnly = _dutyGuidance.ClosestPinSpeech(tasks);
            var none = pinOnly.Length == 0
                ? AccessibilityStrings.NoActiveTasks
                : AccessibilityStrings.NoActiveTasks + " " + pinOnly;
            _tolk.SpeakInterrupt(none);
            return;
        }

        var parts = new List<string>();
        foreach (var task in tasks)
        {
            parts.Add(task.Title.Length > 0
                ? AccessibilityStrings.TasksOf(task.Title)
                : AccessibilityStrings.TasksHeading);

            // The objective only when it adds something the lines do not already
            // say - on many leves it repeats the single task line word for word.
            if (task.Objective.Length > 0 && !task.Lines.Any(l => l.Text == task.Objective))
                parts.Add($"{task.Objective}.");

            foreach (var line in task.Lines)
                parts.Add($"{line.Text}{line.Detail}{(line.Complete ? AccessibilityStrings.TodoDone : string.Empty)}.");
        }

        var pin = _dutyGuidance.ClosestPinSpeech(tasks);
        if (pin.Length > 0) parts.Add(pin);

        var text = string.Join(" ", parts);
        Log.Info($"[Aufgaben] {text}");
        _tolk.SpeakInterrupt(text);
    }

    /// <summary>
    /// Turns the turn-by-turn compass announcement on or off and speaks the new
    /// state. When switching ON, the current facing is spoken once as immediate
    /// confirmation and the service is re-baselined so it does not echo the same
    /// direction again on its next frame.
    /// </summary>
    /// <summary>
    /// Peil-Ton an/aus. Er laeuft, sobald ein Ziel gewaehlt ist, und ist damit
    /// die einzige Dauergeraeuschquelle des Mods - eine Taste, die ihn sofort
    /// stumm schaltet, gehoert zwingend dazu.
    /// </summary>
    private void ToggleTargetBeacon()
    {
        _config.TargetBeaconEnabled = !_config.TargetBeaconEnabled;
        PluginInterface.SavePluginConfig(_config);
        // Sofort still, ohne auf den naechsten Frame zu warten: wer ihn
        // abschaltet, will Ruhe jetzt.
        if (!_config.TargetBeaconEnabled) _beacon.Stop();
        _tolk.SpeakInterrupt(_config.TargetBeaconEnabled
            ? AccessibilityStrings.TargetBeaconOn
            : AccessibilityStrings.TargetBeaconOff);
    }

    private void ToggleHeading()
    {
        _config.AnnounceHeading = !_config.AnnounceHeading;
        PluginInterface.SavePluginConfig(_config);
        _heading.ResetBaseline();

        if (_config.AnnounceHeading)
        {
            var dir = _heading.CurrentHeadingWord();
            _tolk.SpeakInterrupt(AccessibilityStrings.HeadingOn(dir));
        }
        else
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.HeadingOff);
        }
    }

    /// <summary>
    /// Toggles the AoE danger tone (a continuous sound while the player stands in an
    /// enemy cast's danger zone). Off by default because the geometry is not yet
    /// in-game confirmed; this key lets the player opt in and test it. Switching off
    /// silences the tone on the next frame (UpdateEnemyCastWarnings honours the flag).
    /// Since 2026-08-19 this switch also governs the spoken "du stehst drin" warning,
    /// which is the same geometry put into words - the tone alone never said how much
    /// time was left.
    /// </summary>
    private void ToggleAoeWarning()
    {
        _config.AnnounceAoeWarning = !_config.AnnounceAoeWarning;
        PluginInterface.SavePluginConfig(_config);
        _tolk.SpeakInterrupt(_config.AnnounceAoeWarning
            ? AccessibilityStrings.AoeWarningOn
            : AccessibilityStrings.AoeWarningOff);
    }

    /// <summary>
    /// Switches the party heal monitor on or off. When it is switched on for the
    /// very first time the spoken numbers still have to be rendered, which takes
    /// a moment - say so, because otherwise the first seconds of silence look
    /// exactly like a broken feature.
    /// </summary>
    private void TogglePartyMonitor()
    {
        _config.PartyMonitorEnabled = !_config.PartyMonitorEnabled;
        PluginInterface.SavePluginConfig(_config);

        if (!_config.PartyMonitorEnabled)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.PartyMonitorOff);
            return;
        }

        _tolk.SpeakInterrupt(_partyMonitor.IsVoiceReady
            ? AccessibilityStrings.PartyMonitorOn
            : AccessibilityStrings.PartyMonitorPreparing);
    }

    /// <summary>
    /// Reads the party as "1 name, 2 name, ...". The monitor calls people by
    /// their party position, and this is how a player checks which position is
    /// whom - and that the number really matches the F-key that targets them.
    /// </summary>
    private void AnnouncePartyRoster()
    {
        var roster = _partyMonitor.Roster();
        if (roster.Count == 0)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.PartyMonitorNoParty);
            return;
        }

        var parts = new List<string>(roster.Count + 1) { AccessibilityStrings.PartyMonitorRosterIntro };
        foreach (var (position, name) in roster)
            parts.Add($"{position} {name}");

        _tolk.SpeakInterrupt(string.Join(", ", parts));
    }

    private void ToggleSkillReady()
    {
        _config.AnnounceSkillReady = !_config.AnnounceSkillReady;
        PluginInterface.SavePluginConfig(_config);
        _tolk.SpeakInterrupt(_config.AnnounceSkillReady
            ? AccessibilityStrings.SkillReadyAnnounceOn
            : AccessibilityStrings.SkillReadyAnnounceOff);
    }

    /// <summary>
    /// Turns flying during auto-walk on or off, and says whether it would do
    /// anything HERE.
    ///
    /// <para>
    /// The reason belongs to the switch rather than to each walk: in a city the
    /// answer is always "no air routes here", and saying it on every Numpad3 would
    /// be a line of noise on top of a walk that works perfectly well. Said once, on
    /// request, it is the answer to "why did it not fly just now".
    /// </para>
    /// </summary>
    private void ToggleFlying()
    {
        _config.AutoWalkFlyEnabled = !_config.AutoWalkFlyEnabled;
        PluginInterface.SavePluginConfig(_config);

        var message = AccessibilityStrings.FlightToggled(_config.AutoWalkFlyEnabled);
        // Beim Einschalten gleich die Lage vor Ort dazu - beim Ausschalten waere
        // sie belanglos.
        if (_config.AutoWalkFlyEnabled)
            message += " " + AccessibilityStrings.FlightBlockedReason(_flight.Blocked());

        Log.Info($"[Flug] Umschalter: {_config.AutoWalkFlyEnabled}, Lage hier: {_flight.Blocked()}, " +
                 $"Gebiet {ClientState.TerritoryType}.");
        _tolk.SpeakInterrupt(message);
    }

    private const uint CF_UNICODETEXT = 13;
    private const uint GMEM_MOVEABLE  = 0x0002;

    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(nint hWndNewOwner);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern nint GetClipboardData(uint uFormat);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetClipboardData(uint uFormat, nint hMem);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GlobalAlloc(uint uFlags, nuint dwBytes);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GlobalLock(nint hMem);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalUnlock(nint hMem);

    /// <summary>
    /// Reads Unicode text from the Windows clipboard via Win32 - no WinForms
    /// (needs STA) and no ImGui reference. OpenClipboard can briefly fail while
    /// another process holds the clipboard, so it is retried a few times.
    /// </summary>
    private static string ReadClipboardText()
    {
        var opened = false;
        for (var attempt = 0; attempt < 6 && !opened; attempt++)
            opened = OpenClipboard(nint.Zero);
        if (!opened) return string.Empty;

        try
        {
            var handle = GetClipboardData(CF_UNICODETEXT);
            if (handle == nint.Zero) return string.Empty;

            var ptr = GlobalLock(handle);
            if (ptr == nint.Zero) return string.Empty;
            try { return Marshal.PtrToStringUni(ptr) ?? string.Empty; }
            finally { GlobalUnlock(handle); }
        }
        finally { CloseClipboard(); }
    }

    /// <summary>
    /// Writes Unicode text to the Windows clipboard via Win32 - the write-side
    /// mirror of <see cref="ReadClipboardText"/> (no WinForms/STA, no ImGui).
    /// SetClipboardData takes ownership of the moveable global block on success,
    /// so it is NOT freed here. Returns false if the clipboard stays locked by
    /// another process or the allocation fails.
    /// </summary>
    private static bool WriteClipboardText(string text)
    {
        var opened = false;
        for (var attempt = 0; attempt < 6 && !opened; attempt++)
            opened = OpenClipboard(nint.Zero);
        if (!opened) return false;

        try
        {
            if (!EmptyClipboard()) return false;

            // Global block holds the string plus a trailing null (Unicode = 2 bytes/char).
            var buffer = new char[text.Length + 1]; // last element stays '\0'
            text.CopyTo(0, buffer, 0, text.Length);

            var hMem = GlobalAlloc(GMEM_MOVEABLE, (nuint)(buffer.Length * 2));
            if (hMem == nint.Zero) return false;

            var ptr = GlobalLock(hMem);
            if (ptr == nint.Zero) return false;
            try { Marshal.Copy(buffer, 0, ptr, buffer.Length); }
            finally { GlobalUnlock(hMem); }

            // On success the clipboard owns hMem; on failure we would leak it,
            // but SetClipboardData only fails with the clipboard already closed.
            return SetClipboardData(CF_UNICODETEXT, hMem) != nint.Zero;
        }
        finally { CloseClipboard(); }
    }

    // Check key conflicts once per login; desktop export requires /acc keys.
    private bool _keybindsChecked;

    // True while a game text field has keyboard focus. Cached once per frame
    // (IsJustPressed is called ~60x per frame - one native call is enough) and
    // read by IsJustPressed to gate every mod hotkey off while the user types.
    private bool _textInputActive;

    /// <summary>
    /// True while a game text field (chat, search, name entry, ...) has keyboard
    /// focus. Reads the game's own <c>RaptureAtkModule.IsTextInputActive</c> -
    /// the native function the game itself uses to route keystrokes to a text
    /// box - so this matches the game exactly instead of guessing.
    /// </summary>
    private unsafe bool IsGameTextInputActive()
    {
        var module = RaptureAtkModule.Instance();
        return module != null && module->IsTextInputActive();
    }

    /// <summary>
    /// [Chat-Puffer] Setzt das SPIEL auf das vorige/naechste Chat-Register.
    ///
    /// Es laeuft ueber <see cref="GameChatFilters.Tabs"/> und nicht ueber den rohen
    /// Indexbereich, denn diese Liste sind die Register, die es GIBT - ein Register sagt
    /// durch einen leeren Namen, dass es nicht existiert, und ein blosser Indexlauf
    /// bliebe auf den leeren Plaetzen stehen, die das Spiel dazwischen fuehrt (gemessen:
    /// fuenf Plaetze, drei davon benannt).
    ///
    /// Die Ansage macht <see cref="FollowChatTab"/> im naechsten Frame und nicht diese
    /// Methode, damit ein mit der Maus erreichtes Register und ein mit dieser Taste
    /// erreichtes von demselben Code angesagt werden und sich nie widersprechen koennen.
    /// </summary>
    private void SwitchChatTab(int dir)
    {
        var tabs = _chatFilters.Tabs;
        if (tabs.Count == 0)
        {
            // Vor dem Betreten einer Welt normal, danach ein echter Fehler - das Log
            // unterscheidet die beiden, und Stille waere so oder so das eine Ergebnis,
            // das der Spieler nicht melden koennte.
            _tolk.SpeakInterrupt(AccessibilityStrings.ChatTabUnavailable);
            Log.Info("[ChatTab] Noch keine benannten Registerkarten - nicht umgeschaltet.");
            return;
        }

        var current = _chatTabs.ActiveTabIndex;
        var at = 0;
        for (var i = 0; i < tabs.Count; i++)
            if (tabs[i].Index == current) { at = i; break; }

        var next = tabs[(at + dir + tabs.Count) % tabs.Count];
        if (!_chatTabs.SwitchTo(next.Index))
            _tolk.SpeakInterrupt(AccessibilityStrings.ChatTabUnavailable);
    }

    /// <summary>
    /// [Chat-Puffer] Setzt den Blaetter-Cursor auf den naechsten/vorigen Puffer und sagt
    /// der Nachlese dabei, IN WELCHEM REGISTER sie blaettert.
    ///
    /// Das Register wird genauso ermittelt wie in <see cref="FollowChatTab"/> - der
    /// spieleigene <c>TabIndex</c>, benannt aus <see cref="GameChatFilters.Tabs"/> -,
    /// damit die beiden sich nie darueber uneinig sein koennen, in welchem Register der
    /// Spieler steht. Ist eines von beiden nicht lesbar, bekommt die Nachlese -1 und
    /// faellt auf ihre alte Formulierung zurueck: "dieses Register ist leer" waere sonst
    /// eine Behauptung ueber ein Register, das niemand lesen konnte.
    /// </summary>
    private void SwitchChatBuffer(int dir)
    {
        var index = _chatTabs.ActiveTabIndex;
        var name = string.Empty;
        if (index >= 0)
            foreach (var tab in _chatFilters.Tabs)
                if (tab.Index == index) { name = tab.Name; break; }

        _history.SwitchCategory(dir, name.Length > 0 ? index : -1, name);
    }

    /// <summary>
    /// [Chat-Puffer] Sagt das Chat-Register des Spiels an, sobald es sich aendert, und
    /// setzt den Blaetter-Cursor hinein.
    ///
    /// Bewusst vom spieleigenen <c>TabIndex</c> getrieben und nicht vom Tastenhandler des
    /// Plugins: was auch immer das Register bewegt hat - die Taste des Plugins, ein
    /// Mausklick, oder der Gamepad-Registerlauf, falls er den Chatlog erreicht -, der
    /// Spieler hoert denselben Satz und die Pufferliste folgt. Eine Quelle der Wahrheit,
    /// und es ist die des Spiels.
    ///
    /// Der erste Wert einer Sitzung wird STILL uebernommen. Der Chatlog steht erst einige
    /// Sekunden nach der Anmeldung, und bei jedem Charakterlogin ungefragt "Allgemein" zu
    /// sagen waere Laerm, der an nichts haengt, was der Spieler getan hat.
    /// </summary>
    private void FollowChatTab()
    {
        // Die Registeransage gehoert dem neuen System. Im alten wuerde sie ueber
        // Puffer reden, die dort niemand blaettert.
        if (_config.UseLegacyChatSystem) return;

        _chatTabs.Poll();

        var index = _chatTabs.ActiveTabIndex;
        if (index < 0 || index == _announcedChatTab) return;

        var first = _announcedChatTab == int.MinValue;
        _announcedChatTab = index;
        if (first) return;

        var name = string.Empty;
        foreach (var tab in _chatFilters.Tabs)
            if (tab.Index == index) { name = tab.Name; break; }

        // Kein Name heisst, dass die Filterseite dem Addon noch nicht gefolgt ist. Den
        // rohen Index zu sagen waere hier schlechter als zu schweigen: der naechste Frame
        // hat den Namen, und diese Methode laeuft dann erneut.
        if (name.Length == 0) { _announcedChatTab = int.MinValue; return; }

        _history.EnterTab(index, name);
    }

    private bool IsControllerMode()
    {
        var available = GameConfig.System.TryGetUInt("PadMode", out var mode)
            || GameConfig.UiConfig.TryGetUInt("PadMode", out mode);
        return available && mode != 0;
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        FocusTimingProbe.MarkFrame();
        // Window focus first: every mod tone / SAPI channel gates on this.
        GameWindowFocus.Update(Log);
        if (GameWindowFocus.JustBecameInactive)
        {
            _warnVoice.Silence();
            _positionalVoice.Silence();
            _chatVoice.Silence();
            _beacon.ApplyFocusMute();
            _aoeWarn.ApplyFocusMute();
        }

        if (ClientState.IsLoggedIn)
            _ground.Update(GameWindowFocus.IsActive);

        UpdateKeyEdges();
        PollYesNoNativeHold();
        SuppressOwnedWorldConfirmHold();
        SuppressOwnedNativeButtonHold();
        _inventoryReader.SuppressOpenContextHold(KeyState);
        _inventoryReader.PollPendingItemMenu();
        _shopQuantityInput.Poll();
        _systemVolumeInput.Poll();
        _tableInput.Poll();
        _hotbar.UpdateCrossHotbar(GameGui, IsControllerMode());
#if DEBUG
        // UNGEGATTERT, mit Absicht: die Sonde sagt am Ende der Messung "fertig",
        // und dieser letzte Aufruf faellt genau dann weg, wenn man ihn an
        // IsTracking haengt. Kostet nichts - die Methode steigt in der ersten
        // Zeile wieder aus, solange nichts laeuft.
        _liftProbe.Update();
        // Laeuft immer mit: der Puffer muss GEFUELLT sein, bevor der Wechsel kommt -
        // ein Schalter, den man vorher druecken muesste, waere hier nutzlos.
        _zoneExitProbe.Update();
        _jumpProbe.Update();
#endif

        // Charaktererstellung: kostet nichts ausserhalb des Aussehen-Schritts -
        // die Methode steigt sofort wieder aus, wenn dessen Addon nicht sichtbar ist.
        _charaMake.Update();

        // Skill-Belegen: Beschreibung nach dem Namen (Dwell), solange die
        // Skill-Liste offen ist — sonst sofort wieder raus.
        _hotbar.UpdateSkillDescDwell();
        _uiReader.UpdatePlayerMenuProbe();
        CheckCompanionWindowOpen();
        _uiReader.YesNoPressTick();
        _uiReader.YesNoHoldTick();

        // Sample the text-input state once for this frame. Log only on change so
        // the in-game test can confirm it flips exactly when the chat opens/closes.
        var textInputActive = IsGameTextInputActive();
        if (textInputActive != _textInputActive)
        {
            _textInputActive = textInputActive;
            Log.Info($"[TextInput] active={_textInputActive} - mod hotkeys {(_textInputActive ? "suppressed" : "live")}");
        }

        _armouryList.Update(GameWindowFocus.IsActive, textInputActive,
            _menu.IsOpen || _hotbar.IsSkillMenuOpen || _uiReader.IsTableReading
            || _uiReader.IsShopQuantityEditing || _uiReader.IsSystemVolumeEditing,
            _uiReader.BlockingFocusedAddonForPlayerMenu());
        _inventoryList.Update(GameWindowFocus.IsActive, textInputActive,
            _menu.IsOpen || _hotbar.IsSkillMenuOpen || _uiReader.IsTableReading
            || _uiReader.IsShopQuantityEditing || _uiReader.IsSystemVolumeEditing,
            _uiReader.BlockingFocusedAddonForPlayerMenu());

        if (!_keybindsChecked && ClientState.IsLoggedIn && _keybinds.IsReady())
        {
            _keybindsChecked = true;
            _keybinds.CheckConflicts(GetPluginKeys());
        }

        // [Chat-Puffer] Dem Register des Spiels folgen und, einmal je Sitzung, den vom
        // Spiel gespeicherten Verlauf nachtragen. Beides vor der Tastenauswertung, damit
        // eine Blaettertaste in diesem Frame schon die richtige Liste sieht.
        FollowChatTab();
        _chatBackfill.Update();

        // A modal table or quantity editor can return from this frame below.
        // Native movement still runs then, so supervision and the stop guard
        // must keep receiving every frame, including while a menu owns keys.
        _autoWalk.Update();
        _transitions.Update();
        _snipe.Update();
        FacingService.Tick(ObjectTable.LocalPlayer);
        _armouryTransfer.Update(GameWindowFocus.IsActive && !_uiReader.IsTableReading
            && !_uiReader.IsShopQuantityEditing && !_uiReader.IsSystemVolumeEditing
            && !_armouryList.OwnsInput && !_inventoryList.OwnsInput && !_menu.IsOpen && !_hotbar.IsSkillMenuOpen);

        var readingInput = _uiReader.IsTableReading || _uiReader.IsShopQuantityEditing || _uiReader.IsSystemVolumeEditing
            || _armouryList.OwnsInput || _inventoryList.OwnsInput;
        if (HandleNavigationStopKeys(readingInput))
        {
            _aoeAutoTurn.Cancel();
            return;
        }
        HandleAoeTurnCancelKeys(readingInput);
        _combat.UpdateAreaWarnings();
        _aoeAutoTurn.Update(_config.AutoTurnAoe && _combat.AutoTurnInDanger
            && !textInputActive && !readingInput && !_armouryList.IsOpen && !_inventoryList.OwnsInput && !_menu.IsOpen && !_hotbar.IsSkillMenuOpen
            && !_uiReader.HasActiveMenu && _uiReader.BlockingFocusedAddonForPlayerMenu() == null
            && !_autoWalk.IsActive && !_autoWalk.IsFollowing
            && !IsJustPressed(_config.KeyAutoWalk) && !IsJustPressed(_config.KeyFollowTarget)
            && !IsJustPressed(_config.KeyFaceWaypoint) && !IsJustPressed(_config.KeyToggleAoeWarning)
            && !IsJustPressed(_config.KeyOptionsMenu) && !IsJustPressed(_config.KeySkillMenu)
            && !IsJustPressed(_config.KeyReadTable) && !IsJustPressed(_config.KeyShopQuantity),
            !_config.AutoTurnAoe || !_combat.AutoTurnInDanger ? null
            : textInputActive ? "text input" : readingInput ? "reader owns input"
            : _armouryList.IsOpen ? "ArmouryBoard" : _inventoryList.OwnsInput ? "inventory list" : _menu.IsOpen ? "spoken menu"
            : _hotbar.IsSkillMenuOpen ? "skill menu" : _uiReader.HasActiveMenu ? "visible native menu"
            : _uiReader.BlockingFocusedAddonForPlayerMenu() is { } aoeWindow ? $"focused addon={aoeWindow}"
            : _autoWalk.IsActive || _autoWalk.IsFollowing ? "navigation running" : "control key pressed");
        if (readingInput && IsJustPressed(_config.KeySilence)) { _tolk.Silence(); _chatVoice.Silence(); }
        if (readingInput && !_armouryList.OwnsInput && !_inventoryList.OwnsInput && IsJustPressed(_config.KeyHelp)) _uiReader.AnnounceContextHelp();
        if (_armouryList.OwnsInput)
        {
            if (IsJustPressed(_config.KeyReadUI, consume: true)) { _armouryList.ReadSelected(description: true); return; }
            if (IsJustPressed(_config.KeyHelp, consume: true)) { _tolk.SpeakInterrupt(AccessibilityStrings.ArmouryListHelp); return; }
            var armouryModifiers = KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.CONTROL]
                || KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.SHIFT]
                || KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.MENU];
            if (_armouryList.HandleKeys(armouryModifiers)) return;
        }
        if (_inventoryList.OwnsInput)
        {
            if (IsJustPressed(_config.KeyReadUI, consume: true)) { _inventoryList.ReadSelected(description: true); return; }
            if (IsJustPressed(_config.KeyHelp, consume: true)) { _tolk.SpeakInterrupt(AccessibilityStrings.InventoryListHelp); return; }
            var inventoryModifiers = KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.CONTROL]
                || KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.SHIFT]
                || KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.MENU];
            if (_inventoryList.HandleKeys(inventoryModifiers)) return;
        }
        if (_uiReader.HandleTableKeys(_tableInput, GameWindowFocus.IsActive, textInputActive,
                KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.CONTROL],
                KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.SHIFT],
                KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.MENU])) return;
        var volumeModifiers = KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.CONTROL]
            || KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.SHIFT]
            || KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.MENU];
        if (_uiReader.HandleSystemVolumeKeys(_systemVolumeInput, GameWindowFocus.IsActive, volumeModifiers)) return;
        if (!_menu.IsOpen && !_hotbar.IsSkillMenuOpen && !_uiReader.IsShopQuantityEditing
            && GameWindowFocus.IsActive && IsJustPressed("Ctrl+Return", allowTextInput: true)
            && _uiReader.BeginSystemVolume())
        {
            _systemVolumeInput.ConsumeAll();
            return;
        }
        if (!_menu.IsOpen && !_hotbar.IsSkillMenuOpen && !_uiReader.IsShopQuantityEditing
            && GameWindowFocus.IsActive && IsJustPressed(_config.KeyReadTable))
        {
            if (_uiReader.BeginTableReading()) _tableInput.ConsumeAll();
            return;
        }

        var quantityModifiers = KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.CONTROL]
            || KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.SHIFT]
            || KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.MENU];
        if (_uiReader.HandleShopQuantityKeys(_shopQuantityInput, GameWindowFocus.IsActive, quantityModifiers)) return;
        if (!_menu.IsOpen && !_hotbar.IsSkillMenuOpen && GameWindowFocus.IsActive
            && IsJustPressed(_config.KeyShopQuantity, allowTextInput: true))
        {
            // Numeric fields can mark text input active too. The reader admits
            // only a live buy-list row and explicitly excludes chat/dialogs.
            if (_uiReader.BeginShopQuantity(reportUnavailable: !textInputActive))
            {
                _shopQuantityInput.ConsumeAll();
                return;
            }
        }

        // [Einstellungsmenue] Ein offenes Menue besitzt die Tastatur. Ein Textfeld
        // besitzt sie ebenfalls - dann koennen keine Tasten gelesen werden, das Menue
        // darf also nicht offen auf eine warten, die nie ankommt.
        if (textInputActive)
        {
            if (_menu.IsOpen) _menu.Close();
        }
        else
        {
            _menuInput.Poll();
            // Probe BEFORE the spoken menu may close on Escape, so the log still
            // shows whether Escape was stolen by an open spoken menu.
            if (IsJustPressed("Escape"))
                _uiReader.LogEscapeProbe(_menu.IsOpen);
            if (_menu.HandleKeys(_menuInput)) return;
        }

        // Windätherquellen only. Numpad plus is the game's main menu everywhere
        // else, and the armoury list uses it while that list owns the keys.
        if (!_menu.IsOpen && !_hotbar.IsSkillMenuOpen && !_armouryList.OwnsInput && !_inventoryList.OwnsInput
            && !_uiReader.IsTableReading && !_uiReader.IsShopQuantityEditing
            && !_uiReader.IsSystemVolumeEditing && GameWindowFocus.IsActive)
        {
            var aetherPlus = IsJustPressed("NumpadPlus");
            var aetherMinus = IsJustPressed("NumpadMinus");
            if (aetherPlus && _uiReader.TryChangeAetherPage(1))
            {
                IsJustPressed("NumpadPlus", consume: true);
                return;
            }
            if (aetherMinus && _uiReader.TryChangeAetherPage(-1))
            {
                IsJustPressed("NumpadMinus", consume: true);
                return;
            }
            // Only while the game is already showing the ground circle.
            // Numpad 0 stays the game's confirm everywhere else.
            if (IsJustPressed("Numpad0") && _ground.TryThrowOnTarget())
            {
                IsJustPressed("Numpad0", consume: true);
                return;
            }
            // Only while the telescope view is open (TEMPORARY, event auto-click).
            // NOT Numpad 0: the game's own confirm must stay free there - its
            // "leave this mode?" Yes/No dialog sits on top of the open Snipe addon
            // and the user got stuck in it (2026-11-27). The route preview key is
            // meaningless inside the telescope, so it is borrowed while it is open.
            if (IsJustPressed(_config.KeyRoutePreview) && _snipe.TryFire())
            {
                IsJustPressed(_config.KeyRoutePreview, consume: true);
                return;
            }
        }

        if (IsJustPressed(_config.KeyHelp))          _uiReader.AnnounceContextHelp();
        // The browser owns these presses. Page Up/Down also drive the game's
        // page navigation and camera zoom; one press must have one owner.
        if (IsJustPressed(_config.KeyNextObject, consume: ClientState.IsLoggedIn)) _navigation.CycleObject(+1);
        if (IsJustPressed(_config.KeyPrevObject, consume: ClientState.IsLoggedIn)) _navigation.CycleObject(-1);
        if (IsJustPressed(_config.KeyCategory))
        {
            _navigation.NextCategory();
            // ENTFERNT 2026-08-19: hier hing eine Sonde, die bei JEDEM
            // Kategorie-Wechsel den ganzen Quest-Tracker ins Log schrieb (897
            // Zeilen in einer Spielsitzung). Sie sollte den Aufbau des Trackers
            // fuer den Ziel-Leser klaeren - der steht (QuestMarkerService liest
            // _ToDoList, DirectorTodoService die Aufgabenliste), also faellt sie
            // nach der Sonden-Konvention weg. ProbeAddonTexts selbst bleibt: sie
            // ist das Werkzeug fuer die naechste unbekannte Oberflaeche.
        }
        if (IsJustPressed(_config.KeyCategoryPrev)) _navigation.PreviousCategory();
        if (IsJustPressed(_config.KeyWalkGuide))
        {
            // Walk guide, auto-walk and follow are mutually exclusive - one at a
            // time. (Only the walk guide sounds the beacon; the others are silent.)
            _autoWalk.StopQuiet();
            _autoWalk.StopFollowQuiet();
            if (_navigation.IsWalkGuideActive)
            {
                _navigation.ToggleWalkGuide(); // second press: off
            }
            // No through-point here: the walk guide steers the PLAYER, who walks
            // through the line themselves once they are told they are there.
            else switch (TryResolveMarkerDestination(out var pos, out var name, out var stop, out _, out _))
            {
                // Marker destinations (quest objectives, map waypoints) work in
                // the walk guide too since V4.63 - manual walking was
                // game-target-only before.
                case MarkerResolve.Resolved: _navigation.StartWalkGuideToPosition(pos, name, stop); break;
                case MarkerResolve.None:     _navigation.ToggleWalkGuide();                         break;
                case MarkerResolve.Failed:   break; // reason already announced
            }
        }
        if (IsJustPressed(_config.KeyAutoWalk, consume: ClientState.IsLoggedIn))
        {
            _navigation.StopWalkGuideQuiet();
            var bestiaryMonster = _uiReader.SelectedBestiaryMonster;
            if (bestiaryMonster != null)
            {
                // Bestiary open with a monster row focused: track it - walk to
                // the nearest live one, or tell the user where it lives.
                TrackBestiaryMonster(bestiaryMonster);
            }
            else switch (TryResolveMarkerDestination(out var pos, out var name, out var stop, out var heightIsGuess, out var isTransition))
            {
                case MarkerResolve.Resolved:
                    // Face the crystal, not the mesh point the walk stops on.
                    Vector3? face = _navigation.SelectedQuestDestination == null
                        && _navigation.SelectedPlaceDestination is { } selected
                        ? _navigation.LoadedAetherytePosition(selected)
                        : null;
                    _autoWalk.ToggleToPosition(pos, name, stop, isTransition, face, heightIsGuess);
                    break;
                case MarkerResolve.None:     _autoWalk.Toggle();                          break;
                case MarkerResolve.Failed:   break; // reason already announced
            }
        }
        if (IsJustPressed(_config.KeyFollowTarget, consume: true))
        {
            // Follow the current game target continuously (own vnavmesh follow -
            // FFXIV has no plugin-callable native follow). A walk guide would fight
            // over movement, so end it first.
            _navigation.StopWalkGuideQuiet();
            _autoWalk.ToggleFollow();
        }
        if (IsJustPressed(_config.KeyRoutePreview))
        {
            // Speak the route (compass segments) without walking - to the
            // selected marker destination, or to the current game target.
            switch (TryResolveMarkerDestination(out var pos, out var name, out _, out _, out _))
            {
                case MarkerResolve.Resolved: _navigation.PreviewRoute(pos, name); break;
                case MarkerResolve.None:     _navigation.PreviewRouteToTarget();  break;
                case MarkerResolve.Failed:   break; // reason already announced
            }
        }
        if (IsJustPressed(_config.KeyGotoCoords))    GotoClipboardCoords();
        if (IsJustPressed(_config.KeyCopyCoords))    CopyCurrentCoords();
        if (IsJustPressed(_config.KeyReadUI))
        {
            // Im Schritt Aussehen liest diese Taste das GANZE Aussehen zurueck. Das
            // ist genau das, was das Spiel selbst nirgends anbietet: die Werte liegen
            // in zwanzig Waehler-Fenstern und keiner davon ist Text. Keine neue Taste
            // und keine neue Einstellung - "aktuelles Menue vorlesen" heisst hier eben
            // das.
            if (_charaMake.IsActive) _charaMake.ReadSummary();
            else                     ReadCraftOrCurrentFocus();
        }
        // [Chatstimme] Die Stopptaste leert auch deren Warteschlange - sonst liefe
        // eine lange Reihe Chatzeilen nach dem Druck einfach weiter.
        if (IsJustPressed(_config.KeySilence))       { _tolk.Silence(); _chatVoice.Silence(); }
        if (IsJustPressed(_config.KeyCombatStatus))  _combat.AnnounceStatus();
        if (IsJustPressed(_config.KeyTargetStatus))  _combat.AnnounceTargetStatus();
        if (IsJustPressed(_config.KeyPositional))    _positional.AnnounceCurrent();
        if (IsJustPressed(_config.KeyDeepFloor))     AnnounceDeepFloor();
        if (IsJustPressed(_config.KeySpStatus))      _combat.AnnounceGatheringPoints();
        if (IsJustPressed(_config.KeyStatusEffects)) AnnounceStatusEffects();
        if (IsJustPressed(_config.KeyToggleHeading)) ToggleHeading();
        if (IsJustPressed(_config.KeyToggleAoeWarning)) ToggleAoeWarning();
        if (IsJustPressed(_config.KeyToggleBeacon))     ToggleTargetBeacon();
        // Sonderaktionen des Auftrags. Auf dem Nummernblock, weil sie mitten im
        // Kampf im richtigen Moment kommen muessen.
        if (IsJustPressed(_config.KeyDutyAction1))    _dutyActions.Execute(1);
        if (IsJustPressed(_config.KeyDutyAction2))    _dutyActions.Execute(2);
        if (IsJustPressed(_config.KeyDutyActionList)) _dutyActions.Announce();
        if (IsJustPressed(_config.KeyReadHotbar))
        {
            if (IsControllerMode()) _hotbar.ReadCrossHotbar();
            else _hotbar.ReadHotbar();
        }
        if (IsJustPressed(_config.KeyReadInventory))
        {
            // In a hand-over (Request) window Strg+F3 still reads the eligible
            // items from the grid. Otherwise the carried inventory opens as a
            // category menu. Num0 on an item opens the game's context menu for
            // that slot. A closed bag is shown first by the inventory main
            // command, then the visible window owns the menu. At a gil shop
            // the shop window owns it, so Sell is one of the game's own rows.
            // Num4 returns to the categories.
            if (!_uiReader.TryAnnounceHandOver())
            {
                var menu = _inventoryReader.BuildBrowseMenu();
                if (menu == null) _tolk.SpeakInterrupt(AccessibilityStrings.InventoryEmpty);
                else _menu.Open(menu);
            }
        }
        if (IsJustPressed(_config.KeyReadGil))       _inventoryReader.AnnounceGil();
        if (IsJustPressed(_config.KeyMoveToArmoury)) _armouryTransfer.Start();
        if (IsJustPressed(_config.KeyLevelExp))      _combat.AnnounceLevelExp();
        if (IsJustPressed(_config.KeyRestedStatus))  _combat.AnnounceRestedStatus();
        if (IsJustPressed(_config.KeyChocoboRank))   _combat.AnnounceChocoboRank();
        if (IsJustPressed(_config.KeyCompanionWindow)) ToggleCompanionWindow();
        if (IsJustPressed(_config.KeyReadTasks))     AnnounceActiveTasks();
        if (IsJustPressed(_config.KeyEmoteNext))     _emote.CycleNext();
        if (IsJustPressed(_config.KeyEmotePrev))     _emote.CyclePrev();
        if (IsJustPressed(_config.KeyEmoteDo))       _emote.ExecuteSelected();
        if (IsJustPressed(_config.KeyBestiary))
        {
            // Dieselbe Taste liest dieselbe Art Ganzes: im offenen Handwerker-
            // Notizbuch ist das die Frage "was ist mit dem Beutelinhalt jetzt
            // machbar?" - das Spiel beantwortet sie nur fuer das ausgewaehlte
            // Rezept, der Rest ist Rechnerei aus dem Beutel. Ausserhalb bleibt
            // die Taste das Bestiarium (Vorbild Strg+F3: im Uebergabefenster
            // liest sie anderes als im Beutel).
            if (_recipeCraft.IsCraftingLogOpen())
                _tolk.SpeakInterrupt(_recipeCraft.DescribeCraftableFromBag(
                    AccessibilityStrings.SpokenKeyLabel(_config.KeyTakeHqMaterials)));
            else
                _uiReader.AnnounceBestiaryOverview();
        }
        // HQ-Materialien im Rezeptbuch. Einfg trug bis 6.08.17 auch die
        // Filteransage des Sammel-Journals und unterschied sie ueber "ist das
        // Journal offen" - das traegt nicht, weil FF14 beide Fenster gleichzeitig
        // offen laesst (Spielerhinweis 2026-09-12: "дак на инсерте же уже hq").
        // Die Filter haben seit 6.08.18 gar keine Taste mehr: ihr Zustand steht
        // am Ankreuzfeld und wird dort gesprochen.
        // Ok or Cancel is the game's own Numpad0. One press is enough.
        // Returning keeps later handlers off this edge without clearing the key.
        if (_uiReader.CanConfirmYesNo && !_menu.IsOpen && !_hotbar.IsSkillMenuOpen
            && LeaveGameOkOnYesNo())
            return;
        if (IsJustPressed(_config.KeyTakeHqMaterials)) _uiReader.TakeHqMaterials();
        if (IsJustPressed(_config.KeyPluginsNext))   _dalamudPlugins.CycleNext();
        if (IsJustPressed(_config.KeyPluginsPrev))   _dalamudPlugins.CyclePrev();
        if (IsJustPressed(_config.KeyPluginsConfig)) _dalamudPlugins.OpenConfigOfSelected();
        if (IsJustPressed(_config.KeyNotification))  _uiReader.ActivateNotification();
        if (IsJustPressed(_config.KeyReadEquipment)) _equipment.ReadEquipment();
        // [Ausruestungs-Vergleich] Eigene Taste statt ReadCurrentFocus: der
        // Gegenstands-Tooltip dort soll unveraendert weiterlesen.
        //
        // Oeffnet die Tabelle im GEMEINSAMEN Menue-Rahmen (SpokenMenu): Urteil als
        // Titel, ein Wert je Zeile, Nummernblock 8 und 2 blaettern, 4 zurueck, 6
        // wiederholt. Kein eigener Tastenleser dafuer - die zwei Spalten des
        // Spielfensters stecken in der Zeile, nicht in einem zweiten Cursor,
        // gerade damit 4 und 6 hier dasselbe bedeuten wie in jedem anderen Menue.
        //
        // Geschlossen wird wie ueberall mit Nummernblock 4 oder Entf, nicht mit
        // dieser Taste: bei offenem Menue bricht die Tastenauswertung weiter oben
        // schon ab (_menu.HandleKeys), diese Zeile wird dann gar nicht erreicht.
        if (IsJustPressed(_config.KeyItemCompare))
        {
            var table = _itemCompare.BuildTable();
            if (table == null) _tolk.SpeakInterrupt(AccessibilityStrings.CompareUnavailable);
            else               _menu.Open(table);
        }
        if (IsJustPressed(_config.KeyEquipBest))     _equipment.EquipRecommended();
        if (IsJustPressed(_config.KeyRandomLook))    _uiReader.PressRandomAppearance();
        if (IsJustPressed(_config.KeySkillMenu))
        {
            if (_hotbar.IsSkillMenuOpen) _hotbar.CloseSkillMenu();
            else _hotbar.OpenSkillMenuDirect();
        }
        // Numpad0 on a selected world object stays with that object. The player
        // menu and the context-menu prep run only when that key was not used.
        // The crafting-log view switch is the same key and only fires when its
        // button is focused, so it must not run on a world confirm.
        if (!HandleWorldObjectConfirmKey())
        {
            HandlePlayerMenuKey();
            // ContextMenu: nur Auswahl setzen, Numpad0 NICHT schlucken (Spiel-OK).
            PrepareContextMenuForGameOk();
            // Notizbuch-Ansichtsumschalter: Num0 erreicht ihn im Spiel nicht, der Mod
            // schickt zusaetzlich die Klick-Meldung (Taste wird NICHT geschluckt).
            if (IsJustPressed("Numpad0")) _uiReader.ToggleRecipeViewIfFocused();
        }
        // [Job-Anzeige] Zustand auf Nachfrage, ohne auf eine Flanke zu warten.
        if (IsJustPressed(_config.KeyJobGauge))      _jobGauge.AnnounceCurrent();
        HandleFaceWaypointKey();
        if (IsJustPressed(_config.KeyReadLootRolls)) _lootRolls.AnnounceOpenRolls();
        if (IsJustPressed(_config.KeyFocusLootRolls)) _lootRolls.FocusRollWindow();
        HandleSkillMenuKeys();
        HandleProfileCursorKeys();
        // DIESELBEN TASTEN, ZWEI SYSTEME. Die vier gewohnten Tasten gibt es in
        // beiden - im alten fuehren sie durch die festen Kategorien, im neuen
        // durch die Puffer der Spielregister. Welche Bedeutung gilt, entscheidet
        // der Schalter im Optionsmenue.
        var legacyChat = _config.UseLegacyChatSystem;
        if (IsJustPressed(_config.KeyChatPlayerMenu))
            _chatPlayer.ActOn(legacyChat ? _legacyHistory.CurrentChatPlayer : _history.CurrentChatPlayer);
        if (IsJustPressed(_config.KeyChatCatPrev))
        {
            if (legacyChat) _legacyHistory.SwitchCategory(-1); else SwitchChatBuffer(-1);
        }
        if (IsJustPressed(_config.KeyChatCatNext))
        {
            if (legacyChat) _legacyHistory.SwitchCategory(+1); else SwitchChatBuffer(+1);
        }
        if (IsJustPressed(_config.KeyChatReadOlder))
        {
            if (legacyChat) _legacyHistory.ReadOlder(); else _history.ReadOlder();
        }
        if (IsJustPressed(_config.KeyChatReadNewer))
        {
            if (legacyChat) _legacyHistory.ReadNewer(); else _history.ReadNewer();
        }
        // DIESE VIER GIBT ES NUR IM NEUEN SYSTEM: Sprung an Anfang/Ende eines
        // Puffers und die Registertasten des Spiels. Im alten sagen sie das
        // laut, statt einfach nichts zu tun - eine Taste, die stumm bleibt,
        // klingt fuer einen blinden Spieler wie eine kaputte Taste.
        if (IsJustPressed(_config.KeyChatReadOldest))
        {
            if (legacyChat) _tolk.SpeakInterrupt(AccessibilityStrings.ChatKeyOnlyInNewSystem);
            else            _history.ReadOldest();
        }
        if (IsJustPressed(_config.KeyChatReadNewest))
        {
            if (legacyChat) _tolk.SpeakInterrupt(AccessibilityStrings.ChatKeyOnlyInNewSystem);
            else            _history.ReadNewest();
        }
        // [Chat-Puffer] Register des Spiels umschalten. Die Ansage macht FollowChatTab
        // im naechsten Frame, nicht diese Zeile - siehe dort.
        if (IsJustPressed(_config.KeyChatTabPrev))
        {
            if (legacyChat) _tolk.SpeakInterrupt(AccessibilityStrings.ChatKeyOnlyInNewSystem);
            else            SwitchChatTab(-1);
        }
        if (IsJustPressed(_config.KeyChatTabNext))
        {
            if (legacyChat) _tolk.SpeakInterrupt(AccessibilityStrings.ChatKeyOnlyInNewSystem);
            else            SwitchChatTab(+1);
        }
        // [Einstellungsmenue] Zweiter Druck schliesst wieder.
        if (IsJustPressed(_config.KeyOptionsMenu))
        {
            if (_menu.IsOpen) _menu.Close();
            else              _menu.Open(_options.Build());
        }
        if (IsJustPressed(_config.KeyReadBoard))     _tripleTriad.ReadBoard();
        if (IsJustPressed(_config.KeyReadHand))      _tripleTriad.ReadHand();
        if (IsJustPressed(_config.KeyRecordTrail))   _trails.ToggleRecording();
        if (IsJustPressed(_config.KeyPartyMonitor))  TogglePartyMonitor();
        if (IsJustPressed(_config.KeyPartyRoster))   AnnouncePartyRoster();
        if (IsJustPressed("Escape"))                 _uiReader.HandleEscapeKey();
        // F5 â€” UI-Dump des aktuell aktiven Addons auf den Desktop schreiben
        // (kein Chat-Fenster nötig, funktioniert auch auf dem Titelbildschirm)
        if (IsJustPressed(_config.KeyDumpUI))
        {
            // Dump the focused menu/window first. Only when there is NO such
            // window (overworld) fall back to the nearby-object/marker probe -
            // otherwise its "N Objekte im Log" announcement would override the
            // menu-dump confirmation and it looks as if F5 stopped dumping menus.
            if (!_uiReader.DumpFocusedAddon())
                _navigation.DumpNearbyObjects();
        }
        // F2 â€” aktives Fenster ansagen + alle sichtbaren Fenster ins Log ([Win])
        if (IsJustPressed(_config.KeyWhereAmI))      _uiReader.AnnounceActiveWindow();

        _combat.Update();
        // Front / flank / rear of the targeted enemy, on every zone change.
        _positional.Update();
        // Vergibt die Farb-Rufnamen der Gegner. VOR allem, was Ziele ansagt: die
        // Zielansage fragt gleich danach, welche Farbe der Gegner traegt.
        _enemyMarkers.Update();
        _readyAnnouncements.Clear();
        _cooldown.Update(_readyAnnouncements);
        // Job-eigene Ressourcenleiste: meldet nur, wenn etwas WIEDER verfuegbar
        // wird - im Kampf wie ausserhalb.
        _jobGauge.Update(_readyAnnouncements);
        _readyAnnouncements.Speak(_warnVoice.Speak, text => _tolk.Speak(text));
        // Sonderaktionsleiste eines Auftrags: sagt an, wenn sie auftaucht. Das
        // Spiel bietet sie NUR per Mausklick an, ein blinder Spieler erfaehrt
        // sonst nie, dass sie da ist.
        _dutyActions.Update();
        // Auftragssatz geändert, oder der Kartenpunkt ist woanders.
        // Zähler bleiben stumm. Die Taste Strg+Umschalt+F7 liest weiter alles.
        _dutyGuidance.Update();
        // FF15-Kollab Garuda: Warp-Angriff automatisch auf Monolith/Garuda.
        _nocturneWarp.Update();
        // HP/MP tones on every 10 % step (pan = fill level). Independent of
        // combat state on purpose: post-fight regeneration is exactly when the
        // bar refilling should be audible.
        _vitals.Update();
        // Freilauf: Anstoß an Wesen/Kulisse und Kante (Sprung/Absturz) als Ton.
        _movementAudio.Update();
        // Gruppen-Heilmonitor: spricht die Gruppenposition, der Lebensstand
        // steckt in der Tonhoehe. Braucht die Frame-Zeit fuer seine
        // Warteschlange und die Dauerueberwachung.
        _partyMonitor.Update(framework.UpdateDelta.TotalSeconds);
        // Speaks the compass direction the player turns to face (settled turns,
        // sector changes only). Toggled by KeyToggleHeading.
        _heading.Update();
        _equipment.Update();
        // Announces newly arrived USABLE quest items (key items that trigger an
        // action) - the loot channel only says they arrived, not that they do
        // something. Throttles itself to once a second.
        _inventoryReader.Update();
        // Announces party loot rolls the moment they open. Reads the game's own
        // Loot state, so it works no matter what the NeedGreed window is doing.
        _lootRolls.Update();
        // Always runs: drives the walk guide too, which must not die when
        // target-change announcements are switched off. During an auto-walk
        // target announcements are muted (soft-target churn while passing NPCs).
        // Before the navigation update: it records what the player is standing
        // next to RIGHT NOW, and the target announcement that follows should be
        // able to say "schon besucht" for the very object just walked up to.
        _objectMemory.Update();
        _navigation.HoldBeacon = _blunderville.WantsBeacon
            && !_navigation.IsWalkGuideActive
            && !_autoWalk.IsWalking;
        _navigation.Update(_config.AnnounceTargetChanges && !_autoWalk.IsActive && !_autoWalk.IsFollowing);
        _blunderville.Update(_navigation.IsWalkGuideActive || _autoWalk.IsWalking || _navigation.EscapeBeaconActive);
        // Records the player's own line while a trail recording runs (see TrailService).
        _trails.Update();
        // Speaks "Angelbereit" when the player faces castable water and "Biss"
        // on a bite - the last-mile fishing cues (reads the game's own state).
        _fishing.Update();
        // Liest das laufende Handwerk und sagt nach jeder Aenderung eine kurze
        // Zeile (Qualitaet / HQ-Chance / Fortschritt / Haltbarkeit).
        _synthesis.Update();
        // Global UI focus (AtkInputManager.FocusedNode): announces whatever
        // control the game itself considers keyboard-focused - dialogs,
        // options, everything. See UIReaderService.UpdateGlobalFocus.
        // Held (not just-pressed) state: survives OS key-repeat for the whole
        // time a direction key stays down, so JournalResult can tell deliberate
        // reward browsing from the game's own unprompted focus auto-cycle.
        // User's in-game menu navigation is the NUMPAD (2/4/6/8 - same as the
        // DC-map and skill-menu navigation above), not the arrow keys - checked
        // both here since arrow keys still move focus in some native windows.
        var navKeyHeld = KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.UP]
            || KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.DOWN]
            || KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.LEFT]
            || KeyState[Dalamud.Game.ClientState.Keys.VirtualKey.RIGHT]
            || KeyState[(Dalamud.Game.ClientState.Keys.VirtualKey)0x68]  // Numpad8
            || KeyState[(Dalamud.Game.ClientState.Keys.VirtualKey)0x62]  // Numpad2
            || KeyState[(Dalamud.Game.ClientState.Keys.VirtualKey)0x64]  // Numpad4
            || KeyState[(Dalamud.Game.ClientState.Keys.VirtualKey)0x66]  // Numpad6
            || (IsControllerMode() && (
                GamepadState.Raw(GamepadButtons.DpadUp) > 0
                || GamepadState.Raw(GamepadButtons.DpadDown) > 0
                || GamepadState.Raw(GamepadButtons.DpadLeft) > 0
                || GamepadState.Raw(GamepadButtons.DpadRight) > 0));
        _uiReader.UpdateGlobalFocus(navKeyHeld);
        // Ergebnis der HQ-Uebernahme (Einfg) nachlesen: gesprochen wird erst,
        // wenn das Fenster die Aenderung zeigt - oder wenn sie ausbleibt.
        _uiReader.HqFillVerifyTick();
        _uiReader.RecipeViewVerifyTick();
        // Sammel-Journal: Ergebnis des Filter-Ausschaltens nachlesen und die
        // Spielzeile "There are no items to display" ansagen, sobald sie
        // erscheint (vorher war eine leere Liste einfach Stille).
        _uiReader.GatheringNoteTick();
        _uiReader.PerformanceModeTick();

#if DEBUG
        // Debug-only auto-probe: logs focused config-menu elements while a
        // Config* window is open. Compiled out of release builds.
        _uiReader.ConfigProbeTick();
#endif

        // DC-Auswahl: Nummernblock-Navigation (4=links, 6=rechts, 2=runter, 8=hoch)
        // Nummernblock-Tasten werden vom Spiel intern verarbeitet und feuern keine
        // AddonReceiveEvent-Hooks â€” deshalb hier abfangen und ForceDCMapRead() aufrufen.
        if (_uiReader.IsDCMapOpen)
        {
            var np2 = IsJustPressed("Numpad2");
            var np4 = IsJustPressed("Numpad4");
            var np6 = IsJustPressed("Numpad6");
            var np8 = IsJustPressed("Numpad8");
            if (np2 || np4 || np6 || np8)
                _uiReader.ForceDCMapRead();
        }

        // Menü-Navigation: nur wenn ein Menü aktiv ist
        if (_uiReader.HasActiveMenu)
        {
            var up    = IsJustPressed("Up");
            var down  = IsJustPressed("Down");
            var dialogOwnsHorizontal = _uiReader.CanConfirmYesNo;
            var left  = IsJustPressed("Left", consume: dialogOwnsHorizontal);
            var right = IsJustPressed("Right", consume: dialogOwnsHorizontal);
            // Probe: user pressed left/right in Ok/Cancel dialogs repeatedly
            // (their report 2026-07-11) and no Navigate line ever appeared -
            // this line settles whether IKeyState even SEES arrow keys while
            // a dialog is open (the game may consume them for UI navigation).
            if (up || down || left || right)
                Log.Info($"[Key] Pfeiltaste erkannt: hoch={up} runter={down} links={left} rechts={right}");
            if (up)    _uiReader.Navigate(-1, false);
            if (down)  _uiReader.Navigate(+1, false);
            if (left)  _uiReader.Navigate(-1, true);
            if (right) _uiReader.Navigate(+1, true);
        }

        var ownsEnterButton = _uiReader.OwnsEnterButton;
        // The second call swallows Enter on every held frame. It must not run
        // while the game is timing a hold button.
        if (!TryLeaveEnterForYesNoHold(ownsEnterButton, _menu.IsOpen, _hotbar.IsSkillMenuOpen,
                _uiReader.FocusedYesNoIsHold())
            && ConsumeOrdinaryEnter(ownsEnterButton))
        {
            _uiReader.HandleConfirmKey();
            // [Chat-Puffer] HIER STAND ChatChannelService.TrySwitchToBrowsedChannel -
            // Enter stellte den SENDEKANAL auf den Puffer um, in dem der Spieler gerade
            // las. Das ist mit den neuen Puffern nicht mehr abbildbar und deshalb
            // entfallen: ein Puffer ist jetzt eine LogFilter-Zeile des Spiels, also ein
            // EMPFANGSFILTER, und daraus laesst sich kein Sendekanal ableiten. Die alte
            // Zuordnung ging nur, solange die Puffer eine eigene, feste Aufzaehlung des
            // Plugins waren (MessageHistoryService.Category), und genau die ersetzt
            // dieser Beitrag. Eine erfundene Zuordnung waere schlimmer als keine: sie
            // wuerde Nachrichten in den falschen Kanal schicken.
            //
            // Das Umschalten des Sendekanals hat das Spiel selbst auf belegbaren Tasten:
            // CMD_SAY, CMD_PARTY, CMD_LINKSHELL_1..8, CMD_REPLY, jeweils auch als
            // _ALWAYS-Variante.
            //
            // IM ALTEN CHATSYSTEM GIBT ES DIE ZUORDNUNG ABER WEITERHIN, denn dort
            // sind die Puffer nach wie vor die feste Kategorienliste, aus der die
            // drei gemessenen Sendekanaele (Sagen 1, Gruppe 2, Freie Gesellschaft 6)
            // und das Fluesterziel abgeleitet werden - genau die Grundlage, die der
            // Absatz oben dem neuen System zu Recht abspricht. Deshalb steht die
            // Zeile hier wieder, nur eben an den Schalter gebunden.
            //
            // Nie, waehrend die Eingabezeile schon offen ist: dort SENDET Enter, und
            // den Kanal darunter zu verschieben wuerde die Nachricht fehlleiten.
            if (!_uiReader.IsChatInputActive())
            {
                if (_config.UseLegacyChatSystem)
                {
                    _chatChannel.TrySwitchToBrowsedChannel();
                }
                else
                {
                    // IM NEUEN SYSTEM NUR DAS FLUESTERN, und das aus einem Grund:
                    // das Ziel steht als Nutzlast in der gelesenen Nachricht selbst
                    // (Name + Heimatwelt), es wird also gelesen und nicht aus einem
                    // Empfangsfilter abgeleitet. Fuer die uebrigen Puffer gilt der
                    // Einwand aus PR #5 unveraendert - ein LogFilter-Eintrag sagt
                    // nichts darueber, wohin eine Antwort gehen soll.
                    _chatChannel.TryAnswerBrowsedTell(_history.CurrentTellPartner, _history.LastActivity);
                }
            }
        }

        // Controller D-Pad Links/Rechts: SelectYesno Jaâ†”Nein
        if (IsControllerMode())
        {
            if (GamepadState.Pressed(GamepadButtons.DpadLeft)  > 0) _uiReader.NavigateGamepad(-1);
            if (GamepadState.Pressed(GamepadButtons.DpadRight) > 0) _uiReader.NavigateGamepad(+1);
        }
    }

    private bool HandleAoeTurnCancelKeys(bool readingInput)
    {
        if (!_config.AutoTurnAoe || !IsJustPressed(_config.KeySilence, allowTextInput: readingInput)) return false;
        _aoeAutoTurn.Cancel();
        _warnVoice.Silence();
        return true;
    }

    private bool HandleNavigationStopKeys(bool readingInput)
    {
        if (!_autoWalk.IsWalking) return false;
        if (!IsJustPressed(_config.KeyAutoWalk, allowTextInput: readingInput, consume: true)
            && !(_autoWalk.IsFollowing
                && IsJustPressed(_config.KeyFollowTarget, allowTextInput: readingInput, consume: true))) return false;
        _autoWalk.StopFollowQuiet();
        _autoWalk.StopQuiet();
        _transitions?.Stop(silent: true);
        return true;
    }

    private enum MarkerResolve
    {
        /// <summary>No marker destination selected - callers fall back to the game target.</summary>
        None,
        /// <summary>Walkable position resolved (out parameters are valid).</summary>
        Resolved,
        /// <summary>A marker is selected but unusable; the reason was announced.</summary>
        Failed,
    }

    /// <summary>Outcome of picking a hunt or beast search point on the mesh.</summary>
    private enum HuntFloorPick
    {
        /// <summary>A reachable floor was found. The out position is valid.</summary>
        Found,
        /// <summary>vnavmesh is missing or still building. The player was told.</summary>
        NotReady,
        /// <summary>The target has no search point and no map position.</summary>
        NoPoint,
        /// <summary>Every search point was asked and none has a reachable floor.</summary>
        NoFloor,
    }

    /// <summary>
    /// Says why the mesh cannot be asked, the same split auto-walk uses:
    /// the plugin is absent, a build is in progress, or the mesh is simply
    /// not ready yet. Returns true when the caller must stop.
    /// </summary>
    private bool SpeakMeshUnavailable()
    {
        var nav = _autoWalk.Navmesh;
        if (nav.IsReady) return false;

        var progress = nav.BuildProgress;
        if (nav.LastCallFailed)
            _tolk.SpeakInterrupt(AccessibilityStrings.AutoWalkUnavailable);
        else
            _tolk.SpeakInterrupt(progress >= 0
                ? AccessibilityStrings.MeshStillLoading(progress * 100)
                : AccessibilityStrings.MeshNotReady);
        return true;
    }

    /// <summary>
    /// Nearest reachable mesh point for a hunt seed. A short box first, then a
    /// tall column. Measured 2026-10-08 at the Lead Coblyn camp: player height
    /// sits next to an unreachable ledge, and the walkable floor is 21 m below.
    /// <see cref="AutoWalkService.ResolveFloorPoint"/> would take that ledge.
    /// Returns null when the query itself failed; the caller treats that as
    /// the mesh being absent.
    /// </summary>
    private Vector3? ReachableHuntFloor(Vector3 seed)
    {
        var nav = _autoWalk.Navmesh;
        var hit = nav.NearestPointReachable(seed, 10f, 10f)
               ?? nav.NearestPointReachable(seed, 10f, 100f);
        if (nav.LastCallFailed) return null;

        if (hit is { } found)
            Log.Info($"[Jagd] Erreichbar ({seed.X:F0}|{seed.Y:F0}|{seed.Z:F0}) -> ({found.X:F0}|{found.Y:F0}|{found.Z:F0})");
        return hit;
    }

    /// <summary>
    /// Walk target for one hunt or beast search. Layout pieces keep the height
    /// stored in the zone file. Spawn points have none, so the player's height
    /// is the search origin. A point with no reachable floor is skipped. The
    /// map label of Tal der Spuren is such a point: no mesh within 10 m
    /// (log 2026-10-08 10:09, world −304 | 0 | −378).
    /// </summary>
    private HuntFloorPick TryPickHuntFloor(Vector3 playerPos, Vector3? bareMarker,
                                            out Vector3 floor,
                                            out (Vector3 Position, string Name, int Index, int Count)? part)
    {
        floor = default;
        part = null;
        if (SpeakMeshUnavailable()) return HuntFloorPick.NotReady;

        var fromSpawns = _navigation.HuntSearchFromSpawns;
        var areaY = playerPos.Y;
        var advance = true;
        for (var n = 0; n < 64; n++)
        {
            var next = _navigation.NextHuntSearchPart(playerPos, advance);
            advance = false;
            if (next == null)
            {
                if (n != 0 || bareMarker is not { } marker) 
                    return n == 0 ? HuntFloorPick.NoPoint : HuntFloorPick.NoFloor;

                if (ReachableHuntFloor(marker with { Y = areaY }) is not { } bare)
                {
                    if (_autoWalk.Navmesh.LastCallFailed)
                    {
                        _tolk.SpeakInterrupt(AccessibilityStrings.AutoWalkUnavailable);
                        return HuntFloorPick.NotReady;
                    }

                    return HuntFloorPick.NoFloor;
                }
                floor = bare;
                return HuntFloorPick.Found;
            }

            // Spawn rows are flat map coordinates. A layout piece, including a
            // map label inserted as a piece, keeps the height it was stored with.
            var seed = fromSpawns ? next.Value.Position with { Y = areaY } : next.Value.Position;
            if (ReachableHuntFloor(seed) is { } found)
            {
                floor = found;
                part = next;
                return HuntFloorPick.Found;
            }

            if (_autoWalk.Navmesh.LastCallFailed)
            {
                _tolk.SpeakInterrupt(AccessibilityStrings.AutoWalkUnavailable);
                return HuntFloorPick.NotReady;
            }

            Log.Info($"[Jagd] Punkt {next.Value.Index} von {next.Value.Count} '{next.Value.Name}' ohne erreichbaren Boden.");
            if (!_navigation.SkipUnwalkableHuntPart()) return HuntFloorPick.NoFloor;
        }

        return HuntFloorPick.NoFloor;
    }

    /// <summary>
    /// Resolves the marker destination selected in the object browser (quest
    /// objective or map waypoint) into a walkable world position. Shared by
    /// auto-walk, walk guide and route preview so all three reach the same
    /// spot. Cross-zone quests resolve to the first transition on the route
    /// (fresh zone check at press time - the flag from selection time is stale
    /// after teleports); 2D map markers get their height from the navmesh.
    /// </summary>
    private MarkerResolve TryResolveMarkerDestination(out Vector3 position, out string name, out float stopRange,
                                                      out bool heightIsGuess, out bool isZoneTransition)
    {
        // Vorbelegen: jeder Rueckgabepfad muss den Wert setzen, und nur der
        // Uebergangs-Zweig weiter unten setzt ihn auf true.
        isZoneTransition = false;
        position = default;
        name = string.Empty;
        stopRange = _config.AutoWalkPlaceStopRange;
        // Map data is 2D. Everything resolved from it has a GUESSED height, and
        // the guess uses the player's own - which picks the wrong storey when
        // they stand far away and lower (measured 2026-08-07: aetheryte
        // HerbstkÃ¼rbis-See, mesh at Y -49 and Y -39 above the same spot, the
        // guess took -49 and only -39 was reachable). The auto-walk needs to
        // know this to tell a wrong storey from a genuinely unreachable target.
        heightIsGuess = false;

        var quest = _navigation.SelectedQuestDestination;
        var place = _navigation.SelectedPlaceDestination;

        if (quest != null)
        {
            if (quest.TerritoryTypeId != ClientState.TerritoryType)
            {
                // Quest is in another zone: walk to the transition that leads
                // there (route over the static map graph) instead of refusing.
                var hop = _places.FindFirstHopToMap(quest.MapId, out _);
                if (hop == null)
                {
                    _tolk.SpeakInterrupt(AccessibilityStrings.QuestInAnotherZoneNoHop(quest.QuestName));
                    return MarkerResolve.Failed;
                }
                var playerY = ObjectTable.LocalPlayer?.Position.Y ?? 0f;
                var floor   = _autoWalk.ResolveFloorPoint(hop.Position with { Y = playerY });
                if (floor == null)
                {
                    _tolk.SpeakInterrupt(AccessibilityStrings.NoWalkablePointAt(hop.Name));
                    return MarkerResolve.Failed;
                }
                position = floor.Value;
                name = hop.Name;
                // Transition: stop almost on the marker so the zone line triggers.
                stopRange = _config.AutoWalkTransitionStopRange;
                heightIsGuess = true;
                return MarkerResolve.Resolved;
            }

            // Prefer a path-connected mesh point: NearestPoint alone can sit on a
            // disconnected patch, then the walk ends a few metres short (log
            // 2026-09-09 20:43: "Die Gabe der Unsterblichkeit", shortfall 3,9 m
            // at stopRange 1; flight ended "Noch 3 Meter nach Norden").
            // A QuestTrigger carries the Level-sheet height. When the reachable
            // mesh point is another storey, keep that height. Snapping it onto
            // the floor above made Numpad 3 say the trigger was reached
            // (territory 397, 2026-10-22). Map pins stay a height guess.
            var reachable = _autoWalk.ResolveReachablePoint(quest.Position);
            var trigger = quest.Role == QuestMarkerRole.QuestTrigger;
            // An object-linked marker has the object's height. Replacing it with
            // the nearest mesh point walked Moglin five metres down the slope
            // (territory 400, 2026-10-31). The game then said the NPC was too high.
            var keepHeight = trigger || quest.TargetBaseId != 0;
            position = keepHeight
                ? FloorGap.KeepRealHeight(quest.Position, reachable)
                : reachable
                  ?? _autoWalk.ResolveFloorPoint(quest.Position)
                  ?? quest.Position;
            name = quest.QuestName;
            heightIsGuess = !keepHeight;
            // Aim near the centre, not the rim (rim = Radius left the player
            // outside the trigger). Pure PlaceStop (~1 m) never "arrives" when
            // the mesh stops ~4 m short of a large map pin. For map goal circles
            // allow up to 5 m. EventRange walk-ins (QuestTrigger, ~5 m radius)
            // keep the tight stop so the player actually enters the small volume.
            stopRange = trigger
                ? _config.AutoWalkPlaceStopRange
                : quest.Radius > 0f
                    ? MathF.Max(_config.AutoWalkPlaceStopRange, MathF.Min(5f, quest.Radius))
                    : _config.AutoWalkPlaceStopRange;
            return MarkerResolve.Resolved;
        }

        if (place != null)
        {
            // Map markers are 2D - resolve the walkable height via the
            // navmesh first (player height as search origin).
            var playerY = ObjectTable.LocalPlayer?.Position.Y ?? 0f;
            // Fishing spots are water CENTRES: snap to the nearest bank (wide
            // search) so the player lands at the water, not on a floor the
            // generic 10 m snap happens to find. Fall back to the generic
            // resolver if no bank is found (e.g. vnavmesh not ready).
            // Named places are the CENTRE of a map symbol, not a spot to stand on:
            // a room marker sits in the middle of the room, and there stand tables,
            // chairs and pillars. Measured on "Rudererquartier" in Sastasha
            // (log 2026-08-21 22:11): the marker at (-97|64) has background objects
            // 1.1 m away and five ChairMarkers around it - the walk stopped 2.44 m
            // short because the destination itself is not a place one can stand.
            // ResolveReachablePoint asks vnavmesh the stronger question - a point
            // the player can actually GET to - exactly as the deep dungeon already
            // does for its room origins. It falls back to ResolveFloorPoint itself,
            // so a mesh that cannot answer behaves as before.
            // Uebergaenge zielen auf die ECHTE Grenze, nicht auf ihr Kartensymbol.
            // Das Symbol liegt in der Mitte der Grenze, und die Mitte kann weit
            // ausserhalb des begehbaren Netzes liegen: Neu-Gridania -> Tiefer Wald
            // endete 18,6 m davor, waehrend der Rand der Grenze nur 2,0 m entfernt
            // war (Log 2026-08-22, docs/game-api.md). Ohne passende Grenze - Tueren
            // und Instanz-Eingaenge haben keine - bleibt alles wie bisher.
            // Die Grenze ist 30 m breit, und nur ein Teil davon ist ein Durchgang:
            // am Uebergang Neu-Gridania -> Tiefer Wald stehen Faesser und ein
            // Torbauwerk, gemessen mit tools/zone-probe am 2026-08-22. Deshalb
            // bekommt die Grenzsuche vnavmeshs Erreichbarkeitspruefung mit und
            // nimmt den naechsten Punkt, den das Netz auch annimmt.
            var borderPoint = place.IsZoneTransition
                ? _zoneBorders.FindBorderPoint(place.TargetMapId, ObjectTable.LocalPlayer?.Position ?? place.Position,
                                               _autoWalk.ProbeReachable)
                : null;
            // A loaded crystal keeps its own height. Overwriting Y with the
            // player's height searches the roof when the icon is not the crystal
            // (Moglingen, territory 400, 2026-10-31: icon 14.2 m off, Y 0
            // snapped to a ledge at 11.5).
            var crystal = _navigation.LoadedAetherytePosition(place);
            var approach = PlaceDestination.WalkSeed(place.Position, crystal, borderPoint, playerY);

            var floor   = place.IsWaterSpot
                ? (_autoWalk.ResolveNearestBank(place.Position with { Y = playerY })
                   ?? _autoWalk.ResolveFloorPoint(place.Position with { Y = playerY }))
                : _autoWalk.ResolveReachablePoint(approach);
            if (floor == null)
            {
                _tolk.SpeakInterrupt(AccessibilityStrings.NoWalkablePointNear(place.Name));
                return MarkerResolve.Failed;
            }
            position = floor.Value;
            name = place.Name;
            heightIsGuess = true;
            // Transitions get an extra-tight range so the player walks right
            // into the zone line; other places stop on the spot.
            stopRange = place.IsZoneTransition
                ? _config.AutoWalkTransitionStopRange
                : _config.AutoWalkPlaceStopRange;
            // Nur echte Zonengrenzen duerfen am Ende angeschoben werden - und nur,
            // wenn wir wirklich die Grenze anzielen. Ohne borderPoint ist das Ziel
            // das Kartensymbol, und das liegt nicht zwingend im Ausloeser.
            isZoneTransition = place.IsZoneTransition && borderPoint != null;
            return MarkerResolve.Resolved;
        }

        // Blaumagie-Zauber aus dem Browser. Gleiche Wegfuehrung wie beim
        // Jagdziel darunter, mit einem Unterschied, der aus den Daten kommt und
        // nicht aus einer Designentscheidung: es gibt KEIN Monster, zu dem
        // gelaufen werden koennte. Das Spiel fuehrt fuer Blaumagie nur einen
        // Fundort - ein Gebiet oder eine Instanz (siehe AozSpellSourceService).
        // Also fuehrt der Weg dorthin, und im Gebiet endet er.
        var spell = _navigation.SelectedBlueMagicTarget;
        if (spell != null)
        {
            switch (spell.Kind)
            {
                case AozSourceKind.World when spell.MapId != 0 && spell.MapId != ClientState.MapId:
                {
                    // Andere Zone: zum Uebergang, exakt wie beim Jagdziel.
                    var hop = _places.FindFirstHopToMap(spell.MapId, out _);
                    if (hop == null)
                    {
                        _tolk.SpeakInterrupt(
                            AccessibilityStrings.BlueMagicNoRoute(spell.SpellName, spell.PlaceName));
                        return MarkerResolve.Failed;
                    }
                    var hopY    = ObjectTable.LocalPlayer?.Position.Y ?? 0f;
                    var hopWalk = _autoWalk.ResolveFloorPoint(hop.Position with { Y = hopY });
                    if (hopWalk == null)
                    {
                        _tolk.SpeakInterrupt(AccessibilityStrings.NoWalkablePointAt(hop.Name));
                        return MarkerResolve.Failed;
                    }
                    position      = hopWalk.Value;
                    name          = hop.Name;
                    stopRange     = _config.AutoWalkTransitionStopRange;
                    heightIsGuess = true;
                    return MarkerResolve.Resolved;
                }

                case AozSourceKind.World:
                    // Schon im richtigen Gebiet. Es gibt hier NICHTS Feineres:
                    // das Sheet nennt nur die Zone, keinen Unterort. Ein Lauf
                    // ins Nichts waere schlechter als die ehrliche Auskunft.
                    _tolk.SpeakInterrupt(AccessibilityStrings.BlueMagicHere);
                    return MarkerResolve.Failed;

                case AozSourceKind.Duty:
                {
                    // Instanz: Ziel ist ihr Eingang. Der steht bereits in der
                    // weltweiten Tuerliste - dieselbe Quelle, die die Kategorie
                    // "Alle Inhalte" benutzt, samt echter Hoehe.
                    var door = _dutyEntrances.GetAll()
                        .Where(d => d.ContentId == spell.InstanceContentId)
                        .OrderBy(d => d.MapId == ClientState.MapId ? 0 : 1)
                        .FirstOrDefault();
                    if (door == null)
                    {
                        _tolk.SpeakInterrupt(
                            AccessibilityStrings.BlueMagicNoDoor(spell.SpellName, spell.PlaceName));
                        return MarkerResolve.Failed;
                    }

                    if (door.MapId != 0 && door.MapId != ClientState.MapId)
                    {
                        var hop = _places.FindFirstHopToMap(door.MapId, out _);
                        if (hop == null)
                        {
                            _tolk.SpeakInterrupt(
                                AccessibilityStrings.BlueMagicNoRoute(spell.SpellName, door.ZoneName));
                            return MarkerResolve.Failed;
                        }
                        var hopY    = ObjectTable.LocalPlayer?.Position.Y ?? 0f;
                        var hopWalk = _autoWalk.ResolveFloorPoint(hop.Position with { Y = hopY });
                        if (hopWalk == null)
                        {
                            _tolk.SpeakInterrupt(AccessibilityStrings.NoWalkablePointAt(hop.Name));
                            return MarkerResolve.Failed;
                        }
                        position      = hopWalk.Value;
                        name          = hop.Name;
                        stopRange     = _config.AutoWalkTransitionStopRange;
                        heightIsGuess = true;
                        return MarkerResolve.Resolved;
                    }

                    // Tuer in dieser Zone: die Position ist volle 3D mit echter
                    // Hoehe, sie braucht keinen Boden-Schaetzer.
                    position  = door.Position;
                    name      = door.Name;
                    stopRange = AutoWalkService.StopRange;
                    return MarkerResolve.Resolved;
                }

                default:
                    // Karneval-Belohnung oder Startzauber: kein Ort, kein Weg.
                    _tolk.SpeakInterrupt(AccessibilityStrings.BlueMagicNoPlace);
                    return MarkerResolve.Failed;
            }
        }

        // Bestie aus dem Bestienbuch-Browser. Wie Jagd: lebendes Exemplar zuerst,
        // sonst Hop zur Zone, sonst Arealsuche / Wegpunkt des Untergebiets.
        var beast = _navigation.SelectedBeastTarget;
        if (beast != null)
        {
            var live = _xbmSources.FindNearestLive(beast.Name);
            if (live != null)
            {
                var accepted = _navigation.TargetFromBrowser(live);
                Log.Info($"[XbmZiel] Lebendes '{beast.Name}' in " +
                         $"{Vector3.Distance(ObjectTable.LocalPlayer?.Position ?? live.Position, live.Position):F1} m, " +
                         $"id={live.GameObjectId:X}, anvisiert={accepted}");
                if (accepted) return MarkerResolve.None;

                position = _autoWalk.ResolveFloorPoint(live.Position) ?? live.Position;
                name = beast.Name;
                stopRange = AutoWalkService.StopRange;
                return MarkerResolve.Resolved;
            }

            if (beast.MapId != 0 && beast.MapId != ClientState.MapId)
            {
                var hop = _places.FindFirstHopToMap(beast.MapId, out _);
                if (hop == null)
                {
                    _tolk.SpeakInterrupt(
                        AccessibilityStrings.BeastmasterNoRoute(beast.Name, beast.ZoneName));
                    return MarkerResolve.Failed;
                }
                var hopY    = ObjectTable.LocalPlayer?.Position.Y ?? 0f;
                var hopWalk = _autoWalk.ResolveFloorPoint(hop.Position with { Y = hopY });
                if (hopWalk == null)
                {
                    _tolk.SpeakInterrupt(AccessibilityStrings.NoWalkablePointAt(hop.Name));
                    return MarkerResolve.Failed;
                }
                position      = hopWalk.Value;
                name          = hop.Name;
                stopRange     = _config.AutoWalkTransitionStopRange;
                heightIsGuess = true;
                return MarkerResolve.Resolved;
            }

            if (beast.MapId != 0 && beast.MapId == ClientState.MapId)
            {
                var playerPos = ObjectTable.LocalPlayer?.Position ?? Vector3.Zero;
                switch (TryPickHuntFloor(playerPos, beast.Position, out var areaWalk, out var searchPart))
                {
                    case HuntFloorPick.NotReady:
                        return MarkerResolve.Failed;
                    case HuntFloorPick.NoPoint:
                        if (beast.AreaName.Length > 0)
                        {
                            _tolk.SpeakInterrupt(
                                AccessibilityStrings.BeastmasterAreaUnknown(beast.Name, beast.AreaName));
                            return MarkerResolve.Failed;
                        }

                        _tolk.SpeakInterrupt(AccessibilityStrings.BeastmasterHere);
                        return MarkerResolve.Failed;
                    case HuntFloorPick.NoFloor:
                        _tolk.SpeakInterrupt(AccessibilityStrings.NoWalkablePointNear(
                            beast.AreaName.Length > 0 ? beast.AreaName : beast.ZoneName));
                        return MarkerResolve.Failed;
                }

                position = areaWalk;
                name = searchPart is { Name.Length: > 0 }
                    ? searchPart.Value.Name
                    : beast.AreaName.Length > 0 ? beast.AreaName : beast.Name;
                stopRange     = _config.AutoWalkPlaceStopRange;
                heightIsGuess = searchPart == null;
                return MarkerResolve.Resolved;
            }

            _tolk.SpeakInterrupt(AccessibilityStrings.BeastmasterNoPlace);
            return MarkerResolve.Failed;
        }

        // Jagdziel aus dem Browser. Same routing as a quest goal, for the same
        // reason: the monster's home area is a place on the map, and in another
        // zone the only thing worth walking to is the transition that leads
        // there. Zone checked FRESH here - the flag stored at selection time is
        // stale after a teleport.
        var hunt = _navigation.SelectedHuntTarget;
        if (hunt != null)
        {
            // A live specimen in range beats every marker: the habitat marker is
            // the middle of an area, the monster is what the player wants to
            // reach (user request 2026-08-17). Targeting it is part of the
            // answer - a monster is reached in order to be attacked - and once
            // the game holds it as the hard target, MarkerResolve.None hands the
            // walk to the TARGET path, which re-reads the position every frame.
            // That is what makes walking to a patrolling monster work at all;
            // a fixed position would aim at where it stood at key-press time.
            var live = _huntingLog.FindNearestLive(hunt.MonsterName);
            if (live != null)
            {
                var accepted = _navigation.TargetFromBrowser(live);
                Log.Info($"[Jagd] Lebendes '{hunt.MonsterName}' in " +
                         $"{Vector3.Distance(ObjectTable.LocalPlayer?.Position ?? live.Position, live.Position):F1} m, " +
                         $"id={live.GameObjectId:X}, anvisiert={accepted}");
                if (accepted) return MarkerResolve.None;

                // Game refused the target (quest-locked mobs do): walk to the
                // position it was last seen at instead of falling back to the
                // area marker, which would be much further off.
                position = _autoWalk.ResolveFloorPoint(live.Position) ?? live.Position;
                name = hunt.MonsterName;
                stopRange = AutoWalkService.StopRange;
                return MarkerResolve.Resolved;
            }
            _huntingLog.LogNearbyBattleNpcs(hunt.MonsterName);

            if (hunt.MapId != 0 && hunt.MapId != ClientState.MapId)
            {
                var hop = _places.FindFirstHopToMap(hunt.MapId, out _);
                if (hop == null)
                {
                    _tolk.SpeakInterrupt(AccessibilityStrings.HuntingNoRoute(hunt.MonsterName, hunt.ZoneName));
                    return MarkerResolve.Failed;
                }
                var hopY    = ObjectTable.LocalPlayer?.Position.Y ?? 0f;
                var hopWalk = _autoWalk.ResolveFloorPoint(hop.Position with { Y = hopY });
                if (hopWalk == null)
                {
                    _tolk.SpeakInterrupt(AccessibilityStrings.NoWalkablePointAt(hop.Name));
                    return MarkerResolve.Failed;
                }
                position = hopWalk.Value;
                name = hop.Name;
                stopRange = _config.AutoWalkTransitionStopRange;
                heightIsGuess = true;
                return MarkerResolve.Resolved;
            }

            // AREAL ABSUCHEN. Der Lebensraum ist ein GEBIET, und die
            // Kartenbeschriftung ist nur einer seiner Punkte - "Sandtor"
            // besteht aus sechs Teilstuecken ueber rund 500 mal 400 Meter, und
            // wer zur Beschriftung laeuft, steht am Rand und findet nichts
            // (User 2026-09-02). Der Suchlauf fuehrt deshalb der Reihe nach
            // durch die Teilstuecke; jeder weitere Tastendruck geht zum
            // naechsten, sobald der Spieler am aktuellen war. Siehe
            // AreaRangeService und NavigationService.NextHuntSearchPart.
            var playerPos = ObjectTable.LocalPlayer?.Position ?? Vector3.Zero;
            _navigation.EnsureHuntSearch(hunt, playerPos);
            // 40 of the 647 habitats are dungeon areas the map never marks, and
            // for some of those the layout has no named range either. Say so
            // instead of walking somewhere arbitrary. A point that exists but
            // has no reachable floor is a different answer: the mesh was asked.
            switch (TryPickHuntFloor(playerPos, hunt.Position, out var areaWalk, out var searchPart))
            {
                case HuntFloorPick.NotReady:
                    return MarkerResolve.Failed;
                case HuntFloorPick.NoPoint:
                    _tolk.SpeakInterrupt(AccessibilityStrings.HuntingAreaUnknown(hunt.MonsterName, hunt.AreaName));
                    return MarkerResolve.Failed;
                case HuntFloorPick.NoFloor:
                    _tolk.SpeakInterrupt(AccessibilityStrings.NoWalkablePointNear(hunt.AreaName));
                    return MarkerResolve.Failed;
            }

            position = areaWalk;
            // Both parts are spoken: the monster is what the player picked, the
            // area is where they are actually being taken - the marker is the
            // centre of the area, not the monster. A spawn point is the monster's
            // camp, so the area label would name the wrong place.
            var fromSpawns = _navigation.HuntSearchFromSpawns;
            if (fromSpawns)
                name = hunt.MonsterName;
            else
            {
                var areaLabel = searchPart is { Name.Length: > 0 } ? searchPart.Value.Name : hunt.AreaName;
                name = areaLabel.Length > 0 ? $"{hunt.MonsterName}, {areaLabel}" : hunt.MonsterName;
            }
            heightIsGuess = true;
            stopRange = _config.AutoWalkPlaceStopRange;
            if (searchPart is { } sp)
            {
                if (fromSpawns)
                    Log.Info($"[Jagd] Standort {sp.Index}/{sp.Count} fuer '{hunt.MonsterName}'.");
                else
                    Log.Info($"[Jagd] Suchpunkt {sp.Index}/{sp.Count} '{sp.Name}' fuer '{hunt.MonsterName}'.");
            }
            return MarkerResolve.Resolved;
        }

        // Inhalts-Eingang aus der Kategorie "Alle Inhalte". Dieselbe Wegfuehrung
        // wie beim Quest-Ziel und aus demselben Grund: die Tuer ist ein fester Ort
        // auf der Karte, und in einer anderen Zone ist das einzig Sinnvolle der
        // Uebergang, der dorthin fuehrt. Zone FRISCH geprueft - das Merkmal aus
        // dem Moment der Auswahl ist nach einem Teleport veraltet.
        var duty = _navigation.SelectedDutyEntrance;
        if (duty != null)
        {
            if (duty.TerritoryTypeId != ClientState.TerritoryType)
            {
                var hop = _places.FindFirstHopToMap(duty.MapId, out _);
                if (hop == null)
                {
                    _tolk.SpeakInterrupt(AccessibilityStrings.DutyNoRouteTo(duty.Name, duty.ZoneName));
                    return MarkerResolve.Failed;
                }
                var hopY    = ObjectTable.LocalPlayer?.Position.Y ?? 0f;
                var hopWalk = _autoWalk.ResolveFloorPoint(hop.Position with { Y = hopY });
                if (hopWalk == null)
                {
                    _tolk.SpeakInterrupt(AccessibilityStrings.NoWalkablePointAt(hop.Name));
                    return MarkerResolve.Failed;
                }
                position = hopWalk.Value;
                name = hop.Name;
                stopRange = _config.AutoWalkTransitionStopRange;
                heightIsGuess = true;
                return MarkerResolve.Resolved;
            }

            // In dieser Zone: die Tuer steht mit VOLLER Hoehe im Level-Sheet, die
            // Hoehe ist also nicht geraten (anders als bei jedem Kartenmarker).
            // ResolveFloorPoint bleibt trotzdem davor - es setzt den Punkt auf die
            // begehbare Flaeche, falls die Sheet-Stelle knapp daneben liegt.
            position = _autoWalk.ResolveFloorPoint(duty.Position) ?? duty.Position;
            name = duty.Name;
            // Interaktionsreichweite wie bei einem Objekt: der Spieler will die
            // Tuer benutzen, nicht in ihrer Naehe stehenbleiben.
            stopRange = AutoWalkService.StopRange;
            Log.Info($"[Inhalte] Laufe zu '{duty.Name}' in Zone {duty.TerritoryTypeId} auf {position}.");
            return MarkerResolve.Resolved;
        }

        // Station des Dungeon-Wegs. Sie steht IMMER in der aktuellen Zone - ein
        // Weg gilt fuer genau eine Instanz, und wer sie verlaesst, verliert die
        // Kategorie ohnehin. Deshalb keine Zonenlogik wie bei Tuer oder Quest.
        var dungeonStep = _navigation.SelectedDungeonStep;
        if (dungeonStep != null)
        {
            // Die Hoehe stammt aus der Pfaddatei und ist echt gemessen, nicht wie
            // bei Kartenmarkern geraten. ResolveFloorPoint bleibt trotzdem davor,
            // weil ein aufgezeichneter Punkt in der Luft stehen kann, wenn die
            // Aufnahme im Sprung lag - und dann faende der Lauf nichts.
            position = _autoWalk.ResolveFloorPoint(dungeonStep.Position) ?? dungeonStep.Position;
            var kindWord = AccessibilityStrings.DungeonStepKindWord(dungeonStep.Kind);
            name = dungeonStep.Name.Length > 0 ? dungeonStep.Name
                 : kindWord.Length > 0        ? kindWord
                 : AccessibilityStrings.DungeonWaypointWord;

            // Etwas zum Benutzen will in Reichweite erreicht werden, ein
            // Wegpunkt nur ueberhaupt. Dieselbe Unterscheidung wie zwischen
            // Objekt und Kartenmarker.
            stopRange = dungeonStep.Kind == DungeonStepKind.Waypoint
                ? _config.AutoWalkPlaceStopRange
                : AutoWalkService.StopRange;

            Log.Info($"[Dungeon] Laufe zu Station {dungeonStep.Number} " +
                     $"({dungeonStep.Kind}) auf {position}.");
            return MarkerResolve.Resolved;
        }

        var obj = _navigation.SelectedObjectDestination;
        if (obj != null)
        {
            // The game took the pick as its hard target: leave it to the target
            // path, which re-reads the position every frame - that is what makes
            // walking to a moving NPC work. Only when the target did NOT stick
            // (quest props are listed but not targetable) do we steer by
            // position, which is the whole point of remembering the object.
            if ((TargetManager.Target?.GameObjectId ?? 0) == obj.ObjectId) return MarkerResolve.None;

            // Fresh position from the object table; the remembered one is the
            // fallback for an object that has since despawned.
            var live = ObjectTable.FirstOrDefault(o => o.GameObjectId == obj.ObjectId);
            var raw  = live?.Position ?? obj.Position;
            position = _autoWalk.ResolveFloorPoint(raw) ?? raw;
            // The browser already stored a RESOLVED name (gathering node type,
            // sheet name, or the honest "Objekt ohne Namen"), so this only has
            // to guard against a pick made before that resolution existed.
            name = ObjectNameService.IsSpeakable(obj.Name)
                ? obj.Name
                : AccessibilityStrings.UnnamedOfKind(live?.ObjectKind ?? ObjectKind.EventObj);
            // Interaction range, same as the auto-walk to a game target: the
            // player has to end up close enough to actually use the object.
            stopRange = AutoWalkService.StopRange;
            Log.Info($"[Nav] Objekt-Auswahl '{name}' (id={obj.ObjectId:X}) nicht anvisiert - " +
                     $"laufe zur Position {position} (Objekt {(live != null ? "da" : "weg")}).");
            return MarkerResolve.Resolved;
        }

        return MarkerResolve.None;
    }

    // Read-only Num5 selection; never used to start movement.
    private MarkerResolve TryResolveDestinationReadout(out Vector3 position, out string name, out float stopRange,
                                                      out bool heightIsGuess, out bool isZoneTransition)
    {
        var forReadout = true; // This resolver is exclusively for speech.
        // Speech needs a location, not a walkable surface. In particular it
        // must still work while vnavmesh is unavailable or building its mesh.
        Vector3? FloorPoint(Vector3 point) => forReadout ? point : _autoWalk.ResolveFloorPoint(point);
        Vector3? ReachablePoint(Vector3 point) => forReadout ? point : _autoWalk.ResolveReachablePoint(point);
        // Vorbelegen: jeder Rueckgabepfad muss den Wert setzen, und nur der
        // Uebergangs-Zweig weiter unten setzt ihn auf true.
        isZoneTransition = false;
        position = default;
        name = string.Empty;
        stopRange = _config.AutoWalkPlaceStopRange;
        // Map data is 2D. Everything resolved from it has a GUESSED height, and
        // the guess uses the player's own - which picks the wrong storey when
        // they stand far away and lower (measured 2026-08-07: aetheryte
        // Herbstkürbis-See, mesh at Y -49 and Y -39 above the same spot, the
        // guess took -49 and only -39 was reachable). The auto-walk needs to
        // know this to tell a wrong storey from a genuinely unreachable target.
        heightIsGuess = false;

        var quest = _navigation.SelectedQuestDestination;
        var place = _navigation.SelectedPlaceDestination;

        if (quest != null)
        {
            if (quest.TerritoryTypeId != ClientState.TerritoryType)
            {
                // Quest is in another zone: walk to the transition that leads
                // there (route over the static map graph) instead of refusing.
                var hop = _places.FindFirstHopToMap(quest.MapId, out _);
                if (hop == null)
                {
                    _tolk.SpeakInterrupt(AccessibilityStrings.QuestInAnotherZoneNoHop(quest.QuestName));
                    return MarkerResolve.Failed;
                }
                var playerY = ObjectTable.LocalPlayer?.Position.Y ?? 0f;
                var floor   = FloorPoint(hop.Position with { Y = playerY });
                if (floor == null)
                {
                    _tolk.SpeakInterrupt(AccessibilityStrings.NoWalkablePointAt(hop.Name));
                    return MarkerResolve.Failed;
                }
                position = floor.Value;
                name = hop.Name;
                // Transition: stop almost on the marker so the zone line triggers.
                stopRange = _config.AutoWalkTransitionStopRange;
                heightIsGuess = true;
                return MarkerResolve.Resolved;
            }

            // Prefer a path-connected mesh point: NearestPoint alone can sit on a
            // disconnected patch, then the walk ends a few metres short (log
            // 2026-09-09 20:43: "Die Gabe der Unsterblichkeit", shortfall 3,9 m
            // at stopRange 1; flight ended "Noch 3 Meter nach Norden").
            // Readout does not ask the mesh. A QuestTrigger still has a real
            // Level-sheet height, so Numpad 5 names that height. Map pins stay
            // a guess: their Y is not a floor.
            var trigger = quest.Role == QuestMarkerRole.QuestTrigger;
            var reached = ReachablePoint(quest.Position);
            var keepHeight = trigger || quest.TargetBaseId != 0;
            position = keepHeight
                ? FloorGap.KeepRealHeight(quest.Position, reached)
                : reached ?? FloorPoint(quest.Position) ?? quest.Position;
            name = quest.QuestName;
            heightIsGuess = !keepHeight;
            // Aim near the centre, not the rim (rim = Radius left the player
            // outside the trigger). Pure PlaceStop (~1 m) never "arrives" when
            // the mesh stops ~4 m short of a large map pin. For map goal circles
            // allow up to 5 m. EventRange walk-ins (QuestTrigger, ~5 m radius)
            // keep the tight stop so the player actually enters the small volume.
            stopRange = trigger
                ? _config.AutoWalkPlaceStopRange
                : quest.Radius > 0f
                    ? MathF.Max(_config.AutoWalkPlaceStopRange, MathF.Min(5f, quest.Radius))
                    : _config.AutoWalkPlaceStopRange;
            return MarkerResolve.Resolved;
        }

        if (place != null)
        {
            // Map markers are 2D - resolve the walkable height via the
            // navmesh first (player height as search origin).
            var playerY = ObjectTable.LocalPlayer?.Position.Y ?? 0f;
            // Fishing spots are water CENTRES: snap to the nearest bank (wide
            // search) so the player lands at the water, not on a floor the
            // generic 10 m snap happens to find. Fall back to the generic
            // resolver if no bank is found (e.g. vnavmesh not ready).
            // Named places are the CENTRE of a map symbol, not a spot to stand on:
            // a room marker sits in the middle of the room, and there stand tables,
            // chairs and pillars. Measured on "Rudererquartier" in Sastasha
            // (log 2026-08-21 22:11): the marker at (-97|64) has background objects
            // 1.1 m away and five ChairMarkers around it - the walk stopped 2.44 m
            // short because the destination itself is not a place one can stand.
            // ResolveReachablePoint asks vnavmesh the stronger question - a point
            // the player can actually GET to - exactly as the deep dungeon already
            // does for its room origins. It falls back to ResolveFloorPoint itself,
            // so a mesh that cannot answer behaves as before.
            // Uebergaenge zielen auf die ECHTE Grenze, nicht auf ihr Kartensymbol.
            // Das Symbol liegt in der Mitte der Grenze, und die Mitte kann weit
            // ausserhalb des begehbaren Netzes liegen: Neu-Gridania -> Tiefer Wald
            // endete 18,6 m davor, waehrend der Rand der Grenze nur 2,0 m entfernt
            // war (Log 2026-08-22, docs/game-api.md). Ohne passende Grenze - Tueren
            // und Instanz-Eingaenge haben keine - bleibt alles wie bisher.
            // Die Grenze ist 30 m breit, und nur ein Teil davon ist ein Durchgang:
            // am Uebergang Neu-Gridania -> Tiefer Wald stehen Faesser und ein
            // Torbauwerk, gemessen mit tools/zone-probe am 2026-08-22. Deshalb
            // bekommt die Grenzsuche vnavmeshs Erreichbarkeitspruefung mit und
            // nimmt den naechsten Punkt, den das Netz auch annimmt.
            var borderPoint = !forReadout && place.IsZoneTransition
                ? _zoneBorders.FindBorderPoint(place.TargetMapId, ObjectTable.LocalPlayer?.Position ?? place.Position,
                                               _autoWalk.ProbeReachable)
                : null;
            // Same seed as the walk: the loaded crystal, not the map icon.
            // Numpad 5 still speaks only the flat distance (heightIsGuess).
            var crystal = _navigation.LoadedAetherytePosition(place);
            var approach = PlaceDestination.WalkSeed(place.Position, crystal, borderPoint, playerY);

            var floor   = forReadout ? (Vector3?)approach
                : place.IsWaterSpot
                ? (_autoWalk.ResolveNearestBank(place.Position with { Y = playerY })
                   ?? FloorPoint(place.Position with { Y = playerY }))
                : place.IsZoneTransition ? ReachablePoint(approach)
                : _autoWalk.ResolveReachablePoint(approach);
            if (floor == null)
            {
                _tolk.SpeakInterrupt(AccessibilityStrings.NoWalkablePointNear(place.Name));
                return MarkerResolve.Failed;
            }
            position = borderPoint is { } inside ? inside with { Y = floor.Value.Y } : floor.Value;
            name = place.Name;
            heightIsGuess = true;
            // Transitions get an extra-tight range so the player walks right
            // into the zone line; other places stop on the spot.
            stopRange = place.IsZoneTransition
                ? _config.AutoWalkTransitionStopRange
                : _config.AutoWalkPlaceStopRange;
            // Nur echte Zonengrenzen duerfen am Ende angeschoben werden - und nur,
            // wenn wir wirklich die Grenze anzielen. Ohne borderPoint ist das Ziel
            // das Kartensymbol, und das liegt nicht zwingend im Ausloeser.
            isZoneTransition = place.IsZoneTransition && borderPoint != null;
            return MarkerResolve.Resolved;
        }

        // Blaumagie-Zauber aus dem Browser. Gleiche Wegfuehrung wie beim
        // Jagdziel darunter, mit einem Unterschied, der aus den Daten kommt und
        // nicht aus einer Designentscheidung: es gibt KEIN Monster, zu dem
        // gelaufen werden koennte. Das Spiel fuehrt fuer Blaumagie nur einen
        // Fundort - ein Gebiet oder eine Instanz (siehe AozSpellSourceService).
        // Also fuehrt der Weg dorthin, und im Gebiet endet er.
        var spell = _navigation.SelectedBlueMagicTarget;
        if (spell != null)
        {
            switch (spell.Kind)
            {
                case AozSourceKind.World when spell.MapId != 0 && spell.MapId != ClientState.MapId:
                {
                    // Andere Zone: zum Uebergang, exakt wie beim Jagdziel.
                    var hop = _places.FindFirstHopToMap(spell.MapId, out _);
                    if (hop == null)
                    {
                        _tolk.SpeakInterrupt(
                            AccessibilityStrings.BlueMagicNoRoute(spell.SpellName, spell.PlaceName));
                        return MarkerResolve.Failed;
                    }
                    var hopY    = ObjectTable.LocalPlayer?.Position.Y ?? 0f;
                    var hopWalk = FloorPoint(hop.Position with { Y = hopY });
                    if (hopWalk == null)
                    {
                        _tolk.SpeakInterrupt(AccessibilityStrings.NoWalkablePointAt(hop.Name));
                        return MarkerResolve.Failed;
                    }
                    position      = hopWalk.Value;
                    name          = hop.Name;
                    stopRange     = _config.AutoWalkTransitionStopRange;
                    heightIsGuess = true;
                    return MarkerResolve.Resolved;
                }

                case AozSourceKind.World:
                    // Schon im richtigen Gebiet. Es gibt hier NICHTS Feineres:
                    // das Sheet nennt nur die Zone, keinen Unterort. Ein Lauf
                    // ins Nichts waere schlechter als die ehrliche Auskunft.
                    _tolk.SpeakInterrupt(AccessibilityStrings.BlueMagicHere);
                    return MarkerResolve.Failed;

                case AozSourceKind.Duty:
                {
                    // Instanz: Ziel ist ihr Eingang. Der steht bereits in der
                    // weltweiten Tuerliste - dieselbe Quelle, die die Kategorie
                    // "Alle Inhalte" benutzt, samt echter Hoehe.
                    var door = _dutyEntrances.GetAll()
                        .Where(d => d.ContentId == spell.InstanceContentId)
                        .OrderBy(d => d.MapId == ClientState.MapId ? 0 : 1)
                        .FirstOrDefault();
                    if (door == null)
                    {
                        _tolk.SpeakInterrupt(
                            AccessibilityStrings.BlueMagicNoDoor(spell.SpellName, spell.PlaceName));
                        return MarkerResolve.Failed;
                    }

                    if (door.MapId != 0 && door.MapId != ClientState.MapId)
                    {
                        var hop = _places.FindFirstHopToMap(door.MapId, out _);
                        if (hop == null)
                        {
                            _tolk.SpeakInterrupt(
                                AccessibilityStrings.BlueMagicNoRoute(spell.SpellName, door.ZoneName));
                            return MarkerResolve.Failed;
                        }
                        var hopY    = ObjectTable.LocalPlayer?.Position.Y ?? 0f;
                        var hopWalk = FloorPoint(hop.Position with { Y = hopY });
                        if (hopWalk == null)
                        {
                            _tolk.SpeakInterrupt(AccessibilityStrings.NoWalkablePointAt(hop.Name));
                            return MarkerResolve.Failed;
                        }
                        position      = hopWalk.Value;
                        name          = hop.Name;
                        stopRange     = _config.AutoWalkTransitionStopRange;
                        heightIsGuess = true;
                        return MarkerResolve.Resolved;
                    }

                    // Tuer in dieser Zone: die Position ist volle 3D mit echter
                    // Hoehe, sie braucht keinen Boden-Schaetzer.
                    position  = door.Position;
                    name      = door.Name;
                    stopRange = AutoWalkService.StopRange;
                    return MarkerResolve.Resolved;
                }

                default:
                    // Karneval-Belohnung oder Startzauber: kein Ort, kein Weg.
                    _tolk.SpeakInterrupt(AccessibilityStrings.BlueMagicNoPlace);
                    return MarkerResolve.Failed;
            }
        }

        // Bestie aus dem Bestienbuch-Browser. Wie Jagd: lebendes Exemplar zuerst,
        // sonst Hop zur Zone, sonst Arealsuche / Wegpunkt des Untergebiets.
        var beast = _navigation.SelectedBeastTarget;
        if (beast != null)
        {
            var live = _xbmSources.FindNearestLive(beast.Name);
            if (live != null)
            {
                var accepted = !forReadout && _navigation.TargetFromBrowser(live);
                Log.Info($"[XbmZiel] Lebendes '{beast.Name}' in " +
                         $"{Vector3.Distance(ObjectTable.LocalPlayer?.Position ?? live.Position, live.Position):F1} m, " +
                         $"id={live.GameObjectId:X}, anvisiert={accepted}");
                if (accepted) return MarkerResolve.None;

                position = FloorPoint(live.Position) ?? live.Position;
                name = beast.Name;
                stopRange = AutoWalkService.StopRange;
                return MarkerResolve.Resolved;
            }

            if (beast.MapId != 0 && beast.MapId != ClientState.MapId)
            {
                var hop = _places.FindFirstHopToMap(beast.MapId, out _);
                if (hop == null)
                {
                    _tolk.SpeakInterrupt(
                        AccessibilityStrings.BeastmasterNoRoute(beast.Name, beast.ZoneName));
                    return MarkerResolve.Failed;
                }
                var hopY    = ObjectTable.LocalPlayer?.Position.Y ?? 0f;
                var hopWalk = FloorPoint(hop.Position with { Y = hopY });
                if (hopWalk == null)
                {
                    _tolk.SpeakInterrupt(AccessibilityStrings.NoWalkablePointAt(hop.Name));
                    return MarkerResolve.Failed;
                }
                position      = hopWalk.Value;
                name          = hop.Name;
                stopRange     = _config.AutoWalkTransitionStopRange;
                heightIsGuess = true;
                return MarkerResolve.Resolved;
            }

            if (beast.MapId != 0 && beast.MapId == ClientState.MapId)
            {
                var playerPos = ObjectTable.LocalPlayer?.Position ?? Vector3.Zero;
                var searchPart = _navigation.NextHuntSearchPart(playerPos, advance: !forReadout);
                var area = searchPart?.Position ?? beast.Position;
                if (area is not { } areaPos)
                {
                    if (beast.AreaName.Length > 0)
                    {
                        _tolk.SpeakInterrupt(
                            AccessibilityStrings.BeastmasterAreaUnknown(beast.Name, beast.AreaName));
                        return MarkerResolve.Failed;
                    }

                    _tolk.SpeakInterrupt(AccessibilityStrings.BeastmasterHere);
                    return MarkerResolve.Failed;
                }

                var areaY    = ObjectTable.LocalPlayer?.Position.Y ?? 0f;
                var areaSeed = searchPart != null ? areaPos : areaPos with { Y = areaY };
                var areaWalk = FloorPoint(areaSeed);
                if (areaWalk == null)
                {
                    _tolk.SpeakInterrupt(AccessibilityStrings.NoWalkablePointNear(
                        beast.AreaName.Length > 0 ? beast.AreaName : beast.ZoneName));
                    return MarkerResolve.Failed;
                }

                position = areaWalk.Value;
                name = searchPart is { Name.Length: > 0 }
                    ? searchPart.Value.Name
                    : beast.AreaName.Length > 0 ? beast.AreaName : beast.Name;
                stopRange     = _config.AutoWalkPlaceStopRange;
                heightIsGuess = searchPart == null;
                return MarkerResolve.Resolved;
            }

            _tolk.SpeakInterrupt(AccessibilityStrings.BeastmasterNoPlace);
            return MarkerResolve.Failed;
        }

        // Jagdziel aus dem Browser. Same routing as a quest goal, for the same
        // reason: the monster's home area is a place on the map, and in another
        // zone the only thing worth walking to is the transition that leads
        // there. Zone checked FRESH here - the flag stored at selection time is
        // stale after a teleport.
        var hunt = _navigation.SelectedHuntTarget;
        if (hunt != null)
        {
            // A live specimen in range beats every marker: the habitat marker is
            // the middle of an area, the monster is what the player wants to
            // reach (user request 2026-08-17). Targeting it is part of the
            // answer - a monster is reached in order to be attacked - and once
            // the game holds it as the hard target, MarkerResolve.None hands the
            // walk to the TARGET path, which re-reads the position every frame.
            // That is what makes walking to a patrolling monster work at all;
            // a fixed position would aim at where it stood at key-press time.
            var live = _huntingLog.FindNearestLive(hunt.MonsterName);
            if (live != null)
            {
                var accepted = !forReadout && _navigation.TargetFromBrowser(live);
                Log.Info($"[Jagd] Lebendes '{hunt.MonsterName}' in " +
                         $"{Vector3.Distance(ObjectTable.LocalPlayer?.Position ?? live.Position, live.Position):F1} m, " +
                         $"id={live.GameObjectId:X}, anvisiert={accepted}");
                if (accepted) return MarkerResolve.None;

                // Game refused the target (quest-locked mobs do): walk to the
                // position it was last seen at instead of falling back to the
                // area marker, which would be much further off.
                position = FloorPoint(live.Position) ?? live.Position;
                name = hunt.MonsterName;
                stopRange = AutoWalkService.StopRange;
                return MarkerResolve.Resolved;
            }
            if (!forReadout) _huntingLog.LogNearbyBattleNpcs(hunt.MonsterName);

            if (hunt.MapId != 0 && hunt.MapId != ClientState.MapId)
            {
                var hop = _places.FindFirstHopToMap(hunt.MapId, out _);
                if (hop == null)
                {
                    _tolk.SpeakInterrupt(AccessibilityStrings.HuntingNoRoute(hunt.MonsterName, hunt.ZoneName));
                    return MarkerResolve.Failed;
                }
                var hopY    = ObjectTable.LocalPlayer?.Position.Y ?? 0f;
                var hopWalk = FloorPoint(hop.Position with { Y = hopY });
                if (hopWalk == null)
                {
                    _tolk.SpeakInterrupt(AccessibilityStrings.NoWalkablePointAt(hop.Name));
                    return MarkerResolve.Failed;
                }
                position = hopWalk.Value;
                name = hop.Name;
                stopRange = _config.AutoWalkTransitionStopRange;
                heightIsGuess = true;
                return MarkerResolve.Resolved;
            }

            // AREAL ABSUCHEN. Der Lebensraum ist ein GEBIET, und die
            // Kartenbeschriftung ist nur einer seiner Punkte - "Sandtor"
            // besteht aus sechs Teilstuecken ueber rund 500 mal 400 Meter, und
            // wer zur Beschriftung laeuft, steht am Rand und findet nichts
            // (User 2026-09-02). Der Suchlauf fuehrt deshalb der Reihe nach
            // durch die Teilstuecke; jeder weitere Tastendruck geht zum
            // naechsten, sobald der Spieler am aktuellen war. Siehe
            // AreaRangeService und NavigationService.NextHuntSearchPart.
            var playerPos = ObjectTable.LocalPlayer?.Position ?? Vector3.Zero;
            _navigation.EnsureHuntSearch(hunt, playerPos);
            var searchPart = _navigation.NextHuntSearchPart(playerPos, advance: !forReadout);

            // 40 of the 647 habitats are dungeon areas the map never marks, and
            // for some of those the layout has no named range either. Say so
            // instead of walking somewhere arbitrary.
            var area = searchPart?.Position ?? hunt.Position;
            if (area is not { } areaPos)
            {
                _tolk.SpeakInterrupt(AccessibilityStrings.HuntingAreaUnknown(hunt.MonsterName, hunt.AreaName));
                return MarkerResolve.Failed;
            }

            var areaY    = ObjectTable.LocalPlayer?.Position.Y ?? 0f;
            // Ein Teilstueck aus dem Zonen-Layout traegt eine ECHTE Hoehe, ein
            // Kartenmarker nicht (Kartendaten sind flach). Die eigene Hoehe
            // unterzuschieben waere dort also schlechter als das, was die Datei
            // sagt - deshalb nur beim Marker. Standorte aus der Liste haben
            // ebenfalls keine Hoehe.
            var fromSpawns = _navigation.HuntSearchFromSpawns;
            var areaSeed = searchPart != null && !fromSpawns ? areaPos : areaPos with { Y = areaY };
            var areaWalk = FloorPoint(areaSeed);
            if (areaWalk == null)
            {
                _tolk.SpeakInterrupt(AccessibilityStrings.NoWalkablePointNear(hunt.AreaName));
                return MarkerResolve.Failed;
            }
            position = areaWalk.Value;
            // Both parts are spoken: the monster is what the player picked, the
            // area is where they are actually being taken - the marker is the
            // centre of the area, not the monster. A spawn point is the monster's
            // camp, so the area label would name the wrong place.
            if (fromSpawns)
                name = hunt.MonsterName;
            else
            {
                var areaLabel = searchPart is { Name.Length: > 0 } ? searchPart.Value.Name : hunt.AreaName;
                name = areaLabel.Length > 0 ? $"{hunt.MonsterName}, {areaLabel}" : hunt.MonsterName;
            }
            heightIsGuess = searchPart == null || fromSpawns;
            stopRange = _config.AutoWalkPlaceStopRange;
            if (searchPart is { } sp)
            {
                if (fromSpawns)
                    Log.Info($"[Jagd] Standort {sp.Index}/{sp.Count} " +
                             $"({areaSeed.X:F0}|{areaSeed.Y:F0}|{areaSeed.Z:F0}) fuer '{hunt.MonsterName}'.");
                else
                    Log.Info($"[Jagd] Suchpunkt {sp.Index}/{sp.Count} '{sp.Name}' " +
                             $"({sp.Position.X:F0}|{sp.Position.Y:F0}|{sp.Position.Z:F0}) fuer '{hunt.MonsterName}'.");
            }
            return MarkerResolve.Resolved;
        }

        // Inhalts-Eingang aus der Kategorie "Alle Inhalte". Dieselbe Wegfuehrung
        // wie beim Quest-Ziel und aus demselben Grund: die Tuer ist ein fester Ort
        // auf der Karte, und in einer anderen Zone ist das einzig Sinnvolle der
        // Uebergang, der dorthin fuehrt. Zone FRISCH geprueft - das Merkmal aus
        // dem Moment der Auswahl ist nach einem Teleport veraltet.
        var duty = _navigation.SelectedDutyEntrance;
        if (duty != null)
        {
            if (duty.TerritoryTypeId != ClientState.TerritoryType)
            {
                var hop = _places.FindFirstHopToMap(duty.MapId, out _);
                if (hop == null)
                {
                    _tolk.SpeakInterrupt(AccessibilityStrings.DutyNoRouteTo(duty.Name, duty.ZoneName));
                    return MarkerResolve.Failed;
                }
                var hopY    = ObjectTable.LocalPlayer?.Position.Y ?? 0f;
                var hopWalk = FloorPoint(hop.Position with { Y = hopY });
                if (hopWalk == null)
                {
                    _tolk.SpeakInterrupt(AccessibilityStrings.NoWalkablePointAt(hop.Name));
                    return MarkerResolve.Failed;
                }
                position = hopWalk.Value;
                name = hop.Name;
                stopRange = _config.AutoWalkTransitionStopRange;
                heightIsGuess = true;
                return MarkerResolve.Resolved;
            }

            // In dieser Zone: die Tuer steht mit VOLLER Hoehe im Level-Sheet, die
            // Hoehe ist also nicht geraten (anders als bei jedem Kartenmarker).
            // ResolveFloorPoint bleibt trotzdem davor - es setzt den Punkt auf die
            // begehbare Flaeche, falls die Sheet-Stelle knapp daneben liegt.
            position = FloorPoint(duty.Position) ?? duty.Position;
            name = duty.Name;
            // Interaktionsreichweite wie bei einem Objekt: der Spieler will die
            // Tuer benutzen, nicht in ihrer Naehe stehenbleiben.
            stopRange = AutoWalkService.StopRange;
            if (!forReadout) Log.Info($"[Inhalte] Laufe zu '{duty.Name}' in Zone {duty.TerritoryTypeId} auf {position}.");
            return MarkerResolve.Resolved;
        }

        // Station des Dungeon-Wegs. Sie steht IMMER in der aktuellen Zone - ein
        // Weg gilt fuer genau eine Instanz, und wer sie verlaesst, verliert die
        // Kategorie ohnehin. Deshalb keine Zonenlogik wie bei Tuer oder Quest.
        var dungeonStep = _navigation.SelectedDungeonStep;
        if (dungeonStep != null)
        {
            // Die Hoehe stammt aus der Pfaddatei und ist echt gemessen, nicht wie
            // bei Kartenmarkern geraten. ResolveFloorPoint bleibt trotzdem davor,
            // weil ein aufgezeichneter Punkt in der Luft stehen kann, wenn die
            // Aufnahme im Sprung lag - und dann faende der Lauf nichts.
            position = FloorPoint(dungeonStep.Position) ?? dungeonStep.Position;
            var kindWord = AccessibilityStrings.DungeonStepKindWord(dungeonStep.Kind);
            name = dungeonStep.Name.Length > 0 ? dungeonStep.Name
                 : kindWord.Length > 0        ? kindWord
                 : AccessibilityStrings.DungeonWaypointWord;

            // Etwas zum Benutzen will in Reichweite erreicht werden, ein
            // Wegpunkt nur ueberhaupt. Dieselbe Unterscheidung wie zwischen
            // Objekt und Kartenmarker.
            stopRange = dungeonStep.Kind == DungeonStepKind.Waypoint
                ? _config.AutoWalkPlaceStopRange
                : AutoWalkService.StopRange;

            if (!forReadout) Log.Info($"[Dungeon] Laufe zu Station {dungeonStep.Number} " +
                     $"({dungeonStep.Kind}) auf {position}.");
            return MarkerResolve.Resolved;
        }

        var obj = _navigation.SelectedObjectDestination;
        if (obj != null)
        {
            // The game took the pick as its hard target: leave it to the target
            // path, which re-reads the position every frame - that is what makes
            // walking to a moving NPC work. Only when the target did NOT stick
            // (quest props are listed but not targetable) do we steer by
            // position, which is the whole point of remembering the object.
            if ((TargetManager.Target?.GameObjectId ?? 0) == obj.ObjectId) return MarkerResolve.None;

            // Fresh position from the object table; the remembered one is the
            // fallback for an object that has since despawned.
            var live = ObjectTable.FirstOrDefault(o => o.GameObjectId == obj.ObjectId);
            var raw  = live?.Position ?? obj.Position;
            // A loaded object has a real Y. A wide map-height projection can
            // silently replace it with the floor above or below the NPC.
            position = raw;
            // The browser already stored a RESOLVED name (gathering node type,
            // sheet name, or the honest "Objekt ohne Namen"), so this only has
            // to guard against a pick made before that resolution existed.
            name = ObjectNameService.IsSpeakable(obj.Name)
                ? obj.Name
                : AccessibilityStrings.UnnamedOfKind(live?.ObjectKind ?? ObjectKind.EventObj);
            // Interaction range, same as the auto-walk to a game target: the
            // player has to end up close enough to actually use the object.
            stopRange = AutoWalkService.StopRange;
            if (!forReadout) Log.Info($"[Nav] Objekt-Auswahl '{name}' (id={obj.ObjectId:X}) nicht anvisiert - " +
                     $"laufe zur Position {position} (Objekt {(live != null ? "da" : "weg")}).");
            return MarkerResolve.Resolved;
        }

        return MarkerResolve.None;
    }

    /// <summary>
    /// Auto-walk key while a bestiary monster row is focused: targets and walks
    /// to the nearest live specimen, or announces its habitat when none is near.
    /// </summary>
    private void TrackBestiaryMonster(string monsterName)
    {
        if (_autoWalk.IsActive)
        {
            _autoWalk.Toggle(); // second press stops, like every other walk
            return;
        }

        var player = ObjectTable.LocalPlayer;
        if (player == null) return;

        // Same search as the browser's hunting category uses - one place that
        // knows how a log entry is matched to a monster standing in the world.
        var nearest = _huntingLog.FindNearestLive(monsterName);

        if (nearest == null)
        {
            _huntingLog.LogNearbyBattleNpcs(monsterName);
            var habitat = _bestiary.GetHabitat(monsterName);
            _tolk.SpeakInterrupt(habitat != null
                ? AccessibilityStrings.NoMonsterNearbyHabitat(monsterName, habitat)
                : AccessibilityStrings.NoMonsterNearby(monsterName));
            return;
        }

        // Target it first (fight follows the walk); the game may reject the
        // set (V4.24), so read back and warn instead of walking untargeted.
        TargetManager.Target = nearest;
        if (TargetManager.Target?.GameObjectId != nearest.GameObjectId)
            _tolk.SpeakInterrupt(AccessibilityStrings.NotTargetedWarning);
        _autoWalk.Toggle();
    }

    /// <summary>
    /// Auditions the generated audio cues on demand ("/acc soundtest") so a blind
    /// player can judge and tune the sounds without walking around in-game: the
    /// navigation beacon is swept ahead -> right -> behind (pitch/pan/volume all
    /// move), then the waypoint and arrival cues play. Timed with framework ticks
    /// (~60/s); the beacon strikes a pluck every 0.5 s, so ~0.7 s per angle lets
    /// each be heard clearly.
    /// </summary>
    private void SoundTest()
    {
        _tolk.SpeakInterrupt(AccessibilityStrings.SoundTestRunning);

        // Erst die STEUERUNG: von "voellig verkehrt herum" schrittweise auf das
        // Ziel zu, damit man hoert, wie die Schlaege auseinandergehen und der Ton
        // beim Einrasten in den kurzen Quittungston uebergeht. Alles mit der
        // Objekt-Stimme, damit sich nur die Steuerung aendert.
        // Alle Schritte der Steuerung tragen DIESELBE Kennung (1): sie zeigen ein
        // und dasselbe Ziel, an das man sich herandreht.
        _beacon.Start();
        _beacon.Update(180, 60f, BeaconKind.Object, targetKey: 1);                                  // hinten, weit = dunkel und leise
        Framework.RunOnTick(() => _beacon.Update(90, 40f, BeaconKind.Object, targetKey: 1),  delayTicks: 60);  // ganz rechts
        Framework.RunOnTick(() => _beacon.Update(30, 20f, BeaconKind.Object, targetKey: 1),  delayTicks: 120); // fast passend, naeher
        Framework.RunOnTick(() => _beacon.Update(12, 8f,  BeaconKind.Object, targetKey: 1),  delayTicks: 180); // knapp daneben, ruhig
        Framework.RunOnTick(() => _beacon.Update(0, 6f,   BeaconKind.Object, targetKey: 1),  delayTicks: 240); // eingerastet -> Quittung, dann Stille

        // Dann die STIMMEN: jede Zielart einmal, jeweils angesagt und leicht
        // seitlich, damit sie sich vergleichen lassen.
        var kinds = new[]
        {
            BeaconKind.Enemy, BeaconKind.DutyEntrance, BeaconKind.Transition, BeaconKind.Npc,
            BeaconKind.Quest, BeaconKind.Object, BeaconKind.Gathering, BeaconKind.Aetheryte,
        };
        var tick = 300;
        // Jede Stimme bekommt eine EIGENE Kennung, damit sie wie ein neues Ziel
        // klingt: sauberer Anschlag statt Stimmenwechsel mitten im Takt.
        ulong demoKey = 2;
        foreach (var kind in kinds)
        {
            var voice = kind;
            var at = tick;
            var key = demoKey++;
            Framework.RunOnTick(() => _tolk.SpeakInterrupt(AccessibilityStrings.BeaconKindName(voice)), delayTicks: at);
            Framework.RunOnTick(() => _beacon.Update(35, 15f, voice, targetKey: key), delayTicks: at + 24);
            tick += 78;
        }
        Framework.RunOnTick(() => _beacon.Stop(),          delayTicks: tick);
        Framework.RunOnTick(() => _cue.PlayWaypointTone(), delayTicks: tick + 12);
        Framework.RunOnTick(() => _cue.PlayArrivalTone(),  delayTicks: tick + 52);
        tick += 90;

        Framework.RunOnTick(() => _tolk.SpeakInterrupt(AccessibilityStrings.SoundTestBump), delayTicks: tick);
        Framework.RunOnTick(() => _cue.PlayBumpTone(), delayTicks: tick + 24);
        Framework.RunOnTick(() => _tolk.SpeakInterrupt(AccessibilityStrings.SoundTestJumpAhead), delayTicks: tick + 90);
        Framework.RunOnTick(() => _cue.PlayJumpAheadTone(), delayTicks: tick + 114);
        Framework.RunOnTick(() => _tolk.SpeakInterrupt(AccessibilityStrings.SoundTestDropAhead), delayTicks: tick + 180);
        Framework.RunOnTick(() => _cue.PlayDropAheadTone(), delayTicks: tick + 204);
        tick += 270;

        // HP/MP tones: each case is announced, then the tone plays ~0.4 s later so
        // the label does not step on it. ~90 ticks (~1.5 s) between cases. Percent
        // drives the stereo position; the HP-critical case is <25 % so it pulses.
        // Abstaende relativ zu tick, nicht mehr fest: die Peil-Ton-Vorfuehrung
        // oben ist laenger geworden, und feste Zahlen wuerden mitten in sie
        // hineinsprechen.
        VitalsTestStep(delay: tick,       AccessibilityStrings.SoundTestHpHeal,     health: true,  direction: +1, percent: 80);
        VitalsTestStep(delay: tick + 90,  AccessibilityStrings.SoundTestHpDamage,   health: true,  direction: -1, percent: 55);
        VitalsTestStep(delay: tick + 180, AccessibilityStrings.SoundTestHpCritical, health: true,  direction: -1, percent: 15);
        VitalsTestStep(delay: tick + 270, AccessibilityStrings.SoundTestMpGain,     health: false, direction: +1, percent: 80);
        VitalsTestStep(delay: tick + 360, AccessibilityStrings.SoundTestMpSpend,    health: false, direction: -1, percent: 40);

        // Heal monitor: the same number three times, so the pitch - and only the
        // pitch - carries the health. That contrast is the whole feature. Also
        // relative to tick, for the same reason as the block above.
        Framework.RunOnTick(() => _tolk.SpeakInterrupt(AccessibilityStrings.SoundTestPartyMonitor), delayTicks: tick + 480);
        Framework.RunOnTick(() => _partyMonitor.PlayTestCall(3, 100), delayTicks: tick + 630);
        Framework.RunOnTick(() => _partyMonitor.PlayTestCall(3, 50),  delayTicks: tick + 700);
        Framework.RunOnTick(() => _partyMonitor.PlayTestCall(3, 5),   delayTicks: tick + 770);
    }

    /// <summary>One HP/MP audition step: speak the label, then play the matching
    /// vitals tone a beat later so speech and tone do not overlap.</summary>
    private void VitalsTestStep(int delay, string label, bool health, int direction, int percent)
    {
        Framework.RunOnTick(() => _tolk.SpeakInterrupt(label),                       delayTicks: delay);
        Framework.RunOnTick(() => _vitals.PlayTestTone(health, direction, percent),  delayTicks: delay + 24);
    }

    private void AnnounceHelp()
    {
        _tolk.SpeakInterrupt(AccessibilityStrings.HelpFull);
    }

    /// <summary>
    /// Starts the post-login quiet period: the game builds its entire HUD here
    /// and every window would otherwise be announced (see
    /// <see cref="UIReaderService.BeginLoginQuiet"/>). The conflict check is also
    /// re-armed, so a character switch re-checks for key conflicts.
    /// </summary>
    private void OnLogin()
    {
        _uiReader.BeginLoginQuiet(_config.LoginQuietSeconds);
        _keybindsChecked = false;
    }

    public void Dispose()
    {
        // A held arrow key from the telescope auto-aim must not outlive the plugin.
        _snipe.ReleaseKeys();
        GameDisplayText.Configure(null, null);
        _questObjectives.Dispose();
        Framework.Update -= OnFrameworkUpdate;
        ClientState.Login -= OnLogin;
        CommandManager.RemoveHandler("/acc");
        // Zuerst absagen, dann schliessen: ein laufender Download soll aufhoeren,
        // bevor ihm der HttpClient unter den Haenden wegfaellt.
        _shutdown.Cancel();
        _dungeonPaths.Dispose();
        _huntSpawnDownload.Dispose();
        _updates.Dispose();
        _shutdown.Dispose();
        _tooltips.Dispose();
        _itemSlots.Dispose();
        _toasts.Dispose();
        _chatReader.Dispose();
        _legacyChatReader.Dispose();
        _uiReader.Dispose();
        _autoWalk.Dispose();
        _beacon.Dispose();
        _aoeWarn.Dispose();
        _warnVoice.Dispose();
        _positionalVoice.Dispose();
        _chatVoice.Dispose();
        _cue.Dispose();
        _vitals.Dispose();
        _partyMonitor.Dispose();
        _tolk.Dispose();
    }
}
