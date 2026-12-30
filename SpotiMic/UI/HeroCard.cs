using System.ComponentModel;

namespace SpotiMic.UI;

/// <summary>
/// Carte principale : gros bouton musique ON/OFF et visualiseur de ce que Discord reçoit
/// (musique en haut, voix en bas ; gris quand ce n'est pas envoyé).
/// </summary>
public class HeroCard : PaintedControl
{
    private const int PushMs = 50, Capacity = 200;

    private bool _on, _overBtn, _down;
    private float _t, _hoverBtn, _press, _sinceMs;
    private readonly float[] _music = new float[Capacity], _voice = new float[Capacity];
    private readonly bool[] _musicSent = new bool[Capacity], _voiceSent = new bool[Capacity];
    private int _head; // index de la barre la plus récente
    private readonly System.Windows.Forms.Timer _anim = new() { Interval = 15 };
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private long _lastPush;

    private readonly Font _title = Theme.Display(18f);
    private readonly Font _sub = Theme.Ui(9f);
    private readonly Font _small = Theme.Ui(8f);
    private readonly Font _keys = Theme.Semi(7.5f);
    private readonly Font _note = Theme.Icons(24f);
    private readonly Font _tinyIcon = Theme.Icons(8f);

    /// <summary>Clic sur la carte : demande de basculer la musique.</summary>
    public event EventHandler? ToggleRequested;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool On { get => _on; set { _on = value; Invalidate(); } }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Hotkey { get; set; } = "";

    /// <summary>Application dont le son est envoyé (ex. « Spotify »).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Source { get; set; } = "";

    /// <summary>Trajet du son affiché en bas à droite (ex. « BlackShark → CABLE Output »).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Route { get; set; } = "";

    public HeroCard()
    {
        Cursor = Cursors.Hand;
        _anim.Tick += (_, _) => Tick();
        _anim.Start();
        Disposed += (_, _) => _anim.Dispose();
    }

    /// <summary>Ajoute une mesure (0..1) au visualiseur ; appelé toutes les ~50 ms.</summary>
    public void Push(float music, bool musicSent, float voice, bool voiceSent)
    {
        _head = (_head + 1) % Capacity;
        _music[_head] = Math.Clamp(music, 0, 1);
        _voice[_head] = Math.Clamp(voice, 0, 1);
        _musicSent[_head] = musicSent;
        _voiceSent[_head] = voiceSent;
        _lastPush = _clock.ElapsedMilliseconds;
    }

    private void Tick()
    {
        if (!Visible) return;
        _sinceMs = Math.Min(PushMs, _clock.ElapsedMilliseconds - _lastPush);
        _t = Approach(_t, _on ? 1 : 0, 0.18f);
        _hoverBtn = Approach(_hoverBtn, _overBtn ? 1 : 0, 0.25f);
        _press = Approach(_press, _down ? 1 : 0, 0.4f);
        Invalidate();
    }

    private PointF BtnCenter => new(70 * S, 68 * S);
    private float BtnR => 44 * S;

    private bool InButton(Point p)
    {
        var c = BtnCenter;
        float dx = p.X - c.X, dy = p.Y - c.Y;
        return dx * dx + dy * dy <= (BtnR + 4 * S) * (BtnR + 4 * S);
    }

