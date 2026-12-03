using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace SpotiMic.UI;

public static class Theme
{
    public static readonly Color Bg = Color.FromArgb(15, 17, 21);
    public static readonly Color Card = Color.FromArgb(24, 27, 33);
    public static readonly Color Border = Color.FromArgb(38, 42, 51);
    public static readonly Color Text = Color.FromArgb(237, 239, 243);
    public static readonly Color Muted = Color.FromArgb(139, 147, 161);
    public static readonly Color Accent = Color.FromArgb(30, 215, 96);
    public static readonly Color Track = Color.FromArgb(44, 49, 60);
    public static readonly Color Hover = Color.FromArgb(34, 38, 46);
    public static readonly Color Warn = Color.FromArgb(245, 165, 36);
    public static readonly Color Error = Color.FromArgb(242, 95, 92);

    private static readonly string Family =
        FontFamily.Families.Any(f => f.Name == "Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
    private static readonly string DisplayFamily =
        FontFamily.Families.Any(f => f.Name == "Segoe UI Variable Display") ? "Segoe UI Variable Display" : "Segoe UI";

    public static Font Ui(float size, FontStyle style = FontStyle.Regular) => new(Family, size, style);
    public static Font Display(float size, FontStyle style = FontStyle.Bold) => new(DisplayFamily, size, style);

    public static GraphicsPath Round(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var p = new GraphicsPath();
        if (d <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void Smooth(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
    }

    public static Color Blend(Color a, Color b, float t) => Color.FromArgb(
        (int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t),
        (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
}

/// <summary>Panneau à coins arrondis avec bordure.</summary>
public class Card : Panel
{
    private Color _border = Theme.Border;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color BorderColor { get => _border; set { _border = value; Invalidate(); } }

    public Card()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // Fond = couleur du parent, puis carte arrondie par-dessus.
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Bg);
        Theme.Smooth(e.Graphics);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Theme.Round(r, 14);
        using var fill = new SolidBrush(Theme.Card);
        using var pen = new Pen(_border, 1.2f);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(pen, path);
    }
}

/// <summary>Interrupteur animé façon Windows 11 / mobile.</summary>
public class ToggleSwitch : Control
{
    private bool _checked;
    private float _pos;
    private readonly System.Windows.Forms.Timer _anim = new() { Interval = 12 };

    public event EventHandler? CheckedChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Checked
    {
        get => _checked;
        set { if (_checked == value) return; _checked = value; _anim.Start(); CheckedChanged?.Invoke(this, EventArgs.Empty); }
    }

    public ToggleSwitch()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        Size = new Size(64, 34);
        Cursor = Cursors.Hand;
        _anim.Tick += (_, _) =>
        {
            float target = _checked ? 1 : 0;
            _pos += Math.Sign(target - _pos) * 0.12f;
            if (Math.Abs(_pos - target) < 0.12f) { _pos = target; _anim.Stop(); }
            Invalidate();
        };
    }

    protected override void OnClick(EventArgs e) { Checked = !Checked; base.OnClick(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        Theme.Smooth(g);
        float ease = _pos * _pos * (3 - 2 * _pos);
        var track = new RectangleF(1, 1, Width - 2, Height - 2);
        using (var path = Theme.Round(track, track.Height / 2))
        using (var b = new SolidBrush(Theme.Blend(Theme.Track, Theme.Accent, ease)))
            g.FillPath(b, path);

        float k = Height - 10;
        float x = 5 + (Width - 10 - k) * ease;
        using (var shadow = new SolidBrush(Color.FromArgb(60, 0, 0, 0)))
            g.FillEllipse(shadow, x, 6.5f, k, k);
        using (var knob = new SolidBrush(Color.White))
            g.FillEllipse(knob, x, 5, k, k);
    }
}

/// <summary>Curseur moderne (glisser, molette, flèches).</summary>
public class ModernSlider : Control
{
    private int _value, _max = 100;
    private bool _drag, _hover;

    public event EventHandler? ValueChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Maximum { get => _max; set { _max = Math.Max(1, value); Invalidate(); } }

    /// <summary>Remplit la piste en vert jusqu'au curseur (false pour un seuil).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool FillAccent { get; set; } = true;

    private float _level;
    /// <summary>Niveau live 0..1 affiché dans la piste (vumètre).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float Level { get => _level; set { _level = value; Invalidate(); } }

    /// <summary>Couleur du vumètre : vert si true (porte ouverte), gris sinon.</summary>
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
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.Selectable, true);
        Height = 26;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    private const float Pad = 10;
    private float Usable => Width - Pad * 2;

    private void SetFromX(int x) => Value = (int)Math.Round((x - Pad) / Usable * _max);

    protected override void OnMouseDown(MouseEventArgs e) { Focus(); _drag = true; SetFromX(e.X); }
    protected override void OnMouseMove(MouseEventArgs e) { if (_drag) SetFromX(e.X); }
    protected override void OnMouseUp(MouseEventArgs e) => _drag = false;
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); }
    protected override void OnMouseWheel(MouseEventArgs e) => Value += Math.Sign(e.Delta) * 5;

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
        g.Clear(Parent?.BackColor ?? Theme.Card);
        Theme.Smooth(g);
        float cy = Height / 2f, h = 6;
        float fx = Pad + Usable * _value / _max;

