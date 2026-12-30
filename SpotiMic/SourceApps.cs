using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace SpotiMic;

/// <summary>Application dont on peut capter le son. <paramref name="Id"/> = nom du processus sans « .exe » (stocké dans les réglages).</summary>
public sealed record AudioApp(string Id, string Label, bool Playing);

/// <summary>
/// Photo des processus en cours (nom et parent). Passe par Toolhelp, qui voit aussi les applications lancées en administrateur.
/// </summary>
public sealed class ProcessTree
{
    private const int MaxDepth = 32; // un identifiant de parent réutilisé par Windows peut former une boucle
    private readonly Dictionary<uint, (uint Parent, string Name)> _procs = [];

    public ProcessTree(IEnumerable<(uint Id, uint Parent, string Name)> procs)
    {
        foreach (var (id, parent, name) in procs) _procs[id] = (parent, name);
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private IEnumerable<(uint Id, string Name)> SelfAndAncestors(uint pid)
    {
        for (int i = 0; i < MaxDepth && _procs.TryGetValue(pid, out var p); i++)
        {
            yield return (pid, p.Name);
            pid = p.Parent;
        }
    }

    /// <summary>Processus principaux de l'application : ceux dont le parent n'est pas la même application.</summary>
    public List<uint> Roots(string app) =>
        _procs.Where(p => Same(p.Value.Name, app) &&
                          !(_procs.TryGetValue(p.Value.Parent, out var parent) && Same(parent.Name, app)))
              .Select(p => p.Key).ToList();

    /// <summary>Le processus est l'application, ou l'un de ses descendants (c'est aussi ce que Windows capte).</summary>
    public bool Belongs(uint pid, string app) => SelfAndAncestors(pid).Any(p => Same(p.Name, app));

    /// <summary>Processus principal à capter (0 = application fermée).</summary>
    /// <param name="current">Celui qu'on capte déjà : gardé tant qu'aucun autre n'est seul à jouer.</param>
    /// <param name="playing">Processus qui jouent du son ; demandé seulement si l'application tourne en plusieurs exemplaires.</param>
    public uint PickRoot(string app, uint current, Func<IEnumerable<uint>> playing)
    {
        var roots = Roots(app);
        if (roots.Count <= 1) return roots.FirstOrDefault();
        var active = playing().Select(pid => SelfAndAncestors(pid).Select(p => p.Id).FirstOrDefault(roots.Contains))
                              .Where(id => id != 0).ToList();
        if (active.Count > 0) return active.Contains(current) ? current : active[0];
        return roots.Contains(current) ? current : roots[0];
    }

    /// <summary>Application à qui appartient le processus. Un composant web intégré (WebView2) compte pour l'app qui l'héberge.</summary>
    public (uint Id, string Name)? AppOf(uint pid)
    {
        (uint, string)? first = null;
        foreach (var p in SelfAndAncestors(pid))
        {
            if (!Same(p.Name, "msedgewebview2")) return p;
            first ??= p;
        }
        return first;
    }

    public static ProcessTree Snapshot()
    {
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == -1) throw new Win32Exception();
        try
        {
            var list = new List<(uint, uint, string)>();
            var e = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            for (bool ok = Process32First(snap, ref e); ok; ok = Process32Next(snap, ref e))
            {
                string name = e.szExeFile.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? e.szExeFile[..^4] : e.szExeFile;
                list.Add((e.th32ProcessID, e.th32ParentProcessID, name));
            }
            return new ProcessTree(list);
        }
        finally { CloseHandle(snap); }
    }

    private const uint TH32CS_SNAPPROCESS = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")] private static extern bool Process32First(IntPtr snap, ref PROCESSENTRY32 e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")] private static extern bool Process32Next(IntPtr snap, ref PROCESSENTRY32 e);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
}

/// <summary>Sessions audio de Windows (mélangeur de volume) et applications qui s'y trouvent.</summary>
public static class SourceApps
{
    // Discord : les autres s'entendraient en écho. Explorateur : le capter prendrait toutes les apps lancées depuis le bureau. SpotiMic : boucle.
    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
        { "Discord", "DiscordPTB", "DiscordCanary", "explorer", "SpotiMic" };

    public readonly record struct Session(string Id, uint Pid, bool Playing, SimpleAudioVolume Volume);

    /// <summary>Sessions de lecture de toutes les applications, sauf SpotiMic et les sons système.</summary>
    public static List<Session> Sessions(bool includeCables)
    {
        List<Session> found = [];
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                if (!includeCables && AudioEngine.IsCable(dev.FriendlyName)) continue;
                var sm = dev.AudioSessionManager;
                sm.RefreshSessions();
                for (int i = 0; i < sm.Sessions.Count; i++)
                {
                    var s = sm.Sessions[i];
                    uint pid = s.GetProcessID;
                    if (pid == 0 || pid == Environment.ProcessId) continue;
                    found.Add(new Session(dev.ID + "|" + s.GetSessionInstanceIdentifier, pid,
                        s.State == AudioSessionState.AudioSessionStateActive, s.SimpleAudioVolume));
                }
            }
        }
        catch { /* périphérique débranché pendant l'énumération */ }
        return found;
    }

    /// <summary>Processus principal de l'application à capter (0 = fermée).</summary>
    public static uint FindRoot(string app, uint current) =>
        ProcessTree.Snapshot().PickRoot(app, current,
            () => Sessions(includeCables: true).Where(s => s.Playing).Select(s => s.Pid));

    /// <summary>Applications qui ont ouvert une sortie audio, par ordre alphabétique.</summary>
    public static List<AudioApp> List(ProcessTree tree)
    {
        var found = new Dictionary<string, AudioApp>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in Sessions(includeCables: true))
        {
            if (tree.AppOf(s.Pid) is not { } app || Excluded.Contains(app.Name)) continue;
            if (!found.TryGetValue(app.Name, out var known)) found[app.Name] = new AudioApp(app.Name, Label(app.Id, app.Name), s.Playing);
            else if (s.Playing) found[app.Name] = known with { Playing = true };
        }
        return found.Values.OrderBy(a => a.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Nom lisible (« Google Chrome » pour chrome) ; à défaut, le nom du processus.</summary>
    private static string Label(uint pid, string name)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            string? d = p.MainModule?.FileVersionInfo.FileDescription?.Trim();
            return string.IsNullOrEmpty(d) ? name : d;
        }
        catch { return name; } // application fermée entre-temps ou lancée en administrateur
    }
}
