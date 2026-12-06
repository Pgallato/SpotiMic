using System.Drawing.Imaging;
using System.Drawing.Text;
using SpotiMic.UI;

namespace SpotiMic.MacroDeck;

/// <summary>Icônes des widgets : un glyphe de la fenêtre SpotiMic (police d'icônes de Windows), en blanc sur fond transparent.</summary>
internal static class GlyphImage
{
    public static byte[] Render(string glyph)
    {
        const int size = 256;
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            using var font = new Font(Theme.Icons(10f).FontFamily, size * 0.62f, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(Color.White);
            using var sf = new StringFormat(StringFormat.GenericTypographic)
                { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(glyph, font, brush, new RectangleF(0, size * 0.02f, size, size), sf);
        }
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }
}
