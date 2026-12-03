using Microsoft.Win32;

namespace SpotiMic;

/// <summary>
/// Lancement avec Windows via HKCU\...\Run (pour ton compte seulement, sans droits admin).
/// L'app est lancée avec <c>--background</c> : elle démarre directement dans la zone de notification.
/// </summary>
public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string BackgroundArg = "--background";

    private static string Command(string exe) => $"\"{exe}\" {BackgroundArg}";

    /// <summary>True si l'app est inscrite au démarrage (pointant vers cet exe).</summary>
    public static bool IsEnabled(string valueName, string exe)
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(valueName) is string v && string.Equals(v, Command(exe), StringComparison.OrdinalIgnoreCase);
    }

    public static void Set(string valueName, string exe, bool enabled)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) k.SetValue(valueName, Command(exe));
        else if (k.GetValue(valueName) != null) k.DeleteValue(valueName);
    }

    /// <summary>Si l'app a été déplacée (réinstallée ailleurs), remet l'inscription sur le bon exe.</summary>
    public static void Repair(string valueName, string exe)
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        if (k?.GetValue(valueName) is string v && !string.Equals(v, Command(exe), StringComparison.OrdinalIgnoreCase))
            Set(valueName, exe, true);
    }
}
