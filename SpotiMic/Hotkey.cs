namespace SpotiMic;

/// <summary>
/// Raccourci clavier global, stocké en texte dans settings.json (« Ctrl+Alt+M », « Ctrl+Shift+F9 »…).
/// Les noms de touches sont ceux de <see cref="Keys"/> ; <see cref="Pretty"/> les rend lisibles à l'écran.
/// </summary>
public static class Hotkey
{
    public const uint ModAlt = 1, ModControl = 2, ModShift = 4, ModWin = 8;

    /// <summary>Texte → modificateurs + touche (pour RegisterHotKey). "" ou invalide → false.</summary>
    public static bool TryParse(string? s, out uint mods, out uint vk)
    {
        mods = 0; vk = 0;
        foreach (var part in (s ?? "").Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= ModControl; break;
                case "alt": mods |= ModAlt; break;
                case "shift": mods |= ModShift; break;
                case "win": mods |= ModWin; break;
                default:
                    if (vk != 0 || !Enum.TryParse<Keys>(part, true, out var k) || IsModifier(k)) return false;
                    vk = (uint)k;
                    break;
            }
        }
        return vk != 0;
    }

    /// <summary>Touche + modificateurs WinForms → texte stocké (« Ctrl+Shift+F9 »).</summary>
    public static string Format(Keys key, Keys modifiers, bool win = false)
    {
        var parts = new List<string>();
        if (modifiers.HasFlag(Keys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(Keys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(Keys.Shift)) parts.Add("Shift");
        if (win) parts.Add("Win");
        if (key != Keys.None && !IsModifier(key)) parts.Add(key.ToString());
        return string.Join("+", parts);
    }

    public static bool IsModifier(Keys k) => k is Keys.ControlKey or Keys.LControlKey or Keys.RControlKey
        or Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey or Keys.Menu or Keys.LMenu or Keys.RMenu
        or Keys.LWin or Keys.RWin or Keys.Control or Keys.Shift or Keys.Alt;

    /// <summary>
    /// Une touche seule capturée partout empêcherait de la taper ailleurs : sans modificateur,
    /// on n'accepte que les touches « libres » (F1-F24, Pause, Arrêt défil., Inser, pavé num.…).
    /// </summary>
    public static bool AllowedAlone(Keys k) =>
        k is >= Keys.F1 and <= Keys.F24 or Keys.Pause or Keys.Scroll or Keys.Insert
          or >= Keys.NumPad0 and <= Keys.Divide
          or >= Keys.BrowserBack and <= Keys.LaunchApplication2;

    /// <summary>Raccourci invalide pour RegisterHotKey ou réservé par Windows / l'app.</summary>
    public static string? Problem(Keys key, Keys modifiers, bool win = false)
    {
        bool anyMod = (modifiers & (Keys.Control | Keys.Alt | Keys.Shift)) != 0 || win;
        if (!anyMod && !AllowedAlone(key)) return "Ajoute Ctrl, Alt ou Maj";
        if (modifiers == Keys.Shift && !win && !AllowedAlone(key)) return "Maj seul ne suffit pas";
        if (key is Keys.Tab && modifiers == Keys.Alt) return "Réservé par Windows";
        if (key is Keys.Delete && modifiers == (Keys.Control | Keys.Alt)) return "Réservé par Windows";
        if (key is Keys.F4 && modifiers == Keys.Alt) return "Réservé par Windows";
        if (key is Keys.F12 && modifiers == Keys.None) return "Réservé par Windows (débogueur)";
        return null;
    }

    /// <summary>Nom de touche affiché : « D5 » → « 5 », « NumPad5 » → « Num 5 », « Shift » → « Maj »…</summary>
    public static string Pretty(string part)
    {
        if (!Enum.TryParse<Keys>(part, true, out var k)) return part; // « Ctrl », « Win »
        return k switch
        {
            Keys.Shift => "Maj",
            Keys.Control => "Ctrl",
            Keys.Alt => "Alt",
            >= Keys.D0 and <= Keys.D9 => ((char)('0' + (k - Keys.D0))).ToString(),
            >= Keys.NumPad0 and <= Keys.NumPad9 => "Num " + (k - Keys.NumPad0),
            Keys.Multiply => "Num *", Keys.Add => "Num +", Keys.Subtract => "Num -",
            Keys.Divide => "Num /", Keys.Decimal => "Num .",
            Keys.Space => "Espace", Keys.Return => "Entrée", Keys.Back => "Retour",
            Keys.Delete => "Suppr", Keys.Insert => "Inser", Keys.Home => "Début", Keys.End => "Fin",
            Keys.PageUp => "Pg. préc", Keys.PageDown => "Pg. suiv",
            Keys.Left => "←", Keys.Right => "→", Keys.Up => "↑", Keys.Down => "↓",
            Keys.Pause => "Pause", Keys.Scroll => "Arrêt défil", Keys.Escape => "Échap",
            >= Keys.OemSemicolon and <= Keys.OemBackslash when CharOf(k) is { } c => c,
            Keys.MediaPlayPause => "Lecture", Keys.MediaNextTrack => "Suivant", Keys.MediaPreviousTrack => "Précédent",
            Keys.MediaStop => "Stop", Keys.VolumeMute => "Muet",
            _ => part,
        };
    }

    /// <summary>Caractère imprimé sur la touche selon la disposition du clavier (AZERTY, QWERTY…).</summary>
    private static string? CharOf(Keys k)
    {
        try
        {
            uint c = MapVirtualKey((uint)k, 2) & 0x7FFFFFFF; // MAPVK_VK_TO_CHAR (bit haut = touche morte)
            return c > 32 ? char.ToUpperInvariant((char)c).ToString() : null;
        }
        catch { return null; }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    /// <summary>Touches à afficher pour un raccourci stocké.</summary>
    public static string[] DisplayParts(string? s) =>
        (s ?? "").Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(Pretty).ToArray();
}
