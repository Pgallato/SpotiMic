using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using SpotiMic.MacroDeck;
using LinkState = SpotiMic.MacroDeck.LinkState;
using SpotiMic.UI;

namespace SpotiMic;

public sealed class MainForm : Form
{
    private readonly Settings _settings = Settings.Load();
    private readonly AudioEngine _engine = new();
    private readonly NotifyIcon _tray = new();
    private readonly Icon _iconOn = MakeIcon(true);
    private readonly Icon _iconOff = MakeIcon(false);
    private readonly ToolTip _tips = new() { InitialDelay = 400 };

    private readonly HeroCard _hero = new();
    private readonly StatusPill _status = new();
    private readonly ModernSlider _musicVol = new();
    private readonly ModernSlider _micVol = new();
    private readonly Label _musicPct = new();
    private readonly Label _micPct = new();
    private readonly SegmentedTabs _tabs = new();
    private readonly List<Panel> _pages = [];
    private readonly DarkCombo _defaultCombo = new();
    private readonly DarkCombo _micCombo = new();
    private readonly LevelBar _micLevel = new();
    private readonly ToggleSwitch _agcSwitch = new();
    private readonly ToggleSwitch _gateSwitch = new();
    private readonly ModernSlider _gateSlider = new();
    private readonly Label _gateSub = new();
    private readonly Label _discordHint = new();
    private readonly IconButton _copyBtn = new();
    private readonly System.Windows.Forms.Timer _deviceTimer = new() { Interval = 2000 };
    private string _deviceSig = "";
    private string? _lastDefaultTarget; // pour détecter le retour du micro par défaut
    private bool _firstCheck = true;
    private readonly ToggleSwitch _denSwitch = new();
    private readonly ModernSlider _denSlider = new();
    private readonly Label _denSub = new();
    private readonly System.Windows.Forms.Timer _meterTimer = new() { Interval = 50 };
    private readonly HotkeyBox _hotkeyBox = new();
    private readonly Label _hotkeySub = new();
    private string? _hotkeyError; // raccourci refusé par Windows (pris par une autre app)
    private string _engineStatus = "";

    private volatile bool _musicOn; // lu aussi par le lien Macro Deck (autre thread)
    private bool _quitting;
    private readonly MacroDeckLink _deck;
    private bool _loading = true;
    private const int HotkeyId = 0xB00B;
    // Mise en page en pixels logiques (96 dpi), mise à l'échelle ensuite
    private const int W = 440, H = 798, M = 16, CW = W - 2 * M, TitleH = 52;
    private const int PagesY = 482;

    /// <summary>Ligne d'une liste déroulante (micros, applications) : pastille d'état + nom + détail (« utilisé », « vu il y a 2 h »…).</summary>
    private sealed record ComboRow(string Id, string Title, string? Detail, Color? Dot,
                                 bool Glow = false, bool Dim = false, Color? DetailColor = null) : IComboRow
    {
        public override string ToString() => Title;
    }

