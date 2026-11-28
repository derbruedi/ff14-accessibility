using System;
using System.Linq;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.Text;

namespace FF14Accessibility.Services;

// [Chat-Puffer] `partial`, damit die Zeichenketten der Chat-Puffer und des
// Einstellungsmenüs in AccessibilityStrings.Chat.cs stehen können: diese Datei ist
// groß und ändert sich in fast jeder Version. Das ist die einzige Änderung an ihr.
public static partial class AccessibilityStrings
{
    // Language is driven by the config-backed Loc provider ("/acc lang"),
    // NOT the OS culture directly. Auto still falls back to the OS culture.
    private static bool IsGerman => Loc.IsGerman;

    /// <summary>
    /// Picks the text for the active announcement language.
    ///
    /// The Russian text is optional on purpose: a string that has not been
    /// translated yet keeps working and simply stays English. That way the
    /// Russian pass can grow one section at a time instead of having to land
    /// as one lump; the untranslated ones are English rather than silent.
    /// </summary>
    internal static string L(string de, string en, string? ru = null)
        => Loc.IsRussian ? ru ?? en : IsGerman ? de : en;

    /// <summary>
    /// Authored character descriptions keep the upstream DE/EN table. Russian
    /// translations match the complete English text in a separate offline catalog.
    /// A new or changed entry keeps its original wording until translated.
    /// </summary>
    internal static string LocText(string de, string en)
        => L(de, en, Loc.IsRussian ? RussianCharacterText.Find(en) : null);

    public static string TitleScreen => L("Titelbildschirm", "Title screen", "Титульный экран");
    public static string MainMenu => L("Hauptmenü", "Main menu", "Главное меню");

    /// <summary>Icon button in a character select row; opens CharaSelectCharaConfigMain (backup of that character's settings).
    /// Wording follows the game's own entry for the same function in the row's context menu
    /// ("Charaktereinstellungen sichern", log 2026-10-10 14:35:57).</summary>
    public static string CharaSelectCharaConfigButton =>
        L("Charaktereinstellungen sichern, Knopf", "Back up character settings, button", "Сохранить настройки персонажа, кнопка");
    /// <summary>Icon button next to "New Character"; opens CharaSelectSystemConfigMain (backup of the system settings).</summary>
    public static string CharaSelectSystemConfigButton =>
        L("Systemkonfiguration sichern, Knopf", "Back up system configuration, button", "Сохранить системные настройки, кнопка");
    public static string Back => L("Zurück", "Back", "Назад");
    public static string NoHelpAvailable => L("Keine Hilfe verfügbar", "No help available", "Справка недоступна");
    public static string HelpForTitle => L(
        "Enter öffnet das Hauptmenü. Strg+F1 sagt diese Hilfe erneut an.",
        "Press Enter to open the main menu. Press Ctrl+F1 to hear this help again.",
        "Enter открывает главное меню. Ctrl+F1 повторит эту справку.");
    public static string HelpForTitleMenu => L(
        "Pfeil hoch und runter zum Wechseln, Enter zum Bestätigen, Escape zurück, Strg+F1 für Hilfe.",
        "Use up and down arrow keys to move, Enter to confirm, Escape to go back, Ctrl+F1 for help.",
        "Стрелки вверх и вниз переключают, Enter подтверждает, Escape возвращает назад, Ctrl+F1 — справка.");

    public static string Confirmed(string item) =>
        L($"Auswahl bestätigt: {item}", $"Confirmed: {item}", $"Выбор подтверждён: {item}");

    public static string MenuPosition(string item, int index, int count) =>
        L($"{item}, {index} von {count}", $"{item}, {index} of {count}", $"{item}, {index} из {count}");

    /// <summary>GrandCompanyExchange (seal quartermaster) row: item name, seal
    /// price, amount already owned. The generic reader announced the bare
    /// "0, 1.060, name" without labels; this makes the columns explicit.</summary>
    public static string GrandCompanyRow(string name, string price, string owned) =>
        L($"{name}, {price} Staatstaler, Besitz {owned}", $"{name}, {price} seals, {owned} owned", $"{name}, {price} печатей, в наличии {owned}");

    /// <summary>Announces the active category tab of a shop/window, e.g. the
    /// GrandCompanyExchange tabs (Waffen/Rüstung/...).</summary>
    public static string CategoryLabel(string name) =>
        L($"Kategorie {name}.", $"Category {name}.", $"Категория {name}.");

    /// <summary>A category button that shows how many items it holds, e.g. the
    /// armoury's "Rumpf" with its 8: "Kategorie Rumpf, 8."</summary>
    public static string CategoryLabelWithCount(string name, string count) =>
        IsGerman ? $"Kategorie {name}, {count}." : $"Category {name}, {count}.";

    /// <summary>ItemSearch: Enter on a category started a market search.</summary>
    public static string MarketSearching(string category) =>
        L($"Suche: {category}.", $"Searching: {category}.", $"Ищу: {category}.");

    /// <summary>ItemSearch: Search button / RunSearch without a category label.</summary>
    public static string MarketSearchStarted =>
        L("Suche gestartet.", "Search started.", "Поиск начат.");

    /// <summary>
    /// Rank tier button in the left column of the seal shop. Those buttons carry
    /// no text at all - the game draws the rank insignia of the ranks they cover
    /// (GCScripShopCategory.Tier 1-3, GrandCompanyRank.Tier; the node counts 4/4/3
    /// match the ranks per tier exactly, dump 2026-08-19). The names come from the
    /// player's own Grand Company rank sheet, so the announcement says what the
    /// insignia show.
    /// </summary>
    public static string GcRankTier(int index, int count, string firstRank, string lastRank)
    {
        var range = firstRank.Length > 0 && lastRank.Length > 0
            ? (L($", {firstRank} bis {lastRank}", $", {firstRank} to {lastRank}", $", с {firstRank} по {lastRank}"))
            : string.Empty;
        return L($"Rangstufe {index} von {count}{range}", $"Rank tier {index} of {count}{range}", $"Ступень ранга {index} из {count}{range}");
    }

    /// <summary>Fallback title for GrandCompanyRank when the window node is empty.</summary>
    public static string GrandCompanyRankTitleFallback =>
        L("Rang der staatlichen Gesellschaft", "Grand company rank", "Звание в государственной компании");

    /// <summary>Opening summary: title, company name, current rank (if marked).</summary>
    public static string GrandCompanyRankSummary(string title, string company, string rank) =>
        string.IsNullOrWhiteSpace(rank)
            ? L($"{title}. {company}.", $"{title}. {company}.", $"{title}. {company}.")
            : L($"{title}. {company}. Dein Rang: {rank}.", $"{title}. {company}. Your rank: {rank}.",
                $"{title}. {company}. Твоё звание: {rank}.");

    /// <summary>Next GC rank above the player's current one.</summary>
    public static string GrandCompanyNextRank(string nextRank) =>
        L($"Naechster Rang: {nextRank}.", $"Next rank: {nextRank}.", $"Следующее звание: {nextRank}.");

    /// <summary>GC rank still needed before hunting-log rank 2 unlocks.</summary>
    public static string GrandCompanyHuntRankNeeds(int huntRank, string gcRank) =>
        L($"Fuer Jagd-Rang {huntRank} brauchst du: {gcRank}.",
          $"For hunting log rank {huntRank} you need: {gcRank}.",
          $"Для ранга охоты {huntRank} нужно: {gcRank}.");

    /// <summary>Player already holds the GC rank that unlocks this hunt log.</summary>
    public static string GrandCompanyHuntRankUnlocked(int huntRank) =>
        L($"Jagd-Rang {huntRank}: Gesellschaftsrang erreicht.",
          $"Hunting log rank {huntRank}: grand company rank met.",
          $"Ранг охоты {huntRank}: звание компании достигнуто.");

    /// <summary>Company tab switch inside GrandCompanyRank.</summary>
    public static string GrandCompanyRankTab(string company, string rank) =>
        string.IsNullOrWhiteSpace(rank)
            ? company
            : L($"{company}. Dein Rang: {rank}.", $"{company}. Your rank: {rank}.",
                $"{company}. Твоё звание: {rank}.");

    /// <summary>Icon-only GC radio when the sheet name is missing.</summary>
    public static string GrandCompanyTabFallback(int oneBased, int total) =>
        L($"Gesellschaft {oneBased} von {total}", $"grand company {oneBased} of {total}",
          $"компания {oneBased} из {total}");

    /// <summary>Appended to a tab/button announcement when it is the active one.</summary>
    public static string SelectedSuffix => L(", ausgewählt", ", selected", ", выбрано");

    // ── Reittier-Verzeichnis (MountNoteBook) ─────────────────────────
    /// <summary>Active view tab of the mount guide (Favorites/Normal/Search).</summary>
    public static string MountViewFavorites => L("Favoriten.", "Favorites.", "Избранное.");
    public static string MountViewNormal    => L("Alle Reittiere.", "All mounts.", "Все маунты.");
    public static string MountViewSearch    => L("Suche.", "Search.", "Поиск.");

    /// <summary>Page tab of the mount guide (1-based).</summary>
    public static string MountPage(int page) =>
        L($"Seite {page}.", $"Page {page}.", $"Страница {page}.");

    /// <summary>Spoken when the focus lands on the mount guide's search box.</summary>
    public static string MountSearchField => L("Reittier suchen, Eingabefeld.", "Mount search, text field.", "Поиск маунта, поле ввода.");

    /// <summary>Spoken when the focus lands on the minion guide's search box.</summary>
    public static string MinionSearchField => L("Begleiter suchen, Eingabefeld.", "Minion search, text field.", "Поиск питомца, поле ввода.");

    // ── Bestienbuch des Bestienbaendigers (XBMMonsterNotebook) ───────
    /// <summary>
    /// A beast tile in the Master's Bestiary grid: name plus its number.
    /// The tile itself carries only the number ("Nr. 1") — without the name,
    /// browsing told the player nothing (dump/log 2026-09-24).
    /// </summary>
    /// <summary>
    /// Bestienbuch-Kachel: Nummer, Name, optional Fundort — wie ein Sehender
    /// die Zeile liest. Beschreibung kommt spaeter beim Verweilen.
    /// </summary>
    public static string XbmPetTile(byte number, string name, string habitat)
    {
        var head = L($"Nr. {number}, {name}", $"No. {number}, {name}", $"№ {number}, {name}");
        if (string.IsNullOrWhiteSpace(habitat))
            return head + ".";
        return L($"{head}, Lebensraum {habitat}.", $"{head}, habitat {habitat}.",
                 $"{head}, место обитания: {habitat}.");
    }

    /// <summary>Beast tile whose sheet row could not be resolved — number only.</summary>
    public static string XbmPetNumberOnly(byte number) =>
        L($"Nr. {number}.", $"no. {number}.", $"№ {number}.");

    // ── Zauberbuch der Blaumagie (AOZNotebook) ───────────────────────
    /// <summary>
    /// A spell tile in the blue magic spellbook grid: name plus its number in
    /// the book. The tile itself carries only the number ("Nr. 14") - without
    /// the name, browsing the grid told the player nothing (log 2026-09-02).
    /// The tick mark says the spell sits in the active set being edited.
    /// </summary>
    public static string AozSpellTile(string name, byte number, bool selected)
    {
        var head = L($"{name}, Nr. {number}", $"{name}, no. {number}", $"{name}, номер {number}");
        if (!selected) return head + ".";
        return L($"{head}, ausgewählt.", $"{head}, selected.", $"{head}, выбрано.");
    }

    /// <summary>Spell tile whose action could not be resolved - position only.</summary>
    public static string AozUnknownSpell(int position) =>
        L($"Zauberfeld {position}.", $"Spell tile {position}.", $"Ячейка заклинания {position}.");

    /// <summary>One of the 24 active-command slots, filled.</summary>
    public static string AozActiveSlot(int slot, string name, byte number) =>
        L($"Platz {slot}, {name}, Nr. {number}.", $"Slot {slot}, {name}, no. {number}.", $"Слот {slot}, {name}, номер {number}.");

    /// <summary>One of the 24 active-command slots, empty.</summary>
    public static string AozActiveSlotEmpty(int slot) =>
        L($"Platz {slot}, leer.", $"Slot {slot}, empty.", $"Слот {slot}, пусто.");

    /// <summary>The focused spell is already learned.</summary>
    public static string AozLearned => L("Erlernt.", "Learned.", "Изучено.");

    /// <summary>The focused spell is not learned yet.</summary>
    public static string AozNotLearned => L("Noch nicht erlernt.", "Not learned yet.", "Ещё не изучено.");

    /// <summary>
    /// Overview spoken when the spellbook opens: which tab, how many spells
    /// learned, how many command slots filled. Both counters are read from the
    /// window's own fields ("1/124", "1/24"), never recomputed.
    /// </summary>
    public static string AozOverview(int tab, int tabCount, string learned, string active)
    {
        var parts = new List<string>();
        parts.Add(L($"Zauberbuch der Blaumagie, Reiter {tab} von {tabCount}.", $"Blue magic spellbook, tab {tab} of {tabCount}.", $"Книга синей магии, вкладка {tab} из {tabCount}."));
        if (!string.IsNullOrWhiteSpace(learned))
            parts.Add(L($"Erlernt {learned.Trim()}.", $"Learned {learned.Trim()}.", $"Изучено {learned.Trim()}."));
        if (!string.IsNullOrWhiteSpace(active))
            parts.Add(L($"Aktive Kommandos {active.Trim()}.", $"Active commands {active.Trim()}.", $"Активные команды {active.Trim()}."));
        return string.Join(" ", parts);
    }

    // ── Umschalt-Zustaende (Checkbox / Radiobutton) ──────────────────
    /// <summary>Checkbox is ticked / unticked.</summary>
    public static string StateOn  => L("an", "on", "вкл");
    public static string StateOff => L("aus", "off", "выкл");
    /// <summary>Radio button is the selected option.</summary>
    public static string RadioSelected => L("ausgewählt", "selected", "выбрано");
    /// <summary>
    /// Radio button is one of the options, but NOT the active one.
    ///
    /// <para>
    /// Existiert, weil das Schweigen hier aktiv in die Irre fuehrt: in der
    /// Spielersuche klangen "Vorname" und "Nachname" beim Durchtabben identisch,
    /// und der User hielt das Anfokussieren fuer das Umschalten (Meldung
    /// 2026-08-24, im Log ohne jedes Auswahl-Ereignis auf dem zweiten Knopf).
    /// Eine Auswahl, die man nicht hoert, ist keine.
    /// </para>
    /// </summary>
    public static string RadioNotSelected => L("nicht ausgewählt", "not selected", "не выбрано");
    /// <summary>Control-type word for a checkbox, so the user knows it is a
    /// toggle they can flip - not just an informational label.</summary>
    public static string SwitchControl => L("Schalter", "switch", "переключатель");

    // ── Jumbo-Glueckskaktor (LotteryWeeklyInput) ─────────────────────
    /// <summary>Close chrome on windows that only show the WindowA_Button icon.</summary>
    public static string CloseControl => L("Schließen", "Close", "Закрыть");

    /// <summary>Digit key on the Jumbo Cactpot pad, with the slot that will receive it.</summary>
    public static string LotteryWeeklyDigit(string digit, int slot) =>
        L($"Ziffer {digit}, Stelle {slot}", $"Digit {digit}, position {slot}", $"Цифра {digit}, позиция {slot}");

    /// <summary>Digit key when no slot radio is marked selected.</summary>
    public static string LotteryWeeklyDigitOnly(string digit) =>
        L($"Ziffer {digit}", $"Digit {digit}", $"Цифра {digit}");

    /// <summary>One of the four ticket digit slots.</summary>
    public static string LotteryWeeklySlot(int slot, string digit, bool selected)
    {
        var state = selected ? RadioSelected : RadioNotSelected;
        return L($"Stelle {slot}, {digit}, {state}", $"Position {slot}, {digit}, {state}",
            $"Позиция {slot}, {digit}, {state}");
    }

    /// <summary>Empty digit on a slot that has not been filled yet.</summary>
    public static string LotteryWeeklyEmptyDigit => L("leer", "empty", "пусто");

    /// <summary>Buy button enriched with the number currently on the four slots.</summary>
    public static string LotteryWeeklyBuy(string buyLabel, string number) =>
        L($"{buyLabel}, Nummer {number}", $"{buyLabel}, number {number}", $"{buyLabel}, номер {number}");

    // ── Mini-Glueckskaktor (LotteryDaily) ────────────────────────────
    /// <summary>Fallback when title nodes are not ready yet on open.</summary>
    public static string LotteryDailyFallbackTitle =>
        L("Mini-Glückskaktor.", "Mini Cactpot.", "Мини-кактпот.");

    public static string LotteryDailyRevealCount(int count) =>
        L($"Noch {count} Felder aufdecken.", $"Uncover {count} more cells.",
            $"Открой клетки: осталось {count}.");

    /// <summary>Covered board cell (row/col 1-based).</summary>
    public static string LotteryDailyCellCovered(int row, int col) =>
        L($"Feld Zeile {row}, Spalte {col}, verdeckt", $"Cell row {row}, column {col}, covered",
            $"Клетка: строка {row}, столбец {col}, закрыта");

    /// <summary>Revealed board cell with its digit.</summary>
    public static string LotteryDailyCell(int row, int col, string digit) =>
        L($"Feld Zeile {row}, Spalte {col}, {digit}", $"Cell row {row}, column {col}, {digit}",
            $"Клетка: строка {row}, столбец {col}, {digit}");

    public static string LotteryDailyRow(int n) =>
        L($"Zeile {n}", $"Row {n}", $"Строка {n}");

    public static string LotteryDailyColumn(int n) =>
        L($"Spalte {n}", $"Column {n}", $"Столбец {n}");

    /// <summary>Major diagonal (top-left to bottom-right) — LaneSelector.MajorDiagonal.</summary>
    public static string LotteryDailyMajorDiagonal =>
        L("Diagonale links oben nach rechts unten", "Diagonal top-left to bottom-right",
            "Диагональ слева сверху направо вниз");

    /// <summary>Minor diagonal (top-right to bottom-left) — LaneSelector.MinorDiagonal.</summary>
    public static string LotteryDailyMinorDiagonal =>
        L("Diagonale rechts oben nach links unten", "Diagonal top-right to bottom-left",
            "Диагональ справа сверху налево вниз");

    public static string LotteryDailyLane(string lane, string digits, string state) =>
        $"{lane}, {digits}, {state}";

    public static string LotteryDailyLaneWithSum(string lane, string digits, int sum, string state) =>
        L($"{lane}, {digits}, Summe {sum}, {state}", $"{lane}, {digits}, sum {sum}, {state}",
            $"{lane}, {digits}, сумма {sum}, {state}");

    public static string LotteryDailyLaneWithPayout(
        string lane, string digits, int sum, string mgp, string state) =>
        L($"{lane}, {digits}, Summe {sum}, {mgp} MGP, {state}", $"{lane}, {digits}, sum {sum}, {mgp} MGP, {state}",
            $"{lane}, {digits}, сумма {sum}, {mgp} МГП, {state}");

    /// <summary>
    /// A switch that has NO name of its own - neither text nor tooltip - named by
    /// the heading of its row plus where it sits in that row.
    ///
    /// <para>
    /// WARUM DIE POSITION UND NICHT DER NAME: Die vier Sprach-Ankreuzfelder der
    /// Spielersuche tragen nur ein Buchstabenbild. Aus welchem Bild welche Sprache
    /// wird, sagt keine nachschlagbare Quelle - die Reihenfolge waere geraten, und
    /// eine geratene Sprache ist schlimmer als eine ehrliche Nummer, weil der
    /// Spieler danach den falschen Schalter umlegt. "Sprache, 3 von 4" ist
    /// gemessen: die Ueberschrift steht links in derselben Zeile, die Position
    /// ergibt sich aus den Bildschirmkoordinaten.
    /// </para>
    /// </summary>
    public static string GroupMemberPosition(string group, int index, int count) =>
        L($"{group}, {index} von {count}", $"{group}, {index} of {count}", $"{group}, {index} из {count}");
    /// <summary>Control is greyed out / not currently changeable (NodeFlags.Enabled
    /// cleared) - e.g. a sub-toggle while its master switch is off.</summary>
    public static string StateDisabled => L("ausgegraut", "greyed out", "недоступно");

    // ── Einstellungen der Inhaltssuche (ContentsFinderSetting) ───────
    /// <summary>The four language boxes of the duty-finder settings. Named by
    /// their position, which is the order the game's own configuration lists
    /// them in (ContentsFinderUseLangTypeJA / EN / DE / FR).</summary>
    public static string DutyLanguageJapanese => L("Japanisch", "Japanese", "японский");
    public static string DutyLanguageEnglish  => L("Englisch", "English", "английский");
    public static string DutyLanguageGerman   => L("Deutsch", "German", "немецкий");
    public static string DutyLanguageFrench   => L("Französisch", "French", "французский");

    /// <summary>Heading of the language row, so a box is not heard as a loose
    /// switch ("Sprache Deutsch, Schalter, an").</summary>
    public static string DutyLanguageGroup => L("Sprache", "Language", "язык");

    /// <summary>LookingForGroupCondition — loot rules dropdown (dump 2026-09-24).</summary>
    public static string LfgLootRulesLabel => L("Beuteregeln", "Loot rules", "Правила добычи");
    /// <summary>LookingForGroupCondition — completion filter dropdown.</summary>
    public static string LfgCompletionLabel =>
        L("Abgeschlossene Inhalte", "Completed content", "Пройденные задания");
    public static string LfgCommentLabel => L("Kommentar", "Comment", "Комментарий");
    public static string LfgPasswordLabel => L("Passwort", "Password", "Пароль");
    public static string LfgItemLevelLabel =>
        L("Gegenstandsstufe", "Item level", "Уровень предмета");
    public static string LfgRoleSlot => L("Rollenplatz", "Role slot", "Роль");

    /// <summary>The window's own help text for the option under the focus,
    /// spoken on its own after a short dwell - prefixed so the user knows what
    /// is being read.</summary>
    public static string SettingHelp(string help) =>
        L($"Erklärung: {help}", $"Explanation: {help}", $"Пояснение: {help}");

    // ── Sprachumschaltung (/acc lang) ────────────────────────────────
    public static string LanguageGerman  => L("Deutsch", "German", "немецкий");
    public static string LanguageEnglish => L("Englisch", "English", "английский");
    /// <summary>Name der Sprache fuer die Bestaetigung von "/acc lang ru".</summary>
    public static string LanguageRussian => L("Russisch", "Russian", "русский");

    public static string LanguageSet(string language) =>
        L($"Sprache auf {language} umgestellt.", $"Language set to {language}.", $"Язык переключён на {language}.");

    public static string LanguageAuto(string language) =>
        L($"Sprache folgt jetzt Windows: {language}.", $"Language now follows Windows: {language}.", $"Язык теперь как в Windows: {language}.");

    public static string LanguageUsage =>
        L("Sprache wählen mit: /acc lang de, /acc lang en oder /acc lang auto.", "Choose a language with: /acc lang de, /acc lang en or /acc lang auto.", "Выбрать язык: /acc lang ru, /acc lang en или /acc lang auto.");

    public static string UnknownCommand =>
        L("Unbekannter Befehl. Tippe /acc help für Hilfe.", "Unknown command. Type /acc help for help.", "Неизвестная команда. Набери /acc help для справки.");

    // ── Keybind-Dump (/acc keys) ─────────────────────────────────────
    /// <summary>
    /// Short conflict notice for the automatic dump at login. The full sentence
    /// below is for the explicit "/acc keys" call - at login it arrived in the
    /// middle of the HUD build-up and was cut off anyway (user 2026-08-06).
    /// Only the conflict count is actionable there: a plugin key is dead.
    /// </summary>
    public static string KeybindConflictsShort(int conflictCount) =>
        L(conflictCount == 1 ? "1 Tastenkonflikt." : $"{conflictCount} Tastenkonflikte.",
          conflictCount == 1 ? "1 key conflict." : $"{conflictCount} key conflicts.",
          conflictCount == 1 ? "1 конфликт клавиш." : $"{conflictCount} конфликтов клавиш.");

    public static string KeybindDumpSaved(int boundCount, int conflictCount) =>
        L($"Tastenbelegung gespeichert: {boundCount} Aktionen mit Taste, {conflictCount} Konflikte mit Plugin-Tasten. Datei auf dem Desktop, Details im Log.", $"Keybinds saved: {boundCount} bound actions, {conflictCount} conflicts with plugin keys. File on desktop, details in log.", $"Назначения клавиш сохранены: {boundCount} действий с клавишей, {conflictCount} конфликтов с клавишами плагина. Файл на рабочем столе, подробности в логе.");

    public static string KeybindDumpFailed =>
        L("Tastenbelegung konnte nicht gelesen werden. Details im Log.", "Could not read keybinds. See log for details.", "Не удалось прочитать назначения клавиш. Подробности в логе.");

    // ── Diagnose (/acc diag) ─────────────────────────────────────────
    // Report path for a blind player: no navigating to an install folder, the
    // file lands on the desktop and can be attached to a message as it is.
    public static string DiagnoseRunning =>
        L("Diagnose läuft, einen Moment.", "Diagnostics running, one moment.", "Собираю диагностику, секунду.");

    public static string DiagnoseSaved(string className, string path, int entries) =>
        L($"Diagnose gespeichert. Beruf {className}, Einträge {entries}. Datei: {path}",
          $"Diagnostics saved. Job {className}, entries {entries}. File: {path}",
          $"Диагностика сохранена. Класс {className}, записей {entries}. Файл: {path}");

    public static string DiagnoseFailed =>
        L("Diagnose konnte nicht geschrieben werden.", "Could not write the diagnostics file.", "Не удалось записать файл диагностики.");

    // ── ConfigSystem ─────────────────────────────────────────────────
    public static string ConfigSystem =>
        L("Systemeinstellungen", "System Configuration", "Системные настройки");

    /// <summary>Opening sentence of the system configuration: window name plus
    /// the page it opened on (with its option count).</summary>
    public static string ConfigSystemOpened(string page) =>
        IsGerman ? $"Systemeinstellungen. {page}." : $"System Configuration. {page}.";

    public static string ConfigSystemSaved =>
        L("Einstellungen gespeichert", "Settings saved", "Настройки сохранены");

    public static string ConfigSystemDiscarded =>
        L("Änderungen verworfen", "Changes discarded", "Изменения отменены");

    public static string HelpForConfigSystem => L("Pfeile hoch und runter wechseln Option. Links und rechts ändern Wert oder Tab. Enter speichert, Escape verwirft, Strg+F1 für Hilfe.", "Up and down arrows move between options. Left and right change value or tab. Enter saves, Escape discards, Ctrl+F1 for help.", "Стрелки вверх и вниз переключают пункт. Влево и вправо меняют значение или вкладку. Enter сохраняет, Escape отменяет, Ctrl+F1 — справка.") + " " + SystemVolumeEditHint;

    public static string CheckboxOn  => L("an", "on", "вкл");
    public static string CheckboxOff => L("aus", "off", "выкл");

    public static string OptionPosition(string label, string value, int index, int count) =>
        L($"{label}, {value}, {index} von {count}", $"{label}, {value}, {index} of {count}", $"{label}, {value}, {index} из {count}");

    public static string TabPosition(string label, int index, int count) =>
        L($"{label}, Tab {index} von {count}", $"{label}, tab {index} of {count}", $"{label}, вкладка {index} из {count}");

    // ── Triple Triad (Kartenspiel) ───────────────────────────────────
    // Fields read directly from AddonTripleTriad (Board/BlueDeck/RedDeck,
    // ilspycmd-verified). Numbers are pre-formatted by the service (1-9, 10 -> "A")
    // so the digit/A convention stays language-independent.
    public static string CardGameTitle => L("Kartenspiel", "Card game", "Карточная игра");

    /// <summary>The four edge numbers of a card, in a fixed clockwise-from-top order.</summary>
    public static string CardSides(string up, string right, string down, string left) =>
        L($"oben {up}, rechts {right}, unten {down}, links {left}", $"top {up}, right {right}, bottom {down}, left {left}", $"сверху {up}, справа {right}, снизу {down}, слева {left}");

    /// <summary>Owner of a card that sits on the board or in a hand.</summary>
    public static string CardOwnerYours => L("deine", "yours", "твоя");
    public static string CardOwnerEnemy => L("gegnerische", "enemy", "вражеская");

    /// <summary>One board cell (1-based), either empty or holding a card.</summary>
    public static string BoardCellEmpty(int cell) =>
        L($"Feld {cell}: leer", $"Cell {cell}: empty", $"Поле {cell}: пусто");

    public static string BoardCellCard(int cell, string owner, string sides) =>
        L($"Feld {cell}: {owner}, {sides}", $"Cell {cell}: {owner}, {sides}", $"Поле {cell}: {owner}, {sides}");

    /// <summary>One hand card (1-based).</summary>
    public static string HandCard(int index, string sides) =>
        L($"Karte {index}: {sides}", $"Card {index}: {sides}", $"Карта {index}: {sides}");

    /// <summary>Focus announcement for a single card (board cell or hand card).</summary>
    public static string FocusBoardCell(int cell, string content) =>
        L($"Feld {cell}, {content}", $"Cell {cell}, {content}", $"Поле {cell}, {content}");

    public static string FocusHandCard(int index, int count, string sides) =>
        L($"Handkarte {index} von {count}, {sides}", $"Hand card {index} of {count}, {sides}", $"Карта в руке {index} из {count}, {sides}");

    public static string CardGameNotOpen =>
        L("Kartenspiel ist nicht offen.", "Card game is not open.", "Карточная игра не открыта.");

    public static string BoardIntro(int yours, int enemy) =>
        L($"Brett. Deine Karten {yours}, gegnerische {enemy}.", $"Board. Your cards {yours}, enemy {enemy}.", $"Доска. Твои карты {yours}, вражеские {enemy}.");

    public static string HandIntro(int count) =>
        L($"Deine Hand, {count} Karten.", $"Your hand, {count} cards.", $"Твоя рука, {count} карт.");

    public static string HandEmpty =>
        L("Keine Handkarten mehr.", "No hand cards left.", "Карт на руке больше нет.");

    // HYPOTHESE (in-game zu verifizieren): TurnState NormalMove/MaskedMove = du bist
    // am Zug, Waiting = Gegner/warten. Der Rohwert wird zusaetzlich geloggt.
    public static string YourTurn => L("Du bist am Zug.", "Your turn.", "Твой ход.");
    public static string WaitingTurn => L("Warten.", "Waiting.", "Ждём.");

    // ── Fenster-Ansage (F2 / /acc win) ───────────────────────────────
    public static string ActiveWindow(string name, int visibleCount) =>
        L($"Aktives Fenster: {name}. {visibleCount} Fenster sichtbar, Liste im Log.", $"Active window: {name}. {visibleCount} windows visible, list written to log.", $"Активное окно: {name}. Видимых окон: {visibleCount}, список в логе.");

    public static string NoWindowFocused(int visibleCount) =>
        L($"Kein Fenster fokussiert. {visibleCount} Fenster sichtbar, Liste im Log.", $"No window focused. {visibleCount} windows visible, list written to log.", $"Окно не в фокусе. Видимых окон: {visibleCount}, список в логе.");

    public static string UiManagerUnavailable =>
        L("Fenster-Liste nicht verfügbar.", "Window list not available.", "Список окон недоступен.");

    public static string DumpSaved(int addonCount, int nodeCount) =>
        L($"UI Dump auf Desktop gespeichert. {addonCount} Fenster, {nodeCount} Nodes.", $"UI dump saved to desktop. {addonCount} windows, {nodeCount} nodes.", $"Дамп интерфейса сохранён на рабочий стол. Окон: {addonCount}, узлов: {nodeCount}.");

    public static string AddonNotOpen(string names) =>
        L($"Addon {names} nicht offen.", $"Addon {names} not open.", $"Аддон {names} не открыт.");

    // ── Ok-Taste (Enter in Lobby/Charaktererstellung) ────────────────
    public static string OkPressed  => L("Ok", "Ok", "Ок");
    public static string NoOkButton => L("Kein Ok-Knopf gefunden.", "No Ok button found.", "Кнопка Ок не найдена.");

    // ── Charaktererstellung: Volk & Geschlecht ───────────────────────
    public static string GenderMale   => L("männlich", "male", "мужской");
    public static string GenderFemale => L("weiblich", "female", "женский");

    // ── SelectYesno ──────────────────────────────────────────────────
    /// <summary>Fallback button labels, used only when the dialog's own button
    /// nodes carry no text - normally the labels are READ from the game.</summary>
    public static string YesWord => L("Ja", "Yes", "Да");
    public static string NoWord  => L("Nein", "No", "Нет");
    public static string DialogButtons(string confirm, string cancel) =>
        L($"{confirm} oder {cancel}? Num4/6 wechseln, Num0 oder Enter bestätigt, Escape bricht ab.", $"{confirm} or {cancel}? Num4/6 changes the selection, Num0 or Enter confirms, Escape cancels.", $"{confirm} или {cancel}? Num4 и Num6 выбирают кнопку, Num0 или Enter нажимает выбранную кнопку, Escape отменяет.");

    public static string DialogHoldButtons(string confirm, string cancel) =>
        L($"{confirm} oder {cancel}? Num4/6 wechseln. Num0 oder Enter gedrückt halten. Escape bricht ab.",
            $"{confirm} or {cancel}? Num4/6 changes the selection. Hold Num0 or Enter. Escape cancels.",
            $"{confirm} или {cancel}? Num4 и Num6 выбирают кнопку. Удерживайте Num0 или Enter. Escape отменяет.");

    // ── Navigation: Himmelsrichtungen, relative Richtung, Distanz ─────
    // Sprachabhängige Kompass-Wörter (0 = Norden .. 7 = Nordwesten). Property,
    // KEIN static readonly Array: "/acc lang" schaltet zur Laufzeit um, ein
    // eingefrorenes Array würde die alte Sprache behalten.
    private static readonly string[] CompassDe =
        { "Norden", "Nordosten", "Osten", "Südosten", "Süden", "Südwesten", "Westen", "Nordwesten" };
    private static readonly string[] CompassEn =
        { "North", "Northeast", "East", "Southeast", "South", "Southwest", "West", "Northwest" };

    private static readonly string[] CompassRu =
        { "Север", "Северо-восток", "Восток", "Юго-восток", "Юг", "Юго-запад", "Запад", "Северо-запад" };

    public static string[] CompassWords => Loc.IsRussian ? CompassRu : IsGerman ? CompassDe : CompassEn;

    // Adjective/adverb compass forms for "&lt;distance&gt; meters &lt;dir&gt;"
    // spot lines (0 = North .. 7 = Northwest).
    private static readonly string[] CompassAdjDe =
        { "nördlich", "nordöstlich", "östlich", "südöstlich", "südlich", "südwestlich", "westlich", "nordwestlich" };
    private static readonly string[] CompassAdjEn =
        { "north", "northeast", "east", "southeast", "south", "southwest", "west", "northwest" };
    private static readonly string[] CompassAdjRu =
        { "севернее", "северо-восточнее", "восточнее", "юго-восточнее", "южнее", "юго-западнее", "западнее", "северо-западнее" };

    public static string[] CompassAdjectives => Loc.IsRussian ? CompassAdjRu : IsGerman ? CompassAdjDe : CompassAdjEn;

    /// <summary>A spot list line: name, level, optional status (gathering),
    /// distance and compass bearing (shared by fishing and gathering).</summary>
    public static string SpotListLine(string name, int level, float distance, string compass, string? status = null) =>
        status == null
            ? (L($"{name}, Stufe {level}, {distance:F0} Meter {compass}", $"{name}, level {level}, {distance:F0} meters {compass}", $"{name}, уровень {level}, {distance:F0} метров {compass}"))
            : (L($"{name}, Stufe {level}, {status}, {distance:F0} Meter {compass}", $"{name}, level {level}, {status}, {distance:F0} meters {compass}", $"{name}, уровень {level}, {status}, {distance:F0} метров {compass}"));
    /// <summary>
    /// Relative-to-heading direction word for a signed angle in degrees
    /// (negative = left, 0 = ahead).
    ///
    /// <para>
    /// NICHT MEHR DIE GESPROCHENE RICHTUNG. Seit 2026-08-23 sagt der Mod
    /// Himmelsrichtungen (<c>RouteService.CompassAdjective</c>) - die haengen
    /// nicht an der Blickrichtung und koennen darum nicht auf die falsche Seite
    /// zeigen, woran diese hier jahrelang krankte. Was hier noch haengt, ist die
    /// Debug-Sonde <c>[NavDirProbe]</c>, die damit die Seite des PEIL-TONS misst;
    /// der bleibt relativ. Bleibt ausserdem als Rueckweg, falls sich der Kompass
    /// im Spiel als der schlechtere Weg erweist.
    /// </para>
    /// </summary>
    public static string RelativeDirection(double relativeAngle) => relativeAngle switch
    {
        < -135 => L("hinter links", "behind to the left", "сзади слева"),
        < -45  => L("links", "left", "слева"),
        < -15  => L("leicht links", "slightly left", "чуть слева"),
        <= 15  => L("geradeaus", "straight ahead", "прямо"),
        <= 45  => L("leicht rechts", "slightly right", "чуть справа"),
        <= 135 => L("rechts", "right", "справа"),
        _      => L("hinter rechts", "behind to the right", "сзади справа"),
    };

    /// <summary>Spoken distance: very close as a phrase, otherwise metres, then
    /// kilometres. Mirrors the mod's metre convention (not in-game yalms).</summary>
    public static string FormatDistance(float distance) =>
        distance < 2f    ? (L("direkt neben dir", "right next to you", "прямо рядом с тобой")) :
        distance < 100f  ? (L($"{distance:F0} Meter", $"{distance:F0} meters", $"{distance:F0} метров")) :
                           (L($"{distance / 1000:F1} Kilometer", $"{distance / 1000:F1} kilometers", $"{distance / 1000:F1} километров"));

    // ── Objekt-Browser: Kategorie-Labels & -Ansagen (NavigationService) ─
    /// <summary>The spoken name of an object-browser category in the active
    /// language. Identity is the NavCategory key; this is display only.</summary>
    internal static string CategoryLabel(NavCategory cat) => cat switch
    {
        NavCategory.All              => L("Alles", "Everything", "Всё"),
        NavCategory.Npcs             => L("NPCs", "NPCs", "НПС"),
        NavCategory.Merchants        => L("Händler", "Merchants", "торговец"),
        NavCategory.Enemies          => L("Gegner", "Enemies", "Противник"),
        NavCategory.Allies           => L("Verbündete", "Allies", "Союзники"),
        NavCategory.Players          => L("Spieler", "Players", "Игрок"),
        NavCategory.Objects          => L("Objekte", "Objects", "Объекты"),
        // NICHT "Dungeons": die Kategorie haelt auch Prüfungs-, Raid- und
        // PvP-Türen, und die Ansage nennt Inhalt und Art ohnehin. Das deutsche Wort
        // ist das des SPIELS, keine nach Gefühl gewählte Übersetzung - der Client
        // nennt die Inhaltssuche "Inhaltssuche", den Zufallsinhalt "Zufallsinhalt",
        // und "There are no duties available" heisst dort "Keine Inhalte vorhanden"
        // (Addon 2500/2509, in beiden Sprachen gedumpt). Ein Duty ist also ein
        // "Inhalt", und der Spieler hört das Wort im Spiel bereits.
        NavCategory.Duties           => L("Inhalte", "Duties", "Инстансы"),
        NavCategory.QuestNpcs        => L("Quest-NPCs", "Quest NPCs", "НПС по заданиям"),
        NavCategory.QuestObjects     => L("Quest-Objekte", "Quest objects", "Объекты по заданиям"),
        NavCategory.QuestEnemies     => L("Quest-Gegner", "Quest enemies", "Противники по заданиям"),
        NavCategory.GatheringNodes   => L("Sammelpunkte", "Gathering nodes", "Точки сбора"),
        NavCategory.Fates            => "FATEs",
        NavCategory.EventAreas       => L("Events", "Events", "События"),
        NavCategory.HuntingTargets   => L("Jagdziele", "Hunting targets", "Цели охоты"),
        // "Jagdziele der Gesellschaft" statt "Jagdtagebuch der Staatlichen
        // Gesellschaft": die Beschriftung wird bei jedem Blättern gesprochen,
        // und sie steht direkt hinter "Jagdziele" - das Wort, das die beiden
        // unterscheidet, gehört nach vorn und der Rest muss kurz bleiben.
        NavCategory.GrandCompanyHunt => L("Jagdziele der Gesellschaft", "Grand company targets", "Цели охоты гранд-компании"),
        NavCategory.BlueMagic        => L("Blaumagie", "Blue magic", "Синяя магия"),
        NavCategory.Beastmaster      => L("Bestien", "Beasts", "Звери"),
        NavCategory.FishingSpots     => L("Angelplätze", "Fishing spots", "Рыбные места"),
        // Bewusst NICHT "Dungeons", obwohl der Wunsch so formuliert war: die Liste
        // haelt auch Prüfungen und Raids. Und bewusst nicht noch einmal "Inhalte" -
        // die Kategorie darüber heisst so und zeigt nur die Türen in der Nähe; das
        // Wort "alle" ist genau der Unterschied zwischen beiden.
        NavCategory.WorldDuties      => L("Alle Inhalte", "All duties", "Все инстансы"),
        NavCategory.Aetherytes       => L("Ätheryten", "Aetherytes", "Эфириты"),
        NavCategory.AetherCurrents   => L("Windäther", "Aether currents", "Эфирные течения"),
        NavCategory.QuestGoals       => L("Quest-Ziele", "Quest goals", "Цели заданий"),
        NavCategory.AcceptableQuests => L("Annehmbare Quests", "Available quests", "Доступные задания"),
        NavCategory.Levequests       => L("Freibriefe", "Levequests", "Ливквесты"),
        NavCategory.Waypoints        => L("Wegpunkte", "Waypoints", "Точки пути"),
        // Das Wort des Users (2026-08-29). Es steht bewusst neben "Inhalte" und
        // "Alle Inhalte", ohne sich mit ihnen zu schneiden: jene beiden führen zu
        // einer TÜR, diese führt DURCH das, was hinter ihr liegt.
        NavCategory.DungeonRoute     => L("Dungeon", "Dungeon", "подземелье"),
        _                            => cat.ToString(),
    };

    /// <summary>What a merchant deals in, spoken in place of the generic "NPC"
    /// while browsing the merchant category.</summary>
    internal static string ShopKindWord(ShopKind kind) => kind switch
    {
        ShopKind.GilShop  => L("Laden", "shop", "магазин"),
        ShopKind.Exchange => L("Tausch", "exchange", "обмен"),
        _                 => L("Händler", "merchant", "торговец"),
    };

    /// <summary>
    /// Was hinter einer Tür liegt, gesprochen an der Stelle des generischen
    /// "Objekt", während der Spieler die Kategorie Inhalte durchblättert. User:
    /// *"right now they are just called entrance instead of having more useful
    /// names like the name of the dungeon."* Deshalb trägt das hier den NAMEN und
    /// die Stufe, nicht nur ein Kategoriewort.
    ///
    /// Der Objektname wird unmittelbar davor gesprochen, das Ergebnis liest sich
    /// also als *"Eingang, Dungeon: Das Tam-Tara-Grab, Stufe 16, 12 Meter, Norden."*
    ///
    /// NAME UND STUFE GEHÖREN DEM SPIEL - aus ContentFinderCondition, in der
    /// Client-Sprache; der Mod übersetzt und erfindet hier nichts. Nur das
    /// Kategoriewort im Singular ist mod-eigen, und es ist der Singular dessen, was
    /// der deutsche Client selbst für diese Inhaltsart schreibt (ContentType, in
    /// beiden Sprachen gedumpt: 2 'Dungeons', 4 'Prüfungen', 5 'Raids', 6 'PvP').
    /// Jede andere Art behält das Wort des Spiels wörtlich, statt verworfen oder
    /// geraten zu werden.
    /// </summary>
    internal static string DutyEntrance(string dutyName, uint contentType, ushort level, string gameTypeName)
    {
        var category = contentType switch
        {
            2 => L("Dungeon", "dungeon", "подземелье"),
            4 => L("Prüfung", "trial", "испытание"),
            5 => L("Raid", "raid", "рейд"),
            6 => "PvP",
            _ => gameTypeName,
        };

        // Ein Inhalt ohne Stufenanforderung sagt nichts über eine Stufe, statt
        // "Stufe 0" zu sagen.
        var withLevel = level > 0
            ? (L($"{dutyName}, Stufe {level}", $"{dutyName}, level {level}", $"{dutyName}, уровень {level}"))
            : dutyName;

        return category.Length > 0 ? $"{category}: {withLevel}" : withLevel;
    }

    /// <summary>Gesagt, wenn der kurze Instanz-Satz an die Stelle der Weltliste tritt.
    /// Der Name ist die erste Kategorie dieses Satzes, ausgeliefert Quest-Ziele.</summary>
    public static string CategorySetInstance(string label) =>
        L($"Instanz. {label}.", $"Instance. {label}.", $"Инстанс. {label}.");

    /// <summary>Gesagt, wenn die Weltliste nach einer Instanz wieder gilt.</summary>
    public static string CategorySetWorld(string label) =>
        L($"Welt. {label}.", $"World. {label}.", $"Мир. {label}.");

    // The word "Kategorie"/"Category" is deliberately NOT spoken in front of the
    // name (user 2026-08-04): the player just pressed the category key, so the
    // context is already clear - only the name carries information. The chat
    // history has always announced its categories this way; the object browser
    // now matches it.
    public static string CategoryQuestCount(string label, int here, int away) =>
        away > 0
            ? (L($"{label}: {here} im Gebiet, {away} in anderen Gebieten.", $"{label}: {here} in this area, {away} in other areas.", $"{label}: {here} в этой местности, {away} в других местностях."))
            : (L($"{label}: {here} im Gebiet.", $"{label}: {here} in this area.", $"{label}: {here} в этой местности."));

    public static string CategoryWaypointCount(int count, int exits) =>
        exits > 0
            ? (L($"Wegpunkte: {count} im Gebiet, davon {exits} Übergänge.", $"Waypoints: {count} in this area, {exits} of them exits.", $"Точки пути: {count} в этой местности, из них {exits} переходов."))
            : (L($"Wegpunkte: {count} im Gebiet.", $"Waypoints: {count} in this area.", $"Точки пути: {count} в этой местности."));

    public static string CategoryAetheryteCount(int count) =>
        L($"Ätheryten: {count} im Gebiet.", $"Aetherytes: {count} in this area.", $"Эфириты: {count} в этой местности.");

    // ── FATEs: aktive Welt-Ereignisse der Zone ──
    public static string CategoryFateCount(int active, int preparing) =>
        preparing > 0
            ? (L($"FATEs: {active} aktiv, {preparing} starten gleich.", $"FATEs: {active} active, {preparing} starting soon.", $"Фейты: {active} активно, {preparing} скоро начнутся."))
            : (L($"FATEs: {active} aktiv.", $"FATEs: {active} active.", $"Фейты: {active} активно."));

    /// <summary>One FATE line: name, level, then either the completion percent or,
    /// for a not-yet-started FATE, a "starting soon" note.</summary>
    public static string FateEntry(string name, int level, byte progress, bool preparing) =>
        L($"{name}, Stufe {level}, {(preparing ? "startet gleich" : $"{progress} Prozent")}",
          $"{name}, level {level}, {(preparing ? "starting soon" : $"{progress} percent")}",
          $"{name}, уровень {level}, {(preparing ? "вот-вот начнётся" : $"{progress} процентов")}");

    public static string NoFatesInZone =>
        L("Keine FATEs in diesem Gebiet.", "No FATEs in this area.", "В этой местности нет фейтов.");

    // ── Events: gerade laufende Festivals, ein Startort je Gebiet ──
    public static string CategoryTimedEventCount(int total, int here) =>
        here > 0
            ? (L($"Events: {total}, {here} hier.", $"Events: {total}, {here} here.", $"События: {total}, здесь {here}."))
            : (L($"Events: {total}, keines hier.", $"Events: {total}, none here.", $"События: {total}, здесь ни одного."));

    /// <summary>One timed-event line: event name and zone.</summary>
    public static string TimedEventEntry(string eventName, string zone) =>
        $"{eventName}, {zone}";

    public static string TimedEventYokaiName => "Yo-kai";

    /// <summary>Spoken after a Yo-kai zone line — what to do there.</summary>
    public static string TimedEventYokaiHint =>
        L("FATEs dort mit der Yo-kai-Uhr machen.", "Do FATEs there with the Yo-kai Watch on.", "Делай там фейты с включёнными часами Йо-кай.");

    /// <summary>Spoken after a collab Event-FATE spawn line.</summary>
    public static string TimedEventFateHint =>
        L("Mach dort das Event-FATE, wenn es erscheint.", "Do the event FATE there when it appears.",
          "Сделай там событийный ФЕЙТ, когда он появится.");

    public static string NoTimedEvents =>
        L("Keine zeitlichen Events.", "No timed events.", "Временных событий нет.");

    // ── Stolperville (Fall Guys, territory 1165). Names are PlaceName 4470–4475. ──

    /// <summary>Spoken once when the player enters a Blunderville area.</summary>
    internal static string BlundervilleEntered(BlundervillePlace place) => place switch
    {
        BlundervillePlace.Lobby => L(
            "Lobbyville. Wenn die Strecke beginnt, sage ich, wohin.",
            "Lobbyville. When the course starts, I will say which way.",
            "Лоббивиль. Когда трасса начнётся, скажу, куда идти."),
        BlundervillePlace.Parcours => L(
            "Manderville-Parcours. Der Ton zeigt den nächsten Abschnitt nach Norden. Unterwegs Windstöße, Schwünge und bewegliche Brücken.",
            "Gentlebean's Fever. The tone points at the next stretch north. Along the way: gusts, swings, and moving bridges.",
            "Паркур Мандевиля. Тон показывает следующий участок на север. По пути порывы ветра, махи и подвижные мосты."),
        BlundervillePlace.Race => L(
            "Manderville-Rennen. Der Ton zeigt den nächsten Abschnitt nach Norden. Unterwegs rollende Stangen und Pendel.",
            "Manderville-can Parade. The tone points at the next stretch north. Along the way: rolling bars and pendulums.",
            "Гонка Мандевиля. Тон показывает следующий участок на север. По пути катящиеся жерди и маятники."),
        BlundervillePlace.Whirl => L(
            "Manderville-Wirbel. Bleib in der Mitte. Der Ton zeigt zur Mitte. Der Wind schiebt nach außen.",
            "The Gold Swiveller. Stay in the middle. The tone points at the middle. The wind pushes outward.",
            "Вихрь Мандевиля. Держись середины. Тон показывает на середину. Ветер сдувает наружу."),
        BlundervillePlace.Siege => L(
            "Manderville-Burgwacht. Hol den Kristall in der Mitte und trag ihn zum passenden Feld. Die Farbe steht nicht in der Karte.",
            "Saucery Siege. Pick up the crystal in the middle and carry it to the matching field. The color is not in the map data.",
            "Осада Мандевиля. Возьми кристалл в середине и отнеси на подходящее поле. Цвета в карте нет."),
        BlundervillePlace.Peak => L(
            "Manderville-Spitze. Der Ton zeigt bergauf zur Krone. Unterwegs Wippen und rollende Kugeln.",
            "Manderville Mountain. The tone points uphill to the crown. Along the way: seesaws and rolling balls.",
            "Вершина Мандевиля. Тон ведёт вверх к короне. По пути качели и катящиеся шары."),
        _ => L("Stolperville.", "Blunderville.", "Бландервиль."),
    };

    /// <summary>Distance and compass to the next point. A hazard is added only when it changes.</summary>
    internal static string BlundervilleAhead(float distance, string compass, BlundervilleNote note)
    {
        var metres = FormatDistance(distance);
        var hazard = BlundervilleHazard(note);
        return hazard == null
            ? L($"{metres} {compass}.", $"{metres} {compass}.", $"{metres} {compass}.")
            : L($"{metres} {compass}. {hazard}", $"{metres} {compass}. {hazard}", $"{metres} {compass}. {hazard}");
    }

    /// <summary>Spoken once on arrival at the current point.</summary>
    internal static string BlundervilleReached(BlundervillePlace place, BlundervilleNote note) => note switch
    {
        BlundervilleNote.Middle when place == BlundervillePlace.Whirl => L(
            "Mitte. Bleib hier.", "Middle. Stay here.", "Середина. Останься здесь."),
        BlundervilleNote.Middle => L("Mitte.", "Middle.", "Середина."),
        BlundervilleNote.EastField => L(
            "Östliches Feld. Zurück zur Mitte.", "Eastern field. Back to the middle.", "Восточное поле. Назад в середину."),
        BlundervilleNote.WestField => L(
            "Westliches Feld. Zurück zur Mitte.", "Western field. Back to the middle.", "Западное поле. Назад в середину."),
        BlundervilleNote.SouthField => L(
            "Südliches Feld. Zurück zur Mitte.", "Southern field. Back to the middle.", "Южное поле. Назад в середину."),
        _ => L("Ziel.", "Goal.", "Цель."),
    };

    /// <summary>The three Siege drop-off fields, each already a distance plus compass.</summary>
    internal static string BlundervilleFields(string east, string west, string south) => L(
        $"Östliches Feld {east}. Westliches Feld {west}. Südliches Feld {south}.",
        $"Eastern field {east}. Western field {west}. Southern field {south}.",
        $"Восточное поле {east}. Западное поле {west}. Южное поле {south}.");

    /// <summary>Numpad 5 locked the measured course. The distance is the real next mark, not the near tone.</summary>
    internal static string BlundervilleLocked(float distance, BlundervilleNote note)
    {
        var metres = FormatDistance(distance);
        var hazard = BlundervilleHazard(note);
        if (hazard != null)
            return L($"Strecke fixiert. {hazard} {metres} geradeaus.",
                $"Course locked. {hazard} {metres} straight ahead.",
                $"Трасса зафиксирована. {hazard} {metres} прямо.");

        var where = note switch
        {
            BlundervilleNote.Middle => L("zur Mitte", "toward the middle", "к середине"),
            BlundervilleNote.EastField => L("zum östlichen Feld", "toward the eastern field", "к восточному полю"),
            BlundervilleNote.WestField => L("zum westlichen Feld", "toward the western field", "к западному полю"),
            BlundervilleNote.SouthField => L("zum südlichen Feld", "toward the southern field", "к южному полю"),
            _ => null,
        };
        return where == null
            ? L($"Strecke fixiert. {metres} geradeaus.",
                $"Course locked. {metres} straight ahead.",
                $"Трасса зафиксирована. {metres} прямо.")
            : L($"Strecke fixiert. {metres} {where}.",
                $"Course locked. {metres} {where}.",
                $"Трасса зафиксирована. {metres} {where}.");
    }

    /// <summary>Numpad 5 on a course, but the player is already standing on the locked point.</summary>
    internal static string BlundervilleOnPoint =>
        L("Du stehst auf dem Streckenpunkt.",
            "You are standing on the course point.",
            "Ты стоишь на точке трассы.");

    private static string? BlundervilleHazard(BlundervilleNote note) => note switch
    {
        BlundervilleNote.Wind => L("Windstöße. Warte eine Lücke ab.", "Gusts. Wait for a gap.", "Порывы ветра. Жди просвет."),
        BlundervilleNote.Swing => L("Schwung von links nach rechts.", "A swing from left to right.", "Мах слева направо."),
        BlundervilleNote.Bridge => L("Bewegliche Brücken.", "Moving bridges.", "Подвижные мосты."),
        BlundervilleNote.RollingBar => L("Rollende Stangen.", "Rolling bars.", "Катящиеся жерди."),
        BlundervilleNote.Pendulum => L("Pendel.", "Pendulums.", "Маятники."),
        BlundervilleNote.Seesaw => L("Wippen.", "Seesaws.", "Качели."),
        BlundervilleNote.RollingBall => L("Rollende Kugeln.", "Rolling balls.", "Катящиеся шары."),
        _ => null,
    };

    // ── Jagdziele: offene Monster des aktuellen Jagdtagebuch-Rangs ──
    public static string CategoryHuntingCount(int rank, int total, int here) =>
        here > 0
            ? L($"Jagdziele, Rang {rank}: {total} offen, {here} in diesem Gebiet.",
                $"Hunting targets, rank {rank}: {total} open, {here} in this area.",
                $"Цели охоты, ранг {rank}: открыто {total}, {here} в этом районе.")
            : L($"Jagdziele, Rang {rank}: {total} offen, in diesem Gebiet keine.",
                $"Hunting targets, rank {rank}: {total} open, none in this area.",
                $"Цели охоты, ранг {rank}: открыто {total}, в этом районе ни одной.");

    /// <summary>One hunting log line: the monster and how many kills are still missing.</summary>
    public static string HuntingTargetEntry(string monster, int killed, int required) =>
        L($"{monster}, {killed} von {required} erlegt", $"{monster}, {killed} of {required} killed", $"{monster}, {killed} из {required} повержено");

    /// <summary>Said instead of the habitat when a live specimen is in range -
    /// the distance and direction that follow lead to the monster itself.</summary>
    public static string HuntingMonsterNearby =>
        L("in der Nähe", "nearby", "рядом");

    /// <summary>The area a hunting log monster lives in, as the log names it.</summary>
    public static string HuntingArea(string area) =>
        area.Length == 0 ? string.Empty : (L($"lebt in {area}", $"lives in {area}", $"живёт в {area}"));

    public static string HuntingNoRoute(string monster, string zone) =>
        L($"{monster} lebt in {zone}. Dorthin führt kein Weg über Gebietsübergänge.", $"{monster} lives in {zone}. No route there over zone transitions.", $"{monster} живёт в {zone}. Дороги туда через переходы между местностями нет.");

    public static string HuntingAreaUnknown(string monster, string area) =>
        area.Length > 0
            ? (L($"{monster} lebt in {area}. Dieses Gebiet ist auf der Karte nicht verzeichnet.", $"{monster} lives in {area}. That area is not marked on the map.", $"{monster} живёт в {area}. Эта местность не отмечена на карте."))
            : (L($"Für {monster} ist kein Ort bekannt.", $"No location known for {monster}.", $"Для {monster} место неизвестно."));

    public static string NoHuntingTargets =>
        L("Keine offenen Jagdziele in diesem Rang.", "No open hunting targets in this rank.", "В этом ранге нет открытых целей охоты.");

    // ── Areal absuchen ──
    //
    // Ein Lebensraum ist oft ein GEBIET aus mehreren Stücken, nicht ein Punkt
    // ("Sandtor" sind sechs Teilstücke über rund 500 mal 400 Meter). Die Zahl
    // muss mitgesprochen werden: ohne sie klingt die Entfernung wie die zum
    // Monster, und der Spieler landet auf einem leeren Fleck und hält das für
    // einen Fehler (genau so passiert, 2026-09-02).
    /// <summary>One search point of a habitat: which piece it is, and how to get
    /// there. The piece's own name is spoken when it has one.</summary>
    public static string HuntingSearchPart(string spotName, int index, int count,
                                           string distance, string direction) =>
        spotName.Length > 0
            ? (L($"Suchpunkt {index} von {count}, {spotName}, {distance}, {direction}.", $"search point {index} of {count}, {spotName}, {distance}, {direction}.", $"Точка поиска {index} из {count}, {spotName}, {distance}, {direction}."))
            : (L($"Suchpunkt {index} von {count}, {distance}, {direction}.", $"search point {index} of {count}, {distance}, {direction}.", $"Точка поиска {index} из {count}, {distance}, {direction}."));

    /// <summary>One known spawn from the community list. Spoken even when it is
    /// the only point, so it cannot be heard as the area label.</summary>
    public static string HuntingSpawnSite(int index, int count, string distance, string direction) =>
        L($"Standort {index} von {count}, {distance}, {direction}.",
          $"spawn point {index} of {count}, {distance}, {direction}.",
          $"Место появления {index} из {count}, {distance}, {direction}.");

    /// <summary>The spawn list could not be fetched or read. Area search continues.</summary>
    public static string HuntSpawnsFailed =>
        L("Jagdstandorte konnten nicht geladen werden. Die Gebietssuche bleibt.",
          "Hunt locations could not be loaded. Area search stays.",
          "Места охоты загрузить не удалось. Поиск по району остаётся.");

    /// <summary>Said the moment a specimen of the selected hunting target turns
    /// up in the object table - the point of the whole search.</summary>
    public static string HuntingTargetInRange(string monster, string distance, string direction) =>
        L($"{monster} in Reichweite, {distance}, {direction}.", $"{monster} in range, {distance}, {direction}.", $"{monster} в пределах досягаемости, {distance}, {direction}.");

    // ── Jagdziele der Staatlichen Gesellschaft ──
    //
    // Der Name der Gesellschaft steht in der Kopfansage, damit hörbar ist,
    // WESSEN Liste da läuft - die Zuordnung ist das Einzige an dieser Kategorie,
    // das vom Spielstand abhängt.
    public static string CategoryCompanyHuntCount(string company, int rank, int total, int here)
    {
        var label = company.Length > 0
            ? company
            : (L("Jagdziele der Gesellschaft", "Grand company targets", "Цели охоты гранд-компании"));
        return here > 0
            ? L($"{label}, Rang {rank}: {total} offen, {here} in diesem Gebiet.",
                $"{label}, rank {rank}: {total} open, {here} in this area.",
                $"{label}, ранг {rank}: открыто {total}, {here} в этом районе.")
            : L($"{label}, Rang {rank}: {total} offen, in diesem Gebiet keine.",
                $"{label}, rank {rank}: {total} open, none in this area.",
                $"{label}, ранг {rank}: открыто {total}, в этом районе ни одной.");
    }

    public static string NoCompanyHuntTargets =>
        L("Keine offenen Jagdziele der Gesellschaft in diesem Rang.", "No open grand company targets in this rank.", "В этом ранге нет открытых целей охоты гранд-компании.");

    // ── Blaumagie: die noch fehlenden Zauber und ihr Fundort ──
    //
    // Bewusster Unterschied zu den Jagdzielen daneben: dort nennt die Zeile das
    // MONSTER, hier nur den ORT. Das Spiel fuehrt fuer Blaumagie keine Zuordnung
    // Zauber -> Monster (siehe AozSpellSourceService), und ein erfundener
    // Monstername waere schlimmer als keiner.
    public static string CategoryBlueMagicCount(int total, int here) =>
        here > 0
            ? (L($"Blaumagie: {total} Zauber fehlen, {here} in diesem Gebiet.", $"Blue magic: {total} spells missing, {here} in this area.", $"Синяя магия: не хватает {total} заклинаний, {here} в этой местности."))
            : (L($"Blaumagie: {total} Zauber fehlen, keiner in diesem Gebiet.", $"Blue magic: {total} spells missing, none in this area.", $"Синяя магия: не хватает {total} заклинаний, в этой местности ни одного."));

    /// <summary>One blue magic line: the spell and its number in the book.</summary>
    public static string BlueMagicEntry(string spell, byte number) =>
        L($"{spell}, Nr. {number}", $"{spell}, no. {number}", $"{spell}, номер {number}");

    /// <summary>
    /// Said when the player already stands in the spell's own area. The sheet
    /// names the zone and NOTHING finer - unlike the hunting log, which knows
    /// the habitat - so there is no closer point to walk to. Saying so is the
    /// honest answer; the carrier has to be found via the enemy category.
    /// </summary>
    public static string BlueMagicHere =>
        L("hier in diesem Gebiet. Das Spiel nennt keine genauere Stelle, such den Träger über die Kategorie Gegner.", "here in this area. The game names no closer spot; find the carrier via the enemy category.", "здесь, в этой местности. Игра не называет более точного места, ищи носителя через категорию Противники.");

    /// <summary>The zone plus how many transitions away it is.</summary>
    public static string InAreaWithHops(string zone, int hops) =>
        hops <= 0
            ? InArea(zone)
            : L(
                // "Gebietswechsel" ist im Deutschen in Ein- und Mehrzahl gleich.
                $"im Gebiet {zone}, {hops} Gebietswechsel entfernt.",
                $"in the area {zone}, {hops} {(hops == 1 ? "transition" : "transitions")} away.",
                $"в местности {zone}, переходов: {hops}.");

    /// <summary>The spell is learned inside an instance, named by it.</summary>
    public static string BlueMagicInDuty(string duty) =>
        L($"in der Instanz {duty}.", $"in the duty {duty}.", $"в инстансе {duty}.");

    /// <summary>
    /// The game names no place at all for this spell. True for exactly 14 of the
    /// 124: thirteen Masked Carnivale rewards and the starting spell (measured
    /// offline 2026-09-02 - their location field is empty, not merely unmapped).
    /// </summary>
    public static string BlueMagicNoPlace =>
        L("kein Fundort in der Welt, Belohnung aus dem Maskierten Karneval oder Startzauber.", "no location in the world; a Masked Carnivale reward or the starting spell.", "в мире места нет: награда из Маскированного карнавала или стартовое заклинание.");

    public static string NoBlueMagicTargets =>
        L("Es fehlt kein Blaumagie-Zauber.", "No blue magic spells missing.", "Пропущенных заклинаний синей магии нет.");

    public static string BlueMagicNoRoute(string spell, string zone) =>
        L($"{spell} gibt es in {zone}. Dorthin führt kein Weg über Gebietsübergänge.", $"{spell} is found in {zone}. No route there over zone transitions.", $"{spell} есть в {zone}. Дороги туда через переходы между местностями нет.");

    public static string BlueMagicNoDoor(string spell, string duty) =>
        L($"{spell} gibt es in {duty}. Zu diesem Eingang ist kein Ort hinterlegt.", $"{spell} is found in {duty}. No location is recorded for that entrance.", $"{spell} есть в {duty}. Для этого входа место не сохранено.");

    // ── Bestienbuch: fehlende Bestien und ihr Fundort ──
    public static string CategoryBeastmasterCount(int total, int here) =>
        here > 0
            ? L($"Bestien: {total} fehlen, {here} in diesem Gebiet.",
                $"Beasts: {total} missing, {here} in this area.",
                $"Звери: не хватает {total}, {here} в этом районе.")
            : L($"Bestien: {total} fehlen, in diesem Gebiet keine.",
                $"Beasts: {total} missing, none in this area.",
                $"Звери: не хватает {total}, в этом районе никого.");

    /// <summary>One beast line: name and its number in the bestiary.</summary>
    public static string BeastmasterEntry(string name, byte number) =>
        L($"{name}, Nr. {number}", $"{name}, no. {number}", $"{name}, номер {number}");

    /// <summary>
    /// Player is already in the beast's zone. Sheet names the place, not a
    /// finer spawn; living specimen is sought by name when loaded.
    /// </summary>
    public static string BeastmasterHere =>
        L("hier in diesem Gebiet. Ist keines geladen, suche ueber die Kategorie der Gegner.",
          "here in this area. If no specimen is loaded, look via the enemy category.",
          "здесь в этом районе. Если ни один не загружен, ищи через категорию противников.");

    /// <summary>Sub-area / waypoint inside the zone, when known.</summary>
    public static string BeastmasterArea(string area) =>
        area.Length == 0 ? string.Empty : L($"Untergebiet {area}", $"area {area}", $"подрайон {area}");

    /// <summary>Quest/reward beast with no PlaceName in the sheet.</summary>
    public static string BeastmasterNoPlace =>
        L("das Spiel nennt keinen Lebensraum.", "the game names no habitat.",
          "игра не называет место обитания.");

    public static string NoBeastmasterTargets =>
        L("Keine vermissten Bestien.", "No missing beasts.", "Пропавших зверей нет.");

    public static string BeastmasterNoRoute(string name, string zone) =>
        L($"{name} lebt in {zone}. Ueber Gebietswechsel ist sie nicht erreichbar.",
          $"{name} is found in {zone}. No route there over zone transitions.",
          $"{name} водится в {zone}. Переходами между зонами туда не попасть.");

    public static string BeastmasterAreaUnknown(string name, string area) =>
        L($"{name}: Untergebiet {area} ist auf der Karte nicht verzeichnet.",
          $"{name}: area {area} is not marked on the map.",
          $"{name}: подрайон {area} не отмечен на карте.");

    // ── Alle Inhalte: die weltweite Dungeon-, Prüfungs- und Raid-Liste ──

    /// <summary>
    /// Kategorie-Ansage der weltweiten Inhaltsliste. Beide Zahlen zählen: die
    /// erste sagt, wie lang die Liste ist, die zweite, wie viel davon der Spieler
    /// heute betreten darf. Die zweite fällt weg, wenn das Spiel die
    /// Freischaltfrage nicht beantwortet - geraten wird sie nicht.
    /// </summary>
    public static string CategoryWorldDutyCount(int total, int unlocked) =>
        L($"Alle Inhalte: {total}, davon {unlocked} freigeschaltet.", $"All duties: {total}, {unlocked} of them unlocked.", $"Все инстансы: {total}, из них {unlocked} открыто.");

    // ── Dungeon: die Stationen des Wegs, in Reihenfolge ──

    /// <summary>
    /// Kopfansage der Kategorie. Nennt die Zahl der Stationen UND die, bei der
    /// der Browser gerade steht - die zweite Zahl ist die eigentliche Auskunft:
    /// "wie weit bin ich" ist beim Durchqueren eines Dungeons die Frage, nicht
    /// "wie lang ist die Liste".
    /// </summary>
    public static string CategoryDungeonCount(int total, int next) =>
        L($"Dungeon: {total} Stationen, weiter bei {next}.", $"Dungeon: {total} stations, continuing at {next}.", $"Подземелье: {total} остановок, продолжаем с {next}.");

    /// <summary>
    /// Für diesen Ort liegt keine Wegdatei vor. Wird gesagt und nicht
    /// verschwiegen: die Kategorie erscheint nur, wo es eine gibt, also ist ein
    /// leerer Fall hier immer ein Hinweis, dass etwas mit der Datei nicht stimmt.
    /// </summary>
    public static string NoDungeonRoute =>
        L("Für diesen Ort ist kein Weg hinterlegt.", "No route is stored for this place.", "Для этого места маршрут не сохранён.");

    /// <summary>Wie eine Station heißt, die weder Art noch Namen trägt. Nur der
    /// Auto-Lauf braucht das Wort wirklich - er sagt "Laufe zu ...", und dort
    /// darf nichts Leeres stehen.</summary>
    public static string DungeonWaypointWord =>
        L("Wegpunkt", "waypoint", "точка пути");

    /// <summary>Die Art einer Station, gesprochen. Ein reiner Wegpunkt trägt
    /// keine Art - er heißt nur nach seiner Nummer, alles andere wäre Füllwort.</summary>
    public static string DungeonStepKindWord(DungeonStepKind kind) => kind switch
    {
        DungeonStepKind.Interact => L("benutzen", "interact", "взаимодействовать"),
        DungeonStepKind.Boss     => L("Boss", "boss", "босс"),
        DungeonStepKind.Treasure => L("Schatztruhe", "treasure coffer", "сундук с сокровищами"),
        DungeonStepKind.Jump     => L("springen", "jump", "прыжок"),
        _                        => string.Empty,
    };

    /// <summary>
    /// Eine Station im Browser.
    ///
    /// <para>
    /// DIE NUMMER STEHT VORN, anders als in jeder anderen Kategorie. Dort ist die
    /// Zählung eine Nebenauskunft am Satzende ("3 von 12"); hier IST sie die
    /// Auskunft - die Reihenfolge ist der ganze Grund, warum es die Kategorie
    /// gibt, und der Spieler soll sie hören, bevor der Rest des Satzes läuft.
    /// </para>
    /// </summary>
    public static string DungeonStepEntry(
        int number, int total, string kindWord, string name, string distance, string direction)
    {
        var head = L($"{number} von {total}", $"{number} of {total}", $"{number} из {total}");

        // Art und Name sind beide oft da, oft nur eines, manchmal keines - ein
        // Wegpunkt hat weder das eine noch das andere. Zusammensetzen statt
        // vier Formatvarianten zu pflegen.
        var what = string.Join(", ", new[] { kindWord, name }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (string.IsNullOrEmpty(what)) what = DungeonWaypointWord;

        return $"{head}: {what}, {distance}, {direction}.";
    }

    /// <summary>Die letzte Station ist erreicht. Der Dungeon endet mit einem
    /// Boss, also ist das eine echte Auskunft und kein Listenende.</summary>
    public static string DungeonRouteEnd =>
        L("Letzte Station des Wegs.", "Last station of the route.", "Последняя остановка маршрута.");

    /// <summary>Die Liste ist leer - kann nur passieren, wenn die Sheets nicht lesbar waren.</summary>
    public static string NoWorldDuties =>
        L("Keine Inhalte in der Liste.", "No duties in the list.", "В списке нет инстансов.");

    /// <summary>
    /// Dieser Inhalt ist noch nicht freigeschaltet. Steht früh im Satz, weil es
    /// entscheidet, ob Entfernung und Weg den Spieler überhaupt interessieren.
    /// Kommt aus der spieleigenen Prüfung, nicht aus einem Stufenvergleich.
    /// </summary>
    public static string DutyLocked =>
        L("gesperrt", "locked", "заблокирован");

    /// <summary>
    /// Zu diesem Eingang führt kein Weg über Zonenübergänge - z.B. weil er selbst
    /// in einer Instanz steht. Wird gesagt statt verschwiegen: sonst drückt der
    /// Spieler eine Taste, die nichts tun kann.
    /// </summary>
    public static string DutyNoWalkingRoute =>
        L("kein Laufweg dorthin.", "no walking route there.", "пешком туда не дойти.");

    /// <summary>
    /// Der Auto-Lauf wurde auf einen Inhalt in einer anderen Zone gedrückt, zu
    /// der kein Übergang führt. Der Zonenname bleibt drin: er sagt dem Spieler,
    /// wonach er suchen muss (Ätheryt, Schiff), statt ihn ratlos zu lassen.
    /// </summary>
    // ── Peil-Ton (BeaconService) ──

    /// <summary>Peil-Ton eingeschaltet.</summary>
    public static string TargetBeaconOn =>
        L(
            // Wortlaut geaendert 2026-08-23: der Ton verstummt NICHT mehr beim
            // Ausrichten (siehe BeaconService). Ein gesprochener Satz, der ein
            // Verhalten verspricht, das es nicht mehr gibt, schickt den Spieler
            // auf die Suche nach einem Fehler, der keiner ist.
            "Peil-Ton an. Er wird mittig und ruhig, wenn du richtig stehst.",
            "Target beacon on. It centres and slows once you are lined up.",
            "Маяк цели включён. Он станет ровным и спокойным, когда встанешь правильно.");

    /// <summary>Peil-Ton ausgeschaltet.</summary>
    public static string TargetBeaconOff =>
        L("Peil-Ton aus.", "Target beacon off.", "Маяк цели выключен.");

    /// <summary>
    /// Name einer Zielart, gesprochen im Klangtest (/acc soundtest) vor der
    /// zugehörigen Stimme - sonst hört man acht Töne und weiß nicht, welcher
    /// wofür steht.
    /// </summary>
    public static string BeaconKindName(BeaconKind kind) => kind switch
    {
        BeaconKind.Enemy        => L("Gegner", "Enemy", "Противник"),
        BeaconKind.Npc          => L("NPC", "NPC", "НПС"),
        BeaconKind.Object       => L("Objekt", "Object", "Объект"),
        BeaconKind.Gathering    => L("Sammelpunkt", "Gathering node", "Точка сбора"),
        BeaconKind.Transition   => L("Übergang", "Transition", "Переход"),
        BeaconKind.Aetheryte    => L("Ätheryt", "Aetheryte", "Эфирит"),
        BeaconKind.Quest        => L("Quest-Ziel", "Quest objective", "Цель задания"),
        BeaconKind.DutyEntrance => L("Inhalts-Eingang", "Duty entrance", "Вход в дело"),
        _                       => L("Ziel", "Target", "Цель"),
    };

    public static string DutyNoRouteTo(string dutyName, string zoneName) =>
        L($"{dutyName} liegt in {zoneName}. Dorthin führt kein Weg über Zonenübergänge.", $"{dutyName} is in {zoneName}. No route there over zone transitions.", $"{dutyName} в зоне {zoneName}. Через переходы между зонами туда не попасть.");

    // ── Freibriefe (Levequests): Geber-NPCs + Ziele + Gegner des laufenden Leves ──

    /// <summary>Category count. The enemy part is only spoken while a battle leve
    /// is running - outside that there are no leve enemies, and a permanent
    /// "0 Gegner" would make the player look for something that cannot be there.</summary>
    public static string CategoryLevequestCount(int givers, int goals, int enemies) =>
        enemies > 0
            ? L($"Freibriefe: {enemies} Gegner, {givers} Geber, {goals} Ziele.",
                $"Levequests: {enemies} enemies, {givers} givers, {goals} goals.",
                $"Ливквесты: противников {enemies}, выдающих {givers}, целей {goals}.")
            : L($"Freibriefe: {givers} Geber, {goals} Ziele.",
                $"Levequests: {givers} givers, {goals} goals.",
                $"Ливквесты: выдающих {givers}, целей {goals}.");

    /// <summary>
    /// Accepted leve held, but map markers and running-director enemies are
    /// gone (typical after a failed attempt, before Journal "Neuer Versuch").
    /// Names come from the Leve sheet.
    /// </summary>
    public static string CategoryLevequestAcceptedOnly(string names) =>
        L($"Freibriefe: angenommen {names}. Kein Kartenmarker — im Tagebuch unter Freibriefe „Neuer Versuch“ und dann „Beginnen“.",
          $"Levequests: accepted {names}. No map marker — in the journal under Levequests use Retry, then Start.",
          $"Ливквесты: принято {names}. Метки на карте нет — в журнале в разделе ливквестов «Повторить», затем «Начать».");

    /// <summary>
    /// Leve is running (director active) but no leve-bound enemies are in the
    /// object table yet — usually still away from the task area. Must not sound
    /// like "go restart at the giver" (regression 2026-09-21 after fail-retry).
    /// </summary>
    public static string CategoryLevequestRunningNoEnemies(string name, string objective) =>
        string.IsNullOrWhiteSpace(objective)
            ? L($"Freibriefe: läuft {name}. Noch keine Freibrief-Gegner in der Nähe — zum Aufgabengebiet.",
                $"Levequests: running {name}. No leve enemies nearby yet — go to the task area.",
                $"Ливквесты: идёт {name}. Противников ливквеста рядом пока нет — иди к области задания.")
            : L($"Freibriefe: läuft {name}. {objective}. Noch keine Freibrief-Gegner in der Nähe — zum Aufgabengebiet.",
                $"Levequests: running {name}. {objective}. No leve enemies nearby yet — go to the task area.",
                $"Ливквесты: идёт {name}. {objective}. Противников ливквеста рядом пока нет — иди к области задания.");

    /// <summary>Spoken role prefix so the player knows whether a leve destination
    /// is the Levemete (accept/hand in), the objective (do the task) or one of
    /// the enemies the running leve asks them to kill.</summary>
    public static string LeveRolePrefix(QuestMarkerRole role) => role switch
    {
        QuestMarkerRole.LeveGiver     => L("Freibrief-Geber: ", "Levequest giver: ", "Выдаёт ливквест: "),
        QuestMarkerRole.LeveObjective => L("Freibrief-Ziel: ", "Levequest goal: ", "Цель ливквеста: "),
        QuestMarkerRole.LeveEnemy     => L("Freibrief-Gegner: ", "Levequest enemy: ", "Враг по ливквесту: "),
        QuestMarkerRole.QuestTrigger  => L("Auslöser: ", "Trigger: ", "Триггер: "),
        _                             => string.Empty,
    };

    /// <summary>Quest-objects category header: live EventObjs plus sheet EventRange
    /// walk-in volumes for accepted quests in this zone.</summary>
    public static string CategoryQuestObjectCount(int objects, int triggers) =>
        objects > 0 && triggers > 0
            ? L($"Quest-Objekte: {objects} Objekte, {triggers} Auslöser in der Nähe.",
                $"Quest objects: {objects} objects, {triggers} triggers nearby.",
                $"Объекты заданий: объектов {objects}, триггеров {triggers} рядом.")
            : triggers > 0
                ? L($"Quest-Objekte: {triggers} Auslöser in der Nähe.",
                    $"Quest objects: {triggers} triggers nearby.",
                    $"Объекты заданий: триггеров рядом {triggers}.")
                : L($"Quest-Objekte: {objects} in der Nähe.",
                    $"Quest objects: {objects} nearby.",
                    $"Объекты заданий: рядом {objects}.");

    /// <summary>Nothing under Quest objects: no live props and no EventRanges.</summary>
    public static string NoQuestObjectsOrTriggers =>
        L("Keine Quest-Objekte und keine Auslöser in der Nähe.", "No quest objects or triggers nearby.", "Рядом нет объектов задания и триггеров.");

    /// <summary>How many of this monster the leve wants, appended to an enemy
    /// entry ("Freibrief-Gegner: Stolper-Fungus, 7 gesucht, 12 Meter ...").
    /// The count is what the leve DEMANDS, not what is still missing: the
    /// progress lives in the duty list, the demand in the leve data.</summary>
    public static string LeveEnemyWanted(int required) =>
        L($", {required} gesucht", $", {required} wanted", $", нужно {required}");

    // ── Aufgabenliste des laufenden Inhalts (Freibrief, Dungeon, FATE) ──
    //
    // Diese Zeilen stehen bei einem sehenden Spieler am Bildschirmrand. Der Text
    // selbst kommt vom Spiel und wird NICHT uebersetzt - nur der Fortschritt
    // dahinter bekommt hier seine Worte.

    public static string NoActiveTasks =>
        L("Keine laufende Aufgabe.", "No task running.", "Нет активной задачи.");

    /// <summary>Header before a director's lines: its own name.</summary>
    public static string TasksOf(string title) =>
        L($"Aufgaben: {title}.", $"Tasks: {title}.", $"Задачи: {title}.");

    /// <summary>Header when the director has no name of its own.</summary>
    public static string TasksHeading =>
        L("Aufgaben.", "Tasks.", "Задачи.");

    public static string TodoFraction(int current, int needed) =>
        needed > 0
            ? L($", {current} von {needed}", $", {current} of {needed}", $", {current} из {needed}"): TodoCount(current);

    public static string TodoCount(int current) =>
        L($", {current}", $", {current}", $", {current}");

    public static string TodoPercent(int percent) =>
        L($", {percent} Prozent", $", {percent} percent", $", {percent} процентов");

    /// <summary>Remaining time of a task line, minutes when it is worth it.</summary>
    public static string TodoTimeLeft(int seconds)
    {
        var minutes = seconds / 60;
        var rest = seconds % 60;
        return minutes > 0
            ? L($", noch {minutes} Minuten {rest} Sekunden", $", {minutes} minutes {rest} seconds left",
                $", осталось {minutes} мин {rest} с")
            : L($", noch {rest} Sekunden", $", {rest} seconds left", $", осталось {rest} с");
    }

    /// <summary>Marks a task line the game shows as done.</summary>
    public static string TodoDone => L(", erledigt", ", done", ", выполнено");

    /// <summary>
    /// A duty or quest instruction whose words just changed. The sentence is
    /// the game's own text, including its closing period.
    /// </summary>
    public static string DutyInstructionChanged(string text) =>
        L($"Neue Aufgabe. {text}", $"New task. {text}", $"Новое задание. {text}");

    /// <summary>Closest accepted-quest map pin. Distance is already formatted.</summary>
    public static string QuestMapPin(string name, string distance, string compass) =>
        L($"Kartenpunkt, {name}, {distance}, {compass}.",
            $"Map pin, {name}, {distance}, {compass}.",
            $"Точка на карте, {name}, {distance}, {compass}.");

    /// <summary>The player is already inside that pin's circle.</summary>
    public static string QuestMapPinInside(string name) =>
        L($"Kartenpunkt, {name}, im Zielkreis.",
            $"Map pin, {name}, inside the goal area.",
            $"Точка на карте, {name}, в круге цели.");

    /// <summary>Distance to the edge of the pin's circle. Distance is already formatted.</summary>
    public static string QuestMapPinEdge(string name, string distance, string compass) =>
        L($"Kartenpunkt, {name}, noch {distance} bis zum Zielkreis, {compass}.",
            $"Map pin, {name}, {distance} to the goal area, {compass}.",
            $"Точка на карте, {name}, до круга цели ещё {distance}, {compass}.");

    public static string NoLevequests =>
        L("Keine Freibriefe. Erst bei einem Freibrief-Geber annehmen.", "No levequests. Accept one from a levemete first.", "Ливквестов нет. Сначала возьми у того, кто их выдаёт.");

    // Fishing spots (Angelplätze). Type label used when the spot flows through
    // the shared PlaceDestination path; entry adds the required fishing level.
    public static string FishingSpotType => L("Angelplatz", "Fishing spot", "Место рыбалки");

    public static string FishingSpotEntry(string name, int level) =>
        L($"{name}, Stufe {level}", $"{name}, level {level}", $"{name}, уровень {level}");

    public static string CategoryFishingCount(int count) =>
        L($"Angelplätze: {count} im Gebiet.", $"Fishing spots: {count} in this area.", $"Места рыбалки: {count} в этой зоне.");

    public static string NoFishingSpots =>
        L("Keine Angelplätze in diesem Gebiet.", "No fishing spots in this area.", "В этой зоне нет мест рыбалки.");

    /// <summary>Header for the Sammelpunkte category: live nodes first, then
    /// how many are available overall, and how many are in THIS zone.</summary>
    public static string CategoryGatheringSpotCount(int total, int here, int upNow)
    {
        var herePart = here > 0
            ? (L($"{here} in diesem Gebiet.", $"{here} in this area.", $"{here} в этой зоне."))
            : (L("keiner in diesem Gebiet.", "none in this area.", "ни одного в этой зоне."));
        if (upNow > 0)
        {
            return L($"Sammelpunkte: {upNow} gerade da, {total} verfügbar, {herePart}", $"Gathering spots: {upNow} up now, {total} available, {herePart}", $"Точки сбора: {upNow} сейчас здесь, {total} всего, {herePart}");
        }
        return L($"Sammelpunkte: {total} verfügbar, {herePart}", $"Gathering spots: {total} available, {herePart}", $"Точки сбора: {total} всего, {herePart}");
    }

    /// <summary>Status word after the level: live targetable node vs catalog-only.</summary>
    public static string GatheringSpotStatus(bool currentlyUp) =>
        currentlyUp
            ? (L("gerade da", "up now", "сейчас здесь"))
            : (L("verfügbar", "available", "доступно"));

    /// <summary>Spoken the moment the game reports the player can cast from where
    /// they stand and face - the orientation cue a blind fisher rotates until
    /// they hear (FishingEventHandler.CanFish flips true in the ready stance).</summary>
    public static string FishReady =>
        L("Angelbereit.", "Ready to fish.", "Можно забрасывать.");

    /// <summary>Spoken on a bite - strike now (FishingState -> Bite).</summary>
    public static string FishBite =>
        L("Biss!", "Bite!", "Клюёт!");

    public static string CategoryObjectCount(string label, int count) =>
        L($"{label}: {count} in der Nähe.", $"{label}: {count} nearby.", $"{label}: {count} рядом.");

    public static string NoObjectsInRange(string label, float range) =>
        L($"Keine {label} in {range:F0} Metern.", $"No {label} within {range:F0} meters.", $"Нет {label} в радиусе {range:F0} метров.");

    // ── Objekt-/Ziel-Ansagen (NavigationService) ─────────────────────
    // "Unbenannt" removed 2026-08-08: it said nothing about what the thing was,
    // and every caller now uses UnnamedOfKind (or a resolved name) instead.

    /// <summary>Spoken "N of M" position counter for browser cycling (no period).</summary>
    /// <summary>The word between the two numbers of a counter. Exposed because
    /// code that RECOGNISES a counter it printed earlier (see UIReaderService,
    /// IsSpokenProgress) must not hard-code the German "von" - that comparison
    /// silently stops matching the moment the announcement speaks English.</summary>
    public static string CounterConnector => L("von", "of", "из");

    public static string Counter(int index, int count) =>
        $"{index} {CounterConnector} {count}";

    /// <summary>Same "x of y" form for values that arrive as text (a progress
    /// display read from the UI, e.g. "3/5"), where parsing them to numbers
    /// would only risk losing what the game actually printed.</summary>
    public static string Counter(string index, string count) =>
        $"{index} {CounterConnector} {count}";

    /// <summary>Trailing warning when the game refused to set the target
    /// (leading space, appended to a target announcement).</summary>
    public static string NotTargetedSuffix => L(" Achtung, nicht anvisiert.", " Warning, not targeted.", " Внимание, цель не взята.");

    public static string TargetPrefix => L("Ziel: ", "Target: ", "Цель: ");

    public static string Tracking(string name)      => L($"Verfolge {name}.", $"Tracking {name}.", $"Слежу за {name}.");
    public static string TargetNotFound(string name)=> L($"Ziel {name} nicht gefunden.", $"Target {name} not found.", $"Цель {name} не найдена.");
    public static string TargetReached(string name) => L($"Ziel erreicht: {name}.", $"Target reached: {name}.", $"Цель достигнута: {name}.");
    public static string TargetDirection(string name, string distance, string direction) =>
        L($"{name}: {distance}, {direction}.", $"{name}: {distance}, {direction}.", $"{name}: {distance}, {direction}.");

    public static string TrackingStopped => L("Zielverfolgung beendet.", "Target tracking stopped.", "Слежение за целью прекращено.");
    public static string WalkTargetLost  => L("Gehhilfe: Ziel verloren.", "Walk guide: target lost.", "Помощь в ходьбе: цель потеряна.");
    public static string NoGameTarget    => L("Kein Ziel anvisiert.", "No target selected.", "Цель не выбрана.");
    public static string NoNearbyObjects => L("Keine Objekte in der Nähe.", "No objects nearby.", "Рядом нет объектов.");
    public static string NearbyList(string joined) => L($"In der Nähe: {joined}", $"Nearby: {joined}", $"Рядом: {joined}");

    /// <summary>"No target. Select an object with Page Down first." (object browser hint).
    /// The object browser moved off N onto the Page keys in V5.31, so the hint
    /// names Page Down (KeyNextObject default) now, not the old N.</summary>
    public static string NoTargetSelectN => L("Kein Ziel. Erst mit Bild ab ein Objekt wählen.", "No target. Select an object with Page Down first.", "Цели нет. Сначала выбери объект клавишей Page Down.");

    /// <summary>"No target set. Select an object with Page Down first." (direction key).</summary>
    public static string NoTargetTracked => L("Kein Ziel gesetzt. Erst mit Bild ab ein Objekt wählen.", "No target set. Select an object with Page Down first.", "Цель не задана. Сначала выбери объект клавишей Page Down.");

    /// <summary>Type name for an object kind, spoken after the object name.</summary>
    public static string ObjectKindName(ObjectKind kind) => kind switch
    {
        ObjectKind.Pc             => L("Spieler", "Player", "Игрок"),
        ObjectKind.BattleNpc      => L("Kampf-NPC", "Combat NPC", "Боевой NPC"),
        ObjectKind.EventNpc       => L("NPC", "NPC", "НПС"),
        ObjectKind.Treasure       => L("Schatz", "Treasure", "Сокровище"),
        ObjectKind.Aetheryte      => L("Ätheryt", "Aetheryte", "Эфирит"),
        ObjectKind.GatheringPoint => L("Sammelpunkt", "Gathering node", "Точка сбора"),
        ObjectKind.EventObj       => L("Objekt", "Object", "Объект"),
        // The game's own class for usable housing furniture (Chocobo-Stall,
        // Briefkasten, Diarium-Pult). "Einrichtung" rather than "Möbel": it also
        // covers the stable and the mailbox, which are not furniture in the
        // everyday sense but are exactly this kind to the game.
        ObjectKind.HousingEventObject => L("Einrichtung", "Furnishing", "Обстановка"),
        ObjectKind.Companion      => L("Begleiter", "Companion", "Спутник"),
        ObjectKind.Retainer       => L("Gehilfe", "Retainer", "Помощник"),
        ObjectKind.Mount          => L("Reittier", "Mount", "Маунт"),
        _                         => kind.ToString(),
    };

    /// <summary>
    /// Stand-in for an object the GAME itself leaves nameless - "Objekt ohne
    /// Namen", "NPC ohne Namen". Says which kind of thing it is and makes clear
    /// that the missing name is the game's, not a failure of the mod (user
    /// decision 2026-08-08). Verified offline the same day: for every nameless
    /// object in the log, the game's own name sheets are empty too.
    /// </summary>
    public static string UnnamedOfKind(ObjectKind kind) => L($"{ObjectKindName(kind)} ohne Namen", $"{ObjectKindName(kind)} with no name", $"{ObjectKindName(kind)} без имени");

    /// <summary>
    /// The two objects the game names with an ICON instead of a word. Both words
    /// are the game's own vocabulary, not an invention of this mod - see
    /// ObjectNameService.IconNamed for where each one is quoted from.
    /// </summary>
    public static string GardenBed => L("Beet", "Garden bed", "Грядка");
    public static string MailBox   => L("Postkasten", "Mailbox", "Почтовый ящик");

    /// <summary>
    /// Appended to an object's name to say which quest it serves: "Zielort für
    /// Narben im Wald". The game calls 1667 different props "Zielort", so the
    /// name alone identifies nothing (user report 2026-08-08).
    /// </summary>
    public static string ForQuest(string quest) => L($" für {quest}", $" for {quest}", $" для задания «{quest}»");

    /// <summary>
    /// Appended to a zone transition to say where it leads: "Ausgang nach
    /// Neu-Gridania".
    /// </summary>
    public static string LeadsToArea(string area) => L($" nach {area}", $" to {area}", $" в {area}");

    /// <summary>
    /// Appended to an object the player has already stood next to: "Truhe 2,
    /// Schatz, schon besucht". In a dungeon several things carry one name, and
    /// which of them one has already dealt with is the thing a sighted player
    /// reads off the room they remember walking through (user wish 2026-08-08).
    /// Leading comma and space, so it slots into the description like the kind.
    /// </summary>
    public static string AlreadyVisited => L(", schon besucht", ", already visited", ", уже посещено");

    /// <summary>Quest hint from a nameplate icon id, or empty for none.</summary>
    public static string QuestMarkerHint(uint iconId) => iconId switch
    {
        0                     => string.Empty,
        >= 71001 and <= 71006 => L("Quest verfügbar", "Quest available", "Задание доступно"),
        >= 71021 and <= 71046 => L("Quest aktiv", "Quest active", "Задание активно"),
        >= 71000 and <= 71999 => L("Quest", "Quest", "Задание"),
        _                     => string.Empty,
    };

    /// <summary>Gathering-node description ("Gathering node" / "&lt;type&gt;, level N").
    /// <paramref name="type"/> is the game-provided node type; may be empty.</summary>
    public static string GatheringNodeFallback => L("Sammelpunkt", "Gathering node", "Точка сбора");
    public static string GatheringNodeDesc(string type, int level) =>
        level > 0
            ? (L($"{type}, Stufe {level}", $"{type}, level {level}", $"{type}, уровень {level}"))
            : type;

    // ── Quest-Ziel-Ansage (zusammengesetzt) ──────────────────────────
    public static string NoAcceptableQuests => L("Keine annehmbaren Quests in der Nähe.", "No available quests nearby.", "Рядом нет доступных заданий.");
    public static string NoQuestGoals       => L("Keine Quest-Ziele. Erst eine Quest annehmen.", "No quest goals. Accept a quest first.", "Целей заданий нет. Сначала возьми задание.");
    public static string StoryPrefix        => L("Story: ", "Story: ", "Сюжет: ");

    /// <summary>
    /// The kind of quest, spoken in front of the quest name. Every known kind is
    /// named, side quests included: silence would leave the player unable to tell
    /// "side quest" from "feature broken" (user 2026-08-06). Only
    /// <see cref="QuestKind.Unknown"/> stays empty - there we have nothing to
    /// back a claim with. Main story keeps the wording players already know from
    /// <see cref="StoryPrefix"/>.
    /// </summary>
    public static string QuestKindPrefix(QuestKind kind) => kind switch
    {
        QuestKind.MainStory  => StoryPrefix,
        QuestKind.Job        => L("Job: ", "Job: ", "Класс: "),
        QuestKind.BeastTribe => L("Freundesvolk: ", "Beast tribe: ", "Племя: "),
        QuestKind.Chronicle  => L("Chronik: ", "Chronicle: ", "Хроника: "),
        QuestKind.SideQuest  => L("Nebenauftrag: ", "Side quest: ", "Побочное задание: "),
        QuestKind.Other      => L("Sonstiges: ", "Other: ", "Прочее: "),
        _                    => string.Empty,
    };
    public static string LevelPrefix(int level) => L($"Stufe {level}, ", $"Level {level}, ", $"Уровень {level}, ");

    // ── Was eine Quest freischaltet ──────────────────────────────────
    //
    // Bei den noch NICHT angenommenen Quests ist die eigentliche Frage "welche
    // davon geben mir etwas?" - die Markierung allein sagt das nicht. Quelle ist
    // das Quest-Blatt: Felder, deren NAME die Sache ausspricht
    // (InstanceContentUnlock, ActionReward, GeneralActionReward, EmoteReward,
    // ClassJobUnlock, SystemReward, OtherReward; im Blatt der Installation
    // tragen 406 von 5373 Zeilen mindestens eines).
    //
    // Die Sätze sind TEILSAETZE ohne Schlusspunkt: sie stehen im Ansage-Satz
    // direkt hinter dem Quest-Namen, wo danach noch Entfernung und Richtung
    // folgen. Ist der Name des Freigeschalteten nicht lesbar, faellt nur der
    // Name weg - "schaltet ein Dungeon frei" bleibt wahr, ein geratener Name
    // waere es nicht.
    public static string QuestUnlocksDungeon(string name) => name.Length > 0
        ? (L($"schaltet das Dungeon '{name}' frei", $"unlocks the dungeon '{name}'", $"открывает подземелье «{name}»"))
        : (L("schaltet ein Dungeon frei", "unlocks a dungeon", "открывает подземелье"));

    public static string QuestUnlocksEmote(string name) => name.Length > 0
        ? (L($"schaltet die Emote '{name}' frei", $"unlocks the emote '{name}'", $"открывает эмоцию «{name}»"))
        : (L("schaltet eine Emote frei", "unlocks an emote", "открывает эмоцию"));

    public static string QuestUnlocksAction(string name) => name.Length > 0
        ? (L($"schaltet die Aktion '{name}' frei", $"unlocks the action '{name}'", $"открывает действие «{name}»"))
        : (L("schaltet eine Aktion frei", "unlocks an action", "открывает действие"));

    public static string QuestUnlocksClassJob(string name) => name.Length > 0
        ? (L($"schaltet '{name}' frei", $"unlocks '{name}'", $"открывает «{name}»"))
        : (L("schaltet eine Klasse oder einen Job frei", "unlocks a class or job", "открывает класс или работу"));

    /// <summary>SystemReward / OtherReward: die Felder sind gesetzt, ihr Inhalt
    /// ist aber nicht aufloesbar - es gibt im Lumina-Stand des Clients kein Blatt
    /// dazu. Also wird gesagt, WAS gemessen ist, und nicht geraten, WAS es ist.</summary>
    public static string QuestUnlocksSomething =>
        L("schaltet etwas Neues frei", "unlocks something new", "открывает что-то новое");
    public static string InArea(string zone)    => L($"im Gebiet {zone}.", $"in the area {zone}.", $"в зоне {zone}.");
    public static string InAnotherArea       => L("in einem anderen Gebiet.", "in another area.", "в другой зоне.");
    public static string NumpadWalksToTransition => L(" Nummernblock 3 läuft zum Übergang.", " Numpad 3 walks to the transition.", " Numpad 3 ведёт к переходу.");

    /// <summary>
    /// Whether the player stands inside the marker's goal circle. A sighted
    /// player sees that circle on the map; without it, a distance like "75 Meter"
    /// says nothing about being in the right place - and on a search leve the
    /// enemies only appear once the player is inside.
    /// </summary>
    public static string InsideGoalCircle => L(", im Zielkreis", ", inside the goal area", ", в круге цели");

    /// <summary>How far the player still is from the EDGE of the goal circle.
    /// <paramref name="distance"/> is already formatted.</summary>
    public static string ToGoalCircle(string distance) =>
        L($", noch {distance} bis zum Zielkreis", $", {distance} to the goal area", $", до круга цели ещё {distance}");

    /// <summary>The "get there via &lt;transition&gt;" clause of a cross-zone quest
    /// announcement, including the count of remaining transitions.</summary>
    public static string RouteViaHop(string hopName, string distance, string direction, int extraHops) =>
        L($" Dorthin über {hopName}, {distance}, {direction}" +
              (extraHops > 0 ? $", danach noch {extraHops} weitere Übergänge." : "."),
          $" Get there via {hopName}, {distance}, {direction}" +
              (extraHops > 0 ? $", then {extraHops} more transitions." : "."),
          $" Туда через {hopName}, {distance}, {direction}" +
              (extraHops > 0 ? $", потом ещё переходов: {extraHops}." : "."));

    // ── Wegpunkte / Gehhilfe / Routen-Ansagen ────────────────────────
    /// <summary>Appended to a marker selection when the real object behind it
    /// was taken as the game target - that is what makes it usable, and the
    /// player has no other way to tell.</summary>
    public static string MarkerTargeted => L("Angezielt.", "Targeted.", "Цель взята.");

    /// <summary>Spoken when the plugin aims the game at the object behind the
    /// current selection by itself - a gathering node, the NPC or prop of a
    /// quest goal, a lever or coffer in a dungeon. Unlike
    /// <see cref="MarkerTargeted"/> it names what was aimed at: the player did
    /// not pick it by hand, so "Targeted." alone would leave them guessing what
    /// the interact key is now pointing at.</summary>
    public static string AimedAt(string name) => L($"Angezielt: {name}.", $"Targeted: {name}.", $"Цель взята: {name}.");

    public static string NoAetherytesFound => L("Keine Ätheryten in diesem Gebiet gefunden.", "No aetherytes found in this area.", "В этой зоне не найдено эфиритов.");
    public static string NoWaypointsFound  => L("Keine Wegpunkte in diesem Gebiet gefunden.", "No waypoints found in this area.", "В этой зоне не найдено путевых точек.");
    public static string NoNavmeshStraightLine => L("Kein Wegenetz, führe in Luftlinie.", "No navmesh, guiding in a straight line.", "Навигационной сетки нет, веду по прямой.");
    public static string ComputingRoute    => L("Weg wird berechnet.", "Computing route.", "Считаю маршрут.");
    public static string NewRoute(string direction) => L($"Neuer Weg: {direction}.", $"New route: {direction}.", $"Новый маршрут: {direction}.");
    public static string ComputingRouteTo(string name) => L($"Berechne Weg zu {name}.", $"Computing route to {name}.", $"Считаю маршрут к {name}.");
    public static string NoNavmeshPlugin   => L("Kein Wegenetz. Das Plugin vnavmesh fehlt oder lädt noch.", "No navmesh. The vnavmesh plugin is missing or still loading.", "Навигационной сетки нет. Плагин vnavmesh отсутствует или ещё загружается.");
    public static string NewFlagMarker(string distance, string compass) =>
        L($"Neue Markierung, {distance}, {compass}.", $"New flag, {distance}, {compass}.", $"Новая метка, {distance}, {compass}.");

    /// <summary>", up"/", down" vertical hint appended to a guide step; "" when level.</summary>
    public static string VerticalUp   => L(", aufwärts", ", up", ", вверх");
    public static string VerticalDown => L(", abwärts", ", down", ", вниз");

    /// <summary>Gesprochen, wenn die Gehhilfe bei einem weit entfernten Ziel auf
    /// eine Zwischenetappe umschaltet, statt sofort auf Luftlinie zu wechseln
    /// (V5.97, Etappen-Strategie bei Netzende weit vor dem Ziel).</summary>
    public static string WalkGuideStaging => L("Ziel weit entfernt, führe in Etappen.", "Destination far away, guiding in stages.", "Цель далеко, веду по этапам.");

    // ── Routen-Vorschau (RouteService.DescribeRoute) ─────────────────
    public static string RoutePracticallyThere(string name) =>
        L($"Weg zu {name}: praktisch am Ziel.", $"Route to {name}: practically there.", $"Маршрут к {name}: практически на месте.");
    public static string RouteHeader(string name, float total) =>
        L($"Weg zu {name}, {total:F0} Meter: ", $"Route to {name}, {total:F0} meters: ", $"Маршрут к {name}, {total:F0} метров: ");
    public static string RouteSegment(float distance, string compass) =>
        L($"{distance:F0} Meter nach {compass}", $"{distance:F0} meters {compass}", $"{distance:F0} метров на {compass}");
    public static string RouteThen => L(", dann ", ", then ", ", затем ");
    public static string RouteAndOn => L(", dann weiter", ", then onward", ", затем дальше");

    /// <summary>Der Hoehenanteil des Weges, angehaengt an die Vorschau. Getrennt
    /// nach Auf und Ab, weil eine Verrechnung die Treppe verschweigen wuerde, ueber
    /// die es hoch und wieder herunter geht.</summary>
    public static string RouteClimb(float up, float down)
    {
        if (up > 0f && down > 0f)
            return L($" Dabei {up:F0} Meter aufwärts und {down:F0} Meter abwärts.", $" Along the way {up:F0} meters up and {down:F0} meters down.", $" По пути {up:F0} метров вверх и {down:F0} метров вниз.");
        if (up > 0f)
            return L($" Dabei {up:F0} Meter aufwärts.", $" Along the way {up:F0} meters up.", $" По пути {up:F0} метров вверх.");
        return L($" Dabei {down:F0} Meter abwärts.", $" Along the way {down:F0} meters down.", $" По пути {down:F0} метров вниз.");
    }

    // ── Datenzentrums-Auswahl (TitleDCWorldMap) ──────────────────────
    public static string DCSelected(string dc, IReadOnlyCollection<string> worlds) =>
        worlds.Count > 0
            ? L($"{dc} ausgewählt. Welten: {string.Join(", ", worlds)}. Zum Bestätigen den Ok-Knopf drücken.",
                $"{dc} selected. Worlds: {string.Join(", ", worlds)}. Press the Ok button to confirm.",
                $"{dc} выбран. Миры: {string.Join(", ", worlds)}. Для подтверждения нажми Ок.")
            : L($"{dc} ausgewählt.", $"{dc} selected.", $"{dc} выбран.");

    // ════════════════════════════════════════════════════════════════
    //  UIReaderService - Fenster-, Listen- und Menue-Ansagen
    //  NOTE: Only the mod's OWN announcement frames are translated here.
    //  Strings that MATCH against the game UI (button labels like "Schließen",
    //  "Bestätigen", journal headers) stay in the game-client language and are
    //  handled by the separate client-language-robustness work, NOT via /acc lang.
    // ════════════════════════════════════════════════════════════════

    // ── Listen / Menue (Social, generische Auswahl) ──────────────────
    /// <summary>List summary: "&lt;selection&gt;, N entries" or "Menu, N entries"
    /// when nothing is selected.</summary>
    public static string ListSummary(string selection, int count) =>
        selection.Length > 0
            ? (L($"{selection}, {count} Einträge", $"{selection}, {count} entries", $"{selection}, {count} записей"))
            : (L($"Menü, {count} Einträge", $"Menu, {count} entries", $"Меню, {count} записей"));

    public static string NoEntries       => L("Keine Einträge", "No entries", "Записей нет");
    public static string NoEntriesSuffix => L(", keine Einträge", ", no entries", ", записей нет");

    /// <summary>", N entries" plus optional ": &lt;selection&gt;", appended to a tab line.</summary>
    public static string ListEntriesSuffix(int count, string selection) =>
        L($", {count} Einträge{(selection.Length > 0 ? $": {selection}" : string.Empty)}",
          $", {count} entries{(selection.Length > 0 ? $": {selection}" : string.Empty)}",
          $", записей: {count}{(selection.Length > 0 ? $": {selection}" : string.Empty)}");

    public static string SocialTabHeader(string label, int index, int total) =>
        L($"{label}, Registerkarte {index} von {total}", $"{label}, tab {index} of {total}", $"{label}, вкладка {index} из {total}");

    /// <summary>Character window (key C) tab: Attributes / Profile / Classes / Reputation.</summary>
    public static string CharacterTabHeader(string label, int index, int total) =>
        SocialTabHeader(label, index, total);

    /// <summary>
    /// Character window, reputation tab with no allied society unlocked:
    /// commendations and allowances (labels from the window), then the empty list.
    /// </summary>
    public static string CharacterReputeEmpty(string mvpLabel, string mvpValue, string allowLabel, string allowValue) =>
        IsGerman
            ? $"{mvpLabel}: {mvpValue}. {allowLabel}: {allowValue}. Keine Freundesvölker."
            : $"{mvpLabel}: {mvpValue}. {allowLabel}: {allowValue}. No allied societies.";

    /// <summary>Fallback when a Character tab radio has no readable label yet.</summary>
    public static string CharacterTabFallback(int zeroBasedIndex) => zeroBasedIndex switch
    {
        0 => L("Attribute", "Attributes", "Характеристики"),
        1 => L("Profil", "Profile", "Профиль"),
        2 => L("Klassen und Jobs", "Classes and Jobs", "Классы и профессии"),
        3 => L("Ansehen", "Reputation", "Репутация"),
        _ => L($"Registerkarte {zeroBasedIndex + 1}", $"tab {zeroBasedIndex + 1}", $"Вкладка {zeroBasedIndex + 1}"),
    };

    public static string OnlineWindowPrefix(string rest) =>
        L($"Online-Fenster. {rest}", $"Online window. {rest}", $"Окно онлайн. {rest}");

    // ── Text-Eingabe-Echo (beim Tippen) ──────────────────────────────
    public static string InputEmpty => L("leer", "empty", "пусто");
    public static string Deleted(string removed) => L($"{removed} gelöscht", $"{removed} deleted", $"{removed} удалено");

    // ── Benachrichtigung (ActivateNotification) ──────────────────────
    public static string NoOpenNotification => L("Keine offene Benachrichtigung.", "No open notification.", "Открытых уведомлений нет.");
    public static string NotificationNotResponding => L("Benachrichtigung reagiert nicht.", "Notification not responding.", "Уведомление не отвечает.");

    // ── ContentsTutorial-Popup (Freischaltungen) ─────────────────────
    // NOTE: The actual close-button match ("Schließen") lives in the service and
    // stays in the game-client language (Teil 2), these are the spoken frames.
    public static string PageOf(int current, int total) =>
        L($" Seite {current} von {total}.", $" Page {current} of {total}.", $" Страница {current} из {total}.");

    /// <summary>
    /// The window's own page indicator, passed through as it reads ("1/2").
    /// Used where the game already formats it and only the word is missing.
    /// </summary>
    public static string PageLabel(string page) =>
        L($"Seite {page}", $"Page {page}", $"Страница {page}");

    /// <summary>Next page, for windows whose paging button carries no text.</summary>
    public static string NextPage => L("Weiter", "Next", "Дальше");

    /// <summary>
    /// A control that exists but is switched off right now - a paging button on
    /// the first page, for instance. Without this the focus lands on a button
    /// that looks like any other and the player presses into the void, never
    /// learning why nothing happens.
    /// </summary>
    public static string ControlUnavailable(string label) =>
        L($"{label}, nicht verfügbar", $"{label}, unavailable", $"{label}, недоступно");
    public static string EnterCloses    => L(" Enter schließt.", " Press Enter to close.", " Enter закрывает.");
    public static string EnterPagesOn   => L(" Enter blättert weiter.", " Press Enter to continue.", " Enter листает дальше.");
    public static string Closed         => L("Geschlossen.", "Closed.", "Закрыто.");
    public static string CloseButtonNotResponding => L("Schließen-Knopf reagiert nicht.", "Close button not responding.", "Кнопка закрытия не отвечает.");
    public static string NextButtonNotResponding  => L("Weiter-Knopf reagiert nicht.", "Next button not responding.", "Кнопка Дальше не отвечает.");

    // ── Bestiarium (MonsterNote) ─────────────────────────────────────
    public static string BestiaryNotOpen   => L("Bestiarium ist nicht geöffnet.", "The bestiary is not open.", "Бестиарий не открыт.");
    public static string BestiaryListNotFound => L("Bestiarium-Liste nicht gefunden.", "Bestiary list not found.", "Список бестиария не найден.");
    public static string NoMonstersInList  => L("Keine Monster in dieser Liste.", "No monsters in this list.", "В этом списке нет монстров.");
    public static string LivesIn(string habitat) => L($", lebt in {habitat}", $", lives in {habitat}", $", водится: {habitat}");
    public static string BestiaryOverview(int count, string rows) =>
        L($"Bestiarium, {count} Monster. {rows}", $"Bestiary, {count} monsters. {rows}", $"Бестиарий, {count} монстров. {rows}");
    /// <summary>A rank picker row: which class's log, which rank, and how many of its ten entries are done.</summary>
    public static string BestiaryRankRow(string className, string rank, int done, int total)
    {
        var body = done >= total
            ? (L($"Rang {rank}, alle {total} Einträge erledigt", $"Rank {rank}, all {total} entries complete", $"Ранг {rank}, все {total} записей выполнены"))
            : (L($"Rang {rank}, {done} von {total} Einträgen erledigt", $"Rank {rank}, {done} of {total} entries done", $"Ранг {rank}, выполнено {done} из {total} записей"));
        return string.IsNullOrEmpty(className) ? body : $"{className}, {body}";
    }

    /// <summary>Class / company tab of the hunting log, with the rank currently shown.</summary>
    public static string BestiaryClassTab(string className, int rank) =>
        L($"{className}, Rang {rank}", $"{className}, rank {rank}", $"{className}, ранг {rank}");

    // ── Gegenstand abliefern (Request / delivery) ────────────────────
    // "Hand Over" is the EN client's button; verify against an EN dump in Teil 2.
    public static string DeliveryOpen => L("Gegenstand abliefern. Drücke Strg F3 für die passenden Gegenstände, dann auswählen und Übergeben.", "Hand over item. Press Ctrl F3 for the matching items, then select and Hand Over.", "Сдать предмет. Нажми Ctrl F3, чтобы найти подходящие предметы, потом выбери и нажми Сдать.");
    public static string DeliveryItems(IReadOnlyList<string> items) => items.Count switch
    {
        0 => L("Keine passenden Gegenstände im Beutel gefunden.", "No matching items found in your bag.", "В сумке нет подходящих предметов."),
        1 => L($"Ein passender Gegenstand: {items[0]}. Auswählen und dann Übergeben drücken.", $"One matching item: {items[0]}. Select it, then press Hand Over.", $"Подходящий предмет один: {items[0]}. Выбери его и нажми Сдать."),
        _ => L($"{items.Count} passende Gegenstände: {string.Join(", ", items)}. Auswählen und dann Übergeben drücken.",
               $"{items.Count} matching items: {string.Join(", ", items)}. Select one, then press Hand Over.",
               $"{items.Count} подходящих предметов: {string.Join(", ", items)}. Выбери один и нажми Сдать."),
    };

    // ── Handel zwischen Spielern (Addon Trade) ───────────────────────
    public static string TradeYou => L("Du", "You", "Ты");
    public static string TradeOther => L("Die Gegenseite", "The other side", "Другая сторона");
    public static string TradeNothing => L("nichts, 0 Gil", "nothing, 0 Gil", "ничего, 0 гил");
    public static string TradeGil(int amount) =>
        AmountWithLabel(amount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Loc.IsRussian ? "гил" : "Gil");
    public static string TradeUnknownItem(uint id) =>
        L($"Gegenstand {id}", $"item {id}", $"предмет {id}");
    public static string TradeOpened(string partner, string theirs, string mine) =>
        string.IsNullOrWhiteSpace(partner)
            ? L($"Handel. Die Gegenseite bietet {theirs}. Du bietest {mine}.",
                $"Trade. The other side offers {theirs}. You offer {mine}.",
                $"Обмен. Другая сторона предлагает {theirs}. Ты предлагаешь {mine}.")
            : L($"Handel mit {partner}. {partner} bietet {theirs}. Du bietest {mine}.",
                $"Trade with {partner}. {partner} offers {theirs}. You offer {mine}.",
                $"Обмен с {partner}. {partner} предлагает {theirs}. Ты предлагаешь {mine}.");
    public static string TradeTheirOffer(string partner, string offer) =>
        string.IsNullOrWhiteSpace(partner)
            ? L($"Die Gegenseite bietet jetzt {offer}.",
                $"The other side now offers {offer}.",
                $"Другая сторона теперь предлагает {offer}.")
            : L($"{partner} bietet jetzt {offer}.",
                $"{partner} now offers {offer}.",
                $"{partner} теперь предлагает {offer}.");
    public static string TradeMyOffer(string offer) =>
        L($"Dein Angebot: {offer}.", $"Your offer: {offer}.", $"Твоё предложение: {offer}.");
    public static string TradeLocked(string who, bool self) =>
        self
            ? L("Du hast bestätigt.", "You have confirmed.", "Ты подтвердил.")
            : L($"{who} hat bestätigt.", $"{who} has confirmed.", $"{who} подтвердил.");
    public static string TradeWaiting(string who, bool self) =>
        self
            ? L("Du wartest auf die Bestätigung.", "You are waiting for confirmation.", "Ты ждёшь подтверждения.")
            : L($"{who} wartet auf die Bestätigung.", $"{who} is waiting for confirmation.", $"{who} ждёт подтверждения.");
    public static string TradeFinal(string who, bool self) =>
        self
            ? L("Du hast den Handel abgeschlossen.", "You have finished the trade.", "Ты завершил обмен.")
            : L($"{who} hat den Handel abgeschlossen.", $"{who} has finished the trade.", $"{who} завершил обмен.");
    public static string TradeUnlocked(string who, bool self) =>
        self
            ? L("Du hast die Bestätigung aufgehoben.", "You took the confirmation back.", "Ты снял подтверждение.")
            : L($"{who} hat die Bestätigung aufgehoben.", $"{who} took the confirmation back.", $"{who} снял подтверждение.");
    public static string TradeRequestPending =>
        L("Die Handelsanfrage läuft noch.", "The trade request is still pending.", "Запрос на обмен ещё ждёт ответа.");
    public static string TradeEnded =>
        L("Der Handel ist zu Ende.", "The trade has ended.", "Обмен закончился.");

    // ── Zufaelliges Aussehen (CharaMake RandomLook) ──────────────────
    public static string NoAppearanceWindow => L("Kein Aussehen-Fenster offen. Nur im Schritt Aussehen der Charaktererschaffung.", "No appearance window open. Only during the Appearance step of character creation.", "Окно внешности не открыто. Только на шаге внешности при создании персонажа.");
    public static string RandomAppearanceNotFound => L("Knopf Zufälliges Aussehen nicht gefunden.", "Random appearance button not found.", "Кнопка Случайная внешность не найдена.");
    public static string RandomAppearanceNotResponding => L("Knopf Zufälliges Aussehen reagiert nicht.", "Random appearance button not responding.", "Кнопка Случайная внешность не отвечает.");
    public static string RandomAppearancePressed => L("Zufälliges Aussehen gedrückt.", "Random appearance pressed.", "Случайная внешность нажата.");

    // ── Seitenwechsel / Reiter (generisch) ───────────────────────────
    /// <summary>Konfigurationsseite mit der Anzahl ihrer Einstellungen. Die Zahl
    /// ist die Antwort auf eine echte Frage des Users (2026-08-18): die Seite
    /// meldete sich nur mit ihrer ersten Ueberschrift, die zufaellig genauso
    /// heisst wie die erste Einstellung darunter — "ich frage mich obs noch
    /// andere Menuepunkte ausser Grafik-Voreinstellungen gibt". Ein sehender
    /// Spieler sieht die ganze Seite auf einen Blick; die Zahl ist das
    /// Gegenstueck dazu.</summary>
    public static string ConfigPageWithCount(string heading, int count) =>
        L($"{heading}, {count} {(count == 1 ? "Einstellung" : "Einstellungen")}",
          $"{heading}, {count} {(count == 1 ? "setting" : "settings")}",
          $"{heading}, настроек: {count}");

    /// <summary>Page switched while the cursor is still on its tab. The game
    /// needs a second confirm to move the cursor into the settings (log
    /// 2026-10-10); a sighted player sees the cursor stay on the tab.</summary>
    public static string ConfigPageConfirmAgain(string page) =>
        IsGerman
            ? $"{page}. Erneut bestätigen für die Einstellungen."
            : $"{page}. Confirm again to enter the settings.";

    /// <summary>Footer button "Voreinstellung" of the system configuration.
    /// The game only resets after a yes/no question ("Alle Einstellungen auf
    /// Voreinstellung zurücksetzen?"), and not just for the open tab
    /// (disassembly, docs/game-api.md). The button itself shows only its name.</summary>
    public static string ConfigResetButton(string label) =>
        IsGerman
            ? $"{label}. Setzt nach einer Rückfrage alle Einstellungen auf die Vorgabe des Spiels zurück."
            : $"{label}. Resets all settings to the game's defaults after a confirmation.";

    public static string TabPressedNoPageChange => L("Reiter gedrückt, aber kein Seitenwechsel erkannt.", "Tab pressed, but no page change detected.", "Вкладка нажата, но смены страницы не произошло.");
    public static string TabNotResponding => L("Reiter reagiert nicht.", "Tab not responding.", "Вкладка не отвечает.");

    // ── HUD-Fokus (Numpad1, PAD_HUDFOCUS) ───────────────────────────
    // Numpad1 cycles the cursor through these HUD areas (log 2026-10-11
    // 13:11-13:32: JobHudNotice -> ScenarioTree -> ChatLog -> _ToDoList ->
    // _NaviMap). A sighted player sees WHERE the cursor sits; the names below
    // say it. Wording chosen by the user (Chat, Mini-Map, Job-Hinweis).
    public static string HudRegionJobNotice => IsGerman ? "Job-Hinweis" : "Job notice";
    public static string HudRegionScenario  => IsGerman ? "Szenario-Leitfaden" : "Scenario guide";
    public static string HudRegionChat      => "Chat";
    public static string HudRegionDutyList  => IsGerman ? "Auftragsliste" : "Duty list";
    public static string HudRegionMiniMap   => IsGerman ? "Mini-Map" : "Mini-map";

    /// <summary>Scenario guide entry with what kind of quest it is: the game's
    /// heading for the main scenario row, the journal genre for the job quest
    /// row ("Mönch-Jobaufträge: Ätherische Harmonie").</summary>
    public static string ScenarioTreeEntry(string kind, string quest) => $"{kind}: {quest}";

    // Mini-map elements without text or tooltip. Measured 2026-10-11 13:41:
    // NUM0 on the upper button raised the map's zoom value (1.25 -> 1.5), on
    // the lower one lowered it (1.5 -> 1.25).
    public static string MiniMapZoomIn  => IsGerman ? "Hineinzoomen, Knopf" : "Zoom in, button";
    public static string MiniMapZoomOut => IsGerman ? "Herauszoomen, Knopf" : "Zoom out, button";

    /// <summary>An icon button in a HUD area, named by the game's own tooltip
    /// text ("Chatlog-Einstellungen, Knopf").</summary>
    public static string HudButton(string label) =>
        IsGerman ? $"{label}, Knopf" : $"{label}, button";

    /// <summary>The chat input field under the HUD cursor, with the channel a
    /// message would go to ("Kanal-Eingabe, Sagen"). Wording chosen by the user
    /// 2026-10-11 - "Chat-Eingabe" after the area name "Chat" said Chat twice.</summary>
    public static string HudChannelInput(string channel) =>
        channel.Length == 0
            ? (IsGerman ? "Kanal-Eingabe" : "Channel input")
            : (IsGerman ? $"Kanal-Eingabe, {channel}" : $"Channel input, {channel}");

    /// <summary>The chat window switched its tab while the cursor is in it
    /// ("Reiter Kampf, 2 von 3").</summary>
    public static string ChatLogTab(string name, int index, int count) =>
        IsGerman ? $"Reiter {name}, {index} von {count}" : $"Tab {name}, {index} of {count}";

    /// <summary>The message selected in a chat message panel with its place in
    /// the tab ("vnavmesh v1.2.3.14 geladen., 15 von 15"). An empty message is an
    /// empty line in the chat (measured 2026-10-11 15:06) and is said as such.
    /// Position wanted by the user 2026-10-11.</summary>
    public static string ChatPanelMessage(string message, int index, int count)
    {
        var body = message.Length > 0 ? message : (IsGerman ? "Leere Zeile" : "Empty line");
        return IsGerman ? $"{body}, {index} von {count}" : $"{body}, {index} of {count}";
    }

    /// <summary>The chat panel's selection could not be matched to a message
    /// (stored offset no longer fits, e.g. after a game patch).</summary>
    public static string ChatPanelUnreadable =>
        IsGerman ? "Chat-Meldung nicht lesbar" : "Chat message unreadable";

    /// <summary>Weather icon of the mini-map; the weather name is the game's
    /// own mouse-over text ("Regnerisch").</summary>
    public static string MiniMapWeather(string weather) =>
        IsGerman ? $"Wetter: {weather}" : $"Weather: {weather}";

    /// <summary>"{region}, {text}" when the cursor enters a HUD area; the
    /// region alone when the focused element has no text of its own.</summary>
    public static string HudRegionWith(string region, string text) =>
        string.IsNullOrEmpty(text) ? region : $"{region}, {text}";

    /// <summary>A check box: "{label}, Schalter, an/aus".</summary>
    public static string SwitchWithState(string label, bool on) =>
        $"{label}, {SwitchControl}, {(on ? StateOn : StateOff)}";

    // ── Datenzentrum / Gamepad / Uebung / Menue ──────────────────────
    public static string ChooseDataCenter => L("Datenzentrum wählen.", "Choose a data center.", "Выбери дата-центр.");
    public static string GamepadCalibration => L("Gamepad-Kalibrierung. Escape zum Schließen.", "Gamepad calibration. Press Escape to close.", "Калибровка геймпада. Escape закрывает.");
    public static string ExerciseStarted => L("Übung gestartet.", "Exercise started.", "Упражнение запущено.");
    public static string BeginButtonNotResponding => L("Beginnen-Knopf reagiert nicht.", "Begin button not responding.", "Кнопка Начать не отвечает.");
    public static string NoActiveMenu => L("Kein aktives Menü.", "No active menu.", "Активного меню нет.");

    // ── Dump (/acc dump) ─────────────────────────────────────────────
    public static string NoActiveAddonToDump => L("Kein aktives Addon für Dump gefunden.", "No active addon found to dump.", "Не нашла активного окна для дампа.");
    public static string NoAddonName => L("Kein Addon-Name. Beispiel: /acc dump TitleDCWorldMap", "No addon name. Example: /acc dump TitleDCWorldMap", "Нет имени окна. Пример: /acc dump TitleDCWorldMap");
    public static string DumpFileError => L("Dump nur im Dalamud-Log. Datei-Fehler.", "Dump only in the Dalamud log. File error.", "Дамп только в логе Dalamud. Файл не записался.");
    public static string UnknownWindowDumped(int count) =>
        L($"Kein bekanntes Fenster. {count} sichtbare Fenster gedumpt, Liste im Log.", $"No known window. Dumped {count} visible windows, list in the log.", $"Знакомого окна нет. Сохранила {count} видимых окон, список в логе.");

    // ── Zusammengesetzte Ansagen (UIReader Etappe 2) ─────────────────
    /// <summary>" item: " / " items: " count label for a gathered/read item list.</summary>
    public static string ItemsCountLabel(int count) =>
        L(count == 1 ? " Gegenstand: " : " Gegenstaende: ",
          count == 1 ? " item: " : " items: ",
          count == 1 ? " предмет: " : " предметов: ");

    /// <summary>The word "Level" / "Stufe" - used both standalone and to expand
    /// the game's abbreviated level label.</summary>
    public static string LevelWord => L("Stufe", "Level", "Уровень");
    public static string LevelSuffix(int level) => L($", Stufe {level}", $", level {level}", $", уровень {level}");
    public static string NameWithLevel(string name, int level) =>
        L($"{name}, Stufe {level}", $"{name}, level {level}", $"{name}, уровень {level}");
    public static string AmountLabel(string yield) => L($"Menge {yield}", $"Amount {yield}", $"Количество: {yield}");
    public static string UnknownItem(uint iconId) =>
        L($"Unbekannter Gegenstand, Icon {iconId}", $"Unknown item, icon {iconId}", $"Неизвестный предмет, иконка {iconId}");

    // ── Konfig-Steuerelemente (Slider / Dropdown / Eingabefeld) ──────
    public static string SliderDesc(string label, string value, int min, int max) =>
        L($"{label}, Regler, {value}, von {min} bis {max}.", $"{label}, slider, {value}, from {min} to {max}.", $"{label}, ползунок, {value}, от {min} до {max}.");
    // Short form for 0..100 percentage sliders (volumes): the "%" already implies
    // the range, so drop "slider" and "from 0 to 100" - the long form got cut off
    // by the next control while navigating quickly (user report 2026-07-27).
    public static string SliderPercent(string label, string value) =>
        IsGerman ? $"{label}, {value} %" : $"{label}, {value}%";
    /// <summary>Slider whose two ends are named on screen ("Bei Kamera" /
    /// "Bei Charakter"): the value plus what its ends mean.</summary>
    public static string SliderWithEnds(string valueSpeech, string minEnd, string maxEnd) =>
        IsGerman
            ? $"{valueSpeech}, von {minEnd} bis {maxEnd}"
            : $"{valueSpeech}, from {minEnd} to {maxEnd}";
    public static string DropdownDesc(string label, string value) =>
        L($"{label}, Auswahlliste, {value}.", $"{label}, dropdown, {value}.", $"{label}, выпадающий список, {value}.");
    /// <summary>One option while stepping through an OPENED drop-down. Names the
    /// stored choice, which a sighted player sees highlighted in the list.</summary>
    public static string DropdownOption(string option, int index, int count, bool selected) =>
        L($"{option}, {index} von {count}{(selected ? ", ausgewählt" : "")}",
          $"{option}, {index} of {count}{(selected ? ", selected" : "")}",
          $"{option}, {index} из {count}{(selected ? ", выбрано" : "")}");
    // ── Zur Wegrichtung drehen (Numpad5) ─────────────────────────────
    /// <summary>Spoken after the player was turned towards the guide point.</summary>
    public static string FaceAligned(string distance) =>
        L($"Ausgerichtet. {distance} geradeaus.", $"Aligned. {distance} straight ahead.", $"Направление взято. {distance} прямо.");

    /// <summary>No guide, browser destination, game target or active walk to read.</summary>
    public static string FaceNoRoute =>
        L("Kein Ziel gewählt. Wähle ein Objekt oder ein Ziel in der Navigationsliste.",
          "No target selected. Select an object or a destination in the navigation list.",
          "Цель не выбрана. Выбери объект или цель в списке навигации.");

    public static string TargetSameHorizontalPosition =>
        L("an derselben horizontalen Position", "at the same horizontal position",
          "в той же точке по горизонтали");

    /// <summary>Guide point and player are on the same spot - no direction to turn to.</summary>
    public static string FaceAlreadyThere =>
        L("Du stehst schon am Wegpunkt.", "You are already at the waypoint.", "Ты уже стоишь на путевой точке.");

    /// <summary>Stand-in when no label text can be found next to a control.</summary>
    public static string NoLabel => L("Ohne Beschriftung", "Unlabelled", "Без подписи");

    /// <summary>The browsed history category is a real chat channel, but its
    /// internal number has not been measured yet, so the mod will not switch to
    /// it rather than risk sending into the wrong channel.</summary>
    public static string ChannelNotAvailable(string channel) =>
        L($"Kanal {channel} kann noch nicht gesetzt werden.", $"Channel {channel} cannot be set yet.", $"Канал {channel} пока нельзя установить.");

    /// <summary>Browsing the tell history, but no message carries a player the
    /// mod could answer.</summary>
    public static string NoTellPartner =>
        L("Kein Flüster-Partner zum Antworten.", "No tell partner to answer.", "Нет собеседника для ответа шёпотом.");

    /// <summary>The game refused the tell target - said out loud, because a
    /// silent failure would look like the message is on its way.</summary>
    public static string TellTargetFailed(string target) =>
        L($"Flüstern an {target} nicht möglich.", $"Cannot set tell target {target}.", $"Шепнуть {target} не получилось.");

    /// <summary>No player payload on the focused chat-history line.</summary>
    public static string ChatPlayerNone =>
        L("Diese Nachricht hat keinen Spieler-Absender.", "This message has no player sender.", "У этого сообщения нет отправителя-игрока.");

    /// <summary>Context menu opened for the chat sender.</summary>
    public static string ChatPlayerMenuOpened(string name) =>
        L($"Menü für {name}.", $"Menu for {name}.", $"Меню: {name}.");

    /// <summary>Sender not in ObjectTable / party HUD / social lists.</summary>
    public static string ChatPlayerNotFound(string name) =>
        L($"{name} nicht gefunden — nicht geladen und nicht in Freunde, Gruppe oder FG.", $"{name} not found — not loaded and not in friends, party, or free company.", $"{name} не найден: не загружен и его нет ни в друзьях, ни в отряде, ни в содружестве.");

    /// <summary>Found in a social list in another zone; menu needs a live object.</summary>
    public static string ChatPlayerElsewhere(string name, string zone) =>
        L($"{name} gemeldet in {zone}. Menü und Laufen brauchen ihn hier geladen.", $"{name} reported in {zone}. Menu and walk need them loaded here.", $"{name} числится в {zone}. Для меню и ходьбы он должен быть загружен здесь.");

    /// <summary>Social list had a location id the sheets do not name.</summary>
    public static string ChatPlayerZoneUnknown =>
        L("unbekanntem Gebiet", "an unknown area", "неизвестной области");

    public static string InputFieldValue(string typed) =>
        typed.Length > 0
            ? (L($"Eingabefeld: {typed}", $"Input field: {typed}", $"Поле ввода: {typed}"))
            : (L("Eingabefeld, leer", "Input field, empty", "Поле ввода, пусто"));

    /// <summary>
    /// An input field that carries no label of its own, named by the control that
    /// says what it is for.
    ///
    /// <para>
    /// Gebaut fuer die Spielersuche: das Namensfeld hat keine eigene Beschriftung,
    /// und was hineingehoert, entscheidet der ausgewaehlte Knopf daneben
    /// (Vorname / Nachname). Ohne diesen Namen sagte das Feld nur "5/15, Azumi" -
    /// ein Zaehler und ein Wort, aber nicht, wonach ueberhaupt gesucht wird.
    /// </para>
    /// </summary>
    public static string NamedInputFieldValue(string label, string typed) =>
        typed.Length > 0
            ? (L($"{label}, Eingabefeld: {typed}", $"{label}, input field: {typed}", $"{label}, поле ввода: {typed}"))
            : (L($"{label}, Eingabefeld, leer", $"{label}, input field, empty", $"{label}, поле ввода, пусто"));

    // ── Zahl mit ihrer Beschriftung ──────────────────────────────────
    /// <summary>
    /// A number followed by what it counts: "49.457 Gil",
    /// "1.652/10.000 Legionstaler", "350 Errungenschaftspunkte". Used wherever
    /// the game shows a bare figure next to an icon and the word comes from the
    /// game itself (currency rows, the achievement window header).
    ///
    /// The order is the user's decision (2026-08-16), not a default - the name
    /// goes BEHIND the number. Both halves are the game's own words in the
    /// CLIENT language, so this format adds no words of its own and reads the
    /// same in both mod languages.
    /// </summary>
    public static string AmountWithLabel(string amount, string label) => $"{amount} {label}";

    /// <summary>
    /// Attribute entry in the character window: label first, then its value
    /// ("Stärke 246"). Both parts come from the game in the client language,
    /// so this format adds no words of its own.
    /// </summary>
    public static string LabelWithValue(string label, string value) => $"{label} {value}";

    /// <summary>
    /// One line of the character profile tab ("Anfangsstadt: Ul'dah",
    /// "Staatliche Gesellschaft: Bruderschaft der Morgenviper, Zweiter Novize").
    /// Heading and value both come from the game in the client language.
    /// </summary>
    public static string ProfileEntry(string heading, string value) => $"{heading}: {value}";

    /// <summary>The profile cursor could not move the game's focus onto a button.</summary>
    public static string ProfileFocusFailed => IsGerman
        ? "Knopf konnte nicht angewählt werden."
        : "Could not select the button.";

    /// <summary>
    /// Class entry in the character window ("Zimmerer, Stufe 7"). The level is
    /// passed as the game shows it, not parsed.
    /// </summary>
    public static string ClassWithLevel(string name, string level) =>
        IsGerman ? $"{name}, Stufe {level}" : $"{name}, level {level}";

    // ── Belohnungs-Zeile (JournalResult) ─────────────────────────────
    // Currency type is only a UI image, so the mod labels amounts by position.
    public static string[] RewardCurrencyLabels =>
        Loc.IsRussian ? new[] { "Опыт", "Гил" } : IsGerman ? new[] { "Erfahrung", "Gil" } : new[] { "EXP", "Gil" };
    public static string MoreReward => L("weitere Vergütung", "further reward", "дополнительная награда");
    /// <summary>Prefix spoken in front of the whole quest-completion reward summary.</summary>
    public static string RewardPrefix => L("Belohnung: ", "Reward: ", "Награда: ");
    /// <summary>A reward item with a quantity: German "&lt;qty&gt; mal &lt;name&gt;",
    /// English just "&lt;qty&gt; &lt;name&gt;" (no "times").</summary>
    public static string RewardItemQuantity(string qty, string name) =>
        L($"{qty} mal {name}", $"{qty} {name}", $"{name}, {qty} штук");
    /// <summary>A reward item followed by its description - name first, then the
    /// description, like the ability tooltips (period so the reader pauses).</summary>
    public static string RewardItemWithDescription(string label, string description) =>
        $"{label}. {description}";

    /// <summary>The tooltip description spoken on its own after the focus has
    /// dwelled on an inventory item or a character attribute (the name was already announced when the
    /// focus landed) - prefixed so the user knows what is being read.</summary>
    /// <summary>Spoken when a skill carries no tooltip text in the sheets -
    /// without it the numpad-5 description key would look like a stuck menu.</summary>
    public static string SkillDescriptionMissing(string name) =>
        L($"Für {name} ist keine Beschreibung hinterlegt.", $"No description is stored for {name}.", $"Для {name} описание не записано.");

    public static string ItemDescription(string description) =>
        L($"Beschreibung: {description}", $"Description: {description}", $"Описание: {description}");

    /// <summary>
    /// What a row in an exchange window costs, appended to the item name. The
    /// currency is already inflected by the caller from the game's own Singular /
    /// Plural sheet columns, so it is inserted verbatim.
    ///
    /// Without a resolved currency only the bare number is spoken: an invented
    /// unit ("2 Marken") would be worse than none, because the same window trades
    /// certificates, seals, tokens and coins.
    /// </summary>
    public static string ShopPrice(uint count, string currency) =>
        currency.Length > 0
            ? (L($", für {count} {currency}", $", for {count} {currency}", $", за {count} {currency}"))
            : (L($", Preis {count}", $", price {count}", $", цена {count}"));

    /// <summary>How many of the currency the player holds, appended after the
    /// price. Only spoken when the number actually changed - see the caller.</summary>
    public static string ShopOwned(int owned) =>
        L($", du hast {owned}", $", you have {owned}", $", у тебя {owned}");

    /// <summary>Spoken once per opened gil shop, after the first row: the
    /// quantity field sits to the LEFT of the row and nothing on the row itself
    /// says it exists (user 2026-10-05).</summary>
    public static string ShopQuantityHint =>
        IsGerman ? "Zum Ändern der Menge nach links." : "To change the quantity, move left.";

    /// <summary>Appended to a shop row whose quantity field holds more than 1:
    /// the row's price is then the TOTAL for that many (measured 2026-10-05:
    /// "112, Heiltrank" at quantity 4 and 28 Gil each).</summary>
    public static string ShopRowQuantity(int value) =>
        IsGerman ? $", Menge {value}" : $", quantity {value}";

    /// <summary>The quantity field of a shop row while it is NOT being edited,
    /// with the key that starts editing (NUM0 = confirm, game-api.md "Menüs").</summary>
    public static string ShopQuantityField(int value) =>
        IsGerman ? $"Menge {value}, zum Ändern Numpad 0" : $"Quantity {value}, Numpad 0 to change";

    /// <summary>The quantity field while editing: the value, then which digit
    /// the arrows step - ones or tens. <paramref name="step"/> is the field's own
    /// digit multiplier; any other value names no digit rather than guess one.</summary>
    public static string ShopQuantityEditing(int value, int step) => step switch
    {
        1  => IsGerman ? $"{value}, Einer"  : $"{value}, ones",
        10 => IsGerman ? $"{value}, Zehner" : $"{value}, tens",
        _  => value.ToString(),
    };

    // ── Inventar-Reiter (Inventory) ──────────────────────────────────
    /// <summary>The active inventory bag tab, announced on switch. The label is
    /// the game's own tab number ("1".."4").</summary>
    public static string InventoryTab(string label) =>
        L($"Tasche {label}", $"Bag {label}", $"Сумка {label}");
    /// <summary>Fallback for an inventory tab the game leaves unlabeled - so the
    /// user still hears that focus reached a tab, without inventing a number.</summary>
    public static string InventoryTabOther =>
        L("Inventar, weiterer Reiter", "Inventory, other tab", "Инвентарь, другая вкладка");

    // ── Keybind-Zeile (Config) ───────────────────────────────────────
    public static string KeyBindingLine(string label, IReadOnlyList<string> keys) =>
        keys.Count > 0
            ? L($"{label}, Taste {string.Join(", ", keys)}", $"{label}, key {string.Join(", ", keys)}",
                $"{label}, клавиша {string.Join(", ", keys)}")
            : (L($"{label}, keine Taste", $"{label}, no key", $"{label}, клавиша не задана"));

    // ── Anfaenger-Arena (BeginnersMansionProblem) ────────────────────
    // "Beginner's Arena" is the EN content name; verify against an EN dump (Teil 2).
    public static string ArenaTitle => L("Anfänger-Arena", "Beginner's Arena", "Арена новичков");
    public static string ArenaExercise(string exercise) =>
        L($". Übung: {exercise}", $". Exercise: {exercise}", $". Упражнение: {exercise}");
    public static string ArenaEnterBegins => L(". Enter beginnt.", ". Press Enter to begin.", ". Нажми Enter, чтобы начать.");

    // ── Benachrichtigung aktivieren ──────────────────────────────────
    public static string Activating(string text) => L($"Aktiviere: {text}", $"Activating: {text}", $"Включаю: {text}");
    public static string NotificationActivated => L("Benachrichtigung aktiviert", "Notification activated", "Уведомление включено");

    // ════════════════════════════════════════════════════════════════
    //  CombatService / VitalsService - Kampf, Vitalwerte, Level
    // ════════════════════════════════════════════════════════════════
    public static string NotLoggedIn => L("Nicht eingeloggt.", "Not logged in.", "Вход в игру не выполнен.");
    public static string CombatStart => L("Kampf.", "Combat.", "Бой.");
    public static string CombatEnd => L("Kampf vorbei.", "Combat over.", "Бой окончен.");
    public static string AoeWarningOn  => L("Flächenwarnung an.", "Area warning on.", "Предупреждение о зонах включено.");
    public static string AoeWarningOff => L("Flächenwarnung aus.", "Area warning off.", "Предупреждение о зонах выключено.");

    /// <summary>
    /// Bar fill as a whole percent - the same reading a sighted player takes off
    /// the bar, which is why HP/MP/GP are announced this way and not as raw
    /// numbers (user decision 2026-08-07).
    /// <para>
    /// Floored, so "50 Prozent" never means "a hair under half". The one
    /// exception is the bottom: 5 of 5000 HP floors to 0, and "HP 0 Prozent"
    /// would sound like death - anything above zero therefore reports at
    /// least 1 percent. Zero is reserved for an empty bar.
    /// </para></summary>
    private static int Percent(uint cur, uint max)
    {
        if (max == 0) return 0;
        var percent = VitalPercent.Floor(cur, max);
        return percent == 0 && cur > 0 ? 1 : percent;
    }

    /// <summary>Eigene HP: als ZAHL, weil das Spiel sie als Zahl anzeigt.
    /// Das Ziel behaelt den Prozentwert (<see cref="TargetHpSentence"/>) - dort
    /// zeigt das Spiel nie eine Zahl an.</summary>
    public static string HpSentence(uint cur, uint max) =>
        L($"HP: {cur} von {max}.", $"HP: {cur} of {max}.", $"Жизнь: {cur} из {max}.");
    public static string TargetHpSentence(uint cur, uint max) =>
        L($"Ziel HP: {Percent(cur, max)} Prozent.", $"Target HP: {Percent(cur, max)} percent.", $"Жизнь цели: {Percent(cur, max)} процентов.");

    // ── Aktions-Form (ActionShapeService) ───────────────────────────
    //  Der Tooltip nennt die Zahl ("Radius, 5y"), die FORM zeichnet das Spiel nur.
    //  Diese Woerter sind der Text-Ersatz dafuer.

    /// <summary>Kreis. Beim Kreis stimmt das Wort "Radius" des Tooltips.</summary>
    public static string ShapeCircle => L("Kreis", "circle", "Круг");

    /// <summary>Kegel, dessen Telegraph-Grafik keinen Winkel nennt. Sagt KEINEN
    /// Winkel statt eines geratenen.</summary>
    public static string ShapeCone => L("Kegel", "cone", "Конус");

    /// <summary>Kegel mit dem vollen Winkel aus dem Grafiknamen (gl_fan090 = 90).</summary>
    public static string ShapeConeWithAngle(float fullAngleDeg) =>
        L($"Kegel, {fullAngleDeg:0.#} Grad", $"cone, {fullAngleDeg:0.#} degrees", $"Конус, {fullAngleDeg:0.#} градусов");

    /// <summary>Linie beziehungsweise Rechteck. Die halbe Breite (XAxisModifier)
    /// ist unbestaetigt und wird deshalb nicht gesprochen.</summary>
    public static string ShapeLine => L("Linie", "line", "Линия");

    /// <summary>Wie die Form an die Tooltip-Ansage angehaengt wird.</summary>
    public static string ShapeSuffix(string shape) =>
        L($"Form: {shape}", $"Shape: {shape}", $"Форма: {shape}");

    /// <summary>", HP X percent" fragment appended to a target announcement.</summary>
    public static string TargetHpFragment(uint cur, uint max) =>
        L($", HP {Percent(cur, max)} Prozent", $", HP {Percent(cur, max)} percent", $", жизнь {Percent(cur, max)} процентов");

    /// <summary>", Stufe 12, HP 40 Prozent" - der Anhang fuer eine Zielansage.
    /// Die Stufe kommt aus ICharacter.Level, die HP bleiben prozentual.
    /// Fehlt eines von beidem, faellt genau dieser Teil weg.</summary>
    public static string TargetLevelHpFragment(byte level, uint cur, uint max)
    {
        var lvl = level > 0
            ? (L($", Stufe {level}", $", level {level}", $", уровень {level}"))
            : string.Empty;
        return max > 0 ? lvl + TargetHpFragment(cur, max) : lvl;
    }

    /// <summary>", schon gezaehmt" - der Gegner traegt bereits den Status
    /// "Besaenftigung" (Status 213, Sheet-Text "Zahm und greift nicht mehr an.").
    /// Bei einem Fang-Freibrief ist das der Unterschied zwischen einem Ziel, das
    /// noch zaehlt, und einem, an dem die Emote-Aufforderung nur "ist bereits
    /// zahm" zurueckgibt.</summary>
    public static string AlreadyTamed =>
        L(", schon gezähmt", ", already tamed", ", уже приручен");

    /// <summary>", rasend, nicht zähmbar" - an dem Gegner ist ein Besänftigen
    /// misslungen (Status 214 "Aufstachelung", Sheet-Text "Nach misslungener
    /// Besänftigung noch wilder als zuvor."). Das Spiel weist einen weiteren
    /// Versuch mit "ist in Raserei verfallen und lässt sich nicht beruhigen" ab.
    /// Der Grund steht mit dabei, weil "rasend" allein nur einen Zustand nennt
    /// und nicht, was er für den Spieler bedeutet.</summary>
    public static string Agitated =>
        L(", rasend, nicht zähmbar", ", agitated, cannot be tamed", ", в ярости, приручить нельзя");

    /// <summary>HP als Zahl, MP als Prozentwert und nur wenn die Klasse Mana hat.
    /// MP bleibt prozentual, weil MaxMp seit Patch 5.0 fuer JEDE Klasse auf JEDEM
    /// Level 10000 ist - "MP 10000 von 10000" ist keine Zahl, die ein Spieler
    /// irgendwo sieht; das Partyfenster zeichnet daraus "100.00%".</summary>
    public static string VitalStatus(uint hp, uint hpMax, uint mp, uint mpMax, bool hasMp) =>
        hasMp
            ? (L($"HP {hp} von {hpMax}, MP {Percent(mp, mpMax)} Prozent.", $"HP {hp} of {hpMax}, MP {Percent(mp, mpMax)} percent.", $"Жизнь {hp} из {hpMax}, мана {Percent(mp, mpMax)} процентов."))
            : (L($"HP {hp} von {hpMax}.", $"HP {hp} of {hpMax}.", $"Жизнь {hp} из {hpMax}."));

    /// <summary>" &lt;name&gt;, HP X percent." target clause appended to the status readout.</summary>
    public static string TargetStatusClause(string name, uint cur, uint max) =>
        L($" {name}, HP {Percent(cur, max)} Prozent.", $" {name}, HP {Percent(cur, max)} percent.", $" {name}, жизнь {Percent(cur, max)} процентов.");

    public static string TargetFallbackName => L("Ziel", "Target", "Цель");

    /// <summary>
    /// Was ein anvisierter SPIELER sonst noch ist: Klasse, Stufe, Gruppenzugehoerigkeit.
    /// Fuer die Zeile hinter dem Namen gebaut (der Aufrufer setzt das Komma davor).
    ///
    /// <para>
    /// Klasse und Stufe kommen aus dem Charakter-Objekt des Spiels (PlayerInfo) und
    /// fallen WEG, wenn das Spiel sie nicht meldet - nicht durch ein Ersatzwort und
    /// nicht durch eine 0 als "Stufe 0". Die Gruppenzugehoerigkeit ist dagegen immer
    /// eine Aussage des Spiels: es fuehrt den Charakter in Gruppe/Allianz oder nicht.
    /// </para>
    /// </summary>
    public static string PlayerDetail(string job, int level, bool inGroup)
    {
        var parts = new List<string>();
        if (job.Length > 0) parts.Add(job);
        if (level > 0) parts.Add(L($"Stufe {level}", $"Level {level}", $"Нужен уровень {level}"));
        parts.Add(inGroup
            ? (L("in deiner Gruppe", "in your group", "в твоей группе"))
            : (L("nicht in deiner Gruppe", "not in your group", "не в твоей группе")));

        return string.Join(", ", parts);
    }

    // GP (Sammelpunkte) - the DE client says "SP", the EN client "GP".
    public static string NoGatheringPoints => L("Keine Sammelpunkte. SP gibt es nur als Sammler.", "No gathering points. GP only exists for gatherers.", "Нет точек сбора. Очки сбора есть только у собирателей.");
    public static string GpValue(uint cur, uint max) =>
        L($"SP {Percent(cur, max)} Prozent.", $"GP {Percent(cur, max)} percent.", $"Очки сбора {Percent(cur, max)} процентов.");

    public static string EnemyCasts(string action) => L($"Gegner wirkt {action}.", $"Enemy casts {action}.", $"Противник применяет {action}.");

    /// <summary>Cast warning naming the caster - used when the casting enemy is
    /// NOT the player's current target, so it is clear the danger comes from
    /// somewhere else.</summary>
    public static string NamedEnemyCasts(string enemy, string action) =>
        L($"{enemy} wirkt {action}.", $"{enemy} casts {action}.", $"{enemy} применяет {action}.");

    /// <summary>Cast warning for a spell aimed AT THE PLAYER. Since 2026-08-18 every
    /// cast of the current target is announced, so the plain wording above no longer
    /// implies "at you" - the aimed case has to say so explicitly.</summary>
    public static string EnemyCastsAtYou(string action) =>
        L($"Gegner wirkt {action} auf dich.", $"Enemy casts {action} on you.", $"Противник применяет {action} на тебя.");

    /// <summary>Cast warning naming the caster AND stating that it is aimed at the
    /// player - the most urgent combination, so both facts are spoken.</summary>
    public static string NamedEnemyCastsAtYou(string enemy, string action) =>
        L($"{enemy} wirkt {action} auf dich.", $"{enemy} casts {action} on you.", $"{enemy} применяет {action} на тебя.");
    public static string AnAbility => L("eine Fähigkeit", "an ability", "какое-то умение");

    // ── Gefahrenfläche eines Gegner-Casts (Form + Vorwarnung) ────────
    // Wunsch des Users 2026-08-19: cactbot hat für Levelinhalte praktisch keine
    // Trigger, also muss die Ansage selbst sagen, WAS auf den Boden kommt und ob
    // man drinsteht. Form und Grösse stehen im Action-Sheet (CastType/EffectRange),
    // werden also gelesen und nicht geraten - siehe CombatService.DescribeCastShape.
    // Die Form hängt als eigener Satz hinter der Cast-Ansage, statt in sie hinein:
    // "Gegner wirkt X auf dich." + " Kegel, 6 Meter." liest sich sonst als
    // "6 Meter auf dich".

    /// <summary>Form plus Ausdehnung. Das Formwort kommt von ActionShapeService, also
    /// aus derselben Quelle wie im Fähigkeiten-Tooltip ("Kreis", "Kegel, 90 Grad",
    /// "Linie"); hier kommt nur die Zahl dazu, weil im Kampf kein Tooltip danebensteht,
    /// der sie schon genannt hätte.</summary>
    public static string AoeShapeWithRange(string shape, int meters) =>
        L($"{shape}, {meters} Meter", $"{shape}, {meters} meters", $"{shape}, {meters} метров");

    /// <summary>Form, die ausdrücklich AUF DEM SPIELER liegt - der Fall, in dem
    /// Weglaufen und nicht Ausweichen die richtige Antwort ist.</summary>
    public static string AoeShapeWithRangeOnYou(string shape, int meters) =>
        L($"{shape} um dich, {meters} Meter", $"{shape} on you, {meters} meters", $"{shape} вокруг тебя, {meters} метров");

    /// <summary>Der Spieler stand schon beim Beginn des Casts in der Fläche.
    /// Hängt an der Cast-Ansage.</summary>
    public static string AoeStandingInIt(float seconds) =>
        L($"Du stehst drin, {AoeSeconds(seconds)}.", $"You are in it, {AoeSeconds(seconds)}.", $"Ты стоишь в зоне, {AoeSeconds(seconds)}.");

    /// <summary>Der Spieler ist WÄHREND eines laufenden Casts in die Fläche
    /// hineingelaufen. Eigener Satz mit "Achtung", weil hier keine Cast-Ansage
    /// davorsteht, an der man ihn festmachen könnte.</summary>
    public static string AoeEnteredZone(float seconds) =>
        L($"Achtung, du stehst drin, {AoeSeconds(seconds)}.", $"Careful, you are in it, {AoeSeconds(seconds)}.", $"Осторожно, ты в зоне, {AoeSeconds(seconds)}.");

    /// <summary>
    /// Wohin man ausweichen kann — die Richtung, die ein sehender Spieler in
    /// einem Blick sieht. Hängt hinter „du stehst drin", weil sie erst dann
    /// gebraucht wird. Richtung und Weite kommen aus derselben Rechnung wie der
    /// Peil-Ton, der danach die Feinausrichtung übernimmt.
    /// </summary>
    public static string EscapeDirection(string direction, string distance) =>
        L($"Raus nach {direction}, {distance}.", $"Escape {direction}, {distance}.", $"Уходи на {direction}, {distance}.");

    /// <summary>
    /// Es gibt keinen erreichbaren sicheren Punkt in Reichweite. MUSS gesagt
    /// werden: der Peil-Ton schweigt in diesem Fall, und Stille ist für einen
    /// blinden Spieler sonst nicht von „ausgerichtet" zu unterscheiden.
    /// </summary>
    public static string EscapeNoneFound =>
        L("Kein sicherer Weg gefunden.", "No safe spot found.", "Безопасного места не найдено.");

    /// <summary>Restliche Cast-Zeit als hörbares Zeitbudget. Aufgerundet, damit aus
    /// 0,4 Sekunden nicht "0 Sekunden" wird; unter einer Sekunde bleibt nur noch
    /// "sofort", weil eine Zahl dort nichts mehr nützt.</summary>
    private static string AoeSeconds(float seconds)
    {
        var whole = (int)MathF.Ceiling(seconds);
        if (whole <= 0) return L("sofort", "now", "срочно");
        if (whole == 1) return L("1 Sekunde", "1 second", "1 секунда");
        return L($"{whole} Sekunden", $"{whole} seconds", $"{whole} секунд");
    }

    /// <summary>Setzt die Gefahren-Angaben hinter eine fertige Cast-Ansage. Beide
    /// Teile sind eigene Sätze, damit die Sprachausgabe zwischen ihnen atmet und
    /// der wichtigste Teil ("du stehst drin") ganz hinten als Letztes hängen
    /// bleibt.</summary>
    public static string CastWithDanger(string sentence, string shape, string standing)
    {
        if (!string.IsNullOrEmpty(shape))    sentence += $" {shape}.";
        if (!string.IsNullOrEmpty(standing)) sentence += $" {standing}";
        return sentence;
    }

    // ── Sonderaktionen im Auftrag (Duty Actions) ─────────────────────
    // Die Leiste, die manche Auftraege einblenden und die das Spiel NUR per
    // Mausklick anbietet (Tastenbelegungs-Dump 2026-08-09: keine Belegung).

    /// <summary>Ein Platz der Leiste, mit seiner Nummer - die Nummer ist die Taste,
    /// die ihn ausloest.</summary>
    public static string DutyActionSlot(int slot, string action) =>
        L($"{slot}: {action}", $"{slot}: {action}", $"{slot}: {action}");

    /// <summary>Die Leiste ist aufgetaucht oder hat sich geaendert. Nennt die Taste
    /// mit, weil sie selten gebraucht wird und man sie sonst genau dann sucht,
    /// wenn keine Zeit dafuer ist.</summary>
    public static string DutyActionsAvailable(string actions, string key) =>
        L($"Sonderaktion verfügbar, {actions}. Taste {key}.", $"Duty action available, {actions}. Key {key}.", $"Особое действие доступно, {actions}. Клавиша {key}.");

    /// <summary>Es gibt gerade keine Sonderaktionsleiste.</summary>
    public static string NoDutyActions =>
        L("Keine Sonderaktion vorhanden.", "No duty action available.", "Особых действий нет.");

    /// <summary>Die Taste zeigt auf einen Platz, den dieser Auftrag nicht belegt.</summary>
    public static string DutyActionSlotEmpty(int slot) =>
        L($"Sonderaktion {slot} ist leer.", $"Duty action {slot} is empty.", $"Слот особого действия {slot} пуст.");

    /// <summary>Das Spiel hat die Ausfuehrung abgelehnt. Bewusst OHNE Grund: den
    /// nennt das Spiel selbst per Fehlermeldung, und den hier zu erfinden waere
    /// eine Behauptung ueber Kampflogik.</summary>
    public static string DutyActionRefused(string action) =>
        L($"{action} geht gerade nicht.", $"{action} not possible right now.", $"{action} сейчас нельзя.");

    // ── Level / Erfahrung ────────────────────────────────────────────
    public static string LevelReached(int level) => L($"Stufe {level} erreicht.", $"Reached level {level}.", $"Достигнут уровень {level}.");
    public static string LevelNotAvailable => L("Stufe nicht verfügbar.", "Level not available.", "Уровень недоступен.");
    public static string LevelMax(int level) => L($"Stufe {level}, Maximalstufe erreicht.", $"Level {level}, maximum level reached.", $"Уровень {level}, достигнут предел.");
    public static string LevelExpLeft(int level, int left) =>
        L($"Stufe {level}. Noch {left} Erfahrungspunkte bis zur nächsten Stufe.", $"Level {level}. {left} experience points to the next level.", $"Уровень {level}. До следующего уровня осталось {left} очков опыта.");
    // Live-Ansage bei jedem XP-Gewinn (kurz gehalten, laeuft im Kampf oft).
    public static string XpGained(int amount) =>
        L($"{amount} Erfahrung.", $"{amount} experience.", $"{amount} опыта.");

    // Ruhebereich (Sichelmond an der EP-Leiste): dort sammelt sich der
    // Erholungsbonus an, auch offline.
    public static string RestedAreaEntered =>
        L("Ruhebereich. Erholungsbonus sammelt sich.", "Rested area. Rested bonus is accumulating.", "Зона отдыха. Бонус отдыха накапливается.");
    public static string RestedAreaLeft =>
        L("Ruhebereich verlassen.", "Left the rested area.", "Зона отдыха покинута.");
    // Zusatz zur Stufen-Ansage (Strg+L). Fuehrendes Leerzeichen, weil die Teile
    // an den Stufen-Satz angehaengt werden.
    public static string RestedAreaNow =>
        L(" Im Ruhebereich.", " In a rested area.", " В зоне отдыха.");
    public static string RestedAreaNot =>
        L(" Kein Ruhebereich.", " Not in a rested area.", " Не в зоне отдыха.");
    public static string RestedBonusPercent(int percent) =>
        L($" Erholungsbonus für {percent} Prozent einer Stufe.", $" Rested bonus for {percent} percent of a level.", $" Бонус отдыха на {percent} процентов уровня.");
    public static string RestedBonusEmpty =>
        L(" Kein Erholungsbonus.", " No rested bonus.", " Бонуса отдыха нет.");
    public static string RestedNotAvailable =>
        L("Erholungsbonus nicht verfügbar.", "Rested bonus not available.", "Бонус отдыха недоступен.");

    // ── Begleit-Chocobo (Rang statt Stufe) ───────────────────────────
    // Das Spiel nennt den Fortschritt des Chocobos "Rang", nicht "Stufe" - die
    // Ansage uebernimmt dieses Wort, damit sie sich nicht mit der eigenen
    // Stufen-Ansage auf Strg+L vermischt.
    public static string ChocoboRankNone =>
        L("Kein Begleit-Chocobo.", "No companion chocobo.", "Нет чокобо-спутника.");
    public static string ChocoboRankNotAvailable =>
        L("Chocobo-Rang nicht verfügbar.", "Chocobo rank not available.", "Ранг чокобо недоступен.");
    public static string ChocoboRankMax(int rank) =>
        L($"Chocobo Rang {rank}, Höchstrang erreicht.", $"Chocobo rank {rank}, maximum rank reached.", $"Ранг чокобо {rank}, достигнут предел.");
    public static string ChocoboRankExpLeft(int rank, int left) =>
        L($"Chocobo Rang {rank}. Noch {left} Erfahrungspunkte bis Rang {rank + 1}.", $"Chocobo rank {rank}. {left} experience points to rank {rank + 1}.", $"Ранг чокобо {rank}. До ранга {rank + 1} осталось {left} очков опыта.");
    // Ohne Grenze bleibt nur der gesammelte Stand - siehe AnnounceChocoboRank,
    // warum die Grenze fehlen kann.
    public static string ChocoboRankExpOnly(int rank, int current) =>
        L($"Chocobo Rang {rank}, {current} Erfahrungspunkte gesammelt.", $"Chocobo rank {rank}, {current} experience points earned.", $"Ранг чокобо {rank}, собрано {current} очков опыта.");
    // Sterne stehen im Chocobo-Fenster neben dem Rang; als eigener Satzteil
    // angehaengt, damit sie bei null Sternen einfach entfallen.
    public static string ChocoboStars(int stars) =>
        L(stars == 1 ? " 1 Stern." : $" {stars} Sterne.",
          stars == 1 ? " 1 star." : $" {stars} stars.",
          stars == 1 ? " 1 звезда." : $" {stars} звёзд.");

    // ── Mitstreiter-Fenster (Addon Buddy) ────────────────────────────
    // Fenstertitel kommt aus dem Spiel; Fallback nur wenn der Window-Knoten leer ist.
    public static string BuddyWindowTitleFallback =>
        L("Mitstreiter", "Companion", "Спутник");

    public static string BuddyWindowNoCompanion(string title) =>
        L($"{title}. Kein Begleit-Chocobo.", $"{title}. No companion chocobo.", $"{title}. Спутника-чокобо нет.");

    /// <summary>
    /// Full open announcement for the Mitstreiter window. Rank part already
    /// includes "Chocobo Rang …" wording from the hotkey strings. HP/time are
    /// omitted when max is 0 (bars not painted yet). <paramref name="tabLabel"/>
    /// and <paramref name="skillBranches"/> are empty unless that tab is the one
    /// on screen; the branches are the ranks the skills tab shows.
    /// </summary>
    public static string BuddyWindowSummary(
        string title,
        string name,
        string rankPart,
        int hpCur,
        int hpMax,
        int timeCurSec,
        int timeMaxSec,
        int skillPoints,
        string tabLabel,
        string skillBranches)
    {
        var parts = new List<string> { title };
        if (!string.IsNullOrWhiteSpace(name))
            parts.Add(name);
        if (!string.IsNullOrWhiteSpace(rankPart))
            parts.Add(rankPart.Trim().TrimEnd('.'));
        if (hpMax > 0)
            parts.Add(BuddyHp(hpCur, hpMax));
        if (timeMaxSec > 0)
            parts.Add(BuddySummonTime(timeCurSec, timeMaxSec));
        if (skillPoints > 0)
            parts.Add(BuddySkillPoints(skillPoints));
        if (!string.IsNullOrWhiteSpace(tabLabel))
            parts.Add(tabLabel);
        if (!string.IsNullOrWhiteSpace(skillBranches))
            parts.Add(BuddySkillBranches(skillBranches));
        return string.Join(". ", parts) + ".";
    }

    public static string BuddyHp(int current, int max) =>
        L($"LP {current} von {max}", $"HP {current} of {max}", $"Здоровье {current} из {max}");

    public static string BuddySkillPoints(int points) =>
        L(points == 1 ? "1 Fertigkeitspunkt" : $"{points} Fertigkeitspunkte",
          points == 1 ? "1 skill point" : $"{points} skill points",
          points == 1 ? "1 очко навыка" : $"очков навыка: {points}");

    public static string BuddySummonTime(int currentSec, int maxSec) =>
        L($"Zeit {FormatBuddyClock(currentSec)} von {FormatBuddyClock(maxSec)}", $"Time {FormatBuddyClock(currentSec)} of {FormatBuddyClock(maxSec)}", $"Время {FormatBuddyClock(currentSec)} из {FormatBuddyClock(maxSec)}");

    private static string FormatBuddyClock(int totalSeconds)
    {
        if (totalSeconds < 0) totalSeconds = 0;
        var m = totalSeconds / 60;
        var s = totalSeconds % 60;
        return $"{m}:{s:D2}";
    }

    /// <summary>
    /// Spoken while waiting for <c>/companion</c> to open the Mitstreiter
    /// window — a silent failure must not look like a silent mod.
    /// </summary>
    public static string CompanionOpening =>
        L("Mitstreiter-Fenster wird geöffnet.", "Opening the companion window.", "Открываю окно спутника.");

    /// <summary>Spoken when the window is missing or not painted yet.</summary>
    public static string CompanionWindowEmpty =>
        L("Mitstreiter-Fenster noch leer.", "Companion window still empty.", "Окно спутника ещё пустое.");

    /// <summary>
    /// The branch ranks of the skills tab (child addon <c>BuddySkill</c>) as one
    /// clause: "Zweige: &lt;name&gt; — &lt;rank&gt;, …". Both halves of every
    /// entry come from the window ("Атакующий — Уровень 0" on the Russian
    /// client), so only the leading word is ours. No trailing period: the clause
    /// sits inside <see cref="BuddyWindowSummary"/> and is also spoken on its own.
    /// </summary>
    public static string BuddySkillBranches(string branches) =>
        L($"Zweige: {branches}", $"Branches: {branches}", $"Ветви: {branches}");

    /// <summary>
    /// One branch of the skills tab: name and rank as the window paints them.
    /// </summary>
    public static string BuddySkillBranch(string name, string level) => $"{name} — {level}";

    // ── Ausruestungsset-Markierung ───────────────────────────────────
    // Das Symbol, das dem sehenden Spieler sagt "steckt in einem gespeicherten
    // Set" - also NICHT verkaufen. Wortwahl wie im Spiel (Addon 756/11993).
    // Kurzform fuer Listen, in denen sie hinter jedem Gegenstand stehen kann.
    public static string InGearsetShort =>
        L(", im Ausrüstungsset", ", in a gear set", ", в комплекте снаряжения");
    // Welche EIGENEN Klassen das Teil tragen koennen - die Frage vorm Verkaufen.
    // Ein- und Mehrzahl getrennt, sonst stolpert die Ansage bei einer Klasse.
    public static string ForYourClasses(string classes, int count) =>
        L(count == 1 ? $", für deine Klasse {classes}" : $", für deine Klassen {classes}",
          count == 1 ? $", for your {classes}" : $", for your classes {classes}",
          count == 1 ? $", для твоей профессии {classes}" : $", для твоих профессий {classes}");
    // Langform fuer den einzelnen Gegenstand, wo Platz fuer die Warnung ist.
    public static string InGearsetWarning =>
        L(" Achtung: in einem Ausrüstungsset gespeichert, nicht verkaufen.", " Careful: saved in a gear set, do not sell.", " Внимание: сохранено в комплекте снаряжения, не продавать.");

    // ════════════════════════════════════════════════════════════════
    //  EquipmentService - Ausruestung
    // ════════════════════════════════════════════════════════════════
    public static string HighQuality => L(" Hoch-Qualität", " high quality", " высокое качество");
    public static string NoEquipmentWorn => L("Keine Ausrüstung angelegt.", "No equipment worn.", "Снаряжение не надето.");
    public static string SlotsFree(int empty) => L($" {empty} Plätze frei.", $" {empty} slots free.", $" Свободных слотов: {empty}.");
    public static string EquipmentList(string parts, string emptyNote) =>
        L($"Ausrüstung: {parts}.{emptyNote}", $"Equipment: {parts}.{emptyNote}", $"Снаряжение: {parts}.{emptyNote}");
    public static string ItemFallback(uint id) => L($"Gegenstand {id}", $"Item {id}", $"Предмет {id}");

    // Traegt kein Stueck einen Schaden, sagt die Liste sonst gar nichts ueber den
    // Zustand - und Schweigen ist von "nicht angesagt" nicht zu unterscheiden.
    // Ein Satz fuer den ganzen Koerper statt zwölfmal "Zustand 100 Prozent".
    public static string EquipmentAllFullCondition =>
        L(" Alle in vollem Zustand.", " All at full condition.", " Всё в полной прочности.");

    public static string EquipChangeInProgress => L("Ausrüstungswechsel läuft schon.", "Equipment change already in progress.", "Смена снаряжения уже идёт.");
    public static string EquipModuleUnavailable => L("Ausrüstungsmodul nicht verfügbar.", "Equipment module not available.", "Модуль снаряжения недоступен.");
    public static string ApplyingRecommendedGear => L("Lege empfohlene Ausrüstung an.", "Applying recommended equipment.", "Надеваю рекомендованное снаряжение.");
    public static string EquipChangeFailed => L("Ausrüstungswechsel fehlgeschlagen.", "Equipment change failed.", "Смена снаряжения не удалась.");
    public static string EquipChangeDidntWork => L("Ausrüstungswechsel hat nicht geklappt.", "Equipment change did not work.", "Смена снаряжения не сработала.");
    public static string EquipResult(int changed) =>
        changed > 0
            ? (L($"Empfohlene Ausrüstung angelegt, {changed} Teile gewechselt.", $"Recommended equipment applied, {changed} pieces changed.", $"Рекомендованное снаряжение надето, заменено предметов: {changed}."))
            : (L("Ausrüstung unverändert. Entweder schon optimal, oder Wechsel gerade nicht möglich.", "Equipment unchanged. Either already optimal, or a change is not possible right now.", "Снаряжение не изменилось. Либо уже оптимально, либо смена сейчас невозможна."));

    /// <summary>Spoken equipment-slot label (mod wording, not the game's).</summary>
    public static string SlotEquipment  => L("Ausrüstung", "Equipment", "Снаряжение");
    public static string SlotWeapon     => L("Waffe", "Weapon", "Оружие");
    public static string SlotOffHand    => L("Nebenhand", "Off hand", "Левая рука");
    public static string SlotHead       => L("Kopf", "Head", "Голова");
    public static string SlotBody       => L("Rumpf", "Body", "Туловище");
    public static string SlotHands      => L("Hände", "Hands", "Руки");
    public static string SlotWaist      => L("Gürtel", "Waist", "Пояс");
    public static string SlotLegs       => L("Beine", "Legs", "Ноги");
    public static string SlotFeet       => L("Füße", "Feet", "Ступни");
    public static string SlotEars       => L("Ohren", "Ears", "Уши");
    public static string SlotNeck       => L("Hals", "Neck", "Шея");
    public static string SlotWrists     => L("Handgelenke", "Wrists", "Запястья");
    public static string SlotRing       => L("Ring", "Ring", "Кольцо");
    public static string SlotSoulCrystal=> L("Jobkristall", "Soul Crystal", "Камень души");

    // ════════════════════════════════════════════════════════════════
    //  GearInfoService - Stufe & Tragbarkeit
    // ════════════════════════════════════════════════════════════════
    public static string GearLevel(uint level) => L($"Stufe {level}", $"Level {level}", $"Нужен уровень {level}");
    public static string Wearable(string level) => L($"{level}, tragbar", $"{level}, wearable", $"{level}, можно надеть");
    public static string NotWearable(string level, string reason) =>
        L($"{level}, nicht tragbar, {reason}", $"{level}, not wearable, {reason}", $"{level}, нельзя надеть, {reason}");
    public static string FromLevel(uint level) => L($"ab Stufe {level}", $"from level {level}", $"с уровня {level}");
    public static string OnlyForClass(string forWho) => L($"nur für {forWho}", $"only for {forWho}", $"только для {forWho}");
    public static string DifferentClassNeeded => L("andere Klasse nötig", "different class required", "нужен другой класс");
    public static string NotForYourRace => L("nicht für dein Volk", "not for your race", "не для твоей расы");

    // ── Werte eines Ausrüstungsteils (zum Vergleichen) ──
    // Die Attributnamen selbst kommen aus dem BaseParam-Sheet in Spielsprache
    // und werden NICHT hier übersetzt - sie werden gelesen, nicht erfunden.
    public static string ItemLevelValue(uint level) =>
        L($"Gegenstandsstufe {level}", $"item level {level}", $"Уровень предмета {level}");
    public static string DefensePhysValue(int v) =>
        L($"Verteidigung {v}", $"defence {v}", $"Защита {v}");
    public static string DefenseMagValue(int v) =>
        L($"Magieabwehr {v}", $"magic defence {v}", $"Магическая защита {v}");
    public static string DamagePhysValue(int v) =>
        L($"Angriff {v}", $"physical damage {v}", $"Физический урон {v}");
    public static string DamageMagValue(int v) =>
        L($"Magieschaden {v}", $"magic damage {v}", $"Магический урон {v}");
    /// <summary>Weapon delay, given in seconds (the game stores milliseconds).</summary>
    public static string DelayValue(double seconds) =>
        L($"Verzögerung {seconds:0.0} Sekunden", $"delay {seconds:0.0} seconds", $"Задержка {seconds:0.0} секунд");
    /// <summary>One attribute bonus, e.g. "Stärke plus 4" - name from the sheet.</summary>
    public static string AttributeValue(string name, int v) =>
        L($"{name} {(v < 0 ? "minus" : "plus")} {Math.Abs(v)}",
          $"{name} {(v < 0 ? "minus" : "plus")} {Math.Abs(v)}",
          $"{name} {(v < 0 ? "минус" : "плюс")} {Math.Abs(v)}");
    public static string MateriaSlots(int n) =>
        L(n == 1 ? "1 Materia-Platz" : $"{n} Materia-Plätze",
          n == 1 ? "1 materia slot" : $"{n} materia slots",
          n == 1 ? "1 слот материи" : $"слотов материи: {n}");

    // ════════════════════════════════════════════════════════════════
    //  Plugin.cs - Start, Koordinaten-Lauf, Himmelsrichtung, Hilfe
    // ════════════════════════════════════════════════════════════════
    /// <summary>Startup greeting. <paramref name="version"/> is the raw "5.58"
    /// string; the dots are spoken out per language so the screen reader does
    /// not run the digits together.</summary>
    public static string VersionReady(string version) =>
        L($"FF14 Accessibility Version {version.Replace(".", " Punkt ")} bereit.",
          $"FF14 Accessibility version {version.Replace(".", " point ")} ready.",
          $"FF14 Accessibility версия {version.Replace(".", " точка ")} готова.");

    // Koordinaten-Lauf (Goto/Copy clipboard coords)
    public static string ClipboardUnreadable =>
        L("Zwischenablage konnte nicht gelesen werden.", "Could not read the clipboard.", "Не удалось прочитать буфер обмена.");
    public static string NoCoordsInClipboard =>
        L("Keine Koordinaten in der Zwischenablage gefunden. Erst die Zahlen kopieren, dann die Taste drücken.", "No coordinates found on the clipboard. Copy the numbers first, then press the key.", "В буфере обмена нет координат. Сначала скопируй числа, потом нажми клавишу.");
    public static string MapUnknownConvert =>
        L("Aktuelle Karte unbekannt, kann nicht umrechnen.", "Current map unknown, cannot convert.", "Текущая карта неизвестна, пересчитать не получится.");
    /// <summary>Walk-target name for a clipboard coordinate (feeds the later
    /// "walking to / arrived at &lt;name&gt;" announcements).</summary>
    public static string CoordsName(float mapX, float mapY) =>
        L($"Koordinaten {mapX:0.0}, {mapY:0.0}", $"Coordinates {mapX:0.0}, {mapY:0.0}", $"Координаты {mapX:0.0}, {mapY:0.0}");
    public static string WalkingToCoords(float mapX, float mapY) =>
        L($"Laufe zu Koordinaten {mapX:0.0}, {mapY:0.0}.", $"Walking to coordinates {mapX:0.0}, {mapY:0.0}.", $"Иду к координатам {mapX:0.0}, {mapY:0.0}.");
    public static string PositionUnknown =>
        L("Position unbekannt.", "Position unknown.", "Положение неизвестно.");
    public static string MapUnknownCoords =>
        L("Aktuelle Karte unbekannt, kann Koordinaten nicht bestimmen.", "Current map unknown, cannot determine coordinates.", "Текущая карта неизвестна, координаты не определить.");
    public static string ClipboardNotWritable =>
        L("Zwischenablage konnte nicht beschrieben werden.", "Could not write to the clipboard.", "Не удалось записать в буфер обмена.");
    public static string CoordsCopied(float mapX, float mapY) =>
        L($"Koordinaten {mapX:0.0}, {mapY:0.0} kopiert.", $"Coordinates {mapX:0.0}, {mapY:0.0} copied.", $"Координаты {mapX:0.0}, {mapY:0.0} скопированы.");

    // Gathering walk-to (shared by /acc gathergo and GatheringService)
    public static string NoGatheringSpotsJob =>
        L("Keine Sammelstellen für deinen Beruf in dieser Zone.", "No gathering spots for your job in this area.", "Нет мест сбора для твоей профессии в этой зоне.");
    public static string GatheringSpotName(int level) =>
        L($"Sammelstelle, Stufe {level}", $"Gathering spot, level {level}", $"Место сбора, уровень {level}");

    // Himmelsrichtung (compass heading toggle)
    public static string HeadingOn(string direction) =>
        direction.Length > 0
            ? (L($"Himmelsrichtung an. {direction}.", $"Compass heading on. {direction}.", $"Направление включено. {direction}."))
            : (L("Himmelsrichtung an.", "Compass heading on.", "Направление включено."));
    public static string HeadingOff =>
        L("Himmelsrichtung aus.", "Compass heading off.", "Направление выключено.");

    /// <summary>Spoken at the start of "/acc soundtest" (audition the cue sounds).</summary>
    public static string SoundTestRunning =>
        L("Klangprobe: Navigationston von vorn, rechts, hinten, dann Wegpunkt und Ankunft, " +
          "Anstoß und Kante, dann HP- und Mana-Töne.",
          "Sound test: navigation tone from ahead, right, behind, then waypoint and arrival, " +
          "bump and ledge, then HP and mana tones.",
          "Проверка звуков: тон навигации спереди, справа, сзади, затем путевая точка и прибытие, " +
          "дальше толчок и край, затем звуки жизни и маны.");

    // Labels spoken before each HP/MP tone in the sound test, so the audition is
    // self-explaining.
    public static string SoundTestHpHeal    => L("HP, Heilung", "HP, healing", "Жизнь, лечение");
    public static string SoundTestHpDamage  => L("HP, Schaden", "HP, damage", "Жизнь, урон");
    public static string SoundTestHpCritical=> L("HP, kritisch", "HP, critical", "Жизнь, критично");
    public static string SoundTestMpGain    => L("Mana, Aufladung", "Mana, restored", "Мана, восстановление");
    public static string SoundTestMpSpend   => L("Mana, Verbrauch", "Mana, spent", "Мана, расход");

    /// <summary>Spoken before the free-walk bump cue in "/acc soundtest".</summary>
    public static string SoundTestBump =>
        L("Anstoß", "Bump", "Толчок");

    /// <summary>Spoken before the jump-ahead cue in "/acc soundtest".</summary>
    public static string SoundTestJumpAhead =>
        L("Sprung voraus", "Jump ahead", "Впереди прыжок");

    /// <summary>Spoken before the drop-ahead cue in "/acc soundtest".</summary>
    public static string SoundTestDropAhead =>
        L("Absturz voraus", "Drop ahead", "Впереди обрыв");

    // Gruppen-Heilmonitor: die Nummer sagt WER, die Tonhoehe sagt WIE SCHLIMM.
    /// <summary>Spoken before the heal-monitor audition in "/acc soundtest".</summary>
    public static string SoundTestPartyMonitor =>
        L("Heilmonitor: Nummer drei bei vollem Leben, halb, und fast tot.", "Heal monitor: number three at full health, half, and nearly dead.", "Монитор лечения: номер три — полная жизнь, половина, почти смерть.");

    /// <summary>Spoken when the heal monitor is switched on.</summary>
    public static string PartyMonitorOn =>
        L("Heilmonitor an", "Heal monitor on", "Монитор лечения включён");

    /// <summary>Spoken when the heal monitor is switched off.</summary>
    public static string PartyMonitorOff =>
        L("Heilmonitor aus", "Heal monitor off", "Монитор лечения выключен");

    /// <summary>Spoken when the monitor is on but the clips are still loading.</summary>
    public static string PartyMonitorPreparing =>
        L("Heilmonitor an, Klänge werden noch geladen.", "Heal monitor on, sounds are still loading.", "Монитор лечения включён, звуки ещё загружаются.");

    /// <summary>Spoken for the roster readout when the player is not in a party.</summary>
    public static string PartyMonitorNoParty =>
        L("Keine Gruppe", "No party", "Группы нет");

    /// <summary>Introduces the numbered roster readout.</summary>
    public static string PartyMonitorRosterIntro =>
        L("Gruppe", "Party", "Группа");

    /// <summary>
    /// Wird beim Anvisieren eines Gruppenmitglieds angehaengt, solange der
    /// Heilmonitor laeuft: die Nummer, die der Monitor spricht - und zugleich die
    /// Zieltaste. Fuehrendes Komma, weil es immer angehaengt wird.
    /// </summary>
    public static string PartyPositionSuffix(int position) =>
        L($", Gruppe {position}", $", party {position}", $", группа {position}");

    // Gegnerfarben: jeder Gegner im Kampf bekommt eine Farbe als Rufnamen.
    /// <summary>
    /// Die acht Farben in Skus eigener Vergabereihenfolge. Uebernommen aus
    /// <c>SkuCore/aqCombat.lua</c> (Reihenfolge der Marker Totenkopf, Kreuz,
    /// Quadrat, Dreieck, Diamant, Stern, Kreis, Mond) mit Skus deutschen
    /// Woertern aus <c>locales/deDE.lua</c>. Bewusst nicht neu erfunden: der
    /// Spieler hoert diese acht Woerter seit Jahren in derselben Reihenfolge.
    /// </summary>
    public static string EnemyMarkerColor(int index)
    {
        var german = new[] { "Weiß", "Rot", "Blau", "Grün", "Lila", "Gelb", "Orange", "Grau" };
        var english = new[] { "White", "Red", "Blue", "Green", "Purple", "Yellow", "Orange", "Grey" };
        // Russisch in derselben Reihenfolge: der Spieler hoert die acht Woerter
        // seit Jahren so. Uebersetzt, nicht neu erfunden.
        var russian = new[] { "Белый", "Красный", "Синий", "Зелёный", "Фиолетовый", "Жёлтый", "Оранжевый", "Серый" };
        var table = Loc.IsRussian ? russian : IsGerman ? german : english;
        return index >= 0 && index < table.Length ? table[index] : string.Empty;
    }

    /// <summary>Spoken for the enemy readout while the feature is switched off.</summary>
    public static string EnemyMarkersOff =>
        L("Gegnerfarben sind aus.", "Enemy colours are off.", "Цвета противников выключены.");

    /// <summary>Spoken for the enemy readout when nothing is engaged.</summary>
    public static string NoEnemiesEngaged =>
        L("Kein Gegner im Kampf.", "No enemies engaged.", "В бою нет противников.");

    /// <summary>Opens the enemy readout with the count - the "how many" answer.</summary>
    public static string EnemyCountIntro(int count) =>
        L(count == 1 ? "Ein Gegner:" : $"{count} Gegner:",
          count == 1 ? "One enemy:" : $"{count} enemies:",
          count == 1 ? "Один противник:" : $"Противников: {count}");

    /// <summary>
    /// One line of the enemy readout: colour, name, health, and whether that enemy
    /// is on the player themselves rather than on the tank.
    /// </summary>
    public static string EnemyFieldEntry(string color, string name, int hpPercent, bool onMe)
    {
        var text = string.IsNullOrEmpty(color) ? name : $"{color}, {name}";
        if (hpPercent >= 0) text += L($", {hpPercent} Prozent", $", {hpPercent} percent", $", {hpPercent} процентов");
        if (onMe) text += L(", auf dir", ", on you", ", на тебе");
        return text + ".";
    }

    // Quest-/Marker-Ziel nicht auflösbar
    public static string QuestInAnotherZoneNoHop(string quest) =>
        L($"{quest} ist in einem anderen Gebiet und ich finde keinen Übergang dorthin.", $"{quest} is in another area and I can't find a transition there.", $"{quest} в другой зоне, и я не нахожу туда перехода.");
    public static string NoWalkablePointAt(string name) =>
        L($"Kein begehbarer Punkt am {name} gefunden.", $"No walkable point found at {name}.", $"Нет проходимой точки у {name}.");
    public static string NoWalkablePointNear(string name) =>
        L($"Kein begehbarer Punkt bei {name} gefunden.", $"No walkable point found near {name}.", $"Нет проходимой точки рядом с {name}.");

    // Bestiarium: nächstes lebendes Exemplar / Lebensraum
    public static string NoMonsterNearby(string monster) =>
        L($"Kein {monster} in der Nähe.", $"No {monster} nearby.", $"Рядом нет: {monster}.");
    public static string NoMonsterNearbyHabitat(string monster, string habitat) =>
        L($"Kein {monster} in der Nähe. Lebt in {habitat}.", $"No {monster} nearby. Lives in {habitat}.", $"Рядом нет: {monster}. Водится в {habitat}.");

    /// <summary>Standalone "not targeted" warning (Bestiary walk); the leading-space
    /// variant is <see cref="NotTargetedSuffix"/>.</summary>
    public static string NotTargetedWarning =>
        L("Achtung, nicht anvisiert.", "Warning, not targeted.", "Внимание, цель не выбрана.");

    /// <summary>The full "/acc help" readout: every plugin hotkey and command.
    /// Keys are the current defaults (Page keys, Numpad 3, Alt+F - kept in sync
    /// with <see cref="Configuration"/>).</summary>
    public static string HelpFull => L(
        "Tasten: " +
          "Bild ab, nächstes Objekt ansagen und anvisieren. " +
          "Bild auf, vorheriges Objekt. " +
          "Strg+Bild ab, Kategorie vorwärts. " +
          "Strg+Bild auf, Kategorie zurück. " +
          "Strg+Nummernblock 3, Gehhilfe an oder aus, folgt dem Wegenetz um Hindernisse. " +
          "Nummernblock 3, automatisch zum Ziel laufen. " +
          "Alt+F, dem anvisierten Ziel folgen an oder aus. " +
          "Strg+Nummernblock 5, Weg zum Ziel ansagen ohne zu laufen. " +
          "F, zum Ziel hindrehen. W, laufen. " +
          "Strg+F1, diese Hilfe. " +
          "Strg+F2, aktives Fenster. " +
          "Strg+F10, Menü vorlesen. " +
          "Strg+F11, Sprache stoppen. " +
          "Strg+Entfernen, HP und MP ansagen. " +
          "Entfernen, HP des anvisierten Ziels ansagen. " +
          "Strg+F9, gewählte Aktionsleiste vorlesen. " +
          "Strg+F6, angelegte Ausrüstung vorlesen. " +
          "Strg+Umschalt+Einfg, Ausrüstungs-Vergleich als Tabelle öffnen: erst das Urteil, dann ein Wert je Zeile mit beiden Seiten. Nummernblock 8 und 2 blättern, Nummernblock 4 zurück. " +
          "Strg+F7, empfohlene Ausrüstung anlegen. " +
          "Strg+F8, zufälliges Aussehen in der Charaktererschaffung. " +
          "Strg+Nummernblock 0, Belegen-Menü öffnen: erst die Taste wählen, dann was darauf soll. Nummernblock 8 und 2 blättern, Nummernblock 0 wählt, Nummernblock 4 und 6 wechseln die Liste, Nummernblock Komma zurück. " +
          "Strg+Nummernblock 2, Sammel-Notizbuch: Miner, Gärtner, Fischer. Nummernblock 0 läuft zum Fundort. " +
          "Strg+Umschalt+F6, Spur aufzeichnen an oder aus: eine Stelle, die das Wegenetz nicht kennt, einmal selbst ablaufen. " +
          "Strg+Umschalt+F7, Aufgabenliste des laufenden Inhalts vorlesen: Freibrief, Dungeon oder FATE. " +
          "Strg+F4, Bestiarium vorlesen; im offenen Handwerker-Notizbuch stattdessen, was der Beutel jetzt hergibt, samt Bonus fürs erste Mal. " +
          "Befehle: " +
          "/acc nav, Richtung zum Ziel. " +
          "/acc set, Aktuelles Ziel verfolgen. " +
          "/acc clear, Ziel aufheben. " +
          "/acc near, Objekte in der Nähe. " +
          "/acc status, HP und MP ansagen. " +
          "/acc ui, Menü vorlesen. " +
          "/acc win, Aktives Fenster ansagen. " +
          "/acc keys, Spiel-Tastenbelegung auf den Desktop speichern. " +
          "/acc translate off oder on, russische Gegenstands- und Faehigkeitsuebersetzung aus oder an. " +
          "/acc cooldowns, Fähigkeit-bereit-Ansage an oder aus. " +
          "/acc aoeturn on oder off, automatisch zum Flaechenausgang ausrichten. " +
          "/acc fly, Fliegen beim Auto-Lauf an oder aus, und sagt ob es hier geht. " +
          "/acc gegner, alle Gegner im Kampf mit Farbe, Leben und wer auf dir ist. " +
          "/acc trails, aufgezeichnete Spuren in diesem Gebiet auflisten. " +
          "/acc trail del und die Nummer, eine Spur löschen. " +
          "/acc machbar, was der Beutel im offenen Rezeptbuch jetzt hergibt. " +
          "/acc stop, Sprache stoppen.",
          "Keys: " +
          "Page Down, announce and target the next object. " +
          "Page Up, previous object. " +
          "Ctrl+Page Down, next category. " +
          "Ctrl+Page Up, previous category. " +
          "Ctrl+Numpad 3, walk guide on or off, follows the navmesh around obstacles. " +
          "Numpad 3, walk to the target automatically. " +
          "Alt+F, follow the current target on or off. " +
          "Ctrl+Numpad 5, describe the route to the target without walking. " +
          "F, turn toward the target. W, move forward. " +
          "Ctrl+F1, this help. " +
          "Ctrl+F2, active window. " +
          "Ctrl+F10, read the current menu. " +
          "Ctrl+F11, stop speech. " +
          "Ctrl+Delete, announce HP and MP. " +
          "Delete, announce the current target's HP. " +
          "Ctrl+F9, read the selected hotbar. " +
          "Ctrl+F6, read worn equipment. " +
          "Ctrl+Shift+Insert, open the gear comparison as a table: the verdict first, then one value per row with both sides. Numpad 8 and 2 move, Numpad 4 goes back. " +
          "Ctrl+F7, apply recommended equipment. " +
          "Ctrl+F8, random appearance in character creation. " +
          "Ctrl+Numpad 0, open the assignment menu: pick the key first, then what goes on it. Numpad 8 and 2 to browse, Numpad 0 selects, Numpad 4 and 6 switch the list, Numpad decimal to go back. " +
          "Ctrl+Numpad 2, gathering notebook: Miner, Botanist, Fisher. Numpad 0 walks to the location. " +
          "Ctrl+Shift+F6, record a trail on or off: walk a stretch the navmesh does not know once yourself. " +
          "Ctrl+Shift+F7, read the task list of whatever is running: levequest, duty or FATE. " +
          "Ctrl+F4, read the bestiary out; while the crafting log is open instead what the bag can make right now, with the first-craft bonus named. " +
          "Commands: " +
          "/acc craftable, same list, for typing. " +
          "/acc nav, direction to the target. " +
          "/acc set, track the current target. " +
          "/acc clear, clear the target. " +
          "/acc near, nearby objects. " +
          "/acc status, announce HP and MP. " +
          "/acc ui, read the current menu. " +
          "/acc win, announce the active window. " +
          "/acc keys, save the game's key bindings to the desktop. " +
          "/acc translate off or on, Russian item and ability translation off or on. " +
          "/acc cooldowns, ability-ready announcements on or off. " +
          "/acc aoeturn on or off, automatically face the area attack exit. " +
          "/acc fly, flying during auto-walk on or off, and whether it works here. " +
          "/acc enemies, every engaged enemy with colour, health and who is on you. " +
          "/acc trails, list the trails recorded in this area. " +
          "/acc trail del and the number, delete a trail. " +
          "/acc machbar, what the bag can make in the open recipe book. " +
          "/acc stop, stop speech.",
          // Russische Fassung: dieselben Tasten und Befehle, in der Reihenfolge
          // der deutschen Liste. Tastennamen bleiben ENGLISCH (Bild ab/auf ->
          // Page Down/Up, Nummernblock -> Numpad) - ein uebersetzter Tastenname
          // nennt eine Taste, die es auf der Tastatur nicht gibt.
          "Клавиши: " +
          "Page Down, назвать и выделить следующий объект. " +
          "Page Up, предыдущий объект. " +
          "Ctrl+Page Down, следующая категория. " +
          "Ctrl+Page Up, предыдущая категория. " +
          "Ctrl+Numpad 3, проводник ходьбы включить или выключить, идёт по навигационной сетке в обход препятствий. " +
          "Numpad 3, автоматически идти к цели. " +
          "Alt+F, следовать за выбранной целью включить или выключить. " +
          "Ctrl+Numpad 5, описать путь к цели, не идя. " +
          "F, повернуться к цели. W, идти вперёд. " +
          "Ctrl+F1, эта справка. " +
          "Ctrl+F2, активное окно. " +
          "Ctrl+F10, прочитать текущее меню. " +
          "Ctrl+F11, остановить речь. " +
          "Ctrl+Delete, назвать жизнь и ману. " +
          "Delete, назвать жизнь выбранной цели. " +
          "Ctrl+F9, прочитать выбранную панель действий. " +
          "Ctrl+F6, прочитать надетое снаряжение. " +
          "Ctrl+Shift+Insert, открыть сравнение снаряжения таблицей: сначала вывод, затем по строке на значение с обеих сторон. Numpad 8 и 2 листают, Numpad 4 возвращает назад. " +
          "Ctrl+F7, надеть рекомендованное снаряжение. " +
          "Ctrl+F8, случайная внешность при создании персонажа. " +
          "Ctrl+Numpad 0, открыть меню назначения: сначала выбери клавишу, затем что на неё поставить. Numpad 8 и 2 листают, Numpad 0 выбирает, Numpad 4 и 6 меняют список, Numpad запятая возвращает назад. " +
          "Ctrl+Numpad 2, журнал собирателя: рудокоп, ботаник, рыбак. Numpad 0 ведёт к месту находки. " +
          "Ctrl+Shift+F6, запись следа включить или выключить: пройди один раз сам участок, которого не знает навигационная сетка. " +
          "Ctrl+Shift+F7, прочитать список задач текущего занятия: ливквест, подземелье или ФЕЙТ. " +
          "Ctrl+F4, прочитать бестиарий; в открытой книжке ремесленника вместо этого что сумка может сделать сейчас, вместе с бонусом за первый раз. " +
          "Команды: " +
          "/acc craftable, тот же список, для набора вручную. " +
          "/acc nav, направление к цели. " +
          "/acc set, следить за текущей целью. " +
          "/acc clear, снять цель. " +
          "/acc near, объекты рядом. " +
          "/acc status, назвать жизнь и ману. " +
          "/acc ui, прочитать текущее меню. " +
          "/acc win, назвать активное окно. " +
          "/acc keys, сохранить игровые привязки клавиш на рабочий стол. " +
          "/acc translate off или on, отключить или включить русский перевод предметов и умений. " +
          "/acc cooldowns, оповещение о готовности умений включить или выключить. " +
          "/acc aoeturn on или off, включить или выключить автоповорот к выходу из AoE. " +
          "/acc fly, полёт при автопередвижении включить или выключить, и говорит, можно ли здесь. " +
          "/acc enemies, все противники в бою с цветом, жизнью и тем, кто на тебе. " +
          "/acc trails, перечислить записанные следы в этой местности. " +
          "/acc trail del и номер, удалить след. " +
          "/acc machbar, что сумка может сделать в открытой книге рецептов. " +
          "/acc stop, остановить речь.");

    // ════════════════════════════════════════════════════════════════
    //  AutoWalkService - Auto-Lauf, Ziel folgen, Wegenetz-Aufbau
    // ════════════════════════════════════════════════════════════════
    public static string FollowNoTarget =>
        L("Kein Ziel zum Folgen. Erst ein Ziel anwählen.", "No target to follow. Select a target first.", "Нет цели, за которой идти. Сначала выбери цель.");
    public static string FollowSelf =>
        L("Das bist du selbst.", "That is you.", "Это ты.");

    public static string Following(string name) =>
        L($"Folge {name}.", $"Following {name}.", $"Следую за {name}.");
    public static string FollowStopped =>
        L("Folgen beendet.", "Follow stopped.", "Следование остановлено.");
    public static string FollowStoppedZone =>
        L("Folgen beendet, Gebiet gewechselt.", "Follow stopped, zone changed.", "Следование остановлено, зона сменилась.");
    public static string FollowTargetGone(string name) =>
        L($"{name} ist weg. Folgen beendet.", $"{name} is gone. Follow stopped.", $"Больше не вижу {name}. Следование остановлено.");
    public static string FollowAbortedNoResponse =>
        L("Folgen abgebrochen, vnavmesh antwortet nicht.", "Follow aborted, vnavmesh not responding.", "Следование прервано, vnavmesh не отвечает.");
    public static string FollowAbortedUnavailable =>
        L("Folgen abgebrochen, vnavmesh nicht verfügbar.", "Follow aborted, vnavmesh not available.", "Следование прервано, vnavmesh недоступен.");

    public static string MeshLoading =>
        L("Wegenetz wird geladen.", "Loading navmesh.", "Навигационная сетка загружается.");
    public static string MeshPercent(int percent) =>
        L($"Wegenetz {percent} Prozent.", $"Navmesh {percent} percent.", $"Навигационная сетка {percent} процентов.");
    public static string MeshReady =>
        L("Wegenetz fertig geladen.", "Navmesh loaded.", "Навигационная сетка загружена.");
    public static string MeshAborted =>
        L("Wegenetz-Aufbau abgebrochen.", "Navmesh build aborted.", "Построение навигационной сетки прервано.");
    public static string MeshStillLoading(float percent) =>
        L($"Wegenetz lädt noch, {percent:F0} Prozent. Gleich nochmal versuchen.", $"Navmesh still loading, {percent:F0} percent. Try again shortly.", $"Навигационная сетка ещё грузится, {percent:F0} процентов. Попробуй ещё раз чуть позже.");
    public static string MeshNotReady =>
        L("Wegenetz ist noch nicht bereit. Gleich nochmal versuchen.", "Navmesh is not ready yet. Try again shortly.", "Навигационная сетка ещё не готова. Попробуй ещё раз чуть позже.");
    public static string PathfindBusy =>
        L("Wegfindung läuft schon. Gleich nochmal versuchen.", "Pathfinding is already running. Try again shortly.", "Поиск пути уже идёт. Попробуй чуть позже.");
    public static string AutoWalkUnavailable =>
        L("Auto-Lauf nicht verfügbar. Das Plugin vnavmesh fehlt oder ist nicht geladen.", "Auto-walk not available. The vnavmesh plugin is missing or not loaded.", "Автобег недоступен. Плагин vnavmesh отсутствует или не загружен.");

    public static string WalkingTo(string name) =>
        L($"Laufe zu {name}.", $"Walking to {name}.", $"Иду к {name}.");

    /// <summary>
    /// Der Lauf startet zu einem Ersatzpunkt, weil das Ziel unter etwas Begehbarem
    /// steht (Bruecke, Unterfuehrung, Keller - siehe
    /// <c>AutoWalkService.TryStepOutFromUnderCeiling</c>). Sagt die Entfernung
    /// gleich mit: sonst klingt der Lauf wie jeder andere, endet aber ein Stueck
    /// vom Ziel entfernt.
    /// </summary>
    public static string WalkingToBelowLedge(string name, float metres) =>
        L($"{name} liegt unter einem Vorsprung. Laufe bis auf {metres:F0} Meter heran.", $"{name} is under an overhang. Walking to within {metres:F0} meters of it.", $"{name} под выступом. Подойду на {metres:F0} метров.");

    /// <summary>Ankunft am Ersatzpunkt: das Ziel selbst liegt noch die genannte
    /// Strecke in der genannten Himmelsrichtung. Richtung statt links/rechts aus
    /// demselben Grund wie ueberall sonst in der Navigation.</summary>
    public static string ArrivedBelowLedge(string name, float metres, string direction) =>
        L($"Angekommen. {name} ist {MetersRemaining(metres)} nach {direction}, unter dem Vorsprung.", $"Arrived. {name} is {MetersRemaining(metres)} to the {direction}, under the overhang.", $"Пришёл. {name}: {MetersRemaining(metres)} на {direction}, под выступом.");

    // ── Fliegen (V5.96) ───────────────────────────────────────────────────────
    // Der Auto-Lauf fliegt, wo das Spiel es zulaesst. Die Ansagen halten den
    // Spieler ueber jeden Wechsel des Fortbewegungsmittels auf dem Laufenden:
    // wer nicht sieht, dass die Figur auf einem Reittier sitzt, muss es hoeren -
    // sonst erklaert nichts, warum die Tasten sich ploetzlich anders anfuehlen.

    /// <summary>Der Lauf wird ein Flug. Gesprochen statt <see cref="WalkingTo"/>,
    /// nicht zusaetzlich - zwei Saetze zum Start waeren eine Ansage zu viel.</summary>
    public static string FlyingTo(string name) =>
        L($"Fliege zu {name}.", $"Flying to {name}.", $"Лечу к {name}.");

    /// <summary>Angekommen und gelandet. Eigener Satz statt
    /// <see cref="TargetReached"/>, weil die Landung mit zum Ergebnis gehoert:
    /// erst am Boden laesst sich reden, sammeln und kaempfen.</summary>
    public static string FlightArrived(string name) =>
        L($"Angekommen und gelandet: {name}.", $"Arrived and landed: {name}.", $"Прилетел и приземлился: {name}.");

    /// <summary>Der Spieler fliegt, aber es kam kein Flugweg zustande. Der Lauf
    /// geht am Boden weiter, und genau das sagt der Satz - Stille waere hier von
    /// einem Abbruch nicht zu unterscheiden.</summary>
    public static string NoFlightPathWalkingInstead =>
        L("Kein Flugweg gefunden, ich laufe.", "No flight route found, walking instead.", "Воздушный путь не найден, иду пешком.");

    /// <summary>
    /// Die Suche nach dem Flugweg laeuft noch. Gesprochen erst, wenn sie laenger
    /// dauert als <c>AutoWalkService.FlightSearchNoticeS</c> - bei kurzen Strecken
    /// ist sie in Sekundenbruchteilen durch und der Satz waere nur Laerm.
    ///
    /// <para>WARUM ES DIESEN SATZ BRAUCHT: die Voxel-Suche im Luftraum brauchte
    /// fuer 800 bis 900 Meter gemessene 19 bis 25 Sekunden (Log 2026-09-01,
    /// 21:11 bis 21:13). So lange Stille ist von einem Absturz nicht zu
    /// unterscheiden.</para>
    /// </summary>
    public static string FlightPathSearching =>
        L("Suche den Flugweg.", "Searching for a flight route.", "Ищу воздушный путь.");

    /// <summary>Die Notbremse hat gezogen: vnavmesh rechnet nach
    /// <c>AutoWalkService.FlightStartTimeoutS</c> immer noch. Es wird NICHT auf den
    /// Bodenweg ausgewichen - eine laufende Suche laesst sich nicht abbrechen und
    /// wuerde spaeter in den Bodenlauf hineinsteuern.</summary>
    public static string FlightSearchTooSlow =>
        L("Die Suche nach dem Flugweg dauert zu lange. Ich breche ab.", "The flight route search is taking too long. Stopping.", "Поиск воздушного пути слишком долгий. Прекращаю.");

    /// <summary>Eine Wegsuche laeuft noch, eine zweite nimmt vnavmesh nicht an
    /// (<c>AsyncMoveRequest.MoveTo</c> gibt dann false zurueck). Der Spieler wird
    /// darum gebeten, es gleich noch einmal zu versuchen.</summary>
    public static string PathSearchStillBusy =>
        L("Die Wegsuche läuft noch. Gleich noch einmal versuchen.", "A path search is still running. Try again in a moment.", "Поиск пути ещё идёт. Попробуй чуть позже.");

    // ── Update über das Menü (V5.97) ──────────────────────────────────────────
    // Bis hierher hiess ein Update: Spiel beenden, Installer starten. Das Plugin
    // kann sich selbst erneuern, weil seine geladene DLL nicht gesperrt ist und
    // Dalamud bei einer Aenderung neu laedt - siehe UpdateService.

    /// <summary>Menuepunkt und Titel der Update-Ebene.</summary>
    public static string UpdateTitle =>
        L("Aktualisierung", "Update", "Обновление");

    /// <summary>Zeile, die die laufende Fassung nennt.</summary>
    public static string UpdateInstalledVersion(string version) =>
        L($"Installiert: Fassung {version}", $"Installed: version {version}", $"Установлена версия {version}");

    /// <summary>Menuepunkt: beim Server nachfragen.</summary>
    public static string UpdateCheckNow =>
        L("Nach Aktualisierung suchen", "Check for update", "Проверить обновление");

    /// <summary>Quittung beim Start der Abfrage.</summary>
    public static string UpdateChecking =>
        L("Suche nach einer neuen Fassung.", "Checking for a new version.", "Ищу новую версию.");

    /// <summary>Es gibt nichts Neues.</summary>
    public static string UpdateUpToDate(string version) =>
        L($"Fassung {version} ist die neueste.", $"Version {version} is the latest.", $"Версия {version} самая новая.");

    /// <summary>Es gibt etwas Neues.</summary>
    public static string UpdateAvailable(string version) =>
        L($"Fassung {version} ist verfügbar.", $"Version {version} is available.", $"Версия {version} доступна.");

    /// <summary>Menuepunkt: die gefundene Fassung einspielen.</summary>
    public static string UpdateInstallNow(string version) =>
        L($"Fassung {version} jetzt einspielen", $"Install version {version} now", $"Установить версию {version}");

    /// <summary>Quittung beim Start des Einspielens.</summary>
    public static string UpdateInstalling(string version) =>
        L($"Lade Fassung {version}. Einen Moment.", $"Downloading version {version}. One moment.", $"Загружаю версию {version}. Секунду.");

    /// <summary>
    /// Fertig geschrieben. Das Neuladen macht Dalamud danach von selbst - deshalb
    /// wird hier angekuendigt und nicht gemeldet: die naechste Stimme, die der
    /// Spieler hoert, ist die des frisch geladenen Plugins.
    /// </summary>
    public static string UpdateInstalledRestarting(string version) =>
        L($"Fassung {version} eingespielt. Das Plugin lädt sich jetzt neu.", $"Version {version} installed. The plugin is reloading now.", $"Версия {version} установлена. Плагин сейчас перезагрузится.");

    /// <summary>Die Abfrage oder das Einspielen ist gescheitert.</summary>
    public static string UpdateFailed =>
        L("Die Aktualisierung hat nicht geklappt. Einzelheiten stehen im Log.", "The update failed. Details are in the log.", "Обновление не удалось. Подробности в логе.");

    /// <summary>
    /// Die neue Fassung aendert Tolk oder die NVDA-Bruecke. Beide haengen im
    /// Spielprozess und lassen sich nicht ersetzen, solange es laeuft.
    /// </summary>
    public static string UpdateNeedsInstaller =>
        L("Diese Aktualisierung ändert Dateien, die das laufende Spiel " +
                     "festhält. Bitte das Spiel beenden und den Installer benutzen.",
                     "This update changes files the running game holds open. " +
                     "Please close the game and use the installer.",
                     "Это обновление меняет файлы, которые держит открытым запущенная игра. " +
                     "Закрой игру и запусти установщик.");

    /// <summary>
    /// Das Plugin stammt aus dem Dalamud-Repository, nicht vom Installer. Dort
    /// gehoeren die Dateien Dalamud, und ein Update von hier aus wuerde seine
    /// Buchfuehrung ueberschreiben.
    /// </summary>
    public static string UpdateNotSelfManaged =>
        L("Diese Installation wird von Dalamud verwaltet und kann sich " +
                     "nicht selbst aktualisieren.",
                     "This installation is managed by Dalamud and cannot update itself.",
                     "Этой установкой управляет Dalamud, сама она обновиться не может.");

    /// <summary>
    /// Im Kampf oder waehrend eines Auto-Laufs wird nicht eingespielt: das
    /// Neuladen reisst mitten in der Bewegung alle Tasten und Ansagen weg.
    /// </summary>
    public static string UpdateBusyNow =>
        L("Nicht im Kampf oder während einer Laufstrecke. " +
                     "Bitte danach noch einmal.",
                     "Not during combat or while a walk is running. " +
                     "Please try again afterwards.",
                     "Не во время боя и не во время перехода. Попробуй после.");

    /// <summary>
    /// Der Flug hat vor dem Ziel aufgegeben. Bewusst NICHT der Wortlaut des
    /// Bodenlaufs: "hier endet der begehbare Weg" waere hundert Meter ueber dem
    /// Boden schlicht falsch. Nennt Richtung und - wenn nennenswert - die Hoehe,
    /// damit der Spieler nach der Landung weiss, wohin es weitergeht.
    /// </summary>
    public static string FlightEndedRemaining(float distance, string direction, float rise) =>
        MathF.Abs(rise) >= 5f
            ? L($"Flug beendet und gelandet. Noch {MetersRemaining(distance)} nach {direction}, " +
                $"{(rise > 0 ? "das Ziel liegt höher" : "das Ziel liegt tiefer")}.",
                $"Flight ended and landed. {MetersRemaining(distance)} to the {direction}, " +
                $"{(rise > 0 ? "the target is higher up" : "the target is further down")}.",
                $"Полёт окончен, приземлился. Осталось {MetersRemaining(distance)} на {direction}, " +
                $"{(rise > 0 ? "цель выше" : "цель ниже")}.")
            : L($"Flug beendet und gelandet. Noch {MetersRemaining(distance)} nach {direction}.",
                $"Flight ended and landed. {MetersRemaining(distance)} to the {direction}.",
                $"Полёт окончен, приземлился. Осталось {MetersRemaining(distance)} на {direction}.");

    /// <summary>
    /// Warum hier nicht geflogen wird. Nur auf Nachfrage gesprochen (siehe
    /// <c>/acc fly</c>) - bei jedem Lauf gesagt waere es in Staedten eine
    /// Dauerschleife.
    /// </summary>
    public static string FlightBlockedReason(FlightBlock reason) => reason switch
    {
        FlightBlock.NoVolume => L("Hier kann nicht geflogen werden. In Städten, Dungeons und Innenräumen gibt es keine Flugstrecken.",
            "Flying is not possible here. Cities, dungeons and interiors have no air routes.",
            "Здесь летать нельзя. В городах, подземельях и помещениях воздушных путей нет."),
        FlightBlock.NoMount => L("Hier sind keine Reittiere erlaubt, also wird auch nicht geflogen.",
            "Mounts are not allowed here, so there is no flying either.",
            "Здесь маунты запрещены, поэтому и полёта нет."),
        FlightBlock.AetherCurrents => L("Laut Spielstand fehlen dir hier noch Ätherströme.",
            "According to your progress you are still missing aether currents here.",
            "Судя по прогрессу, здесь тебе ещё не хватает эфирных потоков."),
        _ => L("Hier gibt es Flugstrecken.", "There are air routes here.", "Здесь есть воздушные пути."),
    };

    /// <summary>Die angeforderte Landung laeuft (<c>/acc land</c>). Gesprochen
    /// beim Start, weil der Sinkflug je nach Hoehe ein paar Sekunden dauert und
    /// ohne Ansage nichts zu passieren scheint.</summary>
    public static string Landing =>
        L("Lande.", "Landing.", "Сажусь.");

    /// <summary>Unten und abgestiegen.</summary>
    public static string Landed =>
        L("Gelandet.", "Landed.", "Приземлился.");

    /// <summary>Landen angefordert, ohne auf einem Reittier zu sitzen.</summary>
    public static string NotFlying =>
        L("Du sitzt auf keinem Reittier.", "You are not on a mount.", "Ты не на маунте.");

    /// <summary>
    /// Zustandsansage des Umschalters (<c>/acc fly</c>). Sagt beim Einschalten
    /// gleich dazu, dass der Spieler selbst aufsitzen und abheben muss - sonst
    /// wartet er auf einen Flug, den das Plugin nie anfaengt.
    /// </summary>
    public static string FlightToggled(bool enabled) =>
        L(enabled
              ? "Fliegen beim Auto-Lauf ein. Ruf dein Reittier und heb selbst ab, dann fliegt der Auto-Lauf."
              : "Fliegen beim Auto-Lauf aus. Es wird immer gelaufen.",
          enabled
              ? "Flying during auto-walk on. Summon a mount and take off yourself, then auto-walk flies."
              : "Flying during auto-walk off. It will always walk.",
          enabled
              ? "Полёт при автопередвижении включён. Вызови маунта и взлетай сам, дальше автопередвижение полетит."
              : "Полёт при автопередвижении выключен. Всегда иду пешком.");

    public static string AutoWalkStopped =>
        L("Auto-Lauf gestoppt.", "Auto-walk stopped.", "Автобег остановлен.");
    public static string ArrivedNewZone =>
        L("Angekommen, neues Gebiet erreicht.", "Arrived, reached a new area.", "Прибыл, новая местность.");
    public static string AutoWalkAbortedNoResponse =>
        L("Auto-Lauf abgebrochen, vnavmesh antwortet nicht.", "Auto-walk aborted, vnavmesh not responding.", "Автобег прерван, vnavmesh не отвечает.");

    /// <summary>Distance-remaining fragment: metres, or an "unknown" phrase for NaN.</summary>
    public static string MetersRemaining(float distance) =>
        float.IsNaN(distance)
            ? (L("Ziel unbekannt", "target unknown", "цель неизвестна"))
            : (L($"{distance:F0} Meter", $"{distance:F0} meters", $"{distance:F0} метров"));
    public static string StillToGo(float distance) =>
        L($"Noch {MetersRemaining(distance)}.", $"{MetersRemaining(distance)} remaining.", $"Осталось {MetersRemaining(distance)}.");
    public static string AutoWalkEndedRemaining(float distance) =>
        L($"Auto-Lauf beendet, noch {MetersRemaining(distance)}.", $"Auto-walk ended, {MetersRemaining(distance)} remaining.", $"Автобег завершён, осталось {MetersRemaining(distance)}.");
    public static string StuckRemaining(float distance) =>
        L($"Ich stecke fest, noch {MetersRemaining(distance)}. Auto-Lauf beendet.", $"I'm stuck, {MetersRemaining(distance)} remaining. Auto-walk ended.", $"Я застрял, осталось {MetersRemaining(distance)}. Автобег завершён.");
    /// <summary>Same, with the culprit named (see <see cref="ObstacleService"/>).
    /// "Ich stecke fest" says nothing about what to do; the blocker does.</summary>
    public static string StuckBehind(string blocker, float distance) =>
        L($"Ich komme nicht weiter, {blocker} steht im Weg. Noch {MetersRemaining(distance)}. Auto-Lauf beendet.", $"I cannot get any further, {blocker} is in the way. {MetersRemaining(distance)} remaining. Auto-walk ended.", $"Дальше не пройти, {blocker} мешает. Осталось {MetersRemaining(distance)}. Автобег завершён.");
    public static string NoPathTo(string name, string hint) =>
        L($"Kein Weg zu {name} gefunden.{hint}", $"No path to {name} found.{hint}", $"Путь к {name} не найден.{hint}");
    /// <summary>The walkable mesh around the player has no connection to the
    /// target at all - said at once, before any step, instead of a route.</summary>
    public static string NoMeshConnection(string name, float distance, string direction) =>
        L($"Kein Weg zu {name}: das Wegenetz verbindet deinen Standort nicht mit dem Ziel. Es liegt {MetersRemaining(distance)} nach {direction}.",
          $"No path to {name}: the navigation mesh does not connect where you stand to the target. It is {MetersRemaining(distance)} to the {direction}.",
          $"Пути к {name} нет: навигационная сетка не связывает твоё место с целью. Она в {MetersRemaining(distance)} на {direction}.");
    /// <summary>Appended to a route preview whose path ends short of the target.</summary>
    public static string RouteEndsShort(float shortfall) =>
        L($" Das Wegenetz reicht nicht bis zum Ziel, der Weg endet {MetersRemaining(shortfall)} davor.",
          $" The navigation mesh does not reach the target; the path ends {MetersRemaining(shortfall)} short of it.",
          $" Навигационная сетка не доходит до цели, путь кончается за {MetersRemaining(shortfall)} до неё.");
    /// <summary>Appended where the mesh ends short of the target and no trail of
    /// ours exists there yet. Names the configured recording key.</summary>
    public static string RecordTrailHint(string key) =>
        L($" Wenn du den Weg dorthin kennst, lauf ihn einmal selbst ab: {key} startet und beendet die Aufzeichnung einer Spur. Danach nehme ich sie.",
          $" If you know the way there, walk it once yourself: {key} starts and stops recording a trail. I will use it after that.",
          $" Если знаешь дорогу туда, пройди её один раз сам: {key} начинает и заканчивает запись дорожки. Потом я буду её использовать.");
    /// <summary>
    /// Appended to the stuck message in a housing ward. Names the cause AND the
    /// one-line remedy, because neither is the player's doing: the mesh vnavmesh
    /// built on entering the zone predates the houses (see
    /// AutoWalkService.TrailHint for the measurement), and rebuilding it fixes
    /// the walk outright.
    /// </summary>
    /// <summary>
    /// Spoken once on entering a housing ward, when the mesh gets rebuilt so it
    /// knows the houses. Says WHY the wait happens - a build starting by itself
    /// would otherwise be an unexplained ten seconds of progress numbers.
    /// </summary>
    public static string HousingMeshRebuilding => L("Wohngebiet. Wegenetz wird neu gebaut, damit die Häuser darin stehen.", "Housing ward. Rebuilding the navigation mesh so it includes the houses.", "Жилой район. Навигационная сетка строится заново, чтобы в неё вошли дома.");

    public static string HousingFenceHint => L(" Das Wegenetz ist hier älter als die Häuser. Mit dem Befehl vnav rebuild neu bauen lassen.", " The navigation mesh here is older than the houses. Rebuild it with the vnav rebuild command.", " Навигационная сетка здесь старше домов. Перестрой её командой vnav rebuild.");
    /// <summary>The walk ran as far as the walkable mesh goes. Says the direction
    /// too, because "still 454 metres" without a bearing leaves the player with
    /// nothing to do next.</summary>
    public static string WalkMeshEndsHere(float distance, string direction) =>
        L($"Weiter komme ich nicht, hier endet der begehbare Weg. Noch {MetersRemaining(distance)} nach {direction}.", $"This is as far as the walkable path goes. {MetersRemaining(distance)} to the {direction}.", $"Дальше не пройду, здесь кончается проходимый путь. Осталось {MetersRemaining(distance)} на {direction}.");

    /// <summary>
    /// Same dead end, but the remaining metres are mostly VERTICAL. Without this
    /// the walk reports "6 metres to the south-west" while the target sits on a
    /// ledge overhead, and the player walks in circles looking for it on their own
    /// level. <paramref name="rise"/> is signed: positive means the target is
    /// above, negative below.
    /// </summary>
    public static string WalkMeshEndsBelowOrAbove(float distance, string direction, float rise)
    {
        var flat = WalkMeshEndsHere(distance, direction);
        var metres = MathF.Abs(rise);
        return L($"{flat} Davon {metres:F0} Meter {(rise > 0 ? "nach oben" : "nach unten")} - " +
                 $"das Ziel liegt {(rise > 0 ? "ueber" : "unter")} dir.",
                 $"{flat} {metres:F0} meters of that {(rise > 0 ? "up" : "down")} - " +
                 $"the target is {(rise > 0 ? "above" : "below")} you.",
                 $"{flat} Из них {metres:F0} метров {(rise > 0 ? "вверх" : "вниз")} - " +
                 $"цель {(rise > 0 ? "над тобой" : "под тобой")}.");
    }

    /// <summary>Walk starts toward a measured opening onto the destination storey.
    /// The opening is not the quest. Arrival uses <see cref="DescentHere"/>.</summary>
    public static string WalkingToDescent(string name) =>
        L($"Laufe zum Abgang von {name}.", $"Walking to the way down to {name}.", $"Иду к спуску к {name}.");

    /// <summary>No opening to the destination storey was measured. The walk stays
    /// on this floor. This does not tell the player to search the walls.</summary>
    public static string WalkingToNoStoreyLink(string name, float rise) =>
        L($"Keinen {StoreyLinkWord(rise)} gemessen. Laufe auf diesem Boden Richtung {name}.{TargetHeight(rise)}",
          $"No {StoreyLinkWordEn(rise)} measured. Walking on this floor toward {name}.{TargetHeight(rise)}",
          $"Переход между этажами не измерен. Иду по этому полу к {name}.{TargetHeight(rise)}");

    /// <summary>The player is at the measured opening. Names the remaining
    /// horizontal gap and the height. Does not say the quest was reached.</summary>
    public static string DescentHere(string name, float flatMetres, string direction, float rise) =>
        L($"Abgang. {name} liegt noch {flatMetres:F0} Meter {direction}.{TargetHeight(rise)}",
          $"Way down. {name} is still {flatMetres:F0} meters {direction}.{TargetHeight(rise)}",
          $"Спуск. {name} ещё в {flatMetres:F0} метрах, направление {direction}.{TargetHeight(rise)}");

    /// <summary>The floor was measured and no opening reaches the destination storey.</summary>
    public static string NoStoreyLinkMeasured(string name, float flatMetres, string direction, float rise) =>
        L($"Keinen {StoreyLinkWord(rise)} auf die Höhe von {name} gemessen. Noch {flatMetres:F0} Meter {direction}.{TargetHeight(rise)}",
          $"No {StoreyLinkWordEn(rise)} to the height of {name} was measured. {flatMetres:F0} meters {direction} left.{TargetHeight(rise)}",
          $"Переход на высоту {name} не измерен. Осталось {flatMetres:F0} метров, направление {direction}.{TargetHeight(rise)}");

    /// <summary>
    /// The next coordinate written down for this step. Not a measured opening
    /// and not the quest itself. <paramref name="rise"/> is signed.
    /// </summary>
    public static string RecordedPointWalk(string name, float flatMetres, string direction, float rise) =>
        L($"Laufe den eingetragenen Punkt von {name}. Noch {flatMetres:F0} Meter {direction}.{TargetHeight(rise)}",
          $"Walking the recorded point for {name}. {flatMetres:F0} meters {direction} left.{TargetHeight(rise)}",
          $"Иду к записанной точке для {name}. Осталось {flatMetres:F0} метров, направление {direction}.{TargetHeight(rise)}");

    /// <summary>The straight walk to the recorded point was dropped or the character stopped.</summary>
    public static string RecordedPointBlocked(string name) =>
        L($"Den eingetragenen Punkt von {name} erreiche ich nicht. Lauf beendet.",
          $"I cannot reach the recorded point for {name}. Walk ended.",
          $"Записанную точку для {name} не достичь. Бег завершён.");

    /// <summary>The walk is going to the mill door, not to the quest trigger yet.</summary>
    public static string MillDoorApproach(string name) =>
        L($"Laufe zur Tür von {name}.", $"Walking to the door for {name}.", $"Иду к двери для {name}.");

    /// <summary>The short same-floor straight piece through the mill door. North, about 7 m.</summary>
    public static string MillDoorStraight(string name) =>
        L($"Durch die Tür von {name}, sieben Meter geradeaus nach Norden.",
          $"Through the door for {name}, seven metres straight north.",
          $"Через дверь для {name}, семь метров прямо на север.");

    /// <summary>
    /// The recorded mill stair after the door. North on the upper floor, then down.
    /// Not a claim that the fight has started.
    /// </summary>
    public static string MillStair(string name) =>
        L($"Laufe die Treppe zu {name}. Erst nach Norden, dann nach unten.",
          $"Walking the stairs to {name}. North first, then down.",
          $"Иду по лестнице к {name}. Сначала на север, потом вниз.");

    /// <summary>The straight door piece was dropped or the character stopped on it.</summary>
    public static string MillDoorBlocked =>
        L("Durch die Tür komme ich nicht. Lauf beendet.",
          "I cannot get through the door. Walk ended.",
          "Через дверь не пройти. Бег завершён.");

    private static string StoreyLinkWord(float rise) => rise > 0f ? "Aufgang" : "Abgang";

    private static string StoreyLinkWordEn(float rise) => rise > 0f ? "way up" : "way down";
    /// <summary>Refuses a walk that would not move the character at all.</summary>
    public static string AlreadyAtTarget(string name) =>
        L($"Du bist schon bei {name}.", $"You are already at {name}.", $"Ты уже у {name}.");

    /// <summary>The "no path, near &lt;aetheryte&gt;" hint appended to a no-path
    /// announcement (empty when no aetheryte is close). The aetheryte name is
    /// game text; only the frame is translated.</summary>
    public static string NoPathAetheryteHint(string aetheryteName) =>
        L($" Das Ziel liegt nahe dem Ätheryt {aetheryteName}. Reise per Aethernet dorthin.", $" The destination is near the aetheryte {aetheryteName}. Travel there via the aethernet.", $" Цель рядом с эфиритом {aetheryteName}. Доберись туда через эфирную сеть.");

    // ── Orts-Namen (PlacesService) - der gesprochene Name, NICHT der interne
    //    TypeLabel (der bleibt als Identität deutsch, siehe PlacesService). ──
    /// <summary>Spoken name of the map flag waypoint.</summary>
    public static string FlagName => L("Markierung", "Flag", "Метка");
    /// <summary>Spoken name of a zone transition to a named map.</summary>
    public static string TransitionToName(string name) =>
        L($"Übergang nach {name}", $"Transition to {name}", $"Переход в {name}");
    /// <summary>Fallback spoken name for an unnamed aetheryte.</summary>
    public static string AetheryteFallbackName => L("Ätheryt", "Aetheryte", "Эфирит");

    // ════════════════════════════════════════════════════════════════
    //  NavigationService - Gehhilfe (walk guide)
    // ════════════════════════════════════════════════════════════════
    public static string WalkGuideEnded =>
        L("Gehhilfe beendet.", "Walk guide ended.", "Подсказки при ходьбе завершены.");
    public static string WalkGuideOff =>
        L("Gehhilfe aus.", "Walk guide off.", "Подсказки при ходьбе выключены.");
    public static string WalkGuideOn(string name) =>
        L($"Gehhilfe an: {name}.", $"Walk guide on: {name}.", $"Подсказки при ходьбе включены: {name}.");

    /// <summary>Gehhilfe startet auf einen Ersatzpunkt, weil das Ziel unter etwas
    /// Begehbarem steht. Eine einzige Zeile - ein zweiter Interrupt gleich danach
    /// wuerde die erste abschneiden.</summary>
    public static string WalkGuideOnBelowLedge(string name, float metres) =>
        L($"Gehhilfe an: {name}. Liegt unter einem Vorsprung, führe bis auf {metres:F0} Meter heran.", $"Walk guide on: {name}. It is under an overhang, guiding to within {metres:F0} meters of it.", $"Подсказки при ходьбе включены: {name}. Цель под выступом, подойду на {metres:F0} метров.");
    public static string NoPathStraightLine(string hint) =>
        L($"Kein Weg gefunden, führe in Luftlinie.{hint}", $"No path found, guiding in a straight line.{hint}", $"Путь не найден, веду по прямой.{hint}");
    // ════════════════════════════════════════════════════════════════
    //  TrailService - selbst abgelaufene Spuren ueber Netzluecken
    // ════════════════════════════════════════════════════════════════
    public static string TrailRecordingStarted => L("Spur wird aufgezeichnet. Lauf die Stelle jetzt ab und drueck die Taste am Ende noch einmal.", "Recording a trail. Walk the stretch now and press the key again at the end.", "Записываю дорожку. Пройди этот участок сейчас и нажми клавишу в конце ещё раз.");
    public static string TrailRecordingCancelledZone => L("Spur verworfen, du hast das Gebiet verlassen.", "Trail discarded, you left the area.", "Дорожка отброшена, ты покинул местность.");
    public static string TrailTooShort => L("Zu kurz, keine Spur gespeichert.", "Too short, no trail saved.", "Слишком коротко, дорожка не сохранена.");
    public static string TrailSaved(string name, float length) => L($"Spur gespeichert: {name}, {MetersRemaining(length)}.", $"Trail saved: {name}, {MetersRemaining(length)}.", $"Дорожка сохранена: {name}, {MetersRemaining(length)}.");
    /// <summary>Said out loud, not just logged: a trail that only works downhill
    /// is a promise the plugin cannot keep in reverse, and being stranded on the
    /// far side is exactly what happened in-game on 2026-08-09.</summary>
    public static string TrailOneWayOnly(float drop) => L($"Achtung, diese Spur ueberwindet {MetersRemaining(drop)} Hoehe und gilt deshalb nur in Laufrichtung. Fuer den Rueckweg zeichne bitte eine eigene Spur auf.", $"Careful: this trail covers {MetersRemaining(drop)} of height, so it only counts in the direction you walked it. Record a separate trail for the way back.", $"Внимание, эта дорожка идёт через перепад высоты {MetersRemaining(drop)} и работает только в одну сторону. Для обратного пути запиши отдельную дорожку.");
    public static string TrailDefaultName(int number) => L($"Verbindung {number}", $"Crossing {number}", $"Переход {number}");
    public static string TrailNoneHere => L("Keine Spuren in diesem Gebiet.", "No trails in this area.", "В этой местности нет дорожек.");
    public static string TrailCount(int count) => L($"{count} Spuren in diesem Gebiet.", $"{count} trails in this area.", $"{count} дорожек в этой местности.");
    public static string TrailListEntry(int number, string name, float length, bool bothWays) =>
        L($"{number}: {name}, {MetersRemaining(length)}, {(bothWays ? "in beide Richtungen" : "nur in Laufrichtung")}.",
          $"{number}: {name}, {MetersRemaining(length)}, {(bothWays ? "both ways" : "one way only")}.",
          $"{number}: {name}, {MetersRemaining(length)}, {(bothWays ? "в обе стороны" : "только в одну сторону")}.");
    public static string TrailUnknownNumber => L("Diese Nummer gibt es hier nicht.", "No trail with that number here.", "Такого номера здесь нет.");
    public static string TrailDeleted(string name) => L($"Spur geloescht: {name}.", $"Trail deleted: {name}.", $"Дорожка удалена: {name}.");
    public static string TrailCommandHelp => L("Sag Schrägstrich acc trails zum Auflisten, oder Schrägstrich acc trail del und die Nummer zum Löschen.", "Use slash acc trails to list them, or slash acc trail del and the number to delete one.", "Скажи слэш acc trails для списка, или слэш acc trail del и номер для удаления.");
    /// <summary>The auto-walk ran out of mesh and is taking a recorded trail.</summary>
    public static string TrailTaking(string name) => L($"Hier endet das Wegenetz, ich nehme {name}.", $"The navmesh ends here; taking {name}.", $"Здесь кончается навигационная сетка, беру {name}.");
    public static string TrailFinished => L("Spur zu Ende, ich laufe normal weiter.", "End of the trail, continuing normally.", "Дорожка кончилась, иду дальше как обычно.");
    /// <summary>Crossing a measured gap in the mesh (MeshBridgeService). Named
    /// separately from a recorded trail because the player did not record it and
    /// would otherwise wonder which trail is meant.</summary>
    public static string BridgeCrossing(string name) => L($"Das Wegenetz hat hier eine Luecke, ich gehe ueber {name}.", $"There is a gap in the navmesh here; crossing at {name}.", $"Здесь в навигационной сетке разрыв, перехожу через {name}.");
    /// <summary>The push into a zone line achieved nothing. Says what is true -
    /// something is in the way - rather than leaving the player guessing why
    /// nothing happened.</summary>
    public static string TransitionNudgeFailed(string name) => L($"Ich komme nicht in {name} hinein, da steht etwas im Weg.", $"I cannot get into {name}; something is in the way.", $"Не могу войти в {name}, что-то мешает.");

    /// <summary>Same, but the culprit is known (see <see cref="ObstacleService"/>).
    /// Knowing WHAT blocks decides what to do: another player moves on by
    /// themselves, a barrier never will.</summary>
    public static string TransitionNudgeBlocked(string name, string blocker) => L($"Ich komme nicht in {name} hinein, {blocker} steht im Weg.", $"I cannot get into {name}; {blocker} is in the way.", $"Не могу войти в {name}, {blocker} мешает.");

    /// <summary>An obstacle named for its own sake, without a walk around it.</summary>
    public static string BlockedBy(string blocker) => L($"{blocker} steht im Weg.", $"{blocker} is in the way.", $"{blocker} мешает.");

    /// <summary>A switched-on collision box that pushes the player out. Deliberately
    /// not called a wall: it is invisible and has no model, and the point of saying
    /// it at all is that it will not move - turn around.</summary>
    public static string ObstacleBarrier => L("eine unsichtbare Absperrung", "an invisible barrier", "невидимое ограждение");

    /// <summary>Scenery carrying collision - a crate, a fence, a gate. The game
    /// keeps no speakable name for these (measured with zone-probe 2026-08-22:
    /// only model and collision file names such as f1t0_a0_taru1.mdl), and
    /// inventing one would be a guess. The abbreviation goes to the log instead.</summary>
    public static string ObstacleScenery => L("ein festes Hindernis", "solid scenery", "прочное препятствие");
    /// <summary>vnavmesh threw our fixed point list away and started routing on
    /// its own (OnStuck + RetryOnStuck) - from here on nothing is under our
    /// control, so the walk ends honestly instead of drifting off.</summary>
    public static string TrailLost => L("Ich komme auf der Spur nicht durch, Lauf beendet.", "I cannot get through on the trail; walk ended.", "По дорожке не пройти, бег завершён.");

    /// <summary>The walk guide ran out of walkable mesh. Unlike the auto-walk
    /// nothing is stopped - the player does the walking - so the line says what
    /// actually changes: guidance continues as the crow flies.</summary>
    public static string GuideMeshEndsHere(float distance, string direction) =>
        L($"Hier endet der begehbare Weg. Noch {MetersRemaining(distance)} nach {direction}, ich führe ab jetzt in Luftlinie.", $"This is where the walkable path ends. {MetersRemaining(distance)} to the {direction}; guiding in a straight line from here.", $"Здесь кончается проходимый путь. Осталось {MetersRemaining(distance)} на {direction}, дальше веду по прямой.");

    // ════════════════════════════════════════════════════════════════
    //  HotbarService - Aktionsleiste & Skill-Browser
    // ════════════════════════════════════════════════════════════════
    public static string HotbarUnavailable =>
        L("Aktionsleiste nicht verfügbar.", "Hotbar not available.", "Панель действий недоступна.");
    public static string HotbarEmpty(int bar) =>
        L($"Aktionsleiste {bar} ist leer.", $"Hotbar {bar} is empty.", $"Панель действий {bar} пуста.");
    public static string HotbarPrefix(int bar) =>
        L($"Aktionsleiste {bar}. ", $"Hotbar {bar}. ", $"Панель действий {bar}. ");
    /// <summary>Spoken name of a keyboard modifier, including the joining plus.
    /// The game's keybind table carries only modifier FLAGS (KeyModifierFlag),
    /// never a display name, so KeybindService builds the label itself - and it
    /// has to follow "/acc lang" like everything else that is spoken. Before
    /// 2026-09-05 these were hardcoded German and leaked "Strg" into English
    /// announcements (user report).</summary>
    public static string ModifierCtrl => L("Strg+", "Ctrl+", "Ctrl+");
    public static string ModifierShift => L("Umschalt+", "Shift+", "Shift+");
    public static string ModifierAlt => L("Alt+", "Alt+", "Alt+");

    /// <summary>
    /// Every part of a configured hotkey that is German only because the config
    /// format is German, as it should be SPOKEN in English ("Strg+Umschalt+Einfg"
    /// -> "Ctrl+Shift+Insert", "BildAb" -> "PageDown").
    /// <para>
    /// The config format itself cannot be translated at the source:
    /// <see cref="KeyNames.NameToVk"/> looks the string up verbatim and the
    /// version migrations in Plugin.cs compare against the exact spelling. The
    /// translation therefore happens here, at the point where a binding is read
    /// out loud. Keys whose name is identical in both languages (letters, digits,
    /// F-keys, "Numpad3") are absent and pass through.
    /// </para>
    /// <para>
    /// User report 2026-09-12: the gathering-log filter hint handed the raw config
    /// string to the announcement, so an English-speaking blind player heard
    /// "press Umschalt+Einfg" - German words read by a Russian screen reader.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, string> GermanKeyWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Strg"]        = "Ctrl",
        ["Umschalt"]    = "Shift",
        ["Leertaste"]   = "Space",
        ["Rücktaste"]   = "Backspace",
        ["Einfg"]       = "Insert",
        ["Entf"]        = "Delete",
        ["Pos1"]        = "Home",
        ["Ende"]        = "End",
        ["BildAuf"]     = "PageUp",
        ["BildAb"]      = "PageDown",
        ["NumpadKomma"] = "NumpadComma",
    };

    /// <summary>
    /// A configured hotkey ("Strg+F12") as it should be SPOKEN ("Ctrl+F12").
    /// German in German mode, English in English mode - both the modifiers and
    /// the key names, word by word (see <see cref="GermanKeyWords"/>).
    /// </summary>
    public static string SpokenKeyLabel(string configKey)
    {
        // Key names stay ENGLISH for German AND Russian (report 2026-09-10: the
        // Russian layer must not run them through the German word map - "Entfernen"
        // read out for Delete is the same defect as a German key name).
        if (IsGerman || Loc.IsRussian || string.IsNullOrEmpty(configKey)) return configKey;
        var parts = configKey.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var i = 0; i < parts.Length; i++)
            parts[i] = GermanKeyWords.GetValueOrDefault(parts[i], parts[i]);
        return string.Join("+", parts);
    }

    /// <summary>Slot label: main bar is "key X", other bars name bar+slot/key.</summary>
    public static string SlotMainKey(string key) =>
        L($"Taste {key}", $"key {key}", $"Клавиша {key}");
    public static string SlotBarKey(int bar, string key) =>
        L($"Leiste {bar}, Taste {key}", $"bar {bar}, key {key}", $"Панель {bar}, клавиша {key}");
    public static string SlotBarSlot(int bar, int slot) =>
        L($"Leiste {bar}, Slot {slot}", $"bar {bar}, slot {slot}", $"Панель {bar}, слот {slot}");
    public static string TargetSlotCurrent(string slotLabel, string current) =>
        L($"Ziel-{slotLabel}: {current}", $"Target {slotLabel}: {current}", $"Цель: {slotLabel}, {current}");
    public static string NoSkillSelected =>
        L("Kein Skill gewählt. Erst mit dem Skill-Browser blättern.", "No skill selected. Browse with the skill browser first.", "Умение не выбрано. Сначала пролистай список умений.");
    public static string NoTargetSlot =>
        L("Keine Ziel-Taste gewählt. Erst die Ziel-Taste wählen.", "No target slot selected. Select the target slot first.", "Целевая клавиша не выбрана. Сначала выбери целевую клавишу.");
    public static string AssignFailed =>
        L("Belegen fehlgeschlagen.", "Assignment failed.", "Не удалось назначить.");
    /// <summary>
    /// Header of the crafting tab in the assignment menu (user request
    /// 2026-09-26: her own tab for the craft actions, apart from the battle
    /// skills). Same shape as the other list headers so the menu sounds
    /// consistent.
    /// </summary>
    public static string CraftActionNeedsReassignment(string name) =>
        L($"{name} (Aktion neu zuweisen)", $"{name} (reassign this action)", $"{name} (переназначьте навык)");

    public static string CraftActionMenuOpened(int count) =>
        L($"Handwerks-Aktionen, {count} Einträge. Nummernblock 8 und 2 blättern, 4 oder 6 wechselt die Liste, Nummernblock 5 sagt die Beschreibung, Nummernblock 0 wählt, Nummernblock Komma zurück.", $"Crafting actions, {count} entries. Numpad 8 and 2 to browse, 4 or 6 switches the list, Numpad 5 reads the description, Numpad 0 selects, Numpad decimal to go back.", $"Действия крафта, {count} записей. Numpad 8 и 2 листают, Numpad 4 и 6 меняют список, Numpad 5 читает описание, Numpad 0 выбирает, Numpad точка назад.");
    public static string SkillAssigned(string name, string slotLabel) =>
        L($"{name} liegt jetzt auf {slotLabel}.", $"{name} is now on {slotLabel}.", $"{name} теперь на {slotLabel}.");
    public static string AssignFailedNoChange =>
        L("Belegen fehlgeschlagen, die Taste hat sich nicht geändert.", "Assignment failed, the key did not change.", "Не удалось назначить, клавиша не изменилась.");
    public static string PlayerDataNotReady =>
        L("Spielerdaten noch nicht bereit.", "Player data not ready yet.", "Данные игрока ещё не готовы.");
    public static string NoSkillsFound =>
        L("Keine Skills gefunden.", "No skills found.", "Умения не найдены.");
    /// <summary>Bare "slot N" label (no bar), used in the hotbar read-out.</summary>
    public static string SlotNumberWord(int slot) =>
        L($"Slot {slot}", $"slot {slot}", $"Слот {slot}");
    /// <summary>Target-bar summary: how many slots are filled, plus a warning
    /// when the bar has no keys bound.</summary>
    public static string TargetBarSummary(int bar, int filled, int total, bool anyKey) =>
        L($"Ziel-Leiste {bar}, {filled} von {total} belegt{(anyKey ? "" : ", keine Tasten zugewiesen")}.",
          $"Target bar {bar}, {filled} of {total} filled{(anyKey ? "" : ", no keys assigned")}.",
          $"Панель цели {bar}: занято {filled} из {total}{(anyKey ? "" : ", клавиши не назначены")}.");
    /// <summary>One browsed skill: name, level, where it currently sits (optional)
    /// and its position in the list.</summary>
    public static string SkillBrowseEntry(string name, int level, string? location, int index, int count) =>
        L($"{name}, Stufe {level}{(location != null ? $", liegt auf {location}" : "")}, {index} von {count}",
          $"{name}, level {level}{(location != null ? $", on {location}" : "")}, {index} of {count}",
          $"{name}, уровень {level}{(location != null ? $", стоит на {location}" : "")}, {index} из {count}");

    /// <summary>One browsed item: name, stack size, quality, where it currently
    /// sits (optional) and its position in the list. The count is spoken because
    /// a stack of one is a different decision than a stack of twenty.</summary>
    public static string ItemBrowseEntry(string name, int quantity, bool isHq, string? location, int index, int count) =>
        L($"{name}{(isHq ? HighQuality : "")}, {quantity} Stück{(location != null ? $", liegt auf {location}" : "")}, {index} von {count}",
          $"{name}{(isHq ? HighQuality : "")}, {quantity}{(location != null ? $", on {location}" : "")}, {index} of {count}",
          $"{name}{(isHq ? HighQuality : "")}, {quantity} шт.{(location != null ? $", стоит на {location}" : "")}, {index} из {count}");

    // ── Skill-Zuweisungs-Menü (modal, Nummernblock) ──
    /// <summary>Spoken when the modal skill menu opens, with the browse hint.</summary>
    public static string SkillMenuOpened(int count) =>
        L($"Skill-Zuweisung, {count} Skills. Nummernblock 8 und 2 blättern, 4 oder 6 wechselt die Liste, Nummernblock 0 wählt, Nummernblock Komma zurück.", $"Skill assignment, {count} skills. Numpad 8 and 2 to browse, 4 or 6 switches the list, Numpad 0 selects, Numpad decimal to go back.", $"Назначение умений, {count} умений. Numpad 8 и 2 листают, Numpad 4 и 6 меняют список, Numpad 0 выбирает, Numpad точка назад.");

    /// <summary>Spoken when the menu switches to the carried-item list.</summary>
    public static string ItemMenuOpened(int count) =>
        L($"Gegenstände, {count} Einträge. Nummernblock 8 und 2 blättern, 4 oder 6 wechselt die Liste, Nummernblock 0 wählt, Nummernblock Komma zurück.", $"Items, {count} entries. Numpad 8 and 2 to browse, 4 or 6 switches the list, Numpad 0 selects, Numpad decimal to go back.", $"Предметы, {count} записей. Numpad 8 и 2 листают, Numpad 4 и 6 меняют список, Numpad 0 выбирает, Numpad точка назад.");

    /// <summary>Spoken when the menu switches to the general-action list
    /// (Absteigen, Reittier-Roulette, Sprint, Teleport ...).</summary>
    public static string GeneralActionMenuOpened(int count) =>
        L($"Allgemeine Aktionen, {count} Einträge. Nummernblock 8 und 2 blättern, 4 oder 6 wechselt die Liste, Nummernblock 0 wählt, Nummernblock Komma zurück.", $"General actions, {count} entries. Numpad 8 and 2 to browse, 4 or 6 switches the list, Numpad 0 selects, Numpad decimal to go back.", $"Общие действия, {count} записей. Numpad 8 и 2 листают, Numpad 4 и 6 меняют список, Numpad 0 выбирает, Numpad точка назад.");

    /// <summary>Spoken when the menu switches to the mount list.</summary>
    public static string MountMenuOpened(int count) =>
        L($"Reittiere, {count} Einträge. Nummernblock 8 und 2 blättern, 4 oder 6 wechselt die Liste, Nummernblock 0 wählt, Nummernblock Komma zurück.", $"Mounts, {count} entries. Numpad 8 and 2 to browse, 4 or 6 switches the list, Numpad 0 selects, Numpad decimal to go back.", $"Маунты, {count} записей. Numpad 8 и 2 листают, Numpad 4 и 6 меняют список, Numpad 0 выбирает, Numpad точка назад.");

    /// <summary>Spoken when the menu switches to companion commands
    /// (Heilen, Warten, Folgen, Haltungen, Kunststücke …).</summary>
    public static string BuddyActionMenuOpened(int count) =>
        L($"Chocobo-Kommandos, {count} Einträge. Nummernblock 8 und 2 blättern, 4 oder 6 wechselt die Liste, Nummernblock 0 wählt, Nummernblock Komma zurück.", $"Chocobo commands, {count} entries. Numpad 8 and 2 to browse, 4 or 6 switches the list, Numpad 0 selects, Numpad decimal to go back.", $"Команды чокобо, записей {count}. Numpad 8 и 2 листают, 4 или 6 меняют список, Numpad 0 выбирает, Numpad запятая назад.");

    /// <summary>One browsed entry that has nothing but a name: general actions
    /// and mounts. Same shape as the other browse entries so the menu sounds
    /// consistent no matter which list is open.</summary>
    public static string PlainBrowseEntry(string name, string? location, int index, int count) =>
        L($"{name}{(location != null ? $", liegt auf {location}" : "")}, {index} von {count}",
          $"{name}{(location != null ? $", on {location}" : "")}, {index} of {count}",
          $"{name}{(location != null ? $", стоит на {location}" : "")}, {index} из {count}");

    /// <summary>Spoken when the menu switches to the quest-item list.</summary>
    public static string QuestItemMenuOpened(int count) =>
        L($"Quest-Gegenstände, {count} Einträge. Nummernblock 8 und 2 blättern, 4 oder 6 wechselt die Liste, Nummernblock 0 wählt, Nummernblock Komma zurück.", $"Quest items, {count} entries. Numpad 8 and 2 to browse, 4 or 6 switches the list, Numpad 0 selects, Numpad decimal to go back.", $"Предметы задания, {count} записей. Numpad 8 и 2 листают, Numpad 4 и 6 меняют список, Numpad 0 выбирает, Numpad точка назад.");

    /// <summary>One browsed quest item: name, how many are left, its cast time
    /// and where it already sits. The cast time matters in a fight - three
    /// seconds of standing still is a decision.</summary>
    public static string QuestItemBrowseEntry(string name, int quantity, byte castTime, string? location, int index, int count) =>
        L($"{name}, {quantity} Stück{(castTime > 0 ? $", Wirkzeit {castTime} Sekunden" : "")}{(location != null ? $", liegt auf {location}" : "")}, {index} von {count}",
          $"{name}, {quantity}{(castTime > 0 ? $", cast time {castTime} seconds" : "")}{(location != null ? $", on {location}" : "")}, {index} of {count}",
          $"{name}, {quantity} шт.{(castTime > 0 ? $", применение {castTime} с" : "")}{(location != null ? $", стоит на {location}" : "")}, {index} из {count}");

    /// <summary>Spoken when stepping the source list finds nothing else with
    /// entries - the player stays where they are.</summary>
    public static string SkillMenuNoOtherSource =>
        L("Keine andere Liste verfügbar.", "No other list available.", "Другого списка нет.");

    /// <summary>Announced when usable quest items arrive. Says what the loot
    /// channel does not: that they DO something, and how to reach them.</summary>
    public static string QuestItemReceived(string joined) =>
        L($"Quest-Gegenstand zum Benutzen: {joined}. Mit Strg und Nummernblock 0 auf die Leiste legen.", $"Usable quest item: {joined}. Put it on a bar with Ctrl and Numpad 0.", $"Предмет задания для использования: {joined}. Положи его на панель через Ctrl и Numpad 0.");

    // ── Zugang zum Ziel (Aufgangs-Erkennung) ─────────────────────────
    // Wenn das Ziel auf einer Fläche liegt, die im Wegenetz nicht an unserer
    // hängt (Schiffsdeck, Balkon, Empore), läuft der Auto-Lauf sonst stumm
    // gegen nichts. Diese Meldungen sagen stattdessen, WIE NAH man herankommt.

    /// <summary>Approach search: nothing selected to check.</summary>
    public static string ApproachNoTarget =>
        L("Kein Ziel gewählt. Erst ein Ziel anvisieren oder im Objekt-Browser auswählen.", "No destination selected. Target something first, or pick it in the object browser.", "Цель не выбрана. Сначала наведись на цель или выбери её в списке объектов.");

    /// <summary>Approach search: started (it takes a moment, so say so).</summary>
    public static string ApproachChecking(string target) =>
        L($"Prüfe den Weg zu {target}.", $"Checking the route to {target}.", $"Проверяю путь к {target}.");

    /// <summary>Approach search: a continuous route exists.</summary>
    public static string ApproachReachable(string target, float distance) =>
        L($"Zu {target} führt ein durchgehender Weg, {distance:F0} Meter.", $"There is a continuous route to {target}, {distance:F0} meters.", $"К {target} ведёт непрерывный путь, {distance:F0} метров.");

    /// <summary>Approach search: no route, and no reachable spot nearby either.</summary>
    public static string ApproachNone(string target) =>
        L($"Zu {target} führt kein Weg, und in der Nähe gibt es keinen erreichbaren Punkt. Der Zugang liegt weiter weg.", $"No route to {target}, and no reachable spot nearby either. The way in is further off.", $"К {target} пути нет, и рядом нет достижимой точки. Вход дальше отсюда.");

    /// <summary>Approach search: names the closest reachable spot, how to get
    /// there and how the destination sits relative to it.</summary>
    public static string ApproachFound(string target, float walkDistance, string compass,
                                       float gapDistance, float heightDiff)
    {
        var hoehe = heightDiff switch
        {
            >= 1f => L($", {heightDiff:F0} Meter ueber dir", $", {heightDiff:F0} meters above you",
                        $", {heightDiff:F0} метров над тобой"),
            <= -1f => L($", {-heightDiff:F0} Meter unter dir", $", {-heightDiff:F0} meters below you",
                        $", {-heightDiff:F0} метров под тобой"),
            _ => string.Empty,
        };
        return L(
            $"Kein durchgehender Weg zu {target}. Ich laufe zum naechstmoeglichen Punkt, " +
            $"{walkDistance:F0} Meter nach {compass}. Von dort ist das Ziel noch " +
            $"{gapDistance:F0} Meter entfernt{hoehe}.",
            $"No continuous route to {target}. Walking to the closest spot instead, " +
            $"{walkDistance:F0} meters {compass}. From there the destination is " +
            $"{gapDistance:F0} meters away{hoehe}.",
            $"Сквозного пути к цели {target} нет. Иду к ближайшей точке, " +
            $"{walkDistance:F0} метров на {compass}. Оттуда до цели ещё " +
            $"{gapDistance:F0} метров{hoehe}.");
    }

    /// <summary>Destination name for the walk to the near side of a gap.</summary>
    public static string GapCrossSpotName =>
        L("Übergangsstelle", "crossing point", "точка перехода");

    /// <summary>Now crossing a gap the navigation mesh does not cover.</summary>
    public static string GapCrossing =>
        L("Übergangsstelle erreicht. Überquere die Lücke.", "Crossing point reached. Crossing the gap now.", "Точка перехода достигнута. Пересекаю разрыв.");

    /// <summary>The game's collision module could not be reached.</summary>
    public static string GroundProbeUnavailable =>
        L("Die Kollisionsabfrage des Spiels ist nicht erreichbar.", "The game's collision query is unavailable.", "Запрос столкновений игры недоступен.");

    /// <summary>Result of the ground probe: how much floor was found and how
    /// much of it the navigation mesh does not cover.</summary>
    public static string GroundProbeResult(int hits, int withoutMesh) =>
        L($"Bodenmessung fertig. {hits} Treffer, davon {withoutMesh} ohne Wegenetz.", $"Ground probe done. {hits} hits, {withoutMesh} of them without navigation mesh.", $"Измерение земли завершено. {hits} попаданий, из них {withoutMesh} без навигационной сетки.");

    /// <summary>The crossing was surveyed for one zone only and we are elsewhere.</summary>
    public static string GapCrossWrongZone =>
        L("Diesen Übergang gibt es nur auf den Unteren Decks.", "This crossing only exists on the Lower Decks.", "Этот переход есть только на Нижних палубах.");

    /// <summary>Neither side of the gap can be walked to from where we stand.</summary>
    public static string GapCrossNoSide =>
        L("Von hier aus führt kein Weg zur Übergangsstelle.", "No route to the crossing point from here.", "Отсюда к точке перехода пути нет.");

    /// <summary>The walk to the crossing point did not arrive, so no crossing.</summary>
    public static string GapCrossTooFar =>
        L("Übergang abgebrochen - die Übergangsstelle wurde nicht erreicht.", "Crossing cancelled - the crossing point was not reached.", "Переход отменён — точка перехода не достигнута.");

    /// <summary>Name for the walk to an approach spot - the walk announcements
    /// must not claim we are heading for the destination itself.</summary>
    public static string ApproachSpotName(string target) =>
        L($"Zugang zu {target}", $"way in to {target}", $"подход к {target}");

    /// <summary>Name for the walk to the near side of a crossing. Like
    /// <see cref="ApproachSpotName"/> this only ever surfaces in a failure
    /// announcement - a crossing that works stays silent, the same way the
    /// near-miss redirect does.</summary>
    public static string CrossingSpotName(string target) =>
        L($"Übergang zu {target}", $"crossing to {target}", $"переход к {target}");

    /// <summary>Auto-walk refused to start: the destination hangs on a separate
    /// patch of the navigation mesh, so walking there is impossible.</summary>
    public static string TargetUnreachable(string target) =>
        L($"{target} ist nicht erreichbar - dorthin führt kein Weg.", $"{target} cannot be reached - no route leads there.", $"К {target} не добраться — пути туда нет.");

    // Es gab hier drei Ansagen rund um den Fall "Weg endet kurz vorm Ziel"
    // (Umleitung, Restfahrt, Restweg). Der User hat sie am 2026-08-07 direkt
    // nach dem Bau abgelehnt: "das ist evtl zu viel info, ich werd ja sehen wie
    // weit er vom ziel weg ist". Der Ablauf laeuft jetzt still durch; endet er
    // ohne Ankunft, greift AutoWalkEndedRemaining wie bei jedem anderen Lauf.

    /// <summary>Debug probe: the slot it wants to test is not free.</summary>
    public static string ProbeSlotOccupied =>
        L("Sonde braucht Taste 12 der ersten Leiste frei.", "Probe needs key 12 on the first bar to be free.", "Для зонда нужна свободная клавиша 12 на первой панели.");

    /// <summary>Debug probe: finished, results are in the log.</summary>
    public static string ProbeDone =>
        L("Sonde fertig, Ergebnis im Log.", "Probe finished, results in the log.", "Зонд завершён, результат в логе.");

    /// <summary>Spoken when the player carries nothing that can go on a bar.</summary>
    public static string NoUsableItems =>
        L("Keine benutzbaren Gegenstände in der Tasche.", "No usable items in your bag.", "В сумке нет предметов, которые можно использовать.");
    /// <summary>One browsed target key: its label, what is on it now, position
    /// in list. No "currently" filler word: this fires on every single press of
    /// Numpad 8/2 while looking for a free key, and the word carries nothing the
    /// position in the sentence does not already say (user 2026-09-05).</summary>
    public static string SkillMenuTargetEntry(string slotLabel, string current, int index, int count) =>
        L($"{slotLabel}, {current}, {index} von {count}", $"{slotLabel}, {current}, {index} of {count}", $"{slotLabel}, {current}, {index} из {count}");
    public static string SkillMenuClosed =>
        L("Zuweisungs-Menü geschlossen.", "Assignment menu closed.", "Меню назначения закрыто.");
    public static string SkillMenuNoTargets =>
        L("Keine belegbaren Tasten gefunden.", "No assignable keys found.", "Клавиш для назначения не найдено.");

    /// <summary>Spoken when the assignment menu opens on the KEY list - the menu
    /// asks which key to fill first and what goes on it second (user choice
    /// 2026-09-05, the reverse of the original order).</summary>
    public static string SkillMenuSlotsOpened(int count) =>
        L($"Tastenbelegung, {count} Tasten. Nummernblock 8 und 2 blättern, Nummernblock 0 wählt die Taste, Nummernblock Komma schließt.", $"Key assignment, {count} keys. Numpad 8 and 2 to browse, Numpad 0 picks the key, Numpad decimal closes.", $"Назначение клавиш, {count} клавиш. Numpad 8 и 2 листают, Numpad 0 выбирает клавишу, Numpad точка закрывает.");

    /// <summary>Spoken after a key is chosen: which key is being filled and what
    /// is on it now, right before the list of things that can go on it. No
    /// "currently" filler, same reasoning as <see cref="SkillMenuTargetEntry"/>
    /// (user 2026-09-05).</summary>
    public static string SkillMenuPickEntry(string slotLabel, string current) =>
        L($"{slotLabel} gewählt, {current}. Was soll darauf?", $"{slotLabel} selected, {current}. What goes on it?", $"{slotLabel} выбрана, {current}. Что на неё повесить?");

    /// <summary>Spoken when the menu returns to the key list - after a placement
    /// (the menu no longer closes) or when stepping back out of the lists.</summary>
    public static string SkillMenuBackAtSlots(int count) =>
        L($"Zurück zur Tastenauswahl, {count} Tasten.", $"Back to key selection, {count} keys.", $"Назад к выбору клавиши, {count} клавиш.");

    /// <summary>Spoken when the chosen key cannot be filled because not one of
    /// the sources has an entry to offer.</summary>
    public static string SkillMenuNothingToAssign =>
        L("Nichts zum Belegen verfügbar.", "Nothing available to assign.", "Нечего назначить.");

    // ── CooldownService: Fähigkeit wieder bereit ──
    public static string SkillReady(string name) =>
        L($"{name} bereit.", $"{name} ready.", $"{name} готово.");
    public static string JobProcReady(string name) =>
        L($"Effekt: {name}.", $"Effect: {name}.", $"Эффект: {name}.");
    public static string SkillChargeReady(string name, uint charges, ushort maxCharges) =>
        L($"{name} bereit, {charges} von {maxCharges} Ladungen.", $"{name} ready, {charges} of {maxCharges} charges.", $"{name} готово, {charges} из {maxCharges} зарядов.");
    public static string SkillReadyAnnounceOn =>
        L("Fähigkeit-bereit- und Effekt-Ansagen an.", "Ability-ready and effect announcements on.", "Оповещения о готовности умений и эффектах включены.");
    public static string SkillReadyAnnounceOff =>
        L("Fähigkeit-bereit- und Effekt-Ansagen aus.", "Ability-ready and effect announcements off.", "Оповещения о готовности умений и эффектах выключены.");

    // ── JobGaugeService: Job-Anzeige, etwas ist wieder verfügbar ──
    // Karfunkel-Arten (Rubin/Topas/Smaragd) und Primae (Ifrit/Titan/Garuda)
    // teilen dieselben Ready-Bits; der Name folgt der nutzbaren Aktion.
    public static string GaugeRubyReady =>
        L("Rubin bereit", "Ruby ready", "Рубин готов");
    public static string GaugeTopazReady =>
        L("Topas bereit", "Topaz ready", "Топаз готов");
    public static string GaugeEmeraldReady =>
        L("Smaragd bereit", "Emerald ready", "Изумруд готов");
    // Retired 2026-10-17. The player cannot summon every charged primal at once,
    // and a later patch can add more than three. Do not speak this phrase.
    public static string GaugeAllGemsReady =>
        L("alle drei bereit", "all three ready", "все три готовы");
    // Die Namen der Primae sind Eigennamen und in beiden Sprachen gleich; die
    // Sätze drumherum nicht.
    public static string GaugeIfritReady =>
        L("Ifrit bereit", "Ifrit ready", "Ифрит готов");
    public static string GaugeTitanReady =>
        L("Titan bereit", "Titan ready", "Титан готов");
    public static string GaugeGarudaReady =>
        L("Garuda bereit", "Garuda ready", "Гаруда готова");
    // Bewusst ohne Stapelzahl: wie das Spiel die Zahl kodiert, ist noch nicht
    // gemessen (siehe JobGaugeService.CollectSummoner).
    public static string GaugeAetherflowReady =>
        L("Ätherfluss bereit", "Aetherflow ready", "Поток эфира готов");
    public static string GaugeAttunementType(byte type) => type switch
    {
        1 => L("Rubin", "Ruby", "Рубин"),
        2 => L("Topas", "Topaz", "Топаз"),
        3 => L("Smaragd", "Emerald", "Изумруд"),
        _ => L("Einstimmung", "attunement", "Настройка"),
    };
    public static string GaugeAttunement(string type, byte count) =>
        L($"{type} {count}", $"{type} {count}", $"{type} {count}");
    public static string GaugeNothingReady =>
        L("Nichts bereit.", "Nothing ready.", "Ничего не готово.");
    public static string GaugeNoneForJob =>
        L("Für diesen Job gibt es keine Anzeige.", "This job has no gauge.", "Для этого джоба нет индикатора.");

    // Samurai (SAMGauge): Sen / Kenki / Meditation / Kaeshi. Rising-edge labels
    // match the Summoner style ("… bereit" / "… full") so the warning voice stays
    // short during a fight.
    public static string GaugeGetsuReady =>
        L("Getsu bereit", "Getsu ready", "Гэцу готов");
    public static string GaugeKaReady =>
        L("Ka bereit", "Ka ready", "Ка готов");
    public static string GaugeSetsuReady =>
        L("Setsu bereit", "Setsu ready", "Сэцу готов");
    public static string GaugeThreeSenReady =>
        L("drei Sen", "three Sen", "три сэн");
    public static string GaugeKenkiFull =>
        L("Kenki voll", "Kenki full", "Кэнки полон");
    public static string GaugeMeditationFull =>
        L("Meditation voll", "Meditation full", "Медитация полна");
    public static string GaugeTsubameReady =>
        L("Tsubame bereit", "Tsubame ready", "Цубамэ готов");
    public static string GaugeKenkiAmount(byte kenki) =>
        L($"Kenki {kenki}", $"Kenki {kenki}", $"Кэнки: {kenki}");
    public static string GaugeMeditationAmount(byte stacks) =>
        L($"Meditation {stacks}", $"Meditation {stacks}", $"Стеки медитации: {stacks}");

    /// <summary>Short "X full" / "X voll" for gauge capacity edges.</summary>
    public static string GaugeFull(string name) =>
        L($"{name} voll", $"{name} full", $"{name}: максимум");
    /// <summary>Short "X ready" / "X bereit" for ready-flag edges.</summary>
    public static string GaugeReady(string name) =>
        L($"{name} bereit", $"{name} ready", $"{name}: готово");
    /// <summary>On-demand amount readout.</summary>
    public static string GaugeAmount(string name, int value) =>
        $"{name} {value}";

    // Resource display names (DE/EN). Used by every Collect*/Announce* path.
    public static string GaugeNameBeast => L("Zorn", "Beast", "Зверь");
    public static string GaugeNameOath => L("Eid", "Oath", "Клятва");
    public static string GaugeNameBlood => L("Blut", "Blood", "Кровь");
    public static string GaugeNameDarkArts => L("Dunkle Künste", "Dark Arts", "Тёмное искусство");
    public static string GaugeNameAmmo => L("Patronen", "Cartridge", "Патрон");
    public static string GaugeNameChakra => L("Chakra", "Chakra", "Чакра");
    public static string GaugeNameBeastChakra => L("Tierchakra", "Beast Chakra", "Чакра зверя");
    public static string GaugeNameNadiLunar => L("Mond-Nadi", "Lunar Nadi", "Лунная нади");
    public static string GaugeNameNadiSolar => L("Sonnen-Nadi", "Solar Nadi", "Солнечная нади");
    public static string GaugeNameNadiBoth => L("beide Nadi", "both Nadi", "обе нади");
    public static string GaugeNameNinki => L("Ninki", "Ninki", "Нинки");
    public static string GaugeNameKazematoi => L("Kazematoi", "Kazematoi", "Кадзэматои");
    public static string GaugeNameSoul => L("Seele", "Soul", "Душа");
    public static string GaugeNameShroud => L("Schleier", "Shroud", "Покров");
    public static string GaugeNameEnshroud => L("Schleierform", "Enshroud", "Облачение");
    public static string GaugeNameVoidShroud => L("Leerenschleier", "Void Shroud", "Покров пустоты");
    public static string GaugeNameLemureShroud => L("Lemurenschleier", "Lemure Shroud", "Покров лемура");
    public static string GaugeNameEyes => L("Drachenaugen", "Dragon eyes", "Глаза дракона");
    public static string GaugeNameFirstminds => L("Erster Sinn", "Firstminds' Focus", "Сосредоточие перворождённых");
    public static string GaugeNameLotd => L("Leben des Drachen", "Life of the Dragon", "Жизнь дракона");
    public static string GaugeNameSoulVoice => L("Seelenstimme", "Soul Voice", "Голос души");
    public static string GaugeNameRepertoire => L("Repertoire", "Repertoire", "Репертуар");
    public static string GaugeNameCodaMage => L("Coda Ballade", "Mage's Coda", "Кода мага");
    public static string GaugeNameCodaArmy => L("Coda Paean", "Army's Coda", "Кода войска");
    public static string GaugeNameCodaWanderer => L("Coda Menuett", "Wanderer's Coda", "Кода странника");
    public static string GaugeNameHeat => L("Hitze", "Heat", "Нагрев");
    public static string GaugeNameBattery => L("Batterie", "Battery", "Батарея");
    public static string GaugeNameOverheat => L("Überhitze", "Overheat", "Перегрев");
    public static string GaugeNameRobot => L("Automat", "Automaton", "Автомат");
    public static string GaugeNameFeathers => L("Federn", "Feathers", "Перья");
    public static string GaugeNameEsprit => L("Esprit", "Esprit", "Эспри");
    public static string GaugeNamePolyglot => L("Polyglott", "Polyglot", "Полиглот");
    public static string GaugeNameParadox => L("Paradoxon", "Paradox", "Парадокс");
    public static string GaugeNameAstralSoul => L("Astralseele", "Astral Soul", "Астральная душа");
    public static string GaugeNameUmbralHearts => L("Umbralherzen", "Umbral Hearts", "Сердца умбры");
    public static string GaugeNameWhiteMana => L("weißes Mana", "White Mana", "Белая мана");
    public static string GaugeNameBlackMana => L("schwarzes Mana", "Black Mana", "Чёрная мана");
    public static string GaugeNameManaStacks => L("Manastapel", "Mana stacks", "Стеки маны");
    public static string GaugeNamePalette => L("Palette", "Palette", "Палитра");
    public static string GaugeNamePaint => L("Farbe", "Paint", "Краска");
    public static string GaugeNameCreatureMotif => L("Kreaturmotiv", "Creature motif", "Мотив существа");
    public static string GaugeNameWeaponMotif => L("Waffenmotiv", "Weapon motif", "Мотив оружия");
    public static string GaugeNameLandscapeMotif => L("Landschaftsmotiv", "Landscape motif", "Мотив пейзажа");
    public static string GaugeNameMooglePortrait => L("Mogry-Porträt", "Moogle portrait", "Портрет мугла");
    public static string GaugeNameMadeenPortrait => L("Madeen-Porträt", "Madeen portrait", "Портрет Мадин");
    public static string GaugeNameLily => L("Lilie", "Lily", "Лилия");
    public static string GaugeNameBloodLily => L("Blutlilie", "Blood Lily", "Кровавая лилия");
    public static string GaugeNameAetherflow => L("Ätherfluss", "Aetherflow", "Поток эфира");
    public static string GaugeNameFairy => L("Feenanzeige", "Fairy Gauge", "Шкала феи");
    public static string GaugeNameAddersgall => L("Addersgall", "Addersgall", "Аддерсгалл");
    public static string GaugeNameAddersting => L("Addersting", "Addersting", "Аддерстинг");
    public static string GaugeNameEukrasia => L("Eukrasie", "Eukrasia", "Эйкразия");
    public static string GaugeNameCard => L("Karte", "Card", "Карта");
    public static string GaugeNameCrownCard => L("Kronenkarte", "Crown card", "Королевская карта");
    public static string GaugeNameRattlingCoil => L("Rasseln", "Rattling Coil", "Гремящая спираль");
    public static string GaugeNameSerpentOffering => L("Schlangenopfer", "Serpent Offerings", "Подношения змея");
    public static string GaugeNameSerpentFollowUp => L("Schlangenschwanz", "Serpent's Tail", "Хвост змея");
    public static string GaugeNameThreeBeastChakra =>
        L("drei Tierchakra", "three Beast Chakra", "три чакры зверя");

    // ════════════════════════════════════════════════════════════════
    //  EmoteService
    // ════════════════════════════════════════════════════════════════
    public static string NoEmoteSelected =>
        L("Kein Emote gewählt. Erst durchblättern.", "No emote selected. Browse first.", "Эмоция не выбрана. Сначала пролистай список.");
    public static string EmoteUnavailable =>
        L("Emote nicht verfügbar.", "Emote not available.", "Эмоция недоступна.");
    public static string EmoteFailed =>
        L("Emote fehlgeschlagen.", "Emote failed.", "Эмоция не сработала.");
    public static string EmotesNotReady =>
        L("Emotes noch nicht bereit.", "Emotes not ready yet.", "Эмоции ещё не готовы.");
    public static string NoEmotesAvailable =>
        L("Keine Emotes verfügbar.", "No emotes available.", "Эмоции недоступны.");
    /// <summary>One browsed emote: name, chat command (optional), list position.</summary>
    public static string EmoteBrowseEntry(string name, string command, int index, int count) =>
        L($"{name}{(command.Length > 0 ? $", Befehl {command}" : "")}, {index} von {count}",
          $"{name}{(command.Length > 0 ? $", command {command}" : "")}, {index} of {count}",
          $"{name}{(command.Length > 0 ? $", команда {command}" : "")}, {index} из {count}");

    // ════════════════════════════════════════════════════════════════
    //  DalamudPluginsService - Plugin-Liste
    // ════════════════════════════════════════════════════════════════
    public static string NoPluginSelected =>
        L("Kein Plugin gewählt. Erst durchblättern.", "No plugin selected. Browse first.", "Плагин не выбран. Сначала пролистай список.");
    public static string PluginNoSettings(string name) =>
        L($"{name} hat keine Einstellungen.", $"{name} has no settings.", $"У плагина {name} нет настроек.");
    public static string PluginSettingsOpened(string name) =>
        L($"Einstellungen von {name} geöffnet. Das Fenster ist nicht vorlesbar.", $"Opened settings of {name}. The window cannot be read aloud.", $"Настройки плагина {name} открыты. Окно не читается вслух.");
    public static string PluginSettingsCantOpen(string name) =>
        L($"Einstellungen von {name} lassen sich nicht öffnen.", $"Cannot open settings of {name}.", $"Настройки плагина {name} не открываются.");
    public static string PluginListUnavailable =>
        L("Plugin-Liste nicht verfügbar.", "Plugin list not available.", "Список плагинов недоступен.");
    public static string NoPluginsInstalled =>
        L("Keine Plugins installiert.", "No plugins installed.", "Плагины не установлены.");
    // Plugin-Zustandswörter (Describe / BuildOverview)
    public static string PluginVersionLabel(string version) =>
        L($"Version {version}", $"version {version}", $"Версия {version}");
    public static string PluginLoaded    => L("geladen", "loaded", "загружен");
    public static string PluginNotLoaded => L("nicht geladen", "not loaded", "не загружен");
    public static string PluginOutdated  => L("veraltet", "outdated", "устарел");
    public static string PluginBanned    => L("gesperrt", "banned", "заблокирован");
    public static string PluginDev       => L("Entwickler-Plugin", "dev plugin", "плагин разработчика");
    public static string PluginHasConfig => L("hat Einstellungen", "has settings", "есть настройки");
    public static string PluginAllLoaded => L("alle geladen", "all loaded", "все загружены");
    public static string PluginCountNotLoaded(int n) => L($"{n} nicht geladen", $"{n} not loaded", $"{n} не загружено");
    public static string PluginCountOutdated(int n)  => L($"{n} veraltet", $"{n} outdated", $"{n} устарело");
    public static string PluginCountBanned(int n)    => L($"{n} gesperrt", $"{n} banned", $"{n} заблокировано");
    public static string PluginOverview(int total, string state) =>
        L($"{total} Plugins, {state}.", $"{total} plugins, {state}.", $"{total} плагинов, {state}.");

    // ════════════════════════════════════════════════════════════════
    //  FishingService (spoken parts; the /acc fishobj probe stays German)
    // ════════════════════════════════════════════════════════════════
    public static string FishingSpotsList(int count, string joined) =>
        L($"{count} Angelplätze: {joined}.", $"{count} fishing spots: {joined}.", $"{count} мест для рыбалки: {joined}.");
    public static string NoFishingSpotNearEnough(string name, float distance) =>
        L($"Kein Angelplatz nah genug. Nächster: {name}, {distance:F0} Meter. Stell dich an die Angelstelle und drück erneut.", $"No fishing spot close enough. Nearest: {name}, {distance:F0} meters. Stand at the fishing spot and press again.", $"Поблизости нет подходящего места для рыбалки. Ближайшее: {name}, {distance:F0} метров. Встань на место для рыбалки и нажми ещё раз.");
    public static string MapUnknownCantRemember =>
        L("Aktuelle Karte unbekannt, kann die Stelle nicht merken.", "Current map unknown, cannot remember this spot.", "Текущая карта неизвестна, не могу запомнить это место.");
    public static string FishingSpotRemembered(string name, float mapX, float mapY) =>
        L($"Angelplatz {name} hier gemerkt: Karte {mapX:F1}, {mapY:F1}.", $"Fishing spot {name} remembered here: map {mapX:F1}, {mapY:F1}.", $"Место для рыбалки {name} запомнено здесь: карта {mapX:F1}, {mapY:F1}.");

    // ════════════════════════════════════════════════════════════════
    //  GatheringService
    // ════════════════════════════════════════════════════════════════
    public static string GatheringSpotsList(int count, string joined) =>
        L($"{count} Sammelstellen: {joined}.", $"{count} gathering spots: {joined}.", $"{count} мест сбора: {joined}.");

    // ════════════════════════════════════════════════════════════════
    //  InventoryService
    // ════════════════════════════════════════════════════════════════
    public static string InventoryEmpty =>
        L("Inventar ist leer.", "Inventory is empty.", "Инвентарь пуст.");
    public static string GilUnavailable =>
        L("Gil-Stand nicht verfügbar.", "Gil amount not available.", "Сумма гила недоступна.");
    public static string ArmouryBulkUnavailable =>
        L("Das Inventar oder die Arsenaltruhe ist noch nicht verfügbar.",
          "The inventory or Armoury Chest is not available yet.",
          "Инвентарь или оружейный сундук пока недоступен.");
    public static string ArmouryBulkOpenInventory =>
        L("Bitte das Inventar öffnen und Alt+F3 erneut drücken.",
          "Open the inventory and press Alt+F3 again.",
          "Откройте инвентарь и снова нажмите Alt+F3.");
    public static string ArmouryBulkEmpty =>
        L("Im Inventar liegt keine Ausrüstung für die Arsenaltruhe.",
          "There is no gear in the inventory for the Armoury Chest.",
          "В инвентаре нет экипировки для оружейного сундука.");
    public static string ArmouryBulkInProgress =>
        L("Die Ausrüstung wird bereits in die Arsenaltruhe gelegt.",
          "Gear is already being moved to the Armoury Chest.",
          "Экипировка уже переносится в оружейный сундук.");
    public static string ArmouryBulkStarted(int count) =>
        L($"Ich lege {count} Ausrüstungsteile in die Arsenaltruhe.",
          $"Moving {count} gear pieces to the Armoury Chest.",
          $"Переношу экипировку в оружейный сундук: {count} предметов.");
    public static string ArmouryBulkDone(int moved, int skipped) =>
        L($"In die Arsenaltruhe gelegt: {moved}. Im Inventar geblieben: {skipped}.",
          $"Moved to the Armoury Chest: {moved}. Left in the inventory: {skipped}.",
          $"Перенесено в оружейный сундук: {moved}. Осталось в инвентаре: {skipped}.");
    public static string ArmouryBulkUnconfirmed(int moved) =>
        L($"Transfer angehalten. Bestätigt: {moved}. Bitte Inventar und Arsenaltruhe prüfen.",
          $"Transfer stopped. Confirmed moves: {moved}. Please check the inventory and Armoury Chest.",
          $"Перенос остановлен. Подтверждено перемещений: {moved}. Проверьте инвентарь и оружейный сундук.");
    /// <summary>Elemental shards, crystals and clusters. The game keeps them in
    /// a container of their own, outside the bag pages - the player asked where
    /// her shards are at all (2026-09-12, msg 9212): the Ctrl+F3 readout never
    /// mentioned them because it only walked the bag and the key items.</summary>
    public static string CrystalsLabel(int count, string joined) =>
        L($"Kristalle, {count} Sorten: {joined}", $"Crystals, {count} kinds: {joined}", $"Кристаллы, {count} видов: {joined}");
    public static string KeyItemsLabel(string joined) =>
        L($"Schlüsselgegenstände: {joined}", $"Key items: {joined}", $"Ключевые предметы: {joined}");
    public static string BagLabel(int count, string joined) =>
        L($"Tasche, {count} Gegenstände: {joined}", $"Bag, {count} items: {joined}", $"Сумка, {count} предметов: {joined}");
    /// <summary>A stacked item: "&lt;name&gt; times &lt;count&gt;" plus an optional
    /// HQ suffix. Single items are announced by the caller without this frame.</summary>
    public static string ItemStack(string name, int quantity, string hqSuffix) =>
        L($"{name} mal {quantity}{hqSuffix}", $"{name} times {quantity}{hqSuffix}", $"{name}, {quantity} штук{hqSuffix}");
    public static string KeyItemFallback(uint id) =>
        L($"Schlüsselgegenstand {id}", $"Key item {id}", $"Ключевой предмет {id}");

    // ════════════════════════════════════════════════════════════════
    //  LootRollService - Beute auswuerfeln (Bedarf / Gier / Passen)
    // ════════════════════════════════════════════════════════════════
    /// <summary>Announced the moment a roll opens.</summary>
    public static string LootRollStarted(string name, int count, string options) =>
        L($"Verlosung: {name}{(count > 1 ? $" mal {count}" : "")}. {options}",
          $"Loot roll: {name}{(count > 1 ? $" times {count}" : "")}. {options}",
          $"Розыгрыш: {name}{(count > 1 ? $", {count} штук" : "")}. {options}");

    /// <summary>Spoken after the roll window was handed the keyboard focus.</summary>
    public static string LootRollFocused =>
        L("Verlosungs-Fenster im Fokus. Mit dem Nummernblock auswählen.", "Loot roll window focused. Use the numpad to choose.", "Окно розыгрыша в фокусе. Выбирай на цифровом блоке.");

    /// <summary>Spoken when the focus key is pressed without a roll window up.</summary>
    public static string LootRollNoWindow =>
        L("Kein Verlosungs-Fenster offen.", "No loot roll window open.", "Окно розыгрыша не открыто.");

    /// <summary>Spoken when the player asks and nothing is being rolled for.</summary>
    public static string LootRollNone =>
        L("Zurzeit wird nichts verlost.", "Nothing is being rolled for.", "Сейчас ничего не разыгрывается.");

    /// <summary>Header of the on-demand readout.</summary>
    public static string LootRollList(int count, string joined) =>
        L($"{count} Verlosungen. {joined}", $"{count} loot rolls. {joined}", $"{count} розыгрышей. {joined}");

    /// <summary>One entry of the on-demand readout.</summary>
    public static string LootRollEntry(string name, int count, string options, string ownRoll) =>
        L($"{name}{(count > 1 ? $" ×{count}" : "")}, {options}{(ownRoll.Length > 0 ? $", {ownRoll}" : "")}",
          $"{name}{(count > 1 ? $" times {count}" : "")}, {options}{(ownRoll.Length > 0 ? $", {ownRoll}" : "")}",
          $"{name}{(count > 1 ? $", {count} штук" : "")}, {options}{(ownRoll.Length > 0 ? $", {ownRoll}" : "")}");

    /// <summary>
    /// One row of the roll window while stepping through the list. The gear
    /// block ("Stufe 15, tragbar, Gegenstandsstufe 20, Verteidigung 31") sits
    /// right behind the name, where the game's own tooltip puts it, and is ""
    /// for everything that is not equipment.
    /// </summary>
    public static string LootRollRow(string name, int count, string gear, string options, string remaining) =>
        L($"{name}{(count > 1 ? $" mal {count}" : "")}" +
              $"{(gear.Length      > 0 ? $", {gear}"      : "")}" +
              $"{(options.Length  > 0 ? $", {options}"  : "")}" +
              $"{(remaining.Length > 0 ? $", {remaining}" : "")}",
          $"{name}{(count > 1 ? $" times {count}" : "")}" +
              $"{(gear.Length      > 0 ? $", {gear}"      : "")}" +
              $"{(options.Length  > 0 ? $", {options}"  : "")}" +
              $"{(remaining.Length > 0 ? $", {remaining}" : "")}",
          $"{name}{(count > 1 ? $", {count} штук" : "")}" +
              $"{(gear.Length      > 0 ? $", {gear}"      : "")}" +
              $"{(options.Length  > 0 ? $", {options}"  : "")}" +
              $"{(remaining.Length > 0 ? $", {remaining}" : "")}");

    /// <summary>Seconds left before the roll expires.</summary>
    public static string LootRollRemaining(int seconds) =>
        L($"noch {seconds} Sekunden", $"{seconds} seconds left", $"ещё {seconds} секунд");

    /// <summary>What the player may still do - the game's RollState in words.</summary>
    public static string LootOptionsNeedGreedPass =>
        L("Bedarf, Gier oder Passen möglich", "need, greed or pass", "можно Надо, Жадность или Отказ");
    public static string LootOptionsGreedPass =>
        L("nur Gier oder Passen möglich", "greed or pass only", "можно только Жадность или Отказ");
    public static string LootOptionsPassOnly =>
        L("nur Passen möglich", "pass only", "можно только Отказ");
    public static string LootOptionsDone =>
        L("schon gewürfelt", "already rolled", "уже брошено");
    public static string LootOptionsUnavailable =>
        L("nicht verfügbar", "unavailable", "недоступно");

    /// <summary>What the player already did, with the rolled number.</summary>
    public static string LootRolledNeed(byte value) =>
        L($"du hast Bedarf gewürfelt, {value}", $"you rolled need, {value}", $"ты бросил Надо, {value}");
    public static string LootRolledGreed(byte value) =>
        L($"du hast Gier gewürfelt, {value}", $"you rolled greed, {value}", $"ты бросил Жадность, {value}");
    public static string LootRolledPass =>
        L("du hast gepasst", "you passed", "ты отказался");
    public static string LootRolledWon =>
        L("du hast den Gegenstand erhalten", "you were awarded the item", "ты получил предмет");

    // ════════════════════════════════════════════════════════════════
    //  MessageHistoryService - Nachlese-Kanäle
    // ════════════════════════════════════════════════════════════════
    // [Chat-Puffer] Fuer das NEUE Chatsystem ist ChatCategoryName entfallen. Dessen
    // Puffer sind keine feste Aufzaehlung des Plugins mehr, sondern die Kanaele und
    // Register des SPIELS, und die tragen ihre Namen selbst: eine LogFilter-Zeile
    // ihren Zeilennamen, ein Register das, was der Spieler dort eingetippt hat. Eine
    // uebersetzte Liste daneben wuerde Dinge umbenennen, die dem Spieler gehoeren.
    // Die drei Puffer, die keine Register sind, stehen in AccessibilityStrings.Chat.cs.
    //
    // Das ALTE Chatsystem hat seine feste Kategorienliste weiterhin, und die braucht
    // ihre Namen - daher LegacyChatCategoryName. Wortgleich zum frueheren
    // ChatCategoryName, damit der Spieler beim Umschalten dieselben Woerter hoert
    // wie vorher.
    public static string LegacyChatCategoryName(LegacyChatHistoryService.Category category) => category switch
    {
        LegacyChatHistoryService.Category.Dialogue     => L("Dialoge", "Dialogue", "Диалоги"),
        LegacyChatHistoryService.Category.Say          => L("Sagen", "Say", "Сказать"),
        LegacyChatHistoryService.Category.Shout        => L("Rufen", "Shout", "Крик"),
        LegacyChatHistoryService.Category.Party        => L("Gruppe", "Party", "Группа"),
        LegacyChatHistoryService.Category.Alliance     => L("Allianz", "Alliance", "Альянс"),
        LegacyChatHistoryService.Category.Tell         => L("Flüstern", "Tell", "Шёпот"),
        LegacyChatHistoryService.Category.FreeCompany  => L("Freie Gesellschaft", "Free Company", "Свободная компания"),
        LegacyChatHistoryService.Category.System       => L("System", "System", "Система"),
        LegacyChatHistoryService.Category.Loot         => L("Beute", "Loot", "Добыча"),
        _                                              => category.ToString(),
    };

    // ── Umschalter zwischen altem und neuem Chatsystem ──────────────

    /// <summary>Menu row that switches between the two chat systems.</summary>
    public static string OptChatSystem =>
        L("Chatsystem", "Chat system", "Система чата");

    /// <summary>The old system's name, as the player knows it from v5.83.</summary>
    public static string ChatSystemLegacyName =>
        L("gewohnt, feste Kanäle", "classic, fixed channels", "привычная, фиксированные каналы");

    /// <summary>The PR #5 system's name: buffers follow the game's own tabs.</summary>
    public static string ChatSystemNewName =>
        L("neu, Register des Spiels", "new, the game's tabs", "новая, вкладки игры");

    /// <summary>The menu row's label, naming the system in force.</summary>
    public static string OptChatSystemRow(bool legacy) =>
        L($"Chatsystem: {(legacy ? ChatSystemLegacyName : ChatSystemNewName)}", $"Chat system: {(legacy ? ChatSystemLegacyName : ChatSystemNewName)}", $"Система чата: {(legacy ? ChatSystemLegacyName : ChatSystemNewName)}");

    /// <summary>Spoken the moment the switch is flipped. Says that nothing was
    /// lost, because that is the first thing a player wonders about a buffer
    /// they cannot see.</summary>
    public static string ChatSystemSwitched(bool legacy) =>
        L($"Chatsystem {(legacy ? ChatSystemLegacyName : ChatSystemNewName)}. Beide Nachlesen laufen mit, es ist nichts verloren.", $"Chat system {(legacy ? ChatSystemLegacyName : ChatSystemNewName)}. Both histories keep recording, nothing was lost.", $"Система чата {(legacy ? ChatSystemLegacyName : ChatSystemNewName)}. Обе истории продолжают записываться, ничего не потеряно.");

    /// <summary>Spoken when a key belonging to the OTHER system is pressed.
    /// Silence would read as a broken key - the player cannot see that the key
    /// simply has no counterpart in the system they switched to.</summary>
    public static string ChatKeyOnlyInNewSystem =>
        L("Diese Taste gehört zum neuen Chatsystem.", "That key belongs to the new chat system.", "Эта клавиша относится к новой системе чата.");

    public static string CategoryEmpty(string category) =>
        L($"{category}, leer", $"{category}, empty", $"{category}, пусто");
    public static string CategorySummary(string category, int count) =>
        count == 0
            ? (L($"{category}, leer", $"{category}, empty", $"{category}, пусто"))
            : L($"{category}, {count} {(count == 1 ? "Nachricht" : "Nachrichten")}",
                $"{category}, {count} {(count == 1 ? "message" : "messages")}",
                $"{category}, {count} {(count == 1 ? "сообщение" : "сообщений")}");
    public static string HistoryStart =>
        L("Anfang des Verlaufs.", "Start of history.", "Начало истории.");
    public static string HistoryEnd =>
        L("Ende des Verlaufs.", "End of history.", "Конец истории.");

    // ════════════════════════════════════════════════════════════════
    //  ChatReaderService - gesprochene Kanal-Präfixe
    //  (spoken BEFORE a chat line, e.g. "Says from X: ...")
    // ════════════════════════════════════════════════════════════════
    /// <summary>Channel prefix for an incoming chat line ("" = no prefix).</summary>
    public static string ChatPrefix(XivChatType type) => type switch
    {
        XivChatType.Say           => L("Sagt", "Says", "Говорит"),
        XivChatType.Shout         => L("Ruft", "Shouts", "Кричит"),
        XivChatType.Party         => L("Gruppe", "Party", "Группа"),
        XivChatType.Alliance      => L("Allianz", "Alliance", "Альянс"),
        XivChatType.TellIncoming  => L("Flüstert", "Tells", "Шёпот"),
        XivChatType.FreeCompany   => L("FC", "FC", "СК"),
        XivChatType.SystemMessage => L("System", "System", "Система"),
        XivChatType.ErrorMessage  => L("Fehler", "Error", "Ошибка"),
        XivChatType.TellOutgoing  => L("Flüstert an", "Tells", "Шёпот кому-то"),
        XivChatType.Yell          => L("Brüllt", "Yells", "Вопит"),
        XivChatType.CrossParty    => L("Gruppe", "Party", "Группа"),
        XivChatType.Echo          => L("Echo", "Echo", "Эхо"),
        XivChatType.Gathering     => "",   // full sentence, no channel prefix
        XivChatType.LootNotice    => "",   // full sentence, no channel prefix
        // An NPC speaking needs no channel word - the name in front of the line
        // says everything "Chat von ..." would have said, only shorter.
        XivChatType.NPCDialogue   => "",
        XivChatType.NPCDialogueAnnouncements => "",
        _                         => L("Chat", "Chat", "Чат"),
    };

    /// <summary>Prefix for the player's OWN messages ("You say: ...").</summary>
    public static string OwnChatPrefix(XivChatType type) => type switch
    {
        XivChatType.Say          => L("Du sagst", "You say", "Ты говоришь"),
        XivChatType.Shout        => L("Du rufst", "You shout", "Ты кричишь"),
        XivChatType.Yell         => L("Du brüllst", "You yell", "Ты вопишь"),
        XivChatType.Party        => L("Du zur Gruppe", "You to party", "Ты группе"),
        XivChatType.CrossParty   => L("Du zur Gruppe", "You to party", "Ты группе"),
        XivChatType.Alliance     => L("Du zur Allianz", "You to alliance", "Ты альянсу"),
        XivChatType.FreeCompany  => L("Du zur FC", "You to FC", "Ты СК"),
        XivChatType.TellOutgoing => L("Du flüsterst", "You tell", "Ты шепчешь"),
        _                        => L("Du", "You", "Ты"),
    };

    /// <summary>Outgoing-tell addressee clause (" to X"), appended after the prefix.</summary>
    public static string ChatAddressee(string name) =>
        L($" an {name}", $" to {name}", $" — {name}");

    /// <summary>A chat line with a named sender: "&lt;prefix&gt; from &lt;sender&gt;: &lt;message&gt;".
    /// Empty prefix (NPC dialogue) yields "&lt;sender&gt;: &lt;message&gt;" — never a dangling " von "/" from ".</summary>
    public static string ChatFromLine(string prefix, string sender, string message) =>
        string.IsNullOrEmpty(prefix)
            ? $"{sender}: {message}"
            : L($"{prefix} von {sender}: {message}", $"{prefix} from {sender}: {message}", $"{prefix} от {sender}: {message}");

    // ════════════════════════════════════════════════════════════════
    //  BeaconService
    // ════════════════════════════════════════════════════════════════
    public static string BeaconUnavailable =>
        L("Ton-Beacon nicht verfügbar.", "Audio beacon not available.", "Звуковой маяк недоступен.");

    // ════════════════════════════════════════════════════════════════
    //  UIReaderService - Restpunkte (Benachrichtigung, Countdown)
    // ════════════════════════════════════════════════════════════════
    /// <summary>Notification popup hint; <paramref name="key"/> is the configured
    /// accept hotkey so it stays correct after a rebind.</summary>
    public static string NotificationAccept(string key) =>
        L($"Benachrichtigung. Mit {SpokenKeyLabel(key)} annehmen.", $"Notification. Press {SpokenKeyLabel(key)} to accept.", $"Уведомление. Нажми {SpokenKeyLabel(key)}, чтобы принять.");
    public static string SecondsToJoin(int seconds) =>
        L($"Noch {seconds} Sekunden zum Beitreten.", $"{seconds} seconds left to join.", $"Осталось {seconds} секунд до присоединения.");

    // ════════════════════════════════════════════════════════════════
    //  Nachzuegler aus dem Sprach-Audit 2026-08-03
    //  Alles hier war noch hart deutsch mitten im Service-Code und wurde
    //  gesprochen. Die englischen Fassungen benennen die Sache, sie sind
    //  KEINE gelesenen Client-Begriffe - wo der englische Client ein
    //  anderes Wort fuehrt, gewinnt spaeter das gelesene Wort.
    // ════════════════════════════════════════════════════════════════

    // ── Wirkungen auf dem Spieler (StatusList) ──────────────────────
    //  Die NAMEN der Wirkungen sind gelesener Client-Text (Status-Sheet) und
    //  gehen unveraendert durch - hier stehen nur die Bindewoerter.
    /// <summary>Header of the effects answer, e.g. "Wirkungen (3)".</summary>
    public static string StatusEffectsHeader(int count) =>
        L($"Wirkungen ({count})", $"Effects ({count})", $"Эффекты ({count})");
    public static string StatusEffectsNone =>
        L("Keine Wirkungen auf dir.", "No effects on you.", "На тебе нет эффектов.");
    public static string StatusEffectsNoPlayer =>
        L("Spieler nicht gefunden.", "Player not found.", "Игрок не найден.");
    /// <summary>Remaining time of an effect; the wording is the one of the task line.</summary>
    public static string StatusEffectTimeLeft(int seconds) => TodoTimeLeft(seconds);
    /// <summary>Name+time plus the effect's own tooltip text. The separator is a
    /// binder that reads the same in both languages; the text itself is read
    /// client wording and passes through untouched.</summary>
    public static string StatusEffectDescription(string row, string description) =>
        string.IsNullOrWhiteSpace(description) ? row : row + " — " + description;

    // ── Sammel-Fenster (Gathering) ──────────────────────────────────
    public static string GatherChance(string percent) =>
        L($"Chance {percent} Prozent", $"Chance {percent} percent", $"Шанс {percent} процентов");
    public static string GatherBonus(string percent) =>
        L($"Bonus {percent} Prozent", $"Bonus {percent} percent", $"Бонус {percent} процентов");
    public static string GatherRare   => L("rar", "rare", "редкий");
    public static string GatherHidden => L("verborgen", "hidden", "скрытый");
    /// <summary>Remaining uses of a gathering node ("Belastbarkeit 4 von 4").</summary>
    public static string GatherIntegrity(string current, string max) =>
        L($"Belastbarkeit {current} von {max}", $"Integrity {current} of {max}", $"Прочность {current} из {max}");

    // ── Sammel-Journal (GatheringNote) ──────────────────────────────
    //  Der Zustand einer Zeile steckt im Spiel NUR in der Grafik: ein Haken
    //  ueber dem Gegenstandssymbol. Fuer blinde Spieler ist er bis hierhin
    //  unsichtbar gewesen - dabei ist er die einzige Auskunft darueber, ob
    //  ein Gegenstand noch den Bonus fuer die erste Ernte bringt.
    /// <summary>Row state: the item carries the game's check mark.</summary>
    public static string GatherNoteGathered =>
        L("schon gesammelt", "already gathered", "уже собрано");
    /// <summary>Row state: no check mark - the first-gather bonus is still open.</summary>
    public static string GatherNoteNew =>
        L("noch nie gesammelt, Bonus für die erste Ernte", "not gathered yet, first-time bonus", "ещё не собрано, бонус за первый сбор");

    /// <summary>
    /// Appends fishing-spot place and territory after a journal row.
    /// When place is empty or equals area, only the territory is spoken.
    /// </summary>
    public static string GatherNoteLocation(string? place, string area)
    {
        if (string.IsNullOrWhiteSpace(area)) return string.Empty;
        if (string.IsNullOrWhiteSpace(place)
            || string.Equals(place, area, StringComparison.CurrentCultureIgnoreCase))
        {
            return L($"Gebiet {area}", $"area {area}", $"район {area}");
        }
        return L($"Ort {place}, Gebiet {area}", $"place {place}, area {area}",
                 $"место {place}, район {area}");
    }

    //  Filter des Journals: ihr Zustand wird NICHT hier gesprochen, sondern am
    //  Bedienelement selbst - der Fokusleser liest das Ankreuzfeld des Fensters
    //  GatheringNoteSetting und nennt es mit denselben Worten wie jeden anderen
    //  Schalter im Mod (siehe UIReaderService.TryReadGatheringFilterFocus).
    //  Eigene Filterzeilen gab es bis 6.08.18; sie brauchten eine eigene Taste.
    /// <summary>The log's own line for an empty list, read from the window and
    /// passed through in the client's words (the sentence below it is ours). The
    /// second half names the cause without naming a key: rows disappear when a
    /// filter hides them, and the filter is switched where it stands.</summary>
    public static string GatherNoteEmpty(string clientText) =>
        L($"{clientText} Keine Zeilen in der Liste - ein Filter kann sie ausblenden.", $"{clientText} No rows in the list - a filter may be hiding them.", $"{clientText} В списке нет строк — их может скрывать фильтр.");

    // ── Handwerker-Notizbuch (RecipeNote) ───────────────────────────
    //  Die Werte selbst (Klasse, "Stufe 5", Zahlen) sind GELESENER Client-Text
    //  und werden unveraendert durchgereicht - hier stehen nur die Bindewoerter.
    /// <summary>Spoken once when the crafting log opens: window plus the class
    /// whose recipes are shown ("Handwerker-Notizbuch, Alchemist, Stufe 5").</summary>
    public static string RecipeNoteOpened(string jobAndLevel) =>
        IsGerman ? $"Handwerker-Notizbuch, {jobAndLevel}"
                 : $"Crafting log, {jobAndLevel}";
    /// <summary>Crafting log view toggle with more than one view unlocked
    /// ("Rezeptansicht: Nach Stufe sortiert, Umschalter, 1 von 2").</summary>
    public static string RecipeViewPosition(string view, int index, int total) =>
        IsGerman ? $"Rezeptansicht: {view}, Umschalter, {index} von {total}"
                 : $"Recipe view: {view}, toggle, {index} of {total}";
    /// <summary>Crafting log view toggle when the game unlocks no other view.</summary>
    public static string RecipeViewSingle(string view) =>
        IsGerman ? $"Rezeptansicht: {view}, Umschalter, keine weitere Ansicht freigeschaltet"
                 : $"Recipe view: {view}, toggle, no other view unlocked";
    /// <summary>Fallback name of a view the game names from a table not yet identified.</summary>
    public static string RecipeViewNumber(int number) =>
        IsGerman ? $"Ansicht {number}" : $"View {number}";
    /// <summary>Toggle sent, but the window still shows the same view after the wait.</summary>
    public static string RecipeViewUnchanged(string view) =>
        IsGerman ? $"Ansicht nicht gewechselt, weiter {view}"
                 : $"View not changed, still {view}";
    /// <summary>The window's view state could not be read.</summary>
    public static string RecipeViewUnreadable =>
        IsGerman ? "Rezeptansicht nicht lesbar." : "Recipe view not readable.";
    /// <summary>A list row with its position ("Destilliertes Wasser, Stufe 1, 3 von 12").</summary>
    public static string RowWithPosition(string row, int index, int total) =>
        L($"{row}, {index} von {total}", $"{row}, {index} of {total}", $"{row}, {index} из {total}");
    /// <summary>Recipe row whose craft has never been performed: the one-off
    /// bonus for the first craft is still open (counterpart of the gathering
    /// log's "noch nie gesammelt").</summary>
    public static string RecipeRowNew =>
        L("noch nie hergestellt, Bonus für das erste Mal", "not crafted yet, first-time bonus", "ещё не изготовлено, бонус за первый раз");
    /// <summary>Recipe row that has been crafted at least once before.</summary>
    public static string RecipeRowCrafted =>
        IsGerman ? "schon hergestellt" : "already crafted";
    /// <summary>How many the bag makes, the detail pane's "Herstellbar" number,
    /// passed through as the game shows it.</summary>
    public static string RecipeRowCraftable(string count) =>
        IsGerman ? $"herstellbar {count}" : $"craftable {count}";
    /// <summary>A tab of the crafting log; the name is the game's tooltip.</summary>
    public static string CraftTab(string label) =>
        IsGerman ? $"{label}, Registerkarte" : $"{label}, tab";
    /// <summary>A tab whose name the game did not bind - said rather than silence.</summary>
    public static string CraftTabUnnamed =>
        IsGerman ? "Registerkarte ohne Namen" : "Unnamed tab";
    /// <summary>A tab of the synthesis planner with its place in the row.</summary>
    public static string CraftPlannerTab(string label, int index, int count) =>
        IsGerman ? $"{label}, Registerkarte {index} von {count}" : $"{label}, tab {index} of {count}";
    /// <summary>Tab line and the line about where the cursor landed, as one announcement.</summary>
    public static string TabThenLine(string tab, string line) => $"{tab}. {line}";
    /// <summary>The effect-list toggle in the synthesis window. The game gives
    /// it neither text nor tooltip; the label is the mod's.</summary>
    public static string SynthesisEffectsToggle(bool open) =>
        IsGerman ? $"Liste der aktiven Verstärkungen, {(open ? "aufgeklappt" : "zugeklappt")}"
                 : $"Active effects list, {(open ? "expanded" : "collapsed")}";
    /// <summary>Progress needed to finish the craft (client label "Fertig mit").</summary>
    public static string RecipeDifficulty(string value) =>
        L($"Fertig mit {value}", $"Progress needed {value}", $"Прогресс нужен {value}");
    /// <summary>Durability the craft starts with (client label "Belastbar bis").</summary>
    public static string RecipeDurability(string value) =>
        L($"Belastbar bis {value}", $"Durability {value}", $"Прочность {value}");
    public static string RecipeMaxQuality(string value) =>
        L($"Qualität maximal {value}", $"Maximum quality {value}", $"Максимум качества {value}");
    /// <summary>Starting quality granted by HQ materials - only said when it is not zero.</summary>
    public static string RecipeStartQuality(string value) =>
        L($"Startqualität {value}", $"Starting quality {value}", $"Начальное качество {value}");
    /// <summary>How many can be made from what the player carries.</summary>
    public static string RecipeCraftable(string value) =>
        L($"Herstellbar {value}", $"Craftable {value}", $"Можно сделать {value}");
    /// <summary>How many of the RESULT item the player already owns.</summary>
    public static string RecipeInBag(string value) =>
        IsGerman ? $"Im Beutel {value}" : $"In bag {value}";
    /// <summary>Result item in the bag, split by quality as the window shows it.</summary>
    public static string RecipeInBagNqHq(string nq, string hq) =>
        IsGerman ? $"Im Beutel {nq} NQ, {hq} HQ" : $"In bag {nq} NQ, {hq} HQ";
    /// <summary>One material line. NQ and HQ are always both named (user decision
    /// 2026-08-08): HQ material raises starting quality, so a silent zero would
    /// hide a real choice. The total is the sum of both stocks.</summary>
    public static string RecipeMaterial(string name, string needed, string nq, string hq) =>
        MaterialWithStock(name, needed, nq, hq);
    /// <summary>A crystal slot. The window shows crystals as icons only, so the
    /// name comes from the recipe's own data; when that join cannot be confirmed
    /// the slot is called "crystal" rather than given a guessed name.</summary>
    public static string RecipeCrystal(string name, string needed, string owned)
    {
        if (name.Length == 0) name = L("Kristall", "Crystal", "Кристалл");
        return L($"{name}, {CraftingCount(needed)} benötigt, vorhanden {CraftingCount(owned)}",
                 $"{name}, need {CraftingCount(needed)}, have {CraftingCount(owned)}",
                 $"{name}, нужно {CraftingCount(needed)}, есть {CraftingCount(owned)}");
    }

    /// <summary>A crystal row without a resolved item name. The window shows
    /// crystals as icons only, so the element stays unnamed rather than guessed.</summary>
    public static string RecipeCrystal(string needed, string owned) =>
        L($"Kristall, {CraftingCount(needed)} benötigt, vorhanden {CraftingCount(owned)}",
          $"Crystal, need {CraftingCount(needed)}, have {CraftingCount(owned)}",
          $"Кристалл, нужно {CraftingCount(needed)}, есть {CraftingCount(owned)}");
    /// <summary>A crystal slot the selected recipe does not use.</summary>
    public static string RecipeCrystalEmpty =>
        IsGerman ? "Kristall-Platz, leer" : "Crystal slot, empty";
    /// <summary>The NQ or HQ column of one material row: how many of that
    /// quality are taken for the craft, how many the bag holds, how many the
    /// recipe needs in total.</summary>
    public static string RecipeMaterialColumn(string name, bool hq, string chosen, string owned, string needed)
    {
        var quality = hq ? "HQ" : "NQ";
        return IsGerman ? $"{name}, {quality}: {chosen} gewählt, {owned} im Beutel, {needed} benötigt"
                        : $"{name}, {quality}: {chosen} chosen, {owned} in bag, {needed} needed";
    }
    /// <summary>Said instead of the values when no recipe is selected yet.</summary>
    public static string RecipeNoSelection =>
        L("Kein Rezept ausgewählt.", "No recipe selected.", "Рецепт не выбран.");

    // ── Laufendes Handwerk: das Synthese-Fenster vorlesen ───────────
    /// <summary>Opening line of a craft (and the answer to the on-demand read):
    /// names the item, then the same numbers as <see cref="SynthesisProgress"/>,
    /// plus step and running effects. Every figure is the game's own - above all
    /// the HQ chance, which is read, never computed from the quality bar.</summary>
    public static string SynthesisOpened(string item, string quality, string maxQuality,
        string hqPercent, string progress, string maxProgress, string durability,
        string maxDurability, string step, string effects)
    {
        var head = item.Length == 0 ? string.Empty : L($"{item}. ", $"{item}. ", $"{item}. ");
        var effectsPart = effects.Length == 0
            ? string.Empty
            : L($" Wirkt: {effects}.", $" Active: {effects}.", $" Действует: {effects}.");
        return head
             + L($"Qualität {quality} von {maxQuality}, HQ-Chance {hqPercent} Prozent, "
                  + $"Fortschritt {progress} von {maxProgress}, Haltbarkeit {durability} von "
                  + $"{maxDurability}, Schritt {step}.",
                 $"Quality {quality} of {maxQuality}, HQ chance {hqPercent} percent, "
                  + $"progress {progress} of {maxProgress}, durability {durability} of "
                  + $"{maxDurability}, step {step}.",
                 $"Качество {quality} из {maxQuality}, шанс HQ {hqPercent} процентов, "
                  + $"прогресс {progress} из {maxProgress}, прочность {durability} из "
                  + $"{maxDurability}, шаг {step}.")
             + effectsPart;
    }

    /// <summary>The short line after an action. Deliberately without step and
    /// effects: it is spoken on every change, and the two numbers that decide the
    /// craft are quality (which is the HQ chance) and durability (how much room
    /// is left).</summary>
    public static string SynthesisProgress(string quality, string maxQuality, string hqPercent,
        string progress, string maxProgress, string durability, string maxDurability)
        => L($"Qualität {quality} von {maxQuality}, HQ-Chance {hqPercent} Prozent, "
              + $"Fortschritt {progress} von {maxProgress}, Haltbarkeit {durability} von {maxDurability}.",
             $"Quality {quality} of {maxQuality}, HQ chance {hqPercent} percent, "
              + $"progress {progress} of {maxProgress}, durability {durability} of {maxDurability}.",
             $"Качество {quality} из {maxQuality}, шанс HQ {hqPercent} процентов, "
              + $"прогресс {progress} из {maxProgress}, прочность {durability} из {maxDurability}.");

    /// <summary>Only spoken when the condition CHANGES - the game's own word
    /// ("Normal", "Good", "Excellent", "Poor"), passed through as read. The mod
    /// does not translate or classify it: on Good and Excellent a quality action
    /// does more, and that decision is the player's.</summary>
    public static string SynthesisCondition(string condition) =>
        L($"Zustand: {condition}.", $"Condition: {condition}.", $"Состояние: {condition}.");

    /// <summary>Answer of the on-demand read outside a craft - so the user can
    /// tell "no window" apart from "the mod did not answer".</summary>
    public static string SynthesisNoWindow =>
        L("Kein Synthese-Fenster offen.", "No synthesis window is open.", "Окно синтеза не открыто.");

    // ── "Was ist mit dem Beutelinhalt jetzt machbar?" (/acc craftable) ──
    /// <summary>The list is assembled from the RUNNING game's recipe list, so it
    /// only exists while the notebook is open.</summary>
    public static string RecipeBagNoLog =>
        L("Dafür muss das Handwerker-Notizbuch offen sein.", "The crafting log has to be open for that.", "Для этого нужен открытый журнал ремесленника.");
    /// <summary>Header of the list: how many of the recipes in this log can be
    /// made from what the player carries right now.</summary>
    public static string RecipeBagHeader(int count, int total) =>
        L($"Jetzt herstellbar: {count} von {total} Rezepten", $"Craftable now: {count} of {total} recipes", $"Сейчас можно сделать: {count} из {total} рецептов");
    /// <summary>Not a single recipe of the open log is makeable right now.</summary>
    public static string RecipeBagNone(int total) =>
        L($"Keins von {total} Rezepten ist mit dem Beutelinhalt herstellbar", $"None of {total} recipes can be made from the bag", $"Ни один из {total} рецептов не сделать из содержимого сумки");
    /// <summary>One makeable recipe; the first-craft bonus is named in the same
    /// words as the row mark (<see cref="RecipeRowNew"/>) when the recipe has
    /// never been crafted.
    ///
    /// <paramref name="needsHq"/> marks the recipes the game's own count lists as
    /// makeable but the normal synthesis then refuses: the bag holds the material
    /// ONLY in HQ, and the log starts out with no quality picked, which reads as
    /// "Maple Syrup, Unselected" (user 2026-09-11). The count is right - the
    /// material is there - but it has to be taken with
    /// <see cref="RecipeBagHqHint"/> first.</summary>
    public static string RecipeBagEntry(string name, bool firstTime, bool needsHq = false)
    {
        var hq = needsHq ? (L(", nur mit HQ-Materialien", ", only with HQ materials", ", только с HQ-материалами")) : string.Empty;
        return firstTime ? $"{name}{hq}, {RecipeRowNew}" : $"{name}{hq}";
    }
    /// <summary>Trailing count when more recipes are makeable than are spoken.</summary>
    public static string RecipeBagMore(int count) =>
        L($"dazu {count} weitere Rezepte", $"plus {count} more recipes", $"и ещё {count} рецептов");
    /// <summary>How to get at the HQ materials the marked recipes need. Both ways
    /// are named: the log's own HQ key and Quick Synthesis, which is the one the
    /// user found on her own (2026-09-11, after the log's HQ column would not
    /// take her clicks).</summary>
    public static string RecipeBagHqHint(string key) =>
        L($"Dafür sind HQ-Materialien nötig: im Notizbuch {key} drücken oder Schnellsynthese mit HQ-Materialien.", $"These need HQ materials: press {key} in the crafting log, or use Quick Synthesis with HQ materials.", $"Для этого нужны HQ-материалы: нажми {key} в журнале или быстрый синтез с HQ-материалами.");
    // ── HQ-Materialien im Rezeptbuch nehmen (Einfg) ────────────────
    /// <summary>Spoken only AFTER the window itself shows the change: the mod
    /// presses the game's own "take HQ" button, then re-reads the material rows
    /// and compares. 6.08.15 announced this on the return value of the dispatch
    /// alone - "geklickt=True" in the user's diagnostic (2026-09-12) while both
    /// rows stayed exactly as they were: the announcement claimed a success the
    /// game never performed.</summary>
    public static string HqFillDone =>
        L("HQ-Materialien übernommen.", "HQ materials taken.", "HQ-материалы взяты.");
    /// <summary>For the case the BUTTON is missing - and only for that. 6.08.16
    /// said here "Dieses Rezept hat keine HQ-Materialien": a claim about the
    /// RECIPE, while the code had measured nothing but the button. The user's
    /// diagnostic of 2026-09-12 02:39 shows the button was there all along
    /// (node 4, visible, with MouseOver/Down/Up/Click) - the sentence told her
    /// something false about her recipe. This one states only what was read.</summary>
    public static string HqFillNoButton =>
        L("In diesem Fenster finde ich keinen HQ-Knopf.", "I cannot find an HQ button in this window.", "В этом окне я не нахожу кнопку HQ.");
    /// <summary>The click went out but the window did not change - said instead of
    /// <see cref="HqFillDone"/> so silence and a false "done" can be told apart.</summary>
    public static string HqFillFailed =>
        L("HQ-Materialien ließen sich nicht übernehmen - im Notizbuch hat sich nichts geändert.", "Could not take HQ materials - nothing changed in the crafting log.", "HQ-материалы не удалось взять — в журнале ничего не изменилось.");
    /// <summary>Nothing changed, but the craft ALREADY had HQ material in it before
    /// the press (starting quality above zero) - the button simply had nothing
    /// left to fill. Test 2026-09-12 04:15: the first press took quality 0 -> 132,
    /// every later press left 132 standing. Calling that a failure would say
    /// something false about her craft, the mistake 6.08.16 made.</summary>
    public static string HqAlreadyTaken =>
        L("HQ-Materialien stehen schon - nichts zu ändern.", "HQ materials are already in - nothing to change.", "HQ-материалы уже стоят — менять нечего.");
    // ── Inventar / Gegenstands-Slots ────────────────────────────────
    /// <summary>An item with its stack count. German needs the "mal" connector,
    /// English just puts the number first.</summary>
    public static string ItemQuantity(string qty, string name) =>
        L($"{qty} mal {name}", $"{qty} {name}", $"{name}, {qty} штук");
    /// <summary>A visible but empty inventory/equipment slot.</summary>
    public static string EmptySlot => L("Leer", "Empty", "Пусто");
    /// <summary>Durability of a piece of gear, as the game's tooltip line gives it:
    /// the percentage alone, because the slot's own sentence already says which
    /// item it is ("Bronzegladius, Stufe 5, tragbar, Zustand 87 Prozent").</summary>
    public static string ItemCondition(int percent) =>
        L($"Zustand {percent} Prozent", $"condition {percent} percent", $"прочность {percent} процентов");

    // ── Listen / Reiter ohne eigene Beschriftung ────────────────────
    /// <summary>Icon-only tab: position alone, no label to announce.</summary>
    public static string TabPositionOnly(int index, int count) =>
        IsGerman ? $"Reiter {index} von {count}." : $"Tab {index} of {count}.";
    /// <summary>Focused icon tab with its game-given name: "Grafik, Reiter 3 von 8."</summary>
    public static string TabNamePosition(string name, int index, int count) =>
        IsGerman ? $"{name}, Reiter {index} von {count}." : $"{name}, tab {index} of {count}.";
    public static string EmptyList => L("Leere Liste.", "Empty list.", "Список пуст.");
    public static string DialogWord => L("Dialog.", "Dialog.", "Диалог.");

    // ── Weltenwahl (TitleDCWorldMap) ────────────────────────────────
    public static string DataCenterRegions(string regions) =>
        L($"Datenzentrum wählen. Regionen: {regions}", $"Choose a data center. Regions: {regions}", $"Выбери дата-центр. Регионы: {regions}");

    // ── Gil-Depot (Bank / Gehilfen-Truhe) ───────────────────────────
    public static string BankTitle    => L("Gil-Depot", "Gil storage", "Хранилище гила");
    public static string BankDeposit  => L("Hinterlegen", "Deposit", "Положить");
    public static string BankWithdraw => L("Entnehmen", "Withdraw", "Забрать");
    public static string BankAmount(string amount) =>
        L($"Betrag {amount}.", $"Amount {amount}.", $"Сумма {amount}.");
    /// <summary>One balance line: who, the balance now, the balance afterwards.</summary>
    public static string BankBalance(string owner, string now, string after) =>
        L($"{owner}: derzeit {now}, danach {after}.", $"{owner}: currently {now}, then {after}.", $"{owner}: сейчас {now}, потом {after}.");
    /// <summary>Label of the storage side of the window (the retainer's chest).</summary>
    public static string BankChestOwner(string name) =>
        L($"Truhe {name}", $"Chest {name}", $"Сундук {name}");
    /// <summary>Typing echo: the amount plus the balance it would leave behind.</summary>
    public static string BankAmountWithBalance(string amount, string owner, string after) =>
        L($"Betrag {amount}, {owner} danach {after}.", $"Amount {amount}, {owner} then {after}.", $"Сумма {amount}, {owner} потом {after}.");

    // ── Chat-Eingabezeile ───────────────────────────────────────────
    public static string ChatInput => L("Chat-Eingabe", "Chat input", "Ввод чата");
    public static string ChatInputWithChannel(string channel) =>
        L($"Chat-Eingabe, {channel}", $"Chat input, {channel}", $"Ввод чата, {channel}");

    // ── Quest-Detailfenster ─────────────────────────────────────────
    public static string QuestObjectiveText(string objectives) =>
        L($"Ziel: {objectives}. ", $"Objective: {objectives}. ", $"Цель: {objectives}. ");

    // ── Bestiarium: Lebensraum ──────────────────────────────────────
    // The habitat clause itself is LivesIn (further up) - one wording for both
    // the list overview and the single-row announcement.
    /// <summary>Connector between the spawn areas of one monster.</summary>
    public static string HabitatJoin => L(", oder ", ", or ", ", или ");

    // ── Plugin-Liste ────────────────────────────────────────────────
    public static string UnnamedPlugin => L("Unbenanntes Plugin", "Unnamed plugin", "Плагин без названия");

    // -- Charaktererstellung: Schritt "Aussehen" ---------------------
    // Die Menue-Namen und die Namen der einzelnen Eintraege kommen aus dem
    // spieleigenen Lobby-Sheet, also in der Client-Sprache. Uebersetzt sind hier
    // nur die Bindewoerter.

    /// <summary>Ein Menuepunkt des Aussehen-Schritts. Ein LEERES Label heisst
    /// "dasselbe Menue wie eben" - "Hautfarbe" auf jedem Pfeiltastendruck zu
    /// wiederholen, waehrend man ueber 192 Farbfelder streicht, ist unbenutzbar.
    /// <paramref name="shape"/> ist die mod-eigene Beschreibung des BILDES auf
    /// einem Icon-Eintrag, oder null wo keine geschrieben ist. Sie steht ganz
    /// hinten, hinter der Position: die Position ist das, wonach der Spieler
    /// steuert, und die Beschreibung ist der Teil, den der naechste
    /// Pfeiltastendruck gefahrlos abschneiden darf.</summary>
    public static string CharaMakeOption(string label, string name, int index, int count, string? shape = null)
    {
        var head = string.IsNullOrEmpty(label) ? string.Empty : label + ", ";
        var body = string.IsNullOrEmpty(name) ? string.Empty : name + ", ";
        if (index <= 0)
            return L($"{head}{body}Auswahl unbekannt", $"{head}{body}selection unknown", $"{head}{body}выбор неизвестен");
        var text = $"{head}{body}" + Counter(index, count);
        return string.IsNullOrEmpty(shape) ? text : $"{text}, {shape}";
    }

    /// <summary>
    /// EINMAL am Ende der Aussehen-Zusammenfassung gesagt, und nur dann, wenn diese
    /// Zusammenfassung wirklich eine der mod-eigenen Bildbeschreibungen enthielt.
    /// Die Icon-Gitter haben in den Spieldaten weder Namen noch Beschreibung, diese
    /// Worte hat also der Mod geschrieben - und ein blinder Spieler kann Mod-Text
    /// nicht von Spiel-Text unterscheiden, ausser man sagt es ihm. Nicht bei jedem
    /// Pfeiltastendruck: einmal pro Zusammenfassung genuegt, oefter kostet mehr als
    /// es informiert.
    /// </summary>
    public static string CharaMakeAuthoredNote =>
        L("Die Bildbeschreibungen stammen vom Mod, nicht vom Spiel.", "The picture descriptions come from the mod, not from the game.", "Описания изображений написал мод, а не игра.");

    /// <summary>
    /// Was Eintrag 1 eines Typ-0-Form-Menues IST. User: *"every type 1 ... had no
    /// description ... I'm assuming this means unmodified, but the mod needs to say
    /// that it's basically the base value for the face."*
    ///
    /// Genau richtig gelesen, und die Daten sagen dasselbe: ein Typ-0-Eintrag ist ein
    /// Morph-Target auf dem Gesichtsmodell, Eintrag 1 ist das unveraenderte Mesh und
    /// die Eintraege 2..N sind die Formen a..N-1. Eintrag 1 fehlt in der Messtabelle
    /// also KONSTRUKTIONSBEDINGT - es gibt keine Verschiebung zu messen, weil er das
    /// ist, wogegen alles andere gemessen wird.
    ///
    /// Schweigen war der falsche Weg, das zu sagen: jeder andere Eintrag bekommt eine
    /// Beschreibung, ein Eintrag ohne liest sich also als "noch nicht geschrieben"
    /// statt als "das ist die Ausgangsform". Das ist KEINE mod-eigene
    /// Bildbeschreibung, sondern eine Aussage ueber die Daten des Spiels, und deshalb
    /// bewusst nicht von <see cref="CharaMakeAuthoredNote"/> abgedeckt.
    /// </summary>
    public static string CharaMakeShapeBase =>
        L("unverändert", "unmodified", "не изменено");

    /// <summary>Welches Auge eine Farbe betrifft - nur gesprochen, wenn die beiden
    /// sich unterscheiden. Das Spiel hat dafuer keinen eigenen Text: das Lobby-Sheet
    /// benennt den Schalter "Odd Eyes" (Zeile 2125), aber nie die beiden Haelften des
    /// Fensters. Die Worte sind also mod-eigen, und das ist richtig - einem sehenden
    /// Spieler wird die Trennung ausschliesslich dadurch vermittelt, in welche
    /// Haelfte des Fensters er schaut.</summary>
    public static string EyeLeft  => L("linkes Auge", "left eye", "левый глаз");

    /// <summary>Siehe <see cref="EyeLeft"/>.</summary>
    public static string EyeRight => L("rechtes Auge", "right eye", "правый глаз");

    /// <summary>Eine Farbe OHNE Label und OHNE Position, fuer den Fall dass der
    /// Fokus-Leser die Position schon gesagt hat und dies dahinter eingereiht wird.
    /// Das Gegenstueck zur reinen Bildbeschreibung bei den Icon-Gittern.</summary>
    public static string CharaMakeColourOnly(string colour, int group, int shade, string eye)
    {
        var head = string.IsNullOrEmpty(eye) ? string.Empty : eye + ", ";
        return L($"{head}{colour}, Gruppe {group} Ton {shade}", $"{head}{colour}, group {group} shade {shade}", $"{head}{colour}, группа {group}, тон {shade}");
    }

    /// <summary>Ein Farbmenue, dessen SCHALTER AUS ist - die Lippenfarbe ohne
    /// aufgetragenen Lippenstift. Keine Farbe, keine Position: auf dem Gesicht ist
    /// nichts zu beschreiben, und eine Feldnummer wuerde den Spieler glauben lassen,
    /// dass doch etwas da ist. <paramref name="state"/> ist das WORT DES SPIELS
    /// dafuer (eine Lobby-Zeile, an der Aufrufstelle gelesen), dieser Satz braucht
    /// also keine eigene Uebersetzung.</summary>
    public static string CharaMakeColourOff(string label, string state)
        => string.IsNullOrEmpty(label) ? state : $"{label}, {state}";

    /// <summary>Ein Farbfeld. Das Farbwort steht mit Absicht vorne: es ist der Teil,
    /// der "wie sieht mein Charakter aus" beantwortet, und der Teil, den ein Spieler
    /// beim Durchstreichen des Gitters braucht, bevor die naechste Ansage ihn
    /// unterbricht. Gruppe und Ton beschreiben den Aufbau der Palette selbst - jede
    /// Palette in human.cmp besteht aus Rampen zu acht Toenen.</summary>
    public static string CharaMakeColour(string label, string? colour, int index, int count, int group, int shade)
    {
        var head = string.IsNullOrEmpty(label) ? string.Empty : label + ", ";
        // Kein Farbwort heisst: die Position ist alles, was die Zeile hat.
        if (colour == null)
            return head + Counter(index, count);
        var pos = $"{Counter(index, count)}, ";
        return L($"{head}{colour}, {pos}Gruppe {group} Ton {shade}", $"{head}{colour}, {pos}group {group} shade {shade}", $"{head}{colour}, {pos}группа {group}, тон {shade}");
    }

    /// <summary>Ein 0-100-Schieberegler. Die beiden Endbezeichnungen sind die Worte
    /// des Spiels fuer die Extreme ("Klein"/"Gross"), und die sind es, die einer
    /// nackten Zahl ueberhaupt Bedeutung geben.</summary>
    public static string CharaMakeSlider(string label, int value, string low, string high)
    {
        // Die Endbezeichnungen fallen weg, sobald der Spieler in EINEM Regler
        // arbeitet: "Klein bis Gross" braucht man einmal, nicht bei jedem Schritt.
        if (string.IsNullOrEmpty(low) || string.IsNullOrEmpty(high))
            return L($"{label}, {value} von 100", $"{label}, {value} of 100", $"{label}, {value} из 100");
        return L($"{label}, {value} von 100, {low} bis {high}", $"{label}, {value} of 100, {low} to {high}", $"{label}, {value} из 100, от {low} до {high}");
    }

    /// <summary>Ein Schalter der Gesichtsmerkmals-Bitmaske. Die Zahl ist das BIT,
    /// nicht eine Menueposition: das Sheet sagt nicht, welches Bit zu welchem
    /// Typ-4-Menue gehoert, also wird nichts zugeschrieben, was sich nicht belegen
    /// laesst.</summary>
    public static string CharaMakeFeatureBit(string label, int number, bool on) =>
        L($"{label} {number}, {(on ? "an" : "aus")}", $"{label} {number}, {(on ? "on" : "off")}",
          $"{label} {number}, {(on ? "вкл" : "выкл")}");

    /// <summary>Derselbe Schalter, aber mit NAMEN statt Nummer. User: *"facial
    /// features have no descriptions, and neither do tattoos. those need descriptions
    /// so the player knows what they are toggling off and on."* Erreichbar, seit die
    /// Zuordnung Reihe-zu-Bit im Spiel gemessen wurde: das 5-Eintraege-Menue
    /// Gesichtsmerkmale, Eintrag "1 von 5", kippte Bit 0 - also Reihe i = Bit
    /// i-1.</summary>
    public static string CharaMakeFeatureNamed(string label, int number, string what, bool on) =>
        L($"{label} {number}, {what}, {(on ? "an" : "aus")}", $"{label} {number}, {what}, {(on ? "on" : "off")}",
          $"{label} {number}, {what}, {(on ? "вкл" : "выкл")}");

    /// <summary>Eine Typ-4-Reihe beim MARKIEREN: was sie ist und ob sie gerade an
    /// ist. Die Position spricht der Fokus-Leser bereits, hier stehen nur die beiden
    /// Teile, die er nicht wissen kann.</summary>
    public static string CharaMakeFeatureRow(string what, bool on) =>
        L($"{what}, {(on ? "an" : "aus")}", $"{what}, {(on ? "on" : "off")}",
          $"{what}, {(on ? "вкл" : "выкл")}");

    /// <summary>Nur der Zustand, fuer ein Merkmal ohne geschriebene Beschreibung -
    /// "aus" ist auch dann die Ansage wert, wenn sich die Sache nicht benennen
    /// laesst.</summary>
    public static string CharaMakeFeatureState(bool on) =>
        L(on ? "an" : "aus", on ? "on" : "off", on ? "вкл" : "выкл");

    public static string CharaMakeFeatureLabel => L("Merkmal", "Feature", "Черта");

    /// <summary>Eine Aussehen-Kategorie, deren aktueller Wert sich nicht als EINE
    /// Position benennen laesst - die Typ-4-Bitmasken-Menues, bei denen das Sheet
    /// nicht sagt, welches Bit zu welchem Menue gehoert. Die Anzahl ist das, was sich
    /// ehrlich sagen laesst, und der User hat genau danach gefragt: *"the total number
    /// of selections per value is useful information to have"*.</summary>
    public static string CharaMakeCategory(string label, int count) =>
        L($"{label}, {count} Einträge", $"{label}, {count} entries", $"{label}, {count} пунктов");

    /// <summary>
    /// Die ZWEITE Achse des Stimmen-Waehlers - die Hoerprobe, die das Spiel abspielt,
    /// damit Stimmen vergleichbar sind (User: *"there are categories like laugh,
    /// grunt, thinking etc"*). NUR POSITION, solange das Spiel keinen Namen liefert:
    /// die sieben Knoepfe sind reine Icon-Radiobuttons ohne Textknoten irgendwo im
    /// Fenster, und die beiden Sheets, die nach den Namen aussahen, enthalten sie
    /// nicht. Eine erfundene Liste waere eine selbstbewusste Luege darueber, was der
    /// Spieler gerade hoert.
    ///
    /// Die Position ist hier NICHT entbehrlich, auch wenn das Kopfwort "Hoerprobe"
    /// die Art der Zeile schon nennt: am User gemessen sagten mit abgeschalteten
    /// Positionen alle sieben Zeilen nur das eine Wort, und der Wechsel zwischen
    /// ihnen war nicht hoerbar.
    /// </summary>
    public static string CharaMakeVoiceSample(string name, int index, int count)
    {
        var head = L("Hörprobe", "Sample", "Проба");
        var lead = string.IsNullOrEmpty(name) ? head : $"{head}, {name}";
        return $"{lead}, {Counter(index, count)}";
    }

    /// <summary>The class currently equipped on the creation preview.</summary>
    public static string CharaMakeClass(string name) => name;
    public static string CharaMakeClassUnavailable => L(
        "Die ausgewählte Klasse ist noch nicht verfügbar.",
        "The selected class is not available yet.",
        "Выбранный класс пока недоступен для чтения.");

    /// <summary>Ersatzbezeichnung fuer den Stimmen-Waehler. Normal wird das
    /// Lobby-Label des Spiels benutzt; das hier deckt eine Zeile ohne Stimmen-Menue
    /// ab.</summary>
    public static string CharaMakeVoiceLabel => L("Stimme", "Voice", "Голос");

    /// <summary>
    /// Markiert in der Aussehen-Zusammenfassung einen Wert, den das SPIEL selbst
    /// geaendert hat, nicht der Spieler. Die Charaktererstellung bildet Werte wirklich
    /// menueuebergreifend um - Hrothgar-Gesicht 1 zu waehlen verschiebt das
    /// Frisur-Byte mit - und genau so etwas kann ein blinder Spieler sonst nicht
    /// bemerken. Bewusst NICHT in dem Moment gesprochen, in dem es passiert: das
    /// wuerde die Position unterbrechen, nach der der Spieler gerade steuert, und
    /// zwar ueber ein Menue, in dem er gar nicht ist.
    /// </summary>
    public static string CharaMakeChangedByGame =>
        L("vom Spiel geändert", "changed by the game", "изменено игрой");

    /// <summary>Gesagt, wenn das Aussehen nicht gelesen werden kann, weil das
    /// Vorschau-Modell nicht eindeutig ist. Niemals Schweigen: der Spieler koennte
    /// das nicht von "nichts zu melden" unterscheiden.</summary>
    public static string CharaMakeNoPreview =>
        L("Vorschau-Modell nicht eindeutig, Aussehen nicht lesbar.", "Preview model not identifiable, appearance cannot be read.", "Модель для предпросмотра неоднозначна, внешность прочитать нельзя.");

    // ── Tiefes Gewoelbe ─────────────────────────────────────────────
    //
    // Jeder NAME und jede BESCHREIBUNG, die im Gewoelbe gesprochen wird, ist die des
    // Spiels und kommt aus dessen eigenen Sheets. Die Woerter hier sind nur der Rahmen
    // darum: welche Art von Wirkung eine Zeile ist, wo ein Platz sitzt, ob er leer ist.

    /// <summary>Ein ebenenweiter Zustand (DeepDungeonStatus).</summary>
    public static string DeepKindFloor => L("Ebene", "Floor", "Этаж");

    /// <summary>Ein ebenenweites Verbot (DeepDungeonBan).</summary>
    public static string DeepKindBan => L("Verbot", "Restriction", "Запрет");

    /// <summary>Eine ebenenweite Gefahr (DeepDungeonDanger).</summary>
    public static string DeepKindDanger => L("Gefahr", "Hazard", "Опасность");

    /// <summary>Pilgerpfad: die auf dieser Ebene laufende Besonderheit.</summary>
    public static string DeepKindGimmick => L("Diese Ebene", "This floor", "Этот этаж");

    /// <summary>Pilgerpfad: die fuer die naechste Ebene vorgemerkte Besonderheit.</summary>
    public static string DeepKindGimmickNext => L("Nächste Ebene", "Next floor", "Следующий этаж");

    /// <summary>Eine laufende Pomander-Wirkung.</summary>
    public static string DeepKindItemEffect => L("Gegenstand", "Item effect", "Предмет");

    /// <summary>Eine Zeile der Gewoelbe-Wirkungen: woher sie kommt und wie das Spiel sie
    /// nennt. Nur der NAME, nicht die Beschreibung - diese Zeilen haengen an der
    /// Ebenen-Taste, und die soll eine Antwort geben und keinen Vortrag halten. Die
    /// vollstaendige Beschreibung steht im Fenster Charakterinfo an dem Platz, zu dem sie
    /// gehoert.</summary>
    public static string DeepEffectRow(string kind, string name) => $"{kind}: {name}";

    /// <summary>
    /// Welches Gewoelbe und welche Ebene davon. Beide Hauptwoerter gehoeren dem SPIEL -
    /// der Name des Gewoelbes und das Wort, mit dem der Ergebnisschirm die Zahl
    /// beschriftet - hier kommt nur die Wortstellung dazu.
    /// </summary>
    public static string DeepFloorLine(string dungeon, string floorWord, int floor)
    {
        var number = floorWord.Length > 0 ? $"{floorWord} {floor}" : floor.ToString();
        return dungeon.Length > 0 ? $"{dungeon}, {number}" : number;
    }

    /// <summary>
    /// Gesagt, wenn die Ebenen-Taste ausserhalb eines Tiefen Gewoelbes gedrueckt wird.
    ///
    /// Sie ANTWORTET, statt still zu bleiben: Stille ist die eine Reaktion, die ein
    /// blinder Spieler nicht von einer kaputten Taste unterscheiden kann, und diese
    /// Taste wird aus Gewohnheit gedrueckt, sobald ein Lauf vorbei ist.
    /// </summary>
    public static string DeepFloorOutside =>
        L("Kein Tiefes Gewölbe.", "Not in a deep dungeon.", "Ты не в Глубоком подземелье.");

    /// <summary>Kategorie-Bezeichnung fuer die Raumliste im Tiefen Gewoelbe.</summary>
    public static string DeepCategoryRooms => L("Räume", "Rooms", "Комнаты");

    /// <summary>Kategorie-Bezeichnung fuer die Truhen einer Ebene.</summary>
    public static string DeepCategoryTreasure => L("Schätze", "Treasure", "Сокровища");

    /// <summary>Kategorie-Bezeichnung fuer die beiden Leuchten.</summary>
    public static string DeepCategoryCairns => L("Leuchten", "Cairns", "Огни");

    /// <summary>Ein Raum, nach dem spieleigenen Index dafuer.</summary>
    public static string DeepRoomName(int index) => L($"Raum {index}", $"Room {index}", $"Комната {index}");

    /// <summary>Markiert den Raum, in dem der Spieler steht.</summary>
    public static string DeepRoomYouAreHere => L("hier", "you are here", "здесь");

    /// <summary>Markiert den Startraum der Ebene (RoomFlags.Home).</summary>
    public static string DeepRoomStart => L("Startraum", "starting room", "стартовая комната");

    /// <summary>Wie viele Truhen der Director in einen Raum legt, im spieleigenen Wort
    /// fuer eine Truhe.</summary>
    public static string DeepRoomCoffers(int count, string cofferWord) =>
        count == 1 ? $"1 {cofferWord}" : $"{count} {cofferWord}";

    /// <summary>Wohin ein Raum sich oeffnet, aus seinen eigenen Verbindungs-Flags.</summary>
    public static string DeepRoomExits(System.Collections.Generic.IEnumerable<string> directions) =>
        (L("Ausgänge ", "exits ", "Выходы ")) + string.Join(", ", directions);

    public static string DirNorth => L("Norden", "north", "север");
    public static string DirEast  => L("Osten", "east", "восток");
    public static string DirSouth => L("Süden", "south", "юг");
    public static string DirWest  => L("Westen", "west", "запад");

    /// <summary>
    /// Ein aufgedeckter Raum, fuer den es keinen begehbaren Punkt gibt.
    ///
    /// DIE FORMULIERUNG IST DIE KORREKTUR. Hier stand "noch nicht betreten", und das ist
    /// eine Behauptung ueber den SPIELER, die falsch sein kann - er kann laengst
    /// durchgelaufen sein, waehrend das Plugin neu geladen wurde. Was das Plugin
    /// tatsaechlich weiss, ist enger und betrifft es SELBST: der Director gibt Raeumen
    /// keine Koordinaten, der einzige begehbare Punkt ist also einer, auf dem es den
    /// Spieler stehen gesehen hat.
    /// </summary>
    public static string DeepRoomNoRoute => L("kein Weg bekannt", "no route known", "путь неизвестен");

    /// <summary>Ein Teil der Ebene, den das Spiel nicht als aufgedeckt fuehrt. Traegt ein
    /// Ziel und NICHTS darueber, was darin ist.</summary>
    public static string DeepRoomUnexplored(int index) =>
        L($"Unerforscht {index}", $"Unexplored {index}", $"Не исследовано {index}");

    /// <summary>Gesagt, wenn die Raumliste abgefragt wird und die Ebene keine hergibt -
    /// ausserhalb eines Gewoelbes, oder solange den Raumdaten nicht zu trauen ist.</summary>
    public static string DeepNoRooms =>
        L("Keine Raumdaten.", "No room data.", "Нет данных о комнатах.");

    /// <summary>
    /// Wo ein Platz in seinem Abschnitt sitzt ("3 von 16"), oder "", wenn der Spieler
    /// Listenpositionen abgeschaltet hat - der Aufrufer muss dann auch das Trennzeichen
    /// weglassen, sonst endet die Zeile in einem haengenden Komma.
    /// </summary>
    public static string DeepSlotPosition(int index, int count) => Counter(index, count);

    /// <summary>
    /// Eine Aetherpool-Zeile mit der Staerke, die das Fenster nur im Symbol zeichnet.
    /// Der NAME ist der des Spiels, und die Form "+N" ebenfalls - dessen eigene
    /// Chat-Zeile lautet *"Deine Aetherpool-Waffe flackert. Ihre Stärke ist jetzt +5."*
    /// </summary>
    public static string DeepGearStrength(string name, int strength) => $"{name} +{strength}";

    /// <summary>Ein Platz, den dieses Gewoelbe gar nicht benutzt.</summary>
    public static string DeepSlotEmpty => L("leerer Platz", "empty slot", "пустой слот");

    /// <summary>
    /// Ein Platz, den das Gewoelbe SEHR WOHL benutzt, mit der Anzahl im Besitz -
    /// einschliesslich keiner. Null ist hier eine echte Antwort und kein Grund zu
    /// schweigen: das Fenster zeichnet das Symbol ausgegraut, ein sehender Spieler sieht
    /// also, WOFUER der Platz ist, bevor er einen besitzt.
    /// </summary>
    public static string DeepSlotCount(string name, int count) =>
        L($"{name} mal {count}", $"{name} times {count}", $"{name}, {count} штук");

    /// <summary>Ein Pomander, dessen Wirkung gerade laeuft.</summary>
    public static string DeepEffectActive => L("aktiv", "active", "действует");

    /// <summary>Ein Pomander, dessen Wirkung nicht laeuft.</summary>
    public static string DeepEffectInactive => L("nicht aktiv", "not active", "не действует");

    /// <summary>Ein Pomander, den das Spiel gerade verweigert (Items[i].IsUsable false).</summary>
    public static string DeepItemUnusable => L("nicht verwendbar", "not usable", "нельзя использовать");
}
