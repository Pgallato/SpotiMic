using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace SpotiMic.UI;

/// <summary>Base des contrôles dessinés à la main : double buffer, fond = couleur du parent.</summary>
public abstract class PaintedControl : Control
{
    protected PaintedControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
    }

    protected Color ParentBg => Parent?.BackColor ?? Theme.Bg;
    protected float S => DeviceDpi / 96f;

    /// <summary>Petit moteur d'animation : appelle <paramref name="step"/> ~60 fois/s tant qu'il renvoie true.</summary>
    protected System.Windows.Forms.Timer Animator(Func<bool> step)
    {
        var t = new System.Windows.Forms.Timer { Interval = 15 };
        t.Tick += (_, _) => { if (!step()) t.Stop(); Invalidate(); };
        Disposed += (_, _) => t.Dispose();
        return t;
    }

    protected static float Approach(float v, float target, float k)
    {
        float n = v + (target - v) * k;
        return Math.Abs(n - target) < 0.004f ? target : n;
    }
}

/// <summary>Panneau à coins arrondis avec un filet fin.</summary>
public class Card : Panel
{
    private Color _border = Theme.Border;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color BorderColor { get => _border; set { _border = value; Invalidate(); } }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float Radius { get; set; } = 12;

    public Card()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Bg);
        Theme.Smooth(g);
        using var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Radius * DeviceDpi / 96f);
        using (var fill = new SolidBrush(BackColor)) g.FillPath(fill, path);
        using var pen = new Pen(_border, 1f);
        g.DrawPath(pen, path);
    }
}

/// <summary>Fine ligne de séparation.</summary>
public class Separator : Control
{
    public Separator() { Height = 1; BackColor = Theme.Border; }
}

/// <summary>Interrupteur animé façon Windows 11 (contour quand OFF, plein quand ON).</summary>
public class ToggleSwitch : PaintedControl
{
    private bool _checked, _hover;
    private float _pos;
    private readonly System.Windows.Forms.Timer _anim;

    public event EventHandler? CheckedChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            if (IsHandleCreated && Visible) _anim.Start(); else { _pos = value ? 1 : 0; Invalidate(); }
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public ToggleSwitch()
    {
        SetStyle(ControlStyles.Selectable, true);
        Size = new Size(40, 20);
        Cursor = Cursors.Hand;
        _anim = Animator(() =>
        {
            _pos = Approach(_pos, _checked ? 1 : 0, 0.25f);
            return _pos != (_checked ? 1 : 0);
        });
    }

    protected override void OnClick(EventArgs e) { Focus(); Checked = !Checked; base.OnClick(e); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space) Checked = !Checked; base.OnKeyDown(e); }
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(ParentBg);
        Theme.Smooth(g);
        float t = Theme.Ease(_pos);
        float dim = Enabled ? 1f : 0.45f;
        Color F(Color c) => Theme.Blend(ParentBg, c, dim);

        var track = new RectangleF(0.75f, 0.75f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.Round(track, track.Height / 2))
        {
            using (var b = new SolidBrush(F(Theme.Blend(_hover ? Theme.Raised : ParentBg, Theme.Accent, t)))) g.FillPath(b, path);
            using var pen = new Pen(F(Theme.Blend(_hover ? Theme.Text : Theme.Muted, Theme.Accent, t)), 1f);
            g.DrawPath(pen, path);
        }

        float h = Height;
        float d = h * (0.5f + 0.1f * t + (_hover ? 0.06f : 0f));
        float cx = h / 2 + (Width - h) * t;
        using var kb = new SolidBrush(F(Theme.Blend(_hover ? Theme.Text : Theme.Muted, Theme.Bg, t)));
        g.FillEllipse(kb, cx - d / 2, h / 2 - d / 2, d, d);
    }
}

/// <summary>Curseur (glisser, molette, flèches) avec vumètre optionnel dans la piste.</summary>
public class ModernSlider : PaintedControl
{
    private int _value, _max = 100;
    private bool _drag, _hover;
    private float _level;

