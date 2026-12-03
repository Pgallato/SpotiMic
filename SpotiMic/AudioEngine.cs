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

        // Musique (alimentée quand Spotify est attaché)
        _spotifyBuffer = NewBuffer();
        _musicMeter = new LevelMeter(_spotifyBuffer.ToSampleProvider());
        _musicGain = new GainSampleProvider(_musicMeter, _musicEnabled ? _musicVolume : 0f);
        _mixer.AddMixerInput(_musicGain);

        _output = new WasapiPlayerBuilder().WithDevice(outDev).WithSharedMode().WithEventSync().WithLatency(30).Build();
        _output.Init(new SampleToWaveProvider(new SoftLimiter(_mixer)));
        _output.Play();
        _micRecorder.StartRecording();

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

    public void Stop()
    {
        _watchdog?.Dispose();
        _watchdog = null;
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
