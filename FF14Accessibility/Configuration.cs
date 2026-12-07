using System.Collections.Generic;
using Dalamud.Configuration;
using FF14Accessibility.Services;

namespace FF14Accessibility;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 2;

    // Sprache aller Mod-Ansagen. Auto = folgt der Windows-Sprache (deutsches
    // Windows -> Deutsch, sonst Englisch). Umschaltbar mit "/acc lang de|en|auto".
    // Spielinhalte (Item-/NPC-Namen, Questtexte) bleiben davon unberuehrt - die
    // kommen bereits in der Spielsprache vom Spiel. Siehe Loc / AccessibilityStrings.
    public LanguageMode Language = LanguageMode.Auto;

    // Russian item/ability names and descriptions in speech. Missing fields in
    // older settings keep the existing translation behaviour.
    public bool TranslateItemsAndActions = true;

    // Tastaturbelegung. Standard ab V4.21 kollisionsfrei laut Live-Keybind-Dump
    // (2026-07-10): N ist der einzige freie Buchstabe, Strg+F1..F12 sind frei.
    // Format: "Taste" oder "Strg+Umschalt+Taste" (Modifier: Strg, Umschalt, Alt).
    public string KeyHelp         = "Strg+F1";          // Kontextbezogene Hilfe
    // V5.31: N-Familie freigeräumt (N wird künftig anders gebraucht). Der
    // Objekt-Browser liegt jetzt auf den Bild-Tasten. Bare Bild-auf/Bild-ab
    // sind im Spiel CAMERA_ZOOMIN/ZOOMOUT (Keybind-Dump 2026-07-10) - der Zoom
    // ist rein visuell und für blindes Spiel folgenlos (User bestätigt
    // 2026-07-22); das Plugin verbraucht die Taste ohnehin nicht. Strg+Bild-
    // auf/-ab sind laut Dump völlig frei.
    public string KeyNextObject   = "BildAb";           // Objekt-Browser: nächstes Objekt (Bild-ab = runter/vor)
    public string KeyPrevObject   = "BildAuf";          // Objekt-Browser: vorheriges Objekt (Bild-auf = hoch/zurück)
    public string KeyCategory     = "Strg+BildAb";      // Objekt-Browser: Kategorie vorwärts
    public string KeyCategoryPrev = "Strg+BildAuf";     // Objekt-Browser: Kategorie zurück
    // WINDOWS-FALLE Umschalt+Nummernblock: bei aktivem NumLock wandelt der
    // Tastaturtreiber Umschalt+Numpad-Ziffer in die NAVIGATIONS-Taste um
    // (Numpad3 -> Bild-ab) und laesst Umschalt dabei kuenstlich los - das
    // Plugin sieht NIE VK Numpad3 (Log 2026-07-16: kein einziger
    // Gehhilfe-Trigger seit dem V4.61-Umzug; Bild-ab ist im Spiel obendrein
    // CAMERA_ZOOMOUT). Nur Strg+Numpad-Kombis sind zuverlaessig.
    public string KeyWalkGuide    = "Strg+Numpad3";     // Gehhilfe an/aus (neben Auto-Lauf Numpad3; Strg+Numpad3 laut Keybind-Dump frei)
    public string KeyAutoWalk     = "Numpad3";          // Auto-Lauf zum Ziel an/aus (braucht vnavmesh)
    public string KeyFollowTarget = "Alt+F";            // Follow target (vnavmesh). The old OEM_PLUS key is also '=' on the hotbar.
    public string KeyRoutePreview = "Strg+Numpad5";     // Routen-Vorschau: Weg ansagen ohne zu laufen (Numpad5 hat die tastbare Erhebung; bare Numpad5=CAMERA_FOCUS, Strg+Numpad5 frei)
    public string KeyFaceWaypoint = "Numpad5";          // Einmal zur Wegrichtung der Gehhilfe drehen. Bare Numpad5 ist im Keybind-Dump CAMERA_FOCUS - vom User bewusst geopfert (rein visuell), das Plugin SCHLUCKT die Taste, damit die Kamera nicht zusaetzlich springt.
    public string KeyGotoCoords   = "Strg+Umschalt+F1"; // Zu Koordinaten aus der Zwischenablage laufen (z.B. "24.1 21.0" kopieren, dann Taste). Alle Strg+F/Umschalt+F sind belegt; Strg+F* ist laut Keybind-Dump spielfrei, also ist Strg+Umschalt+F* erst recht frei.
    public string KeyCopyCoords   = "Strg+Umschalt+F2"; // Eigene aktuelle Karten-Koordinaten in die Zwischenablage kopieren (zum Weitergeben im Chat). Gegenstueck zu KeyGotoCoords; Strg+Umschalt+F* laut Keybind-Dump spielfrei.
    public string KeyReadUI       = "Strg+F10";         // Aktuelles Menü vorlesen
    public string KeyReadTable    = "Strg+Alt+F10";
    public string KeySilence      = "Strg+F11";         // Sprache stoppen
    public string KeyCombatStatus = "Strg+Entf";        // HP/MP ansagen. NICHT Strg+H: das Spiel oeffnete trotz Strg das Handwerker-Notizbuch (MENU_CRAFT=H), dessen Ansage die HP-Ansage abschnitt (Log 2026-07-19 19:19:00). Entf ist im Keybind-Dump gar nicht belegt
    public string KeyTargetStatus = "Entf";             // NUR die HP des anvisierten Ziels (Spielerwunsch 2026-08-31). Bare Entf, weil der Keybind-Dump Entf gar nicht belegt - dieselbe Feststellung, die schon Strg+Entf traegt. Im Kampf will man die Gegner-HP OHNE die eigene HP/MP-Litanei davor, deshalb eine eigene Taste statt eines Anhangs an KeyCombatStatus.
    public string KeySpStatus     = "Strg+Ende";        // SP-Stand (Sammelpunkte, engl. GP) ansagen - der Vorrat, den Sammler fuer Sammel-Fertigkeiten verbrauchen. Strg+Ende ist im Keybind-Dump CAMERA_SAVE (Kamera-Preset speichern) - rein visuell, fuer blindes Spiel folgenlos (wie die akzeptierte Kamera-Zoom-Ueberschneidung der Bild-Tasten). Plugin schluckt die Taste nicht.
    public string KeyStatusEffects = "Strg+Umschalt+Entf"; // Wirkungen auf dem Spieler ansagen (was liegt gerade auf mir). Eine Modifier-Stufe ueber dem Kampfstatus Strg+Entf, weil es dieselbe Frage ist - erst "wie stehe ich da", dann "was wirkt auf mir". Strg+Umschalt+Entf ist im Keybind-Dump weder vom Spiel noch vom Plugin belegt (Entf = Ziel-HP, Strg+Entf = Kampfstatus, Strg+Umschalt+Einfg = Ausruestungsvergleich).
    public string KeyPlayerMenu = "Numpad0"; // Kontextmenue des anvisierten Spielers
    public string KeyToggleHeading = "N";               // Himmelsrichtungs-Ansage beim Drehen an/aus. Bare N ist die einzige freie Buchstaben-Taste im Spiel (in V5.31 fuer neue Features freigeraeumt, Keybind-Dump).
    public string KeyDumpUI       = "Strg+F5";          // Node-Tree des aktuellen Addons auf Desktop speichern
    public string KeyWhereAmI     = "Strg+F2";          // Aktives Fenster ansagen + sichtbare Fenster ins Log
    public string KeyReadHotbar   = "Strg+F9";          // Aktionsleiste 1 vorlesen (was liegt auf Taste 1-0)
    public string KeyReadInventory = "Strg+F3";         // Inventar nach Kategorie durchgehen (Tasche + Schlüsselgegenstände)
    public string KeyReadGil       = "Umschalt+F3";     // Nur den Gil-Stand ansagen (Umschalt+F1..F12 laut Keybind-Dump frei)
    public string KeyMoveToArmoury = "Alt+F3";          // Alle Ausrüstungsteile aus dem Inventar in die Arsenaltruhe legen
    public string KeyShopQuantity = "Strg+Umschalt+B"; // Quantity entry for the focused gil-shop item
    public string KeyLevelExp      = "Strg+L";          // Stufe + fehlende EXP ansagen (L=Level; bare L ist im Spiel Linkshell)
    public string KeyRestedStatus  = "Umschalt+L";      // Ruhebereich + Erholungsbonus ansagen (neben der Stufe auf L; Umschalt+L steht nicht in der Belegt-Liste des Keybind-Dumps)
    // Rang des Begleit-Chocobos - die dritte Belegung der L-Familie (Strg+L eigene
    // Stufe, Umschalt+L Erholungsbonus). NICHT Alt+L: das Spiel belegt Alt
    // ausschliesslich mit Buchstaben fuer die Chatmodi (Alt+R/S/P/L/H/Y/F/A/N/M/T/C,
    // siehe KeyChatTabPrev weiter unten), Alt+L schaltet also den Chat um.
    public string KeyChocoboRank   = "Strg+Umschalt+L"; // Rang, Sterne und fehlende EXP des Begleit-Chocobos ansagen
    // Mitstreiter-Fenster: zu -> Spielbefehl /companion; offen -> Zusammenfassung
    // vorlesen. Strg+Umschalt+C steht weder im Keybind-Dump noch sonst im Plugin
    // (PR 27 / lokale Portierung).
    public string KeyCompanionWindow = "Strg+Umschalt+C"; // Mitstreiter oeffnen bzw. vorlesen
    public string KeyEmoteNext     = "Umschalt+F5";     // Emote-Browser: nächstes Emote ansagen
    public string KeyEmotePrev     = "Umschalt+F4";     // Emote-Browser: vorheriges Emote ansagen
    public string KeyEmoteDo       = "Umschalt+F6";     // Gewähltes Emote ausführen
    public string KeyBestiary      = "Strg+F4";         // Bestiarium (Jagdtagebuch) komplett vorlesen (Strg+F4 laut Keybind-Dump frei)
    // HQ-Materialien im Handwerker-Notizbuch uebernehmen. Das Notizbuch hat je
    // Materialzeile eine NQ- und eine HQ-Spalte, und nur ein KLICK markiert sie -
    // der Beutel-Spruch "Herstellbar 3" zaehlt HQ mit, der normale Synthese-Knopf
    // verweigert aber mit "You have not selected all of the materials", solange
    // nichts markiert ist (User 2026-09-11: "Maple Syrup, Unselected"). Fuer
    // einen blinden Spieler ist diese Spalte nicht zu treffen.
    //
    // TASTE: Alt+Entf, und Einfg ist hier ABSICHTLICH frei (6.08.28). Einfg war
    // bis 6.08.27 die HQ-Taste, aber Einfg IST eine NVDA-Modifikatortaste und
    // geht nur bei schnellem Doppeldruck ans Spiel durch ("нужно нажать на эту
    // клавишу дважды быстро", NVDA-Handbuch). Spielerhinweis 2026-09-12
    // (msg 9379): "на 1 нажатие он ничего не говорит хоть 10 секунд жди.
    // говорит только на несколько быстрых" - jede angekommene Druck landete in
    // ihrer Diagnose mit 63/109 ms beantwortet, die stummen fehlten darin ganz.
    // Die Taste kam also nie beim Spiel an, und keine Mod-Taste darf davon
    // abhaengen, wie der Screenreader eingestellt ist (Spielerhinweis msg 9407:
    // "убери ... и инсерт. а то все ж это важная клавиша для скринридера").
    //
    // Warum Alt+Entf und nicht ein neuer Strg+F-Platz: Entf ist im Keybind-Dump
    // voellig spielfrei, und Alt-Kombinationen sind im Mod bewiesen (Alt+BildAuf
    // / Alt+BildAb / Alt+Pos1 / Alt+Ende tragen die Nachlese). Die Modifier-
    // Pruefung vergleicht exakt (Plugin.IsJustPressed), deshalb stoert Alt+Entf
    // die bare Entf ("Ziel-HP") nicht und umgekehrt. Kein Kontext-Zweig, keine
    // Sonderregel - die Taste tut ueberall dasselbe. Alle Strg+F-, Umschalt+F-
    // und Strg+Umschalt+F-Plaetze sind vergeben.
    public string KeyTakeHqMaterials = "Alt+Entf";      // HQ-Materialien des gewaehlten Rezepts uebernehmen
    // Die Filter des Sammel-Journals haben KEINE eigene Taste. 6.08.17 legte sie
    // auf Einfg (wie die HQ-Materialien, getrennt nur durch "ist das Journal
    // offen") - das traegt nicht, weil FF14 beide Fenster gleichzeitig offen
    // laesst ("дак на инсерте же уже hq", 2026-09-12). 6.08.18 legte sie auf
    // Strg+Einfg, aber auch das war der falsche Weg: der Zustand eines
    // Ankreuzfelds gehoert an das Feld selbst, nicht an eine Taste
    // ("просто где фильтры подписывать выбран не выбран", 2026-09-12).
    // Er wird jetzt vom Fokusleser gesprochen (UIReaderService
    // .TryReadGatheringFilterFocus), und Einfg bleibt allein bei den HQ-Materialien.
    public string KeyReadEquipment = "Strg+F6";         // Angelegte Ausrüstung vorlesen (Strg+F6 laut Keybind-Dump frei)
    // Ausrüstungs-Vergleich als Tabelle oeffnen (siehe ItemCompareService).
    //
    // Frueher Strg+Umschalt+F12 — doppelt mit KeyPartyRoster (User 2026-09-06).
    // Einfg ist im Keybind-Dump spielfrei (wie Entf). Strg+Umschalt+F1–F12 sind
    // im Plugin inzwischen voll. Alt+F* weiterhin gemieden (Windows Alt+F4).
    public string KeyItemCompare   = "Strg+Umschalt+Einfg";
    public string KeyEquipBest     = "Strg+F7";         // Empfohlene Ausrüstung anlegen - Spiel-eigener Optimierer (Strg+F7 laut Keybind-Dump frei)
    public string KeyRandomLook    = "Strg+F8";         // Charaktererschaffung: "Zufälliges Aussehen"-Knopf drücken (Strg+F8 laut Keybind-Dump frei)
    // Skill-Menü (V5.61): modaler Nummernblock-Assistent zum Umbelegen der
    // Leisten (ersetzt die frueheren 5 Umschalt+F7-F11-Einzeltasten). Oeffnen mit
    // Strg+Numpad0 (laut Keybind-Dump frei; Spiel belegt bei Strg+Numpad nur
    // 2/4/6/8), danach navigiert der Nummernblock im Menue (8/2/0/Komma).
    public string KeySkillMenu     = "Strg+Numpad0";
    // Nachlese-Browser (V4.90): kategorisierter Chat-/Dialog-/System-Verlauf.
    // Das ganze Paar liegt auf dem Bild-Tasten-Cluster, der nachweislich
    // modifier-sauber ist (Objekt-Browser auf bare/Strg+Bild funktioniert):
    //   bare Bild = Objekte, Strg+Bild = Objekt-Kategorie,
    //   Umschalt+Bild = Nachricht aelter/neuer, Alt+Bild = Chat-Kategorie.
    // V5.48: bare "." oeffnet in-game das Reittier-Verzeichnis (MENU_MOUNT) -> Lese-
    // Paar auf Umschalt+BildAuf/-Ab. V5.49: Strg+,/Strg+. wurden ebenfalls von
    // MENU_MOUNT geschluckt (Spiel feuert auf Basistaste "." trotz Strg, gleiche
    // Falle wie H/MENU_CRAFT in V5.25, in-game bestaetigt). V5.50: Kategorie-Paar
    // auf Alt+BildAuf/-Ab (User-Wunsch; Alt+Bild ist frei - das Spiel bindet Alt
    // nur mit Buchstaben fuer Chat-Befehle). Bei aktivem Textfeld verbraucht das
    // Spiel die Taste.
    public string KeyChatCatPrev   = "Alt+BildAuf";            // Nachlese: vorherige Kategorie (Kanal/Dialoge/System)
    public string KeyChatCatNext   = "Alt+BildAb";             // Nachlese: nächste Kategorie
    public string KeyChatReadOlder = "Umschalt+BildAuf";       // Nachlese: ältere Nachricht in der Kategorie
    public string KeyChatReadNewer = "Umschalt+BildAb";        // Nachlese: neuere Nachricht in der Kategorie
    // [Chat-Puffer] An den Anfang / ans Ende des aktuellen Puffers springen. Der
    // Verlauf hebt eine ganze Sitzung je Puffer auf, und ein Kampf-Register allein
    // laeuft in die Tausende Zeilen - ein Ende durch wiederholtes Blaettern zu
    // erreichen ist damit keine echte Moeglichkeit. Laut Live-Keybind-Dump
    // (2026-08-11, 679 Eintraege) sind beide Kombis frei: das Spiel belegt HOME und
    // END bare (CAMERA_MODE, CAMERA_LOAD), mit Strg (MENU_SCALE, CAMERA_SAVE) und
    // Strg+Umschalt (CAMERA_RESET), aber nicht mit Umschalt allein.
    public string KeyChatReadOldest = "Umschalt+Pos1";         // Nachlese: an den Anfang des Puffers springen
    public string KeyChatReadNewest = "Umschalt+Ende";         // Nachlese: ans Ende des Puffers springen
    // [Chat-Puffer] Chat-Registerkarte des SPIELS umschalten. Das Spiel hat dafuer
    // ueberhaupt keine Taste: die vollstaendige InputId-Tabelle wurde nach LOG, TAB
    // und CHAT durchsucht (640 Mitglieder, gegen den 679-Eintraege-Livedump
    // geprueft) - TAB_NEXT/TAB_PREV sind der allgemeine UI-Cursor und erreichen den
    // Chatlog nicht, CHATLOG_VIEWERMODE ist unbelegt und schaltet keine Register,
    // ein LOG_TAB_NEXT o.ae. existiert nicht, und einen Slash-Befehl gibt es auch
    // nicht. Ein Sehender KLICKT das Register an.
    // Alt+Pos1/Alt+Ende, weil das Spiel Alt ausschliesslich mit BUCHSTABEN belegt
    // (Chat-Befehle: Alt+R/S/P/L/H/Y/F/A/N/M/T/C) - dieselbe Begruendung, aus der
    // KeyChatCatPrev/-Next oben schon auf Alt+Bild liegen.
    public string KeyChatTabPrev   = "Alt+Pos1";               // Vorherige Chat-Registerkarte (schaltet das Spiel um)
    public string KeyChatTabNext   = "Alt+Ende";               // Nächste Chat-Registerkarte
    // [Chat-Absender] Kontextmenü des Absenders der Nachlese-Zeile (Einladen usw.)
    // und Anvisieren fuer Numpad3. Strg+Umschalt+BildAuf: neben dem Nachlese-Cluster
    // (Umschalt+Bild = Blaettern, Alt+Bild = Kategorie). Laut Keybind-Dump belegt das
    // Spiel Strg+Umschalt nur mit Pos1/Ende (CAMERA_RESET), nicht mit BildAuf.
    public string KeyChatPlayerMenu = "Strg+Umschalt+BildAuf";
    // Benachrichtigungen (V5.9): Einladungen (Freie Gesellschaft, Gruppe,
    // Freundesliste) erscheinen als Popup, das ein Sehender anklickt. Ohne
    // Tastaturweg lief die Einladung fuer den User schlicht ab (Log 2026-07-18
    // 18:20:48). Strg+F12 laut Keybind-Dump frei.
    public string KeyNotification  = "Strg+F12";        // Offene Benachrichtigung aktivieren (Einladung annehmen)
    // AoE-Warnton an/aus. Strg+Umschalt+F3 ist frei (nur F1/F2 dieses Clusters sind
    // fuer Goto/Copy-Coords belegt; Strg+F* ist laut Keybind-Dump spielfrei, also
    // Strg+Umschalt+F* erst recht). Kampf-Toggle, wird einmal gesetzt - eine
    // schwerer erreichbare Kombo ist daher unproblematisch.
    public string KeyToggleAoeWarning = "Strg+Umschalt+F3";
    // Dalamud-Plugin-Liste (V5.13): Dalamuds eigener Plugin-Installer ist ImGui
    // und damit weder vom Screenreader noch vom UIReader lesbar. Gelesen wird
    // deshalb die Datenquelle dahinter (IDalamudPluginInterface.InstalledPlugins).
    // Umschalt+F1/F2/F12 sind die letzten laut Keybind-Dump freien F-Kombis.
    public string KeyPluginsNext    = "Umschalt+F1";     // Plugin-Liste: naechstes Plugin (1. Druck = Uebersicht)
    public string KeyPluginsPrev    = "Umschalt+F2";     // Plugin-Liste: vorheriges Plugin
    public string KeyPluginsConfig  = "Umschalt+F12";    // Einstellungen des gewaehlten Plugins oeffnen (ImGui, nicht vorlesbar)
    // Triple Triad (Kartenspiel). Nur im offenen TripleTriad-Fenster nuetzlich, sonst
    // still. Strg+Umschalt+F4/F5 sind frei (F1-F3 dieses Clusters sind Goto/Copy-Coords
    // bzw. AoE-Toggle; Strg+F* ist laut Keybind-Dump spielfrei, Strg+Umschalt+F* erst recht).
    public string KeyReadLootRolls  = "Umschalt+F7";      // Offene Gruppen-Verlosungen vorlesen (Umschalt+F1..F12 laut Keybind-Dump spielfrei; F7 dort noch frei)
    public string KeyFocusLootRolls = "Umschalt+F8";      // In das Verlosungs-Fenster springen, um dort per Nummernblock Bedarf/Gier/Passen zu waehlen. BEWUSST eine Taste und nicht automatisch: ein Fenster, das sich mitten im Kampf den Fokus greift, schluckt den Nummernblock, waehrend man noch laufen muss.
    public string KeyReadBoard      = "Strg+Umschalt+F4"; // Kartenspiel: das 3x3-Brett vorlesen
    public string KeyReadHand       = "Strg+Umschalt+F5"; // Kartenspiel: die eigene Hand vorlesen
    public string KeyRecordTrail    = "Strg+Umschalt+F6"; // Spur aufzeichnen an/aus: eine Stelle, die das Wegenetz nicht kennt, einmal selbst ablaufen. Strg+Umschalt+F6 ist frei (F1-F5 dieses Clusters sind Goto/Copy-Coords, AoE-Toggle und Kartenspiel).
    // Sonderaktionen eines Auftrags ("Duty Actions") - fangen, betaeuben, ausloesen.
    //
    // ERST AUF Strg+Numpad7/9/1 GELEGT, VOM USER AM 2026-08-19 VERWORFEN: "das mit
    // strg+1 und 7 wird nicht funktionieren er nimmt die strg taste nicht". Auf
    // Nachfrage bestaetigt: Strg+Numpad3 (Gehhilfe) FUNKTIONIERT bei ihm. Es ist
    // also kein allgemeines Strg-Problem, sondern betrifft genau die Ziffern 1/7/9.
    // Damit ist die Zeile "Strg+Numpad1/3/5/7/9 frei" in game-api.md fuer 1/7/9
    // widerlegt - der Keybind-Dump hat sie als frei gemeldet, in der Praxis kommen
    // sie nicht an. Ursache ungeklaert und NICHT geraten; dokumentiert.
    //
    // Umschalt+F10/F11 sind die letzten freien Plaetze im Umschalt+F-Cluster
    // (F1/F2/F12 Plugin-Liste, F3 Gil, F4-F6 Emotes, F7/F8 Verlosung, F9
    // Einstellungen). Einhaendig zu treffen - und das ist hier die Anforderung,
    // die Taste wird MITTEN IM KAMPF im richtigen Moment gebraucht. Nur die
    // Ansage, die nicht eilt, liegt im langsameren Dreifachgriff.
    public string KeyDutyAction1    = "Umschalt+F10";      // Sonderaktion auf Platz 1 ausloesen
    public string KeyDutyAction2    = "Umschalt+F11";      // Sonderaktion auf Platz 2 ausloesen
    public string KeyDutyActionList = "Strg+Umschalt+F8";  // Vorhandene Sonderaktionen noch einmal ansagen (eilt nicht)
    public string KeyReadTasks      = "Strg+Umschalt+F7"; // Aufgabenliste des laufenden Inhalts vorlesen (Freibrief, Dungeon, FATE) - die Zeilen, die ein sehender Spieler am Bildschirmrand liest. Strg+Umschalt+F7 ist der naechste freie Platz dieses Clusters (F1-F6 belegt).
    // [Einstellungsmenue] Oeffnet das gesprochene Einstellungsmenue. Umschalt+F9 ist
    // laut Live-Keybind-Dump frei (F9 bare ist TARGET_PET, mit Umschalt unbelegt).
    public string KeyOptionsMenu    = "Umschalt+F9";      // Einstellungen oeffnen

    // [Peil-Ton] An/aus fuer den Ziel-Peilton. Strg+Umschalt+F9 ist frei: von
    // diesem Cluster sind F1/F2 (Koordinaten), F3 (AoE-Warnton), F4/F5 (Triple
    // Triad), F6 (Spuren), F7 (Aufgabenliste) und F8 (Sonderaktionen) belegt,
    // F9-F12 nicht. Strg+F* ist laut Keybind-Dump spielfrei, Strg+Umschalt+F*
    // erst recht.
    public string KeyToggleBeacon   = "Strg+Umschalt+F9";  // Peil-Ton an/aus
    public string KeyDeepFloor      = "Strg+F";           // [Tiefes Gewoelbe] welches Gewoelbe und welche Ebene. Die eine Zahl, in der der ganze Lauf gemessen wird, und die das Spiel nur beilaeufig nennt.

    // Gruppen-Heilmonitor. Strg+Umschalt+F11/F12 sind die letzten freien Plaetze
    // dieses Clusters: F1/F2 (Koordinaten), F3 (AoE-Warnton), F4/F5 (Triple
    // Triad), F6 (Spuren), F7 (Aufgabenliste), F8 (Sonderaktionen), F9 (Peil-Ton)
    // und F10 (Job-Anzeige, seit V5.95) sind belegt. Strg+F* ist laut
    // Keybind-Dump spielfrei, Strg+Umschalt+F* erst recht.
    // Beide Tasten eilen nicht - der Monitor wird vor dem Lauf eingeschaltet,
    // die Nummernansage ist zum Nachschlagen - also ist der langsamere
    // Dreifachgriff hier richtig.
    public string KeyPartyMonitor   = "Strg+Umschalt+F11"; // Heilmonitor an/aus
    public string KeyPartyRoster    = "Strg+Umschalt+F12"; // Gruppe mit Nummern vorlesen (welche Nummer ist wer)

    /// <summary>Move the old follow default off the hotbar's equals key once.</summary>
    public bool MigrateFollowTargetKey()
    {
        // Local saved configurations already use versions 15/16.
        if (Version >= 17) return false;
        if (KeyFollowTarget?.Trim() is "+" or "=") KeyFollowTarget = "Alt+F";
        Version = 17;
        return true;
    }

    /// <summary>Resets all hotkeys to the current defaults (used by config migration).</summary>
    public void ResetKeysToDefaults()
    {
        var defaults = new Configuration();
        KeyHelp         = defaults.KeyHelp;
        KeyNextObject   = defaults.KeyNextObject;
        KeyPrevObject   = defaults.KeyPrevObject;
        KeyCategory     = defaults.KeyCategory;
        KeyCategoryPrev = defaults.KeyCategoryPrev;
        KeyWalkGuide    = defaults.KeyWalkGuide;
        KeyAutoWalk     = defaults.KeyAutoWalk;
        KeyFollowTarget = defaults.KeyFollowTarget;
        KeyRoutePreview = defaults.KeyRoutePreview;
        KeyGotoCoords   = defaults.KeyGotoCoords;
        KeyCopyCoords   = defaults.KeyCopyCoords;
        KeyReadUI       = defaults.KeyReadUI;
        KeyReadTable    = defaults.KeyReadTable;
        KeySilence      = defaults.KeySilence;
        KeyCombatStatus = defaults.KeyCombatStatus;
        KeyTargetStatus = defaults.KeyTargetStatus;
        KeySpStatus     = defaults.KeySpStatus;
        KeyStatusEffects = defaults.KeyStatusEffects;
        KeyPlayerMenu = defaults.KeyPlayerMenu;
        KeyToggleHeading = defaults.KeyToggleHeading;
        KeyToggleAoeWarning = defaults.KeyToggleAoeWarning;
        KeyDumpUI       = defaults.KeyDumpUI;
        KeyWhereAmI     = defaults.KeyWhereAmI;
        KeyReadHotbar   = defaults.KeyReadHotbar;
        KeyReadInventory = defaults.KeyReadInventory;
        KeyReadGil       = defaults.KeyReadGil;
        KeyMoveToArmoury = defaults.KeyMoveToArmoury;
        KeyShopQuantity = defaults.KeyShopQuantity;
        KeyLevelExp      = defaults.KeyLevelExp;
        KeyRestedStatus  = defaults.KeyRestedStatus;
        KeyChocoboRank   = defaults.KeyChocoboRank;
        KeyCompanionWindow = defaults.KeyCompanionWindow;
        KeyEmoteNext     = defaults.KeyEmoteNext;
        KeyEmotePrev     = defaults.KeyEmotePrev;
        KeyEmoteDo       = defaults.KeyEmoteDo;
        KeyBestiary      = defaults.KeyBestiary;
        KeyTakeHqMaterials = defaults.KeyTakeHqMaterials;
        KeyReadEquipment = defaults.KeyReadEquipment;
        KeyItemCompare   = defaults.KeyItemCompare;
        KeyEquipBest     = defaults.KeyEquipBest;
        KeyRandomLook    = defaults.KeyRandomLook;
        KeySkillMenu     = defaults.KeySkillMenu;
        KeyChatCatPrev   = defaults.KeyChatCatPrev;
        KeyChatCatNext   = defaults.KeyChatCatNext;
        KeyChatReadOlder = defaults.KeyChatReadOlder;
        KeyChatReadNewer = defaults.KeyChatReadNewer;
        KeyChatReadOldest = defaults.KeyChatReadOldest; // [Chat-Puffer]
        KeyChatReadNewest = defaults.KeyChatReadNewest; // [Chat-Puffer]
        KeyChatTabPrev   = defaults.KeyChatTabPrev;     // [Chat-Puffer]
        KeyChatTabNext   = defaults.KeyChatTabNext;     // [Chat-Puffer]
        KeyChatPlayerMenu = defaults.KeyChatPlayerMenu; // [Chat-Absender]
        KeyOptionsMenu   = defaults.KeyOptionsMenu;     // [Einstellungsmenue]
        KeyReadBoard     = defaults.KeyReadBoard;
        KeyReadHand      = defaults.KeyReadHand;
        KeyDutyAction1   = defaults.KeyDutyAction1;
        KeyDutyAction2   = defaults.KeyDutyAction2;
        KeyDutyActionList = defaults.KeyDutyActionList;
    }

    // ── [Chat-Puffer] Sprachschaltungen ───────────────────────────
    //
    // BEIDE FELDER BRAUCHEN KEINE MIGRATION. Ein fehlender Schluessel bedeutet
    // "noch nie angefasst" und erbt die Voreinstellung, die aus dem Filtersatz des
    // Registers abgeleitet wird - eine leere Sammlung aus einer alten Konfiguration
    // verhaelt sich also genau wie eine frische. Deshalb bleibt Version unangetastet.

    /// <summary>
    /// Welche der SPIELEIGENEN Chat-Register laut vorgelesen werden, nach
    /// Registerindex. Fehlender Schluessel = die aus dem Filtersatz dieses Registers
    /// abgeleitete Voreinstellung (siehe <see cref="Services.ChatTabSpeech"/>);
    /// Index -1 ist der Sammelpuffer, der benutzt wird, wenn der Filterzustand des
    /// Spiels nicht lesbar ist.
    ///
    /// Ein ausgeschaltetes Register wird weiterhin vollstaendig archiviert und
    /// bleibt blaetterbar. Die Schaltung unterdrueckt die Echtzeit-Sprachausgabe und
    /// sonst nichts.
    ///
    /// Schluessel als INT, damit im JSON schlichte Zahlen stehen, die auch dann noch
    /// rund laufen, wenn das Spiel spaeter etwas mit seinen Registerplaetzen macht.
    /// </summary>
    public Dictionary<int, bool> ChatTabSpeech = new();

    /// <summary>
    /// Welche TEILE eines Registers laut vorgelesen werden: aeusserer Schluessel der
    /// Registerindex des Spiels, innerer Schluessel eine der spieleigenen
    /// Schaltungen. Je Register, damit ein Kanal im Kampfregister still sein und in
    /// einem eigens dafuer gefuehrten Register hoerbar bleiben kann.
    ///
    /// DER INNERE SCHLUESSEL IST ENTWEDER EIN KANAL ODER EINE ZEILE, und beide
    /// koennen nicht kollidieren: ein KANAL des Kampflogs ist minus seiner Kategorie
    /// (negativ, so wie <see cref="Services.GameChatChannel.Key"/> ihn fuehrt), eine
    /// ZEILE ist ihre <c>LogFilter</c>-Zeilennummer (nie negativ). Bei den Kategorien
    /// 1 und 2 IST der Kanal seine einzige Zeile, dieselbe positive Zahl bedeutet
    /// dort also auf beiden Ebenen dasselbe. Eine Zeilennummer gehoert zu genau einer
    /// Kategorie, ein positiver Schluessel ist also nie mehrdeutig.
    ///
    /// EIN FEHLENDER SCHLUESSEL ERBT DEN HAUPTSCHALTER DES REGISTERS, und das ist
    /// eine Regel, keine Bequemlichkeit: ein Kanal, den niemand angefasst hat, muss
    /// sich wie seine Nachbarn verhalten und nicht verstummen - ein Kanal, den ein
    /// Patch hinzufuegt, faengt in einem sprechenden Register also hoerbar an.
    /// Stille ist nie die Voreinstellung fuer etwas, das der Spieler nie eingestellt
    /// hat.
    ///
    /// NUR SPRACHE. Nichts hier entscheidet, ob eine Zeile existiert, ob sie
    /// archiviert wird oder in welchem Puffer sie landet - alle drei bleiben bei den
    /// Filterzeilen des Spiels (<see cref="Services.GameChatFilters"/>).
    /// </summary>
    public Dictionary<int, Dictionary<int, bool>> ChatTabChannelSpeech = new();

    /// <summary>
    /// Welches der beiden Chatsysteme spricht und die Tasten bekommt: das
    /// gewohnte mit den festen Kategorien (Dialoge, Sagen, Gruppe, ... Beute)
    /// oder das neue aus PR #5, dessen Puffer den Registern und Filtern des
    /// SPIELS folgen. Umschaltbar im Optionsmenue (Umschalt+F9).
    ///
    /// VORBELEGT AUF DAS GEWOHNTE. Der Testzweig soll das Neue hoerbar machen,
    /// nicht heimlich einfuehren: wer nichts umstellt, hoert genau das, was er
    /// aus v5.83 kennt, und kann von dort aus vergleichen.
    ///
    /// Der Schalter entscheidet NUR ueber Sprache und Tasten. Mitgeschrieben
    /// wird immer in BEIDE Nachlesen, damit ein Umschalten keine Luecke
    /// hinterlaesst - siehe LegacyChatReaderService.
    /// </summary>
    public bool UseLegacyChatSystem = true;

    // ── Eigene Reihenfolge der Kategorien (User-Wunsch 2026-08-26) ──────────
    //
    // Vier Listen, die alle dasselbe tun: die Reihenfolge festhalten, in der der
    // Spieler die Kategorien durchblaettern will, und welche davon er gar nicht
    // erst angeboten bekommen moechte. Ausgewertet werden sie zentral in
    // ListOrder - dort steht auch, warum eine unbekannte Kategorie nie
    // herausfallen darf und warum "alles versteckt" ignoriert wird.
    //
    // GESPEICHERT WERDEN STRINGS, nicht Indizes und nicht Enum-Werte: eine
    // gespeicherte Reihenfolge muss ueberleben, dass eine neue Kategorie mitten
    // in NavCategory dazukommt. Bei Indizes zeigte danach jeder Eintrag auf die
    // falsche Kategorie, ohne dass irgendetwas fehlschlaegt - genau die Art
    // Fehler, die ein blinder Spieler nicht sehen kann.
    //
    // LEER = UNVERAENDERT. Wer nie sortiert, bekommt die Reihenfolge, die das
    // Plugin ausliefert.

    /// <summary>Reihenfolge der Objekt-Browser-Kategorien in der offenen Welt,
    /// als NavCategory-Namen. Siehe NavigationService.WorldCategories.</summary>
    public List<string> ObjectCategoryOrder = new();

    /// <summary>Objekt-Browser-Kategorien, die in der offenen Welt gar nicht
    /// angeboten werden sollen.</summary>
    public List<string> ObjectCategoryHidden = new();

    /// <summary>Reihenfolge der Kategorien INNERHALB eines Tiefen Gewoelbes.
    /// Eigene Liste und nicht dieselbe wie oben, weil es ein eigener, kuerzerer
    /// Kategoriensatz ist - siehe NavigationService.DeepDungeonCategories. Eine
    /// gemeinsame Liste haette bedeutet, dass Sortieren in der Welt die
    /// Gewoelbe-Kategorien ans Ende schiebt, die dort mit Absicht vorn stehen.</summary>
    public List<string> DeepCategoryOrder = new();

    /// <summary>Kategorien, die im Tiefen Gewoelbe nicht angeboten werden.</summary>
    public List<string> DeepCategoryHidden = new();

    /// <summary>Reihenfolge der Kategorien INNERHALB einer geschlossenen Instanz.
    /// Eigene Liste, weil der Satz kuerzer ist und Quest-Ziele vorn stehen.
    /// Siehe InstanceCategorySet.</summary>
    public List<string> InstanceCategoryOrder = new();

    /// <summary>Kategorien, die in einer geschlossenen Instanz nicht angeboten werden.</summary>
    public List<string> InstanceCategoryHidden = new();

    /// <summary>Reihenfolge der Nachlese-Kategorien im GEWOHNTEN Chatsystem, als
    /// LegacyChatHistoryService.Category-Namen.</summary>
    public List<string> LegacyChatCategoryOrder = new();

    /// <summary>Nachlese-Kategorien des gewohnten Chatsystems, die beim
    /// Durchblaettern uebersprungen werden. Mitgeschrieben wird trotzdem, damit
    /// beim Wiedereinschalten der Verlauf da ist.</summary>
    public List<string> LegacyChatCategoryHidden = new();

    /// <summary>Reihenfolge der Nachlese-Puffer im NEUEN Chatsystem, als
    /// Puffer-Schluessel (MessageHistoryService.DialogueKey, "channel:23",
    /// "tab:0", ...).</summary>
    public List<string> ChatBufferOrder = new();

    /// <summary>Nachlese-Puffer des neuen Chatsystems, die beim Durchblaettern
    /// uebersprungen werden. Wie oben: mitgeschrieben wird weiter.</summary>
    public List<string> ChatBufferHidden = new();

    /// <summary>
    /// Zaehlt hoch, sobald eine der zehn Listen darueber sich aendert.
    ///
    /// Es gibt sie, weil NavigationService.Categories in jedem Frame mehrfach
    /// gelesen wird - eine Property, die pro Aufruf sortiert und filtert, waere
    /// Arbeit ohne Anlass. Der Zaehler ist das Signal zum Neuberechnen: er
    /// aendert sich genau dann, wenn das Ergebnis sich aendern kann, und sonst nie.
    ///
    /// Der ABSOLUTE Wert bedeutet nichts, nur die Aenderung. Deshalb ist es
    /// gleichgueltig, ob die Dalamud-Konfiguration ihn mitschreibt oder nicht
    /// (das <c>NonSerialized</c> ist die Absicht, kein geprueftes Verhalten):
    /// jeder Cache startet mit einem Stempel, den kein gespeicherter Wert
    /// treffen kann, und baut sich beim ersten Zugriff neu auf.
    /// </summary>
    [NonSerialized]
    public int OrderStamp;

    // ── Wegdateien fuer die Kategorie "Dungeon" ────────────────────────────
    //
    // ANLASS, und er ist ein Fehlschlag: die Kategorie ging in v5.94 heraus und
    // funktionierte bei keinem einzigen Spieler. Sie erscheint nur, wo fuer die
    // Zone eine Wegdatei vorliegt, mitgeliefert wird keine, und niemand hat je
    // erfahren, dass ein Ordner zu fuellen ist. Fuer einen blinden Spieler ist
    // eine fehlende Kategorie nicht von einer kaputten zu unterscheiden.

    /// <summary>
    /// Ob das Plugin die Wegdateien selbst holt, wenn der Ordner leer ist.
    ///
    /// Standard AN, weil das genau der Fall ist, der ohne dieses Feld schweigend
    /// nicht funktioniert. Abschaltbar, weil es ein Netzzugriff ist, den der
    /// Spieler nicht angefordert hat - wer den nicht will, schaltet ihn im
    /// Optionsmenue aus und fuellt den Ordner von Hand.
    /// </summary>
    public bool DungeonPathsAutoDownload = true;

    /// <summary>
    /// Wann zuletzt geladen wurde, als lesbarer Zeitstempel ("2026-08-31").
    ///
    /// Nur zur Auskunft im Optionsmenue - entschieden wird ueber das Laden am
    /// INHALT des Ordners, nie an diesem Feld. Ein Datum, das behauptet, es sei
    /// alles da, waehrend der Ordner leer ist, ist genau die Art stiller
    /// Falschauskunft, die hier nichts verloren hat.
    /// </summary>
    public string DungeonPathsLastFetch = string.Empty;

    // Chat
    public bool ReadSayChat        = true;
    public bool ReadShoutChat      = true;
    public bool ReadPartyChat      = true;
    public bool ReadAllianceChat   = true;
    public bool ReadTellChat       = true;
    public bool ReadFCChat         = true;
    public bool ReadSystemMessages = true;
    // Sammel-Meldungen (XivChatType.Gathering 67): "Du hast X erhalten",
    // "Du beginnst/bist fertig ..." - die Ausbeute-Rueckmeldung beim Abbauen.
    public bool ReadGatheringMessages = true;
    // NPC-Dialoge (XivChatType.NPCDialogue 61 und NPCDialogueAnnouncements 68,
    // Werte per ilspycmd aus Dalamud 2026-08-10). Das ist, was Bosse und
    // Quest-NPCs waehrend eines Kampfes sagen - es kam bisher gar nicht an,
    // weil beide Typen in ChatReaderService.ShouldRead fehlten (User-Meldung
    // 2026-08-10: "in diversen Kaempfen npc dialoge die nicht vorgelesen
    // werden"). Das _BattleTalk-FENSTER war schon angebunden, der Chat-Weg nicht.
    public bool ReadNpcDialogue    = true;
    // (V4.91: ReadCombatMessages entfernt - das Kampflog-Vorlesen aus V4.90 kam
    // in-game nie an und wurde samt Nachlese-Kategorie "Kampf" zurueckgebaut.)
    // Tipp-Echo im Chat-Eingabefeld (Senden): NVDA liest das Spiel-Chatfeld
    // nicht, daher spricht das Plugin die getippten Zeichen (V4.90).
    public bool EchoChatInput      = true;
    // Ob die getippten ZEICHEN beim Schreiben (Chat + Eingabefelder) laut
    // vorgelesen werden. User-Wunsch 2026-07-22: aus. Die Kontext-Ansagen
    // (Feldname, "Chat-Eingabe", Kanal) bleiben davon unberuehrt - nur das
    // Zeichen-fuer-Zeichen-Echo (SpeakTextEchoDiff) haengt daran.
    public bool EchoTypedCharacters = false;

    // Toasts (V4.80): Bildschirm-Popups des Spiels via IToastGui. Fehler-Toasts
    // ("Das Ziel ist zu weit entfernt.") leben NUR im _TextError-Overlay:
    // PostRefresh feuert dafuer nie (Log 2026-07-17: einziges Lifecycle-Event
    // war das leere PostSetup beim Login) und die meisten werden auch nicht
    // in den Chat gespiegelt - ohne Toast-Events blieben sie komplett stumm
    // (User-Meldung 2026-07-17).
    public bool AnnounceErrorToasts = true;  // Fehler-Popups ("zu weit entfernt", "noch nicht bereit")
    public bool AnnounceInfoToasts  = true;  // normale + Quest-Toasts (Gebiets-/Fortschritts-Meldungen)

    // Navigation
    public float NearbyDistance = 30f;
    public bool AnnounceTargetChanges = true;   // Zielwechsel (Tab/F1-F12) ansagen
    public bool AnnounceMapFlag = true;         // neu gesetzte Karten-Markierung ansagen
    public bool AnnounceHeading = true;         // beim Drehen die Himmelsrichtung ansagen, in die man schaut (nur nach Dreh-Ende + Sektorwechsel, siehe HeadingService). Umschaltbar mit KeyToggleHeading
    public bool AnnounceDeepRoomChange = true;  // [Tiefes Gewoelbe] beim Betreten eines anderen Raumes ansagen, welcher es ist. Ein sehender Spieler liest seine Position fortlaufend von der Gewoelbe-Karte ab; eine Liste, die man abfragen muss, ist nicht dieselbe Information.
    public float BeaconVolume = 0.35f;          // Peil-Ton: 0 = stumm, 1 = volle Lautstärke

    /// <summary>
    /// Peil-Ton beim Laufen. Klingt je Zielart anders, wird mit der Entfernung
    /// leiser und wird mittig, hell und ruhig, sobald man richtig ausgerichtet
    /// steht — er verstummt dabei NICHT (Entscheid des Users 2026-08-23, siehe
    /// BeaconService). Standard AN, abschaltbar mit <see cref="KeyToggleBeacon"/>.
    ///
    /// <para>
    /// ER LÄUFT NUR WÄHREND EINES LAUFS - Gehhilfe oder Auto-Lauf. Von 2026-08-19
    /// bis v5.89 genügte ihm ein anvisiertes Ziel; da im Kampf immer eines
    /// anvisiert ist, lief er dort ununterbrochen über allem anderen. Rückmeldung
    /// aus der Spielerschaft 2026-08-23, daraufhin zurückgenommen. Das Gatter
    /// sitzt in <c>NavigationService.UpdateTargetBeacon</c>.
    /// </para>
    /// </summary>
    public bool TargetBeaconEnabled = true;

    // Klangsatz aller Mod-Toene ausser Sprache (User-Wunsch 2026-11-28: "damit
    // sie nicht alle gleich klingen"). Genny = je Ton ein eigenes Instrument aus
    // assets/sounds, Classic = die bisherige Glocke in allen Toenen. Classic
    // bleibt waehlbar, damit die Umstellung umkehrbar ist.
    public SoundSet SoundSet = SoundSet.Genny;

    // Auto-Lauf: "Noch X Meter" erst nach so vielen zurückgelegten Metern
    // wieder ansagen (0 = gar nicht). Früher alle 3 Sekunden - das war auf
    // langen Strecken eine Dauerbeschallung (User 2026-07-18).
    public float AutoWalkProgressStep = 50f;

    // Wegenetz-Aufbau (vnavmesh) in 20-Prozent-Schritten ansagen, plus
    // "fertig geladen" am Ende (User-Wunsch 2026-07-18).
    public bool AnnounceMeshProgress = true;

    // Gehhilfe (V4.63): Beacon und Ansagen folgen der vnavmesh-Wegpunkt-Route
    // (um Hindernisse herum) statt der Luftlinie. false = alte Luftlinien-Führung.
    public bool WalkGuideRouteMode = true;
    public float RouteCueVolume = 0.4f;         // Wegpunkt-/Ankunftston der Gehhilfe: 0 = stumm

    // Gehhilfe, Etappen-Strategie (V5.97): endet das Wegenetz weit vor einem
    // Fernziel (RouteIsOnlyAppendedDestination), wird statt sofort auf
    // Luftlinie umzuschalten zuerst versucht, ein Zwischenziel auf dem
    // erreichbaren Netz in Zielrichtung zu finden und dorthin zu fuehren -
    // nach Ankunft dort greift die naechste Etappe. Nur ab dieser Distanz
    // (Meter) zum Ziel, sonst waere die letzte kurze Luecke schon die Naehe,
    // die die alte Luftlinien-Fuehrung ohnehin richtig ueberbrueckt.
    public float WalkGuideStageMinDistance = 30f;
    // Wie weit eine Etappe hoechstens entlang der Luftlinie zum Ziel vortastet
    // (Meter) - die Suche startet bei diesem Wert und faellt in Schritten, bis
    // NearestPointReachable einen Punkt liefert oder die Mindestschrittweite
    // unterschritten wird.
    public float WalkGuideStageMaxProbe = 80f;

    // Auto-Lauf: wie nah vnavmesh vor dem Ziel anhält (Meter)
    public float AutoWalkPlaceStopRange = 1.0f;      // Orte, Wegpunkte, Questziele: dicht dran
    public float AutoWalkTransitionStopRange = 0.5f; // Zonen-Übergänge: fast drauf, damit der Übergang auslöst

    // ── Fliegen beim Auto-Lauf (V5.96) ────────────────────────────────────────
    // Sitzt der Spieler auf einem Reittier IN DER LUFT, sucht der Auto-Lauf den
    // Weg im Luftraum statt auf der Gehflaeche und fliegt ihn ab; am Ziel wird
    // gelandet und abgestiegen. Reittier rufen und abheben macht der Spieler
    // selbst (User-Entscheid 2026-09-01) - wer noch nicht fliegen kann, merkt von
    // alldem nichts, sein Lauf ist unveraendert der von vorher.
    //
    // STANDARD AN: fliegend faellt fast jede Netzlücke weg, an der ein Lauf sonst
    // scheitert - der Luftraum kennt weder die 55-Grad-Grenze noch die
    // abgetrennten Netzinseln (siehe docs/game-api.md -> "Warum das Wegenetz
    // NICHT alle Wege kennt").
    //
    // Es gibt bewusst KEINE Mindestentfernung: in der Luft ist der Bodenweg nicht
    // langsamer, sondern falsch - vnavmesh steuerte sonst der Gehflaeche tief
    // unter der Figur nach.
    public bool AutoWalkFlyEnabled = true;

    // HP/MP-Töne (V5.28): bei jeder 10-Prozent-Stufe ein kurzer Ton, dessen
    // Stereo-Position den Füllstand abbildet (voll = rechts, leer = links;
    // User-Entscheid 2026-07-20). Gilt auch ausserhalb des Kampfes, weil
    // gerade die Regeneration danach hörbar sein soll. HP tiefer als MP.
    public bool AnnounceVitalCues = true;
    public float VitalCueVolume = 0.4f;         // 0 = stumm, 1 = volle Lautstärke

    // Freilauf: Anstoß an NPCs/Spieler/Kulisse und Kantenhinweis (Sprung/Absturz).
    // STANDARD AN: ohne Ton merkt ein blinder Spieler nichts von einem Block oder
    // Absatz, bis die Figur steht oder fällt. Abschaltbar und lautstärkegeregelt.
    public bool AnnounceMovementCues = true;
    public float MovementCueVolume = 0.45f;     // 0 = stumm, 1 = volle Lautstärke

    // Kampf
    public bool AnnounceTargetHp = true;        // Ziel-HP in Stufen ansagen (im Kampf)
    // Feinere Ziel-HP-Stufen (alle 5 Prozent unter 30), solange ein FREIBRIEF laeuft.
    // Fang-Auftraege wollen den Gegner geschwaecht statt tot; mit den groben Stufen
    // 25/10 ist dieses Fenster nicht zu treffen (gemessen 2026-08-19: von 18 auf tot
    // in sechs Sekunden). Abschaltbar, weil es auf einem Toetungs-Freibrief ein paar
    // Ansagen mehr sind.
    public bool FineTargetHpDuringLeve = true;
    // Warnungen vor relevanten Gegner-Casts. Aktionszeilen des Kampflogs werden
    // unabhaengig davon nicht vorgelesen: sie enthalten auch die Casts anderer
    // Spieler und bleiben nur im lesbaren Chatverlauf erhalten.
    public bool AnnounceEnemyCast = true;
    // Sonderaktionsleiste eines Auftrags. STANDARD AN, anders als die Flaechenwarnung:
    // hier wird nichts berechnet und nichts behauptet - die Leiste ist da oder nicht,
    // und ohne Ansage erfaehrt ein blinder Spieler ihr Auftauchen ueberhaupt nicht.
    // Sie erscheint selten, die Ansage kann also nicht zur Dauerbeschallung werden.
    public bool AnnounceDutyActions = true;

    /// <summary>
    /// FF15-Kollab „Durch den Sturm und zurück“ (Territory 834 only): Warp-Hilfe.
    /// Off / Manual (Ton) / Auto. See <see cref="NocturneWarpMode"/>.
    /// </summary>
    public NocturneWarpMode NocturneWarpMode = NocturneWarpMode.Auto;

    // AoE-Ausweich-Warnung (User-Wunsch 2026-07-26): ein Dauerton, solange der
    // Spieler in der Gefahrenflaeche eines gerade laufenden Gegner-Casts steht.
    // Startet mit dem Cast, verstummt beim Verlassen der Flaeche oder Cast-Ende.
    // Geometrie je CastType (Kreis/Kegel/Linie) aus den Telegraph-Daten belegt -
    // siehe CombatService.IsPlayerInAoe. STANDARD AUS: das Feature ist in-game noch
    // nicht bestaetigt, darf blinden Spielern also nicht ungeprueft als Kampf-Hilfe
    // aufgezwungen werden. Opt-in per KeyToggleAoeWarning; spaeterer Release dreht den
    // Standard auf AN, sobald bestaetigt.
    public bool AnnounceAoeWarning = false;

    // Explicit opt-in: rotates character and camera, never starts movement.
    public bool AutoTurnAoe = false;
    public bool AnnounceAttacker = true;
    public bool WarnStrongerEnemies = true;
    public bool AnnounceQuestObjectiveChanges = true;

    // Armoury Chest: true = ArmouryListService's class list owns the window's
    // keys; false = the game's own window with the generic focus reader, as
    // before 6.08.128 (user wish 2026-10-19).
    public bool ArmouryClassList = true;

    // Inventory window (I): true = InventoryListService's category list owns
    // the window's keys, like the Armoury class list; false = the game's own
    // bag grid with the generic focus reader (user wish 2026-12-06).
    public bool InventoryCategoryList = true;

    // Welche Penumbra-Mods vor /acc mods aus eingeschaltet waren.
    public bool ModsSwitchMemoryValid;
    public List<string> ModsSwitchMemory = new();
    public float AoeWarnVolume = 0.5f;          // 0 = stumm, 1 = volle Lautstärke

    // Klang der Warnung (User-Wunsch 2026-08-21: "der ist nervig"). Vier Stimmen
    // zur Wahl, im Einstellungsmenü mit Vorhören - siehe AoeWarnTone.
    // STANDARD IST NICHT MEHR DER ALTE KLANG: der bisherige blanke Sinus auf
    // 660 Hz ist der eine, von dem gemeldet ist, dass er auf Dauer stört, also
    // wäre er ein schlechter Standard für alle anderen auch. Er bleibt als
    // "Hell" wählbar, die Umstellung ist damit umkehrbar. Welche Stimme am Ende
    // die beste ist, entscheidet das Ohr des Spielers, nicht diese Zeile.
    public AoeWarnTone AoeWarnSound = AoeWarnTone.Soft;

    // ── Warnstimme (zweiter Sprachkanal, SAPI) ────────────────────────────────
    //
    // Spielerwunsch 2026-08-21: "die angriffs warnungen kommen ja über nvda aber
    // das kann weggedrückt werden". NVDA hat EINE Sprachwarteschlange, und das
    // Plugin räumt sie selbst ständig ab - jede SpeakInterrupt-Ansage schneidet
    // die vorige ab. Die vier Kampfwarnungen laufen deshalb über eine eigene
    // SAPI-Stimme, die neben dem Screenreader spricht (siehe
    // WarningVoiceService). STANDARD AN: der Wunsch kam, weil der bisherige Weg
    // Warnungen verloren hat.
    public bool WarningVoiceEnabled = true;

    // 0 = stumm, 1 = volle Lautstärke. Bei 0 gehen die Warnungen wieder über den
    // Screenreader - stumm heißt "anderer Kanal", nicht "keine Warnung".
    // Höher als die übrigen Töne, weil dieser Kanal gegen die Spielgeräusche und
    // gegen die laufende Screenreader-Stimme ankommen muss.
    public float WarningVoiceVolume = 1.0f;

    // SAPI-Tempo, -10 (sehr langsam) bis 10 (sehr schnell). Etwas über normal:
    // eine Warnung, die erst nach dem Einschlag fertig gesprochen ist, hat ihren
    // Zweck verfehlt. Wie weit man sie treiben kann, entscheidet das Ohr des
    // Spielers - deshalb ist der Wert einstellbar und nicht festgelegt.
    public int WarningVoiceRate = 2;

    // Leer = automatisch die erste Stimme, die zur Sprache des Plugins passt
    // ("/acc lang", nicht die des Betriebssystems). Ein Name, den das System
    // nicht kennt, fällt auf dieselbe Automatik zurück.
    public string WarningVoiceName = string.Empty;

    // ── Position relative to the target (front / flank / rear) ────────────────
    //
    // User request 2026-10-14: Pugilist/Monk need to know whether they stand in
    // front of, beside or behind the enemy. A sighted player reads it off the
    // target ring. See PositionalService. DEFAULT OFF: the arcs (±45°) come from
    // other plugins, not from an official source.
    public PositionalOutput PositionalMode = PositionalOutput.Off;

    // Own SAPI voice, separate from the warning voice so the two never cut each
    // other off. Empty = automatic: the first MALE voice of the plugin language,
    // else the first voice of that language. One name per language because the
    // user switches with "/acc lang" and wants a fitting voice for both.
    public string PositionalVoiceNameDe = string.Empty;
    public string PositionalVoiceNameEn = string.Empty;
    public int PositionalVoiceRate = 2;          // SAPI -10..10, same start as the warning voice
    public float PositionalVoiceVolume = 1.0f;   // 0 = goes through the screen reader instead
    public float PositionalToneVolume = 0.5f;    // 0 = mute

    // Says the current position on demand. Shift+Del: the game binds nothing
    // to Del at all (keybind dump 2026-10-14 15:55), and Del is already the
    // target-HP key - both are questions about the current target.
    public string KeyPositional = "Umschalt+Entf";

    // ── Chatstimme (dritter Sprachkanal, SAPI) ────────────────────────────────
    //
    // Spielerwunsch 2026-09-14: "chatt optionen wie bei dem skuaddon, dass der
    // chatt mit einer anderen sprachausgabe vorgelesen werden kann". Nachgebaut
    // nach SkuChat (Options.lua, BuildOutputModeNode): je Kanal Stumm, Text oder
    // Blizzard TTS mit eigener Stimme. Siehe ChatVoiceService.
    //
    // Kanal -> Name der SAPI-Stimme. Kein Eintrag = "Text" (Screenreader), so
    // wie in Sku ein Kanal ohne Stimme ueber den Text-Weg laeuft. Ob der Kanal
    // ueberhaupt spricht, steht weiter in den bestehenden Sprachschaltern -
    // "Stumm" ist dort ein "aus". Schluessel siehe ChatVoiceKeys.
    public Dictionary<string, string> ChatVoice = new();

    // Tempo und Lautstaerke fuer ALLE Chatstimmen zusammen, wie Skus
    // "TTS Geschwindigkeit" und "TTS Lautstärke". Voreinstellung sind Skus
    // eigene Zahlen (WowTtsSpeed = 3, WowTtsVolume = 50), die Sku unveraendert an
    // C_VoiceChat.SpeakText gibt. NICHT GEPRUEFT ist, ob Blizzards Tempo-Skala
    // dieselbe ist wie die von SAPI (-10..10) - im Sku-Quelltext steht die Skala
    // nicht. Die Lautstaerke 0..100 steht hier als 0..1 wie jede andere
    // Lautstaerke des Plugins.
    public int ChatVoiceRate = 3;
    public float ChatVoiceVolume = 0.5f;

    // Fähigkeit-bereit-Ansage (User-Wunsch 2026-07-30): wenn eine Fähigkeit mit
    // echter Abklingzeit (oGCD) wieder einsatzbereit ist, Ton + Name ansagen.
    // Cooldown ready edges and special-action player status effects. GCD
    // cycling stays excluded; proc effects do include GCD actions. DEFAULT ON.
    public bool AnnounceSkillReady = true;
    public float SkillReadyCueVolume = 0.5f;    // 0 = stumm, 1 = volle Lautstärke
    /// <summary>Volume for per-resource job-gauge ready tones (0 = mute).</summary>
    public float GaugeCueVolume = 0.5f;

    // Job-Anzeige (User-Wunsch 2026-08-31): sagt an, wenn in der Job-eigenen
    // Leiste etwas WIEDER VERFÜGBAR wird - beim Beschwörer also Ifrit, Titan,
    // Garuda und der Ätherfluss. Eine Primae nur, wenn sie jetzt beschworen
    // werden kann (2026-10-17). Kein Sammelsatz „alle drei bereit“. Nur die steigende Flanke, ausdrücklich nach
    // Ansage des Users ("immer brauche ich die anzeigen bzw ansagen nicht") -
    // aber in UND außer Kampf ("die meldungen ob was bereit ist kann auch
    // ausserhalb vom kampf kommen", 2026-08-31). Gesprochen wird über die WARNSTIMME (SAPI), weil NVDA
    // beim Zaubern von der nächsten Zeile unterbrochen wird. STANDARD AN.
    public bool AnnounceJobGauge = true;
    // Fragt den Zustand der Job-Anzeige ab, ohne auf eine Flanke zu warten.
    // Strg+Umschalt+F10 wurde in V5.94 vom ausgebauten Rundumblick frei - und
    // die Taste ist erwiesen erreichbar, sie hat dort real ausgelöst.
    public string KeyJobGauge = "Strg+Umschalt+F10";

    // GRUPPEN-HEILMONITOR (User-Wunsch 2026-08-21): Portierung des "Aq"-Moduls
    // aus dem WoW-Addon Sku, das blinde Heiler seit Jahren benutzen. Der Monitor
    // spricht die GRUPPENPOSITION (1-8) und legt den Lebensstand in die TONHOEHE
    // dieses Zahlworts: volles Leben klingt tief und ruhig, fast tot hoch und
    // panisch. Die Nummer ist zugleich die Zieltaste (F1 = selbst, F2-F8 =
    // Gruppe, Keybind-Dump in docs/game-api.md) - "fuenf" heisst also F5.
    // STANDARD AUS: reines Heiler-Werkzeug, das andere Rollen nur zutexten wuerde.
    public bool PartyMonitorEnabled = false;
    public float PartyMonitorVolume = 0.7f;     // 0 = stumm, 1 = volle Lautstärke

    // Abstand zwischen zwei Ansagen, in Prozent der Wortlaenge. 100 = eine Ansage
    // nach der anderen. Kleiner = die Woerter ueberlappen und die Gruppe ist
    // schneller durch (so macht es Sku); groesser = mehr Luft dazwischen.
    public int PartyMonitorSlotPercent = 100;

    // Die Zahlwoerter sind die Originalaufnahmen aus Sku, englisch gesprochen,
    // in 15 fertigen Tonhoehen. Nichts wird erzeugt oder nachgerechnet, deshalb
    // gibt es hier auch nichts an Stimme oder Tempo einzustellen.
    // Herkunft und Lizenz: THIRD-PARTY-NOTICES.md

    // Sku-Zusatzansagen an den Extremen: bei 0 Prozent "tot", bei 100 "voll".
    // "voll" standardmaessig aus, sonst meldet sich jeder Vollgeheilte.
    public bool PartyMonitorSpeakDeadAtZero = true;
    public bool PartyMonitorSpeakFullAtHundred = false;

    // Wenn wahr, schweigt der Monitor bei genau 0 und genau 100 Prozent ganz.
    public bool PartyMonitorSilentAtFullAndZero = false;

    // Dauerueberwachung: wiederholt regelmaessig jeden, der unter seiner
    // Rollenschwelle liegt. Ohne das verstummt ein stabil Schwerverletzter -
    // fuer einen blinden Heiler die gefaehrlichste Art von Stille.
    public bool PartyMonitorContinuousEnabled = true;
    public float PartyMonitorContinuousInterval = 3.0f;   // Sekunden

    // Alle folgenden Felder sind nach ROLLE indiziert:
    // 0 = Tank, 1 = Heiler, 2 = Schaden, 3 = unbekannt/sonstige.
    // Die Rolle kommt aus dem Spiel selbst (ClassJob.Role).

    // Ab welchem Lebensprozentsatz die Dauerueberwachung jemanden wiederholt.
    public int[] PartyMonitorContinuousStartAt = { 90, 80, 70, 70 };

    // Ereignis-Filter, beide muessen zugleich erfuellt sein (so macht es Sku):
    // Mindestaenderung in Prozentpunkten UND Mindestaenderung in Stufen.
    // Zusammen halten sie Regenerations-Ticks aus der Ansage heraus.
    public int[] PartyMonitorMinPercentChange = { 5, 10, 20, 20 };
    public int[] PartyMonitorMinStepChange    = { 0, 1, 2, 2 };

    // Welche Rollen sich in der Warteschlange vordraengeln duerfen. Standard nur
    // der Tank: wenn mehrere zugleich bluten, hoert man zuerst den, dessen Tod
    // den Kampf beendet.
    public bool[] PartyMonitorRolePriority = { true, false, false, false };

    // GEGNERFARBEN (User-Wunsch 2026-09-01): jeder Gegner, der mit der Gruppe im
    // Kampf steht, bekommt eine Farbe als Rufnamen, die vor seinem Namen
    // mitgesprochen wird - "Rot, Wüstenwolf". Portiert aus dem WoW-Addon Sku
    // (autoSetSkuRaidTargetsToInCombatCreatures), Farben und Reihenfolge
    // unveraendert uebernommen. Ohne den Rufnamen sind drei gleichnamige Gegner
    // drei gleiche Ansagen; ein sehender Spieler haelt sie ueber ihren Standort
    // auseinander, ein blinder hat dafuer nichts.
    // STANDARD AN, anders als beim Heilmonitor: das hier textet niemanden zu,
    // es haengt nur ein Wort an eine Ansage, die ohnehin kommt, und es nuetzt
    // jeder Rolle. Siehe EnemyMarkerService.
    public bool EnemyMarkersEnabled = true;

    // Fortschritt / Beute
    // XP-Gewinn live ansagen. Der Betrag kommt sauber aus PlayerState
    // (GetCurrentClassJobExp, jeden Frame gelesen - dieselbe Quelle wie die
    // Level-Up-Ansage), kein UI-Scraping. Jeder Gewinn wird zusaetzlich in den
    // Nachlese-Kanal "Beute" geschrieben (User-Wunsch 2026-07-25).
    public bool AnnounceXpGain = true;
    // Betreten/Verlassen eines Ruhebereichs ansagen (Gasthaus, Stadt: dort
    // sammelt sich der Erholungsbonus an). Quelle ist der Sichelmond an der
    // EP-Leiste - AddonExp.MoonIconNode, also genau das Zeichen, das ein
    // sehender Spieler sieht. Siehe CombatService.TrackRestedArea.
    public bool AnnounceRestedArea = true;
    // Eingesammelte Gegenstaende/Waehrung (Loot) live ansagen + in den Beute-
    // Kanal schreiben. Kanal = XivChatType.LootNotice (62), verifiziert aus
    // einem Live-[Chat]-Log 2026-07-25 ("Du hast ein Lammfilet erhalten."),
    // deckt Gegner-Drops und alles ins Inventar Wandernde ab. Siehe
    // ChatReaderService.ShouldRead.
    public bool AnnounceLoot = true;
    // Neu erhaltene BENUTZBARE Quest-Gegenstaende melden (Schluesselgegenstaende
    // mit EventItem.Action != 0, z. B. die "Gleissende Lampe" aus Quest 66333).
    // NICHT dasselbe wie AnnounceLoot: der Beute-Kanal sagt nur, DASS etwas
    // ankam - diese Meldung sagt, dass man es benutzen kann und wie man es auf
    // die Leiste bekommt. Siehe InventoryService.Update.
    public bool AnnounceQuestItems = true;
    // Gruppen-Verlosungen ("Bedarf/Gier/Passen") ansagen, sobald sie aufgehen.
    // Quelle ist der Spielzustand Client.Game.UI.Loot, NICHT das NeedGreed-
    // Fenster - dadurch unabhaengig davon, ob das Fenster Fokus hat.
    // Siehe LootRollService.
    public bool AnnounceLootRolls = true;
    // Ziel-Ton bei anvisiertem Gegner ENTFERNT (2026-07-18, User): das Spiel
    // spielt selbst einen Ton - ein zweiter obendrauf war nur Lärm.

    // Ansage-Spam-Filter (V4.62, STATUS.md V4.60/61 dokumentiert): _StatusCustom0
    // (Buff-Leiste) sagte den Sprint-Countdown im Sekundentakt an ("20s".."1s") -
    // reine Ziffern ohne Statuseffekt-Namen (der Text-Scan liest keine Icon-Namen,
    // nur die Restzeit). _FlyText sagte jede Kampfzahl/jedes Buff-Popup an
    // ("+Sprint", "700", "(+100 %)"). Beides ist reiner Laerm ohne Mehrwert -
    // Default: unterdrueckt. Flag bleibt fuer den seltenen Fall, dass jemand den
    // rohen Text-Scan dieser HUD-Elemente trotzdem hoeren moechte (z.B. Debugging).
    // Anmelden: solange das Spiel sein HUD aufbaut, schweigen die AUTOMATISCHEN
    // Fenster- und Fokus-Leser. Gemessen 2026-08-06 (Log 17:35:28): ~15 Ansagen
    // in einer Sekunde, die sich gegenseitig abschnitten (User-Meldung). Alles
    // vom Spieler AUSGELOESTE bleibt hoerbar - nur der Selbstaufbau wird
    // verschluckt. 6 s deckt die gemessene Lawine (~2-4 s) mit Reserve ab.
    public float LoginQuietSeconds = 6f;

    public bool SuppressStatusBarSpam = true;   // _StatusCustom0-Sprint-Countdown stumm
    public bool SuppressFlyTextSpam   = true;   // _FlyText-Kampfzahlen stumm

    // Angeln: pro Angelplatz gemerkte Auswurf-Koordinate ("/acc fishhere"). Fuer
    // Stadt-/Hafen-Plaetze, deren Sheet-Koordinate auf trockenem Land liegt, merkt
    // sich der Spieler die echte Stelle, an der er steht. Schluessel = FishingSpot-
    // Zeilen-ID (sprachunabhaengig); Wert = [KarteX, KarteY]. Bleibt ueber Sitzungen
    // erhalten. Siehe FishingService.CaptureHere / GetSpotsInCurrentZone.
    public Dictionary<uint, float[]> FishingSpotOverrides = new();

    // Selbst abgelaufene Spuren ueber Stellen, die das Wegenetz nicht kennt
    // (Steilhaenge, Absaetze - siehe TrailService). Bleiben ueber Sitzungen
    // erhalten, weil eine Luecke im Netz auch nach einem Neuaufbau da ist.
    public List<NavTrail> Trails = new();
}