    public event EventHandler? ValueChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Maximum { get => _max; set { _max = Math.Max(1, value); Invalidate(); } }

    /// <summary>Remplit la piste jusqu'au curseur (false pour un seuil).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool FillAccent { get; set; } = true;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color AccentColor { get; set; } = Theme.Accent;

    /// <summary>Niveau live 0..1 affiché dans la piste (montée rapide, descente douce).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float Level
    {
        get => _level;
        set
        {
            value = Math.Clamp(value, 0f, 1f);
            float n = value > _level ? value : _level + (value - _level) * 0.25f;
            if (Math.Abs(n - _level) < 0.002f) return;
            _level = n; Invalidate();
        }
    }

    /// <summary>Vumètre coloré si true (ex. porte ouverte), gris sinon.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool LevelActive { get; set; }

    /// <summary>Repère visuel (ex. 100 %) ; 0 = aucun.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Marker { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => _value;
        set
        {
            int v = Math.Clamp(value, 0, _max);
            if (v == _value) return;
            _value = v; Invalidate(); ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public ModernSlider()
    {
        SetStyle(ControlStyles.Selectable, true);
        Height = 26;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    private float Pad => 11 * S;
    private float Usable => Width - Pad * 2;

    private void SetFromX(int x) => Value = (int)Math.Round((x - Pad) / Usable * _max);

    protected override void OnMouseDown(MouseEventArgs e) { Focus(); _drag = true; SetFromX(e.X); Invalidate(); }
    protected override void OnMouseMove(MouseEventArgs e) { if (_drag) SetFromX(e.X); }
    protected override void OnMouseUp(MouseEventArgs e) { _drag = false; Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); }
    protected override void OnMouseWheel(MouseEventArgs e) => Value += Math.Sign(e.Delta) * 5;
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Left) Value -= 5;
        else if (e.KeyCode == Keys.Right) Value += 5;
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(ParentBg);
        Theme.Smooth(g);
        float dim = Enabled ? 1f : 0.35f;
        Color F(Color c) => Theme.Blend(ParentBg, c, dim);
        float cy = Height / 2f, h = 4 * S;
        float fx = Pad + Usable * _value / _max;

        using (var p = Theme.Round(new RectangleF(Pad, cy - h / 2, Usable, h), h / 2))
        using (var b = new SolidBrush(F(Theme.Track))) g.FillPath(b, p);

        // Vumètre live, un peu plus épais et translucide derrière la piste
        if (_level > 0.005f && Enabled)
        {
            float lw = Math.Max(h, Usable * _level), lh = h + 4 * S;
            using var p = Theme.Round(new RectangleF(Pad, cy - lh / 2, lw, lh), lh / 2);
            using var b = new SolidBrush(LevelActive ? Theme.Alpha(AccentColor, 0.4f) : Theme.Alpha(Theme.Muted, 0.2f));
            g.FillPath(b, p);
        }

        if (FillAccent && fx > Pad + 1)
            using (var p = Theme.Round(new RectangleF(Pad, cy - h / 2, fx - Pad, h), h / 2))
            using (var b = new SolidBrush(F(AccentColor))) g.FillPath(b, p);

        if (Marker > 0 && Marker < _max)
        {
            float mx = Pad + Usable * Marker / _max;
            using var b = new SolidBrush(F(Theme.Alpha(Theme.Text, 0.4f)));
            g.FillEllipse(b, mx - 1.5f * S, cy + h / 2 + 4 * S, 3 * S, 3 * S);
        }

        // Pouce : disque blanc, cœur coloré ; un peu plus grand au survol
        float r = (_hover || _drag || Focused ? 8.5f : 7.5f) * S;
        using (var b = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillEllipse(b, fx - r, cy - r + 1.5f * S, r * 2, r * 2);
        using (var b = new SolidBrush(F(Color.White))) g.FillEllipse(b, fx - r, cy - r, r * 2, r * 2);
        float cr = 3 * S;
        using (var b = new SolidBrush(F(AccentColor))) g.FillEllipse(b, fx - cr, cy - cr, cr * 2, cr * 2);
    }

    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
}

