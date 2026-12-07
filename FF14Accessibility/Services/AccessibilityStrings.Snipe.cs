namespace FF14Accessibility.Services;

public static partial class AccessibilityStrings
{
    // ── Telescope / "Snipe" mini-game auto-hit (TEMPORARY, see SnipeAutoHandler) ──

    /// <summary>Spoken once when the game's telescope view opens.</summary>
    public static string SnipeOpened =>
        L("Fernrohr offen. Strg plus Numpad 5 richtet das Fernrohr aus und klickt auf das Ziel.",
          "Telescope open. Ctrl plus Numpad 5 aims the telescope and clicks the target.",
          "Подзорная труба открыта. Ctrl плюс цифровая 5 наводит трубу и щёлкает по цели.");

    /// <summary>Auto-aim started.</summary>
    public static string SnipeSteering =>
        L("Richte das Fernrohr aus. Bitte keine Tasten drücken. Strg plus Numpad 5 bricht ab.",
          "Aiming the telescope. Please do not press any keys. Ctrl plus Numpad 5 cancels.",
          "Навожу трубу. Не нажимайте клавиши. Ctrl плюс цифровая 5 отменяет.");

    /// <summary>Auto-aim cancelled by the player.</summary>
    public static string SnipeSteerStopped =>
        L("Ausrichten abgebrochen.", "Aiming cancelled.", "Наведение отменено.");

    /// <summary>Auto-aim took too long.</summary>
    public static string SnipeSteerTimeout =>
        L("Ausrichten hat zu lange gedauert, abgebrochen. Details im Log.",
          "Aiming took too long and was cancelled. Details in the log.",
          "Наведение заняло слишком много времени и отменено. Подробности в журнале.");

    /// <summary>The scope stopped moving before the target was in view.</summary>
    public static string SnipeSteerStuck(string direction, int degrees) =>
        L($"Das Fernrohr dreht sich nicht weiter. Ziel noch {direction}, etwa {degrees} Grad. Details im Log.",
          $"The telescope does not turn any further. Target still {direction}, about {degrees} degrees. Details in the log.",
          $"Труба дальше не поворачивается. Цель всё ещё {direction}, примерно {degrees} градусов. Подробности в журнале.");

    /// <summary>No Snipe sheet row has a target in the current zone's layout.</summary>
    public static string SnipeNoTarget =>
        L("Kein Fernrohr-Ziel in den Spieldaten gefunden.",
          "No telescope target found in the game data.",
          "Цель для подзорной трубы в данных игры не найдена.");

    /// <summary>The click was sent at the target's screen position.</summary>
    public static string SnipeClicked(int index, int count) => count > 1
        ? L($"Klick auf Ziel {index} von {count}.", $"Clicked target {index} of {count}.", $"Щелчок по цели {index} из {count}.")
        : L("Klick auf Ziel.", "Clicked target.", "Щелчок по цели.");

    /// <summary>The target lies outside the current view.</summary>
    public static string SnipeOffScreen(string direction) =>
        L($"Ziel nicht im Bild, {direction}. Drehe mit den Pfeiltasten dorthin und drücke noch einmal Strg plus Numpad 5.",
          $"Target not in view, {direction}. Turn there with the arrow keys and press Ctrl plus Numpad 5 again.",
          $"Цели нет в кадре, {direction}. Поверните туда стрелками и снова нажмите Ctrl плюс цифровую 5.");

    /// <summary>The target is in view but too close to the border to click.</summary>
    public static string SnipeAtEdge(string direction) =>
        L($"Ziel am Rand, {direction}. Drehe mit den Pfeiltasten ein Stück dorthin und drücke noch einmal Strg plus Numpad 5.",
          $"Target at the edge, {direction}. Turn a little that way with the arrow keys and press Ctrl plus Numpad 5 again.",
          $"Цель у края, {direction}. Немного поверните туда стрелками и снова нажмите Ctrl плюс цифровую 5.");

    /// <summary>Direction words for an off-screen target, relative to the view.</summary>
    public static string SnipeDirection(bool behind, int horizontal, int vertical)
    {
        if (behind) return L("hinter der Blickrichtung", "behind the view", "позади направления взгляда");
        var h = horizontal < 0 ? L("links", "left", "слева") : horizontal > 0 ? L("rechts", "right", "справа") : "";
        var v = vertical < 0 ? L("oben", "up", "сверху") : vertical > 0 ? L("unten", "down", "снизу") : "";
        return h.Length > 0 && v.Length > 0 ? $"{h} {v}" : h + v;
    }

    /// <summary>The game window or screen position could not be determined.</summary>
    public static string SnipeClickFailed =>
        L("Klick nicht möglich, Details im Log.",
          "Could not click, details in the log.",
          "Не удалось щёлкнуть, подробности в журнале.");
}
