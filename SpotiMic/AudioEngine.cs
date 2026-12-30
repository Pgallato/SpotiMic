using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace SpotiMic;

/// <summary>
/// Mixe le micro + l'audio du seul processus Spotify et envoie le tout vers "CABLE Input".
/// </summary>
public sealed class AudioEngine : IDisposable
{
    private readonly object _lock = new();
    private WasapiPlayer? _output;
    private WasapiRecorder? _micRecorder;
    private WasapiRecorder? _spotifyRecorder;
    private BufferedWaveProvider? _micBuffer;
    private BufferedWaveProvider? _spotifyBuffer;
    private GainSampleProvider? _micGain;
    private GainSampleProvider? _musicGain;
    private LevelMeter? _musicMeter;
    private MixingSampleProvider? _mixer;
    private WaveFormat? _format;
    private int _spotifyPid;
    private System.Threading.Timer? _watchdog;
    private bool _busyAttaching;

    private bool _musicEnabled;
    private float _musicVolume = 0.5f;
    private float _micVolume = 1.0f;

    private bool _agc = true, _gate = true;
    private float _gateDb = -45;
    private bool _denoise = true;
    private float _voiceThreshold = 0.6f;

    /// <summary>Anti-bruits RNNoise en cours (null si arrêté).</summary>
    public NoiseSuppressor? Denoiser { get; private set; }

    public void SetDenoise(bool on, float voiceThreshold)
    {
        _denoise = on; _voiceThreshold = voiceThreshold;
        if (Denoiser is { } d) { d.Enabled = on; d.VoiceThreshold = voiceThreshold; }
    }

    /// <summary>Traitement de la voix en cours (null si arrêté) — lu par l'UI pour le vumètre.</summary>
    public VoiceProcessor? Voice { get; private set; }

    public void SetVoiceOptions(bool agc, bool gate, float gateDb)
    {
        _agc = agc; _gate = gate; _gateDb = gateDb;
        ApplyVoiceOptions();
    }

    private void ApplyVoiceOptions()
    {
        if (Voice is not { } v) return;
        v.AgcEnabled = _agc;
        v.GateEnabled = _gate;
        v.GateThresholdDb = _gateDb;
    }

    /// <summary>Niveau de la musique de Spotify (avant le volume et le toggle) — lu par l'UI pour le visualiseur.</summary>
    public float MusicLevelDb => _musicMeter?.LevelDb ?? -90f;

    public event Action<string>? StatusChanged;
    public bool IsRunning => _output != null;
    public bool SpotifyAttached => _spotifyRecorder != null;

    // Santé des flux : Windows invalide la capture quand le casque décroche, même s'il revient avec le même identifiant.
    private const int MinStallMs = 5000, MaxStallMs = 60000;
    private long _lastMicData;
    private volatile bool _micGotData = true;
    private int _stallMs = MinStallMs;

    /// <summary>
    /// False si le micro ou la sortie s'est arrêté tout seul (casque décroché, pilote relancé…) ou si le micro
    /// n'envoie plus rien : il faut alors relancer le moteur, même si les périphériques sont les mêmes.
    /// </summary>
    public bool IsHealthy =>
        _output is { } o && o.PlaybackState != PlaybackState.Stopped &&
        _micRecorder is { } m && m.CaptureState != CaptureState.Stopped &&
        Environment.TickCount64 - Interlocked.Read(ref _lastMicData) < _stallMs;

