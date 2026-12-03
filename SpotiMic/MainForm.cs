using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using SpotiMic.UI;

namespace SpotiMic;

public sealed class MainForm : Form
{
    private readonly Settings _settings = Settings.Load();
    private readonly AudioEngine _engine = new();
    private readonly NotifyIcon _tray = new();
    private readonly Icon _iconOn = MakeIcon(Theme.Accent);
    private readonly Icon _iconOff = MakeIcon(Color.FromArgb(110, 116, 128));

    private readonly Card _mainCard = new();
    private readonly ToggleSwitch _toggle = new();
    private readonly Label _toggleTitle = new();
    private readonly Label _toggleSub = new();
    private readonly StatusPill _status = new();
    private readonly ModernSlider _musicVol = new();
    private readonly ModernSlider _micVol = new();
    private readonly Label _musicPct = new();
    private readonly Label _micPct = new();
    private readonly DarkCombo _defaultCombo = new();
    private readonly DarkCombo _micCombo = new();
    private readonly LevelBar _micLevel = new();
    private readonly ToggleSwitch _agcSwitch = new();
    private readonly ToggleSwitch _gateSwitch = new();
    private readonly ModernSlider _gateSlider = new();
    private readonly Label _gateSub = new();
    private readonly Label _discordHint = new();
    private readonly System.Windows.Forms.Timer _deviceTimer = new() { Interval = 2000 };
    private string _deviceSig = "";
    private string? _lastDefaultTarget; // pour détecter le retour du micro par défaut
    private bool _firstCheck = true;
    private readonly ToggleSwitch _denSwitch = new();
    private readonly ModernSlider _denSlider = new();
    private readonly Label _denSub = new();
    private readonly System.Windows.Forms.Timer _meterTimer = new() { Interval = 50 };

    private bool _musicOn;
    private bool _quitting;
    private bool _loading = true;
    private const int HotkeyId = 0xB00B;
    private const int W = 420, M = 20, CW = W - 2 * M;

    /// <summary>Ligne d'une liste de micros : pastille d'état + nom + détail (« utilisé », « vu il y a 2 h »…).</summary>
    private sealed record MicRow(string Id, string Title, string? Detail, Color? Dot,
                                 bool Glow = false, bool Dim = false, Color? DetailColor = null) : IComboRow
    {
        public override string ToString() => Title;
    }