/// <summary>Pastille de statut (point coloré + texte court), alignée à droite.</summary>
public class StatusPill : PaintedControl
{
    private Color _dot = Theme.Muted;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color DotColor { get => _dot; set { _dot = value; Invalidate(); } }

    public StatusPill()
    {
        Font = Theme.Ui(8.5f);
        ForeColor = Theme.Text;
    }

    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(ParentBg);
        Theme.Smooth(g);
        var size = TextRenderer.MeasureText(g, Text, Font);
        float w = Math.Min(Width - 1, size.Width + 28 * S), x = Width - 1 - w;
        using (var p = Theme.Round(new RectangleF(x, 0.5f, w, Height - 1.5f), (Height - 1) / 2f))
        using (var b = new SolidBrush(Theme.Card))
        using (var pen = new Pen(Theme.Border))
        { g.FillPath(b, p); g.DrawPath(pen, p); }
        using (var b = new SolidBrush(_dot)) g.FillEllipse(b, x + 11 * S, Height / 2f - 3.5f * S, 7 * S, 7 * S);
        TextRenderer.DrawText(g, Text, Font, new Rectangle((int)(x + 23 * S), 0, (int)(w - 27 * S), Height), ForeColor,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>Raccourci clavier dessiné en touches plates (« Ctrl » « Alt » « M »).</summary>
public static class Keycaps
{
    /// <summary>Dessine les touches à (x, y) ; renvoie la largeur totale.</summary>
    public static float Draw(Graphics g, string shortcut, Font font, float x, float y, float h)
    {
        float s = g.DpiX / 96f, x0 = x;
        foreach (var key in Hotkey.DisplayParts(shortcut))
        {
            float w = Math.Max(h, g.MeasureString(key, font).Width + 8 * s);
            var cap = new RectangleF(x, y, w, h);
            using (var p = Theme.Round(cap, 5 * s))
            {
                using (var b = new SolidBrush(Theme.Raised)) g.FillPath(b, p);
                using var pen = new Pen(Theme.Track);
                g.DrawPath(pen, p);
            }
            Theme.TextA(g, key, font, cap, Theme.Muted, StringAlignment.Center);
            x += w + 4 * s;
        }
        return x - x0 - 4 * s;
    }

    /// <summary>Largeur qu'occuperaient les touches, sans les dessiner.</summary>
    public static float Measure(Graphics g, string shortcut, Font font, float h)
    {
        float s = g.DpiX / 96f, w = 0;
        foreach (var key in Hotkey.DisplayParts(shortcut))
            w += Math.Max(h, g.MeasureString(key, font).Width + 8 * s) + 4 * s;
        return Math.Max(0, w - 4 * s);
    }
}

/// <summary>
/// Champ « raccourci » : clic, puis on appuie sur la combinaison voulue.
/// Échap annule, Suppr / Retour arrière seuls retirent le raccourci.
/// </summary>
public class HotkeyBox : PaintedControl
{
    private string _value = "";
    private bool _recording, _hover;
    private string? _error;
    private readonly Font _keys = Theme.Semi(8f);
    private readonly Font _hint = Theme.Ui(8.5f);
    private readonly System.Windows.Forms.Timer _errorTimer = new() { Interval = 1600 };

    /// <summary>Combinaison choisie (texte stocké, ou "" pour aucun raccourci). À valider par le parent.</summary>
    public event EventHandler<string>? HotkeyChosen;
    /// <summary>Début / fin de capture (le parent libère le raccourci global pendant la capture).</summary>
    public event EventHandler? RecordingChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Value { get => _value; set { _value = value ?? ""; Invalidate(); } }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Recording => _recording;

    public HotkeyBox()
    {
        SetStyle(ControlStyles.Selectable, true);
        Size = new Size(150, 32);
        Cursor = Cursors.Hand;
        _errorTimer.Tick += (_, _) => { _errorTimer.Stop(); _error = null; Invalidate(); };
        Disposed += (_, _) => _errorTimer.Dispose();
    }

    public void StartRecording()
    {
        if (_recording) return;
        Focus();
        _recording = true;
        _error = null;
        Invalidate();
        RecordingChanged?.Invoke(this, EventArgs.Empty);
    }

    public void StopRecording()
    {
        if (!_recording) return;
        _recording = false;
        _error = null;
        Invalidate();
        RecordingChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Affiche brièvement un message d'erreur dans le champ.</summary>
    public void Flash(string message)
    {
        _error = message;
        _errorTimer.Stop(); _errorTimer.Start();
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) { if (_recording) StopRecording(); else StartRecording(); }
        base.OnMouseDown(e);
    }
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnLostFocus(EventArgs e) { StopRecording(); base.OnLostFocus(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!_recording)
        {
            if (keyData is Keys.Enter or Keys.Space) { StartRecording(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
        // En capture, toutes les touches sont pour nous (Tab, Alt, F10, flèches…)
        Keys key = keyData & Keys.KeyCode, mods = keyData & Keys.Modifiers;
        if (Hotkey.IsModifier(key)) { _error = null; Invalidate(); return true; }
        if (mods == Keys.None && key == Keys.Escape) { StopRecording(); return true; }
        if (mods == Keys.None && key is Keys.Back or Keys.Delete) { Choose(""); return true; }

        if (Hotkey.Problem(key, mods) is { } problem) { Flash(problem); return true; }
        Choose(Hotkey.Format(key, mods));
        return true;
    }

    private void Choose(string hk)
    {
        StopRecording();
        HotkeyChosen?.Invoke(this, hk);
    }

    // Relâcher Alt ne doit pas ouvrir le menu système pendant la capture
    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (_recording) { e.Handled = true; Invalidate(); }
        base.OnKeyUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(ParentBg);
        Theme.Smooth(g);
        var box = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var p = Theme.Round(box, 8 * S))
        {
            using (var b = new SolidBrush(_recording ? Theme.Raised : _hover ? Theme.Hover : Theme.Raised)) g.FillPath(b, p);
            var border = _error != null ? Theme.Error : _recording ? Theme.Accent : Focused ? Theme.Muted : Theme.Track;
            using var pen = new Pen(border, _recording || _error != null ? 1.5f * S : 1f);
            g.DrawPath(pen, p);
        }

        float kh = 21 * S;
        string? text = null;
        Color textColor = Theme.Muted;
        string caps = _value;
        if (_error != null) { text = _error; textColor = Theme.Error; caps = ""; }
        else if (_recording)
        {
            caps = Hotkey.Format(Keys.None, ModifierKeys);
            if (caps == "") { text = "Appuie sur les touches…"; textColor = Theme.Accent; }
        }
        else if (caps == "") { text = "Aucun"; textColor = Theme.Faint; }

        if (text != null)
            Theme.TextA(g, text, _hint, new RectangleF(4 * S, 0, Width - 8 * S, Height - 1), textColor, StringAlignment.Center);
        else
        {
            float w = Keycaps.Measure(g, caps, _keys, kh);
            Keycaps.Draw(g, caps, _keys, (Width - w) / 2f, (Height - kh) / 2f, kh);
        }
    }
}

/// <summary>Bouton icône (barre de titre, copier…) avec survol.</summary>
public class IconButton : PaintedControl
{
    private bool _over, _down;
    private string _glyph = "";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Glyph { get => _glyph; set { _glyph = value; Invalidate(); } }

    /// <summary>Survol rouge (bouton fermer).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Danger { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color GlyphColor { get; set; } = Theme.Muted;

    public IconButton()
    {
        Font = Theme.Icons(10f);
        Size = new Size(36, 32);
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { _over = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _over = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(ParentBg);
        Theme.Smooth(g);
        if (_over)
            using (var p = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), 8 * S))
            using (var b = new SolidBrush(Danger ? Theme.Error : _down ? Theme.Raised : Theme.Hover))
                g.FillPath(b, p);
        var c = _over ? (Danger ? Color.White : Theme.Text) : GlyphColor;
        Theme.Glyph(g, _glyph, Font, new RectangleF(0, 1, Width, Height), c);
    }
}

/// <summary>Bouton texte arrondi ; <see cref="Danger"/> le passe en rouge (action à confirmer).</summary>
public class TextButton : PaintedControl
{
    private bool _over, _down, _danger;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Danger { get => _danger; set { _danger = value; Invalidate(); } }

    public TextButton()
    {
        SetStyle(ControlStyles.Selectable, true);
        Font = Theme.Semi(9f);
        Size = new Size(110, 32);
        Cursor = Cursors.Hand;
    }

    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
    protected override void OnMouseEnter(EventArgs e) { _over = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _over = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Focus(); Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode is Keys.Space or Keys.Enter) OnClick(EventArgs.Empty); base.OnKeyDown(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(ParentBg);
        Theme.Smooth(g);
        var fill = _danger ? Theme.Blend(Theme.Raised, Theme.Error, _down ? 0.45f : _over ? 0.32f : 0.2f)
                           : _down ? Theme.Raised : _over ? Theme.Hover : Theme.Raised;
        var border = _danger ? Theme.Error : Focused || _over ? Theme.Muted : Theme.Track;
        using (var p = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 8 * S))
        {
            using (var b = new SolidBrush(fill)) g.FillPath(b, p);
            using var pen = new Pen(border, 1f);
            g.DrawPath(pen, p);
        }
        Theme.TextA(g, Text, Font, new RectangleF(4 * S, 0, Width - 8 * S, Height - 1),
            _danger ? Color.White : Theme.Text, StringAlignment.Center);
    }
}

/// <summary>Petite tuile d'icône neutre ; seule l'icône porte la couleur.</summary>
public class IconTile : PaintedControl
{
    private string _glyph = "";
    private Color _tint = Theme.Accent;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Glyph { get => _glyph; set { _glyph = value; Invalidate(); } }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Tint { get => _tint; set { _tint = value; Invalidate(); } }

