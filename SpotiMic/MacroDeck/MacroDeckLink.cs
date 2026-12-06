using MacroDeck.Plugin.Hosting;
using MacroDeck.Sdk;

namespace SpotiMic.MacroDeck;

/// <summary>
/// Relie SpotiMic à Macro Deck : SpotiMic s'y inscrit lui-même comme plugin (SDK officiel, mode
/// « self-registering »). La 1ʳᵉ fois, Macro Deck demande d'approuver SpotiMic ; l'accord est gardé
/// dans %LOCALAPPDATA%\SpotiMic\MacroDeck. Si Macro Deck n'est pas lancé, le SDK réessaie tout seul.
/// </summary>
public sealed class MacroDeckLink : IDisposable
{
    private readonly Func<LinkState> _read;
    private readonly Func<bool, Task> _setMusic;
    private readonly Func<int, Task> _setMicVolume;
    private PluginApplication? _app;
    private CancellationTokenSource? _cts;
    private IIntegrationContext? _context;
    private LinkState _last;
    private long _lastLevelPush;

    // Visualiseur du deck : derniers niveaux (0-100), le plus récent à droite, comme dans la fenêtre
    public const int BarCount = 24;
    private readonly int[] _musicHist = new int[BarCount], _voiceHist = new int[BarCount];
    private readonly object _histGate = new();
    private long _lastBarSample;
    private bool _barsIdle;

    /// <summary>Nouvel échantillon du visualiseur (10 par seconde, rien tant que tout est silencieux).</summary>
    public event Action<BarsSnapshot>? BarsChanged;

    public BarsSnapshot Bars { get { lock (_histGate) return new((int[])_musicHist.Clone(), (int[])_voiceHist.Clone()); } }

    // Widget « Ta voix » : vumètre segmenté (montée rapide, descente douce, crête qui retombe), comme dans la fenêtre
    public const int MicVolumeMax = 150, MeterSegments = 14;
    private float _meterShown, _meterPeak;
    private int _meterPeakHold;
    private MicSnapshot? _mic;

    /// <summary>Le vumètre ou le curseur « Ta voix » a changé (au plus 20 fois par seconde).</summary>
    public event Action<MicSnapshot>? MicChanged;

    public MicSnapshot Mic => Volatile.Read(ref _mic) ?? new MicSnapshot(0, 0, false, _read().MicVolume);

    /// <summary>La musique vient d'être activée (true) ou coupée (false), depuis l'appli, le raccourci ou le deck.</summary>
    public event Action<bool>? MusicOnChanged;

    /// <summary>Envoi d'images (pochette, icônes) au deck ; null tant que Macro Deck n'est pas relié.</summary>
    internal global::MacroDeck.Sdk.Ui.IUiResourceRegistry? UiResources => _context?.UiResources;

    private static void Push(int[] hist, int value)
    {
        Array.Copy(hist, 1, hist, 0, hist.Length - 1);
        hist[^1] = value;
    }

    /// <summary>Connexion établie (true) ou perdue (false) — appelé depuis un thread du pool.</summary>
    public event Action<bool>? ConnectionChanged;

    public bool Connected => _context != null;
    public bool IsStarted => _app != null;

    /// <param name="read">État courant de SpotiMic, lu depuis n'importe quel thread.</param>
    /// <param name="setMusic">Allume / coupe la musique (l'appelant repasse sur le thread de l'interface).</param>
    /// <param name="setMicVolume">Règle le curseur « Ta voix », 0-150 (l'appelant repasse sur le thread de l'interface).</param>
    public MacroDeckLink(Func<LinkState> read, Func<bool, Task> setMusic, Func<int, Task> setMicVolume)
    {
        _read = read;
        _setMusic = setMusic;
        _setMicVolume = setMicVolume;
    }

    public LinkState Current => _read();

    public Task SetMusicAsync(bool on) => _setMusic(on);

    public Task SetMicVolumeAsync(int volume) => _setMicVolume(Math.Clamp(volume, 0, MicVolumeMax));

    public void Start()
    {
        if (_app != null) return;
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SpotiMic", "MacroDeck");
        Directory.CreateDirectory(dir);
        string[] args =
        [
            "--contentRoot", AppContext.BaseDirectory,              // manifest.json et icône sont à côté de l'exe
            "--urls", "http://127.0.0.1:0",                         // écoute locale du SDK sur un port libre
            "--Logging:LogLevel:Default", "Warning",
            "--MacroDeck:Plugin:StateDirectory", dir,               // l'accord (secret) donné par Macro Deck
            "--MacroDeck:Plugin:DataDirectory", Path.Combine(dir, "data"),
        ];
        try
        {
            _app = MacroDeckPlugin.CreatePlugin(args)
                .UseRegistrationMode(PluginRegistrationMode.SelfRegistering)
                .RegisterIntegration(_ => new SpotiMicIntegration(this))
                .Build();
        }
        catch
        {
            _app = null;
            throw;
        }
        _cts = new CancellationTokenSource();
        var app = _app;
        var token = _cts.Token;
        _ = Task.Run(async () =>
        {
            try { await app.RunAsync(token); }
            catch (OperationCanceledException) { }
            catch { /* Macro Deck absent ou refus : SpotiMic continue sans */ }
        });
        _ = Task.Run(() => WatchAsync(token));
    }

