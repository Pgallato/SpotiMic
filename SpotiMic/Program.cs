namespace SpotiMic;

internal static class Program
{
    /// <summary>--ui-preview : affiche seulement la fenêtre (pas d'audio, pas de raccourci, pas d'icône) pour vérifier l'interface.</summary>
    public static bool Preview;

    [STAThread]
    private static void Main(string[] args)
    {
        Preview = args.Contains("--ui-preview");
        if (Preview) { ApplicationConfiguration.Initialize(); Application.Run(new MainForm()); return; }
        using var mutex = new Mutex(true, "SpotiMic_SingleInstance", out bool first);
        if (!first) return;
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}