    public MainForm()
    {
        _deck = new MacroDeckLink(ReadLinkState, SetMusicFromDeck, SetMicVolumeFromDeck);
        SuspendLayout();
        Text = "SpotiMic";
        FormBorderStyle = FormBorderStyle.FixedSingle; // cadre retiré dans WndProc (garde ombre, coins arrondis, animations)
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(W, H);
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.Ui(9.5f);
        DoubleBuffered = true;
        Icon = _iconOff;

        BuildTitleBar();
        BuildHero();
        BuildMix();
        BuildTabs();
        BuildVoicePage();
        BuildMicsPage();
        BuildDiscordPage();
        BuildAppPage();

        float s = DeviceDpi / 96f;
        if (Math.Abs(s - 1) > 0.01f) Scale(new SizeF(s, s));
        ResumeLayout(false);

        _meterTimer.Tick += (_, _) => UpdateMeters();
        _meterTimer.Start();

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

        _engine.StatusChanged += s => BeginInvokeSafe(() => { _engineStatus = s; SetStatus(s); });

        MigrateMicSettings();
        ApplySource();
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
            _deck.ConnectionChanged += _ => BeginInvokeSafe(UpdateDeckSub);
            if (_settings.MacroDeckEnabled) StartDeck();
        }
        UpdateDeckSub();
    }

    // ---------- Construction de l'interface ----------

    private void BuildTitleBar()
    {
        var close = new IconButton { Glyph = Glyphs.Close, Danger = true, Location = new Point(W - 8 - 40, 10), Size = new Size(40, 32) };
        var min = new IconButton { Glyph = Glyphs.Minimize, Location = new Point(close.Left - 40, 10), Size = new Size(40, 32) };
        close.Click += (_, _) => Close();
        min.Click += (_, _) => WindowState = FormWindowState.Minimized;
        _tips.SetToolTip(close, "Réduire près de l'horloge (SpotiMic reste actif)");
        _tips.SetToolTip(min, "Réduire");
        _status.SetBounds(140, 13, min.Left - 8 - 140, 26);
        _status.Text = "Démarrage…";
        Controls.AddRange([close, min, _status]);
    }

    private void BuildHero()
    {
        _hero.SetBounds(M, 56, CW, 214);
        _hero.Hotkey = _settings.Hotkey;
        _hero.ToggleRequested += (_, _) => Toggle();
        Controls.Add(_hero);
    }

    private void BuildMix()
    {
        var card = new Card();
        card.SetBounds(M, 282, CW, 136);

        void VolumeRow(int y, string glyph, Color tint, string title, ModernSlider slider, Label pct)
        {
            var tile = new IconTile { Glyph = glyph, Tint = tint, Location = new Point(16, y + 13) };
            var l = new Label().Set(title, Theme.Semi(10f), Theme.Text, 62, y + 6);
            pct.SetRight(CW - 18, y + 6);
            slider.SetBounds(52, y + 28, CW - 52 - 8, 28);
            slider.AccentColor = tint;
            card.Controls.AddRange([tile, l, pct, slider]);
        }

        VolumeRow(8, Glyphs.Music, Theme.Accent, "Musique envoyée", _musicVol, _musicPct);
        VolumeRow(70, Glyphs.Mic, Theme.Voice, "Ta voix", _micVol, _micPct);

        _musicVol.Maximum = 200; _musicVol.Marker = 100;
        _musicVol.Value = Math.Clamp(_settings.MusicVolume, 0, 200);
        _musicVol.ValueChanged += (_, _) =>
        {
            _settings.MusicVolume = _musicVol.Value;
            _settings.Save();
            UpdatePct();
            _engine.SetMusicVolume(_musicVol.Value / 100f);
        };
        _micVol.Maximum = 150; _micVol.Marker = 100;
        _micVol.Value = Math.Clamp(_settings.MicVolume, 0, 150);
        _micVol.ValueChanged += (_, _) =>
        {
            _settings.MicVolume = _micVol.Value;
            _settings.Save();
            UpdatePct();
            _engine.SetMicVolume(_micVol.Value / 100f);
        };
        Controls.Add(card);
        UpdatePct();
    }

    private void BuildTabs()
    {
        _tabs.SetBounds(M, 430, CW, 40);
        _tabs.Add(Glyphs.Equalizer, "Voix");
        _tabs.Add(Glyphs.Mic, "Micros");
        _tabs.Add(Glyphs.Headset, "Discord");
        _tabs.Add(Glyphs.Settings, "Réglages");
        _tabs.SelectedIndexChanged += (_, _) => ShowPage(_tabs.SelectedIndex);
        Controls.Add(_tabs);
    }

    private Panel NewPage()
    {
        var p = new Panel { BackColor = Theme.Bg, Visible = _pages.Count == 0 };
        p.SetBounds(M, PagesY, CW, H - PagesY - M);
        _pages.Add(p);
        Controls.Add(p);
        return p;
    }

    private void ShowPage(int i)
    {
        SuspendLayout();
        for (int k = 0; k < _pages.Count; k++) _pages[k].Visible = k == i;
        ResumeLayout();
    }

    /// <summary>Ligne de réglage : tuile d'icône, titre, sous-titre, contrôle à droite.</summary>
    private static void SettingRow(Control card, int y, string glyph, Color tint, string title, Label sub, string subText,
                                   Control? right)
    {
        var tile = new IconTile { Glyph = glyph, Tint = tint, Location = new Point(16, y + 3) };
        var l = new Label().Set(title, Theme.Semi(10f), Theme.Text, 62, y);
        sub.Set(subText, Theme.Ui(8.5f), Theme.Muted, 62, y + 21);
        card.Controls.AddRange([tile, l, sub]);
        if (right != null)
        {
            right.Location = new Point(CW - 16 - right.Width, y + 10);
            card.Controls.Add(right);
        }
    }

    private static Separator Sep(int y) { var s = new Separator(); s.SetBounds(16, y, CW - 32, 1); return s; }

    private void BuildVoicePage()
    {
        var page = NewPage();
        var card = new Card();
        card.SetBounds(0, 0, CW, 258);

        _agcSwitch.Checked = _settings.VoiceAgc;
        SettingRow(card, 16, Glyphs.Volume, Theme.Voice, "Gain automatique", new Label(),
                   "Remonte et stabilise ta voix", _agcSwitch);
        card.Controls.Add(Sep(66));

        // Anti-bruits IA (RNNoise) : la jauge montre la probabilité de voix, le curseur la sévérité
        _denSwitch.Checked = _settings.VoiceDenoise;
        SettingRow(card, 80, Glyphs.Robot, Theme.Voice, "Anti-bruits (IA)", _denSub, "", _denSwitch);
        _denSlider.SetBounds(52, 124, CW - 52 - 8, 28);
        _denSlider.Maximum = 95;
        _denSlider.FillAccent = false;
        _denSlider.AccentColor = Theme.Voice;
        _denSlider.Value = Math.Clamp(_settings.DenoiseStrictness, 0, 95);
        card.Controls.Add(_denSlider);
        _tips.SetToolTip(_denSlider, "Sévérité : plus à droite = coupe plus de bruits, mais exige une voix plus nette.\nLa jauge montre la probabilité de voix détectée.");
        card.Controls.Add(Sep(164));

        _gateSwitch.Checked = _settings.VoiceGate;
        SettingRow(card, 178, Glyphs.Filter, Theme.Voice, "Porte de bruit", _gateSub, "", _gateSwitch);
        _gateSlider.SetBounds(52, 222, CW - 52 - 8, 28);
        _gateSlider.Maximum = 50; // -70 dB … -20 dB
        _gateSlider.FillAccent = false;
        _gateSlider.AccentColor = Theme.Voice;
        _gateSlider.Value = Math.Clamp(_settings.GateThresholdDb, -70, -20) + 70;
        card.Controls.Add(_gateSlider);
        _tips.SetToolTip(_gateSlider, "Seuil : place-le juste au-dessus du bruit de fond.\nLa jauge montre ton niveau ; bleue quand ta voix passe.");

        _agcSwitch.CheckedChanged += (_, _) => VoiceChanged();
        _gateSwitch.CheckedChanged += (_, _) => VoiceChanged();
        _gateSlider.ValueChanged += (_, _) => VoiceChanged();
        _denSwitch.CheckedChanged += (_, _) => VoiceChanged();
        _denSlider.ValueChanged += (_, _) => VoiceChanged();
        page.Controls.Add(card);
        UpdateGateLabel();
    }

    private void BuildMicsPage()
    {
        var page = NewPage();
        var card = new Card();
        card.SetBounds(0, 0, CW, 262);

        SettingRow(card, 16, Glyphs.Mic, Theme.Voice, "Micro par défaut", new Label(),
                   "Repris automatiquement dès qu'il est branché", null);
        _defaultCombo.SetBounds(16, 58, CW - 32, 36);
        SettingRow(card, 104, Glyphs.Sync, Theme.Voice, "Utilisé maintenant", new Label(),
                   "Change tout de suite le micro envoyé", null);
        _micCombo.SetBounds(16, 146, CW - 32, 36);
        _micLevel.SetBounds(17, 188, CW - 34, 6);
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

        _tips.SetToolTip(_defaultCombo, "Clic droit pour oublier un ancien micro.");
        card.Controls.AddRange([_defaultCombo, _micCombo, _micLevel, Sep(206)]);

        // Tester le micro : on entend ce que Discord reçoit (pas mémorisé, toujours coupé au lancement)
        SettingRow(card, 218, Glyphs.Headphone, Theme.Voice, "Tester le micro", _monitorSub, "", _monitorSwitch);
        _monitorSwitch.CheckedChanged += (_, _) => MonitorChanged();
        _tips.SetToolTip(_monitorSwitch, "Tu entends exactement ce que recevrait Discord : ta voix (après anti-bruits,\n" +
                                         "porte et gain) + la musique quand elle est activée.\n" +
                                         "Pendant le test, Discord ne t'entend plus (il reçoit du silence).\n" +
                                         "Mets un casque : avec des haut-parleurs, ça larsenne.");

        // Sous-option (mémorisée) : baisser l'application source pendant le test, pour n'entendre que la version Discord
        _duckLabel.Set("", Theme.Ui(8.5f), Theme.Text, 62, 268);
        _duckSwitch.Checked = _settings.MuteSpotifyWhileTesting;
        _duckSwitch.Location = new Point(CW - 16 - _duckSwitch.Width, 266);
        _duckSwitch.CheckedChanged += (_, _) =>
        {
            _settings.MuteSpotifyWhileTesting = _duckSwitch.Checked;
            _settings.Save();
            ApplySourceDuck();
        };
        string duckTip = "Pendant le test, l'application source est baissée de 60 dB dans le mélangeur de volume Windows :\n" +
                         "tu n'entends plus que la musique telle que Discord la reçoit (SpotiMic la remonte d'autant).\n" +
                         "Son volume est remis dès que le test s'arrête.";
        _tips.SetToolTip(_duckSwitch, duckTip);
        _tips.SetToolTip(_duckLabel, duckTip);
        card.Controls.AddRange([_duckLabel, _duckSwitch]);
        card.Height = 298;
        page.Controls.Add(card);
        UpdateMonitorSub();
    }

    // ---------- Tester le micro (écoute de sa voix) ----------

    private readonly ToggleSwitch _monitorSwitch = new();
    private readonly Label _monitorSub = new();

    private void MonitorChanged()
    {
        _engine.SetMonitor(_monitorSwitch.Checked);
        if (_monitorSwitch.Checked && _engine.MonitorError != null && !Program.Preview)
        {
            string err = _engine.MonitorError;
            _monitorSwitch.Checked = false; // rappelle MonitorChanged → coupe
            string shortErr = err.Contains("câble virtuel") ? "ta sortie Windows est le câble" : err;
            if (shortErr.Length > 34) shortErr = shortErr[..33] + "…";
            (_monitorSub.Text, _monitorSub.ForeColor) = ("Impossible : " + shortErr, Theme.Error);
            _tips.SetToolTip(_monitorSub, err);
            return;
        }
        UpdateMonitorSub();
        ApplySourceDuck();
    }

    // ---------- Baisser l'application source pendant le test ----------

    private readonly ToggleSwitch _duckSwitch = new();
    private readonly Label _duckLabel = new();
    private readonly SourceDucker _ducker = new();

    /// <summary>
    /// Baisse/remet l'application source selon l'état du test. Rappelé toutes les 2 s : rattrape une application relancée
    /// pendant le test, et remet le volume s'il était resté baissé (arrêt brutal de SpotiMic, application fermée au moment
    /// de la remise…).
    /// </summary>
    private void ApplySourceDuck()
    {
        if (Program.Preview) return;
        string app = _settings.SourceApp;
        var saved = _settings.VolumesBeforeTest;
        bool want = _monitorSwitch.Checked && _duckSwitch.Checked && _engine.MonitorDevice != null;
        if (want)
        {
            if (_ducker.Duck(app, saved.TryGetValue(app, out float known) ? known : null) && _ducker.OriginalVolume is float orig)
            {
                saved[app] = orig; // noté sur disque : remis même après un plantage
                _settings.Save();
            }
            // Compensation seulement si l'application a bien été baissée (sinon la musique serait ×1000)
            _engine.SetSourceCompensation(_ducker.DuckedCount > 0 ? 1f / SourceDucker.Factor : 1f);
        }
        else StopSourceDuck();

        foreach (var (name, volume) in saved.ToList())
        {
            if (want && name == app || !SourceDucker.RestoreLowSessions(name, volume)) continue;
            saved.Remove(name);
            _settings.Save();
        }
    }

    private void StopSourceDuck()
    {
        if (!_ducker.Active) return;
        _engine.SetSourceCompensation(1f); // d'abord : jamais de ×1000 sur une application remise à fond
        _ducker.Restore();
    }

    // ---------- Application source de la musique (réglage avancé) ----------

    private readonly DarkCombo _sourceCombo = new();

    /// <summary>Applis proposées : Spotify, celle choisie, et celles qui ont ouvert une sortie audio.</summary>
    private void FillSources()
    {
        ProcessTree tree;
        List<AudioApp> apps;
        try { tree = ProcessTree.Snapshot(); apps = SourceApps.List(tree); }
        catch { return; } // on garde la liste précédente
        foreach (var (id, name) in new[] { (_settings.SourceApp, _settings.SourceName), ("Spotify", "Spotify") })
        {
            var known = apps.Find(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (known != null) apps.Remove(known);
            apps.Insert(0, new AudioApp(id, name, known?.Playing ?? false));
        }

        bool was = _loading;
        _loading = true; // pas d'événement « choix changé » pendant le remplissage
        try
        {
            Color off = Theme.Blend(Theme.Muted, Theme.Card, 0.55f);
            SetItems(_sourceCombo, apps.DistinctBy(a => a.Id, StringComparer.OrdinalIgnoreCase)
                .Select(a => new ComboRow(a.Id, a.Label, null, a.Playing ? Theme.Accent : off,
                                          Dim: !a.Playing && tree.Roots(a.Id).Count == 0)).ToList(), _settings.SourceApp);
        }
        finally { _loading = was; }
    }

    private void SourceChanged()
    {
        if (_loading || _sourceCombo.SelectedItem is not ComboRow r || r.Id == _settings.SourceApp) return;
        SetSource(r.Id, r.Title);
    }

    private void SetSource(string app, string name)
    {
        StopSourceDuck(); // l'ancienne application retrouve son volume
        (_settings.SourceApp, _settings.SourceName) = (app, name);
        _settings.Save();
        ApplySource();
        ApplySourceDuck();
    }

    /// <summary>Applique la source au moteur et aux textes qui la nomment.</summary>
    private void ApplySource()
    {
        string name = _settings.SourceName;
        _engine.SetSource(_settings.SourceApp, name);
        _hero.Source = name;
        _duckLabel.Text = $"Baisser {(name.Length > 24 ? name[..23] + "…" : name)} pendant le test";
        FillSources();
    }

    private void UpdateMonitorSub()
    {
        (_monitorSub.Text, _monitorSub.ForeColor) = _monitorSwitch.Checked
            ? ("Discord ne t'entend pas · " + Short(_engine.MonitorDevice ?? "sortie de Windows"), Theme.Warn)
            : ("Entends ce que reçoit Discord · avec un casque", Theme.Muted);
        _tips.SetToolTip(_monitorSub, _engine.MonitorDevice ?? "");
    }

    private void BuildDiscordPage()
    {
        var page = NewPage();
        var card = new Card();
        card.SetBounds(0, 0, CW, 216);
        SettingRow(card, 16, Glyphs.Headset, Theme.Accent, "Dans Discord", new Label(),
                   "Paramètres → Voix et vidéo", null);

        var lIn = new Label().Set("Périphérique d'entrée", Theme.Ui(8.5f), Theme.Muted, 16, 62);
        var field = new Card { BackColor = Theme.Raised, Radius = 8, BorderColor = Theme.Raised };
        field.SetBounds(16, 82, CW - 32, 38);
        _discordHint.Set("", Theme.Semi(9.5f), Theme.Accent, 12, 10);
        _discordHint.BackColor = Theme.Raised;
        _discordHint.AutoSize = false;
        _discordHint.AutoEllipsis = true;
        _discordHint.SetBounds(12, 9, field.Width - 12 - 40, 20);
        _copyBtn.Glyph = Glyphs.Copy;
        _copyBtn.SetBounds(field.Width - 4 - 32, 3, 32, 32);
        _tips.SetToolTip(_copyBtn, "Copier le nom");
        _copyBtn.Click += (_, _) => CopyCableName();
        field.Controls.AddRange([_discordHint, _copyBtn]);
        card.Controls.AddRange([lIn, field]);

        string[] steps =
        [
            "Suppression du bruit (Krisp) : désactivée",
            "Annulation d'écho et gain automatique : désactivés",
            "Sensibilité d'entrée : manuelle, seuil bas",
        ];
        for (int i = 0; i < steps.Length; i++)
        {
            int y = 134 + i * 24;
            var n = new Label().Set($"{i + 1}.", Theme.Semi(8.5f), Theme.Faint, 16, y);
            var l = new Label().Set(steps[i], Theme.Ui(8.5f), Theme.Muted, 34, y);
            card.Controls.AddRange([n, l]);
        }
        page.Controls.Add(card);
    }

    private void BuildAppPage()
    {
        var page = NewPage();
        var app = new Card();
        app.SetBounds(0, 0, CW, 296);

        // Raccourci global : clic sur le champ puis la combinaison voulue
        _hotkeyBox.Value = _settings.Hotkey;
        SettingRow(app, 12, Glyphs.Keyboard, Theme.Accent, "Raccourci", _hotkeySub, "", _hotkeyBox);
        _hotkeyBox.Top = 12 + 4; // centré sur la tuile d'icône
        _hotkeyBox.RecordingChanged += (_, _) => HotkeyRecordingChanged();
        _hotkeyBox.HotkeyChosen += (_, hk) => ChangeHotkey(hk);
        _tips.SetToolTip(_hotkeyBox, "Clique puis appuie sur la combinaison voulue.\nÉchap : annuler · Suppr : aucun raccourci");
        app.Controls.Add(Sep(62));

        // Lancer avec Windows (en fond, sans fenêtre) — l'état vient du registre, pas de settings.json
        _startupSwitch.Checked = !Program.Preview && StartupManager.IsEnabled(StartupName, Application.ExecutablePath);
        _startupSwitch.CheckedChanged += (_, _) => SetStartup(_startupSwitch.Checked);
        SettingRow(app, 70, Glyphs.Power, Theme.Accent, "Lancer avec Windows", new Label(),
                   "En fond, juste l'icône près de l'horloge", _startupSwitch);
        app.Controls.Add(Sep(120));

        // Avancé : capter une autre application que Spotify
        _sourceCombo.Size = new Size(204, 36);
        SettingRow(app, 128, Glyphs.Music, Theme.Accent, "Source du son", new Label(), "Avancé · app captée", _sourceCombo);
        _sourceCombo.Top = 128 + 2;
        _sourceCombo.DropDown += (_, _) => FillSources();
        _sourceCombo.SelectedIndexChanged += (_, _) => SourceChanged();
        _tips.SetToolTip(_sourceCombo, "Application dont le son est envoyé à Discord (Spotify par défaut).\n" +
                                       "Elle n'est pas dans la liste ? Lance un son dedans, puis rouvre la liste.\n" +
                                       "Un navigateur est capté en entier : tous ses onglets sont envoyés.");
        app.Controls.Add(Sep(178));

        // Tout remettre par défaut : 1er clic = demande de confirmation, 2ᵉ clic = c'est fait
        _resetBtn.Text = "Réinitialiser";
        SettingRow(app, 186, Glyphs.Reset, Theme.Warn, "Réglages par défaut", _resetSub, "", _resetBtn);
        _resetBtn.Top = 186 + 4;
        _resetBtn.Click += (_, _) => ResetClicked();
        _resetBtn.LostFocus += (_, _) => { if (_resetBtn.Danger) ResetIdle(); };
        _resetTimer.Tick += (_, _) => ResetIdle();
        _tips.SetToolTip(_resetBtn, "Volumes, options de ta voix, raccourci, source du son et micro par défaut.\n" +
                                    "L'historique des micros, « Lancer avec Windows » et Macro Deck sont conservés.");
        app.Controls.Add(Sep(236));

        // Macro Deck : état en direct et actions sur un deck (téléphone, tablette…)
        _deckSwitch.Checked = _settings.MacroDeckEnabled;
        _deckSwitch.CheckedChanged += (_, _) => SetDeckEnabled(_deckSwitch.Checked);
        SettingRow(app, 244, Glyphs.Phone, Theme.Voice, "Macro Deck", _deckSub, "", _deckSwitch);
        _tips.SetToolTip(_deckSwitch, "Montre sur ton deck si la musique est envoyée et si ta voix passe,\n" +
                                      "et ajoute les actions « Basculer / Activer / Couper la musique ».\n" +
                                      "La 1ʳᵉ fois, Macro Deck demande d'approuver SpotiMic.");
        page.Controls.Add(app);
        UpdateHotkeySub();
        ResetIdle();
    }

    // ---------- Macro Deck ----------

    private readonly ToggleSwitch _deckSwitch = new();
    private readonly Label _deckSub = new();
    private string? _deckError;

    private void SetDeckEnabled(bool on)
    {
        _settings.MacroDeckEnabled = on;
        _settings.Save();
        if (Program.Preview) { UpdateDeckSub(); return; }
        if (on) StartDeck();
        else _deck.Stop();
        UpdateDeckSub();
    }

    private void StartDeck()
    {
        try { _deck.Start(); _deckError = null; }
        catch (Exception ex) { _deckError = ex.Message; }
    }

    private void UpdateDeckSub()
    {
        if (_deckSub.IsDisposed) return;
        (_deckSub.Text, _deckSub.ForeColor) =
            !_settings.MacroDeckEnabled ? ("Désactivé", Theme.Muted)
            : _deckError != null ? ("Erreur : " + _deckError, Theme.Warn)
            : _deck.Connected ? ("Connecté ✓", Theme.Accent)
            : ("En attente de Macro Deck…", Theme.Muted);
        _tips.SetToolTip(_deckSub, _deck.Connected || !_settings.MacroDeckEnabled ? "" :
            "Lance Macro Deck. La 1ʳᵉ fois, approuve SpotiMic dans sa fenêtre.");
    }

    /// <summary>État de SpotiMic pour Macro Deck — appelé depuis un thread du pool, pas de contrôle touché ici.</summary>
    private LinkState ReadLinkState()
    {
        var v = _engine.Voice;
        float db = v?.LevelDb ?? -90f;
        float voice = Math.Clamp((db + 70f) / 60f, 0f, 1f);
        // Même règle que la carte du haut : la voix passe si la porte ET l'anti-bruits sont ouverts
        bool voiceSent = v != null
                         && (v.GateOpen || !_settings.VoiceGate)
                         && (!_settings.VoiceDenoise || (_engine.Denoiser?.VoiceGateOpen ?? false))
                         && voice > 0.02f;
        float music = Math.Clamp((_engine.MusicLevelDb + 60f) / 50f, 0f, 1f);
        bool on = _musicOn;
        return new LinkState(_engine.IsRunning, _engine.SourceAttached, on, voiceSent,
                             on ? (int)MathF.Round(music * 100) : 0, (int)MathF.Round(voice * 100), _settings.MicVolume);
    }

    /// <summary>Musique ON/OFF demandée depuis le deck : appliquée sur le thread de l'interface.</summary>
    private Task SetMusicFromDeck(bool on)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!IsHandleCreated || IsDisposed) { done.SetResult(); return done.Task; }
        BeginInvoke(() =>
        {
            if (_musicOn != on) ApplyToggle(on);
            done.TrySetResult();
        });
        return done.Task;
    }

    /// <summary>Curseur « Ta voix » bougé depuis le deck : passe par le curseur de la fenêtre (qui enregistre et applique).</summary>
    private Task SetMicVolumeFromDeck(int volume)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!IsHandleCreated || IsDisposed) { done.SetResult(); return done.Task; }
        BeginInvoke(() =>
        {
            _micVol.Value = Math.Clamp(volume, 0, _micVol.Maximum);
            done.TrySetResult();
        });
        return done.Task;
    }

    // ---------- Réglages par défaut ----------

    private readonly TextButton _resetBtn = new();
    private readonly Label _resetSub = new();
    private readonly System.Windows.Forms.Timer _resetTimer = new() { Interval = 4000 };

    private void ResetClicked()
    {
        _resetTimer.Stop();
        if (!_resetBtn.Danger)
        {
            _resetBtn.Danger = true;
            _resetBtn.Text = "Confirmer";
            (_resetSub.Text, _resetSub.ForeColor) = ("Clique encore pour confirmer", Theme.Warn);
            _resetTimer.Start();
            return;
        }
        ResetSettings();
        ResetIdle();
        (_resetSub.Text, _resetSub.ForeColor) = ("Réglages par défaut rétablis ✓", Theme.Accent);
        _resetTimer.Start();
    }

    private void ResetIdle()
    {
        _resetTimer.Stop();
        _resetBtn.Danger = false;
        _resetBtn.Text = "Réinitialiser";
        (_resetSub.Text, _resetSub.ForeColor) = ("Volumes, voix, raccourci, source, micro", Theme.Muted);
    }

    /// <summary>
    /// Remet les valeurs d'usine en passant par les contrôles (chacun enregistre et applique son réglage).
    /// L'historique des micros, le câble et le lancement avec Windows ne bougent pas.
    /// </summary>
    private void ResetSettings()
    {
        var d = new Settings();
        _musicVol.Value = d.MusicVolume;
        _micVol.Value = d.MicVolume;
        _agcSwitch.Checked = d.VoiceAgc;
        _gateSwitch.Checked = d.VoiceGate;
        _gateSlider.Value = d.GateThresholdDb + 70;
        _denSwitch.Checked = d.VoiceDenoise;
        _denSlider.Value = d.DenoiseStrictness;
        VoiceChanged();
        _duckSwitch.Checked = d.MuteSpotifyWhileTesting;
        if (_settings.SourceApp != d.SourceApp) SetSource(d.SourceApp, d.SourceName);

        if (_settings.Hotkey != d.Hotkey) ChangeHotkey(d.Hotkey); // signale lui-même s'il est déjà pris

        if ((_settings.DefaultMicId ?? "") != "")
        {
            _settings.DefaultMicId = ""; // micro de Windows
            _settings.Save();
            _lastDefaultTarget = null;   // on y passe tout de suite
            CheckDevices(forceRefresh: true);
        }
    }

    private readonly System.Windows.Forms.Timer _copiedTimer = new() { Interval = 1600 };

    private void CopyCableName()
    {
        if (string.IsNullOrEmpty(_discordHint.Text) || _discordHint.Text == "câble introuvable") return;
        try { Clipboard.SetText(_discordHint.Text); } catch { return; }
        _copyBtn.Glyph = Glyphs.Check;
        _copyBtn.GlyphColor = Theme.Accent;
        _tips.SetToolTip(_copyBtn, "Copié !");
        _copiedTimer.Tick -= ResetCopy;
        _copiedTimer.Tick += ResetCopy;
        _copiedTimer.Stop(); _copiedTimer.Start();
    }

    private void ResetCopy(object? sender, EventArgs e)
    {
        _copiedTimer.Stop();
        _copyBtn.Glyph = Glyphs.Copy;
        _copyBtn.GlyphColor = Theme.Muted;
        _tips.SetToolTip(_copyBtn, "Copier le nom");
    }

    // ---------- Mesures en direct (visualiseur, jauges) ----------

    private readonly Random _rng = new();

    private void UpdateMeters()
    {
        if (!Visible || WindowState == FormWindowState.Minimized) return;
        float music, voice, voiceProb, gateLevel;
        bool denOpen, gateOpen;

        if (Program.Preview)
        {
            // Aperçu sans audio : signal synthétique pour voir l'interface vivre
            double t = Environment.TickCount64 / 1000.0;
            music = (float)(0.5 + 0.22 * Math.Sin(t * 7.1) * Math.Sin(t * 1.7) + 0.18 * _rng.NextDouble());
            bool talking = t % 5 < 2.6;
            voice = talking ? (float)(0.45 + 0.35 * Math.Abs(Math.Sin(t * 9)) * _rng.NextDouble()) : (float)(0.08 * _rng.NextDouble());
            gateOpen = denOpen = talking;
            voiceProb = talking ? 0.8f + 0.15f * (float)_rng.NextDouble() : 0.1f * (float)_rng.NextDouble();
            gateLevel = voice * 0.9f;
        }
        else
        {
            music = Math.Clamp((_engine.MusicLevelDb + 60f) / 50f, 0f, 1f);
            float db = _engine.Voice?.LevelDb ?? -90f;
            voice = Math.Clamp((db + 70f) / 60f, 0f, 1f);
            gateLevel = Math.Clamp((db + 70f) / 50f, 0f, 1f);
            gateOpen = _engine.Voice?.GateOpen ?? false;
            voiceProb = _engine.Denoiser?.VoiceProbability ?? 0;
            denOpen = _engine.Denoiser?.VoiceGateOpen ?? false;
        }
        // Ta voix passe vraiment quand la porte ET l'anti-bruits sont ouverts
        bool voiceSent = (gateOpen || !_gateSwitch.Checked) && (!_denSwitch.Checked || denOpen) && voice > 0.02f;

        _hero.Push(music, _musicOn, voice, voiceSent);
        _musicVol.Level = music * Math.Min(1f, _musicVol.Value / 100f);
        _musicVol.LevelActive = _musicOn;
        _micVol.Level = voice;
        _micVol.LevelActive = voiceSent;
        _micLevel.Level = voice;
        _micLevel.Active = voiceSent;

        _gateSlider.Level = gateLevel;
        _gateSlider.LevelActive = gateOpen;
        _denSlider.Level = Math.Clamp(voiceProb / 0.95f, 0f, 1f);
        _denSlider.LevelActive = _denSwitch.Checked && denOpen;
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
        float s = DeviceDpi / 96f;
        foreach (var (lbl, v) in new[] { (_musicPct, _musicVol.Value), (_micPct, _micVol.Value) })
        {
            lbl.Text = $"{v} %";
            lbl.ForeColor = v > 100 ? Theme.Warn : Theme.Text;
            if (lbl.Parent != null) lbl.Left = lbl.Parent.Width - (int)(18 * s) - lbl.PreferredWidth;
        }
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
        string full = s.Replace(" ✔", "");
        bool error = s.StartsWith("Erreur", StringComparison.OrdinalIgnoreCase) || s.Contains("déjà utilisé");
        (_status.Text, _status.DotColor) =
            error ? (full, Theme.Error) :
            s.Contains("non détecté") ? ("En attente de " + _settings.SourceName, Theme.Warn) :
            s.Contains("détecté") ? (_settings.SourceName + " connecté", Theme.Accent) :
            s.StartsWith("Actif (") ? ("Actif · sans anti-bruits", Theme.Warn) :
            s.StartsWith("Actif") ? ("Audio actif", Theme.Voice) :
            (full, Theme.Muted);
        _tips.SetToolTip(_status, full);
    }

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
            if (MicPolicy.NeedsRestart(current, wantOut, _engine.MicId, _engine.OutputId, _engine.IsHealthy))
                RestartEngine();
        }

        if (forceRefresh || devicesChanged || changed || _firstCheck) FillMicLists(connected);
        if (devicesChanged || _firstCheck) UpdateDiscordHint();
        _firstCheck = false;

        ApplySourceDuck();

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
            var rows = new List<ComboRow>
            {
                new("", WindowsMicTitle, winId != null && connected.TryGetValue(winId, out var wn) ? "→ " + Short(wn) : "aucun",
                    Theme.Muted),
            };
            foreach (var k in _settings.KnownMics
                         .OrderByDescending(k => connected.ContainsKey(k.Id)).ThenByDescending(k => k.LastSeen))
            {
                rows.Add(connected.ContainsKey(k.Id)
                    ? new ComboRow(k.Id, k.Name, k.Id == used ? "utilisé" : "branché", Theme.Accent,
                                 Glow: k.Id == used, DetailColor: k.Id == used ? Theme.Accent : null)
                    : new ComboRow(k.Id, k.Name, k.LastSeen == default ? "débranché" : "vu " + Ago(k.LastSeen), off, Dim: true));
            }
            SetItems(_defaultCombo, rows, def);

            // « Utilisé maintenant » : les micros branchés
            string? target = DefaultTarget(connected);
            var now = connected.OrderBy(c => c.Value).Select(c => new ComboRow(c.Key, c.Value,
                    def != "" && c.Key == target ? "par défaut" : null,
                    c.Key == used ? Theme.Accent : off, Glow: c.Key == used)).ToList();
            SetItems(_micCombo, now, used);

            _routeMic = used != null && connected.TryGetValue(used, out var un) ? Short(un) : "";
            UpdateRoute();

        }
        finally { _loading = was; }
    }

    private static void SetItems(ComboBox cb, List<ComboRow> items, string? selectId)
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
        if (_loading || _defaultCombo.SelectedItem is not ComboRow r || r.Id == (_settings.DefaultMicId ?? "")) return;
        _settings.DefaultMicId = r.Id;
        _settings.Save();
        _lastDefaultTarget = null; // s'il est branché, on y passe tout de suite
        BeginInvokeSafe(() => CheckDevices(forceRefresh: true));
    }

    private void CurrentMicChanged()
    {
        if (_loading || _micCombo.SelectedItem is not ComboRow r || r.Id == _settings.MicDeviceId) return;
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
        string? cable = caps.FirstOrDefault(n => suffix != "" && n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                        ?? caps.FirstOrDefault();
        _discordHint.Text = cable ?? "câble introuvable";
        _discordHint.ForeColor = cable != null ? Theme.Accent : Theme.Error;
        _tips.SetToolTip(_discordHint, _discordHint.Text);
        int q = cable?.IndexOf('(') ?? -1;
        _routeCable = cable == null ? "" : q > 0 ? cable[..q].Trim() : cable;
        UpdateRoute();
    }

    private string _routeMic = "", _routeCable = "";

    private void UpdateRoute()
    {
        _hero.Route = _routeMic == "" ? "" : _routeCable == "" ? _routeMic : $"{_routeMic}  →  {_routeCable}";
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
            if (_monitorSwitch.Checked) UpdateMonitorSub(); // l'écoute suit le nouveau micro
        }
        catch (Exception ex)
        {
            SetStatus("Erreur : " + ex.Message);
        }
    }

    // ---------- Toggle ----------

    private void Toggle() => ApplyToggle(!_musicOn);

    private void ApplyToggle(bool on)
    {
        _musicOn = on;
        _engine.SetMusicEnabled(on);
        UpdateUi();
    }

    private void UpdateUi()
    {
        _hero.On = _musicOn;
        Invalidate(new Rectangle(0, 0, 130 * DeviceDpi / 96, TitleH * DeviceDpi / 96)); // voyant du titre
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
            _monitorSwitch.Checked = false; // pas d'écoute oubliée une fois la fenêtre cachée
            Hide();
            return;
        }
        _monitorSwitch.Checked = false; // arrête le test et remet le volume de l'application source
        _settings.Save();
        UnregisterHotKey(Handle, HotkeyId);
        _deck.Dispose();
        _engine.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        base.OnFormClosing(e);
    }

    private void BeginInvokeSafe(Action a)
    {
        if (IsHandleCreated && !IsDisposed) BeginInvoke(a);
    }

    // ---------- Fenêtre sans cadre (Windows 11 : ombre, coins arrondis, ancrage) + raccourci global ----------

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int on = 1;
        DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int));           // DWMWA_USE_IMMERSIVE_DARK_MODE
        int round = 2;
        DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));        // DWMWA_WINDOW_CORNER_PREFERENCE = arrondi
        int border = Theme.Border.R | (Theme.Border.G << 8) | (Theme.Border.B << 16);
        DwmSetWindowAttribute(Handle, 34, ref border, sizeof(int));       // DWMWA_BORDER_COLOR
        int caption = Theme.Bg.R | (Theme.Bg.G << 8) | (Theme.Bg.B << 16);
        DwmSetWindowAttribute(Handle, 35, ref caption, sizeof(int));      // DWMWA_CAPTION_COLOR

        // Toute la fenêtre devient zone cliente : on recalcule le cadre puis on fixe la taille exacte
        SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, SWP_FRAMECHANGED | SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        float s = DeviceDpi / 96f;
        var size = new Size((int)Math.Round(W * s), (int)Math.Round(H * s));
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Bounds = new Rectangle(area.X + (area.Width - size.Width) / 2,
                               area.Y + Math.Max(0, (area.Height - size.Height) / 2), size.Width, size.Height);

        if (!RegisterHotkey(_settings.Hotkey))
            BeginInvokeSafe(() =>
            {
                _hotkeyError = "Déjà pris par une autre app";
                UpdateHotkeySub();
                SetStatus($"Erreur : raccourci {string.Join("+", Hotkey.DisplayParts(_settings.Hotkey))} déjà utilisé");
            });
    }

    // ---------- Raccourci global ----------

    /// <summary>Enregistre le raccourci auprès de Windows ("" = aucun). False si une autre app l'a déjà.</summary>
    private bool RegisterHotkey(string hk)
    {
        if (Program.Preview || !IsHandleCreated) return true;
        UnregisterHotKey(Handle, HotkeyId);
        if (!Hotkey.TryParse(hk, out uint mods, out uint vk)) return true; // vide ou illisible : pas de raccourci
        return RegisterHotKey(Handle, HotkeyId, mods | MOD_NOREPEAT, vk);
    }

    /// <summary>Pendant la capture, on libère le raccourci actuel pour pouvoir le retaper.</summary>
    private void HotkeyRecordingChanged()
    {
        if (_hotkeyBox.Recording) { if (!Program.Preview) UnregisterHotKey(Handle, HotkeyId); }
        else RegisterHotkey(_settings.Hotkey);
        UpdateHotkeySub();
    }

    private void ChangeHotkey(string hk)
    {
        if (!RegisterHotkey(hk))
        {
            RegisterHotkey(_settings.Hotkey); // on garde l'ancien
            _hotkeyBox.Flash("Déjà pris par une autre app");
            return;
        }
        _settings.Hotkey = hk;
        _settings.Save();
        _hotkeyBox.Value = hk;
        _hero.Hotkey = hk;
        _hero.Invalidate();
        if (_hotkeyError != null)
        {
            _hotkeyError = null;
            if (_status.Text.Contains("raccourci")) SetStatus(_engineStatus); // efface l'erreur affichée au démarrage
        }
        UpdateHotkeySub();
    }

    private void UpdateHotkeySub()
    {
        (_hotkeySub.Text, _hotkeySub.ForeColor) =
            _hotkeyBox.Recording ? ("Échap : annuler · Suppr : aucun", Theme.Accent) :
            _hotkeyError != null ? (_hotkeyError, Theme.Error) :
            _settings.Hotkey == "" ? ("Aucun · clic sur l'icône ou la carte", Theme.Muted) :
            ("Musique ON/OFF, même en jeu", Theme.Muted);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        Theme.Smooth(g);
        float s = DeviceDpi / 96f;
        // Logo : pastille avec la note, verte quand la musique est envoyée
        var logo = new RectangleF(18 * s, 15 * s, 24 * s, 24 * s);
        using (var p = Theme.Round(logo, 7 * s))
        using (var b = new SolidBrush(_musicOn ? Theme.Accent : Theme.Raised))
            g.FillPath(b, p);
        using (var f = Theme.Icons(10f))
            Theme.Glyph(g, Glyphs.Music, f, new RectangleF(logo.X, logo.Y + 1 * s, logo.Width, logo.Height), _musicOn ? Theme.Bg : Theme.Muted);
        using (var f = Theme.Display(11.5f, FontStyle.Bold))
            TextRenderer.DrawText(g, "SpotiMic", f, new Rectangle((int)(50 * s), (int)(12 * s), (int)(90 * s), (int)(30 * s)),
                Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_NCCALCSIZE when m.WParam != IntPtr.Zero:
                m.Result = IntPtr.Zero; // pas de cadre ni de barre de titre Windows
                return;
            case WM_NCHITTEST:
                base.WndProc(ref m);
                if (m.Result == HTCLIENT)
                {
                    var p = PointToClient(new Point((short)(m.LParam.ToInt64() & 0xFFFF), (short)((m.LParam.ToInt64() >> 16) & 0xFFFF)));
                    if (p.Y < TitleH * DeviceDpi / 96) m.Result = HTCAPTION; // la barre du haut déplace la fenêtre
                }
                return;
            case WM_HOTKEY when m.WParam.ToInt32() == HotkeyId:
                Toggle();
                break;
        }
        base.WndProc(ref m);
    }

    private const int WM_HOTKEY = 0x0312, WM_NCCALCSIZE = 0x0083, WM_NCHITTEST = 0x0084;
    private static readonly IntPtr HTCLIENT = 1, HTCAPTION = 2;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    // ---------- Icônes générées (barre des tâches, zone de notification) ----------

    private static Icon MakeIcon(bool on)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            var r = new RectangleF(1, 1, 30, 30);
            using (var b = new SolidBrush(on ? Theme.Accent : Color.FromArgb(100, 106, 118))) g.FillEllipse(b, r);
            using var f = Theme.Icons(13f);
            Theme.Glyph(g, Glyphs.Music, f, new RectangleF(0, 1, 32, 32), on ? Theme.Bg : Color.White);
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
        l.Font = Theme.Semi(10f); l.AutoSize = true; l.BackColor = Theme.Card;
        l.Location = new Point(right - 50, y);
        return l;
    }
}