    public void Stop()
    {
        var app = _app;
        if (app == null) return;
        _app = null;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        Detach();
        // Arrêt propre en fond : ne bloque pas l'interface
        _ = Task.Run(async () =>
        {
            try { await app.StopAsync(CancellationToken.None); } catch { }
            try { await app.DisposeAsync(); } catch { }
        });
    }

    internal void Attach(IIntegrationContext context)
    {
        _context = context;
        _last = default;
        ConnectionChanged?.Invoke(true);
        _ = context.Variables.RequestRefreshAsync(CancellationToken.None);
    }

    internal void Detach()
    {
        if (_context == null) return;
        _context = null;
        ConnectionChanged?.Invoke(false);
    }

    /// <summary>
    /// Surveille l'état et demande à Macro Deck de relire tout de suite ce qui a changé :
    /// états (musique, voix) dès qu'ils bougent, niveaux au plus 4 fois par seconde.
    /// </summary>
    private async Task WatchAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                if (_context is not { } ctx) continue;
                var now = _read();
                var ids = new List<string>(6);
                if (now.Running != _last.Running) ids.Add(SpotiMicIntegration.IdRunning);
                if (now.SpotifyAttached != _last.SpotifyAttached) ids.Add(SpotiMicIntegration.IdSpotify);
                if (now.MusicOn != _last.MusicOn)
                {
                    ids.Add(SpotiMicIntegration.IdMusicOn);
                    MusicOnChanged?.Invoke(now.MusicOn);
                }
                if (now.VoiceActive != _last.VoiceActive) ids.Add(SpotiMicIntegration.IdVoiceActive);
                if (now.MicVolume != _last.MicVolume) ids.Add(SpotiMicIntegration.IdMicVolume);

                UpdateMic(now);

                long ms = Environment.TickCount64;

                // Visualiseur : un échantillon tous les 100 ms, poussé aux widgets ouverts
                if (ms - _lastBarSample >= 100)
                {
                    _lastBarSample = ms;
                    BarsSnapshot? snap = null;
                    lock (_histGate)
                    {
                        bool silent = now.MusicLevel == 0 && now.VoiceLevel == 0;
                        bool wasIdle = _barsIdle;
                        Push(_musicHist, now.MusicLevel);
                        Push(_voiceHist, now.VoiceLevel);
                        _barsIdle = silent && _musicHist.All(v => v == 0) && _voiceHist.All(v => v == 0);
                        if (!(wasIdle && _barsIdle))
                            snap = new((int[])_musicHist.Clone(), (int[])_voiceHist.Clone());
                    }
                    if (snap != null) try { BarsChanged?.Invoke(snap); } catch { }
                }

                bool levelsChanged = Math.Abs(now.MusicLevel - _last.MusicLevel) >= 2 || Math.Abs(now.VoiceLevel - _last.VoiceLevel) >= 2;
                bool levelsDue = ms - _lastLevelPush >= 250;
                if (levelsChanged && levelsDue)
                {
                    ids.Add(SpotiMicIntegration.IdMusicLevel);
                    ids.Add(SpotiMicIntegration.IdVoiceLevel);
                    _lastLevelPush = ms;
                }
                else
                {
                    // niveaux pas envoyés : on garde les anciens pour comparer la prochaine fois
                    now = now with { MusicLevel = _last.MusicLevel, VoiceLevel = _last.VoiceLevel };
                }

                if (ids.Count == 0) continue;
                _last = now;
                try { await ctx.Variables.RequestDefinitionRefreshAsync(ids, token); } catch { }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Un pas du vumètre « Ta voix » (toutes les 50 ms) ; prévient les widgets si l'affichage change.</summary>
    private void UpdateMic(LinkState now)
    {
        float level = now.VoiceLevel / 100f;
        _meterShown += (level - _meterShown) * (level > _meterShown ? 0.9f : 0.4f);
        if (_meterShown >= _meterPeak) { _meterPeak = _meterShown; _meterPeakHold = 12; }
        else if (_meterPeakHold > 0) _meterPeakHold--;
        else _meterPeak = Math.Max(_meterShown, _meterPeak - 0.035f);

        int lit = (int)Math.Round(MeterSegments * _meterShown);
        int peak = (int)Math.Round(MeterSegments * _meterPeak) - 1;
        var snap = new MicSnapshot(lit, peak > 0 ? peak : -1, now.VoiceActive, now.MicVolume);
        if (snap == _mic) return;
        Volatile.Write(ref _mic, snap);
        try { MicChanged?.Invoke(snap); } catch { }
    }

    public void Dispose() => Stop();
}

/// <summary>
/// Ce que montre le widget « Ta voix » : segments allumés du vumètre (0-<see cref="MacroDeckLink.MeterSegments"/>),
/// segment de crête (-1 si aucun), voix qui passe vraiment (vumètre en bleu) et curseur (0-150).
/// </summary>
public sealed record MicSnapshot(int Lit, int Peak, bool Active, int Volume);
