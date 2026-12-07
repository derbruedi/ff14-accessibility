using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using Dalamud.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Arrays;
using FFXIVClientStructs.FFXIV.Component.GUI;
using DetailKind = FFXIVClientStructs.FFXIV.Client.Enums.DetailKind;
using LuminaAction = Lumina.Excel.Sheets.Action;
using LuminaActionTransient = Lumina.Excel.Sheets.ActionTransient;
using LuminaTrait = Lumina.Excel.Sheets.Trait;
using LuminaCraftAction = Lumina.Excel.Sheets.CraftAction;
using LuminaMount = Lumina.Excel.Sheets.Mount;
using LuminaCompanion = Lumina.Excel.Sheets.Companion;

namespace FF14Accessibility.Services;

public enum ArmouryMenuActionResult
{
    NotReady,
    WrongItem,
    Unavailable,
    Requested,
}

public sealed partial class UIReaderService : IDisposable
{
    private enum ScreenContext
    {
        None,
        Title,
        TitleMenu,
        ConfigSystem,
    }

    private readonly IAddonLifecycle _addonLifecycle;
    private readonly IGameGui        _gameGui;
    private readonly TolkService     _tolk;
    private readonly IPluginLog      _log;
    private readonly GameDescriptionService _descriptions;
    private readonly IObjectTable    _objectTable;
    private readonly InventoryService _inventory;
    private readonly GearInfoService _gearInfo;
    private readonly BestiaryService _bestiary;
    private readonly HuntingLogService _huntingLog;
    private readonly GatherLogService _gatherLog;
    private readonly MessageHistoryService _history;
    private readonly Configuration   _config;
    private readonly IDataManager    _data;
    private readonly TooltipService  _tooltips;
    // Synthesis planner (CraftActionSimulator): rows named from the agent.
    private readonly CraftPlannerHandler _craftPlanner;
    // Owns the loot roll state; asked for the row text of the NeedGreed list.
    private readonly LootRollService _lootRolls;

    /// <summary>Which item a slot under the cursor REALLY holds - looked up by
    /// container and slot number instead of by the icon drawn on it. See
    /// ItemSlotService for why the icon cannot answer that.</summary>
    private readonly ItemSlotService _itemSlots;

    /// <summary>Sagt die FORM einer Wirkflaeche in Worten - das Einzige am
    /// Aktions-Tooltip, das das Spiel ausschliesslich zeichnet.</summary>
    private readonly ActionShapeService _actionShape;
    private readonly AozNotebookService _aozNotebook;
    private readonly XbmNotebookService _xbmNotebook;

    /// <summary>
    /// Der Leser des Blaumagie-Zauberbuchs. Oeffentlich, damit die Debug-Sonde
    /// dieselbe Instanz benutzt - sie haelt die Sheet-Tabellen, und ein zweiter
    /// Aufbau waere nur doppelte Arbeit.
    /// </summary>
    public AozNotebookService AozNotebook => _aozNotebook;

    /// <summary>Nennt die Einheit zu der nackten Preiszahl einer Tausch-Zeile.</summary>
    private readonly SpecialShopService _specialShops;

    /// <summary>Charaktererstellung, Schritt Aussehen. Der globale Fokus-Leser
    /// reicht ihm an genau EINER Stelle den Text durch, den er sonst sprechen
    /// wuerde - siehe CharaMakeReader.DescribeFocus.</summary>
    private readonly CharaMakeReader _charaMake;
    private readonly List<string>    _titleMenuItems = [];

    // Debug probe (/acc mountprobe): one-shot scan of the mount guide grid.
    // Icon id -> mount name lookup, built once from the Mount sheet and cached.
    private Dictionary<uint, string>? _mountByIcon;
    // Icon id -> minion name, built once from the Companion sheet and cached.
    // The minion guide has no name nodes at all, so this is the only way to say
    // what a tile holds (see TryReadMinionNoteBookFocusRow).
    private Dictionary<uint, string>? _companionByIcon;

#if DEBUG
    // Debug-only auto-probe (ConfigProbeTick): logs each focused element in a
    // Config* addon (id/type/component/checked/text/tooltip) so the full menu
    // structure can be mapped from one navigation sweep. Compiled out of release.
    private string _lastConfigProbeLine = string.Empty;
#endif

    // SelectYesno: labels are read fresh from the dialog buttons on open -
    // the addon is reused with different labels (Ok/Abbrechen, Ja/Nein, ...
    // dump 2026-07-09 21:32 showed Ok/Abbrechen for "Neuen Charakter erschaffen?").
    private string _lastYesNoText  = string.Empty;
    private string _ynConfirmLabel = "Ja";
    private string _ynCancelLabel  = "Nein";

    // Men�-Stack: (AddonName, zuletzt gesehener SelectedItemIndex)
    // Oberstes Element = aktuell aktives Men�
    private readonly Stack<(string Name, int Index)> _menuStack = new();

    // Fallback f�r Nicht-Listen-Addons (ReceiveEvent)
    // Dedup PRO Addon: In der Charaktererstellung sind mehrere Addons gleichzeitig
    // sichtbar (CMFSlider, CMFIcon* usw.). Mit einem globalen Zustand ueberschreiben
    // sie sich gegenseitig und jede Ansage feuert jeden Frame erneut (Log 20:33).
    private readonly Dictionary<string, (uint Key, string Text)> _lastFocusByAddon = [];

    // _TitleMenu: zuletzt angesagter Button-Text
    private string _lastTitleMenuText = string.Empty;
    private string _lastRewardLog     = string.Empty;
    private int _lastTitleMenuIndex = -1;
    // _TitleMenu opened before IsReady: the opening line waits for the first ready update.
    private bool _titleMenuOpenPending;
    // Gesetzt bei InputReceived � Dump wird im n�chsten PostUpdate ausgef�hrt,
    // NACHDEM das Spiel intern den Fokus verschoben hat (nicht davor).
    private bool _dumpOnNextTitleMenuUpdate;
    private ScreenContext _activeScreenContext = ScreenContext.None;

    // ConfigSystem state
    private bool   _csPendingSave;
    private bool   _dumpOnNextConfigSystemUpdate;
    private int    _csLastTabIndex    = -1;
    private string _csLastTabText     = string.Empty;
    private readonly List<(uint NodeId, string Label)> _csTabs = [];

    // Opening is ONE sentence, built in two steps (see OnConfigSystemOpen):
    // the first recognised page says "Systemeinstellungen. <page>.", and the
    // first tab position after it queues behind instead of cutting it off.
    private bool _csOpenPending;
    private bool _csQueueNextTabFocus;

    // Enter on a tab: remember WHICH tab we clicked so the page-change
    // announcement can state a truthful position ("Tab X von 8") - the
    // child-4 detection reported "Tab 8 von 8" on page 1 (log 2026-07-16
    // 16:32:06), so its index must not be spoken unconfirmed.
    private int  _csExpectedTabIdx = -1;
    private long _csTabActivatedAt;

    // [CS-NUM] probe: last snapshot of ConfigSystemNumberArray (25 ints,
    // only [0]=FPS is mapped upstream) - a changing slot on tab switch
    // would be a clean data source for the active tab index.
    private readonly int[] _csNumSnapshot = new int[25];
    private bool _csNumSnapshotValid;


    // Performance-Cache: Addons ohne AtkComponentList nicht erneut suchen
    private readonly HashSet<string> _noListCache = [];

    // List probe state: which index field actually follows the keyboard?
    // SelectedItemIndex demonstrably did NOT move for Journal/SystemMenu
    // (log 2026-07-11 09:44/09:45: menus opened, zero index changes while
    // the user navigated). AtkComponentList carries several candidates
    // (ilspycmd 2026-07-11): SelectedItemIndex@308, HeldItemIndex@312,
    // HoveredItemIndex@316, HoveredItemIndex2@344, HoveredItemIndex3@352
    // plus ListItem.IsHighlighted per renderer slot. We track them ALL and
    // announce whichever moves - the [ListProbe] log lines pin the real one.
    private readonly Dictionary<string, (int Sel, int Hov, int Hov2, int Hov3, int Held, string Hl)> _listIndexState = [];

    // Last announced list row per addon (dedup for the probe-driven announce)
    private readonly Dictionary<string, string> _lastListAnnounce = [];

    // Debug-Probe: Vorherige Node-Flags pro FocusTrack-Addon (addonName ? nodeKey ? flags)
    private readonly Dictionary<string, Dictionary<uint, ushort>> _focusTrackFlags = [];

    // Addons mit eigenem PostSetup-Handler � Universal-OnOpen �berspringt diese
    private static readonly HashSet<string> SpecialSetupAddons =
    [
        "SelectOk",
        "Talk", "TalkSubtitle", "SelectYesno", "SelectString", "SelectIconString",
        "_TextError", "_WideText", "_BattleTalk", "_LocationTitle",
        "LevelUpAnnouncement", "ContentsTutorial", "_ScreenText",
        "ConfigPadCalibration",
        "Title",
        "_TitleMenu",
        "ConfigSystem",
        "TitleDCWorldMap",    // Datenzentrum-Auswahl: eigener Handler
        "TitleDCWorldMapBg",  // nur Hintergrund, nichts anzusagen
        "Gathering",          // Sammel-Fenster: eigener Handler (OnGatheringUpdate)
        "BeginnersMansionProblem", // Anfänger-Arena: eigener Handler (OnBeginnersArenaUpdate)
        "Bank",               // Gil-Depot beim Gehilfen: eigener Handler (OnBankUpdate)
        "RecipeNote",         // Handwerker-Notizbuch: eigener Handler (OnRecipeNoteUpdate)
        // Synthese-Planer: eigener Handler (CraftPlannerHandler). Der allgemeine
        // Weg sagte beim Oeffnen "Fortschritt +6, ..., 8 Eintraege" - die erste
        // Zeile ohne den Namen der Aktion (Log 2026-10-07 20:10:46).
        CraftPlannerHandler.AddonName,
        "HowTo",              // Tutorial-Text: eigener Handler (OnHowToUpdate)
        // Zauberbuch der Blaumagie: eigener Handler (OnAozNotebookUpdate). Der
        // allgemeine Weg suchte hier eine Liste, die es nicht gibt - das Fenster
        // fuehrt ein Kachelraster - und meldete "Liste noch leer", dann "Liste
        // bleibt leer" (Log 2026-09-02 07:11:04 und 07:11:05). Angesagt wurde
        // dabei nur der Fenstertitel.
        "AOZNotebook",
        // Bestienbuch-Detail: Oeffnung sagte nur „SEITE AN SEITE“ (Log 2026-09-25).
        // Raster bleibt in OnAnyAddonOpen (Titel einmal); Kacheln = GlobalFocus.
        "XBMMonsterBookDetail",
        // Mitstreiter (Begleit-Chocobo): eigener Handler (OnBuddyUpdate). Der
        // generische Pfad sagte nur den Titel und scrapte nacktes "Rang:" ohne
        // Wert/Name (STATUS + Dump/Log 2026-09-10). Timer-Knoten (Zeit) wuerde
        // sonst jede Sekunde den Scanner anstossen.
        "Buddy",
        // Kind-Fenster Kunststücke / Kommandos: Öffnung sagt der Parent-Reiter;
        // Skills per Fokus-Tooltip (kein ReadAllTexts).
        "BuddySkill",
        "BuddyAction",
        // Rang der staatlichen Gesellschaft (Profil → Gesellschaftsknopf).
        // Generischer Pfad sprach nur den Titel; Ränge liegen in Comp(1007)
        // und wurden nicht mitgelesen, Fokus sprang auf „Schließen“
        // (Dump/Log 2026-09-20 GrandCompanyRank).
        "GrandCompanyRank",
        "PerformanceMode",
        // Mini-Glueckskaktor: generischer Open scrapte Auszahlungstabelle
        // ("MGP. Summe. Auszahlung…") statt Titel+Hinweis (Log 2026-09-26).
        "LotteryDaily",
        // Spielerhandel: die Gegenstaende stehen nicht im Text (Dump 2026-10-08).
        // OnTradeUpdate liest InventoryManager. Der generische Scanner sagte
        // sonst nur Titel, Knoepfe und "Ok".
        "Trade",
    ];

    // Inhalt der Reiter im Charakterfenster (Attribute, Profil, Klassen/Jobs):
    // eigene Addons unter "Character", es existiert nur der offene Reiter
    // (/acc dump der anderen: "nicht offen", Log 2026-10-06). Muss VOR
    // SpecialUpdateAddons stehen - statische Felder werden in Textreihenfolge
    // initialisiert, und die Liste dort uebernimmt diese Eintraege.
    private static readonly HashSet<string> CharacterTabAddons =
    [
        "CharacterStatus",
        "CharacterProfile",
        "CharacterClass",
    ];

    // Addons, bei denen Universal-Update/ReceiveEvent nicht l�uft
    private static readonly HashSet<string> SpecialUpdateAddons =
    [
        "SelectOk",
        "Talk", "TalkSubtitle", "SelectYesno",
        "_TextError", "_WideText", "_BattleTalk", "_LocationTitle",
        "LevelUpAnnouncement", "ContentsTutorial", "_ScreenText",
        "ConfigPadCalibration",
        // Tutorial mit Bild (Anfaenger-Arena): eigener Handler
        // (OnEventTutorialUpdate). Der allgemeine Scanner sprach hier ZWEI
        // Texte kurz hintereinander unterbrechend - erst den langen Fliesstext,
        // dann die Zwischenzeile - und schnitt sich damit selbst ab. Im Log vom
        // 2026-09-02, 20:20:02.131 und .132, steht genau das: der Erklaerungstext
        // bricht mitten im Wort ab ("...errei..."), 1 ms spaeter kommt
        // "So funktioniert's (1/2)". Der eigene Handler baut EINEN Satz daraus,
        // in der richtigen Reihenfolge und mit dem Thema davor.
        // NUR hier eingetragen, NICHT in SpecialSetupAddons: der Stack-Eintrag
        // beim Oeffnen bleibt damit erhalten, und mit ihm alles, was daran
        // haengt.
        "EventTutorial",
        "LobbyScreenText",    // fires TimerTick every frame � no useful navigation
        "ConfigSystem",       // eigene Handler + FocusTrack
        "TitleDCWorldMap",    // TimelineActiveLabelChanged feuert alle 300ms � eigener Handler
        "TitleDCWorldMapBg",  // nur Hintergrund
        // Charaktererstellung Volk/Geschlecht: eigene Handler. Der generische
        // Update-Pfad fand hier per Collision-Heuristik dauernd den "Zurueck"-
        // Button (Key=19004) und ueberdeckte die Volk-Ansage (Log 22:17).
        "_CharaMakeRaceGender",
        // Volksstamm: eigene Handler, gleiche Struktur wie RaceGender.
        "_CharaMakeTribe",
        // Namenstag: eigener Handler. Generischer FindFocusedText klebt auf dem
        // Zurueck-Button (Key=40004 = Node 40, Kind 4) und ueberschreibt die
        // Tag-Ansage; Scan sprach danach zwar "N. Sonne im … Lichtmond", aber
        // davor jedes Mal "Zurueck" (Dump+Log 2026-09-19 15:56/_CharaMakeBirthDay).
        "_CharaMakeBirthDay",
        // Beschreibungs-Pane: der generische Scanner sprach den Text mit
        // SpeakInterrupt und schnitt damit die Volk-Ansage ab (Log 2026-07-17
        // 16:56); OnCharaMakeHelpUpdate liest ihn dediziert NACH dem Namen.
        "_CharaMakeHelp",
        // Kommentar-Textfeld beim Aussehen-Speichern: der Scanner wuerde
        // Zaehler ("1/40") und Inhalt bei JEDEM Tastendruck unterbrechend
        // sprechen - das dedizierte Tipp-Echo (OnCharaMakeInputUpdate)
        // uebernimmt. Oeffnungs-Ansage kommt weiter aus OnAnyAddonOpen.
        "CharaMakeDataInputString",
        // Sammel-Fenster: eigener Handler liest die Item-Liste (OnGatheringUpdate);
        // der generische Update-Pfad wuerde die Item-Link-Namen als Rohtext lesen.
        "Gathering",
        // Anfaenger-Arena Uebungsauswahl: eigener Handler (OnBeginnersArenaUpdate);
        // der Text-Scanner wuerde die vielen Buttons/Texte spammen.
        "BeginnersMansionProblem",
        // Dungeon-Beitritts-Anfrage: der Text-Scanner las den Countdown (id=60)
        // JEDE Sekunde vor ("0:44", "0:43"...); der eigene Handler
        // (OnContentsFinderConfirmUpdate, eigener Listener) sagt ihn alle 10 s
        // an. Oeffnungs-Ansage (Dungeon-Name) bleibt (kommt aus OnAnyAddonOpen).
        "ContentsFinderConfirm",
        // Einstellungen der Inhaltssuche: JEDER Fokuswechsel loeste hier VIER
        // unterbrechende Ansagen innerhalb von 2 ms aus, von denen nur die
        // letzte zu hoeren war (Log 2026-08-19 18:34:18) - Name, dann der
        // Fenstertitel "INHALTSSUCHE", dann der lange Hilfetext, dann derselbe
        // Name noch einmal. Der Titel kam vom generischen Fokus-Leser: das
        // Kollisionsfeld ueber dem GANZEN Fenster (Knoten 31, Kind 13, 880x440)
        // traegt das Fokus-Bit, also fand FindFocusedText den Fensterrahmen
        // statt des Bedienelements (Key=31013 in jeder einzelnen Zeile). Name
        // und Hilfetext doppelte danach der Text-Scanner aus dem rechten Feld.
        // Der globale Fokus-Leser (UpdateGlobalFocus) sagt jede Zeile weiterhin
        // an - jetzt einmal, mit Zustand (TryReadContentsFinderSettingRow).
        "ContentsFinderSetting",
        // Gil-Depot (Gil beim Gehilfen anvertrauen/entnehmen): der generische
        // Scanner las beim Oeffnen alle Texte als eine Wortkette (Labels von
        // Werten getrennt) und gab beim Tippen des Betrags kein Echo. Der eigene
        // Leser (OnBankUpdate) baut einen sauberen Satz. Der globale Fokus-Leser
        // (UpdateGlobalFocus, laeuft unabhaengig) sagt weiter die Knoepfe
        // (Ausfuehren/Abbrechen) beim Durchtabben an.
        "Bank",
        // Handwerker-Notizbuch: der generische Pfad sprach beim Oeffnen und
        // Blaettern ausschliesslich Rauschen (Log 2026-08-08 09:52: "NEU" aus
        // einem unsichtbaren Marker-Node, "Menue, 1 Eintraege" von der falschen
        // Liste, "0/40" vom Suchfeld) und nie Klasse, Rezept oder Werte. Der
        // eigene Leser (OnRecipeNoteUpdate) uebernimmt beides.
        "RecipeNote",
        // Synthese-Planer: eigener Leser (CraftPlannerHandler).
        CraftPlannerHandler.AddonName,
        // Tutorial-Text: der generische Pfad sprach beim Oeffnen nur die
        // Fussnote (id=14, "* Tutorial-Fenster unter Charakterkonfiguration
        // ...") und beim Blaettern gar nichts, weil der Fokus auf leeren
        // Knoten sitzt (Log 2026-08-13 21:45). OnHowToUpdate liest
        // Ueberschrift, Seite und Text. Die THEMENLISTE "HowToList" ist NICHT
        // betroffen und bleibt im generischen Pfad - die funktioniert.
        "HowTo",
        // Mitstreiter: siehe SpecialSetupAddons. Update/ReceiveEvent wuerden
        // den Countdown (Dump id=29 Text "24:23") und Label-Splitter ansagen.
        "Buddy",
        // Kunststücke / Kommando-Ring: Fokus sagt Skills per Tooltip-Action
        // (TryReadBuddySkillFocusRow). Generischer Scanner scrapte "Kunststücke"
        // und STUFE-Zeilen ohne Skillnamen (Log 2026-09-10).
        "BuddySkill",
        "BuddyAction",
        // Rangfenster: eigener Handler (OnGrandCompanyRankUpdate). Generischer
        // Scanner + Fokus auf „Schließen“ deckten Inhalt zu (Dump 2026-09-20).
        "GrandCompanyRank",
        "PerformanceMode",
        // Bestienbuch: generischer Update/Receive spamte im Wechsel „BESTIENBUCH“
        // (FindFocusedText Key=52012 = Rahmen) und nacktes „Nr. 1“ (Event-Target
        // ohne Enrich) — MouseOut→Titel, MouseOver→Kachel, ~8 ms Takt
        // (Log 2026-09-25 11:12:14). Kacheln liest UpdateGlobalFocus +
        // TryReadXbmNotebookFocusRow (einmal „Nr. 1, Cu Sith.“ korrekt).
        XbmNotebookService.AddonName,
        // Detail-Kind: nur „SEITE AN SEITE“; User will Namen im Raster, nicht hier.
        "XBMMonsterBookDetail",
        // Charakterfenster-Reiter (CharacterTabAddons): FindFocusedText prueft 0x100, laut ClientStructs
        // NodeFlags ist das HasCollision, nicht Fokus - und alle Eintraege tragen
        // es gleich (Dump 2026-10-06 CharacterStatus: 22 Kollisionsknoten, alle
        // F=0x2733). Ergebnis war immer der erste Eintrag, unterbrechend:
        // „Frömmigkeit“, „Bruderschaft der Morgenviper“, und in CharacterClass
        // „Fischer“ direkt nach dem echten „Druide“ (Log 2026-10-06 06:28:30).
        // UpdateGlobalFocus traf im selben Log jeden Schritt richtig (Stärke,
        // Geschick, Willenskraft, ...) und liest die Reiter allein.
        .. CharacterTabAddons,
    ];

    // HUD-Anzeigen, deren Text/Fokus sich im normalen Spiel laufend aendert -
    // weder Scanner-Ansagen noch Fokus-Ansagen, kein PushMenu. Alle Eintraege
    // sind [Scan]-log-bewiesene Spam-Quellen (2026-07-11 10:14 + 10:35-10:40):
    // _NaviMap/_DTR (Koordinaten, Serveruhr, vnavmesh-Status), NamePlate
    // (Fokus wechselte alle 2s zwischen NPCs), _TargetInfo* (doppelt die
    // [Nav]-Zielansage), ChatLog* (jede Chat-Zeile), _MiniTalk (Sprechblasen),
    // _ParameterWidget/_Exp (HP/MP/XP-Ticks), _GetAction (Skill-Popup),
    // JournalDetail (unsichtbare Buttons "Entfernen/Neuer Versuch/Karte";
    // Quest-Text liest Strg+F10 dediziert), _CharaSelectTitle (Hinweistext).
    // Chat-Vorlesen kommt spaeter sauber via IChatGui-Event, nicht UI-Scraping.
    private static readonly HashSet<string> HudNoiseAddons =
    [
        "_NaviMap", "_DTR", "NamePlate", "_MiniTalk",
        "_TargetInfo", "_TargetInfoMainTarget", "_TargetInfoBuffDebuff",
        "ChatLog", "ChatLogPanel_0", "ChatLogPanel_1", "ChatLogPanel_2", "ChatLogPanel_3",
        "_ParameterWidget", "_Exp", "_GetAction", "_CharaSelectTitle",
        // Quest windows: muted in the generic path, read by the dedicated
        // OnQuestWindowUpdate handler instead (canvas text, correct timing).
        "JournalDetail", "JournalAccept", "JournalResult",
        // _CharaSelectReturn traegt nur den "Beenden"-Knopf; beim Neuaufbau der
        // Lobby-Fenster (Login-Dialog auf/zu) meldete der Fokus-Leser ihn jedes
        // Mal ungefragt (Log 2026-07-13 00:58). Gezielte Navigation dorthin sagt
        // weiterhin der globale FocusedNode-Leser an.
        "_CharaSelectReturn",
        // ItemDetail/Tooltip (Log 2026-07-19, 11:43): der Gegenstands-Tooltip
        // traegt 7-8 Text-Nodes (Verkaufswert, Haendlerpreis, Farbe, Slot,
        // Besitz, Name, Bedienhinweis). Der generische Scanner sprach jeden
        // EINZELN mit SpeakInterrupt - jede Ansage schnitt die vorherige ab, und
        // hoerbar blieb nur die LETZTE: "Strg HQ-Gegenstandsbeschreibung
        // anzeigen　Alt Beschreibung ausblenden". Die richtige Ansage
        // ("Hanf-Arbeitshandschuhe, Stufe 6, tragbar") entsteht im Fokus-Pfad
        // und wurde dadurch uebertoent - der Gegenstand war also nicht nur
        // verrauscht, sondern faktisch nicht ansagbar.
        // Details gibt es jetzt gesammelt auf Abruf (TryReadItemDetail, Strg+F10).
        "ItemDetail", "Tooltip",
        // ItemDetailCompare - DASSELBE MUSTER, in-game bestaetigt (Log 2026-08-30
        // 19:48:54): das Vergleichsfenster feuert bei jedem Druck auf Strg ein
        // PostRefresh (Strg schaltet auf die HQ-Werte um), und der generische
        // Scanner sprach dann seine geaenderten Text-Knoten EINZELN:
        //   'Sells for 18 gil' / 'Shop Selling Price (NQ): 1,282' / '(+14)' /
        //   'Fingerless Goatskin Gloves'
        // Jede Ansage schnitt die vorherige ab, hoerbar blieb nur die LETZTE - der
        // Gegenstandsname, immer wieder, bei jedem Tastendruck (Meldung des Users).
        // Kein Informationsverlust durch die Sperre: die uebertoenten Zeilen waren
        // ohnehin unhoerbar, und den Inhalt sagt ItemCompareService gesammelt auf
        // Strg+Umschalt+F12 an - genau die Loesung, die V5.14 fuer ItemDetail fand.
        "ItemDetailCompare",
        // LoadingTips: one text node only, and it held the same
        // "Nach Mindeststufe sortieren" at every login 2026-10-05..10 (11 of 11,
        // dalamud(.old).log; dump 2026-10-10 13:24: Vis=False, Nodes=3). The game
        // never changed that text and never showed the window afterwards. It is
        // reported visible for a moment at PostSetup, like the rest of the HUD,
        // but is set up 3-4 ms BEFORE "Hud" starts the login quiet (OnHudPreSetup),
        // so it was spoken at every login. Earlier markers (FadeBack/NowLoading)
        // also fire on logout to the title screen and would mute the title menu.
        "LoadingTips",
        // ActionDetail — DASSELBE MUSTER (Log 2026-09-14 09:05–09:06, Kommandoliste
        // Eigenschaften): bei jedem Skill-/Trait-Fokus sprach der Scanner
        // Job-Kuerzel, "St. N", Beschreibung und Name EINZELN mit SpeakInterrupt;
        // hoerbar blieb nur die letzte Zeile. Name+Stufe kommen aus dem Fokus-Pfad
        // (Tooltip-Action oder ActionDetail-Panel-Fallback), die Beschreibung per
        // Dwell — siehe TryReadActionMenuFocusRow / HandleActionMenuDwell.
        "ActionDetail",
        // _CharaSelectDetail / _CharaSelectInfo — DASSELBE MUSTER (Log 2026-09-14
        // 16:30, Charakterauswahl): bei jedem Listenwechsel sprach der Scanner
        // Ort, Job, Gottheit, Geburtstag, Clan, Volk und den Namen EINZELN mit
        // SpeakInterrupt (~20 ms), dazu Fokus "Job St. N, Charakterklasse";
        // hoerbar blieb oft nur die letzte Zeile. Eine Ansage kommt aus der
        // List-Navigation (_CharaSelectListMenu): Name + Job/Stufe + Ort —
        // siehe BeginCharaSelectAnnounce / TickCharaSelectAnnounce.
        "_CharaSelectDetail", "_CharaSelectInfo",
        // _TitleRevision: Versionszeile unten im Titelbildschirm. Das Spiel fuellt
        // sie erst nach dem Aufbau, der Scanner sprach sie als "Aenderung" mit
        // SpeakInterrupt und schnitt die Hauptmenue-Ansage ab (Log 2026-10-10
        // 14:45:27.167). User-Wahl 2026-10-10: stumm.
        "_TitleRevision",
    ];

    // Seit V4.60/61 im Log dokumentierte, aber noch nicht gefixte Spam-Quellen
    // (STATUS.md Zeilen 96-100), jetzt per V4.62 ueber Configuration.cs
    // abschaltbar statt hart in HudNoiseAddons: _StatusCustom0 (Buff-Leiste)
    // traegt ausschliesslich den Sprint-Countdown als Text-Node ("20s".."1s"
    // im Sekundentakt) - keine Statuseffekt-NAMEN (die kommen nur per
    // Maus-Tooltip, nicht als Node-Text), Vollsperre verliert also keine
    // Information. _FlyText traegt Kampf-Popups ("+Sprint", "700", "(+100 %)"),
    // die CombatService bereits sinnvoll aufbereitet ansagt (HP-Schwellen,
    // Cast-Ansagen) - reine Duplikate ohne eigenen Wert.
    private static readonly HashSet<string> StatusBarSpamAddons = ["_StatusCustom0"];
    // _PopUpText is a separate source: the local log records this scanner
    // speaking '+ Rampart', '+ Raptor Form' and, after the chat fix, '+ Jog'.
    private static readonly HashSet<string> FlyTextSpamAddons = ["_FlyText", "_PopUpText"];

    // Cast bars must never bypass CombatService's caster/target checks through
    // generic UI speech. The 6.08.64 log still has CastBarEnemy saying
    // 'Interrupted!' via OnAnyAddonUpdate, independently of the chat filters.
    // _CastBar also carries the player's per-frame teleport countdown.
    private static readonly HashSet<string> CastHudAddons =
        ["_CastBar", "CastBarEnemy", "_TargetInfoCastBar"];

    private bool IsSuppressedCombatHud(string name) =>
        CastHudAddons.Contains(name)
        || (_config.SuppressFlyTextSpam && FlyTextSpamAddons.Contains(name));

    /// <summary>
    /// Wie HudNoiseAddons, aber fuer per Configuration.cs abschaltbare
    /// Spam-Quellen (Default: unterdrueckt, siehe SuppressStatusBarSpam /
    /// SuppressFlyTextSpam).
    /// </summary>
    private bool IsSuppressedAddon(string name) =>
        IsOwnedByArmouryClassList(name)
        || IsOwnedByInventoryList(name)
        || HudNoiseAddons.Contains(name)
        || (_config.SuppressStatusBarSpam && StatusBarSpamAddons.Contains(name))
        || IsSuppressedCombatHud(name)
        || IsSuppressedCharaMakeCity(name)
        || IsSuppressedCharaSelect(name);

    // ArmouryListService owns the Armoury Chest while its class list is on.
    // Off, the window is read like any other again (focus reader, category
    // buttons, the category title in OnArmouryBoardUpdate).
    private bool IsOwnedByArmouryClassList(string name) =>
        name == "ArmouryBoard" && _config.ArmouryClassList;

    // InventoryListService owns the bag window and its grids while its
    // category list is on. Off, the bag grid is read by the focus reader again.
    private bool IsOwnedByInventoryList(string name) =>
        _config.InventoryCategoryList && InventoryListService.FocusAddons.Contains(name);

    // The city pane changes alongside class selection and must not interrupt
    // the selected class. Outside that step its normal reading remains available.
    private bool IsSuppressedCharaMakeCity(string name) =>
        name == "_CharaMakeCity" && IsAddonVisible("_CharaMakeClassSelector");

    // Listenlose Addons, bei denen wir per PostUpdate den Fokus tracken
    private static readonly HashSet<string> FocusTrackAddons =
    [
        "_TitleMenu",
        "ConfigSystem",
    ];

    private static readonly string[] SelectStringAddons = ["SelectString", "SelectIconString"];

    // ContentsTutorial is NOT here anymore: OnNotification read only its first
    // text (the empty id=4 / the title), never the body. It now has its own
    // reader (OnContentsTutorialUpdate) that speaks heading + body + close hint.
    private static readonly string[] NotificationAddons =
    [
        "_TextError", "_WideText", "_BattleTalk", "_LocationTitle",
        "LevelUpAnnouncement", "_ScreenText",
    ];

    private static readonly HashSet<string> YesNoLabels =
        ["Ja", "Nein", "Yes", "No", "??", "???", "Oui", "Non"];

    /// <summary>
    /// [Tiefes Gewoelbe] Das Fenster "Charakterinfo", oder null, solange es nicht gesetzt ist.
    /// Eine Property statt eines Konstruktor-Arguments, damit die Signatur dieser Datei
    /// unveraendert bleibt; ohne sie verhaelt sich der Leser exakt wie zuvor.
    /// </summary>
    public DeepDungeonPanel? DeepDungeonPanel { get; set; }

    /// <summary>
    /// Cursor over the character profile tab, or null while not set. Supplies
    /// the full line for the tab's two buttons to the focus reader.
    /// </summary>
    public CharacterProfileHandler? CharacterProfile { get; set; }

    /// <summary>
    /// [Tiefes Gewoelbe] Die Ebene, damit die geoeffneten Truhen eines Laufs neben die
    /// Truhen-Zaehlung des Ergebnisschirms ins Log geschrieben werden koennen. Property
    /// aus demselben Grund wie oben.
    /// </summary>
    public DeepDungeonFloor? DeepDungeonFloor { get; set; }

    // Plugin.cs pr�ft dies, um Navigationstasten nur bei aktivem Men� zu verarbeiten
    public unsafe bool HasActiveMenu
    {
        get
        {
            // The stack keeps older window names after some transitions. Only
            // windows that still exist and are visible may claim navigation keys.
            foreach (var (name, _) in _menuStack)
            {
                var menu = _gameGui.GetAddonByName(name);
                if (!menu.IsNull && ((AtkUnitBase*)(nint)menu)->IsVisible) return true;
            }
            var t = _gameGui.GetAddonByName("Talk");
            if (!t.IsNull && ((AtkUnitBase*)(nint)t)->IsVisible) return true;
            var y = _gameGui.GetAddonByName("SelectYesno");
            if (!y.IsNull && ((AtkUnitBase*)(nint)y)->IsVisible) return true;
            return false;
        }
    }

    /// <summary>
    /// True when a visible interactive addon currently has UI focus.
    /// Target HUD elements may receive focus while a player is selected, but
    /// must not prevent Numpad0 from opening that player's context menu.
    /// Shops, inventory and dialogs still own the game's Confirm key.
    /// </summary>
    public unsafe string? BlockingFocusedAddonForPlayerMenu()
        => BlockingFocusedAddon((AtkUnitManager*)RaptureAtkUnitManager.Instance());

    internal static unsafe string? BlockingFocusedAddon(AtkUnitManager* mgr)
    {
        if (mgr == null) return null;
        // FocusedUnitsList can also retain background windows. In the player's
        // log it was [PlayGuide, AchievementInfo, ArmouryBoard], although the
        // keyboard cursor was in ArmouryBoard. The native active addon wins.
        var focused = mgr->FocusedAddon;
        if (focused != null && focused->IsVisible)
            return IsPlayerMenuHud(focused->NameString) ? null : focused->NameString;
        for (var i = 0; i < mgr->FocusedUnitsList.Count && i < 256; i++)
        {
            var a = mgr->FocusedUnitsList.Entries[i].Value;
            if (a == null || !a->IsVisible) continue;
            if (IsPlayerMenuHud(a->NameString)) continue;
            return a->NameString;
        }
        return null;
    }

    private static bool IsPlayerMenuHud(string name) => name is
        "_TargetInfo" or "_TargetInfoMainTarget" or "_TargetInfoBuffDebuff" or "_PartyList" or "NamePlate";

    /// <summary>
    /// Logs why Escape might not open System Menu: spoken menu, YesNo, focus.
    /// Called once per Escape edge from Plugin; does not speak.
    /// </summary>
    public unsafe void LogEscapeProbe(bool spokenMenuOpen)
    {
        var ynVis = false;
        var ynPtr = _gameGui.GetAddonByName("SelectYesno");
        if (!ynPtr.IsNull)
            ynVis = ((AtkUnitBase*)(nint)ynPtr)->IsVisible;

        var focused = new List<string>();
        var mgr = RaptureAtkUnitManager.Instance();
        if (mgr != null)
        {
            for (var i = 0; i < mgr->FocusedUnitsList.Count && i < 256; i++)
            {
                var a = mgr->FocusedUnitsList.Entries[i].Value;
                if (a == null) continue;
                focused.Add($"{a->NameString}(vis={a->IsVisible})");
            }
        }

        _log.Info(
            $"[EscapeProbe] spokenMenu={spokenMenuOpen} hasActiveMenu={HasActiveMenu} " +
            $"selectYesnoVisible={ynVis} menuStack={_menuStack.Count} " +
            $"focused=[{string.Join(", ", focused)}]");
    }

    public UIReaderService(IAddonLifecycle addonLifecycle, IGameGui gameGui, TolkService tolk, IPluginLog log, IObjectTable objectTable, InventoryService inventory, GearInfoService gearInfo, BestiaryService bestiary, HuntingLogService huntingLog, MessageHistoryService history, Configuration config, IDataManager data, TooltipService tooltips, CharaMakeReader charaMake, LootRollService lootRolls, ItemSlotService itemSlots, GatherLogService gatherLog, GameDescriptionService descriptions)
    {
        _lootRolls      = lootRolls;
        _itemSlots      = itemSlots;
        _tooltips       = tooltips;
        _charaMake      = charaMake;
        _addonLifecycle = addonLifecycle;
        _gameGui        = gameGui;
        _tolk           = tolk;
        _log            = log;
        _descriptions   = descriptions;
        _objectTable    = objectTable;
        _inventory      = inventory;
        _gearInfo       = gearInfo;
        _bestiary       = bestiary;
        _huntingLog     = huntingLog;
        _gatherLog      = gatherLog;
        _history        = history;
        _config         = config;
        _data           = data;
        _actionShape    = new ActionShapeService(data, log);
        _aozNotebook    = new AozNotebookService(gameGui, data, log, descriptions);
        _xbmNotebook    = new XbmNotebookService(data, log);
        _gcRanks        = new GrandCompanyRankText(data, log);
        _dutySettings   = new ContentsFinderSettingText(log);
        _specialShops   = new SpecialShopService(data, log);
        _craftPlanner   = new CraftPlannerHandler(data, tolk, log);
        RegisterHooks();
    }

    private void RegisterHooks()
    {
        // -- Universal: alle Addons --------------------------------
        _addonLifecycle.RegisterListener(AddonEvent.PostSetup,        OnAnyAddonOpen);
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate,       OnAnyAddonUpdate);
        _addonLifecycle.RegisterListener(AddonEvent.PostReceiveEvent, OnAnyAddonReceive);
        _addonLifecycle.RegisterListener(AddonEvent.PreFinalize,      OnAnyAddonClose);
        _addonLifecycle.RegisterListener(AddonEvent.PreSetup,   "Hud", OnHudPreSetup);

        // -- Talk / TalkSubtitle (NPC-Dialoge, Untertitel) ---------
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "Talk", OnTalkUpdate);
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "TalkSubtitle", OnTalkUpdate);
        // Battle dialogue balloon: NPC/instructor callouts during duties and the
        // combat-training arena ("Erledigt zuerst ...", "Das ist der falsche
        // Gegner!"). Same reader; speaker node id 4, line id 6 (log 2026-07-26).
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "_BattleTalk", OnTalkUpdate);

        // -- Gathering (Sammel-Fenster: Erz abbauen / Holz faellen) -----
        // The item rows are populated a few frames after PostSetup, so read on
        // PostUpdate once per open (visibility resets the flag, like Talk). The
        // addon is in SpecialSetup/SpecialUpdateAddons so the generic reader
        // stays out and never scrapes the item-link node names as raw junk.
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "Gathering", OnGatheringUpdate);

        // -- ContentsTutorial ("Inhaltsführer": Freischaltungs-/Tutorial-Popup) --
        // Body text appears a few frames after PostSetup and changes on page
        // turns, so read on PostUpdate with per-window dedup (like the quest
        // reader). Muted in the generic path via SpecialSetup/UpdateAddons.
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "ContentsTutorial", OnContentsTutorialUpdate);

        // -- HowTo (Tutorial-Fenster zum Thema aus der HowToList) -------
        // Heading, page and body live in plain nodes that the game refills on
        // every page turn, so read on PostUpdate with dedup (like the tutorial
        // popup above). Muted in the generic path via SpecialSetup/UpdateAddons:
        // that path spoke the FOOTNOTE (id=14) on open and nothing afterwards.
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "HowTo", OnHowToUpdate);

        // -- EventTutorial (Tutorial mit Bild, z.B. in der Anfaenger-Arena) ----
        // Auf PostUpdate wie die beiden Tutorial-Fenster darueber: Thema und
        // Text stehen erst ein paar Frames nach dem Oeffnen, und ein
        // Seitenwechsel tauscht sie aus, ohne dass das Fenster neu aufgeht. Der
        // Dedup ueber den fertigen Satz erledigt beides.
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "EventTutorial", OnEventTutorialUpdate);

        // -- Zauberbuch der Blaumagie (AOZNotebook) --------------------
        // Auf PostUpdate statt PostSetup, weil die beiden Zaehler des Fensters
        // ("1/124", "1/24") erst ein paar Frames spaeter gefuellt sind - genau
        // der Grund, aus dem auch das Sammel-Fenster und das Handwerker-
        // Notizbuch hier haengen. Einmal pro Oeffnung, mit Dedup ueber den
        // zuletzt gesagten Text; der Reiterwechsel spricht dadurch von selbst.
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, AozNotebookService.AddonName, OnAozNotebookUpdate);

        // -- Anfänger-Arena (Übungsauswahl "BeginnersMansionProblem") ---
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "BeginnersMansionProblem", OnBeginnersArenaUpdate);

        // -- Dungeon-Beitritts-Anfrage: Countdown alle 10 s ansagen -----
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "ContentsFinderConfirm", OnContentsFinderConfirmUpdate);

        // -- Bank (Gil-Depot beim Gehilfen: anvertrauen / entnehmen) ----
        // Values are set at setup, but the amount changes as the user types, so
        // read on PostUpdate with dedup (like Talk/Gathering). Suppressed in the
        // generic path via SpecialSetup/UpdateAddons.
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "Bank", OnBankUpdate);

        // Player trade. PostUpdate, not PostSetup: the offer fills after the
        // window opens, and a reload must read a trade that is already open.
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "Trade", OnTradeUpdate);
        _addonLifecycle.RegisterListener(AddonEvent.PreFinalize, "Trade", OnTradeClose);

        // Windätherquellen. The list exists, but its visible text is only the
        // locked-card placeholder. Page changes and the missing currents are read
        // here. The generic list summary would say "Menü, 6 Einträge".
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "AetherCurrent", OnAetherCurrentUpdate);
        _addonLifecycle.RegisterListener(AddonEvent.PreFinalize, "AetherCurrent", OnAetherCurrentClose);

        // -- [Tiefes Gewoelbe] Ergebnisschirm --------------------------
        // Der Schirm am Ende eines Laufs zaehlt die entdeckten Truhen nach FARBE. Er
        // wird vollstaendig ins Log geschrieben, weil der allgemeine Text-Scanner ihn
        // nicht melden kann: der protokolliert nur einen Knoten, dessen Text sich nach
        // dem Zwischenspeichern GEAENDERT hat.
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "DeepDungeonResult", OnDeepDungeonResultUpdate);

        // -- SelectYesno ------------------------------------------
        _addonLifecycle.RegisterListener(AddonEvent.PostSetup,        "SelectYesno", OnYesNoOpen);
        _addonLifecycle.RegisterListener(AddonEvent.PreReceiveEvent, "SelectYesno", OnYesNoReceive);
        _addonLifecycle.RegisterListener(AddonEvent.PostSetup, "SelectOk", OnSelectOkUpdate);
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "SelectOk", OnSelectOkUpdate);

        // -- Dialog-Button-Fokus (SelectYesno + JournalResult) -----
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "SelectYesno",   OnDialogButtonProbe);
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "JournalResult", OnDialogButtonProbe);

        // -- Quest-Fenster automatisch vorlesen (Beschreibung/Ziel) -----
        // Content is populated a few frames after PostSetup and changes on page
        // turns, so read on PostUpdate with per-addon dedup.
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "JournalDetail", OnQuestWindowUpdate);
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "JournalAccept", OnQuestWindowUpdate);
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "JournalResult", OnQuestWindowUpdate);

        // -- Bestiarium (Jagdtagebuch, "MonsterNote") -------------------
        // TreeList (Comp CT=TreeList) mit gemischten Zeilen: Rang-Ueberschriften,
        // Monster-Zeilen (Name + Fortschritt "0/3") und Verguetungen. Die
        // Listen-Indizes (Hovered/Selected) bewegen sich hier bei Tastatur-
        // Navigation NICHT (Log 2026-07-12: alle -1), aber der globale FocusedNode
        // wandert. Deshalb dedizierter Leser statt des generischen Fokus-Lesers,
        // der nur "0/10, NEU" (Fortschritt ohne Rang-Namen) wiederholte.
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "MonsterNote", OnMonsterNoteUpdate);


        // Armoury chest: the current category ("Kopf", "Waffe" ...) lives in
        // its title text node - announce it on every tab change, because the
        // category tabs themselves are icon-only (dump 2026-07-16: id=121
        // Text, tabs = Base-wrapped icons without text). Silent while the
        // class list owns the window.
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "ArmouryBoard", OnArmouryBoardUpdate);

        // GrandCompanyExchange (Staatstaler-Shop): the 5 category tabs
        // (Waffen/Ruestung/... ) are RadioButtons without a shared title node,
        // so the active one is found via its checked state and announced on
        // switch (user 2026-07-25: tabs were silent).
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "GrandCompanyExchange", OnGrandCompanyUpdate);

        // Gil-Händler: Wechsel Kaufen/Zurückkaufen ansagen.
        _addonLifecycle.RegisterListener(AddonEvent.PostSetup,  "Shop", OnShopSetup);
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "Shop", OnShopUpdate);

        // Rang der staatlichen Gesellschaft (aus Charakter-Profil): Gesellschaft
        // + aktueller Rang. Radios sind nur Icons (Dump 2026-09-20).
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "GrandCompanyRank", OnGrandCompanyRankUpdate);

        // Inventory (Standard-Inventar): announce the active bag tab (Tasche
        // 1..4) on switch. The tabs are RadioButtons found via their checked
        // state (dump 2026-07-31), so the announcement is input-agnostic.
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "Inventory", OnInventoryUpdate);

        // -- Mitstreiter (Buddy / Begleit-Chocobo) ---------------------
        // PostUpdate: Name/Rang/LP/Zeit und Reiter stehen erst nach dem Aufbau
        // (Log 2026-09-10: Fokus-Text "Herbeigerufen" 17 ms nach leer).
        // SpecialSetup/Update halten den generischen Scanner raus.
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "Buddy", OnBuddyUpdate);

        // Skills tab of the same window: it is its own addon, it appears and
        // disappears with the tab, and only its repaints tell a purchase apart
        // (rank up, points down) - the parent addon reports the tab switch only.
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "BuddySkill", OnBuddySkillUpdate);

        // Charakter (Taste C): Registerkarten Attribute/Profil/Klassen/Ansehen.
        // Fokus auf dem Radio sagte bisher den Namen, ohne TabIndex zu wechseln —
        // der Inhalt blieb bei den Ausrüstungssets (User 2026-09-20). SetTab
        // aktiviert den Reiter; Ansage erst, wenn TabIndex wirklich wechselt.
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "Character", OnCharacterUpdate);

        // MountNoteBook (Reittier-Verzeichnis): announce the active view tab
        // (Favoriten/Alle/Suche) and page when they change. Source is the
        // agent's own ViewType + CurrentSelection->Page (verified 2026-07-26 to
        // track navigation), not the icon-only radio buttons.
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "MountNoteBook", OnMountNoteBookUpdate);

        // RecipeNote (Handwerker-Notizbuch): announce the crafting class the log
        // is showing plus the row under the cursor. Read on PostUpdate because
        // the class/detail nodes are filled a few frames after PostSetup and
        // change on every class switch. Muted in the generic path via
        // SpecialSetup/UpdateAddons - that path spoke only the invisible "NEU"
        // marker, the search field's "0/40" and a row count off the wrong list.
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "RecipeNote", OnRecipeNoteUpdate);

        // Synthesis planner: names the actions (the rows show only an icon) and
        // the tabs. Muted in the generic paths via SpecialSetup/UpdateAddons.
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, CraftPlannerHandler.AddonName, OnCraftPlannerUpdate);

#if DEBUG
        // Debug audit probe: pin which state follows keyboard navigation in the
        // crafting log (focused node vs. the agent's own indices).
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "RecipeNote", OnRecipeNoteProbe);
#endif

#if DEBUG
        // Debug audit probe: the pre-match Triple Triad confirmation window
        // (TripleTriadRequest) has no FFXIVClientStructs struct and its reward
        // cards are icon-only in the node tree. Dump the addon's AtkValues so the
        // reward-item / card / rule ids can be mapped to sheet names before the
        // real reader is built. Compiled out of release; remove once done.
        _addonLifecycle.RegisterListener(AddonEvent.PostSetup, "TripleTriadRequest", OnTripleTriadRequestProbe);

        // Debug audit probe: verify the AddonTripleTriad board/deck card offsets
        // actually yield real edge numbers + owners, and log the focused node id
        // so board-cell / hand focus can be mapped for the per-card announcer.
        // Compiled out of release; remove once the reader is built.
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "TripleTriad", OnTripleTriadBoardProbe);
#endif

        // Mini-Glueckskaktor: eigene Oeffnungsansage (Titel + Hinweis), nicht
        // die Auszahlungstabelle (Log 2026-09-26).
        _addonLifecycle.RegisterListener(AddonEvent.PostSetup, "LotteryDaily", OnLotteryDailyOpen);

        // Laden: Hinweis auf das Mengenfeld, einmal je geoeffnetem Fenster.
        _addonLifecycle.RegisterListener(AddonEvent.PostSetup, "Shop", OnShopOpen);

        // -- SelectString / SelectIconString ----------------------
        foreach (var name in SelectStringAddons)
            _addonLifecycle.RegisterListener(AddonEvent.PostSetup, name, OnSelectStringOpen);

        // -- Request (NPC-Ablieferung "GEGENSTAND ABLIEFERN") ------
        _addonLifecycle.RegisterListener(AddonEvent.PostSetup, "Request", OnRequestOpen);

        // -- Titelbildschirm (Logo-Screen vor dem Men�) --------------
        _addonLifecycle.RegisterListener(AddonEvent.PostSetup, "Title", OnTitleScreenOpen);

        // -- _TitleMenu (das eigentliche Men� mit Buttons) ------------
        _addonLifecycle.RegisterListener(AddonEvent.PostSetup,        "_TitleMenu", OnTitleMenuOpen);
        _addonLifecycle.RegisterListener(AddonEvent.PostReceiveEvent, "_TitleMenu", OnTitleMenuReceive);

        // -- Systemkonfiguration ----------------------------------
        _addonLifecycle.RegisterListener(AddonEvent.PostSetup,        "ConfigSystem", OnConfigSystemOpen);
        _addonLifecycle.RegisterListener(AddonEvent.PreFinalize,      "ConfigSystem", OnConfigSystemClose);
        _addonLifecycle.RegisterListener(AddonEvent.PostReceiveEvent, "ConfigSystem", OnConfigSystemReceive);

        // -- Gamepad-Kalibrierung ---------------------------------

        // -- Datenzentrum-Auswahl
        _addonLifecycle.RegisterListener(AddonEvent.PostSetup,        "TitleDCWorldMap", OnDCWorldMapOpen);
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate,       "TitleDCWorldMap", OnDCWorldMapUpdate);
        _addonLifecycle.RegisterListener(AddonEvent.PostReceiveEvent, "TitleDCWorldMap", OnDCWorldMapReceive);
        _addonLifecycle.RegisterListener(AddonEvent.PostSetup, "ConfigPadCalibration", OnPadCalibrationOpen);

        // -- Charaktererstellung: Volk & Geschlecht ---------------
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate,       "_CharaMakeRaceGender", OnRaceGenderUpdate);
        _addonLifecycle.RegisterListener(AddonEvent.PostReceiveEvent, "_CharaMakeRaceGender", OnRaceGenderReceive);

        // Charaktererstellung: Volksstamm - gleiche Struktur wie RaceGender (F5-Dump 2026-07-10)
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate,       "_CharaMakeTribe", OnTribeUpdate);
        _addonLifecycle.RegisterListener(AddonEvent.PostReceiveEvent, "_CharaMakeTribe", OnTribeReceive);

        // Charaktererstellung: Namenstag (Dump+Log 2026-09-19 — siehe SpecialUpdateAddons)
        _addonLifecycle.RegisterListener(AddonEvent.PostSetup,        "_CharaMakeBirthDay", OnBirthDayOpen);
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate,       "_CharaMakeBirthDay", OnBirthDayUpdate);
        _addonLifecycle.RegisterListener(AddonEvent.PostReceiveEvent, "_CharaMakeBirthDay", OnBirthDayReceive);

        // Charaktererstellung: Beschreibungstext (Volk/Volksstamm) - Dumps
        // 2026-07-17 16:31: der Text steht in _CharaMakeHelp, Text-Node id=4,
        // und wird beim Markieren einer Option live umgeschrieben
        _addonLifecycle.RegisterListener(AddonEvent.PostSetup,  "_CharaMakeHelp", OnCharaMakeHelpOpen);
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "_CharaMakeHelp", OnCharaMakeHelpUpdate);

        // Charaktererstellung: Kommentar-Textfeld beim Aussehen-Speichern
        // (Dump 2026-07-17 17:42: TextInput-Komponente, Zaehler "0/40") -
        // dediziertes Tipp-Echo, generischer Scanner ist dafuer stumm
        _addonLifecycle.RegisterListener(AddonEvent.PostSetup,  "CharaMakeDataInputString", OnCharaMakeInputOpen);
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "CharaMakeDataInputString", OnCharaMakeInputUpdate);

        // Charaktererstellung: Namenseingabe (Vorname/Nachname). Dump
        // 2026-07-17 17:57: zwei sichtbare TextInputs (id=9/7) mit eigenem
        // Label-Text daneben (id=8 "Nachname", id=6 "Vorname"). Handler sagt
        // beim Feldwechsel das Label an + Tipp-Echo pro Feld.
        _addonLifecycle.RegisterListener(AddonEvent.PostSetup,  "_CharaMakeCharaName", OnCharaMakeNameOpen);
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "_CharaMakeCharaName", OnCharaMakeNameUpdate);

        // Chat-Senden: Tipp-Echo im immer sichtbaren ChatLog-Eingabefeld.
        // Gate im Handler auf AddonChatLog.TextInput->IsActive (nur waehrend
        // der Eingabemodus offen ist). ChatLog steht in HudNoiseAddons, der
        // generische Scanner ist dort also ohnehin still.
        _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, "ChatLog", OnChatLogUpdate);

        // -- Benachrichtigungen -----------------------------------
        foreach (var name in NotificationAddons)
        {
            _addonLifecycle.RegisterListener(AddonEvent.PostSetup,   name, OnNotification);
            _addonLifecycle.RegisterListener(AddonEvent.PostRefresh, name, OnNotification);
        }
    }

    // -- Universal: Addon ge�ffnet -----------------------------------

    // ── Ruhephase nach dem Anmelden ──────────────────────────────────
    //
    // Logging in makes the game build its whole HUD at once, and every one of
    // those windows arrives here as a PostSetup. Measured 2026-08-06 (log
    // 17:35:28): about fifteen announcements inside a single second - FORTSCHRITT,
    // SEITE AN SEITE, INVENTAR, Ziel, Jobwechsel, EMPFEHLUNGEN, plus other
    // plugins' windows - most of them interrupting, so they cut each other off
    // and the player hears fragments (user 2026-08-06: "sehr viele meldungen die
    // sich gegenseitig weg druecken").
    //
    // None of it is information the player asked for: these windows open because
    // the client starts up, not because anyone navigated anywhere. So the
    // automatic readers stay quiet for a short while after login. Anything the
    // player TRIGGERS (a key, opening a window) goes through other paths and is
    // never suppressed - see the callers of this flag.
    private DateTime _quietUntil = DateTime.MinValue;

    /// <summary>
    /// Silences the automatic window and focus readers for
    /// <paramref name="seconds"/>, used while the HUD builds itself after login.
    /// </summary>
    public void BeginLoginQuiet(float seconds)
    {
        _quietUntil = DateTime.UtcNow.AddSeconds(seconds);
        _log.Info($"[Accessibility] Anmelde-Ruhephase: automatische Fenster-Ansagen fuer {seconds:F0} s stumm.");
    }

    /// <summary>True while the post-login quiet period is running.</summary>
    private bool InLoginQuiet => DateTime.UtcNow < _quietUntil;

    // Dalamud's ClientState.Login fires too late to cover the HUD build: it
    // waits for a set Condition flag AND a LocalPlayer (Dalamud
    // ClientState.OnFrameworkUpdate), which arrive 2-3 s after the windows.
    // Log 2026-10-10: HUD built 12:57:06.558-.626 (SEITE AN SEITE, INVENTAR,
    // Ziel, Alte Herausforderungen neu erleben, ...), Login 12:57:08.934.
    // The game's "Hud" addon is set up exactly once per login, at the very
    // start of that build: eight logins 2026-10-05..10 in dalamud(.old).log,
    // never on zone change, plugin reload or logout to the title screen
    // (FadeBack/NowLoading do appear there, so they are no login marker).
    // PreSetup so the quiet is already running for Hud's own PostSetup.
    // The later Login call still restarts the timer, so the quiet ENDS as
    // before; only its start moves forward.
    private void OnHudPreSetup(AddonEvent type, AddonArgs args)
    {
        _log.Info("[Accessibility] Hud wird aufgebaut (Anmeldung).");
        BeginLoginQuiet(_config.LoginQuietSeconds);
    }

    private unsafe void OnAnyAddonOpen(AddonEvent type, AddonArgs args)
    {
        var name = args.AddonName;
        RecordPlayerMenuWindow(name);
        _log.Info($"[Accessibility] Addon: {name}");
        // Still logged above, so the HUD build-up stays diagnosable.
        if (InLoginQuiet) return;
        if (name == "PerformanceMode")
        {
            var performance = (AtkUnitBase*)(nint)args.Addon;
            if (performance != null && performance->IsVisible) AnnouncePerformanceMode(performance);
            return;
        }
        if (SpecialSetupAddons.Contains(name)) return;
        if (IsSuppressedAddon(name)) return;

        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null) return;

        // Errungenschaften: die Kopfzahlen werden erst angesagt, wenn das Spiel
        // die Tooltips gebunden hat - hier faellt nur der Startschuss fuer das
        // Warten (siehe AnnounceAchievementHeader).
        if (name == "Achievement")
        {
            _achievementHeaderSince  = DateTime.UtcNow;
            _achievementHeaderSpoken = false;
        }

        // Invitation popups: say HOW to answer, not just that something opened.
        if (InviteNotificationAddons.Contains(name))
        {
            OnNotificationOpen(name, addon);
            return;
        }

        _noListCache.Remove(name);

        // Invisible at PostSetup: the game pre-creates windows on zone-in
        // (Inventory, ContextMenu family, ...). Announcing their titles
        // ("INVENTAR" 3x at login) and pushing them onto the menu stack
        // (stack depth 7 without any open menu) was pure noise - log
        // 2026-07-11. Park them in _noListCache: the PostUpdate late-list
        // path picks them up WITH announcement once they become visible.
        if (!addon->IsVisible)
        {
            _noListCache.Add(name);
            ScanAddonTexts(name, addon, isInit: true);
            return;
        }

        // Window title first: read from the Window component if present
        // (real windows like inventory/settings carry their title there;
        // dialogs without title yield an empty string and stay silent).
        var title = ReadWindowTitle(addon);
        if (!string.IsNullOrWhiteSpace(title))
        {
            _log.Info($"[Accessibility] {name} Fenstertitel: '{title}'");
            _tolk.SpeakInterrupt(title);
        }

        // Kommandoliste (ActionMenu): hat keine brauchbare AtkComponentList — die
        // Slots sind Icons/DragDrop. FindListInAddon fand trotzdem Len=0 und nach
        // 1 s "Keine Einträge" (Log 2026-09-14 09:05:50–51), was die Abschnitte
        // Kommandos/Rolle/Eigenschaften uebertoente. Fokus liest die Eintraege.
        if (name == "ActionMenu")
        {
            _noListCache.Add(name);
            _emptyListSince.Remove(name);
            return;
        }

        var list = FindListInAddon(addon);
        if (list != null)
        {
            PushMenu(name, list->SelectedItemIndex);

            // WORKAROUND: Shop rows belong to the focus reader alone (quantity
            // field, hint, gear info); see IsFocusOwnedList.
            if (IsFocusOwnedList(name)) return;

            // Nur Anzahl + aktuell gew�hlten Eintrag ansagen.
            // Alle Eintr�ge zu iterieren kann bei langen Listen zu Crashes f�hren
            // (uninitialisierte Renderer bei virtuell scrollenden Listen).
            var count = GetListEntryCount(list);

            // Empty at this instant usually means "not filled yet", not "empty"
            // - decided a few frames later by AnnounceLateFilledList.
            // ItemSearch: leere Ergebnisliste beim Oeffnen ist der Normalfall
            // (Kategorien links, Treffer rechts erst nach Suche — Dump/Log
            // 2026-09-15). Trotzdem beobachten, aber Log klar halten.
            if (count <= 0)
            {
                _emptyListSince[name] = DateTime.UtcNow;
                _log.Info(name == "ItemSearch"
                    ? $"[Accessibility] {name}: Ergebnisliste leer (Kategorie/Suche), Ansage aufgeschoben."
                    : $"[Accessibility] {name}: Liste noch leer, Ansage aufgeschoben.");
                return;
            }

            // Child of the online window while its tab is being announced: the
            // tab sentence carries this content itself.
            if (IsSocialChildDuringGrace(name, addon)) return;

            if (name == "AetherCurrent")
            {
                SpeakAetherOpen(addon, list);
                return;
            }

            var sel   = ReadListItemText(list, Math.Max(0, list->SelectedItemIndex));
            var msg   = AccessibilityStrings.ListSummary(sel, count);
            // Queue behind the window title instead of cutting it off
            if (string.IsNullOrWhiteSpace(title)) _tolk.SpeakInterrupt(msg);
            else                                  _tolk.Speak(msg);
            return;
        }

        if (name == "ContentsInfoDetail" && TryReadSupplyPaneDetail()) return;

        // Generic text cache initialisieren � erm�glicht �nderungs-Erkennung in PostUpdate
        _noListCache.Add(name);
        ScanAddonTexts(name, addon, isInit: true);
        var text = ReadAllTexts(addon);
        // Config panels are FORMS, not text pages. Reading every label at once
        // ("Chatfilter. Textfarbe im Chatlog. Zeitanzeige. 12 ...") gives a blind
        // player a block they can neither navigate nor act on, and the category
        // name was just announced by the tab focus in ConfigCharacter. These
        // panels are meant to be read control by control (TryReadConfigFocusRow),
        // so the window title further up is all that goes out here. Only the
        // OPENING readout is skipped - the text cache above is still initialised,
        // so change detection in PostUpdate keeps working.
        // Die Einstellungen der Inhaltssuche sind genauso ein Formular. Ihre
        // Sammel-Ansage war zudem in sich unverstaendlich, weil ReadAllTexts die
        // Beschriftungen aus ihrem Zusammenhang reisst: "An laufenden Einsaetzen
        // teilnehmen. Sprache. Beuteregeln. Richte Bedingungen fuer die
        // Teilnahme an Inhalten ein..." (Log 2026-08-19 18:33:53.208) - drei
        // Ueberschriften ohne die Optionen, die dazugehoeren.
        //
        // Statt dessen kommt die UNTERZEILE des Fensters (Knoten 2), denn der
        // Titel allein unterscheidet es nicht: Inhaltssuche UND ihre
        // Einstellungen heissen beide "INHALTSSUCHE" (Log 18:33:38 und
        // 18:33:53). Speak statt SpeakInterrupt, damit sie sich hinter den
        // Titel stellt statt ihn abzuschneiden.
        if (name == "ContentsFinderSetting")
        {
            var subtitle = ReadTopLevelText(addon, 2);
            _log.Info($"[Accessibility] {name}: Formular-Fenster, Unterzeile '{subtitle}'.");
            if (!string.IsNullOrWhiteSpace(subtitle)) _tolk.Speak(subtitle);
            return;
        }
        if (name.StartsWith("Config", StringComparison.Ordinal))
        {
            _log.Info($"[Accessibility] {name}: Formular-Fenster, keine Sammel-Ansage beim Oeffnen.");
            return;
        }
        // Synthese-Fenster: die Sammel-Ansage war Wortsalat aus Beschriftungen
        // ohne ihre Werte ("Zustand. 40. Belastbar. HQ. 80. Qualitaet. ...",
        // Log 2026-10-07 20:10:24). Den Stand der Synthese sagt SynthesisService
        // eine halbe Sekunde spaeter vollstaendig an.
        if (name == "Synthesis")
        {
            _log.Info($"[Accessibility] {name}: keine Sammel-Ansage, SynthesisService sagt den Stand an.");
            return;
        }
        if (!string.IsNullOrWhiteSpace(text))
        {
            _tolk.Speak(text);
            // SelectOk (z.B. Server-Warteschlange "hoher Andrang"): Der Fokus
            // springt direkt nach dem Oeffnen auf den Standard-Knopf und schnitt
            // die gerade gesprochene Meldung ab (Log 2026-07-13 00:58, nur
            // "Abbrechen" hoerbar). Gleiche Schutzsperre wie SelectYesno.
            if (name == "SelectOk") _dialogOpenedAt = DateTime.UtcNow;
        }
    }

    // -- Universal: Addon geschlossen --------------------------------

    private void OnAnyAddonClose(AddonEvent type, AddonArgs args)
    {
        var name = args.AddonName;
        if (name == "SelectOk") _selectOkAnnouncement.Update(string.Empty, false, Environment.TickCount64);
        if (name == "_CharaMakeHelp" || name == _lastCharaMakeHelpOwner)
        {
            _charaMakeHelp.Clear();
            _lastCharaMakeHelpOwner = string.Empty;
            _lastCharaMakeHelpText = string.Empty;
        }
        if (name == "Shop" && IsShopQuantityEditing)
            EndShopQuantity(AccessibilityStrings.ShopQuantityChanged);
        if (name == "AetherCurrent") ResetAetherSpeech();
        _genericTextCache.Remove(name);
        _lastFocusByAddon.Remove(name);
        _lastDialogTexts.Remove(name);
        _listIndexState.Remove(name);
        _lastListAnnounce.Remove(name);
        _lastDialogButtonFlags.Remove(name);
        _lastDialogButtonAnnounce.Remove(name);
        _emptyListSince.Remove(name);

        // The planner is torn down on close, so its reader never sees it hidden:
        // forget it here, so the next opening speaks title, tab and row again.
        if (name == CraftPlannerHandler.AddonName) _craftPlanner.Reset();

        // Reset race/gender dedup so the selection is re-announced on reopen
        if (name == "_CharaMakeRaceGender")
        {
            _lastRaceGender = (string.Empty, string.Empty);
            _lastRaceHover = string.Empty;
            _raceGenderSymbolsLogged = false;
            _previewObjectsLogged = false;
        }

        if (name == "_CharaMakeTribe")
        {
            _lastTribe = string.Empty;
            _lastTribeHover = string.Empty;
        }

        if (name == "_CharaMakeBirthDay")
        {
            _lastBirthDaySpoken = string.Empty;
            _birthDayHelpSpoken = false;
        }

        if (name == "_TitleMenu")
            ResetTitleMenuState();

        if (name == "_CharaSelectListMenu")
        {
            _charaSelectPendingName = string.Empty;
            _charaSelectDeferFrames = 0;
            _charaSelectLastSpoken = string.Empty;
        }

        if (name is "Title" or "_TitleMenu")
            _activeScreenContext = GetCurrentScreenContext();

        // DC-Auswahl geschlossen � State zur�cksetzen
        if (name == "TitleDCWorldMap")
        {
            IsDCMapOpen = false;
            _dcTabPanels.Clear();
            _lastDCText = string.Empty;
            _log.Info("[Accessibility] TitleDCWorldMap geschlossen, DC-State zur�ckgesetzt.");
        }

        if (!_menuStack.Any(m => m.Name == name)) return;

        // Alle Eintr�ge bis einschlie�lich dem geschlossenen Addon entfernen
        while (_menuStack.Count > 0)
        {
            var top = _menuStack.Pop();
            if (top.Name == name) break;
        }
        _noListCache.Remove(name);
        // Re-arm the tab announcement so reopening the window names its tab again.
        if (name == "Social")
        {
            _lastSocialTab          = -1;
            _pendingSocialTab       = null;
            _outgoingSocialChildId  = 0;
        }
        _log.Info($"[Accessibility] Men� geschlossen: {name}, Stack-Tiefe: {_menuStack.Count}");
    }

    // -- Universal: Listenfokus per PostUpdate erkennen --------------

    // Last announced Social tab index, -1 = window closed / nothing announced.
    private int _lastSocialTab = -1;
    private DateTime _socialTabSpokenAt = DateTime.MinValue;

    // Grace window after a tab announcement in which the generic focus/list
    // path stays quiet for this addon. Not a game-logic workaround - purely an
    // ordering rule in the speech layer: the tab name is the context, and a
    // context that gets cut off by its own content is worse than useless.
    private const double SocialTabGraceS = 1.0;

    // Tab announcement held back until its content exists, plus the deadline
    // after which it is spoken bare. 0.7 s covers the observed ~0.1 s build-up
    // with room to spare without feeling laggy.
    private string? _pendingSocialTab;
    private DateTime _pendingSocialTabSince = DateTime.MinValue;
    private const double SocialTabContentWaitS = 0.7;

    // Id of the child window belonging to the tab we just left - ignored while
    // looking for the new tab's content (see FindListInHostOrChild).
    private ushort _outgoingSocialChildId;

    // Addons that opened with an EMPTY list, and when. The game pre-creates the
    // window and fills the list a few frames later (FriendList: Len=0 at
    // PostSetup, entries 35 ms later - log 2026-07-18), so announcing "0
    // Eintraege" right away told the player "nothing here, move on" about a
    // list that was about to be filled. Announcement is deferred until the
    // entries arrive, or until the deadline confirms the list is truly empty.
    private readonly Dictionary<string, DateTime> _emptyListSince = [];
    private const double EmptyListWaitS = 1.0;

    // Fallback labels, used only when the game's own button text is empty.
    // Order MUST match the radio-button order in AddonSocial.
    // NOTE: these mirror the game-client tab names, so they stay in the client
    // language and belong to the client-robustness work (Teil 2), not /acc lang.
    private static readonly string[] SocialTabFallback =
        ["Gruppenmitglieder", "Freundesliste", "Schwarze Liste", "Spielersuche"];

    /// <summary>
    /// Announces which tab of the online window (key O, addon "Social") is
    /// active, on opening and on every switch. A sighted player sees the four
    /// tabs at a glance; without this the window is an unlabelled list.
    ///
    /// Verified via ilspycmd (2026-07-19): AddonSocial holds four
    /// AtkComponentRadioButton pointers - PartyMembersRadioButton @680,
    /// FriendListRadioButton @688, BlacklistRadioButton @696,
    /// PlayerSearchRadioButton @704. The active one is the one whose
    /// AtkComponentButton.IsChecked is set (bit 18 of Flags). The spoken label
    /// comes from the button's own ButtonTextNode, so it is the game's
    /// localised text rather than a hardcoded translation; the fallback array
    /// only fills in when that node is empty.
    /// </summary>
    /// <returns>True when a tab change was just announced.</returns>
    private unsafe bool AnnounceSocialTabIfChanged(AtkUnitBase* addon)
    {
        var social = (AddonSocial*)addon;
        AtkComponentRadioButton*[] tabs =
        [
            social->PartyMembersRadioButton,
            social->FriendListRadioButton,
            social->BlacklistRadioButton,
            social->PlayerSearchRadioButton,
        ];

        var active = -1;
        for (var i = 0; i < tabs.Length; i++)
        {
            if (tabs[i] == null) continue;
            if (tabs[i]->AtkComponentButton.IsChecked) { active = i; break; }
        }

        if (active < 0 || active == _lastSocialTab) return false;

        var first = _lastSocialTab < 0;
        _lastSocialTab = active;
        _socialTabSpokenAt = DateTime.UtcNow;

        var textNode = tabs[active]->AtkComponentButton.ButtonTextNode;
        var label = textNode != null ? AtkText.Read(textNode) : string.Empty;
        var fromNode = !string.IsNullOrWhiteSpace(label);
        if (!fromNode) label = SocialTabFallback[active];

        var text = AccessibilityStrings.SocialTabHeader(label, active + 1, tabs.Length);
        if (first) text = AccessibilityStrings.OnlineWindowPrefix(text);

        // The content does NOT exist yet at this moment: the game attaches the
        // tab's own window a moment later and fills its list after that (log
        // 2026-07-18: tab switch 17:05:54.929 -> FriendList opens .994 with
        // Len=0 -> entries readable .029). Speaking now would either say
        // "keine Eintraege" wrongly or get cut off by the child window.
        // So the announcement is held back and completed by
        // FlushPendingSocialTab once the entries are there.
        _pendingSocialTab      = text;
        _pendingSocialTabSince = DateTime.UtcNow;

        // Remember the child window that belongs to the tab we are LEAVING. It
        // stays open and full for a few more frames; ignoring it is what stops
        // the announcement from reading the previous tab's entries.
        FindListInHostOrChild(addon, out _, out _outgoingSocialChildId);

        _log.Info($"[Social] Registerkarte {active + 1}/{tabs.Length}: '{label}' " +
                  $"(Label aus {(fromNode ? "ButtonTextNode" : "Fallback-Liste")}, " +
                  $"warte auf Inhalt; altes Kind-Fenster Id={_outgoingSocialChildId})");
        return true;
    }

    /// <summary>
    /// Speaks the pending tab announcement together with its content, as ONE
    /// sentence: "Freunde, Registerkarte 2 von 4, 12 Einträge: &lt;erster&gt;."
    /// Waits for the attached child window to fill its list, but never longer
    /// than <see cref="SocialTabContentWaitS"/> - a tab that stays silent
    /// because its content never arrived would be worse than one announced
    /// bare, so after the deadline the name goes out on its own.
    /// </summary>
    /// <summary>
    /// Delivers the announcement for a window whose list was still empty when
    /// it opened: either the entries once they arrive, or an honest
    /// "keine Einträge" once <see cref="EmptyListWaitS"/> proves the list stays
    /// empty. Without this a slow-filling window would simply stay silent.
    /// </summary>
    private unsafe void AnnounceLateFilledList(string name, AtkUnitBase* addon, AtkComponentList* list)
    {
        if (!_emptyListSince.TryGetValue(name, out var since)) return;
        // ActionMenu: siehe OnAnyAddonOpen — keine Listen-Ansage.
        if (name == "ActionMenu")
        {
            _emptyListSince.Remove(name);
            return;
        }

        var count = GetListEntryCount(list);
        if (count <= 0)
        {
            // Marktbrett (ItemSearch): leere Ergebnisliste bleibt oft dauerhaft
            // leer, solange nur Kategorien/Suchfeld bedient werden (Dump id=139
            // ListLen=0; Log 2026-09-15 21:41:17/50 "Keine Einträge" war falsch
            // und uebertoente die Fokusansagen der Kategorien). Weiter warten
            // auf Treffer — nie "Keine Einträge" hier.
            if (name == "ItemSearch") return;
            if (name == "AetherCurrent")
            {
                if ((DateTime.UtcNow - since).TotalSeconds < EmptyListWaitS) return;
                _emptyListSince.Remove(name);
                _log.Info("[Aether] Liste bleibt leer.");
                return;
            }

            if ((DateTime.UtcNow - since).TotalSeconds < EmptyListWaitS) return;
            _emptyListSince.Remove(name);
            _log.Info($"[Accessibility] {name}: Liste bleibt leer.");
            if (IsSocialChildDuringGrace(name, addon)) return;
            if (name == "CharacterRepute")
            {
                _tolk.Speak(ReadEmptyCharacterRepute(addon));
                return;
            }
            _tolk.Speak(AccessibilityStrings.NoEntries);
            return;
        }

        _emptyListSince.Remove(name);
        var sel = ReadListItemText(list, Math.Max(0, list->SelectedItemIndex));
        _log.Info($"[Accessibility] {name}: Liste nachtraeglich gefuellt ({count} Eintraege)");
        if (IsSocialChildDuringGrace(name, addon)) return;
        if (name == "AetherCurrent")
        {
            SpeakAetherOpen(addon, list);
            return;
        }
        _tolk.Speak(AccessibilityStrings.ListSummary(sel, count));
    }

    // CharacterRepute (Charakter -> Ansehen), top-level ids from the dumps
    // 2026-10-06 18:09/18:11 (Desktop\FFXIV_UI_Dump_Zimmerer/Mönch.txt).
    private const uint ReputeMvpLabel       = 3; // "Ehrungen als wertvollster Spieler"
    private const uint ReputeMvpComp        = 5; // Comp(1012), Text id=5 = count
    private const uint ReputeMvpValue       = 5;
    private const uint ReputeAllowanceLabel = 8; // "Freundesvölker-Vollmachten"
    private const uint ReputeAllowanceValue = 9; // "0/0"

    /// <summary>
    /// The reputation tab with no allied society unlocked: its list is empty,
    /// but the tab still shows the commendation count and the allowances.
    /// A bare "Keine Einträge" hid both and gave no subject (User 2026-10-06).
    /// Labels and values come from the window itself. A filled list is not
    /// handled here - its layout has not been measured.
    /// </summary>
    private unsafe string ReadEmptyCharacterRepute(AtkUnitBase* addon)
    {
        var mvpLabel   = TolkService.Sanitize(ReadTopText(addon, ReputeMvpLabel)).Trim();
        var mvpValue   = TolkService.Sanitize(ReadAddonComponentText(addon, ReputeMvpComp, ReputeMvpValue)).Trim();
        var allowLabel = TolkService.Sanitize(ReadTopText(addon, ReputeAllowanceLabel)).Trim();
        var allowValue = TolkService.Sanitize(ReadTopText(addon, ReputeAllowanceValue)).Trim();

        if (mvpLabel.Length == 0 || mvpValue.Length == 0 || allowLabel.Length == 0 || allowValue.Length == 0)
        {
            _log.Warning($"[Character] Ansehen-Reiter nicht vollstaendig lesbar: '{mvpLabel}'='{mvpValue}', " +
                         $"'{allowLabel}'='{allowValue}' - nur 'Keine Einträge' angesagt.");
            return AccessibilityStrings.NoEntries;
        }

        var line = AccessibilityStrings.CharacterReputeEmpty(mvpLabel, mvpValue, allowLabel, allowValue);
        _log.Info($"[Character] Ansehen: '{line}'");
        return line;
    }

    private unsafe void FlushPendingSocialTab(AtkUnitBase* addon)
    {
        if (_pendingSocialTab == null) return;

        var list    = FindListInHostOrChild(addon, out var source, out var childId, _outgoingSocialChildId);
        var count   = list != null ? GetListEntryCount(list) : 0;
        var expired = (DateTime.UtcNow - _pendingSocialTabSince).TotalSeconds >= SocialTabContentWaitS;

        if (count <= 0 && !expired) return;

        var text = _pendingSocialTab;
        _pendingSocialTab = null;

        // The tab sentence carries this window's content, so its own deferred
        // announcement must not repeat it a second later ("Menü, 2 Einträge"
        // one second after the tab line - log 2026-07-18 17:14:45.599).
        var childName = FindSocialChildName(addon, childId);
        if (childName.Length > 0) _emptyListSince.Remove(childName);

        if (count > 0)
        {
            var sel = ReadListItemText(list, Math.Max(0, list->SelectedItemIndex));
            text += AccessibilityStrings.ListEntriesSuffix(count, sel);
        }
        else if (list != null)
        {
            // List exists and is genuinely empty (no friends, no party) - that
            // is an answer to "what can I do here", not a failure.
            text += AccessibilityStrings.NoEntriesSuffix;
        }

        _log.Info($"[Social] Ansage: '{text}' (Liste " +
                  (list != null ? $"aus {source}, {count} Eintraege" : "NICHT gefunden") + ")");

        // Re-arm the grace window: the child's own focus announcement must not
        // interrupt the sentence we are starting right now.
        _socialTabSpokenAt = DateTime.UtcNow;
        _tolk.SpeakInterrupt(text + ".");
    }

    /// <summary>
    /// Die Zahlenfelder im Kopf des Errungenschaften-Fensters als
    /// (Zahl, Symbol-Komponente, Bild daneben). Ids aus dem Dump 2026-08-16
    /// 15:22:58; jedes Paar steht zweimal im Fenster, einmal fuer die Listen-
    /// und einmal fuer die Empfehlungs-Seite. Die PUNKTE STEHEN VORN, weil der
    /// User genau danach gefragt hat - welche Id das ist, ist gemessen und
    /// nicht aus dem Wort geraten (Log 15:42:08: id=23 -> "Errungenschafts-
    /// punkte", id=26 -> "Errungenschaftszertifikat").
    /// </summary>
    private static readonly (uint Text, uint Icon, uint Image)[] AchievementHeaderFields =
    {
        (23, 24, 25), (8, 9, 10), (26, 27, 28), (11, 12, 13)
    };

    /// <summary>So lange wird auf die Tooltips gewartet, bevor die Ansage entfaellt.</summary>
    private const double AchievementHeaderWaitS = 8.0;

    /// <summary>
    /// So lange wartet die Kopf-Ansage nach dem Oeffnen, bevor sie ueberhaupt
    /// spricht. GEMESSEN NOETIG (Log 2026-08-16 16:52:56): die Ansage ging um
    /// .841 raus und wurde 15 ms spaeter von der ersten Fokusmeldung
    /// ("Legacy, Vergütung", SpeakInterrupt) abgeschnitten - der Spieler hat sie
    /// nie gehoert. Nach 1,5 s sind Titel, Fokus und die "Keine Eintraege"-
    /// Meldung (1,0 s) durch. Wer in der Zwischenzeit weiternavigiert,
    /// uebertoent sie mit seiner eigenen Ansage - das ist richtig so, er hat
    /// dann etwas anderes gefragt. Verlaesslich abrufbar bleibt die Zahl ueber
    /// das Symbol im Fenster (siehe TryReadAchievementHeaderFocus).
    /// </summary>
    private const double AchievementHeaderDelayS = 1.5;

    private DateTime _achievementHeaderSince  = DateTime.MinValue;
    private bool     _achievementHeaderSpoken = true;

    /// <summary>
    /// Sagt beim Oeffnen des Errungenschaften-Fensters die beiden Zahlen aus
    /// seinem Kopf an: "350 Errungenschaftspunkte, 1 Errungenschaftszertifikat".
    ///
    /// ANLASS (User, 2026-08-16): "wie bzw wo sehe ich meine
    /// errungenschaftspunkte". Ein Sehender liest sie oben im Fenster ab; fuer
    /// den Spieler waren sie unerreichbar. Sie stehen in keiner Liste, sie
    /// aendern sich beim Blaettern nicht, und der generische Text-Scanner
    /// spricht nackte Zahlen grundsaetzlich nicht aus (ScanAddonTexts, "BARE
    /// NUMBERS ARE NEVER SPOKEN HERE") - die Regel ist richtig, trifft hier
    /// aber genau die gesuchte Zahl.
    ///
    /// WOHER DIE WOERTER KOMMEN: aus dem Tooltip des Symbols neben der Zahl,
    /// gemessen am 2026-08-16 um 15:42:08 - id=23/id=8 tragen
    /// "Errungenschaftspunkte", id=26/id=11 "Errungenschaftszertifikat". Kein
    /// eigenes Wort der Mod, also auch keine Uebersetzungsluecke: das Spiel
    /// liefert es in der Client-Sprache. Es gibt dafuer auch keine API-Quelle -
    /// der Struct `Achievement` fuehrt nur die Bitmap der abgeschlossenen
    /// Errungenschaften, `AgentAchievement` kein Punktefeld, ein
    /// `AddonAchievement` existiert nicht (ilspycmd, 2026-08-16).
    ///
    /// WARUM GEWARTET WIRD: die Tooltips haengen erst am fertig gebauten
    /// Fenster. Die erste Messung derselben Sitzung fand um 15:29:06 noch
    /// KEINE (Fenster war vor dem Hot-Reload aufgebaut), die zweite um
    /// 15:42:08 alle vier. Und noch eine Zehntelsekunde vor der guten Messung
    /// standen die Zahlenfelder leer da (15:42:08.185). Deshalb laeuft die
    /// Ansage erst, wenn Zahl UND Wort dastehen - und faellt nach
    /// <see cref="AchievementHeaderWaitS"/> ersatzlos aus, statt eine Zahl ohne
    /// ihr Wort zu sprechen.
    /// </summary>
    private unsafe void AnnounceAchievementHeader(AtkUnitBase* addon)
    {
        if (_achievementHeaderSpoken) return;

        var openFor = (DateTime.UtcNow - _achievementHeaderSince).TotalSeconds;
        if (openFor < AchievementHeaderDelayS) return;

        var parts = new List<string>();
        foreach (var (textId, iconId, imageId) in AchievementHeaderFields)
        {
            // Fensterebene statt GetNodeById: dieselben Ids kommen in den
            // Listenzeilen noch einmal vor (siehe FindTopLevelNode).
            var textNode = FindTopLevelNode(addon, textId);
            if (textNode == null || textNode->Type != NodeType.Text) continue;
            var value = AtkText.ReadClean((AtkTextNode*)textNode).Trim();
            if (value.Length == 0) continue;

            var label = FindTooltipInSubtree(FindTopLevelNode(addon, iconId))
                     ?? FindTooltipInSubtree(FindTopLevelNode(addon, imageId));
            if (string.IsNullOrWhiteSpace(label)) continue;

            // Zahl vor dem Wort, wie im Vermoegen-Fenster.
            parts.Add(AccessibilityStrings.AmountWithLabel(value, label.Trim()));
        }

        // Beide Werte stehen doppelt im Fenster (Listen- und Empfehlungs-Seite);
        // JoinDistinctParts wirft die Wiederholung raus.
        if (parts.Count > 0)
        {
            _achievementHeaderSpoken = true;
            var text = JoinDistinctParts(parts);
            _log.Info($"[Achievement] Kopf: {text}");
            // Speak, nicht SpeakInterrupt: der Fenstertitel und die Listenansage
            // laufen gerade und duerfen nicht abgeschnitten werden.
            _tolk.Speak(text);
            return;
        }

        if (openFor > AchievementHeaderWaitS)
        {
            _achievementHeaderSpoken = true;
            _log.Info("[Achievement] Kopfzahlen ohne Zahl oder ohne Tooltip - keine Ansage.");
        }
    }

    /// <summary>
    /// Der Fokus steht auf einem der beiden Symbole im Kopf des
    /// Errungenschaften-Fensters: dann die ZAHL dazu ansagen, nicht nur das
    /// Wort.
    ///
    /// ANLASS (Log 2026-08-16 16:52:58.829): der Spieler faehrt das Symbol mit
    /// der Tastatur an - es ist also erreichbar - und hoerte seit dem
    /// Tooltip-Fix "Errungenschaftspunkte". Das ist die Beschriftung ohne ihren
    /// Wert, also die halbe Auskunft; ein Sehender liest beides in einem Blick.
    ///
    /// Der Fokus sitzt auf dem Kollisionskind der Symbol-Komponente (id=3 in
    /// Comp id=24). Erkannt wird deshalb an der ELTERN-Komponente, nicht am
    /// Tooltip-Wort: die Knoten-Id ist sprachunabhaengig und im Dump
    /// (15:22:58) belegt, das Wort waere es nicht.
    /// </summary>
    private unsafe bool TryReadAchievementHeaderFocus(AtkResNode* node, out string text)
    {
        text = string.Empty;
        if (!string.Equals(FindAddonNameForNode(node), "Achievement", StringComparison.Ordinal))
            return false;

        var ptr = _gameGui.GetAddonByName("Achievement");
        if (ptr.IsNull) return false;
        var addon = (AtkUnitBase*)(nint)ptr;

        foreach (var (textId, iconId, imageId) in AchievementHeaderFields)
        {
            var iconNode  = FindTopLevelNode(addon, iconId);
            var imageNode = FindTopLevelNode(addon, imageId);
            if (!IsFocusInside(node, iconNode) && !IsFocusInside(node, imageNode)) continue;

            var textNode = FindTopLevelNode(addon, textId);
            if (textNode == null || textNode->Type != NodeType.Text) return false;
            var value = AtkText.ReadClean((AtkTextNode*)textNode).Trim();
            if (value.Length == 0) return false;

            var label = FindTooltipInSubtree(iconNode) ?? FindTooltipInSubtree(imageNode);
            if (string.IsNullOrWhiteSpace(label)) return false;

            text = AccessibilityStrings.AmountWithLabel(value, label.Trim());
            return true;
        }

        return false;
    }

    /// <summary>
    /// Der Knoten mit dieser Id in der OBERSTEN Knotenliste des Fensters.
    ///
    /// WARUM NICHT <c>addon-&gt;GetNodeById</c>, und das hat einen Tag gekostet:
    /// Knoten-Ids sind nur INNERHALB ihres Containers eindeutig. Die Zeilen der
    /// Errungenschaftsliste tragen ihrerseits einen Knoten id=25 - dieselbe Id
    /// wie das Bild neben der Punktzahl. Ein Vergleich ueber die Id hielt
    /// deshalb jede Zeile fuer das Symbol und sagte auf jeder "350
    /// Errungenschaftspunkte" statt der Errungenschaft (User 2026-08-16: "jetzt
    /// nicht mehr was ich freigeschalten habe", Log 16:58:18 bis 16:58:20).
    /// Diese Suche bleibt auf der Fensterebene und liefert einen ZEIGER, den
    /// der Aufrufer eindeutig vergleichen kann.
    /// </summary>
    private static unsafe AtkResNode* FindTopLevelNode(AtkUnitBase* addon, uint nodeId)
    {
        if (addon == null) return null;
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n != null && n->NodeId == nodeId) return n;
        }
        return null;
    }

    /// <summary>
    /// Ob der Fokus auf diesem Knoten oder in ihm sitzt - per Zeiger, nicht per
    /// Id (siehe <see cref="FindTopLevelNode"/>). Der Fokus liegt meist auf dem
    /// Kollisionskind, deshalb die drei Ebenen nach oben.
    /// </summary>
    private static unsafe bool IsFocusInside(AtkResNode* focus, AtkResNode* target)
    {
        if (target == null) return false;
        for (var up = 0; up < 3 && focus != null; up++, focus = focus->ParentNode)
            if (focus == target) return true;
        return false;
    }

    /// <summary>
    /// Tooltip an diesem Knoten oder an einem seiner direkten Kinder. Klettert
    /// bewusst NACH UNTEN statt nach oben wie
    /// <see cref="TooltipService.TryGetTooltipDeep"/>: hier ist der Ausgangspunkt
    /// die Komponente, und das Maus-Ziel ist ihr Kollisionskind.
    /// </summary>
    private unsafe string? FindTooltipInSubtree(AtkResNode* node)
    {
        if (node == null) return null;
        var own = _tooltips.TryGetTooltip(node);
        if (own != null) return own;
        if ((int)node->Type < 1000) return null;

        var comp = ((AtkComponentNode*)node)->Component;
        if (comp == null) return null;
        for (var i = 0; i < comp->UldManager.NodeListCount; i++)
        {
            var child = comp->UldManager.NodeList[i];
            if (child == null) continue;
            var tip = _tooltips.TryGetTooltip(child);
            if (tip != null) return tip;
        }
        return null;
    }

    private unsafe void OnAnyAddonUpdate(AddonEvent type, AddonArgs args)
    {
        if (IsTableReading) return;
        if (InLoginQuiet) return;
        var name = args.AddonName;
        // SpecialUpdateAddons überspringen, außer ConfigSystem (eigener Handler
        // weiter unten). TitleDCWorldMap bedient allein OnDCWorldMapReceive.
        if (SpecialUpdateAddons.Contains(name) && name != "ConfigSystem") return;

        var currentAddon = (AtkUnitBase*)(nint)args.Addon;
        if (currentAddon == null || !currentAddon->IsVisible) return;

        // Errungenschaften: die zwei Zahlen im Fensterkopf ansagen, sobald das
        // Spiel sie samt Tooltip gesetzt hat. KEIN return - der Rest des
        // Fensters (Liste, Fokus) muss weiterlaufen.
        if (name == "Achievement") AnnounceAchievementHeader(currentAddon);

        if (name == "_TitleMenu")
        {
            _activeScreenContext = ScreenContext.TitleMenu;
            AnnounceTitleMenuFocusIfChanged(currentAddon);
            return;
        }

        // ConfigSystem: eigene Fokus-Logik, kein generischer Listen-/Scanner-Pfad
        if (name == "ConfigSystem")
        {
            AnnounceConfigSystemFocusIfChanged(currentAddon);
            return;
        }

        // Online-Fenster (Taste O): Registerkarte ansagen. KEIN return - die
        // generische Listen-Navigation muss danach weiterlaufen, sie liest den
        // Inhalt der gewaehlten Karte (Freundesliste usw.).
        if (name == "Social")
        {
            AnnounceSocialTabIfChanged(currentAddon);
            FlushPendingSocialTab(currentAddon);
            if (_pendingSocialTab != null) return;
            if ((DateTime.UtcNow - _socialTabSpokenAt).TotalSeconds < SocialTabGraceS) return;
        }
        else if (IsSocialChildDuringGrace(name, currentAddon))
        {
            return;
        }

        // HUD-Rauschen komplett aus dem generischen Pfad (Fokus + Listen +
        // Scanner): NamePlate-"Fokus" pendelte alle 2s zwischen NPCs und
        // wurde jedes Mal gesprochen (Log 2026-07-11 10:35). Gleiches gilt
        // (per Configuration.cs abschaltbar) fuer _StatusCustom0/_FlyText.
        if (IsSuppressedAddon(name)) return;

        // Kein Fokus-Leser in diesem Pfad. Den echten Tastatur-Fokus
        // (AtkInputManager.FocusedNode) liest UpdateGlobalFocus jeden Frame.
        // Der fruehere FindFocusedText hielt NodeFlags 0x100 fuer ein Fokus-Bit;
        // laut ClientStructs ist es HasCollision (0x10 = Visible). Er lieferte
        // deshalb den ersten anklickbaren Knoten, meist den Fensterrahmen, und
        // sprach ihn unterbrechend: Fenstertitel doppelt, "ARSENAL" direkt nach
        // jeder Kategorie, Effekt-Popups von Mitspielern (Log 2026-10-04..10).

        // Klassische Listen-Navigation: alle Index-Kandidaten beobachten
        // (siehe _listIndexState-Kommentar; SelectedItemIndex allein war tot)
        if (_menuStack.Count > 0 && _menuStack.Peek().Name == name)
        {
            var list = FindListInAddon(currentAddon);
            if (list != null)
            {
                AnnounceLateFilledList(name, currentAddon, list);
                TrackListIndices(name, list);
            }
        }

        // Charakterauswahl: Detail-Panel-Felder nachziehen (Name + Job + Ort).
        if (name == "_CharaSelectListMenu")
            TickCharaSelectAnnounce();

        // Generischer Text-Scanner (f�r �nderungen im Addon-Inhalt)
        if (_noListCache.Contains(name) && !IsSuppressedAddon(name))
        {
            // Some menus build their list only AFTER PostSetup (SystemMenu:
            // PostSetup found no list at 21:37:59, the dump 5s later shows
            // List(9) with 15 entries - log 2026-07-10). As soon as the list
            // exists, switch this addon over to list navigation.
            var lateList = FindListInAddon(currentAddon);
            if (lateList != null)
            {
                _noListCache.Remove(name);
                PushMenu(name, lateList->SelectedItemIndex);
                var count = GetListEntryCount(lateList);
                _log.Info($"[Accessibility] {name}: Liste nach PostSetup aufgebaut ({count} Eintraege)");
                // Still empty: hand over to the deferred path instead of
                // announcing a count that is only true for this frame.
                if (count <= 0) { _emptyListSince[name] = DateTime.UtcNow; return; }
                if (IsSocialChildDuringGrace(name, currentAddon)) return;
                if (name == "AetherCurrent")
                {
                    SpeakAetherOpen(currentAddon, lateList);
                    return;
                }
                var sel = ReadListItemText(lateList, Math.Max(0, lateList->SelectedItemIndex));
                _tolk.Speak(AccessibilityStrings.ListSummary(sel, count));
                return;
            }
            ScanAddonTexts(name, currentAddon, isInit: false);
        }
    }

    // -- Universal: Fokus per ReceiveEvent (Fallback f�r Listen-lose Addons) -

    // 64/65/66 = TimerTick/TimerEnd/TimerStart, 74 = TimelineActiveLabelChanged
    // (AtkEventType, ilspycmd): pure animation/timer noise - _LimitBreak alone
    // fired 74 three times per frame in-game and flooded the log (2026-07-10).
    // 7 = MouseOut: leaving a tile announced the window frame through the old
    // flag-based focus fallback (XBMMonsterNotebook Log 2026-09-25: MouseOut →
    // „BESTIENBUCH“, MouseOver → „Nr. 1“, Spam). Next MouseOver / global focus
    // announces the new target.
    private static readonly HashSet<byte> IgnoredEventTypes = [3, 4, 5, 7, 12, 14, 15, 16, 17, 23, 24, 64, 65, 66, 74];

    private unsafe void OnAnyAddonReceive(AddonEvent type, AddonArgs args)
    {
        if (IsTableReading) return;
        var name = args.AddonName;
        if (IsShopQuantityEditing && name == "Shop") return;
        if (SpecialUpdateAddons.Contains(name)) return;
        if (IsSuppressedAddon(name)) return;
        if (args is not AddonReceiveEventArgs recv) return;
        if (IgnoredEventTypes.Contains(Convert.ToByte(recv.AtkEventType))) return;

        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null) return;

        // Listen-Addons werden von OnAnyAddonUpdate abgedeckt
        if (FindListInAddon(addon) != null) return;

        _log.Info($"[Accessibility] {name} ReceiveEvent: type={recv.AtkEventType} param={recv.EventParam}");

        // For real navigation events (MouseOver / ButtonClick) the AtkEvent
        // pointer names the exact hovered/clicked component. There is no
        // fallback: the former flag-based FindFocusedText read NodeFlags 0x100,
        // which is HasCollision, not focus - it latched onto the first clickable
        // node (_CharaMakeRaceGender: always the same race, log 2026-07-09
        // 21:43-21:45). Keyboard focus is UpdateGlobalFocus' job.
        if ((int)recv.AtkEventType is 6 or 25)
            TryAnnounceEventTarget(name, addon, recv.AtkEvent, interrupt: (int)recv.AtkEventType == 6);
    }

    /// <summary>
    /// Universal fallback: maps the AtkEvent pointers (Node AND Target - Node
    /// can be null, proven on TitleDCWorldMap) to a component node inside the
    /// addon and announces that component's first text. Event params are NOT
    /// node ids, so only pointer comparison is reliable.
    /// </summary>
    /// <returns>
    /// True if the event pointer was resolved to a component (announced or
    /// suppressed by dedup). False when no mapping/text was found; every such
    /// exit logs its reason.
    /// </returns>
    private unsafe bool TryAnnounceEventTarget(string addonName, AtkUnitBase* addon, nint atkEventPtr, bool interrupt)
    {
        // Every early exit logs its reason (lesson from the VirtualQuery bug).
        if (atkEventPtr == 0)
        {
            _log.Info($"[Accessibility] {addonName}: AtkEvent pointer is null.");
            return false;
        }
        var evt = (AtkEvent*)atkEventPtr;
        if (!IsReadable(evt))
        {
            _log.Info($"[Accessibility] {addonName}: AtkEvent not readable: {DescribeMemory(evt)}");
            return false;
        }

        var node   = (nint)evt->Node;
        var target = (nint)evt->Target;

        var match = FindComponentForEvent(addon, node, target);
        if (match == 0)
        {
            _log.Info($"[Accessibility] {addonName}: event target not mapped: Node=0x{node:X} Target=0x{target:X}");
            return false;
        }

        // Arrow-key navigation makes the game send MouseOver to the newly
        // focused button too. That button belongs to UpdateGlobalFocus, which
        // already said the whole line; this reader only knows the first text and
        // cut it off 1 ms later with a bare number (ArmouryBoard: "Kategorie
        // Rumpf, 11." then "11", log 2026-10-10 12:36:57.321/.322). A real mouse
        // hover on any other component is still announced below.
        if (interrupt)
        {
            var stage = AtkStage.Instance();
            var focused = stage != null && stage->AtkInputManager != null
                ? stage->AtkInputManager->FocusedNode : null;
            if (IsFocusInside(focused, (AtkResNode*)match))
            {
                _log.Info($"[Accessibility] {addonName}: MouseOver auf dem Tastatur-Fokus (node id={((AtkResNode*)match)->NodeId}), Fokus-Leser zustaendig.");
                return true;
            }
        }

        var text = ReadFirstTextInComponent((AtkResNode*)match);
        var key  = ((AtkResNode*)match)->NodeId;
        if (string.IsNullOrWhiteSpace(text))
        {
            // Icon-only slots (BuddySkill Kunststücke, BuddyAction Kommandos):
            // Log 2026-09-10 — ButtonClick matches node id=6 with no text; the
            // game still bound an Action/Text tooltip at build time.
            text = ResolveBuddyIconLabel((AtkResNode*)match);
            if (string.IsNullOrWhiteSpace(text))
            {
                _log.Info($"[Accessibility] {addonName}: component matched (node id={key}) but has no text.");
                return false;
            }
        }

        // Bestienbuch: Kachel-Text ist nur „Nr. N“ — Name aus XBMPet nachziehen
        // (Log 2026-09-25: Event-Target sprach nacktes „Nr. 1“ neben dem Spam).
        if (addonName == XbmNotebookService.AddonName)
            text = _xbmNotebook.EnrichNumberLabel(text);

        if (_lastFocusByAddon.TryGetValue(addonName, out var last) && key == last.Key && text == last.Text)
            return true; // correctly identified, just unchanged - do not fall back
        _lastFocusByAddon[addonName] = (key, text);
        // MouseOver interrupts (user is navigating), ButtonClick queues -
        // a click often opens a dialog whose announcement must not be cut off.
        if (interrupt) _tolk.SpeakInterrupt(text);
        else           _tolk.Speak(text);
        _log.Info($"[Accessibility] {addonName} Fokus via Event-Target: '{text}' (node id={key})");

        // AUDIT-PROBE (V4.92): genau hier hoert der Nutzer den Volksnamen und
        // erwartet die Beschreibung. Log 2026-07-18 zeigte, dass beim Blaettern
        // KEIN "RaceGender gewaehlt" folgt (die Auswahl bleibt stehen, nur der
        // Hover wandert) - die Probe belegt, ob dabei irgendwo ein passender
        // Beschreibungstext existiert.
        if (addonName is "_CharaMakeRaceGender" or "_CharaMakeTribe")
            ProbeDescriptionLocation($"Fokus:{text}");

        return true;
    }

    /// <summary>
    /// Finds the component node the event pointers belong to. Searches depth-
    /// first (deepest match wins): a component's NodeList contains its child
    /// component NODES but not their internals, so the inner component must be
    /// checked before the outer one claims the match.
    /// </summary>
    private unsafe nint FindComponentForEvent(AtkUnitBase* addon, nint node, nint target)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var match = FindComponentForEventIn(addon->UldManager.NodeList[i], node, target, depth: 0);
            if (match != 0) return match;
        }
        return 0;
    }

    private unsafe nint FindComponentForEventIn(AtkResNode* candidate, nint node, nint target, int depth)
    {
        const int MaxDepth = 4;
        if (candidate == null || (int)candidate->Type < 1000 || depth > MaxDepth) return 0;

        var comp = ((AtkComponentNode*)candidate)->Component;
        if (comp == null || !IsReadable(comp)) return 0;

        // Inner components first - deepest match wins (e.g. list item inside list)
        for (var i = 0; i < comp->UldManager.NodeListCount; i++)
        {
            var inner = FindComponentForEventIn(comp->UldManager.NodeList[i], node, target, depth + 1);
            if (inner != 0) return inner;
        }

        var ptr = (nint)candidate;
        if (node == ptr || target == ptr) return ptr;
        for (var i = 0; i < comp->UldManager.NodeListCount; i++)
        {
            var c = (nint)comp->UldManager.NodeList[i];
            if (c != 0 && (c == node || c == target)) return ptr;
        }
        return 0;
    }

    // -- Talk --------------------------------------------------------

    // Dedup per addon: Talk keeps its window open across dialog PAGES and
    // sets its text only AFTER PostSetup - the old read-once-at-open handler
    // (ReadFirstText, ids 2-12) never caught anything (user 2026-07-11:
    // no NPC dialog was ever spoken). PostUpdate + change detection catches
    // every page; the log line finally makes the speech output diagnosable.
    private readonly Dictionary<string, string> _lastDialogTexts = [];

    // What was last SPOKEN per dialog addon (not the dedup key): lets a growing
    // subtitle announce only its new tail. Cleared when the window closes.
    private readonly Dictionary<string, string> _lastSpokenDialog = [];

    /// <summary>
    /// [Chatstimme] Sagt Talk- und _BattleTalk-Zeilen mit der Stimme ihres
    /// Chat-Kanals. Nachtraeglich gesetzt, weil dieser Leser vor den Chat-Diensten
    /// gebaut wird; null heisst Screenreader wie bisher.
    /// </summary>
    public ChatVoiceService? ChatVoice { get; set; }

    private unsafe void OnTalkUpdate(AddonEvent type, AddonArgs args)
    {
        var name = args.AddonName;
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null) return;
        if (!addon->IsVisible)
        {
            _lastDialogTexts.Remove(name);
            _lastSpokenDialog.Remove(name); // next scene starts fresh, no tail logic
            return;
        }

        // Collect per text NODE instead of one joined string: the speaker
        // name is its own text node and comes LAST in node-list order
        // (log-verified 2026-07-11: all 26 Talk pages ended in ". Miounne."
        // / ". Soldat des Klageregiments."). AddonTalk only has unnamed
        // AtkTextNode fields (ilspycmd), so the node-id probe line below is
        // the ground truth that pins the name node id permanently.
        var segments = new List<(uint Id, string Text)>();
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || node->Type != NodeType.Text) continue;
            var t = AtkText.Read((AtkTextNode*)node);
            if (!string.IsNullOrWhiteSpace(t) && t.Length > 1)
                segments.Add((node->NodeId, t));
        }
        if (segments.Count == 0) return;

        var dedupKey = string.Join("|", segments.Select(s => s.Text));
        if (_lastDialogTexts.TryGetValue(name, out var last) && last == dedupKey) return;
        _lastDialogTexts[name] = dedupKey;

        // User wish 2026-07-11: speaker name FIRST ("Miounne: text").
        // The speaker sits in its own text node whose id depends on the addon
        // (probe-verified): Talk = id 2 (log 2026-07-11 10:14), _BattleTalk = id 4
        // with the line in id 6 (log 2026-07-26 16:26, the combat-arena instructor).
        // TalkSubtitle has no speaker node. Pinned per addon so pages without a
        // speaker are never reordered wrongly.
        var nameNodeId = name switch { "Talk" => 2u, "_BattleTalk" => 4u, _ => 0u };
        string spoken;
        // The line WITHOUT the speaker's name - what the chat log carries for the
        // same speech (see the RememberSpokenVariant call at the end).
        var bareBody = string.Empty;
        var nameSeg = nameNodeId != 0 ? segments.FirstOrDefault(s => s.Id == nameNodeId) : default;
        if (nameSeg.Text != null && segments.Count >= 2)
        {
            bareBody = JoinDistinctParts(segments.Where(s => s.Id != nameNodeId).Select(s => s.Text).ToList(), ". ");
            spoken = $"{nameSeg.Text}: {bareBody}";
        }
        else
        {
            // TalkSubtitle keeps the SAME line in three text nodes (id2/id3/id4,
            // log 2026-07-18 11:20-11:34) - joining them read every subtitle
            // three times over ("Hoer hin .... Hoer hin .... Hoer hin ...").
            spoken = JoinDistinctParts(segments.Select(s => s.Text).ToList(), ". ");
        }

        // Cutscene subtitles GROW line by line inside the same node ("Hoer hin
        // ..." -> "... Fuehl es ..." -> "... Denk nach ...", log 11:20:23 ->
        // 11:20:33 -> 11:21:06). Repeating the whole text each time makes the
        // user hear the opening lines over and over, so only the new tail is
        // announced. A subtitle that does not extend the previous one (the
        // normal case: a fresh line) is unaffected and spoken in full.
        if (_lastSpokenDialog.TryGetValue(name, out var previous) && previous.Length > 0 &&
            spoken.Length > previous.Length && spoken.StartsWith(previous, StringComparison.Ordinal))
        {
            var tail = spoken[previous.Length..].TrimStart(' ', '.');
            _lastSpokenDialog[name] = spoken;
            if (tail.Length == 0) return;
            _log.Info($"[Accessibility] {name}: nur der neue Teil wird gesprochen ('{TolkService.Sanitize(tail)}')");
            spoken = tail;
        }
        else
        {
            _lastSpokenDialog[name] = spoken;
        }

        var probe = string.Join(" ", segments.Select(s => $"[id{s.Id}]='{(s.Text.Length > 40 ? s.Text[..40] + "..." : s.Text)}'"));
        _log.Info($"[Accessibility] {name} Dialog-Nodes: {probe}");
        // Die beiden Fenster, die das Spiel in den Chat spiegelt, sprechen mit der
        // Stimme dieses Chat-Kanals - sonst sagt je nach Reihenfolge mal NVDA, mal
        // die Chatstimme die Zeile, und wo das Echo nicht erkannt wird, beide
        // (Spielerin 2026-09-14). TalkSubtitle hat kein Chat-Echo und bleibt beim
        // Screenreader.
        Dalamud.Game.Text.XivChatType? mirroredKind = name switch
        {
            "Talk"        => Dalamud.Game.Text.XivChatType.NPCDialogue,
            "_BattleTalk" => Dalamud.Game.Text.XivChatType.NPCDialogueAnnouncements,
            _             => null,
        };
        if (ChatVoice != null && mirroredKind is { } kind)
            ChatVoice.SpeakDialogueWindow(spoken, kind);
        else
            _tolk.SpeakInterrupt(spoken);
        // The very same line arrives in the chat log seconds later as
        // NPCDialogue (measured 2026-08-10: window 21:01:28.852, chat 21:01:34.344,
        // and every line was read out twice). The chat reader checks the BARE
        // wording, which is not the string spoken here - so file that variant
        // too, exactly what RememberSpokenVariant exists for.
        if (bareBody.Length > 0) _tolk.RememberSpokenVariant(bareBody);
        _history.Add(MessageHistoryService.DialogueKey, spoken);
    }

    // -- Gathering (Sammel-Fenster) -----------------------------------
    //
    // Opens when the player interacts with a mining vein / tree. Node-id map
    // pinned from the "Gathering" dump 2026-07-22 (Ch=34 item rows are
    // Comp(1010) CheckBoxes). Values are plain text EXCEPT the item name, which
    // is an item-link SeString and is read via AtkText.ReadClean. Per row:
    //   id=23  item name (item link)      id=21  gather level "St. X"
    //   id=16  bonus chance %             id=10  gather chance %
    //   id=7   "Rar"  (only when it applies, i.e. node visible)
    //   id=6   "Verborgen" (dito)
    //   icon Comp(1005) id=31 -> text id=7  yield count
    // A row is filled when its name is non-empty. Header: window action verb in
    // Comp(1013) id=39 text id=3 ("Abholzen"), integrity current id=12 / max id=9.
    // Announced ONCE per open; the flag resets when the addon goes invisible.

    // Visible flag on AtkResNode.NodeFlags - matches the "V" column in the dump.
    private const int NodeVisibleFlag = 0x10;

    private bool _gatheringSpoken;

    private unsafe void OnGatheringUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null) return;
        if (!addon->IsVisible)
        {
            _gatheringSpoken = false; // next node interaction starts fresh
            return;
        }
        if (_gatheringSpoken) return;

        var items = ReadGatheringItems(addon);
        if (items.Count == 0) return; // list not populated yet - retry next frame

        _gatheringSpoken = true;

        var sb     = new StringBuilder();
        var header = BuildGatheringHeader(addon);
        if (header.Length > 0) sb.Append(header).Append(". ");
        sb.Append(items.Count).Append(AccessibilityStrings.ItemsCountLabel(items.Count));
        for (var i = 0; i < items.Count; i++)
            sb.Append(i + 1).Append(". ").Append(items[i]).Append(". ");

        var spoken = sb.ToString();
        _log.Info($"[Gather] Sammel-Fenster gelesen: {items.Count} Gegenstände, Kopf='{header}'");
        _tolk.SpeakInterrupt(spoken);
        _history.Add(MessageHistoryService.SystemKey, spoken);
    }

    /// <summary>
    /// All filled item rows of the gathering window, top to bottom, each already
    /// formatted for speech ("Ahorn-Holzscheit, Stufe 3, Menge 1, Chance 95 Prozent").
    /// </summary>
    private unsafe List<string> ReadGatheringItems(AtkUnitBase* addon)
    {
        var rows = new List<(float Y, string Text)>();
        var uld  = &addon->UldManager;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var node = uld->NodeList[i];
            if (node == null || (int)node->Type < 1000) continue; // components only
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null) continue;

            // Item rows carry BOTH the name node id=23 and the gather-% node
            // id=10; the quick-gather checkbox and the window frame do not.
            if (FindChildNode(comp, 10) == null) continue;
            var name = ReadVisibleChildText(comp, 23, clean: true);
            if (name.Length == 0) continue; // empty slot

            rows.Add((node->Y, DescribeGatheringItem(comp, name)));
        }
        return rows.OrderBy(r => r.Y).Select(r => r.Text).ToList();
    }

    /// <summary>Formats one gathering item row for speech.</summary>
    private unsafe string DescribeGatheringItem(AtkComponentBase* comp, string name)
    {
        var parts = new List<string> { _inventory.TranslateItemLabel(name) };

        // "St. X" (id=21). ASSUMPTION (in-game unverified, corroborated by the
        // dump: a higher value tracks a lower gather chance) that St. = Stufe,
        // the item's gathering level. Only the abbreviation is expanded - the
        // number stays verbatim, so a wrong label never hides the real value.
        // NOTE: "St." is the DE client's level abbreviation; matching it is
        // client-language-specific (Teil 2). The target word follows /acc lang.
        var level = ReadVisibleChildText(comp, 21);
        if (level.Length > 0) parts.Add(level.Replace("St.", AccessibilityStrings.LevelWord));

        // Yield only when it is more than one - "Menge 1" on every item is noise.
        var yield = ReadGatheringYield(comp);
        if (yield.Length > 0 && yield != "1") parts.Add(AccessibilityStrings.AmountLabel(yield));

        var chance = ReadVisibleChildText(comp, 10);
        if (chance.Length > 0) parts.Add(AccessibilityStrings.GatherChance(chance));

        // Bonus chance only when it is a real value (not 0 % / not "-").
        var bonus = ReadVisibleChildText(comp, 16);
        if (bonus.Length > 0 && bonus != "0" && bonus != "-")
            parts.Add(AccessibilityStrings.GatherBonus(bonus));

        if (IsVisibleFlag(FindChildNode(comp, 7))) parts.Add(AccessibilityStrings.GatherRare);
        if (IsVisibleFlag(FindChildNode(comp, 6))) parts.Add(AccessibilityStrings.GatherHidden);

        return string.Join(", ", parts);
    }

    /// <summary>Window action verb + node integrity, e.g. "Abholzen. Belastbarkeit 4 von 4".</summary>
    private static unsafe string BuildGatheringHeader(AtkUnitBase* addon)
    {
        var parts = new List<string>();

        var windowComp = FindTopComponent(addon, 39);
        if (windowComp != null)
        {
            var action = ReadVisibleChildText(windowComp, 3);
            if (action.Length > 0) parts.Add(action);
        }

        var current = ReadTopText(addon, 12);
        var max     = ReadTopText(addon, 9);
        if (current.Length > 0 && max.Length > 0)
            parts.Add(AccessibilityStrings.GatherIntegrity(current, max));

        return string.Join(". ", parts);
    }

    /// <summary>
    /// Yield count of a row, held in the icon Comp(1005) id=31, text id=7. That
    /// text node is NOT flagged visible in the dump (the count is painted as an
    /// icon overlay), so it is read WITHOUT the visibility gate - unlike the
    /// other row fields, which do respect it.
    /// </summary>
    private static unsafe string ReadGatheringYield(AtkComponentBase* rowComp)
    {
        var iconNode = FindChildNode(rowComp, 31);
        if (iconNode == null || (int)iconNode->Type < 1000) return string.Empty;
        var iconComp = ((AtkComponentNode*)iconNode)->Component;
        if (iconComp == null) return string.Empty;

        var n = FindChildNode(iconComp, 7);
        if (n == null || n->Type != NodeType.Text) return string.Empty;
        return AtkText.Read((AtkTextNode*)n).Trim();
    }

    /// <summary>
    /// The gathering item row whose component contains the given focused node, or
    /// null. Lets the global focus reader speak the row under the cursor via the
    /// clean <see cref="DescribeGatheringItem"/> instead of the raw item-link name.
    /// </summary>
    private unsafe bool TryReadGatheringFocusRow(AtkResNode* node, out string text)
    {
        text = string.Empty;
        var handle = _gameGui.GetAddonByName("Gathering");
        if (handle.IsNull) return false;
        var addon = (AtkUnitBase*)(nint)handle;
        if (addon == null || !addon->IsVisible) return false;

        var uld = &addon->UldManager;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var rowNode = uld->NodeList[i];
            if (rowNode == null || (int)rowNode->Type < 1000) continue;
            var comp = ((AtkComponentNode*)rowNode)->Component;
            if (comp == null) continue;
            if (FindChildNode(comp, 10) == null) continue;     // not an item row
            var name = ReadVisibleChildText(comp, 23, clean: true);
            if (name.Length == 0) continue;                    // empty slot

            if (rowNode == node || IsNodeInComponent(comp, node))
            {
                text = DescribeGatheringItem(comp, name);
                return true;
            }
        }
        return false;
    }

    // ── Sammel-Journal (GatheringNote) ────────────────────────────────

    // Node ids des Sammel-Journals, aus dem UI-Dump vom 2026-09-11 (Client EN):
    // die Liste der Gegenstaende der gewaehlten Zone ist der oberste Knoten
    // id=19 (TreeList), in einer Zeile traegt id=11 den Namen (SeString-
    // Gegenstandslink -> ReadClean), id=9 die Stufenangabe ("Lv. 1") und id=7
    // den Haken. Der Haken steckt in JEDER Zeile; sichtbar macht ihn das Spiel
    // nur bei Gegenstaenden, die schon einmal gesammelt wurden. Belegt am
    // selben Dump: sichtbar bei Copper Ore, Wind Shard, Lightning Shard, Muddy
    // Water und Bone Chip - vom Spieler als gesammelt bestaetigt -, unsichtbar
    // bei Ice Shard und Earth Shard, die er noch nie gesammelt hat.
    // Der Haken ist die EINZIGE Auskunft darueber, ob ein Gegenstand noch den
    // Bonus fuer die erste Ernte bringt - und er ist rein grafisch.
    private const string GatheringNoteAddon      = "GatheringNote";
    private const uint GatheringNoteItemListId   = 19;
    private const uint GatheringNoteRowNameId    = 11;
    private const uint GatheringNoteRowLevelId   = 9;
    private const uint GatheringNoteRowGatheredId = 7;

    /// <summary>
    /// The gathering-log item row that contains the given focused node,
    /// formatted for speech, or null. The journal lists an item's name (the
    /// window holds it as an item link, so it is read clean), its level,
    /// whether it has ever been gathered, and — from sheet lookup — place
    /// and territory so the player knows where to go.
    /// </summary>
    private unsafe bool TryReadGatheringNoteFocusRow(AtkResNode* node, out string text)
    {
        text = string.Empty;
        var handle = _gameGui.GetAddonByName("GatheringNote");
        if (handle.IsNull) return false;
        var addon = (AtkUnitBase*)(nint)handle;
        if (addon == null || !addon->IsVisible) return false;

        var list = FindTopComponent(addon, GatheringNoteItemListId);
        if (list == null) return false;

        var uld = &list->UldManager;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var rowNode = uld->NodeList[i];
            if (rowNode == null || (int)rowNode->Type < 1000) continue; // rows are components
            var comp = ((AtkComponentNode*)rowNode)->Component;
            if (comp == null) continue;
            if (FindChildNode(comp, GatheringNoteRowNameId) == null) continue; // not an item row
            var name = ReadVisibleChildText(comp, GatheringNoteRowNameId, clean: true);
            if (name.Length == 0) continue; // empty slot

            // Only the row under the cursor is spoken; the zone list and the
            // level filter beside it keep their generic reading.
            if (rowNode != node && !IsNodeInComponent(comp, node)) continue;

            text = DescribeGatheringNoteItem(comp, name);
            return text.Length > 0;
        }
        return false;
    }

    /// <summary>Formats one row of the gathering journal for speech.</summary>
    private unsafe string DescribeGatheringNoteItem(AtkComponentBase* comp, string name)
    {
        var parts = new List<string> { _inventory.TranslateItemLabel(name) };

        // "Lv. 1" is the client's own label, passed through as read - only the
        // abbreviation is expanded, exactly like the harvest window's "St.".
        // NOTE: matching "Lv." is client-language-specific (Teil 2).
        var level = ReadVisibleChildText(comp, GatheringNoteRowLevelId);
        if (level.Length > 0) parts.Add(level.Replace("Lv.", AccessibilityStrings.LevelWord));

        // The check mark is the whole answer to "is there still a first-gather
        // bonus on this item?" - so it is always said, in both directions.
        parts.Add(IsVisibleFlag(FindChildNode(comp, GatheringNoteRowGatheredId))
            ? AccessibilityStrings.GatherNoteGathered
            : AccessibilityStrings.GatherNoteNew);

        if (_gatherLog.TryDescribeLocation(name, out var place, out var area)
            && !string.IsNullOrWhiteSpace(area))
        {
            var loc = AccessibilityStrings.GatherNoteLocation(place, area);
            if (loc.Length > 0) parts.Add(loc);
        }

        return string.Join(", ", parts);
    }

    /// <summary>True if <paramref name="node"/> is one of the component's own nodes.</summary>
    private static unsafe bool IsNodeInComponent(AtkComponentBase* comp, AtkResNode* node)
    {
        if (comp == null) return false;
        var uld = &comp->UldManager;
        for (var i = 0; i < uld->NodeListCount; i++)
            if (uld->NodeList[i] == node) return true;
        return false;
    }

    // ── Sammel-Journal: Filter-Fenster (GatheringNoteSetting) ─────────
    //
    // Das Filterfenster ist ein EIGENES Addon neben dem Journal (Dump des
    // Spielers 2026-09-12, docs/dump_gatheringnote_filter_20260912.txt):
    // "Filter Settings" mit drei Ankreuzfeldern und den Knoepfen Apply/Cancel.
    // Der Spieler hatte "Display Only Recordable Items" gesetzt und danach in
    // der Stufe 6-10 nichts mehr gesehen - der Filter gehoert dem Spiel (Patch
    // 7.1), nur ANSAGBAR war er nicht: den Haken malt das Spiel als Bild.
    //
    // Aus dem Knotenbaum ist der Zustand NICHT ablesbar. In beiden Dumps trug
    // jedes Kaestchen dieselben Flags auf beiden Bildknoten (F=0x2032, beide
    // sichtbar), obwohl der Zustand sich zwischen den Dumps geaendert hatte.
    // FFXIVClientStructs fuehrt ihn als eigenes Feld (AtkComponentCheckBox
    // .IsChecked) - dasselbe, das AozNotebookService fuer die Zauber-Kacheln
    // und der generische Fokusleser fuer Konfig-Schalter liest. Darauf steht
    // die Ansage; ein Dump allein haette sie nie hergegeben.
    //
    // Zweite Beobachtung aus demselben Dump-Paar: sind die beiden unteren
    // Schalter grau (NodeFlags.Enabled geloescht, 0x2033 -> 0x2013), haengen sie
    // am oberen "Display Only Recordable Items" - das Spiel schaltet sie mit
    // ihm ab. Die Ansage nennt das, statt einen Schalter zu verschweigen, der
    // sichtbar dasteht und nichts bewirkt.
    private const string GatheringNoteSettingAddon = "GatheringNoteSetting";
    private const uint GatheringNoteEmptyTextId = 22; // Text "There are no items to display."

    /// <summary>
    /// Liest das fokussierte Ankreuzfeld der Filter-Einstellungen
    /// (<c>GatheringNoteSetting</c>): Beschriftung plus Zustand.
    ///
    /// ANLASS: die Filter waren nur ueber eine eigene Mod-Taste zu erfahren
    /// (6.08.17 auf Einfg, 6.08.18 auf Strg+Einfg). Der Spielerhinweis vom
    /// 2026-09-12 trifft den Kern besser - "besser waere ... einfach da, wo die
    /// Filter sind, ausgewaehlt / nicht ausgewaehlt". Der Zustand gehoert an das
    /// Bedienelement, auf dem der Fokus steht: dann braucht es keine Taste, die
    /// man sich merken muss, und keine, die einem anderen Fenster weggenommen
    /// wird - Einfg liegt weiter auf den HQ-Materialien, und Umschalt+F11
    /// gehoert dem NVDA-Addon "Speech History".
    ///
    /// Wortgleich zu den Konfigurationsfenstern und zur Spielersuche, inklusive
    /// des Wortes "Schalter": derselbe Bedienelementtyp muss ueberall gleich
    /// klingen.
    ///
    /// Eigene Methode statt einer Erweiterung von
    /// <see cref="TryReadPlayerSearchFocus"/> oder <see cref="TryReadConfigFocusRow"/>:
    /// beide sind auf ihr Fenster beschraenkt, und das bleibt so (siehe dort).
    /// </summary>
    private unsafe bool TryReadGatheringFilterFocus(AtkResNode* node, out string text)
    {
        text = string.Empty;
        if (node == null) return false;
        if (!string.Equals(FindAddonNameForNode(node), GatheringNoteSettingAddon, StringComparison.Ordinal))
            return false;

        // Zur naechsten Komponente hoch, den Knoten selbst mitgeprueft - der
        // Fokus sitzt mal auf dem Kollisionskind, mal auf der Komponente selbst
        // (dieselbe Messung wie in der Spielersuche).
        AtkComponentBase* comp = null;
        AtkResNode* compNode = null;
        var cur = node;
        for (var up = 0; up < 4 && cur != null; up++, cur = cur->ParentNode)
        {
            if ((int)cur->Type < 1000) continue;
            var candidate = ((AtkComponentNode*)cur)->Component;
            if (candidate == null) continue;
            comp     = candidate;
            compNode = cur;
            break;
        }
        if (comp == null || compNode == null) return false;
        if (comp->GetComponentType() != ComponentType.CheckBox) return false;

        // Dump 2026-09-12: die Beschriftung ist das Textkind (id=2) der
        // Ankreuzfeld-Komponente ("Display Only Recordable Items", ...).
        var label = GetTextFromNodeTree(compNode).Trim();
        if (string.IsNullOrWhiteSpace(label)) return false;

        var isChecked = ((AtkComponentButton*)comp)->IsChecked;
        text = $"{label}, {AccessibilityStrings.SwitchControl}, "
             + (isChecked ? AccessibilityStrings.StateOn : AccessibilityStrings.StateOff);
        // Grau heisst hier etwas Bestimmtes: die beiden unteren Schalter haengen
        // am oberen "Display Only Recordable Items" und sind ohne ihn wirkungslos
        // (Dump-Paar 2026-09-12: 0x2033 -> 0x2013). Gesagt wird es, statt den
        // Schalter zu verschweigen, der sichtbar dasteht und nichts bewirkt.
        if (((ushort)compNode->NodeFlags & (ushort)NodeFlags.Enabled) == 0)
            text = $"{text}, {AccessibilityStrings.StateDisabled}";
        return true;
    }

    /// <summary>
    /// Per-frame companion of the gathering log: says the window's own "There
    /// are no items to display." once when it appears. Until now an empty list
    /// was simply silence, and a player who had switched a filter on had no way
    /// to tell it from a broken mod. The sentence itself is read from the window
    /// and passed through in the client's words; only the hint around it is ours.
    /// </summary>
    public unsafe void GatheringNoteTick()
    {
        var ptr = _gameGui.GetAddonByName("GatheringNote");
        var addon = ptr.IsNull ? null : (AtkUnitBase*)(nint)ptr;
        if (addon == null || !addon->IsVisible)
        {
            _gatherEmptySpoken = false;
            _gatherCategorySpoken = -1;
            _gatherPaneSeen = -1;
            return;
        }

        LogGatheringNoteCategoryChange(addon);

        var empty = FindTopNode(addon, GatheringNoteEmptyTextId);
        if (!IsVisibleFlag(empty)) { _gatherEmptySpoken = false; return; }
        if (_gatherEmptySpoken) return;

        _gatherEmptySpoken = true;
        var text = AtkText.Read((AtkTextNode*)empty).Trim();
        _log.Info($"[Sammel-Journal] Leere Liste: \"{text}\"");
        _tolk.SpeakInterrupt(AccessibilityStrings.GatherNoteEmpty(text));
    }

    private bool _gatherEmptySpoken;

    // ── Node helpers (component/addon child lookup by id) ─────────────

    private static unsafe AtkResNode* FindChildNode(AtkComponentBase* comp, uint id)
    {
        if (comp == null) return null;
        var uld = &comp->UldManager;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var n = uld->NodeList[i];
            if (n != null && n->NodeId == id) return n;
        }
        return null;
    }

    private static unsafe AtkResNode* FindTopNode(AtkUnitBase* addon, uint id)
    {
        var uld = &addon->UldManager;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var n = uld->NodeList[i];
            if (n != null && n->NodeId == id) return n;
        }
        return null;
    }

    private static unsafe AtkComponentBase* FindTopComponent(AtkUnitBase* addon, uint id)
    {
        var n = FindTopNode(addon, id);
        if (n == null || (int)n->Type < 1000) return null;
        return ((AtkComponentNode*)n)->Component;
    }

    private static unsafe bool IsVisibleFlag(AtkResNode* n)
        => n != null && ((int)n->NodeFlags & NodeVisibleFlag) != 0;

    /// <summary>
    /// Reads a component's child text node by id, but only when it is visible -
    /// the "Rar"/"Verborgen"/blank-% marker nodes exist in every row and must
    /// stay silent for the items they do not apply to.
    /// </summary>
    private static unsafe string ReadVisibleChildText(AtkComponentBase* comp, uint id, bool clean = false)
    {
        var n = FindChildNode(comp, id);
        if (n == null || n->Type != NodeType.Text || !IsVisibleFlag(n)) return string.Empty;
        var t = (AtkTextNode*)n;
        return (clean ? AtkText.ReadClean(t) : AtkText.Read(t)).Trim();
    }

    /// <summary>Reads a top-level addon text node by id (visibility not required).</summary>
    private static unsafe string ReadTopText(AtkUnitBase* addon, uint id)
    {
        var n = FindTopNode(addon, id);
        if (n == null || n->Type != NodeType.Text) return string.Empty;
        return AtkText.Read((AtkTextNode*)n).Trim();
    }

    // -- ArmouryBoard (Arsenalkammer) ---------------------------------

    // Category title of the armoury chest ("Kopf", "Waffe" ...) as last
    // announced, so switching tabs speaks the new category exactly once.
    private string _lastArmouryCategory = string.Empty;

    private unsafe void OnArmouryBoardUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null) return;
        // Hidden or owned by the class list: forget the category, so the
        // window speaks it again once it is read natively.
        if (!addon->IsVisible || IsOwnedByArmouryClassList("ArmouryBoard"))
        {
            _lastArmouryCategory = string.Empty;
            return;
        }

        // Title text node id=121 (dump 2026-07-16: [5] id=121 Text V "Kopf").
        var node = addon->GetNodeById(121);
        if (node == null || node->Type != NodeType.Text) return;
        var category = AtkText.Read((AtkTextNode*)node).Trim();
        if (string.IsNullOrEmpty(category) || category == _lastArmouryCategory) return;

        var isSwitch = _lastArmouryCategory.Length > 0;
        _lastArmouryCategory = category;
        _log.Info($"[Accessibility] ArmouryBoard Kategorie: '{category}'");
        // On open the window announcer names the window first - queue the
        // initial category behind it instead of cutting it off; tab switches
        // interrupt as usual.
        if (isSwitch) _tolk.SpeakInterrupt(AccessibilityStrings.CategoryLabel(category));
        else          _tolk.Speak(AccessibilityStrings.CategoryLabel(category));
    }

    // -- Shop (Gil-Händler): Reiter Kaufen / Zurückkaufen -------------

    // Shop tab the player last heard about, "" until the window has been seen
    // after opening. The tab a visit starts on is recorded silently - the
    // window title was just spoken - and only a switch is announced.
    private string _lastShopTab = string.Empty;

    private void OnShopSetup(AddonEvent type, AddonArgs args) => _lastShopTab = string.Empty;

    /// <summary>
    /// Gil shop tab switch onto an EMPTY list. Normally the game moves the
    /// cursor straight onto the first row of the new list (log 2026-10-06
    /// 19:30:51, buy row -> buyback row in the same frame as the switch), and
    /// <see cref="PrefixShopTab"/> names the tab in front of that row. An empty
    /// list has no row to land on (the cursor goes to a textless node, log
    /// 2026-10-06 19:40:31), so the tab is spoken here with "Keine Einträge".
    /// The window shows nothing more: its Text id=15 ("Keine verkaufbaren
    /// Gegenstände.") is flagged visible on the empty buyback tab, but an
    /// ancestor stays hidden (dump 19:44:27: Res id=14, same place and size,
    /// hidden), so it is not drawn. A non-empty list is left to the focus
    /// reader: recording the tab here would take the prefix away from it.
    /// </summary>
    private unsafe void OnShopUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible) return;

        var tab = ReadCheckedRadioLabel(addon);
        if (tab.Length == 0 || tab == _lastShopTab) return;
        if (_lastShopTab.Length == 0)
        {
            _lastShopTab = tab;
            _log.Info($"[Shop] Start-Reiter: '{tab}'");
            return;
        }

        var list  = FindListInAddon(addon);
        var count = list != null ? GetListEntryCount(list) : -1;
        if (count != 0) return;

        _lastShopTab = tab;
        var spoken = $"{tab}. {AccessibilityStrings.NoEntries}";
        _log.Info($"[Shop] Reiter (leere Liste): '{spoken}'");
        _tolk.SpeakInterrupt(spoken);
    }

    /// <summary>
    /// Puts the Shop tab name in front of the first focus line after a switch
    /// ("Zurückkaufen. 25, Stahl-Bärlatschen, ..."). The game moves the cursor
    /// into the new list in the same frame, so a separate tab announcement
    /// would be cut off by that row at once. The cursor resting on the tab
    /// button itself already says the name and gets no prefix.
    /// </summary>
    private unsafe string PrefixShopTab(AtkResNode* node, string text)
    {
        if (FindAddonNameForNode(node) != "Shop") return text;
        var addon = FindAddonForNode(node);
        if (addon == null) return text;

        var tab = ReadCheckedRadioLabel(addon);
        if (tab.Length == 0 || tab == _lastShopTab) return text;

        var isSwitch = _lastShopTab.Length > 0;
        _lastShopTab = tab;
        if (!isSwitch)
        {
            _log.Info($"[Shop] Start-Reiter: '{tab}'");
            return text;
        }
        _log.Info($"[Shop] Reiter gewechselt: '{tab}'");
        if (text.StartsWith(tab, StringComparison.Ordinal)) return text;
        return $"{tab}. {text}";
    }

    // -- GrandCompanyExchange: Kategorie-Reiter -----------------------

    // Active category tab last announced, so switching speaks it once.
    private string _lastGcCategory = string.Empty;

    // Rank names behind the textless tier buttons of the seal shop.
    private readonly GrandCompanyRankText _gcRanks;
    private readonly ContentsFinderSettingText _dutySettings;

    /// <summary>
    /// Announces the active category tab of the seal shop (Waffen, Rüstung,
    /// Militärbedarf, Materialien, Besondere Artikel) when it changes. Unlike
    /// ArmouryBoard there is no shared title node - the tabs are RadioButtons
    /// (dump 2026-07-25: Comp(1008)/RadioButton, label = text child id=2), so
    /// the active one is the checked button. IsChecked = Flags bit 18
    /// (AtkComponentButton, ilspycmd 2026-07-25). The rank icons (Comp(1016))
    /// are also RadioButtons but carry no text child, so they are filtered out
    /// by the empty label.
    /// </summary>
    private unsafe void OnGrandCompanyUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible)
        {
            _lastGcCategory = string.Empty;
            return;
        }

#if DEBUG
        GcNavigationProbe(addon);
#endif

        var category = ReadCheckedRadioLabel(addon);
        if (string.IsNullOrEmpty(category) || category == _lastGcCategory) return;

        var isSwitch = _lastGcCategory.Length > 0;
        _lastGcCategory = category;
        _log.Info($"[Accessibility] GrandCompany Kategorie: '{category}'");
        // On open the window/list announcer speaks first - queue the initial
        // category behind it; a real tab switch interrupts.
        if (isSwitch) _tolk.SpeakInterrupt(AccessibilityStrings.CategoryLabel(category));
        else          _tolk.Speak(AccessibilityStrings.CategoryLabel(category));
    }

    // -- GrandCompanyRank: Rangfenster aus dem Charakter-Profil -------

    private bool _gcRankSummarySpoken;
    private int  _lastGcRankTab = -1;

    /// <summary>
    /// Speaks the Grand Company rank chart opened from Character Profile.
    /// Generic ReadAllTexts only saw top-level labels (title / company /
    /// column headers); rank names live inside Comp(1007) rows, and focus
    /// jumped to "Schließen" and cut the rest (Dump/Log 2026-09-20).
    /// Current rank = row whose image child id=2 is visible (dump marker).
    /// </summary>
    private unsafe void OnGrandCompanyRankUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible)
        {
            _gcRankSummarySpoken = false;
            _lastGcRankTab = -1;
            return;
        }

        var company = TolkService.Sanitize(ReadTopText(addon, 3)).Trim();
        var rank    = ReadMarkedGrandCompanyRank(addon);
        var tab     = ReadCheckedGcRankTabIndex(addon);
        if (string.IsNullOrWhiteSpace(company)) return; // not painted yet

        if (!_gcRankSummarySpoken)
        {
            var title = ReadWindowTitle(addon);
            if (string.IsNullOrWhiteSpace(title))
                title = AccessibilityStrings.GrandCompanyRankTitleFallback;

            var spoken = BuildGrandCompanyRankSpoken(
                AccessibilityStrings.GrandCompanyRankSummary(title, company, rank),
                hasOwnRank: !string.IsNullOrWhiteSpace(rank));
            _gcRankSummarySpoken = true;
            _lastGcRankTab = tab;
            _log.Info($"[GCRank] Oeffnung: '{spoken}'");
            _tolk.SpeakInterrupt(spoken);
            _lastFocusedNodePtr = 0;
            _lastFocusedNodeText = string.Empty;
            _lastFocusedNodeStable = string.Empty;
            return;
        }

        if (tab < 0 || tab == _lastGcRankTab) return;
        _lastGcRankTab = tab;
        var tabSpoken = BuildGrandCompanyRankSpoken(
            AccessibilityStrings.GrandCompanyRankTab(company, rank),
            hasOwnRank: !string.IsNullOrWhiteSpace(rank));
        _log.Info($"[GCRank] Reiter {tab + 1}: '{tabSpoken}'");
        _tolk.SpeakInterrupt(tabSpoken);
    }

    /// <summary>
    /// Appends next-rank and hunting-log gate lines from
    /// <see cref="GrandCompanyRank"/> / PlayerState when the painted marker
    /// shows the player's own rank (other companies have no marker).
    /// </summary>
    private string BuildGrandCompanyRankSpoken(string core, bool hasOwnRank)
    {
        if (!hasOwnRank) return core;

        var parts = new List<string> { core.TrimEnd() };
        var next = _gcRanks.NextRankName();
        if (!string.IsNullOrWhiteSpace(next))
            parts.Add(AccessibilityStrings.GrandCompanyNextRank(next));

        const byte huntRank = 2;
        if (_gcRanks.HasHuntLogGate(huntRank))
        {
            parts.Add(AccessibilityStrings.GrandCompanyHuntRankUnlocked(huntRank));
        }
        else
        {
            var gate = _gcRanks.RankNameUnlockingHuntLog(huntRank);
            if (!string.IsNullOrWhiteSpace(gate))
                parts.Add(AccessibilityStrings.GrandCompanyHuntRankNeeds(huntRank, gate));
        }

        _gcRanks.LogSource();
        return string.Join(" ", parts);
    }

    /// <summary>
    /// Rank name whose row shows the current-rank marker (image child id=2
    /// visible). Empty when viewing another company with no marker painted.
    /// </summary>
    private static unsafe string ReadMarkedGrandCompanyRank(AtkUnitBase* addon)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || (int)node->Type < 1000 || !IsEffectivelyVisible(node)) continue;
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null || comp->GetComponentType() != ComponentType.Base) continue;
            if (!IsVisibleFlag(FindChildNode(comp, 2))) continue;
            var name = ReadVisibleChildText(comp, 4);
            if (!string.IsNullOrWhiteSpace(name))
                return TolkService.Sanitize(name).Trim();
        }
        return string.Empty;
    }

    /// <summary>0-based index of the checked GC radio (left→right), or -1.</summary>
    private static unsafe int ReadCheckedGcRankTabIndex(AtkUnitBase* addon)
    {
        var radios = CollectGcRankTabRadios(addon);
        for (var i = 0; i < radios.Count; i++)
        {
            if (((AtkComponentButton*)radios[i].Comp)->IsChecked) return i;
        }
        return -1;
    }

    private static unsafe List<(nint Node, nint Comp, float X)> CollectGcRankTabRadios(AtkUnitBase* addon)
    {
        var radios = new List<(nint, nint, float)>();
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || (int)n->Type < 1000 || !IsEffectivelyVisible(n)) continue;
            var c = ((AtkComponentNode*)n)->Component;
            if (c == null || c->GetComponentType() != ComponentType.RadioButton) continue;
            // Icon-only tabs (dump: no readable label on id=2/5).
            if (!string.IsNullOrWhiteSpace(ReadComponentTextById(c, 2))) continue;
            radios.Add(((nint)n, (nint)c, n->ScreenX));
        }
        radios.Sort((a, b) => a.Item3.CompareTo(b.Item3));
        return radios;
    }

    /// <summary>
    /// Label for the icon-only Grand Company radios in GrandCompanyRank.
    /// Left→right maps to GrandCompany sheet rows 1..3 (same order as membership).
    /// </summary>
    private unsafe string ReadGcRankWindowTabFocus(AtkResNode* node)
    {
        if (node == null || FindAddonNameForNode(node) != "GrandCompanyRank") return string.Empty;
        var addon = FindAddonForNode(node);
        if (addon == null) return string.Empty;

        AtkResNode*       button = null;
        AtkComponentBase* comp   = null;
        for (var cur = node; cur != null && button == null; cur = cur->ParentNode)
        {
            if ((int)cur->Type < 1000) continue;
            var c = ((AtkComponentNode*)cur)->Component;
            if (c == null || c->GetComponentType() != ComponentType.RadioButton) continue;
            if (!string.IsNullOrWhiteSpace(ReadComponentTextById(c, 2))) return string.Empty;
            button = cur;
            comp   = c;
        }
        if (button == null || comp == null) return string.Empty;

        var radios = CollectGcRankTabRadios(addon);
        var index  = radios.FindIndex(r => r.Node == (nint)button);
        if (index < 0) return string.Empty;

        var name = LookupGrandCompanyName((uint)(index + 1));
        if (string.IsNullOrWhiteSpace(name))
            name = AccessibilityStrings.GrandCompanyTabFallback(index + 1, radios.Count);

        if (((AtkComponentButton*)comp)->IsChecked)
            name += AccessibilityStrings.SelectedSuffix;
        return name;
    }

    /// <summary>GrandCompany sheet Name with grammar placeholders stripped.</summary>
    private string LookupGrandCompanyName(uint rowId)
    {
        if (!_data.GetExcelSheet<Lumina.Excel.Sheets.GrandCompany>().TryGetRow(rowId, out var row))
            return string.Empty;
        var raw = RussianGameText.Name(_data, row, x => x.Name);
        if (raw.Contains('['))
            raw = raw.Replace("[a]", string.Empty).Replace("[p]", string.Empty).Replace("[t]", string.Empty);
        return TolkService.Sanitize(raw).Trim();
    }

#if DEBUG
    // Last probe line, so the state is logged on change instead of every frame.
    private string _lastGcProbe = string.Empty;

    /// <summary>
    /// Debug probe for the seal shop: which node the window considers marked and
    /// what the item list reports. OPEN QUESTION IT ANSWERS: in the log of
    /// 2026-08-19 the focus only ever moved between the three rank tier buttons and
    /// the list never reported an index change (one "[ListProbe] Basis" line, Sel=-1,
    /// nothing after it) - so it is unclear whether the keyboard can reach the wares
    /// at all, or whether the plugin just cannot see it. CursorTarget/FocusNode/
    /// ComponentFocusNode are the window's own fields (AtkUnitBase, ilspycmd
    /// 2026-08-19), independent of the AtkStage focus the reader uses.
    /// </summary>
    private unsafe void GcNavigationProbe(AtkUnitBase* addon)
    {
        static string Id(AtkResNode* n) => n == null ? "-" : n->NodeId.ToString();

        var list  = FindListInAddon(addon);
        var lines = list == null
            ? "Liste=keine"
            : $"Liste: Sel={list->SelectedItemIndex} Hov={list->HoveredItemIndex} "
              + $"Hov2={list->HoveredItemIndex2} Hov3={list->HoveredItemIndex3} "
              + $"Held={list->HeldItemIndex} Len={list->ListLength}";

        var probe = $"cursor={Id(addon->CursorTarget)} fokus={Id(addon->FocusNode)} "
                    + $"compfokus={Id(addon->ComponentFocusNode)} {lines}";
        if (probe == _lastGcProbe) return;
        _lastGcProbe = probe;
        _log.Info($"[GcProbe] {probe}");
    }
#endif

    /// <summary>Label of the currently checked RadioButton, or "" if none is
    /// checked yet. Scans the addon's top-level nodes; the checked button with a
    /// text label (id=2) is the active tab. Used for the seal shop categories and
    /// the gil shop's Kaufen/Zurückkaufen tabs (dump 2026-10-06: RadioButton
    /// id=4/id=5, label = text child id=2).</summary>
    private unsafe string ReadCheckedRadioLabel(AtkUnitBase* addon)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || (int)node->Type < 1000) continue;
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null) continue;
            if (comp->GetComponentType() != ComponentType.RadioButton) continue;
            if (!((AtkComponentButton*)comp)->IsChecked) continue;
            var label = TolkService.Sanitize(ReadComponentTextById(comp, 2)).Trim();
            if (!string.IsNullOrWhiteSpace(label)) return label;
        }
        return string.Empty;
    }

    /// <summary>
    /// Label for the textless rank tier buttons in the left column of the seal shop,
    /// or "" when the focus is somewhere else. Those buttons hold only Collision and
    /// NineGrid children (dump 2026-08-19, Comp(1016) NodeIds 37-42) and the game
    /// binds no tooltip to them, so without this every step through the column was
    /// silent.
    ///
    /// The position decides which tier a button is, taken from the GEOMETRY: the
    /// nodes sit in the tree in reverse order (42 down to 37), while the player sees
    /// them top to bottom as tier 1..n. The rank sheet knows how many tiers exist -
    /// if the window ever shows a different number of buttons than the sheet has
    /// tiers, the mapping is no longer certain and only the position is announced.
    /// </summary>
    private unsafe string ReadGcRankTierButton(AtkResNode* node)
    {
        if (node == null || FindAddonNameForNode(node) != "GrandCompanyExchange") return string.Empty;
        var addon = FindAddonForNode(node);
        if (addon == null) return string.Empty;

        // The focus sits on the Collision child - climb to the RadioButton around it.
        AtkResNode*       button = null;
        AtkComponentBase* comp   = null;
        for (var cur = node; cur != null && button == null; cur = cur->ParentNode)
        {
            if ((int)cur->Type < 1000) continue;
            var c = ((AtkComponentNode*)cur)->Component;
            if (c == null || c->GetComponentType() != ComponentType.RadioButton) continue;
            // The category tabs on top carry their label as text node 2 and are
            // announced by OnGrandCompanyUpdate; only the textless ones belong here.
            if (!string.IsNullOrWhiteSpace(ReadComponentTextById(c, 2))) return string.Empty;
            button = cur;
            comp   = c;
        }
        if (button == null || comp == null) return string.Empty;

        var tiers = new List<(nint Ptr, float Y)>();
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || (int)n->Type < 1000 || !IsEffectivelyVisible(n)) continue;
            var c = ((AtkComponentNode*)n)->Component;
            if (c == null || c->GetComponentType() != ComponentType.RadioButton) continue;
            if (!string.IsNullOrWhiteSpace(ReadComponentTextById(c, 2))) continue;
            tiers.Add(((nint)n, n->ScreenY));
        }
        tiers.Sort((a, b) => a.Y.CompareTo(b.Y));

        var index = tiers.FindIndex(t => t.Ptr == (nint)button);
        if (index < 0) return string.Empty;

        var expected = _gcRanks.TierCount();
        var first    = string.Empty;
        var last     = string.Empty;
        if (tiers.Count == expected) (first, last) = _gcRanks.TierRange(index + 1);
        else _log.Warning($"[GC] Stufenknoepfe: {tiers.Count} sichtbar, Rangtabelle kennt {expected} Stufen "
                          + "- Zuordnung unsicher, es wird nur die Position angesagt.");

        var text = AccessibilityStrings.GcRankTier(index + 1, tiers.Count, first, last);
        if (((AtkComponentButton*)comp)->IsChecked) text += AccessibilityStrings.SelectedSuffix;
        _log.Info($"[GC] Rangstufe {index + 1}/{tiers.Count} (Knoten {button->NodeId}): '{text}'");
        _gcRanks.LogSource();
        return text;
    }

    // -- Inventory: Taschen-Reiter -----------------------------------

    // Active bag tab last announced, so switching speaks it once.
    private string _lastInventoryTab = string.Empty;

    /// <summary>
    /// Announces the active bag tab of the standard inventory ("Tasche 1".."4")
    /// when it changes - the four numbered tabs plus one unlabeled tab are
    /// RadioButtons (dump 2026-07-31: Comp(1001)/RadioButton, label = text child
    /// id=2). The active one is the checked button (IsChecked = AtkComponentButton
    /// Flags bit 18). Same eingabe-agnostic pattern as GrandCompanyExchange, so it
    /// fires no matter how the tab is switched (click, key, gamepad).
    /// </summary>
    private unsafe void OnInventoryUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible)
        {
            _lastInventoryTab = string.Empty;
            return;
        }

        // The category list ignores bag tabs; their names would only queue
        // behind its opening sentence.
        if (IsOwnedByInventoryList("Inventory")) return;

        var tab = ReadCheckedInventoryTab(addon);
        if (string.IsNullOrEmpty(tab) || tab == _lastInventoryTab) return;

        var isSwitch = _lastInventoryTab.Length > 0;
        _lastInventoryTab = tab;
        _log.Info($"[Inventory] Aktiver Reiter: '{tab}'");
        // On open the item/window announcer speaks first - queue the initial tab
        // behind it; a real tab switch interrupts.
        if (isSwitch) _tolk.SpeakInterrupt(tab);
        else          _tolk.Speak(tab);
    }

    /// <summary>The spoken label of the currently checked bag tab, or "" if none
    /// is checked yet. A numbered tab reads "Tasche &lt;n&gt;"; the game's one
    /// unlabeled tab falls back to a neutral phrase rather than a made-up number.</summary>
    private unsafe string ReadCheckedInventoryTab(AtkUnitBase* addon)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || (int)node->Type < 1000) continue;
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null || comp->GetComponentType() != ComponentType.RadioButton) continue;
            if (!((AtkComponentButton*)comp)->IsChecked) continue;
            var label = TolkService.Sanitize(ReadComponentTextById(comp, 2)).Trim();
            return string.IsNullOrWhiteSpace(label)
                ? AccessibilityStrings.InventoryTabOther
                : AccessibilityStrings.InventoryTab(label);
        }
        return string.Empty;
    }

    // -- Buddy (Mitstreiter / Begleit-Chocobo) -------------------------

    private bool _buddySummarySpoken;
    private int  _lastBuddyTabIndex = -1;
    private string _lastBuddyTabLabel = string.Empty;

    // Skills tab (child addon BuddySkill): last branch line spoken, and whether
    // this opening of the tab has had its ranks said. Empty/false while the tab
    // is closed - see ReadBuddySkillBranches and OnBuddySkillUpdate.
    private string _lastBuddySkillBranches = string.Empty;
    private bool   _buddySkillBranchesSpoken;

    /// <summary>
    /// True while the Mitstreiter (<c>Buddy</c>) window is open and drawn.
    /// The mod key uses this to choose between open and re-read.
    /// </summary>
    public unsafe bool IsCompanionWindowOpen
    {
        get
        {
            var ptr = _gameGui.GetAddonByName("Buddy");
            return !ptr.IsNull && ((AtkUnitBase*)(nint)ptr)->IsVisible;
        }
    }

    /// <summary>
    /// On-demand re-read of the open Mitstreiter window (mod key). Uses the
    /// same summary path as the automatic open announcement.
    /// </summary>
    public unsafe void AnnounceCompanionWindow()
    {
        var ptr = _gameGui.GetAddonByName("Buddy");
        if (ptr.IsNull)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.CompanionWindowEmpty);
            return;
        }

        var addon = (AtkUnitBase*)(nint)ptr;
        if (!addon->IsVisible)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.CompanionWindowEmpty);
            return;
        }

        var buddy = (AddonBuddy*)addon;
        var tabLabel = ReadBuddyTabLabel(buddy, buddy->TabIndex);
        var summary = BuildBuddyWindowSummary(addon, tabLabel);
        if (string.IsNullOrWhiteSpace(summary))
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.CompanionWindowEmpty);
            return;
        }

        _buddySummarySpoken = true;
        _lastBuddyTabIndex = buddy->TabIndex;
        _lastBuddyTabLabel = tabLabel;
        _log.Info($"[Buddy] Taste: '{summary}'");
        _tolk.SpeakInterrupt(summary);
        _history.Add(MessageHistoryService.SystemKey, summary);
    }

    /// <summary>
    /// Mitstreiter window: one open summary (name, rank/XP, HP, summon time,
    /// active tab) and interrupt on radio-tab switches. Data from
    /// <see cref="ChocoboCompanionReading"/> + <c>BuddyNumberArray</c> while the
    /// window is open (array is fresh then — dump 2026-09-10). Tabs via
    /// <c>AddonBuddy.TabIndex</c> / checked radio label (ClientStructs).
    /// </summary>
    private unsafe void OnBuddyUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible)
        {
            _buddySummarySpoken = false;
            _lastBuddyTabIndex = -1;
            _lastBuddyTabLabel = string.Empty;
            return;
        }

        var buddy = (AddonBuddy*)addon;
        var tabIndex = buddy->TabIndex;
        var tabLabel = ReadBuddyTabLabel(buddy, tabIndex);

        if (!_buddySummarySpoken)
        {
            var summary = BuildBuddyWindowSummary(addon, tabLabel);
            if (string.IsNullOrWhiteSpace(summary)) return; // not ready yet

            _buddySummarySpoken = true;
            _lastBuddyTabIndex = tabIndex;
            _lastBuddyTabLabel = tabLabel;
            _log.Info($"[Buddy] Oeffnung: '{summary}'");
            _tolk.SpeakInterrupt(summary);
            _history.Add(MessageHistoryService.SystemKey, summary);
            return;
        }

        if (tabIndex == _lastBuddyTabIndex && tabLabel == _lastBuddyTabLabel)
            return;
        if (string.IsNullOrWhiteSpace(tabLabel)) return;

        _lastBuddyTabIndex = tabIndex;
        _lastBuddyTabLabel = tabLabel;

        // Switching onto the skills tab is what makes those ranks readable, so
        // they go into the same sentence as the tab name - otherwise the tab
        // would announce itself without its content. Empty for every other tab,
        // and empty again the moment the skills tab goes away.
        var skillBranches = ReadBuddySkillBranches();
        _lastBuddySkillBranches   = skillBranches;
        _buddySkillBranchesSpoken = skillBranches.Length > 0;
        var tabLine = skillBranches.Length > 0
            ? $"{tabLabel}. {AccessibilityStrings.BuddySkillBranches(skillBranches)}."
            : tabLabel;

        _log.Info($"[Buddy] Reiter: '{tabLine}' (index={tabIndex})");
        _tolk.SpeakInterrupt(tabLine);
    }

    /// <summary>
    /// One spoken sentence for the open Mitstreiter window, or empty if the
    /// companion / painted numbers are not ready yet.
    /// </summary>
    private unsafe string BuildBuddyWindowSummary(AtkUnitBase* addon, string tabLabel)
    {
        var title = ReadWindowTitle(addon);
        if (string.IsNullOrWhiteSpace(title))
            title = AccessibilityStrings.BuddyWindowTitleFallback;

        var snap = ChocoboCompanionReading.Read(_data, _log);
        if (snap.Rank <= 0 && string.IsNullOrWhiteSpace(snap.Name))
            return AccessibilityStrings.BuddyWindowNoCompanion(title);

        // While Buddy is visible the number array matches the painted bars
        // (dump 2026-09-10: LP 799/799, Zeit 24:23 / 60:00). Prefer it for HP
        // and summon time; fall back to omitting those parts if still zero.
        var num = BuddyNumberArray.Instance();
        int hpCur = 0, hpMax = 0, timeCur = 0, timeMax = 0;
        if (num != null)
        {
            hpCur = num->CurrentHP;
            hpMax = num->MaxHP;
            timeCur = num->RemaningSummonTime;
            timeMax = num->MaxSummonTime;
        }

        // Wait one more frame if rank is set but bars still empty (first paint).
        if (snap.Rank > 0 && hpMax <= 0 && timeMax <= 0 && !snap.ArrayFresh)
            return string.Empty;

        var rankPart = FormatBuddyRankPart(snap);
        var name = string.IsNullOrWhiteSpace(snap.Name)
            ? string.Empty
            : TolkService.Sanitize(snap.Name).Trim();

        var ui = FFXIVClientStructs.FFXIV.Client.Game.UI.UIState.Instance();
        int skillPoints = ui != null ? ui->Buddy.CompanionInfo.SkillPoints : 0;

        // The skills tab paints its own child addon; its branch ranks are part of
        // what the window says, so they belong into the one sentence. Saying them
        // here also arms the change detector below, which would otherwise repeat
        // the ranks the moment the window opens.
        var skillBranches = ReadBuddySkillBranches();
        _lastBuddySkillBranches   = skillBranches;
        _buddySkillBranchesSpoken = skillBranches.Length > 0;

        return AccessibilityStrings.BuddyWindowSummary(
            title,
            name,
            rankPart,
            hpCur,
            hpMax,
            timeCur,
            timeMax,
            skillPoints,
            tabLabel,
            skillBranches);
    }

    /// <summary>Rank / XP clause shared wording with the chocobo hotkey.</summary>
    private static string FormatBuddyRankPart(ChocoboCompanionReading.Snapshot snap)
    {
        var starText = snap.Stars > 0 ? AccessibilityStrings.ChocoboStars(snap.Stars) : string.Empty;
        if (snap.NeededXp == 0)
            return AccessibilityStrings.ChocoboRankMax(snap.Rank) + starText;
        if (snap.NeededXp > 0)
        {
            var left = snap.NeededXp > snap.CurrentXp ? snap.NeededXp - snap.CurrentXp : 0;
            return AccessibilityStrings.ChocoboRankExpLeft(snap.Rank, left) + starText;
        }
        if (snap.Rank > 0)
            return AccessibilityStrings.ChocoboRankExpOnly(snap.Rank, snap.CurrentXp) + starText;
        return string.Empty;
    }

    /// <summary>
    /// Label of the active Mitstreiter tab from the checked radio, else the
    /// radio at <paramref name="tabIndex"/>, else empty.
    /// </summary>
    private static unsafe string ReadBuddyTabLabel(AddonBuddy* buddy, int tabIndex)
    {
        var radios = buddy->RadioButtons;
        for (var i = 0; i < radios.Length; i++)
        {
            var rb = radios[i].Value;
            if (rb == null) continue;
            if (!rb->AtkComponentButton.IsChecked) continue;
            var textNode = rb->AtkComponentButton.ButtonTextNode;
            var label = textNode != null
                ? TolkService.Sanitize(AtkText.Read(textNode)).Trim()
                : string.Empty;
            if (!string.IsNullOrWhiteSpace(label)) return label;
            label = TolkService.Sanitize(ReadComponentTextById((AtkComponentBase*)rb, 2)).Trim();
            if (!string.IsNullOrWhiteSpace(label)) return label;
        }

        if (tabIndex >= 0 && tabIndex < radios.Length)
        {
            var rb = radios[tabIndex].Value;
            if (rb != null)
            {
                var textNode = rb->AtkComponentButton.ButtonTextNode;
                var label = textNode != null
                    ? TolkService.Sanitize(AtkText.Read(textNode)).Trim()
                    : string.Empty;
                if (!string.IsNullOrWhiteSpace(label)) return label;
                label = TolkService.Sanitize(ReadComponentTextById((AtkComponentBase*)rb, 2)).Trim();
                if (!string.IsNullOrWhiteSpace(label)) return label;
            }
        }

        return string.Empty;
    }

    // -- Mitstreiter: Kunststuecke-Reiter (Zweig-Stufen) ---------------

    private const string BuddySkillAddon = "BuddySkill";

    private const uint BuddySkillBranchName  = 3; // "Атакующий"
    private const uint BuddySkillBranchLevel = 4; // "Уровень 0"

    /// <summary>
    /// The branch ranks the skills tab shows, joined for speech, or empty while
    /// that tab is not on screen - empty means the caller says nothing rather
    /// than guess. Every branch is a Base block carrying its name in text id=3
    /// and its rank in text id=4 (dump 2026-09-14: "Атакующий" / "Уровень 0");
    /// the blocks are picked by that id pair and not by node id, so a layout
    /// change cannot silently swap two branches. Node order is the game's order.
    /// </summary>
    private unsafe string ReadBuddySkillBranches()
    {
        if (!IsAddonVisible(BuddySkillAddon)) return string.Empty;

        var ptr = _gameGui.GetAddonByName(BuddySkillAddon);
        if (ptr.IsNull) return string.Empty;
        var addon = (AtkUnitBase*)(nint)ptr;

        var branches = new List<string>();
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || (int)n->Type < 1000 || !IsEffectivelyVisible(n)) continue;
            var comp = ((AtkComponentNode*)n)->Component;
            if (comp == null || comp->GetComponentType() != ComponentType.Base) continue;

            var name  = TolkService.Sanitize(ReadComponentTextById(comp, BuddySkillBranchName)).Trim();
            var level = TolkService.Sanitize(ReadComponentTextById(comp, BuddySkillBranchLevel)).Trim();
            if (name.Length == 0 || level.Length == 0) continue;
            branches.Add(AccessibilityStrings.BuddySkillBranch(name, level));
        }

        return branches.Count == 0 ? string.Empty : string.Join(", ", branches);
    }

    /// <summary>
    /// The skills tab repaints while it is open, and a bought skill raises one of
    /// the ranks - which is exactly the moment the player needs the line. Sounds
    /// only on a change: the opening announcement and the tab switch already
    /// carried the ranks, so those readings stay quiet. A reading nothing has
    /// said yet - the tab was painted after its tab switch, so the switch found
    /// it empty - is spoken here instead. Not an interrupt: it must queue behind
    /// whatever is being said rather than cut it.
    /// </summary>
    private unsafe void OnBuddySkillUpdate(AddonEvent type, AddonArgs args)
    {
        var branches = ReadBuddySkillBranches();
        if (branches.Length == 0)
        {
            _lastBuddySkillBranches   = string.Empty;
            _buddySkillBranchesSpoken = false;
            return;
        }

        if (_buddySkillBranchesSpoken && branches == _lastBuddySkillBranches) return;

        _lastBuddySkillBranches   = branches;
        _buddySkillBranchesSpoken = true;
        var line = AccessibilityStrings.BuddySkillBranches(branches) + ".";
        _log.Info($"[Buddy] Zweige: '{line}'");
        _tolk.Speak(line);
    }

    // -- Character (Charakter-Fenster, Taste C) -----------------------

    private int _lastCharacterTabIndex = -1;
    private bool _characterNotReadyLogged;

    /// <summary>
    /// Character window tabs (Attributes / Profile / Classes / Reputation).
    /// Keyboard focus on a tab radio used to speak the label without changing
    /// <see cref="AddonCharacter.TabIndex"/>, so the gearset panel kept reading
    /// as if nothing switched (User 2026-09-20). Activating via SetTab syncs
    /// content; announcement follows the real TabIndex change.
    /// </summary>
    private unsafe void OnCharacterUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible)
        {
            _lastCharacterTabIndex = -1;
            _characterNotReadyLogged = false;
            _pendingCharacterTabHeader = string.Empty;
            _characterTabHeaderNode    = 0;
            return;
        }

        var character = (AddonCharacter*)addon;

        // The game updates the window once before OnSetup ran (log 2026-10-06:
        // PostUpdate 50 ms before PostSetup). TabIndex/TabCount still hold
        // defaults then (0 of 3), which was spoken as "Attribute, Registerkarte
        // 1 von 3" on every open. IsReady is ClientStructs' "OnSetup was called".
        if (!addon->IsReady)
        {
            if (!_characterNotReadyLogged)
            {
                _characterNotReadyLogged = true;
                _log.Info($"[Character] Noch nicht bereit (IsReady=false), TabIndex={character->TabIndex} " +
                          $"TabCount={character->TabCount} - keine Ansage.");
            }
            return;
        }
        var focusedTab = FindFocusedCharacterTabIndex(character);
        if (focusedTab >= 0 && focusedTab != character->TabIndex)
        {
            _log.Info($"[Character] SetTab {focusedTab} (Fokus auf Reiter, TabIndex war {character->TabIndex})");
            character->SetTab(focusedTab);
        }

        var tabIndex = character->TabIndex;
        if (tabIndex == _lastCharacterTabIndex) return;
        if (tabIndex < 0 || tabIndex >= character->TabCount) return;

        _lastCharacterTabIndex = tabIndex;
        var label = ReadCharacterTabLabel(character, tabIndex);
        if (string.IsNullOrWhiteSpace(label))
            label = AccessibilityStrings.CharacterTabFallback(tabIndex);

        var spoken = AccessibilityStrings.CharacterTabHeader(label, tabIndex + 1, character->TabCount)
            + ". " + AccessibilityStrings.TableHint(AccessibilityStrings.SpokenKeyLabel(_config.KeyReadTable));
        _log.Info($"[Character] Registerkarte: '{spoken}'");
        _tolk.SpeakInterrupt(spoken);

        // The game moves the cursor into the new tab 20-40 ms later ("Stärke",
        // "Andere Titel", or "Weggesteckte Waffen/Werkzeuge anzeigen" for the
        // reputation tab - log 2026-10-06 17:57-17:58), and that interrupting
        // focus line cut the tab name off. The focus reader now folds the header
        // into that line instead. No focus-dedup reset any more: when the cursor
        // stays on the gearset list, re-reading it would cut the header too.
        _pendingCharacterTabHeader = spoken;
        _characterTabHeaderNode    = 0;
    }

    // Tab header waiting for the first focus line after a tab switch, and the
    // node that line was spoken for (0 = none yet). See PrefixCharacterTabHeader.
    private string _pendingCharacterTabHeader = string.Empty;
    private nint   _characterTabHeaderNode;

    /// <summary>
    /// Puts the pending Character tab header in front of the first focus line
    /// after a tab switch, so the cursor landing in the new tab no longer cuts
    /// the tab name off. The same node keeps the prefix while its text settles
    /// ("Stärke" -> "Stärke 29" one frame later); any other node ends it.
    /// </summary>
    private unsafe string PrefixCharacterTabHeader(AtkResNode* node, string text)
    {
        if (_pendingCharacterTabHeader.Length == 0) return text;

        if (_characterTabHeaderNode == 0 || _characterTabHeaderNode == (nint)node)
        {
            var addonName = FindAddonNameForNode(node);
            if (addonName == "Character" || addonName == "CharacterRepute"
                || CharacterTabAddons.Contains(addonName))
            {
                _characterTabHeaderNode = (nint)node;
                return $"{_pendingCharacterTabHeader}. {text}";
            }
        }

        _pendingCharacterTabHeader = string.Empty;
        _characterTabHeaderNode    = 0;
        return text;
    }

    /// <summary>Which Character tab radio contains the stage focus, or -1.</summary>
    private static unsafe int FindFocusedCharacterTabIndex(AddonCharacter* character)
    {
        var stage = AtkStage.Instance();
        if (stage == null || stage->AtkInputManager == null) return -1;
        var focus = stage->AtkInputManager->FocusedNode;
        if (focus == null) return -1;

        var tabs = character->Tabs;
        for (var i = 0; i < tabs.Length; i++)
        {
            var radio = tabs[i].Value;
            if (radio == null) continue;
            // ClientStructs: OwnerNode ancestry (ilspycmd AtkComponentBase).
            if (((AtkComponentBase*)radio)->IsOwnerNodeAncestorOf(focus)) return i;
        }
        return -1;
    }

    /// <summary>True when global focus sits on a Character window tab radio.</summary>
    private unsafe bool IsCharacterTabRadioFocus(AtkResNode* node)
    {
        if (node == null) return false;
        if (FindAddonNameForNode(node) != "Character") return false;
        var ptr = _gameGui.GetAddonByName("Character");
        if (ptr.IsNull) return false;
        return FindFocusedCharacterTabIndex((AddonCharacter*)(nint)ptr) >= 0;
    }

    private static unsafe string ReadCharacterTabLabel(AddonCharacter* character, int tabIndex)
    {
        var tabs = character->Tabs;
        if (tabIndex < 0 || tabIndex >= tabs.Length) return string.Empty;
        var rb = tabs[tabIndex].Value;
        if (rb == null) return string.Empty;

        var textNode = rb->AtkComponentButton.ButtonTextNode;
        if (textNode != null)
        {
            var label = TolkService.Sanitize(AtkText.Read(textNode)).Trim();
            if (!string.IsNullOrWhiteSpace(label)) return label;
        }
        return TolkService.Sanitize(ReadComponentTextById((AtkComponentBase*)rb, 2)).Trim();
    }

    // -- MountNoteBook: Ansichts-Reiter + Seite -----------------------

    // Last announced view/page, so a switch speaks once. -1 = nothing yet.
    private int _lastMountView = -1;
    private int _lastMountPage = -1;

    /// <summary>
    /// Announces the mount guide's active view tab (Favoriten/Alle/Suche) and
    /// page when they change. The three views map to AddonMinionMountBase.
    /// ViewType (Favorites=1, Normal=2, Search=3, ilspycmd 2026-07-26); the page
    /// is CurrentSelection->Page (0-based). Both come from the agent, which the
    /// probe proved follows navigation - the on-screen tabs are icon-only radio
    /// buttons with no readable label.
    /// </summary>
    private unsafe void OnMountNoteBookUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible)
        {
            _lastMountView = -1;
            _lastMountPage = -1;
            return;
        }

        var agent = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentMountNoteBook.Instance();
        if (agent == null) return;

        var view = (int)agent->ViewType;
        var page = agent->CurrentSelection != null ? (int)agent->CurrentSelection->Page : 0;

        // View change wins - name the tab. On open (_lastMountView < 0) queue
        // behind the window announcer; a real switch interrupts.
        if (view != _lastMountView)
        {
            var isSwitch = _lastMountView >= 0;
            _lastMountView = view;
            _lastMountPage = page;               // a view switch resets the page silently
            var label = view switch
            {
                1 => AccessibilityStrings.MountViewFavorites,
                2 => AccessibilityStrings.MountViewNormal,
                3 => AccessibilityStrings.MountViewSearch,
                _ => string.Empty,
            };
            if (string.IsNullOrEmpty(label)) return;
            _log.Info($"[Mount] Ansicht={view} ('{label}')");
            if (isSwitch) _tolk.SpeakInterrupt(label);
            else          _tolk.Speak(label);
            return;
        }

        // Same view, page turned - announce "Seite X" (1-based).
        if (page != _lastMountPage)
        {
            _lastMountPage = page;
            _log.Info($"[Mount] Seite={page + 1}");
            _tolk.SpeakInterrupt(AccessibilityStrings.MountPage(page + 1));
        }
    }

    // -- SelectYesno -------------------------------------------------

    private unsafe void OnYesNoOpen(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null) return;
        _yesNoHoldWatch = false;
        (_ynConfirmLabel, _ynCancelLabel) = ReadYesNoLabels(addon);
        _lastYesNoText = string.Empty;
        var question = ReadYesNoQuestion(addon);
        var buttons = AccessibilityStrings.DialogButtons(_ynConfirmLabel, _ynCancelLabel);
        _log.Info($"[Accessibility] SelectYesno offen: Frage='{question}' Buttons=[{_ynConfirmLabel}|{_ynCancelLabel}]");
        _tolk.SpeakInterrupt(string.IsNullOrWhiteSpace(question) ? buttons : $"{question} {buttons}");
        _dialogOpenedAt = DateTime.UtcNow;
        _yesNoPress = YesNoPress.None;
        _holdConfirmActive = false;
    }

    /// <summary>
    /// Reads the two button labels of a SelectYesno dialog fresh from its nodes.
    /// Verified via dump 2026-07-09 21:32: the visible labeled buttons are the
    /// Comp(1005) nodes id=8 ("Ok") and id=11 ("Abbrechen"); the HoldButton
    /// variants (ids 9/12/15) are invisible duplicates. ULD node ids are static,
    /// only the texts change per dialog.
    /// MAPPING ASSUMPTION (test pending, see STATUS.md): id=8 = callback index 0
    /// (confirm side), id=11 = index 1 (cancel side) - consistent with the
    /// previously verified Ja=0/Nein=1 behavior. Falls back to Ja/Nein.
    /// </summary>
    private unsafe (string Confirm, string Cancel) ReadYesNoLabels(AtkUnitBase* addon)
    {
        string confirm = AccessibilityStrings.YesWord, cancel = AccessibilityStrings.NoWord;
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || (int)n->Type < 1000) continue;
            var t = ReadFirstTextInComponent(n);
            if (string.IsNullOrWhiteSpace(t)) continue;
            if (n->NodeId == 8)  confirm = t;
            if (n->NodeId == 11) cancel  = t;
        }
        return (confirm, cancel);
    }

    private void OnYesNoReceive(AddonEvent type, AddonArgs args)
    {
        if (args is not AddonReceiveEventArgs recv) return;
        _log.Info($"[Accessibility] SelectYesno Event: type={recv.AtkEventType} param={recv.EventParam}");
        // Native Num0/controller/mouse presses need the same result check as Enter.
        if ((int)recv.AtkEventType == (int)AtkEventType.ButtonClick && recv.EventParam is 0 or 1 or 2)
        {
            unsafe
            {
                var addon = (AtkUnitBase*)(nint)args.Addon;
                if (addon == null || !addon->IsVisible) return;
                RecordYesNoPress(addon, (int)recv.EventParam);
            }
        }
    }

    // -- Struktur-Probe für ein einzelnes Addon ------------------------

    /// <summary>
    /// Logs all visible texts of one addon with their node ids ([Probe]
    /// lines). Ground-truth collector: the quest tracker (_ToDoList) shows
    /// the CURRENT OBJECTIVE of every accepted quest - the user asked for
    /// quest descriptions in the browser (2026-07-11) and the tracker is the
    /// game's own always-current source. Structure unknown until this probe
    /// delivers; do NOT build a reader on guesses.
    /// </summary>
    public unsafe void ProbeAddonTexts(string name)
    {
        var ptr = _gameGui.GetAddonByName(name);
        if (ptr.IsNull)
        {
            _log.Info($"[Probe] {name}: Addon existiert nicht.");
            return;
        }
        var addon = (AtkUnitBase*)(nint)ptr;
        if (!addon->IsVisible)
        {
            _log.Info($"[Probe] {name}: unsichtbar.");
            return;
        }
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null) continue;
            if (n->Type == NodeType.Text && n->IsVisible())
            {
                var t = AtkText.Read((AtkTextNode*)n).Trim();
                if (t.Length > 1) _log.Info($"[Probe] {name} id={n->NodeId}: '{t}'");
                continue;
            }
            if ((int)n->Type < 1000) continue;
            var comp = ((AtkComponentNode*)n)->Component;
            if (comp == null) continue;
            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                var child = comp->UldManager.NodeList[j];
                if (child == null || child->Type != NodeType.Text || !child->IsVisible()) continue;
                var t = AtkText.Read((AtkTextNode*)child).Trim();
                if (t.Length > 1) _log.Info($"[Probe] {name} id={n->NodeId}/{child->NodeId} CT={(int)comp->GetComponentType()}: '{t}'");
            }
        }
    }

    // -- Globaler UI-Fokus (AtkInputManager.FocusedNode) --------------

    // The game tracks THE keyboard/gamepad-focused UI node globally:
    // AtkStage.Instance()->AtkInputManager->FocusedNode (@6272, ilspycmd
    // 2026-07-11). Reading it directly covers every keyboard-navigable
    // window (dialog buttons, options controls) without per-addon flag
    // guessing - the user pressed left/right in Ok/Cancel dialogs several
    // times and NEITHER our key handler NOR any node flag registered it.
    private nint   _lastFocusedNodePtr;
    private string _lastFocusedNodeText = string.Empty;
    // Same text with every running clock blanked out - see StripLiveClocks. This
    // and NOT _lastFocusedNodeText is what the dedup below compares, so a ticking
    // countdown inside an otherwise unchanged line cannot re-trigger the reader.
    private string _lastFocusedNodeStable = string.Empty;
    private string _lastFocusedItemName = string.Empty;
    // Item sheet row of the focused slot (0 = focus is not on a resolved item);
    // set by ResolveFocusedItemName so the description dwell can look it up.
    private uint   _lastFocusedItemId;

    // ActionMenu (Aktionen & Talente): the name+level is spoken the instant the
    // focus lands; the long skill description is only queued after the focus has
    // dwelled on the SAME skill for ActionDescDwellSeconds (user choice
    // 2026-07-31), so quickly scanning the list never drowns in descriptions.
    private uint _actionDwellId;          // action id the dwell clock is timing (0 = none)
    private DetailKind _actionDwellKind;  // identical ids in different sheets are different entries
    private long _actionDwellTick;        // Stopwatch timestamp the focus reached it
    private bool _actionDwellDescSpoken;  // description already queued for this dwell?
    private const double ActionDescDwellSeconds = 0.4;
    // Traits without an Action-tooltip binding (Log 2026-09-14 Eigenschaften):
    // dwell keyed by panel name; description comes from the ActionDetail addon.
    private string _actionDetailDwellKey = string.Empty;
    // When the ActionDetail panel still shows the previous trait, wait a few
    // frames rather than attaching the wrong "St. N" (same idea as item defer).
    private nint _actionDetailDeferNode;
    private int  _actionDetailDeferFrames;
    private const int ActionDetailDeferMaxFrames = 8;

    // Charakterauswahl: Detail-Panel aktualisiert sich ~15 ms nach der List-Nav
    // (Log 2026-09-14 16:30). Pending Name warten, bis _CharaSelectInfo den
    // gleichen Namen zeigt, dann Job+Ort aus _CharaSelectDetail anhaengen.
    private string _charaSelectPendingName = string.Empty;
    private int    _charaSelectDeferFrames;
    private string _charaSelectLastSpoken = string.Empty;
    private const int CharaSelectDeferMaxFrames = 8;

    // Zauberbuch der Blaumagie: gleiche Aufteilung wie beim Skill-Fenster. Name
    // und Nummer kommen sofort, die langen Werte und die Beschreibung erst, wenn
    // der Fokus kurz stehen bleibt - ein Raster mit 124 Zaubern waere sonst nicht
    // durchblaetterbar. Der Zauber wird beim Fokuswechsel gemerkt, damit der
    // Verweil-Teil ihn nicht ein zweites Mal aufloesen muss.
    private string    _lastAozOverview = string.Empty; // zuletzt gesagter Ueberblick des Zauberbuchs
    private AozSpell? _aozDwellSpell;     // Zauber, auf dem die Uhr laeuft (null = keiner)
    private long      _aozDwellTick;      // Zeitstempel, seit wann der Fokus dort steht
    private bool      _aozDwellSpoken;    // Details fuer dieses Verweilen schon gesagt?

    // Bestienbuch: Nummer/Name/Fundort sofort; Beschreibung beim Verweilen
    // (wie AOZ — sonst ertraenkt die Beschreibung das Raster).
    private byte _xbmDwellNumber;   // 0 = keines
    private long _xbmDwellTick;
    private bool _xbmDwellSpoken;

    // Item slots (bags, armoury, shop, hand-over): the name+count is spoken the
    // instant the focus lands; the tooltip DESCRIPTION is only queued after the
    // focus has dwelled on the SAME item for the same interval (user choice
    // 2026-07-31, mirrors the skill window) - so quickly scanning the bag never
    // drowns in descriptions. RefreshItemFocus resets this state when the slot,
    // contents or page changes, even if the game reuses the same node pointer.
    // Owned inventory/armoury slots use the native display sort map; other
    // windows allow AgentItemDetail a short, bounded catch-up interval.
    private nint _itemDeferNode;
    private int  _itemDeferFrames;
    private int  _itemDeferBudget = ItemDeferMaxFrames;
    private bool _itemSlotDeferring;    // set while this frame must not announce yet
    private uint _lastSpokenSlotItemId; // item the PREVIOUS focus announced
    private const int ItemDeferMaxFrames = 4;
    // Do not spend half a second waiting for a keyboard tooltip that may never
    // open. This budget only applies to the remaining agent-based windows.
    private const int ItemDeferOpeningFrames = 4;

    private uint _itemDwellId;            // item id the dwell clock is timing (0 = none)
    private long _itemDwellTick;          // Stopwatch timestamp the focus reached it
    private bool _itemDwellDescSpoken;    // description already queued for this dwell?

    // Was the focused item's NAME actually spoken? A description must never
    // arrive on its own: the quest-reward window suppresses the name while the
    // game auto-cycles focus across its slots (see UpdateGlobalFocus), and a
    // description under that silence would be an announcement without a subject.
    // Latched at the moment the name is spoken - a frame flag would not survive,
    // because the dwell fires ~0.4 s later, long after a tapped key was released.
    private bool _itemDwellArmed;

    // Set while the focus stands on a resolved shop row. Kept as fields, not
    // locals: the dwell runs on later frames, long after the focus-change frame
    // that read the row.
    private bool _shopRowItemActive;
    private uint _shopRowPrice;

    // JournalRewardItem choice rows print the item name as text. The icon
    // resolver misses them (log 2026-10-31 16:02: weapons spoken as the bare
    // name, no Item-Slot line). The stat line is attached from that name, and
    // the flag stays up so the description dwell can follow on later frames.
    private bool _questRewardItemActive;

    // Zuletzt angesagter Bestand, damit die Zahl nur bei echter Aenderung kommt
    // (neue Waehrung oder nach einem Tausch) und nicht bei jedem Blaettern.
    private uint _spokenCurrencyId;
    private int  _spokenCurrencyCount = -1;

    // Einstellungen der Inhaltssuche: das Fenster schreibt zu jedem Bedienelement
    // einen Erklaerungstext ins rechte Feld - bis zu 500 Zeichen. Bisher sprach
    // ihn der Text-Scanner SOFORT und unterbrechend, wodurch er die gerade
    // begonnene Namensansage abschnitt und selbst vom naechsten Text abgeschnitten
    // wurde (Log 2026-08-19 18:34:18, vier Ansagen in 2 ms). Jetzt kommt zuerst
    // Name und Zustand, der Text folgt nach kurzem Verweilen (Wunsch des Users
    // 2026-08-19) - genau wie bei Gegenstands- und Skill-Beschreibungen.
    private nint _settingHelpOwner;      // top-level control the focus stands on (0 = none)
    private nint _settingHelpDwellOwner; // control the dwell clock is timing
    private long _settingHelpTick;       // Stopwatch timestamp the focus reached it
    private bool _settingHelpSpoken;     // help already queued for this dwell?

    // Charakterfenster, Reiter Attribute: Name und Wert kommen sofort, die
    // Erklaerung des Attributs erst nach kurzem Verweilen (Wunsch des Users
    // 2026-10-10, wie die Gegenstandsbeschreibung im Inventar). Die Erklaerung
    // ist der Tooltip, den das Spiel beim Aufbau des Fensters an jeden Eintrag
    // bindet - siehe TooltipService (Sonde 2026-07-20: alle 22 Attribute).
    private nint _attributeHelpOwner;      // focused attribute row node (0 = none)
    private nint _attributeHelpDwellOwner; // node the dwell clock is timing
    private long _attributeHelpTick;       // Stopwatch timestamp the focus reached it
    private bool _attributeHelpSpoken;     // description already queued for this dwell?

    public unsafe void UpdateGlobalFocus(bool navKeyHeld = false)
    {
        if (IsShopQuantityEditing || IsTableReading) return;
        // While the HUD builds after login the game moves focus across freshly
        // created windows on its own; reading that is noise, not navigation.
        if (InLoginQuiet) return;

        FlushPendingRaceDescription();

        var stage = AtkStage.Instance();
        if (stage == null) return;
        var input = stage->AtkInputManager;
        if (input == null) return;

        var node = input->FocusedNode;
        RefreshItemFocus(node);
        if (_retryItemFocusSpeech && !_tolk.IsFocusInterruptProtected)
        {
            _retryItemFocusSpeech = false;
            _lastFocusedNodePtr = 0;
        }
        if (node == null)
        {
            _lastFocusedNodePtr  = 0;
            _lastFocusedNodeText   = string.Empty;
            _lastFocusedNodeStable = string.Empty;
            _lastFocusedItemName = string.Empty;
            return;
        }

        // This reader runs independently of addon setup/update/event handlers.
        // Apply the same combat-HUD rule before resolving text or tooltips, so
        // moving focus onto a cast bar cannot reintroduce the announcements.
        // Do not use the whole HudNoiseAddons set: it also contains quest and
        // character windows whose deliberate keyboard focus is read here.
        if (IsOwnedByArmouryClassList(FindAddonNameForNode(node))
            || IsOwnedByInventoryList(FindAddonNameForNode(node))
            || IsSuppressedCombatHud(FindAddonNameForNode(node))
            || IsSuppressedCharaMakeCity(FindAddonNameForNode(node))
            || IsSuppressedCharaSelect(FindAddonNameForNode(node)))
        {
            _lastFocusedNodePtr = 0;
            _lastFocusedNodeText = string.Empty;
            _lastFocusedNodeStable = string.Empty;
            _lastFocusedItemName = string.Empty;
            return;
        }

        // Bestiarium hat einen eigenen Leser (OnMonsterNoteUpdate). Der globale
        // FocusedNode landet dort auf einer Rang-Zusammenfassung ("0/10, NEU")
        // ohne Rang-Namen - unbrauchbar. Solange das Fenster offen ist, schweigt
        // der generische Leser fuer diese Zeilen (State wird zurueckgesetzt, damit
        // nach dem Schliessen wieder frisch angesagt wird).
        if (FindAddonNameForNode(node) == "MonsterNote")
        {
            _lastFocusedNodePtr  = 0;
            _lastFocusedNodeText   = string.Empty;
            _lastFocusedNodeStable = string.Empty;
            _lastFocusedItemName = string.Empty;
            return;
        }

        // Handwerker-Notizbuch: die Listenzeilen sagt der eigene Leser an
        // (OnRecipeNoteUpdate, mit sauberem Namen und Position). Der generische
        // Fokus-Leser fand dort nur den UNSICHTBAREN "NEU"-Marker der Zeile
        // (Log 2026-08-08 09:52:04.894) - er schweigt jetzt fuer Zeilen. Knoepfe
        // ("Synthese", "Eilsynthese"), Reiter und das Kategorie-Auswahlfeld
        // liegen NICHT in einer Listenzeile und bleiben generisch ansagbar,
        // sonst waeren sie nicht mehr ansteuerbar.
        if (IsFocusInRecipeNoteRow(node))
        {
            _lastFocusedNodePtr  = (nint)node;
            _lastFocusedNodeText   = string.Empty;
            _lastFocusedNodeStable = string.Empty;
            _lastFocusedItemName = string.Empty;
            return;
        }

        // Synthese-Planer: die Zeilen sagt CraftPlannerHandler an, mit dem Namen
        // der Aktion. Der generische Leser kannte nur den Text unter dem Bild
        // ("Noch nicht erlernt.") und hat sonst dazwischengeredet.
        var planner = _gameGui.GetAddonByName(CraftPlannerHandler.AddonName);
        if (!planner.IsNull && _craftPlanner.IsPlannerRow(node, (AtkUnitBase*)(nint)planner))
        {
            _lastFocusedNodePtr  = (nint)node;
            _lastFocusedNodeText   = string.Empty;
            _lastFocusedNodeStable = string.Empty;
            _lastFocusedItemName = string.Empty;
            return;
        }

        // Namenseingabe (_CharaMakeCharaName): der dedizierte Handler
        // OnCharaMakeNameUpdate sagt Feld-Label (Vorname/Nachname) + Tipp-Echo
        // an. Der generische Leser wuerde den Zeichenzaehler ("0/15") unter dem
        // Fokus vorlesen - stumm, solange der Fokus IN einem Namensfeld sitzt
        // (Knoepfe wie "Bestaetigen" liegen NICHT in einem TextInput und werden
        // weiter generisch gelesen).
        if (IsFocusInsideNameField(node))
        {
            _lastFocusedNodePtr  = (nint)node;
            _lastFocusedNodeText   = string.Empty;
            _lastFocusedNodeStable = string.Empty;
            _lastFocusedItemName = string.Empty;
            return;
        }

        // Chat-Eingabe: der dedizierte OnChatLogUpdate macht das Tipp-Echo.
        // Solange das Chatfeld Eingaben annimmt, schweigt der generische
        // Fokus-Leser (er wuerde sonst den Chat-Zeilen-/Zaehler-Node lesen).
        if (IsChatInputActive())
        {
            _lastFocusedNodePtr  = (nint)node;
            _lastFocusedNodeText   = string.Empty;
            _lastFocusedNodeStable = string.Empty;
            _lastFocusedItemName = string.Empty;
            return;
        }

        // Charakter-Registerkarten: Fokus sagte bisher nur den Radio-Text, ohne
        // TabIndex zu wechseln (User 2026-09-20: Inhalt blieb bei Ausrüstungssets).
        // OnCharacterUpdate ruft SetTab und sagt die Karte an — hier stumm.
        if (IsCharacterTabRadioFocus(node))
        {
            _lastFocusedNodePtr  = (nint)node;
            _lastFocusedNodeText   = string.Empty;
            _lastFocusedNodeStable = string.Empty;
            _lastFocusedItemName = string.Empty;
            return;
        }

        // Titel-Hauptmenue: der generische Leser sprach nur den nackten
        // Knopfnamen und schnitt die Eroeffnung ab (Log 2026-10-10
        // 14:45:27.074 / .164). Er bleibt stumm. Die Position sagt der
        // Tastaturfokus selbst: Kind-Node 4 ist beim Blaettern auf ALLEN
        // Knoepfen unsichtbar (dalamud.log 2026-10-14 07:29, jeder
        // InputReceived), deshalb blieb "Spiel starten" stehen.
        if (IsAddonVisible("_TitleMenu") && FindAddonNameForNode(node) == "_TitleMenu")
        {
            if (!_titleMenuOpenPending)
                AnnounceTitleMenuFromKeyboard(node);
            _lastFocusedNodePtr  = (nint)node;
            _lastFocusedNodeText   = string.Empty;
            _lastFocusedNodeStable = string.Empty;
            _lastFocusedItemName = string.Empty;
            return;
        }

        // Item slots (inventory grid, hand-over, quest reward) show only an
        // icon - no name. Their raw text is empty or JUST the stack quantity
        // ("10"), so the icon->name resolution must take PRIORITY over the text
        // (log 2026-07-12: filled slots announced "10" instead of the item).
        // Resolve only when the focused node changes (bag/sheet lookup is not a
        // per-frame operation); cache it so same-node frames reuse the name.
        if ((nint)node != _lastFocusedNodePtr)
        {
#if DEBUG
            // Vermoegen / Sozialliste / Suchmaske vermessen - siehe
            // ProbeFocusContext. Vor der Item-Aufloesung, damit sie auch dann
            // laeuft, wenn eine spezialisierte Leseregel weiter unten aussteigt.
            ProbeFocusContext(node);
#endif
            _questRewardItemActive = false;
            _lastFocusedItemName = ResolveFocusedItemName(node);
            // The item detail agent is live but still a frame behind the cursor.
            // Leaving _lastFocusedNodePtr untouched makes the next frame resolve
            // this same node again, by which time the agent is right.
            if (_itemSlotDeferring) return;
            // Tausch-Zeilen haben KEINEN Icon-Slot unter dem Fokus, aus dem die
            // Item-Id sonst kommt - deshalb blieb _lastFocusedItemId dort 0, und
            // die Beschreibung, die im Inventar laengst kommt, fiel ersatzlos aus
            // (Log 2026-08-16 00:30: "Schwarzes Chocobo-Kueken" - Name allein,
            // dabei sagt bei einem Begleiter erst die Beschreibung, WAS man da
            // fuer seine Zertifikate bekommt).
            _shopRowItemActive = false;
            _shopRowPrice      = 0;
            if (_lastFocusedItemId == 0)
            {
                var linked = ResolveShopRowItemId(node);
                if (linked != 0)
                {
                    _lastFocusedItemId = linked;
                    _shopRowItemActive = true;
                    _log.Info($"[Shop] Zeile verknuepft mit Gegenstand {linked}.");
                }
            }
        }

        string text;
        var itemBranchActive = false; // set true only when the item name is what gets announced
        // Cleared every frame: the reader below re-arms it while the focus stands
        // on a duty-finder setting, so leaving that window ends the help dwell by
        // itself instead of leaving a stale control behind.
        _settingHelpOwner = 0;
        if (TryReadChatPanelSelection(node, out var chatMessage))
        {
            // Chat message panel under the HUD cursor: Numpad8 / Numpad2 move a
            // selection message by message without moving the focus node, so
            // the generic reader (whole visible block) changed only on scrolling
            // and read the FIRST visible message ([ChatProbe] 2026-10-11 15:06).
            // The selected message with its position changes on every step.
            text = chatMessage;
        }
        else if (TryReadContentsFinderSettingRow(node, out var dutySetting))
        {
            // Einstellungen der Inhaltssuche: Name UND Zustand ("Keine
            // Beschraenkungen, Schalter, aus"). Vor dem allgemeinen Pfad, der
            // hier nur die Beschriftung fand - und bei den Sprach-Kaestchen
            // ueberhaupt nichts (Log 2026-08-19 18:34:19, "[Focus] STUMM").
            text = dutySetting;
        }
        else if (TryReadPlayerSearchFocus(node, out var searchRow))
        {
            // Spielersuche: das Ankreuzfeld "Welt" sagt jetzt auch, OB es
            // angekreuzt ist, und die Stufenfelder ihren Wert statt gar nichts.
            // Vor dem allgemeinen Pfad, weil der beim Ankreuzfeld nur die
            // Beschriftung fand und die Zahlenfelder ganz verschluckte.
            text = searchRow;
        }
        else if (TryReadLookingForGroupConditionFocus(node, out var lfgRow))
        {
            // Rekrutieren (LookingForGroupCondition): dieselben Schalter wie in
            // ContentsFinderSetting, aber der generische Leser sagte nur die
            // Beschriftung ("Keine Beschränkungen") ohne an/aus — und die
            // Sprach-Kästen waren STUMM (Log 2026-09-24 21:56–21:58).
            text = lfgRow;
        }
        else if (TryReadLotteryWeeklyInputFocus(node, out var lotteryRow))
        {
            // Jumbo-Glueckskaktor (LotteryWeeklyInput): Zifferntasten und Stellen
            // sind Buttons/Radios, Fokus sitzt auf der Collision ohne Text.
            // GetTextFromNodeTree wirft einstellige Ziffern weg (t.Length > 1) —
            // deshalb STUMM (Dump+Log 2026-09-26 09:07).
            text = lotteryRow;
        }
        else if (TryReadLotteryDailyFocus(node, out var miniLotteryRow))
        {
            // Mini-Glueckskaktor (LotteryDaily): 3x3-Felder und Reihen-Radios
            // sind textlos auf der Collision — STUMM (Dump+Log 2026-09-26 09:24).
            // Zellen/Reihen ueber AddonLotteryDaily.GameBoard / LaneSelector.
            text = miniLotteryRow;
        }
        else if (TryReadShopQuantityFocus(node, out var shopQuantity))
        {
            // Mengenfeld einer Laden-Zeile: der allgemeine Pfad sagte nur die
            // nackte Ziffer ("4", im Zehner-Modus "04") - ohne zu sagen, WAS die
            // Zahl ist und welche Stelle sich gerade aendert (User 2026-10-05).
            // Das Feld liegt IN der Zeile, die oben schon als Ware verknuepft
            // wurde - ohne das Abschalten kaeme hinter der Menge noch die
            // Gegenstandsbeschreibung, bei jedem Besuch des Feldes.
            text = shopQuantity;
            _shopRowItemActive = false;
        }
        else if (TryReadCurrencyFocusRow(node, out var currencyRow))
        {
            // Vermoegen: die Zeile sagt jetzt, WELCHE Waehrung sie ist. Vor dem
            // Gegenstands-Zweig, weil das Waehrungssymbol in der Zeile sonst als
            // Inventar-Gegenstand aufgeloest wuerde - der Name allein, ohne den
            // Stand daneben, waere die halbe Auskunft.
            text = currencyRow;
        }
        else if (CharacterProfile?.DescribeFocusedButton(node) is { } profileRow)
        {
            // Profil-Reiter: die zwei Knoepfe sagen Ueberschrift und Wert
            // ("Staatliche Gesellschaft: Bruderschaft der Morgenviper, Zweiter
            // Novize") statt nur den Namen. Gleicher Wortlaut wie der
            // Profil-Cursor, damit dessen Ansage nicht doppelt kommt.
            text = profileRow;
        }
        else if (TryReadCharacterTabFocusRow(node, out var characterTabRow))
        {
            // Charakter-Reiter Attribute und Klassen/Jobs: Name vor Wert, und
            // einstellige Werte ("Zimmerer, Stufe 7") gehen nicht verloren -
            // der generische Leser verwirft Texte mit nur einem Zeichen.
            text = characterTabRow;
        }
        else if (TryReadAchievementHeaderFocus(node, out var achievementHeader))
        {
            // Errungenschaften: das Punkte- bzw. Zertifikat-Symbol sagt seine
            // ZAHL mit an. Vor dem allgemeinen Pfad, der seit dem Tooltip-Fix
            // nur das Wort ohne den Wert fand.
            text = achievementHeader;
        }
        else if (TryReadConfigFocusRow(node, out var configRow))
        {
            // Character configuration (ConfigCharacter + ConfigChara* panels):
            // name the icon-only category tab via its tooltip, and append the
            // on/off (checkbox) or selected (radio) state the generic reader
            // omits. Ranked first so an icon-only tab never falls into the item
            // resolver (which would announce "Leer").
            text = configRow;
        }
        else if (ArmouryTabText.TryDescribe(node, FindAddonNameForNode(node), _data, out var armouryTab, out var armouryCount))
        {
            // Armoury category buttons: icon-only, they were silent under focus
            // and sounded like empty slots that failed to speak (user 2026-10-04).
            // The item count is the number drawn on the button.
            text = armouryCount.Length > 0
                ? AccessibilityStrings.CategoryLabelWithCount(armouryTab, armouryCount)
                : AccessibilityStrings.CategoryLabel(armouryTab);
        }
        else if (TryReadMountNoteBookFocusRow(node, out var mountRow))
        {
            // Mount guide (Reittier-Verzeichnis): the tiles are icon-only
            // DragDrop slots with no name node. The focused tile's icon id is
            // resolved to the mount name via the Mount sheet (Icon->Singular).
            // Ranked first so the generic item resolver - which would try to
            // look the mount icon up as an inventory item and fail (silence) -
            // never runs for a filled mount tile. Empty tiles fall through to
            // the "Leer" branch below so cursor moves stay audible.
            text = mountRow;
        }
        else if (TryReadMinionTileFocusRow(node, out var minionRow))
        {
            // Minion tiles (Begleiter-Verzeichnis AND the Lord of Verminion
            // roster): built exactly like the mount guide - icon-only DragDrop
            // tiles with no name node. Without this the guide announced "Leer"
            // and the roster the icon's own counter "-1". Same reasoning for the
            // ranking as above.
            text = minionRow;
        }
        else if (TryReadRecipeNoteSearchField(node, out var recipeSearch))
        {
            // Crafting log search box: the generic reader announced its
            // character counter ("0/40", log 2026-08-08 09:38:18) - a number
            // that tells the user nothing about where the cursor landed. The
            // window carries its own label node for exactly this field.
            text = recipeSearch;
        }
        else if (TryReadRecipeViewButton(node, out var recipeView))
        {
            // Crafting log view toggle (id 34/35): images only, no tooltip -
            // the cursor stood on it in silence (log 2026-10-10 12:34:52).
            text = recipeView;
        }
        else if (TryReadRecipeNoteDetailFocus(node, out var recipeDetail))
        {
            // Crafting log detail pane: crystal slots and the NQ/HQ columns of
            // the material rows, with the window's own numbers. The generic
            // reader said "438" or nothing on a crystal and "name, Auswählen"
            // on both columns (log 2026-10-07 20:44:56 - 20:45:09).
            text = recipeDetail;
        }
        else if (TryReadSynthesisFocus(node, out var synthesisText))
        {
            // Synthesis window: the item icon and the effect-list toggle carry
            // no text, the cursor stood on them in silence (log 2026-10-07).
            text = synthesisText;
        }
        else if (TryReadGatheringFocusRow(node, out var gatherRow))
        {
            // Gathering window: speak the row under the cursor cleanly (name is
            // an item link -> ReadClean, plus level/chance). Ranked first so the
            // item-name resolver and the generic reader - which would only find
            // the raw, payload-polluted name - never run for these rows.
            text = gatherRow;
        }
        else if (TryReadGatheringNoteFocusRow(node, out var journalRow))
        {
            // Sammel-Journal (Hauptmenue -> Logs -> Gathering Log): der
            // generische Leser fand hier nur den rohen Gegenstandslink, und der
            // Haken "schon gesammelt" - die einzige Auskunft darueber, ob noch
            // ein Bonus fuer die erste Ernte offen ist - ist reine Grafik.
            text = journalRow;
        }
        else if (TryReadGatheringFilterFocus(node, out var filterSwitch))
        {
            // Filter-Fenster des Sammel-Journals: der Zustand der Ankreuzfelder
            // ist reine Grafik (beide Bildknoten tragen dieselben Flags, Dump-Paar
            // 2026-09-12) und wurde bis 6.08.18 nur auf einer eigenen Mod-Taste
            // gesprochen - hier steht er dort, wo der Fokus steht.
            text = filterSwitch;
        }
        else if (TryReadEventTutorialFocusRow(node, navKeyHeld, out var tutorialRow))
        {
            // Tutorial-Fenster: seine beiden Blaetterknoepfe sind reine Bilder
            // ohne Textknoten, der Fokus stand dort vollstaendig stumm (Log
            // 2026-09-02, 20:20:04 bis 20:20:08 - acht Wechsel, achtmal STUMM).
            text = tutorialRow;
        }
        else if (TryReadAozNotebookFocusRow(node, out var aozRow))
        {
            // Zauberbuch der Blaumagie: die Kacheln tragen nur ein Nummernschild,
            // der Zaubername steht nirgends auf ihnen. Vor dem Gegenstands- und
            // dem allgemeinen Zweig, weil dort nur "Nr. 14" ankam (Log
            // 2026-09-02) und ein Zauber-Symbol sonst als Inventar-Gegenstand
            // nachgeschlagen wuerde.
            text = aozRow;
        }
        else if (TryReadXbmNotebookFocusRow(node, out var xbmRow))
        {
            // Bestienbuch des Bestienbaendigers: Kacheln nur "Nr. 1" — Name aus
            // XBMPet (Dump/Log 2026-09-24). Vor dem allgemeinen Zweig.
            text = xbmRow;
        }
        else if (TryReadBuddySkillFocusRow(node, out var buddySkillRow))
        {
            // Mitstreiter Kunststücke/Kommandos: Skill-Icons tragen keinen Text
            // (Log 2026-09-10 BuddySkill: "component matched ... but has no text";
            // Fokus las sonst nur "10, STUFE 0, Angreifer" aus dem Baum-Header).
            // Name/Beschreibung kommen aus der Tooltip-Action-Bindung — gleiches
            // Muster wie ActionMenu.
            text = buddySkillRow;
        }
        else if (TryReadActionMenuFocusRow(node, out var actionRow, out var actionDefer))
        {
            // Skill window (Aktionen & Talente): the list rows are icon-only,
            // so name/level/description come from the game's own action-detail
            // agent, resolved through Lumina. Takes priority over the item
            // reader below (an action icon id must not be looked up as an item).
            // Traits without a tooltip Action binding wait briefly for the
            // ActionDetail panel (Log 2026-09-14) — same defer pattern as items.
            if (actionDefer) return;
            text = actionRow;
        }
        else if (!string.IsNullOrEmpty(_lastFocusedItemName))
        {
            text = _lastFocusedItemName;
            itemBranchActive = true; // only THEN does the item description dwell apply
        }
        else if (TryReadConfigKeybindFocusRow(node, out var keybindRow))
        {
            // Tastenbelegung: arrow keys move the GLOBAL focus, the list
            // index fields never move (log 2026-07-17 13:12: only [Focus]
            // lines, a single List-Navigation at open) - the V4.77 fix in
            // the list path therefore never ran. The generic tree reader
            // also drops single-char key labels ("W", "1"): GetTextFromNode-
            // Tree discards texts of length 1, which is exactly why hotbar
            // rows were spoken without their keys.
            text = keybindRow;
        }
        else if (TryReadCharaMakeIconFocusRow(node, out var cmfRow))
        {
            // Aussehen-Picker der Charaktererstellung: Zeilen sind textlose
            // Icon-/Farbfelder, angesagt wird die Position ("12 von 52").
            text = cmfRow;
        }
        else if (TryReadCharaSelectIconButton(node, out var charaSelectButton))
        {
            // Charakterauswahl: die zwei Bildknoepfe ohne Text und ohne Tooltip.
            // Vor dem allgemeinen Zweig, weil dessen Kletterei beim Knopf in der
            // Charakterzeile den Charakternamen fand (Log 2026-10-10 14:20:29).
            text = charaSelectButton;
        }
        else
        {
            // Sammel-Journal: jede Zeile der Stufenliste traegt einen "NEW"-
            // Textknoten, den das Spiel nur einblendet, wenn in dem Bereich noch
            // etwas offen ist (Dump 2026-09-12: "1-5" mit F=0x003B sichtbar,
            // "NEW" mit F=0x0023 ohne Sichtbar-Bit). Der generische Leser prueft
            // das Bit nicht und sprach das unsichtbare Schild mit - der Spieler
            // hoerte "1-5, NEW", obwohl in dem Bereich alles gesammelt war. In
            // diesem Fenster zaehlt deshalb nur, was auch gezeichnet wird; die
            // Gegenstandszeilen selbst haben ihren eigenen Leser (oben) und
            // laufen hier gar nicht durch.
            var journalRows = string.Equals(FindAddonNameForNode(node), GatheringNoteAddon, StringComparison.Ordinal);

            // Focus often sits on a child (collision node) of the actual
            // control - climb up a few levels until some text resolves.
            text = journalRows ? GetVisibleTextFromNodeTree(node) : GetTextFromNodeTree(node);
            var cur = node;
            for (var up = 0; string.IsNullOrEmpty(text) && up < 3 && cur->ParentNode != null; up++)
            {
                cur  = cur->ParentNode;
                text = journalRows ? GetVisibleTextFromNodeTree(cur) : GetTextFromNodeTree(cur);
            }

            // LAST resort only. V5.16 had this BEFORE the generic reader, which
            // made the position win even where a real label existed - it replaced
            // working announcements with "Hauptmenü, X von 7" (user 2026-07-19:
            // "er liest es ja manchmal vor aber manchmal auch nicht jetzt sagt er
            // nur hauptmenü"). A fallback must never outrank the real text.
            // Icon buttons carry no text node at all - only Collision and Image
            // (dump 2026-07-20, all nine buttons in Character). Their label exists
            // solely as the tooltip the game binds while building the addon, which
            // the probe confirmed on 2026-07-20: opening Character alone produced
            // "Ausruestung optimieren", "Aktualisieren" and the rest in the user's
            // language. Ranked ABOVE the positional fallback because this is the
            // real name rather than a substitute - but still below genuine node
            // text, so nothing that already spoke changes.
            if (string.IsNullOrEmpty(text))
                text = _tooltips.TryGetTooltipDeep(node) ?? string.Empty;

            // Seal shop: the rank tier buttons in the left column have neither text
            // nor tooltip, so every step through them was silent (log 2026-08-19,
            // 15 focus changes in a row, all "[Focus] STUMM"). Below the tooltip on
            // purpose - if the game ever binds one, its own words win.
            if (string.IsNullOrEmpty(text))
                text = ReadGcRankTierButton(node);

            // GrandCompanyRank: the three GC radios are icon-only (dump
            // 2026-09-20). Same fallback slot as the seal-shop tier buttons.
            if (string.IsNullOrEmpty(text))
                text = ReadGcRankWindowTabFocus(node);

            if (string.IsNullOrEmpty(text) && TryReadIconRowPosition(node, out var iconRow))
                text = iconRow;
            if (string.IsNullOrEmpty(text))
                text = ReadUnlabelledInspectSlot(node);
        }

        // [Tiefes Gewoelbe] Das Fenster "Charakterinfo": seine Gegenstands-, Magizit- und
        // Wirkungs-Plaetze sind Symbole ganz ohne Text-Knoten, das Blaettern darueber war
        // also vollstaendig stumm. Bewusst als LETZTES in der Kette: es beansprucht nur
        // einen Platz, der sonst nichts sagen wuerde - wo das Spiel seinen eigenen
        // Tooltip bindet, gewinnen weiterhin dessen Worte. Siehe DeepDungeonPanel.
        if (DeepDungeonPanel != null)
            text = DeepDungeonPanel.NameSlot(node, text, FindAddonNameForNode(node));

    // Deferred skill description: runs BEFORE the dedup return so it keeps
    // ticking while the focus is parked on one skill (the dedup below would
    // otherwise short-circuit every same-skill frame).
    HandleActionMenuDwell(node);
    HandleBuddySkillDwell(node);

        // Zauberbuch der Blaumagie: gleiche Stelle und derselbe Grund - vor dem
        // Dedup, damit die Uhr weiterlaeuft, waehrend der Fokus auf einer Kachel
        // parkt.
        HandleAozNotebookDwell(node);
        HandleXbmNotebookDwell(node);

        // Deferred item description (same reason it runs before the dedup return):
        // after the name was spoken, add the tooltip text once the focus has
        // dwelled on the item briefly. Only when the item name is what actually
        // got announced - a specialized reader (skill/mount/gathering) winning the
        // announcement must not trigger an item description underneath it, and
        // _itemDwellArmed additionally requires that the name was not swallowed by
        // one of the suppressions further down (quest-reward auto-cycling).
        HandleItemDescriptionDwell((itemBranchActive || _shopRowItemActive || _questRewardItemActive) && _itemDwellArmed);

        // Deferred help text of a duty-finder setting - same reason it runs
        // before the dedup return as the two dwells above.
        HandleSettingHelpDwell();
        HandleAttributeHelpDwell();

        // Dedup on the text WITHOUT its running clocks. Straight text comparison
        // let a levequest objective read itself out once per second: the tracker
        // line composes objective + level + REMAINING TIME + leve name, so the
        // string was different on every tick while the focus never moved
        // (log 2026-08-19 09:38:34-09:39:52: "Schwäche den Gegner ..., St. 14,
        // 19:38, Dodos an Bord", then 19:37, 19:36 ... for over a minute).
        // The time itself is still SPOKEN - it is real information on a timed leve,
        // and it is in the line the first time the focus lands there. Only its
        // ticking no longer counts as a new item.
        var focusedButton = FindFocusedButton();
        if (focusedButton != null && text.Length > 0 && !NativeDialogButtons.Available(focusedButton))
            text = AccessibilityStrings.DisabledButton(text);
        var stable = StripLiveClocks(text);
        if ((nint)node == _lastFocusedNodePtr && stable == _lastFocusedNodeStable) return;
        _lastFocusedNodePtr    = (nint)node;
        _lastFocusedNodeText   = text;
        _lastFocusedNodeStable = stable;
        // HUD areas reached with Numpad1: name the area on entry. Decided here,
        // on the real focus change, so moving inside an area adds no prefix.
        var focusAddon = FindAddonNameForNode(node);
        var hudRegion  = HudRegionName(focusAddon);
        if (hudRegion != null)
        {
            text = DescribeHudRegionFocus(focusAddon, node, text);
            if (HudRegionKey(focusAddon) != HudRegionKey(_lastFocusAddonName))
                text = AccessibilityStrings.HudRegionWith(hudRegion, text);
            text = PrefixSameFrameChatTab(focusAddon, text);
        }
        _lastFocusAddonName = focusAddon;
        // Real focus change: the new item counts as unannounced until the speak
        // below is actually reached (every return between here and there is a
        // suppression, and a suppressed name must not get a description).
        _itemDwellArmed = false;
        // Addon name on EVERY focus line: the user's report is that the same menu
        // reads out sometimes and stays silent other times. Without the window in
        // the successful lines too, the working and failing cases cannot be
        // compared - which is exactly what the diagnosis needs.
        _log.Info($"[Focus] addon='{FindAddonNameForNode(node)}' id={node->NodeId} ptr=0x{(nint)node:X} Text='{text}'");

        // DIAGNOSE (V5.15): leerer Text heisst STUMM - der Fokus bewegt sich, der
        // User hoert aber nichts. Genau das ist seine Meldung "mal gehts, mal
        // nicht" (2026-07-19); im Log vom selben Tag war fast die HAELFTE aller
        // Fokuswechsel textlos (19 von 40). Bisher stand dort nur Node-Id und
        // Zeiger - ohne Fenstername und Knotentyp ist kein Fall zuzuordnen, und
        // jede Korrektur an der Textsuche waere geraten.
        // Laeuft nur im Fehlerfall und dank der Dedup-Zeile daruber einmal pro
        // Fokuswechsel, nicht pro Frame.
        if (string.IsNullOrEmpty(text))
        {
            _log.Info($"[Focus] STUMM addon='{FindAddonNameForNode(node)}' id={node->NodeId} "
                      + $"typ={(int)node->Type} eltern=[{DescribeAncestorTypes(node)}] "
                      + $"nachbarn=[{DescribeSiblingTexts(node)}] "
                      + $"events=[{DescribeFocusEvents(node)}]");
        }

        // Windätherquellen: a card's own text is the locked placeholder, and the
        // list reader speaks the card. A page radio would otherwise say only
        // its digit. Close and other buttons keep the normal focus reader.
        if (FindAddonNameForNode(node) == "AetherCurrent")
        {
            if (AetherRadioOwner(node) != null)
            {
                AnnounceAetherRadioFocus(node);
                return;
            }
            if (IsInsideAetherList(node)) return;
        }

        // Charaktererstellung: der Fokus allein waehlt nichts aus - das Spiel
        // schreibt Beschreibung und Vorschau nur bei echter AUSWAHL um (belegt
        // durch die V4.92-Proben: beim Blaettern ueber alle 8 Voelker blieb
        // _CharaMakeHelp unveraendert auf dem gewaehlten Volk stehen, und in
        // KEINEM CharaMake-Addon existierte ein Text zum markierten Volk).
        // Ein Mausklick macht beides in einem Schritt; hier zieht die Auswahl
        // dem Fokus nach, damit Tastatur- und Mausbedienung gleich viel liefern.
        // When the selection moved, the dedicated RaceGender handler announces
        // the full "<race>, <gender>" plus the description - the bare focus text
        // ("Elezen") would only duplicate its first word and, being an
        // interrupting announcement, cut the description short (log 2026-07-18
        // 11:08: description spoken, then interrupted 5 ms later).
        if (TrySelectFocusedCharaMakeRow(node)) return;

        // Just after a dialog opens the focus settles onto its default button;
        // announcing it here would interrupt the opening question. Stay silent
        // during the guard window (state is already updated, so the user's next
        // navigation is still detected and announced).
        if (InDialogOpenGuard) return;

        // Online window: the tab announcement is the context for everything the
        // player is about to hear. This frame-driven focus path is NOT covered
        // by the per-addon guard and cut the tab line off 92 ms after it started
        // (log 2026-07-18 17:14:54.081 -> .173, 'HSH, Thal-Kreuzgang...').
        if (IsSocialAnnouncementInFlight()) return;

        if (!string.IsNullOrEmpty(text))
        {
            text = GatheringContextPrefix(node, text);
            // The quest-completion reward summary is spoken in full when
            // JournalResult opens (BuildRewardText). Its currency cells carry
            // only bare numbers ("400"/"103"); buttons ("Abschließen") and item
            // names are non-numeric and pass through untouched.
            if (IsBareNumber(text) && IsAddonVisible("JournalResult"))
            {
                // Browsing the rewards must reach experience and gil too (user
                // 2026-08-02), so the cell is labelled from its position instead
                // of being skipped. Same rule as the item slots right below:
                // only while a direction key is HELD - without one this is the
                // game auto-cycling the focus every ~1 s and has to stay silent.
                if (!navKeyHeld) return;
                var currency = DescribeFocusedRewardCurrency(node, text);
                if (currency.Length == 0) return; // a number that is no reward cell
                text = currency;
            }
            // JournalResult's OWN reward slots resolve to an item name ("10 mal
            // Universalköder") and the game cycles focus across them every ~1 s
            // while the window is open, with nobody touching a key (log
            // 2026-07-31 16:46:40+). Announcing that would make the window talk
            // by itself and interrupt whatever else is playing, so those slots
            // stay silent unless the player is actually browsing (see EXCEPTION 2
            // - that is now the ONLY way the rewards are read at all, the summary
            // on open was dropped on 2026-08-02). The Ablehnen/Abschließen
            // buttons carry no item name and still pass through.
            //
            // EXCEPTION 1 - the optional-reward CHOICE grid is a SEPARATE addon
            // (JournalRewardItem) laid over JournalResult (log 2026-07-31 21:05:
            // addon='JournalRewardItem' slots, resolved but silent). There the
            // player deliberately arrows through the options to PICK one and must
            // hear each - it never auto-oscillates - so it is excluded from the
            // suppression and read normally. Keyed on the FOCUSED node's addon,
            // not global visibility, so JournalResult's own slots stay muted.
            //
            // EXCEPTION 2 - the original spam this suppression targets is the
            // GAME auto-cycling focus with no key held (log 2026-07-31 16:46:40+,
            // item slot <-> currency, ~1 s, nobody touching a key). A player
            // deliberately arrowing through several fixed reward items to hear
            // each one's level/wearability is the opposite case and must not be
            // silenced too (user 2026-08-01: "will aber durchblaettern"). Held
            // arrow-key state (not just-pressed) survives OS key-repeat, unlike
            // an edge flag, so it stays true for the whole time a key is held.
            if (!string.IsNullOrEmpty(_lastFocusedItemName)
                && IsAddonVisible("JournalResult")
                && FindAddonNameForNode(node) == "JournalResult"
                && !navKeyHeld) return;
            // JournalAccept: game auto-focuses Annehmen/Ablehnen on open. Speaking
            // them interrupts the quest summary (log 2026-09-23/24). Only announce
            // when the player is actually arrowing between the buttons.
            if (IsJournalAcceptConfirmButton(text)
                && IsAddonVisible("JournalAccept")
                && !navKeyHeld) return;
            // Zeichen-Zaehler eines Textfelds ("3/40"): der Fokus sitzt auf
            // dem Zaehler-Node und wuerde bei jedem Tastendruck sprechen -
            // das Tipp-Echo (OnCharaMakeInputUpdate) uebernimmt dort.
            if (IsBareNumber(text) && IsAddonVisible("CharaMakeDataInputString")) return;
            // ConfigSystem sliders carry their value as a bare-number text node
            // ("100"/"15"). AnnounceConfigGlobalFocus already speaks
            // "<label>, <value> %" for them; this generic reader otherwise fired
            // ~14 ms later with the raw number and cut the label off (log
            // 2026-07-27 15:42: "Hauptlautstärke, 100 %" interrupted by "100").
            if (IsBareNumber(text) && IsAddonVisible("ConfigSystem")) return;
            // Dasselbe fuer Aufklappfelder, deren Wert KEINE blosse Zahl ist. Der
            // erste Anlauf (TryReadConfigFocusRow schweigt) hat nur das falsche
            // ", Schalter, aus" beseitigt - der allgemeine Pfad hier holte danach
            // den Wert als nackten Text nach und sagte ihn ein zweites Mal an
            // (Log 2026-08-18 13:53:34: "Grafik-Voreinstellungen, Auswahlliste,
            // Mittel (Desktop)." und 6 ms spaeter nochmal "Mittel (Desktop)").
            // Zustaendig ist allein AnnounceConfigGlobalFocus, das Beschriftung,
            // Typ und Wert in EINER Ansage liefert.
            if (FindAddonNameForNode(node) == "ConfigSystem"
                && IsGlobalConfigControl("ConfigSystem", node)) return;
            text = DescribeConfigResetButton(node, text);
            // Charaktererstellung, Schritt Aussehen: der EINZIGE Eingriff dieses
            // Features in den Fokus-Leser. Gibt den Text unveraendert zurueck, solange
            // der Fokus nicht in _CharaMakeFeature oder einem CMF*-Waehler steht - dort
            // faltet er Anzahl, aktuellen Wert und Position in DIESELBE Ansage, statt
            // eine zweite hinterherzuschicken, die die erste abschneiden wuerde.
            text = _charaMake.DescribeFocus(node, text);
            if (FindAddonNameForNode(node) is "LotteryDaily" or "LotteryWeekly" or "LotteryWeeklyInput")
                text = RussianLotteryText.Translate(_data, text);
            // Namenstag: der globale Fokus landet auf dem Radio mit nacktem "01".
            // Die lesbare Zeile ist Text id=37; ohne Ersetzung hoert man nur die Zahl
            // (User 2026-09-19: beim Oeffnen nur "01"). Ok/Zurueck bleiben unveraendert.
            var birthDayRaw = text;
            text = EnrichBirthDayFocusText(node, text);
            // Open-Handler hat Hilfe+Datum. SpeakInterrupt hier wuerde die
            // Kalender-Erklaerung abschneiden (User 2026-09-19: nur "01").
            if (birthDayRaw != text)
            {
                if (Environment.TickCount64 - _birthDayOpenedAt < 800)
                    return;
                if (text == _lastBirthDaySpoken)
                    return;
                _lastBirthDaySpoken = text;
            }
            // Was die Ware kostet, direkt hinter ihrem Namen - vor der Gear-Info,
            // weil in einem Tauschfenster der Preis die Entscheidung traegt und
            // die Werte nur die Zugabe sind.
            text = AppendShopPrice(text);
            // Die Menge direkt hinter Preis und Name - vor der Gear-Info, weil der
            // Preis der Zeile dann fuer GENAU so viele Stueck gilt.
            text = AppendShopRowQuantity(node, text);
            // Item-Slot-Texte tragen die Gear-Info schon (ResolveFocusedItemName);
            // rohe Fokus-Texte (Laden-Zeilen) bekommen sie hier angehaengt.
            if (string.IsNullOrEmpty(_lastFocusedItemName)) text = AppendShopGearInfo(text);
            text = AppendQuestRewardStats(node, text);
            text = AppendShopQuantityHint(node, text);
            // The name is going out now, so the description dwell may follow it.
            // A shop row counts as well: its name comes from the row text, not
            // from an icon slot, but it is just as much an item name.
            // A named quest-reward choice is the same kind of item name.
            _itemDwellArmed = itemBranchActive || _shopRowItemActive || _questRewardItemActive;
            // A tab switch that moved the cursor here: the tab name goes first
            // in the same line, so neither cuts the other off (AnnounceTab).
            text = TakeTabPrefix(node, text);
            // Der Knoten geht als Quelle mit: identische Doppel-Ansagen DESSELBEN
            // Knotens faengt der 0,5s-Debounce weiterhin ab, ein Schritt auf einen
            // ANDEREN Knoten mit gleichem Wort ("Einfach" -> "Einfach" in der
            // naechsten Zeile der Optionsmatrix) darf er nicht mehr verschlucken.
            // SpeakFocusInterrupt: yields to recent error toasts (equip fail
            // from ContextMenu "Anlegen" restored this slot and wiped the
            // reason — log 2026-09-28 09:16:00 / 09:19:58).
            text = PrefixShopTab(node, text);
            _tolk.SpeakFocusInterrupt(text, (nint)node);
            MaybeSpeakShopQuantityHint(node);
        }
    }

    // -- HUD-Fokus (Numpad1 = PAD_HUDFOCUS) ------------------------------------

    /// <summary>Addon of the previous real focus change - an area name is
    /// spoken only when the cursor ENTERS a HUD area.</summary>
    private string _lastFocusAddonName = string.Empty;

    /// <summary>
    /// Name of the HUD area Numpad1 put the cursor in, or null for any other
    /// window. The game cycles exactly these five (log 2026-10-11 13:11-13:32,
    /// same order on every round).
    /// </summary>
    private static string? HudRegionName(string addonName) => addonName switch
    {
        "JobHudNotice" => AccessibilityStrings.HudRegionJobNotice,
        "ScenarioTree" => AccessibilityStrings.HudRegionScenario,
        "ChatLog"      => AccessibilityStrings.HudRegionChat,
        "_ToDoList"    => AccessibilityStrings.HudRegionDutyList,
        "_NaviMap"     => AccessibilityStrings.HudRegionMiniMap,
        _              => null,
    };

    /// <summary>
    /// The area an addon belongs to for the entry announcement. The chat's
    /// message panels (one per tab, ChatLogPanel_0..2 logged 14:38) are part of
    /// the chat area: Numpad8 / Numpad2 move between them and the bar, and
    /// that is a move inside the area, not an entry.
    /// </summary>
    private static string HudRegionKey(string addonName) =>
        addonName.StartsWith("ChatLogPanel_", StringComparison.Ordinal) ? "ChatLog" : addonName;

    // JobHudNotice (dump 2026-10-11 13:25): Button id=5 carries the job name
    // ("Mönch", text id=2), the notice itself is a separate component id=4
    // with text id=2 ("Chakra-Balken erweitert!") - the focus never touches it.
    private const uint JobHudNoticeTextCompId = 4;
    private const uint JobHudNoticeTextId     = 2;

    // _NaviMap (dump 2026-10-11 13:15): the focus lands on CheckBox id=4, which
    // has neither text nor a bound tooltip. AddonNaviMap.ReceiveEvent shows its
    // mouse-over tooltip from string [0] of StringArrayType.AreaMap ([HudProbe]
    // 13:30:45 / 13:32:15: same pointer as the addon's tooltip field,
    // "Norden/Blickrichtung nach oben ausrichten").
    private const uint NaviMapRotationCheckBoxId = 4;

    // The other three focus stops of _NaviMap (OnSetup 0x141580FA0, measured
    // with [HudProbe] 2026-10-11 13:41): Button id=2 (upper, ButtonClick param
    // 4) and id=3 (lower, param 3) raise / lower the map zoom - NUM0 moved the
    // zoom value 1.25 -> 1.5 on id=2 and 1.5 -> 1.25 on id=3. Neither has text
    // or a tooltip. Comp id=14 is the weather icon: its mouse-over text is
    // string [2] of StringArrayType.NaviMap (same pointer, "Regnerisch").
    private const uint NaviMapZoomInButtonId  = 2;
    private const uint NaviMapZoomOutButtonId = 3;
    private const uint NaviMapWeatherIconId   = 14;

    /// <summary>
    /// Fills in what a sighted player sees on a focused HUD element that has no
    /// text of its own. Returns <paramref name="text"/> unchanged otherwise.
    /// </summary>
    private unsafe string DescribeHudRegionFocus(string addonName, AtkResNode* node, string text)
    {
        var ptr = _gameGui.GetAddonByName(addonName);
        if (ptr.IsNull) return text;
        var addon = (AtkUnitBase*)(nint)ptr;

        if (addonName == "JobHudNotice")
        {
            var wrap = FindTopLevelNode(addon, JobHudNoticeTextCompId);
            if (wrap == null || (int)wrap->Type < 1000 || !wrap->IsVisible()) return text;
            var comp = ((AtkComponentNode*)wrap)->Component;
            if (comp == null) return text;
            var notice = ReadComponentTextById(comp, JobHudNoticeTextId).Trim();
            return notice.Length == 0 ? text : AccessibilityStrings.HudRegionWith(text, notice);
        }

        if (addonName == "ScenarioTree")
        {
            var owner = FindTopLevelOwner(addon, node, out _);
            if (owner == null) return text;
            if (owner->NodeId == ScenarioTreeMsqButtonId)
            {
                // The heading above the entry says whether the quest is accepted
                // ("Aktueller ...") or still to be picked up ("Nächster ...").
                var heading = ReadAddonNodeText(addon, ScenarioTreeHeadingId);
                return heading.Length == 0 ? text : AccessibilityStrings.ScenarioTreeEntry(heading, text);
            }
            if (owner->NodeId is ScenarioTreeJobQuestButtonId or ScenarioTreeJobQuest2ButtonId)
            {
                // No text names this row on screen - its icon marks it as a job
                // quest. The game's own name for that kind of quest is the
                // quest's journal genre ("Mönch-Jobaufträge").
                var genre = ScenarioTreeJobQuestGenre(text);
                return genre.Length == 0 ? text : AccessibilityStrings.ScenarioTreeEntry(genre, text);
            }
            return text;
        }

        if (addonName == "ChatLog")
            return DescribeChatLogFocus((AddonChatLog*)addon, node, text);

        if (addonName == "_NaviMap")
        {
            var owner = FindTopLevelOwner(addon, node, out _);
            if (owner == null || (int)owner->Type < 1000) return text;
            var comp = ((AtkComponentNode*)owner)->Component;
            if (comp == null) return text;
            switch (owner->NodeId)
            {
                case NaviMapZoomInButtonId when comp->GetComponentType() == ComponentType.Button:
                    return AccessibilityStrings.MiniMapZoomIn;
                case NaviMapZoomOutButtonId when comp->GetComponentType() == ComponentType.Button:
                    return AccessibilityStrings.MiniMapZoomOut;
                case NaviMapWeatherIconId:
                {
                    var weather = ReadHudString(StringArrayType.NaviMap, 2);
                    return weather.Length == 0 ? text : AccessibilityStrings.MiniMapWeather(weather);
                }
                case NaviMapRotationCheckBoxId when comp->GetComponentType() == ComponentType.CheckBox:
                {
                    var label = ReadHudString(StringArrayType.AreaMap, 0);
                    return label.Length == 0 ? text
                        : AccessibilityStrings.SwitchWithState(label, ((AtkComponentButton*)comp)->IsChecked);
                }
            }
        }

        return text;
    }

    // ChatLog bottom bar (dump 2026-10-11 14:15, Numpad4 chain logged 14:21):
    // input field id=5 -> channel drop-down id=3 -> buttons 13, 10, 9. None has
    // text. AddonChatLog's setup (0x1412D5970, disassembly 2026-10-11) binds
    // each button's mouse-over tooltip from the Addon sheet: node 9 = 1095
    // "Neuer Reiter", 10 = 1096 "Chatlog-Einstellungen", 12 = 1097 (novice
    // network list, hidden for non-members), 13 = 13736 "Chatlog verbergen",
    // and the channel drop-down = 13737 "Chat-Modus wechseln". The rows are
    // read here rather than through TooltipService: the window is built once
    // at login, so after a plugin reload that live map has no entry for them.
    // ClientStructs names node 9 AddTabComponentNode and 10
    // SettingsComponentNode ([ChatProbe] 14:27:04 compared the pointers).
    private static readonly Dictionary<uint, uint> ChatLogButtonLabelRows = new()
    {
        [9]  = 1095,
        [10] = 1096,
        [12] = 1097,
        [13] = 13736,
    };
    private const uint ChatLogChannelDropDownLabelRow = 13737;

    /// <summary>
    /// Names the focused element of the chat window's bottom bar: the input
    /// field with its send channel, the channel drop-down, or one of the icon
    /// buttons by the game's own tooltip text.
    /// </summary>
    private unsafe string DescribeChatLogFocus(AddonChatLog* chat, AtkResNode* node, string text)
    {
        var owner = FindTopLevelOwner(&chat->AtkUnitBase, node, out _);
        if (owner == null || (int)owner->Type < 1000) return text;
        var comp = ((AtkComponentNode*)owner)->Component;
        if (comp == null) return text;

        if (chat->TextInput != null && owner == (AtkResNode*)chat->TextInput->OwnerNode)
        {
            var channel = ReadChatChannel(chat);
            return AccessibilityStrings.HudChannelInput(channel);
        }
        if (chat->ChannelSelectDropDown != null && owner == (AtkResNode*)chat->ChannelSelectDropDown->OwnerNode)
        {
            // NUM0 opens the list and the cursor walks its entries, which are
            // children of the same drop-down component (log 2026-10-11 15:20:42-
            // 15:20:57: id=6, a new node per Numpad2). Naming the closed control
            // there replaced every entry with "Chat-Modus wechseln, ...".
            if (chat->ChannelSelectDropDown->IsOpen) return text;
            var label = LookupAddonText(ChatLogChannelDropDownLabelRow);
            return label.Length == 0 ? text : AccessibilityStrings.DropdownDesc(label, ReadChatChannel(chat));
        }
        if (comp->GetComponentType() == ComponentType.Button
            && ChatLogButtonLabelRows.TryGetValue(owner->NodeId, out var row))
        {
            var label = LookupAddonText(row);
            return label.Length == 0 ? text : AccessibilityStrings.HudButton(label);
        }
        return text;
    }

    // WORKAROUND: the message panel's selection has no name in ClientStructs
    // (LogViewer documents FirstLineVisible @76, LastLineVisible @80,
    // TotalLineCount @92, nothing at 252), and no game function returning it
    // is known. Measured with [ChatProbe] 2026-10-11 14:57-15:06 in two tabs:
    // -1 while the cursor is outside the panel, TotalLineCount on entry (the
    // newest message), Numpad8 -1, Numpad2 +1, and the game scrolls so it
    // stays within FirstLineVisible..LastLineVisible. Approved by the user
    // 2026-10-11 on condition that an implausible value is reported, never
    // read as some other message. Re-measure after a game patch.
    private const int ChatPanelSelectionOffset = 252;

    /// <summary>Last implausible selection state logged, so the per-frame
    /// reader writes one warning per state instead of one per frame.</summary>
    private string _chatPanelBadState = string.Empty;

    /// <summary>
    /// Reads the message selected in a chat message panel (ChatLogPanel_N) as
    /// "{message}, {n} von {total}". The panel's text (LogViewer.ChatText) holds
    /// the whole messages FirstLineVisible..LastLineVisible in order, so the
    /// selected one is message (selection - FirstLineVisible) of that text.
    /// </summary>
    private unsafe bool TryReadChatPanelSelection(AtkResNode* node, out string text)
    {
        text = string.Empty;
        var addonName = FindAddonNameForNode(node);
        if (!addonName.StartsWith("ChatLogPanel_", StringComparison.Ordinal)) return false;
        var panel = (AddonChatLogPanel*)FindAddonForNode(node);
        if (panel == null) return false;

        var viewer    = &panel->LogViewer;
        var selection = *(int*)((byte*)viewer + ChatPanelSelectionOffset);
        var first     = (int)viewer->FirstLineVisible;
        var last      = (int)viewer->LastLineVisible;
        var total     = (int)viewer->TotalLineCount;

        // Measured -1 whenever the cursor is outside the panel. Should the focus
        // reach the panel a frame before the game sets the selection, stay
        // silent for that frame rather than read the whole block.
        if (selection == -1) return true;

        var messages = viewer->ChatText == null
            ? null
            : SplitChatPanelMessages(viewer->ChatText->NodeText.StringPtr.Value);
        var index = selection - first;
        if (selection < first || selection > last || last > total
            || messages == null || index >= messages.Count)
        {
            var state = $"{addonName} auswahl={selection} sichtbar={first}-{last}/{total} meldungen={messages?.Count ?? -1}";
            if (state != _chatPanelBadState)
            {
                _chatPanelBadState = state;
                _log.Warning($"[ChatPanel] Auswahl unplausibel: {state} (Offset {ChatPanelSelectionOffset} nach Patch neu messen).");
            }
            text = AccessibilityStrings.ChatPanelUnreadable;
            return true;
        }
        _chatPanelBadState = string.Empty;

        var message = messages[index];
        text = AccessibilityStrings.ChatPanelMessage(message, selection, total);
        return true;
    }

    /// <summary>
    /// Splits a chat panel's text into its messages. Measured layout
    /// ([ChatProbe] 2026-10-11 15:06, payload dump): every message is
    /// colour-on, text, colour-off, then a text payload "\r" that ends it; the
    /// game's own word wrap inside a message is a NewLine payload followed by
    /// two spaces of indentation. Wraps become a single space, so a message is
    /// read as one sentence. Icons, colours and links carry no text and drop out.
    /// </summary>
    private static unsafe List<string> SplitChatPanelMessages(byte* ptr)
    {
        var messages = new List<string>();
        if (ptr == null) return messages;
        var se      = Dalamud.Memory.MemoryHelper.ReadSeStringNullTerminated((nint)ptr);
        var current = new StringBuilder();
        foreach (var payload in se.Payloads)
        {
            if (payload is Dalamud.Game.Text.SeStringHandling.Payloads.NewLinePayload)
            {
                current.Append(' ');
                continue;
            }
            if (payload is not Dalamud.Game.Text.SeStringHandling.Payloads.TextPayload { Text: { } part }) continue;
            var pieces = part.Split('\r');
            for (var p = 0; p < pieces.Length; p++)
            {
                current.Append(pieces[p]);
                if (p == pieces.Length - 1) break;
                messages.Add(CollapseSpaces(current.ToString()));
                current.Clear();
            }
        }
        // Text after the last "\r" would be an unterminated message; measured
        // texts always ended with "\r", so anything left over is kept as one.
        if (current.ToString().Trim().Length > 0)
            messages.Add(CollapseSpaces(current.ToString()));
        return messages;
    }

    private static string CollapseSpaces(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();

    // ScenarioTree (dump 2026-10-11 13:46): heading Text id=11 ("Aktueller
    // Hauptszenario-Auftrag", Addon 5671; 5670 = "Nächster ..."), main scenario
    // entry Button id=13, job quest entries Button id=7 (visible, "Ätherische
    // Harmonie") and id=8 (hidden, empty). Numpad2 moves from 13 to 7; NUM0 on
    // either opens the map (log 13:44:17 / 13:50:06). AgentScenarioTreeData
    // documents CommandType 3 = MSQ on map, 4 = job quest on map.
    private const uint ScenarioTreeHeadingId        = 11;
    private const uint ScenarioTreeMsqButtonId      = 13;
    private const uint ScenarioTreeJobQuestButtonId  = 7;
    private const uint ScenarioTreeJobQuest2ButtonId = 8;

    /// <summary>
    /// Journal genre of the job quest the scenario guide shows under
    /// <paramref name="questName"/> ("Mönch-Jobaufträge"), taken from
    /// AgentScenarioTreeData.JobQuestIds. Empty when no listed job quest has that
    /// name - the id is only trusted when it names the same quest as the row.
    /// </summary>
    private unsafe string ScenarioTreeJobQuestGenre(string questName)
    {
        var agent = AgentScenarioTree.Instance();
        if (agent == null || agent->Data == null || questName.Length == 0) return string.Empty;
        var quests = _data.GetExcelSheet<Lumina.Excel.Sheets.Quest>();
        foreach (var id in agent->Data->JobQuestIds)
        {
            if (id == 0) continue;
            // Agent quest ids are the Quest sheet row minus 0x10000 (66600 =
            // "Ätherische Harmonie" = job quest id 1064, offline sheet 2026-10-11).
            if (!quests.TryGetRow(id + 0x10000u, out var quest)) continue;
            if (quest.Name.ExtractText() != questName) continue;
            return quest.JournalGenre.ValueNullable?.Name.ExtractText() ?? string.Empty;
        }
        _log.Info($"[HudFocus] Szenario-Leitfaden: keine Job-Quest '{questName}' in JobQuestIds "
                  + $"[{string.Join(",", agent->Data->JobQuestIds.ToArray())}]");
        return string.Empty;
    }

    /// <summary>One string of a game string array, empty (and logged) when the
    /// array or the slot is missing.</summary>
    private unsafe string ReadHudString(StringArrayType type, int index)
    {
        var stage = AtkStage.Instance();
        var strings = stage == null ? null : stage->GetStringArrayData(type);
        if (strings == null || strings->AtkArrayData.Size <= index || strings->StringArray[index].Value == null)
        {
            _log.Warning($"[HudFocus] Text {type}[{index}] fehlt.");
            return string.Empty;
        }
        return Dalamud.Memory.MemoryHelper.ReadSeStringNullTerminated((nint)strings->StringArray[index].Value).TextValue.Trim();
    }

    // -- Charaktererstellung: Auswahl folgt dem Fokus (V4.93) ----------------

    /// <summary>
    /// Selects the race row the focus just moved onto, by dispatching the click
    /// event of its gender checkbox - the same path a mouse click takes.
    ///
    /// The gender is preserved WITHOUT relying on the unresolved symbol mapping
    /// (game-api.md: which of the glyphs U+00AE / U+00A9 means male is still
    /// open): whichever checkbox NODE ID is currently checked is the one clicked
    /// in the new row. Node ids are stable per row (id=3 / id=4, dumps
    /// 2026-07-09), so "same slot" keeps the gender even if the labels lie.
    ///
    /// Only runs on a real focus change (the caller is already change-gated) and
    /// only when the focused row is not the selected one - so no click storm.
    /// </summary>
    /// <returns>True when a row was actually selected - the caller then stays
    /// silent, because the RaceGender handler speaks the complete text.</returns>
    private unsafe bool TrySelectFocusedCharaMakeRow(AtkResNode* focused)
    {
        if (focused == null) return false;

        var ptr = _gameGui.GetAddonByName("_CharaMakeRaceGender");
        if (ptr.IsNull) return false;
        var addon = (AtkUnitBase*)(nint)ptr;
        if (!addon->IsVisible) return false;

        // 1. Which checkbox slot carries the current selection?
        uint activeSlot = 0;
        AtkResNode* selectedRow = null;
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var row = addon->UldManager.NodeList[i];
            if (!IsRaceRow(row)) continue;
            var comp = ((AtkComponentNode*)row)->Component;
            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                var child = comp->UldManager.NodeList[j];
                if (child == null || (int)child->Type < 1000) continue;
                if (child->NodeId is not (3 or 4)) continue;
                var cc = ((AtkComponentNode*)child)->Component;
                if (cc == null || cc->GetComponentType() != ComponentType.CheckBox) continue;
                if (((AtkComponentCheckBox*)cc)->IsChecked)
                {
                    activeSlot  = child->NodeId;
                    selectedRow = row;
                }
            }
        }
        if (activeSlot == 0 || selectedRow == null) return false;   // nothing selected yet

        // 2. Which row does the focused node sit in?
        var focusedRow = FindRaceRowContaining(addon, focused);
        if (focusedRow == null || focusedRow == selectedRow) return false;

        // 3. Replay the hover switch a mouse would have produced BEFORE clicking.
        //    Proven by the log of 2026-07-18 (10:58/10:59): the synthetic click
        //    does move the real selection - the visible preview model switched
        //    per race (index 200=Hyuran m, 204=Elezen m, 208=Lalafell m, 201/205
        //    the female ones) and the checkbox state followed. The ONLY thing
        //    that never changed is the description text in _CharaMakeHelp id=4.
        //    HYPOTHESIS (marked, unproven): the game fills that help text from
        //    the row's MouseOver handler - a click dispatched straight at the
        //    checkbox never reaches it. The registered event types are logged
        //    once per session, so a silent run names what really exists instead
        //    of leaving us guessing again.
        DispatchRowEvent(selectedRow, AtkEventType.MouseOut,  "MouseOut/alte Zeile");
        DispatchRowEvent(focusedRow,  AtkEventType.MouseOver, "MouseOver/neue Zeile");

        // 4. Click the same-slot checkbox in the focused row.
        var target = FindRowCheckBoxNode(focusedRow, activeSlot);
        if (target == null)
        {
            _log.Info($"[RaceSelect] Zeile fokussiert, aber keine Checkbox id={activeSlot} darin gefunden.");
            return false;
        }

        if (!DispatchClick(target))
        {
            _log.Info($"[RaceSelect] Kein Klick-Event auf Checkbox id={activeSlot} registriert - Auswahl nicht ausgeloest.");
            return false;
        }

        _log.Info($"[RaceSelect] Auswahl folgt dem Fokus (Checkbox id={activeSlot} geklickt).");
        return true;
    }

    /// <summary>True for a race row: component node of type Base holding the
    /// two gender checkboxes (structure per game-api.md).</summary>
    private static unsafe bool IsRaceRow(AtkResNode* node)
    {
        if (node == null || (int)node->Type < 1000) return false;
        var comp = ((AtkComponentNode*)node)->Component;
        if (comp == null || comp->GetComponentType() != ComponentType.Base) return false;

        var boxes = 0;
        for (var j = 0; j < comp->UldManager.NodeListCount; j++)
        {
            var child = comp->UldManager.NodeList[j];
            if (child == null || (int)child->Type < 1000) continue;
            if (child->NodeId is not (3 or 4)) continue;
            var cc = ((AtkComponentNode*)child)->Component;
            if (cc != null && cc->GetComponentType() == ComponentType.CheckBox) boxes++;
        }
        return boxes == 2;
    }

    /// <summary>Finds the race row that contains the given node (the focus sits
    /// on an inner node - id=5 per log 2026-07-18 - not on the row itself).</summary>
    private static unsafe AtkResNode* FindRaceRowContaining(AtkUnitBase* addon, AtkResNode* node)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var row = addon->UldManager.NodeList[i];
            if (!IsRaceRow(row)) continue;
            if (row == node) return row;

            var comp = ((AtkComponentNode*)row)->Component;
            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                if (comp->UldManager.NodeList[j] == node) return row;
            }

            // Focus may sit deeper (collision child of a checkbox) - walk the
            // node's parents up to the row instead of scanning every level.
            var cur = node;
            for (var up = 0; up < 6 && cur != null; up++)
            {
                if (cur == row) return row;
                cur = cur->ParentNode;
            }
        }
        return null;
    }

    private static unsafe AtkResNode* FindRowCheckBoxNode(AtkResNode* row, uint slotId)
    {
        var comp = ((AtkComponentNode*)row)->Component;
        for (var j = 0; j < comp->UldManager.NodeListCount; j++)
        {
            var child = comp->UldManager.NodeList[j];
            if (child == null || child->NodeId != slotId || (int)child->Type < 1000) continue;
            var cc = ((AtkComponentNode*)child)->Component;
            if (cc != null && cc->GetComponentType() == ComponentType.CheckBox) return child;
        }
        return null;
    }

    // Diagnostics for the hover replay: the event inventory of a race row is
    // written once per session, not per keypress (arrow keys fire several times
    // per second - a per-press log would flood the file like _LimitBreak did).
    private bool _raceRowEventsLogged;

    /// <summary>
    /// Dispatches ONE specific event type of a race row to its listener. Hover
    /// events usually sit on an inner collision node, so the row's component
    /// children are searched too (depth 2, same containment logic as
    /// FindTopLevelOwner - never a ParentNode climb, see game-api.md).
    /// </summary>
    private unsafe bool DispatchRowEvent(AtkResNode* row, AtkEventType wanted, string label)
    {
        if (row == null) return false;

        var registered = new List<string>();
        var evt = FindEventOfType(row, wanted, registered, 2);

        if (!_raceRowEventsLogged)
        {
            _raceRowEventsLogged = true;
            _log.Info($"[RaceSelect] Events der Zeile: [{string.Join(", ", registered)}]");
        }

        if (evt == null || evt->Listener == null || !IsReadable(evt->Listener))
        {
            _log.Info($"[RaceSelect] {label}: kein {wanted}-Event registriert - nicht ausgeloest.");
            return false;
        }

        var data = default(AtkEventData);
        evt->Listener->ReceiveEvent(evt->State.EventType, (int)evt->Param, evt, &data);
        return true;
    }

    /// <summary>Finds the first event of a given type on a node or its component
    /// children, collecting every registered type for the diagnostic log.</summary>
    private unsafe AtkEvent* FindEventOfType(AtkResNode* node, AtkEventType wanted, List<string> registered, int depth)
    {
        if (node == null) return null;

        AtkEvent* found = null;
        var evt   = node->AtkEventManager.Event;
        var guard = 0;
        while (evt != null && guard++ < 32)
        {
            if (!IsReadable(evt)) break;
            registered.Add($"{node->NodeId}:{evt->State.EventType}");
            if (found == null && evt->State.EventType == wanted) found = evt;
            evt = evt->NextEvent;
        }

        if (depth <= 0 || (int)node->Type < 1000) return found;
        var comp = ((AtkComponentNode*)node)->Component;
        if (comp == null || !IsReadable(comp)) return found;
        for (var j = 0; j < comp->UldManager.NodeListCount; j++)
        {
            var sub = FindEventOfType(comp->UldManager.NodeList[j], wanted, registered, depth - 1);
            if (found == null) found = sub;
        }
        return found;
    }

    /// <summary>
    /// Dispatches a node's registered click event to its listener - the same
    /// path PressFocusedOk uses (AtkEvent linked list, ReceiveEvent with a
    /// zeroed AtkEventData). Returns false when the node carries no click event.
    /// </summary>
    private unsafe bool DispatchClick(AtkResNode* node)
    {
        var registered = new List<string>();
        AtkEvent* best = null;
        var bestRank = int.MaxValue;
        ScanClickCandidates(node, registered, ref best, ref bestRank);

        if (best == null || best->Listener == null) return false;

        var data = default(AtkEventData);
        best->Listener->ReceiveEvent(best->State.EventType, (int)best->Param, best, &data);
        return true;
    }

    // -- Benachrichtigungen / Einladungen (V5.9) ---------------------
    //
    // Invitations (free company, party, friend list) arrive as a popup that a
    // sighted player clicks. There is no keybind for it in the game's own list
    // (checked against the keybind dump), so for the user the invitation simply
    // expired: log 2026-07-18, invite at 18:15:47, "wurde abgebrochen" at
    // 18:20:48 - five minutes of counting down and no way to answer.
    //
    // The window names are taken from the log (_NotificationFcJoin,
    // _NotificationFriend, _NotificationParty, _Notification), not guessed.
    private static readonly string[] InviteNotificationAddons =
        ["_NotificationFcJoin", "_NotificationParty", "_NotificationFriend", "_Notification"];

    /// <summary>Name of the visible notification window, or empty.</summary>
    private unsafe string FindOpenNotification(out AtkUnitBase* addon)
    {
        addon = null;
        foreach (var n in InviteNotificationAddons)
        {
            var ptr = _gameGui.GetAddonByName(n);
            if (ptr.IsNull) continue;
            var a = (AtkUnitBase*)(nint)ptr;
            if (a == null || !a->IsVisible) continue;
            addon = a;
            return n;
        }
        return string.Empty;
    }

    /// <summary>
    /// Activates the open notification - the keyboard equivalent of clicking
    /// the popup. Dispatches the registered click event of the best candidate
    /// node, the same path <see cref="DispatchClick"/> uses for the character
    /// creation rows, so the game runs its own handler (a confirmation dialog
    /// usually follows, and those the plugin already reads).
    ///
    /// The structure of these windows is NOT dumped yet, so the whole node tree
    /// is searched and every registered event is logged - after the first real
    /// invitation the log names the exact button and this can be narrowed down.
    /// The text of the node being pressed is announced BEFORE pressing, so a
    /// wrong target (e.g. "Ablehnen") is audible rather than silent.
    /// </summary>
    public unsafe void ActivateNotification()
    {
        var name = FindOpenNotification(out var addon);
        if (name.Length == 0)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.NoOpenNotification);
            _log.Info("[Notify] Aktivierung angefordert, aber kein Benachrichtigungsfenster sichtbar.");
            return;
        }

        var registered = new List<string>();
        AtkEvent* best = null;
        var bestRank = int.MaxValue;
        var bestText = string.Empty;

        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null) continue;

            var before = bestRank;
            ScanClickCandidates(node, registered, ref best, ref bestRank);
            if (bestRank < before) bestText = GetTextFromNodeTree(node);

            if ((int)node->Type < 1000) continue;
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null) continue;
            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                var child = comp->UldManager.NodeList[j];
                if (child == null) continue;
                var childBefore = bestRank;
                ScanClickCandidates(child, registered, ref best, ref bestRank);
                if (bestRank < childBefore)
                {
                    var t = GetTextFromNodeTree(child);
                    bestText = t.Length > 0 ? t : GetTextFromNodeTree(node);
                }
            }
        }

        _log.Info($"[Notify] {name}: Events=[{string.Join(", ", registered.Distinct())}], " +
                  $"Kandidat={(best != null ? best->State.EventType.ToString() : "KEINER")}, " +
                  $"Text='{bestText}'");

        if (best == null || best->Listener == null)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.NotificationNotResponding);
            return;
        }

        _tolk.SpeakInterrupt(bestText.Length > 0 ? AccessibilityStrings.Activating(bestText) : AccessibilityStrings.NotificationActivated);

        var data = default(AtkEventData);
        best->Listener->ReceiveEvent(best->State.EventType, (int)best->Param, best, &data);
    }

    /// <summary>
    /// Announces an incoming notification and how to answer it, and logs its
    /// full text inventory once so the window's structure becomes known without
    /// asking the user for a Strg+F5 dump during the five-minute window.
    /// </summary>
    private unsafe void OnNotificationOpen(string name, AtkUnitBase* addon)
    {
        var texts = new List<string>();
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || node->Type != NodeType.Text || !node->IsVisible()) continue;
            var t = AtkText.Read((AtkTextNode*)node).Trim();
            if (t.Length > 0) texts.Add($"id{node->NodeId}:'{t}'");
        }
        _log.Info($"[Notify] {name} geoeffnet. Sichtbare Texte: {(texts.Count > 0 ? string.Join(" | ", texts) : "keine")}");

        // The invitation message itself already came through chat and toast;
        // what is missing is the way to answer it.
        _tolk.Speak(AccessibilityStrings.NotificationAccept(_config.KeyNotification));
    }

    /// <summary>True for text that is only digits and separators (a currency
    /// amount like "400" or "1.234"), i.e. carries no words.</summary>
    private static bool IsBareNumber(string text)
    {
        var hasDigit = false;
        foreach (var c in text)
        {
            if (char.IsDigit(c)) { hasDigit = true; continue; }
            // ':' laesst Zeit-/Timer-Formate ("87:54", "0:44", "1:23:45") als
            // Zaehler durchgehen - ein sich sekuendlich aenderndes M:SS ist ein
            // laufender Timer, den der generische Scanner nie vorlesen soll.
            if (c is ' ' or '.' or ',' or '/' or '%' or ':') continue;
            return false;
        }
        return hasDigit;
    }

    /// <summary>
    /// The same text with every running clock blanked out, e.g.
    /// <c>"Schwäche den Gegner ..., St. 14, 19:38, Dodos an Bord"</c> becomes
    /// <c>"Schwäche den Gegner ..., St. 14, #, Dodos an Bord"</c>. Used ONLY as the
    /// dedup key of the focus reader - never for anything that gets spoken.
    /// <para>
    /// WHY: <see cref="IsBareNumber"/> already keeps a timer that sits in its OWN
    /// text node quiet, but the focus reader composes a whole tracker line out of
    /// several nodes, and the countdown then rides along INSIDE a sentence. A plain
    /// string comparison saw a different sentence every second while the focus had
    /// not moved at all, so the levequest objective read itself out once per second
    /// (log 2026-08-19 09:38:34-09:39:52, user: "die wird aber ununterbrochen
    /// vorgelesen"). Blanking the clock in the KEY keeps the time in the
    /// announcement - it matters on a timed leve - while its ticking stops counting
    /// as a new item.
    /// </para>
    /// <para>
    /// Deliberately narrow: only h:mm / m:ss / h:mm:ss shaped tokens, bounded by
    /// non-digits. Anything wider would start swallowing real changes - a value the
    /// player just altered with left/right (a slider reading "40" then "50") lives
    /// on the same node too, and that one MUST still speak.
    /// </para>
    /// </summary>
    private static string StripLiveClocks(string text)
    {
        // Fast path: no colon, no clock. Costs one scan and allocates nothing,
        // which matters because this runs on every frame the focus is read.
        if (string.IsNullOrEmpty(text) || text.IndexOf(':') < 0) return text;

        StringBuilder? sb = null;
        var i = 0;
        while (i < text.Length)
        {
            var end = ClockTokenEnd(text, i);
            if (end < 0)
            {
                sb?.Append(text[i]);
                i++;
                continue;
            }
            sb ??= new StringBuilder(text.Length).Append(text, 0, i);
            sb.Append('#');
            i = end;
        }
        return sb?.ToString() ?? text;
    }

    /// <summary>
    /// Index just past a clock token starting at <paramref name="start"/>, or -1
    /// when none starts there. A clock is one or two digits, a colon, and one or two
    /// further two-digit groups; it must be bounded by non-digits on both sides so
    /// that a ratio inside a longer number is not mistaken for one.
    /// </summary>
    private static int ClockTokenEnd(string text, int start)
    {
        if (start > 0 && char.IsDigit(text[start - 1])) return -1;

        var i = start;
        var lead = 0;
        while (i < text.Length && char.IsDigit(text[i])) { i++; lead++; }
        if (lead is < 1 or > 2) return -1;               // "123:45" is not a clock
        if (i >= text.Length || text[i] != ':') return -1;
        i++;

        for (var groups = 0; ; groups++)
        {
            var j = i;
            var digits = 0;
            while (j < text.Length && char.IsDigit(text[j])) { j++; digits++; }
            if (digits != 2) return -1;                  // ":5" and ":123" are not
            i = j;
            if (groups == 0 && i < text.Length && text[i] == ':') { i++; continue; }
            break;
        }

        return i < text.Length && char.IsDigit(text[i]) ? -1 : i;
    }

    /// <summary>
    /// True when two texts are equal once every running clock is blanked out -
    /// i.e. the only thing that changed is a ticking counter. Used as the dedup
    /// comparison wherever changed text is announced, so a line such as
    /// "Time Elapsed: 0:04/Average Wait Time: 5m" is not read once per second
    /// while real content changes still are.
    /// </summary>
    private static bool SameIgnoringClocks(string? a, string? b)
    {
        if (ReferenceEquals(a, b)) return true;
        // A null on one side is a real change (first read / cleared line), not a
        // ticking clock - announce it.
        if (a is null || b is null) return false;
        if (a == b) return true;
        return StripLiveClocks(a) == StripLiveClocks(b);
    }

    /// <summary>Whether a named addon currently exists and is visible.</summary>
    private unsafe bool IsAddonVisible(string addonName)
    {
        var ptr = _gameGui.GetAddonByName(addonName);
        if (ptr.IsNull) return false;
        return ((AtkUnitBase*)(nint)ptr)->IsVisible;
    }

    /// <summary>Set when a gil shop window opens, cleared once its quantity hint
    /// has been spoken - so the hint comes once per visit, not on every row.</summary>
    private bool _shopQuantityHintPending;

    private void OnShopOpen(AddonEvent type, AddonArgs args) => _shopQuantityHintPending = true;

    /// <summary>
    /// After the first row of a freshly opened shop: where the quantity field is.
    /// Queued, not interrupting, so the row itself is heard first. Only when the
    /// focused row really HAS a quantity field - the buyback list of the same
    /// window does not.
    /// </summary>
    private unsafe void MaybeSpeakShopQuantityHint(AtkResNode* node)
    {
        if (!_shopQuantityHintPending) return;
        var row = FindShopRow(node);
        if (row == null || FindNumericInput(((AtkComponentNode*)row)->Component) == null) return;
        if (FindAddonNameForNode(node) != "Shop") return;

        _shopQuantityHintPending = false;
        _tolk.Speak(AccessibilityStrings.ShopQuantityHint);
    }

    /// <summary>
    /// The quantity field of a gil shop row. Value and editing state come from
    /// the component, not from its text, which is zero-padded on the tens digit.
    /// </summary>
    private unsafe bool TryReadShopQuantityFocus(AtkResNode* node, out string text)
    {
        text = string.Empty;
        if (node == null) return false;

        AtkComponentNumericInput* input = null;
        var cur = node->ParentNode;
        for (var up = 0; up < 2 && cur != null && input == null; up++, cur = cur->ParentNode)
        {
            if ((int)cur->Type < 1000) continue;
            var comp = ((AtkComponentNode*)cur)->Component;
            if (comp != null && comp->GetComponentType() == ComponentType.NumericInput)
                input = (AtkComponentNumericInput*)comp;
        }
        if (input == null || FindShopRow(node) == null || FindAddonNameForNode(node) != "Shop") return false;

        text = input->IsActive
            ? AccessibilityStrings.ShopQuantityEditing(input->Value, input->CurrentDigitMultiplier)
            : AccessibilityStrings.ShopQuantityField(input->Value);

        var raw = $"value={input->Value} aktiv={input->IsActive} stelle={input->CurrentDigitMultiplier}";
        if (raw != _lastShopQuantityRaw)
        {
            _lastShopQuantityRaw = raw;
            _log.Info($"[Shop] Mengenfeld {raw}");
        }
        return true;
    }

    private string _lastShopQuantityRaw = string.Empty;

    /// <summary>
    /// Appends the quantity to a gil shop row when the field holds more than 1.
    /// The row price is then the total, so the count has to be spoken with it.
    /// </summary>
    private unsafe string AppendShopRowQuantity(AtkResNode* node, string text)
    {
        if (!_shopRowItemActive || string.IsNullOrEmpty(text)) return text;

        var row = FindShopRow(node);
        if (row == null) return text;
        var input = FindNumericInput(((AtkComponentNode*)row)->Component);
        if (input == null || input->Value <= 1 || FindAddonNameForNode(node) != "Shop") return text;

        return text + AccessibilityStrings.ShopRowQuantity(input->Value);
    }

    /// <summary>The first NumericInput among a component's direct children, or null.</summary>
    private static unsafe AtkComponentNumericInput* FindNumericInput(AtkComponentBase* comp)
    {
        for (var i = 0; comp != null && i < comp->UldManager.NodeListCount; i++)
        {
            var child = comp->UldManager.NodeList[i];
            if (child == null || (int)child->Type < 1000) continue;
            var c = ((AtkComponentNode*)child)->Component;
            if (c != null && c->GetComponentType() == ComponentType.NumericInput) return (AtkComponentNumericInput*)c;
        }
        return null;
    }

    // Shop windows list gear as bare "name, price" rows - no level, no
    // wearability. While one is open, spoken row texts get the gear info
    // appended when a row part matches an equipment name. Addon names are
    // community knowledge, NOT verified against a dump yet - if a shop stays
    // unenriched, the [Accessibility] Addon: log line names the real window.
    private static readonly string[] ShopAddons =
    {
        "Shop", "ShopExchangeItem", "ShopExchangeCurrency", "InclusionShop",
    };

    /// <summary>
    /// The item a focused exchange ROW stands for, or 0 when the focus is not on
    /// one. Also reads that row's price into <c>_shopRowPrice</c>.
    ///
    /// AN ITEM LINK WAS THE FIRST TRY AND IS REFUTED. The row text looked like a
    /// link in the log ("H?%I?&amp;ZeigerhändchenIH"), but the probe reported
    /// link=0 for every text in every row (2026-08-16 00:30/00:31) - Dalamud's
    /// parser finds no ItemPayload there. The name is therefore resolved through
    /// the item sheet by name, over ALL items: the existing shop enrichment uses
    /// an equipment-only map (<c>BuildGearNameCache</c> skips every row without
    /// an equip slot), which is exactly why a minion or a mount voucher stayed a
    /// bare name while a hat got its full stat line.
    ///
    /// THE ROW MUST BE A LIST ROW. Climbing is capped at three levels AND at the
    /// nearest ListItemRenderer, so a button or the window frame can never adopt
    /// the first item of the list. That failure is not hypothetical - the log has
    /// the whole list read out as one line with the FIRST item's stats appended
    /// (00:16:30, focus on node id=7: "Goblin-Kappe, Chocomoppel-Maske, Bunte
    /// Haarschleife, Stufe 1, ...").
    /// </summary>
    private unsafe uint ResolveShopRowItemId(AtkResNode* node)
    {
        if (node == null) return 0;

        var shopOpen = false;
        foreach (var addon in ShopAddons)
        {
            if (IsAddonVisible(addon)) { shopOpen = true; break; }
        }
        if (!shopOpen) return 0;

        // MEASURED, NOT ASSUMED (probe 2026-08-16 00:30/00:31, exchange window at
        // the achievement NPC). The focus sits on a collision node whose PARENT is
        // the row: "[0] id=12 typ=8 komp=- [1] id=41005 typ=1019
        // komp=ListItemRenderer [2] id=20 komp=TreeList". Inside the row exactly
        // three texts carry anything: id=3 the name, id=6 the price, id=8 a second
        // number. The item-link route this used to take is REFUTED for this window
        // - every text probed there reported link=0.
        var row = FindShopRow(node);
        if (row == null) return 0;

        var name = ReadRowText(row, RowNameNodeId);
        if (name.Length == 0) return 0;

        // The price is read here as well, so the announcement and the description
        // come from the same row read - and are never mixed up between rows.
        // Not in the gil shop (Shop): its rows are laid out differently and its
        // price is already part of the spoken row text. Buy rows have a Res node
        // as id=6, buyback rows the QUANTITY ("1" under "Anzahl", price "174" is
        // id=7) - read as price it became "Preis 1" (dumps 2026-10-06 19:04/19:05,
        // log 19:04:39). Its currency is gil, which SpecialShop does not carry.
        if (FindAddonNameForNode(node) == "Shop") return _inventory.ResolveItemIdByName(name);

        var priceText = ReadRowText(row, RowPriceNodeId);
        _shopRowPrice = uint.TryParse(priceText, out var price) ? price : 0;

        return _inventory.ResolveItemIdByName(name);
    }

    // Row node ids of the currency exchange window, from the probe named above.
    // id=8 carries a second number ("0" on every row measured) whose meaning is
    // NOT established - most likely the amount already owned - so it stays unspoken.
    private const uint RowNameNodeId  = 3;
    private const uint RowPriceNodeId = 6;

    /// <summary>Text of one node inside a row, by node id. Cleaned, so payload
    /// markers never reach the caller.</summary>
    private unsafe string ReadRowText(AtkResNode* row, uint nodeId)
    {
        var comp = ((AtkComponentNode*)row)->Component;
        if (comp == null || !IsReadable(comp)) return string.Empty;

        for (var i = 0; i < comp->UldManager.NodeListCount; i++)
        {
            var child = comp->UldManager.NodeList[i];
            if (child == null || child->NodeId != nodeId || child->Type != NodeType.Text) continue;
            return AtkText.ReadClean((AtkTextNode*)child).Trim();
        }
        return string.Empty;
    }

    /// <summary>The list row (ListItemRenderer) the focus sits in, or null.</summary>
    private unsafe AtkResNode* FindShopRow(AtkResNode* node)
    {
        var cur = node == null ? null : node->ParentNode;
        for (var up = 0; up < 3 && cur != null; up++, cur = cur->ParentNode)
        {
            if ((int)cur->Type < 1000) continue;
            var comp = ((AtkComponentNode*)cur)->Component;
            if (comp == null || !IsReadable(comp)) continue;
            if (comp->GetComponentType() == ComponentType.ListItemRenderer) return cur;
        }
        return null;
    }

#if DEBUG
    /// <summary>Die Fenster, die <see cref="ProbeFocusContext"/> vermisst.</summary>
    private static readonly string[] ProbeAddonNames = { "Currency", "SocialList", "PcSearchDetail" };

    private nint _lastProbedNodePtr;

    /// <summary>
    /// SONDE fuer die drei Fenster aus der User-Meldung vom 2026-08-16: das
    /// Vermoegen (Currency), die Ergebnisliste der Sozialliste (SocialList) und
    /// die Suchmaske (PcSearchDetail).
    ///
    /// WAS SIE BEANTWORTET, und warum der Strg+F5-Dump dafuer nicht reicht: der
    /// Dump zeigt Knotentypen und Texte, aber KEINE Icon-Ids. Genau daran haengt
    /// das Vermoegen-Fenster - dort steht neben jeder Zahl nur ein Symbol, und
    /// welche Waehrung das ist, sagt kein Text (Log 11:49: "49.457, Woche,
    /// Gesamt"). Ueber die Icon-Id kommt der Name aus dem Item-Sheet
    /// (InventoryService.ResolveIconItem, dieselbe Aufloesung wie im Inventar).
    /// Die Sonde loest gleich mit auf, damit im Log steht, ob der Weg ueberhaupt
    /// traegt, statt nur eine Zahl zu melden, die noch jemand nachschlagen muss.
    ///
    /// Sie protokolliert den ELTERN-Container des Fokus mit allen seinen Kindern,
    /// weil die gesuchte Angabe nie am Fokusknoten selbst haengt: der Fokus sitzt
    /// auf einem Kollisionsknoten, Text und Symbol sind seine Geschwister (so war
    /// es schon im Tauschfenster, siehe <see cref="ProbeShopRow"/>).
    ///
    /// Eine Zeile je Fokuswechsel - mit eigenem Zeigervergleich statt
    /// _lastFocusedNodePtr, weil der erst weiter unten gesetzt wird und mehrere
    /// Ausstiege dazwischenliegen. Faellt raus, sobald die drei Fenster gebaut
    /// sind (siehe debug_probe_convention).
    /// </summary>
    private unsafe void ProbeFocusContext(AtkResNode* node)
    {
        if (node == null || (nint)node == _lastProbedNodePtr) return;

        var addon = FindAddonNameForNode(node);
        if (Array.IndexOf(ProbeAddonNames, addon) < 0) return;
        _lastProbedNodePtr = (nint)node;

        // Vom Fokus aufwaerts bis zur ersten lesbaren Komponente - das ist die
        // "Zeile" bzw. das Feld, zu dem der Fokus gehoert.
        var cur = node->ParentNode;
        for (var up = 0; up < 4 && cur != null; up++, cur = cur->ParentNode)
        {
            if ((int)cur->Type < 1000) continue;
            var comp = ((AtkComponentNode*)cur)->Component;
            if (comp == null || !IsReadable(comp)) continue;

            var parts = new List<string>();
            CollectProbeParts(comp, parts, depth: 0);

            // DER TOOLTIP, und er ist nach der ersten Messrunde dazugekommen: im
            // Vermoegen-Fenster fand die Sonde in KEINER Zeile ein Symbol
            // (12:23:30 bis 12:23:45, nur die Zahlen und die beiden
            // Spaltenwoerter). Der Name der Waehrung muss also woanders herkommen,
            // und der Tooltip ist der Weg, den dieses Plugin fuer symbolgetriebene
            // Bedienelemente schon geht (Konfigurations-Reiter,
            // TryReadConfigFocusRow).
            var tip = _tooltips.TryGetTooltipDeep(node);
            if (!string.IsNullOrWhiteSpace(tip)) parts.Add($"Tooltip='{tip.Trim()}'");

            // Listenzustand: bei SocialList sass der Fokus direkt in der
            // Listen-Komponente und die erste Sonde meldete "NICHTS LESBAR" - was
            // an ihr lag, nicht an der Liste. Laenge und Auswahl sagen, ob
            // ueberhaupt Zeilen da waren.
            if (IsListComponent(comp->GetComponentType()))
            {
                var list = (AtkComponentList*)comp;
                parts.Add($"ListLen={GetListEntryCount(list)} Sel={list->SelectedItemIndex}");
            }

            _log.Info($"[UiProbe] {addon}: Fokus id={node->NodeId} typ={(int)node->Type} "
                      + $"in Comp id={cur->NodeId} typ={comp->GetComponentType()} "
                      + $"-> {(parts.Count > 0 ? string.Join(" | ", parts) : "NICHTS LESBAR")}");
            return;
        }

        _log.Info($"[UiProbe] {addon}: Fokus id={node->NodeId} typ={(int)node->Type} "
                  + "- keine lesbare Eltern-Komponente in vier Ebenen.");
    }

    /// <summary>
    /// Sammelt Texte und Symbole einer Komponente - und, bis zu zwei Ebenen
    /// tief, die ihrer Unter-Komponenten.
    ///
    /// DIE TIEFE IST DER GRUND FUER DIESE METHODE. Die erste Fassung sah nur die
    /// direkten Kinder und meldete fuer die Ergebnisliste der Sozialliste
    /// deshalb "NICHTS LESBAR" (12:24:12): dort ist jede ZEILE eine eigene
    /// Komponente (ListItemRenderer), und die Namen stecken eine Ebene tiefer.
    /// Zwei Ebenen und nicht mehr, damit eine lange Liste das Log nicht flutet.
    /// </summary>
    private unsafe void CollectProbeParts(AtkComponentBase* comp, List<string> parts, int depth)
    {
        if (comp == null || depth > 2 || parts.Count > 40) return;

        for (var i = 0; i < comp->UldManager.NodeListCount; i++)
        {
            var child = comp->UldManager.NodeList[i];
            if (child == null) continue;

            if (child->Type == NodeType.Text)
            {
                var t = AtkText.ReadClean((AtkTextNode*)child).Trim();
                if (t.Length > 0) parts.Add($"Text{child->NodeId}='{t}'");
                continue;
            }

            if ((int)child->Type < 1000) continue;

            var childComp = ((AtkComponentNode*)child)->Component;
            if (childComp == null) continue;

            var icon = FindSlotIcon(childComp);
            if (icon != null && icon->IconId != 0)
            {
                // Gleich aufgeloest: eine nackte Icon-Id waere ein zweiter
                // Arbeitsgang, und ob die Aufloesung traegt, ist die eigentliche
                // Frage dieser Sonde.
                var (name, itemId) = _inventory.ResolveIconItem(icon->IconId);
                parts.Add($"Icon{child->NodeId}={icon->IconId}"
                          + (name.Length > 0 ? $" -> '{name}' (Item {itemId})" : " -> UNBEKANNT"));
            }

            CollectProbeParts(childComp, parts, depth + 1);
        }
    }

    // ENTFERNT 2026-08-19: ProbeShopRow. Sie sollte messen, WO in der Zeile der
    // Preis eines Tauschladens steht - das ist beantwortet und gebaut (Preis +
    // "du hast N" stehen seit 2026-08-16 in der Ansage). Nach der
    // Sonden-Konvention faellt sie damit raus.
#endif


    /// <summary>Appends ", für 2 Errungenschaftszertifikate" to a resolved
    /// exchange row. Silent for every other focus, and silent when the row
    /// carried no price.</summary>
    private string AppendShopPrice(string text)
    {
        if (!_shopRowItemActive || _shopRowPrice == 0 || string.IsNullOrEmpty(text)) return text;

        var currency = _specialShops.CurrencyFor(_lastFocusedItemId, _shopRowPrice);
        text += AccessibilityStrings.ShopPrice(_shopRowPrice, currency.Name);

        // WIE VIELE MARKEN MAN HAT. Ein sehender Spieler liest das dauerhaft im
        // Fenster ab, deshalb darf es nicht an einer Taste haengen - aber an JEDER
        // Zeile waere es Geplapper, denn beim Blaettern aendert es sich nicht.
        // Gesagt wird es also, sobald sich etwas daran AENDERT: beim ersten
        // Eintrag einer Waehrung, und wieder nach einem Tausch, wenn der Bestand
        // gesunken ist. Genau dann ist die Zahl auch neu.
        if (currency.Id == 0) return text;
        var owned = _inventory.CountOf(currency.Id);
        if (owned < 0) return text;

        if (currency.Id == _spokenCurrencyId && owned == _spokenCurrencyCount) return text;
        _spokenCurrencyId    = currency.Id;
        _spokenCurrencyCount = owned;
        _log.Info($"[Shop] Bestand Währung {currency.Id}: {owned}.");
        return text + AccessibilityStrings.ShopOwned(owned);
    }

    /// <summary>
    /// Quest-reward choices on JournalResult carry the item name only as a
    /// tooltip on the collision node (dump 2026-10-31 16:16: tip="Titan-Bastardschwert",
    /// no Item-Slot line, speech was the bare name). The icon picture is set,
    /// but the icon id does not resolve, so <see cref="GearInfoService.DescribeGear"/>
    /// never ran. An unambiguous sheet name gets the same stat line as an
    /// inventory slot. Buttons such as "Abschließen" are not item names and
    /// stay unchanged. JournalRewardItem keeps the same rule.
    /// </summary>
    private unsafe string AppendQuestRewardStats(AtkResNode* node, string text)
    {
        if (!QuestRewardSpeech.NameNeedsStats(FindAddonNameForNode(node), !string.IsNullOrEmpty(_lastFocusedItemName)))
            return text;
        if (string.IsNullOrEmpty(text)) return text;

        var name = TolkService.Sanitize(text).Trim();
        var itemId = _inventory.ResolveItemIdByName(name);
        if (itemId == 0) return text;

        _lastFocusedItemId = itemId;
        _questRewardItemActive = true;
        var spoken = QuestRewardSpeech.WithStats(
            name,
            _inventory.ResolveItemLabel(itemId),
            _gearInfo.DescribeItemBasics(itemId),
            _gearInfo.DescribeGear(itemId),
            _gearInfo.DescribeOwnClasses(itemId),
            _inventory.IsAnyCopyRegisteredToGearset(itemId) ? AccessibilityStrings.InGearsetShort : string.Empty);
        _log.Info($"[Quest] Belohnung Werte id={itemId} '{spoken}'");
        return spoken;
    }

    /// <summary>Appends "Stufe X, tragbar/nicht tragbar" to a spoken text while a
    /// shop is open and one of its comma-parts is an equipment name. The text
    /// itself is never altered, only extended - prices etc. stay audible.</summary>
    private string AppendShopGearInfo(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;

        var shopOpen = false;
        foreach (var name in ShopAddons)
        {
            if (IsAddonVisible(name)) { shopOpen = true; break; }
        }
        if (!shopOpen) return text;

        var parts = text.Split(", ");
        var info = string.Empty;
        for (var i = 0; i < parts.Length; i++)
        {
            // Shop rows wrap the item name in SeString payload bytes
            // (0x02..0x03, log 2026-07-16 18:21: '226, <payload>Laien-
            // Hanfbundhaube<payload>') - match on the sanitized name, the
            // same form the user hears.
            var sourceName = TolkService.Sanitize(parts[i]);
            var itemId = _inventory.ResolveItemIdByName(sourceName);
            if (itemId != 0)
            {
                parts[i] = _inventory.ResolveItemLabel(itemId);
                if (info.Length == 0)
                {
                    // Category first. For armour that is the slot ("Kopf"),
                    // which the row text does not say.
                    var basics = _gearInfo.DescribeItemBasics(itemId);
                    var gear = _gearInfo.DescribeGear(itemId);
                    info = basics.Length == 0 ? gear
                        : gear.Length == 0 ? basics
                        : $"{basics}, {gear}";
                }
            }
            else parts[i] = _gearInfo.TranslateClassLabel(parts[i]);
        }
        text = string.Join(", ", parts);
        return info.Length > 0 ? $"{text}, {info}" : text;
    }

    /// <summary>
    /// Name of the item the focused node belongs to, or "" if it is not an item
    /// slot. Item slots (inventory grid, hand-over Request, quest reward) carry
    /// an icon but no text, so we climb from the focused collision node to its
    /// slot component, read the icon id and resolve it against the item sheets.
    /// The same climb already resolves button labels (log confirms), so reaching
    /// the slot component this way is proven.
    /// </summary>
    private unsafe string ResolveFocusedItemName(AtkResNode* node)
    {
        _itemSlotDeferring = false;
        _lastFocusedItemId = 0; // reset first; set below only for a resolved item

        // Climb to the nearest ancestor-or-self COMPONENT node (the focus sits
        // on the slot's collision child). Evaluate exactly that component: if it
        // is an item slot (has an icon) resolve the name, otherwise stop - do
        // NOT keep climbing into the addon, or a button/window could pick up an
        // unrelated decorative icon and be mis-announced as an item.
        var cur = node;
        for (var up = 0; up < 3 && cur != null; up++)
        {
            if ((int)cur->Type >= 1000)
            {
                var comp = ((AtkComponentNode*)cur)->Component;
                if (comp == null) return string.Empty;

                // Character window: the slot's own name comes first ("Kopf, ..."),
                // and an empty slot says so instead of falling silent - its icon is
                // a silhouette (uint.MaxValue), which the empty check below never
                // matched. See CharacterEquipSlot for how the slot is identified.
                var isCharacterSlot = CharacterEquipSlot.TryDescribe(cur, FindAddonNameForNode(cur), _data, _log,
                                                                     out var characterSlotName, out var characterEmpty,
                                                                     out var characterWear);
                if (isCharacterSlot && characterEmpty.Length > 0)
                {
                    _log.Info($"[CharSlot] '{characterSlotName}' leer");
                    return $"{characterSlotName}, {characterEmpty}";
                }

                var icon = FindSlotIcon(comp);
                if (icon == null) return string.Empty; // a real control, but not an item slot

                // Owned slots are resolved through the client's display sort map.
                // No tooltip-opening delay or ambiguous reverse icon lookup.
                var owned = _focusedOwnedSlot;
                if (owned.Status == ItemSlotService.OwnedSlotStatus.Updating)
                {
                    if ((nint)node != _itemDeferNode)
                    {
                        _itemDeferNode = (nint)node;
                        _itemDeferFrames = 0;
                    }
                    if (_itemDeferFrames++ < ItemDeferMaxFrames)
                    {
                        _itemSlotDeferring = true;
                        return string.Empty;
                    }
                    return AccessibilityStrings.FocusedItemUnavailable;
                }
                if (owned.Status == ItemSlotService.OwnedSlotStatus.Ready && owned.ItemId == 0)
                    return AccessibilityStrings.EmptySlot;

                // Empty slots must SPEAK (user 2026-07-16: silent cursor moves
                // in the bag/armoury are indistinguishable from a stuck cursor).
                // Only genuine slot components (Icon/DragDrop) with icon id 0
                // say "Leer" - that combination is the empty-item-slot
                // signature. Icon-decorated controls carry a REAL icon id
                // (ConfigSystem tabs, DragDrop) or match only via the wrapper
                // branch (armoury category tabs, Base) and stay silent.
                var compType = comp->GetComponentType();
                var isItemSlot = compType is ComponentType.Icon or ComponentType.DragDrop;
                if (icon->IconId == 0)
                    return isItemSlot && ((AtkResNode*)cur)->IsVisible() ? AccessibilityStrings.EmptySlot : string.Empty;

                // THE GAME'S OWN ANSWER FIRST, THE PICTURE ONLY AS A FALLBACK.
                // Reverse-looking an item up by its icon cannot tell two items
                // apart that share one, and 9198 icons in the sheet do: three
                // neighbouring bag slots holding Maple, Ash and Yew Branch all
                // announced "Ash Branch" (user 2026-09-04, confirmed by
                // [ItemSlotProbe] 16:24). ItemSlotService reads AgentItemDetail
                // instead - see there for why the slot-array route was measured
                // and thrown away.
                //
                // THE ONE FRAME OF PATIENCE is the whole trick. At this point in
                // the frame the agent still describes the slot the cursor just
                // LEFT; one frame later it is right, measured on all 41 focus
                // changes of the probe run 23:25. So while it is provably stale we
                // announce NOTHING and come back next frame - about 17 ms, below
                // what anyone can hear - rather than speak the previous item.
                // The budget is capped so a slot the agent never claims (quest
                // rewards, some shop rows) still gets its old icon-based name
                // instead of falling silent.
                if ((nint)node != _itemDeferNode)
                {
                    _itemDeferNode   = (nint)node;
                    _itemDeferFrames = 0;
                    _itemDeferBudget = ItemDeferMaxFrames;
                }
                var deferExhausted = _itemDeferFrames >= _itemDeferBudget;
                // Crafting log material rows know their item without asking the
                // agent or the picture: the selected recipe lists it. The agent
                // did not always answer there, and the picture fallback then
                // named Weichsilber-Barren for Bronzebarren (same icon 20803,
                // log 2026-10-07 21:01:59).
                var recipeItemId = ResolveRecipeMaterialItemId((AtkResNode*)cur);
                var agentWait    = SlotWait.None;
                var agentItemId  = recipeItemId != 0
                    ? recipeItemId
                    : _itemSlots.TryResolve(comp, icon->IconId, _lastSpokenSlotItemId,
                                            deferExhausted, out agentWait);
                if (agentItemId == 0 && agentWait != SlotWait.None && !deferExhausted)
                {
                    // Both an unopened detail and a stale detail have a short
                    // bounded wait; owned slots never depend on either.
                    if (agentWait == SlotWait.AgentOpening) _itemDeferBudget = ItemDeferOpeningFrames;
                    _itemDeferFrames++;
                    _itemSlotDeferring = true;
                    return string.Empty;
                }

                string name;
                uint   itemId;
                if (agentItemId != 0)
                {
                    itemId = agentItemId;
                    name   = _inventory.ResolveItemLabel(itemId);
                }
                else
                {
                    (name, itemId) = _inventory.ResolveIconItem(icon->IconId);
                }
                if (string.IsNullOrEmpty(name)) return isCharacterSlot ? characterSlotName : string.Empty;
                _lastFocusedItemId = itemId; // remembered for the description dwell
                // Survives the deferral frames, unlike _lastFocusedItemId, which is
                // cleared at the top of every call: a stale agent is recognised by
                // still naming the item of the PREVIOUS focus, and that comparison
                // has to hold across the frames spent waiting for it.
                _lastSpokenSlotItemId = itemId;

                // Category and item level for EVERY item ("Baustein,
                // Gegenstandsstufe 1") - the tooltip lines a sighted player
                // reads while the cursor sits on the slot.
                // Not in the Character window, though: there the slot name already
                // says it, and "Kopf, Leinenturban, Kopf" would say it twice.
                var basics = isCharacterSlot ? string.Empty : _gearInfo.DescribeItemBasics(itemId);

                // Equipment gets level + wearability appended ("Bronzegladius,
                // Stufe 5, tragbar") - the info a blind player needs when
                // browsing gear slots or shop wares. "" for non-equipment.
                var gear = _gearInfo.DescribeGear(itemId);

                // Which of the player's own classes use the piece, and whether it
                // carries the gearset mark - the two facts that stop a piece from
                // being sold by accident while browsing the armoury or a shop.
                var owners = _gearInfo.DescribeOwnClasses(itemId);
                var set    = _inventory.IsAnyCopyRegisteredToGearset(itemId)
                    ? AccessibilityStrings.InGearsetShort : string.Empty;

                // Prepend the stack count so the user hears "10 mal Eichenholz".
                var qty = ReadIconQuantity(icon);

                // Condition and spiritbond - the lines of the tooltip that cannot
                // be worked out from anything else on the slot (user 2026-09-12,
                // armoury chest; 2026-10-04: a bare percentage did not say WHICH of
                // the two it was). Always read from the item INSTANCE, never from
                // the tooltip text, which trails the cursor - see ItemWearText.
                // The worn slot, the sort-mapped owned slot, then the hover hook,
                // then the single owned copy. Several copies and no resolved
                // instance stay silent: the item id cannot say which copy it is.
                var condition       = string.Empty;
                var conditionSource = "-";
                if (isCharacterSlot)
                {
                    condition       = characterWear;
                    conditionSource = "worn";
                }
                else if (agentItemId != 0)
                {
                    var instance = ItemSlotService.InstanceAt(owned);
                    conditionSource = instance != null ? "owned" : "hover";
                    if (instance == null)
                        instance = _itemSlots.TryGetHoveredInstance(itemId);
                    if (instance == null)
                    {
                        instance = _inventory.FindSingleOwnedInstance(
                            itemId, ItemSlotService.IsHighQuality(icon->IconId));
                        conditionSource = instance != null ? "inventory" : "none";
                    }
                    condition = ItemWearText.Describe(instance, _data, _log);
                }

                _log.Info($"[Focus] Item-Slot iconId={icon->IconId} qty='{qty}' name='{name}' basics='{basics}' gear='{gear}' klassen='{owners}' set={set.Length > 0} cond='{condition}' via={conditionSource} rezept={recipeItemId != 0}");
                var spoken = qty.Length > 0 ? AccessibilityStrings.ItemQuantity(qty, name) : name;
                if (isCharacterSlot) spoken = $"{characterSlotName}, {spoken}";
                // HQ, which a sighted player reads off the symbol drawn on the slot.
                // Without it the two Honey stacks in the bag were the SAME sentence
                // apart from the count (user 2026-09-05, log 00:11: "Honey, Ingredient,
                // item level 4" for both) - and it is the HQ one a recipe wants. The
                // bulk inventory readout has said it all along (InventoryService), so
                // this also stops the same item being described two different ways.
                if (ItemSlotService.IsHighQuality(icon->IconId)) spoken += AccessibilityStrings.HighQuality;
                if (basics.Length > 0) spoken = $"{spoken}, {basics}";
                if (gear.Length > 0)   spoken = $"{spoken}, {gear}";
                if (condition.Length > 0) spoken = $"{spoken}, {condition}";
                return spoken + owners + set;
            }
            cur = cur->ParentNode;
        }
        return string.Empty;
    }

    /// <summary>The AtkComponentIcon of a slot component: an Icon component itself,
    /// a DragDrop's icon, or the first Icon child of a wrapper (Multipurpose).
    /// null if the component is not an item slot.</summary>
    private static unsafe AtkComponentIcon* FindSlotIcon(AtkComponentBase* comp)
    {
        switch (comp->GetComponentType())
        {
            case ComponentType.Icon:
                return (AtkComponentIcon*)comp;
            case ComponentType.DragDrop:
                return ((AtkComponentDragDrop*)comp)->AtkComponentIcon;
        }

        // Wrapper (Multipurpose etc.): look for a direct Icon child component.
        for (var i = 0; i < comp->UldManager.NodeListCount; i++)
        {
            var n = comp->UldManager.NodeList[i];
            if (n == null || (int)n->Type < 1000) continue;
            var c = ((AtkComponentNode*)n)->Component;
            if (c != null && c->GetComponentType() == ComponentType.Icon)
                return (AtkComponentIcon*)c;
        }
        return null;
    }

    /// <summary>Visible stack count of an item slot ("10"), read straight from the
    /// icon's own QuantityText node (offset 256, ilspycmd-verified) - not via
    /// GetTextFromNodeTree, which drops 1-char strings and would lose single-digit
    /// counts. "" when the quantity node is hidden/empty or shows a single item.</summary>
    private static unsafe string ReadIconQuantity(AtkComponentIcon* icon)
    {
        var qn = icon->QuantityText;
        if (qn == null || !((AtkResNode*)qn)->IsVisible()) return string.Empty;
        var q = AtkText.Read(qn).Trim();
        if (q.Length == 0 || q == "1" || !q.All(char.IsDigit)) return string.Empty;
        return q;
    }

    // -- Skill-Fenster (ActionMenu: Aktionen & Talente) --------------
    //
    // The list rows are icon slots (DragDrop -> Icon). Name, level and long
    // description come from the ActionId the game binds to each slot, resolved
    // through the Lumina Action/ActionTransient/Trait sheets - nothing is scraped
    // from the flaky UI and nothing is guessed.
    //
    // SOURCE OF THE ActionId: originally AgentActionDetail.ActionId. That REGRESSED
    // between v5.30 and v5.62 - under keyboard focus the agent stays at ActionId 0
    // (proven by [ActionMenuProbe]: agentId=0 on every DragDrop focus, 2026-07-31),
    // so the description went silent while the name still came through the generic
    // tree reader (the rows gained a text node). The ActionId is now taken from the
    // slot's Action tooltip binding, captured by TooltipService.TryGetActionDeep:
    // the game creates that binding when the addon is built (AtkComponentDragDrop.
    // AttachTooltip, type=Action, args.Id = AgentActionDetail.ActionId per
    // ilspycmd), so it is present for keyboard focus, not just mouse hover.

    /// <summary>
    /// Reads the focused element of the character-configuration menus
    /// (ConfigCharacter and its ConfigChara* sub-panels): the icon-only category
    /// tabs are named via their tooltip (Steuerung/UI/...), and checkbox/radio
    /// rows get their on-off state appended ("Label, an" / "Label, ausgewählt")
    /// which the generic reader omits. Returns false for everything else so the
    /// normal reading path stays in charge. Scoped to Config* addons only.
    /// Structure verified via the config probe (2026-07-26): tabs = DragDrop
    /// with tooltip, settings = CheckBox/RadioButton with a text label + IsChecked.
    /// </summary>
    /// <summary>
    /// Liest das fokussierte Bedienelement der SPIELERSUCHE (`PcSearchDetail`):
    /// Ankreuzfelder mit ihrem Zustand, Zahlenfelder mit ihrem Wert.
    ///
    /// ANLASS, und der Befund war ein anderer als die Meldung: Der User suchte
    /// die Auswahl der WELT, in der gesucht wird, und "konnte sie nicht
    /// auslesen". Die Sonde zeigt, dass es gar keine Liste ist - `Welt` ist ein
    /// ANKREUZFELD ([UiProbe] 2026-08-16 12:24:20: "Fokus id=5 typ=8 in Comp
    /// id=27 typ=CheckBox -> Text2='Welt'"). Gesprochen wurde nur die
    /// Beschriftung, nie der Zustand - angekreuzt und nicht angekreuzt klangen
    /// gleich, und deshalb wirkte das Feld tot.
    ///
    /// Der Suchbereich braucht hier nichts: der liegt in einem eigenen Fenster
    /// (`PcSearchSelectLocation`) und wird bereits sauber vorgelesen (Log
    /// 11:45:23 bis 11:45:30 - La Noscea, Limsa Lominsa, Norvrandt ...).
    ///
    /// EIGENE METHODE statt einer Erweiterung von
    /// <see cref="TryReadConfigFocusRow"/>: jene ist auf Config*-Fenster
    /// beschraenkt, weil dort ein Aufklappfeld selbst als CheckBox-Komponente
    /// gebaut ist und die Regel es sonst als Schalter ansagen wuerde. Dieses
    /// Fenster hat gemessen keine Aufklappfelder (CheckBox, Button,
    /// NumericInput, TextInput), aber die Einschraenkung dort ist teuer erkauft
    /// und wird nicht aufgeweicht.
    ///
    /// ZAHLENFELDER: die Stufengrenzen waren komplett stumm ("[Focus] STUMM
    /// id=5 typ=3" bei gleichzeitig vorhandenem Wert "Text5='1'"). Angesagt wird
    /// nur der WERT - welche Grenze es ist, sagt kein Text der Komponente, und
    /// eine geratene Beschriftung ("Mindeststufe") waere schlimmer als keine.
    /// </summary>
    private unsafe bool TryReadPlayerSearchFocus(AtkResNode* node, out string text)
    {
        text = string.Empty;
        if (!string.Equals(FindAddonNameForNode(node), "PcSearchDetail", StringComparison.Ordinal))
            return false;

        // Zur naechsten Komponente hoch. Der Knoten SELBST wird mitgeprueft, denn
        // der Fokus sitzt mal auf einem Kollisionskind ("Fokus id=5 typ=8 in Comp
        // id=27"), mal auf der Komponente selbst ("Fokus id=5 typ=1007") - beides
        // in derselben Messung.
        AtkComponentBase* comp = null;
        AtkResNode* compNode = null;
        var cur = node;
        for (var up = 0; up < 4 && cur != null; up++, cur = cur->ParentNode)
        {
            if ((int)cur->Type < 1000) continue;
            var candidate = ((AtkComponentNode*)cur)->Component;
            if (candidate == null) continue;
            comp     = candidate;
            compNode = cur;
            break;
        }
        if (comp == null || compNode == null) return false;

        switch (comp->GetComponentType())
        {
            case ComponentType.CheckBox:
                var label = PlayerSearchSwitchLabel(node, compNode);
                if (string.IsNullOrWhiteSpace(label)) return false;
                // Wortgleich zu den Konfigurationsfenstern, inklusive des Wortes
                // "Schalter": derselbe Bedienelementtyp muss ueberall gleich
                // klingen, sonst muss der Spieler je Fenster neu lernen.
                var isChecked = ((AtkComponentButton*)comp)->IsChecked;
                text = $"{label}, {AccessibilityStrings.SwitchControl}, "
                     + (isChecked ? AccessibilityStrings.StateOn : AccessibilityStrings.StateOff);
                if (((ushort)compNode->NodeFlags & (ushort)NodeFlags.Enabled) == 0)
                    text = $"{text}, {AccessibilityStrings.StateDisabled}";
                return true;

            case ComponentType.NumericInput:
                // Die ZAHL DER KOMPONENTE, nicht ihr Textknoten. GetTextFromNodeTree
                // wirft einstellige Texte weg (`t.Length > 1`, eine bewusste
                // Rauschsperre fuer die ganze Oberflaeche), und genau daran war das
                // Feld "Min." stumm: es stand auf "1". Gemessen 2026-08-24 - die
                // Sonde las Text5='1', gesprochen wurde nichts.
                var input = (AtkComponentNumericInput*)comp;
                text = AccessibilityStrings.InputFieldValue(input->Value.ToString());
                return true;

            case ComponentType.RadioButton:
                var option = GetTextFromNodeTree(compNode).Trim();
                if (string.IsNullOrWhiteSpace(option)) return false;
                text = $"{option}, "
                     + (((AtkComponentRadioButton*)comp)->IsSelected
                            ? AccessibilityStrings.RadioSelected
                            : AccessibilityStrings.RadioNotSelected);
                return true;

            case ComponentType.TextInput:
                // Das Namensfeld traegt keine eigene Beschriftung - was hineingehoert,
                // sagt der ausgewaehlte Knopf daneben. Ohne ihn blieb nur "5/15,
                // Azumi": ein Zaehler und ein Wort, aber nicht, wonach gesucht wird.
                var typed = AtkText.Read(((AtkComponentTextInput*)comp)->AtkTextNode).Trim();
                var owner = SelectedRadioLabel(compNode);
                text = owner != null
                     ? AccessibilityStrings.NamedInputFieldValue(owner, typed)
                     : AccessibilityStrings.InputFieldValue(typed);
                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// Recruit party conditions (<c>LookingForGroupCondition</c>): switches with
    /// on/off, language boxes by row index, dropdowns with their setting name,
    /// comment/password fields named. Dump + focus log 2026-09-24.
    /// </summary>
    private unsafe bool TryReadLookingForGroupConditionFocus(AtkResNode* node, out string text)
    {
        text = string.Empty;
        if (!string.Equals(FindAddonNameForNode(node), "LookingForGroupCondition", StringComparison.Ordinal))
            return false;
        var addon = FindAddonForNode(node);
        if (addon == null) return false;

        AtkComponentBase* comp = null;
        AtkResNode* compNode = null;
        var cur = node;
        for (var up = 0; up < 6 && cur != null; up++, cur = cur->ParentNode)
        {
            if ((int)cur->Type < 1000) continue;
            var candidate = ((AtkComponentNode*)cur)->Component;
            if (candidate == null) continue;
            // Prefer DropDownList over its embedded CheckBox display field
            // (same trap as ContentsFinderSetting loot rules).
            if (candidate->GetComponentType() == ComponentType.CheckBox
                && cur->ParentNode != null
                && (int)cur->ParentNode->Type >= 1000)
            {
                var parentComp = ((AtkComponentNode*)cur->ParentNode)->Component;
                if (parentComp != null && parentComp->GetComponentType() == ComponentType.DropDownList)
                {
                    comp = parentComp;
                    compNode = cur->ParentNode;
                    break;
                }
            }
            comp = candidate;
            compNode = cur;
            break;
        }
        if (comp == null || compNode == null) return false;

        switch (comp->GetComponentType())
        {
            case ComponentType.CheckBox:
            {
                var isChecked = ((AtkComponentButton*)comp)->IsChecked;
                var label = GetTextFromNodeTree(compNode).Trim();
                // Icon-only language boxes (dump: Comp 1042/1040/1039/1041 under
                // "Sprache", Social.tex parts, no text — Log STUMM 21:56:55).
                if (label.Length == 0)
                {
                    var boxes = RowSiblings(addon, compNode, ComponentType.CheckBox);
                    // Only the language strip shares y≈413; filter to that row.
                    boxes.RemoveAll(b =>
                    {
                        var n = (AtkResNode*)b.Ptr;
                        return n == null || MathF.Abs(n->ScreenY - compNode->ScreenY) > 8f;
                    });
                    boxes.Sort((a, b) => a.X.CompareTo(b.X));
                    var index = boxes.FindIndex(b => b.Ptr == (nint)compNode);
                    var name = _dutySettings.LanguageAt(index, boxes.Count);
                    var group = AccessibilityStrings.DutyLanguageGroup;
                    label = name.Length > 0 ? $"{group} {name}" : $"{group} {index + 1}";
                }

                text = $"{label}, {AccessibilityStrings.SwitchControl}, "
                     + (isChecked ? AccessibilityStrings.StateOn : AccessibilityStrings.StateOff);
                if (((ushort)compNode->NodeFlags & (ushort)NodeFlags.Enabled) == 0)
                    text = $"{text}, {AccessibilityStrings.StateDisabled}";
                return true;
            }

            case ComponentType.DropDownList:
            {
                var value = ReadFocusedControlValue(compNode, node).Trim();
                var name = ConfigLabelByGeometry(addon, compNode, out var how);
                if (how != ConfigLabelSource.RowLeft || name.Length == 0)
                {
                    // Fallback labels from dump when geometry miss-fires.
                    if (compNode->ScreenY is >= 340 and <= 370)
                        name = AccessibilityStrings.LfgLootRulesLabel;
                    else if (compNode->ScreenY is >= 190 and <= 220)
                        name = AccessibilityStrings.LfgCompletionLabel;
                    else
                        return false;
                }
                text = value.Length > 0
                    ? AccessibilityStrings.DropdownDesc(name, value)
                    : name;
                if (((ushort)compNode->NodeFlags & (ushort)NodeFlags.Enabled) == 0)
                    text = $"{text}, {AccessibilityStrings.StateDisabled}";
                return true;
            }

            case ComponentType.RadioButton:
            {
                var option = GetTextFromNodeTree(compNode).Trim();
                if (option.Length == 0)
                    option = ConfigLabelByGeometry(addon, compNode, out _) is { Length: > 0 } g
                        ? g
                        : AccessibilityStrings.LfgRoleSlot;
                var selected = ((AtkComponentRadioButton*)comp)->IsSelected;
                text = $"{option}, "
                     + (selected
                            ? AccessibilityStrings.RadioSelected
                            : AccessibilityStrings.RadioNotSelected);
                return true;
            }

            case ComponentType.TextInput:
            {
                var typed = AtkText.Read(((AtkComponentTextInput*)comp)->AtkTextNode).Trim();
                // Counter node ("1/2") is sibling text — prefer actual input body.
                if (typed.Length == 0 || (typed.Contains('/') && typed.Length <= 5))
                {
                    // Body is often a separate text child; counter was what focus found.
                    typed = GetTextFromNodeTree(compNode).Trim();
                    if (typed.Contains('/') && typed.Length <= 5)
                        typed = string.Empty;
                }
                var label = ConfigLabelByGeometry(addon, compNode, out var how);
                if (how != ConfigLabelSource.RowLeft || label.Length == 0)
                {
                    // Dump: "Kommentar" @210,263 above the big input; password @668,143.
                    label = compNode->ScreenX < 500
                        ? AccessibilityStrings.LfgCommentLabel
                        : AccessibilityStrings.LfgPasswordLabel;
                }
                text = AccessibilityStrings.NamedInputFieldValue(label, typed);
                return true;
            }

            case ComponentType.NumericInput:
            {
                var input = (AtkComponentNumericInput*)comp;
                var label = ConfigLabelByGeometry(addon, compNode, out var how);
                if (how != ConfigLabelSource.RowLeft || label.Length == 0)
                    label = AccessibilityStrings.LfgItemLevelLabel;
                text = AccessibilityStrings.NamedInputFieldValue(label, input->Value.ToString());
                if (((ushort)compNode->NodeFlags & (ushort)NodeFlags.Enabled) == 0)
                    text = $"{text}, {AccessibilityStrings.StateDisabled}";
                return true;
            }

            default:
                return false;
        }
    }

    // Jumbo Cactpot number pad — dump Desktop\FFXIV_UI_Dump.txt 2026-09-26.
    // Digit keys = Button Comp under Res id=20 (node ids 21..30), text child id=2.
    // Four digit slots = RadioButton Comp ids 16..19 left-to-right.
    // Buy = Button id=31 "Kaufen"; close chrome = Button id=35 (WindowA_Button.tex).
    private const uint LotteryWeeklyBuyNodeId   = 31;
    private const uint LotteryWeeklyCloseNodeId = 35;

    /// <summary>
    /// Jumbo Cactpot ticket entry (<c>LotteryWeeklyInput</c>): speak digit keys,
    /// the four digit slots, Buy, and Close. Dump+Log 2026-09-26: focus on digit
    /// Collision nodes was entirely silent ([Focus] STUMM) because the digit is a
    /// one-character text child and <see cref="GetTextFromNodeTree"/> drops those.
    /// </summary>
    private unsafe bool TryReadLotteryWeeklyInputFocus(AtkResNode* node, out string text)
    {
        text = string.Empty;
        if (!string.Equals(FindAddonNameForNode(node), "LotteryWeeklyInput", StringComparison.Ordinal))
            return false;

        var addon = FindAddonForNode(node);
        if (addon == null) return false;

        AtkComponentBase* comp = null;
        AtkResNode* compNode = null;
        var cur = node;
        for (var up = 0; up < 6 && cur != null; up++, cur = cur->ParentNode)
        {
            if ((int)cur->Type < 1000) continue;
            var candidate = ((AtkComponentNode*)cur)->Component;
            if (candidate == null) continue;
            comp     = candidate;
            compNode = cur;
            break;
        }
        if (comp == null || compNode == null) return false;

        switch (comp->GetComponentType())
        {
            case ComponentType.Button:
            {
                var label = ReadLotteryWeeklyComponentText(compNode);
                if (label.Length == 0)
                {
                    var tip = _tooltips.TryGetTooltipDeep(node)?.Trim() ?? string.Empty;
                    if (tip.Length > 0)
                        label = tip;
                    else if (compNode->NodeId == LotteryWeeklyCloseNodeId)
                        label = AccessibilityStrings.CloseControl;
                    else
                        return false;
                }

                label = RussianLotteryText.Translate(_data, label);
                if (label.Length == 1 && char.IsDigit(label[0]))
                {
                    var slot = LotteryWeeklyActiveSlot(addon);
                    text = slot > 0
                        ? AccessibilityStrings.LotteryWeeklyDigit(label, slot)
                        : AccessibilityStrings.LotteryWeeklyDigitOnly(label);
                    return true;
                }

                if (compNode->NodeId == LotteryWeeklyBuyNodeId)
                {
                    var number = ReadLotteryWeeklyNumber(addon);
                    text = number.Length > 0
                        ? AccessibilityStrings.LotteryWeeklyBuy(label, number)
                        : label;
                    return true;
                }

                text = label;
                if (((ushort)compNode->NodeFlags & (ushort)NodeFlags.Enabled) == 0)
                    text = AccessibilityStrings.ControlUnavailable(text);
                return true;
            }

            case ComponentType.RadioButton:
            {
                var digit = ReadLotteryWeeklyComponentText(compNode);
                if (digit.Length == 0) digit = AccessibilityStrings.LotteryWeeklyEmptyDigit;
                var slot = LotteryWeeklySlotIndex(addon, compNode);
                if (slot <= 0) return false;
                var selected = ((AtkComponentRadioButton*)comp)->IsSelected;
                text = AccessibilityStrings.LotteryWeeklySlot(slot, digit, selected);
                return true;
            }

            default:
                return false;
        }
    }

    /// <summary>
    /// Visible text under a LotteryWeeklyInput button/radio, including single
    /// digits. Dump: label is Text child id=2 ("0".."9", "Kaufen").
    /// </summary>
    private static unsafe string ReadLotteryWeeklyComponentText(AtkResNode* compNode)
    {
        if (compNode == null || (int)compNode->Type < 1000) return string.Empty;
        var comp = ((AtkComponentNode*)compNode)->Component;
        if (comp == null) return string.Empty;

        // Prefer the labelled text child id=2 when present (dump layout).
        for (var i = 0; i < comp->UldManager.NodeListCount; i++)
        {
            var child = comp->UldManager.NodeList[i];
            if (child == null || child->Type != NodeType.Text || !child->IsVisible()) continue;
            if (child->NodeId != 2) continue;
            var t = AtkText.ReadClean((AtkTextNode*)child).Trim();
            if (t.Length > 0) return t;
        }

        for (var i = 0; i < comp->UldManager.NodeListCount; i++)
        {
            var child = comp->UldManager.NodeList[i];
            if (child == null || child->Type != NodeType.Text || !child->IsVisible()) continue;
            var t = AtkText.ReadClean((AtkTextNode*)child).Trim();
            if (t.Length > 0) return t;
        }
        return string.Empty;
    }

    /// <summary>
    /// 1-based index of a digit-slot RadioButton among the four slots, left to
    /// right by screen X (dump ids 16..19).
    /// </summary>
    private static unsafe int LotteryWeeklySlotIndex(AtkUnitBase* addon, AtkResNode* slotNode)
    {
        if (addon == null || slotNode == null) return 0;
        var slots = new List<(nint Ptr, float X)>();
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || (int)n->Type < 1000 || !n->IsVisible()) continue;
            var c = ((AtkComponentNode*)n)->Component;
            if (c == null || c->GetComponentType() != ComponentType.RadioButton) continue;
            slots.Add(((nint)n, n->ScreenX));
        }
        if (slots.Count == 0) return 0;
        slots.Sort((a, b) => a.X.CompareTo(b.X));
        var idx = slots.FindIndex(s => s.Ptr == (nint)slotNode);
        return idx >= 0 ? idx + 1 : 0;
    }

    /// <summary>1-based index of the checked digit slot, or 0 if none.</summary>
    private static unsafe int LotteryWeeklyActiveSlot(AtkUnitBase* addon)
    {
        if (addon == null) return 0;
        var slots = new List<(nint Ptr, float X, bool Selected)>();
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || (int)n->Type < 1000 || !n->IsVisible()) continue;
            var c = ((AtkComponentNode*)n)->Component;
            if (c == null || c->GetComponentType() != ComponentType.RadioButton) continue;
            slots.Add(((nint)n, n->ScreenX, ((AtkComponentRadioButton*)c)->IsSelected));
        }
        if (slots.Count == 0) return 0;
        slots.Sort((a, b) => a.X.CompareTo(b.X));
        for (var i = 0; i < slots.Count; i++)
        {
            if (slots[i].Selected) return i + 1;
        }
        return 0;
    }

    /// <summary>Four-digit ticket as currently shown on the slot radios.</summary>
    private static unsafe string ReadLotteryWeeklyNumber(AtkUnitBase* addon)
    {
        if (addon == null) return string.Empty;
        var slots = new List<(float X, string Digit)>();
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || (int)n->Type < 1000 || !n->IsVisible()) continue;
            var c = ((AtkComponentNode*)n)->Component;
            if (c == null || c->GetComponentType() != ComponentType.RadioButton) continue;
            var digit = ReadLotteryWeeklyComponentText(n);
            if (digit.Length == 0) digit = "-";
            slots.Add((n->ScreenX, digit));
        }
        if (slots.Count == 0) return string.Empty;
        slots.Sort((a, b) => a.X.CompareTo(b.X));
        return string.Concat(slots.Select(s => s.Digit));
    }

    // Mini Cactpot — dump Desktop\FFXIV_UI_Dump.txt 2026-09-26 (LotteryDaily).
    // Title id=10, draw id=9, hint id=39; Confirm Button id=67 "Bestätigen".
    // Board/lanes: AddonLotteryDaily.GameBoard / LaneSelector (ClientStructs).
    private const uint LotteryDailyTitleNodeId = 10;
    private const uint LotteryDailyDrawNodeId  = 9;
    private const uint LotteryDailyHintNodeId  = 39;

    /// <summary>
    /// Mini Cactpot open: title + draw number + instruction. Without a dedicated
    /// handler the generic open path scraped the payout table ("MGP. Summe…")
    /// (Log 2026-09-26 09:24:37).
    /// </summary>
    private unsafe void OnLotteryDailyOpen(AddonEvent type, AddonArgs args)
    {
        if (InLoginQuiet) return;
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible) return;

        var parts = new List<string>();
        var title = ReadLotteryDailyTopText(addon, LotteryDailyTitleNodeId);
        var draw  = ReadLotteryDailyTopText(addon, LotteryDailyDrawNodeId);
        var hint  = ReadLotteryDailyTopText(addon, LotteryDailyHintNodeId);
        if (title.Length > 0) parts.Add(title);
        if (draw.Length > 0)  parts.Add(draw);
        if (hint.Length > 0)  parts.Add(hint);

        var spoken = parts.Count > 0
            ? string.Join(". ", parts) + "."
            : AccessibilityStrings.LotteryDailyFallbackTitle;
        _tolk.Speak(spoken);
        _log.Info($"[LotteryDaily] Open: {spoken}");
    }

    private unsafe string ReadLotteryDailyTopText(AtkUnitBase* addon, uint nodeId)
    {
        var n = FindTopLevelNode(addon, nodeId);
        if (n == null || n->Type != NodeType.Text || !n->IsVisible()) return string.Empty;
        return RussianLotteryText.Translate(_data, AtkText.ReadClean((AtkTextNode*)n).Trim());
    }

    /// <summary>
    /// Mini Cactpot focus: board cells (CheckBox), line selectors (RadioButton),
    /// Confirm. Dump+Log 2026-09-26: Collision focus was STUMM; digits live in
    /// text child id=3 (single char, dropped by <see cref="GetTextFromNodeTree"/>).
    /// Lane names from <see cref="AddonLotteryDaily.LaneSelector"/>.
    /// </summary>
    private unsafe bool TryReadLotteryDailyFocus(AtkResNode* node, out string text)
    {
        text = string.Empty;
        if (!string.Equals(FindAddonNameForNode(node), "LotteryDaily", StringComparison.Ordinal))
            return false;

        var addon = FindAddonForNode(node);
        if (addon == null) return false;
        var daily = (AddonLotteryDaily*)addon;

        AtkComponentBase* comp = null;
        AtkResNode* compNode = null;
        var cur = node;
        for (var up = 0; up < 6 && cur != null; up++, cur = cur->ParentNode)
        {
            if ((int)cur->Type < 1000) continue;
            var candidate = ((AtkComponentNode*)cur)->Component;
            if (candidate == null) continue;
            comp     = candidate;
            compNode = cur;
            break;
        }
        if (comp == null || compNode == null) return false;

        switch (comp->GetComponentType())
        {
            case ComponentType.CheckBox:
            {
                if (!TryFindLotteryDailyCell(daily, comp, out var row, out var col))
                    return false;
                var digit = ReadLotteryDailyCellDigit((AtkComponentCheckBox*)comp);
                if (digit.Length == 0)
                {
                    var num = daily->GameNumbers[row * 3 + col];
                    if (num is >= 1 and <= 9) digit = num.ToString();
                }
                text = digit.Length > 0
                    ? AccessibilityStrings.LotteryDailyCell(row + 1, col + 1, digit)
                    : AccessibilityStrings.LotteryDailyCellCovered(row + 1, col + 1);
                return true;
            }

            case ComponentType.RadioButton:
            {
                if (!TryFindLotteryDailyLane(daily, comp, out var laneName, out var cellIndexes))
                    return false;
                var selected = ((AtkComponentRadioButton*)comp)->IsSelected;
                var digits = new List<string>(3);
                var sum = 0;
                var allKnown = true;
                foreach (var idx in cellIndexes)
                {
                    var cell = daily->GameBoard[idx];
                    var d = ReadLotteryDailyCellDigit(cell);
                    if (d.Length == 0)
                    {
                        var num = daily->GameNumbers[idx];
                        if (num is >= 1 and <= 9) d = num.ToString();
                    }
                    if (d.Length == 1 && char.IsDigit(d[0]))
                    {
                        digits.Add(d);
                        sum += d[0] - '0';
                    }
                    else
                    {
                        allKnown = false;
                        digits.Add("?");
                    }
                }

                var state = selected
                    ? AccessibilityStrings.RadioSelected
                    : AccessibilityStrings.RadioNotSelected;
                if (allKnown)
                {
                    var payout = LookupLotteryDailyPayout(addon, sum);
                    text = payout.Length > 0
                        ? AccessibilityStrings.LotteryDailyLaneWithPayout(
                            laneName, string.Join(" ", digits), sum, payout, state)
                        : AccessibilityStrings.LotteryDailyLaneWithSum(
                            laneName, string.Join(" ", digits), sum, state);
                }
                else
                {
                    text = AccessibilityStrings.LotteryDailyLane(
                        laneName, string.Join(" ", digits), state);
                }
                return true;
            }

            case ComponentType.Button:
            {
                var label = ReadLotteryWeeklyComponentText(compNode);
                if (label.Length == 0)
                {
                    var tip = _tooltips.TryGetTooltipDeep(node)?.Trim() ?? string.Empty;
                    if (tip.Length == 0) return false;
                    label = tip;
                }
                text = RussianLotteryText.Translate(_data, label);
                if (((ushort)compNode->NodeFlags & (ushort)NodeFlags.Enabled) == 0)
                    text = AccessibilityStrings.ControlUnavailable(text);
                return true;
            }

            default:
                return false;
        }
    }

    /// <summary>Row/col (0-based) of a board CheckBox via GameBoard pointers.</summary>
    private static unsafe bool TryFindLotteryDailyCell(
        AddonLotteryDaily* daily, AtkComponentBase* comp, out int row, out int col)
    {
        row = col = -1;
        if (daily == null || comp == null) return false;
        for (var i = 0; i < 9; i++)
        {
            var cell = daily->GameBoard[i];
            if (cell == null) continue;
            if ((AtkComponentBase*)cell != comp) continue;
            row = i / 3;
            col = i % 3;
            return true;
        }
        return false;
    }

    /// <summary>Lane name and the three board indexes (0..8) for a RadioButton.</summary>
    private static unsafe bool TryFindLotteryDailyLane(
        AddonLotteryDaily* daily, AtkComponentBase* comp,
        out string laneName, out int[] cellIndexes)
    {
        laneName = string.Empty;
        cellIndexes = [];
        if (daily == null || comp == null) return false;

        var sel = daily->LaneSelector;
        // Indexes match GameBoard layout: row-major 0..8.
        // MajorDiagonal: (0,0)(1,1)(2,2) = 0,4,8
        // MinorDiagonal: (0,2)(1,1)(2,0) = 2,4,6
        if ((AtkComponentBase*)sel.MajorDiagonal == comp)
        {
            laneName = AccessibilityStrings.LotteryDailyMajorDiagonal;
            cellIndexes = [0, 4, 8];
            return true;
        }
        if ((AtkComponentBase*)sel.MinorDiagonal == comp)
        {
            laneName = AccessibilityStrings.LotteryDailyMinorDiagonal;
            cellIndexes = [2, 4, 6];
            return true;
        }
        if ((AtkComponentBase*)sel.Col1 == comp)
        {
            laneName = AccessibilityStrings.LotteryDailyColumn(1);
            cellIndexes = [0, 3, 6];
            return true;
        }
        if ((AtkComponentBase*)sel.Col2 == comp)
        {
            laneName = AccessibilityStrings.LotteryDailyColumn(2);
            cellIndexes = [1, 4, 7];
            return true;
        }
        if ((AtkComponentBase*)sel.Col3 == comp)
        {
            laneName = AccessibilityStrings.LotteryDailyColumn(3);
            cellIndexes = [2, 5, 8];
            return true;
        }
        if ((AtkComponentBase*)sel.Row1 == comp)
        {
            laneName = AccessibilityStrings.LotteryDailyRow(1);
            cellIndexes = [0, 1, 2];
            return true;
        }
        if ((AtkComponentBase*)sel.Row2 == comp)
        {
            laneName = AccessibilityStrings.LotteryDailyRow(2);
            cellIndexes = [3, 4, 5];
            return true;
        }
        if ((AtkComponentBase*)sel.Row3 == comp)
        {
            laneName = AccessibilityStrings.LotteryDailyRow(3);
            cellIndexes = [6, 7, 8];
            return true;
        }
        return false;
    }

    /// <summary>Digit painted on a board cell (text child id=3), or empty if covered.</summary>
    private static unsafe string ReadLotteryDailyCellDigit(AtkComponentCheckBox* cell)
    {
        if (cell == null) return string.Empty;
        var owner = (AtkResNode*)cell->OwnerNode;
        if (owner == null) return string.Empty;
        return ReadLotteryDailyComponentDigit(owner);
    }

    private static unsafe string ReadLotteryDailyComponentDigit(AtkResNode* compNode)
    {
        if (compNode == null || (int)compNode->Type < 1000) return string.Empty;
        var comp = ((AtkComponentNode*)compNode)->Component;
        if (comp == null) return string.Empty;
        for (var i = 0; i < comp->UldManager.NodeListCount; i++)
        {
            var child = comp->UldManager.NodeList[i];
            if (child == null || child->Type != NodeType.Text || !child->IsVisible()) continue;
            if (child->NodeId != 3) continue;
            var t = AtkText.ReadClean((AtkTextNode*)child).Trim();
            if (t.Length > 0) return t;
        }
        for (var i = 0; i < comp->UldManager.NodeListCount; i++)
        {
            var child = comp->UldManager.NodeList[i];
            if (child == null || child->Type != NodeType.Text || !child->IsVisible()) continue;
            var t = AtkText.ReadClean((AtkTextNode*)child).Trim();
            if (t.Length == 1 && char.IsDigit(t[0])) return t;
        }
        return string.Empty;
    }

    /// <summary>
    /// MGP for a line sum from the on-screen payout table (Base comps with
    /// sum text id=2 and MGP text id=3). Empty if the sum row is not found.
    /// </summary>
    private static unsafe string LookupLotteryDailyPayout(AtkUnitBase* addon, int sum)
    {
        if (addon == null || sum <= 0) return string.Empty;
        var key = sum.ToString();
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || (int)n->Type < 1000 || !n->IsVisible()) continue;
            var c = ((AtkComponentNode*)n)->Component;
            if (c == null || c->GetComponentType() != ComponentType.Base) continue;

            string sumText = string.Empty, mgpText = string.Empty;
            for (var j = 0; j < c->UldManager.NodeListCount; j++)
            {
                var child = c->UldManager.NodeList[j];
                if (child == null || child->Type != NodeType.Text || !child->IsVisible()) continue;
                var t = AtkText.ReadClean((AtkTextNode*)child).Trim();
                if (t.Length == 0) continue;
                if (child->NodeId == 2) sumText = t;
                else if (child->NodeId == 3) mgpText = t;
            }
            if (sumText == key && mgpText.Length > 0) return mgpText;
        }
        return string.Empty;
    }

    /// <summary>
    /// Der Name eines Ankreuzfeldes der Spielersuche, in drei Stufen - weil das
    /// Fenster drei verschiedene Sorten davon hat und nur die erste eine
    /// Beschriftung traegt.
    ///
    /// <para>
    /// GEMESSEN 2026-08-24 an einem Auszug des Fensters (77 Knoten) und den
    /// Sondenzeilen desselben Logs:
    /// </para>
    /// <list type="number">
    /// <item><b>Eigener Text</b> - nur "Welt" (id 27) hat einen. Der wurde schon
    ///   immer richtig gelesen, und daran fiel nie auf, dass alle anderen
    ///   durchfielen.</item>
    /// <item><b>Tooltip</b> - die Reihen SG und Status (id 42 bis 62) tragen ein
    ///   Symbol und einen Tooltip ("Legion der Unsterblichen", "Mahlstrom",
    ///   "In Gruppensuche", "Gruppenanfuehrer"). Der allgemeine Leser sagte den
    ///   Namen, aber NIE den Zustand - angekreuzt und nicht angekreuzt klangen
    ///   gleich.</item>
    /// <item><b>Ueberschrift der Zeile plus Position</b> - die vier Sprachfelder
    ///   (id 66 bis 69) haben WEDER Text NOCH Tooltip. Die Sonde meldete zu allen
    ///   vieren "NICHTS LESBAR", und gesprochen wurde gar nichts: der Spieler
    ///   konnte nicht einmal wissen, dass es diesen Filter gibt. Ihre Ueberschrift
    ///   "Sprache" (id 64) steht links in derselben Zeile und wird ueber
    ///   <see cref="ConfigLabelByGeometry"/> gefunden - derselbe Weg wie in den
    ///   Konfigurationsfenstern, wo die Knotenreihenfolge schon einmal
    ///   systematisch danebenlag.</item>
    /// </list>
    ///
    /// <para>
    /// Die SPRACHE selbst wird bewusst NICHT benannt. Welches Buchstabenbild
    /// welche Sprache ist, steht in keiner Quelle, die dieses Projekt gelesen hat;
    /// die vier Felder benutzen sogar vier verschiedene ULD-Bausteine
    /// (1021/1019/1018/1020), also nicht einmal eine durchlaufende Nummer. Eine
    /// geratene Sprache waere schlimmer als eine ehrliche Position - danach legt
    /// der Spieler den falschen Schalter um. Siehe die offene Messung in
    /// STATUS.md.
    /// </para>
    /// </summary>
    private unsafe string PlayerSearchSwitchLabel(AtkResNode* node, AtkResNode* compNode)
    {
        var own = GetTextFromNodeTree(compNode).Trim();
        if (!string.IsNullOrWhiteSpace(own)) return own;

        var tip = _tooltips.TryGetTooltipDeep(node);
        if (!string.IsNullOrWhiteSpace(tip)) return tip.Trim();

        var addon = FindAddonForNode(compNode);
        if (addon == null) return string.Empty;

        var heading = ConfigLabelByGeometry(addon, compNode, out _).Trim();
        if (string.IsNullOrWhiteSpace(heading)) return string.Empty;

        // Die Position in der Zeile, damit die vier Felder unterscheidbar bleiben.
        // Ohne sie hiessen alle vier "Sprache" und der Spieler koennte nicht sagen,
        // welches er gerade umlegt.
        var row   = RowSiblings(addon, compNode, ComponentType.CheckBox);
        var index = row.FindIndex(entry => entry.Ptr == (nint)compNode);
        return index >= 0 && row.Count > 1
             ? AccessibilityStrings.GroupMemberPosition(heading, index + 1, row.Count)
             : heading;
    }

    /// <summary>
    /// Die Beschriftung des AUSGEWAEHLTEN Radioknopfes im selben Fenster, oder null,
    /// wenn es dort keinen gibt.
    ///
    /// <para>
    /// WOZU: Ein Eingabefeld ohne eigene Beschriftung wird von dem Knopf benannt, der
    /// bestimmt, was hineingehoert. In der Spielersuche stehen "Vorname" und
    /// "Nachname" rechts neben dem Feld, und je nachdem sucht dasselbe Feld etwas
    /// anderes.
    /// </para>
    ///
    /// <para>
    /// UEBER DIE WURZEL DES FOKUSSIERTEN KNOTENS, nie ueber GetAddonByName: dieselbe
    /// Auflage wie im Tiefen Gewoelbe (siehe <see cref="DeepDungeonPanel"/>) - der
    /// Namensgriff kann einen geladenen, aber toten Zwilling erwischen, waehrend der
    /// Fokus immer im lebenden Fenster sitzt.
    /// </para>
    /// </summary>
    private unsafe string? SelectedRadioLabel(AtkResNode* node)
    {
        var root = node;
        var guard = 0;
        while (root->ParentNode != null && guard++ < 64) root = root->ParentNode;
        return FindSelectedRadio(root, 0);
    }

    private unsafe string? FindSelectedRadio(AtkResNode* node, int depth)
    {
        if (node == null || depth > 8) return null;

        if ((int)node->Type >= 1000)
        {
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp != null && comp->GetComponentType() == ComponentType.RadioButton
                && ((AtkComponentRadioButton*)comp)->IsSelected)
            {
                var label = GetTextFromNodeTree(node).Trim();
                if (!string.IsNullOrWhiteSpace(label)) return label;
            }
        }

        for (var child = node->ChildNode; child != null; child = child->PrevSiblingNode)
        {
            var found = FindSelectedRadio(child, depth + 1);
            if (found != null) return found;
        }
        return null;
    }

    /// <summary>
    /// Liest den fokussierten Eintrag der Charakter-Reiter Attribute
    /// (<c>CharacterStatus</c>) und Klassen/Jobs (<c>CharacterClass</c>) als
    /// Name plus Wert: "Stärke 246", "Zimmerer, Stufe 7".
    ///
    /// ANLASS (Log 2026-10-06): der generische <see cref="GetTextFromNodeTree"/>
    /// verwirft Texte mit einem Zeichen (t.Length > 1). "Zimmerer" kam ohne
    /// seine Stufe "7", "Verteidigung" ohne den Wert "2", waehrend "Mönch, 46"
    /// vollstaendig war. Ausserdem stand der Wert vor dem Namen ("246, Stärke"),
    /// weil die Knotenliste den Wert zuerst fuehrt. Reihenfolge und Wortlaut
    /// "Zimmerer, Stufe 7" / "Stärke 246" hat der User festgelegt.
    ///
    /// KNOTEN-IDS (Dumps 2026-10-06, Desktop\FFXIV_UI_Dump_Attribute/Klassen):
    ///   CharacterStatus, jeder der 22 Eintraege (Comp CT=Base):
    ///     id=2 Name, id=3 Wert.
    ///   CharacterClass, Kampf-, Magie- und Sammlerklassen (Comp(1003) CT=Base):
    ///     id=3 Name ("Gärtner "), id=2 Stufe ("0").
    ///   CharacterClass, Handwerker (Comp(1001) CT=Button):
    ///     id=3 Name ("Zimmerer ", unter Res id=2), id=5 Stufe ("7").
    /// Nicht freigeschaltete Klassen zeigen im Spiel "0" - das wird so gesagt.
    /// Passt ein Eintrag nicht in dieses Muster (z. B. der Umschaltknopf
    /// Handwerker/Sammler, dessen id=3 kein Text ist), steigt der Leser aus und
    /// der generische Pfad liest wie bisher.
    /// </summary>
    private unsafe bool TryReadCharacterTabFocusRow(AtkResNode* node, out string text)
    {
        text = string.Empty;
        if (node == null) return false;
        var addonName = FindAddonNameForNode(node);
        var isStatus  = string.Equals(addonName, "CharacterStatus", StringComparison.Ordinal);
        var isClass   = string.Equals(addonName, "CharacterClass", StringComparison.Ordinal);
        if (!isStatus && !isClass) return false;

        // Zur naechsten Komponente hoch - der Fokus sitzt auf dem Kollisionskind
        // des Eintrags (Log 2026-10-06: id=4 in CharacterStatus, id=8 bzw. id=12
        // in CharacterClass), der Knoten selbst wird mitgeprueft.
        AtkComponentBase* comp = null;
        var cur = node;
        for (var up = 0; up < 4 && cur != null; up++, cur = cur->ParentNode)
        {
            if ((int)cur->Type < 1000) continue;
            var candidate = ((AtkComponentNode*)cur)->Component;
            if (candidate == null) continue;
            comp = candidate;
            break;
        }
        if (comp == null) return false;

        uint nameId, valueId;
        if (isStatus)
        {
            nameId  = 2;
            valueId = 3;
        }
        else
        {
            nameId  = 3;
            valueId = comp->GetComponentType() == ComponentType.Button ? 5u : 2u;
        }

        var name  = ReadComponentText(comp, nameId);
        var value = ReadComponentText(comp, valueId);
        if (string.IsNullOrEmpty(name)) return false;

        if (string.IsNullOrEmpty(value)) text = name;
        else text = isStatus
            ? AccessibilityStrings.LabelWithValue(name, value)
            : AccessibilityStrings.ClassWithLevel(name, value);

        // Die Erklaerung des Attributs gehoert zum selben Fokuswechsel, kommt
        // aber erst beim Verweilen (HandleAttributeHelpDwell).
        if (isStatus) _attributeHelpOwner = (nint)node;
        return true;
    }

    /// <summary>
    /// Speaks the explanation of the focused attribute once the focus has stayed
    /// on it for <see cref="ActionDescDwellSeconds"/> - mirrors
    /// <see cref="HandleSettingHelpDwell"/>. The text is the game's own tooltip
    /// for the row, taken from <see cref="TooltipService"/>; nothing is spoken
    /// when the game bound none.
    /// </summary>
    private unsafe void HandleAttributeHelpDwell()
    {
        var owner = _attributeHelpOwner;
        if (owner == 0)
        {
            _attributeHelpDwellOwner = 0;
            return;
        }

        if (owner != _attributeHelpDwellOwner)
        {
            _attributeHelpDwellOwner = owner;
            _attributeHelpTick       = System.Diagnostics.Stopwatch.GetTimestamp();
            _attributeHelpSpoken     = false;
            return;
        }

        if (_attributeHelpSpoken) return;
        var elapsed = (double)(System.Diagnostics.Stopwatch.GetTimestamp() - _attributeHelpTick)
                      / System.Diagnostics.Stopwatch.Frequency;
        if (elapsed < ActionDescDwellSeconds) return;

        _attributeHelpSpoken = true; // one-shot per dwell, even when there is no text
        // owner was set from the focused node in THIS frame (cleared every frame
        // in UpdateGlobalFocus), so the pointer is live.
        var help = _tooltips.TryGetTooltipDeep((AtkResNode*)owner)?.Trim() ?? string.Empty;
        if (help.Length == 0)
        {
            _log.Info($"[AttrHelp] kein Tooltip am Knoten 0x{owner:X} oder seinen Eltern.");
            return;
        }
        _log.Info($"[AttrHelp] '{help}'");
        _tolk.Speak(AccessibilityStrings.ItemDescription(help));
    }

    /// <summary>
    /// Text des sichtbaren Textknotens mit dieser Id in der Knotenliste der
    /// Komponente, getrimmt; leer, wenn es ihn nicht gibt. Die Liste ist flach,
    /// verschachtelte Knoten (Handwerker: Text id=3 unter Res id=2) stehen mit
    /// darin (Dump 2026-10-06).
    /// </summary>
    private static unsafe string ReadComponentText(AtkComponentBase* comp, uint nodeId)
    {
        for (var j = 0; j < comp->UldManager.NodeListCount; j++)
        {
            var child = comp->UldManager.NodeList[j];
            if (child == null || child->NodeId != nodeId) continue;
            if (child->Type != NodeType.Text || !child->IsVisible()) return string.Empty;
            return AtkText.ReadClean((AtkTextNode*)child).Trim();
        }
        return string.Empty;
    }

    /// <summary>
    /// Liest die fokussierte Zeile des VERMOEGENS (`Currency`): WELCHE Waehrung
    /// das ist und wie viel man davon hat.
    ///
    /// ANLASS: die Zeilen tragen nur eine Zahl und ein Symbol, kein Wort. Der
    /// generische Leser sagte deshalb "49.457, Woche, Gesamt" (Log 2026-08-16
    /// 15:04:01) - eine Zahl ohne die Auskunft, worum es geht.
    ///
    /// WOHER DER NAME KOMMT: aus dem Tooltip, den das Spiel beim Bauen des
    /// Fensters an die Zeile bindet - gemessen im Dump derselben Minute:
    /// Zeile id=20 -> "Gil", Zeile id=200403 -> "Legionstaler". Die
    /// Ueberschriften des Fensters (Comp(1014): "Gil", "Staatstaler",
    /// "Wertmarken", ...) taugen dafuer NICHT: sie benennen die Gruppe, nicht
    /// die Zeile - unter "Staatstaler" steht der "Legionstaler". Ohne Tooltip
    /// steigt der Leser aus, statt eine Gruppe als Namen auszugeben.
    ///
    /// WARUM NUR SICHTBARE TEXTE: jede Zeilenvorlage enthaelt die Spaltenwoerter
    /// "Woche" und "Gesamt", das Spiel blendet sie je Zeile ein oder aus (Dump:
    /// id=20 Kinder id=4/id=3 mit F=0x2023, also ohne Sichtbar-Bit). Der
    /// generische <see cref="GetTextFromNodeTree"/> prueft das Bit nicht und
    /// sprach sie mit. Was auf dem Bildschirm steht, wird gesagt; was nicht,
    /// nicht.
    ///
    /// WARUM NICHT <see cref="GetTextFromNodeTree"/> fuer den Wert: der wirft
    /// Texte mit einem einzigen Zeichen weg (t.Length > 1). Die
    /// Wertmarken-Zeile im Dump steht auf "6" - der Stand waere ersatzlos
    /// verschwunden.
    /// </summary>
    private unsafe bool TryReadCurrencyFocusRow(AtkResNode* node, out string text)
    {
        text = string.Empty;
        if (!string.Equals(FindAddonNameForNode(node), "Currency", StringComparison.Ordinal))
            return false;

        // Der Name ist die Bedingung, nicht die Zugabe: ohne ihn hat diese Regel
        // der generischen nichts voraus, und die soll dann weiterlaufen.
        var name = _tooltips.TryGetTooltipDeep(node);
        if (string.IsNullOrWhiteSpace(name)) return false;
        name = name.Trim();

        // Zur naechsten Komponente hoch - der Fokus sitzt auf dem Kollisionskind
        // der Zeile ("Fokus id=7 typ=8 in Comp id=20", Log 15:04:01), der Knoten
        // selbst wird mitgeprueft.
        AtkComponentBase* comp = null;
        var cur = node;
        for (var up = 0; up < 4 && cur != null; up++, cur = cur->ParentNode)
        {
            if ((int)cur->Type < 1000) continue;
            var candidate = ((AtkComponentNode*)cur)->Component;
            if (candidate == null) continue;
            comp = candidate;
            break;
        }
        if (comp == null) return false;

        // Die Kategorie-Reiter (Dump: neun Comp(1011) RadioButton, ids 6 bis 14)
        // sind reine Symbole ohne jeden Text. Welcher der gewaehlte ist, sagt
        // IsChecked - wortgleich zu den Konfigurationsfenstern.
        if (comp->GetComponentType() == ComponentType.RadioButton)
        {
            text = ((AtkComponentButton*)comp)->IsChecked
                ? $"{name}, {AccessibilityStrings.RadioSelected}"
                : name;
            return true;
        }

        var parts = new List<string>();
        for (var j = 0; j < comp->UldManager.NodeListCount; j++)
        {
            var child = comp->UldManager.NodeList[j];
            if (child == null || child->Type != NodeType.Text || !child->IsVisible()) continue;
            var value = AtkText.ReadClean((AtkTextNode*)child).Trim();
            if (value.Length > 0) parts.Add(value);
        }

        if (parts.Count == 0)
        {
            text = name;
            return true;
        }

        // Der STAND ist der Teil mit einer Ziffer ("49.457", "1.652/10.000",
        // "6"). Er muss herausgegriffen werden, weil der Name laut
        // User-Entscheid HINTER die Zahl gehoert und ein sichtbar gebliebenes
        // Spaltenwort sonst an dessen Stelle rutschen wuerde ("Gesamt
        // Wolfsmarke, 0/20.000"). Sprachneutral: die Spaltenwoerter tragen in
        // keiner Sprache eine Ziffer, der Name kommt ohnehin aus dem Tooltip.
        var amountIndex = parts.FindIndex(p => p.Any(char.IsDigit));
        if (amountIndex < 0)
        {
            text = JoinDistinctParts(new List<string> { name, JoinDistinctParts(parts) });
            return true;
        }

        var amount = parts[amountIndex];
        parts.RemoveAt(amountIndex);
        text = AccessibilityStrings.AmountWithLabel(amount, name);
        if (parts.Count > 0) text = $"{text}, {JoinDistinctParts(parts)}";
        return true;
    }

    private unsafe bool TryReadConfigFocusRow(AtkResNode* node, out string text)
    {
        text = string.Empty;
        var addonName = FindAddonNameForNode(node);
        if (!addonName.StartsWith("Config", StringComparison.Ordinal)) return false;

        // Sliders and drop-downs have to be recognised from the TOP-LEVEL control,
        // never from the nearest component: a drop-down's display field is itself
        // a CheckBox component (dump 2026-08-02: DropDownList id=14 holds a
        // CheckBox whose text is the current value "12"), so the climb below
        // announced the font-size list as "12, Schalter, aus" - a switch that is
        // off, which it is not (user test, log 16:35:57). Both types also carry no
        // text of their own, so the generic reader could only ever produce the bare
        // number the slider showed ("40").
        //
        // Restricted to the ConfigChara* family on purpose: ConfigSystem reads the
        // same two types through AnnounceConfigGlobalFocus, and letting both speak
        // would double every announcement there.
        if (addonName.StartsWith("ConfigChara", StringComparison.Ordinal)
            && TryReadConfigPanelControl(addonName, node, out var control))
        {
            text = control;
            return true;
        }

        // ConfigSystem: AnnounceConfigGlobalFocus has already spoken the slider or
        // drop-down with its label ("Schattenauflösung, Auswahlliste, Mittel: 1024
        // Pixel"). The climb below would reach the drop-down's INNER checkbox and
        // add "Mittel: 1024 Pixel, Schalter, aus" 7 ms later - not just a
        // duplicate, but a false statement: it announces an open list as a switch
        // that is off (log 2026-08-18 13:30:55.977, and the same pattern under
        // every drop-down of that session).
        if (addonName == "ConfigSystem" && IsGlobalConfigControl(addonName, node)) return false;

        // Climb to the nearest component and remember its node (for the label).
        AtkComponentBase* comp = null;
        AtkResNode* compNode = null;
        var cur = node;
        for (var up = 0; up < 4 && cur != null; up++)
        {
            if ((int)cur->Type >= 1000)
            {
                comp     = ((AtkComponentNode*)cur)->Component;
                compNode = cur;
                break;
            }
            cur = cur->ParentNode;
        }
        if (comp == null) return false;

        switch (comp->GetComponentType())
        {
            case ComponentType.DragDrop:
                // Category tab: icon only, the name lives in the tooltip.
                var tip = _tooltips.TryGetTooltipDeep(node);
                if (string.IsNullOrWhiteSpace(tip)) return false;
                text = tip;
                return true;

            case ComponentType.CheckBox:
            case ComponentType.RadioButton:
                var label = GetTextFromNodeTree(compNode).Trim();
                if (string.IsNullOrWhiteSpace(label)) return false;
                // Which ROW of an option matrix this is. The graphics tab has
                // "Lebendige Körperdarstellung" as four rows (Selbst / Gruppe /
                // Andere / Gegner) of three buttons each (Aus / Einfach / Voll,
                // dump 2026-08-18 nodes 402-420); the button's own text is only
                // the option, so twelve controls sounded identical and the row was
                // unknowable. The row name is a top-level text node to the LEFT -
                // it never applies to a checkbox, whose own text already is the
                // full sentence, so only radio buttons ask for it.
                if (comp->GetComponentType() == ComponentType.RadioButton)
                {
                    var rowPtr = _gameGui.GetAddonByName(addonName);
                    if (!rowPtr.IsNull)
                    {
                        var row = ConfigLabelByGeometry((AtkUnitBase*)(nint)rowPtr, compNode, out var rowFrom);
                        // Only a name to the LEFT: a heading above the block would
                        // be prefixed onto every option of every row underneath it.
                        if (rowFrom == ConfigLabelSource.RowLeft
                            && !label.Contains(row, StringComparison.Ordinal))
                            label = $"{row}, {label}";
#if DEBUG
                        _log.Info($"[CS-Zeile] Auswahlknopf id={compNode->NodeId} "
                                  + $"@{compNode->ScreenX:0},{compNode->ScreenY:0} "
                                  + $"{compNode->Width}x{compNode->Height} -> '{row}' (Quelle {rowFrom})");
#endif
                    }
                }
                var isChecked = ((AtkComponentButton*)comp)->IsChecked;
                if (comp->GetComponentType() == ComponentType.CheckBox)
                    // Name the control type ("Schalter") so a toggle is not
                    // mistaken for a plain info label (user report 2026-07-27:
                    // "da steht an, ich weiss nicht ob das ein Schalter ist").
                    text = $"{label}, {AccessibilityStrings.SwitchControl}, {(isChecked ? AccessibilityStrings.StateOn : AccessibilityStrings.StateOff)}";
                else
                    text = isChecked ? $"{label}, {AccessibilityStrings.RadioSelected}" : label;
                // NodeFlags.Enabled (0x20, ilspy-verified against FFXIVClientStructs)
                // is cleared when the control is greyed out - e.g. the background-
                // playback sub-toggles while their master switch is off, or the
                // "Anwenden" button before a change (dump 2026-07-27: greyed nodes
                // F=0x2013 vs. active F=0x2033). Announcing it tells the user WHY a
                // switch will not flip - the same cue a sighted player gets.
                if (((ushort)compNode->NodeFlags & (ushort)NodeFlags.Enabled) == 0)
                    text = $"{text}, {AccessibilityStrings.StateDisabled}";
                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// One control of the duty-finder settings (ContentsFinderSetting), named
    /// AND with its state: "Keine Beschränkungen, Schalter, aus", "Beuteregeln,
    /// Auswahlliste, Standard", "Sprache Deutsch, Schalter, an".
    ///
    /// WHY: the window used to announce nothing but the bare label of each
    /// control (log 2026-08-19 18:33:53 onwards). For a settings window that is
    /// the smaller half of the information - whether an option is SET is what
    /// the player came for - and the four language boxes carry no text at all,
    /// so stepping onto them was completely silent ("[Focus] STUMM", 18:34:19).
    ///
    /// The control is identified from the TOP-LEVEL node that owns the focus,
    /// never from the nearest component: the loot-rule drop-down embeds a
    /// CheckBox as its display field (dump 2026-08-19, Comp(1014) holds
    /// Comp(1013)), so a climb to the nearest component would announce an open
    /// list as a switch - the exact mistake already documented for the
    /// configuration windows in <see cref="TryReadConfigFocusRow"/>.
    ///
    /// Labels come from the window itself (the control's own text, or the text
    /// sharing its row via <see cref="ConfigLabelByGeometry"/>), so they arrive
    /// in the client's language without a table of translations here.
    /// </summary>
    private unsafe bool TryReadContentsFinderSettingRow(AtkResNode* node, out string text)
    {
        text = string.Empty;
        if (FindAddonNameForNode(node) != "ContentsFinderSetting") return false;
        var addon = FindAddonForNode(node);
        if (addon == null) return false;

        var owner = FindTopLevelOwner(addon, node, out _);
        if (owner == null || (int)owner->Type < 1000) return false;
        var comp = ((AtkComponentNode*)owner)->Component;
        if (comp == null) return false;

        var label = string.Empty;
        switch (comp->GetComponentType())
        {
            case ComponentType.Button:
            {
                label = GetTextFromNodeTree(owner).Trim();
                if (label.Length == 0) return false;

                // Der Zustand steht in der Zeile selbst, NICHT in
                // ContentsFinder.Instance() - dessen Felder sind der
                // GESPEICHERTE Stand und blieben im Test unveraendert, waehrend
                // der User umschaltete (Messung und Beweis siehe
                // ContentsFinderSettingText). Zeilen ohne Zustandssymbol - "Ok"
                // und "Schliessen" tragen ueberhaupt kein Bild - fallen hier
                // durch zum generischen Leser, der ihre Namen laengst richtig
                // sagt.
                var state = _dutySettings.RowState(owner, comp, out var part);
                if (state == null && part == ushort.MaxValue) return false;

                text = state == null
                    ? $"{label}, {AccessibilityStrings.SwitchControl}"
                    : $"{label}, {AccessibilityStrings.SwitchControl}, "
                      + $"{(state.Value ? AccessibilityStrings.StateOn : AccessibilityStrings.StateOff)}";
                break;
            }

            case ComponentType.CheckBox:
            {
                // The language boxes: icon-only, so the name comes from their
                // position and the row heading next to them ("Sprache").
                var boxes = RowSiblings(addon, owner, ComponentType.CheckBox);
                var index = boxes.FindIndex(b => b.Ptr == (nint)owner);
                var name  = _dutySettings.LanguageAt(index, boxes.Count);
                var group = ConfigLabelByGeometry(addon, owner, out var how);
                if (how != ConfigLabelSource.RowLeft || group.Length == 0)
                    group = AccessibilityStrings.DutyLanguageGroup;

                label = name.Length > 0 ? $"{group} {name}" : $"{group} {index + 1}";
                var isChecked = ((AtkComponentButton*)comp)->IsChecked;
                text = $"{label}, {AccessibilityStrings.SwitchControl}, "
                       + $"{(isChecked ? AccessibilityStrings.StateOn : AccessibilityStrings.StateOff)}";
                break;
            }

            case ComponentType.DropDownList:
            {
                // Loot rules. Its value ("Standard") was all the reader said, so
                // the line named a setting without naming WHICH setting.
                // ReadFocusedControlValue, not the plain one: while the list is
                // OPEN the focused option is the value, otherwise every step
                // through it would repeat the stored setting.
                var value = ReadFocusedControlValue(owner, node).Trim();
                var name  = ConfigLabelByGeometry(addon, owner, out var how);
                if (how != ConfigLabelSource.RowLeft || name.Length == 0) return false;
                text = value.Length > 0
                    ? AccessibilityStrings.DropdownDesc(name, value)
                    : name;
                break;
            }

            default:
                return false;
        }

        // Greyed out (NodeFlags.Enabled cleared): the settings of a duty that
        // forbids them are announced as unchangeable, the same cue a sighted
        // player gets from the dimmed row. Verified present in this window -
        // "Stufenanpassung" carried F=0x2013 while its neighbours had 0x2033
        // (dump 2026-08-19).
        if (((ushort)owner->NodeFlags & (ushort)NodeFlags.Enabled) == 0)
            text = $"{text}, {AccessibilityStrings.StateDisabled}";

        // The window's own help text for this control belongs to the SAME focus
        // change, but it is up to 500 characters long - it is queued by the
        // dwell (see HandleSettingHelpDwell) so quick stepping stays quick.
        _settingHelpOwner = (nint)owner;
        return true;
    }


    /// <summary>Top-level components of one kind that share a ROW with
    /// <paramref name="member"/> (same top edge), ordered left to right.</summary>
    private static unsafe List<(nint Ptr, float X)> RowSiblings(
        AtkUnitBase* addon, AtkResNode* member, ComponentType kind)
    {
        var found = new List<(nint Ptr, float X)>();
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || (int)n->Type < 1000 || !IsEffectivelyVisible(n)) continue;
            var c = ((AtkComponentNode*)n)->Component;
            if (c == null || c->GetComponentType() != kind) continue;
            if (Math.Abs(n->ScreenY - member->ScreenY) > 1f) continue;
            found.Add(((nint)n, n->ScreenX));
        }
        found.Sort((a, b) => a.X.CompareTo(b.X));
        return found;
    }

    // Footer button "Voreinstellung" of ConfigSystem (dump 2026-10-10: Comp(1010)
    // id=592, the focus sits on its collision id=4). Its ButtonClick sends
    // callback [Int 15]; the agent answers with a yes/no question and only on
    // "yes" calls ConfigModule.ResetOptionsByCategoryMask - with no tab argument
    // (disassembly 2026-10-11, docs/game-api.md). A sighted player reads the
    // question after clicking; the label alone does not tell what it resets.
    private const uint ConfigResetButtonId = 592;

    /// <summary>
    /// Adds what the "Voreinstellung" button of the system configuration does to
    /// its label. Any other node is returned unchanged.
    /// </summary>
    private unsafe string DescribeConfigResetButton(AtkResNode* node, string text)
    {
        if (FindAddonNameForNode(node) != "ConfigSystem") return text;
        var ptr = _gameGui.GetAddonByName("ConfigSystem");
        if (ptr.IsNull) return text;
        var owner = FindTopLevelOwner((AtkUnitBase*)(nint)ptr, node, out _);
        if (owner == null || owner->NodeId != ConfigResetButtonId) return text;
        return AccessibilityStrings.ConfigResetButton(text);
    }

    /// <summary>
    /// True when the focused node belongs to a control that
    /// <see cref="AnnounceConfigGlobalFocus"/> already describes on its own
    /// (slider or drop-down). Decided from the TOP-LEVEL control, never from the
    /// nearest component: a drop-down's display field is itself a CheckBox
    /// component, which is exactly how it ended up being announced as a switch.
    /// </summary>
    private unsafe bool IsGlobalConfigControl(string addonName, AtkResNode* node)
    {
        var ptr = _gameGui.GetAddonByName(addonName);
        if (ptr.IsNull) return false;
        var owner = FindTopLevelOwner((AtkUnitBase*)(nint)ptr, node, out _);
        if (owner == null || (int)owner->Type < 1000) return false;
        var comp = ((AtkComponentNode*)owner)->Component;
        if (comp == null) return false;
        var ct = comp->GetComponentType();
        if (ct is ComponentType.Slider or ComponentType.DropDownList) return true;
        // Category tabs of the system configuration: AnnounceConfigGlobalFocus
        // speaks name AND position in one line. The generic reader read the
        // same tooltip name ~10 ms after "Reiter 3 von 8." and cut the
        // position off (log 2026-10-10 12:52:20.432 -> .442 'Grafik').
        return addonName == "ConfigSystem" && ct == ComponentType.DragDrop
            && owner->NodeId is >= 7 and <= 14 && _csTabs.Count > 0;
    }

    /// <summary>
    /// Describes a slider or drop-down of a character-configuration PANEL, found
    /// via the top-level control that owns the focused node ("Transparenz der
    /// Chat-Eingabe, 40 %" / "Schriftgröße der Chat-Eingabe, Auswahlliste, 12").
    /// False for every other control, so the caller's checkbox/tab handling and
    /// the generic reader keep their cases.
    ///
    /// Uses the same helpers as the system-configuration reader
    /// (<see cref="FindTopLevelOwner"/>, <see cref="ReadConfigControlValue"/>,
    /// slider value/min/max), so both menus describe identical controls alike.
    /// </summary>
    private unsafe bool TryReadConfigPanelControl(string addonName, AtkResNode* node, out string text)
    {
        text = string.Empty;

        var ptr = _gameGui.GetAddonByName(addonName);
        if (ptr.IsNull) return false;
        var addon = (AtkUnitBase*)(nint)ptr;

        var owner = FindTopLevelOwner(addon, node, out var ownerIdx);
        if (owner == null || (int)owner->Type < 1000) return false;
        var comp = ((AtkComponentNode*)owner)->Component;
        if (comp == null) return false;

        switch (comp->GetComponentType())
        {
            case ComponentType.Slider:
            {
                // AtkComponentSlider.Value/MinValue/MaxValue (ilspycmd-verified
                // 2026-07-16, same fields the system config uses).
                var slider = (AtkComponentSlider*)comp;
                var value  = slider->Value.ToString();
                var label  = ConfigControlLabel(addon, owner, ownerIdx, forwardFirst: true);
                text = slider->MinValue == 0 && slider->MaxValue == 100
                    ? AccessibilityStrings.SliderPercent(label, value)
                    : AccessibilityStrings.SliderDesc(label, value, slider->MinValue, slider->MaxValue);
                return true;
            }

            case ComponentType.DropDownList:
            {
                text = DescribeDropDown((AtkComponentDropDownList*)comp, node,
                                        ConfigControlLabel(addon, owner, ownerIdx, forwardFirst: true)).Text;
                return text.Length > 0;
            }

            default:
                return false;
        }
    }

    /// <summary>
    /// Label of a control in a configuration PANEL: the nearest visible text node
    /// in the addon's node list, searched FORWARD first.
    ///
    /// The direction differs per window family, so it cannot be assumed. In
    /// ConfigSystem the label precedes its control (verified 2026-07-16, see
    /// <see cref="NearestPrecedingLabel"/>); in the chat-log panel it FOLLOWS it -
    /// dump 2026-08-02 has the slider at index 34 with "Transparenz der
    /// Chat-Eingabe" at 35, and all three drop-downs show the same +1 pattern.
    /// Forward therefore wins here, with the backward pass kept as a fallback so
    /// a panel built the other way round still gets a name instead of silence.
    /// </summary>
    private unsafe string NearestPanelLabel(AtkUnitBase* addon, int topIdx)
    {
        var count = addon->UldManager.NodeListCount;
        for (var i = topIdx + 1; i < count; i++)
        {
            var t = ReadPanelLabelText(addon->UldManager.NodeList[i]);
            if (t.Length > 0) return t;
        }
        for (var i = topIdx - 1; i >= 0; i--)
        {
            var t = ReadPanelLabelText(addon->UldManager.NodeList[i]);
            if (t.Length > 0) return t;
        }
        return AccessibilityStrings.NoLabel;
    }

    /// <summary>Text of a node when it can serve as a control label, else "".
    /// Single characters and volatile texts (live values) are rejected.</summary>
    private unsafe string ReadPanelLabelText(AtkResNode* n)
    {
        if (n == null || !n->IsVisible() || n->Type != NodeType.Text) return string.Empty;
        var t = AtkText.Read((AtkTextNode*)n).Trim();
        return t.Length > 1 && !IsVolatileConfigText(t) ? t : string.Empty;
    }

    /// <summary>
    /// While the mount guide (MountNoteBook) is open and the focus sits on a
    /// filled mount tile, returns the mount name resolved from the tile's icon
    /// id via the Mount sheet (Icon-&gt;Singular). Returns false for empty tiles
    /// (icon id 0) and any non-DragDrop focus, so the caller keeps the "Leer"
    /// signal for empty slots and its normal reading elsewhere. Verified
    /// 2026-07-26: tile icon 4001 -&gt; "Gesellschafts-Chocobo".
    /// </summary>
    /// <summary>
    /// Zauberbuch der Blaumagie: der Zauber unter dem Fokus, oder der aktive
    /// Kommando-Platz unter dem Fokus.
    ///
    /// <para>
    /// WARUM ES DEN ZWEIG BRAUCHT. Die 16 Kacheln des Rasters tragen keinen
    /// Namen - nur ein Nummernschild. Der Fokus sitzt dabei auf der Kollision
    /// ihres Ankreuzfeldes, und das Einzige, was die allgemeine Textsuche von
    /// dort erreicht, ist genau dieses Schild: im Log vom 2026-09-02 kam beim
    /// Blaettern ueber das ganze Buch nichts als "Nr. 14", "Nr. 65", "Nr. 80".
    /// Die 24 Plaetze der aktiven Kommandos sind Ablagefelder ohne jeden Text.
    /// Beides loest <see cref="AozNotebookService"/> ueber die benannten Felder
    /// des Fensters auf, nicht ueber geratene Knoten-Ids.
    /// </para>
    /// </summary>
    private unsafe bool TryReadAozNotebookFocusRow(AtkResNode* node, out string text)
    {
        text = string.Empty;
        if (!IsAddonVisible(AozNotebookService.AddonName)) return false;

        if (_aozNotebook.TryDescribeSpellTile(node, out var tile, out _)) { text = tile; return true; }
        if (_aozNotebook.TryDescribeActiveSlot(node, out var slot))       { text = slot; return true; }
        return false; // Reiter, Knoepfe und Suchfeld behalten ihre normale Lesung
    }

    /// <summary>
    /// Bestienbuch: Fokus auf einer Raster-Kachel → Name + Nummer aus XBMPet.
    /// Die Kachel traegt nur das Nummernschild (Dump 2026-09-24).
    /// </summary>
    private unsafe bool TryReadXbmNotebookFocusRow(AtkResNode* node, out string text)
    {
        text = string.Empty;
        if (!IsAddonVisible(XbmNotebookService.AddonName) || node == null) return false;
        if (!TryFindXbmTileNumber(node, out var number)) return false;
        try
        {
            text = _xbmNotebook.DescribeTile(number);
        }
        catch (Exception ex)
        {
            // Sheet-Fehler duerfen den Fokus-Leser nicht totlegen (Log 2026-09-24).
            _log.Warning(ex, $"[XBM] DescribeTile Nr. {number} fehlgeschlagen.");
            text = AccessibilityStrings.XbmPetNumberOnly(number);
        }
        return text.Length > 0;
    }

    /// <summary>
    /// Bestienbuch: Beschreibung nachreichen, sobald der Fokus kurz auf derselben
    /// Kachel steht. Nummer/Name/Fundort liefen schon (TryReadXbmNotebookFocusRow).
    /// </summary>
    private unsafe void HandleXbmNotebookDwell(AtkResNode* node)
    {
        if (!IsAddonVisible(XbmNotebookService.AddonName) ||
            node == null ||
            !TryFindXbmTileNumber(node, out var number) ||
            number == 0)
        {
            _xbmDwellNumber = 0;
            return;
        }

        if (number != _xbmDwellNumber)
        {
            _xbmDwellNumber = number;
            _xbmDwellTick   = System.Diagnostics.Stopwatch.GetTimestamp();
            _xbmDwellSpoken = false;
            return;
        }

        if (_xbmDwellSpoken) return;
        var elapsed = (double)(System.Diagnostics.Stopwatch.GetTimestamp() - _xbmDwellTick)
                      / System.Diagnostics.Stopwatch.Frequency;
        if (elapsed < ActionDescDwellSeconds) return;

        _xbmDwellSpoken = true;
        try
        {
            var details = _xbmNotebook.DescribeDetails(number);
            if (!string.IsNullOrEmpty(details)) _tolk.Speak(details);
        }
        catch (Exception ex)
        {
            _log.Warning(ex, $"[XBM] Beschreibung Nr. {number} fehlgeschlagen.");
        }
    }

    /// <summary>
    /// Klettert vom Fokus zur Bestien-Kachel (Comp Base mit Text "Nr. N") und
    /// liest die Nummer. Dump: Collision id=12 unter Comp(1024), Schild id=11.
    /// </summary>
    private static unsafe bool TryFindXbmTileNumber(AtkResNode* focus, out byte number)
    {
        number = 0;
        for (var n = focus; n != null; n = n->ParentNode)
        {
            if (TryReadNumberInSubtree(n, out number)) return true;
        }
        return false;
    }

    private static unsafe bool TryReadNumberInSubtree(AtkResNode* root, out byte number)
    {
        number = 0;
        if (root == null) return false;

        if (root->Type == NodeType.Text)
        {
            var t = AtkText.ReadClean((AtkTextNode*)root).Trim();
            return XbmNotebookService.TryParseNumberLabel(t, out number);
        }

        if ((int)root->Type < 1000) return false;
        var comp = ((AtkComponentNode*)root)->Component;
        if (comp == null) return false;
        for (var i = 0; i < comp->UldManager.NodeListCount; i++)
        {
            var child = comp->UldManager.NodeList[i];
            if (child == null || child->Type != NodeType.Text || !child->IsVisible()) continue;
            var t = AtkText.ReadClean((AtkTextNode*)child).Trim();
            if (XbmNotebookService.TryParseNumberLabel(t, out number)) return true;
        }
        return false;
    }

    /// <summary>
    /// Reicht Werte und Beschreibung eines Blaumagie-Zaubers nach, sobald der
    /// Fokus kurz auf derselben Kachel stehen bleibt. Name und Nummer sind da
    /// schon gesprochen (siehe <see cref="TryReadAozNotebookFocusRow"/>) - genau
    /// die Aufteilung, die das Skill-Fenster benutzt, damit schnelles Blaettern
    /// durch 124 Zauber nicht in Beschreibungen ertrinkt.
    /// </summary>
    private unsafe void HandleAozNotebookDwell(AtkResNode* node)
    {
        if (!IsAddonVisible(AozNotebookService.AddonName) ||
            !_aozNotebook.TryDescribeSpellTile(node, out _, out var spell) ||
            spell is not { } current)
        {
            _aozDwellSpell = null;
            return;
        }

        if (_aozDwellSpell?.AozRowId != current.AozRowId)
        {
            // Der Fokus hat die Kachel gerade erreicht - ihr Name laeuft in
            // diesem Moment ueber die Sprachausgabe. Uhr starten, noch nichts
            // nachreichen.
            _aozDwellSpell  = current;
            _aozDwellTick   = System.Diagnostics.Stopwatch.GetTimestamp();
            _aozDwellSpoken = false;
            return;
        }

        if (_aozDwellSpoken) return;
        var elapsed = (double)(System.Diagnostics.Stopwatch.GetTimestamp() - _aozDwellTick)
                      / System.Diagnostics.Stopwatch.Frequency;
        if (elapsed < ActionDescDwellSeconds) return;

        _aozDwellSpoken = true; // einmal pro Verweilen, auch wenn nichts zusammenkommt
        var details = _aozNotebook.DescribeSpellDetails(current);
        if (!string.IsNullOrEmpty(details)) _tolk.Speak(details);
    }

    private unsafe bool TryReadMountNoteBookFocusRow(AtkResNode* node, out string text)
    {
        text = string.Empty;
        if (!IsAddonVisible("MountNoteBook")) return false;

        // Focus sits on a control's collision child - climb to the nearest
        // component and branch on its type (like ResolveFocusedItemName does).
        var cur = node;
        for (var up = 0; up < 3 && cur != null; up++)
        {
            if ((int)cur->Type >= 1000)
            {
                var comp = ((AtkComponentNode*)cur)->Component;
                if (comp == null) return false;
                switch (comp->GetComponentType())
                {
                    case ComponentType.DragDrop:
                        // Mount tile: resolve the icon id to the mount name.
                        var icon = FindSlotIcon(comp);
                        if (icon == null || icon->IconId == 0) return false; // empty -> "Leer"
                        if (!MountByIcon().TryGetValue(icon->IconId, out var name)) return false;
                        text = name;
                        _log.Info($"[Mount] node id={node->NodeId} icon={icon->IconId} -> '{name}'");
                        return true;

                    case ComponentType.TextInput:
                        // Search box: the generic reader would announce the raw
                        // char counter ("0/40"); name the field instead.
                        text = AccessibilityStrings.MountSearchField;
                        return true;

                    default:
                        return false; // other controls keep their generic reading
                }
            }
            cur = cur->ParentNode;
        }
        return false;
    }

    /// <summary>
    /// Returns the minion name for a focused minion tile, resolved from the
    /// tile's icon id via the Companion sheet (Icon-&gt;Singular). Covers BOTH
    /// windows that show minions as bare icons:
    /// <list type="bullet">
    /// <item>MinionNoteBook - the minion guide (Begleiter-Verzeichnis)</item>
    /// <item>LovmPaletteEdit - the Lord of Verminion roster
    /// (Trabanten-Kommandomenue)</item>
    /// </list>
    /// False for empty tiles (icon id 0) and any non-DragDrop focus, so the
    /// caller keeps the "Leer" signal for empty slots.
    /// <para>
    /// WHY the icon and not the UI text: neither window carries a name node on
    /// the tile. The MinionNoteBook dump of 2026-08-09 (79 nodes) holds exactly
    /// four readable texts - title, favourites label, its hint and "Gesamt: 2".
    /// The LovmPaletteEdit dump of the same day (149 nodes) puts the name only
    /// in its DETAIL panel (id=48), never on the tile; browsing the tiles read
    /// out the icon's own counter instead ("-1", log 10:04:52). The Companion
    /// sheet is unambiguous: 589 named rows, 589 distinct icon ids, no
    /// collisions (offline sheet dump 2026-08-09).
    /// </para>
    /// </summary>
    private unsafe bool TryReadMinionTileFocusRow(AtkResNode* node, out string text)
    {
        text = string.Empty;
        var inGuide   = IsAddonVisible("MinionNoteBook");
        var inRoster  = IsAddonVisible("LovmPaletteEdit");
        if (!inGuide && !inRoster) return false;

        // Focus sits on a control's collision child - climb to the nearest
        // component and branch on its type (same shape as the mount guide).
        var cur = node;
        for (var up = 0; up < 3 && cur != null; up++)
        {
            if ((int)cur->Type >= 1000)
            {
                var comp = ((AtkComponentNode*)cur)->Component;
                if (comp == null) return false;
                switch (comp->GetComponentType())
                {
                    case ComponentType.DragDrop:
                        // Minion tile: resolve the icon id to the minion name.
                        var icon = FindSlotIcon(comp);
                        if (icon == null || icon->IconId == 0) return false; // empty -> "Leer"
                        if (!CompanionByIcon().TryGetValue(icon->IconId, out var name)) return false;
                        text = name;
                        _log.Info($"[Minion] node id={node->NodeId} icon={icon->IconId} -> '{name}'");
                        return true;

                    case ComponentType.TextInput:
                        // Search box: the generic reader announced its raw char
                        // counter ("0/40", log 2026-08-09 09:57:23) - a number
                        // that says nothing about where the cursor landed.
                        text = AccessibilityStrings.MinionSearchField;
                        return true;

                    default:
                        return false; // other controls keep their generic reading
                }
            }
            cur = cur->ParentNode;
        }
        return false;
    }

    /// <summary>
    /// While the skill window is open and the focus sits on a real skill slot,
    /// returns "Name, Stufe X, Beschreibung" from the action-detail agent and
    /// Lumina. False for section headers (Kommandos/Rolle/Eigenschaften) and
    /// when nothing resolves - the caller then falls back to the generic reader,
    /// so those headers keep their own labels.
    /// </summary>
    /// <summary>
    /// Speaks the focused skill's long description, but only once the focus has
    /// dwelled on the SAME skill for <see cref="ActionDescDwellSeconds"/>. The
    /// name+level was already spoken (interrupting) by the focus path; the
    /// description is queued NON-interrupting via TolkService.Speak, so it follows
    /// the name instead of cutting it, and any move to another skill flushes it
    /// through the next interrupting name. Called every frame from
    /// UpdateGlobalFocus. Resets whenever the focus leaves ActionMenu or an
    /// action slot, so a quick pass never queues anything.
    /// </summary>
    private unsafe void HandleActionMenuDwell(AtkResNode* node)
    {
        // BuddySkill/BuddyAction use Text tooltips (no Action binding) — see
        // HandleBuddySkillDwell. Only the real skill window uses Action ids here.
        var inActionMenu = IsActionMenuEntry(node);
        if (!inActionMenu)
        {
            _actionDwellId = 0;
            _actionDetailDwellKey = string.Empty;
            return;
        }

        // Same source as TryReadActionMenuFocusRow: the slot's tooltip binding,
        // which (unlike AgentActionDetail) survives keyboard focus.
        var action = _tooltips.TryGetActionDeep(node, maxDepth: 6) ?? TryFindActionBindingNear(node);
        if (action != null)
        {
            _actionDetailDwellKey = string.Empty;
            var id = action.Value.Id;

            if (id != _actionDwellId || action.Value.Kind != _actionDwellKind)
            {
                // Focus just reached this skill (its name is being spoken this same
                // frame) - start the clock, description not yet due.
                _actionDwellId         = id;
                _actionDwellKind       = action.Value.Kind;
                _actionDwellTick       = System.Diagnostics.Stopwatch.GetTimestamp();
                _actionDwellDescSpoken = false;
                return;
            }

            if (_actionDwellDescSpoken) return;
            var elapsed = (double)(System.Diagnostics.Stopwatch.GetTimestamp() - _actionDwellTick)
                          / System.Diagnostics.Stopwatch.Frequency;
            if (elapsed < ActionDescDwellSeconds) return;

            _actionDwellDescSpoken = true; // one-shot per dwell, even if desc is empty
            var desc = ActionMenuDescription(action.Value.Kind, id);
            // Keep the visible panel as the fallback for unresolved descriptions.
            if (string.IsNullOrEmpty(desc) && TryReadActionDetailPanel(out var panelName, out _, out var panelDesc)
                && ActionMenuText.Matches(panelName, GetActionMenuSlotLabel(node)))
                desc = panelDesc;
            if (!string.IsNullOrEmpty(desc)) _tolk.Speak(desc);
            return;
        }

        // Unbound rows use their own label, even when keyboard focus does not
        // open ActionDetail. Pointer + label distinguish recycled renderers.
        _actionDwellId = 0;
        var key = ((nint)node).ToString() + ":" + GetActionMenuSlotLabel(node);
        if (key != _actionDetailDwellKey)
        {
            _actionDetailDwellKey = key;
            _actionDwellTick = System.Diagnostics.Stopwatch.GetTimestamp();
            _actionDwellDescSpoken = false;
            return;
        }
        if (_actionDwellDescSpoken) return;
        var elapsedU = (double)(System.Diagnostics.Stopwatch.GetTimestamp() - _actionDwellTick)
            / System.Diagnostics.Stopwatch.Frequency;
        if (elapsedU < ActionDescDwellSeconds) return;
        _actionDwellDescSpoken = true;
        var entry = ReadUnboundAction(node);
        if (!string.IsNullOrWhiteSpace(entry.Description)) _tolk.Speak(FlattenDescription(entry.Description));
    }

    // Mitstreiter Kunststücke: Text-Tooltip name → BuddyAction sheet description.
    // Log 2026-09-10 11:45: every frame "Skill via Text-Tooltip: 'Chocobo-Faller'"
    // with NO Action binding, so HandleActionMenuDwell never started.
    private string _buddySkillDwellName = string.Empty;
    private long   _buddySkillDwellTick;
    private bool   _buddySkillDescSpoken;
    private string _lastBuddySkillLogged = string.Empty;

    /// <summary>
    /// After the skill name was spoken, queue the BuddyAction-sheet description
    /// once the focus dwells — same timing as the skill window.
    /// </summary>
    private unsafe void HandleBuddySkillDwell(AtkResNode* node)
    {
        var owner = FindAddonNameForNode(node);
        if (owner is not ("BuddySkill" or "BuddyAction")
            || !string.IsNullOrEmpty(_lastFocusedItemName))
        {
            _buddySkillDwellName = string.Empty;
            return;
        }

        // Action-bound slots (rare here): reuse ActionTransient like ActionMenu.
        var action = _tooltips.TryGetActionDeep(node);
        if (action != null)
        {
            var key = $"A:{action.Value.Kind}:{action.Value.Id}";
            if (key != _buddySkillDwellName)
            {
                _buddySkillDwellName   = key;
                _buddySkillDwellTick   = System.Diagnostics.Stopwatch.GetTimestamp();
                _buddySkillDescSpoken  = false;
                return;
            }
            if (_buddySkillDescSpoken) return;
            var elapsedA = (double)(System.Diagnostics.Stopwatch.GetTimestamp() - _buddySkillDwellTick)
                           / System.Diagnostics.Stopwatch.Frequency;
            if (elapsedA < ActionDescDwellSeconds) return;
            _buddySkillDescSpoken = true;
            var descA = ActionMenuDescription(action.Value.Kind, action.Value.Id);
            if (!string.IsNullOrEmpty(descA))
            {
                _log.Info($"[Buddy] Beschreibung (Action) id={action.Value.Id}: '{descA}'");
                _tolk.Speak(descA);
            }
            return;
        }

        var tip = _tooltips.TryGetTooltipDeep(node)?.Trim() ?? string.Empty;
        if (tip.Length == 0)
        {
            _buddySkillDwellName = string.Empty;
            return;
        }

        if (tip != _buddySkillDwellName)
        {
            _buddySkillDwellName  = tip;
            _buddySkillDwellTick  = System.Diagnostics.Stopwatch.GetTimestamp();
            _buddySkillDescSpoken = false;
            return;
        }

        if (_buddySkillDescSpoken) return;
        var elapsed = (double)(System.Diagnostics.Stopwatch.GetTimestamp() - _buddySkillDwellTick)
                      / System.Diagnostics.Stopwatch.Frequency;
        if (elapsed < ActionDescDwellSeconds) return;

        _buddySkillDescSpoken = true;
        var desc = LookupBuddyActionDescription(tip);
        if (string.IsNullOrEmpty(desc))
        {
            _log.Info($"[Buddy] Keine Beschreibung im BuddyAction-Sheet fuer '{tip}'.");
            return;
        }
        _log.Info($"[Buddy] Beschreibung (BuddyAction): '{tip}' -> '{desc}'");
        _tolk.Speak(desc);
    }

    /// <summary>
    /// Description text from the BuddyAction sheet row whose Name matches
    /// <paramref name="skillName"/> (game language). Empty when no row matches.
    /// </summary>
    private string LookupBuddyActionDescription(string skillName)
    {
        var sheet = _data.GetExcelSheet<Lumina.Excel.Sheets.BuddyAction>();
        if (sheet == null) return string.Empty;

        var needle = skillName.Trim();
        foreach (var row in sheet)
        {
            var name = row.Name.ExtractText().Trim();
            if (!string.Equals(name, needle, StringComparison.OrdinalIgnoreCase))
                continue;
            return FlattenDescription(_descriptions.BuddyAction(row.RowId));
        }

        // Fallback: Action sheet by name → ActionTransient (same wording as skill window).
        var actions = _data.GetExcelSheet<LuminaAction>();
        if (actions == null) return string.Empty;
        foreach (var row in actions)
        {
            var name = row.Name.ExtractText().Trim();
            if (!string.Equals(name, needle, StringComparison.OrdinalIgnoreCase))
                continue;
            if (_data.GetExcelSheet<LuminaActionTransient>()?.TryGetRow(row.RowId, out var trans) == true)
                return FlattenDescription(_descriptions.Action(row.RowId));
            return string.Empty;
        }
        return string.Empty;
    }

    /// <summary>
    /// Queues the tooltip description of the focused inventory item once the
    /// focus has dwelled on the SAME item for ActionDescDwellSeconds - the name
    /// was already spoken when the focus landed (ResolveFocusedItemName), so this
    /// only adds "Beschreibung: ..." after a short pause. Mirrors
    /// HandleActionMenuDwell so scanning the bag stays fast: quick cursor moves
    /// never reach the dwell threshold and hear names only.
    ///
    /// Keyed by Item id (not node pointer), so sliding between two stacks of the
    /// same item does not re-read the text.
    ///
    /// Quest rewards (JournalResult and the optional-choice grid JournalRewardItem)
    /// go through here too (user request 2026-08-02: browsing the rewards must read
    /// the description like the bag and the skill list do). They used to be excluded
    /// because the window spoke every description in one summary when it opens -
    /// that summary has since been dropped entirely (user 2026-08-02: rewards only
    /// while browsing), so this path is now the only way a reward description is
    /// heard at all. The double-reading the exclusion once prevented is handled
    /// precisely by the caller: the dwell is only armed when the slot name was
    /// really announced, so the game's ~1 s focus oscillation - which stays silent -
    /// produces no descriptions either.
    /// </summary>
    private void HandleItemDescriptionDwell(bool itemFocusActive)
    {
        var id = _lastFocusedItemId;
        if (!itemFocusActive || id == 0)
        {
            _itemDwellId = 0;
            return;
        }

        if (id != _itemDwellId)
        {
            // Focus just reached this item (its name is being spoken this same
            // frame) - start the clock, description not yet due.
            _itemDwellId         = id;
            _itemDwellTick       = System.Diagnostics.Stopwatch.GetTimestamp();
            _itemDwellDescSpoken = false;
            return;
        }

        if (_itemDwellDescSpoken) return;
        var elapsed = (double)(System.Diagnostics.Stopwatch.GetTimestamp() - _itemDwellTick)
                      / System.Diagnostics.Stopwatch.Frequency;
        if (elapsed < ActionDescDwellSeconds) return;

        _itemDwellDescSpoken = true; // one-shot per dwell, even if desc is empty
        var desc = FlattenDescription(_inventory.ResolveItemDescription(id));
        if (!string.IsNullOrEmpty(desc)) _tolk.Speak(AccessibilityStrings.ItemDescription(desc));
    }

    /// <summary>
    /// Queues the duty-finder settings window's own explanation of the focused
    /// control once the focus has dwelled on it for ActionDescDwellSeconds. Name
    /// and state were already spoken when the focus landed, so this only adds the
    /// paragraph - and only for someone who stopped to read it. Mirrors
    /// <see cref="HandleItemDescriptionDwell"/>.
    ///
    /// The text is taken from the window's single Base component, the scrolling
    /// panel on the right (dump 2026-08-19: Comp(1016), the only one of its kind
    /// in the window). Reading it by SHAPE rather than by node id keeps the
    /// heading above the panel - which repeats the control's own name and was
    /// half of the old double announcement - out of it.
    /// </summary>
    private unsafe void HandleSettingHelpDwell()
    {
        var owner = _settingHelpOwner;
        if (owner == 0)
        {
            _settingHelpDwellOwner = 0;
            return;
        }

        if (owner != _settingHelpDwellOwner)
        {
            _settingHelpDwellOwner = owner;
            _settingHelpTick       = System.Diagnostics.Stopwatch.GetTimestamp();
            _settingHelpSpoken     = false;
            return;
        }

        if (_settingHelpSpoken) return;
        var elapsed = (double)(System.Diagnostics.Stopwatch.GetTimestamp() - _settingHelpTick)
                      / System.Diagnostics.Stopwatch.Frequency;
        if (elapsed < ActionDescDwellSeconds) return;

        _settingHelpSpoken = true; // one-shot per dwell, even when there is no text
        var help = ReadContentsFinderSettingHelp();
        if (help.Length > 0) _tolk.Speak(AccessibilityStrings.SettingHelp(help));
    }

    /// <summary>Explanation text of the control under the focus, from the duty-finder
    /// settings window's description panel; "" when the window is gone or the panel
    /// is not the single Base component it was measured as.</summary>
    private unsafe string ReadContentsFinderSettingHelp()
    {
        var ptr = _gameGui.GetAddonByName("ContentsFinderSetting");
        if (ptr.IsNull) return string.Empty;
        var addon = (AtkUnitBase*)(nint)ptr;

        AtkComponentBase* panel = null;
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || (int)n->Type < 1000 || !IsEffectivelyVisible(n)) continue;
            var c = ((AtkComponentNode*)n)->Component;
            if (c == null || c->GetComponentType() != ComponentType.Base) continue;
            if (panel != null) return string.Empty; // not unique any more - say nothing rather than the wrong thing
            panel = c;
        }
        if (panel == null) return string.Empty;

        var parts = new List<string>();
        for (var i = 0; i < panel->UldManager.NodeListCount; i++)
        {
            var n = panel->UldManager.NodeList[i];
            if (n == null || n->Type != NodeType.Text || !n->IsVisible()) continue;
            var t = AtkText.ReadClean((AtkTextNode*)n).Trim();
            if (t.Length > 0) parts.Add(t);
        }
        return FlattenDescription(string.Join(" ", parts));
    }

    private unsafe bool TryReadActionMenuFocusRow(AtkResNode* node, out string text, out bool defer)
    {
        text = string.Empty;
        defer = false;
        if (!IsActionMenuEntry(node)) return false;

        // Source the action from the tooltip binding the game creates for the
        // slot, NOT from AgentActionDetail: the agent stays at ActionId 0 under
        // keyboard focus (regression proven via [ActionMenuProbe], 2026-07-31 -
        // agentId=0 on every DragDrop focus), while the tooltip binding is made
        // when the addon is built and is present for keyboard focus too.
        // Depth 6: trait rows sometimes bind a child deeper than the default 3
        // (Eigenschaften, Log 2026-09-14: name-only until ActionDetail caught up).
        var action = _tooltips.TryGetActionDeep(node, maxDepth: 6);
        if (action == null)
            action = TryFindActionBindingNear(node);
        if (action != null)
        {
            var kind = action.Value.Kind;
            var id   = action.Value.Id;

            var info = DescribeActionDetail(kind, id);
            if (string.IsNullOrEmpty(info)) return false;

#if DEBUG
            _log.Info($"[ActionDetail] node id={node->NodeId} kind={kind} id={id} -> '{info}'");
#endif
            _actionDetailDeferNode = 0;
            _actionDetailDeferFrames = 0;
            text = info;
            return true;
        }

        var slotLabel = GetActionMenuSlotLabel(node);
        if (!string.IsNullOrWhiteSpace(slotLabel))
        {
            _actionDetailDeferNode = 0;
            _actionDetailDeferFrames = 0;
            var entry = ReadUnboundAction(node);
            var level = ActionMenuText.ParseLabel(slotLabel).Level;
            text = level > 0 ? AccessibilityStrings.NameWithLevel(entry.Name, level) : entry.Name;
            return true;
        }
        if ((nint)node != _actionDetailDeferNode)
        {
            _actionDetailDeferNode = (nint)node;
            _actionDetailDeferFrames = 0;
        }
        if (_actionDetailDeferFrames++ < ActionDetailDeferMaxFrames) { defer = true; return true; }
        return false;
    }

    /// <summary>
    /// Visible ActionDetail tooltip fields used when the skill-window slot has
    /// no Action tooltip binding (traits). Node ids from Log 2026-09-14:
    /// name=5, description=19, level=26 ("St. N"); id=29 is job abbreviations
    /// and must not be spoken.
    /// </summary>
    private unsafe bool TryReadActionDetailPanel(out string name, out int level, out string description)
    {
        name = string.Empty;
        level = 0;
        description = string.Empty;

        var ptr = _gameGui.GetAddonByName("ActionDetail");
        if (ptr.IsNull) return false;
        var addon = (AtkUnitBase*)(nint)ptr;
        if (addon == null || !addon->IsVisible) return false;

        name = FlattenDescription(ReadAddonNodeText(addon, 5));
        description = FlattenDescription(ReadAddonNodeText(addon, 19));
        level = ParseActionDetailLevel(ReadAddonNodeText(addon, 26));
        return name.Length > 0 || level > 0 || description.Length > 0;
    }

    /// <summary>Plain text of one ActionDetail text node by id (Log: 5/19/26).</summary>
    private static unsafe string ReadAddonNodeText(AtkUnitBase* addon, uint nodeId)
    {
        var n = FindTopLevelNode(addon, nodeId);
        if (n != null && n->Type == NodeType.Text && n->IsVisible())
            return AtkText.Read((AtkTextNode*)n).Trim();

        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var wrap = addon->UldManager.NodeList[i];
            if (wrap == null || (int)wrap->Type < 1000) continue;
            var comp = ((AtkComponentNode*)wrap)->Component;
            if (comp == null) continue;
            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                var child = comp->UldManager.NodeList[j];
                if (child == null || child->Type != NodeType.Text || !child->IsVisible()) continue;
                if (child->NodeId != nodeId) continue;
                return AtkText.Read((AtkTextNode*)child).Trim();
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// Visible text of a component child identified by parent node id and child
    /// text-node id (scanner key = parent×10000 + child).
    /// </summary>
    private static unsafe string ReadAddonComponentText(AtkUnitBase* addon, uint parentNodeId, uint childNodeId)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var wrap = addon->UldManager.NodeList[i];
            if (wrap == null || wrap->NodeId != parentNodeId || (int)wrap->Type < 1000) continue;
            var comp = ((AtkComponentNode*)wrap)->Component;
            if (comp == null) continue;
            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                var child = comp->UldManager.NodeList[j];
                if (child == null || child->NodeId != childNodeId) continue;
                if (child->Type != NodeType.Text || !child->IsVisible()) continue;
                return AtkText.Read((AtkTextNode*)child).Trim();
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// Queues Name + Job/Stufe + Ort for the character-select list. The detail
    /// panel lags the list by ~15 ms (Log 2026-09-14 16:30), so speaking waits
    /// for <see cref="TickCharaSelectAnnounce"/>.
    /// </summary>
    private void BeginCharaSelectAnnounce(string characterName)
    {
        _charaSelectPendingName = characterName;
        _charaSelectDeferFrames = 0;
    }

    /// <summary>
    /// Speaks one line once <c>_CharaSelectInfo</c> shows the pending name, or
    /// name alone after <see cref="CharaSelectDeferMaxFrames"/>.
    /// </summary>
    private unsafe void TickCharaSelectAnnounce()
    {
        if (string.IsNullOrEmpty(_charaSelectPendingName)) return;

        _charaSelectDeferFrames++;

        var infoName = ReadCharaSelectInfoName();
        var ready = infoName.Length > 0
                    && infoName.Equals(_charaSelectPendingName, StringComparison.OrdinalIgnoreCase);

        if (!ready && _charaSelectDeferFrames < CharaSelectDeferMaxFrames)
            return;

        var parts = new List<string> { _charaSelectPendingName };
        if (ready && TryReadCharaSelectSummary(out var jobLevel, out var place))
        {
            if (!string.IsNullOrWhiteSpace(jobLevel)) parts.Add(jobLevel);
            if (!string.IsNullOrWhiteSpace(place)) parts.Add(place);
        }

        var spoken = string.Join(", ", parts);
        _charaSelectPendingName = string.Empty;
        _charaSelectDeferFrames = 0;

        if (spoken == _charaSelectLastSpoken) return;
        _charaSelectLastSpoken = spoken;
        _log.Info($"[Accessibility] _CharaSelectListMenu Zusammenfassung: {spoken}");
        _tolk.SpeakInterrupt(spoken);
    }

    /// <summary>
    /// Job/Stufe (comp 6 / text 4 → key 60004) and last location (comp 7 /
    /// text 5 → key 70005) from <c>_CharaSelectDetail</c> (Log 2026-09-14).
    /// </summary>
    private unsafe bool TryReadCharaSelectSummary(out string jobLevel, out string place)
    {
        jobLevel = string.Empty;
        place = string.Empty;

        var ptr = _gameGui.GetAddonByName("_CharaSelectDetail");
        if (ptr.IsNull) return false;
        var addon = (AtkUnitBase*)(nint)ptr;
        if (addon == null || !addon->IsVisible) return false;

        jobLevel = ReadAddonComponentText(addon, 6, 4);
        place = ReadAddonComponentText(addon, 7, 5);
        return jobLevel.Length > 0 || place.Length > 0;
    }

    /// <summary>
    /// Label for the two icon buttons in <c>_CharaSelectListMenu</c>, or false when
    /// the focus is elsewhere. Both are Comp(1007) buttons holding only Collision,
    /// Res and Image (ConfigBackUp_hr1.tex) - no text node, and the game binds no
    /// tooltip to them or any parent (probe 2026-10-10 14:25, five levels checked).
    /// The generic reader therefore climbed to the list row and spoke the
    /// character name on the row button, and nothing at all on the top one.
    ///
    /// Structure and function from dump and log 2026-10-10:
    /// - button id=2 inside the row's ListItemRenderer (Comp 1011) opens
    ///   CharaSelectCharaConfigMain ("Speichert die Einstellungen für Maus und Gamepad.")
    /// - button id=6 directly under the root opens CharaSelectSystemConfigMain
    ///   ("Speichert UI-Größe, Bildfrequenz und andere Anzeigeeinstellungen.")
    /// </summary>
    private unsafe bool TryReadCharaSelectIconButton(AtkResNode* node, out string label)
    {
        label = string.Empty;
        if (node == null || FindAddonNameForNode(node) != "_CharaSelectListMenu") return false;

        // Focus sits on the button's Collision child.
        var button = (int)node->Type == CharaSelectIconButtonType ? node : node->ParentNode;
        if (button == null || (int)button->Type != CharaSelectIconButtonType) return false;
        var parent = button->ParentNode;
        if (parent == null) return false;

        if (button->NodeId == 2 && (int)parent->Type == CharaSelectRowRendererType)
            label = AccessibilityStrings.CharaSelectCharaConfigButton;
        else if (button->NodeId == 6 && parent->ParentNode == null)
            label = AccessibilityStrings.CharaSelectSystemConfigButton;

        return label.Length > 0;
    }

    /// <summary>ULD component type of the icon buttons in <c>_CharaSelectListMenu</c> (dump 2026-10-10: Comp(1007)).</summary>
    private const int CharaSelectIconButtonType = 1007;

    /// <summary>ULD component type of a character row in <c>_CharaSelectListMenu</c> (dump 2026-10-10: Comp(1011), ListItemRenderer).</summary>
    private const int CharaSelectRowRendererType = 1011;

    /// <summary>Name on <c>_CharaSelectInfo</c> text node id=3 (Log 2026-09-14).</summary>
    private unsafe string ReadCharaSelectInfoName()
    {
        var ptr = _gameGui.GetAddonByName("_CharaSelectInfo");
        if (ptr.IsNull) return string.Empty;
        var addon = (AtkUnitBase*)(nint)ptr;
        if (addon == null || !addon->IsVisible) return string.Empty;
        return ReadAddonNodeText(addon, 3);
    }

    /// <summary>Parses "St. 74" / "Lv. 74" / "Level 74" from ActionDetail.</summary>
    private static int ParseActionDetailLevel(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        var s = FlattenDescription(raw);
        for (var i = 0; i < s.Length; i++)
        {
            if (!char.IsDigit(s[i])) continue;
            var end = i;
            while (end < s.Length && char.IsDigit(s[end])) end++;
            if (int.TryParse(s.AsSpan(i, end - i), out var n) && n > 0 && n < 1000)
                return n;
            i = end;
        }
        return 0;
    }

    /// <summary>Row label from the focused ActionMenu slot (SeString cleaned).</summary>
    private unsafe string GetActionMenuSlotLabel(AtkResNode* node)
    {
        var text = GetTextFromNodeTree(node);
        var cur = node;
        for (var up = 0; string.IsNullOrEmpty(text) && up < 3 && cur->ParentNode != null; up++)
        {
            cur = cur->ParentNode;
            text = GetTextFromNodeTree(cur);
        }
        return FlattenDescription(text);
    }


    /// <summary>
    /// Action tooltip on a child of the focused slot component (traits often
    /// bind the icon child, not the DragDrop the keyboard focus sits on).
    /// </summary>
    private unsafe TooltipService.ActionRef? TryFindActionBindingNear(AtkResNode* node)
    {
        // Stop at this slot's first component. Climbing into a shared list and
        // taking its first tooltip can describe a neighbour instead of the focus.
        for (var up = 0; node != null && up < 6; up++, node = node->ParentNode)
        {
            if ((int)node->Type < 1000) continue;
            var bindings = new HashSet<TooltipService.ActionRef>();
            CollectActionBindings(node, bindings, new HashSet<nint>(), 0);
            return bindings.Count == 1 ? bindings.First() : null;
        }
        return null;
    }

    private unsafe void CollectActionBindings(AtkResNode* node, HashSet<TooltipService.ActionRef> bindings,
        HashSet<nint> visited, int depth)
    {
        if (node == null || depth > 6 || visited.Count >= 256 || !visited.Add((nint)node)) return;
        var binding = _tooltips.TryGetActionDeep(node, 0);
        if (binding is { } action) bindings.Add(action);
        if ((int)node->Type < 1000) return;
        var component = ((AtkComponentNode*)node)->Component;
        if (component == null) return;
        for (var i = 0; i < component->UldManager.NodeListCount; i++)
            CollectActionBindings(component->UldManager.NodeList[i], bindings, visited, depth + 1);
    }

    /// <summary>
    /// Mitstreiter Kunststücke (<c>BuddySkill</c>) and Kommandos (<c>BuddyAction</c>):
    /// skill icons are textless (Log 2026-09-10: ButtonClick node id=6, "has no
    /// text"). Resolve name via the game's tooltip Action binding or text tip —
    /// same source as the skill window. Returns false for role-tree headers so
    /// the generic reader still speaks "STUFE 0, Angreifer". Skips item/feed
    /// slots already named by the inventory reader (Gizar-Blatt etc.).
    /// </summary>
    private unsafe bool TryReadBuddySkillFocusRow(AtkResNode* node, out string text)
    {
        text = string.Empty;
        var owner = FindAddonNameForNode(node);
        if (owner is not ("BuddySkill" or "BuddyAction")) return false;

        // BuddyAction also hosts feed items; those keep the item announcement.
        if (!string.IsNullOrEmpty(_lastFocusedItemName)) return false;

        var label = ResolveBuddyIconLabel(node);
        if (string.IsNullOrWhiteSpace(label)) return false;
        text = BuddySkillBranchContext(node, label);
        return true;
    }

    /// <summary>
    /// Action name (and level when known) or plain tooltip text for a Mitstreiter
    /// icon node; empty when the game bound neither.
    /// </summary>
    private unsafe string ResolveBuddyIconLabel(AtkResNode* node)
    {
        if (node == null) return string.Empty;

        var action = _tooltips.TryGetActionDeep(node);
        if (action != null)
        {
            var info = DescribeActionDetail(action.Value.Kind, action.Value.Id);
            if (!string.IsNullOrWhiteSpace(info))
            {
                if (info != _lastBuddySkillLogged)
                {
                    _lastBuddySkillLogged = info;
                    _log.Info($"[Buddy] Skill via Action-Tooltip: kind={action.Value.Kind} id={action.Value.Id} -> '{info}'");
                }
                return info;
            }
        }

        var tip = _tooltips.TryGetTooltipDeep(node);
        if (!string.IsNullOrWhiteSpace(tip))
        {
            if (tip != _lastBuddySkillLogged)
            {
                _lastBuddySkillLogged = tip;
                _log.Info($"[Buddy] Skill via Text-Tooltip: '{tip}'");
            }
            return _descriptions.BuddyActionNameFromPanel(tip);
        }

        return string.Empty;
    }

    /// <summary>
    /// True when the focused node belongs to an icon slot (Icon/DragDrop
    /// component) and not a button. Section headers in the skill window are
    /// Button components, which must keep their generic label.
    /// </summary>
    private static unsafe bool FocusIsActionSlot(AtkResNode* node)
    {
        var cur = node;
        for (var up = 0; up < 6 && cur != null; up++)
        {
            if ((int)cur->Type >= 1000)
            {
                var comp = ((AtkComponentNode*)cur)->Component;
                if (comp == null) return false;
                var ct = comp->GetComponentType();
                if (ct is ComponentType.DragDrop or ComponentType.Icon) return true;
                if (ct is ComponentType.Button or ComponentType.RadioButton or ComponentType.CheckBox) return false;
            }
            cur = cur->ParentNode;
        }
        return false;
    }

    /// <summary>Formats one skill/trait line from the detail agent's kind + id.
    /// Empty for kinds we do not resolve (the generic reader then keeps the
    /// tooltip's name+level).</summary>
    private string DescribeActionDetail(DetailKind kind, uint id) => kind switch
    {
        DetailKind.Action                              => DescribeAction(id),
        DetailKind.CraftingAction                      => DescribeCraftAction(id),
        DetailKind.Trait                               => DescribeTrait(id),
        _ => _descriptions.MenuName(kind, id),
    };

    /// <summary>"Name, Stufe X" for an action - the short line spoken the instant
    /// the focus lands. The long description is deferred to the dwell handler
    /// (HandleActionMenuDwell) so scanning the list stays fast. Level is omitted
    /// when the sheet carries none.</summary>
    private string DescribeAction(uint id)
    {
        if (!_data.GetExcelSheet<LuminaAction>().TryGetRow(id, out var row)) return string.Empty;
        var name = _descriptions.ActionName(id).Trim();
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;

        var sb = new StringBuilder(name);
        if (row.ClassJobLevel > 0) sb.Append(AccessibilityStrings.LevelSuffix(row.ClassJobLevel));

        // Die FORM der Wirkflaeche. Der Tooltip nennt nur die Zahl ("Radius, 5y");
        // ob das ein Kreis, ein Kegel oder eine Linie ist, zeichnet das Spiel nur.
        // "" fuer jede Aktion ohne bestaetigte Form - siehe ActionShapeService.
        var shape = _actionShape.Describe(id);
        if (shape.Length > 0) sb.Append($", {AccessibilityStrings.ShapeSuffix(shape)}");

        return sb.ToString();
    }

    /// <summary>The flattened tooltip description from the entry's own sheet.
    /// Spoken separately, and only after
    /// the focus dwells - see HandleActionMenuDwell.</summary>
    private string ActionMenuDescription(DetailKind kind, uint id)
        => FlattenDescription(_descriptions.MenuDescription(kind, id));

    private string DescribeCraftAction(uint id)
    {
        return _descriptions.CraftActionName(id).Trim();
    }

    /// <summary>"Name, Stufe X" for a trait (the Trait sheet has no description).</summary>
    private string DescribeTrait(uint id)
    {
        if (!_data.GetExcelSheet<LuminaTrait>().TryGetRow(id, out var row)) return string.Empty;
        var name = _descriptions.TraitName(id).Trim();
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        return row.Level > 0 ? AccessibilityStrings.NameWithLevel(name, row.Level) : name;
    }

    /// <summary>Collapses line breaks and runs of spaces in a tooltip
    /// description to a single spoken line.</summary>
    private static string FlattenDescription(string s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        var flat = s.Replace('\r', ' ').Replace('\n', ' ');
        while (flat.Contains("  ")) flat = flat.Replace("  ", " ");
        return flat.Trim();
    }

    // -- Dialog-Button-Fokus-Probe (SelectYesno, JournalResult) ------

    // Which flag marks the keyboard-selected button of a dialog? Left/right
    // switching was inaudible in V4.31 and the generic focus scan logged no
    // focus-bit movement (log 2026-07-11: one focus line per dialog, then
    // silence while the user navigated). This probe logs ALL visible button
    // flags on every change and announces the button carrying the focus bit
    // - reading the game state instead of mirroring it (Navigate keeps its
    // own left=confirm model only as fallback until the probe settles this).
    private readonly Dictionary<string, string> _lastDialogButtonFlags = [];
    private readonly Dictionary<string, string> _lastDialogButtonAnnounce = [];

    // A dialog's opening announcement (question + buttons) must not be cut off
    // by the button-focus announcers (OnDialogButtonProbe and the global focus
    // reader), which both fire a few ms later and would interrupt it - the user
    // then only heard "Ok" and not what they were confirming (report
    // 2026-07-11). For a short window after a dialog opens they keep tracking
    // state but stay silent; navigation after the window announces normally.
    private DateTime _dialogOpenedAt = DateTime.MinValue;
    private bool InDialogOpenGuard => (DateTime.UtcNow - _dialogOpenedAt).TotalMilliseconds < 1000;

    private unsafe void OnDialogButtonProbe(AddonEvent type, AddonArgs args)
    {
        var name  = args.AddonName;
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible) return;

        const ushort HasFocusBit = 0x100;
        var sb = new StringBuilder();
        string? focused = null;
        var focusedCount = 0;

        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || (int)node->Type < 1000 || !node->IsVisible()) continue;
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null || comp->GetComponentType() != ComponentType.Button) continue;

            var label    = ReadFirstTextInComponent(node);
            var nf       = (ushort)node->NodeFlags;
            var hasFocus = (nf & HasFocusBit) != 0;

            sb.Append($" id{node->NodeId}'{label}'=0x{nf:X4}");
            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                var ch = comp->UldManager.NodeList[j];
                if (ch == null) continue;
                var cf = (ushort)ch->NodeFlags;
                sb.Append($" c{ch->NodeId}=0x{cf:X4}{(ch->IsVisible() ? "V" : "")}");
                if ((cf & HasFocusBit) != 0) hasFocus = true;
            }

            if (hasFocus && !string.IsNullOrWhiteSpace(label))
            {
                focused = label;
                focusedCount++;
            }
        }

        var snapshot = sb.ToString();
        if (_lastDialogButtonFlags.TryGetValue(name, out var last) && last == snapshot) return;
        _lastDialogButtonFlags[name] = snapshot;
        _log.Info($"[BtnProbe] {name}:{snapshot}");

        if (focusedCount != 1 || focused == null) return;
        if (_lastDialogButtonAnnounce.TryGetValue(name, out var announced) && announced == focused) return;
        _lastDialogButtonAnnounce[name] = focused;
        // Keep the state above current, but don't cut off the just-spoken question.
        if (InDialogOpenGuard) return;
        _tolk.SpeakInterrupt(focused);
    }

    // -- SelectString / SelectIconString -----------------------------

    private unsafe void OnSelectStringOpen(AddonEvent type, AddonArgs args)
    {
        var name  = args.AddonName;
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null) return;

        _noListCache.Remove(name);

        var list   = FindListInAddon(addon);
        var prompt = ReadFirstText(addon);

        if (list != null)
        {
            PushMenu(name, list->SelectedItemIndex);

            var sb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(prompt))
                sb.Append(prompt).Append(". ");

            // Bis zu 8 Eintr�ge vorlesen � SelectString hat selten mehr davon
            var maxItems = Math.Min(list->ListLength, 8);
            for (var i = 0; i < maxItems; i++)
            {
                var item = ReadListItemText(list, i);
                if (!string.IsNullOrWhiteSpace(item))
                    sb.Append($"{i + 1}. {item}. ");
            }
            if (sb.Length > 0)
                _tolk.SpeakInterrupt(sb.ToString().Trim());
            _dialogOpenedAt = DateTime.UtcNow;
        }
        else if (!string.IsNullOrWhiteSpace(prompt))
        {
            _tolk.SpeakInterrupt(prompt);
            _dialogOpenedAt = DateTime.UtcNow;
        }
    }

    // -- Request (NPC-Ablieferung "GEGENSTAND ABLIEFERN") ------------
    // The hand-over window carries NO item names in its nodes (icon-only
    // slots); the eligible items live in the sibling InventoryEventGrid, also
    // icon-only. We resolve each slot's icon id against the player's own items
    // (InventoryService) so a blind player hears what to hand over. Reading is
    // triggered manually (Strg+F3) because the grid fills a few frames after
    // Request's PostSetup.

    private void OnRequestOpen(AddonEvent type, AddonArgs args)
    {
        _tolk.SpeakInterrupt(AccessibilityStrings.DeliveryOpen);
    }

    /// <summary>
    /// If the hand-over window (Request) is open, announces the eligible items
    /// from the InventoryEventGrid and returns true; otherwise returns false so
    /// the caller can fall back to reading the whole inventory.
    /// </summary>
    public unsafe bool TryAnnounceHandOver()
    {
        var reqPtr = _gameGui.GetAddonByName("Request");
        if (reqPtr.IsNull || !((AtkUnitBase*)(nint)reqPtr)->IsVisible) return false;
        AnnounceHandOver();
        return true;
    }

    /// <summary>Reads the icon-only slots of the hand-over grid and speaks the resolved item names.</summary>
    private unsafe void AnnounceHandOver()
    {
        var items = new List<string>();
        var gridPtr = _gameGui.GetAddonByName("InventoryEventGrid");
        if (!gridPtr.IsNull)
        {
            var grid = (AtkUnitBase*)(nint)gridPtr;
            var iconNames = _inventory.BuildIconNameMap();

            for (var i = 0; i < grid->UldManager.NodeListCount; i++)
            {
                var node = grid->UldManager.NodeList[i];
                if (node == null || (int)node->Type < 1000) continue;

                var comp = ((AtkComponentNode*)node)->Component;
                if (comp == null || comp->GetComponentType() != ComponentType.DragDrop) continue;

                var icon = ((AtkComponentDragDrop*)comp)->AtkComponentIcon;
                if (icon == null) continue;

                var iconId = icon->IconId;
                if (iconId == 0) continue; // empty slot

                var name = iconNames.TryGetValue(iconId, out var n) ? n : AccessibilityStrings.UnknownItem(iconId);
                _log.Info($"[HandIn] Slot node={node->NodeId} iconId={iconId} name='{name}'");
                items.Add(name);
            }
        }

        _tolk.SpeakInterrupt(AccessibilityStrings.DeliveryItems(items));
    }

    // -- Titelbildschirm ---------------------------------------------

    private void OnTitleScreenOpen(AddonEvent type, AddonArgs args)
    {
        ResetTitleMenuState();
        _activeScreenContext = ScreenContext.Title;
        _tolk.SpeakInterrupt(AccessibilityStrings.TitleScreen);
    }

    // -- _TitleMenu (Hauptmen� mit Buttons) --------------------------

    private unsafe void OnTitleMenuOpen(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null) return;
        _activeScreenContext = ScreenContext.TitleMenu;

        // Flag-Cache initialisieren (Top-Level + Children)
        var cache = new Dictionary<uint, ushort>();
        _focusTrackFlags["_TitleMenu"] = cache;
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null) continue;
            cache[n->NodeId] = (ushort)n->NodeFlags;
            if ((int)n->Type < 1000) continue;
            var comp = ((AtkComponentNode*)n)->Component;
            if (comp == null) continue;
            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                var child = comp->UldManager.NodeList[j];
                if (child == null) continue;
                cache[n->NodeId * 10000u + child->NodeId] = (ushort)child->NodeFlags;
            }
        }

        // At PostSetup the buttons still carry their layout texts
        // ("Eröffnungssequenz", "Systemkonfiguration", one empty) - the real
        // labels arrive one frame later together with IsReady (probe log
        // 2026-10-10 14:45:27.069 vs .093). Counting now said "1 von 5" for a
        // six-button menu, so the opening line waits for the first ready update.
        if (!addon->IsReady)
        {
            _titleMenuOpenPending = true;
            _log.Info("[Accessibility] _TitleMenu noch nicht bereit (IsReady=false), Eroeffnung wartet.");
            return;
        }

        AnnounceTitleMenuOpening(addon);
    }

    /// <summary>Opening line of the title menu: "Hauptmenü. item, n von m".</summary>
    private unsafe void AnnounceTitleMenuOpening(AtkUnitBase* addon)
    {
        // Men�-Eintr�ge lesen und ansagen
        var selection = GetTitleMenuSelection(addon);
        if (selection.Count <= 0 || string.IsNullOrWhiteSpace(selection.Item))
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.MainMenu);
            return;
        }

        RememberTitleMenuSelection(selection.Item, selection.Index);
        _tolk.SpeakInterrupt($"{AccessibilityStrings.MainMenu}. {FormatTitleMenuSelection(selection.Item, selection.Index, selection.Count)}");
    }

    private unsafe void OnTitleMenuReceive(AddonEvent type, AddonArgs args)
    {
        // Fokus-Ank�ndigungen laufen �ber OnAnyAddonUpdate (PostUpdate, jedes Frame).
        // Bei InputReceived: Dump-Flag setzen � DumpTitleMenuButtonFlags l�uft dann im
        // n�chsten PostUpdate, wenn das Spiel den Fokus bereits intern verschoben hat.
        if (args is not AddonReceiveEventArgs recv) return;
        _log.Info($"[DEBUG] _TitleMenu ReceiveEvent: type={recv.AtkEventType} param={recv.EventParam}");

        if ((int)recv.AtkEventType == 12) // InputReceived
            _dumpOnNextTitleMenuUpdate = true;
    }

    // -- Systemkonfiguration (ConfigSystem) -------------------------

    // Text-Cache: nodeKey ? letzter gesehener Inhalt (f�r �nderungs-Erkennung)
    private readonly Dictionary<uint, string> _configSystemLastTexts = [];

    // Generic text cache: addonName ? (nodeKey ? letzter Text) f�r alle nicht-listenbasierten Addons
    private readonly Dictionary<string, Dictionary<uint, string>> _genericTextCache = [];

    // TitleDCWorldMap: zuletzt angesagte Region (Dedup)
    private string _lastDCText = string.Empty;

    // TitleDCWorldMap: Tab/Panel-Paare (bef�llt in OnDCWorldMapOpen).
    // Wir speichern den Pointer zum Panel-Node, um dessen Sichtbarkeit zu pr�fen.
    // Panels[i] entspricht Tab[i] nach NodeList-Reihenfolge.
    private readonly List<(nint PanelPtr, string Region, List<(nint Node, string Name, nint WorldList)> DCs)> _dcTabPanels = [];

    /// <summary>True wenn TitleDCWorldMap gerade offen ist (f�r Plugin.cs-Navigation).</summary>
    public bool IsDCMapOpen { get; private set; }

    private unsafe void OnConfigSystemOpen(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null) return;
        ResetConfigGlobalFocus();

        _csPendingSave       = true;  // Default: OK = gespeichert; Escape setzt auf false
        _activeScreenContext = ScreenContext.ConfigSystem;

        // Flag-Cache + Text-Cache neu aufbauen
        var flagCache = new Dictionary<uint, ushort>();
        _focusTrackFlags["ConfigSystem"] = flagCache;
        _configSystemLastTexts.Clear();

        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null) continue;
            flagCache[n->NodeId] = (ushort)n->NodeFlags;

            if (n->Type == NodeType.Text)
            {
                var t = AtkText.Read((AtkTextNode*)n).Trim();
                if (!string.IsNullOrWhiteSpace(t))
                    _configSystemLastTexts[n->NodeId] = t;
            }

            if ((int)n->Type < 1000) continue;
            var comp = ((AtkComponentNode*)n)->Component;
            if (comp == null) continue;

            // Diagnose: alle ComponentTypes loggen (Tab-Typ identifizieren)
            _log.Info($"[CS-OPEN] Node[{i}] id={n->NodeId} Type={(int)n->Type} CT={(int)comp->GetComponentType()}({comp->GetComponentType()}) Vis={n->IsVisible()}");

            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                var child = comp->UldManager.NodeList[j];
                if (child == null) continue;
                flagCache[n->NodeId * 10000u + child->NodeId] = (ushort)child->NodeFlags;

                if (child->Type != NodeType.Text) continue;
                var ct = AtkText.Read((AtkTextNode*)child).Trim();
                if (!string.IsNullOrWhiteSpace(ct))
                    _configSystemLastTexts[n->NodeId * 10000u + child->NodeId] = ct;
            }
        }

        // Tab-Liste aufbauen + fokussierten Tab ermitteln
        _csTabs.Clear();
        _csLastTabIndex = -1;
        _csLastTabText  = string.Empty;
        ReadConfigSystemTabs(addon);
        var (tabIdx, tabLabel) = GetFocusedTabInfo(addon);
        _csLastTabIndex = tabIdx;

        // Hier wird NICHTS gesprochen. Die Seitenueberschrift ist zu diesem
        // Zeitpunkt noch die alte: 12:52:19.235 las sie "Anzeigeeinstellungen",
        // 1 ms spaeter im ersten Update stand "Sound" da - das Spiel oeffnet
        // auf dem zuletzt benutzten Reiter (Log 2026-10-10). Gesprochen wurden
        // drei Saetze in 15 ms, jeder unterbrechend; zu hoeren war nur der
        // letzte ("Reiter 2 von 8.").
        //
        // Darum: _csLastTabText bleibt leer, so zaehlt die erste lesbare
        // Ueberschrift im Update immer als Seitenwechsel - auch wenn das
        // Fenster auf Reiter 1 oeffnet und der Text gleich bleibt. Dort kommt
        // "Systemeinstellungen. <Seite>, N Einstellungen." und die erste
        // Reiter-Position stellt sich dahinter an.
        //
        // tabIdx ist nicht belegt: alle acht Reiter tragen denselben
        // Child-4-Zustand ([CS-TAB] T7..T14 alle F=0x2FB3, eff=True), also
        // gewinnt immer der erste in der Knotenliste (id=14) und es hiess
        // "Anzeigeeinstellungen, Tab 8 von 8" auf Reiter 1 (Log 2026-10-05
        // 05:54:33 und 2026-10-10 12:37:32). ClientStructs hat weder Addon-
        // noch Agent-Struktur fuer ConfigSystem, und ConfigSystemNumberArray
        // aendert sich beim Reiterwechsel nicht ([CS-NUM] ohne Change-Zeile).
        // Die Position kommt allein vom Tastatur-Fokus auf dem Reiter.
        _csLastTabText       = string.Empty;
        _csOpenPending       = true;
        _csQueueNextTabFocus = false;
        _log.Info($"[CS] Oeffnen: Ueberschrift beim Setup '{tabLabel}' (noch nicht gesprochen), "
                  + $"Reiter-Index unbestaetigt (Erkennung lieferte {tabIdx + 1}).");
    }

    private void OnConfigSystemClose(AddonEvent type, AddonArgs args)
    {
        ResetConfigGlobalFocus();
        _focusTrackFlags.Remove("ConfigSystem");
        _csTabs.Clear();
        _csLastTabIndex = -1;
        _csLastTabText  = string.Empty;
        _csOpenPending       = false;
        _csQueueNextTabFocus = false;
        _csTextChanges.Clear();
        _csLiveTexts.Clear();
        _lastTitleMenuText = string.Empty; // Dedup zur�cksetzen ? TitleMenu-Button wird neu angesagt

        // Gespeichert oder verworfen?
        var msg = _csPendingSave
            ? AccessibilityStrings.ConfigSystemSaved
            : AccessibilityStrings.ConfigSystemDiscarded;
        _tolk.SpeakInterrupt(msg);
        _csPendingSave = false;

        // _configSystemLastTexts NICHT leeren � Wert-Cache bleibt f�r n�chstes �ffnen
        _activeScreenContext = GetCurrentScreenContext();
    }

    private unsafe void OnConfigSystemReceive(AddonEvent type, AddonArgs args)
    {
        if (args is not AddonReceiveEventArgs recv) return;

        // Alle Events loggen (au�er 74 = TimelineActiveLabelChanged) � f�r Diagnose: OK/Cancel-EventType ermitteln
        if ((int)recv.AtkEventType != 74)
            _log.Info($"[CS-EVT] type={(int)recv.AtkEventType}({recv.AtkEventType}) param={recv.EventParam}");

        // CS-DIAG-Dump bei InputReceived (case 12) ENTFERNT: feuerte bei
        // JEDEM Tastendruck einen 1400-Zeilen-Dump + Ansage "ConfigSystem
        // Dump. 593 Nodes." (Log 2026-07-11 10:33, 40k Zeilen Flut).
        // Struktur ist analysiert: docs/game-api.md -> "ConfigSystem".
        // TODO: OK/Abbrechen-ButtonClick hier erkennen (_csPendingSave),
        // sobald die Button-NodeIds aus einem Klick-Log bekannt sind.
    }

    // Wie oft sich ein Text-Node zuletzt geaendert hat, und welche Nodes damit
    // als LAUFENDE ANZEIGE ueberfuehrt sind. Beides gilt nur solange das
    // Konfigurationsfenster offen ist (Reset beim Seitenwechsel).
    private readonly Dictionary<uint, (long FirstTick, int Count)> _csTextChanges = [];
    private readonly HashSet<uint> _csLiveTexts = [];

    /// <summary>
    /// True, wenn dieser Text-Node nicht angesagt werden darf, weil er eine
    /// LAUFENDE ANZEIGE ist statt einer Meldung.
    ///
    /// Anlass: Spielermeldung 2026-08-18 (englischer Client) — "when I go to the
    /// settings for configure the fps limit, nvda say all the time the fps
    /// number, in all settings, and it cut the other infos". Das ist die
    /// Bildfrequenz-Anzeige in der Ecke des Fensters (im deutschen Dump
    /// NodeList[590], id 4, "59 fps"), die auf JEDER Seite mitlaeuft und sich
    /// jede Sekunde aendert. <see cref="IsVolatileConfigText"/> erkennt sie
    /// bisher am WORT "fps" — das faellt in jeder Sprache anders aus, und ein
    /// Kommazahl-Zaehler ("59.9") rutscht auch im deutschen Client durch.
    ///
    /// Zwei sprachunabhaengige Kriterien statt weiterer Wortlisten:
    /// 1. Der Node hat sich in kurzer Folge mehrfach geaendert — das tut keine
    ///    Beschriftung und keine Meldung, nur ein Messwert. Ab dann dauerhaft
    ///    stumm, mit einer Logzeile, damit der Fall nachweisbar bleibt.
    /// 2. Der neue Text beginnt mit einer Ziffer. In einem AENDERUNGS-Scanner
    ///    heisst das immer "gemessener Wert"; Werte von Bedienelementen sagt
    ///    ohnehin der Fokus-Leser mit ihrer Beschriftung an. Beschriftungen, die
    ///    mit einer Ziffer beginnen ("3D-Aufloesung"), sind davon nicht
    ///    betroffen — sie aendern sich nicht und kommen hier nie an.
    /// </summary>
    private bool IsLiveConfigText(uint key, string text)
    {
        if (_csLiveTexts.Contains(key)) return true;

        var now = Environment.TickCount64;
        if (!_csTextChanges.TryGetValue(key, out var seen) || now - seen.FirstTick > 3000)
        {
            _csTextChanges[key] = (now, 1);
        }
        else
        {
            var count = seen.Count + 1;
            _csTextChanges[key] = (seen.FirstTick, count);
            if (count >= 3)
            {
                _csLiveTexts.Add(key);
                _log.Info($"[CS] Text-Schluessel {key} aendert sich staendig ('{text}') - laufende Anzeige, ab jetzt stumm.");
                return true;
            }
        }

        return text.Length > 0 && char.IsDigit(text[0]);
    }

    private bool IsVolatileConfigText(string t)
    {
        if (string.IsNullOrWhiteSpace(t)) return true;
        // FPS-Muster: "60 fps", "144 fps", "60 Bilder/Sek."
        if (t.Contains("fps", StringComparison.OrdinalIgnoreCase)) return true;
        if (t.Contains("Bilder/Sek", StringComparison.OrdinalIgnoreCase)) return true;
        // Reiner Zahlenwert (oft FPS oder Latenz in der Ecke)
        if (int.TryParse(t, out _)) return true;
        // Muster wie "60 / 60"
        if (t.Contains('/') && t.Split('/').All(s => int.TryParse(s.Trim(), out _))) return true;
        return false;
    }

    /// <summary>Scannt alle Text-Nodes in ConfigSystem und sagt echte Änderungen an (gefiltert).</summary>
    private unsafe void ScanConfigSystemTexts(AtkUnitBase* addon)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null) continue;

            if (n->Type == NodeType.Text)
            {
                var t = AtkText.Read((AtkTextNode*)n).Trim();
                if (string.IsNullOrWhiteSpace(t)) continue;
                var hasKey = _configSystemLastTexts.TryGetValue(n->NodeId, out var prev);
                if (hasKey && prev == t) continue;
                _configSystemLastTexts[n->NodeId] = t;
                if (!hasKey) continue; // Ersterscheinung ? nicht ansagen

                // FPS-Filter und bekannte Ignorier-Nodes
                if (n->NodeId != 169 && !IsVolatileConfigText(t) && !IsLiveConfigText(n->NodeId, t))
                    _tolk.SpeakInterrupt(t);
                continue;
            }

            if ((int)n->Type < 1000) continue;
            var comp = ((AtkComponentNode*)n)->Component;
            if (comp == null) continue;
            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                var child = comp->UldManager.NodeList[j];
                if (child == null || child->Type != NodeType.Text) continue;
                var t = AtkText.Read((AtkTextNode*)child).Trim();
                if (string.IsNullOrWhiteSpace(t)) continue;
                var key = n->NodeId * 10000u + child->NodeId;
                var hasKey = _configSystemLastTexts.TryGetValue(key, out var prev);
                if (hasKey && prev == t) continue;
                _configSystemLastTexts[key] = t;
                if (!hasKey) continue;
                if (!IsVolatileConfigText(t) && !IsLiveConfigText(key, t))
                    _tolk.SpeakInterrupt(t);
            }
        }
    }

    // -- ConfigSystem: Fokus-Erkennung + Diagnose --------------------

    // Letzte bekannte Flags pro Option-Node (f�r �nderungs-Erkennung im [CS-OPT]-Logger)
    private readonly Dictionary<uint, ushort> _csOptionFlags = [];

    /// <summary>
    /// Wird jeden PostUpdate-Frame f�r ConfigSystem aufgerufen (statt des generischen Update-Pfads).
    /// Pr�ft Tab-Fokus, sagt Tab-Wechsel an, scannt Wert-�nderungen.
    /// Parallel: [CS-OPT]-Logger meldet Flag-�nderungen an Options-Nodes (Diag2).
    /// </summary>
    private unsafe void AnnounceConfigSystemFocusIfChanged(AtkUnitBase* addon)
    {
        // Diagnose-Dump im Frame nach InputReceived
        if (_dumpOnNextConfigSystemUpdate)
        {
            _dumpOnNextConfigSystemUpdate = false;
            DumpConfigSystemNodes(addon);
        }

        // [CS-NUM] Probe: sucht den Slot im ConfigSystemNumberArray, der beim
        // Seitenwechsel springt (kuenftige saubere Quelle fuer den Tab-Index).
        ProbeConfigSystemNumbers();

        // Tab-Fokus pr�fen
        var (tabIdx, tabLabel) = GetFocusedTabInfo(addon);
        if (tabIdx != _csLastTabIndex || tabLabel != _csLastTabText)
        {
            _csLastTabIndex = tabIdx;
            _csLastTabText  = tabLabel;

            if (!string.IsNullOrEmpty(tabLabel) && _csTabs.Count > 0)
            {
                // Position nur ansagen, wenn wir sie sicher WISSEN (eigener
                // Enter-Dispatch merkt sich den gedrueckten Reiter). Die
                // child-4-Erkennung meldete "Tab 8 von 8" bei Seite 1
                // (Log 2026-07-16 16:32:06) - unbestaetigt nicht sprechen.
                // Wieviele Einstellungen die neue Seite traegt. Ohne diese Zahl
                // meldet sich die Seite nur mit ihrer ersten Ueberschrift, und die
                // heisst im Grafik-Reiter genauso wie die erste Einstellung
                // darunter ("Grafik-Voreinstellungen") - der User konnte daran
                // nicht erkennen, ob ueberhaupt noch etwas kommt (2026-08-18).
                var pageOptions = CountVisibleConfigOptions(addon);
                var pageLabel   = AccessibilityStrings.ConfigPageWithCount(tabLabel, pageOptions);

                if (_csOpenPending)
                {
                    // First readable page after opening: window name + page
                    // in one sentence. The tab position follows queued.
                    _csOpenPending       = false;
                    _csQueueNextTabFocus = true;
                    _log.Info($"[CS] Oeffnen -> Seite '{tabLabel}', {pageOptions} Einstellungen");
                    _tolk.SpeakInterrupt(AccessibilityStrings.ConfigSystemOpened(pageLabel));
                }
                else
                {
                    // The game switches the page on the FIRST confirm but keeps
                    // the cursor on the tab; only a second confirm moves it into
                    // the settings (log 2026-10-10 13:39:47 / 13:40:08 / 13:40:20:
                    // page change, focus still on the tab; 13:40:22 second
                    // confirm -> "Töne visualisieren"). A sighted player sees the
                    // cursor stay on the tab, so say it - but only while the
                    // focus really is on a tab.
                    var onTab = IsConfigTabFocused(addon);
                    if (_csExpectedTabIdx >= 0)
                    {
                        _log.Info($"[CS] Tab-Wechsel -> '{tabLabel}' [{_csExpectedTabIdx + 1}/{_csTabs.Count}] "
                                  + $"(per Enter), {pageOptions} Einstellungen, Fokus auf Reiter={onTab}");
                        pageLabel = AccessibilityStrings.TabPosition(pageLabel, _csExpectedTabIdx + 1, _csTabs.Count);
                        _csLastTabIndex   = _csExpectedTabIdx;
                        _csExpectedTabIdx = -1;
                    }
                    else
                    {
                        _log.Info($"[CS] Tab-Wechsel -> '{tabLabel}' (Index unbestaetigt, child4 lieferte {tabIdx + 1}), "
                                  + $"{pageOptions} Einstellungen, Fokus auf Reiter={onTab}");
                    }
                    _tolk.SpeakInterrupt(onTab
                        ? AccessibilityStrings.ConfigPageConfirmAgain(pageLabel)
                        : pageLabel);
                }
                LogTabMarkerProbe(addon); // [CS-TAB]: welcher Reiter traegt den Aktiv-Marker?
            }

            // Cache zur�cksetzen: neue Texte des Tabs als Ersterscheinung behandeln
            _configSystemLastTexts.Clear();
            _csOptionFlags.Clear();
            _csTextChanges.Clear();
            ResetConfigGlobalFocus();
            // _csLiveTexts NICHT leeren: die Bildfrequenz-Anzeige laeuft auf
            // allen Seiten mit, einmal ueberfuehrt bleibt sie stumm.
            ScanConfigSystemTexts(addon); // Cache bef�llen, nichts ansagen
            LogConfigOptionFlags(addon);  // [CS-OPT] Ausgangszustand protokollieren
            return;
        }

        // Enter auf einem Reiter ohne erkennbaren Seitenwechsel: ehrlich melden
        // statt still bleiben (V4.70 blieb stumm, User drueckte doppelt).
        if (_csExpectedTabIdx >= 0 && Environment.TickCount64 - _csTabActivatedAt > 1500)
        {
            _csExpectedTabIdx = -1;
            _log.Info("[CS] Reiter-Aktivierung ohne erkannten Seitenwechsel (>1,5 s)");
            LogTabMarkerProbe(addon);
            _tolk.SpeakInterrupt(AccessibilityStrings.TabPressedNoPageChange);
        }

        // [CS-OPT] Flags-Änderungen an Option-Nodes erkennen (Diag2)
        LogConfigOptionFlagChanges(addon);

        // 1.5: Textlose Controls über den GLOBALEN Fokus ansagen. Slider,
        // DropDownLists und die Reiter tragen KEINEN Text (Probe [CS-OPT]:
        // Slider/DropDown = ""), der fruehere FindFocusedText suchte zudem nur
        // ein vermeintliches Fokus-BIT an den Nodes - die Tastatur bewegt aber den
        // AtkInputManager.FocusedNode (V4.35-Erkenntnis). Ergebnis war
        // Stille bei Pfeiltasten (User-Log 2026-07-16 15:52: Fokus wanderte
        // zwischen zwei Slidern, Text=''). Labels stehen als eigener
        // Top-Level-Text DIREKT VOR dem Control in der Node-Liste
        // (Dump: "Transparenz" vor Slider id=570, "Größe" vor id=566).
        // Controls MIT Text (CheckBox, RadioButton, Fussleisten-Knoepfe) sagt
        // UpdateGlobalFocus an ([Focus] addon='ConfigSystem' ... "Schalter, aus").
        // Der fruehere flag-basierte Schritt hier (FindFocusedText, 0x100 =
        // HasCollision) fand nur den Fensterrahmen ("SYSTEMKONFIGURATION").
        AnnounceConfigGlobalFocus(addon);
        HandleConfigHelpDwell(addon);

        // 3. Wert-Änderungen in Text-Nodes scannen und ansagen
        ScanConfigSystemTexts(addon);
    }

    // Global-Fokus-Zustand für die Config-Fenster: welcher Fokus-Node zuletzt
    // angesagt wurde, sein Top-Level-Control (gecacht, die Suche ist teuer)
    // und der zuletzt gesprochene Wert (Wert-Änderungen am fokussierten
    // Control - Slider links/rechts, Dropdown-Auswahl - sprechen nur den
    // neuen Wert, nicht die ganze Zeile).
    private nint _csFocusPtr;
    private nint _csFocusAddon;
    private nint _csFocusTop;
    private int _csFocusTopIdx = -1;
    private string _csFocusValue = string.Empty;
    // True while the focused control is a 0..100 slider - its value is spoken as
    // a percentage ("100 %") on focus AND while adjusting. Reset per fresh focus.
    private bool _csFocusPercent;
    private string _csFocusLabel = string.Empty;
    private bool _csFocusSystemVolume;

    private void ResetConfigGlobalFocus()
    {
        _csFocusPtr = _csFocusAddon = _csFocusTop = 0;
        _csFocusTopIdx = -1;
        _csFocusValue = _csFocusLabel = string.Empty;
        _csFocusPercent = _csFocusSystemVolume = false;
    }

    /// <summary>
    /// Announces text-less config controls (sliders, drop-downs, category
    /// tabs) via the global keyboard focus. Speaks "{label}, {type}, {value}"
    /// on focus change and just the new value while the focus stays put.
    /// Controls WITH text (checkboxes, radio buttons, footer buttons) keep
    /// being announced by the generic focus reader - this handler stays
    /// silent for them to avoid double speech.
    /// V4.69: ownership is found by SEARCHING the addon's top-level
    /// components for the focused node - the ParentNode chain of
    /// component-internal nodes does NOT reliably reach the addon root
    /// (V4.68 climbed it and never matched; log 2026-07-16 16:14).
    /// </summary>
    private unsafe void AnnounceConfigGlobalFocus(AtkUnitBase* addon)
    {
        if (IsSystemVolumeEditing) return;
        var stage = AtkStage.Instance();
        if (stage == null || stage->AtkInputManager == null) { ResetConfigGlobalFocus(); return; }
        var focus = stage->AtkInputManager->FocusedNode;
        if (focus == null) { ResetConfigGlobalFocus(); return; }

        // Re-resolve ownership every time. The game can reuse a focus address
        // after a tab/window change; cached pointers then name the old slider.
        var owner = FindTopLevelOwner(addon, focus, out var ownerIdx);
        if (owner == null || !IsEffectivelyVisible(owner)) { ResetConfigGlobalFocus(); return; }
        var isVolume = TrySystemVolumeLabel(addon, owner, out var volumeLabel);

        AtkResNode* top;
        if ((nint)focus == _csFocusPtr && (nint)addon == _csFocusAddon && (nint)owner == _csFocusTop
            && (!isVolume || volumeLabel == _csFocusLabel))
        {
            // Focus unchanged: reuse the cached control, only track its value.
            if (_csFocusTop == 0) return;
            top = (AtkResNode*)_csFocusTop;
            var newValue = ReadFocusedControlValue(top, focus);
            if (newValue.Length > 0 && newValue != _csFocusValue)
            {
                _csFocusValue = newValue;
                _log.Info($"[CS] Wert-Änderung: '{newValue}'");
                _tolk.SpeakInterrupt(_csFocusSystemVolume
                    ? AccessibilityStrings.SliderPercent(_csFocusLabel, newValue)
                    : FormatSliderSpeech(newValue, _csFocusPercent));
            }
            return;
        }

        // Fresh focus: find the top-level component that CONTAINS the node.
        _csFocusPtr = (nint)focus;
        _csFocusAddon = (nint)addon;
        _csFocusTop = (nint)owner;
        _csFocusTopIdx = ownerIdx;
        _csFocusPercent = false; // only 0..100 sliders set this true below
        _csFocusSystemVolume = false;
        _csFocusLabel = string.Empty;
        if (owner == null)
        {
            _log.Info($"[CS] Fokus (global): Node 0x{(nint)focus:X} gehört keinem Top-Level-Control");
            return;
        }
        top = owner;
        if ((int)top->Type < 1000) return; // bare node (no component), nothing to describe

        var comp = ((AtkComponentNode*)top)->Component;
        if (comp == null) return;
        string desc;
        switch (comp->GetComponentType())
        {
            case ComponentType.Slider:
            {
                // AtkComponentSlider.Value/MinValue/MaxValue (ilspycmd-verified 2026-07-16)
                var slider = (AtkComponentSlider*)comp;
                // Volume/config sliders run 0..100 -> read the value as a
                // percentage ("100 %"). _csFocusValue stays the RAW number so the
                // value-change branch above still detects changes reliably.
                _csFocusPercent = slider->MinValue == 0 && slider->MaxValue == 100;
                _csFocusValue = slider->Value.ToString();
                var sliderLabel = ConfigControlLabel(addon, top, _csFocusTopIdx, forwardFirst: false, allowRight: true);
                // Percentage sliders (volumes) get the SHORT form "label, value %"
                // so it finishes speaking before the user moves on; other sliders
                // keep the full form with their real min/max range.
                desc = _csFocusPercent
                    ? AccessibilityStrings.SliderPercent(sliderLabel, _csFocusValue)
                    : AccessibilityStrings.SliderDesc(sliderLabel, _csFocusValue,
                        slider->MinValue, slider->MaxValue);
                // Ends named under the slider ("Bei Kamera" / "Bei Charakter")
                // are the only explanation the game shows for such a setting.
                var (minEnd, maxEnd) = SliderEndLabels(addon, top);
                if (minEnd.Length > 0)
                    desc = AccessibilityStrings.SliderWithEnds(desc.TrimEnd('.'), minEnd, maxEnd);
                break;
            }
            case ComponentType.DropDownList:
            {
                var isUiSkin = top->NodeId == UiSkinDropDownId;
                var ddLabel  = isUiSkin
                    ? ReadConfigTextById(addon, UiSkinHeadingId)
                    : ConfigControlLabel(addon, top, _csFocusTopIdx, forwardFirst: false, allowRight: true);
                var dropdown = DescribeDropDown((AtkComponentDropDownList*)comp, focus, ddLabel);
                // Farbschema: the scheme's own one-line description sits on the
                // preview picture; it belongs to the closed list, not to every
                // option (it does not follow the browsed row - log 2026-10-10
                // 21:50:25-34, the text scanner reported no change).
                if (isUiSkin && dropdown.Text.Length > 0 && FindDropDownFocusRow((AtkComponentDropDownList*)comp, focus) < 0)
                {
                    var scheme = ReadConfigTextById(addon, UiSkinSchemeTextId);
                    if (scheme.Length > 0) dropdown = ($"{dropdown.Text} {scheme}", dropdown.Value);
                }
                if (dropdown.Text.Length == 0)
                {
                    // Seit der Doppelansage-Fix greift, ist dieser Zweig die
                    // EINZIGE Stelle, an der ein Aufklappfeld stumm bleibt - der
                    // allgemeine Leser springt dafuer nicht mehr ein. Also ins Log,
                    // sonst ist die Stille spaeter nicht zuzuordnen.
                    _log.Info($"[CS] Aufklappfeld id={top->NodeId} ohne lesbaren Wert - stumm.");
                    return;
                }
                _csFocusValue = dropdown.Value;
                desc = dropdown.Text;
                // A closed drop-down can show an EMPTY field: "Voreinstellungen"
                // in the display tab holds one row with no text, and its own
                // display text is empty too ([DD-PROBE] 2026-10-10 13:47:54:
                // Sel=0 Len=1, every text node ''). Say "leer" instead of a
                // bare period. It was also greyed out (F=0x2113, Enabled 0x20
                // cleared) - the same cue the switches already give.
                if (dropdown.Value.Length == 0)
                    desc = AccessibilityStrings.DropdownDesc(ddLabel, AccessibilityStrings.InputEmpty);
                if (((ushort)top->NodeFlags & (ushort)NodeFlags.Enabled) == 0)
                    desc = $"{desc.TrimEnd('.')}, {AccessibilityStrings.StateDisabled}.";
                break;
            }
            case ComponentType.DragDrop when top->NodeId is >= 7 and <= 14 && _csTabs.Count > 0:
            {
                // Category tab focused (icon-only): its name is the tooltip the
                // game binds to it ([ConfigProbe] tip='Sound'/'Grafik', log
                // 2026-10-10), plus the position. The page heading is announced
                // by the tab-CHANGE detector once the tab is activated. No
                // tooltip known -> position only, never a guessed name.
                var idx  = _csTabs.FindIndex(t => t.NodeId == top->NodeId);
                var name = _tooltips.TryGetTooltipDeep(focus) ?? _tooltips.TryGetTooltip(top);
                _csFocusValue = string.Empty;
                desc = string.IsNullOrEmpty(name)
                    ? AccessibilityStrings.TabPositionOnly(idx + 1, _csTabs.Count)
                    : AccessibilityStrings.TabNamePosition(name, idx + 1, _csTabs.Count);
                break;
            }
            default:
                return; // has text (generic reader speaks it) or unknown - stay silent
        }

        // First tab position right after the opening sentence: queue behind
        // it (Log 2026-10-10 12:52:19: it came 14 ms later and cut it off).
        // Any other focus first ends the queueing - it is a new step.
        var queue = _csQueueNextTabFocus && comp->GetComponentType() == ComponentType.DragDrop;
        _csQueueNextTabFocus = false;
        _log.Info($"[CS] Fokus (global): {desc}{(queue ? " (angehaengt an Oeffnen)" : string.Empty)}");
        if (queue) _tolk.Speak(desc);
        else       _tolk.SpeakInterrupt(desc);
    }

    /// <summary>True while the game's keyboard focus sits on one of the eight
    /// category tabs (DragDrop components, node ids 7-14).</summary>
    private static unsafe bool IsConfigTabFocused(AtkUnitBase* addon)
    {
        var stage = AtkStage.Instance();
        if (stage == null || stage->AtkInputManager == null) return false;
        var focus = stage->AtkInputManager->FocusedNode;
        if (focus == null) return false;
        var top = FindTopLevelOwner(addon, focus, out _);
        if (top == null || (int)top->Type < 1000 || top->NodeId is < 7 or > 14) return false;
        var comp = ((AtkComponentNode*)top)->Component;
        return comp != null && comp->GetComponentType() == ComponentType.DragDrop;
    }

    // Tab Farbschema (dump 2026-10-10 21:35): heading "Farbschema wählen"
    // (Text 497 @697,330), preview picture (Image 501) carrying the caption
    // "Vorschau" (Text 500) and the scheme description "Kühl und klassisch."
    // (Text 499), the drop-down (502 @717,544) and under it the explanation
    // "Diese Funktion ändert das Farbschema der UI-Fenster ..." (Text 505
    // @717,576 512x120). The geometric label search took the picture caption
    // "Vorschau" as the list's name (log 2026-10-10 21:45:29), and both texts
    // were never read. ULD node ids are fixed per window layout, the same way
    // the category tabs 7-14 are addressed.
    private const uint UiSkinHeadingId    = 497;
    private const uint UiSkinSchemeTextId = 499;
    private const uint UiSkinDropDownId   = 502;
    private const uint UiSkinHelpTextId   = 505;

    // Dwell for the Farbschema explanation: which control the clock is timing,
    // since when, and whether the text was already queued for this dwell.
    private nint _csHelpDwellTop;
    private long _csHelpTick;
    private bool _csHelpSpoken;

    /// <summary>Visible text of a top-level ConfigSystem text node, cleaned and
    /// trimmed; "" when the node is missing, hidden or not a text.</summary>
    private static unsafe string ReadConfigTextById(AtkUnitBase* addon, uint nodeId)
    {
        var n = addon->GetNodeById(nodeId);
        if (n == null || n->Type != NodeType.Text || !IsEffectivelyVisible(n)) return string.Empty;
        return AtkText.ReadClean((AtkTextNode*)n).Trim();
    }

    /// <summary>
    /// Speaks the Farbschema explanation (Text 505) once the focus has stayed on
    /// the CLOSED colour-scheme list for <see cref="ActionDescDwellSeconds"/> -
    /// the same dwell as attribute and duty-finder help, so stepping past stays
    /// quick. Runs every ConfigSystem frame; any other focus resets the clock.
    /// </summary>
    private unsafe void HandleConfigHelpDwell(AtkUnitBase* addon)
    {
        var stage = AtkStage.Instance();
        var focus = stage != null && stage->AtkInputManager != null ? stage->AtkInputManager->FocusedNode : null;
        var top   = (AtkResNode*)_csFocusTop;
        var onList = focus != null && (nint)focus == _csFocusPtr && top != null
                     && top->NodeId == UiSkinDropDownId && (int)top->Type >= 1000
                     && ((AtkComponentNode*)top)->Component != null
                     && FindDropDownFocusRow((AtkComponentDropDownList*)((AtkComponentNode*)top)->Component, focus) < 0;
        if (!onList)
        {
            _csHelpDwellTop = 0;
            return;
        }

        if (_csHelpDwellTop != _csFocusTop)
        {
            _csHelpDwellTop = _csFocusTop;
            _csHelpTick     = System.Diagnostics.Stopwatch.GetTimestamp();
            _csHelpSpoken   = false;
            return;
        }

        if (_csHelpSpoken) return;
        var elapsed = (double)(System.Diagnostics.Stopwatch.GetTimestamp() - _csHelpTick)
                      / System.Diagnostics.Stopwatch.Frequency;
        if (elapsed < ActionDescDwellSeconds) return;

        _csHelpSpoken = true; // one-shot per dwell, even when there is no text
        var help = FlattenDescription(ReadConfigTextById(addon, UiSkinHelpTextId));
        if (help.Length == 0)
        {
            _log.Info($"[CS] Farbschema: Erklaerungstext id={UiSkinHelpTextId} leer oder unsichtbar.");
            return;
        }
        _log.Info($"[CS] Farbschema-Erklaerung: '{help}'");
        _tolk.Speak(AccessibilityStrings.SettingHelp(help));
    }

    /// <summary>Speech form of a config control value: percentage sliders (0..100)
    /// read as "100 %"; dropdown selections and non-percentage sliders unchanged.</summary>
    private static string FormatSliderSpeech(string value, bool percent) =>
        percent ? $"{value} %" : value;

    /// <summary>
    /// Value of the focused control. Same as <see cref="ReadConfigControlValue"/>
    /// except for an OPEN drop-down, where the focused option is the value - the
    /// stored selection would differ from it on every row and make the
    /// value-change branch announce the old setting after each step.
    /// </summary>
    private unsafe string ReadFocusedControlValue(AtkResNode* top, AtkResNode* focus)
    {
        if ((int)top->Type >= 1000)
        {
            var comp = ((AtkComponentNode*)top)->Component;
            if (comp != null && comp->GetComponentType() == ComponentType.DropDownList)
            {
                var dd  = (AtkComponentDropDownList*)comp;
                var row = FindDropDownFocusRow(dd, focus);
                if (row >= 0) return ReadListItemText(dd->List, row);
            }
        }
        return ReadConfigControlValue(top);
    }

    /// <summary>Current value of a config control as speech: slider number or
    /// drop-down selection; "" for types without a trackable value.</summary>
    private unsafe string ReadConfigControlValue(AtkResNode* top)
    {
        if ((int)top->Type < 1000) return string.Empty;
        var comp = ((AtkComponentNode*)top)->Component;
        if (comp == null) return string.Empty;
        switch (comp->GetComponentType())
        {
            case ComponentType.Slider:
                return ((AtkComponentSlider*)comp)->Value.ToString();
            case ComponentType.DropDownList:
            {
                var dd = (AtkComponentDropDownList*)comp;
                return dd->List != null
                    ? ReadListItemText(dd->List, Math.Max(0, dd->List->SelectedItemIndex))
                    : string.Empty;
            }
            default:
                return string.Empty;
        }
    }

    /// <summary>
    /// The addon's top-level node that is or contains <paramref name="focus"/>.
    /// Component contents are searched recursively (a drop-down's focus sits
    /// on a collision node inside its embedded checkbox component).
    /// </summary>
    private static unsafe AtkResNode* FindTopLevelOwner(AtkUnitBase* addon, AtkResNode* focus, out int index)
    {
        var count = addon->UldManager.NodeListCount;
        for (var i = 0; i < count; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null) continue;
            if (n == focus)
            {
                index = i;
                return n;
            }
            if ((int)n->Type < 1000) continue;
            var comp = ((AtkComponentNode*)n)->Component;
            if (comp != null && ComponentContainsNode(comp, focus, 0))
            {
                index = i;
                return n;
            }
        }
        index = -1;
        return null;
    }

    /// <summary>
    /// Speech for a drop-down, shared by both configuration readers.
    /// <para>
    /// While the list is OPEN the focus sits on one of its options, and THAT is
    /// what has to be spoken. Reading the stored value in that state said the
    /// same sentence for every option: in the target settings the cursor
    /// alternated between the two rows while "Art des automatischen Anvisierens,
    /// Auswahlliste, Direkte Sichtlinie" was announced each time (log 2026-08-12,
    /// 21:38:02 to 21:38:07). The stored value does NOT move while browsing (same
    /// log), so it stays usable as the "ausgewählt" marker.
    /// </para>
    /// </summary>
    /// <returns>Spoken line and the value to track; both "" when unreadable.</returns>
    private unsafe (string Text, string Value) DescribeDropDown(
        AtkComponentDropDownList* dd, AtkResNode* focus, string label)
    {
        var row = FindDropDownFocusRow(dd, focus);
        if (row >= 0)
        {
            var option = ReadListItemText(dd->List, row);
            if (option.Length == 0) return (string.Empty, string.Empty);
            return (AccessibilityStrings.DropdownOption(
                        option, row + 1, GetListEntryCount(dd->List),
                        row == dd->List->SelectedItemIndex),
                    option);
        }

        // Closed (or focus on the drop-down itself): AtkComponentDropDownList.List
        // (ilspycmd-verified); its SelectedItemIndex marks the chosen entry.
        var value = dd->List != null
            ? ReadListItemText(dd->List, Math.Max(0, dd->List->SelectedItemIndex))
            : string.Empty;
        return (AccessibilityStrings.DropdownDesc(label, value), value);
    }

    /// <summary>
    /// Row of an OPENED drop-down the focused node sits in, or -1 when the focus
    /// is on the drop-down itself instead of one of its options. Told apart by
    /// ownership, not by an index field: while the list is closed the focus rests
    /// on the drop-down's embedded checkbox, while it is open it rests on a
    /// collision node inside one item renderer (dump + log 2026-08-12).
    /// </summary>
    private static unsafe int FindDropDownFocusRow(AtkComponentDropDownList* dd, AtkResNode* focus)
    {
        var list = dd->List;
        if (list == null) return -1;

        var slots = Math.Min(list->AllocatedItemRendererListLength, 64);
        for (var i = 0; i < slots; i++)
        {
            var renderer = list->ItemRendererList[i].AtkComponentListItemRenderer;
            if (renderer == null) continue;
            if (ComponentContainsNode((AtkComponentBase*)renderer, focus, 0)) return i;
        }
        return -1;
    }

    private static unsafe bool ComponentContainsNode(AtkComponentBase* comp, AtkResNode* needle, int depth)
    {
        if (depth > 3) return false;
        for (var j = 0; j < comp->UldManager.NodeListCount; j++)
        {
            var c = comp->UldManager.NodeList[j];
            if (c == null) continue;
            if (c == needle) return true;
            if ((int)c->Type < 1000) continue;
            var inner = ((AtkComponentNode*)c)->Component;
            if (inner != null && ComponentContainsNode(inner, needle, depth + 1)) return true;
        }
        return false;
    }

    /// <summary>
    /// Label of a text-less configuration control (slider, drop-down, option
    /// row), chosen by SCREEN GEOMETRY: the nearest visible text that shares the
    /// control's row and starts to its LEFT, otherwise the nearest one in the row
    /// that starts behind its RIGHT edge, otherwise the nearest text directly
    /// ABOVE it. That is the same thing a sighted player reads, and it does not
    /// depend on the order the window happens to be authored in.
    ///
    /// WHY the right side: ConfigSystem places slider names BEHIND the slider.
    /// Dump 2026-10-10 21:35, tab Sound: slider id 113 @715 (220 wide), mute
    /// checkbox id 114 @933, name "Hauptlautstärke" id 115 @961 - the same for
    /// all seven volume rows, "Eigene"/"Gruppenmitglieder"/"Andere" and
    /// "Systemtöne über Lautsprecher"; tab Barrierefreiheit the same for
    /// "Größe", "Transparenz" and "Stärke" (sliders @735, names @961). With only
    /// left and above, every volume slider was called by its block heading
    /// "Lautstärkeeinstellungen" (log 2026-10-10 21:30:32-21:30:39). Left still
    /// wins, so rows with a name in front keep it. The right side is opt-in
    /// (<paramref name="allowRight"/>, set by <see cref="ConfigControlLabel"/>):
    /// for the duty-finder and search windows no dump shows where their names
    /// sit, so they keep left/above.
    ///
    /// WHY the node-list rules had to go: the list is ordered by descending node
    /// id, not by layout, and the direction therefore differs per panel. Log
    /// 2026-08-18 13:30:55 announced "Schattenkaskadierung, Auswahlliste,
    /// Mittel: 1024 Pixel", but the dump of the same second has the drop-down at
    /// NodeList[225] between "Schattenkaskadierung" (id 377, index 222) and its
    /// REAL label "Schattenauflösung" (id 373, index 226) - the backward scan was
    /// one setting off, so the player changes the wrong line without noticing.
    /// Three more pairs in that tab shift the same way ("* Erfordert Neustart"
    /// for Texturauflösung, "Lebendige Körperdarstellung" for Anisotropischer
    /// Filter, "Blendeffekte (Glare)" for Raumtiefe betonen), while the
    /// accessibility tab was accidentally correct (label at index 18, slider at
    /// 19) - which is exactly why the bug survived so long.
    ///
    /// ScreenX/ScreenY are the engine's laid-out coordinates (AtkResNode offsets
    /// 112/116, ilspycmd-verified against FFXIVClientStructs 2026-08-18), so no
    /// parent chain has to be walked. Width/Height are local units and get the
    /// window's Scale applied before they are compared to screen distances.
    /// Returns "" when neither pass finds anything, so the caller can fall back.
    /// </summary>
    private unsafe string ConfigLabelByGeometry(AtkUnitBase* addon, AtkResNode* control, out ConfigLabelSource how,
                                                bool allowRight = false)
    {
        how = ConfigLabelSource.None;
        if (addon == null || control == null) return string.Empty;

        var scale   = addon->Scale > 0f ? addon->Scale : 1f;
        var cLeft   = control->ScreenX;
        var cWidth  = control->Width  * scale;
        var cHeight = control->Height * scale;
        var cMidY   = control->ScreenY + cHeight / 2f;

        var bestRow    = string.Empty;
        var bestRowX   = float.MinValue;
        var bestAbove  = string.Empty;
        var bestAboveY = float.MinValue;
        var bestRight  = string.Empty;
        var bestRightX = float.MaxValue;

        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            // EFFEKTIVE Sichtbarkeit, nicht die eigene: eine versteckte
            // Konfigurationsseite loescht das Flag nur an ihrem Container, ihre
            // Texte bleiben "sichtbar" (dump 2026-08-18: Farbschema-Text id 505
            // traegt V, waehrend der Grafik-Reiter offen ist). Ohne diese Zeile
            // koennte eine Beschriftung aus einem gar nicht sichtbaren Reiter
            // gewinnen, weil sie zufaellig an derselben Bildschirmstelle liegt.
            if (n == null || !IsEffectivelyVisible(n)) continue;
            var t = ReadPanelLabelText(n);
            if (t.Length == 0) continue;

            var nLeft   = n->ScreenX;
            var nWidth  = n->Width  * scale;
            var nHeight = n->Height * scale;
            var nMidY   = n->ScreenY + nHeight / 2f;

            // Same row = the two boxes overlap vertically. Half of the taller box
            // is the tolerance, so the rule carries its own measure instead of a
            // pixel constant that would break at another UI scale.
            if (Math.Abs(nMidY - cMidY) <= Math.Max(cHeight, nHeight) / 2f)
            {
                if (nLeft < cLeft && nLeft > bestRowX) { bestRowX = nLeft; bestRow = t; }
                else if (nLeft >= cLeft + cWidth && nLeft < bestRightX) { bestRightX = nLeft; bestRight = t; }
                continue;
            }

            // Heading above: horizontally overlapping and the closest one up.
            if (nMidY < cMidY && nLeft < cLeft + cWidth && nLeft + nWidth > cLeft && nMidY > bestAboveY)
            {
                bestAboveY = nMidY;
                bestAbove  = t;
            }
        }

        if (bestRow.Length > 0)   { how = ConfigLabelSource.RowLeft;      return bestRow; }
        if (allowRight && bestRight.Length > 0) { how = ConfigLabelSource.RowRight;     return bestRight; }
        if (bestAbove.Length > 0) { how = ConfigLabelSource.HeadingAbove; return bestAbove; }
        return string.Empty;
    }

    /// <summary>Where <see cref="ConfigLabelByGeometry"/> took a label from. The
    /// caller needs the difference: a name to the LEFT of the control belongs to
    /// that control, a heading ABOVE it belongs to a whole block and may not be
    /// glued onto a single option.</summary>
    private enum ConfigLabelSource
    {
        None,
        RowLeft,
        RowRight,
        HeadingAbove,
    }

    /// <summary>
    /// Label of a configuration control: geometry first (see
    /// <see cref="ConfigLabelByGeometry"/>), node-list order only as a fallback
    /// for windows where no text sits left of or above the control.
    /// <paramref name="forwardFirst"/> picks the fallback direction that window
    /// family was measured with. <paramref name="allowRight"/> also accepts a
    /// name behind the control - measured for ConfigSystem only (dump 2026-10-10),
    /// the character-configuration panels are not measured and keep left/above.
    /// </summary>
    private unsafe string ConfigControlLabel(AtkUnitBase* addon, AtkResNode* control, int topIdx, bool forwardFirst,
                                             bool allowRight = false)
    {
        var geo = ConfigLabelByGeometry(addon, control, out var how, allowRight);
        if (geo.Length > 0)
        {
#if DEBUG
            _log.Info($"[CS-Label] '{geo}' (Quelle {how}) fuer id={control->NodeId} "
                      + $"@{control->ScreenX:0},{control->ScreenY:0} {control->Width}x{control->Height}");
#endif
            return geo;
        }

        // Logged unconditionally: if this ever fires in a real window, the
        // fallback is announcing a name nobody verified - that has to be visible
        // in the log instead of sounding correct.
        _log.Info($"[CS-Label] Geometrie ohne Treffer fuer id={control->NodeId} "
                  + $"@{control->ScreenX:0},{control->ScreenY:0} - Listenreihenfolge als Rueckfall.");
        return forwardFirst ? NearestPanelLabel(addon, topIdx) : NearestPrecedingLabel(addon, topIdx);
    }

    /// <summary>
    /// Names of a slider's two ends when the window prints them directly under
    /// it, left end first; both "" otherwise. Measured in ConfigSystem, tab
    /// Sound (dump 2026-10-10 21:35): slider "Simulierung der Geräuschquelle"
    /// id 107 @715,526 220x16, below it "Bei Kamera" id 108 @715,542 and
    /// "Bei Charakter" id 109 @843,542. A sighted player reads the setting's
    /// meaning from exactly these two words.
    ///
    /// Taken only when EXACTLY two visible texts start in the band of one slider
    /// height below the slider and inside its horizontal span - the names of
    /// the neighbouring rows sit behind the slider (@961, see
    /// <see cref="ConfigLabelByGeometry"/>) and never qualify, and anything
    /// else than a pair is not a pair of ends.
    /// </summary>
    private unsafe (string Min, string Max) SliderEndLabels(AtkUnitBase* addon, AtkResNode* slider)
    {
        var scale   = addon->Scale > 0f ? addon->Scale : 1f;
        var cLeft   = slider->ScreenX;
        var cRight  = cLeft + slider->Width * scale;
        var cHeight = slider->Height * scale;
        var cBottom = slider->ScreenY + cHeight;
        var cMidY   = slider->ScreenY + cHeight / 2f;

        var found = new List<(float X, string Text)>();
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || !IsEffectivelyVisible(n)) continue;
            var t = ReadPanelLabelText(n);
            if (t.Length == 0) continue;
            if (n->ScreenY < cMidY || n->ScreenY > cBottom + cHeight) continue;
            if (n->ScreenX < cLeft || n->ScreenX >= cRight) continue;
            found.Add((n->ScreenX, t));
        }
        if (found.Count != 2) return (string.Empty, string.Empty);
        found.Sort((a, b) => a.X.CompareTo(b.X));
#if DEBUG
        _log.Info($"[CS-Label] Endpunkte fuer id={slider->NodeId}: '{found[0].Text}' / '{found[1].Text}'");
#endif
        return (found[0].Text, found[1].Text);
    }

    /// <summary>
    /// Fallback only (see <see cref="ConfigControlLabel"/>): the nearest visible
    /// top-level text node BEFORE the control in the addon's node list. Volatile
    /// texts (fps counter) are skipped.
    /// </summary>
    private unsafe string NearestPrecedingLabel(AtkUnitBase* addon, int topIdx)
    {
        for (var i = topIdx - 1; i >= 0; i--)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || !n->IsVisible() || n->Type != NodeType.Text) continue;
            var t = AtkText.Read((AtkTextNode*)n).Trim();
            if (t.Length > 1 && !IsVolatileConfigText(t)) return t;
        }
        return AccessibilityStrings.NoLabel;
    }

    /// <summary>
    /// Anzahl der Bedienelemente auf der GERADE SICHTBAREN Konfigurationsseite:
    /// Ankreuzfeld, Auswahlknopf, Regler, Aufklappfeld, Zahlenfeld. Zaehlt ueber
    /// die EFFEKTIVE Sichtbarkeit, sonst kaeme die Summe aller acht Seiten heraus
    /// (versteckte Seiten behalten das Flag ihrer Kinder).
    /// </summary>
    private unsafe int CountVisibleConfigOptions(AtkUnitBase* addon)
    {
        var count = 0;
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || (int)n->Type < 1000 || !IsEffectivelyVisible(n)) continue;
            var comp = ((AtkComponentNode*)n)->Component;
            if (comp == null) continue;
            switch (comp->GetComponentType())
            {
                case ComponentType.CheckBox:
                case ComponentType.RadioButton:
                case ComponentType.Slider:
                case ComponentType.DropDownList:
                case ComponentType.NumericInput:
                    count++;
                    break;
            }
        }
        return count;
    }

    /// <summary>
    /// Loggt alle CheckBox/RadioButton/Slider/DropDown-Nodes einmalig mit ihren Flags.
    /// Aufruf: beim Tab-Wechsel (initialer Snapshot).
    /// </summary>
    private unsafe void LogConfigOptionFlags(AtkUnitBase* addon)
    {
        _csOptionFlags.Clear();
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || !n->IsVisible() || (int)n->Type < 1000) continue;
            var comp = ((AtkComponentNode*)n)->Component;
            if (comp == null) continue;
            var ct = (int)comp->GetComponentType();
            // Nur Option-Typen: CheckBox(3), RadioButton(4), Slider(6), DropDownList(10), NumericInput(8)
            if (ct != 3 && ct != 4 && ct != 6 && ct != 8 && ct != 10) continue;
            var nf = (ushort)n->NodeFlags;
            _csOptionFlags[n->NodeId] = nf;
            var label = GetTextFromNodeTree(n, 0);
            if (label.Length > 40) label = label[..40] + "�";
            _log.Info($"[CS-OPT] Init id={n->NodeId} CT={comp->GetComponentType()}({ct}) F=0x{nf:X4} \"{label}\"");
        }
    }

    /// <summary>
    /// Vergleicht Flags aller Option-Nodes mit dem letzten Snapshot.
    /// �ndert sich ein Flag, wird der Node mit [CS-OPT]-Pr�fix geloggt.
    /// </summary>
    private unsafe void LogConfigOptionFlagChanges(AtkUnitBase* addon)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || !n->IsVisible() || (int)n->Type < 1000) continue;
            var comp = ((AtkComponentNode*)n)->Component;
            if (comp == null) continue;
            var ct = (int)comp->GetComponentType();
            if (ct != 3 && ct != 4 && ct != 6 && ct != 8 && ct != 10) continue;
            var nf = (ushort)n->NodeFlags;
            if (_csOptionFlags.TryGetValue(n->NodeId, out var prev) && prev == nf) continue;
            _csOptionFlags[n->NodeId] = nf;
            var label = GetTextFromNodeTree(n, 0);
            if (label.Length > 40) label = label[..40] + "�";
            _log.Info($"[CS-OPT] Change id={n->NodeId} CT={comp->GetComponentType()}({ct}) F=0x{nf:X4} \"{label}\"");
        }
    }

    /// <summary>Sucht alle DragDrop(17)-Komponenten in ConfigSystem und f�llt _csTabs (r�ckw�rts = visuell links?rechts).</summary>
    private unsafe void ReadConfigSystemTabs(AtkUnitBase* addon)
    {
        for (var i = addon->UldManager.NodeListCount - 1; i >= 0; i--)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || !n->IsVisible() || (int)n->Type < 1000) continue;
            var comp = ((AtkComponentNode*)n)->Component;
            if (comp == null) continue;
            // ConfigSystem-Tabs sind CT=DragDrop(17), NICHT CT=Tab(22) � verifiziert via Dump
            if (comp->GetComponentType() != ComponentType.DragDrop) continue;
            // NodeIds 7�14 = Kategorie-Icons; feste NodeId-Range als Sanity-Check
            if (n->NodeId < 7 || n->NodeId > 14) continue;

            _csTabs.Add((n->NodeId, string.Empty)); // Label wird dynamisch aus Abschnitts�berschrift gelesen
        }
        _log.Info($"[CS] Tabs gefunden: {_csTabs.Count} (NodeIds: {string.Join(", ", _csTabs.Select(t => t.NodeId))})");
    }

    /// <summary>
    /// Ermittelt den fokussierten Tab (Index in _csTabs + dynamisches Label).
    /// Tab-Typ ist DragDrop(17), NodeIds 7�14 � verifiziert via Dump.
    /// Label kommt NICHT aus dem DragDrop-Node selbst (Icon, kein Text), sondern
    /// dynamisch aus der ersten sichtbaren Abschnitts�berschrift (T=3) der aktiven Seite.
    ///
    /// Strategie 1: child NodeId==4 (T=8 Collision, F=0x2FB3) IsVisible-Wechsel (wie TitleMenu � bew�hrt).
    /// Strategie 2: HasFocusBit (0x100) auf DragDrop-Node.
    /// Strategie 3 (Diag2-Fallback): Kind mit h�chsten Flags als "aktiv" annehmen + [CS-OPT]-Log.
    /// Fallback: letzter bekannter Wert.
    /// </summary>
    private unsafe (int Index, string Label) GetFocusedTabInfo(AtkUnitBase* addon)
    {
        if (_csTabs.Count == 0) return (_csLastTabIndex, _csLastTabText);

        // Strategie 1: child NodeId==4 IsVisible (DragDrop-Variante, wie TitleMenu-Muster)
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || !n->IsVisible() || (int)n->Type < 1000) continue;
            var comp = ((AtkComponentNode*)n)->Component;
            if (comp == null || comp->GetComponentType() != ComponentType.DragDrop) continue;
            if (n->NodeId < 7 || n->NodeId > 14) continue;

            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                var child = comp->UldManager.NodeList[j];
                // EFFEKTIV sichtbar (Eltern-Kette): das eigene Flag allein traf
                // auf alle Reiter zu -> Strategie lieferte immer den LETZTEN
                // ("Tab 8 von 8" bei Seite 1, Log 2026-07-16 16:32:06).
                if (child == null || child->NodeId != 4 || !IsEffectivelyVisible(child)) continue;
                var idx   = _csTabs.FindIndex(t => t.NodeId == n->NodeId);
                var label = GetConfigSectionHeading(addon);
                // Kein Log hier: laeuft jeden Frame (flutete das Log 2026-07-11,
                // tausende identische Zeilen); der Aufrufer loggt Tab-WECHSEL.
                return (idx >= 0 ? idx : 0, label);
            }
        }

        // Strategie 2: HasFocusBit (0x100) auf DragDrop-Node
        const ushort HasFocusBit = 0x100;
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || !n->IsVisible() || (int)n->Type < 1000) continue;
            var comp = ((AtkComponentNode*)n)->Component;
            if (comp == null || comp->GetComponentType() != ComponentType.DragDrop) continue;
            if (n->NodeId < 7 || n->NodeId > 14) continue;
            if (((ushort)n->NodeFlags & HasFocusBit) == 0) continue;

            var idx   = _csTabs.FindIndex(t => t.NodeId == n->NodeId);
            var label = GetConfigSectionHeading(addon);
            // Kein Log (jeden Frame) - Aufrufer loggt Tab-Wechsel
            return (idx >= 0 ? idx : 0, label);
        }

        // Diag2-Fallback: alle DragDrop-Nodes loggen (kl�rt: welches Flag wechselt bei Navigation)
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || !n->IsVisible() || (int)n->Type < 1000) continue;
            var comp = ((AtkComponentNode*)n)->Component;
            if (comp == null || comp->GetComponentType() != ComponentType.DragDrop) continue;
            if (n->NodeId < 7 || n->NodeId > 14) continue;
            var nf = (ushort)n->NodeFlags;
            var childInfo = new System.Text.StringBuilder();
            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                var child = comp->UldManager.NodeList[j];
                if (child == null) continue;
                childInfo.Append($" ch{child->NodeId}(F=0x{(ushort)child->NodeFlags:X4},v={child->IsVisible()})");
            }
            _log.Info($"[CS-OPT] DragDrop NodeId={n->NodeId} F=0x{nf:X4}{childInfo}");
        }

        return (_csLastTabIndex, _csLastTabText);
    }

    /// <summary>
    /// Liest den Namen des aktiven Tabs dynamisch aus der ersten sichtbaren Abschnitts�berschrift.
    /// Kriterien: T=3 (Text), sichtbar (IsVisible), Flags-Bit 0x10 (Collision/Aktiv), L�nge > 3.
    /// Sprachneutral: funktioniert f�r DE, EN und alle anderen Sprachen.
    /// </summary>
    private unsafe string GetConfigSectionHeading(AtkUnitBase* addon)
    {
        for (var i = addon->UldManager.NodeListCount - 1; i >= 0; i--)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || n->Type != NodeType.Text) continue;
            // EFFEKTIVE Sichtbarkeit (Eltern-Kette): versteckte Seiten behalten
            // das eigene Visible-Flag ihrer Nodes, nur der Seiten-CONTAINER wird
            // unsichtbar - IsVisible() des Nodes selbst sah deshalb ALLE
            // Ueberschriften als sichtbar und lieferte immer dieselbe (kein
            // einziger Tab-Wechsel im Log 2026-07-16 16:32 trotz Seitenwechsel).
            if (!IsEffectivelyVisible(n)) continue;
            var t = AtkText.Read((AtkTextNode*)n).Trim();
            // Volatile Anzeigen ueberspringen: der fps-Zaehler (Top-Level id=4)
            // liegt am ENDE der Node-Liste, also VOR der echten Ueberschrift
            // (id=22 "Anzeigeeinstellungen") - er wurde als Tab-Label gewaehlt
            // und jede fps-Aenderung als "Tab-Wechsel" angesagt (Log 2026-07-11
            // 10:16, Dump-verifiziert).
            if (IsVolatileConfigText(t)) continue;
            if (t.Length > 3 && !t.All(char.IsDigit)) // kein reiner Zahlenwert
                return t;
        }
        return string.Empty;
    }

    /// <summary>
    /// True when the node AND every ancestor carry the Visible flag (0x10).
    /// The bit is log-verified: node id=4 F=0x202F -> IsVisible()=false vs.
    /// F=0x203F -> true (dalamud.log 2026-07-16 16:32:04, ButtonFlags).
    /// Needed because hidden config PAGES only clear the flag on their
    /// container while the child nodes keep theirs.
    /// </summary>
    private static unsafe bool IsEffectivelyVisible(AtkResNode* node)
    {
        var guard = 0;
        for (var n = node; n != null && guard++ < 32; n = n->ParentNode)
        {
            if (((ushort)n->NodeFlags & (ushort)NodeFlags.Visible) == 0) return false;
        }
        return true;
    }

    /// <summary>
    /// [CS-TAB] probe: one line per tab with the child-4 marker state (own
    /// flag + effective visibility). Logged on every page change - the next
    /// test log shows WHICH tab carries a marker that tracks the active page,
    /// so the position readout can be trusted to it in a follow-up version.
    /// </summary>
    private unsafe void LogTabMarkerProbe(AtkUnitBase* addon)
    {
        var sb = new StringBuilder("[CS-TAB]");
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || (int)n->Type < 1000) continue;
            if (n->NodeId is < 7 or > 14) continue;
            var comp = ((AtkComponentNode*)n)->Component;
            if (comp == null || comp->GetComponentType() != ComponentType.DragDrop) continue;
            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                var child = comp->UldManager.NodeList[j];
                if (child == null || child->NodeId != 4) continue;
                sb.Append($" T{n->NodeId}:F=0x{(ushort)child->NodeFlags:X4},eff={IsEffectivelyVisible(child)}");
            }
        }
        _log.Info(sb.ToString());
    }

    /// <summary>
    /// [CS-NUM] probe: logs every change in ConfigSystemNumberArray (25 ints;
    /// only [0]=FPS is mapped upstream, so [0] is skipped as known noise).
    /// A slot that jumps exactly on tab activation is the game's own active-
    /// tab index - the clean future source for the position readout.
    /// </summary>
    private unsafe void ProbeConfigSystemNumbers()
    {
        var arr = ConfigSystemNumberArray.Instance();
        if (arr == null) return;
        var data = arr->Data;
        if (!_csNumSnapshotValid)
        {
            for (var i = 0; i < _csNumSnapshot.Length && i < data.Length; i++) _csNumSnapshot[i] = data[i];
            _csNumSnapshotValid = true;
            _log.Info($"[CS-NUM] Init: {string.Join(",", _csNumSnapshot)}");
            return;
        }
        for (var i = 1; i < _csNumSnapshot.Length && i < data.Length; i++) // [0]=FPS ueberspringen
        {
            if (data[i] == _csNumSnapshot[i]) continue;
            _log.Info($"[CS-NUM] [{i}] {_csNumSnapshot[i]} -> {data[i]}");
            _csNumSnapshot[i] = data[i];
        }
    }

    /// <summary>
    /// Vollst�ndiger Diagnose-Dump von ConfigSystem: alle Nodes mit ComponentType, Flags, Text.
    /// Automatisch im n�chsten PostUpdate-Frame nach InputReceived ausgel�st.
    /// Ergebnis: Desktop\FFXIV_CS_Dump.txt + Dalamud-Log mit [CS-DIAG]-Pr�fix.
    /// </summary>
    private unsafe void DumpConfigSystemNodes(AtkUnitBase* addon)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"=== CS-DIAG: ConfigSystem | Vis={addon->IsVisible} | Nodes={addon->UldManager.NodeListCount} | Tabs={_csTabs.Count} ({string.Join(", ", _csTabs.Select(t => t.Label))}) ===");

        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null) continue;
            var typeNum = (int)n->Type;
            var flags   = (ushort)n->NodeFlags;
            var vis     = n->IsVisible() ? "V" : " ";

            if (typeNum < 1000)
            {
                if (typeNum == 3)
                {
                    var rawText = AtkText.Read((AtkTextNode*)n).Replace("\n", "?");
                    var txt     = rawText.Length > 70 ? rawText[..70] + "�" : rawText;
                    sb.AppendLine($"  [{i}] id={n->NodeId} T={typeNum} F=0x{flags:X4} {vis} \"{txt}\"");
                }
                else
                {
                    sb.AppendLine($"  [{i}] id={n->NodeId} T={typeNum} F=0x{flags:X4} {vis}");
                }
                continue;
            }

            var comp   = ((AtkComponentNode*)n)->Component;
            var ctNum  = comp != null ? (int)comp->GetComponentType() : -1;
            var ctName = comp != null ? comp->GetComponentType().ToString() : "?";
            var label  = GetTextFromNodeTree(n, 0);
            if (label.Length > 60) label = label[..60] + "�";
            sb.AppendLine($"  [{i}] id={n->NodeId} T={typeNum} CT={ctName}({ctNum}) F=0x{flags:X4} {vis} \"{label}\"");

            if (comp == null) continue;
            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                var child = comp->UldManager.NodeList[j];
                if (child == null) continue;
                var ct2  = (int)child->Type;
                var cf   = (ushort)child->NodeFlags;
                var cv   = child->IsVisible() ? "V" : " ";
                var cext = string.Empty;
                if (ct2 == 3)
                {
                    var s = AtkText.Read((AtkTextNode*)child).Replace("\n", "?");
                    cext = $" \"{(s.Length > 50 ? s[..50] + "�" : s)}\"";
                }
                else if (ct2 >= 1000)
                {
                    var cc = ((AtkComponentNode*)child)->Component;
                    if (cc != null) cext = $" [CT={cc->GetComponentType()}({(int)cc->GetComponentType()})]";
                }
                sb.AppendLine($"    child[{j}] id={child->NodeId} T={ct2} F=0x{cf:X4} {cv}{cext}");
            }
        }

        var output = sb.ToString();
        foreach (var line in output.Split('\n'))
        {
            var l = line.TrimEnd('\r');
            if (l.Length > 0) _log.Info($"[CS-DIAG] {l}");
        }

        var dumpFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            "FFXIV_CS_Dump.txt");
        try
        {
            File.WriteAllText(dumpFile, output, System.Text.Encoding.UTF8);
        _tolk.SpeakInterrupt(AccessibilityStrings.SystemConfigProbeSaved(addon->UldManager.NodeListCount));
            _log.Info($"[CS-DIAG] Gespeichert: {dumpFile}");
        }
        catch (Exception ex)
        {
            _log.Warning($"[CS-DIAG] Datei-Fehler: {ex.Message}");
        }
    }

    /// <summary>
    /// Generischer Text-Scanner f�r beliebige Addons.
    /// isInit=true: bef�llt nur den Cache, sagt nichts an (beim �ffnen).
    /// isInit=false: sagt ge�nderte Texte an (in PostUpdate).
    /// </summary>
    // BARE NUMBERS ARE NEVER SPOKEN HERE (they are still logged): a text node
    // that changes to nothing but a number is a counter, and a counter read out
    // by the scanner is a per-second interruption. _NotificationFcJoin (free
    // company invite) counted 300 -> 0 out loud, one number per second for five
    // minutes (log 2026-07-18 18:15-18:20). The invite MESSAGE itself is
    // unaffected - it arrives through chat and toast ("Du wurdest von ... in
    // eine Freie Gesellschaft eingeladen"), which is where the meaning is.
    // A number without its label ("298") carries no information anyway: what it
    // counts is only visible on screen.
    private unsafe void ScanAddonTexts(string addonName, AtkUnitBase* addon, bool isInit)
    {
        if (IsSuppressedCharaSelect(addonName)) return;
        if (IsSuppressedCharaMakeCity(addonName)) return;
        if (IsTableReading) return;
        if (!_genericTextCache.TryGetValue(addonName, out var cache))
        {
            cache = new Dictionary<uint, string>();
            _genericTextCache[addonName] = cache;
        }

        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null) continue;

            if (n->Type == NodeType.Text)
            {
                if (!n->IsVisible()) continue; // versteckte Nodes = alter/bedingter Inhalt
                var t = AtkText.Read((AtkTextNode*)n).Trim();
                if (string.IsNullOrWhiteSpace(t) || t.Length <= 1) continue;
                var hasKey = cache.TryGetValue(n->NodeId, out var prev);
                // Clock-insensitive: a node whose only change is a running clock
                // is not re-announced (see SameIgnoringClocks).
                if (hasKey && SameIgnoringClocks(prev, t)) continue;
                cache[n->NodeId] = t;
                if (!isInit && hasKey)
                {
                    var spoken = addonName == XbmNotebookService.AddonName
                        ? _xbmNotebook.EnrichNumberLabel(t)
                        : t;
                    _log.Info($"[Scan] {addonName} id={n->NodeId}: '{(spoken.Length > 60 ? spoken[..60] + "..." : spoken)}'"
                              + (IsBareNumber(t) ? " (Zaehler, nicht gesprochen)" : string.Empty));
                    if (!IsBareNumber(t)) _tolk.SpeakInterrupt(spoken);
                }
                continue;
            }

            if ((int)n->Type < 1000) continue;
            var comp = ((AtkComponentNode*)n)->Component;
            if (comp == null) continue;
            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                var child = comp->UldManager.NodeList[j];
                if (child == null || child->Type != NodeType.Text || !child->IsVisible()) continue;
                var t = AtkText.Read((AtkTextNode*)child).Trim();
                if (string.IsNullOrWhiteSpace(t) || t.Length <= 1) continue;
                var key = n->NodeId * 10000u + child->NodeId;
                var hasKey = cache.TryGetValue(key, out var prev);
                // Clock-insensitive: see the note in the flat-node branch above.
                if (hasKey && SameIgnoringClocks(prev, t)) continue;
                cache[key] = t;
                if (!isInit && hasKey)
                {
                    var spoken = addonName == XbmNotebookService.AddonName
                        ? _xbmNotebook.EnrichNumberLabel(t)
                        : t;
                    _log.Info($"[Scan] {addonName} key={key}: '{(spoken.Length > 60 ? spoken[..60] + "..." : spoken)}'"
                              + (IsBareNumber(t) ? " (Zaehler, nicht gesprochen)" : string.Empty));
                    if (!IsBareNumber(t)) _tolk.SpeakInterrupt(spoken);
                }
            }
        }
    }

    // -- Gamepad-Kalibrierung ----------------------------------------


    // -- Datenzentrum-Auswahl (TitleDCWorldMap) -------------------------

    private unsafe void OnDCWorldMapOpen(AddonEvent type, AddonArgs args)
    {
        _lastDCText = string.Empty;
        IsDCMapOpen = true;
        _dcTabPanels.Clear();

        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null) { _tolk.SpeakInterrupt(AccessibilityStrings.ChooseDataCenter); return; }

        // -- Schritt 1: Alle Region-Panels sammeln.
        // Wir sammeln ALLE Panels, auch die (noch) unsichtbaren, um die Navigation
        // sp�ter �ber deren Sichtbarkeits-Wechsel zu erkennen.
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null) continue;
            
            // Regionen-Panels sind Komponenten, aber nicht vom Typ 1022 (Tabs).
            var typeNum = (int)n->Type;
            if (typeNum < 1000 || typeNum == 1022) continue;

            var (region, dcs) = ReadDCRegionPanel(n);
            if (string.IsNullOrWhiteSpace(region)) continue;

            _dcTabPanels.Add(((nint)n, region, dcs));
            var dcInfo = string.Join(", ", dcs.Select(d => $"{d.Name}@0x{d.Node:X}"));
            _log.Info($"[DC] Panel gefunden: {region} (NodeId={n->NodeId}, Type={typeNum}, DCs: {dcInfo})");
        }

        if (_dcTabPanels.Count == 0)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.ChooseDataCenter);
            return;
        }

        // Initiale Ansage: Liste der verf�gbaren Regionen
        var regions = string.Join(", ", _dcTabPanels.Select(p => p.Region));
        _tolk.SpeakInterrupt(AccessibilityStrings.DataCenterRegions(regions));
        
        // Den ersten Fokus direkt ansagen
        AnnounceDCFocus();
    }

    private unsafe void OnDCWorldMapReceive(AddonEvent type, AddonArgs args)
    {
        if (args is not AddonReceiveEventArgs recv) return;

        // Debug: log ALL events except type=74 (TimelineActiveLabelChanged, fires every 300ms).
        if ((int)recv.AtkEventType != 74)
            _log.Info($"[DC] ReceiveEvent type={(int)recv.AtkEventType}({recv.AtkEventType}) param={recv.EventParam}");

        // DC-Button bestaetigt (Enter/Maus): DC-Name + Welten-Liste ansagen.
        if ((int)recv.AtkEventType == 25)
        {
            TryAnnounceDCSelection(recv.AtkEvent);
            return;
        }

        // Fokus-Erkennung �ber MouseOver-Events (Type 6)
        // Die Parameter entsprechen den Node-IDs der Reiter/Panels.
        // 13 = Ozeanien, 7 = Europa, 1 = Japan, 19 = Nordamerika (verifiziert via Log)
        if ((int)recv.AtkEventType == 6)
        {
            // 1) DC-Buttons innerhalb eines Region-Panels: Event-Node per Pointer-Vergleich
            //    zuordnen. Die Event-Parameter der DC-Buttons (z.B. 9/10 in Europa, Log
            //    2026-07-09) entsprechen keinen Node-IDs und sind nicht dokumentiert;
            //    der Node im AtkEvent ist dagegen eindeutig.
            if (TryAnnounceDCButton(recv.AtkEvent)) return;

            // 2) Region-Tabs: enthalten keine Text-Nodes (Node-Dump 2026-05-27), deshalb
            //    Zuordnung per Event-Parameter (verifiziert via Log).
            var nodeId = (uint)recv.EventParam;
            string? regionName = nodeId switch
            {
                13 => "Ozeanien",
                7  => "Europa",
                1  => "Japan",
                19 => "Nordamerika",
                _  => null
            };

            if (regionName != null)
            {
                // Suche das passende Panel in unserer Liste, um auch die DCs zu erhalten
                var panelMatch = _dcTabPanels.FirstOrDefault(p => p.Region.Contains(regionName, StringComparison.OrdinalIgnoreCase));
                var text = (panelMatch.DCs != null && panelMatch.DCs.Count > 0)
                    ? $"{regionName}: {string.Join(", ", panelMatch.DCs.Select(d => d.Name))}"
                    : regionName;

                if (text != _lastDCText)
                {
                    _log.Info($"[DC] Fokus-Wechsel (Event ID {nodeId}) ? '{text}'");
                    _lastDCText = text;
                    _tolk.SpeakInterrupt(text);
                }
                return;
            }
        }
    }

    /// <summary>
    /// Pr�ft jeden Frame den ausgew�hlten Tab und sagt die Region an, wenn sie sich ge�ndert hat.
    /// Dedup in AnnounceDCFocus() verhindert Wiederholungen; kein AtkStage n�tig.
    /// </summary>
    private void OnDCWorldMapUpdate(AddonEvent type, AddonArgs args)
    {
        // Wir verlassen uns jetzt prim�r auf ReceiveEvent (MouseOver), 
        // da die Sichtbarkeits-Flags in diesem Addon nicht zuverl�ssig sind.
    }

    /// <summary>
    /// Pr�ft, welches der gespeicherten Region-Panels gerade sichtbar ist.
    /// (Wird aktuell nicht genutzt, da OnDCWorldMapReceive zuverl�ssiger ist).
    /// </summary>
    private unsafe void AnnounceDCFocus()
    {
        // Vorerst deaktiviert, da ReceiveEvent die Arbeit �bernimmt.
    }

    /// <summary>
    /// L�scht den Dedup-Cache und sagt die aktuell fokussierte Region sofort an.
    /// Wird von Plugin.cs aufgerufen, wenn der Nutzer eine Nummernblock-Taste dr�ckt.
    /// </summary>
    public void ForceDCMapRead()
    {
        _lastDCText = string.Empty; // Dedup zur�cksetzen � User hat explizit navigiert
        AnnounceDCFocus();
    }

    /// <summary>
    /// Maps the node of a MouseOver event to a DC button (type 1015) recorded in
    /// _dcTabPanels and announces its text. Uses pointer comparison instead of the
    /// event parameter, because DC button event params are undocumented (log 2026-07-09:
    /// params 9/10 inside Europa do not match any node id in the 2026-05-27 node dump).
    /// Text is read fresh from the node at announce time (never cached values).
    /// </summary>
    /// <returns>True if the event node belongs to a known DC button.</returns>
    private unsafe bool TryAnnounceDCButton(nint atkEventPtr)
    {
        // Every early exit logs its reason - a silent exit here already cost us
        // one in-game test run (log 2026-07-09 19:02: no probe lines at all).
        if (atkEventPtr == 0)
        {
            _log.Info("[DC] TryAnnounceDCButton: AtkEvent pointer is null.");
            return false;
        }
        var evt = (AtkEvent*)atkEventPtr;
        if (!IsReadable(evt))
        {
            _log.Info($"[DC] TryAnnounceDCButton: AtkEvent not readable: {DescribeMemory(evt)}");
            return false;
        }

        // Node and Target are treated as opaque pointers: matching only compares
        // them against our known DC button nodes - the event pointers are never
        // dereferenced, so a bogus value cannot crash us.
        var node   = (nint)evt->Node;
        var target = (nint)evt->Target;

        foreach (var panel in _dcTabPanels)
        {
            foreach (var (dcNode, dcName, _) in panel.DCs)
            {
                if (!IsEventNodeInComponent(node, dcNode) && !IsEventNodeInComponent(target, dcNode)) continue;

                var text = ReadFirstTextInComponent((AtkResNode*)dcNode);
                if (string.IsNullOrWhiteSpace(text))
                {
                    _log.Info($"[DC] DC button matched ('{dcName}', Region {panel.Region}) but text read came back empty.");
                    return false;
                }

                if (text != _lastDCText)
                {
                    _lastDCText = text;
                    _tolk.SpeakInterrupt(text);
                    _log.Info($"[DC] DC focus via event node: '{text}' (Region {panel.Region})");
                }
                return true;
            }
        }

        // Diagnostic probe: tells us which pointers the event actually carried if mapping fails.
        _log.Info($"[DC] MouseOver not mapped to a DC button: Node=0x{node:X} Target=0x{target:X}");
        return false;
    }

    /// <summary>
    /// Announces DC name plus its world list after the user confirms a DC button
    /// (AtkEventType 25 / ButtonClick). World names are read fresh from the world
    /// list component at announce time - the lists are only populated once the
    /// region is opened (node dump 2026-07-09).
    /// </summary>
    private unsafe void TryAnnounceDCSelection(nint atkEventPtr)
    {
        if (atkEventPtr == 0)
        {
            _log.Info("[DC] TryAnnounceDCSelection: AtkEvent pointer is null.");
            return;
        }
        var evt = (AtkEvent*)atkEventPtr;
        if (!IsReadable(evt))
        {
            _log.Info($"[DC] TryAnnounceDCSelection: AtkEvent not readable: {DescribeMemory(evt)}");
            return;
        }

        var node   = (nint)evt->Node;
        var target = (nint)evt->Target;

        foreach (var panel in _dcTabPanels)
        {
            foreach (var (dcNode, dcName, worldList) in panel.DCs)
            {
                if (!IsEventNodeInComponent(node, dcNode) && !IsEventNodeInComponent(target, dcNode)) continue;

                var worlds = ReadWorldListTexts(worldList);
                var text   = AccessibilityStrings.DCSelected(dcName, worlds);
                _lastDCText = text; // Dedup mitziehen, sonst wiederholt der naechste MouseOver den Text nicht
                _tolk.SpeakInterrupt(text);
                _log.Info($"[DC] DC selected: '{dcName}' (Region {panel.Region}), worlds=[{string.Join(", ", worlds)}]");
                return;
            }
        }

        // Region-Tabs und der Ok-Knopf landen ebenfalls hier - nur protokollieren.
        _log.Info($"[DC] ButtonClick not mapped to a DC button: Node=0x{node:X} Target=0x{target:X}");
    }

    /// <summary>
    /// Reads all non-empty item texts from a world list component (Comp 1019).
    /// Returns an empty list if the pointer is null or the list has no filled rows.
    /// </summary>
    private unsafe List<string> ReadWorldListTexts(nint listNodePtr)
    {
        var result = new List<string>();
        if (listNodePtr == 0) return result;

        var listNode = (AtkResNode*)listNodePtr;
        if ((int)listNode->Type < 1000) return result;
        var comp = ((AtkComponentNode*)listNode)->Component;
        if (comp == null || !IsReadable(comp)) return result;

        for (var i = 0; i < comp->UldManager.NodeListCount; i++)
        {
            var item = comp->UldManager.NodeList[i];
            if (item == null || (int)item->Type < 1000) continue; // list item renderers only
            var t = ReadFirstTextInComponent(item);
            if (!string.IsNullOrWhiteSpace(t)) result.Add(t);
        }
        return result;
    }

    /// <summary>
    /// True if candidate points to the component node itself or to any node in its
    /// UldManager node list (e.g. the collision node of a button component).
    /// Only the KNOWN component node is dereferenced, never the candidate.
    /// </summary>
    /// <summary>
    /// Reads the window title from an addon's Window component (CT=Window(2)).
    /// Structure verified via SelectYesno dump 2026-07-09 21:32: Comp(1004)
    /// CT=Window holds the title as Text children (empty for untitled dialogs).
    /// Returns an empty string when there is no Window component or no title.
    /// </summary>
    private unsafe string ReadWindowTitle(AtkUnitBase* addon)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || (int)n->Type < 1000) continue;
            var comp = ((AtkComponentNode*)n)->Component;
            if (comp == null || !IsReadable(comp)) continue;
            if (comp->GetComponentType() != ComponentType.Window) continue;

            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                var c = comp->UldManager.NodeList[j];
                if (c == null || c->Type != NodeType.Text) continue;
                var t = AtkText.Read((AtkTextNode*)c).Trim();
                if (!string.IsNullOrWhiteSpace(t)) return t;
            }
            return string.Empty; // Window component found, but it has no title
        }
        return string.Empty;
    }

    private unsafe bool IsEventNodeInComponent(nint candidate, nint componentNodePtr)
    {
        if (candidate == 0) return false;
        if (candidate == componentNodePtr) return true;
        var compNode = (AtkResNode*)componentNodePtr;
        if ((int)compNode->Type < 1000) return false;
        var comp = ((AtkComponentNode*)compNode)->Component;
        if (comp == null || !IsReadable(comp)) return false;
        for (var i = 0; i < comp->UldManager.NodeListCount; i++)
        {
            if ((nint)comp->UldManager.NodeList[i] == candidate) return true;
        }
        return false;
    }

    /// <summary>
    /// Reads the first non-trivial text node from a component node (fresh read, no cache).
    /// Returns an empty string if the node is not a component or has no usable text.
    /// </summary>
    private unsafe string ReadFirstTextInComponent(AtkResNode* compNode)
    {
        if (compNode == null || (int)compNode->Type < 1000) return string.Empty;
        var comp = ((AtkComponentNode*)compNode)->Component;
        if (comp == null || !IsReadable(comp)) return string.Empty;
        for (var k = 0; k < comp->UldManager.NodeListCount; k++)
        {
            var gc = comp->UldManager.NodeList[k];
            if (gc == null || gc->Type != NodeType.Text) continue;
            var t = AtkText.Read((AtkTextNode*)gc).Trim();
            if (!string.IsNullOrWhiteSpace(t) && t.Length > 1) return t;
        }
        return string.Empty;
    }

    /// <summary>
    /// Liest Region-Name und DC-Namen aus einem Regionen-Panel-Node des TitleDCWorldMap.
    /// Struktur (verifiziert via Node-Dump 2026-05-27):
    ///   comp child type=1015 ? gc[?] type=Text = DC-Name (z.B. "Materia", "Chaos")
    ///   comp child type=1009 ? gc[?] type=Text = Regionsname (z.B. "Ozeanien", "Europa")
    ///   comp child type=1006 = Ok-Button � ignorieren.
    /// Gibt ("", []) zur�ck wenn der Node kein Regionen-Panel ist.
    /// </summary>
    private unsafe (string Region, List<(nint Node, string Name, nint WorldList)> DCs) ReadDCRegionPanel(AtkResNode* node)
    {
        if (node == null || (int)node->Type < 1000) return (string.Empty, []);
        var comp = ((AtkComponentNode*)node)->Component;
        if (comp == null) return (string.Empty, []);

        var region = string.Empty;
        var dcs    = new List<(nint Node, string Name, nint WorldList)>();

        // Welten-Liste (Comp 1019) steht in der NodeList direkt VOR ihrem DC-Button
        // (Comp 1015) - verifiziert im Node-Dump 2026-07-09 (Europa: Liste Alpha..Zodiark
        // vor Button "Light", Liste Cerberus..Spriggan vor Button "Chaos").
        nint pendingWorldList = 0;

        for (var j = 0; j < comp->UldManager.NodeListCount; j++)
        {
            var child = comp->UldManager.NodeList[j];
            if (child == null || (int)child->Type < 1000) continue;
            if ((int)child->Type == 1019) { pendingWorldList = (nint)child; continue; }
            if ((int)child->Type == 1006) continue; // Ok button � skip

            var childComp = ((AtkComponentNode*)child)->Component;
            if (childComp == null) continue;

            // Find the first non-trivial Text grandchild
            for (var k = 0; k < childComp->UldManager.NodeListCount; k++)
            {
                var gc = childComp->UldManager.NodeList[k];
                if (gc == null || gc->Type != NodeType.Text) continue;
                var t = AtkText.Read((AtkTextNode*)gc).Trim();
                if (string.IsNullOrWhiteSpace(t) || t.Length <= 1) continue;

                if ((int)child->Type == 1009)
                    region = t;     // region name label (Ozeanien, Europa, �)
                else if ((int)child->Type == 1015)
                {
                    dcs.Add(((nint)child, t, pendingWorldList)); // DC name button
                    pendingWorldList = 0;
                }
                break; // first text node per child is sufficient
            }
        }

        return (region, dcs);
    }
    private void OnPadCalibrationOpen(AddonEvent type, AddonArgs args)
    {
        _tolk.SpeakInterrupt(AccessibilityStrings.GamepadCalibration);
    }

    // -- Benachrichtigungen ------------------------------------------

    private unsafe void OnNotification(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible) return;
        var text = ReadFirstText(addon);
        if (string.IsNullOrWhiteSpace(text)) return;
        // Info toasts arrive via IToastGui first (ToastService, V4.80); the
        // _WideText/_ScreenText addon draw follows moments later with the
        // same text - skip the echo.
        if (_tolk.WasRecentlySpoken(text, 4)) return;
        _tolk.SpeakInterrupt(text);
    }

    // -- ContentsTutorial ("Inhaltsführer": Freischaltungs-/Tutorial-Popup) --
    //
    // Struktur (Dump 2026-07-23, Freischaltung "Anfänger-Arena"):
    //   id=2  Text   = Überschrift ("Anfänger-Arena")
    //   id=5  Text   = Fließtext ("Die Anfänger-Arena wurde freigeschaltet! ...")
    //   id=7  Text   = Seitenzähler ("1/1")
    //   id=11 Button "Schließen" = der EINZIGE Weg raus - das Spiel ignoriert
    //         hier Escape, weshalb ein blinder Nutzer feststeckte (Report
    //         2026-07-23: "kann die Meldung nicht wegmachen").
    // Das Fenster ist im generischen Pfad stumm (SpecialSetup/UpdateAddons) und
    // läuft NICHT mehr über OnNotification (das nur den ersten Text las). Dieser
    // dedizierte Leser sagt Überschrift + Text bei Öffnen/Refresh an (deduped
    // wie der Quest-Leser); HandleConfirmKey (Enter) klickt "Schließen".
    private string _lastTutorialText = string.Empty;

    private unsafe void OnContentsTutorialUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible)
        {
            _lastTutorialText = string.Empty; // reset so it re-reads on reopen
            return;
        }

        var heading = ReadTutorialNode(addon, 2);
        var body    = ReadTutorialNode(addon, 5);
        if (string.IsNullOrWhiteSpace(heading) && string.IsNullOrWhiteSpace(body)) return;

        var sb = new StringBuilder();
        if (heading.Length > 0) sb.Append(heading).Append(". ");
        if (body.Length > 0)    sb.Append(body);

        // Seitenzähler "X/Y" nur ansagen, wenn es mehr als eine Seite gibt.
        var page  = ReadTutorialNode(addon, 7);
        var slash = page.IndexOf('/');
        int cur = 0, total = 0;
        var multiPage = slash > 0
                        && int.TryParse(page[..slash], out cur)
                        && int.TryParse(page[(slash + 1)..], out total)
                        && total > 1;
        if (multiPage)
            sb.Append(AccessibilityStrings.PageOf(cur, total));

        // The "Schließen" button (id=11) is only visible on the LAST page;
        // before that Enter pages forward. Announce the correct action.
        var closeBtn = addon->GetNodeById(11);
        var canClose = closeBtn != null && closeBtn->IsVisible();
        sb.Append(canClose ? AccessibilityStrings.EnterCloses : AccessibilityStrings.EnterPagesOn);
        var text = sb.ToString().Trim();
        if (text == _lastTutorialText) return;

        _lastTutorialText = text;
        _log.Info($"[Tutorial] ContentsTutorial: '{text}'");
        _tolk.SpeakInterrupt(text);
    }

    /// <summary>Reads a text node of the tutorial addon by id (sanitized), or "".</summary>
    private unsafe string ReadTutorialNode(AtkUnitBase* addon, uint id)
    {
        var node = addon->GetNodeById(id);
        if (node == null || node->Type != NodeType.Text) return string.Empty;
        return AtkText.Read((AtkTextNode*)node).Trim();
    }

    /// <summary>
    /// Enter inside the "Inhaltsführer" popup. On the last page - where the
    /// "Schließen" button (id=11) becomes visible - it closes the window; before
    /// that it pages forward via the "next" arrow. So single-page unlock popups
    /// close on the first Enter, while multi-page ones (e.g. "Dungeon-Inhalte",
    /// 1/8) walk through every page (each spoken by OnContentsTutorialUpdate) and
    /// close at the end.
    /// The forward arrow is id=8 (ButtonClick param=1, from the [Focus] event log
    /// 2026-07-23); id=9 (param=2) is back. If paging turns out reversed, the
    /// [Tutorial] log shows the page counter not advancing - then swap the ids.
    /// </summary>
    private unsafe void AdvanceOrCloseContentsTutorial(AtkUnitBase* addon)
    {
        var closeBtn = addon->GetNodeById(11);
        if (closeBtn != null && closeBtn->IsVisible())
        {
            // "Schließen" is a game-UI button match (stays client-language, Teil 2).
            if (TryClickButton(addon, "Schließen"))
            {
                _lastTutorialText = string.Empty;
                _tolk.SpeakInterrupt(AccessibilityStrings.Closed);
            }
            else
            {
                _tolk.SpeakInterrupt(AccessibilityStrings.CloseButtonNotResponding);
            }
            return;
        }

        // Not on the last page yet: page forward. Log the page counter so a
        // wrong arrow guess is diagnosable (the page would not advance).
        var before = ReadTutorialNode(addon, 7);
        var next   = addon->GetNodeById(8);
        if (next != null && DispatchClick(next))
            _log.Info($"[Tutorial] Weiter (id=8) geklickt. Seite vorher='{before}'");
        else
            _tolk.SpeakInterrupt(AccessibilityStrings.NextButtonNotResponding);
    }

    // -- HowTo (Tutorial-Text zum Thema aus der Themenliste) ----------
    //
    // Struktur (Dump 2026-08-13 21:45, Thema "Ruhebereiche"):
    //   id=5  Text  = Ueberschrift ("Ruhebereiche")
    //   id=11 Text  = der Tutorialtext. Enthaelt Item-Verweis-Bytes
    //                 ("...H??I??RuhebereichIH..."), braucht also ReadClean.
    //   id=17..21   = Comp(1009)/RadioButton mit Text-Kind id=2 "1".."5" = die
    //                 SEITEN. Wie viele es GIBT, sagt ihre Sichtbarkeit: im Dump
    //                 ist id=21 (Seite 5) unsichtbar, das Thema hat also vier
    //                 Seiten. Welche gilt, sagt IsChecked (wie beim
    //                 Staatstaler-Shop) - NICHT die Sichtbarkeit des
    //                 Image-Kindes, das ist nur die Optik.
    //   id=14 Text  = Fussnote, die der generische Leser faelschlich sprach.
    //   id=22/16 Comp(1008) Button = vermutlich die Blaetterpfeile, NICHT
    //                 verifiziert und deshalb hier nicht angefasst - der Spieler
    //                 blaettert mit den Spieltasten, die Ansage haengt allein am
    //                 geaenderten Inhalt und ist damit eingabe-agnostisch.
    //
    // Die Themenliste "HowToList" laeuft weiter ueber den generischen Leser; die
    // war nie stumm (Log 21:45: "[Focus] addon='HowToList' ... 'Ruhebereiche'").
    private string _lastHowToText = string.Empty;

    /// <summary>
    /// Speaks heading, page and body of the tutorial window whenever they change
    /// - on open and on every page turn. Dedup via <see cref="_lastHowToText"/>,
    /// reset when the window closes so reopening reads again.
    /// </summary>
    // -- EventTutorial (Tutorial-Fenster mit Bild und Blaetterknoepfen) --------
    //
    // Drittes Tutorial-Fenster neben ContentsTutorial und HowTo, und es war
    // KOMPLETT unbedienbar (User 2026-09-02: "da ist ein menü was ich nicht
    // bedienen kann"). Das Log vom selben Tag, 20:20:04 bis 20:20:08, zeigt
    // warum: der Fokus wandert zwischen zwei Knoepfen hin und her, und BEIDE
    // sind stumm ("[Focus] STUMM addon='EventTutorial' id=2" bzw. "id=3", Text
    // leer). Es sind reine Bild-Knoepfe ohne Textknoten. Der Inhalt des Fensters
    // - Thema, Erklaerung, Seitenzahl - wurde nie vorgelesen.
    //
    // WELCHER KNOPF WELCHER IST, ist am ZUSTAND abgelesen und nicht an der
    // Position geraten: im Dump auf Seite 1 von 2 traegt Knoten 9 das
    // Enabled-Bit NICHT (Flags 0x2013), Knoten 10 schon (0x2033). Ein
    // deaktivierter Blaetterknopf auf der ERSTEN Seite kann nur "Zurueck" sein.
    // Die Geometrie bestaetigt es unabhaengig (Knoten 9 bei x=448, Knoten 10 bei
    // x=544), aber sie ist nur die Gegenprobe, nicht die Begruendung.
    private unsafe void OnEventTutorialUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible)
        {
            _lastEventTutorialText = string.Empty; // naechstes Oeffnen liest wieder
            _eventTutorialGuardUntil = DateTime.MinValue;
            return;
        }

        var topic   = ReadEventTutorialText(addon, EventTutorialTopic);
        var section = ReadEventTutorialText(addon, EventTutorialSection);
        var body    = ReadEventTutorialText(addon, EventTutorialBody);
        // Noch nichts gefuellt: schweigen, der naechste Frame traegt den Inhalt.
        if (topic.Length == 0 && body.Length == 0) return;

        var page = ReadEventTutorialText(addon, EventTutorialPage);

        var sb = new StringBuilder();
        if (topic.Length > 0) sb.Append(topic).Append('.');
        // Die Zwischenzeile fuehrt die Seitenzahl schon mit ("So funktioniert's
        // (1/2)"), deshalb wird die nackte Zahl daneben nur gesagt, wenn sie
        // NICHT ohnehin dort steht - sonst hoert der Spieler sie zweimal.
        if (section.Length > 0)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(section).Append('.');
        }
        if (page.Length > 0 && (section.Length == 0 || !section.Contains(page, StringComparison.Ordinal)))
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(AccessibilityStrings.PageLabel(page)).Append('.');
        }
        if (body.Length > 0)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(body);
        }

        var text = sb.ToString().Trim();
        if (text.Length == 0 || text == _lastEventTutorialText) return;

        _lastEventTutorialText = text;
        // Sperrfrist fuer die Knopf-Ansagen STARTEN, bevor gesprochen wird:
        // das Spiel setzt direkt nach einem Seitenwechsel den Fokus um, und die
        // Fokus-Ansage wuerde den Text sofort abschneiden. Dauer nach Textlaenge,
        // siehe InEventTutorialTextGuard / EstimateEventTutorialGuardMs.
        _eventTutorialGuardUntil = DateTime.UtcNow.AddMilliseconds(
            EstimateEventTutorialGuardMs(text.Length));
        _log.Info($"[EventTutorial] Seite {page}: '{text}'");
        _tolk.SpeakInterrupt(text);
        _history.Add(MessageHistoryService.SystemKey, text);
    }

    /// <summary>
    /// Ein Textknoten des EventTutorial-Fensters, ueber die OBERSTE Knotenliste
    /// gesucht.
    ///
    /// <para>
    /// Bewusst nicht <c>GetNodeById</c>: dieses Fenster fuehrt id=3 ZWEIMAL -
    /// einmal als Fenstertitel "ANFÄNGER-ARENA" innerhalb der Fenster-
    /// komponente, und einmal auf der obersten Ebene als Thema ("Transparenz").
    /// Genau die Falle aus dem Errungenschaftsfenster. Die Typpruefung faengt
    /// zusaetzlich ab, dass eine gleiche Id an einem Nicht-Text haengt.
    /// </para>
    /// </summary>
    private unsafe string ReadEventTutorialText(AtkUnitBase* addon, uint id)
    {
        var node = FindTopLevelNode(addon, id);
        if (node == null || node->Type != NodeType.Text) return string.Empty;
        return FlattenLines(AtkText.ReadClean((AtkTextNode*)node));
    }

    /// <summary>
    /// Macht aus einem mehrzeiligen Knotentext eine vorlesbare Zeile:
    /// Zeilenumbrueche werden zu Leerzeichen, Mehrfach-Leerzeichen fallen weg.
    ///
    /// <para>
    /// WARUM: der Erklaerungstext des Tutorials ist im Fenster umbrochen, und
    /// die Umbrueche verschwanden beim Lesen ERSATZLOS - im Log vom 2026-09-02
    /// steht deshalb "...in aller Heimlichkeit erreichen.Du erhaeltst..." und
    /// "...noch anhaelt.Waehrend Transparenz...". Ohne Leerzeichen laeuft der
    /// Satz fuer die Sprachausgabe in den naechsten hinein.
    /// </para>
    /// </summary>
    private static string FlattenLines(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var sb = new StringBuilder(raw.Length);
        foreach (var c in raw) sb.Append(c is '\n' or '\r' ? ' ' : c);
        return string.Join(" ", sb.ToString()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim();
    }

    /// <summary>
    /// Benennt die beiden Blaetterknoepfe des EventTutorial-Fensters, auf denen
    /// der Fokus sonst stumm steht, und sagt dazu, ob sie gerade ueberhaupt
    /// etwas tun ("Zurueck" ist auf der ersten Seite deaktiviert).
    /// </summary>
    /// <param name="navKeyHeld">
    /// True while the player holds a menu-navigation key. Breaks the text
    /// guard so deliberate browsing still names the button (and may cut the
    /// page text - that is the player's choice).
    /// </param>
    private unsafe bool TryReadEventTutorialFocusRow(AtkResNode* node, bool navKeyHeld, out string text)
    {
        text = string.Empty;
        if (!IsAddonVisible("EventTutorial")) return false;

        var ptr = _gameGui.GetAddonByName("EventTutorial");
        if (ptr.IsNull) return false;
        var addon = (AtkUnitBase*)(nint)ptr;

        // Der Text der Seite hat Vorrang. Feste 700 ms reichten nur fuer kurze
        // Seiten (Log 2026-09-02, 12 ms Abstand). Lange Erklaerungen - Bestien-
        // baendiger-Arena, 389 Zeichen, Log 2026-09-25 08:53:04 - liefen noch,
        // als die Frist ablief und "Zurück, nicht verfügbar" sie abschnitt.
        // Waehrend der Sperre schweigt JEDER Fokus in diesem Fenster (auch
        // "Schließen"), ausser der Spieler blaettert selbst (navKeyHeld).
        if (InEventTutorialTextGuard && !navKeyHeld
            && FindAddonNameForNode(node) == "EventTutorial")
        {
            // Leerer Text bei true: Fokus erkannt, bewusst stumm. Mit false
            // liefe die Kette weiter und ein Ersatzleser schnitt den Text ab.
            text = string.Empty;
            return true;
        }

        var back = FindTopLevelNode(addon, EventTutorialBack);
        var next = FindTopLevelNode(addon, EventTutorialNext);

        AtkResNode* hit;
        string label;
        if (IsFocusInside(node, back))      { hit = back; label = AccessibilityStrings.Back; }
        else if (IsFocusInside(node, next)) { hit = next; label = AccessibilityStrings.NextPage; }
        else return false; // Schliessen-Knopf traegt eigenen Text, der reicht

        // Ein deaktivierter Knopf sieht fuer den Fokus aus wie jeder andere -
        // ohne den Zusatz drueckt der Spieler ins Leere und erfaehrt nie, warum
        // nichts passiert.
        var enabled = hit != null &&
                      ((ushort)hit->NodeFlags & (ushort)NodeFlags.Enabled) != 0;
        text = enabled ? label : AccessibilityStrings.ControlUnavailable(label);
        return true;
    }

    // Knoten des EventTutorial-Fensters, alle auf der obersten Ebene
    // (Dump 2026-09-02). Die beiden Blaetterknoepfe sind ueber ihren
    // Enabled-Zustand auf Seite 1 identifiziert, siehe OnEventTutorialUpdate.
    private const uint EventTutorialTopic   = 3;  // "Transparenz"
    private const uint EventTutorialSection = 5;  // "So funktioniert's (1/2)"
    private const uint EventTutorialBody    = 6;  // Erklaerungstext
    private const uint EventTutorialPage    = 8;  // "1/2"
    private const uint EventTutorialBack    = 9;  // Zurueck (auf Seite 1 deaktiviert)
    private const uint EventTutorialNext    = 10; // Weiter

    private string _lastEventTutorialText = string.Empty;
    private DateTime _eventTutorialGuardUntil = DateTime.MinValue;

    /// <summary>
    /// Sperrfrist nach der Tutorial-Ansage, in der Knopf-Ansagen schweigen
    /// (solange der Spieler nicht selbst navigiert).
    ///
    /// <para>
    /// WARUM, Log 2026-09-02: nach jedem Seitenwechsel setzt das SPIEL den
    /// Fokus um. Die Fokus-Ansage kam 12 ms nach dem Tutorialtext und schnitt
    /// ihn ab ("Zurück, nicht verfügbar"). Fix damals: 700 ms Mindestfrist.
    /// </para>
    ///
    /// <para>
    /// WARUM DIE DAUER JETZT VON DER TEXTLAENGE ABHAENGT, Log 2026-09-25
    /// 08:53:04–05: Bestienbaendiger-Arena, Seite 1/4 mit 389 Zeichen. Die
    /// feste 700-ms-Frist lief ab, waehrend die Sprachausgabe den Absatz noch
    /// las; danach sprach der Fokus "Zurück, nicht verfügbar" und schnitt ab.
    /// <see cref="EstimateEventTutorialGuardMs"/> bemisst die Frist an der
    /// Zeichenzahl (Untergrenze weiter 700 ms fuer kurze Seiten).
    /// </para>
    ///
    /// <para>
    /// Eigenes Blaettern (navKeyHeld) durchbricht die Sperre - dann ist das
    /// Abschneiden die Entscheidung des Spielers. Gleiches Muster wie
    /// <see cref="InDialogOpenGuard"/> und <c>IsSocialAnnouncementInFlight</c>.
    /// </para>
    /// </summary>
    private bool InEventTutorialTextGuard =>
        DateTime.UtcNow < _eventTutorialGuardUntil;

    /// <summary>
    /// Guard duration from spoken page length. ~50 ms/char ≈ 20 chars/s screen-
    /// reader pace; clamp keeps short pages at the original 700 ms floor and
    /// caps runaway mute if a huge string ever appears.
    /// </summary>
    private static int EstimateEventTutorialGuardMs(int charCount)
    {
        const int msPerChar = 50;
        const int minMs = 700;
        const int maxMs = 25_000;
        if (charCount <= 0) return minMs;
        return Math.Clamp(charCount * msPerChar, minMs, maxMs);
    }

    private unsafe void OnHowToUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible)
        {
            _lastHowToText = string.Empty; // reset so it re-reads on reopen
            return;
        }

        var heading = ReadHowToText(addon, 5);
        var body    = ReadHowToText(addon, 11);
        // Both empty means the game has not filled the page yet - say nothing
        // now, the next frame carries the content.
        if (string.IsNullOrWhiteSpace(heading) && string.IsNullOrWhiteSpace(body)) return;

        var (page, total) = ReadHowToPage(addon);

        var sb = new StringBuilder();
        if (heading.Length > 0) sb.Append(heading).Append('.');
        // Only worth saying when the topic really has several pages.
        if (page > 0 && total > 1) sb.Append(AccessibilityStrings.PageOf(page, total));
        if (body.Length > 0)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(body);
        }

        var text = sb.ToString().Trim();
        if (text.Length == 0 || text == _lastHowToText) return;

        _lastHowToText = text;
        _log.Info($"[HowTo] Seite {page}/{total}: '{text}'");
        _tolk.SpeakInterrupt(text);
    }

    /// <summary>
    /// Reads a text node of the tutorial window by id. Uses ReadClean because the
    /// body carries item-link payloads whose raw marker bytes would otherwise be
    /// spoken as garbage.
    /// </summary>
    private unsafe string ReadHowToText(AtkUnitBase* addon, uint id)
    {
        var node = addon->GetNodeById(id);
        if (node == null || node->Type != NodeType.Text) return string.Empty;
        return AtkText.ReadClean((AtkTextNode*)node).Trim();
    }

    /// <summary>
    /// Current page and page count of the tutorial window, read from the page
    /// RadioButtons: the count is how many of them are visible, the current one
    /// is the checked one (IsChecked = AtkComponentButton flags bit 18, same as
    /// the seal shop's category tabs). Returns (0, count) when the game has no
    /// button checked - the caller then leaves the page out instead of guessing,
    /// and the log line shows it.
    /// </summary>
    private unsafe (int Page, int Total) ReadHowToPage(AtkUnitBase* addon)
    {
        var page = 0;
        var total = 0;
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || (int)node->Type < 1000) continue;
            if (!node->IsVisible()) continue;
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null || comp->GetComponentType() != ComponentType.RadioButton) continue;

            var label = TolkService.Sanitize(ReadComponentTextById(comp, 2)).Trim();
            if (!int.TryParse(label, out var number)) continue; // not a page button

            total++;
            if (((AtkComponentButton*)comp)->IsChecked) page = number;
        }
        return (page, total);
    }

    // -- BeginnersMansionProblem (Anfänger-Arena: Übungsauswahl) ------
    //
    // Struktur (Dump 2026-07-23):
    //   id=21 Text   = gewählte Übung ("Angreifer 1")
    //   id=39 Text   = Klasse/Rolle ("Thaumaturg (Angreifer)")
    //   id=31/32     = Vergütung (verschachtelt, hier nicht gelesen)
    //   id=9  Button = Hauptaktion ("Beginnen" / "Übung wiederholen")
    //   id=45 Button "Schließen", id=43 "Erklärung"
    // Das Fenster wird generisch nicht sinnvoll vorgelesen (viele Buttons/Texte);
    // dieser Leser sagt beim Öffnen/Wechsel die aktuelle Übung + Rolle an. Der
    // generische Fokus-Leser bleibt aktiv (liest die Buttons beim Durchtabben);
    // nur der Text-Scanner wird via SpecialSetup/UpdateAddons ausgesperrt.
    // Enter (HandleConfirmKey) klickt die Hauptaktion (id=9).
    private string _lastArenaText = string.Empty;

    private unsafe void OnBeginnersArenaUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible)
        {
            _lastArenaText = string.Empty; // reset so it re-reads on reopen
            return;
        }

        var exercise = ReadTutorialNode(addon, 21); // generic id->text reader
        var role     = ReadTutorialNode(addon, 39);
        if (string.IsNullOrWhiteSpace(exercise) && string.IsNullOrWhiteSpace(role)) return;

        var sb = new StringBuilder(AccessibilityStrings.ArenaTitle);
        if (exercise.Length > 0) sb.Append(AccessibilityStrings.ArenaExercise(exercise));
        if (role.Length > 0)     sb.Append(". ").Append(role);
        sb.Append(AccessibilityStrings.ArenaEnterBegins);
        var text = sb.ToString();
        if (text == _lastArenaText) return;

        _lastArenaText = text;
        _log.Info($"[Arena] BeginnersMansionProblem: '{text}'");
        _tolk.SpeakInterrupt(text);
    }

    // -- ContentsFinderConfirm (Dungeon-Beitritts-Anfrage mit Countdown) --
    //
    // When a duty pops, this window asks "Teilnehmen / Zurückziehen" with a
    // 45-second countdown in text node id=60 ("0:44" M:SS, log 2026-07-23
    // 12:00). The generic scanner logs the timer every second but never speaks
    // it, so the blind user hears the buttons but not how much time is left.
    // User request: announce the remaining time every 10 seconds. Non-
    // interrupting (Speak) so it does not cut off button navigation.
    private int _lastFinderSecondsSpoken = -1;

    private unsafe void OnContentsFinderConfirmUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible)
        {
            _lastFinderSecondsSpoken = -1; // reset for the next pop
            return;
        }

        var seconds = ParseClock(ReadTutorialNode(addon, 60));
        if (seconds < 0) return;

        // Announce at every full 10-second mark (40, 30, 20, 10), once each.
        if (seconds > 0 && seconds % 10 == 0 && seconds != _lastFinderSecondsSpoken)
        {
            _lastFinderSecondsSpoken = seconds;
            _log.Info($"[Finder] Countdown-Ansage: {seconds} s");
            _tolk.Speak(AccessibilityStrings.SecondsToJoin(seconds));
        }
    }

    /// <summary>Parses a "M:SS" (or plain "SS") clock string to total seconds, or -1.</summary>
    private static int ParseClock(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return -1;
        var parts = text.Split(':');
        if (parts.Length == 2
            && int.TryParse(parts[0], out var m) && int.TryParse(parts[1], out var s))
            return m * 60 + s;
        if (parts.Length == 1 && int.TryParse(parts[0], out var only))
            return only;
        return -1;
    }

    // -- Bank (Gil-Depot: Gil beim Gehilfen anvertrauen / entnehmen) --
    //
    // Struktur (Dump 2026-07-24, "Bank" | Nodes=37):
    //   Fenster-Komponente id=37 (Window) traegt den Titel "Gil-Depot".
    //   id=32  NumericInput -> Kind id=5 Text = eingegebener Betrag ("0").
    //   id=28  CheckBox     = Umschalter, flankiert von id=29 "Hinterlegen"
    //          (links) und id=27 "Entnehmen" (rechts).
    //   Truhe-Seite (Gehilfe): id=17 "Truhe", id=23 Name, id=24 Derzeit-Wert,
    //          id=25 Danach-Wert.
    //   Spieler-Seite: id=10 Name, id=11 "Derzeit"/id=12 Wert, id=13 "Danach"/
    //          id=14 Wert  (Derzeit/Danach hier eindeutig aus der Node-Reihenfolge).
    //
    // Alle genannten Werte sind TOP-LEVEL-Text-Nodes mit eindeutigen ids und
    // werden per ReadTopText gelesen (kollisionsfrei; die Fenster-Komponente
    // hat gleiche ids intern, liegt aber in ihrer eigenen NodeList). Der Betrag
    // sitzt in der NumericInput-Komponente und wird per Komponenten-Kind gelesen.
    //
    // Der generische Pfad las beim Oeffnen alle Texte als eine Wortkette (Labels
    // von Werten getrennt, einmalig, KEIN Echo beim Tippen). Dieser Leser sagt
    // beim Oeffnen die volle Uebersicht an und danach beim Tippen kompakt den
    // Betrag + den resultierenden Spielerstand ("danach"). Modus siehe
    // DeriveBankMode.
    private bool   _bankAnnounced;
    private string _lastBankAmount = string.Empty;
    private string _lastBankMode   = string.Empty;

    // [Tiefes Gewoelbe] Was der Ergebnisschirm sagt, vollstaendig ins Log geschrieben.
    // Er zaehlt "Entdeckte Truhen" nach Farbe, und daneben steht, welche Truhen-TYPEN im
    // selben Lauf geoeffnet wurden (DeepDungeonFloor.LogRunTally) - zwei Zeilen im Log,
    // die einander zuordnen, ohne dass etwas gefolgert wird.
    //
    // Einmal je verschiedenem Inhalt protokolliert, damit ein Fenster, das sich jeden
    // Frame aktualisiert, EINE Zeile schreibt und nicht tausende.
    private string _lastDeepResult = string.Empty;

    private unsafe void OnDeepDungeonResultUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible)
        {
            _lastDeepResult = string.Empty;
            return;
        }

        var parts = new List<string>();
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null) continue;

            if (n->Type == NodeType.Text)
            {
                AddDeepResultText(parts, n);
                continue;
            }

            // Auch eine Ebene tiefer: dieses Fenster legt seine Zaehlungen in
            // Komponenten, und dort hoert der oberste Durchlauf von ReadAllTexts auf.
            if ((int)n->Type < 1000) continue;
            var comp = ((AtkComponentNode*)n)->Component;
            if (comp == null) continue;
            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                var child = comp->UldManager.NodeList[j];
                if (child != null && child->Type == NodeType.Text) AddDeepResultText(parts, child);
            }
        }

        if (parts.Count == 0) return;

        var line = string.Join(" | ", parts);
        if (line == _lastDeepResult) return;
        _lastDeepResult = line;

        _log.Info($"[DeepResult] {line}");
        DeepDungeonFloor?.LogRunTally("Ergebnisschirm");
    }

    private unsafe void AddDeepResultText(List<string> into, AtkResNode* node)
    {
        if (!node->IsVisible()) return;
        var text = AtkText.Read((AtkTextNode*)node).Trim();
        if (text.Length == 0) return;
        into.Add($"{node->NodeId}='{text}'");
    }

    private unsafe void OnBankUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible)
        {
            _bankAnnounced  = false; // re-announce full summary on reopen
            _lastBankAmount = string.Empty;
            _lastBankMode   = string.Empty;
            return;
        }

        var playerName  = ReadTopText(addon, 10);
        var playerNow   = ReadTopText(addon, 12);
        var playerAfter = ReadTopText(addon, 14);
        var chestName   = ReadTopText(addon, 23);
        var chestNow    = ReadTopText(addon, 24);
        var chestAfter  = ReadTopText(addon, 25);

        var amount = ReadComponentChildText(addon, 32, 5);
        if (string.IsNullOrWhiteSpace(amount)) amount = "0";

        // Not populated yet (window still initialising): wait for real balances.
        if (string.IsNullOrWhiteSpace(playerNow) && string.IsNullOrWhiteSpace(chestNow))
            return;

        var mode = DeriveBankMode(addon, playerNow, playerAfter);

        // First frame after opening: announce the whole picture.
        if (!_bankAnnounced)
        {
            var sb = new StringBuilder(AccessibilityStrings.BankTitle);
            if (mode.Length > 0) sb.Append(", ").Append(mode);
            sb.Append(". ").Append(AccessibilityStrings.BankAmount(amount));
            if (playerName.Length > 0)
                sb.Append(' ').Append(AccessibilityStrings.BankBalance(playerName, playerNow, playerAfter));
            if (chestName.Length > 0)
                sb.Append(' ').Append(AccessibilityStrings.BankBalance(
                    AccessibilityStrings.BankChestOwner(chestName), chestNow, chestAfter));

            var full = sb.ToString();
            _bankAnnounced  = true;
            _lastBankAmount = amount;
            _lastBankMode   = mode;
            _log.Info($"[Bank] Oeffnen: '{full}'");
            _tolk.SpeakInterrupt(full);
            return;
        }

        // Mode toggle (deposit <-> withdraw): short confirmation.
        if (mode.Length > 0 && mode != _lastBankMode)
        {
            _lastBankMode = mode;
            _log.Info($"[Bank] Modus: '{mode}'");
            _tolk.SpeakInterrupt(mode + ".");
            return;
        }

        // Amount changed while typing: echo it plus the resulting player balance.
        if (amount != _lastBankAmount)
        {
            _lastBankAmount = amount;
            var msg = playerName.Length > 0 && !string.IsNullOrWhiteSpace(playerAfter)
                ? AccessibilityStrings.BankAmountWithBalance(amount, playerName, playerAfter)
                : AccessibilityStrings.BankAmount(amount);
            _log.Info($"[Bank] Betrag: '{msg}'");
            _tolk.SpeakInterrupt(msg);
        }
    }

    /// <summary>
    /// Derives the deposit/withdraw label. Primary signal is the player-side
    /// balance change (dump-verified derzeit=id12 / danach=id14 pairing): a
    /// FALLING player balance means gil goes INTO the chest (Hinterlegen), a
    /// RISING one means it is taken OUT (Entnehmen). This is read straight from
    /// game state and is correct whenever an amount is entered. Only when no
    /// amount is pending (both equal) it falls back to the mode checkbox id=28;
    /// that mapping (checked = Entnehmen) is an ASSUMPTION and is logged so a
    /// real test can confirm or flip it.
    /// </summary>
    private unsafe string DeriveBankMode(AtkUnitBase* addon, string playerNow, string playerAfter)
    {
        var now   = ParseGil(playerNow);
        var after = ParseGil(playerAfter);
        if (now >= 0 && after >= 0 && now != after)
            return after < now ? AccessibilityStrings.BankDeposit : AccessibilityStrings.BankWithdraw;

        // Amount 0 / values equal: read the checkbox as a tentative fallback.
        var cb = (AtkComponentCheckBox*)FindTopComponent(addon, 28);
        if (cb == null) return string.Empty;
        var isChecked = cb->IsChecked;
        _log.Info($"[Bank] Modus-Checkbox id=28 IsChecked={isChecked} (Annahme: checked=Entnehmen)");
        return isChecked ? AccessibilityStrings.BankWithdraw : AccessibilityStrings.BankDeposit;
    }

    /// <summary>Parses a German-grouped gil number ("9.824") to a long, or -1.</summary>
    private static long ParseGil(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return -1;
        long v = 0; var any = false;
        foreach (var ch in text)
            if (ch >= '0' && ch <= '9') { v = v * 10 + (ch - '0'); any = true; }
        return any ? v : -1;
    }

    /// <summary>Reads a text node nested inside a top-level component, by both ids.</summary>
    private unsafe string ReadComponentChildText(AtkUnitBase* addon, uint componentId, uint childId)
    {
        var comp = FindTopComponent(addon, componentId);
        if (comp == null) return string.Empty;
        var n = FindChildNode(comp, childId);
        if (n == null || n->Type != NodeType.Text) return string.Empty;
        return AtkText.Read((AtkTextNode*)n).Trim();
    }

    // -- Charaktererstellung: Volk & Geschlecht ----------------------

    // Last announced (race, gender) so PostUpdate only speaks on change.
    private (string Race, string Gender) _lastRaceGender = (string.Empty, string.Empty);
    // Last race announced on mouse hover (MouseOver), separate dedup.
    private string _lastRaceHover = string.Empty;
    // Log the raw gender-symbol codepoints once, to verify the male/female
    // mapping assumption against a real run (symbols are garbled in dumps).
    private bool _raceGenderSymbolsLogged;
    // Log the object table once per RaceGender session to identify the preview actor.
    private bool _previewObjectsLogged;

    /// <summary>
    /// Announces the hovered race on MouseOver. Uses the event target pointer
    /// (verified DC pattern) and cleans the trailing gender glyphs off the
    /// label ("Miqo'te\t glyphs" -> "Miqo'te"). Runs instead of the generic
    /// receive handler, which is skipped for this addon (SpecialUpdateAddons).
    /// </summary>
    private unsafe void OnRaceGenderReceive(AddonEvent type, AddonArgs args)
    {
        if (args is not AddonReceiveEventArgs recv) return;
        var et = (int)recv.AtkEventType;
        if (et != 6 && et != 25) return; // MouseOver / ButtonClick only

        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null) return;
        if (recv.AtkEvent == 0) return;
        var evt = (AtkEvent*)recv.AtkEvent;
        if (!IsReadable(evt)) return;

        var match = FindComponentForEvent(addon, (nint)evt->Node, (nint)evt->Target);
        if (match == 0) return;

        var race = CleanRaceName(ReadFirstTextInComponent((AtkResNode*)match));
        if (string.IsNullOrWhiteSpace(race) || race == _lastRaceHover) return;
        _lastRaceHover = race;
        _tolk.SpeakInterrupt(race);
        _log.Info($"[Accessibility] RaceGender Hover: '{race}'");
    }

    /// <summary>
    /// Announces the currently selected race and gender in _CharaMakeRaceGender
    /// whenever it changes (covers left/right = gender switch and race changes).
    /// Reads the real checked state instead of interpreting the garbled gender
    /// glyphs: each race container (CT=Base) holds two gender checkboxes -
    /// node id=4 (male symbol) and id=3 (female symbol) - verified via dump
    /// 2026-07-09 21:45. IsChecked comes from AtkComponentCheckBox (FFXIVClientStructs).
    /// </summary>
    private unsafe void OnRaceGenderUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible) return;

        var (race, symbolGender, found) = ReadRaceGenderSelection(addon);
        if (!found) return;

        if (race == _lastRaceGender.Race && symbolGender == _lastRaceGender.Gender) return;
        var genderOnly = race == _lastRaceGender.Race && !string.IsNullOrEmpty(_lastRaceGender.Race);
        _lastRaceGender = (race, symbolGender);

        // Gender label from the visible preview model (ground truth). Probe
        // 2026-07-10 10:19: exactly one of 32 models visible, Sex=0, while
        // checkbox id=3 was checked - contradicts the id=4=male assumption.
        // Checkbox mapping stays as fallback when no single model is visible;
        // disagreements are logged so the next run settles the mapping.
        var sex    = GetVisiblePreviewSex();
        var gender = sex switch
        {
            0 => AccessibilityStrings.GenderMale,
            1 => AccessibilityStrings.GenderFemale,
            _ => symbolGender,
        };
        if (sex >= 0 && gender != symbolGender)
            _log.Info($"[Accessibility] RaceGender: Vorschau-Sex={sex} widerspricht Checkbox-Symbol '{symbolGender}' - Vorschau gilt");

        var msg = genderOnly ? gender : $"{race}, {gender}";
        _tolk.SpeakInterrupt(msg);
        FlushPendingRaceDescription(force: true); // headline first, then the text
        _log.Info($"[Accessibility] RaceGender gewählt: Volk='{race}' Geschlecht='{gender}'");
        ProbeDescriptionLocation($"Auswahl:{race}");
    }

    /// <summary>
    /// Finds the race container whose male or female checkbox is checked and
    /// returns (race name, gender, true). Returns (_, _, false) when nothing is
    /// selected yet. GENDER MAPPING ASSUMPTION (test pending, see STATUS.md):
    /// checkbox node id=4 = male, id=3 = female (FFXIV convention, male first).
    /// The raw symbol codepoints are logged once so the run can confirm this.
    /// </summary>
    private unsafe (string Race, string Gender, bool Found) ReadRaceGenderSelection(AtkUnitBase* addon)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || (int)node->Type < 1000) continue;
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null || !IsReadable(comp)) continue;
            if (comp->GetComponentType() != ComponentType.Base) continue;

            AtkComponentCheckBox* male = null, female = null;
            AtkResNode* nameNode = null;
            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                var child = comp->UldManager.NodeList[j];
                if (child == null || (int)child->Type < 1000) continue;
                var cc = ((AtkComponentNode*)child)->Component;
                if (cc == null || cc->GetComponentType() != ComponentType.CheckBox) continue;
                switch (child->NodeId)
                {
                    case 4: male     = (AtkComponentCheckBox*)cc; break;
                    case 3: female   = (AtkComponentCheckBox*)cc; break;
                    case 2: nameNode = child; break;
                }
            }
            if (male == null || female == null) continue;

            if (!_raceGenderSymbolsLogged)
            {
                var mSym = male->AtkComponentButton.ButtonTextNode != null
                    ? AtkText.Read(male->AtkComponentButton.ButtonTextNode) : "?";
                var fSym = female->AtkComponentButton.ButtonTextNode != null
                    ? AtkText.Read(female->AtkComponentButton.ButtonTextNode) : "?";
                _log.Info($"[Accessibility] RaceGender-Symbole: id4(als männlich)='{ToHex(mSym)}' id3(als weiblich)='{ToHex(fSym)}'");
                _raceGenderSymbolsLogged = true;
            }

            if (male->IsChecked || female->IsChecked)
            {
                var race = CleanRaceName(nameNode != null ? GetTextFromNodeTree(nameNode) : string.Empty);

                // Checked state as CHANGE detector (verified in V4.13). The
                // returned label is only the fallback mapping - the caller
                // overrides it with the visible preview model's Sex byte.
                var gender = male->IsChecked ? AccessibilityStrings.GenderMale : AccessibilityStrings.GenderFemale;
                return (race, gender, true);
            }
        }
        return (string.Empty, string.Empty, false);
    }

    /// <summary>
    /// Returns the Sex byte (0=male, 1=female) of the single visible
    /// character-creation preview model, or -1 when not exactly one model is
    /// visible. All 32 race/tribe/sex combinations sit in the object table at
    /// once (verified 2026-07-10: indices 200-231); only the shown one has
    /// DrawObject.IsVisible=true, the hidden 31 carry RenderFlags 0x40
    /// (verified same log: "Vorschau sichtbar: [200] Sex=0 (1 von 32 Pc)").
    /// Struct fields verified via ilspycmd: GameObject.DrawObject@256,
    /// RenderFlags@280, DrawObject.IsVisible. Full dump once per screen,
    /// summary on every call (callers only invoke this on selection changes).
    /// </summary>
    private unsafe int GetVisiblePreviewSex()
    {
        var pcCount  = 0;
        var lastSex  = -1;
        var visible  = new List<string>();
        foreach (var obj in _objectTable)
        {
            if (obj.Address == nint.Zero) continue;
            var chara = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)obj.Address;
            if (chara->ObjectKind != FFXIVClientStructs.FFXIV.Client.Game.Object.ObjectKind.Pc) continue;
            pcCount++;

            var go   = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)obj.Address;
            var draw = go->DrawObject;
            var vis  = draw != null && IsReadable(draw) && draw->IsVisible;
            if (!_previewObjectsLogged)
                _log.Info($"[Accessibility] CharaMake-Objekt[{obj.ObjectIndex}]: Sex={chara->Sex} RenderFlags=0x{(ulong)go->RenderFlags:X} Draw={(draw != null ? 1 : 0)} Sichtbar={vis}");
            if (vis)
            {
                visible.Add($"[{obj.ObjectIndex}] Sex={chara->Sex}");
                lastSex = chara->Sex;
            }
        }
        _previewObjectsLogged = true;
        _log.Info($"[Accessibility] Vorschau sichtbar: {(visible.Count == 0 ? "KEINES" : string.Join(", ", visible))} ({visible.Count} von {pcCount} Pc)");
        return visible.Count == 1 ? lastSex : -1;
    }

    /// <summary>Takes the race name from a glyph-laden label ("Viera\t..."): keeps text up to the first tab/control char.</summary>
    private static string CleanRaceName(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return raw;
        var sb = new StringBuilder();
        foreach (var ch in raw)
        {
            if (ch == '\t' || ch == '\n' || ch == '\r') break;
            // Stop at the gender glyphs / symbols that trail the name
            if (!char.IsLetter(ch) && ch != 32 && ch != 39) break;
            sb.Append(ch);
        }
        return sb.ToString().Trim();
    }

    private static string ToHex(string s) =>
        string.Join(" ", System.Text.Encoding.UTF8.GetBytes(s).Select(b => b.ToString("X2")));

    // -- Charaktererstellung: Volksstamm ------------------------------

    // Dedup state for the tribe screen, reset on addon close.
    private string _lastTribe      = string.Empty;
    private string _lastTribeHover = string.Empty;

    /// <summary>
    /// Announces the hovered tribe/button on MouseOver in _CharaMakeTribe.
    /// Same event-target pattern as OnRaceGenderReceive. Structure from the
    /// F5 dump 2026-07-10 10:20: tribe options are top-level CheckBox
    /// components (node ids 7/6) whose child id=2 text carries the name
    /// ("Hochlaender"/"Wieslaender"); the nested gender-glyph checkboxes
    /// clean to empty strings and are skipped.
    /// </summary>
    private unsafe void OnTribeReceive(AddonEvent type, AddonArgs args)
    {
        if (args is not AddonReceiveEventArgs recv) return;
        var et = (int)recv.AtkEventType;
        if (et != 6 && et != 25) return; // MouseOver / ButtonClick only

        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null) return;
        if (recv.AtkEvent == 0) return;
        var evt = (AtkEvent*)recv.AtkEvent;
        if (!IsReadable(evt)) return;

        var match = FindComponentForEvent(addon, (nint)evt->Node, (nint)evt->Target);
        if (match == 0) return;

        var label = CleanRaceName(ReadFirstTextInComponent((AtkResNode*)match));
        if (string.IsNullOrWhiteSpace(label) || label == _lastTribeHover) return;
        _lastTribeHover = label;
        _tolk.SpeakInterrupt(label);
        _log.Info($"[Accessibility] Tribe Hover: '{label}'");
    }

    /// <summary>
    /// Announces the selected tribe in _CharaMakeTribe when it changes
    /// (up/down navigation). Reads the checked top-level CheckBox component
    /// that carries a real text label.
    /// </summary>
    private unsafe void OnTribeUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible) return;

        var tribe = ReadTribeSelection(addon);
        if (string.IsNullOrEmpty(tribe) || tribe == _lastTribe) return;
        _lastTribe = tribe;
        _tolk.SpeakInterrupt(tribe);
        _log.Info($"[Accessibility] Tribe gewaehlt: '{tribe}'");
        ProbeDescriptionLocation($"Stamm:{tribe}");
    }

    /// <summary>
    /// Finds the checked top-level CheckBox component with a readable label
    /// (>= 2 chars after cleaning - filters the single-glyph gender boxes).
    /// Returns empty when nothing is selected yet (progress shows "? ? ?").
    /// </summary>
    private unsafe string ReadTribeSelection(AtkUnitBase* addon)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || (int)node->Type < 1000) continue;
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null || !IsReadable(comp)) continue;
            if (comp->GetComponentType() != ComponentType.CheckBox) continue;
            if (!((AtkComponentCheckBox*)comp)->IsChecked) continue;

            var label = CleanRaceName(ReadFirstTextInComponent((AtkResNode*)node));
            if (label.Length >= 2) return label;
        }
        return string.Empty;
    }

    /// <summary>
    /// Last spoken Namenstag line — shared by hover, focus rewrite and summary
    /// updates so day navigation does not double-speak the same date.
    /// </summary>
    private string _lastBirthDaySpoken = string.Empty;

    /// <summary>Calendar help from _CharaMakeHelp — spoken once per open.</summary>
    private bool _birthDayHelpSpoken;

    /// <summary>Tick when BirthDay opened — focus must not cut the open help.</summary>
    private long _birthDayOpenedAt;

    /// <summary>
    /// On open: calendar help (CharaMakeHelp id=4) once, then the current date
    /// line — never the bare radio "01" (User 2026-09-19).
    /// </summary>
    private unsafe void OnBirthDayOpen(AddonEvent type, AddonArgs args)
    {
        _lastBirthDaySpoken = string.Empty;
        _birthDayHelpSpoken = false;
        _birthDayOpenedAt = Environment.TickCount64;

        var help = ReadCharaMakeHelpText();
        if (!string.IsNullOrWhiteSpace(help))
        {
            _tolk.SpeakInterrupt(help);
            _birthDayHelpSpoken = true;
            // Help-Handler puffert denselben Text fuer Volk/Stamm — sonst kaeme er
            // gleich nochmal ueber FlushPendingRaceDescription.
            _charaMakeHelp.Clear();
            _lastCharaMakeHelpText = help;
            _lastCharaMakeHelpOwner = "_CharaMakeBirthDay";
            _log.Info($"[Accessibility] BirthDay geoeffnet, Hilfe ({help.Length} Zeichen).");
        }

        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null) return;
        var summary = ReadBirthDaySummary(addon);
        if (string.IsNullOrWhiteSpace(summary)) return;
        _lastBirthDaySpoken = summary;
        // Queue behind help so the calendar explanation is not cut off.
        _tolk.Speak(summary);
        _log.Info($"[Accessibility] BirthDay Start: '{summary}'");
    }

    /// <summary>
    /// MouseOver / click on _CharaMakeBirthDay. Day radios only carry "01".."32";
    /// the human date is top-level Text id=37 ("1. Sonne im 1. Lichtmond", Dump
    /// 2026-09-19). Ok / Zurueck keep their own labels.
    /// </summary>
    private unsafe void OnBirthDayReceive(AddonEvent type, AddonArgs args)
    {
        if (args is not AddonReceiveEventArgs recv) return;
        var et = (int)recv.AtkEventType;
        if (et != 6 && et != 25) return; // MouseOver / ButtonClick

        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null) return;
        if (recv.AtkEvent == 0) return;
        var evt = (AtkEvent*)recv.AtkEvent;
        if (!IsReadable(evt)) return;

        var match = FindComponentForEvent(addon, (nint)evt->Node, (nint)evt->Target);
        if (match == 0) return;

        var label = ReadFirstTextInComponent((AtkResNode*)match).Trim();
        if (string.IsNullOrWhiteSpace(label)) return;

        // Day grid: digits only — speak the full summary instead of "01".
        var spoken = label;
        if (IsBirthDayNumber(label))
        {
            var summary = ReadBirthDaySummary(addon);
            if (!string.IsNullOrWhiteSpace(summary))
                spoken = summary;
        }

        if (spoken == _lastBirthDaySpoken) return;
        _lastBirthDaySpoken = spoken;
        _tolk.SpeakInterrupt(spoken);
        _log.Info($"[Accessibility] BirthDay Fokus: '{spoken}' (Roh='{label}')");
    }

    /// <summary>
    /// When the month dropdown changes the summary without a new day hover,
    /// id=37 updates alone — speak that once.
    /// </summary>
    private unsafe void OnBirthDayUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible) return;

        var summary = ReadBirthDaySummary(addon);
        if (string.IsNullOrWhiteSpace(summary) || summary == _lastBirthDaySpoken) return;
        _lastBirthDaySpoken = summary;
        _tolk.SpeakInterrupt(summary);
        _log.Info($"[Accessibility] BirthDay Zusammenfassung: '{summary}'");
    }

    /// <summary>
    /// Global focus reader lands on day radios with bare "01". Replace with the
    /// summary so opening the window does not speak only the digit.
    /// </summary>
    private unsafe string EnrichBirthDayFocusText(AtkResNode* node, string text)
    {
        if (string.IsNullOrEmpty(text) || !IsBirthDayNumber(text)) return text;
        if (FindAddonNameForNode(node) != "_CharaMakeBirthDay") return text;

        var ptr = _gameGui.GetAddonByName("_CharaMakeBirthDay");
        if (ptr.IsNull) return text;
        var summary = ReadBirthDaySummary((AtkUnitBase*)(nint)ptr);
        if (string.IsNullOrWhiteSpace(summary)) return text;
        // Do not touch _lastBirthDaySpoken — open/receive/update own that flag so
        // the focus path can skip duplicates without silencing first navigation.
        return summary;
    }

    /// <summary>Top-level Text id=37 — full Namenstag line from the dump.</summary>
    private unsafe string ReadBirthDaySummary(AtkUnitBase* addon)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || n->Type != NodeType.Text || n->NodeId != 37) continue;
            if (!n->IsVisible()) continue;
            return AtkText.ReadClean((AtkTextNode*)n).Trim();
        }
        return string.Empty;
    }

    /// <summary>Calendar explanation in _CharaMakeHelp id=4 while Namenstag is open.</summary>
    private unsafe string ReadCharaMakeHelpText()
    {
        var ptr = _gameGui.GetAddonByName("_CharaMakeHelp");
        if (ptr.IsNull) return string.Empty;
        var addon = (AtkUnitBase*)(nint)ptr;
        if (!addon->IsVisible) return string.Empty;
        var node = addon->GetNodeById(4);
        if (node == null || node->Type != NodeType.Text || !node->IsVisible()) return string.Empty;
        return AtkText.ReadClean((AtkTextNode*)node).Trim();
    }

    private static bool IsBirthDayNumber(string label)
    {
        if (label.Length is < 1 or > 2) return false;
        foreach (var c in label)
            if (c is < '0' or > '9') return false;
        return true;
    }

    private string _lastCharaMakeHelpText = string.Empty;
    private string _lastCharaMakeHelpOwner = string.Empty;
    private readonly CharaMakeHelpBuffer _charaMakeHelp = new();

    private string CharaMakeHelpOwner()
    {
        // Class takes precedence during a transition: the shared help pane can
        // still display the previously selected guardian for several frames.
        foreach (var owner in CharaMakeHelpOwners)
            if (IsAddonVisible(owner)) return owner;
        return string.Empty;
    }

    private static readonly string[] CharaMakeHelpOwners =
    [
        "_CharaMakeClassSelector", "_CharaMakeBirthDay", "_CharaMakeRaceGender",
        "_CharaMakeTribe", "_CharaMakeFeature", "_CharaMakeGuardian",
        "_CharaMakeCity", "_CharaMakeWorldServer", "_CharaMakeCharaName",
    ];

    private void OnCharaMakeHelpOpen(AddonEvent type, AddonArgs args)
    {
        // Fresh pane: forget the old text so an unchanged description is
        // announced again when the creation screen is re-entered.
        _lastCharaMakeHelpText = string.Empty;
        _lastCharaMakeHelpOwner = string.Empty;
        _charaMakeHelp.Clear();
    }

    /// <summary>
    /// Announces the race/tribe description whenever _CharaMakeHelp rewrites
    /// its text. The description lives in top-level Text node id=4 (dumps
    /// 2026-07-17 16:31: race "Die Elezen sind stolze Nomaden..." and tribe
    /// "Der Volksstamm der Wieslaender..."). Spoken non-interrupting so it
    /// queues behind the race/gender announcement; the next SpeakInterrupt
    /// (arrowing on) cuts it off.
    /// </summary>
    // AUDIT-PROBE (V4.92): der Handler hatte drei stille Ausstiege, deshalb war
    // aus dem Log nicht ableitbar, WARUM beim Blaettern keine Beschreibung kam
    // (Log 2026-07-18 10:26: Ansage nur beim Oeffnen, danach nie wieder).
    // Der zuletzt geloggte Grund wird gemerkt, damit pro Zustandswechsel genau
    // eine Zeile entsteht statt einer pro Frame.
    private string _lastHelpProbeState = string.Empty;

    private void ProbeHelpState(string state)
    {
        if (state == _lastHelpProbeState) return;
        _lastHelpProbeState = state;
        _log.Info($"[HelpProbe] {state}");
    }

    private unsafe void OnCharaMakeHelpUpdate(AddonEvent type, AddonArgs args)
    {
        var owner = CharaMakeHelpOwner();
        if (owner.Length == 0 || owner == "_CharaMakeClassSelector")
        {
            _charaMakeHelp.Clear();
            _lastCharaMakeHelpText = string.Empty;
            _lastCharaMakeHelpOwner = owner;
            return;
        }
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null) { ProbeHelpState("Addon-Zeiger null"); return; }
        if (!addon->IsVisible) { ProbeHelpState("Addon unsichtbar"); return; }

        var node = addon->GetNodeById(4);
        if (node == null) { ProbeHelpState("Node id=4 fehlt"); return; }
        if (node->Type != NodeType.Text) { ProbeHelpState($"Node id=4 ist kein Text (Type={node->Type})"); return; }
        if (!node->IsVisible()) { ProbeHelpState("Node id=4 unsichtbar"); return; }

        var text = AtkText.ReadClean((AtkTextNode*)node).Trim();
        if (text == _lastCharaMakeHelpText && owner == _lastCharaMakeHelpOwner)
        {
            ProbeHelpState($"Text unveraendert (Laenge {text.Length})");
            return;
        }
        _lastCharaMakeHelpText = text;
        _lastCharaMakeHelpOwner = owner;
        if (string.IsNullOrWhiteSpace(text)) { ProbeHelpState("Text leer"); return; }

        // Namenstag offen: Hilfe gehoert hierher, nicht in den Volk/Stamm-Puffer.
        // PostSetup kann zu frueh greifen (Hilfe noch leer) — dann kommt der Text
        // erst hier (User 2026-09-19: Oeffnen sagt nur "01").
        if (IsAddonVisible("_CharaMakeBirthDay") && !_birthDayHelpSpoken)
        {
            _tolk.SpeakInterrupt(text);
            _birthDayHelpSpoken = true;
            _charaMakeHelp.Clear();
            ProbeHelpState($"BirthDay-Hilfe ({text.Length} Zeichen)");
            _log.Info($"[Accessibility] BirthDay Hilfe (nachgereicht, {text.Length} Zeichen).");

            var birthPtr = _gameGui.GetAddonByName("_CharaMakeBirthDay");
            if (!birthPtr.IsNull)
            {
                var summary = ReadBirthDaySummary((AtkUnitBase*)(nint)birthPtr);
                if (!string.IsNullOrWhiteSpace(summary) && summary != _lastBirthDaySpoken)
                {
                    _lastBirthDaySpoken = summary;
                    _tolk.Speak(summary);
                    _log.Info($"[Accessibility] BirthDay Start (nachgereicht): '{summary}'");
                }
            }
            return;
        }

        // NOT spoken here: _CharaMakeHelp rewrites its text a few milliseconds
        // BEFORE the RaceGender handler announces "<race>, <gender>", and that
        // announcement interrupts (log 2026-07-18 11:08:56.881 description ->
        // .886 interrupt). Buffered instead, so the order is headline first,
        // description after - and the description is never cut off.
        _charaMakeHelp.Queue(owner, text, Environment.TickCount64);
        ProbeHelpState($"gepuffert (Laenge {text.Length})");
        _log.Info($"[Accessibility] CharaMake-Beschreibung: '{TolkService.Sanitize(text)}'");
    }

    /// <summary>Speaks a buffered description. Called right after the
    /// "<race>, <gender>" headline; the frame tick flushes it as a fallback when
    /// no headline follows (e.g. the window just opened, or the tribe step where
    /// the description arrives on its own).</summary>
    private void FlushPendingRaceDescription(bool force = false)
    {
        if (!_charaMakeHelp.HasPending) return;
        var text = _charaMakeHelp.Take(CharaMakeHelpOwner(), ReadCharaMakeHelpText(),
            Environment.TickCount64, force);
        if (text.Length > 0) _tolk.Speak(text);
    }

    /// <summary>
    /// AUDIT-PROBE (V4.92): sucht den Beschreibungstext in ALLEN sichtbaren
    /// CharaMake-Addons. Wird bei jedem Wechsel von Volk/Volksstamm einmal
    /// aufgerufen und loggt jeden sichtbaren Text-Node ab 40 Zeichen mit
    /// Addon-Name und Node-Id. Damit ist belegbar, wo die Beschreibung beim
    /// Blaettern wirklich steht - statt zu vermuten, dass sie weiter in
    /// _CharaMakeHelp id=4 landet.
    /// </summary>
    private unsafe void ProbeDescriptionLocation(string trigger)
    {
        var mgr = RaptureAtkUnitManager.Instance();
        if (mgr == null) return;

        var found = 0;
        for (var u = 0; u < mgr->AllLoadedUnitsList.Count && u < 256; u++)
        {
            var a = mgr->AllLoadedUnitsList.Entries[u].Value;
            if (a == null) continue;
            var name = a->NameString;
            if (!name.Contains("CharaMake", StringComparison.Ordinal)) continue;

            var vis = a->IsVisible;
            var nodes = a->UldManager.NodeListCount;
            for (var i = 0; i < nodes; i++)
            {
                var n = a->UldManager.NodeList[i];
                if (n == null || n->Type != NodeType.Text) continue;
                var t = AtkText.Read((AtkTextNode*)n).Trim();
                if (t.Length < 40) continue;
                found++;
                var head = t.Length > 60 ? t[..60] : t;
                _log.Info($"[DescProbe/{trigger}] {name} (sichtbar={vis}) id={n->NodeId} " +
                          $"nodeVis={n->IsVisible()} len={t.Length}: '{TolkService.Sanitize(head)}'");
            }
        }
        if (found == 0)
            _log.Info($"[DescProbe/{trigger}] KEIN Textknoten ab 40 Zeichen in irgendeinem CharaMake-Addon gefunden.");
    }

    // -- Textfeld-Echo (Charaktererstellung: Kommentar beim Speichern) --

    private string _lastTextInputEcho = string.Empty;

    private void OnCharaMakeInputOpen(AddonEvent type, AddonArgs args)
        => _lastTextInputEcho = string.Empty;

    /// <summary>
    /// Typing echo for the comment field of "Charakterdaten speichern"
    /// (CharaMakeDataInputString, dump 2026-07-17 17:42). Reads the
    /// TextInput component's EvaluatedString (AtkComponentInputBase @224,
    /// ilspycmd 2026-07-17) each frame and speaks the difference: typed
    /// characters, deleted characters ("X gelöscht"), or the full new text
    /// after a mid-string edit.
    /// </summary>
    private unsafe void OnCharaMakeInputUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible) return;

        var input = FindTextInput(addon);
        if (input == null) return;

        var text = input->AtkComponentInputBase.EvaluatedString.ToString();
        if (text == _lastTextInputEcho) return;
        SpeakTextEchoDiff(_lastTextInputEcho, text);
        _lastTextInputEcho = text;
        _log.Info($"[Echo] Textfeld: '{TolkService.Sanitize(text)}'");
    }

    // -- Chat-Senden: Tipp-Echo im Chat-Eingabefeld ------------------
    // Der ChatLog ist IMMER sichtbar; das Eingabefeld nimmt nur nach dem
    // Oeffnen (Enter) Text an. Gate: AddonChatLog.TextInput->IsActive
    // (ilspycmd 2026-07-17: AtkComponentTextInput.IsActive, AddonChatLog.
    // TextInput @608). Text aus EvaluatedString wie beim CharaMake-Feld.
    // Senden/Kanalwechsel bleibt spieleigen - wir sagen nur an.
    // Kanal-Name: RaptureShellModule.ChatType (@4048) ist der aktive Kanal,
    // aber die int->Name-Zuordnung ist noch UNVERIFIZIERT (nur der Agent-
    // Enum Say/Party/Alliance ist gesichert, und er teilt sich die Nummerierung
    // moeglicherweise NICHT mit ChatType). Darum wird der Rohwert nur geloggt
    // und noch NICHT gesprochen - die Kanal-Ansage folgt nach dem Test.

    private string _lastChatEcho = string.Empty;
    private bool   _chatInputWasActive;
    private string _lastChatChannel = string.Empty;

    /// <summary>
    /// True while the game's chat input box is accepting text
    /// (AddonChatLog.TextInput-&gt;IsActive). Used to mute the generic focus
    /// reader while the dedicated echo handles the field.
    /// </summary>
    public unsafe bool IsChatInputActive()
    {
        var ptr = _gameGui.GetAddonByName("ChatLog");
        if (ptr.IsNull) return false;
        var input = ((AddonChatLog*)(nint)ptr)->TextInput;
        return input != null && input->IsActive;
    }

    /// <summary>
    /// Typing echo for the game's chat input (AddonChatLog.TextInput). Fires
    /// every frame while the chat log is visible, but only speaks while the
    /// input is active. Announces "Chat-Eingabe" on open and speaks the diff
    /// (chars / "X gelöscht" / "leer") via SpeakTextEchoDiff while typing.
    /// </summary>
    private unsafe void OnChatLogUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AddonChatLog*)(nint)args.Addon;
        if (addon == null) return;
        AnnounceHudChatTab(addon);

        if (!_config.EchoChatInput) return;
        var input = addon->TextInput;
        if (input == null) return;

        if (!input->IsActive)
        {
            if (_chatInputWasActive)
            {
                _chatInputWasActive = false;
                _lastChatEcho       = string.Empty;
                _lastChatChannel    = string.Empty;
            }
            return;
        }

        var text    = input->AtkComponentInputBase.EvaluatedString.ToString();
        var channel = ReadChatChannel(addon);
        ProbeChatChannelId(channel);

        if (!_chatInputWasActive)
        {
            _chatInputWasActive = true;
            _lastChatEcho       = text;
            _lastChatChannel    = channel;
            var head = channel.Length > 0
                ? AccessibilityStrings.ChatInputWithChannel(channel)
                : AccessibilityStrings.ChatInput;
            _tolk.SpeakInterrupt(text.Length > 0 ? $"{head}, {text}" : head);
            _log.Info($"[Chat] Eingabe offen. Kanal='{channel}' Inhalt='{TolkService.Sanitize(text)}'");
            return;
        }

        // Kanalwechsel waehrend des Tippens (Tab/Alt+Taste): ansagen.
        if (channel.Length > 0 && channel != _lastChatChannel)
        {
            _lastChatChannel = channel;
            _tolk.SpeakInterrupt(channel);
            _log.Info($"[Chat] Kanalwechsel: '{channel}'");
        }

        if (text != _lastChatEcho)
        {
            // Mirror the full current line to the braille display (silent) so a
            // braille reader can read back exactly what they typed (user
            // 2026-07-25). Independent of EchoTypedCharacters: that flag only
            // governs the SPOKEN per-character echo below, which stays off.
            _tolk.Braille(text);
            SpeakTextEchoDiff(_lastChatEcho, text);
            _lastChatEcho = text;
            _log.Info($"[Chat] Echo: '{TolkService.Sanitize(text)}'");
        }
    }

    /// <summary>Tab index the chat window showed on the previous frame, -1
    /// before the first frame. Kept current on every frame, so only a change
    /// made while the cursor is in the chat window is spoken.</summary>
    private int _hudChatTabIndex = -1;

    /// <summary>
    /// Speaks the new tab when Numpad7 / Numpad9 switch it while Numpad1 has put
    /// the cursor in the chat window ([ChatProbe] 2026-10-11 14:07:11 / 14:07:14:
    /// TabIndex 0 -> 2 -> 0 of 3, wrapping, nothing spoken). The new chat system
    /// already follows the tab on its own (Plugin.FollowChatTab), so this only
    /// speaks while the legacy system is the one talking.
    /// </summary>
    private unsafe void AnnounceHudChatTab(AddonChatLog* chat)
    {
        int index = chat->TabIndex;
        if (index == _hudChatTabIndex) return;
        var first = _hudChatTabIndex < 0;
        _hudChatTabIndex = index;
        if (first || !_config.UseLegacyChatSystem || !IsChatWindowFocused()) return;

        if (index >= chat->TabCount)
        {
            _log.Warning($"[HudFocus] Chat-Reiter {index} ausserhalb TabCount={chat->TabCount}.");
            return;
        }
        var name = TolkService.Sanitize(chat->TabNames[index].ToString()).Trim();
        var frame = GameFrame();
        _log.Info($"[HudFocus] Chat-Reiter {index + 1}/{chat->TabCount} '{name}'");
        if (name.Length == 0) return;
        _hudChatTabSpeech = AccessibilityStrings.ChatLogTab(name, index + 1, chat->TabCount);
        _hudChatTabFrame  = frame;
        _tolk.SpeakInterrupt(_hudChatTabSpeech);
    }

    /// <summary>Last spoken tab announcement and the game frame it was made in.</summary>
    private string _hudChatTabSpeech = string.Empty;
    private uint   _hudChatTabFrame  = uint.MaxValue;

    /// <summary>
    /// Switching the tab from inside the message panel also moves the game's
    /// cursor back to the input field ([ChatProbe] 14:38:32: FocusStop on the
    /// panel, then the focus line 7 ms after the tab line). The focus speech
    /// interrupted the tab name, so a focus change in the SAME game frame as a
    /// tab change carries the tab name in front. Same frame measured for all
    /// three tabs (log 2026-10-11 14:42:16, 14:42:50, 14:43:12).
    /// </summary>
    private string PrefixSameFrameChatTab(string focusAddon, string text)
    {
        if (HudRegionKey(focusAddon) != "ChatLog" || _hudChatTabSpeech.Length == 0) return text;
        if (GameFrame() != _hudChatTabFrame) return text;
        return AccessibilityStrings.HudRegionWith(_hudChatTabSpeech, text);
    }

    /// <summary>The game's frame counter (Framework.FrameCounter).</summary>
    private static unsafe uint GameFrame()
    {
        var fw = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
        return fw == null ? 0 : fw->FrameCounter;
    }

    /// <summary>
    /// Whether the game's cursor is in the chat window - its bar or its message
    /// panel. Only the LAST entry of the focused-units list counts: ChatLog can
    /// stay in the list while the cursor is elsewhere ([ChatProbe] 2026-10-11
    /// 14:33:15 "[ChatLog,ScenarioTree]", 14:33:16 "[ChatLog,InputString]"),
    /// and every logged list ended with the window the cursor was in.
    /// </summary>
    private static unsafe bool IsChatWindowFocused()
    {
        var mgr = RaptureAtkUnitManager.Instance();
        if (mgr == null) return false;
        var list = mgr->AtkUnitManager.FocusedUnitsList;
        var count = Math.Min((int)list.Count, list.Entries.Length);
        if (count == 0) return false;
        var unit = list.Entries[count - 1].Value;
        if (unit == null) return false;
        var name = unit->NameString;
        return name == "ChatLog" || name.StartsWith("ChatLogPanel_", StringComparison.Ordinal);
    }

#if DEBUG
    // Last ChatType value the probe logged, so it writes one line per change.
    // Inside the same #if as its only user - a release build would otherwise
    // carry a field nothing reads.
    private int _lastProbedChatType = int.MinValue;
#endif

    /// <summary>
    /// Debug probe: pairs RaptureShellModule.ChatType (the numeric send channel)
    /// with the channel LABEL the game displays. The int-&gt;channel mapping is
    /// undocumented, and it is the one thing missing before the mod can switch
    /// channels itself via ChangeChatChannel (user wish 2026-08-02: write into
    /// the channel whose history you are reading). Guessing it would mean sending
    /// a player's message to the wrong channel, so it gets measured instead:
    /// switch channels a few times with /p, /s, /sh, /fc and every pair lands in
    /// the log. Called while the chat input is open, where the label is filled.
    /// </summary>
    private unsafe void ProbeChatChannelId(string label)
    {
#if DEBUG
        var ui = UIModule.Instance();
        if (ui == null) return;
        var shell = ui->GetRaptureShellModule();
        if (shell == null) return;

        if (shell->ChatType == _lastProbedChatType) return;
        _lastProbedChatType = shell->ChatType;
        _log.Info($"[ChatTypeProbe] ChatType={shell->ChatType} Label='{label}' " +
                  $"TellName='{shell->TellName}' TellWorld='{shell->TellWorld}'");
#endif
    }

    /// <summary>
    /// The current send channel's label as the game renders it
    /// (AddonChatLog.CurrentChannelTextNode @335, ilspycmd 2026-07-17) -
    /// localized and always correct, so no int-&gt;name mapping is needed.
    /// Sanitized (strips glyph/icon prefixes) and trimmed.
    /// </summary>
    private static unsafe string ReadChatChannel(AddonChatLog* addon)
    {
        var node = addon->CurrentChannelTextNode;
        if (node == null) return string.Empty;
        return TolkService.Sanitize(AtkText.Read(node)).Trim();
    }

    /// <summary>
    /// Speaks the change between two text-field states: the appended
    /// characters when typing, "X gelöscht" when deleting a trailing run,
    /// "leer" when cleared, or the full new text after a mid-string edit.
    /// </summary>
    private void SpeakTextEchoDiff(string old, string @new)
    {
        // User wish 2026-07-22: do not read the typed characters. Gated here so
        // ALL typing echoes (chat, name field, comment field) fall silent at
        // once, while their callers still update state and still speak the
        // context (field label, "Chat-Eingabe", channel) around this call.
        if (!_config.EchoTypedCharacters) return;

        if (@new.Length == 0)
            _tolk.SpeakInterrupt(AccessibilityStrings.InputEmpty);
        else if (@new.Length > old.Length && @new.StartsWith(old, StringComparison.Ordinal))
            _tolk.SpeakInterrupt(@new[old.Length..]);
        else if (old.Length > @new.Length && old.StartsWith(@new, StringComparison.Ordinal))
            _tolk.SpeakInterrupt(AccessibilityStrings.Deleted(old[@new.Length..]));
        else
            _tolk.SpeakInterrupt(@new);
    }

    /// <summary>First top-level TextInput component of an addon.</summary>
    private static unsafe AtkComponentTextInput* FindTextInput(AtkUnitBase* addon)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || (int)node->Type < 1000) continue;
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null) continue;
            if (comp->GetComponentType() == ComponentType.TextInput)
                return (AtkComponentTextInput*)comp;
        }
        return null;
    }

    // -- Namenseingabe (Vorname/Nachname) ----------------------------

    private nint   _lastNameFieldPtr;
    private string _lastNameFieldEcho = string.Empty;

    private void OnCharaMakeNameOpen(AddonEvent type, AddonArgs args)
    {
        _lastNameFieldPtr  = 0;
        _lastNameFieldEcho = string.Empty;
    }

    /// <summary>
    /// True while the global keyboard focus sits inside a visible name-entry
    /// TextInput of _CharaMakeCharaName. Used to mute the generic focus reader
    /// (it would otherwise announce the character counter under the cursor).
    /// </summary>
    private unsafe bool IsFocusInsideNameField(AtkResNode* focused)
    {
        var ptr = _gameGui.GetAddonByName("_CharaMakeCharaName");
        if (ptr.IsNull) return false;
        var addon = (AtkUnitBase*)(nint)ptr;
        if (!addon->IsVisible) return false;
        return FindFocusedNameField(addon, focused) != null;
    }

    /// <summary>
    /// Announces the focused name field's label (Vorname/Nachname) on field
    /// change and echoes typing within the focused field. Two visible
    /// TextInputs, each with its own top-level label text beside it (dump
    /// 2026-07-17 17:57). The label is paired by physical proximity (nearest
    /// short top-level text), which is robust to node order and language.
    /// </summary>
    private unsafe void OnCharaMakeNameUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible) return;

        var stage = AtkStage.Instance();
        var focused = stage != null && stage->AtkInputManager != null
            ? stage->AtkInputManager->FocusedNode : null;
        if (focused == null) { _lastNameFieldPtr = 0; return; }

        var field = FindFocusedNameField(addon, focused);
        if (field == null) { _lastNameFieldPtr = 0; return; }

        var input   = (AtkComponentTextInput*)((AtkComponentNode*)field)->Component;
        var content = input->AtkComponentInputBase.EvaluatedString.ToString();

        if ((nint)field != _lastNameFieldPtr)
        {
            _lastNameFieldPtr  = (nint)field;
            _lastNameFieldEcho = content;
            var label = FindNameFieldLabel(addon, field);
            var msg   = content.Length > 0 ? $"{label}, {content}" : label;
            _tolk.SpeakInterrupt(msg);
            _log.Info($"[Name] Feld id={field->NodeId} Label='{label}' Inhalt='{TolkService.Sanitize(content)}'");
            return;
        }

        if (content != _lastNameFieldEcho)
        {
            SpeakTextEchoDiff(_lastNameFieldEcho, content);
            _lastNameFieldEcho = content;
            _log.Info($"[Name] Echo id={field->NodeId}: '{TolkService.Sanitize(content)}'");
        }
    }

    /// <summary>
    /// The visible top-level TextInput component node of the name-entry addon
    /// that contains (or is) the focused node, or null. The invisible
    /// alternate-input TextInputs are skipped.
    /// </summary>
    private static unsafe AtkResNode* FindFocusedNameField(AtkUnitBase* addon, AtkResNode* focused)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || (int)node->Type < 1000 || !node->IsVisible()) continue;
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null || comp->GetComponentType() != ComponentType.TextInput) continue;
            if ((nint)node == (nint)focused) return node;
            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                if ((nint)comp->UldManager.NodeList[j] == (nint)focused) return node;
            }
        }
        return null;
    }

    /// <summary>
    /// Label of a name field = the nearest visible short top-level text node
    /// (2..20 chars, no "/" so counters are excluded). Proximity uses the
    /// field's own X/Y; labels and fields share the addon root as parent, so
    /// their coordinates are directly comparable.
    /// </summary>
    private unsafe string FindNameFieldLabel(AtkUnitBase* addon, AtkResNode* field)
    {
        var fx = field->X;
        var fy = field->Y;
        var best = string.Empty;
        var bestDist = float.MaxValue;
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || n->Type != NodeType.Text || !n->IsVisible()) continue;
            var t = AtkText.Read((AtkTextNode*)n).Trim();
            if (t.Length is < 2 or > 20 || t.Contains('/')) continue;
            var dx = n->X - fx;
            var dy = n->Y - fy;
            var dist = dx * dx + dy * dy;
            if (dist < bestDist) { bestDist = dist; best = t; }
        }
        return best;
    }

    // -- Tastatur-Navigation -----------------------------------------

    // isHorizontal=true f�r Links/Rechts, false f�r Hoch/Runter
    public void Navigate(int delta, bool isHorizontal)
    {
        // Aussehen-Picker der Charaktererstellung zuerst: das Spiel ignoriert
        // Pfeiltasten in den Icon-/Farb-Rastern komplett (Log 2026-07-17
        // 17:24:47: alle vier Pfeile gedrueckt, kein ListProbe-/Focus-Wechsel)
        // - hier navigiert das Plugin die Liste selbst (alle Pfeile = +-1).
        unsafe
        {
            if (TryNavigateCharaMakePicker(delta)) return;
        }

        // SelectYesno: nur Links/Rechts navigieren Ja?Nein
        // Hoch/Runter passieren durch � das Spiel navigiert nativ
        if (!isHorizontal) return;
        unsafe
        {
            var ynPtr = _gameGui.GetAddonByName("SelectYesno");
            if (!ynPtr.IsNull && ((AtkUnitBase*)(nint)ynPtr)->IsVisible)
            {
                MoveYesNoFocus(delta);
            }
        }
    }

    public unsafe void NavigateGamepad(int delta)
    {
        // Native D-pad movement is announced by the actual focus reader.
    }

    /// <summary>
    /// Arrow-key navigation for the character-creation icon/colour pickers
    /// (CMFIcon*/CMFColor*). The game ignores arrow keys in these grids
    /// (log 2026-07-17 17:24: no index/focus movement on any arrow), so the
    /// plugin moves the selection itself: SelectItem(idx, dispatchEvent:true)
    /// is the game's own selection path (ilspycmd 2026-07-17) - the dispatch
    /// lets the addon react like on a mouse click (preview update).
    /// Returns false when no CMF picker with entries is visible - the caller
    /// continues with the other navigation branches.
    /// </summary>
    private unsafe bool TryNavigateCharaMakePicker(int delta)
    {
        if (!IsAddonVisible("_CharaMakeTitle")) return false;

        // Only when the picker itself is the TOPMOST menu: with another
        // window on top (log 17:42: stack [BgSelector, CMFIconHair,
        // CharaMakeDataExport]) arrows must NOT move the hidden picker list.
        if (_menuStack.Count > 0 && !_menuStack.Peek().Name.StartsWith("CMF", StringComparison.Ordinal))
            return false;

        // Active picker = the top-of-stack CMF menu when visible and
        // populated; fallback: scan all loaded units. Inactive pickers stay
        // loaded with 0 entries (log 17:23:52), so the count check
        // disambiguates.
        AtkUnitBase* addon = null;
        AtkComponentList* list = null;
        string pickerName = string.Empty;
        if (_menuStack.Count > 0)
        {
            var topName = _menuStack.Peek().Name;
            var p = _gameGui.GetAddonByName(topName);
            if (!p.IsNull)
            {
                var a = (AtkUnitBase*)(nint)p;
                if (a->IsVisible)
                {
                    var l = FindListInAddon(a);
                    if (l != null && GetListEntryCount(l) > 0)
                    {
                        addon = a; list = l; pickerName = topName;
                    }
                }
            }
        }
        if (list == null)
        {
            var mgr = RaptureAtkUnitManager.Instance();
            if (mgr == null) return false;
            for (var u = 0; u < mgr->AllLoadedUnitsList.Count && u < 256; u++)
            {
                var a = mgr->AllLoadedUnitsList.Entries[u].Value;
                if (a == null || !a->IsVisible) continue;
                var n = a->NameString;
                if (!n.StartsWith("CMF", StringComparison.Ordinal)) continue;
                var l = FindListInAddon(a);
                if (l == null || GetListEntryCount(l) <= 0) continue;
                addon = a; list = l; pickerName = n;
                break;
            }
        }
        if (list == null) return false;

        var count = GetListEntryCount(list);
        var cur   = list->SelectedItemIndex;
        var next  = cur < 0
            ? (delta > 0 ? 0 : count - 1)
            : Math.Clamp(cur + delta, 0, count - 1);

        list->SelectItem(next, true);
        list->ScrollToItem((short)next);

        var text = AccessibilityStrings.Counter(next + 1, count);
        // Prime the list tracker's dedup so the Sel change is not re-announced.
        _lastListAnnounce[pickerName] = $"{next}|{text}";
        _tolk.SpeakInterrupt(text);
        _log.Info($"[CMF] Picker-Navigation: {pickerName} {cur} -> {next} (SelectItem dispatch=true)");
        return true;
    }

    public unsafe void ConfirmYesNo() => ConfirmFocusedYesNo();

    public unsafe void AnnounceContextHelp()
    {
        if (IsAddonVisible("SelectYesno")) { _tolk.SpeakInterrupt(AccessibilityStrings.DialogHelp); return; }
        if (IsAddonVisible("SystemMenu")) { _tolk.SpeakInterrupt(AccessibilityStrings.SystemMenuHelp); return; }
        if (IsSystemVolumeEditing)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.SystemVolumeEditInstructions);
            return;
        }
        if (IsTableReading)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.TableInstructions);
            return;
        }
        if (IsAddonVisible("Character") || IsAddonVisible("ActionMenu"))
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.TableHint(AccessibilityStrings.SpokenKeyLabel(_config.KeyReadTable))
                + " " + AccessibilityStrings.TableInstructions
                + (IsAddonVisible("ActionMenu") ? " " + AccessibilityStrings.ActionReadHint(AccessibilityStrings.SpokenKeyLabel(_config.KeyReadUI)) : ""));
            return;
        }
        if (IsAddonVisible("Shop"))
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.ShopQuantityEntryHint(AccessibilityStrings.SpokenKeyLabel(_config.KeyShopQuantity))
                + " " + AccessibilityStrings.ShopQuantityInstructions);
            return;
        }
        unsafe
        {
            if (FindFocusedButton() != null) { _tolk.SpeakInterrupt(AccessibilityStrings.FocusedButtonHelp); return; }
        }
        _activeScreenContext = GetCurrentScreenContext();
        var text = _activeScreenContext switch
        {
            ScreenContext.Title        => AccessibilityStrings.HelpForTitle,
            ScreenContext.TitleMenu    => AccessibilityStrings.HelpForTitleMenu,
            ScreenContext.ConfigSystem => AccessibilityStrings.HelpForConfigSystem,
            _                          => AccessibilityStrings.NoHelpAvailable,
        };
        _tolk.SpeakInterrupt(text);
    }

    public void HandleEscapeKey()
    {
        var ctx = GetCurrentScreenContext();
        if (ctx == ScreenContext.ConfigSystem)
        {
            _csPendingSave = false; // Escape = verwerfen
            _tolk.SpeakInterrupt(AccessibilityStrings.Back);
            return;
        }
        if (ctx != ScreenContext.TitleMenu) return;
        _activeScreenContext = ScreenContext.TitleMenu;
        _tolk.SpeakInterrupt(AccessibilityStrings.Back);
    }

    public unsafe void HandleConfirmKey()
    {
        if (IsChatInputActive()) return;
        var yesNoPtr = _gameGui.GetAddonByName("SelectYesno");
        if (!yesNoPtr.IsNull && ((AtkUnitBase*)(nint)yesNoPtr)->IsVisible)
        {
            ConfirmYesNo();
            return;
        }

        if (TryPressFocusedButton()) return;
        var titleMenuPtr = _gameGui.GetAddonByName("_TitleMenu");
        if (!titleMenuPtr.IsNull && ((AtkUnitBase*)(nint)titleMenuPtr)->IsVisible)
        {
            var selection = GetTitleMenuSelection((AtkUnitBase*)(nint)titleMenuPtr);
            if (!string.IsNullOrWhiteSpace(selection.Item))
            {
                _activeScreenContext = ScreenContext.TitleMenu;
                RememberTitleMenuSelection(selection.Item, selection.Index);
                // Native Enter handles this list. Hearing its name alone is not
                // evidence that the game has accepted the selected action.
                _tolk.SpeakInterrupt(selection.Item);
            }
            return;
        }

        // Content-Tutorial popup ("Inhaltsführer", e.g. arena unlock): the only
        // way out is its "Schließen" button - the game ignores Escape here,
        // which is exactly why a blind user got stuck (report 2026-07-23).
        var tutorialPtr = _gameGui.GetAddonByName("ContentsTutorial");
        if (!tutorialPtr.IsNull && ((AtkUnitBase*)(nint)tutorialPtr)->IsVisible)
        {
            AdvanceOrCloseContentsTutorial((AtkUnitBase*)(nint)tutorialPtr);
            return;
        }

        // Anfänger-Arena Übungsauswahl: Enter starts the selected exercise via
        // its main action button (id=9 "Beginnen"/"Übung wiederholen").
        var arenaPtr = _gameGui.GetAddonByName("BeginnersMansionProblem");
        if (!arenaPtr.IsNull && ((AtkUnitBase*)(nint)arenaPtr)->IsVisible)
        {
            var arena    = (AtkUnitBase*)(nint)arenaPtr;
            var beginBtn = arena->GetNodeById(9);
            if (beginBtn != null && DispatchClick(beginBtn))
            {
                _lastArenaText = string.Empty;
                _tolk.SpeakInterrupt(AccessibilityStrings.ExerciseStarted);
            }
            else
            {
                _tolk.SpeakInterrupt(AccessibilityStrings.BeginButtonNotResponding);
            }
            return;
        }

        // Enter on a focused ConfigSystem category tab: activate it (the
        // keyboard focus alone never switches the page; user 2026-07-16).
        if (TryActivateFocusedConfigTab()) return;

        // Marktbrett (ItemSearch): Fokus allein fuellt die Trefferliste nicht
        // (Log 2026-09-15 21:48–49). Enter = Kategorie klicken bzw. RunSearch.
        if (TryActivateFocusedItemSearch()) return;

        // Kontextmenü (z. B. "Gruppen suchen" aus der Inhaltssuche): Fokus allein
        // lässt SelectedItemIndex bei -1 (Dump 2026-09-20 ListLen=3 Sel=-1);
        // Spiel-OK öffnet dann LookingForGroup nicht (dalamud.log 22:23).
        if (TryActivateFocusedContextMenu()) return;

        // Ok buttons in lobby / character creation (tribe screen, DC map,
        // name dialog, ...): dispatch the button's real click event.
        PressFocusedOk();
    }

    /// <summary>
    /// If a visible <c>ContextMenu</c> has keyboard focus on a row but
    /// <c>SelectedItemIndex</c> is unset, select that row so the game's OK
    /// (Numpad0) can activate it. Does not swallow keys and does not click —
    /// measured regression 2026-09-21: swallowing Numpad0 broke quest accept.
    /// </summary>
    public unsafe void EnsureFocusedContextMenuSelected()
    {
        if (!TryGetFocusedContextMenuRow(out var list, out var idx, out _))
            return;
        if (list->SelectedItemIndex == idx) return;
        list->SelectItem(idx, false);
        _log.Info($"[ContextMenu] Auswahl vorbereitet: Sel -> {idx} (für Spiel-OK).");
    }

    /// <summary>Uses only the game's offered "Place in Armoury Chest" menu row
    /// for the exact physical bag slot. The game chooses the destination section.</summary>
    public unsafe ArmouryMenuActionResult TryPlaceContextItemInArmoury(
        InventoryType source, ushort slot, uint itemId, uint ownerAddonId, bool finishWaiting)
    {
        var ptr = _gameGui.GetAddonByName("ContextMenu");
        if (ptr.IsNull) return ArmouryMenuActionResult.NotReady;
        var addon = (AtkUnitBase*)(nint)ptr;
        var agent = AgentInventoryContext.Instance();
        if (addon == null || !addon->IsVisible || agent == null ||
            agent->TargetInventorySlot == null || agent->ContextCallbackInfos == null)
            return ArmouryMenuActionResult.NotReady;

        if (agent->OwnerAddonId != ownerAddonId ||
            agent->TargetInventoryId != source || agent->TargetInventorySlotId != slot ||
            agent->TargetInventorySlot->GetItemId() != itemId)
            return ArmouryMenuActionResult.WrongItem;

        var list = FindListInAddon(addon);
        if (list == null || agent->ContextItemCount <= 0)
            return ArmouryMenuActionResult.NotReady;

        var count = agent->ContextItemCount;
        // The ContextMenu addon can be visible before its list has any rows.
        // Keep waiting instead of treating that frame as a missing command.
        if (count <= 0 || count > 32 || GetListEntryCount(list) != count)
            return ArmouryMenuActionResult.NotReady;

        var englishAddons = _data.GetExcelSheet<Lumina.Excel.Sheets.Addon>(ClientLanguage.English);
        var gameLabel = _data.GetExcelSheet<Lumina.Excel.Sheets.Addon>()
            .GetRowOrDefault(1387)?.Text.ExtractText() ?? string.Empty;
        var rows = new ArmouryMenuRow[count];
        for (var i = 0; i < count; i++)
        {
            var disabled = agent->IsContextItemDisabled(i);
            var displayed = TolkService.Sanitize(ReadListItemText(list, i)).Trim();
            var labelId = agent->ContextCallbackInfos[i].LabelId;
            var english = labelId != 0
                ? englishAddons.GetRowOrDefault(labelId)?.Text.ExtractText().Trim() ?? string.Empty
                : string.Empty;
            rows[i] = new ArmouryMenuRow(labelId, disabled, displayed, english);
        }

        var result = ArmouryTransferRules.SelectCommand(rows, gameLabel, Loc.IsRussian, finishWaiting, out var match);
        if (result != ArmouryMenuActionResult.Requested)
        {
            if (result == ArmouryMenuActionResult.NotReady) return result;
            var menuRows = new List<string>(count);
            for (var i = 0; i < count; i++)
            {
                var labelId = agent->ContextCallbackInfos[i].LabelId;
                var english = labelId != 0
                    ? englishAddons.GetRowOrDefault(labelId)?.Text.ExtractText().Trim() ?? string.Empty
                    : string.Empty;
                menuRows.Add($"{i}: label={labelId}, disabled={agent->IsContextItemDisabled(i)}, " +
                             $"shown='{TolkService.Sanitize(ReadListItemText(list, i)).Trim()}', english='{english}'");
            }
            _log.Warning($"[ArmouryBulk] Kein benutzbarer Arsenalbefehl für {itemId} aus {source}/{slot}; " +
                         $"ContextItemCount={agent->ContextItemCount}, ListLength={GetListEntryCount(list)}; " +
                         string.Join(" | ", menuRows));
            return ArmouryMenuActionResult.Unavailable;
        }

        var values = stackalloc AtkValue[5];
        values[0].SetInt(0);
        values[1].SetInt(match);
        values[2].SetUInt(0);
        values[3].SetInt(0);
        values[4].SetInt(0);
        addon->FireCallback(5, values);
        agent->AgentInterface.Hide();
        addon->Hide(false, true, 0);
        _log.Info($"[ArmouryBulk] Spielbefehl für {itemId} aus {source}/{slot} ausgeführt, Menüzeile {match}.");
        return ArmouryMenuActionResult.Requested;
    }

    /// <summary>
    /// Activates the focused <c>ContextMenu</c> list row via
    /// <c>SelectItem(idx, dispatchEvent: true)</c> (and a click fallback).
    /// Used from Enter (<see cref="HandleConfirmKey"/>) only — Numpad0 must
    /// stay with the game (quest accept etc.).
    /// </summary>
    /// <returns>True when a ContextMenu row was activated.</returns>
    public unsafe bool TryActivateFocusedContextMenu()
    {
        if (!TryGetFocusedContextMenuRow(out var list, out var idx, out var label))
            return false;

        var prevSel = list->SelectedItemIndex;
        list->SelectItem(idx, true);

        var stage = AtkStage.Instance();
        var focus = stage != null && stage->AtkInputManager != null
            ? stage->AtkInputManager->FocusedNode
            : null;
        AtkResNode* rowNode = focus;
        var clicked = false;
        for (var up = 0; up < 8 && rowNode != null; up++)
        {
            if ((int)rowNode->Type >= 1000)
            {
                var comp = ((AtkComponentNode*)rowNode)->Component;
                if (comp != null && comp->GetComponentType() == ComponentType.ListItemRenderer)
                {
                    clicked = DispatchClick(rowNode);
                    break;
                }
            }
            rowNode = rowNode->ParentNode;
        }

        _log.Info(
            $"[ContextMenu] SelectItem({idx}, true) '{label}' " +
            $"(Sel {prevSel}->{list->SelectedItemIndex}, click={clicked}).");
        return true;
    }

    /// <summary>
    /// Focused ContextMenu list row index and label, or false when the focus
    /// is not on a ContextMenu row (so Numpad0 must reach the game untouched).
    /// </summary>
    private unsafe bool TryGetFocusedContextMenuRow(
        out AtkComponentList* list, out int idx, out string label)
    {
        list = null;
        idx = -1;
        label = string.Empty;

        var ptr = _gameGui.GetAddonByName("ContextMenu");
        if (ptr.IsNull) return false;
        var addon = (AtkUnitBase*)(nint)ptr;
        if (addon == null || !addon->IsVisible) return false;

        var stage = AtkStage.Instance();
        if (stage == null || stage->AtkInputManager == null) return false;
        var focus = stage->AtkInputManager->FocusedNode;
        if (focus == null) return false;

        if (!string.Equals(FindAddonNameForNode(focus), "ContextMenu", StringComparison.Ordinal))
            return false;

        list = FindListInAddon(addon);
        if (list == null) return false;

        var renderer = ClimbToItemRenderer(focus);
        if (renderer == null) return false;

        var count = GetListEntryCount(list);
        idx = renderer->ListItemIndex;
        if (idx < 0 || (count > 0 && idx >= count))
        {
            idx = -1;
            var slots = Math.Min(list->AllocatedItemRendererListLength, 64);
            for (var i = 0; i < slots; i++)
            {
                if (list->ItemRendererList[i].AtkComponentListItemRenderer != renderer) continue;
                idx = renderer->ListItemIndex >= 0 ? renderer->ListItemIndex : i;
                break;
            }
        }

        if (idx < 0 || (count > 0 && idx >= count)) return false;

        label = ReadListItemText(list, idx);
        if (string.IsNullOrWhiteSpace(label))
            label = ReadRendererTextsClean(renderer);
        return true;
    }

    /// <summary>
    /// Activates the focused ItemSearch (market board) control on Enter:
    /// category RadioButton via its click event, or the Search button via
    /// <c>AddonItemSearch.RunSearch</c>. Keyboard focus alone does not check a
    /// category or fill ResultsList (dalamud.log 2026-09-15 21:48–49).
    /// </summary>
    private unsafe bool TryActivateFocusedItemSearch()
    {
        var ptr = _gameGui.GetAddonByName("ItemSearch");
        if (ptr.IsNull) return false;
        var addon = (AtkUnitBase*)(nint)ptr;
        if (addon == null || !addon->IsVisible) return false;

        var stage = AtkStage.Instance();
        if (stage == null || stage->AtkInputManager == null) return false;
        var focus = stage->AtkInputManager->FocusedNode;
        if (focus == null) return false;

        var owner = FindTopLevelOwner(addon, focus, out _);
        if (owner != null && (int)owner->Type >= 1000)
        {
            var ownerComp = ((AtkComponentNode*)owner)->Component;
            if (ownerComp != null && ownerComp->GetComponentType() == ComponentType.TextInput)
                return false;
        }

        var search = (AddonItemSearch*)addon;
        var radio = FindItemSearchRadioForFocus(addon, focus);
        if (radio != null)
        {
            var label = ReadItemSearchCategoryLabel(radio, focus);
            var registered = new List<string>();
            AtkEvent* best = null;
            var bestRank = int.MaxValue;
            ScanClickCandidates(radio, registered, ref best, ref bestRank);
            var comp = ((AtkComponentNode*)radio)->Component;
            if (comp != null)
            {
                for (var j = 0; j < comp->UldManager.NodeListCount; j++)
                {
                    var child = comp->UldManager.NodeList[j];
                    if (child != null) ScanClickCandidates(child, registered, ref best, ref bestRank);
                }
            }

            _log.Info($"[ItemSearch] Kategorie: '{label}' Events=[{string.Join(", ", registered)}] " +
                      $"Kandidat={(best != null ? best->State.EventType.ToString() : "KEINER")}");

            if (best != null && best->Listener != null && IsReadable(best->Listener))
            {
                var data = default(AtkEventData);
                best->Listener->ReceiveEvent(best->State.EventType, (int)best->Param, best, &data);
            }
            else
            {
                try
                {
                    search->RunSearch(ignoreFilters: false);
                    _log.Info("[ItemSearch] Fallback RunSearch (kein Click-Event).");
                }
                catch (Exception ex)
                {
                    _log.Warning($"[ItemSearch] RunSearch: {ex.Message}");
                    _tolk.SpeakInterrupt(AccessibilityStrings.TabNotResponding);
                    return true;
                }
            }

            if (!_emptyListSince.ContainsKey("ItemSearch"))
                _emptyListSince["ItemSearch"] = DateTime.UtcNow;

            _tolk.SpeakInterrupt(label.Length > 0
                ? AccessibilityStrings.MarketSearching(label)
                : AccessibilityStrings.MarketSearchStarted);
            return true;
        }

        if (IsItemSearchSearchButton(search, owner, focus))
        {
            try
            {
                search->RunSearch(ignoreFilters: false);
                _log.Info("[ItemSearch] RunSearch (Suche-Button).");
            }
            catch (Exception ex)
            {
                _log.Warning($"[ItemSearch] RunSearch (Button): {ex.Message}");
                if (owner == null || !DispatchClick(owner))
                {
                    _tolk.SpeakInterrupt(AccessibilityStrings.TabNotResponding);
                    return true;
                }
            }

            if (!_emptyListSince.ContainsKey("ItemSearch"))
                _emptyListSince["ItemSearch"] = DateTime.UtcNow;
            _tolk.SpeakInterrupt(AccessibilityStrings.MarketSearchStarted);
            return true;
        }

        // Fokus sitzt oft auf dem Namens-Text (id=4), nicht im RadioButton-Baum
        // (Log: Focus id=4 'Thaumaturgen-Waffe'). Dann FilterLabels + SetModeFilter.
        var focusLabel = TolkService.Sanitize(GetTextFromNodeTree(focus)).Trim();
        if (TryItemSearchByFilterLabel(search, focusLabel))
            return true;

        _log.Info($"[ItemSearch] Enter ohne Kategorie/Suche: Mode={search->Mode} " +
                  $"SelFilter={search->SelectedFilter} focus='{focusLabel}' ownerId={(owner != null ? owner->NodeId : 0)}");
        return false;
    }

    /// <summary>
    /// Matches the focused label against <see cref="AddonItemSearch.FilterLabels"/>
    /// and runs <c>SetModeFilter</c> + <c>RunSearch</c>. Used when focus is on the
    /// spoken name node rather than inside the RadioButton component.
    /// </summary>
    private unsafe bool TryItemSearchByFilterLabel(AddonItemSearch* search, string label)
    {
        if (label.Length < 2) return false;
        if (label.Equals("Suche", StringComparison.OrdinalIgnoreCase)
            || label.Equals("Search", StringComparison.OrdinalIgnoreCase)
            || label == "0/40"
            || int.TryParse(label, out _))
            return false;

        try
        {
            var labels = search->FilterLabels;
            var match = -1;
            for (var i = 0; i < labels.Length; i++)
            {
                var s = TolkService.Sanitize(labels[i].ToString()).Trim();
                if (s.Length == 0) continue;
                if (s.Equals(label, StringComparison.OrdinalIgnoreCase))
                {
                    match = i;
                    break;
                }
            }

            if (match < 0)
            {
                _log.Info($"[ItemSearch] FilterLabel nicht gefunden: '{label}' (Mode={search->Mode})");
                return false;
            }

            var mode = search->Mode;
            // FilterLabels gehoeren zur aktuellen Mode-Fuellung. Unset/Normal:
            // Waffe-Testfall des Users — ArmsFilter. Andere Sektionen: Mode ist
            // nach Radio-Klick gesetzt; dieser Pfad ist nur Namens-Fokus-Fallback.
            if (mode is AddonItemSearch.SearchMode.Unset or AddonItemSearch.SearchMode.Normal)
                mode = AddonItemSearch.SearchMode.ArmsFilter;

            search->SetModeFilter(mode, match);
            search->RunSearch(ignoreFilters: false);
            _log.Info($"[ItemSearch] SetModeFilter({mode}, {match}) + RunSearch für '{label}'");

            if (!_emptyListSince.ContainsKey("ItemSearch"))
                _emptyListSince["ItemSearch"] = DateTime.UtcNow;
            _tolk.SpeakInterrupt(AccessibilityStrings.MarketSearching(label));
            return true;
        }
        catch (Exception ex)
        {
            _log.Warning($"[ItemSearch] FilterLabel-Suche: {ex.Message}");
            return false;
        }
    }

    /// <summary>Top-level RadioButton that contains <paramref name="focus"/>, or null.</summary>
    private static unsafe AtkResNode* FindItemSearchRadioForFocus(AtkUnitBase* addon, AtkResNode* focus)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || (int)n->Type < 1000) continue;
            var comp = ((AtkComponentNode*)n)->Component;
            if (comp == null || comp->GetComponentType() != ComponentType.RadioButton) continue;
            if (n == focus || ComponentContainsNode(comp, focus, 0)) return n;
        }
        return null;
    }

    /// <summary>Best-effort category name for the spoken search line.</summary>
    private unsafe string ReadItemSearchCategoryLabel(AtkResNode* radio, AtkResNode* focus)
    {
        var fromFocus = TolkService.Sanitize(GetTextFromNodeTree(focus)).Trim();
        if (fromFocus.Length > 0
            && !fromFocus.Equals("Suche", StringComparison.OrdinalIgnoreCase)
            && fromFocus != "0/40")
            return fromFocus;

        if (radio != null)
        {
            var fromRadio = TolkService.Sanitize(GetTextFromNodeTree(radio)).Trim();
            if (fromRadio.Length > 0) return fromRadio;
            var comp = ((AtkComponentNode*)radio)->Component;
            if (comp != null)
            {
                for (uint id = 2; id <= 5; id++)
                {
                    var byId = TolkService.Sanitize(ReadComponentTextById(comp, id)).Trim();
                    if (byId.Length > 0) return byId;
                }
            }
        }
        return string.Empty;
    }

    /// <summary>True when focus is the ItemSearch Search button (id 145 / SearchButton).</summary>
    private unsafe bool IsItemSearchSearchButton(AddonItemSearch* search, AtkResNode* owner, AtkResNode* focus)
    {
        if (search->SearchButton != null)
        {
            var btnNode = (AtkResNode*)search->SearchButton->OwnerNode;
            if (btnNode != null && (btnNode == focus || btnNode == owner))
                return true;
            if (btnNode != null && (int)btnNode->Type >= 1000)
            {
                var btnComp = ((AtkComponentNode*)btnNode)->Component;
                if (btnComp != null && ComponentContainsNode(btnComp, focus, 0))
                    return true;
            }
        }

        if (owner != null && owner->NodeId == 145) return true;
        if (owner != null && (int)owner->Type >= 1000)
        {
            var comp = ((AtkComponentNode*)owner)->Component;
            if (comp != null && comp->GetComponentType() == ComponentType.Button)
            {
                var t = TolkService.Sanitize(GetTextFromNodeTree(owner)).Trim();
                if (t.Equals("Suche", StringComparison.OrdinalIgnoreCase)
                    || t.Equals("Search", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        var focusText = TolkService.Sanitize(GetTextFromNodeTree(focus)).Trim();
        return focusText.Equals("Suche", StringComparison.OrdinalIgnoreCase)
               || focusText.Equals("Search", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Activates the focused ConfigSystem category tab by dispatching the
    /// tab's own registered click event - the same path a real mouse click
    /// takes (pattern proven by TryClickButton). The tabs are DragDrop
    /// components; candidate event types are tried in order DragDropClick,
    /// MouseClick, ButtonClick, and every registered type is logged once so
    /// a wrong guess is diagnosable from the log. Returns false when
    /// ConfigSystem is closed or the focus is not on a tab.
    /// </summary>
    private unsafe bool TryActivateFocusedConfigTab()
    {
        var ptr = _gameGui.GetAddonByName("ConfigSystem");
        if (ptr.IsNull) return false;
        var addon = (AtkUnitBase*)(nint)ptr;
        if (!addon->IsVisible) return false;

        var stage = AtkStage.Instance();
        if (stage == null || stage->AtkInputManager == null) return false;
        var focus = stage->AtkInputManager->FocusedNode;
        if (focus == null) return false;

        var top = FindTopLevelOwner(addon, focus, out _);
        if (top == null || (int)top->Type < 1000) return false;
        if (top->NodeId is < 7 or > 14) return false;
        var comp = ((AtkComponentNode*)top)->Component;
        if (comp == null || comp->GetComponentType() != ComponentType.DragDrop) return false;

        // Collect the registered events of the tab node and its children.
        var registered = new List<string>();
        AtkEvent* candidate = null;
        var candidateRank = int.MaxValue;
        ScanClickCandidates(top, registered, ref candidate, ref candidateRank);
        for (var j = 0; j < comp->UldManager.NodeListCount; j++)
        {
            var child = comp->UldManager.NodeList[j];
            if (child != null) ScanClickCandidates(child, registered, ref candidate, ref candidateRank);
        }

        _log.Info($"[CS] Reiter-Aktivierung: Node id={top->NodeId}, Events=[{string.Join(", ", registered)}], " +
                  $"Kandidat={(candidate != null ? candidate->State.EventType.ToString() : "KEINER")}");
        if (candidate == null || candidate->Listener == null || !IsReadable(candidate->Listener))
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.TabNotResponding);
            return true; // handled: focus WAS on a tab, do not fall through
        }

        var data = default(AtkEventData); // zeroed, Size=40 (ilspycmd)
        candidate->Listener->ReceiveEvent(candidate->State.EventType, (int)candidate->Param, candidate, &data);
        // Remember WHICH tab was pressed so the page-change announcement can
        // state a truthful position - and so the 1.5 s no-change fallback can
        // report a dead press. (V4.70 declared these fields but never set
        // them, so both paths were dead code - found via CS0649 warning.)
        var pressedNodeId = top->NodeId; // pointer deref must not leak into the lambda
        _csExpectedTabIdx = _csTabs.FindIndex(t => t.NodeId == pressedNodeId);
        _csTabActivatedAt = Environment.TickCount64;
        // No speech here: switching the page changes the heading, which the
        // tab-change detector announces ("..., Tab X von 8").
        return true;
    }

    /// <summary>Ranks a node's registered events for tab activation:
    /// DragDropClick before MouseClick before ButtonClick.</summary>
    private unsafe void ScanClickCandidates(AtkResNode* node, List<string> registered, ref AtkEvent* best, ref int bestRank)
    {
        var evt   = node->AtkEventManager.Event;
        var guard = 0;
        while (evt != null && guard++ < 32)
        {
            if (!IsReadable(evt)) return;
            var type = evt->State.EventType;
            registered.Add(type.ToString());
            var rank = type switch
            {
                AtkEventType.DragDropClick => 0,
                AtkEventType.MouseClick    => 1,
                AtkEventType.ButtonClick   => 2,
                _                          => int.MaxValue,
            };
            if (rank < bestRank)
            {
                bestRank = rank;
                best = evt;
            }
            evt = evt->NextEvent;
        }
    }

    /// <summary>
    /// Presses the "Ok" button of the topmost focused lobby/character-creation
    /// addon by dispatching the button's registered ButtonClick event to its
    /// listener - the same path a real mouse click takes, no per-addon
    /// callback guessing. Verified via ilspycmd: AtkResNode.AtkEventManager
    /// .Event (linked list via NextEvent), AtkEvent fields Node@0/Target@8/
    /// Listener@16/Param@24/NextEvent@32/State@40, AtkEventState.EventType@0,
    /// AtkEventListener.ReceiveEvent(type, param, event, data), AtkEventData
    /// Size=40, AtkEventType.ButtonClick=25. Restricted to _CharaMake*/
    /// CharaMake*/TitleDCWorldMap so Enter keeps its game meaning elsewhere.
    /// </summary>
    // Confirm-button labels in priority order (German client).
    private static readonly string[] ConfirmButtonLabels = ["Ok", "ОК", "Bestätigen", "Confirm", "Подтвердить", "Confirmer", "確認"];

    public unsafe void PressFocusedOk()
    {
        var mgr = RaptureAtkUnitManager.Instance();
        if (mgr == null) return;

        // Walk focused list from the back: the step addon sits after the
        // always-focused _CharaMakeProgress (whose Ok is the FINAL confirm),
        // e.g. [_CharaMakeProgress, _CharaMakeTribe] - Log 2026-07-10 10:20.
        var sawCandidate = false;
        for (var i = mgr->FocusedUnitsList.Count - 1; i >= 0 && i < 256; i--)
        {
            var addon = mgr->FocusedUnitsList.Entries[i].Value;
            if (addon == null || !addon->IsVisible) continue;
            var name = addon->NameString;
            if (!name.StartsWith("_CharaMake") && !name.StartsWith("CharaMake") && name != "TitleDCWorldMap")
                continue;

            sawCandidate = true;
            // Confirm labels vary per dialog: "Ok" (Tribe/RaceGender),
            // "Bestätigen" (_CharaMakeCharaName, Log 2026-07-10 11:15).
            foreach (var label in ConfirmButtonLabels)
            {
                if (!TryClickButton(addon, label)) continue;
                _tolk.SpeakInterrupt(AccessibilityStrings.OkPressed);
                _log.Info($"[Accessibility] PressOk: '{label}' in '{name}' ausgeloest");
                return;
            }
            _log.Info($"[Accessibility] PressOk: kein Ok-Button in '{name}'");
        }
        if (sawCandidate) _tolk.SpeakInterrupt(AccessibilityStrings.NoOkButton);
    }

    /// <summary>
    /// Finds a visible top-level Button component whose cleaned label equals
    /// <paramref name="label"/> and dispatches its ButtonClick event to the
    /// registered listener. Returns false when no such button/event exists.
    /// </summary>
    private unsafe bool TryClickButton(AtkUnitBase* addon, string label)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || !node->IsVisible() || (int)node->Type < 1000) continue;
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null || !IsReadable(comp)) continue;
            if (comp->GetComponentType() != ComponentType.Button) continue;

            var text = CleanRaceName(ReadFirstTextInComponent(node));
            if (!string.Equals(text, label, StringComparison.OrdinalIgnoreCase)) continue;
            if (!NativeDialogButtons.Available(node)) continue;

            // Click event registration usually sits on the collision child,
            // sometimes on the component node itself - search both.
            var evt = FindEventOfType(node, AtkEventType.ButtonClick);
            for (var j = 0; j < comp->UldManager.NodeListCount && evt == null; j++)
            {
                var child = comp->UldManager.NodeList[j];
                if (child == null) continue;
                evt = FindEventOfType(child, AtkEventType.ButtonClick);
            }
            if (evt == null || evt->Listener == null || !IsReadable(evt->Listener))
            {
                _log.Info($"[Accessibility] PressOk: Button '{label}' ohne ButtonClick-Event/Listener");
                return false;
            }

            var data = default(AtkEventData); // zeroed, Size=40 (ilspycmd)
            evt->Listener->ReceiveEvent(evt->State.EventType, (int)evt->Param, evt, &data);
            _log.Info($"[Accessibility] PressOk: ButtonClick param={evt->Param} dispatched");
            return true;
        }
        return false;
    }

    /// <summary>Walks a node's event list (AtkEventManager.Event -> NextEvent) for the given type.</summary>
    private unsafe AtkEvent* FindEventOfType(AtkResNode* node, AtkEventType type)
    {
        var evt   = node->AtkEventManager.Event;
        var guard = 0;
        while (evt != null && guard++ < 32)
        {
            if (!IsReadable(evt)) return null;
            if (evt->State.EventType == type) return evt;
            evt = evt->NextEvent;
        }
        return null;
    }

    /// <summary>
    /// Presses the game's own "Zufälliges Aussehen" button in the character-
    /// creation appearance step (_CharaMakeFeature, top-level Button node
    /// id=4 - dump 2026-07-17 16:35). Matched by NODE ID, not label, so it
    /// works in every client language. Same ButtonClick dispatch as
    /// PressFocusedOk/TryClickButton. Honest announcements: reports the
    /// press, not an unverified "appearance changed".
    /// </summary>
    public unsafe void PressRandomAppearance()
    {
        var ptr = _gameGui.GetAddonByName("_CharaMakeFeature");
        if (ptr.IsNull || !((AtkUnitBase*)(nint)ptr)->IsVisible)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.NoAppearanceWindow);
            return;
        }
        var addon = (AtkUnitBase*)(nint)ptr;
        var node  = addon->GetNodeById(4);
        if (node == null || (int)node->Type < 1000 || !node->IsVisible())
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.RandomAppearanceNotFound);
            _log.Warning("[Accessibility] RandomLook: _CharaMakeFeature id=4 fehlt oder unsichtbar");
            return;
        }
        var comp = ((AtkComponentNode*)node)->Component;
        if (comp == null || !IsReadable(comp) || comp->GetComponentType() != ComponentType.Button)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.RandomAppearanceNotFound);
            _log.Warning("[Accessibility] RandomLook: id=4 ist kein Button");
            return;
        }

        var evt = FindEventOfType(node, AtkEventType.ButtonClick);
        for (var j = 0; j < comp->UldManager.NodeListCount && evt == null; j++)
        {
            var child = comp->UldManager.NodeList[j];
            if (child == null) continue;
            evt = FindEventOfType(child, AtkEventType.ButtonClick);
        }
        if (evt == null || evt->Listener == null || !IsReadable(evt->Listener))
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.RandomAppearanceNotResponding);
            _log.Warning("[Accessibility] RandomLook: kein ButtonClick-Event/Listener an id=4");
            return;
        }

        var data = default(AtkEventData); // zeroed, Size=40 (ilspycmd)
        evt->Listener->ReceiveEvent(evt->State.EventType, (int)evt->Param, evt, &data);
        _log.Info($"[Accessibility] RandomLook: ButtonClick param={evt->Param} dispatched");
        _tolk.SpeakInterrupt(AccessibilityStrings.RandomAppearancePressed);
    }

    /// <summary>
    /// Reads the item tooltip (ItemDetail) as ONE sentence: name first, then
    /// slot, price and description. false if no tooltip is open.
    ///
    /// Only TOP-LEVEL text nodes are read. That is not a text-based guess but a
    /// structural one: the log of 2026-07-19 shows the real facts as direct text
    /// nodes (id=33 name, id=34 Besitz, id=35 slot, id=42/44/48 colour/prices)
    /// while the keyboard hint "Strg HQ-Gegenstandsbeschreibung anzeigen" sits
    /// inside a component (key=30002). Excluding components therefore drops the
    /// hint without a hard-coded phrase. The result is logged so the assumption
    /// stays checkable.
    ///
    /// Read BACKWARDS: FFXIV keeps the name late in node order (Z-order, same
    /// pattern as JournalDetail/FreeCompanyProfile) - reversing puts it first.
    /// </summary>
    private unsafe bool TryReadItemDetail()
    {
        var ptr = _gameGui.GetAddonByName("ItemDetail");
        if (ptr.IsNull) return false;

        var addon = (AtkUnitBase*)(nint)ptr;
        if (!addon->IsVisible || addon->UldManager.NodeListCount == 0) return false;

        var parts = new List<string>();
        for (var i = addon->UldManager.NodeListCount - 1; i >= 0; i--)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || n->Type != NodeType.Text || !n->IsVisible()) continue;

            var t = AtkText.Read((AtkTextNode*)n).Trim();
            if (string.IsNullOrWhiteSpace(t) || t.Length <= 1) continue;
            t = _gearInfo.TranslateClassLabel(_inventory.TranslateItemLabel(t));
            if (parts.Contains(t)) continue; // name appears twice in the tooltip
            parts.Add(t);
        }

        if (parts.Count == 0) return false;

        var msg = string.Join(", ", parts) + DescribeGearsetMark();
        _log.Info($"[Item] Tooltip: {parts.Count} Teile - {msg}");
        _tolk.SpeakInterrupt(msg);
        return true;
    }

    /// <summary>
    /// The "do not sell, another class uses this" warning for the item the tooltip
    /// is currently showing, or "" when it carries no gearset mark. The tooltip
    /// itself does NOT contain this fact - the game draws it as a symbol on the
    /// inventory icon, so a text reader can never pick it up.
    ///
    /// Which item the tooltip is about comes from AgentItemDetail.ItemId
    /// (ilspycmd 2026-08-14, offset 312); the mark itself is then the game's own
    /// answer via InventoryService.IsRegisteredToGearset. Going through the id
    /// rather than the hovered slot means two identical pieces cannot be told
    /// apart - see IsAnyCopyRegisteredToGearset for why that errs towards warning.
    /// </summary>
    private unsafe string DescribeGearsetMark()
    {
        var agent = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentItemDetail.Instance();
        if (agent == null) return string.Empty;

        // The agent keeps the id with the HQ/collectible offset applied; the
        // inventory comparison runs on the base id. Dalamud's ItemUtil.GetBaseId
        // owns that mapping - hardcoding the offset here would duplicate it.
        var baseId = Dalamud.Utility.ItemUtil.GetBaseId(agent->ItemId).ItemId;
        if (baseId == 0) return string.Empty;

        var owners = _gearInfo.DescribeOwnClasses(baseId);
        var marked = _inventory.IsAnyCopyRegisteredToGearset(baseId);
        _log.Info($"[Item] Ausrüstungsset-Marke: id={agent->ItemId} basis={baseId} markiert={marked} klassen='{owners}'");
        return owners + (marked ? AccessibilityStrings.InGearsetWarning : string.Empty);
    }

    /// <summary>
    /// [Tiefes Gewoelbe] Der Platz der Charakterinfo, auf dem der Fokus steht, mit der
    /// spieleigenen Beschreibung dazu - oder false, wenn der Fokus woanders ist.
    ///
    /// GENAU EIN PLATZ, NICHT DAS FENSTER. Das ganze Fenster vorzulesen ist, was der
    /// allgemeine Leser ohnehin taete; die Detailtaste beschreibt ueberall sonst im
    /// Plugin das, was FOKUSSIERT ist, und das gilt hier auch.
    ///
    /// DER KNOTEN WIRD LIVE GEHOLT, aus
    /// <c>AtkStage.Instance()-&gt;AtkInputManager-&gt;FocusedNode</c> - derselben Quelle,
    /// aus der der Fokus-Leser weiter oben ihn nimmt. NICHT aus dem gemerkten
    /// <c>_lastFocusedNodePtr</c>: den vergleicht diese Datei ueberall nur, sie
    /// dereferenziert ihn nie, und das aus gutem Grund - nach dem Schliessen des
    /// Fensters zeigt er auf freigegebenen Speicher, und ein Lesevorgang darauf wuerde
    /// das Spiel abstuerzen lassen statt eine Ausnahme zu werfen.
    /// </summary>
    private unsafe bool TryReadDeepPanelDetail()
    {
        if (DeepDungeonPanel == null || !IsAddonVisible(DeepDungeonPanel.AddonName)) return false;

        var stage = AtkStage.Instance();
        if (stage == null) return false;
        var input = stage->AtkInputManager;
        if (input == null) return false;

        var node = input->FocusedNode;
        if (node == null || FindAddonNameForNode(node) != DeepDungeonPanel.AddonName) return false;

        var lines = DeepDungeonPanel.DescribeFocused(node);
        if (lines.Count == 0) return false;

        var msg = string.Join(" ", lines);
        _log.Info($"[DeepPanel] Detail: {msg}");
        _tolk.SpeakInterrupt(msg);
        return true;
    }

    public unsafe void ReadCurrentFocus()
    {
        if (TryReadAetherDetail()) return;
        if (TryReadYesNoDialog()) return;
        if (TryReadSelectOk()) return;
        if (_charaMake.TryReadClass()) return;
        if (TryReadSelectedActionDescription()) return;
        if (TryReadSupplyPaneDetail()) return;
        // Quest-Journal offen? Dann will der User die QUEST lesen, nicht die Liste.
        if (TryReadQuestDetail()) return;

        // Handwerker-Notizbuch offen? Dann will der User das REZEPT samt
        // Materialien hoeren. Vor dem Tooltip-Leser, weil im Notizbuch beim
        // Zeigen auf ein Material ein ItemDetail-Tooltip offen stehen kann - der
        // wuerde sonst das Rezept verdecken, das der User gerade liest.
        if (TryReadRecipeDetail()) return;

        // Gegenstands-Tooltip offen? Dann will der User den GEGENSTAND lesen -
        // dieselbe Logik wie beim Journal eine Zeile darueber.
        if (TryReadItemDetail()) return;

        // [Tiefes Gewoelbe] Charakterinfo offen und der Fokus auf einem Platz? Dann
        // will der User DIESEN Platz beschrieben haben.
        //
        // NACH TryReadItemDetail, und das ist kein Zufall: bindet das Spiel an einen
        // dieser Plaetze seinen eigenen Tooltip, gewinnen dessen Worte. Dieselbe
        // Rangfolge gilt eine Ebene tiefer in DeepDungeonPanel.NameSlot, das als
        // LETZTES in der Fokus-Kette laeuft.
        if (TryReadDeepPanelDetail()) return;

        // Aktives Men� aus dem Stack
        if (_menuStack.Count > 0)
        {
            var (addonName, _) = _menuStack.Peek();
            var ptr = _gameGui.GetAddonByName(addonName);
            if (!ptr.IsNull && ((AtkUnitBase*)(nint)ptr)->IsVisible)
            {
                var addon = (AtkUnitBase*)(nint)ptr;
                var list  = FindListInAddon(addon);
                if (list != null)
                {
                    var sb = new StringBuilder();
                    var maxItems = Math.Min(list->ListLength, 20);
                    for (var i = 0; i < maxItems; i++)
                    {
                        var item = ReadListItemText(list, i);
                        if (!string.IsNullOrWhiteSpace(item))
                            sb.Append($"{i + 1}. {item}. ");
                    }
                    _tolk.SpeakInterrupt(sb.Length > 0 ? sb.ToString().Trim() : AccessibilityStrings.EmptyList);
                    return;
                }
            }
        }

        var talkPt = _gameGui.GetAddonByName("Talk");
        if (!talkPt.IsNull && ((AtkUnitBase*)(nint)talkPt)->IsVisible)
        {
            var text = ReadFirstText((AtkUnitBase*)(nint)talkPt);
            _tolk.SpeakInterrupt(string.IsNullOrEmpty(text) ? AccessibilityStrings.DialogWord : text);
            return;
        }

        // Kein Listen-/Dialogfenster: das fokussierte Fenster komplett vorlesen.
        if (TryReadWholeWindow()) return;

        _tolk.SpeakInterrupt(AccessibilityStrings.NoActiveMenu);
    }

    /// <summary>
    /// Reads the focused window completely - every visible text plus the names
    /// of its input fields. Covers windows that are neither a list nor a dialog
    /// and were therefore answered with "Kein aktives Menü" (user request
    /// 2026-07-18 for the free company profile: "ich will wissen was da
    /// angezeigt wird also alles auch das eingabefelder benannt werden").
    ///
    /// READ BACKWARDS through the node list: FFXIV keeps labels AFTER their
    /// content in node order (Z-order, already documented in game-api.md for
    /// JournalDetail). The dump of FreeCompanyProfile confirms it - "29" then
    /// "Rang", "Soluna Stella" then "Meister" - so reading in reverse yields
    /// "Rang, 29" / "Meister, Soluna Stella", i.e. label before value.
    /// </summary>
    private unsafe bool TryReadWholeWindow()
    {
        var mgr = RaptureAtkUnitManager.Instance();
        if (mgr == null) return false;

        AtkUnitBase* addon = null;
        var name = string.Empty;
        for (var i = 0; i < mgr->FocusedUnitsList.Count && i < 256; i++)
        {
            var a = mgr->FocusedUnitsList.Entries[i].Value;
            if (a == null || !a->IsVisible || a->UldManager.NodeListCount == 0) continue;
            addon = a;
            name  = a->NameString;
        }
        if (addon == null) return false;

        var parts = new List<string>();
        for (var i = addon->UldManager.NodeListCount - 1; i >= 0; i--)
        {
            var node = addon->UldManager.NodeList[i];
            // EFFEKTIVE Sichtbarkeit: im Konfigurationsfenster liegen alle acht
            // Seiten gleichzeitig im Knotenbaum, versteckt wird nur ihr
            // Container. Mit dem eigenen Flag las diese Funktion deshalb das
            // ganze Fenster inklusive der sieben unsichtbaren Seiten vor - eine
            // Textwand, aus der nicht hervorging, was auf der offenen Seite
            // steht. Gilt fuer jedes Fenster: unsichtbaren Text vorzulesen war
            // nie richtig.
            if (node == null || !IsEffectivelyVisible(node)) continue;
            CollectWindowText(node, parts);
        }

        if (parts.Count == 0) return false;

        var text = JoinDistinctParts(parts, ", ");
        _log.Info($"[Fenster] {name}: {parts.Count} Teile - {text}");
        _tolk.SpeakInterrupt(text);
        return true;
    }

    /// <summary>
    /// Collects the readable content of one node into <paramref name="parts"/>:
    /// visible text, or "&lt;Label&gt;, Eingabefeld" for a text input so the
    /// player learns that something can be TYPED here, not just read.
    /// </summary>
    private unsafe void CollectWindowText(AtkResNode* node, List<string> parts)
    {
        if (node->Type == NodeType.Text)
        {
            var t = AtkText.Read((AtkTextNode*)node).Trim();
            // Character counters ("1/2", "3/40") sit inside input fields and
            // carry no meaning without their box - the field itself is named
            // below instead.
            if (t.Length > 1 && !IsBareNumber(t)) parts.Add(t);
            return;
        }

        if ((int)node->Type < 1000) return;
        var comp = ((AtkComponentNode*)node)->Component;
        if (comp == null) return;

        if (comp->GetComponentType() == ComponentType.TextInput)
        {
            // EvaluatedString = the field's current content (AtkComponentInputBase,
            // ilspycmd 2026-07-17; same field the chat and CharaMake echo use).
            var typed = ((AtkComponentTextInput*)comp)->AtkComponentInputBase.EvaluatedString.ToString().Trim();
            parts.Add(AccessibilityStrings.InputFieldValue(typed));
            return;
        }

        for (var j = comp->UldManager.NodeListCount - 1; j >= 0; j--)
        {
            var child = comp->UldManager.NodeList[j];
            if (child != null && IsEffectivelyVisible(child)) CollectWindowText(child, parts);
        }
    }

    /// <summary>
    /// Reads the quest detail pane (JournalDetail): title, level, objectives,
    /// description. Node ids from the F5 dump 2026-07-11 (docs/game-api.md ->
    /// "Journal/JournalDetail"): canvas component JournalCanvas(20) with
    /// direct text children id=38 title, id=9 level, id=8 description;
    /// objective rows are Multipurpose(21) children with an id=3 text.
    /// Returns false when the pane is not visible or carries no text.
    /// </summary>
    private unsafe bool TryReadQuestDetail()
    {
        var text = BuildQuestText("JournalDetail");
        if (text.Length == 0) return false;
        _tolk.SpeakInterrupt(text);
        return true;
    }

    // Auto-read state: last spoken text per quest window (dedup), and which
    // windows we have already logged a structure probe for (once each).
    private readonly Dictionary<string, string> _lastQuestText = new();
    private readonly HashSet<string> _questProbed = new();

    // Static tab/panel headers of the quest window (JournalDetail/Accept/Result).
    // In the first frames after the window opens the description is not populated
    // yet, so the generic text fallback read every visible canvas text - which are
    // these headers: "Zusammenfassung. Optionen. Vergütung bei Erfolg..." before
    // the actual description (log 2026-07-12). They are chrome, never quest
    // content, so drop them from the spoken output (still logged for diagnosis).
    private static readonly HashSet<string> QuestPanelHeaders = new(StringComparer.Ordinal)
    {
        "Zusammenfassung", "Optionen", "Vergütung bei Erfolg", "Vergütung",
        "Bedingungen", "Information", "Tipps", "Ziel", "Belohnung",
        // Label above the body; without this the first PostUpdate frames spoke
        // only "Beschreibung" before the body text filled (log 2026-09-23 23:41).
        "Beschreibung", "Description",
    };

    /// <summary>
    /// Automatically reads a quest window (JournalDetail / JournalAccept /
    /// JournalResult) when its text appears or changes. The text is populated a
    /// few frames after the window opens and changes on page turns, so this runs
    /// on PostUpdate and only speaks when the built text differs from last time.
    /// </summary>
    private unsafe void OnQuestWindowUpdate(AddonEvent type, AddonArgs args)
    {
        var name  = args.AddonName;
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible)
        {
            _lastQuestText.Remove(name);   // reset so it re-reads on reopen
            _questProbed.Remove(name);     // re-log the node structure on reopen
            return;
        }

        // JournalResult is the completion window. Its rewards are NOT spoken when
        // it opens any more (user 2026-08-02: "nur beim Durchblaettern") - that
        // was one long block with every item description, and since v5.65 the
        // same content is reachable field by field with the numpad. Returning
        // here also keeps the generic canvas fallback out of this window, which
        // would otherwise read its section texts instead.
        //
        // BuildRewardText still runs for its [Quest] log line: a report that a
        // reward "was not read" can only be judged against what the window
        // actually contained. Nothing is announced from it.
        if (name == "JournalResult")
        {
            BuildRewardText(addon);
            return;
        }

        var text = BuildQuestText(name);
        if (string.IsNullOrWhiteSpace(text)) return;
        if (_lastQuestText.TryGetValue(name, out var prev) && prev == text) return;

        _lastQuestText[name] = text;
        _log.Info($"[Quest] {name}: '{text}'");
        _tolk.SpeakInterrupt(text);
        // JournalAccept auto-focuses "Annehmen" a few ms later; without a guard
        // that SpeakInterrupt cuts the quest summary off (log 2026-09-23/24:
        // [Quest] then [Focus] 'Annehmen' ~8 ms later). Same pattern as SelectYesno.
        if (name == "JournalAccept")
            _dialogOpenedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Builds the spoken text for a quest window. All three quest windows use a
    /// JournalCanvas component. For JournalDetail the node ids are verified
    /// (9 level, 8 description; objective rows Multipurpose -> id=3; id=38 is an
    /// EXP "Bonus." badge, not the title, so it is skipped) and give a structured
    /// readout. For JournalAccept, root-level nodes (dump 2026-09-24) carry the
    /// title and the "cannot accept" reason outside the canvas — those are
    /// prepended when visible. For JournalResult the canvas ids are not verified
    /// yet, so if the known ids yield nothing we fall back to reading every
    /// visible text node in the canvas in order. Each text node is logged
    /// ([Quest]) so the structure can be turned into a precise reader later.
    /// "" when the window is not visible, has no canvas, or carries no text.
    /// </summary>
    private unsafe string BuildQuestText(string addonName)
    {
        var ptr = _gameGui.GetAddonByName(addonName);
        if (ptr.IsNull) return string.Empty;
        var addon = (AtkUnitBase*)(nint)ptr;
        if (!addon->IsVisible) return string.Empty;

        // JournalAccept: title + reject reason sit on the addon root (siblings of
        // the canvas). Dump 2026-09-24: id=34 title, id=29 reject, id=30 condition.
        // Only visible nodes — JournalDetail used to spam a hidden reject string.
        var acceptHeader = addonName == "JournalAccept"
            ? ReadJournalAcceptHeader(addon)
            : string.Empty;

        var canvas = FindJournalCanvas(addon);
        if (canvas == null)
        {
            // No canvas: log the top-level component types once so we can build a
            // precise reader for this window, and fall back to top-level texts.
            ProbeQuestStructure(addonName, addon);
            if (acceptHeader.Length > 0) return acceptHeader;
            return ReadAllTexts(addon);
        }

        var level = string.Empty;
        var description = string.Empty;
        var objectives = new List<string>();
        var allTexts = new List<string>();

        for (var i = 0; i < canvas->UldManager.NodeListCount; i++)
        {
            var node = canvas->UldManager.NodeList[i];
            if (node == null || !node->IsVisible()) continue;

            if (node->Type == NodeType.Text)
            {
                var text = AtkText.Read((AtkTextNode*)node);
                if (string.IsNullOrWhiteSpace(text)) continue;
                if (!_questProbed.Contains(addonName))
                    _log.Info($"[Quest] {addonName} canvas textNode id={node->NodeId} '{text}'");
                switch (node->NodeId)
                {
                    // id=38 is the EXP "Bonus." badge, NOT the quest title - it
                    // showed "Bonus." on every quest (log 2026-07-12), so it is
                    // pure noise for TTS. Kept in the diagnostic log above, but
                    // excluded from the spoken text.
                    case 38: break;
                    case 9:  level = text; allTexts.Add(text); break;
                    case 8:  description = text; allTexts.Add(text); break;
                    // Skip the static panel headers so the fallback readout does
                    // not lead with "Zusammenfassung. Optionen. Vergütung...".
                    default: if (!QuestPanelHeaders.Contains(text.Trim())) allTexts.Add(text); break;
                }
            }
            else if ((int)node->Type >= 1000)
            {
                var comp = ((AtkComponentNode*)node)->Component;
                if (comp == null || comp->GetComponentType() != ComponentType.Multipurpose) continue;
                for (var j = 0; j < comp->UldManager.NodeListCount; j++)
                {
                    var child = comp->UldManager.NodeList[j];
                    if (child == null || child->Type != NodeType.Text
                        || child->NodeId != 3 || !child->IsVisible()) continue;
                    var text = AtkText.Read((AtkTextNode*)child);
                    if (string.IsNullOrWhiteSpace(text)) continue;
                    objectives.Add(text);
                    allTexts.Add(text);
                }
            }
        }
        if (allTexts.Count > 0) _questProbed.Add(addonName); // log ids only once text exists

        // Structured output when the verified JournalDetail ids matched (objective
        // + description); else the generic canvas-text fallback for the not-yet-
        // verified windows. JournalAccept prepends title/reject from the root;
        // JournalDetail still gets the name from the journal list selection.
        var sb = new StringBuilder();
        if (description.Length > 0 || objectives.Count > 0)
        {
            if (level.Length > 0) sb.Append(level).Append(". ");
            if (objectives.Count > 0) sb.Append(AccessibilityStrings.QuestObjectiveText(string.Join(", ", objectives)));
            if (description.Length > 0) sb.Append(AccessibilityStrings.ItemDescription(description));
        }
        else if (allTexts.Count > 0)
        {
            sb.Append(string.Join(". ", allTexts));
        }

        if (acceptHeader.Length > 0)
        {
            if (sb.Length > 0)
                sb.Insert(0, acceptHeader + ". ");
            else
                sb.Append(acceptHeader);
        }
        return sb.ToString().Trim();
    }

    /// <summary>
    /// JournalAccept root texts outside the JournalCanvas. Dump 2026-09-24:
    /// id=34 title, id=8 level, id=29 "cannot accept" reason, id=30 condition.
    /// Title/level always (when visible). Reject lines only when the game has
    /// disabled <see cref="AddonJournalAccept.AcceptButton"/> — id=29/30 keep
    /// the Visible flag even when accept is allowed (Log 2026-09-25: every
    /// accept window spoke "Du kannst den Auftrag nicht annehmen…", then focus
    /// landed on Annehmen). Empty until AcceptButton exists so the first
    /// PostUpdate frame does not speak reject alone before the title arrives.
    /// </summary>
    private static unsafe string ReadJournalAcceptHeader(AtkUnitBase* addon)
    {
        var ja = (AddonJournalAccept*)addon;
        if (ja->AcceptButton == null) return string.Empty;

        // Same Enabled bit as other greyed-out controls (Gathering / settings).
        var owner = ja->AcceptButton->OwnerNode;
        var canAccept = owner != null
            && (((ushort)owner->NodeFlags & (ushort)NodeFlags.Enabled) != 0);

        var parts = new List<string>(4);
        AppendVisibleTopText(parts, addon, 34);
        AppendVisibleTopText(parts, addon, 8);
        if (!canAccept)
        {
            AppendVisibleTopText(parts, addon, 29);
            AppendVisibleTopText(parts, addon, 30);
        }
        return parts.Count == 0 ? string.Empty : string.Join(". ", parts);
    }

    /// <summary>
    /// Appends the visible top-level text node with <paramref name="nodeId"/> if
    /// it has non-empty content (AtkText.Read strips SeString markup).
    /// </summary>
    private static unsafe void AppendVisibleTopText(List<string> parts, AtkUnitBase* addon, uint nodeId)
    {
        var n = FindTopLevelNode(addon, nodeId);
        if (n == null || n->Type != NodeType.Text || !n->IsVisible()) return;
        var text = AtkText.Read((AtkTextNode*)n).Trim();
        if (text.Length > 0) parts.Add(text);
    }

    /// <summary>
    /// Confirm/cancel buttons on JournalAccept (DE/EN client labels).
    /// </summary>
    private static bool IsJournalAcceptConfirmButton(string text)
        => text is "Annehmen" or "Ablehnen" or "Accept" or "Decline";

    /// <summary>
    /// Reads the reward summary of the quest-completion window (JournalResult).
    /// Structure verified from a UI dump: the JournalCanvas holds reward entries
    /// as Multipurpose components - item rewards carry an Icon component (resolved
    /// to a name), currency/EXP rewards carry only a number in a TextNineGrid plus
    /// a type IMAGE (no resolvable icon id). So items read by name, amounts read
    /// by value. "" if the window has no rewards yet.
    /// </summary>
    private unsafe string BuildRewardText(AtkUnitBase* addon)
    {
        var canvas = FindJournalCanvas(addon);
        if (canvas == null) return string.Empty;

        var items   = new List<string>();
        var amounts = new List<string>();

        for (var i = 0; i < canvas->UldManager.NodeListCount; i++)
        {
            var node = canvas->UldManager.NodeList[i];
            if (node == null || !node->IsVisible() || (int)node->Type < 1000) continue;
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null || comp->GetComponentType() != ComponentType.Multipurpose) continue;

            var icon = FindSlotIcon(comp);
            if (icon != null && icon->IconId != 0)
            {
                var (name, itemId) = _inventory.ResolveIconItem(icon->IconId);
                if (string.IsNullOrEmpty(name)) continue;
                var qty   = ReadIconQuantity(icon);
                var label = qty.Length > 0 ? AccessibilityStrings.RewardItemQuantity(qty, name) : name;
                // Equipment gear info (level/wearability) - the same lookup the
                // per-slot focus reader uses (ResolveFocusedItemName). Lumina's
                // Item.Description is usually EMPTY for gear (armor carries no
                // lore text, only stats), so without this the bulk announcement
                // silently dropped the one thing a blind player needs to judge
                // an equipment reward - and re-querying it per slot afterwards
                // is suppressed as anti-oscillation spam (user 2026-08-01).
                var gear = _gearInfo.DescribeGear(itemId);
                if (gear.Length > 0) label = $"{label}, {gear}";
                // Reward name first, then its item description (flattened) - same
                // "name, then description" order as the ability tooltips.
                var desc = FlattenDescription(_inventory.ResolveItemDescription(itemId));
                items.Add(desc.Length > 0
                    ? AccessibilityStrings.RewardItemWithDescription(label, desc)
                    : label);
            }
            else
            {
                var amount = FindNumericText(comp, 0);
                if (amount.Length > 0) amounts.Add(amount);
            }
        }

        if (items.Count == 0 && amounts.Count == 0) return string.Empty;

        // Each reward item is its own part so its trailing description stays
        // clearly separated from the next reward (all parts join with ". ").
        var parts = new List<string>(items);

        // WORKAROUND: the currency TYPE is only shown as a UI image (no resolvable
        // icon id), so we label the amounts by position - JournalResult always
        // lists Erfahrung first, then Gil, then other currencies. Logged so the
        // order can be verified/replaced with a real type mapping later.
        var labels = AccessibilityStrings.RewardCurrencyLabels;
        for (var k = 0; k < amounts.Count; k++)
            parts.Add($"{(k < labels.Length ? labels[k] : AccessibilityStrings.MoreReward)} {amounts[k]}");

        // Only log when the reward actually changed: this runs per frame, and the
        // unconditional log wrote the same line every ~75 ms (log 2026-07-19,
        // 11:44 - roughly 2000 identical lines that buried everything else).
        var rewardLog = $"items=[{string.Join(" | ", items)}] amounts=[{string.Join(",", amounts)}]";
        if (rewardLog != _lastRewardLog)
        {
            _lastRewardLog = rewardLog;
            _log.Info($"[Quest] JournalResult Belohnung: {rewardLog}");
        }
        return AccessibilityStrings.RewardPrefix + string.Join(". ", parts);
    }

    /// <summary>
    /// Labels the reward CURRENCY cell the focus currently sits on, e.g.
    /// "Erfahrung 400". Returns "" when the focused number is not one of
    /// JournalResult's currency cells (then the caller stays silent).
    ///
    /// The currency TYPE is only a UI image with no resolvable icon id, so it is
    /// derived from the cell's POSITION among the currency cells - exactly the
    /// rule <see cref="BuildRewardText"/> already uses for the summary, walking
    /// the canvas in the same order (Erfahrung first, then Gil). Reusing that
    /// one assumption keeps browsing and summary from ever disagreeing.
    ///
    /// The cell is identified by the ancestor chain of the focused node; the
    /// amount text is the fallback for the case that a cell's text nodes do not
    /// link back up through ParentNode, and it is only trusted when exactly one
    /// cell shows that amount. Which path resolved it is logged, so the in-game
    /// test shows whether the fallback is needed at all.
    /// </summary>
    private unsafe string DescribeFocusedRewardCurrency(AtkResNode* node, string amount)
    {
        var ptr = _gameGui.GetAddonByName("JournalResult");
        if (ptr.IsNull) return string.Empty;
        var canvas = FindJournalCanvas((AtkUnitBase*)(nint)ptr);
        if (canvas == null) return string.Empty;

        var index        = 0;   // position among the currency cells
        var matchIndex   = -1;  // cell whose amount equals the focused text
        var matchAmount  = string.Empty;
        var matchCount   = 0;

        for (var i = 0; i < canvas->UldManager.NodeListCount; i++)
        {
            var cell = canvas->UldManager.NodeList[i];
            if (cell == null || !cell->IsVisible() || (int)cell->Type < 1000) continue;
            var comp = ((AtkComponentNode*)cell)->Component;
            if (comp == null || comp->GetComponentType() != ComponentType.Multipurpose) continue;

            // Item slots carry a resolvable icon - those are read elsewhere.
            var icon = FindSlotIcon(comp);
            if (icon != null && icon->IconId != 0) continue;

            var cellAmount = FindNumericText(comp, 0);
            if (cellAmount.Length == 0) continue;

            if (IsDescendantOf(node, cell))
            {
                _log.Info($"[Quest] Belohnungs-Waehrung {index} (Baum): {cellAmount}");
                return LabelCurrency(index, cellAmount);
            }

            if (cellAmount == amount)
            {
                matchIndex  = index;
                matchAmount = cellAmount;
                matchCount++;
            }
            index++;
        }

        if (matchCount == 1)
        {
            _log.Info($"[Quest] Belohnungs-Waehrung {matchIndex} (Betrag): {matchAmount}");
            return LabelCurrency(matchIndex, matchAmount);
        }

        _log.Info($"[Quest] Belohnungs-Waehrung nicht zugeordnet: Text='{amount}', " +
                  $"Zellen={index}, Betrags-Treffer={matchCount}");
        return string.Empty;
    }

    /// <summary>Spoken form of a currency cell: its positional label plus the
    /// amount, falling back to a neutral wording beyond the known positions.</summary>
    private static string LabelCurrency(int index, string amount)
    {
        var labels = AccessibilityStrings.RewardCurrencyLabels;
        var label  = index >= 0 && index < labels.Length ? labels[index] : AccessibilityStrings.MoreReward;
        return $"{label} {amount}";
    }

    /// <summary>Whether <paramref name="node"/> sits in the subtree of
    /// <paramref name="ancestor"/> (guarded against cyclic/deep chains).</summary>
    private static unsafe bool IsDescendantOf(AtkResNode* node, AtkResNode* ancestor)
    {
        var guard = 0;
        for (var cur = node; cur != null && guard++ < 64; cur = cur->ParentNode)
            if (cur == ancestor) return true;
        return false;
    }

    /// <summary>First visible, purely numeric text (digits plus . , space) in a
    /// component subtree - the reward amount of a currency entry. "" if none.</summary>
    private unsafe string FindNumericText(AtkComponentBase* comp, int depth)
    {
        if (comp == null || depth > 4) return string.Empty;
        for (var i = 0; i < comp->UldManager.NodeListCount; i++)
        {
            var n = comp->UldManager.NodeList[i];
            if (n == null || !n->IsVisible()) continue;
            if (n->Type == NodeType.Text)
            {
                var t = AtkText.Read((AtkTextNode*)n).Trim();
                if (t.Length > 0 && t.Any(char.IsDigit)
                    && t.All(c => char.IsDigit(c) || c is '.' or ',' or ' '))
                    return t;
            }
            else if ((int)n->Type >= 1000)
            {
                var c = ((AtkComponentNode*)n)->Component;
                var r = FindNumericText(c, depth + 1);
                if (r.Length > 0) return r;
            }
        }
        return string.Empty;
    }

    /// <summary>First JournalCanvas component directly under an addon, or null.</summary>
    private static unsafe AtkComponentBase* FindJournalCanvas(AtkUnitBase* addon)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || (int)node->Type < 1000) continue;
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp != null && comp->GetComponentType() == ComponentType.JournalCanvas)
                return comp;
        }
        return null;
    }

    /// <summary>Logs the top-level component types of a quest window once, so an
    /// unverified window (no JournalCanvas) can be turned into a precise reader.</summary>
    private unsafe void ProbeQuestStructure(string addonName, AtkUnitBase* addon)
    {
        if (!_questProbed.Add(addonName)) return;
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || (int)node->Type < 1000) continue;
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null) continue;
            _log.Info($"[Quest] {addonName} probe: node id={node->NodeId} comp={comp->GetComponentType()} vis={node->IsVisible()}");
        }
    }

    // -- Hilfsmethoden -----------------------------------------------

    private void PushMenu(string name, int initialIndex)
    {
        if (_menuStack.Any(m => m.Name == name)) return;
        _menuStack.Push((name, initialIndex));
        _log.Info($"[Accessibility] Men� ge�ffnet: {name}, Stack-Tiefe: {_menuStack.Count}");
    }

    private void ResetTitleMenuState()
    {
        _titleMenuOpenPending = false;
        _titleMenuItems.Clear();
        _lastTitleMenuText = string.Empty;
        _lastTitleMenuIndex = -1;
    }

    private void RememberTitleMenuSelection(string item, int index)
    {
        _lastTitleMenuText = item;
        _lastTitleMenuIndex = index;
    }

    private string FormatTitleMenuSelection(string item, int index, int count)
    {
        return AccessibilityStrings.MenuPosition(item, index + 1, count);
    }

    private unsafe void AnnounceTitleMenuFocusIfChanged(AtkUnitBase* addon)
    {
        if (_titleMenuOpenPending)
        {
            if (!addon->IsReady) return;
            _titleMenuOpenPending = false;
            AnnounceTitleMenuOpening(addon);
            return;
        }

        // Dump NACH PostUpdate (Spiel hat Fokus bereits intern verschoben)
        if (_dumpOnNextTitleMenuUpdate)
        {
            _dumpOnNextTitleMenuUpdate = false;
            DumpTitleMenuButtonFlags(addon);
        }

        var selection = GetTitleMenuSelection(addon);
        if (selection.Count <= 0 || string.IsNullOrWhiteSpace(selection.Item)) return;
        if (selection.Index == _lastTitleMenuIndex && selection.Item == _lastTitleMenuText) return;

        RememberTitleMenuSelection(selection.Item, selection.Index);
        _tolk.SpeakInterrupt(FormatTitleMenuSelection(selection.Item, selection.Index, selection.Count));
    }

    private unsafe (string Item, int Index, int Count) GetTitleMenuSelection(AtkUnitBase* addon)
    {
        var items = ReadTitleMenuItems(addon);
        _titleMenuItems.Clear();
        _titleMenuItems.AddRange(items);

        if (_titleMenuItems.Count == 0) return (string.Empty, -1, 0);

        // Keyboard focus first. Child id=4 visibility no longer marks the
        // selected button while arrowing (log 2026-10-14 07:29: id=4 vis=False
        // on every button). Falling back to the last index then kept the
        // opening line's item for the whole visit.
        var focused = ReadTitleMenuKeyboardLabel(addon) ?? FindTitleMenuFocused(addon);
        var index = FindTitleMenuItemIndex(focused);

        if (index < 0 && _lastTitleMenuIndex >= 0 && _lastTitleMenuIndex < _titleMenuItems.Count)
            index = _lastTitleMenuIndex;

        if (index < 0)
            index = 0;

        return (_titleMenuItems[index], index, _titleMenuItems.Count);
    }

    private int FindTitleMenuItemIndex(string? focusedItem)
    {
        if (string.IsNullOrWhiteSpace(focusedItem)) return -1;

        for (var i = 0; i < _titleMenuItems.Count; i++)
        {
            if (string.Equals(_titleMenuItems[i], focusedItem, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return -1;
    }

    private ScreenContext GetCurrentScreenContext()
    {
        unsafe
        {
            var csPtr = _gameGui.GetAddonByName("ConfigSystem");
            if (!csPtr.IsNull && ((AtkUnitBase*)(nint)csPtr)->IsVisible)
                return ScreenContext.ConfigSystem;

            var titleMenuPtr = _gameGui.GetAddonByName("_TitleMenu");
            if (!titleMenuPtr.IsNull && ((AtkUnitBase*)(nint)titleMenuPtr)->IsVisible)
                return ScreenContext.TitleMenu;

            var titlePtr = _gameGui.GetAddonByName("Title");
            if (!titlePtr.IsNull && ((AtkUnitBase*)(nint)titlePtr)->IsVisible)
                return ScreenContext.Title;
        }

        return ScreenContext.None;
    }

    private unsafe string ReadYesNoQuestion(AtkUnitBase* addon)
    {
        var prompt = AtkText.ReadClean(((AddonSelectYesno*)addon)->PromptText).Trim();
        if (prompt.Length > 0) return prompt;
        for (uint id = 2; id <= 20; id++)
        {
            var node = addon->GetNodeById(id);
            if (node == null || node->Type != NodeType.Text) continue;
            var text = AtkText.Read((AtkTextNode*)node).Trim();
            if (!string.IsNullOrWhiteSpace(text) && text.Length > 2 && !YesNoLabels.Contains(text))
                return text;
        }
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || node->Type != NodeType.Text) continue;
            var text = AtkText.Read((AtkTextNode*)node).Trim();
            if (!string.IsNullOrWhiteSpace(text) && text.Length > 2 && !YesNoLabels.Contains(text))
                return text;
        }
        return string.Empty;
    }

    // -- Pointer-Sicherheitsnetz: eine Implementierung, siehe AtkText --

    // These forward to AtkText so there is exactly ONE VirtualQuery guard in
    // the plugin. They stay as named helpers because 36 call sites here read
    // better with the short name, and because a second copy of the struct
    // layout is exactly how the 44-vs-48-byte bug from 2026-07-09 could creep
    // back in unnoticed.
    private static unsafe bool IsReadable(void* ptr) => AtkText.IsReadable(ptr);

    private static unsafe string DescribeMemory(void* ptr) => AtkText.DescribeMemory(ptr);

    // -- List-Item-Text lesen (abgesichert gegen ung�ltige Renderer-Pointer) --

    private unsafe string ReadListItemText(AtkComponentList* list, int idx)
    {
        // Bound = renderer slots, NOT ListLength: TreeList (Journal) manages
        // its rows in its own Items vector (AtkComponentTreeList.Items @432,
        // ilspycmd 2026-07-11) and leaves the base ListLength at 0 - the old
        // ListLength guard rejected every row, which kept the Journal silent
        // although HoveredItemIndex2 moved (log 2026-07-11 10:35).
        if (idx < 0 || idx >= list->AllocatedItemRendererListLength) return string.Empty;
        try
        {
            var rendererSlot = &list->ItemRendererList[idx];
            if (!IsReadable(rendererSlot)) return string.Empty;

            var renderer = (*rendererSlot).AtkComponentListItemRenderer;
            if (renderer == null || !IsReadable(renderer)) return string.Empty;

            var nodeCount = renderer->UldManager.NodeListCount;
            if (nodeCount == 0 || nodeCount > 128) return string.Empty;

            var nodeList = renderer->UldManager.NodeList;
            if (nodeList == null || !IsReadable(nodeList)) return string.Empty;

            // All visible texts of the row, not just the first one - Journal
            // rows carry level AND quest name ("St. 1" + "Willkommen in
            // Gridania", dump 2026-07-10); invisible nodes are stale slots.
            List<string>? parts = null;
            for (uint i = 0; i < nodeCount; i++)
            {
                var node = nodeList[i];
                if (node == null || node->Type != NodeType.Text || !node->IsVisible()) continue;
                var textNode = (AtkTextNode*)node;
                if (textNode->NodeText.IsEmpty) continue;
                var text = AtkText.Read(textNode);
                if (!string.IsNullOrEmpty(text)) (parts ??= []).Add(text);
            }
            if (parts != null) return JoinDistinctParts(parts);
        }
        catch (Exception ex) { _log.Warning($"[Accessibility] ListItem-Fehler: {ex.Message}"); }
        return string.Empty;
    }

    /// <summary>
    /// ConfigKeybind (Tastenbelegung) row: "command, Taste key" / ", keine
    /// Taste". The bound keys live in button COMPONENTS inside the row
    /// (binding 1 = component id=6, binding 2 = id=5, key label = text id=5
    /// inside each; command label = direct text id=2 - F5 dump 2026-07-17).
    /// The generic reader only sees direct text nodes, so rows were announced
    /// without their keys ("Vorwärts" instead of "Vorwärts, Taste W").
    /// Returns "" when the structure does not match (caller falls back).
    /// </summary>
    private unsafe string ReadConfigKeybindRow(AtkComponentList* list, int idx)
    {
        if (idx < 0 || idx >= list->AllocatedItemRendererListLength) return string.Empty;
        try
        {
            var rendererSlot = &list->ItemRendererList[idx];
            if (!IsReadable(rendererSlot)) return string.Empty;
            var renderer = (*rendererSlot).AtkComponentListItemRenderer;
            if (renderer == null || !IsReadable(renderer)) return string.Empty;
            return ReadConfigKeybindRenderer((AtkComponentBase*)renderer);
        }
        catch (Exception ex) { _log.Warning($"[Accessibility] ConfigKeybind-Zeile: {ex.Message}"); }
        return string.Empty;
    }

    /// <summary>
    /// GrandCompanyExchange (seal quartermaster shop) row: item name + seal
    /// price + amount owned, clearly labelled. The generic reader announced
    /// the bare, unlabelled column order "0, 1.060, name" and doubled it when
    /// a column's visibility flickered between frames (log 2026-07-25). Node
    /// ids from the row template (F5 dump 2026-07-25, identical on every row):
    /// name=id4, price=id7, owned=id10 - all direct visible text nodes of the
    /// ListItemRenderer, so ReadComponentTextById reaches them (the quantity
    /// lives in a nested NumericInput component and is deliberately skipped).
    /// Empty trailing slots (blank name) return "" so the caller falls back.
    /// </summary>
    private unsafe string ReadGrandCompanyRow(AtkComponentList* list, int idx)
    {
        if (idx < 0 || idx >= list->AllocatedItemRendererListLength) return string.Empty;
        try
        {
            var rendererSlot = &list->ItemRendererList[idx];
            if (!IsReadable(rendererSlot)) return string.Empty;
            var renderer = (*rendererSlot).AtkComponentListItemRenderer;
            if (renderer == null || !IsReadable(renderer)) return string.Empty;
            var comp = (AtkComponentBase*)renderer;

            var name = TolkService.Sanitize(ReadComponentTextById(comp, 4));
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            var price = ReadComponentTextById(comp, 7);
            var owned = ReadComponentTextById(comp, 10);
            return AccessibilityStrings.GrandCompanyRow(name, price, owned);
        }
        catch (Exception ex) { _log.Warning($"[Accessibility] GrandCompany-Zeile: {ex.Message}"); }
        return string.Empty;
    }

    /// <summary>
    /// Reads one Tastenbelegung row from its ListItemRenderer component.
    /// Rows without binding button components (section headers like
    /// "Laufen und Steuern") return just their label - only real command
    /// rows get ", Taste X" / ", keine Taste" appended.
    /// </summary>
    private unsafe string ReadConfigKeybindRenderer(AtkComponentBase* renderer)
    {
        try
        {
            var nodeCount = renderer->UldManager.NodeListCount;
            var nodeList = renderer->UldManager.NodeList;
            if (nodeList == null || nodeCount == 0 || nodeCount > 128 || !IsReadable(nodeList))
                return string.Empty;

            string label = string.Empty, key1 = string.Empty, key2 = string.Empty;
            var sawBindingButton = false;
            for (uint i = 0; i < nodeCount; i++)
            {
                var node = nodeList[i];
                if (node == null) continue;
                if (node->Type == NodeType.Text && node->NodeId == 2 && node->IsVisible())
                {
                    label = AtkText.Read((AtkTextNode*)node);
                }
                else if ((int)node->Type >= 1000 && node->NodeId is 5 or 6)
                {
                    var comp = ((AtkComponentNode*)node)->Component;
                    if (comp == null) continue;
                    sawBindingButton = true;
                    var keyText = ReadComponentTextById(comp, 5);
                    if (node->NodeId == 6) key1 = keyText;
                    else key2 = keyText;
                }
            }

            if (string.IsNullOrWhiteSpace(label)) return string.Empty;
            if (!sawBindingButton) return label;
            var keys = new List<string>(2);
            if (!string.IsNullOrWhiteSpace(key1)) keys.Add(key1);
            if (!string.IsNullOrWhiteSpace(key2)) keys.Add(key2);
            return AccessibilityStrings.KeyBindingLine(label, keys);
        }
        catch (Exception ex) { _log.Warning($"[Accessibility] ConfigKeybind-Zeile: {ex.Message}"); }
        return string.Empty;
    }

    /// <summary>
    /// While Tastenbelegung is open, resolves the globally focused node to
    /// its list row and reads it with the dedicated row reader (command plus
    /// bound key). False when the window is closed or the node belongs to no
    /// row (tabs, close button) - the caller falls back to the generic
    /// reader. Runs per frame on purpose: the list scrolls UNDER a fixed
    /// focus node (same node ptr, new row content, log 2026-07-17 13:12),
    /// so the row text must be re-read even without a focus change.
    /// </summary>
    private unsafe bool TryReadConfigKeybindFocusRow(AtkResNode* node, out string text)
    {
        text = string.Empty;
        if (!IsAddonVisible("ConfigKeybind")) return false;
        var renderer = ClimbToItemRenderer(node);
        if (renderer == null)
        {
            // Log once per focus change (_lastFocusedNodePtr is still the
            // previous node here), not per frame.
            if ((nint)node != _lastFocusedNodePtr)
                _log.Info($"[Focus] ConfigKeybind: Node id={node->NodeId} liegt in keinem ListItemRenderer.");
            return false;
        }
        text = ReadConfigKeybindRenderer((AtkComponentBase*)renderer);
        return !string.IsNullOrEmpty(text);
    }

    /// <summary>
    /// While the character-creation "Aussehen" pickers are open, resolves the
    /// globally focused node to its row in a CMF icon/colour list and returns
    /// "position von count". Those rows are pure image swatches without any
    /// text (dump 2026-07-17 16:35: CMFIconFeature rows = ListItemRenderer
    /// with only Image children), so the position is the only speakable
    /// content. ListItemIndex is the renderer's DATA row (ilspycmd
    /// 2026-07-17, offset 388) - correct even when the list scrolls under a
    /// fixed focus node. False when no CMF list owns the renderer - the
    /// caller falls back to the generic reader.
    /// </summary>
    private unsafe bool TryReadCharaMakeIconFocusRow(AtkResNode* node, out string text)
    {
        text = string.Empty;
        // _CharaMakeTitle is visible during the whole character creation
        // (dumps 2026-07-17 16:31 + 16:35) - cheap gate before any scanning.
        if (!IsAddonVisible("_CharaMakeTitle")) return false;
        var renderer = ClimbToItemRenderer(node);
        if (renderer == null) return false;

        var mgr = RaptureAtkUnitManager.Instance();
        if (mgr == null) return false;
        for (var u = 0; u < mgr->AllLoadedUnitsList.Count && u < 256; u++)
        {
            var a = mgr->AllLoadedUnitsList.Entries[u].Value;
            if (a == null || !a->IsVisible) continue;
            if (!a->NameString.StartsWith("CMF", StringComparison.Ordinal)) continue;
            var list = FindListInAddon(a);
            if (list == null) continue;
            var slots = Math.Min(list->AllocatedItemRendererListLength, 64);
            for (var i = 0; i < slots; i++)
            {
                if (list->ItemRendererList[i].AtkComponentListItemRenderer != renderer) continue;
                var count = GetListEntryCount(list);
                var idx   = renderer->ListItemIndex;
                if (count <= 0 || idx < 0 || idx >= count) return false;
                text = AccessibilityStrings.Counter(idx + 1, count);
                // Die Typ-4-Waehler (Gesichtsmerkmale, Taetowierungen) sagen WAS die
                // Zeile ist und ob sie an ist, nicht nur wo sie steht. Sie sind die
                // einzigen Icon-Gitter ohne eigenen CustomizeData-WERT - eine
                // Typ-4-Zeile ist ein Bit in einer Bitmaske - und diese Ansage ist
                // damit ihr einziger Sprecher. User: *"needs to read the toggle when
                // highlighted, not just when toggled. EG: 1 of 5: pointed chin beard:
                // off."* Leer fuer jedes andere Fenster, die Zeile bleibt dann genau
                // wie sie war.
                var feature = _charaMake.DescribeFeatureRow(a->NameString, idx + 1, count);
                if (!string.IsNullOrEmpty(feature)) text = $"{text}, {feature}";
                return true;
            }
        }
        return false;
    }

    /// <summary>First visible, non-empty text node with the given id directly in
    /// an addon's own node list (not inside one of its components).</summary>
    private static unsafe string ReadTopLevelText(AtkUnitBase* addon, uint textNodeId)
    {
        if (addon == null) return string.Empty;
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || node->Type != NodeType.Text || node->NodeId != textNodeId) continue;
            if (!node->IsVisible()) continue;
            var text = AtkText.ReadClean((AtkTextNode*)node).Trim();
            if (text.Length > 0) return text;
        }
        return string.Empty;
    }

    /// <summary>First visible, non-empty text node with the given id inside a
    /// component (direct children only).</summary>
    private static unsafe string ReadComponentTextById(AtkComponentBase* comp, uint textNodeId)
    {
        for (var i = 0; i < comp->UldManager.NodeListCount; i++)
        {
            var node = comp->UldManager.NodeList[i];
            if (node == null || node->Type != NodeType.Text || node->NodeId != textNodeId) continue;
            if (!node->IsVisible()) continue;
            var text = AtkText.Read((AtkTextNode*)node);
            if (!string.IsNullOrEmpty(text)) return text;
        }
        return string.Empty;
    }

    // -- List index probe (which field tracks keyboard navigation?) --

    private static unsafe (int Sel, int Hov, int Hov2, int Hov3, int Held, string Hl) ReadListIndices(AtkComponentList* list)
    {
        // Highlight mask over the renderer slots (ListItem.IsHighlighted,
        // ilspycmd 2026-07-11). AllocatedItemRendererListLength bounds the
        // real allocation - virtual lists allocate fewer slots than ListLength.
        var hl = new StringBuilder();
        var n = Math.Min(list->AllocatedItemRendererListLength, 64);
        for (var i = 0; i < n; i++)
        {
            if (list->ItemRendererList[i].IsHighlighted)
            {
                if (hl.Length > 0) hl.Append(' ');
                hl.Append(i);
            }
        }
        return (list->SelectedItemIndex, list->HoveredItemIndex,
                list->HoveredItemIndex2, list->HoveredItemIndex3,
                list->HeldItemIndex, hl.ToString());
    }

    /// <summary>
    /// Windows whose list rows are spoken by the focus reader only, never by the
    /// generic list announcements (open summary, late-fill, row tracking).
    ///
    /// Shop: the focus reader has always spoken these rows. While FindListInAddon
    /// returned the hidden, empty buyback list, the list path stayed silent;
    /// since it finds the visible buy list it spoke every row too -
    /// "0, 5.541, Mithril-Barbuta" and 8 ms later the focus line cut it off, so
    /// each step began with a bare "0" (log 2026-10-06 19:11:59.901/.909). The
    /// two texts differ (the list path keeps the one-character "Vorrat" column,
    /// English "Bag", Addon sheet row 358), so the speech debounce cannot merge
    /// them, and the list path's open summary was cut off the same way.
    /// Clean path considered: one row reader for both paths, so the debounce
    /// drops the repeat - not taken because it would change what the focus
    /// reader says in every other window too (it drops one-character texts).
    /// Approved by the user 2026-10-06.
    /// </summary>
    private static bool IsFocusOwnedList(string name) => name == "Shop";

    private unsafe void TrackListIndices(string name, AtkComponentList* list)
    {
        var state = ReadListIndices(list);
        if (!_listIndexState.TryGetValue(name, out var prev))
        {
            _listIndexState[name] = state;
            _log.Info($"[ListProbe] {name} Basis: Sel={state.Sel} Hov={state.Hov} Hov2={state.Hov2} Hov3={state.Hov3} Held={state.Held} HL=[{state.Hl}] Len={list->ListLength}");
            return;
        }
        if (state == prev) return;

        _listIndexState[name] = state;
        _log.Info($"[ListProbe] {name}: Sel={state.Sel} Hov={state.Hov} Hov2={state.Hov2} Hov3={state.Hov3} Held={state.Held} HL=[{state.Hl}]");

        // WORKAROUND: the focus reader already speaks this row; see IsFocusOwnedList.
        if (IsFocusOwnedList(name)) return;

        // Announce the row of whichever candidate moved. Priority is only a
        // tie-breaker; the probe log shows which one actually fired so the
        // list can be trimmed to the verified field afterwards.
        var idx = -1;
        if      (state.Sel  != prev.Sel  && state.Sel  >= 0) idx = state.Sel;
        else if (state.Hov  != prev.Hov  && state.Hov  >= 0) idx = state.Hov;
        else if (state.Hov2 != prev.Hov2 && state.Hov2 >= 0) idx = state.Hov2;
        else if (state.Hov3 != prev.Hov3 && state.Hov3 >= 0) idx = state.Hov3;
        else if (state.Hl != prev.Hl && state.Hl.Length > 0)
            idx = int.Parse(state.Hl.Split(' ')[0]);
        if (idx < 0) return;

        // The focus reader is silent on these cards. One line from here.
        if (name == "AetherCurrent")
        {
            AnnounceAetherListMove(list);
            return;
        }

        // Dedicated row readers give labelled, stable text; the generic reader
        // is the fallback if the structure drifts. Stable text also fixes the
        // double announcement: the idx|text dedup below drops the repeat when a
        // column briefly flickers between frames (log 2026-07-25 GrandCompany).
        // Loot roll: the rows hold no name at all, only the roll number, so the
        // generic reader announced a bare "0" (log 2026-08-12 20:38:10). The
        // service reads the row from the window's own item table instead and
        // hands back an identity without the countdown - otherwise the changing
        // seconds would slip past the dedup on every cursor flicker.
        var dedupKey = string.Empty;
        var text     = name == "NeedGreed" ? _lootRolls.DescribeRollRow(idx, out dedupKey) : string.Empty;
        if (string.IsNullOrEmpty(text))
            text = name switch
            {
                "ConfigKeybind"        => ReadConfigKeybindRow(list, idx),
                "GrandCompanyExchange" => ReadGrandCompanyRow(list, idx),
                _                      => string.Empty,
            };
        if (string.IsNullOrEmpty(text)) text = ReadListItemText(list, idx);
        // CharaMake-Aussehen-Picker (CMFIcon*/CMFColor*): rows are pure image
        // swatches without text (dump 2026-07-17 16:35) - the position is the
        // only speakable content.
        if (string.IsNullOrEmpty(text) && name.StartsWith("CMF", StringComparison.Ordinal))
            text = AccessibilityStrings.Counter(idx + 1, GetListEntryCount(list));
        if (string.IsNullOrEmpty(text)) return;
        var announce = $"{idx}|{(dedupKey.Length > 0 ? dedupKey : text)}";
        if (_lastListAnnounce.TryGetValue(name, out var lastA) && lastA == announce) return;
        _lastListAnnounce[name] = announce;
        _log.Info($"[Accessibility] {name} List-Navigation: [{idx}] {text}");
        // Charakterauswahl: nicht den nackten Namen sprechen — Detail-Panel
        // liefert Job/Ort wenige Frames spaeter (Log 2026-09-14 16:30).
        if (name == "_CharaSelectListMenu")
        {
            BeginCharaSelectAnnounce(text);
            return;
        }
        _tolk.SpeakInterrupt(AppendShopGearInfo(text));
    }

    // Row count for announcements: TreeList keeps the base ListLength at 0
    // and counts its rows in the derived Items vector instead (Journal said
    // "0 Eintraege"; AtkComponentTreeList.Items @432, ilspycmd 2026-07-11).
    private static unsafe int GetListEntryCount(AtkComponentList* list)
    {
        if (list->ListLength > 0) return list->ListLength;
        if (((AtkComponentBase*)list)->GetComponentType() == ComponentType.TreeList)
            return (int)((AtkComponentTreeList*)list)->Items.LongCount;
        return list->ListLength;
    }

    // TreeList (Journal) inherits AtkComponentList at offset 0
    // ([Inherits<AtkComponentList>(0)], ilspycmd 2026-07-10) - the cast below
    // is safe and SelectedItemIndex/ListLength work for both.
    private static bool IsListComponent(ComponentType type) =>
        type is ComponentType.List or ComponentType.TreeList;

    /// <summary>
    /// Finds the list belonging to a window, looking inside its ATTACHED CHILD
    /// windows as well. The online window (Social) is the reason: switching a
    /// tab attaches a separate addon (FriendList / SocialList / PartyMemberList,
    /// "Social ReceiveEvent: type=ChildAddonAttached" - log 2026-07-18 17:05)
    /// and the entries live THERE, so searching only the host found nothing
    /// ("Liste NICHT gefunden") and the tab was announced without its content.
    ///
    /// The link is by id, not by name: AtkUnitBase carries Id, ParentId and
    /// HostId (ilspycmd 2026-07-18). Which of the two back-references the game
    /// sets for this window family is not documented, so both are accepted and
    /// the log names the one that matched - no hardcoded child-name list.
    /// </summary>
    /// <param name="excludeId">
    /// Id of a child window to ignore. During a tab switch the OLD child is
    /// still open and still full while the new one does not exist yet (log
    /// 2026-07-18 17:14:54: switch at .081, FriendList opens .152,
    /// PartyMemberList closes .189) - without this the announcement picked up
    /// the previous tab's entries, so every tab was read with the content of
    /// the one before it. A non-empty list is not proof that it is the RIGHT
    /// list.
    /// </param>
    private unsafe AtkComponentList* FindListInHostOrChild(
        AtkUnitBase* host, out string source, out ushort childId, ushort excludeId = 0)
    {
        source  = string.Empty;
        childId = 0;

        var own = FindListInAddon(host);
        if (own != null) { source = host->NameString; return own; }

        var hostId = host->Id;
        // Id 0 would match every unrelated addon whose back-reference is unset.
        if (hostId == 0) return null;

        var mgr = RaptureAtkUnitManager.Instance();
        if (mgr == null) return null;

        for (var i = 0; i < mgr->AllLoadedUnitsList.Count && i < 256; i++)
        {
            var child = mgr->AllLoadedUnitsList.Entries[i].Value;
            if (child == null || child == host || !child->IsVisible) continue;
            if (excludeId != 0 && child->Id == excludeId) continue;

            var viaHost   = child->HostId   == hostId;
            var viaParent = child->ParentId == hostId;
            if (!viaHost && !viaParent) continue;

            var list = FindListInAddon(child);
            if (list == null) continue;

            childId = child->Id;
            source  = $"{child->NameString} (via {(viaHost ? "HostId" : "ParentId")})";
            return list;
        }
        return null;
    }

    /// <summary>
    /// Name of the currently attached child window of the online window, or an
    /// empty string. Used to clear its deferred "list was empty" announcement
    /// once the tab sentence has already spoken its content.
    /// </summary>
    private unsafe string FindSocialChildName(AtkUnitBase* host, ushort childId)
    {
        if (childId == 0) return string.Empty;
        var mgr = RaptureAtkUnitManager.Instance();
        if (mgr == null) return string.Empty;
        for (var i = 0; i < mgr->AllLoadedUnitsList.Count && i < 256; i++)
        {
            var child = mgr->AllLoadedUnitsList.Entries[i].Value;
            if (child != null && child->Id == childId) return child->NameString;
        }
        return string.Empty;
    }

    /// <summary>
    /// True while a Social tab announcement is in flight and this addon is one
    /// of the online window's attached children. Those children speak through
    /// the generic focus path with SpeakInterrupt and cut the tab name off
    /// 87 ms after it started (log 2026-07-18 17:05:54.929 -> .016): the player
    /// heard a friend's name but never which tab they had landed on.
    /// This is an ordering rule in the speech layer, not a game-logic bypass -
    /// the child speaks again as soon as the context has been delivered.
    /// </summary>
    /// <summary>
    /// True while a Social tab announcement is being prepared or has just been
    /// spoken - covers both the wait for the content and the grace window after
    /// it. Only meaningful while the online window is actually open.
    /// </summary>
    private bool IsSocialAnnouncementInFlight()
    {
        if (_pendingSocialTab == null
            && (DateTime.UtcNow - _socialTabSpokenAt).TotalSeconds >= SocialTabGraceS)
            return false;
        return IsAddonVisible("Social");
    }

    private unsafe bool IsSocialChildDuringGrace(string name, AtkUnitBase* addon)
    {
        if (name == "Social" || addon == null) return false;
        if (!IsSocialAnnouncementInFlight()) return false;

        var socialPtr = _gameGui.GetAddonByName("Social");
        if (socialPtr.IsNull) return false;

        var socialId = ((AtkUnitBase*)(nint)socialPtr)->Id;
        if (socialId == 0) return false;

        return addon->HostId == socialId || addon->ParentId == socialId;
    }

    /// <summary>
    /// The window's list. With several lists the VISIBLE one wins: the gil shop
    /// (Shop) holds its buyback list (id=17) before its buy list (id=16) and
    /// only hides whichever tab is not active (dumps 2026-10-06 19:04/19:05).
    /// Taking the first list read the hidden, usually empty buyback list on the
    /// Buy tab and announced "Keine Einträge" over 14 wares. When no list is
    /// visible, the first one is returned as before.
    /// </summary>
    private static unsafe AtkComponentList* FindListInAddon(AtkUnitBase* addon)
    {
        AtkComponentList* first = null;

        // Component nodes carry RAW type values >= 1000 (NodeType.Component
        // = 10000 is only what GetNodeType() returns, ilspycmd 2026-07-11).
        // The old check `Type != NodeType.Component` was therefore NEVER true
        // for real components - this function returned null since its
        // introduction and the universal list navigation was dead code
        // (Journal/SystemMenu/SelectString all silent, log 2026-07-11).
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || (int)node->Type < 1000) continue;
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null) continue;
            if (IsListComponent(comp->GetComponentType()))
            {
                if (node->IsVisible()) return (AtkComponentList*)comp;
                if (first == null) first = (AtkComponentList*)comp;
                continue;
            }
            // A DropDownList keeps its options in an inner List component. That
            // is a collapsed SETTING inside a form, never the window's own menu.
            // Descending into it made the chat-log config panel announce
            // "24-Stunden-Format, 2 Einträge" on open (log 2026-08-02 15:35:01,
            // user: "liest Sachen vor die eigentlich nicht in dem Fenster sein
            // sollten") and, worse, PushMenu then tracked that one dropdown
            // instead of the panel's real controls. Verified against the dump
            // docs/dumps/ConfigCharaChatLogGen_2026-08-02.txt: DropDownList(10)
            // nodes 33/30/14, each holding a List(9). Only the INNER search is
            // restricted - a List sitting at top level stays the window list.
            if (comp->GetComponentType() == ComponentType.DropDownList) continue;
            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                var inner = comp->UldManager.NodeList[j];
                if (inner == null || (int)inner->Type < 1000) continue;
                var innerComp = ((AtkComponentNode*)inner)->Component;
                if (innerComp == null) continue;
                if (!IsListComponent(innerComp->GetComponentType())) continue;
                if (node->IsVisible() && inner->IsVisible()) return (AtkComponentList*)innerComp;
                if (first == null) first = (AtkComponentList*)innerComp;
            }
        }
        return first;
    }

    // -- Bestiarium (Jagdtagebuch / MonsterNote) --------------------
    //
    // Datenmodell (ilspycmd 2026-07-12): AtkComponentTreeList.Items (@432) =
    // logische Zeilen in visueller Reihenfolge; jedes AtkComponentTreeListItem
    // traegt StringValues (@24, die vom Spiel gesetzten Anzeige-Strings) und
    // einen Renderer-Zeiger (@48). Der fokussierte Node liegt in einem
    // ListItemRenderer - wir klettern hoch, ordnen ihn einer Item-Zeile zu und
    // lesen deren Strings (Name + Fortschritt). Die Listen-Indizes bewegen sich
    // hier bei Tastatur-Navigation NICHT (Log 2026-07-12: alle -1).

    private string _lastBestiaryRow = string.Empty;
    private nint   _lastBestiaryRendererPtr;
    private string? _selectedBestiaryMonster;
    // Last announced AgentMonsterNote tab (ClassId / ClassIndex / Rank / BaseId).
    private byte _lastBestiaryClassId;
    private byte _lastBestiaryClassIndex = 255;
    private byte _lastBestiaryRank = 255;
    private uint _lastBestiaryBaseId = uint.MaxValue;

    /// <summary>
    /// The hunting log monster whose row is currently focused in the open
    /// bestiary, or null (bestiary closed / a rank or reward row selected).
    /// Plugin.cs uses this for the auto-walk key: track the monster nearby
    /// or announce its habitat.
    /// </summary>
    public string? SelectedBestiaryMonster =>
        _selectedBestiaryMonster != null && IsAddonVisible("MonsterNote")
            ? _selectedBestiaryMonster
            : null;

    private unsafe void OnMonsterNoteUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible)
        {
            _lastBestiaryClassIndex = 255;
            _lastBestiaryRank = 255;
            _lastBestiaryBaseId = uint.MaxValue;
            return;
        }

        // Class / company tabs first. Naming uses ClassId*BaseId (sheet block),
        // not only ClassIndex — GC tabs are ClassId 1/2/3 with BaseId 1000000
        // while ClassIndex stays 8/9/10 (AgentMonsterNote.GetMonsterNoteIdForIndex).
        AnnounceBestiaryClassTabIfChanged();

        var tree = FindTreeList(addon);
        if (tree == null) return;

        var stage = AtkStage.Instance();
        if (stage == null || stage->AtkInputManager == null) return;
        var focus = stage->AtkInputManager->FocusedNode;
        if (focus == null) return;

        var renderer = ClimbToItemRenderer(focus);
        if (renderer == null) return;

        var (row, index, total) = ReadTreeRow(tree, renderer, out _);
        if ((nint)renderer == _lastBestiaryRendererPtr && row == _lastBestiaryRow) return;

        _lastBestiaryRendererPtr = (nint)renderer;
        _lastBestiaryRow = row;
        if (string.IsNullOrEmpty(row)) return;

        _selectedBestiaryMonster = null;

        if (!TryExtractBestiaryMonster(row, out var monster))
        {
            // Inside the hunting log the cursor also crosses rank headers
            // ("Thaumaturg 01") and reward rows ("75, Vergütung"). The user
            // only wants the monsters, so those stay silent (decision
            // 2026-07-19). Rows OUTSIDE the tree list are the rank picker -
            // silencing those would make rank selection unusable.
            if (index >= 0 && total > 0) return;
            var className = ReadBestiaryClassName();
            _tolk.SpeakInterrupt(TryFormatBestiaryRank(row, className, out var rankRow) ? rankRow : row);
            return;
        }

        // Monster rows get their habitat appended (MonsterNoteTarget sheet) so
        // the user hears WHERE to hunt; the name also arms the auto-walk key.
        // No "x von y" prefix: that count includes the rows filtered out above.
        var announce = row;
        var habitat = _bestiary.GetHabitat(monster);
        if (habitat != null)
        {
            _selectedBestiaryMonster = monster;
            announce += AccessibilityStrings.LivesIn(habitat);
        }
        else
        {
            // Name mismatch UI vs. BNpcName sheet - log for ground truth.
            _log.Info($"[Bestiary] Kein Lebensraum für '{monster}' (kein Sheet-Treffer).");
        }
        _tolk.SpeakInterrupt(announce);
    }

    /// <summary>
    /// Speaks the hunting-log class or company when the agent tab changes.
    /// Rank is 0-based in the agent; spoken as 1-based like the window.
    /// </summary>
    private unsafe void AnnounceBestiaryClassTabIfChanged()
    {
        var agent = AgentMonsterNote.Instance();
        if (agent == null) return;

        if (agent->ClassIndex == _lastBestiaryClassIndex
            && agent->ClassId == _lastBestiaryClassId
            && agent->Rank == _lastBestiaryRank
            && agent->BaseId == _lastBestiaryBaseId)
            return;

        var isSwitch = _lastBestiaryClassIndex != 255;
        _lastBestiaryClassId = agent->ClassId;
        _lastBestiaryClassIndex = agent->ClassIndex;
        _lastBestiaryRank = agent->Rank;
        _lastBestiaryBaseId = agent->BaseId;

        var name = _huntingLog.ResolveAgentTabName(
            agent->ClassId, agent->BaseId, agent->Rank, agent->ClassIndex);
        if (string.IsNullOrEmpty(name))
        {
            _log.Info($"[Bestiary] Tab ohne Namen: ClassId={agent->ClassId} " +
                      $"ClassIndex={agent->ClassIndex} BaseId={agent->BaseId} Rank={agent->Rank}");
            return;
        }

        var rank = agent->Rank + 1;
        var spoken = AccessibilityStrings.BestiaryClassTab(name, rank);
        _log.Info($"[Bestiary] Registerkarte: '{spoken}' " +
                  $"(ClassId={agent->ClassId} ClassIndex={agent->ClassIndex} BaseId={agent->BaseId})");
        if (isSwitch) _tolk.SpeakInterrupt(spoken);
        else          _tolk.Speak(spoken);
    }

    /// <summary>Display name for the tab currently selected in the agent, or empty.</summary>
    private unsafe string ReadBestiaryClassName()
    {
        var agent = AgentMonsterNote.Instance();
        if (agent == null) return string.Empty;
        return _huntingLog.ResolveAgentTabName(
            agent->ClassId, agent->BaseId, agent->Rank, agent->ClassIndex);
    }

    /// <summary>
    /// Monster rows read "Name, X von Y" after formatting; rank headers and
    /// rewards carry no progress token. Returns the name part of such a row.
    /// </summary>
    private static bool TryExtractBestiaryMonster(string formattedRow, out string monster)
    {
        monster = string.Empty;
        string? name = null;
        var hasProgress = false;
        foreach (var part in formattedRow.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (IsSpokenProgress(part)) hasProgress = true;
            else name ??= part;
        }
        if (!hasProgress || name == null || name.All(char.IsDigit)) return false;
        monster = name;
        return true;
    }

    /// <summary>True for a progress token as spoken by FormatBestiaryRow
    /// ("0 von 3" / "0 of 3"). The connector comes from the same place that
    /// PRINTS it - hard-coding "von" here made the whole hunting log vanish in
    /// English, because a row without a recognised progress token is skipped.</summary>
    private static bool IsSpokenProgress(string part) => TryParseSpokenProgress(part, out _, out _);

    /// <summary>The two numbers behind a spoken progress token ("3 von 48").</summary>
    private static bool TryParseSpokenProgress(string part, out int done, out int total)
    {
        done = 0;
        total = 0;
        var pieces = part.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return pieces.Length == 3
            && pieces[0].All(char.IsDigit)
            && pieces[1] == AccessibilityStrings.CounterConnector
            && pieces[2].All(char.IsDigit)
            && int.TryParse(pieces[0], out done)
            && int.TryParse(pieces[2], out total);
    }

    /// <summary>
    /// Names the rank picker rows, which the window renders as bare numbers:
    /// "1, 10 von 10" says neither what the 1 nor what the counter is (dump
    /// 2026-08-17, MonsterNote node 16 - a List OUTSIDE the tree, text nodes
    /// "1" and "10/10").
    ///
    /// The counter counts the rank's ENTRIES, not kills: every rank holds
    /// exactly ten MonsterNote rows (sheet-verified 2026-08-17 - Thaumaturg is
    /// rows 70001-70050, so rank 3 is 70021-70030). That those ten rows are one
    /// rank is confirmed by the window header: their kill counts add up to 48,
    /// exactly the "3/48" it shows for rank 3, while the rank row for the same
    /// rank reads "0/10".
    ///
    /// Recognised by SHAPE - a bare number plus one progress token - not by node
    /// id: ids repeat across components (see the tree list rows), and the only
    /// other focusable list in this window is the class filter, whose rows carry
    /// names ("Alle anzeigen"), never this shape.
    /// </summary>
    private static bool TryFormatBestiaryRank(string row, string className, out string spoken)
    {
        spoken = string.Empty;
        var parts = row.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 2) return false;

        var rank = parts.FirstOrDefault(p => p.Length > 0 && p.All(char.IsDigit));
        var progress = parts.FirstOrDefault(p => IsSpokenProgress(p));
        if (rank == null || progress == null) return false;
        if (!TryParseSpokenProgress(progress, out var done, out var total)) return false;

        spoken = AccessibilityStrings.BestiaryRankRow(className, rank, done, total);
        return true;
    }

    /// <summary>
    /// Reads the whole open bestiary (Hunting Log) TreeList aloud: every logical
    /// row in visual order (rank headers, monsters with progress, rewards). Bound
    /// to a key so the user hears the full list at once instead of arrowing
    /// through it. Reads the game's own display strings - no sheet mapping.
    /// </summary>
    public unsafe void AnnounceBestiaryOverview()
    {
        var ptr = _gameGui.GetAddonByName("MonsterNote");
        if (ptr.IsNull || !((AtkUnitBase*)(nint)ptr)->IsVisible)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.BestiaryNotOpen);
            return;
        }

        var addon = (AtkUnitBase*)(nint)ptr;
        var tree = FindTreeList(addon);
        if (tree == null)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.BestiaryListNotFound);
            return;
        }

        var total = (int)tree->Items.LongCount;
        var rows = new List<string>();
        for (var i = 0; i < total; i++)
        {
            var item = tree->Items[i].Value;
            if (item == null) continue;
            var text = ReadItemStrings(item);
            if (string.IsNullOrEmpty(text) && item->Renderer != null)
                text = ReadRendererTexts(item->Renderer);
            text = FormatBestiaryRow(text);
            if (string.IsNullOrEmpty(text)) continue;
            // Monsters only - rank headers and rewards are skipped here for the
            // same reason as in OnMonsterNoteUpdate.
            if (!TryExtractBestiaryMonster(text, out var monster)) continue;
            // Habitat so the overview answers "where to go"
            if (_bestiary.GetHabitat(monster) is { } habitat)
                text += AccessibilityStrings.LivesIn(habitat);
            rows.Add(text);
        }

        _log.Info($"[Bestiary] Uebersicht: {rows.Count} Monster von {total} Items");
        if (rows.Count == 0)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.NoMonstersInList);
            return;
        }
        _tolk.SpeakInterrupt(AccessibilityStrings.BestiaryOverview(rows.Count, string.Join(". ", rows)));
    }

    private static unsafe AtkComponentTreeList* FindTreeList(AtkUnitBase* addon)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || (int)node->Type < 1000) continue;
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp != null && comp->GetComponentType() == ComponentType.TreeList)
                return (AtkComponentTreeList*)comp;
        }
        return null;
    }

    private static unsafe AtkComponentListItemRenderer* ClimbToItemRenderer(AtkResNode* node)
    {
        for (var up = 0; up < 8 && node != null; up++)
        {
            if ((int)node->Type >= 1000)
            {
                var comp = ((AtkComponentNode*)node)->Component;
                if (comp != null && comp->GetComponentType() == ComponentType.ListItemRenderer)
                    return (AtkComponentListItemRenderer*)comp;
            }
            node = node->ParentNode;
        }
        return null;
    }

    private unsafe (string Text, int Index, int Total) ReadTreeRow(
        AtkComponentTreeList* tree, AtkComponentListItemRenderer* renderer, out AtkComponentTreeListItem* item)
    {
        var total = (int)tree->Items.LongCount;
        var index = -1;
        item = null;
        for (var i = 0; i < total; i++)
        {
            var it = tree->Items[i].Value;
            if (it != null && it->Renderer == renderer) { index = i; item = it; break; }
        }

        var text = item != null ? ReadItemStrings(item) : string.Empty;
        if (string.IsNullOrEmpty(text)) text = ReadRendererTexts(renderer);
        return (FormatBestiaryRow(text), index, total);
    }

    /// <summary>The game's own display strings for a TreeList row (StringValues).</summary>
    private static unsafe string ReadItemStrings(AtkComponentTreeListItem* item)
    {
        var parts = new List<string>();
        var n = (int)item->StringValues.LongCount;
        for (var i = 0; i < n; i++)
        {
            var s = item->StringValues[i];
            if (!s.HasValue) continue;
            var t = s.ToString().Trim();
            if (!string.IsNullOrEmpty(t)) parts.Add(t);
        }
        return string.Join(", ", parts);
    }

    /// <summary>Fallback: visible text nodes of a row's renderer in node order.</summary>
    private static unsafe string ReadRendererTexts(AtkComponentListItemRenderer* renderer)
    {
        var comp = (AtkComponentBase*)renderer;
        var parts = new List<string>();
        for (var i = 0; i < comp->UldManager.NodeListCount; i++)
        {
            var n = comp->UldManager.NodeList[i];
            if (n == null || n->Type != NodeType.Text || !n->IsVisible()) continue;
            var t = AtkText.Read((AtkTextNode*)n).Trim();
            if (!string.IsNullOrEmpty(t)) parts.Add(t);
        }
        return string.Join(", ", parts);
    }

    /// <summary>"0/3, Marienkaefer" -> "Marienkaefer, 0 von 3": moves the progress
    /// token to the end and spells it out for speech; order otherwise preserved.</summary>
    private static string FormatBestiaryRow(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var parts = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var names = new List<string>();
        var progress = new List<string>();
        foreach (var p in parts)
        {
            if (TryFormatProgress(p, out var pretty)) progress.Add(pretty);
            else names.Add(p);
        }
        return string.Join(", ", names.Concat(progress));
    }

    private static bool TryFormatProgress(string part, out string result)
    {
        result = part;
        var slash = part.IndexOf('/');
        if (slash <= 0 || slash >= part.Length - 1) return false;
        var left = part[..slash];
        var right = part[(slash + 1)..];
        if (left.All(char.IsDigit) && right.All(char.IsDigit))
        {
            result = AccessibilityStrings.Counter(left, right);
            return true;
        }
        return false;
    }

    // -- Handwerker-Notizbuch (RecipeNote) --------------------------
    //
    // Vorher lief das Fenster komplett ueber den generischen Pfad und war damit
    // unbenutzbar. Gemessen (Log 2026-08-08 09:52:04, Oeffnen bis erste
    // Navigation) kamen genau vier Ansagen: "HANDWERKER-NOTIZBUCH", "NEU",
    // "Menue, 1 Eintraege", "Favoriten, NEU" - und beim Weiterblaettern "0/40"
    // und "Zuletzt gesucht". Klasse, Stufe, Rezeptname und saemtliche
    // Rezeptwerte kamen NIE vor. Die drei Ursachen, alle im Dump desselben
    // Tages belegt:
    //   - "NEU" ist ein UNSICHTBARER Marker-Text in jeder Listenzeile
    //     (id=3 bzw. id=10, Flag 0x0023); der Fokus-Leser griff ihn ab statt
    //     der Zeilenbeschriftung.
    //   - "Menue, 1 Eintraege" zaehlte die Favoriten-Liste (id=30, ListLen=1);
    //     die echte Rezeptliste ist eine TreeList (id=45) und wurde nie erreicht.
    //   - "0/40" ist der Zeichenzaehler des Suchfelds (id=26 -> id=17).
    //
    // Datenquelle ist deshalb NICHT der Node-Baum per id, sondern die benannten
    // Felder von AddonRecipeNote (ilspycmd 2026-08-08). Der Dump bestaetigt
    // ihre Bedeutung Feld fuer Feld: CurrentJobName id=10 "Alchemist",
    // CurrentJobLevel id=7 "Stufe 5", SelectedRecipeName id=63,
    // SelectedRecipeDifficulty id=66 zu Label id=65 "Fertig mit",
    // SelectedRecipeDurability id=69 zu id=68 "Belastbar bis",
    // SelectedRecipeMaximumQuality id=74 zu id=71 "Qualitaet",
    // ...QuantityCraftable... id=78 zu id=77 "Herstellbar",
    // Ingredients id=94..89 (Name id=18 als Item-Link), Crystals id=83/82,
    // CharacteristicsTexts id=54..50 ("Empfohlen: Kunstfertigkeit min. 22").
    //
    // Die Zeile unter dem Cursor kommt ueber denselben Fokus-Weg wie das
    // Bestiarium (ClimbToItemRenderer): in TreeLists bleiben die Listen-Indizes
    // bei Tastaturnavigation nachweislich stehen (Log 2026-07-12), der globale
    // FocusedNode wandert dagegen mit.

    private string _lastRecipeJob = string.Empty;
    private string _lastRecipeRow = string.Empty;
    private nint   _lastRecipeRendererPtr;

    /// <summary>
    /// True when the keyboard focus sits inside one of the crafting log's three
    /// lists (recipes, level ranges, favourites) - either on a row or on the
    /// list container itself. Used to keep the generic focus reader out of them:
    /// <see cref="OnRecipeNoteUpdate"/> speaks the rows properly, and on the
    /// CONTAINER the generic reader had nothing but the invisible "NEU" marker
    /// to offer (log 2026-08-08 10:20:10.907, focus on the TreeList id=39 - not
    /// on a row, which is why checking for a row renderer alone let it through).
    /// Membership is checked against the addon's own node tree, not just "is the
    /// window open", so a list in a window ON TOP of the log keeps its generic
    /// announcement.
    /// </summary>
    private unsafe bool IsFocusInRecipeNoteRow(AtkResNode* focused)
    {
        var ptr = _gameGui.GetAddonByName("RecipeNote");
        if (ptr.IsNull) return false;
        var addon = (AtkUnitBase*)(nint)ptr;
        if (!addon->IsVisible) return false;
        if (!IsNodeInAddon(focused, addon)) return false;
        return ClimbToItemRenderer(focused) != null || IsInsideListComponent(focused);
    }

    /// <summary>True when the node sits in (or is) a List/TreeList component.</summary>
    private static unsafe bool IsInsideListComponent(AtkResNode* node)
    {
        for (var up = 0; up < 8 && node != null; up++)
        {
            if ((int)node->Type >= 1000)
            {
                var comp = ((AtkComponentNode*)node)->Component;
                if (comp != null && IsListComponent(comp->GetComponentType())) return true;
            }
            node = node->ParentNode;
        }
        return false;
    }

    // -- Ansichts-Umschalter (Knopf id=34 / id=35) -------------------------
    //
    // Unter "Rezepte" steht ein Knopf aus zwei (id=34) bzw. drei (id=35) Haelften,
    // nur Bilder, ohne Tooltip-Bindung - der Fokus stand stumm darauf. Gelesen in
    // ffxiv_dx11.exe 2026.09.15 (docs/game-api.md, "Handwerkernotizbuch:
    // Ansichts-Umschalter"):
    //   - Ein Klick kommt als ButtonClick param 23 an; AddonRecipeNote leitet ihn
    //     an 0x1412365A0 weiter, das FireCallback(4, [Int 2, -, -, -], true)
    //     ruft. Die Mausposition kommt im Pfad nicht vor: welche Haelfte, ist egal.
    //   - AgentRecipeNote schaltet bei Wert 2 reihum 0 -> 1 -> 2 -> 0, aber nur
    //     in freigeschaltete Ansichten; sonst tut es nichts.
    //   - Der Listenaufbau (0x140C90F50) legt Ansicht und Freischaltung in die
    //     NumberArray RecipeNote: [0x89] = Ansicht, [0x8A] = Bitmaske 1|2|4.
    //     Ueberschrift der Liste: Ansicht 0 = Addon 1710, Ansicht 1 = Addon 1711.
    //     Der Name von Ansicht 2 kommt aus einer anderen Tabelle (nicht ermittelt).
    //   - Num0 auf dem Knopf erreicht das Fenster gar nicht (Messung 2026-10-11
    //     11:10, kein Ereignis) - der Mod schluckt die Taste also nicht, er
    //     schickt nur zusaetzlich dieselbe Meldung wie ein Mausklick.

    private static readonly uint[] RecipeViewButtonIds = [34, 35];
    private const int RecipeViewModeIndex = 0x89;
    private const int RecipeViewMaskIndex = 0x8A;
    private const int RecipeViewModeCount = 3;
    private static readonly uint[] RecipeViewAddonRows = [1710, 1711];
    private const long RecipeViewVerifyMs = 1000;

    private bool _recipeViewPending;
    private int  _recipeViewBefore;
    private long _recipeViewDeadline;

    /// <summary>
    /// The crafting log's view state as the window itself shows it: the active
    /// view (0..2) and the mask of views the game lets the player switch to.
    /// False when the window or its number array is not there.
    /// </summary>
    private static unsafe bool TryReadRecipeView(out int mode, out int mask)
    {
        mode = 0;
        mask = 0;
        var stage = AtkStage.Instance();
        if (stage == null) return false;
        var numbers = stage->GetNumberArrayData()[(int)NumberArrayType.RecipeNote];
        if (numbers == null || numbers->AtkArrayData.Size <= RecipeViewMaskIndex) return false;
        mode = numbers->IntArray[RecipeViewModeIndex];
        mask = numbers->IntArray[RecipeViewMaskIndex];
        return mode is >= 0 and < RecipeViewModeCount;
    }

    /// <summary>The game's own name for a view: the heading it puts over the
    /// recipe list. View 2 has no Addon row (see the block comment above).</summary>
    private string RecipeViewName(int mode)
    {
        if (mode < RecipeViewAddonRows.Length)
        {
            var text = _data.GetExcelSheet<Lumina.Excel.Sheets.Addon>()
                .GetRowOrDefault(RecipeViewAddonRows[mode])?.Text.ExtractText().Trim();
            if (!string.IsNullOrEmpty(text)) return text;
            _log.Warning($"[RecipeView] Addon-Zeile {RecipeViewAddonRows[mode]} leer oder fehlt.");
        }
        return AccessibilityStrings.RecipeViewNumber(mode + 1);
    }

    /// <summary>"Rezeptansicht: name, Umschalter, n von m" - or, with only one
    /// view unlocked, the note that there is nothing to switch to.</summary>
    private string DescribeRecipeView(int mode, int mask)
    {
        var enabled = new List<int>();
        for (var m = 0; m < RecipeViewModeCount; m++)
            if ((mask & (1 << m)) != 0) enabled.Add(m);

        var name = RecipeViewName(mode);
        var position = enabled.IndexOf(mode) + 1;
        return enabled.Count <= 1 || position == 0
            ? AccessibilityStrings.RecipeViewSingle(name)
            : AccessibilityStrings.RecipeViewPosition(name, position, enabled.Count);
    }

    /// <summary>The view button (id 34 or 35) of a visible crafting log when the
    /// focus sits on it or inside it (the focus lands on its Collision child).</summary>
    private unsafe AtkUnitBase* FindFocusedRecipeViewButton(AtkResNode* focused)
    {
        if (focused == null) return null;
        var ptr = _gameGui.GetAddonByName("RecipeNote");
        if (ptr.IsNull) return null;
        var addon = (AtkUnitBase*)(nint)ptr;
        if (!addon->IsVisible || !IsNodeInAddon(focused, addon)) return null;

        foreach (var id in RecipeViewButtonIds)
        {
            var button = addon->GetNodeById(id);
            if (button == null || !button->IsVisible()) continue;
            for (var node = focused; node != null; node = node->ParentNode)
                if (node == button) return addon;
        }
        return null;
    }

    /// <summary>Focus reader for the view button.</summary>
    private unsafe bool TryReadRecipeViewButton(AtkResNode* focused, out string text)
    {
        text = string.Empty;
        if (FindFocusedRecipeViewButton(focused) == null) return false;
        if (!TryReadRecipeView(out var mode, out var mask))
        {
            _log.Warning("[RecipeView] Ansicht nicht lesbar (NumberArray RecipeNote fehlt oder Wert ausserhalb).");
            text = AccessibilityStrings.RecipeViewUnreadable;
            return true;
        }
        text = DescribeRecipeView(mode, mask);
        return true;
    }

    /// <summary>
    /// Numpad0 on the view button: sends exactly what a mouse click sends and
    /// arms <see cref="RecipeViewVerifyTick"/>, which announces the view the
    /// window shows afterwards. Never swallows the key; does nothing unless the
    /// focus is on the button.
    /// </summary>
    public unsafe void ToggleRecipeViewIfFocused()
    {
        var stage = AtkStage.Instance();
        if (stage == null || stage->AtkInputManager == null) return;
        var addon = FindFocusedRecipeViewButton(stage->AtkInputManager->FocusedNode);
        if (addon == null) return;

        if (!TryReadRecipeView(out var mode, out var mask))
        {
            _log.Warning("[RecipeView] Umschalten abgebrochen: Ansicht nicht lesbar.");
            _tolk.SpeakInterrupt(AccessibilityStrings.RecipeViewUnreadable);
            return;
        }

        // Only one view unlocked: the game ignores the click (agent case 2), so
        // say so instead of sending a request that cannot change anything.
        if ((mask & ~1) == 0)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.RecipeViewSingle(RecipeViewName(mode)));
            return;
        }

        var values = stackalloc AtkValue[4];
        for (var i = 0; i < 4; i++) values[i] = default;
        values[0].SetInt(2);
        addon->FireCallback(4, values, true);
        _log.Info($"[RecipeView] Umschalten angefragt (Ansicht {mode}, Maske {mask}).");

        _recipeViewPending  = true;
        _recipeViewBefore   = mode;
        _recipeViewDeadline = Environment.TickCount64 + RecipeViewVerifyMs;
    }

    /// <summary>
    /// Announces the view after a toggle - read back from the window, never
    /// assumed. Silent failure would be indistinguishable from success for a
    /// blind player, so an unchanged view after the wait is reported too.
    /// Called every frame; a no-op unless a toggle is waiting for its answer.
    /// </summary>
    public void RecipeViewVerifyTick()
    {
        if (!_recipeViewPending) return;

        if (!TryReadRecipeView(out var mode, out var mask))
        {
            _recipeViewPending = false;
            _log.Warning("[RecipeView] Nachpruefung abgebrochen: Fenster oder Ansicht nicht mehr lesbar.");
            return;
        }

        if (mode != _recipeViewBefore)
        {
            _recipeViewPending = false;
            _log.Info($"[RecipeView] Ansicht gewechselt: {_recipeViewBefore} -> {mode}.");
            _tolk.SpeakInterrupt(DescribeRecipeView(mode, mask));
            return;
        }

        if (Environment.TickCount64 < _recipeViewDeadline) return;
        _recipeViewPending = false;
        _log.Warning($"[RecipeView] Ansicht nach {RecipeViewVerifyMs} ms unveraendert ({mode}).");
        _tolk.SpeakInterrupt(AccessibilityStrings.RecipeViewUnchanged(RecipeViewName(mode)));
    }

    /// <summary>
    /// Names the crafting log's recipe search box when the focus enters it,
    /// using the window's own label node (SearchHintText, "Rezeptsuche") instead
    /// of the character counter the generic reader picked up.
    /// </summary>
    private unsafe bool TryReadRecipeNoteSearchField(AtkResNode* focused, out string text)
    {
        text = string.Empty;
        var ptr = _gameGui.GetAddonByName("RecipeNote");
        if (ptr.IsNull) return false;
        var addon = (AddonRecipeNote*)(nint)ptr;
        if (!addon->AtkUnitBase.IsVisible) return false;

        var input = addon->SearchTextInput;
        if (input == null || input->OwnerNode == null) return false;
        if (!IsNodeInAddon(focused, &addon->AtkUnitBase)) return false;
        if (!IsNodeUnder(focused, &input->OwnerNode->AtkResNode)) return false;

        // SearchHintText is the placeholder INSIDE the box and reads empty in
        // practice (log 2026-08-08 10:21:38: the generic reader still got the
        // counter, i.e. this returned nothing). The window's visible label sits
        // beside the box as a top-level node (dump: id=25 "Rezeptsuche"), so it
        // serves as the fallback.
        text = AtkText.ReadClean(addon->SearchHintText).Trim();
        if (text.Length == 0) text = ReadTopText(&addon->AtkUnitBase, 25);
        return text.Length > 0;
    }

    // Detail pane of the crafting log, dump 2026-10-07 19:40 (recipe Bronzespeer,
    // two crystals, three materials):
    //   - crystal slots id=82 (left) and id=83 (right), Button components; child
    //     Text id=2 = amount needed, id=3 = amount in the bag (chat the same
    //     evening: one Windscherbe used, id=3 of id=82 went 442 -> 438).
    //     Left/right are the Recipe sheet's crystal slots 6/7: the dump's icons
    //     020004/020003 are Windscherbe/Eisscherbe (Item.Icon), exactly slots 6/7
    //     of recipe 1017 Bronzespeer (offline sqpack 2026-10-07).
    //   - material rows id=89 (top) .. id=94, Comp 1039, in the sheet's slot
    //     order 0..5 (dump: 89/90/91 = Ahorn-Bauholz/Fischtran/Bronzebarren =
    //     slots 0/1/2 of recipe 1017). Inside a row: name id=18 (item link),
    //     needed id=4, NQ column = button id=11 (its Text id=2 = amount taken)
    //     over Text id=12 (amount in the bag), HQ column = button id=14 / id=15.
    // The cursor reaches the crystal collision (id=6 in 82/83) and, per row, the
    // icon button id=5 and the two column buttons (probe 2026-10-07 20:45). The
    // icon button stays with the item reader (name, category, description).
    private static readonly uint[] RecipeCrystalSlotIds = [82, 83];
    private const int  RecipeCrystalFirstSheetSlot = 6;
    private const uint RecipeMaterialFirstRowId    = 89;
    private const uint RecipeMaterialLastRowId     = 94;
    private const uint RecipeMaterialNameId        = 18;
    private const uint RecipeMaterialNeededId      = 4;
    private const uint RecipeMaterialNqButtonId    = 11;
    private const uint RecipeMaterialNqOwnedId     = 12;
    private const uint RecipeMaterialHqButtonId    = 14;
    private const uint RecipeMaterialHqOwnedId     = 15;
    private const uint RecipeMaterialChosenTextId  = 2;

    // Last reason a crystal could not be named - the reader runs every frame,
    // the log line only when the reason changes.
    private string _lastCrystalNameProblem = string.Empty;

    /// <summary>
    /// Speaks the crafting log's crystal slots and the NQ/HQ columns of its
    /// material rows. Before, a crystal slot said only its bag count ("438") or
    /// nothing, and both columns of a row said "name, Auswählen" - the same
    /// words for NQ and HQ, without any of the three numbers the window shows
    /// (log 2026-10-07 20:44:56 - 20:45:09).
    /// </summary>
    private unsafe bool TryReadRecipeNoteDetailFocus(AtkResNode* focused, out string text)
    {
        text = string.Empty;
        var ptr = _gameGui.GetAddonByName("RecipeNote");
        if (ptr.IsNull) return false;
        var addon = (AddonRecipeNote*)(nint)ptr;
        var unit = &addon->AtkUnitBase;
        if (!unit->IsVisible || !IsNodeInAddon(focused, unit)) return false;

        for (var slot = 0; slot < RecipeCrystalSlotIds.Length; slot++)
        {
            var crystal = FindTopNode(unit, RecipeCrystalSlotIds[slot]);
            if (crystal == null || !IsNodeUnder(focused, crystal)) continue;
            text = DescribeRecipeCrystal(addon, slot) ?? AccessibilityStrings.RecipeCrystalEmpty;
            return true;
        }

        // Material row: which column button the focus sits in, and the row it
        // belongs to. The row has to be the window's own top-level node of that
        // id, so a nested node that happens to share the number cannot match.
        uint column = 0;
        AtkComponentNode* row = null;
        var n = focused;
        for (var up = 0; up < 6 && n != null; up++, n = n->ParentNode)
        {
            if ((int)n->Type < 1000) continue;
            if (column == 0 && n->NodeId is RecipeMaterialNqButtonId or RecipeMaterialHqButtonId)
                column = n->NodeId;
            if (n->NodeId is >= RecipeMaterialFirstRowId and <= RecipeMaterialLastRowId
                && FindTopNode(unit, n->NodeId) == n)
            {
                row = (AtkComponentNode*)n;
                break;
            }
        }
        if (row == null || column == 0) return false;

        var comp = row->Component;
        var name = ReadVisibleChildText(comp, RecipeMaterialNameId, clean: true);
        if (name.Length == 0) return false;

        var hq = column == RecipeMaterialHqButtonId;
        var button = FindChildNode(comp, column);
        var chosen = button != null && (int)button->Type >= 1000
            ? ReadVisibleChildText(((AtkComponentNode*)button)->Component, RecipeMaterialChosenTextId)
            : string.Empty;
        var owned  = ReadVisibleChildText(comp, hq ? RecipeMaterialHqOwnedId : RecipeMaterialNqOwnedId);
        var needed = ReadVisibleChildText(comp, RecipeMaterialNeededId);
        text = AccessibilityStrings.RecipeMaterialColumn(name, hq, chosen, owned, needed);
        return true;
    }

    // Icon button of a material row (id=5, Comp 1020; probe 2026-10-07 20:45).
    private const uint RecipeMaterialIconButtonId = 5;
    private string _lastMaterialItemProblem = string.Empty;

    /// <summary>
    /// Item id behind a material row's icon button in the crafting log, or 0
    /// when <paramref name="slotNode"/> is not such a button. Taken from the
    /// selected recipe's own ingredient list (RecipeEntry.Ingredients - the list
    /// the window shows, see RecipeCraftService), row id=89 + n = entry n (dump
    /// 2026-10-07, see RecipeCrystalSlotIds). Trusted only when that item's name
    /// is the name the row displays; otherwise 0, the reason is logged, and the
    /// caller falls back to its usual resolution.
    /// </summary>
    private unsafe uint ResolveRecipeMaterialItemId(AtkResNode* slotNode)
    {
        if (slotNode == null || slotNode->NodeId != RecipeMaterialIconButtonId) return 0;
        var row = slotNode->ParentNode;
        if (row == null || (int)row->Type < 1000
            || row->NodeId is < RecipeMaterialFirstRowId or > RecipeMaterialLastRowId) return 0;

        var ptr = _gameGui.GetAddonByName("RecipeNote");
        if (ptr.IsNull) return 0;
        var unit = (AtkUnitBase*)(nint)ptr;
        if (!unit->IsVisible || FindTopNode(unit, row->NodeId) != row) return 0;

        var problem = string.Empty;
        uint itemId = 0;
        var shown = ReadVisibleChildText(((AtkComponentNode*)row)->Component, RecipeMaterialNameId, clean: true);
        var note = FFXIVClientStructs.FFXIV.Client.Game.UI.RecipeNote.Instance();
        var entry = note != null && note->RecipeList != null ? note->RecipeList->SelectedRecipe : null;
        var slot = (int)(row->NodeId - RecipeMaterialFirstRowId);
        if (entry == null)
        {
            problem = "kein SelectedRecipe";
        }
        else if (slot >= entry->Ingredients.Length)
        {
            problem = $"Slot {slot} ausserhalb der Zutatenliste";
        }
        else
        {
            var candidate = entry->Ingredients[slot].ItemId;
            var name = candidate != 0 ? _inventory.ResolveItemName(candidate) : string.Empty;
            if (candidate == 0 || name != shown)
                problem = $"Rezept {entry->RecipeId} Slot {slot}: Item {candidate} '{name}', Zeile zeigt '{shown}'";
            else
                itemId = candidate;
        }

        if (problem != _lastMaterialItemProblem)
        {
            _lastMaterialItemProblem = problem;
            if (problem.Length > 0) _log.Info($"[Recipe] Material-Symbol nicht belegt ({problem}) - normale Aufloesung.");
        }
        return itemId;
    }

    /// <summary>
    /// One crystal slot of the detail pane as a sentence, or null when the
    /// selected recipe leaves the slot unused (the window blanks its amount -
    /// log 2026-10-07 20:45:05, Ahorn-Bauholz needs one crystal type only).
    /// </summary>
    private unsafe string? DescribeRecipeCrystal(AddonRecipeNote* addon, int slot)
    {
        var comp = FindTopComponent(&addon->AtkUnitBase, RecipeCrystalSlotIds[slot]);
        var needed = ReadVisibleChildText(comp, 2);
        if (needed.Length == 0 || needed == "0") return null;
        var owned = ReadVisibleChildText(comp, 3);
        return AccessibilityStrings.RecipeCrystal(ResolveRecipeCrystalName(addon, slot, needed), needed, owned);
    }

    /// <summary>
    /// Name of the crystal in a detail-pane slot. The window draws crystals as
    /// icons only, so the name comes from the Recipe sheet row of the selected
    /// recipe - the same join RecipeCraftService uses (RecipeEntry.RecipeId is
    /// the sheet RowId). The join is trusted only when the sheet row agrees with
    /// what the window shows: its result item carries the displayed recipe name,
    /// and its crystal slot needs the displayed amount. Otherwise the slot stays
    /// unnamed and the reason is logged.
    /// </summary>
    private unsafe string ResolveRecipeCrystalName(AddonRecipeNote* addon, int slot, string needed)
    {
        var problem = string.Empty;
        var name = string.Empty;

        var note = FFXIVClientStructs.FFXIV.Client.Game.UI.RecipeNote.Instance();
        var entry = note != null && note->RecipeList != null ? note->RecipeList->SelectedRecipe : null;
        var shown = AtkText.ReadClean(addon->SelectedRecipeName).Trim();
        if (entry == null)
        {
            problem = "kein SelectedRecipe";
        }
        else if (!_data.GetExcelSheet<Lumina.Excel.Sheets.Recipe>().TryGetRow(entry->RecipeId, out var recipe))
        {
            problem = $"Rezept {entry->RecipeId} fehlt im Recipe-Sheet";
        }
        else
        {
            var result = _inventory.ResolveItemName(recipe.ItemResult.RowId);
            var sheetSlot = RecipeCrystalFirstSheetSlot + slot;
            var itemId = sheetSlot < recipe.Ingredient.Count ? recipe.Ingredient[sheetSlot].RowId : 0;
            var amount = sheetSlot < recipe.AmountIngredient.Count ? recipe.AmountIngredient[sheetSlot] : 0;
            if (result != shown)
                problem = $"Rezept {entry->RecipeId} ergibt '{result}', Fenster zeigt '{shown}'";
            else if (itemId == 0 || amount.ToString() != needed)
                problem = $"Rezept {entry->RecipeId} Slot {sheetSlot}: Item {itemId} x{amount}, Fenster zeigt {needed}";
            else
                name = _inventory.ResolveItemName(itemId);
        }

        if (problem != _lastCrystalNameProblem)
        {
            _lastCrystalNameProblem = problem;
            if (problem.Length > 0) _log.Info($"[Recipe] Kristallname nicht belegt ({problem}) - ohne Namen angesagt.");
        }
        return name;
    }

    /// <summary>True when <paramref name="node"/> sits anywhere in the addon's node tree.</summary>
    private static unsafe bool IsNodeInAddon(AtkResNode* node, AtkUnitBase* addon)
        => addon != null && IsNodeUnder(node, addon->RootNode);

    /// <summary>True when <paramref name="node"/> is <paramref name="ancestor"/>
    /// or one of its descendants. Depth-capped like ClimbToItemRenderer so a
    /// damaged parent chain can never loop.</summary>
    private static unsafe bool IsNodeUnder(AtkResNode* node, AtkResNode* ancestor)
    {
        if (ancestor == null) return false;
        for (var up = 0; up < 32 && node != null; up++)
        {
            if (node == ancestor) return true;
            node = node->ParentNode;
        }
        return false;
    }

    /// <summary>
    /// Sagt beim Oeffnen des Zauberbuchs an, was gerade zu sehen ist: welcher
    /// Reiter, wie viele Zauber erlernt sind und wie viele der 24 Kommando-
    /// Plaetze belegt sind. Beide Zahlen stehen fertig im Fenster und werden
    /// gelesen, nicht nachgerechnet.
    ///
    /// <para>
    /// Der Dedup laeuft ueber den fertigen Satz. Das erledigt zwei Dinge auf
    /// einmal: die Ansage kommt nur einmal pro Oeffnung, und ein Reiterwechsel
    /// - der die Zeile veraendert - spricht von selbst.
    /// </para>
    /// </summary>
    private unsafe void OnAozNotebookUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible)
        {
            _lastAozOverview = string.Empty; // naechstes Oeffnen spricht wieder
            return;
        }

        var overview = _aozNotebook.DescribeOverview();
        if (overview.Length == 0 || overview == _lastAozOverview) return;

        _lastAozOverview = overview;
        _log.Info($"[Aoz] Ueberblick: {overview}");
        _tolk.SpeakInterrupt(overview);
        _history.Add(MessageHistoryService.SystemKey, overview);
    }

    private unsafe void OnRecipeNoteUpdate(AddonEvent type, AddonArgs args)
    {
        var addon = (AddonRecipeNote*)(nint)args.Addon;
        if (addon == null) return;
        if (!addon->AtkUnitBase.IsVisible)
        {
            // Next open starts fresh, so class and first row are spoken again.
            _lastRecipeJob = string.Empty;
            _lastRecipeRow = string.Empty;
            _lastRecipeRendererPtr = 0;
            _lastRecipeTabId = 0;
            _tabPrefix = string.Empty;
            _tabPrefixNode = 0;
            return;
        }

        AnnounceRecipeJobIfChanged(addon);
        AnnounceRecipeTabIfChanged(&addon->AtkUnitBase);
        AnnounceRecipeRowIfChanged(addon);
        FlushTabPrefixIfUnclaimed(&addon->AtkUnitBase);
    }

    // The tab row of the crafting log, dump 2026-10-07: radio buttons id=13..20
    // for the eight crafting classes and id=21 for the recipe search. None of
    // them carries text; the game binds each one's name as a tooltip on its
    // collision child ("Zimmerer" ... "Gourmet", "Rezeptsuche" - probe
    // 2026-10-07 20:08:41). Num9 opens the search tab and puts the cursor into
    // the search field, Num7 goes back (probe 20:20:01-20:20:08).
    private static readonly uint[] RecipeNoteTabNodeIds = [13, 14, 15, 16, 17, 18, 19, 20, 21];
    private uint _lastRecipeTabId;

    /// <summary>
    /// Names the tab when it changes. Before, the switch back from the search
    /// tab to the class tab was silent: the class line only speaks when the
    /// CLASS changes, and going back to the same class changes nothing (user
    /// 2026-10-07: "Wenn ich dann Numpad7 druecke, kommt gar nichts"). The tab
    /// in force when the window opens is not spoken - the opening line already
    /// names the class.
    /// </summary>
    private unsafe void AnnounceRecipeTabIfChanged(AtkUnitBase* unit)
    {
        var tabId = FindCheckedRadio(unit, RecipeNoteTabNodeIds);
        if (tabId == 0) return; // nothing checked yet - window still building
        if (_lastRecipeTabId == 0) { _lastRecipeTabId = tabId; return; }
        if (tabId == _lastRecipeTabId) return;
        _lastRecipeTabId = tabId;

        var label = ReadComponentTooltip(unit->GetNodeById(tabId));
        if (label.Length == 0)
            _log.Warning($"[Recipe] Reiter id={tabId} ohne Tooltip - Name unbekannt.");
        var spoken = label.Length > 0
            ? AccessibilityStrings.CraftTab(label)
            : AccessibilityStrings.CraftTabUnnamed;
        _log.Info($"[Recipe] Reiter gewechselt: id={tabId} '{label}'");
        AnnounceTab(spoken);
    }

    /// <summary>Id of the checked radio button among <paramref name="ids"/>, or 0.</summary>
    private static unsafe uint FindCheckedRadio(AtkUnitBase* unit, uint[] ids)
    {
        foreach (var id in ids)
        {
            var node = unit->GetNodeById(id);
            if (node == null || (int)node->Type < 1000) continue;
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null || comp->GetComponentType() != ComponentType.RadioButton) continue;
            if (((AtkComponentButton*)comp)->IsChecked) return id;
        }
        return 0;
    }

    /// <summary>The tooltip the game bound to a component or to one of its own
    /// nodes (icon tabs carry it on their collision child), or empty.</summary>
    private unsafe string ReadComponentTooltip(AtkResNode* node)
    {
        if (node == null) return string.Empty;
        var own = _tooltips.TryGetTooltip(node);
        if (own != null) return own.Trim();
        if ((int)node->Type < 1000) return string.Empty;
        var comp = ((AtkComponentNode*)node)->Component;
        if (comp == null) return string.Empty;
        for (var i = 0; i < comp->UldManager.NodeListCount; i++)
        {
            var tip = _tooltips.TryGetTooltip(comp->UldManager.NodeList[i]);
            if (tip != null) return tip.Trim();
        }
        return string.Empty;
    }

    // A tab switch and the cursor jump it causes arrive together: the game
    // checks the new tab and moves the focus in the same frame (probe
    // 2026-10-07 20:20:01.076: tab id=21 checked and focus in the search field
    // logged in one PostUpdate; the focus line followed 9 ms later). Spoken on
    // its own, the tab name would be cut off by that focus line. So the tab name
    // rides on the line about the node the cursor landed on - whoever speaks
    // that node first takes it. Keyed on the node, not on time: the prefix
    // belongs to exactly that cursor position and to no other.
    private string _tabPrefix = string.Empty;
    private nint   _tabPrefixNode;

    /// <summary>
    /// Speaks a tab line now, or hands it to the announcement of the node the
    /// cursor has just moved to, when that node has not been spoken yet.
    /// </summary>
    private unsafe void AnnounceTab(string line)
    {
        var stage = AtkStage.Instance();
        var focus = stage != null && stage->AtkInputManager != null ? stage->AtkInputManager->FocusedNode : null;
        if (focus != null && (nint)focus != _lastFocusedNodePtr)
        {
            _tabPrefix = line;
            _tabPrefixNode = (nint)focus;
            return;
        }
        // The cursor stayed where it was (Num7 back from the search tab): no
        // focus line follows, the tab line is all there is. Queued, not
        // interrupting, so it never cuts off a line already running.
        _tabPrefix = string.Empty;
        _tabPrefixNode = 0;
        _tolk.Speak(line);
        _history.Add(MessageHistoryService.SystemKey, line);
    }

    /// <summary>
    /// Puts a pending tab line in front of <paramref name="text"/> when the text
    /// is about the node the tab switch moved the cursor to. A line about any
    /// other node drops the pending prefix - it no longer describes where the
    /// cursor is.
    /// </summary>
    private unsafe string TakeTabPrefix(AtkResNode* node, string text)
    {
        if (_tabPrefixNode == 0) return text;
        var prefix = _tabPrefix;
        var owner  = _tabPrefixNode;
        _tabPrefix = string.Empty;
        _tabPrefixNode = 0;
        return (nint)node == owner ? AccessibilityStrings.TabThenLine(prefix, text) : text;
    }

    /// <summary>
    /// The cursor landed on a node no reader speaks (the generic reader stays
    /// silent on an empty text): say the tab line on its own rather than lose
    /// it. Runs after this window's own readers had their chance in the frame.
    /// </summary>
    private unsafe void FlushTabPrefixIfUnclaimed(AtkUnitBase* unit)
    {
        if (_tabPrefixNode == 0) return;
        // The generic focus reader already handled the node (it records every
        // node it looked at, spoken or not) without taking the prefix.
        if (_tabPrefixNode != _lastFocusedNodePtr) return;
        var line = _tabPrefix;
        _tabPrefix = string.Empty;
        _tabPrefixNode = 0;
        _tolk.Speak(line);
        _history.Add(MessageHistoryService.SystemKey, line);
    }

    private unsafe void OnCraftPlannerUpdate(AddonEvent type, AddonArgs args)
    {
        var unit = (AtkUnitBase*)(nint)args.Addon;
        if (unit == null) return;
        var title = unit->IsVisible && unit->IsReady ? ReadWindowTitle(unit) : string.Empty;
        _craftPlanner.OnUpdate(unit, title);
    }

    // Synthesis window, dump 2026-10-07 ("FFXIV_UI_Dump_Planer.txt", the
    // Synthesis addon): the collision id=49 under Res id=46 lies over the item
    // icon; CheckBox id=7 folds the list of active effects open (probe
    // 2026-10-07 20:10:35: checked -> nodes 26/27 visible, unchecked -> hidden).
    // The ClientStructs field ToggleCraftEffectPane does NOT point at id=7 in
    // this game version (probe: it resolves to text node id=24), so the node id
    // is used and the field is not.
    private const uint SynthesisIconCollisionId = 49;
    private const uint SynthesisIconContainerId = 46;
    private const uint SynthesisEffectsToggleId = 7;

    /// <summary>
    /// Names the two text-less controls of the synthesis window: the item icon
    /// (the item being made, from AddonSynthesis.ItemName - the field
    /// SynthesisService already reads) and the effect-list toggle with its state.
    /// </summary>
    private unsafe bool TryReadSynthesisFocus(AtkResNode* focused, out string text)
    {
        text = string.Empty;
        var ptr = _gameGui.GetAddonByName("Synthesis");
        if (ptr.IsNull) return false;
        var unit = (AtkUnitBase*)(nint)ptr;
        if (!unit->IsVisible || !IsNodeInAddon(focused, unit)) return false;

        if (focused->NodeId == SynthesisIconCollisionId
            && focused->ParentNode != null && focused->ParentNode->NodeId == SynthesisIconContainerId)
        {
            text = AtkText.ReadClean(((AddonSynthesis*)unit)->ItemName).Trim();
            return text.Length > 0;
        }

        var toggle = unit->GetNodeById(SynthesisEffectsToggleId);
        if (toggle == null || (int)toggle->Type < 1000 || !IsNodeUnder(focused, toggle)) return false;
        var comp = ((AtkComponentNode*)toggle)->Component;
        if (comp == null || comp->GetComponentType() != ComponentType.CheckBox) return false;
        text = AccessibilityStrings.SynthesisEffectsToggle(((AtkComponentButton*)comp)->IsChecked);
        return true;
    }

    /// <summary>
    /// Speaks the class the log is showing - once when it opens, and again on
    /// every class switch. This is the piece the user asked for first: the whole
    /// window content depends on the active crafting class, and nothing named it.
    /// </summary>
    private unsafe void AnnounceRecipeJobIfChanged(AddonRecipeNote* addon)
    {
        var job = AtkText.ReadClean(addon->CurrentJobName).Trim();
        if (job.Length == 0) return; // nodes not filled yet - retry next frame

        // "Stufe 5" / "Level 5" is the client's own label, passed through as read.
        var level   = AtkText.ReadClean(addon->CurrentJobLevel).Trim();
        var current = level.Length > 0 ? $"{job}, {level}" : job;
        if (current == _lastRecipeJob) return;

        var isOpen = _lastRecipeJob.Length == 0;
        _lastRecipeJob = current;

        var spoken = isOpen ? AccessibilityStrings.RecipeNoteOpened(current) : current;
        _log.Info($"[Recipe] Klasse: {current} ({(isOpen ? "geoeffnet" : "gewechselt")})");
        _tolk.SpeakInterrupt(spoken);
        _history.Add(MessageHistoryService.SystemKey, spoken);
    }

    /// <summary>
    /// Speaks the row under the cursor whenever it changes. Short by design
    /// (user decision 2026-08-08): name, level, position - the full recipe with
    /// materials is on the read-menu key via <see cref="TryReadRecipeDetail"/>,
    /// so paging through the list stays fast.
    /// </summary>
    private unsafe void AnnounceRecipeRowIfChanged(AddonRecipeNote* addon)
    {
        var stage = AtkStage.Instance();
        if (stage == null || stage->AtkInputManager == null) return;
        var focus = stage->AtkInputManager->FocusedNode;
        if (focus == null) return;

        var renderer = ClimbToItemRenderer(focus);
        if (renderer == null) return;

        var row = DescribeRecipeRow(addon, renderer, out var craftableNote);
        if ((nint)renderer == _lastRecipeRendererPtr && row == _lastRecipeRow) return;
        _lastRecipeRendererPtr = (nint)renderer;
        _lastRecipeRow = row;
        if (row.Length == 0) return;
        // Whether the detail pane follows the cursor is not established yet -
        // this line shows in the log when it did not (yet) for a spoken row.
        if (craftableNote.Length > 0) _log.Info($"[Recipe] Herstellbar nicht angesagt: {craftableNote}");

        _tolk.SpeakInterrupt(TakeTabPrefix(focus, row));
    }

    /// <summary>
    /// The focused row formatted for speech. Rows of the recipe list get their
    /// position appended ("3 von 12"); the level-range list and the favourites
    /// list beside it are read as they stand ("1-5", "Favoriten"), because their
    /// row count is not what the user is counting through.
    /// </summary>
    private static unsafe string DescribeRecipeRow(AddonRecipeNote* addon, AtkComponentListItemRenderer* renderer,
                                                   out string craftableNote)
    {
        craftableNote = string.Empty;
        var text = ExpandLevelAbbreviation(ReadRendererTextsClean(renderer));
        if (text.Length == 0) return string.Empty;

        var isRecipeRow = false;
        var tree = addon->RecipeList;
        if (tree != null)
        {
            var total = (int)tree->Items.LongCount;
            for (var i = 0; i < total; i++)
            {
                var item = tree->Items[i].Value;
                if (item != null && item->Renderer == renderer)
                {
                    text = AccessibilityStrings.RowWithPosition(text, i + 1, total);
                    isRecipeRow = true;
                    break;
                }
            }
        }

        // Whether this recipe was ever crafted decides if the one-off bonus for
        // the first craft is still open. The game says so only with a picture
        // over the row, so it has to be read from the node (see the helper).
        var crafted = IsRecipeRowCrafted(renderer);
        if (crafted.HasValue)
            text += ", " + (crafted.Value
                ? AccessibilityStrings.RecipeRowCrafted
                : AccessibilityStrings.RecipeRowNew);

        // How many the bag makes: the game shows it only in the detail pane, for
        // the recipe the pane is on ("Herstellbar", node id=78 - the field
        // SelectedRecipeQuantityCraftableFromMaterialsInInventory, probe
        // 2026-10-07). The rows themselves carry no such mark (dump 2026-10-07:
        // all ten rows alike). The number is taken only when the pane names the
        // SAME recipe as the row under the cursor - otherwise it would be the
        // previous recipe's count, which a blind player cannot tell apart.
        if (isRecipeRow)
        {
            var rowName = ReadRecipeRowName(renderer);
            var detail  = AtkText.ReadClean(addon->SelectedRecipeName).Trim();
            if (rowName.Length > 0 && rowName == detail)
            {
                var count = AtkText.ReadClean(addon->SelectedRecipeQuantityCraftableFromMaterialsInInventory).Trim();
                if (count.Length > 0) text += ", " + AccessibilityStrings.RecipeRowCraftable(count);
                else craftableNote = $"Detail '{detail}' ohne Herstellbar-Zahl";
            }
            else
            {
                craftableNote = $"Detail '{detail}' != Zeile '{rowName}'";
            }
        }
        return text; // a row of one of the other two lists carries neither position nor mark
    }

    /// <summary>The recipe name of a row: its first visible text without a digit
    /// (the level chip "St. 1" carries one, see <see cref="ReadRendererTextsClean"/>).</summary>
    private static unsafe string ReadRecipeRowName(AtkComponentListItemRenderer* renderer)
    {
        var comp = (AtkComponentBase*)renderer;
        for (var i = 0; i < comp->UldManager.NodeListCount; i++)
        {
            var n = comp->UldManager.NodeList[i];
            if (n == null || n->Type != NodeType.Text || !n->IsVisible()) continue;
            var t = AtkText.ReadClean((AtkTextNode*)n).Trim();
            if (t.Length > 0 && !t.Any(char.IsDigit)) return t;
        }
        return string.Empty;
    }

    // The crafting log marks a recipe that has been crafted at least once with a
    // small icon over the item icon. Measured on a user dump (2026-09-11): a
    // direct child of the row, Image id=3, 28x24, sitting on the lower right of
    // the icon - visible only on the two crafted rows of the thirteen listed.
    // Both the id AND the size are checked because the row reuses id=3 for a
    // second, differently sized marker inside the icon component.
    private const uint RecipeRowCraftedMarkNodeId = 3;
    private const int  RecipeRowCraftedMarkWidth  = 28;
    private const int  RecipeRowCraftedMarkHeight = 24;

    /// <summary>
    /// True = already crafted, false = never crafted, null = the marker node was
    /// not found at all. Null means "say nothing": a wrong first-craft claim
    /// would send a blind player after a bonus that is already spent.
    /// </summary>
    private static unsafe bool? IsRecipeRowCrafted(AtkComponentListItemRenderer* renderer)
    {
        var comp = (AtkComponentBase*)renderer;
        for (var i = 0; i < comp->UldManager.NodeListCount; i++)
        {
            var n = comp->UldManager.NodeList[i];
            if (n == null || n->Type != NodeType.Image) continue;
            if (n->NodeId != RecipeRowCraftedMarkNodeId) continue;
            if (n->Width != RecipeRowCraftedMarkWidth || n->Height != RecipeRowCraftedMarkHeight) continue;
            return n->IsVisible();
        }
        return null;
    }

    /// <summary>
    /// Expands the client's level abbreviation for speech: the recipe rows carry
    /// "St. 1", which a screen reader renders as an abbreviation rather than the
    /// word (log 2026-08-08 10:20:14 spoke "St. 1"). Same treatment the gathering
    /// window already gets. Only the abbreviation is replaced - the number stays
    /// verbatim, so a wrong label can never hide the real value.
    /// NOTE: "St." is the DE client's abbreviation; matching it is
    /// client-language-specific (Teil 2). The target word follows /acc lang.
    /// </summary>
    private static string ExpandLevelAbbreviation(string row) =>
        row.Replace("St.", AccessibilityStrings.LevelWord);

    /// <summary>
    /// Like <see cref="ReadRendererTexts"/>, but decodes item-link payloads:
    /// recipe rows carry the item name as a SeString link, which otherwise reads
    /// as raw marker bytes (dump 2026-08-08: "H%I&amp;Destilliertes WasserIH").
    /// Skipping invisible nodes is what drops the "NEU" marker.
    /// <para>Parts carrying a digit are moved to the back so the NAME leads:
    /// the game lists the level chip ("St. 1", id=7) before the name (id=6) in
    /// node order. Sorting on digits rather than on the "St." abbreviation keeps
    /// this working in the English client, where the chip reads "Lv. 1".</para>
    /// </summary>
    private static unsafe string ReadRendererTextsClean(AtkComponentListItemRenderer* renderer)
    {
        var comp   = (AtkComponentBase*)renderer;
        var names  = new List<string>();
        var values = new List<string>();
        for (var i = 0; i < comp->UldManager.NodeListCount; i++)
        {
            var n = comp->UldManager.NodeList[i];
            if (n == null || n->Type != NodeType.Text || !n->IsVisible()) continue;
            var t = AtkText.ReadClean((AtkTextNode*)n).Trim();
            if (t.Length == 0) continue;
            (t.Any(char.IsDigit) ? values : names).Add(t);
        }
        return string.Join(", ", names.Concat(values));
    }

    /// <summary>
    /// The complete recipe under the cursor, spoken on the read-menu key: name,
    /// class and level, the craft values, how many are craftable and already
    /// owned, every material with required amount and NQ/HQ stock, and the
    /// requirement lines. Material amounts come from the selected recipe's game
    /// data because the window's quantity text nodes can be empty.
    /// Returns false when the crafting log is not open, so the read-menu key
    /// falls through to its other readers.
    /// </summary>
    private unsafe bool TryReadRecipeDetail()
    {
        var ptr = _gameGui.GetAddonByName("RecipeNote");
        if (ptr.IsNull) return false;
        var addon = (AddonRecipeNote*)(nint)ptr;
        if (!addon->AtkUnitBase.IsVisible) return false;

        var name = AtkText.ReadClean(addon->SelectedRecipeName).Trim();
        if (name.Length == 0)
        {
            // Log open but no recipe picked yet - say so instead of staying mute.
            _tolk.SpeakInterrupt(AccessibilityStrings.RecipeNoSelection);
            return true;
        }

        var parts = new List<string> { _inventory.TranslateItemLabel(name) };

        var player = _objectTable.LocalPlayer;
        if (player != null && player.MaxCp > 0)
            parts.Add(AccessibilityStrings.CraftingPoints(player.CurrentCp, player.MaxCp).TrimEnd('.'));

        var job   = AtkText.ReadClean(addon->CurrentJobName).Trim();
        var level = AtkText.ReadClean(addon->CurrentJobLevel).Trim();
        if (job.Length > 0) parts.Add(level.Length > 0 ? $"{job} {level}" : job);

        AddRecipeValue(parts, addon->SelectedRecipeDifficulty,     AccessibilityStrings.RecipeDifficulty);
        AddRecipeValue(parts, addon->SelectedRecipeDurability,     AccessibilityStrings.RecipeDurability);
        AddRecipeValue(parts, addon->SelectedRecipeMaximumQuality, AccessibilityStrings.RecipeMaxQuality);
        // Starting quality is 0 unless HQ material is selected - saying "0" on
        // every recipe would be noise, so it only speaks when it is a real value.
        AddRecipeValue(parts, addon->SelectedRecipeStartingQuality, AccessibilityStrings.RecipeStartQuality, skipZero: true);
        AddRecipeValue(parts, addon->SelectedRecipeQuantityCraftableFromMaterialsInInventory, AccessibilityStrings.RecipeCraftable);
        AddRecipeResultInBag(parts, addon->SelectedRecipeResultQuantityInInventoryNqAndHq);

#if DEBUG
        LogRecipeMaterialSources(addon);
#endif

        parts.AddRange(ReadRecipeMaterials(addon));
        parts.AddRange(ReadRecipeRequirements(addon));

        var msg = string.Join(". ", parts) + ".";
        _log.Info($"[Recipe] Details: {msg}");
        _tolk.SpeakInterrupt(msg);
        _history.Add(MessageHistoryService.SystemKey, msg);
        return true;
    }

    /// <summary>
    /// How many of the result item the bag holds. The window writes both
    /// qualities into one node, "2\r1" (raw log 2026-10-07 21:12:15): the
    /// NQ count, a line break, then the HQ count behind the game's HQ glyph
    /// (SeIconChar.HighQuality = 0xE03C, Dalamud.dll). Spoken raw it came out as
    /// "Im Beutel 2 1", the glyph being stripped at speech. The glyph is what
    /// marks the HQ part; without exactly that shape the value is said as it is.
    /// </summary>
    private static unsafe void AddRecipeResultInBag(List<string> parts, AtkTextNode* node)
    {
        var value = AtkText.Read(node).Trim();
        if (value.Length == 0) return;
        var hqGlyph = (char)Dalamud.Game.Text.SeIconChar.HighQuality;
        var lines = value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 2 && !lines[0].Contains(hqGlyph) && lines[1].Contains(hqGlyph))
            parts.Add(AccessibilityStrings.RecipeInBagNqHq(lines[0], lines[1].Replace(hqGlyph.ToString(), string.Empty).Trim()));
        else
            parts.Add(AccessibilityStrings.RecipeInBag(value));
    }

    /// <summary>Appends one labelled value, skipping nodes the window left empty.</summary>
    private static unsafe void AddRecipeValue(
        List<string> parts, AtkTextNode* node, Func<string, string> label, bool skipZero = false)
    {
        var value = AtkText.Read(node).Trim();
        if (value.Length == 0) return;
        if (skipZero && value.All(c => c == '0')) return;
        parts.Add(label(value));
    }

    /// <summary>
    /// One line per material, plus the crystals. When the visible recipe name
    /// matches the selected entry, the amounts come from that entry and the
    /// sheet, and the bag is counted in full. Otherwise only VISIBLE window
    /// rows are used: the window hides unused rows but keeps the previous
    /// recipe's text (log 2026-10-07 21:09:01, Bronzespeer into Ahorn-Bauholz).
    /// </summary>
    private unsafe List<string> ReadRecipeMaterials(AddonRecipeNote* addon)
    {
        var game = FFXIVClientStructs.FFXIV.Client.Game.UI.RecipeNote.Instance();
        var data = game != null && game->IsRecipeListReady ? game->RecipeList : null;
        var recipe = data != null && data->Recipes != null && data->SelectedIndex < data->RecipeCount
            ? data->Recipes + data->SelectedIndex : null;
        var definition = recipe == null ? null : RecipeMaterialReader.FromSheet(_data, recipe->RecipeId);
        var visibleName = AtkText.ReadClean(addon->SelectedRecipeName);
        var runtimeName = recipe != null ? AtkText.ReadClean(&recipe->ItemName) : string.Empty;
        var useRuntime = RecipeMaterialReader.IsComplete(recipe, definition)
            && RecipeMaterialReader.MatchesSelection(visibleName, runtimeName,
                recipe != null && Loc.IsRussian ? _inventory.ResolveItemName(recipe->ItemId) : string.Empty);

        List<string> lines;
        if (useRuntime)
        {
            lines = RecipeMaterialReader.Read(addon, recipe, _inventory.ResolveItemName,
                _inventory.TranslateItemLabel, (id, hq) => _inventory.CountOf(id, hq), definition);
        }
        else
        {
            lines = new List<string>();
            var unit = &addon->AtkUnitBase;
            for (var id = RecipeMaterialFirstRowId; id <= RecipeMaterialLastRowId; id++)
            {
                var row = FindTopNode(unit, id);
                if (row == null || (int)row->Type < 1000 || !row->IsVisible()) continue;
                var comp = ((AtkComponentNode*)row)->Component;
                var matName = ReadVisibleChildText(comp, RecipeMaterialNameId, clean: true);
                if (matName.Length == 0) continue;
                lines.Add(AccessibilityStrings.RecipeMaterial(
                    matName,
                    ReadVisibleChildText(comp, RecipeMaterialNeededId),
                    ReadVisibleChildText(comp, RecipeMaterialNqOwnedId),
                    ReadVisibleChildText(comp, RecipeMaterialHqOwnedId)));
            }

            for (var slot = 0; slot < RecipeCrystalSlotIds.Length; slot++)
            {
                var line = DescribeRecipeCrystal(addon, slot);
                if (line != null) lines.Add(line);
            }
        }

        _log.Info($"[Recipe] Materials: visible='{visibleName}', runtime='{runtimeName}', "
            + $"matched={useRuntime}, lines={lines.Count}");
        return lines;
    }

    // Zustand zwischen dem Einfg-Druck und der Ergebnispruefung. Die Annahme
    // der Auswahl steht fruehestens im naechsten Frame im Fenster, deshalb wird
    // nicht im selben Aufruf geurteilt (siehe HqFillVerifyTick).
    private bool _hqPending;
    private int _hqStage;
    private string _hqBefore = string.Empty;
    // Die Startqualitaet VOR dem Druck (null = Fenster gibt sie nicht her).
    // Sie unterscheidet "nichts passiert, weil schon alles HQ ist" von "nichts
    // passiert" - siehe Urteilszweig in HqFillVerifyTick.
    private int? _hqQualityBefore;
    private long _hqDeadline;
    // Zeitpunkt des letzten Drucks. Die Erfolgsmeldung nennt damit die GEMESSENE
    // Antwortzeit des Fensters (Druck -> sichtbare Aenderung), nicht die
    // veranschlagte: HqVerifyWindowMs ist bis jetzt eine Schaetzung. Die Zahl ist
    // die einzige belastbare Grundlage dafuer, das Fenster zu verkuerzen - und die
    // Frage des Users vom 2026-09-12 04:49 ("и другие функции мода же работают
    // мгновенно. как-то же он это сделал может и нам также?") laesst sich ohne sie
    // nicht ehrlich beantworten.
    private long _hqPressedAt;

    // Wartephase zwischen dem Einfg-Druck und dem ersten lesbaren HQ-Knopf.
    // Gemeldet vom User (2026-09-12 03:30, msg 9249): "в начале кнопки не было,
    // потом ... я её увидела" - der Knopf stand beim ersten Einfg noch nicht im
    // Fenster und war eine Sekunde spaeter da. Ohne diese Phase beschuldigt die
    // Ansage das Rezept fuer eine blosse Ladezeit des Fensters.
    private bool _hqWaiting;
    private int  _hqWaitFrames;
    private long _hqWaitStart;
    private long _hqWaitDeadline;

    /// <summary>How long one dispatch is given to show up in the window before
    /// it counts as failed. Long enough for a frame that was already spoken for,
    /// short enough that the answer comes while the user still waits for it.</summary>
    private const int HqVerifyWindowMs = 700;

    /// <summary>How long the window is given to put its HQ button up before the
    /// mod says it is not there. The button is not part of the window from the
    /// first frame (user report 2026-09-12 03:30); a real "this recipe has no HQ
    /// button" answer therefore has to wait. Long enough for a window still
    /// building itself, short enough that the answer is not a stale surprise.</summary>
    private const int HqButtonWaitMs = 1500;

    /// <summary>
    /// Takes the HQ materials of the recipe selected in the crafting log - the
    /// keyboard stand-in for a click on the log's HQ column, which a blind player
    /// cannot hit. Each material row carries its own NQ and HQ column
    /// (<see cref="AddonRecipeNote.IngredientNodes"/>, probe 2026-09-11) and only
    /// a click marks them; the user's report that evening was "I click and it
    /// still says Maple Syrup, Unselected", after which the normal synthesis
    /// refused with "You have not selected all of the materials" while the log's
    /// own count said "Craftable 3".
    ///
    /// Presses the game's OWN HQ fill button, see
    /// <see cref="PressHqButton"/>: the verified ButtonClick path first, then the
    /// mouse events a real click produces. 6.08.16 knew only the first of the
    /// two, and the button has no ButtonClick at all (her diagnostic 2026-09-12
    /// 02:39, node 4: MouseOver/Down/Up/Click) - so the press never happened,
    /// and the fallback that could have caught it was unreachable because this
    /// method returned on the failed stage 1.
    ///
    /// Nothing is spoken here. The verdict comes from
    /// <see cref="HqFillVerifyTick"/>, which re-reads the window on the frames
    /// after the press: a blind user cannot tell "working, nothing to say" from
    /// "said done, did nothing", so the mod does not claim a result it has not
    /// read back.
    /// </summary>
    public unsafe void TakeHqMaterials()
    {
        var ptr = _gameGui.GetAddonByName("RecipeNote");
        if (ptr.IsNull)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.RecipeBagNoLog);
            return;
        }

        var addon = (AddonRecipeNote*)(nint)ptr;
        if (addon == null || !addon->AtkUnitBase.IsVisible)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.RecipeBagNoLog);
            return;
        }

        // Der Knopf steht nicht vom ersten Frame an im Fenster (User 2026-09-12
        // 03:30, msg 9249: erst war er nicht da, eine Sekunde spaeter war er zu
        // sehen). Ein sofortiges "kein Knopf" waere eine Anschuldigung an das
        // Rezept fuer eine Ladezeit des Fensters - deshalb erst warten und in
        // HqFillVerifyTick nachsehen.
        if (!HasHqButton(addon))
        {
            // Ein Druck waehrend der Wartezeit verlaengert sie NICHT: gestartet
            // hat sie der erste Druck, und ein zweiter darf die Antwort nicht
            // weiter hinausschieben - dieselbe Ursache wie in BeginHqPress, ihr
            // Log 2026-09-12 04:36.
            if (!_hqWaiting)
            {
                _hqWaiting = true;
                _hqWaitFrames = 0;
                _hqWaitStart = Environment.TickCount64;
                _hqWaitDeadline = _hqWaitStart + HqButtonWaitMs;
            }

            return;
        }

        BeginHqPress(addon);
    }

    /// <summary>The window's HQ button - present, readable, with a node to send to.
    /// The one condition both <see cref="TakeHqMaterials"/> and the waiting phase
    /// judge by, so "readable" cannot drift between them.</summary>
    private static unsafe bool HasHqButton(AddonRecipeNote* addon)
    {
        var button = addon->HqFillButton;
        return button != null && IsReadable(button) && button->AtkResNode != null;
    }

    /// <summary>Liegt fuer eine Zutat dieses Rezepts HQ in der Tasche?
    /// <c>QuantityInInventoryHq</c> ist der Bestand (Dump 2026-09-12: Table Salt
    /// 85/101, Sunset Wheat Flour 0/2) - eine Zahl, die ein Druck nicht aendert.
    /// Sie sagt nur, ob der HQ-Knopf ueberhaupt etwas zu fuellen haette: ohne HQ
    /// in der Tasche kann ein zweiter Versuch nichts bewirken.</summary>
    private static unsafe bool HasHqInBag(AddonRecipeNote* addon)
    {
        foreach (var ing in addon->Ingredients)
        {
            if (AtkText.ReadClean(ing.Name).Trim().Length == 0) continue;
            if (int.TryParse(AtkText.ReadClean(ing.QuantityInInventoryHq).Trim(), out var hq) && hq > 0)
                return true;
        }

        return false;
    }

    /// <summary>Snapshot the rows, press the button, arm the read-back. Split off
    /// from <see cref="TakeHqMaterials"/> because the press can be held back
    /// until the button appears.</summary>
    private unsafe void BeginHqPress(AddonRecipeNote* addon)
    {
        // Ein Druck waehrend einer laufenden Nachpruefung ist die Wiederholung
        // DERSELBEN Frage, kein neuer Vorgang: Schnappschuss und Urteilsgrundlage
        // bleiben die des ersten Drucks, nur die Frist wird um ein Fenster
        // geschoben, und der Wiederholungsdruck gilt als erledigt (Stufe 2), damit
        // der Mod nicht noch einen dritten hinterher schickt. Vorher fing jeder
        // weitere Druck die Pruefung des vorigen ab - in ihrem Log 2026-09-12
        // bleibt der Druck um 04:36:54 genau so spurlos, waehrend sie auf eine
        // Antwort wartete und deshalb erneut drueckte: "чтобы что-то услышать
        // надо жать инсерт не один раз а 2 или 3". Ein verschluckter Druck darf
        // die Antwort nicht kosten.
        if (_hqPending)
        {
            _hqPressedAt = Environment.TickCount64;
            if (addon->HqFillButton != null) PressHqButton(addon->HqFillButton);
            _hqStage = 2;
            _hqDeadline = Environment.TickCount64 + HqVerifyWindowMs;
            return;
        }

        _hqBefore = DescribeHqState(addon);
        _hqQualityBefore = ReadStartingQuality(addon);

        var button = addon->HqFillButton;
        _hqPressedAt = Environment.TickCount64;
        var sent = PressHqButton(button);
        if (sent.Length == 0)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.HqFillNoButton);
            return;
        }

        _hqPending = true;
        _hqStage = 1;
        _hqDeadline = Environment.TickCount64 + HqVerifyWindowMs;
    }

    /// <summary>
    /// Reads the verdict of the HQ press: succeeded when the state the window
    /// shows for the craft (<see cref="DescribeHqState"/>: starting quality and
    /// the NQ/HQ amount taken per material) differs from the snapshot taken at
    /// the press. While nothing changes, one window is given to the same press
    /// again - and only when HQ for this recipe lies in the bag, the one case
    /// where a missed press could still be rescued; without HQ in the bag the
    /// answer is ready at the first window. Then the verdict, which is "already
    /// taken" when the craft carried HQ material before the press (started above
    /// zero quality) and the honest failure only otherwise.
    /// Called every frame; a no-op unless a press is waiting for its answer or a
    /// press was held back because the button was not in the window yet.
    /// </summary>
    public unsafe void HqFillVerifyTick()
    {
        if (!_hqPending && !_hqWaiting) return;

        var ptr = _gameGui.GetAddonByName("RecipeNote");
        if (ptr.IsNull) { _hqPending = false; _hqWaiting = false; return; }
        var addon = (AddonRecipeNote*)(nint)ptr;
        if (addon == null || !addon->AtkUnitBase.IsVisible) { _hqPending = false; _hqWaiting = false; return; }

        // Waiting for the button to show up. The press is not dropped, only
        // delayed: as soon as the window has it, the same press runs.
        if (_hqWaiting)
        {
            _hqWaitFrames++;
            if (HasHqButton(addon))
            {
                _hqWaiting = false;
                BeginHqPress(addon);
                return;
            }

            if (Environment.TickCount64 < _hqWaitDeadline) return;

            _hqWaiting = false;
            _log.Info($"[Recipe] kein HQ-Knopf nach {HqButtonWaitMs} ms.");
            _tolk.SpeakInterrupt(AccessibilityStrings.HqFillNoButton);
            return;
        }

        var now = DescribeHqState(addon);
        if (now != _hqBefore)
        {
            _hqPending = false;
            var answeredAfter = Environment.TickCount64 - _hqPressedAt;
            _log.Info($"[Recipe] HQ uebernehmen: uebernommen nach {answeredAfter} ms. "
                    + $"vorher=[{_hqBefore}] nachher=[{now}]");
            _tolk.SpeakInterrupt(AccessibilityStrings.HqFillDone);
            return;
        }

        if (Environment.TickCount64 < _hqDeadline) return;

        // Zweiter Versuch nur, wenn er etwas bringen kann: liegt fuer eine Zutat
        // dieses Rezepts HQ in der Tasche, hat der erste Druck vielleicht nur
        // nicht gegriffen (Fenster noch beim Aufbau) - dann dieselbe, gemessen
        // funktionierende Druckform noch einmal. Liegt kein HQ in der Tasche, hat
        // der Knopf nichts zu fuellen: ein zweiter Versuch waere 700 ms Stille
        // vor einer Antwort, die schon feststeht (Nutzerhinweis 2026-09-12 04:47:
        // "мы же делали два разных чтобы проверить, а теперь ты можешь оставить
        // самое быстрое"). Die zweite Fassung (nur Druck und Loslassen) ist damit
        // weg: sie hat in keinem Log je etwas bewirkt - und nie die Gelegenheit
        // gehabt zu zeigen, dass sie es koennte.
        if (_hqStage == 1 && HasHqInBag(addon))
        {
            var button = addon->HqFillButton;
            _hqPressedAt = Environment.TickCount64;
            if (button != null) PressHqButton(button);
            _hqStage = 2;
            _hqDeadline = Environment.TickCount64 + HqVerifyWindowMs;
            return;
        }

        _hqPending = false;
        // Nichts hat sich geaendert - aber ob das ein Fehlschlag WAR, entscheidet
        // der Zustand vor dem Druck: stand schon HQ im Craft, hatte der Knopf
        // nichts mehr zu fuellen (ihr Test 04:15: erster Druck 0 -> 132, danach
        // liess jeder weitere Druck 132 stehen). "Nicht uebernommen" waere dort
        // eine falsche Aussage ueber ihren Craft - dieselbe Sorte Fehler wie
        // 6.08.16. Nur wenn VOR dem Druck keine Startqualitaet stand, ist es
        // wirklich nicht gelungen.
        var alreadyTaken = _hqQualityBefore is > 0;
        _log.Info($"[Recipe] HQ uebernehmen: ohne Wirkung. vorher=[{_hqBefore}] "
                + $"StartQual vorher={_hqQualityBefore?.ToString() ?? "<null>"} "
                + $"nachher=[{now}] bereits={alreadyTaken}");
        _tolk.SpeakInterrupt(alreadyTaken
            ? AccessibilityStrings.HqAlreadyTaken
            : AccessibilityStrings.HqFillFailed);
    }

    /// <summary>
    /// Dispatches exactly the <see cref="AtkEventType.ButtonClick"/> event of the
    /// button - searched on the component's own node and in its node list (the
    /// click event of a game button sits on the collision child or on the
    /// component node, docs/game-api.md). The type is not ranked against others:
    /// a MouseClick or DragDropClick event hanging on the same node belongs to
    /// something else (tooltip, drag source) and would press nothing.
    /// </summary>
    private unsafe bool DispatchButtonClick(AtkComponentButton* button)
    {
        if (TryDispatchButtonClickAt(button->AtkResNode)) return true;
        for (var i = 0; i < button->UldManager.NodeListCount; i++)
            if (TryDispatchButtonClickAt(button->UldManager.NodeList[i])) return true;
        return false;
    }

    /// <summary>One node of that search: its own ButtonClick event, or (depth 2,
    /// like <see cref="TryClickButton"/>) one of its component children's.</summary>
    private unsafe bool TryDispatchButtonClickAt(AtkResNode* node)
    {
        if (node == null || !IsReadable(node)) return false;

        var evt = FindEventOfType(node, AtkEventType.ButtonClick, new List<string>(), 2);
        if (evt == null || evt->Listener == null || !IsReadable(evt->Listener)) return false;

        var data = default(AtkEventData); // genullt, Size=40 (ilspycmd)
        evt->Listener->ReceiveEvent(evt->State.EventType, (int)evt->Param, evt, &data);
        _log.Info($"[Recipe] HQ-Knopf: ButtonClick param={evt->Param} an Node {node->NodeId} gesendet");
        return true;
    }

    /// <summary>The events a real mouse click produces, in the order it produces
    /// them. The HQ button of the crafting log carries exactly this set and NO
    /// ButtonClick - user diagnostic 2026-09-12 02:39: node 4, type Collision,
    /// visible, events MouseOver(256) MouseOut(257) MouseDown(258) MouseUp(259)
    /// MouseClick(260) InputReceived(512) on one listener. 6.08.16 searched
    /// ButtonClick only, found nothing, and told the user her recipe had no HQ
    /// materials - the button had been there the whole time.</summary>
    private static readonly AtkEventType[] NaturalClickOrder =
    [
        AtkEventType.MouseOver,
        AtkEventType.MouseDown,
        AtkEventType.MouseUp,
        AtkEventType.MouseClick,
    ];

    /// <summary>Sends ONE event type of the node's own event list, if it has one.
    /// Returns what was sent ("MouseClick(param=260)") or an empty string. The
    /// AtkEventData stays zeroed, like every other dispatch in this file.</summary>
    private unsafe string SendNodeEvent(AtkResNode* node, AtkEventType wanted)
    {
        if (node == null || !IsReadable(node)) return string.Empty;

        var evt = FindEventOfType(node, wanted, new List<string>(), 2);
        if (evt == null || evt->Listener == null || !IsReadable(evt->Listener)) return string.Empty;

        var data = default(AtkEventData);
        evt->Listener->ReceiveEvent(evt->State.EventType, (int)evt->Param, evt, &data);
        _log.Info($"[Recipe] HQ-Knopf: {wanted} param={evt->Param} an Node {node->NodeId} gesendet");
        return $"{wanted}(param={evt->Param})";
    }

    /// <summary>
    /// Presses the crafting log's HQ button and reports what was sent. The
    /// verified ButtonClick path first - for windows whose button really uses
    /// it - and otherwise the mouse order a real click produces. Returning the
    /// attempt (instead of a bool) is what the diagnostic file needs: a press
    /// that finds no event at all is a different failure from a press that
    /// found one and changed nothing.
    /// </summary>
    private unsafe string PressHqButton(AtkComponentButton* button)
    {
        if (DispatchButtonClick(button)) return "ButtonClick";

        var sent = new List<string>();
        foreach (var type in NaturalClickOrder)
        {
            var one = SendNodeEvent(button->AtkResNode, type);
            if (one.Length > 0) sent.Add(one);
        }
        return string.Join(" -> ", sent);
    }

    /// <summary>Der Zustand, auf dem das HQ-Urteil ruht: die Startqualitaet, die
    /// die gewaehlten HQ-Materialien dem Craft schon geben, und wie viel jedes
    /// Materials als NQ bzw. HQ genommen ist. Beides sind die eigenen Zahlen des
    /// Fensters, und beide bewegen sich, wenn der HQ-Knopf gewirkt hat - anders
    /// als die Bestandszahlen derselben Zeilen, die nur sagen, wie viel die
    /// Spielerin besitzt, und deshalb durch einen Druck unveraendert bleiben
    /// (Dumps 2026-09-12: Bestand 85/102 unveraendert, StartQual 0 -> 132,
    /// NQ/HQ-Auswahl 1/0 -> 0/1). EIN String fuer Log und Vergleich, damit die
    /// Diagnosedatei das Urteil erklaert, das sie erzeugt hat.</summary>
    private static unsafe string DescribeHqState(AddonRecipeNote* addon)
    {
        var parts = new List<string>
        {
            $"StartQual={ReadNodeText(addon->SelectedRecipeStartingQuality, out var startId)} (id={startId})"
            + $" MaxQual={ReadNodeText(addon->SelectedRecipeMaximumQuality, out var maxId)} (id={maxId})"
        };
        foreach (var ing in addon->Ingredients)
        {
            var name = AtkText.ReadClean(ing.Name).Trim();
            if (name.Length == 0) continue;
            parts.Add($"{name} req={AtkText.Read(ing.QuantityRequiredForCraft).Trim()}"
                    + $" NQsel={AtkText.Read(ing.QuantityIncrementButtonNqText).Trim()}"
                    + $" HQsel={AtkText.Read(ing.QuantityIncrementButtonHqText).Trim()}"
                    + $" Bestand={AtkText.Read(ing.QuantityInInventoryNq).Trim()}"
                    + $"/{AtkText.Read(ing.QuantityInInventoryHq).Trim()}"
                    + $" unsel='{AtkText.Read(ing.QuantityUnselectedText).Trim()}'");
        }
        return string.Join(" | ", parts);
    }

    /// <summary>Text eines Fensterknotens samt seiner Id. Ueber die Id laesst
    /// sich das benannte Feld im Dump einem Knoten zuordnen - eine falsche
    /// Zuordnung faellt dann in der Diagnosedatei auf, statt still das Urteil zu
    /// entscheiden.</summary>
    private static unsafe string ReadNodeText(AtkTextNode* node, out string nodeId)
    {
        if (node == null) { nodeId = "-"; return "<null>"; }
        nodeId = node->NodeId.ToString();
        return AtkText.ReadClean(node).Trim();
    }

    /// <summary>Die Startqualitaet des gewaehlten Rezepts als Zahl, oder null, wenn
    /// das Fenster sie nicht hergibt. Sie ist der einzige Zeuge, der sich beim
    /// Uebernehmen der HQ-Materialien bewegt - Messung 2026-09-12 04:15:
    /// StartQual 0 -> 132, waehrend die Texte in den NQ/HQ-Knoepfen der Zeilen
    /// leer zurueckkamen (QuantityIncrementButtonNq/HqText) und der Bestand
    /// unveraendert blieb.</summary>
    private static unsafe int? ReadStartingQuality(AddonRecipeNote* addon)
        => int.TryParse(AtkText.ReadClean(addon->SelectedRecipeStartingQuality).Trim(),
                        out var quality)
            ? quality
            : null;

    /// <summary>
    /// The requirement lines ("Empfohlen: Kunstfertigkeit min. 22"). The window
    /// keeps five slots and blanks the ones that do not apply (dump 2026-08-08:
    /// id=54..51 empty, id=50 filled), so an empty text is the reliable marker -
    /// no need to walk up to the wrapper component for its visibility flag.
    /// </summary>
    private static unsafe List<string> ReadRecipeRequirements(AddonRecipeNote* addon)
    {
        var lines = new List<string>();
        foreach (var text in addon->CharacteristicsTexts)
        {
            var line = AtkText.ReadClean(text.Value).Trim();
            if (line.Length > 0) lines.Add(line);
        }
        return lines;
    }

#if DEBUG
    /// <summary>
    /// Debug audit probe for the missing materials. The detail readout came out
    /// without a single material line (log 2026-08-08 10:21:44 "... Herstellbar 0.
    /// Im Beutel 5" and nothing after it), although the window clearly HAS them -
    /// the user's cursor walked material slots moments earlier. The struct
    /// offsets are sound (CrystalNodes 32 B + IngredientNodes 144 B tile the
    /// range from 1280 gapless), so the reason has to be runtime state.
    /// Logs BOTH candidate sources side by side:
    ///   - the addon's own ingredient nodes (what the reader currently uses), and
    ///   - the game's RecipeNote data (RecipeEntry.Ingredients: name, required
    ///     amount, NQ/HQ count), which needs no UI nodes at all.
    /// Whichever carries real values decides where the reader gets rebased.
    /// Remove once pinned.
    /// </summary>
    private unsafe void LogRecipeMaterialSources(AddonRecipeNote* addon)
    {
        var slot = 0;
        foreach (var ing in addon->Ingredients)
        {
            _log.Info($"[RecipeMat] Node[{slot}] comp={(nint)ing.Component:X} namePtr={(nint)ing.Name:X} "
                    + $"raw='{AtkText.Read(ing.Name)}' clean='{AtkText.ReadClean(ing.Name)}' "
                    + $"need='{AtkText.Read(ing.QuantityRequiredForCraft)}' "
                    + $"nq='{AtkText.Read(ing.QuantityInInventoryNq)}' hq='{AtkText.Read(ing.QuantityInInventoryHq)}'");
            slot++;
        }

        var game = FFXIVClientStructs.FFXIV.Client.Game.UI.RecipeNote.Instance();
        var recipe = game != null && game->RecipeList != null ? game->RecipeList->SelectedRecipe : null;
        if (recipe == null) { _log.Info("[RecipeMat] Spieldaten: SelectedRecipe ist null."); return; }

        _log.Info($"[RecipeMat] Spieldaten: recipe='{recipe->ItemName}' id={recipe->RecipeId} "
                + $"stufe={recipe->ClassJobLevel} ergebnis={recipe->AmountResult}");
        for (var i = 0; i < recipe->Ingredients.Length; i++)
        {
            var ing = recipe->Ingredients[i];
            if (ing.ItemId == 0) continue;
            _log.Info($"[RecipeMat] Spiel[{i}] itemId={ing.ItemId} name='{ing.Name}' "
                    + $"amount={ing.Amount} nq={ing.NQCount} hq={ing.HQCount}");
        }
        for (var i = 0; i < recipe->Crystals.Length; i++)
        {
            var c = recipe->Crystals[i];
            if (c.Amount == 0) continue;
            _log.Info($"[RecipeMat] SpielKristall[{i}] id={c.Id} amount={c.Amount}");
        }
    }

    // Debug audit probe. Two runtime questions the source cannot answer:
    //   1. does the focus really walk the recipe rows under numpad navigation
    //      (it does in the bestiary - not automatically true here), and
    //   2. which of the agent's own indices tracks that movement?
    // Both are logged on every change so the reader can be re-based on the
    // agent later if the focus path turns out to be the weaker signal.
    // Compiled out of release; remove once pinned.
    private string _lastRecipeProbe = string.Empty;

    private unsafe void OnRecipeNoteProbe(AddonEvent type, AddonArgs args)
    {
        var addon = (AddonRecipeNote*)(nint)args.Addon;
        if (addon == null || !addon->AtkUnitBase.IsVisible) return;

        var agent = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentRecipeNote.Instance();
        var game  = FFXIVClientStructs.FFXIV.Client.Game.UI.RecipeNote.Instance();

        var focusId = 0u;
        var stage = AtkStage.Instance();
        if (stage != null && stage->AtkInputManager != null && stage->AtkInputManager->FocusedNode != null)
            focusId = stage->AtkInputManager->FocusedNode->NodeId;

        var listSel   = game != null && game->RecipeList != null ? game->RecipeList->SelectedIndex : (ushort)0;
        var listCount = game != null && game->RecipeList != null ? game->RecipeList->RecipeCount : 0;

        // Which TreeList does RecipeList point at? The window has TWO (dump
        // 2026-08-08: id=45 = recipe rows "St. 1 + name", id=39 = level ranges
        // "1-5"/"6-10"). Only the recipe one may contribute the "x von y"
        // position, so the node id is logged rather than assumed.
        var treeId    = addon->RecipeList != null && addon->RecipeList->OwnerNode != null
            ? addon->RecipeList->OwnerNode->AtkResNode.NodeId : 0u;
        var treeRows  = addon->RecipeList != null ? (int)addon->RecipeList->Items.LongCount : -1;

        var line = $"focus={focusId} tree=id{treeId}/{treeRows}Zeilen "
                 + $"detail='{AtkText.ReadClean(addon->SelectedRecipeName).Trim()}' "
                 + $"agent[craftType={(agent != null ? agent->SelectedCraftType : -1)} "
                 + $"cat={(agent != null ? agent->SelectedRecipeCategory : -1)} "
                 + $"page={(agent != null ? agent->SelectedRecipeCategoryPage : -1)} "
                 + $"recipeIdx={(agent != null ? agent->SelectedRecipeIndex : -1)}] "
                 + $"gameList[sel={listSel} count={listCount}]";
        if (line == _lastRecipeProbe) return;
        _lastRecipeProbe = line;
        _log.Info($"[RecipeProbe] {line}");
    }
#endif

    /// <summary>
    /// Rekursive Text-Extraktion aus einem beliebigen Node-Baum.
    /// Erkennt ComponentType und liest entsprechend aus:
    ///   List      ? SelectedItemIndex-Text
    ///   Button    ? ButtonTextNode (direkt, effizient)
    ///   CheckBox, RadioButton, ListItemRenderer, alle anderen
    ///             ? alle Kind-Nodes werden rekursiv durchsucht,
    ///               Texte werden kombiniert (Label + Wert/Status)
    /// Depth-Limit = 6 verhindert Stack-Overflow bei tiefen B�umen.
    /// </summary>
    /// <summary>
    /// Main menu (_MainCommand): its buttons carry ONLY icons, no text, so the
    /// generic tree reader returned "" and every arrow-key move was silent (log
    /// 2026-07-19 12:41 - 14 silent focus changes across all seven entries, with
    /// nachbarn=[] proving there is no label in a neighbouring node either).
    ///
    /// Announced is the entry's NAME plus its position ("Charakter, 2 von 7").
    ///
    /// ButtonClick.Param identifies MainCommandCategory, NOT MainCommand.
    /// The player log of 2026-09-29 proves the old mapping wrong: param 4
    /// opened Travel, and param 7 opened System after we said Gathering Log.
    /// Category ids 1..7 and command 7's Logs category are checked against the
    /// installed game data by tools/main-menu-check.
    ///
    /// The position is measured too: the buttons are counted in the addon's own
    /// node list and the focused one located by identity. It stays as the
    /// fallback for any button whose event or sheet row is missing - a position
    /// alone is thin, but never wrong.
    /// </summary>
    private unsafe bool TryReadIconRowPosition(AtkResNode* node, out string text)
    {
        text = string.Empty;
        if (node == null) return false;

        var addon = FindAddonForNode(node);
        if (addon == null || addon->NameString != "_MainCommand") return false;

        // The focus sits on a collision child; its parent is the button.
        AtkResNode* button = null;
        var cur = node;
        for (var up = 0; up < 3 && cur->ParentNode != null; up++)
        {
            cur = cur->ParentNode;
            if ((int)cur->Type >= 1000) { button = cur; break; }
        }
        if (button == null) return false;

        var buttons = new List<nint>();
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var n = addon->UldManager.NodeList[i];
            if (n == null || (int)n->Type < 1000 || !n->IsVisible()) continue;
            var comp = ((AtkComponentNode*)n)->Component;
            if (comp == null || comp->GetComponentType() != ComponentType.Button) continue;
            buttons.Add((nint)n);
        }

        var index = buttons.IndexOf((nint)button);
        if (index < 0 || buttons.Count == 0) return false;

        // The node list runs OPPOSITE to the visual order: the user reported the
        // first entry announcing itself as "7 von 7" (2026-07-19). Same Z-order
        // reversal already documented for JournalDetail and FreeCompanyProfile,
        // where labels sit behind their content.
        var position = buttons.Count - index;

        // No window name: "Hauptmenü" was wrong (user 2026-07-19 - "es ist nicht
        // das hauptmenü"), and the addon's internal name (_MainCommand) is not a
        // name a player would recognise.
        var name = ReadMainCommandCategoryName(button);
        text = name.Length > 0
            ? $"{name}, {AccessibilityStrings.Counter(position, buttons.Count)}"
            : AccessibilityStrings.Counter(position, buttons.Count);
        return true;
    }

    /// <summary>
    /// Name of a main-menu category, "" if its event or category row is missing.
    /// The event identifies the category even if the visible buttons reorder.
    /// Never fall back to a command id or infer a category from its position.
    /// </summary>
    private unsafe string ReadMainCommandCategoryName(AtkResNode* button)
    {
        var evt = FindEventOfType(button, AtkEventType.ButtonClick);
        if (evt == null) return string.Empty;
        try
        {
            return MainCommandMenu.ReadCategoryName(_data, evt->Param);
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"[MainCmd] Category lookup failed for id={evt->Param}");
            return string.Empty;
        }
    }

    /// <summary>Name of a MainCommand sheet row, "" if the id has no row.</summary>
    private string LookupMainCommandName(uint rowId)
    {
        try
        {
            var sheet = _data.GetExcelSheet<Lumina.Excel.Sheets.MainCommand>();
            if (sheet == null) return string.Empty;
            var row = sheet.GetRowOrDefault(rowId);
            return row is { } command ? RussianGameText.Name(_data, command, x => x.Name).Trim() : string.Empty;
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"[MainCmd] Sheet-Zugriff fehlgeschlagen fuer rowId={rowId}");
            return string.Empty;
        }
    }

    /// <summary>The addon a node belongs to (root-node identity), null if none.</summary>
    private unsafe AtkUnitBase* FindAddonForNode(AtkResNode* node)
    {
        if (node == null) return null;

        var root = node;
        var guard = 0;
        while (root->ParentNode != null && guard++ < 64) root = root->ParentNode;

        var mgr = RaptureAtkUnitManager.Instance();
        if (mgr == null) return null;

        for (var i = 0; i < mgr->AllLoadedUnitsList.Count && i < 256; i++)
        {
            var a = mgr->AllLoadedUnitsList.Entries[i].Value;
            if (a != null && a->RootNode == root) return a;
        }
        return null;
    }

    /// <summary>
    /// Name of the addon a node belongs to: climb to the root node, then find the
    /// loaded addon whose RootNode matches. Identity comparison, no name guessing.
    /// "?" when nothing matches. Diagnosis only - called just for silent focus
    /// events, never per frame.
    /// </summary>
    private unsafe string FindAddonNameForNode(AtkResNode* node)
    {
        if (node == null) return "?";

        var root = node;
        var guard = 0;
        while (root->ParentNode != null && guard++ < 64) root = root->ParentNode;

        var mgr = RaptureAtkUnitManager.Instance();
        if (mgr == null) return "?";

        for (var i = 0; i < mgr->AllLoadedUnitsList.Count && i < 256; i++)
        {
            var a = mgr->AllLoadedUnitsList.Entries[i].Value;
            if (a != null && a->RootNode == root) return a->NameString;
        }
        return "?";
    }

    /// <summary>Raw node types of the ancestor chain - shows how far the text
    /// search would have had to climb. Diagnosis only.</summary>
    private unsafe string DescribeAncestorTypes(AtkResNode* node)
    {
        var parts = new List<string>();
        var cur = node;
        for (var up = 0; up < 6 && cur->ParentNode != null; up++)
        {
            cur = cur->ParentNode;
            parts.Add($"{cur->NodeId}:{(int)cur->Type}");
        }
        return string.Join(" ", parts);
    }

    /// <summary>
    /// Texts of the neighbouring nodes. If the label sits in a SIBLING rather than
    /// an ancestor, the current search (own subtree, then up to 3 ancestors) can
    /// never reach it - this line proves or disproves that. Diagnosis only.
    /// </summary>
    private unsafe string DescribeSiblingTexts(AtkResNode* node)
    {
        var parts = new List<string>();

        var sib = node->PrevSiblingNode;
        for (var n = 0; sib != null && n < 4; n++, sib = sib->PrevSiblingNode)
        {
            var t = GetTextFromNodeTree(sib);
            if (t.Length > 0) parts.Add($"vor:'{t}'");
        }

        sib = node->NextSiblingNode;
        for (var n = 0; sib != null && n < 4; n++, sib = sib->NextSiblingNode)
        {
            var t = GetTextFromNodeTree(sib);
            if (t.Length > 0) parts.Add($"nach:'{t}'");
        }
        return string.Join(" ", parts);
    }

    /// <summary>
    /// Every event registered on a silent focus node and its ancestors, with the
    /// sheet rows each event parameter would address.
    /// DIAGNOSIS ONLY (V5.20) - decides nothing, announces nothing.
    ///
    /// WHY THE TOOLTIP ROUTE IS GONE: V5.19 probed the tooltip windows on the
    /// Character window's icon buttons. All 20 silent cases logged "tooltip=[]"
    /// - not empty text, but no tooltip window VISIBLE at all while the keyboard
    /// focus sat on the button. The game opens tooltips on mouse hover, not on
    /// keyboard focus. Hypothesis refuted; no wrong label was ever spoken.
    /// AddonCharacter exists in FFXIVClientStructs but carries only TabIndex and
    /// TabCount (ilspycmd 2026-07-19), so it offers no button names either.
    ///
    /// Event parameters have addon-specific meanings. For _MainCommand they
    /// address MainCommandCategory; the old MainCommand interpretation was
    /// disproved by the player log of 2026-09-29. Plausible labels alone cannot
    /// prove a mapping. Other addons need independent evidence.
    ///
    /// The parameter is resolved against candidate sheets - Addon (the game's
    /// UI label sheet), MainCommand and MainCommandCategory - so
    /// the log shows which one produces sensible names. Nothing is announced
    /// until that mapping is confirmed against what the buttons actually do:
    /// a wrong label sends a blind player into the wrong window, which is worse
    /// than silence.
    /// </summary>
    private unsafe string DescribeFocusEvents(AtkResNode* node)
    {
        var parts = new List<string>();

        // Climb: the focus sits on a collision child, the button that carries
        // the event is its parent (log "eltern=[14:1013 ...]"). Three levels is
        // the same reach the text search uses.
        var cur = node;
        for (var up = 0; up < 3 && cur != null; up++)
        {
            var evt   = cur->AtkEventManager.Event;
            var guard = 0;
            while (evt != null && guard++ < 32)
            {
                if (!IsReadable(evt)) break;
                parts.Add($"{cur->NodeId}:{evt->State.EventType} param={evt->Param}"
                          + DescribeParamRows(evt->Param));
                evt = evt->NextEvent;
            }
            cur = cur->ParentNode;
        }

        return string.Join(" | ", parts);
    }

    /// <summary>The sheet rows an event parameter would address, "" when it hits
    /// none. Candidates are shown so the log decides which sheet applies -
    /// picking one up front would be a guess.</summary>
    private string DescribeParamRows(uint param)
    {
        var bits = new List<string>();

        var addon = LookupAddonText(param);
        if (addon.Length > 0) bits.Add($"Addon:'{addon}'");

        var main = LookupMainCommandName(param);
        if (main.Length > 0) bits.Add($"MainCommand:'{main}'");

        try
        {
            var category = MainCommandMenu.ReadCategoryName(_data, param);
            if (category.Length > 0) bits.Add($"MainCommandCategory:'{category}'");
        }
        catch { /* Diagnostic candidates must not interrupt focus reading. */ }

        return bits.Count > 0 ? " -> " + string.Join(" ", bits) : string.Empty;
    }

    /// <summary>Text of an Addon sheet row (the game's UI label sheet), "" if the
    /// id has no row. Field verified with ilspycmd 2026-07-19.</summary>
    private string LookupAddonText(uint rowId)
    {
        try
        {
            var sheet = _data.GetExcelSheet<Lumina.Excel.Sheets.Addon>();
            if (sheet == null) return string.Empty;
            var row = sheet.GetRowOrDefault(rowId);
            return row?.Text.ExtractText().Trim() ?? string.Empty;
        }
        catch (Exception ex)
        {
            _log.Warning($"[Focus] Addon-Sheet Zeile {rowId} nicht lesbar: {ex.Message}");
            return string.Empty;
        }
    }

    private unsafe string GetTextFromNodeTree(AtkResNode* node, int depth = 0)
    {
        if (node == null || depth > 6) return string.Empty;

        // Text-Node: Inhalt direkt zur�ckgeben
        if (node->Type == NodeType.Text)
        {
            var t = AtkText.Read((AtkTextNode*)node).Trim();
            return t.Length > 1 ? t : string.Empty;
        }

        // Kein Komponenten-Node (Image, Collision, Res usw.): ignorieren
        if ((int)node->Type < 1000) return string.Empty;

        var compNode = (AtkComponentNode*)node;
        var comp     = compNode->Component;
        if (comp == null) return string.Empty;

        var compType = comp->GetComponentType();

        // Liste / Dropdown: aktuell gew�hlten Eintrag lesen
        if (compType == ComponentType.List)
        {
            var list = (AtkComponentList*)comp;
            return ReadListItemText(list, Math.Max(0, list->SelectedItemIndex));
        }

        // Button: ButtonTextNode bevorzugen (direkter Zugriff, keine Rekursion n�tig)
        if (compType == ComponentType.Button)
        {
            var btn = (AtkComponentButton*)comp;
            if (btn->ButtonTextNode != null)
            {
                var t = AtkText.Read(btn->ButtonTextNode).Trim();
                if (t.Length > 1) return t;
            }
        }

        // CheckBox, RadioButton, ListItemRenderer und alle weiteren:
        // Kind-Nodes rekursiv durchsuchen � ergibt automatisch Label + Wert/Status.
        var parts = new List<string>();
        for (var j = 0; j < comp->UldManager.NodeListCount; j++)
        {
            var child = comp->UldManager.NodeList[j];
            if (child == null) continue;
            var childText = GetTextFromNodeTree(child, depth + 1);
            if (!string.IsNullOrWhiteSpace(childText)) parts.Add(childText);
        }
        return JoinDistinctParts(parts);
    }

    /// <summary>
    /// Wie <see cref="GetTextFromNodeTree"/>, aber Textknoten ohne Sichtbar-Bit
    /// bleiben stumm. FFXIV legt Zustandsschilder ("NEW", "Woche", "Gesamt")
    /// fest in jede Zeilenvorlage und blendet sie je Zeile ein oder aus - ein
    /// generisches Lesen der Vorlage sagt also Dinge an, die auf dem Bildschirm
    /// gar nicht stehen (Dump 2026-09-12: Stufenzeile "1-5" mit F=0x003B,
    /// daneben "NEW" mit F=0x0023). Nur der Textknoten wird geprueft, nicht der
    /// Weg dorthin: Huelle und Kollisionsknoten tragen das Bit nicht zuverlaessig,
    /// ihre sichtbaren Kinder aber schon.
    /// </summary>
    private unsafe string GetVisibleTextFromNodeTree(AtkResNode* node, int depth = 0)
    {
        if (node == null || depth > 6) return string.Empty;

        // Text-Node: Inhalt direkt zurueckgeben, aber nur wenn er gezeichnet wird
        if (node->Type == NodeType.Text)
        {
            if (!IsVisibleFlag(node)) return string.Empty;
            var t = AtkText.Read((AtkTextNode*)node).Trim();
            return t.Length > 1 ? t : string.Empty;
        }

        // Kein Komponenten-Node (Image, Collision, Res usw.): ignorieren
        if ((int)node->Type < 1000) return string.Empty;

        var compNode = (AtkComponentNode*)node;
        var comp     = compNode->Component;
        if (comp == null) return string.Empty;

        var compType = comp->GetComponentType();

        // Liste / Dropdown: aktuell gewaehlten Eintrag lesen
        if (compType == ComponentType.List)
        {
            var list = (AtkComponentList*)comp;
            return ReadListItemText(list, Math.Max(0, list->SelectedItemIndex));
        }

        // Button: nur ein gezeichnetes ButtonTextNode zaehlt
        if (compType == ComponentType.Button)
        {
            var btn = (AtkComponentButton*)comp;
            if (btn->ButtonTextNode != null && IsVisibleFlag((AtkResNode*)btn->ButtonTextNode))
            {
                var t = AtkText.Read(btn->ButtonTextNode).Trim();
                if (t.Length > 1) return t;
            }
        }

        // CheckBox, RadioButton, ListItemRenderer und alle weiteren:
        // Kind-Nodes rekursiv durchsuchen - ergibt automatisch Label + Wert/Status.
        var parts = new List<string>();
        for (var j = 0; j < comp->UldManager.NodeListCount; j++)
        {
            var child = comp->UldManager.NodeList[j];
            if (child == null) continue;
            var childText = GetVisibleTextFromNodeTree(child, depth + 1);
            if (!string.IsNullOrWhiteSpace(childText)) parts.Add(childText);
        }
        return JoinDistinctParts(parts);
    }

    /// <summary>
    /// Joins row parts with ", ", keeping only the first occurrence of each.
    /// FFXIV renders the same label several times per row (the list item
    /// renderer holds shadow/highlight copies of a text node), which turned a
    /// single answer into "Ja, Ja, Ja, Ja" (log 2026-07-18 11:26:00). A
    /// repeated label carries no information for a screen reader - a repeated
    /// VALUE would, but two identical values in one row are the same rendered
    /// number, not two facts.
    /// </summary>
    private static string JoinDistinctParts(List<string> parts, string separator = ", ")
    {
        var kept = new List<string>(parts.Count);
        foreach (var part in parts)
        {
            var trimmed = part.Trim();
            if (trimmed.Length == 0 || kept.Contains(trimmed)) continue;
            kept.Add(trimmed);
        }
        return string.Join(separator, kept);
    }

    private unsafe string ReadFirstText(AtkUnitBase* addon)
    {
        for (uint id = 2; id <= 12; id++)
        {
            var node = addon->GetNodeById(id);
            if (node == null || node->Type != NodeType.Text) continue;
            var text = AtkText.Read((AtkTextNode*)node);
            if (!string.IsNullOrWhiteSpace(text) && text.Length > 1) return text;
        }
        return string.Empty;
    }

    private unsafe List<string> ReadTitleMenuItems(AtkUnitBase* addon)
    {
        var items = new List<string>();
        // R�ckw�rts iterieren ? niedrigere Node-IDs zuerst (visuell oben ? unten).
        // AtkComponentButton (NodeType=1001, ComponentType=1) hat ButtonTextNode direkt bei Offset 0xC8.
        for (var i = addon->UldManager.NodeListCount - 1; i >= 0; i--)
        {
            var node = addon->UldManager.NodeList[i];
            // Einstellungen rewrites the same six buttons and clears Visible
            // (0x10) on the ones that left the list. Log 2026-10-14 07:51:28:
            // Systemkonfiguration / Installationsinformation / Zurück stay
            // 0x2033, the other three drop to 0x2023. Counting those said
            // "Systemkonfiguration, 4 von 6" for a three-entry list.
            if (node == null || (int)node->Type != 1001 || !IsEffectivelyVisible(node)) continue;
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null) continue;
            var btn = (AtkComponentButton*)comp;
            if (btn->ButtonTextNode == null) continue;
            var text = AtkText.Read(btn->ButtonTextNode).Trim();
            if (!string.IsNullOrWhiteSpace(text) && text.Length > 1)
                items.Add(text);
        }
        return items;
    }

    /// <summary>
    /// Speaks "item, n of m" when the keyboard focus moves to another
    /// _TitleMenu button. The generic reader stays silent for this addon.
    /// </summary>
    private unsafe void AnnounceTitleMenuFromKeyboard(AtkResNode* node)
    {
        var addon = FindAddonForNode(node);
        if (addon == null || !addon->IsReady) return;

        var label = ReadTitleMenuButtonLabel(node);
        if (string.IsNullOrWhiteSpace(label)) return;

        var items = ReadTitleMenuItems(addon);
        if (items.Count == 0) return;

        _titleMenuItems.Clear();
        _titleMenuItems.AddRange(items);

        var index = FindTitleMenuItemIndex(label);
        if (index < 0) return;
        var item = items[index];
        if (index == _lastTitleMenuIndex && item == _lastTitleMenuText) return;

        RememberTitleMenuSelection(item, index);
        _tolk.SpeakInterrupt(FormatTitleMenuSelection(item, index, items.Count));
        _log.Info($"[Accessibility] _TitleMenu Tastatur: '{item}', {index + 1} von {items.Count}");
    }

    /// <summary>
    /// Label of the title-menu button that currently owns the keyboard focus,
    /// or null when the focus is not inside this addon.
    /// </summary>
    private unsafe string? ReadTitleMenuKeyboardLabel(AtkUnitBase* addon)
    {
        if (addon == null) return null;
        var stage = AtkStage.Instance();
        if (stage == null || stage->AtkInputManager == null) return null;
        var node = stage->AtkInputManager->FocusedNode;
        if (node == null || FindAddonForNode(node) != addon) return null;
        return ReadTitleMenuButtonLabel(node);
    }

    /// <summary>
    /// Button label under a focused node. The focus sits on a child (collision
    /// id=6 in the 2026-09-05 log); the label is the button's ButtonTextNode.
    /// </summary>
    private unsafe string? ReadTitleMenuButtonLabel(AtkResNode* node)
    {
        var cur = node;
        for (var up = 0; up < 8 && cur != null; up++, cur = cur->ParentNode)
        {
            if ((int)cur->Type != 1001) continue;
            var comp = ((AtkComponentNode*)cur)->Component;
            if (comp == null) continue;
            var btn = (AtkComponentButton*)comp;
            if (btn->ButtonTextNode == null) continue;
            var text = AtkText.Read(btn->ButtonTextNode).Trim();
            if (!string.IsNullOrWhiteSpace(text) && text.Length > 1)
                return text;
        }
        return null;
    }

    private unsafe string? FindTitleMenuFocused(AtkUnitBase* addon)
    {
        // Fokus-Indikator: Kind-Node id=4, Typ Res (t=1) des fokussierten Buttons wird SICHTBAR.
        // Best�tigt durch Dump-Analyse vom 30.05.2026:
        //   Fokussierter Button:   id=4 t=1 F=0x203F vis=True
        //   Unfokussierter Button: id=4 t=1 F=0x202F vis=False
        // HasFocusBit (0x100) ist UNBRAUCHBAR: id=6 (t=8, F=0x273F) hat 0x100 DAUERHAFT auf
        // ALLEN Buttons gesetzt und trifft immer den ersten Button im NodeList (btn=9 'Beenden').
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || (int)node->Type != 1001) continue;

            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null) continue;

            var focused = false;
            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                var child = comp->UldManager.NodeList[j];
                if (child != null && child->NodeId == 4 && child->Type == NodeType.Res && child->IsVisible())
                {
                    focused = true;
                    break;
                }
            }
            if (!focused) continue;

            var btn = (AtkComponentButton*)comp;
            if (btn->ButtonTextNode == null) continue;
            var text = AtkText.Read(btn->ButtonTextNode).Trim();
            if (!string.IsNullOrWhiteSpace(text))
                return text;
        }
        return null;
    }

    /// <summary>
    /// Vollst�ndiger Diagnostik-Dump aller _TitleMenu-Buttons inkl. ALLER Kinder-Nodes.
    /// Wird im PostUpdate-Frame nach InputReceived ausgef�hrt, damit der Fokus-Zustand
    /// bereits vom Spiel aktualisiert wurde.
    /// Log-Format: ButtonFlags btn=... | Kinder: (id type F=0x... vis=true/false)
    /// </summary>
    private unsafe void DumpTitleMenuButtonFlags(AtkUnitBase* addon)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || (int)node->Type != 1001) continue;

            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null) continue;

            var btn = (AtkComponentButton*)comp;
            var lbl = btn->ButtonTextNode != null ? AtkText.Read(btn->ButtonTextNode).Trim() : "?";
            var nf  = (ushort)node->NodeFlags;

            var sb = new System.Text.StringBuilder();
            sb.Append($"[DEBUG] ButtonFlags btn=id{node->NodeId} '{lbl}' NodeF=0x{nf:X4} | Kinder:");

            for (var j = 0; j < comp->UldManager.NodeListCount; j++)
            {
                var child = comp->UldManager.NodeList[j];
                if (child == null) continue;
                var cf  = (ushort)child->NodeFlags;
                var vis = child->IsVisible();
                sb.Append($" (id={child->NodeId} t={(int)child->Type} F=0x{cf:X4} vis={vis})");
            }

            _log.Info(sb.ToString());
        }
    }

    private unsafe string ReadAllTexts(AtkUnitBase* addon)
    {
        // Only VISIBLE texts: hidden nodes carry stale/conditional content -
        // JournalDetail spoke "Du kannst den Auftrag nicht annehmen..." from
        // an invisible error label on open (log 2026-07-11 10:35).
        // Duplicates are dropped for the same reason as in list rows: subtitle
        // windows hold the same line in several visible text nodes, which read
        // back as "Im Suedwesten Eorzeas ... . Im Suedwesten Eorzeas ... ."
        // (log 2026-07-18 11:32:38, user report "Untertitel mehrfach").
        var parts = new List<string>();
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || node->Type != NodeType.Text || !node->IsVisible()) continue;
            var text = AtkText.Read((AtkTextNode*)node);
            if (!string.IsNullOrWhiteSpace(text) && text.Length > 1) parts.Add(text);
        }
        return JoinDistinctParts(parts, ". ");
    }

    // -- Window diagnosis (F2 / "/acc win") --------------------------

    /// <summary>
    /// Announces which addon currently has focus and logs all visible addons
    /// with prefix [Win]. Main purpose: identify unknown menus that have no
    /// handler yet, so they can be dumped and made accessible.
    /// Fields verified against FFXIVClientStructs: AtkUnitManager.FocusedUnitsList /
    /// AllLoadedUnitsList (AtkUnitList: Entries + Count), AtkUnitBase.NameString/IsVisible.
    /// </summary>
    public unsafe void AnnounceActiveWindow()
    {
        var mgr = RaptureAtkUnitManager.Instance();
        if (mgr == null)
        {
            _log.Warning("[Win] RaptureAtkUnitManager.Instance() returned null.");
            _tolk.SpeakInterrupt(AccessibilityStrings.UiManagerUnavailable);
            return;
        }

        // All visible addons -> log only (too many to speak)
        var visible = new List<string>();
        for (var i = 0; i < mgr->AllLoadedUnitsList.Count && i < 256; i++)
        {
            var a = mgr->AllLoadedUnitsList.Entries[i].Value;
            if (a == null || !a->IsVisible) continue;
            visible.Add(a->NameString);
        }

        // Focused addons (usually 0-2) -> spoken
        var focused = new List<string>();
        for (var i = 0; i < mgr->FocusedUnitsList.Count && i < 256; i++)
        {
            var a = mgr->FocusedUnitsList.Entries[i].Value;
            if (a == null) continue;
            focused.Add(a->NameString);
        }

        _log.Info($"[Win] Fokussiert ({focused.Count}): {(focused.Count > 0 ? string.Join(", ", focused) : "-")}");
        _log.Info($"[Win] Sichtbar ({visible.Count}): {string.Join(", ", visible)}");

        if (focused.Count > 0)
            _tolk.SpeakInterrupt(AccessibilityStrings.ActiveWindow(string.Join(", ", focused), visible.Count));
        else
            _tolk.SpeakInterrupt(AccessibilityStrings.NoWindowFocused(visible.Count));
    }

    // -- UI-Dump (Diagnose) ------------------------------------------

    /// <summary>
    /// Findet das aktuell sichtbare/aktive Addon und dumpt seinen Node-Tree.
    /// Wird von Plugin.cs �ber F5 aufgerufen (kein Chat-Fenster n�tig).
    /// Sucht in einer festen Priorit�tsliste, die den Titelbildschirm abdeckt.
    /// Gibt true zur�ck, wenn ein Men�/Fenster gedumpt wurde; false, wenn nichts
    /// zu dumpen war (Spielwelt) - dann darf der Aufrufer die Objekt-Sonde laufen
    /// lassen, ohne die Men�-Dump-Ansage zu �berschreiben.
    /// </summary>
    public unsafe bool DumpFocusedAddon()
    {
        // First choice: whatever the game itself reports as focused
        // (FocusedUnitsList). Covers unknown menus like character creation
        // without relying on the hardcoded candidate list below.
        // Dump ALL visible focused addons into one file: the "main" addon can
        // be an empty container (CharaSelect: Vis=True, 0 Nodes - Log 21:18)
        // while the real content lives in a sibling (_CharaSelectListMenu).
        var mgr = RaptureAtkUnitManager.Instance();
        if (mgr != null && mgr->FocusedUnitsList.Count > 0)
        {
            var names = new List<string>();
            for (var i = 0; i < mgr->FocusedUnitsList.Count && i < 256; i++)
            {
                var a = mgr->FocusedUnitsList.Entries[i].Value;
                if (a == null || !a->IsVisible) continue;
                names.Add(a->NameString);
            }
            if (names.Count > 0)
            {
                // Companion panes ("Journal" -> "JournalDetail") are attached
                // children, never focused themselves, but carry the actual
                // content (quest description) - dump them along.
                foreach (var focusedName in names.ToArray())
                {
                    var detailName = focusedName + "Detail";
                    if (names.Contains(detailName)) continue;
                    var detail = _gameGui.GetAddonByName(detailName);
                    if (!detail.IsNull && ((AtkUnitBase*)(nint)detail)->IsVisible)
                        names.Add(detailName);
                }

                // Character creation: the race/step description pane lives in
                // a SIBLING addon that is never focused (_CharaMakeInfo/
                // Notice/Help - which one is unverified, user report
                // 2026-07-17: race description not announced). Dump every
                // visible CharaMake addon along so the text can be located.
                if (names.Any(n => n.Contains("CharaMake", StringComparison.Ordinal)))
                {
                    for (var i = 0; i < mgr->AllLoadedUnitsList.Count && i < 256; i++)
                    {
                        var a = mgr->AllLoadedUnitsList.Entries[i].Value;
                        if (a == null || !a->IsVisible) continue;
                        var n = a->NameString;
                        if (n.Contains("CharaMake", StringComparison.Ordinal) && !names.Contains(n))
                            names.Add(n);
                    }
                }

                _log.Info($"[Dump] Fokussierte Addons (alle im Dump): {string.Join(", ", names)}");

                DumpAddons(names);
                return true;
            }
            _log.Info("[Dump] Fokussierte Addons vorhanden, aber keins sichtbar - Fallback auf Kandidatenliste.");
        }

        // Fallback: fixed candidate list (title screen etc.)
        var candidates = new List<string>();

        // Oberstes Men� im Stack zuerst (im Spiel)
        if (_menuStack.Count > 0)
            candidates.Add(_menuStack.Peek().Name);

        candidates.AddRange([
            "TitleDCWorldMap",        // Datenzentrum-Auswahl (Titelbildschirm)
            "_TitleMenu",             // Hauptmen� (Titelbildschirm)
            "Title",                  // Logo-Screen
            "SelectString",           // Auswahldialog
            "SelectIconString",
            "SelectYesno",
            "Talk",
            "ConfigSystem",
            "ConfigPadCalibration",
            "ContentsTutorial",       // Hall-of-the-Novice-/Tutorial-Fenster
            "JobHudNotice",           // Job-Hinweis-Fenster
        ]);

        foreach (var name in candidates)
        {
            var p = _gameGui.GetAddonByName(name);
            if (p.IsNull) continue;
            var a = (AtkUnitBase*)(nint)p;
            if (!a->IsVisible) continue;
            _log.Info($"[Dump] Aktives Addon erkannt: {name}");
            DumpAddon(name);
            return true;
        }

        // Last resort: dump EVERY visible addon that is not pure HUD noise.
        // This covers windows the game does not report as focused and that are
        // not in the fixed list above (e.g. an unknown tutorial/notice popup).
        // Diagnostic only - the node trees go to the log, so the real window
        // can be identified afterwards instead of guessing its addon name.
        if (mgr != null)
        {
            var rest = new List<string>();
            for (var i = 0; i < mgr->AllLoadedUnitsList.Count && i < 256; i++)
            {
                var a = mgr->AllLoadedUnitsList.Entries[i].Value;
                if (a == null || !a->IsVisible) continue;
                var n = a->NameString;
                if (string.IsNullOrEmpty(n) || IsSuppressedAddon(n)) continue;
                rest.Add(n);
            }
            if (rest.Count > 0)
            {
                _log.Info($"[Dump] Kein fokussiertes/bekanntes Addon - dumpe {rest.Count} sichtbare Nicht-HUD-Fenster: {string.Join(", ", rest)}");
                DumpAddons(rest);
                _tolk.SpeakInterrupt(AccessibilityStrings.UnknownWindowDumped(rest.Count));
                return true;
            }
        }

        _log.Info("[Dump] Kein sichtbares Addon in der Kandidatenliste gefunden.");
        return false;
    }

    /// <summary>
    /// Dumpt den kompletten Node-Tree des angegebenen Addons in den PluginLog
    /// UND auf den Desktop (FFXIV_UI_Dump.txt).
    /// Aufruf: /acc dump TitleDCWorldMap oder via DumpFocusedAddon()
    /// </summary>
    public unsafe void DumpAddon(string addonName)
    {
        if (string.IsNullOrWhiteSpace(addonName))
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.NoAddonName);
            return;
        }

        // Accept several space-separated names ("/acc dump A B C") so related
        // windows (e.g. the inventory container variants) can be captured in one
        // file - DumpAddons already writes them into a single block.
        var names = addonName.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        DumpAddons(names);
    }

    /// <summary>
    /// Dumps several addons into ONE log block and ONE desktop file.
    /// Used by DumpFocusedAddon (all focused addons) and DumpAddon (single name).
    /// </summary>
    private unsafe void DumpAddons(IReadOnlyList<string> addonNames)
    {
        var sb         = new StringBuilder();
        var totalNodes = 0;
        var foundCount = 0;

        foreach (var name in addonNames)
        {
            var ptr = _gameGui.GetAddonByName(name);
            if (ptr.IsNull)
            {
                sb.AppendLine($"=== DUMP: {name} | nicht offen ===");
                continue;
            }

            var addon = (AtkUnitBase*)(nint)ptr;
            foundCount++;
            totalNodes += addon->UldManager.NodeListCount;
            sb.AppendLine($"=== DUMP: {name} | Vis={addon->IsVisible} | Nodes={addon->UldManager.NodeListCount} ===");

            for (var i = 0; i < addon->UldManager.NodeListCount; i++)
            {
                var node = addon->UldManager.NodeList[i];
                if (node == null) continue;
                DumpNode(sb, node, depth: 0, index: i);
            }
        }

        if (foundCount == 0)
        {
            _tolk.SpeakInterrupt(AccessibilityStrings.AddonNotOpen(string.Join(", ", addonNames)));
            return;
        }

        var output = sb.ToString();

        // Log in Zeilen aufgeteilt (Dalamud-Log begrenzt Zeilenlaenge)
        foreach (var line in output.Split('\n'))
        {
            var l = line.TrimEnd('\r');
            if (l.Length > 0) _log.Info(l);
        }

        // Datei auf den Desktop schreiben (auch ohne Chat-Fenster erreichbar)
        var dumpFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            "FFXIV_UI_Dump.txt");
        try
        {
            File.WriteAllText(dumpFile, output, System.Text.Encoding.UTF8);
            _tolk.SpeakInterrupt(AccessibilityStrings.DumpSaved(foundCount, totalNodes));
            _log.Info($"[Dump] Gespeichert: {dumpFile}");
        }
        catch (Exception ex)
        {
            _log.Warning($"[Dump] Datei-Fehler: {ex.Message}");
            _tolk.SpeakInterrupt(AccessibilityStrings.DumpFileError);
        }
    }

    /// <summary>
    /// Per-frame probe body - DEBUG builds only, auto-runs (no command needed).
    /// While the keyboard focus sits in a Config* addon, logs the focused
    /// element's id, node type, component type, checked state (radio/checkbox),
    /// text and tooltip on change. One navigation sweep reveals the whole menu
    /// (tab names via tooltip, setting labels, active option). The whole body is
    /// compiled out of release builds, so it never ships or spams normal users.
    /// </summary>
    public unsafe void ConfigProbeTick()
    {
#if DEBUG
        var stage = AtkStage.Instance();
        if (stage == null || stage->AtkInputManager == null) return;
        var node = stage->AtkInputManager->FocusedNode;
        if (node == null) return;

        var addonName = FindAddonNameForNode(node);
        if (!addonName.StartsWith("Config", StringComparison.Ordinal)) return;

        // Nearest component: type + checked state for radios/checkboxes.
        var compType = "-";
        var check    = string.Empty;
        var cur = node;
        for (var up = 0; up < 4 && cur != null; up++)
        {
            if ((int)cur->Type >= 1000)
            {
                var comp = ((AtkComponentNode*)cur)->Component;
                if (comp != null)
                {
                    var ct = comp->GetComponentType();
                    compType = ct.ToString();
                    if (ct is ComponentType.RadioButton or ComponentType.CheckBox)
                        check = ((AtkComponentButton*)comp)->IsChecked ? " CHECKED" : " unchecked";
                }
                break;
            }
            cur = cur->ParentNode;
        }

        var text = GetTextFromNodeTree(node);
        var climb = node;
        for (var up = 0; string.IsNullOrEmpty(text) && up < 3 && climb->ParentNode != null; up++)
        {
            climb = climb->ParentNode;
            text  = GetTextFromNodeTree(climb);
        }
        var tip = _tooltips.TryGetTooltipDeep(node) ?? string.Empty;

        var line = $"addon={addonName} id={node->NodeId} type={node->Type} comp={compType}{check} text='{text}' tip='{tip}'";
        if (line == _lastConfigProbeLine) return;
        _lastConfigProbeLine = line;
        _log.Info($"[ConfigProbe] {line}");
#endif
    }

#if DEBUG
    // One-shot per session: guards the TripleTriadRequest AtkValue dump so it fires
    // on the first open only (the values are set in OnSetup, present at PostSetup).
    private bool _ttReqProbeDone;

    /// <summary>
    /// Audit probe: logs every AtkValue of the pre-match TripleTriadRequest window
    /// (index / type / value) so the reward-item ids, opponent-deck card ids and
    /// rule ids can be identified against the TripleTriad / Item / TripleTriadRule
    /// Lumina sheets. The window carries no struct, so this is the only grounded way
    /// to name the icon-only reward cards. Delete after the reader is built.
    /// </summary>
    private unsafe void OnTripleTriadRequestProbe(AddonEvent type, AddonArgs args)
    {
        if (_ttReqProbeDone) return;
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null) return;
        _ttReqProbeDone = true;

        var values = addon->AtkValuesSpan;
        _log.Info($"[TTReq] TripleTriadRequest PostSetup, AtkValuesCount={values.Length}");
        for (var i = 0; i < values.Length; i++)
        {
            var v = values[i];
            var shown = v.Type switch
            {
                AtkValueType.Int    => v.Int.ToString(),
                AtkValueType.Bool   => v.Byte.ToString(),
                AtkValueType.UInt   => v.UInt.ToString(),
                AtkValueType.Int64  => v.Int64.ToString(),
                AtkValueType.UInt64 => v.UInt64.ToString(),
                AtkValueType.Float  => v.Float.ToString("0.###"),
                AtkValueType.String or AtkValueType.ConstString or AtkValueType.ManagedString
                    => v.String.HasValue ? v.String.ToString() : "<null-str>",
                _ => "-",
            };
            _log.Info($"[TTReq] [{i}] {v.Type} = {shown}");
        }
    }

    // Card-array offsets inside AddonTripleTriad (ilspycmd-verified 2026-07-26).
    private const int TtBlueDeckOffset = 576;   // FixedSizeArray5 = player hand
    private const int TtRedDeckOffset  = 1416;  // FixedSizeArray5 = opponent hand
    private const int TtBoardOffset    = 2256;  // FixedSizeArray9 = 3x3 board
    private string _ttBoardLastSig = string.Empty;

    /// <summary>
    /// Audit probe for the live board (AddonTripleTriad): logs the raw card structs
    /// (HasCard / owner / edge numbers) of all 9 board cells and both 5-card hands
    /// whenever the state changes. Purpose: confirm the pointer-offset reading yields
    /// real edge numbers + owners before the per-card focus announcer is built, and
    /// capture how owner flips look mid-game. Compiled out of release; remove when done.
    /// </summary>
    private unsafe void OnTripleTriadBoardProbe(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)(nint)args.Addon;
        if (addon == null || !addon->IsVisible) { _ttBoardLastSig = string.Empty; return; }

        var stride = sizeof(AddonTripleTriad.TripleTriadCard);
        var tt     = (byte*)addon;

        AddonTripleTriad.TripleTriadCard* Card(int off, int i) =>
            (AddonTripleTriad.TripleTriadCard*)(tt + off + i * stride);

        // Build a change signature over everything we care about.
        var sig = new StringBuilder();
        sig.Append((int)((AddonTripleTriad*)addon)->TurnState).Append('|');
        for (var i = 0; i < 9; i++)
        {
            var c = Card(TtBoardOffset, i);
            sig.Append(c->HasCard ? 1 : 0).Append((int)c->CardOwner)
               .Append(c->NumSideU).Append(c->NumSideR).Append(c->NumSideD).Append(c->NumSideL).Append(',');
        }
        for (var i = 0; i < 5; i++)
        {
            var c = Card(TtBlueDeckOffset, i);
            sig.Append(c->HasCard ? 1 : 0).Append(c->NumSideU).Append(c->NumSideR).Append(c->NumSideD).Append(c->NumSideL).Append(';');
        }
        var s = sig.ToString();
        if (s == _ttBoardLastSig) return;
        _ttBoardLastSig = s;

        _log.Info($"[TTBoard] TurnState={(int)((AddonTripleTriad*)addon)->TurnState} ({((AddonTripleTriad*)addon)->TurnState})");
        for (var i = 0; i < 9; i++)
        {
            var c = Card(TtBoardOffset, i);
            _log.Info($"[TTBoard] board[{i}] Has={c->HasCard} owner={c->CardOwner} U={c->NumSideU} R={c->NumSideR} D={c->NumSideD} L={c->NumSideL} type={c->CardType}");
        }
        for (var i = 0; i < 5; i++)
        {
            var c = Card(TtBlueDeckOffset, i);
            _log.Info($"[TTBoard] blue[{i}] Has={c->HasCard} owner={c->CardOwner} U={c->NumSideU} R={c->NumSideR} D={c->NumSideD} L={c->NumSideL}");
        }
        for (var i = 0; i < 5; i++)
        {
            var c = Card(TtRedDeckOffset, i);
            _log.Info($"[TTBoard] red[{i}] Has={c->HasCard} owner={c->CardOwner} U={c->NumSideU} R={c->NumSideR} D={c->NumSideD} L={c->NumSideL}");
        }
    }
#endif

    /// <summary>Icon id -&gt; minion name, built once from the Companion sheet and
    /// cached. Note the sheet names the column <c>Singular</c>; there is no
    /// <c>Name</c> column, same as Mount.</summary>
    private bool _companionNamesRussian;
    private bool _mountNamesRussian;

    private Dictionary<uint, string> CompanionByIcon()
    {
        if (_companionByIcon != null && _companionNamesRussian == Loc.IsRussian) return _companionByIcon;
        _companionNamesRussian = Loc.IsRussian;
        var map = new Dictionary<uint, string>();
        foreach (var row in _data.GetExcelSheet<LuminaCompanion>())
        {
            if (row.RowId == 0 || row.Icon == 0) continue;
            var name = RussianGameText.Name(_data, row, x => x.Singular);
            if (!string.IsNullOrWhiteSpace(name)) map[row.Icon] = name;
        }
        _log.Info($"[Minion] Icon-Map gebaut: {map.Count} Begleiter.");
        return _companionByIcon = map;
    }

    /// <summary>Icon id -&gt; mount name, built once from the Mount sheet and cached.</summary>
    private Dictionary<uint, string> MountByIcon()
    {
        if (_mountByIcon != null && _mountNamesRussian == Loc.IsRussian) return _mountByIcon;
        _mountNamesRussian = Loc.IsRussian;
        var map = new Dictionary<uint, string>();
        foreach (var row in _data.GetExcelSheet<LuminaMount>())
        {
            if (row.RowId == 0 || row.Icon == 0) continue;
            var name = RussianGameText.Name(_data, row, x => x.Singular);
            if (!string.IsNullOrWhiteSpace(name)) map[row.Icon] = name;
        }
        _log.Info($"[Mount] Icon-Map gebaut: {map.Count} Reittiere.");
        return _mountByIcon = map;
    }

    /// <summary>
    /// Rekursive Node-Ausgabe f�r DumpAddon.
    /// Gibt NodeId, Typ, Flags, Sichtbarkeit und Inhalt aus.
    /// Tiefenlimit = 5, verhindert Stack-Overflow bei tiefen B�umen.
    /// </summary>
    private unsafe void DumpNode(StringBuilder sb, AtkResNode* node, int depth, int index)
    {
        const int MaxDepth = 5;
        var indent  = new string(' ', depth * 2);
        var typeNum = (int)node->Type;

        // Lesbare Typbezeichnung
        var typeName = typeNum switch
        {
            1  => "Res",
            2  => "Image",
            3  => "Text",
            4  => "NineGrid",
            5  => "Counter",
            8  => "Collision",
            12 => "Clip",
            _  => typeNum >= 1000 ? $"Comp({typeNum})" : $"T{typeNum}"
        };

        var flags = (ushort)node->NodeFlags;
        var vis   = node->IsVisible() ? "V" : " ";
        var extra = string.Empty;

        if (typeNum == 3) // Text
        {
            var t = AtkText.Read((AtkTextNode*)node).Replace("\n", "?");
            if (t.Length > 80) t = t[..80] + "�";
            extra = $" \"{t}\"";
        }
        else if (typeNum == 2) // Image — PartId + texture path when available
        {
            var img = (AtkImageNode*)node;
            extra = $" part={img->PartId}";
            var tex = TryDumpImageTexturePath(img);
            if (!string.IsNullOrEmpty(tex))
            {
                if (tex.Length > 56) tex = "…" + tex[^52..];
                extra += $" tex='{tex}'";
            }
        }
        else if (typeNum >= 1000)
        {
            var comp = ((AtkComponentNode*)node)->Component;
            if (comp != null)
            {
                var ct = comp->GetComponentType();
                extra = $" [CT={ct}({(int)ct}) Ch={comp->UldManager.NodeListCount}]";

                // Haken-Zustand von Schaltern. Er steht NICHT in den Knoten-
                // Flags: in beiden Dumps des Spielers (2026-09-12) trugen die
                // Bildknoten jedes Kaestchens dieselben Flags, obwohl die
                // Zustaende verschieden waren - aus so einem Dump laesst sich
                // der Haken also nicht ablesen. FFXIVClientStructs fuehrt ihn
                // als Feld; es gehoert in den Dump, sonst stellt sich die Frage
                // beim naechsten Mal wieder.
                if (ct is ComponentType.CheckBox or ComponentType.RadioButton)
                    extra += ((AtkComponentButton*)comp)->IsChecked ? " [Checked]" : " [unchecked]";

                // F�r Listen: L�nge und aktuell gew�hlter Index
                if (ct == ComponentType.List)
                {
                    var list = (AtkComponentList*)comp;
                    extra += $" [ListLen={list->ListLength} Sel={list->SelectedItemIndex}]";
                }
            }
        }

        // Geometrie gehoert in den Dump: die Frage "welcher Text beschriftet
        // dieses Bedienelement" ist eine LAYOUT-Frage, und ohne Koordinaten war
        // sie am Dump nicht zu beantworten - die Beschriftungssuche lief deshalb
        // jahrelang ueber die Knotenreihenfolge und lag im Grafik-Reiter
        // durchgehend eine Einstellung daneben (siehe ConfigLabelByGeometry).
        // Der gebundene Tooltip ebenso: er haengt nicht immer am fokussierten
        // Knoten, sondern auch an Beschriftungen oder Containern, und nur der
        // Dump zeigt, WO ein Fenster ihn bindet.
        var tip = _tooltips.TryGetTooltip(node);
        if (tip != null)
        {
            tip = tip.Replace("\n", "?");
            if (tip.Length > 80) tip = tip[..80] + "…";
            extra += $" tip=\"{tip}\"";
        }
        sb.AppendLine($"{indent}[{index}] id={node->NodeId} {typeName} F=0x{flags:X4} {vis} "
                      + $"@{node->ScreenX:0},{node->ScreenY:0} {node->Width}x{node->Height}{extra}");

        if (depth >= MaxDepth || typeNum < 1000) return;

        var nodeComp = ((AtkComponentNode*)node)->Component;
        if (nodeComp == null) return;
        for (var j = 0; j < nodeComp->UldManager.NodeListCount; j++)
        {
            var child = nodeComp->UldManager.NodeList[j];
            if (child != null) DumpNode(sb, child, depth + 1, j);
        }
    }

    /// <summary>Texture path for an Image node, or null when not a resource texture.</summary>
    private static unsafe string? TryDumpImageTexturePath(AtkImageNode* imageNode)
    {
        try
        {
            var partsList = imageNode->PartsList;
            if (partsList == null) return null;
            var partId = imageNode->PartId;
            if (partId >= partsList->PartCount) return null;
            var uldAsset = partsList->Parts[partId].UldAsset;
            if (uldAsset == null) return null;
            if (uldAsset->AtkTexture.TextureType != TextureType.Resource) return null;
            var resource = uldAsset->AtkTexture.Resource;
            if (resource == null) return null;
            var texHandle = resource->TexFileResourceHandle;
            if (texHandle == null) return null;
            var path = texHandle->ResourceHandle.FileName.ToString();
            return string.IsNullOrEmpty(path) ? null : path;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        _addonLifecycle.UnregisterListener(OnAnyAddonOpen);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate,       OnAnyAddonUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostReceiveEvent, OnAnyAddonReceive);
        _addonLifecycle.UnregisterListener(AddonEvent.PreFinalize,      OnAnyAddonClose);
        _addonLifecycle.UnregisterListener(AddonEvent.PreSetup,   "Hud", OnHudPreSetup);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "Talk",         OnTalkUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "TalkSubtitle", OnTalkUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "_BattleTalk",  OnTalkUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostSetup,        "SelectYesno", OnYesNoOpen);
        _addonLifecycle.UnregisterListener(AddonEvent.PreReceiveEvent, "SelectYesno", OnYesNoReceive);
        _addonLifecycle.UnregisterListener(AddonEvent.PostSetup, "SelectOk", OnSelectOkUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "SelectOk", OnSelectOkUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "SelectYesno",   OnDialogButtonProbe);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "JournalResult", OnDialogButtonProbe);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "ArmouryBoard",  OnArmouryBoardUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "GrandCompanyExchange", OnGrandCompanyUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostSetup,  "Shop", OnShopSetup);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "Shop", OnShopUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "GrandCompanyRank", OnGrandCompanyRankUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "Inventory", OnInventoryUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "Buddy", OnBuddyUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "BuddySkill", OnBuddySkillUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostSetup, "LotteryDaily", OnLotteryDailyOpen);
        _addonLifecycle.UnregisterListener(AddonEvent.PostSetup, "Shop", OnShopOpen);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "Character", OnCharacterUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "MountNoteBook", OnMountNoteBookUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "RecipeNote", OnRecipeNoteUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, CraftPlannerHandler.AddonName, OnCraftPlannerUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "JournalDetail", OnQuestWindowUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "JournalAccept", OnQuestWindowUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "JournalResult", OnQuestWindowUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "ContentsTutorial", OnContentsTutorialUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "HowTo", OnHowToUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "BeginnersMansionProblem", OnBeginnersArenaUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "ContentsFinderConfirm", OnContentsFinderConfirmUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "Bank", OnBankUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "Trade", OnTradeUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PreFinalize, "Trade", OnTradeClose);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "AetherCurrent", OnAetherCurrentUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PreFinalize, "AetherCurrent", OnAetherCurrentClose);
        _addonLifecycle.UnregisterListener(OnSelectStringOpen);
        _addonLifecycle.UnregisterListener(AddonEvent.PostSetup, "Request", OnRequestOpen);
        _addonLifecycle.UnregisterListener(AddonEvent.PostSetup, "Title", OnTitleScreenOpen);
        _addonLifecycle.UnregisterListener(AddonEvent.PostSetup,        "_TitleMenu", OnTitleMenuOpen);
        _addonLifecycle.UnregisterListener(AddonEvent.PostReceiveEvent, "_TitleMenu", OnTitleMenuReceive);
        _addonLifecycle.UnregisterListener(AddonEvent.PostSetup,        "ConfigSystem", OnConfigSystemOpen);
        _addonLifecycle.UnregisterListener(AddonEvent.PreFinalize,      "ConfigSystem", OnConfigSystemClose);
        _addonLifecycle.UnregisterListener(AddonEvent.PostReceiveEvent, "ConfigSystem", OnConfigSystemReceive);
        _addonLifecycle.UnregisterListener(AddonEvent.PostSetup, "ConfigPadCalibration", OnPadCalibrationOpen);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate,       "_CharaMakeRaceGender", OnRaceGenderUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostReceiveEvent, "_CharaMakeRaceGender", OnRaceGenderReceive);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate,       "_CharaMakeTribe", OnTribeUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostReceiveEvent, "_CharaMakeTribe", OnTribeReceive);
        _addonLifecycle.UnregisterListener(AddonEvent.PostSetup,        "_CharaMakeBirthDay", OnBirthDayOpen);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate,       "_CharaMakeBirthDay", OnBirthDayUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostReceiveEvent, "_CharaMakeBirthDay", OnBirthDayReceive);
        _addonLifecycle.UnregisterListener(AddonEvent.PostSetup,        "_CharaMakeHelp", OnCharaMakeHelpOpen);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate,       "_CharaMakeHelp", OnCharaMakeHelpUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostSetup,        "CharaMakeDataInputString", OnCharaMakeInputOpen);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate,       "CharaMakeDataInputString", OnCharaMakeInputUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostSetup,        "_CharaMakeCharaName", OnCharaMakeNameOpen);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate,       "_CharaMakeCharaName", OnCharaMakeNameUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate,       "ChatLog", OnChatLogUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostSetup,        "TitleDCWorldMap", OnDCWorldMapOpen);
        _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate,       "TitleDCWorldMap", OnDCWorldMapUpdate);
        _addonLifecycle.UnregisterListener(AddonEvent.PostReceiveEvent, "TitleDCWorldMap", OnDCWorldMapReceive);
        foreach (var name in NotificationAddons)
        {
            _addonLifecycle.UnregisterListener(AddonEvent.PostSetup,   name, OnNotification);
            _addonLifecycle.UnregisterListener(AddonEvent.PostRefresh, name, OnNotification);
        }
    }
}
