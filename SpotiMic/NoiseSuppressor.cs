using System.Runtime.InteropServices;
using NAudio.Wave;

namespace SpotiMic;

/// <summary>
/// Suppression des bruits parasites sur la voix uniquement (jamais sur la musique), via RNNoise (Xiph) :
///  - débruitage par réseau de neurones (souffle, ventilo, clavier, bruits de bouche…) ;
///  - "porte vocale" : coupe le micro quand RNNoise juge que ce n'est pas de la parole
///    (mâchage, chips, mug posé…), avec un maintien pour ne pas couper la fin des mots.
/// RNNoise travaille en mono 48 kHz par blocs de 10 ms → 10 ms de latence en plus.
/// </summary>
public sealed class NoiseSuppressor : ISampleProvider, IDisposable
{
    private const int Frame = 480; // 10 ms à 48 kHz

    [DllImport("rnnoise", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr rnnoise_create(IntPtr model);
    [DllImport("rnnoise", CallingConvention = CallingConvention.Cdecl)]
    private static extern void rnnoise_destroy(IntPtr st);
    [DllImport("rnnoise", CallingConvention = CallingConvention.Cdecl)]
    private static extern unsafe float rnnoise_process_frame(IntPtr st, float* output, float* input);

    private readonly ISampleProvider _src;
    private readonly int _ch;
    private readonly bool _supported;
    private IntPtr _state;

    // Réglages (modifiables à chaud)
    public volatile bool Enabled = true;
    /// <summary>0 = débruitage seul ; plus haut = coupe plus franchement ce qui n'est pas de la voix.</summary>
    public volatile float VoiceThreshold = 0.6f;

    /// <summary>Probabilité de voix du dernier bloc (0-1), pour l'UI.</summary>
    public volatile float VoiceProbability;
    /// <summary>True quand la porte vocale laisse passer (pour l'UI).</summary>
    public volatile bool VoiceGateOpen;

    private readonly float[] _in = new float[Frame], _out = new float[Frame];
    private int _inCount;
    private readonly Queue<float> _outQ = new();
    private float[] _tmp = [];

    // Porte vocale : maintien 300 ms, ouverture 5 ms, fermeture 60 ms (calculés par bloc de 10 ms)
    private const int HoldFrames = 30;
    private const int Lookahead = 3; // 30 ms d'anticipation
    /// <summary>Retard ajouté à la voix (en échantillons par canal) : 1 bloc de mise en tampon + l'anticipation = 40 ms.</summary>
    public const int LatencySamples = Frame * (1 + Lookahead);
    private int _hold;
    private float _vGain;
    private readonly Queue<(float[] frame, bool voiced)> _pending = new();
    private readonly Stack<float[]> _pool = new();

    public NoiseSuppressor(ISampleProvider source)
    {
        _src = source;
        _ch = source.WaveFormat.Channels;
        _supported = source.WaveFormat.SampleRate == 48000;
        if (_supported)
        {
            try { _state = rnnoise_create(IntPtr.Zero); }
            catch (Exception) { _state = IntPtr.Zero; }
        }
        // 1 bloc d'avance (→ toujours de quoi répondre) + les blocs retenus pour l'anticipation
        for (int i = 0; i < LatencySamples; i++) _outQ.Enqueue(0f);
    }

    /// <summary>False si la DLL n'a pas pu être chargée ou si la fréquence n'est pas 48 kHz.</summary>
    public bool Available => _state != IntPtr.Zero;

    public WaveFormat WaveFormat => _src.WaveFormat;

    public unsafe int Read(Span<float> buffer)
    {
        int n = _src.Read(buffer);
        if (_state == IntPtr.Zero) return n;
        int frames = n / _ch;
        bool on = Enabled;
        float thr = VoiceThreshold;

        if (_tmp.Length < frames) _tmp = new float[frames];

        // Mono → RNNoise (échelle 16 bits attendue)
        for (int f = 0; f < frames; f++)
        {
            float s = 0;
            for (int c = 0; c < _ch; c++) s += buffer[f * _ch + c];
            _in[_inCount++] = s / _ch * 32768f;
            if (_inCount == Frame)
            {
                _inCount = 0;
                float vad;
                fixed (float* pi = _in, po = _out) vad = rnnoise_process_frame(_state, po, pi);
                VoiceProbability = vad;
                float per = Periodicity(_out);
                Periodic = per;
                var frame = _pool.Count > 0 ? _pool.Pop() : new float[Frame];
                Array.Copy(_out, frame, Frame);
                // 2 blocs périodiques d'affilée (≥ 20 ms) : une voyelle dure bien plus, un craquement non
                bool periodic = per >= PeriodicThreshold && _prevPeriodic;
                _prevPeriodic = per >= PeriodicThreshold;
                _pending.Enqueue((frame, vad >= thr && periodic));
                if (_pending.Count > Lookahead) EmitOldest(thr);
            }
        }

        // Sortie (mono dupliquée sur tous les canaux) ; si désactivé on garde la latence mais on rend l'original
        for (int f = 0; f < frames; f++)
        {
            float v = _outQ.Count > 0 ? _outQ.Dequeue() : 0f;
            _tmp[f] = v;
        }
        if (on)
        {
            for (int f = 0; f < frames; f++)
                for (int c = 0; c < _ch; c++) buffer[f * _ch + c] = _tmp[f];
        }
        return n;
    }

    /// <summary>
    /// Sort le plus vieux bloc en attente. Un bloc compte comme "voix" si RNNoise y croit ET si le son est
    /// périodique (vibration des cordes vocales) : le mâchage, les clics et le craquement ne le sont pas.
    /// La porte regarde aussi les blocs suivants (anticipation de 30 ms) pour s'ouvrir juste avant le début
    /// d'un mot, et reste ouverte 300 ms après la dernière voyelle (consonnes, fins de mots).
    /// </summary>
    private void EmitOldest(float thr)
    {
        var (frame, voiced) = _pending.Dequeue();
        bool voice = voiced;
        foreach (var (_, v) in _pending) if (v) { voice = true; break; }
        if (voice) _hold = HoldFrames; else if (_hold > 0) _hold--;

        float target = thr <= 0 || voice || _hold > 0 ? 1f : 0f;
        float start = _vGain;
        float end = target > start ? 1f /* ouverture en 1 bloc */ : Math.Max(target, start - 1f / 6f /* ~60 ms */);
        _vGain = end;
        VoiceGateOpen = end > 0.5f;

        for (int i = 0; i < Frame; i++)
        {
            float g = start + (end - start) * i / Frame;
            _outQ.Enqueue(frame[i] / 32768f * g);
        }
        _pool.Push(frame);
    }

    // ---------- Détecteur de périodicité (voix voisée) ----------
    // Signal débruité décimé à 12 kHz ; autocorrélation normalisée sur 20 ms pour des hauteurs 80-400 Hz.
    private const int Dec = 4, Win = 240, MinLag = 30, MaxLag = 150, Hist = Win + MaxLag;
    private const float PeriodicThreshold = 0.45f;
    private readonly float[] _hist = new float[Hist];
    private bool _prevPeriodic;

    /// <summary>Périodicité du dernier bloc (0-1).</summary>
    public volatile float Periodic;

    private float Periodicity(float[] frame)
    {
        int add = Frame / Dec;
        Array.Copy(_hist, add, _hist, 0, Hist - add);
        double energy = 0;
        for (int i = 0; i < add; i++)
        {
            float s = 0;
            for (int k = 0; k < Dec; k++) s += frame[i * Dec + k];
            s /= Dec * 32768f;
            _hist[Hist - add + i] = s;
            energy += s * s;
        }
        if (energy / add < 1e-7) return 0f; // < -70 dBFS : silence

        // Fenêtre = les Win derniers échantillons ; on la compare à elle-même décalée de "lag"
        int w0 = Hist - Win;
        double e0 = 0;
        for (int i = 0; i < Win; i++) e0 += _hist[w0 + i] * _hist[w0 + i];
        float best = 0;
        for (int lag = MinLag; lag <= MaxLag; lag++)
        {
            double xy = 0, e1 = 0;
            for (int i = 0; i < Win; i++)
            {
                float a = _hist[w0 + i], b = _hist[w0 + i - lag];
                xy += a * b; e1 += b * b;
            }
            float r = (float)(xy / Math.Sqrt(e0 * e1 + 1e-12));
            if (r > best) best = r;
        }
        return best;
    }

    public void Dispose()
    {
        if (_state != IntPtr.Zero) { rnnoise_destroy(_state); _state = IntPtr.Zero; }
    }
}
