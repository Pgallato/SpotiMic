using NAudio.Wave;

namespace SpotiMic;

/// <summary>
/// Traitement de la voix uniquement (avant mélange avec la musique) :
///  - porte de bruit : coupe le micro quand tu ne parles pas (clavier, souffle, ventilo) ;
///  - gain automatique : remonte et stabilise ta voix vers un niveau cible.
/// </summary>
public sealed class VoiceProcessor : ISampleProvider
{
    private readonly ISampleProvider _src;
    private readonly int _ch;

    // Réglages (modifiables à chaud depuis l'UI)
    public volatile bool AgcEnabled = true;
    public volatile bool GateEnabled = true;
    private volatile float _gateThreshold = DbToLin(-45);
    public float GateThresholdDb { set => _gateThreshold = DbToLin(value); }

    // Mesures exposées à l'UI
    public volatile float LevelDb = -90;
    public volatile bool GateOpen;
    public volatile float AgcGainDb;

    private const float TargetRms = 0.125f;      // ≈ -18 dBFS
    private const float MaxAgcGain = 7.94f;      // +18 dB
    private const float MinAgcGain = 0.5f;       // -6 dB

    private readonly float _envAtt, _envRel, _gateOpenK, _gateCloseK, _rmsK, _agcDownK, _agcUpK;
    private readonly int _holdFrames;
    private float _env, _gateGain = 1f, _rms = TargetRms * TargetRms, _agcGain = 1f;
    private int _hold;

    public VoiceProcessor(ISampleProvider source)
    {
        _src = source;
        _ch = source.WaveFormat.Channels;
        float sr = source.WaveFormat.SampleRate;
        static float K(float seconds, float sr) => 1f - MathF.Exp(-1f / (seconds * sr));
        _envAtt = K(0.005f, sr);
        _envRel = K(0.15f, sr);
        _gateOpenK = K(0.003f, sr);
        _gateCloseK = K(0.08f, sr);
        _rmsK = K(0.3f, sr);
        _agcDownK = K(0.08f, sr);
        _agcUpK = K(1.5f, sr);
        _holdFrames = (int)(0.25f * sr);
    }

    public WaveFormat WaveFormat => _src.WaveFormat;

    public int Read(Span<float> buffer)
    {
        int n = _src.Read(buffer);
        bool gateOn = GateEnabled, agcOn = AgcEnabled;
        float thr = _gateThreshold;

        for (int i = 0; i + _ch <= n; i += _ch)
        {
            float peak = 0, sq = 0;
            for (int c = 0; c < _ch; c++)
            {
                float a = MathF.Abs(buffer[i + c]);
                if (a > peak) peak = a;
                sq += buffer[i + c] * buffer[i + c];
            }
            sq /= _ch;

            _env += (peak - _env) * (peak > _env ? _envAtt : _envRel);

            // Porte de bruit avec maintien (évite de couper la fin des mots)
            bool open;
            if (_env > thr) { open = true; _hold = _holdFrames; }
            else if (_hold > 0) { open = true; _hold--; }
            else open = false;
            float gateTarget = !gateOn || open ? 1f : 0f;
            _gateGain += (gateTarget - _gateGain) * (gateTarget > _gateGain ? _gateOpenK : _gateCloseK);

            // Gain automatique : n'apprend que quand tu parles
            if (agcOn && open)
            {
                _rms += (sq - _rms) * _rmsK;
                float desired = Math.Clamp(TargetRms / MathF.Sqrt(_rms + 1e-9f), MinAgcGain, MaxAgcGain);
                // Anti-saturation : si un pic dépasserait 0,9, on baisse tout de suite
                if (peak * desired > 0.9f) desired = 0.9f / MathF.Max(peak, 1e-6f);
                _agcGain += (desired - _agcGain) * (desired < _agcGain ? _agcDownK : _agcUpK);
            }
            else if (!agcOn) _agcGain += (1f - _agcGain) * _agcDownK;

            // Attaque instantanée : un son fort soudain ne doit jamais saturer
            if (agcOn && peak * _agcGain > 0.9f) _agcGain = 0.9f / peak;

            float g = _gateGain * _agcGain;
            for (int c = 0; c < _ch; c++) buffer[i + c] *= g;
        }

        LevelDb = LinToDb(_env);
        GateOpen = !gateOn || _gateGain > 0.5f;
        AgcGainDb = LinToDb(_agcGain);
        return n;
    }

    public static float DbToLin(float db) => MathF.Pow(10, db / 20f);
    public static float LinToDb(float lin) => 20f * MathF.Log10(MathF.Max(lin, 1e-5f));
}
