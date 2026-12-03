namespace SpotiMic;

internal static class Program
{
    /// <summary>--ui-preview : affiche seulement la fenêtre (pas d'audio, pas de raccourci, pas d'icône) pour vérifier l'interface.</summary>
    public static bool Preview;

    /// <summary>--background : démarre directement dans la zone de notification, sans afficher la fenêtre (lancement avec Windows).</summary>
    public static bool Background;

    /// <summary>Signal envoyé par un 2ᵉ lancement pour réafficher la fenêtre de l'instance déjà ouverte.</summary>
    public const string ShowSignalName = "SpotiMic_ShowWindow";

    [STAThread]
    private static void Main(string[] args)
    {
        Preview = args.Contains("--ui-preview");
        Background = args.Contains(StartupManager.BackgroundArg);
        if (Preview) { ApplicationConfiguration.Initialize(); Application.Run(new MainForm()); return; }

        using var mutex = new Mutex(true, "SpotiMic_SingleInstance", out bool first);
        if (!first)
        {
            // Déjà lancée (souvent en fond) : on demande à l'instance existante de se montrer.
            if (!Background && EventWaitHandle.TryOpenExisting(ShowSignalName, out var show))
                using (show)
                {
                    AllowSetForegroundWindow(-1); // autorise l'autre instance à passer au premier plan
                    show.Set();
                }
            return;
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