    public IconTile() { Size = new Size(34, 34); Font = Theme.Icons(12f); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(ParentBg);
        Theme.Smooth(g);
        using (var p = Theme.Round(new RectangleF(0, 0, Width, Height), 9 * S))
        using (var b = new SolidBrush(Theme.Raised))
            g.FillPath(b, p);
        Theme.Glyph(g, _glyph, Font, new RectangleF(0, 1, Width, Height), _tint);
    }
}

/// <summary>Onglets segmentés avec indicateur qui glisse.</summary>
public class SegmentedTabs : PaintedControl
{
    private readonly List<(string Glyph, string Text)> _items = [];
    private int _sel, _hoverIdx = -1;
    private float _x;
    private readonly System.Windows.Forms.Timer _anim;
    private readonly Font _iconFont = Theme.Icons(10f);

    public event EventHandler? SelectedIndexChanged;

    public SegmentedTabs()
    {
        SetStyle(ControlStyles.Selectable, true);
        Font = Theme.Semi(9.5f);
        Height = 40;
        Cursor = Cursors.Hand;
        _anim = Animator(() => { _x = Approach(_x, _sel, 0.22f); return _x != _sel; });
    }

    public void Add(string glyph, string text) { _items.Add((glyph, text)); Invalidate(); }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex
    {
        get => _sel;
        set
        {
            value = Math.Clamp(value, 0, Math.Max(0, _items.Count - 1));
            if (value == _sel) return;
            _sel = value; _anim.Start();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private float Inset => 4 * S;
    private float SegW => (Width - 2 * Inset) / Math.Max(1, _items.Count);
    private int IndexAt(int x) => Math.Clamp((int)((x - Inset) / SegW), 0, _items.Count - 1);

    protected override void OnMouseDown(MouseEventArgs e) { Focus(); SelectedIndex = IndexAt(e.X); }
    protected override void OnMouseMove(MouseEventArgs e) { int i = IndexAt(e.X); if (i != _hoverIdx) { _hoverIdx = i; Invalidate(); } }
    protected override void OnMouseLeave(EventArgs e) { _hoverIdx = -1; Invalidate(); }
    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Left) SelectedIndex--;
        else if (e.KeyCode == Keys.Right) SelectedIndex++;
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(ParentBg);
        Theme.Smooth(g);
        var outer = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var p = Theme.Round(outer, 11 * S))
        using (var b = new SolidBrush(Theme.Card))
        using (var pen = new Pen(Theme.Border))
        { g.FillPath(b, p); g.DrawPath(pen, p); }