    /// <summary>Périphérique du câble virtuel (le nom change selon Windows : "CABLE Input", "Haut-parleurs (2- VB-Audio Virtual Cable)"…).</summary>
    public static bool IsCable(string name) =>
        name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase) || name.Contains("CABLE", StringComparison.OrdinalIgnoreCase);

    /// <summary>Le câble stéréo principal (pas la variante 16 canaux).</summary>
    public static bool IsMainCable(string name) =>
        IsCable(name) && !name.Contains("16", StringComparison.OrdinalIgnoreCase);

    public static List<MMDevice> GetDevices(DataFlow flow)
    {
        using var en = new MMDeviceEnumerator();
        return en.EnumerateAudioEndPoints(flow, DeviceState.Active).ToList();
    }

    /// <summary>Micro réellement utilisé / câble réellement utilisé (null si arrêté).</summary>
    public string? MicId { get; private set; }
    public string? OutputId { get; private set; }

    /// <summary>
    /// Micro à utiliser : celui choisi s'il est branché, sinon le micro par défaut de Windows
    /// (jamais le câble virtuel). <paramref name="preferredId"/> vide/null = toujours le défaut de Windows.
    /// </summary>
    public static string? ResolveMic(string? preferredId)
    {
        var mics = GetDevices(DataFlow.Capture).Where(d => !IsCable(d.FriendlyName)).ToList();
        if (!string.IsNullOrEmpty(preferredId) && mics.Any(d => d.ID == preferredId)) return preferredId;
        try
        {
            using var en = new MMDeviceEnumerator();
            var def = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
            if (!IsCable(def.FriendlyName)) return def.ID;
        }
        catch { /* aucun micro par défaut */ }
        return mics.FirstOrDefault()?.ID;
    }

    /// <summary>Câble à utiliser : celui choisi s'il est présent, sinon le câble principal.</summary>
    public static string? ResolveOutput(string? preferredId)
    {
        var cables = GetDevices(DataFlow.Render).Where(d => IsCable(d.FriendlyName)).ToList();
        return (cables.FirstOrDefault(d => d.ID == preferredId)
                ?? cables.FirstOrDefault(d => IsMainCable(d.FriendlyName))
                ?? cables.FirstOrDefault())?.ID;
    }

    public void Start(string? micId, string? outputId)
    {
        Stop();
        // Micro resté muet depuis la dernière relance : on espace les essais pour ne pas hacher la musique.
        _stallMs = _micGotData ? MinStallMs : Math.Min(MaxStallMs, _stallMs * 2);
        using var en = new MMDeviceEnumerator();

        string outResolved = ResolveOutput(outputId)
            ?? throw new InvalidOperationException("câble virtuel VB-Audio introuvable. Est-il installé et activé ?");
        string micResolved = ResolveMic(micId) ?? throw new InvalidOperationException("aucun micro branché");
        MMDevice outDev = en.GetDevice(outResolved);
        MMDevice micDev = en.GetDevice(micResolved);
        MicId = micResolved;
        OutputId = outResolved;

        // Format commun : float, fréquence et canaux de la sortie. Windows convertit les captures (AutoConvertPcm).
        WaveFormat mix;
        using (var ac = outDev.CreateAudioClient()) mix = ac.MixFormat;
        _format = WaveFormat.CreateIeeeFloatWaveFormat(mix.SampleRate, mix.Channels);

        _mixer = new MixingSampleProvider(_format) { ReadFully = true };

        // Micro
        _micBuffer = NewBuffer();
        Denoiser = new NoiseSuppressor(_micBuffer.ToSampleProvider()) { Enabled = _denoise, VoiceThreshold = _voiceThreshold };
        Voice = new VoiceProcessor(Denoiser);
        ApplyVoiceOptions();
        _micGain = new GainSampleProvider(Voice, _micVolume);
        _mixer.AddMixerInput(_micGain);
        _micRecorder = new WasapiRecorderBuilder()
            .WithDevice(micDev)
            .WithSharedMode()
            .WithFormat(_format)
            .WithBufferLength(20)
            .Build();
        HookRecorder(_micRecorder, _micBuffer);
        _micRecorder.DataAvailable += (_, _, _, _) =>
        {
            Interlocked.Exchange(ref _lastMicData, Environment.TickCount64);
            _micGotData = true;
        };

        // Musique (alimentée quand Spotify est attaché)
        _spotifyBuffer = NewBuffer();
        _spotifyComp = new CompensationSampleProvider(_spotifyBuffer.ToSampleProvider()) { Gain = _spotifyCompGain };
        _musicMeter = new LevelMeter(_spotifyComp);
        _musicGain = new GainSampleProvider(_musicMeter, _musicEnabled ? _musicVolume : 0f);
        _mixer.AddMixerInput(_musicGain);

        _output = new WasapiPlayerBuilder().WithDevice(outDev).WithSharedMode().WithEventSync().WithLatency(30).Build();
        _mixTap = new TapSampleProvider(new SoftLimiter(_mixer));
        _output.Init(new SampleToWaveProvider(_mixTap));
        _output.Play();
        _micGotData = false;
        Interlocked.Exchange(ref _lastMicData, Environment.TickCount64);
        _micRecorder.StartRecording();
        if (_monitor) TryStartMonitor();

        Status(Denoiser.Available ? $"Actif → {outDev.FriendlyName}" : "Actif (anti-bruits indisponible)");
        _watchdog = new System.Threading.Timer(_ => _ = WatchSpotifyAsync(), null, 0, 2000);
    }

    private BufferedWaveProvider NewBuffer() => new(_format!, TimeSpan.FromSeconds(1))
    {
        DiscardOnBufferOverflow = true,
        ReadFully = true,
    };

    private static void HookRecorder(WasapiRecorder rec, BufferedWaveProvider buf)
    {
        rec.DataAvailable += (data, flags, devicePos, qpc) =>
        {
            // Évite que la latence dérive : si on accumule trop, on vide.
            if (buf.BufferedDuration > TimeSpan.FromMilliseconds(150)) buf.ClearBuffer();
            buf.AddSamples(data);
        };
    }

    private async Task WatchSpotifyAsync()
    {
        if (_busyAttaching || _output == null) return;
        _busyAttaching = true;
        try
        {
            if (_spotifyRecorder != null && IsAlive(_spotifyPid)) return;

            DetachSpotify();
            int pid = FindSpotifyRootPid();
            if (pid == 0) { Status("Spotify non détecté…"); return; }

            var rec = await new WasapiRecorderBuilder()
                .WithProcessLoopback((uint)pid, ProcessLoopbackMode.IncludeTargetProcessTree)
                .WithFormat(_format!)
                .WithBufferLength(20)
                .BuildAsync();

            lock (_lock)
            {
                if (_output == null) { rec.Dispose(); return; }
                HookRecorder(rec, _spotifyBuffer!);
                rec.StartRecording();
                _spotifyRecorder = rec;
                _spotifyPid = pid;
            }
            Status("Spotify détecté ✔");
        }
        catch (Exception ex)
        {
            Status("Erreur capture Spotify : " + ex.Message);
        }
        finally { _busyAttaching = false; }
    }

    private void DetachSpotify()
    {
        lock (_lock)
        {
            if (_spotifyRecorder == null) return;
            try { _spotifyRecorder.StopRecording(); } catch { }
            try { _spotifyRecorder.Dispose(); } catch { }
            _spotifyRecorder = null;
            _spotifyPid = 0;
            _spotifyBuffer?.ClearBuffer();
        }
    }

    public void SetMusicEnabled(bool on)
    {
        _musicEnabled = on;
        _musicGain?.FadeTo(on ? _musicVolume : 0f);
    }

    public void SetMusicVolume(float v)
    {
        _musicVolume = v;
        if (_musicEnabled) _musicGain?.FadeTo(v);
    }

    public void SetMicVolume(float v)
    {
        _micVolume = v;
        _micGain?.FadeTo(v);
    }

    // ---------- Test du micro : écoute de ce que reçoit Discord dans la sortie audio de Windows ----------

    private TapSampleProvider? _mixTap;
    private CompensationSampleProvider? _spotifyComp;
    private float _spotifyCompGain = 1f;

    /// <summary>Remonte la musique captée quand le vrai Spotify est baissé dans le mélangeur (voir <see cref="SpotifyDucker"/>).</summary>
    public void SetSpotifyCompensation(float gain)
    {
        _spotifyCompGain = gain;
        if (_spotifyComp is { } c) c.Gain = gain;
    }
    private WasapiPlayer? _monitorOut;
    private bool _monitor;

    /// <summary>Écoute en cours : nom du périphérique où l'on entend sa voix (null si coupée).</summary>
    public string? MonitorDevice { get; private set; }

    /// <summary>Erreur du dernier essai d'écoute (null si tout va bien).</summary>
    public string? MonitorError { get; private set; }

    /// <summary>
    /// Active/coupe le test : tu entends le mix qui partirait sur le câble (ta voix traitée + la musique si activée),
    /// et pendant ce temps le câble ne reçoit que du silence (Discord ne t'entend plus)
    /// (même volume, même limiteur). Reste active après un changement de micro.
    /// </summary>
    public void SetMonitor(bool on)
    {
        _monitor = on;
        lock (_lock)
        {
            StopMonitor();
            if (on && _output != null) TryStartMonitor();
        }
    }

    private void TryStartMonitor()
    {
        MonitorError = null;
        try
        {
            using var en = new MMDeviceEnumerator();
            MMDevice dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            if (IsCable(dev.FriendlyName))
                throw new InvalidOperationException("la sortie par défaut de Windows est le câble virtuel");

            var buf = new BufferedWaveProvider(_format!, TimeSpan.FromSeconds(1)) { DiscardOnBufferOverflow = true, ReadFully = true };
            ISampleProvider src = buf.ToSampleProvider();
            int rate;
            using (var ac = dev.CreateAudioClient()) rate = ac.MixFormat.SampleRate;
            if (rate != _format!.SampleRate) src = new WdlResamplingSampleProvider(src, rate);

            var player = new WasapiPlayerBuilder().WithDevice(dev).WithSharedMode().WithEventSync().WithLatency(30).Build();
            player.Init(new SampleToWaveProvider(src));
            player.Play();
            _monitorOut = player;
            MonitorDevice = dev.FriendlyName;
            _mixTap!.Target = buf; // le mix commence à être copié vers le casque
        }
        catch (Exception ex)
        {
            StopMonitor();
            MonitorError = ex.Message;
        }
    }

    private void StopMonitor()
    {
        if (_mixTap != null) _mixTap.Target = null;
        try { _monitorOut?.Stop(); } catch { }
        try { _monitorOut?.Dispose(); } catch { }
        _monitorOut = null;
        MonitorDevice = null;
    }

    public void Stop()
    {
        _watchdog?.Dispose();
        _watchdog = null;
        StopMonitor();
        DetachSpotify();
        lock (_lock)
        {
            // Les try/catch couvrent le cas d'un périphérique qui vient d'être débranché.
            try { _micRecorder?.StopRecording(); } catch { }
            try { _micRecorder?.Dispose(); } catch { }
            _micRecorder = null;
            try { _output?.Stop(); } catch { }
            try { _output?.Dispose(); } catch { }
            _output = null;
            Denoiser?.Dispose(); // après l'arrêt de la sortie : plus aucune lecture en cours
            Denoiser = null;
            _musicMeter = null;
            MicId = OutputId = null;
        }
    }

    public void Dispose() => Stop();

    private void Status(string s) => StatusChanged?.Invoke(s);

    // ---------- Recherche du processus Spotify principal ----------

    private static bool IsAlive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch { return false; }
    }

    private static int FindSpotifyRootPid()
    {
        var procs = Process.GetProcessesByName("Spotify");
        try
        {
            var ids = procs.Select(p => p.Id).ToHashSet();
            foreach (var p in procs)
            {
                int parent = GetParentPid(p);
                if (!ids.Contains(parent)) return p.Id; // racine de l'arbre Spotify
            }
            return procs.FirstOrDefault()?.Id ?? 0;
        }
        finally { foreach (var p in procs) p.Dispose(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_BASIC_INFORMATION
    {
        public IntPtr Reserved1, PebBaseAddress, Reserved2_0, Reserved2_1, UniqueProcessId, InheritedFromUniqueProcessId;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr h, int cls, ref PROCESS_BASIC_INFORMATION pbi, int len, out int ret);

    private static int GetParentPid(Process p)
    {
        try
        {
            var pbi = new PROCESS_BASIC_INFORMATION();
            return NtQueryInformationProcess(p.Handle, 0, ref pbi, Marshal.SizeOf(pbi), out _) == 0
                ? pbi.InheritedFromUniqueProcessId.ToInt32() : 0;
        }
        catch { return 0; }
    }
}

/// <summary>
/// Limiteur doux : transparent sous 0,8, puis compresse progressivement vers 1,0
/// pour que la musique amplifiée (>100 %) ne grésille pas.
/// </summary>
public sealed class SoftLimiter(ISampleProvider source) : ISampleProvider
{
    private const float Knee = 0.8f;
    public WaveFormat WaveFormat => source.WaveFormat;

    public int Read(Span<float> buffer)
    {
        int n = source.Read(buffer);
        for (int i = 0; i < n; i++)
        {
            float x = buffer[i], a = Math.Abs(x);
            if (a > Knee)
            {
                float over = (a - Knee) / (1f - Knee);
                float y = Knee + (1f - Knee) * MathF.Tanh(over);
                buffer[i] = MathF.CopySign(y, x);
            }
        }
        return n;
    }
}

/// <summary>Mesure le niveau RMS (dBFS) du signal qui le traverse, sans le modifier.</summary>
public sealed class LevelMeter(ISampleProvider source) : ISampleProvider
{
    public volatile float LevelDb = -90f;
    public WaveFormat WaveFormat => source.WaveFormat;

    public int Read(Span<float> buffer)
    {
        int n = source.Read(buffer);
        float sum = 0;
        for (int i = 0; i < n; i++) sum += buffer[i] * buffer[i];
        LevelDb = n > 0 ? VoiceProcessor.LinToDb(MathF.Sqrt(sum / n)) : -90f;
        return n;
    }
}

/// <summary>
/// Baisse le vrai Spotify dans tes oreilles pendant le test du micro (volume de ses sessions dans le mélangeur Windows).
/// Le couper ne marche pas : la capture par processus reçoit le son APRÈS ce volume, donc Discord ne l'aurait plus.
/// On le baisse donc de 60 dB (×0,001) et le moteur remonte d'autant ce qu'il capte : Discord ne voit aucune différence.
/// </summary>
public sealed class SpotifyDucker
{
    /// <summary>Volume relatif pendant le test (−60 dB : quasi inaudible).</summary>
    public const float Factor = 0.001f;
    /// <summary>Au-dessous : session déjà baissée (par nous, ou volume gardé par Windows après un redémarrage de Spotify).</summary>
    private const float DuckedMax = 0.0015f;

    private readonly Dictionary<string, float> _ducked = []; // session → volume d'origine

    public bool Active { get; private set; }
    public int DuckedCount => _ducked.Count;
    /// <summary>Volume d'origine (à mémoriser pour le remettre après un arrêt brutal).</summary>
    public float? OriginalVolume => _ducked.Count == 0 ? null : _ducked.Values.Max();

    /// <summary>
    /// Baisse les sessions Spotify pas encore baissées (à rappeler régulièrement : Spotify en recrée).
    /// <paramref name="knownOriginal"/> : volume d'origine connu pour une session qui serait déjà basse. True si quelque chose a changé.
    /// </summary>
    public bool Duck(float? knownOriginal)
    {
        Active = true;
        bool changed = false;
        foreach (var (id, vol) in Sessions())
        {
            if (_ducked.ContainsKey(id) || vol.Mute) continue;
            try
            {
                float v = vol.Volume;
                float orig = v <= DuckedMax ? knownOriginal ?? OriginalVolume ?? 1f : v;
                vol.Volume = orig * Factor;
                _ducked[id] = orig;
                changed = true;
            }
            catch { /* session fermée entre-temps */ }
        }
        return changed;
    }

    /// <summary>Remet le volume d'origine des sessions qu'on a baissées.</summary>
    public void Restore()
    {
        Active = false;
        if (_ducked.Count == 0) return;
        foreach (var (id, vol) in Sessions())
            if (_ducked.TryGetValue(id, out float orig)) try { vol.Volume = orig; } catch { }
        _ducked.Clear();
    }

    /// <summary>
    /// Filet de sécurité (arrêt brutal, Spotify relancé pendant le test) : remet <paramref name="volume"/> aux sessions Spotify
    /// encore baissées. False si Spotify n'a aucune session (à retenter plus tard).
    /// </summary>
    public static bool RestoreLowSessions(float volume)
    {
        bool any = false;
        foreach (var (_, vol) in Sessions())
        {
            any = true;
            try { if (vol.Volume <= DuckedMax) vol.Volume = volume; } catch { }
        }
        return any;
    }

    private static IEnumerable<(string Id, SimpleAudioVolume Vol)> Sessions()
    {
        var pids = Process.GetProcessesByName("Spotify").Select(p => { using (p) return (uint)p.Id; }).ToHashSet();
        if (pids.Count == 0) yield break;
        List<(string, SimpleAudioVolume)> found = [];
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                if (AudioEngine.IsCable(dev.FriendlyName)) continue;
                var sm = dev.AudioSessionManager;
                sm.RefreshSessions();
                for (int i = 0; i < sm.Sessions.Count; i++)
                {
                    var s = sm.Sessions[i];
                    if (pids.Contains(s.GetProcessID))
                        found.Add((dev.ID + "|" + s.GetSessionInstanceIdentifier, s.SimpleAudioVolume));
                }
            }
        }
        catch { /* périphérique débranché pendant l'énumération */ }
        foreach (var f in found) yield return f;
    }
}