    public MainForm()
    {
        Text = "SpotiMic";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(W, 854);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.Ui(9.5f);
        DoubleBuffered = true;
        Icon = _iconOff;

        // ---- En-tête ----
        var title = new Label { Text = "SpotiMic", Font = Theme.Display(17f), ForeColor = Theme.Text, AutoSize = true, Location = new Point(M - 2, 10) };
        var subtitle = new Label { Text = "Ta musique, dans ton micro", Font = Theme.Ui(9f), ForeColor = Theme.Muted, AutoSize = true, Location = new Point(M, 54) };
        _status.SetBounds(W - M - 190, 22, 190, 28);
        _status.Text = "Démarrage…";

        // ---- Carte principale : toggle ----
        _mainCard.SetBounds(M, 82, CW, 112);
        _toggleTitle.Set("Musique désactivée", Theme.Display(13f), Theme.Text, 20, 20);
        _toggleSub.Set("Seule ta voix est envoyée", Theme.Ui(9f), Theme.Muted, 20, 48);
        _toggle.Location = new Point(CW - 20 - 64, 26);
        _toggle.CheckedChanged += (_, _) => ApplyToggle(_toggle.Checked);
        var chip = new Chip { Text = $"⌨  {_settings.Hotkey}", Location = new Point(20, 76), Height = 22 };
        // Lancer avec Windows (en fond, sans fenêtre) — l'état vient du registre, pas de settings.json
        _startupSwitch.Size = new Size(36, 20);
        _startupSwitch.Location = new Point(CW - 20 - 36, 77);
        _startupSwitch.Checked = !Program.Preview && StartupManager.IsEnabled(StartupName, Application.ExecutablePath);
        var lStartup = new Label().Set("Lancer avec Windows", Theme.Ui(8.5f), Theme.Muted, 0, 78);
        lStartup.Left = _startupSwitch.Left - 8 - lStartup.PreferredWidth;
        _startupSwitch.CheckedChanged += (_, _) => SetStartup(_startupSwitch.Checked);
        _mainCard.Controls.AddRange([_toggleTitle, _toggleSub, _toggle, chip, lStartup, _startupSwitch]);
        _mainCard.Click += (_, _) => _toggle.Checked = !_toggle.Checked;

        // ---- Carte volumes ----
        var volCard = new Card();
        volCard.SetBounds(M, 206, CW, 156);
        var volHead = new Label().Set("VOLUMES", Theme.Ui(8f, FontStyle.Bold), Theme.Muted, 20, 16);
        var lMusic = new Label().Set("Musique envoyée", Theme.Ui(9.5f), Theme.Text, 20, 42);
        _musicPct.SetRight(CW - 20, 42);
        _musicVol.SetBounds(10, 64, CW - 20, 26);
        _musicVol.Maximum = 200; _musicVol.Marker = 100;
        _musicVol.Value = Math.Clamp(_settings.MusicVolume, 0, 200);
        _musicVol.ValueChanged += (_, _) =>
        {
            _settings.MusicVolume = _musicVol.Value;
            _settings.Save();
            UpdatePct();
            _engine.SetMusicVolume(_musicVol.Value / 100f);
        };
        var lMic = new Label().Set("Ta voix", Theme.Ui(9.5f), Theme.Text, 20, 96);
        _micPct.SetRight(CW - 20, 96);
        _micVol.SetBounds(10, 118, CW - 20, 26);
        _micVol.Maximum = 150; _micVol.Marker = 100;
        _micVol.Value = Math.Clamp(_settings.MicVolume, 0, 150);
        _micVol.ValueChanged += (_, _) =>
        {
            _settings.MicVolume = _micVol.Value;
            _settings.Save();
            UpdatePct();
            _engine.SetMicVolume(_micVol.Value / 100f);
        };
        volCard.Controls.AddRange([volHead, lMusic, _musicPct, _musicVol, lMic, _micPct, _micVol]);
        UpdatePct();

        // ---- Carte voix : gain auto + porte de bruit ----
        var voiceCard = new Card();
        voiceCard.SetBounds(M, 378, CW, 252);
        var voiceHead = new Label().Set("TA VOIX", Theme.Ui(8f, FontStyle.Bold), Theme.Muted, 20, 16);
        var lAgc = new Label().Set("Gain automatique", Theme.Ui(9.5f), Theme.Text, 20, 40);
        var sAgc = new Label().Set("Remonte et stabilise ta voix", Theme.Ui(8.5f), Theme.Muted, 20, 60);
        _agcSwitch.Size = new Size(44, 24);
        _agcSwitch.Location = new Point(CW - 20 - 44, 46);
        _agcSwitch.Checked = _settings.VoiceAgc;
        // Anti-bruits IA (RNNoise) : la jauge montre la probabilité de voix, le curseur la sévérité
        var lDen = new Label().Set("Anti-bruits (IA)", Theme.Ui(9.5f), Theme.Text, 20, 90);
        _denSub.Set("", Theme.Ui(8.5f), Theme.Muted, 20, 110);
        _denSwitch.Size = new Size(44, 24);
        _denSwitch.Location = new Point(CW - 20 - 44, 96);
        _denSwitch.Checked = _settings.VoiceDenoise;
        _denSlider.SetBounds(10, 134, CW - 20, 26);
        _denSlider.Maximum = 95;
        _denSlider.FillAccent = false;
        _denSlider.Value = Math.Clamp(_settings.DenoiseStrictness, 0, 95);
        var lGate = new Label().Set("Porte de bruit", Theme.Ui(9.5f), Theme.Text, 20, 168);
        _gateSub.Set("", Theme.Ui(8.5f), Theme.Muted, 20, 188);
        _gateSwitch.Size = new Size(44, 24);
        _gateSwitch.Location = new Point(CW - 20 - 44, 174);
        _gateSwitch.Checked = _settings.VoiceGate;
        _gateSlider.SetBounds(10, 212, CW - 20, 26);
        _gateSlider.Maximum = 50; // -70 dB … -20 dB
        _gateSlider.FillAccent = false;
        _gateSlider.Value = Math.Clamp(_settings.GateThresholdDb, -70, -20) + 70;
        _agcSwitch.CheckedChanged += (_, _) => VoiceChanged();
        _gateSwitch.CheckedChanged += (_, _) => VoiceChanged();
        _gateSlider.ValueChanged += (_, _) => VoiceChanged();
        _denSwitch.CheckedChanged += (_, _) => VoiceChanged();
        _denSlider.ValueChanged += (_, _) => VoiceChanged();
        voiceCard.Controls.AddRange([voiceHead, lAgc, sAgc, _agcSwitch, lDen, _denSub, _denSwitch, _denSlider,
                                     lGate, _gateSub, _gateSwitch, _gateSlider]);
        UpdateGateLabel();

        _meterTimer.Tick += (_, _) =>
        {
            if (!Visible) return;
            if (_engine.Voice is { } v)
            {
                _gateSlider.LevelActive = v.GateOpen;
                _gateSlider.Level = Math.Clamp((v.LevelDb + 70f) / 50f, 0f, 1f);
                // Vumètre du micro : vert quand ta voix passe vraiment (porte + anti-bruits ouverts)
                _micLevel.Level = Math.Clamp((v.LevelDb + 70f) / 60f, 0f, 1f);
                _micLevel.Active = v.GateOpen && (_engine.Denoiser is not { } dn || !_denSwitch.Checked || dn.VoiceGateOpen);
            }
            else _micLevel.Level = 0;
            if (_engine.Denoiser is { } d)
            {
                float p = d.VoiceProbability;
                _denSlider.Level = Math.Clamp(p / 0.95f, 0f, 1f);
                _denSlider.LevelActive = _denSwitch.Checked && d.VoiceGateOpen;
            }
        };
        _meterTimer.Start();

        // ---- Carte périphériques ----
        var devCard = new Card();
        devCard.SetBounds(M, 642, CW, 196);
        var devHead = new Label().Set("MICROS", Theme.Ui(8f, FontStyle.Bold), Theme.Muted, 20, 16);
        var lDef = new Label().Set("Micro par défaut", Theme.Ui(9f), Theme.Muted, 20, 38);
        var sDef = new Label().Set("· repris dès qu'il est branché", Theme.Ui(8f), Theme.Blend(Theme.Muted, Theme.Card, 0.35f), 0, 39);
        sDef.Left = 20 + lDef.PreferredWidth + 2;
        _defaultCombo.SetBounds(20, 60, CW - 40, 28);
        var lNow = new Label().Set("Utilisé maintenant", Theme.Ui(9f), Theme.Muted, 20, 98);
        _micCombo.SetBounds(20, 120, CW - 40, 28);
        _micLevel.SetBounds(21, 152, CW - 42, 4);
        _defaultCombo.SelectedIndexChanged += (_, _) => DefaultMicChanged();
        _micCombo.SelectedIndexChanged += (_, _) => CurrentMicChanged();
        // Clic droit sur la liste « par défaut » : oublier un micro de l'historique (sauf celui utilisé)
        var forget = new ContextMenuStrip
        {
            Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors()),
            ForeColor = Theme.Text, Font = Theme.Ui(9.5f), ShowImageMargin = false,
        };
        forget.Opening += (_, e) =>
        {
            forget.Items.Clear();
            foreach (var k in _settings.KnownMics.Where(k => k.Id != _settings.MicDeviceId).OrderByDescending(k => k.LastSeen))
            {
                string id = k.Id;
                var it = forget.Items.Add($"Oublier « {k.Name} »", null, (_, _) => ForgetMic(id));
                it.ForeColor = Theme.Text; it.Padding = new Padding(6, 4, 6, 4);
            }
            e.Cancel = forget.Items.Count == 0;
        };
        _defaultCombo.ContextMenuStrip = forget;
        var lDiscord = new Label().Set("Discord :", Theme.Ui(8.5f), Theme.Muted, 20, 168);
        _discordHint.Set("", Theme.Ui(8f, FontStyle.Bold), Theme.Accent, 20 + lDiscord.PreferredWidth, 169);
        devCard.Controls.AddRange([devHead, lDef, sDef, _defaultCombo, lNow, _micCombo, _micLevel, lDiscord, _discordHint]);