        using (var p = Theme.Round(new RectangleF(Pad, cy - h / 2, Usable, h), h / 2))
        using (var b = new SolidBrush(Theme.Track)) g.FillPath(b, p);

        // Vumètre optionnel dans la piste
        if (Level > 0.005f)
        {
            float lw = Usable * Math.Min(1f, Level);
            using var p = Theme.Round(new RectangleF(Pad, cy - h / 2, lw, h), h / 2);
            using var b = new SolidBrush(LevelActive ? Theme.Accent : Color.FromArgb(110, 116, 128));
            g.FillPath(b, p);
        }

        if (FillAccent && fx > Pad + 1)
            using (var p = Theme.Round(new RectangleF(Pad, cy - h / 2, fx - Pad, h), h / 2))
            using (var b = new SolidBrush(Theme.Accent)) g.FillPath(b, p);

        if (Marker > 0 && Marker < _max)
        {
            float mx = Pad + Usable * Marker / _max;
            using var pen = new Pen(Color.FromArgb(120, Theme.Text), 1.5f);
            g.DrawLine(pen, mx, cy - 7, mx, cy + 7);
        }

        float r = (_hover || _drag || Focused) ? 9 : 8;
        using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, fx - r, cy - r, r * 2, r * 2);
        using (var b = new SolidBrush(Theme.Accent)) g.FillEllipse(b, fx - 3.5f, cy - 3.5f, 7, 7);
    }

    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
}

/// <summary>Pastille de statut (point coloré + texte).</summary>
public class StatusPill : Control
{
    private Color _dot = Theme.Muted;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color DotColor { get => _dot; set { _dot = value; Invalidate(); } }