/// <summary>
/// Gain de compensation (×1000 quand Spotify est baissé de 60 dB). Un morceau qui dépasserait largement 0 dBFS une fois
/// remonté a forcément été capté avant la baisse (ou après la remise) : il passe tel quel au lieu d'exploser.
/// </summary>
public sealed class CompensationSampleProvider(ISampleProvider source) : ISampleProvider
{
    public volatile float Gain = 1f;
    public WaveFormat WaveFormat => source.WaveFormat;

    public int Read(Span<float> buffer)
    {
        int n = source.Read(buffer);
        float g = Gain;
        if (g == 1f || n == 0) return n;
        float peak = 0;
        for (int i = 0; i < n; i++) peak = Math.Max(peak, Math.Abs(buffer[i]));
        if (peak * g > 4f) return n;
        for (int i = 0; i < n; i++) buffer[i] *= g;
        return n;
    }
}

/// <summary>
/// Écoute de contrôle : copie le mix dans <see cref="Target"/> (vers le casque) et, pendant ce test,
/// envoie du silence au câble — Discord ne t'entend plus. Fondu de 30 ms pour éviter les clics.
/// </summary>
public sealed class TapSampleProvider(ISampleProvider source) : ISampleProvider
{
    public volatile BufferedWaveProvider? Target;
    private float _pass = 1f; // 1 = Discord entend, 0 = silence vers le câble
    public WaveFormat WaveFormat => source.WaveFormat;