        Controls.AddRange([title, subtitle, _status, _mainCard, volCard, voiceCard, devCard]);

        // ---- Barre des tâches ----
        var menu = new ContextMenuStrip
        {
            Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors()),
            ForeColor = Theme.Text, Font = Theme.Ui(9.5f), ShowImageMargin = false,
        };
        menu.Items.Add("Activer / désactiver la musique", null, (_, _) => Toggle());
        menu.Items.Add("Ouvrir", null, (_, _) => ShowWindow());
        _startupMenu.Text = "Lancer avec Windows";
        _startupMenu.CheckOnClick = true;
        _startupMenu.Checked = _startupSwitch.Checked;
        _startupMenu.Click += (_, _) => _startupSwitch.Checked = _startupMenu.Checked;
        menu.Items.Add(_startupMenu);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quitter", null, (_, _) => { _quitting = true; Close(); });
        foreach (ToolStripItem it in menu.Items) { it.ForeColor = Theme.Text; it.Padding = new Padding(6, 4, 6, 4); }
        _tray.ContextMenuStrip = menu;
        _tray.Visible = !Program.Preview;
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Toggle(); };
        _tray.DoubleClick += (_, _) => ShowWindow();

        _engine.StatusChanged += s => BeginInvokeSafe(() => SetStatus(s));

        MigrateMicSettings();
        UpdateUi();
        _loading = false;
        CheckDevices(); // choisit le micro (par défaut s'il est branché), remplit les listes, démarre l'audio
        _deviceTimer.Tick += (_, _) => CheckDevices();
        _deviceTimer.Start();

        if (!Program.Preview)
        {
            // Si l'app a été réinstallée ailleurs, l'inscription au démarrage suit le nouvel exe
            try { StartupManager.Repair(StartupName, Application.ExecutablePath); } catch { }
            ListenForShowSignal();
        }
    }

    // ---------- Lancement avec Windows / en fond ----------

    private const string StartupName = "SpotiMic";
    private readonly ToggleSwitch _startupSwitch = new();
    private readonly ToolStripMenuItem _startupMenu = new();
    private bool _startHidden = Program.Background;

    private void SetStartup(bool on)
    {
        if (Program.Preview) return;
        try { StartupManager.Set(StartupName, Application.ExecutablePath, on); }
        catch (Exception ex) { SetStatus("Erreur : démarrage auto — " + ex.Message); }
        _startupMenu.Checked = on;
    }

    /// <summary>Lancé avec --background : la fenêtre n'apparaît pas, seule l'icône près de l'horloge est là.</summary>
    protected override void SetVisibleCore(bool value)
    {
        if (_startHidden)
        {
            _startHidden = false;
            value = false;
            if (!IsHandleCreated) CreateHandle(); // nécessaire pour le raccourci clavier global
        }
        base.SetVisibleCore(value);
    }

    /// <summary>Un 2ᵉ lancement (menu Démarrer, recherche Windows…) réaffiche la fenêtre de celle-ci.</summary>
    private void ListenForShowSignal()
    {
        var signal = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowSignalName);
        var t = new Thread(() =>
        {
            while (signal.WaitOne())
            {
                if (IsDisposed) break;
                BeginInvokeSafe(ShowWindow);
            }
        }) { IsBackground = true, Name = "ShowSignal" };
        t.Start();
    }

    private void UpdatePct()
    {
        _musicPct.Text = $"{_musicVol.Value} %";
        _musicPct.ForeColor = _musicVol.Value > 100 ? Theme.Warn : Theme.Muted;
        _micPct.Text = $"{_micVol.Value} %";
        _micPct.ForeColor = _micVol.Value > 100 ? Theme.Warn : Theme.Muted;
        _musicPct.Left = _musicPct.Parent is null ? _musicPct.Left : CW - 20 - _musicPct.PreferredWidth;
        _micPct.Left = _micPct.Parent is null ? _micPct.Left : CW - 20 - _micPct.PreferredWidth;
    }

    private int GateDb => _gateSlider.Value - 70;

    private void UpdateGateLabel()
    {
        _gateSub.Text = _gateSwitch.Checked
            ? $"Seuil : {GateDb} dB · juste au-dessus du bruit"
            : "Désactivée · micro toujours ouvert";
        _gateSlider.Enabled = _gateSwitch.Checked;
        _denSub.Text = _denSwitch.Checked
            ? $"Sévérité : {_denSlider.Value} % · coupe mâchage, clics"
            : "Désactivé";
        _denSlider.Enabled = _denSwitch.Checked;
    }

    private float DenThreshold => _denSlider.Value / 100f;

    private void VoiceChanged()
    {
        _settings.VoiceAgc = _agcSwitch.Checked;
        _settings.VoiceGate = _gateSwitch.Checked;
        _settings.GateThresholdDb = GateDb;
        _settings.VoiceDenoise = _denSwitch.Checked;
        _settings.DenoiseStrictness = _denSlider.Value;
        _settings.Save();
        UpdateGateLabel();
        _engine.SetVoiceOptions(_agcSwitch.Checked, _gateSwitch.Checked, GateDb);
        _engine.SetDenoise(_denSwitch.Checked, DenThreshold);
    }

    private void SetStatus(string s)
    {
        _status.Text = s.Replace(" ✔", "");
        _status.DotColor =
            s.StartsWith("Erreur", StringComparison.OrdinalIgnoreCase) || s.Contains("déjà utilisé") ? Theme.Error :
            s.Contains("non détecté") ? Theme.Warn :
            s.Contains("détecté") ? Theme.Accent : Theme.Muted;
    }

    // ---------- Périphériques ----------

    // ---------- Micros ----------

    private const string WindowsMicTitle = "Micro de Windows";

    /// <summary>Premier lancement de cette version : l'ancien micro choisi devient le micro par défaut et entre dans l'historique.</summary>
    private void MigrateMicSettings()
    {
        if (_settings.DefaultMicId != null) return;
        string old = _settings.MicDeviceId ?? "";
        _settings.DefaultMicId = old;
        if (old != "")
        {
            _settings.RememberMic(old, _settings.MicDeviceName ?? "Micro", used: true);
            _settings.KnownMics[^1].LastSeen = default; // date réelle inconnue → affiché « débranché »
        }
        _settings.Save();
    }

    private static Dictionary<string, string> ConnectedMics() =>
        AudioEngine.GetDevices(DataFlow.Capture).Where(d => !AudioEngine.IsCable(d.FriendlyName))
            .GroupBy(d => d.ID).ToDictionary(g => g.Key, g => g.First().FriendlyName);

    /// <summary>Micro que désigne le réglage « par défaut » en ce moment (null s'il est débranché).</summary>
    private string? DefaultTarget(Dictionary<string, string> connected)
    {
        string def = _settings.DefaultMicId ?? "";
        if (def == "") return AudioEngine.ResolveMic(null);
        return connected.ContainsKey(def) ? def : null;
    }

    /// <summary>
    /// Appelé au démarrage puis toutes les 2 s :
    ///  1. si le micro par défaut vient d'apparaître (casque rallumé, dongle rebranché, PC redémarré…) → on y passe ;
    ///  2. si le micro utilisé a disparu → micro par défaut, sinon celui de Windows ;
    ///  3. on tient l'historique à jour et on rafraîchit les listes si quelque chose a bougé.
    /// </summary>
    private void CheckDevices(bool forceRefresh = false)
    {
        Dictionary<string, string> connected;
        string sig;
        try
        {
            connected = ConnectedMics();
            sig = string.Join("|", connected.Keys.Order()) + "#" +
                  string.Join("|", AudioEngine.GetDevices(DataFlow.Render).Select(d => d.ID).Order());
        }
        catch { return; }

        var decision = MicPolicy.Decide(connected.Keys.ToHashSet(), _settings.DefaultMicId ?? "",
            AudioEngine.ResolveMic(null), _settings.MicDeviceId, _lastDefaultTarget, _firstCheck);
        string? current = decision.Mic;
        _lastDefaultTarget = decision.Target;
        string? notify = decision.Reconnected && current != null ? connected.GetValueOrDefault(current) : null;

        bool changed = false;
        if (current != _settings.MicDeviceId) { _settings.MicDeviceId = current; changed = true; }
        if (current != null && connected.TryGetValue(current, out var curName))
            changed |= _settings.RememberMic(current, curName, used: true);
        foreach (var k in _settings.KnownMics.ToList())
            if (connected.TryGetValue(k.Id, out var n)) changed |= _settings.RememberMic(k.Id, n, used: false);
        if (changed) _settings.Save();

        bool devicesChanged = sig != _deviceSig;
        _deviceSig = sig;

        if (Program.Preview) { if (_firstCheck) RestartEngine(); }
        else
        {
            string? wantOut = AudioEngine.ResolveOutput(_settings.OutputDeviceId);
            if (current != null && wantOut != null &&
                (!_engine.IsRunning || current != _engine.MicId || wantOut != _engine.OutputId))
                RestartEngine();
        }

        if (forceRefresh || devicesChanged || changed || _firstCheck) FillMicLists(connected);
        if (devicesChanged || _firstCheck) UpdateDiscordHint();
        _firstCheck = false;

        if (notify != null && !Program.Preview)
            _tray.ShowBalloonTip(3000, "Micro reconnecté", $"{notify} est de retour : SpotiMic l'utilise à nouveau.", ToolTipIcon.Info);
    }

    /// <summary>Remplit les deux listes avec pastilles et détails.</summary>
    private void FillMicLists(Dictionary<string, string> connected)
    {
        bool was = _loading;
        _loading = true; // pas d'événement « choix changé » pendant le remplissage
        try
        {
            string? used = _settings.MicDeviceId;
            string def = _settings.DefaultMicId ?? "";
            Color off = Theme.Blend(Theme.Muted, Theme.Card, 0.55f);

            // « Micro par défaut » : celui de Windows + tous les micros déjà utilisés (branchés d'abord)
            string? winId = AudioEngine.ResolveMic(null);
            var rows = new List<MicRow>
            {
                new("", WindowsMicTitle, winId != null && connected.TryGetValue(winId, out var wn) ? "→ " + Short(wn) : "aucun",
                    Theme.Muted),
            };
            foreach (var k in _settings.KnownMics
                         .OrderByDescending(k => connected.ContainsKey(k.Id)).ThenByDescending(k => k.LastSeen))
            {
                rows.Add(connected.ContainsKey(k.Id)
                    ? new MicRow(k.Id, k.Name, k.Id == used ? "utilisé" : "branché", Theme.Accent,
                                 Glow: k.Id == used, DetailColor: k.Id == used ? Theme.Accent : null)
                    : new MicRow(k.Id, k.Name, k.LastSeen == default ? "débranché" : "vu " + Ago(k.LastSeen), off, Dim: true));
            }
            SetItems(_defaultCombo, rows, def);

            // « Utilisé maintenant » : les micros branchés
            string? target = DefaultTarget(connected);
            var now = connected.OrderBy(c => c.Value).Select(c => new MicRow(c.Key, c.Value,
                    def != "" && c.Key == target ? "par défaut" : null,
                    c.Key == used ? Theme.Accent : off, Glow: c.Key == used)).ToList();
            SetItems(_micCombo, now, used);
        }
        finally { _loading = was; }
    }

    private static void SetItems(ComboBox cb, List<MicRow> items, string? selectId)
    {
        cb.BeginUpdate();
        cb.Items.Clear();
        foreach (var i in items) cb.Items.Add(i);
        cb.SelectedItem = items.FirstOrDefault(i => i.Id == selectId) ?? items.FirstOrDefault();
        cb.EndUpdate();
    }

    /// <summary>« Microphone (BlackShark V3 X) » → « BlackShark V3 X ».</summary>
    private static string Short(string name)
    {
        int a = name.IndexOf('('), b = name.LastIndexOf(')');
        return a >= 0 && b > a + 1 ? name[(a + 1)..b] : name;
    }

    private static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        return d.TotalMinutes < 1 ? "à l'instant"
             : d.TotalMinutes < 60 ? $"il y a {(int)d.TotalMinutes} min"
             : d.TotalHours < 24 ? $"il y a {(int)d.TotalHours} h"
             : d.TotalDays < 7 ? $"il y a {(int)d.TotalDays} j"
             : $"le {t:dd/MM}";
    }

    private void DefaultMicChanged()
    {
        if (_loading || _defaultCombo.SelectedItem is not MicRow r || r.Id == (_settings.DefaultMicId ?? "")) return;
        _settings.DefaultMicId = r.Id;
        _settings.Save();
        _lastDefaultTarget = null; // s'il est branché, on y passe tout de suite
        BeginInvokeSafe(() => CheckDevices(forceRefresh: true));
    }

    private void CurrentMicChanged()
    {
        if (_loading || _micCombo.SelectedItem is not MicRow r || r.Id == _settings.MicDeviceId) return;
        _settings.MicDeviceId = r.Id;
        _settings.Save();
        BeginInvokeSafe(() => CheckDevices(forceRefresh: true));
    }

    private void ForgetMic(string id)
    {
        _settings.KnownMics.RemoveAll(k => k.Id == id);
        if (_settings.DefaultMicId == id)
        {
            _settings.DefaultMicId = "";
            _lastDefaultTarget = DefaultTarget(ConnectedMics()); // ne pas changer de micro pour autant
        }
        _settings.Save();
        CheckDevices(forceRefresh: true);
    }

    /// <summary>Nom exact du "micro" à choisir dans Discord : la sortie du câble utilisé (son nom change parfois).</summary>
    private void UpdateDiscordHint()
    {
        string? outId = _engine.OutputId ?? AudioEngine.ResolveOutput(_settings.OutputDeviceId);
        string outName = AudioEngine.GetDevices(DataFlow.Render).FirstOrDefault(d => d.ID == outId)?.FriendlyName ?? "";
        int p = outName.IndexOf('(');
        string suffix = p >= 0 ? outName[p..] : "";
        var caps = AudioEngine.GetDevices(DataFlow.Capture).Select(d => d.FriendlyName).Where(AudioEngine.IsCable).ToList();
        _discordHint.Text = caps.FirstOrDefault(n => suffix != "" && n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                            ?? caps.FirstOrDefault()
                            ?? "câble introuvable";
    }

    private void RestartEngine()
    {
        try
        {
            _engine.SetMicVolume(_micVol.Value / 100f);
            _engine.SetMusicVolume(_musicVol.Value / 100f);
            _engine.SetMusicEnabled(_musicOn);
            _engine.SetVoiceOptions(_agcSwitch.Checked, _gateSwitch.Checked, GateDb);
            _engine.SetDenoise(_denSwitch.Checked, DenThreshold);
            if (Program.Preview) { SetStatus("Aperçu (sans audio)"); return; }
            _engine.Start(_settings.MicDeviceId, _settings.OutputDeviceId);
        }
        catch (Exception ex)
        {
            SetStatus("Erreur : " + ex.Message);
        }
    }

    // ---------- Toggle ----------

    private void Toggle() => _toggle.Checked = !_toggle.Checked; // déclenche ApplyToggle

    private void ApplyToggle(bool on)
    {
        _musicOn = on;
        _engine.SetMusicEnabled(on);
        UpdateUi();
    }

    private void UpdateUi()
    {
        _toggleTitle.Text = _musicOn ? "Musique activée" : "Musique désactivée";
        _toggleSub.Text = _musicOn ? "Discord entend ta voix + Spotify" : "Seule ta voix est envoyée";
        _mainCard.BorderColor = _musicOn ? Theme.Blend(Theme.Border, Theme.Accent, 0.7f) : Theme.Border;
        _tray.Icon = _musicOn ? _iconOn : _iconOff;
        _tray.Text = _musicOn ? "SpotiMic — musique ON" : "SpotiMic — musique OFF";
        Icon = _tray.Icon;
    }

    // ---------- Fenêtre / barre des tâches ----------

    private void ShowWindow()
    {
        Show();
        WindowState = FormWindowState.Normal;
        BringToFront();
        Activate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_quitting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            _tray.ShowBalloonTip(1500, "SpotiMic", "Toujours actif ici. Clic = toggle, clic droit = menu.", ToolTipIcon.Info);
            return;
        }
        _settings.Save();
        UnregisterHotKey(Handle, HotkeyId);
        _engine.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        base.OnFormClosing(e);
    }

    private void BeginInvokeSafe(Action a)
    {
        if (IsHandleCreated && !IsDisposed) BeginInvoke(a);
    }

    // ---------- Barre de titre sombre + raccourci global ----------

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int on = 1;
        DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int));           // DWMWA_USE_IMMERSIVE_DARK_MODE
        int caption = Theme.Bg.R | (Theme.Bg.G << 8) | (Theme.Bg.B << 16);
        DwmSetWindowAttribute(Handle, 35, ref caption, sizeof(int));      // DWMWA_CAPTION_COLOR (Win11)

        if (!Program.Preview && TryParseHotkey(_settings.Hotkey, out uint mods, out uint vk))
        {
            if (!RegisterHotKey(Handle, HotkeyId, mods | MOD_NOREPEAT, vk))
                BeginInvokeSafe(() => SetStatus($"Erreur : raccourci {_settings.Hotkey} déjà utilisé"));
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HotkeyId) Toggle();
        base.WndProc(ref m);
    }

    private static bool TryParseHotkey(string s, out uint mods, out uint vk)
    {
        mods = 0; vk = 0;
        foreach (var part in s.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= MOD_CONTROL; break;
                case "alt": mods |= MOD_ALT; break;
                case "shift": mods |= MOD_SHIFT; break;
                case "win": mods |= MOD_WIN; break;
                default:
                    if (Enum.TryParse<Keys>(part, true, out var k)) vk = (uint)k;
                    else return false;
                    break;
            }
        }
        return vk != 0;
    }

    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_WIN = 8, MOD_NOREPEAT = 0x4000;

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    // ---------- Icônes générées ----------

    private static Icon MakeIcon(Color c)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var b = new SolidBrush(c);
            g.FillEllipse(b, 2, 2, 28, 28);
            using var w = new SolidBrush(Color.White);
            g.FillEllipse(w, 9, 18, 8, 7);
            g.FillRectangle(w, 15, 7, 3, 15);
            g.FillRectangle(w, 15, 7, 8, 3);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}

internal static class LabelExt
{
    public static Label Set(this Label l, string text, Font font, Color color, int x, int y)
    {
        l.Text = text; l.Font = font; l.ForeColor = color; l.AutoSize = true;
        l.BackColor = Theme.Card; l.Location = new Point(x, y);
        return l;
    }

    public static Label SetRight(this Label l, int right, int y)
    {
        l.Font = Theme.Ui(9.5f, FontStyle.Bold); l.AutoSize = true; l.BackColor = Theme.Card;
        l.Location = new Point(right - 50, y);
        return l;
    }
}