        if (_items.Count == 0) return;
        float sw = SegW;
        var ind = new RectangleF(Inset + sw * _x, Inset, sw, Height - 2 * Inset - 1);
        using (var p = Theme.Round(ind, 8 * S))
        using (var b = new SolidBrush(Theme.Hover))
            g.FillPath(b, p);

        for (int i = 0; i < _items.Count; i++)
        {
            var (glyph, text) = _items[i];
            float closeness = 1 - Math.Min(1, Math.Abs(_x - i));
            var c = Theme.Blend(i == _hoverIdx ? Theme.Text : Theme.Muted, Theme.Text, closeness);
            float tw = g.MeasureString(text, Font).Width;
            float iw = 18 * S, total = iw + 4 * S + tw;
            float x = Inset + sw * i + (sw - total) / 2, cy = Height / 2f;
            Theme.Glyph(g, glyph, _iconFont, new RectangleF(x, cy - 10 * S, iw, 20 * S), c);
            Theme.TextA(g, text, Font, new RectangleF(x + iw + 4 * S, 0, tw + 2 * S, Height - 1), c);
        }
    }
}

/// <summary>Liste déroulante sombre à coins arrondis (dessinée à la main).</summary>
public class DarkCombo : ComboBox
{
    private bool _hover;
    private static readonly Font ChevronFont = Theme.Icons(8f);