    protected override void OnMouseMove(MouseEventArgs e) { _overBtn = InButton(e.Location); base.OnMouseMove(e); }
    protected override void OnMouseLeave(EventArgs e) { _overBtn = false; _down = false; base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) _down = true; base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        bool was = _down;
        _down = false;
        if (was && e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location))
            ToggleRequested?.Invoke(this, EventArgs.Empty);
        base.OnMouseUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(ParentBg);
        Theme.Smooth(g);
        float s = S, t = Theme.Ease(_t);

        using (var card = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 14 * s))
        {
            using (var b = new SolidBrush(Theme.Card)) g.FillPath(b, card);
            using var pen = new Pen(Theme.Blend(Theme.Border, Theme.Alpha(Theme.Accent, 0.55f), t), 1f);
            g.DrawPath(pen, card);
        }

        DrawButton(g, s, t, BtnCenter);
        DrawTexts(g, s, t);
        DrawVisualizer(g, s);
        DrawLegend(g, s, t);
    }

    private void DrawButton(Graphics g, float s, float t, PointF c)
    {
        float R = BtnR;
        // Anneau fin quand la musique passe
        if (t > 0.01f)
        {
            float rr = R + 6 * s;
            using var pen = new Pen(Theme.Alpha(Theme.Accent, 0.35f * t), 1.5f * s);
            g.DrawEllipse(pen, c.X - rr, c.Y - rr, rr * 2, rr * 2);
        }

        float r = R * (1 + 0.03f * _hoverBtn - 0.05f * _press);
        var disc = new RectangleF(c.X - r, c.Y - r, r * 2, r * 2);
        using (var sh = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
            g.FillEllipse(sh, disc.X, disc.Y + 3 * s, disc.Width, disc.Height);

        var off = Theme.Blend(Theme.Raised, Theme.Hover, _hoverBtn);
        var on = Theme.Blend(Theme.Accent, Color.White, 0.08f * _hoverBtn);
        using (var b = new SolidBrush(Theme.Blend(off, on, t))) g.FillEllipse(b, disc);
        if (t < 0.99f)
            using (var pen = new Pen(Theme.Alpha(Theme.Track, 1 - t), 1f)) g.DrawEllipse(pen, disc);

        var gc = Theme.Blend(Theme.Blend(Theme.Muted, Theme.Text, _hoverBtn), Theme.Bg, t);
        Theme.Glyph(g, Glyphs.Music, _note, new RectangleF(disc.X, disc.Y + 2 * s, disc.Width, disc.Height), gc);
    }

    private void DrawTexts(Graphics g, float s, float t)
    {
        float x = 140 * s, w = Width - x - 18 * s;

        // Titre et sous-titre en fondu enchaîné, avec un léger glissement vertical
        float lift = 6 * s;
        Theme.TextA(g, "Musique coupée", _title, new RectangleF(x - 2 * s, 24 * s - lift * t, w, 34 * s),
            Theme.Alpha(Theme.Text, 1 - t));
        Theme.TextA(g, "Musique activée", _title, new RectangleF(x - 2 * s, 24 * s + lift * (1 - t), w, 34 * s),
            Theme.Alpha(Theme.Text, t));
        Theme.TextA(g, "Seule ta voix est envoyée", _sub, new RectangleF(x, 58 * s, w, 18 * s),
            Theme.Alpha(Theme.Muted, 1 - t));
        Theme.TextA(g, "Discord entend ta voix + " + Source, _sub, new RectangleF(x, 58 * s, w, 18 * s),
            Theme.Alpha(Theme.Muted, t));

        if (Hotkey != "")
        {
            float kw = Keycaps.Draw(g, Hotkey, _keys, x, 86 * s, 21 * s);
            Theme.TextA(g, "ou clic", _small, new RectangleF(x + kw + 8 * s, 86 * s, 80 * s, 21 * s), Theme.Faint);
        }
    }

    private void DrawVisualizer(Graphics g, float s)
    {
        float x0 = 20 * s, x1 = Width - 20 * s, y = 134 * s, h = 42 * s, mid = y + h / 2;
        float bw = 3 * s, step = 5.5f * s, half = h / 2 - 1.5f * s, min = 1.5f * s;
        int n = (int)((x1 - x0) / step) + 1;
        float shift = _sinceMs / PushMs * step;

        for (int a = 0; a < n; a++)
        {
            int i = ((_head - a) % Capacity + Capacity) % Capacity;
            float x = x1 - bw - a * step - shift;
            if (x < x0) break;
            float alpha = Math.Min(1f, (x - x0) / (30 * s)); // fondu discret sur le bord gauche

            float hm = Math.Max(min, _music[i] * half);
            float hv = Math.Max(min, _voice[i] * half);
            var mc = _music[i] < 0.02f ? Theme.Track : _musicSent[i] ? Theme.Accent : Theme.Faint;
            var vc = _voice[i] < 0.02f ? Theme.Track : _voiceSent[i] ? Theme.Voice : Theme.Faint;

            using (var b = new SolidBrush(Theme.Alpha(mc, alpha)))
            using (var p = Theme.Round(new RectangleF(x, mid - 1 * s - hm, bw, hm), bw / 2))
                g.FillPath(b, p);
            using (var b = new SolidBrush(Theme.Alpha(vc, alpha)))
            using (var p = Theme.Round(new RectangleF(x, mid + 1 * s, bw, hv), bw / 2))
                g.FillPath(b, p);
        }
    }

    private void DrawLegend(Graphics g, float s, float t)
    {
        float y = 186 * s, lh = 16 * s, x = 20 * s, cy = y + lh / 2;
        void Dot(Color col, float px)
        {
            using var b = new SolidBrush(col);
            g.FillEllipse(b, px, cy - 3 * s, 6 * s, 6 * s);
        }

        Dot(Theme.Blend(Theme.Faint, Theme.Accent, t), x);
        string m = _on ? "Musique" : "Musique · non envoyée";
        Theme.TextA(g, m, _small, new RectangleF(x + 10 * s, y, 140 * s, lh), Theme.Muted);
        float vx = x + 10 * s + g.MeasureString(m, _small).Width + 10 * s;
        Dot(Theme.Voice, vx);
        Theme.TextA(g, "Voix", _small, new RectangleF(vx + 10 * s, y, 60 * s, lh), Theme.Muted);

        if (Route != "")
        {
            float rx = vx + 50 * s, rw = Width - 20 * s - rx;
            float tw = Math.Min(rw - 14 * s, g.MeasureString(Route, _small).Width + 2 * s);
            float tx = Width - 20 * s - tw;
            Theme.Glyph(g, Glyphs.Mic, _tinyIcon, new RectangleF(tx - 14 * s, y, 12 * s, lh), Theme.Faint);
            Theme.TextA(g, Route, _small, new RectangleF(tx, y, tw, lh), Theme.Faint, StringAlignment.Far);
        }
    }
}