/// <summary>
/// Eine selbst abgelaufene Verbindung ueber eine Luecke im Wegenetz. vnavmesh
/// berechnet sein Netz mit Recast und kennt daher keine Stelle, die man nur ueber
/// einen Steilhang oder einen Absatz erreicht; eine solche Strecke einmal selbst
/// zu laufen ist die einzige Quelle, die nicht raet. Abgefahren wird sie mit
/// <c>vnavmesh.Path.MoveTo</c>, das eine feste Punktliste ohne jede Wegsuche
/// abarbeitet. Siehe TrailService und docs/game-api.md.
/// </summary>
[Serializable]
public sealed class NavTrail
{
    /// <summary>Gebiet, in dem die Spur gilt (TerritoryType).</summary>
    public ushort Territory;

    /// <summary>Gesprochener Name, z. B. "Verbindung 1".</summary>
    public string Name = string.Empty;

    /// <summary>Aufgezeichnete Punkte in Laufrichtung, je [X, Y, Z]. Als float[]
    /// und nicht als Vector3, damit die Dalamud-Konfiguration sie so verlaesslich
    /// serialisiert wie die Angel-Koordinaten darueber.</summary>
    public List<float[]> Points = new();

    /// <summary>Ob die Spur auch rueckwaerts benutzt werden darf. Nur wahr, wenn
    /// sie beim Aufzeichnen praktisch eben blieb: die Figur laeuft Absaetze
    /// hinunter, aber nicht hinauf, und eine Einbahn-Ueberquerung sperrt den
    /// Spieler auf der anderen Seite ein (2026-08-09 in-game passiert).</summary>
    public bool BothWays;
}
