using NAudio.CoreAudioApi;
using NAudio.Wave;
using SpotiMic;

int fails = 0;
void Check(string name, bool ok, string detail) { Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {name} : {detail}"); if (!ok) fails++; }
static float Db(float lin) => 20f * MathF.Log10(MathF.Max(lin, 1e-6f));

const int SR = 48000, CH = 2;
var fmt = WaveFormat.CreateIeeeFloatWaveFormat(SR, CH);

if (args.Length == 0 || args[0] == "offline")
{
    // Scénario : 2 s bruit faible (-55 dB) -> 4 s "voix" à -35 dB RMS -> 1 s très fort (crête 0,95)
    var rnd = new Random(1);
    int total = SR * 7;
    var sig = new float[total * CH];
    for (int f = 0; f < total; f++)
    {
        float t = f / (float)SR, v;
        if (t < 2) v = (float)(rnd.NextDouble() * 2 - 1) * Db2(-55) * 1.73f;
        else if (t < 6) v = MathF.Sin(2 * MathF.PI * 200 * t) * Db2(-35) * 1.414f * (0.7f + 0.3f * MathF.Sin(2 * MathF.PI * 3 * t));
        else v = MathF.Sin(2 * MathF.PI * 300 * t) * 0.95f;
        for (int c = 0; c < CH; c++) sig[f * CH + c] = v;
    }
    static float Db2(float db) => MathF.Pow(10, db / 20);

    float[] Run(bool agc, bool gate)
    {
        var vp = new VoiceProcessor(new ArraySource(sig, fmt)) { AgcEnabled = agc, GateEnabled = gate };
        vp.GateThresholdDb = -45;
        var outp = new float[sig.Length];
        int pos = 0, n;
        while ((n = vp.Read(outp.AsSpan(pos, Math.Min(960, outp.Length - pos)))) > 0) pos += n;
        return outp;
    }
    float Rms(float[] a, double t0, double t1)
    {
        int i0 = (int)(t0 * SR) * CH, i1 = (int)(t1 * SR) * CH; double s = 0;
        for (int i = i0; i < i1; i++) s += a[i] * a[i];
        return (float)Math.Sqrt(s / (i1 - i0));
    }
    float Peak(float[] a, double t0, double t1)
    {
        int i0 = (int)(t0 * SR) * CH, i1 = (int)(t1 * SR) * CH; float p = 0;
        for (int i = i0; i < i1; i++) p = Math.Max(p, Math.Abs(a[i]));
        return p;
    }

    var o = Run(true, true);
    Check("Porte : bruit -55 dB coupé", Db(Rms(o, 0.5, 2)) < -80, $"{Db(Rms(o, 0.5, 2)):F1} dB en sortie (entrée {Db(Rms(sig, 0.5, 2)):F1} dB)");
    Check("Gain auto : voix -35 dB remontée", Db(Rms(o, 5, 6)) is > -23 and < -15, $"{Db(Rms(o, 5, 6)):F1} dB en sortie (entrée {Db(Rms(sig, 5, 6)):F1} dB, cible -18)");
    Check("Pas de saturation sur son fort", Peak(o, 6, 7) <= 1.0f, $"crête {Peak(o, 6, 7):F3}");
    Check("Pas de saturation au début du son fort", Peak(o, 6, 6.05) <= 1.0f, $"crête {Peak(o, 6, 6.05):F3} sur les 50 premières ms");
    var b = Run(false, false);
    float maxDiff = 0; for (int i = 0; i < sig.Length; i++) maxDiff = Math.Max(maxDiff, Math.Abs(b[i] - sig[i]));
    Check("Tout désactivé = signal intact", maxDiff < 1e-4f, $"écart max {maxDiff:E1}");
    var g = Run(false, true);
    Check("Porte seule laisse passer la voix", Math.Abs(Db(Rms(g, 3, 6)) - Db(Rms(sig, 3, 6))) < 0.5, $"{Db(Rms(g, 3, 6)):F1} dB vs {Db(Rms(sig, 3, 6)):F1} dB");
}
if (args.Length == 0 || args[0] == "offline" || args[0] == "denoise")
{
    // Scénario (mono 48 kHz, dupliqué en stéréo) :
    //  0-2 s : souffle -50 dB + "mâchage" (rafales de craquements)   → doit être coupé
    //  2-2+L : voix (Windows TTS) + souffle                          → doit passer
    //  ensuite 2 s : mâchage seul                                     → doit être coupé
    var wav = new WaveFileReader(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "voice.wav"));
    var pcm = new byte[wav.Length]; wav.ReadExactly(pcm);
    var speech = new float[pcm.Length / 2];
    for (int i = 0; i < speech.Length; i++) speech[i] = BitConverter.ToInt16(pcm, i * 2) / 32768f;
    float sRms = (float)Math.Sqrt(speech.Select(x => (double)x * x).Average());
    float lvl = MathF.Pow(10, (args.Length > 1 && float.TryParse(args[1], out var L) ? L : -20f) / 20f);
    for (int i = 0; i < speech.Length; i++) speech[i] *= lvl / sRms; // voix à -20 dB RMS par défaut

    var rnd = new Random(7);
    // 2 s de souffle seul au début : le temps que RNNoise s'adapte (comme au lancement de l'app)
    int warm = 2 * SR, pre = 4 * SR, post = 2 * SR, len = pre + speech.Length + post;
    var mono = new float[len];
    var chew = new bool[len];
    float hiss = MathF.Pow(10, -50 / 20f) * 1.73f;
    for (int i = 0; i < len; i++)
    {
        mono[i] = (float)(rnd.NextDouble() * 2 - 1) * hiss;
        if (i >= pre && i < pre + speech.Length) mono[i] += speech[i - pre];
    }
    // Mâchage : rafales de 60 ms de craquements, ~3 par seconde, à -22 dB
    foreach (int start in new[] { warm, pre + speech.Length })
        for (int t = start + 2000; t < start + 2 * SR - 4000; t += SR / 3)
            for (int k = 0; k < SR * 6 / 100; k++)
            {
                float env = MathF.Sin(MathF.PI * k / (SR * 0.06f));
                float crack = rnd.NextDouble() < 0.08 ? (float)(rnd.NextDouble() * 2 - 1) * 0.5f : (float)(rnd.NextDouble() * 2 - 1) * 0.06f;
                mono[t + k] += crack * env;
                chew[t + k] = true;
            }

    var st = new float[len * CH];
    for (int i = 0; i < len; i++) for (int c = 0; c < CH; c++) st[i * CH + c] = mono[i];

    (float[] o, double ms) RunDen(bool on, float thr, int block)
    {
        using var ns = new NoiseSuppressor(new ArraySource(st, fmt)) { Enabled = on, VoiceThreshold = thr };
        if (!ns.Available) throw new Exception("RNNoise indisponible");
        var outp = new float[st.Length];
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int pos = 0, n;
        while (pos < outp.Length && (n = ns.Read(outp.AsSpan(pos, Math.Min(block, outp.Length - pos)))) > 0) pos += n;
        return (outp, sw.Elapsed.TotalMilliseconds);
    }
    float RmsM(float[] a, int s0, int s1, int delay = 0)
    {
        double s = 0; int cnt = 0;
        for (int i = s0; i < s1; i++) { int j = (i + delay) * CH; if (j < a.Length) { s += a[j] * a[j]; cnt++; } }
        return (float)Math.Sqrt(s / Math.Max(1, cnt));
    }
    const int D = NoiseSuppressor.LatencySamples;

    var (den, ms) = RunDen(true, 0.6f, 960);
    var (thr0, _) = RunDen(true, 0f, 960);
    {
        using var ns = new NoiseSuppressor(new ArraySource(st, fmt));
        var buf = new float[960]; var vads = new List<float>(); var pers = new List<float>();
        for (int i = 0; i < len / 480; i++) { ns.Read(buf); vads.Add(ns.VoiceProbability); pers.Add(ns.Periodic); }
        string Seg(int s0, int s1)
        {
            var v = vads.Skip(s0 / 480).Take((s1 - s0) / 480).ToList(); var p = pers.Skip(s0 / 480).Take((s1 - s0) / 480).ToList();
            return $"VAD moy {v.Average():F2} (>0,6 : {v.Count(x => x >= 0.6f)}/{v.Count}) · périodicité moy {p.Average():F2} max {p.Max():F2} (>0,45 : {p.Count(x => x >= 0.45f)})";
        }
        Console.WriteLine($"     VAD souffle seul : {Seg(SR / 2, warm)}");
        Console.WriteLine($"     VAD mâchage 1    : {Seg(warm, pre)}");
        Console.WriteLine($"     VAD voix         : {Seg(pre, pre + speech.Length)}");
        Console.WriteLine($"     VAD mâchage 2    : {Seg(pre + speech.Length, len)}");
    }
    float chewIn = RmsM(st, warm, pre), chewOut = RmsM(den, warm, pre, D);
    for (int t = warm; t < pre; t += SR / 3)
        Console.WriteLine($"     mâchage {t / (double)SR:F2}s : {Db(RmsM(st, t, t + SR / 3)):F1} → {Db(RmsM(den, t, t + SR / 3, D)):F1} dB");
    Check("Anti-bruits : mâchage seul coupé", Db(chewOut) < Db(chewIn) - 20, $"{Db(chewIn):F1} dB → {Db(chewOut):F1} dB");
    float chew2In = RmsM(st, pre + speech.Length + 2400, len - D), chew2Out = RmsM(den, pre + speech.Length + 2400, len - D, D);
    Check("Anti-bruits : mâchage après la voix coupé", Db(chew2Out) < Db(chew2In) - 20, $"{Db(chew2In):F1} dB → {Db(chew2Out):F1} dB");
    float spIn = RmsM(st, pre, pre + speech.Length), spOut = RmsM(den, pre, pre + speech.Length, D);
    Check("Anti-bruits : la voix passe", Db(spOut) > Db(spIn) - 4, $"{Db(spIn):F1} dB → {Db(spOut):F1} dB");
    // Mots coupés par la porte vocale : on compare à RNNoise seul (sévérité 0), bloc de 100 ms par bloc
    int blocks = 0, kept = 0, rnnSoft = 0;
    for (int b = pre; b + 4800 <= pre + speech.Length; b += 4800)
    {
        float ref_ = RmsM(st, b, b + 4800);
        if (Db(ref_) < -35) continue; // pause entre les mots
        blocks++;
        float plain = RmsM(thr0, b, b + 4800, D), gated = RmsM(den, b, b + 4800, D);
        if (Db(plain) < Db(ref_) - 10) rnnSoft++;
        if (Db(gated) > Db(plain) - 3) kept++;
        else Console.WriteLine($"     bloc coupé par la porte à {(b - pre) / (double)SR:F1} s : {Db(plain):F1} → {Db(gated):F1} dB");
    }
    Check("Porte vocale : aucun mot coupé", kept == blocks, $"{kept}/{blocks} blocs de 100 ms de parole intacts ({rnnSoft} adoucis par RNNoise lui-même)");
    Check("Sévérité 0 % : débruitage seul, souffle réduit", Db(RmsM(thr0, pre + speech.Length + 24000, len - D, D)) < Db(RmsM(st, pre + speech.Length + 24000, len - D)),
        $"{Db(RmsM(st, pre + speech.Length + 24000, len - D)):F1} dB → {Db(RmsM(thr0, pre + speech.Length + 24000, len - D, D)):F1} dB");

    var (off, _) = RunDen(false, 0.6f, 960);
    float md = 0; for (int i = 0; i < st.Length; i++) md = Math.Max(md, Math.Abs(off[i] - st[i]));
    Check("Anti-bruits désactivé = signal intact", md < 1e-6f, $"écart max {md:E1}");

    var (odd, _) = RunDen(true, 0.6f, 734); // blocs irréguliers (WASAPI)
    float md2 = 0; for (int i = 0; i < st.Length; i++) md2 = Math.Max(md2, Math.Abs(odd[i] - den[i]));
    Check("Blocs irréguliers = même résultat", md2 < 1e-5f, $"écart max {md2:E1}");

    double audioMs = len * 1000.0 / SR;
    Check("Assez rapide pour le temps réel", ms < audioMs * 0.25, $"{ms:F0} ms de calcul pour {audioMs:F0} ms d'audio ({ms / audioMs * 100:F1} % d'un cœur)");

    if (args.Length > 1 && args[1] == "save")
    {
        void Save(string name, float[] a) { using var w = new WaveFileWriter(name, fmt); w.WriteSamples(a, 0, a.Length); }
        Save("den_in.wav", st); Save("den_out.wav", den);
    }
}
if (args.Length == 0 || args[0] is "offline" or "policy")
{
    // Scénarios du choix automatique du micro (casque = BlackShark, pc = micro intégré)
    const string casque = "casque", pc = "pc", autre = "autre";
    var avec = new HashSet<string> { casque, pc };
    var sans = new HashSet<string> { pc };
    var dec = MicPolicy.Decide;

    var d1 = dec(avec, casque, pc, pc, null, true);
    Check("Démarrage, casque branché → casque", d1.Mic == casque && !d1.Reconnected, $"{d1.Mic}");
    var d2 = dec(sans, casque, pc, casque, null, true);
    Check("Démarrage, casque débranché → micro de Windows", d2.Mic == pc, $"{d2.Mic}");
    var d3 = dec(sans, casque, pc, casque, casque, false);
    Check("Casque débranché en cours de route → micro de Windows", d3.Mic == pc && !d3.Reconnected, $"{d3.Mic}");
    var d4 = dec(avec, casque, pc, pc, d3.Target, false);
    Check("Casque rebranché → retour au casque + notification", d4.Mic == casque && d4.Reconnected, $"{d4.Mic}, notif {d4.Reconnected}");
    var d5 = dec(avec, casque, pc, pc, d4.Target, false);
    Check("Choix manuel du micro PC (casque branché) → respecté", d5.Mic == pc && !d5.Reconnected, $"{d5.Mic}");
    var d6 = dec(new HashSet<string> { pc, autre }, "", autre, pc, pc, false);
    Check("Par défaut = Windows, Windows change de micro → on suit", d6.Mic == autre && d6.Reconnected, $"{d6.Mic}");
    var d7 = dec(new HashSet<string>(), casque, null, casque, casque, false);
    Check("Aucun micro branché → aucun (pas de plantage)", d7.Mic == null, $"{d7.Mic ?? "null"}");
    var d8 = dec(avec, casque, pc, casque, casque, false);
    Check("Rien ne change → rien ne bouge", d8.Mic == casque && !d8.Reconnected, $"{d8.Mic}");

    // Casque = seul micro : il décroche (capture morte) puis revient avec le même identifiant
    var seul = new HashSet<string> { casque };
    var off = dec(new HashSet<string>(), casque, null, casque, casque, false);
    Check("Seul micro décroché → on attend son retour", !MicPolicy.NeedsRestart(off.Mic, "cable", casque, "cable", false), $"{off.Mic ?? "null"}");
    var back = dec(seul, casque, casque, off.Mic, off.Target, false);
    Check("Seul micro de retour, même identifiant → moteur relancé", MicPolicy.NeedsRestart(back.Mic, "cable", casque, "cable", false), $"{back.Mic}");
    Check("Décrochage trop bref pour être vu → moteur relancé", MicPolicy.NeedsRestart(d8.Mic, "cable", casque, "cable", false), $"{d8.Mic}");
    Check("Tout va bien → pas de relance", !MicPolicy.NeedsRestart(d8.Mic, "cable", casque, "cable", true), $"{d8.Mic}");
}
if (args.Length == 0 || args[0] is "offline" or "monitor")
{
    // Test du micro : le casque reçoit le mix, le câble (Discord) du silence ; tout revient à l'arrêt
    var wf = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
    var tone = new float[48000 * 2];
    for (int i = 0; i < tone.Length; i++) tone[i] = 0.5f * MathF.Sin(i * 0.05f);
    var tap = new SpotiMic.TapSampleProvider(new ArraySource(tone, wf));
    var head = new BufferedWaveProvider(wf) { DiscardOnBufferOverflow = true };
    float Peak(Span<float> s) { float p = 0; foreach (var x in s) p = Math.Max(p, Math.Abs(x)); return p; }
    var blk = new float[960]; // 10 ms
    tap.Read(blk);
    Check("Test micro : hors test, Discord entend", Peak(blk) > 0.4f, $"crête {Peak(blk):F2}");
    tap.Target = head;
    for (int k = 0; k < 5; k++) tap.Read(blk); // fondu de 30 ms
    Check("Test micro : pendant le test, Discord ne reçoit que du silence", Peak(blk) == 0f, $"crête {Peak(blk):F3}");
    var got = new float[960];
    int nb = head.ToSampleProvider().Read(got);
    Check("Test micro : pendant le test, le casque reçoit le son", nb > 0 && Peak(got) > 0.4f, $"crête {Peak(got):F2}");
    tap.Target = null;
    for (int k = 0; k < 5; k++) tap.Read(blk);
    Check("Test micro : après le test, Discord entend de nouveau", Peak(blk) > 0.4f, $"crête {Peak(blk):F2}");
}
if (args.Length == 0 || args[0] is "offline" or "hotkey")
{
    // Raccourci : texte stocké ↔ touches, et combinaisons refusées
    bool p1 = Hotkey.TryParse("Ctrl+Alt+M", out uint m1, out uint v1);
    Check("Raccourci : Ctrl+Alt+M lu", p1 && m1 == (Hotkey.ModControl | Hotkey.ModAlt) && v1 == (uint)Keys.M, $"mods {m1}, vk {v1}");
    Check("Raccourci : vide = aucun", !Hotkey.TryParse("", out _, out _), "");
    Check("Raccourci : modificateurs seuls refusés", !Hotkey.TryParse("Ctrl+Alt", out _, out _), "");
    Check("Raccourci : deux touches refusées", !Hotkey.TryParse("Ctrl+A+B", out _, out _), "");
    string f = Hotkey.Format(Keys.F9, Keys.Control | Keys.Shift);
    Check("Raccourci : capture → texte relu à l'identique", f == "Ctrl+Shift+F9" && Hotkey.TryParse(f, out _, out uint v2) && v2 == (uint)Keys.F9, f);
    Check("Raccourci : chiffre affiché proprement", string.Join(" ", Hotkey.DisplayParts("Ctrl+Shift+D5")) == "Ctrl Maj 5",
          string.Join(" ", Hotkey.DisplayParts("Ctrl+Shift+D5")));
    Check("Raccourci : lettre seule refusée", Hotkey.Problem(Keys.M, Keys.None) != null, Hotkey.Problem(Keys.M, Keys.None) ?? "");
    Check("Raccourci : Maj+lettre refusé", Hotkey.Problem(Keys.M, Keys.Shift) != null, Hotkey.Problem(Keys.M, Keys.Shift) ?? "");
    Check("Raccourci : F9 seul accepté", Hotkey.Problem(Keys.F9, Keys.None) == null, "");
    Check("Raccourci : Alt+F4 refusé", Hotkey.Problem(Keys.F4, Keys.Alt) != null, "");
    Check("Raccourci : Ctrl+Alt+M accepté", Hotkey.Problem(Keys.M, Keys.Control | Keys.Alt) == null, "");
}
if (args.Length > 0 && args[0] == "startup")
{
    // Inscription au démarrage avec un nom de test (supprimé à la fin), jamais l'entrée réelle « SpotiMic »
    const string name = "SpotiMic_Test";
    string exe = @"C:\Chemin\Avec Espaces\SpotiMic.exe";
    try
    {
        StartupManager.Set(name, exe, false);
        Check("Démarrage : désactivé au départ", !StartupManager.IsEnabled(name, exe), "");
        StartupManager.Set(name, exe, true);
        using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
            Check("Démarrage : commande inscrite (guillemets + --background)",
                  k?.GetValue(name) as string == $"\"{exe}\" --background", $"{k?.GetValue(name)}");
        Check("Démarrage : détecté comme activé", StartupManager.IsEnabled(name, exe), "");
        StartupManager.Repair(name, @"C:\Ailleurs\SpotiMic.exe");
        Check("Démarrage : suit l'exe s'il est déplacé", StartupManager.IsEnabled(name, @"C:\Ailleurs\SpotiMic.exe"), "");
        StartupManager.Set(name, exe, false);
        Check("Démarrage : désactivé → entrée supprimée", !StartupManager.IsEnabled(name, exe), "");
    }
    finally { StartupManager.Set(name, exe, false); }
}
if (args.Length == 0 || args[0] is "offline" or "source")
{
    // Choix du processus à capter
    var tree = new ProcessTree([
        (4, 0, "System"), (10, 4, "explorer"),
        (100, 10, "Spotify"), (101, 100, "Spotify"), (102, 100, "Spotify"),
        (200, 10, "vlc"), (300, 10, "vlc"),
        (400, 10, "ms-teams"), (401, 400, "msedgewebview2"), (402, 401, "msedgewebview2"),
        (500, 501, "boucle"), (501, 500, "boucle"),
    ]);
    uint[] none = [];
    Check("Source : racine de l'arbre", tree.PickRoot("spotify", 0, () => throw new Exception("inutile")) == 100, "sans lire les sessions audio");
    Check("Source : application fermée", tree.PickRoot("chrome", 100, () => none) == 0, "");
    Check("Source : 2 exemplaires, celui qui joue", tree.PickRoot("vlc", 200, () => [101, 300]) == 300, "");
    Check("Source : 2 exemplaires qui jouent, on garde l'actuel", tree.PickRoot("vlc", 300, () => [200, 300]) == 300, "");
    Check("Source : 2 exemplaires en pause, on garde l'actuel", tree.PickRoot("vlc", 300, () => none) == 300, "");
    Check("Source : WebView2 compte pour son hôte", tree.AppOf(402) == (400u, "ms-teams") && tree.Belongs(402, "ms-teams"), "");
    Check("Source : boucle de parents sans blocage", !tree.Belongs(500, "Spotify") && tree.AppOf(999) == null, "");
}