    public StatusPill()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Font = Theme.Ui(9f);
        ForeColor = Theme.Text;
    }

    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Bg);
        Theme.Smooth(g);
        var size = TextRenderer.MeasureText(g, Text, Font);
        float w = Math.Min(Width - 1, size.Width + 30), x = Width - 1 - w;
        using (var p = Theme.Round(new RectangleF(x, 0.5f, w, Height - 1.5f), (Height - 1) / 2f))
        using (var b = new SolidBrush(Theme.Card))
        using (var pen = new Pen(Theme.Border))
        { g.FillPath(b, p); g.DrawPath(pen, p); }
        using (var b = new SolidBrush(_dot)) g.FillEllipse(b, x + 11, Height / 2f - 4, 8, 8);
        TextRenderer.DrawText(g, Text, Font, new Rectangle((int)x + 24, 0, (int)w - 28, Height), ForeColor,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>Petite étiquette arrondie (ex. raccourci clavier).</summary>
public class Chip : Control
{
    public Chip()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Font = Theme.Ui(8.5f);
        ForeColor = Theme.Muted;
    }

    protected override void OnTextChanged(EventArgs e)
    {
        Width = TextRenderer.MeasureText(Text, Font).Width + 18;
        Invalidate(); base.OnTextChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        Theme.Smooth(g);
        using (var p = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 6))
        using (var b = new SolidBrush(Theme.Track)) g.FillPath(b, p);
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, ForeColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

/// <summary>Liste déroulante sombre (dessinée à la main).</summary>
public class DarkCombo : ComboBox
{
    public DarkCombo()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawFixed;
        FlatStyle = FlatStyle.Flat;
        BackColor = Theme.Hover;
        ForeColor = Theme.Text;
        Font = Theme.Ui(9.5f);
        ItemHeight = 26;
    }

    // Redessine la bordure et la flèche (sinon Windows les dessine en clair)
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != 0x000F) return; // WM_PAINT
        using var g = Graphics.FromHwnd(Handle);
        Theme.Smooth(g);
        int bw = SystemInformation.VerticalScrollBarWidth + 4;
        var arrow = new Rectangle(Width - bw - 1, 1, bw, Height - 2);
        using (var b = new SolidBrush(Theme.Hover)) g.FillRectangle(b, arrow);
        float cx = arrow.X + arrow.Width / 2f, cy = Height / 2f;
        using (var pen = new Pen(Theme.Muted, 1.6f))
            g.DrawLines(pen, [new PointF(cx - 4, cy - 2), new PointF(cx, cy + 2), new PointF(cx + 4, cy - 2)]);
        using (var pen = new Pen(Focused || DroppedDown ? Theme.Accent : Theme.Border))
            g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        using (var pen = new Pen(Theme.Hover, 2))
            g.DrawRectangle(pen, 2, 2, Width - bw - 5, Height - 5);
    }

    private static readonly Font DetailFont = Theme.Ui(8.5f);

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        bool edit = (e.State & DrawItemState.ComboBoxEdit) != 0;
        bool sel = (e.State & DrawItemState.Selected) != 0 && !edit;
        var g = e.Graphics;
        using (var b = new SolidBrush(sel ? Theme.Track : Theme.Hover)) g.FillRectangle(b, e.Bounds);
        var r = e.Bounds; r.X += 8; r.Width -= 8;
        if (edit) r.Width -= SystemInformation.VerticalScrollBarWidth + 4; // la flèche recouvre la droite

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
            if (row.Glow)
                using (var halo = new SolidBrush(Color.FromArgb(60, dot))) g.FillEllipse(halo, r.X - 2, cy - 6, 12, 12);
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

/// <summary>Petit vumètre horizontal (niveau 0-1), vert quand <see cref="Active"/>.</summary>
public class LevelBar : Control
{
    private float _level, _shown;
    private bool _active;
    private readonly System.Windows.Forms.Timer _anim = new() { Interval = 16 };

    public LevelBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        _anim.Tick += (_, _) =>
        {
            // Montée rapide, descente douce (comme un vrai vumètre)
            _shown += (_level - _shown) * (_level > _shown ? 0.6f : 0.15f);
            Invalidate();
        };
        _anim.Start();
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float Level { get => _level; set => _level = Math.Clamp(value, 0f, 1f); }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Active { get => _active; set => _active = value; }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        Theme.Smooth(g);
        var track = new RectangleF(0, 0, Width - 1, Height - 1);
        using (var p = Theme.Round(track, Height / 2f)) using (var b = new SolidBrush(Theme.Track)) g.FillPath(b, p);
        float w = (Width - 1) * _shown;
        if (w < 1) return;
        using var fp = Theme.Round(new RectangleF(0, 0, w, Height - 1), Height / 2f);
        using var fb = new LinearGradientBrush(new RectangleF(0, 0, Math.Max(w, 2), Height),
            _active ? Theme.Blend(Theme.Accent, Theme.Card, 0.35f) : Theme.Track, _active ? Theme.Accent : Theme.Muted, 0f);
        g.FillPath(fb, fp);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _anim.Dispose();
        base.Dispose(disposing);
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
    public override Color MenuItemBorder => Theme.Track;
    public override Color MenuItemSelected => Theme.Track;
    public override Color SeparatorDark => Theme.Border;
    public override Color SeparatorLight => Theme.Border;
}
