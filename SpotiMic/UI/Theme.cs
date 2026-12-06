using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace SpotiMic.UI;

/// <summary>Palette, polices, icônes et petits outils de dessin partagés par toute l'interface.</summary>
public static class Theme
{
    // Surfaces (du fond vers le premier plan)
    public static readonly Color Bg = Color.FromArgb(13, 14, 17);
    public static readonly Color Card = Color.FromArgb(21, 23, 27);
    public static readonly Color Raised = Color.FromArgb(30, 33, 39);
    public static readonly Color Hover = Color.FromArgb(37, 41, 48);
    public static readonly Color Border = Color.FromArgb(35, 38, 45);
    public static readonly Color Track = Color.FromArgb(45, 49, 58);

    // Texte
    public static readonly Color Text = Color.FromArgb(238, 240, 243);
    public static readonly Color Muted = Color.FromArgb(142, 149, 161);
    public static readonly Color Faint = Color.FromArgb(90, 97, 110);

    // Couleurs de sens : vert = musique / actif, bleu = ta voix
    public static readonly Color Accent = Color.FromArgb(30, 215, 96);
    public static readonly Color Voice = Color.FromArgb(96, 165, 250);
    public static readonly Color Warn = Color.FromArgb(245, 165, 36);
    public static readonly Color Error = Color.FromArgb(242, 95, 92);

    private static bool Has(string name) => FontFamily.Families.Any(f => f.Name == name);
    private static string Pick(params string[] names) => names.FirstOrDefault(Has) ?? "Segoe UI";

    private static readonly string Family = Pick("Segoe UI Variable Text", "Segoe UI");
    private static readonly string DisplayFamily = Pick("Segoe UI Variable Display", "Segoe UI");
    private static readonly string SemiFamily = Pick("Segoe UI Variable Display Semib", "Segoe UI Semibold");
    private static readonly string MonoFamily = Pick("Cascadia Mono", "Consolas");
    private static readonly string IconFamily = Pick("Segoe Fluent Icons", "Segoe MDL2 Assets");

    public static Font Ui(float size, FontStyle style = FontStyle.Regular) => new(Family, size, style);
    public static Font Display(float size, FontStyle style = FontStyle.Bold) => new(DisplayFamily, size, style);
    public static Font Semi(float size) => new(SemiFamily, size, FontStyle.Regular);
    public static Font Mono(float size) => new(MonoFamily, size);
    public static Font Icons(float size) => new(IconFamily, size, FontStyle.Regular);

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
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
    }

    public static Color Blend(Color a, Color b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return Color.FromArgb(
            (int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t),
            (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }

    public static Color Alpha(Color c, float a) => Color.FromArgb(Math.Clamp((int)(a * 255), 0, 255), c);

    public static float Ease(float t) => t * t * (3 - 2 * t);

    /// <summary>Icône (police Segoe Fluent/MDL2) centrée dans un rectangle, couleur avec transparence possible.</summary>
    public static void Glyph(Graphics g, string glyph, Font font, RectangleF r, Color c)
    {
        var old = g.TextRenderingHint;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var b = new SolidBrush(c);
        using var sf = new StringFormat(StringFormat.GenericTypographic)
            { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(glyph, font, b, r, sf);
        g.TextRenderingHint = old;
    }

    /// <summary>Texte avec transparence (TextRenderer ne gère pas l'alpha).</summary>
    public static void TextA(Graphics g, string text, Font font, RectangleF r, Color c,
                             StringAlignment h = StringAlignment.Near, StringAlignment v = StringAlignment.Center)
    {
        var old = g.TextRenderingHint;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var b = new SolidBrush(c);
        using var sf = new StringFormat { Alignment = h, LineAlignment = v, Trimming = StringTrimming.EllipsisCharacter,
                                          FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(text, font, b, r, sf);
        g.TextRenderingHint = old;
    }
}

/// <summary>Points de code des icônes Segoe Fluent Icons / MDL2 Assets.</summary>
public static class Glyphs
{
    public const string Music = "";
    public const string Mic = "";
    public const string Close = "";
    public const string Minimize = "";
    public const string Copy = "";
    public const string Check = "";
    public const string Power = "";
    public const string Volume = "";
    public const string Robot = "";
    public const string Filter = "";
    public const string Equalizer = "";
    public const string ChevronDown = "";
    public const string Headset = "";
    public const string Sync = "";
    public const string Settings = "\uE713";
    public const string Keyboard = "\uE765";
    public const string Reset = "\uE72C";
    public const string Headphone = "\uE7F6";
    public const string Phone = "\uE8EA";
}
