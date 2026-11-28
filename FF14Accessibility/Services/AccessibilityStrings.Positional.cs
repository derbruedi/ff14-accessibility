namespace FF14Accessibility.Services;

public static partial class AccessibilityStrings
{
    // ── Position relative to the target (front / flank / rear) ────────────────
    // Short on purpose: the positional voice speaks while the player is moving
    // around the enemy, and a SAPI sentence takes far longer than the screen
    // reader (docs/game-api.md, "SAPI timing").

    /// <summary>Spoken word for one positional zone. Left and right are the
    /// ENEMY's sides, the way a flank is named.</summary>
    public static string PositionalZoneName(PositionalZone zone) => zone switch
    {
        PositionalZone.Front      => L("Vorne", "Front", "Спереди"),
        PositionalZone.FlankLeft  => L("Flanke links", "Left flank", "Левый фланг"),
        PositionalZone.FlankRight => L("Flanke rechts", "Right flank", "Правый фланг"),
        PositionalZone.Rear       => L("Hinten", "Rear", "Сзади"),
        PositionalZone.Omni       => L("Richtung egal", "No positionals", "Сторона не важна"),
        _                         => L("Unbekannt", "Unknown", "Неизвестно"),
    };

    /// <summary>On-demand key pressed without an enemy targeted.</summary>
    public static string PositionalNoEnemy =>
        L("Kein Gegner im Ziel.", "No enemy targeted.", "Нет врага в цели.");

    public static string OptPositionalMode =>
        L("Lage zum Gegner", "Position to enemy", "Положение к врагу");

    public static string PositionalModeName(PositionalOutput mode) => mode switch
    {
        PositionalOutput.Voice => L("Stimme", "Voice", "Голос"),
        PositionalOutput.Tone  => L("Ton", "Tone", "Тон"),
        _                      => L("Aus", "Off", "Выкл"),
    };

    /// <summary>Confirmation after choosing the output mode.</summary>
    public static string PositionalModeSet(string value) =>
        L($"Lage zum Gegner: {value}.", $"Position to enemy: {value}.", $"Положение к врагу: {value}.");

    public static string OptPositionalVoiceVolume =>
        L("Lautstärke Lage-Stimme", "Position voice volume", "Громкость голоса положения");

    public static string OptPositionalVoiceRate =>
        L("Tempo Lage-Stimme", "Position voice speed", "Темп голоса положения");

    public static string OptPositionalVoiceNameDe =>
        L("Lage-Stimme Deutsch", "Position voice German", "Голос положения, немецкий");

    public static string OptPositionalVoiceNameEn =>
        L("Lage-Stimme Englisch", "Position voice English", "Голос положения, английский");

    public static string OptPositionalToneVolume =>
        L("Lautstärke Lage-Töne", "Position tone volume", "Громкость тонов положения");

    public static string OptPositionalTonePreview =>
        L("Lage-Töne anhören", "Listen to position tones", "Прослушать тоны положения");

    /// <summary>Preview sentence of the German positional voice. Fixed German,
    /// not localized: it is the sample of the voice that speaks when the plugin
    /// language is German.</summary>
    public const string PositionalVoiceSampleDe = "Flanke links. Hinten.";

    /// <summary>Preview sentence of the English positional voice.</summary>
    public const string PositionalVoiceSampleEn = "Left flank. Rear.";

    /// <summary>Stands in place of the voice list when the system offers no
    /// speech at all.</summary>
    public static string PositionalVoiceUnavailable =>
        L("Keine Sprachausgabe des Systems verfügbar. Die Lage kommt über den Screenreader.",
          "No system speech available. Your position goes through the screen reader.",
          "Нет системной речи. Положение идёт через программу чтения.");

    /// <summary>Confirmation after choosing a voice - only needed when the
    /// preview stayed silent.</summary>
    public static string PositionalVoiceSet(string value) =>
        L($"Lage-Stimme {value}.", $"Position voice {value}.", $"Голос положения {value}.");
}