    public DarkCombo()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawFixed;
        FlatStyle = FlatStyle.Flat;
        BackColor = Theme.Raised;
        ForeColor = Theme.Text;
        Font = Theme.Ui(9.5f);
        ItemHeight = 30;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnDropDownClosed(EventArgs e) { Invalidate(); base.OnDropDownClosed(e); }

    // Redessine bordure arrondie et chevron par-dessus le rendu Windows
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != 0x000F) return; // WM_PAINT
        using var g = Graphics.FromHwnd(Handle);
        Theme.Smooth(g);
        float s = DeviceDpi / 96f;
        int bw = (int)(30 * s);
        var arrow = new Rectangle(Width - bw - 1, 1, bw, Height - 2);
        using (var b = new SolidBrush(BackColor)) g.FillRectangle(b, arrow);
        Theme.Glyph(g, Glyphs.ChevronDown, ChevronFont, arrow, _hover || DroppedDown ? Theme.Text : Theme.Muted);

        var parentBg = Parent?.BackColor ?? Theme.Card;
        using var corners = new GraphicsPath { FillMode = FillMode.Alternate };
        corners.AddRectangle(new RectangleF(-1, -1, Width + 2, Height + 2));
        using var inner = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 8 * s);
        corners.AddPath(inner, false);
        using (var b = new SolidBrush(parentBg)) g.FillPath(b, corners);
        using var pen = new Pen(Focused || DroppedDown ? Theme.Muted : _hover ? Theme.Faint : Theme.Border, 1f);
        g.DrawPath(pen, inner);
    }

    private static readonly Font DetailFont = Theme.Ui(8.5f);

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        bool edit = (e.State & DrawItemState.ComboBoxEdit) != 0;
        bool sel = (e.State & DrawItemState.Selected) != 0 && !edit;
        var g = e.Graphics;
        using (var b = new SolidBrush(sel ? Theme.Hover : Theme.Raised)) g.FillRectangle(b, e.Bounds);
        var r = e.Bounds; r.X += 10; r.Width -= 12;
        if (edit) r.Width -= (int)(30 * DeviceDpi / 96f); // le chevron recouvre la droite

        if (Items[e.Index] is not IComboRow row)
        {
            TextRenderer.DrawText(g, Items[e.Index]?.ToString(), Font, r, Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            return;
        }

        // Pastille d'état
        if (row.Dot is { } dot)
        {
            Theme.Smooth(g);
            float cy = r.Y + r.Height / 2f;
            using (var b = new SolidBrush(dot)) g.FillEllipse(b, r.X + 1, cy - 3.5f, 7, 7);
            g.SmoothingMode = SmoothingMode.None;
        }
        r.X += 18; r.Width -= 18;

        // Détail à droite (muet), titre à gauche (coupé si besoin)
        int dw = 0;
        if (!string.IsNullOrEmpty(row.Detail))
        {
            dw = TextRenderer.MeasureText(g, row.Detail, DetailFont).Width;
            var dr = new Rectangle(r.Right - dw - 4, r.Y, dw + 4, r.Height);
            TextRenderer.DrawText(g, row.Detail, DetailFont, dr, row.DetailColor ?? Theme.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
            dw += 10;
        }
        var tr = new Rectangle(r.X, r.Y, Math.Max(0, r.Width - dw), r.Height);
        TextRenderer.DrawText(g, row.Title, Font, tr, row.Dim ? Theme.Muted : Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>Ligne riche pour <see cref="DarkCombo"/> : pastille, titre, détail à droite.</summary>
public interface IComboRow
{
    string Title { get; }
    string? Detail { get; }
    Color? DetailColor { get; }
    Color? Dot { get; }
    bool Glow { get; }
    bool Dim { get; }
}

/// <summary>Vumètre horizontal segmenté (niveau 0-1), coloré quand <see cref="Active"/>.</summary>
public class LevelBar : PaintedControl
{
    private float _level, _shown, _peak;
    private int _peakHold;
    private readonly System.Windows.Forms.Timer _anim;

    public LevelBar()
    {
        _anim = Animator(() =>
        {
            // Montée rapide, descente douce (comme un vrai vumètre), avec crête qui retombe
            _shown += (_level - _shown) * (_level > _shown ? 0.6f : 0.15f);
            if (_shown >= _peak) { _peak = _shown; _peakHold = 40; }
            else if (_peakHold > 0) _peakHold--;
            else _peak = Math.Max(_shown, _peak - 0.01f);
            return Visible;
        });
        VisibleChanged += (_, _) => { if (Visible) _anim.Start(); };
        _anim.Start();
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float Level { get => _level; set => _level = Math.Clamp(value, 0f, 1f); }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Active { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color ActiveColor { get; set; } = Theme.Voice;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(ParentBg);
        Theme.Smooth(g);
        float seg = 4 * S, gap = 2 * S;
        int n = (int)((Width + gap) / (seg + gap));
        int lit = (int)Math.Round(n * _shown), peak = (int)Math.Round(n * _peak) - 1;
        for (int i = 0; i < n; i++)
        {
            Color c = i < lit ? (Active ? ActiveColor : Theme.Faint)
                    : i == peak && peak > 0 ? (Active ? ActiveColor : Theme.Muted)
                    : Theme.Track;
            using var b = new SolidBrush(c);
            using var p = Theme.Round(new RectangleF(i * (seg + gap), 0, seg, Height), 1.5f * S);
            g.FillPath(b, p);
        }
    }
}

/// <summary>Menu contextuel sombre pour l'icône de la barre des tâches.</summary>
public class DarkMenuColors : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground => Theme.Card;
    public override Color ImageMarginGradientBegin => Theme.Card;
    public override Color ImageMarginGradientMiddle => Theme.Card;
    public override Color ImageMarginGradientEnd => Theme.Card;
    public override Color MenuBorder => Theme.Border;
    public override Color MenuItemBorder => Theme.Raised;
    public override Color MenuItemSelected => Theme.Raised;
    public override Color SeparatorDark => Theme.Border;
    public override Color SeparatorLight => Theme.Border;
    public override Color CheckBackground => Theme.Raised;
    public override Color CheckSelectedBackground => Theme.Hover;
    public override Color CheckPressedBackground => Theme.Hover;
}