if (args.Length == 0 || args[0] is "offline" or "denoise" or "policy" or "startup" or "source") { }
else if (args[0] == "apps")
{
    // Applications proposées comme source ; avec un nom : capte cette application 5 s (rien n'est envoyé sur le câble)
    foreach (var a in SourceApps.List(ProcessTree.Snapshot())) Console.WriteLine($"{a.Id} | {a.Label} | {(a.Playing ? "joue" : "en pause")}");
    if (args.Length > 1)
    {
        using var eng = new AudioEngine();
        eng.StatusChanged += st => Console.WriteLine("  " + st);
        eng.SetMicVolume(0); eng.SetMusicEnabled(false);
        eng.Start(null, null);
        foreach (string app in args.Skip(1))
        {
            eng.SetSource(app, app);
            float max = -90;
            for (int t = 0; t < 50; t++) { Thread.Sleep(100); if (t > 10) max = Math.Max(max, eng.MusicLevelDb); }
            Console.WriteLine($"{app} : capté {eng.SourceAttached}, niveau max {max:F1} dB");
        }
    }
}
else if (args[0] == "resolve")
{
    // Quel micro / câble l'app choisirait pour un choix donné (args[1] = id du micro, vide = défaut Windows)
    string? want = args.Length > 1 ? args[1] : "";
    using var en = new MMDeviceEnumerator();
    string Name(string? id) => id == null ? "(aucun)" : en.GetDevice(id).FriendlyName;
    Console.WriteLine($"Choix « {want} » → micro {Name(AudioEngine.ResolveMic(want))}");
    Console.WriteLine($"Câble → {Name(AudioEngine.ResolveOutput(null))}");
}
else if (args[0] == "health")
{
    // Vrai matériel, en silence (micro et musique à 0) : capture vivante, puis arrêtée comme par un décrochage, puis relancée
    using var eng = new AudioEngine();
    eng.SetMicVolume(0); eng.SetMusicEnabled(false);
    bool Steady(int ms) { for (int t = 0; t < ms; t += 100) { if (!eng.IsHealthy) return false; Thread.Sleep(100); } return true; }
    Check("Santé : moteur arrêté = pas en bonne santé", !eng.IsHealthy, "");
    eng.Start(null, null);
    Check("Santé : stable pendant 8 s (pas de relance inutile)", Steady(8000), "");
    var field = typeof(AudioEngine).GetField("_micRecorder", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    ((WasapiRecorder)field.GetValue(eng)!).StopRecording();
    Thread.Sleep(300);
    Check("Santé : capture morte détectée", !eng.IsHealthy && eng.IsRunning, $"moteur « en marche » : {eng.IsRunning}");
    eng.Start(null, null);
    Check("Santé : rétablie après relance", Steady(6000), "");
}
else if (args[0] == "mic")
{
    // Écoute le BlackShark en parallèle (mode partagé) + le câble, puis passe le micro dans l'anti-bruits
    int secs = args.Length > 1 ? int.Parse(args[1]) : 8;
    using var en = new MMDeviceEnumerator();
    var micDev = en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).First(d => d.FriendlyName.Contains("BlackShark"));
    var cabDev = en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).First(d => d.FriendlyName.StartsWith("CABLE Output"));
    Console.WriteLine($"Micro : {micDev.FriendlyName} | volume Windows {micDev.AudioEndpointVolume.MasterVolumeLevelScalar * 100:F0} % | muet {micDev.AudioEndpointVolume.Mute}");
    var mic = new List<float>(); var cab = new List<float>();
    var r1 = new WasapiRecorderBuilder().WithDevice(micDev).WithSharedMode().WithFormat(fmt).Build();
    var r2 = new WasapiRecorderBuilder().WithDevice(cabDev).WithSharedMode().WithFormat(fmt).Build();
    r1.DataAvailable += (d, _, _, _) => { lock (mic) mic.AddRange(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(d).ToArray()); };
    r2.DataAvailable += (d, _, _, _) => { lock (cab) cab.AddRange(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(d).ToArray()); };
    r1.StartRecording(); r2.StartRecording();
    Thread.Sleep(secs * 1000);
    r1.StopRecording(); r2.StopRecording();
    string Blocks(IList<float> a) => string.Join(" ", Enumerable.Range(0, a.Count / (SR / 4 * CH)).Select(b =>
    { double s = 0; for (int i = b * SR / 4 * CH; i < (b + 1) * SR / 4 * CH; i++) s += a[i] * a[i]; float db = Db((float)Math.Sqrt(s / (SR / 4 * CH))); return db < -90 ? "_" : ((int)db).ToString(); }));
    Console.WriteLine("Micro brut (dB / 250 ms) : " + Blocks(mic));
    Console.WriteLine("Câble     (dB / 250 ms) : " + Blocks(cab));
    using var ns = new NoiseSuppressor(new ArraySource(mic.ToArray(), fmt));
    Console.WriteLine($"RNNoise disponible : {ns.Available}");
    var buf = new float[960]; var outp = new List<float>(); int open = 0, fr = 0; float vmax = 0, pmax = 0; int vok = 0, pok = 0;
    while (ns.Read(buf) > 0) { outp.AddRange(buf); fr++; if (ns.VoiceGateOpen) open++; vmax = Math.Max(vmax, ns.VoiceProbability); pmax = Math.Max(pmax, ns.Periodic); if (ns.VoiceProbability >= 0.6f) vok++; if (ns.Periodic >= 0.45f) pok++; }
    Console.WriteLine($"Anti-bruits sur ce micro : VAD max {vmax:F2} ({vok} blocs ≥ 0,6), périodicité max {pmax:F2} ({pok} blocs ≥ 0,45), porte ouverte {open}/{fr} blocs");
    Console.WriteLine("Après anti-bruits (dB / 250 ms) : " + Blocks(outp));
}
else if (args[0] == "live")
{
    // Écoute "CABLE Output" (= ce que Discord recevrait) pendant N secondes
    int secs = args.Length > 1 ? int.Parse(args[1]) : 4;
    using var en = new MMDeviceEnumerator();
    var dev = en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).First(d => d.FriendlyName.StartsWith("CABLE Output"));
    var rec = new WasapiRecorderBuilder().WithDevice(dev).WithSharedMode().WithFormat(fmt).Build();
    double sum = 0; long count = 0; float peak = 0;
    rec.DataAvailable += (data, _, _, _) =>
    {
        var f = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(data);
        foreach (var x in f) { sum += x * x; peak = Math.Max(peak, Math.Abs(x)); }
        count += f.Length;
    };
    var blocks = new List<float>(); double bs = 0; int bn = 0;
    rec.DataAvailable += (data, _, _, _) =>
    {
        var f = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(data);
        foreach (var x in f) { bs += x * x; if (++bn == SR / 20 * CH) { blocks.Add(Db((float)Math.Sqrt(bs / bn))); bs = 0; bn = 0; } }
    };
    rec.StartRecording();
    Thread.Sleep(secs * 1000);
    if (args.Length > 2) Console.WriteLine("Blocs 50 ms (dB) : " + string.Join(" ", blocks.Select(b => b < -90 ? "_" : ((int)b).ToString())));
    if (blocks.Count > 0) Console.WriteLine($"Blocs silencieux (< -70 dB) : {blocks.Count(b => b < -70) * 100 / blocks.Count} %");
    rec.StopRecording();
    float rms = count > 0 ? (float)Math.Sqrt(sum / count) : 0;
    Console.WriteLine($"CABLE Output sur {secs}s : RMS {Db(rms):F1} dB, crête {Db(peak):F1} dB ({count / CH / (double)SR:F1}s reçues)");
}
else if (args[0] == "sessions")
{
    using var en = new MMDeviceEnumerator();
    foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
    {
        var sm = dev.AudioSessionManager; sm.RefreshSessions();
        for (int i = 0; i < sm.Sessions.Count; i++)
        {
            var s = sm.Sessions[i]; string name;
            try { name = System.Diagnostics.Process.GetProcessById((int)s.GetProcessID).ProcessName; } catch { name = "?"; }
            if (args.Length < 2 && !name.Contains("Spotify", StringComparison.OrdinalIgnoreCase)) continue;
            float pk = 0; for (int k = 0; k < (args.Length > 1 ? 30 : 20); k++) { pk = Math.Max(pk, s.AudioMeterInformation.MasterPeakValue); Thread.Sleep(100); }
            Console.WriteLine($"{dev.FriendlyName} | {name} | volume session {s.SimpleAudioVolume.Volume * 100:F0} % | muet {s.SimpleAudioVolume.Mute} | crête 2s {Db(pk):F1} dB");
        }
    }
}
else if (args[0] == "spotify")
{
    var procs = System.Diagnostics.Process.GetProcessesByName("Spotify").OrderBy(p => p.StartTime).Take(1);
    var fmts = new[] { fmt, new WaveFormat(48000, 16, 2), WaveFormat.CreateIeeeFloatWaveFormat(44100, 2), new WaveFormat(44100, 16, 2) };
    foreach (var p in procs) foreach (var tf in fmts)
    {
        var rec = await new WasapiRecorderBuilder().WithProcessLoopback((uint)p.Id, args.Length > 1 && args[1] == "exclude" ? ProcessLoopbackMode.ExcludeTargetProcessTree : ProcessLoopbackMode.IncludeTargetProcessTree).WithFormat(tf).BuildAsync();
        bool isF = tf.Encoding == WaveFormatEncoding.IeeeFloat;
        Console.Write($"[{tf.SampleRate} {tf.BitsPerSample}b {(isF ? "float" : "pcm")}, recu={rec.WaveFormat}] ");
        double sum = 0; long count = 0; float peak = 0;
        rec.DataAvailable += (data, _, _, _) =>
        {
            if (isF) { var f = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(data); foreach (var x in f) { sum += x * x; peak = Math.Max(peak, Math.Abs(x)); } count += f.Length; }
            else { var s = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(data); foreach (var v in s) { float x = v / 32768f; sum += x * x; peak = Math.Max(peak, Math.Abs(x)); } count += s.Length; }
        };
        rec.StartRecording(); Thread.Sleep(1500); rec.StopRecording(); rec.Dispose();
        Console.WriteLine($"PID {p.Id} : RMS {Db(count > 0 ? (float)Math.Sqrt(sum / count) : 0):F1} dB, crête {Db(peak):F1} dB, {count / CH / (double)SR:F1}s");
    }
}
else if (args[0] == "spotiduck")
{
    // Test du micro avec « Baisser Spotify » : la musique captée, remontée ×1000, garde-t-elle son niveau ?
    int pid = System.Diagnostics.Process.GetProcessesByName("Spotify").OrderBy(p => p.StartTime).First().Id;
    async Task<float> Measure(float gain)
    {
        var rec = await new WasapiRecorderBuilder().WithProcessLoopback((uint)pid, ProcessLoopbackMode.IncludeTargetProcessTree).WithFormat(fmt).BuildAsync();
        double sum = 0; long count = 0;
        rec.DataAvailable += (data, _, _, _) =>
        {
            var f = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(data);
            foreach (var x in f) sum += x * gain * x * gain;
            count += f.Length;
        };
        rec.StartRecording(); Thread.Sleep(1500); rec.StopRecording(); rec.Dispose();
        return Db(count > 0 ? (float)Math.Sqrt(sum / count) : 0);
    }
    var ducker = new SpotiMic.SourceDucker();
    Console.WriteLine($"Spotify normal          : capture {await Measure(1):F1} dB");
    ducker.Duck("Spotify", null);
    try { Console.WriteLine($"Spotify baissé ({ducker.DuckedCount} session) : capture ×1000 {await Measure(1 / SpotiMic.SourceDucker.Factor):F1} dB"); }
    finally { ducker.Restore(); }
    Console.WriteLine($"Spotify remis           : capture {await Measure(1):F1} dB");
}
else if (args[0] == "endpoint")
{
    using var en = new MMDeviceEnumerator();
    var dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
    var rec = new WasapiRecorderBuilder().WithDevice(dev).WithLoopbackCapture().WithSharedMode().WithFormat(fmt).Build();
    double sum = 0; long count = 0; float peak = 0;
    rec.DataAvailable += (data, _, _, _) =>
    {
        var f = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(data);
        foreach (var x in f) { sum += x * x; peak = Math.Max(peak, Math.Abs(x)); }
        count += f.Length;
    };
    rec.StartRecording(); Thread.Sleep(1500); rec.StopRecording();
    Console.WriteLine($"Sortie {dev.FriendlyName} : RMS {Db(count > 0 ? (float)Math.Sqrt(sum / count) : 0):F1} dB, crête {Db(peak):F1} dB ; volume Windows {dev.AudioEndpointVolume.MasterVolumeLevelScalar * 100:F0} %");
}
return fails;

sealed class ArraySource(float[] data, WaveFormat wf) : ISampleProvider
{
    int pos;
    public WaveFormat WaveFormat => wf;
    public int Read(Span<float> buffer)
    {
        int n = Math.Min(buffer.Length, data.Length - pos);
        data.AsSpan(pos, n).CopyTo(buffer); pos += n; return n;
    }
}