    public int Read(Span<float> buffer)
    {
        int n = source.Read(buffer);
        var t = Target;
        if (t != null && n > 0)
        {
            // Évite que la latence dérive entre les deux horloges (câble / casque)
            if (t.BufferedDuration > TimeSpan.FromMilliseconds(120)) t.ClearBuffer();
            t.AddSamples(MemoryMarshal.AsBytes(buffer[..n]));
        }

        float target = t != null ? 0f : 1f;
        if (_pass == target && target == 1f) return n;
        if (_pass == target) { buffer[..n].Clear(); return n; }
        float step = 1f / (WaveFormat.SampleRate * 0.03f);
        int ch = WaveFormat.Channels;
        for (int i = 0; i < n; i += ch)
        {
            _pass = target > _pass ? Math.Min(target, _pass + step) : Math.Max(target, _pass - step);
            for (int c = 0; c < ch && i + c < n; c++) buffer[i + c] *= _pass;
        }
        return n;
    }
}

/// <summary>Gain avec fondu linéaire (~150 ms) pour éviter les clics.</summary>
public sealed class GainSampleProvider(ISampleProvider source, float initial) : ISampleProvider
{
    private volatile float _target = initial;
    private float _current = initial;
    public WaveFormat WaveFormat => source.WaveFormat;

    public void FadeTo(float gain) => _target = gain;

    public int Read(Span<float> buffer)
    {
        int n = source.Read(buffer);
        float step = 1f / (WaveFormat.SampleRate * 0.15f);
        int ch = WaveFormat.Channels;
        for (int i = 0; i < n; i += ch)
        {
            float t = _target;
            if (_current < t) _current = Math.Min(t, _current + step);
            else if (_current > t) _current = Math.Max(t, _current - step);
            for (int c = 0; c < ch && i + c < n; c++) buffer[i + c] *= _current;
        }
        return n;
    }
}
