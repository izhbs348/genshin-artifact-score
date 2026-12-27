using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Reflection;

namespace ArtifactScore.UI;

internal static class UiTheme
{
    public static readonly Color Background = Color.FromArgb(13, 19, 29);
    public static readonly Color BackgroundTop = Color.FromArgb(19, 28, 43);
    public static readonly Color Surface = Color.FromArgb(21, 30, 45);
    public static readonly Color SurfaceHigh = Color.FromArgb(26, 37, 55);
    public static readonly Color Field = Color.FromArgb(18, 27, 40);
    public static readonly Color Border = Color.FromArgb(42, 58, 80);
    public static readonly Color BorderSoft = Color.FromArgb(33, 46, 65);
    public static readonly Color Gold = Color.FromArgb(216, 170, 96);
    public static readonly Color GoldBright = Color.FromArgb(255, 233, 185);
    public static readonly Color GoldSoft = Color.FromArgb(209, 184, 137);
    public static readonly Color Text = Color.FromArgb(245, 237, 221);
    public static readonly Color TextSecondary = Color.FromArgb(193, 202, 215);
    public static readonly Color TextMuted = Color.FromArgb(147, 162, 181);
    public static readonly Color TextDim = Color.FromArgb(105, 122, 145);
    public static readonly Color Green = Color.FromArgb(121, 219, 160);
    public static readonly Color Amber = Color.FromArgb(241, 196, 116);
    public static readonly Color Red = Color.FromArgb(240, 142, 142);
    public static readonly Color Blue = Color.FromArgb(129, 183, 239);
    public static readonly Color WarmBorder = Color.FromArgb(86, 68, 41);
    public static readonly Color WarmSurface = Color.FromArgb(29, 28, 27);
    public static readonly Color RedSurface = Color.FromArgb(34, 25, 29);
    public static readonly Color RedBorder = Color.FromArgb(88, 51, 57);

    private static readonly Lazy<HashSet<string>> Families = new(() =>
    {
        try { return new HashSet<string>(FontFamily.Families.Select(f => f.Name), StringComparer.OrdinalIgnoreCase); }
        catch { return new HashSet<string>(StringComparer.OrdinalIgnoreCase); }
    });

    public static readonly string ChineseFamily = Resolve("Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "Segoe UI");
    public static readonly string NumberFamily = Resolve("Bahnschrift", "Segoe UI Semibold", "Segoe UI", "Arial");

    private static string Resolve(params string[] names)
    {
        foreach (string name in names)
            if (Families.Value.Contains(name)) return name;
        return names[^1];
    }

    public static Font Font(float px, bool bold = false, bool numeric = false)
    {
        string family = numeric ? NumberFamily : ChineseFamily;
        try
        {
            return new Font(family, Math.Max(1f, px), bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        }
        catch
        {
            return new Font(FontFamily.GenericSansSerif, Math.Max(1f, px), bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        }
    }

    public static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        if (radius <= 0.05f)
        {
            path.AddRectangle(r);
            return path;
        }
        float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
        path.AddArc(r.X, r.Y, d, d, 180f, 90f);
        path.AddArc(r.Right - d, r.Y, d, d, 270f, 90f);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0f, 90f);
        path.AddArc(r.X, r.Bottom - d, d, d, 90f, 90f);
        path.CloseFigure();
        return path;
    }

    public static void FillRound(Graphics g, RectangleF r, float radius, Color color)
    {
        using var path = RoundRect(r, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    public static void StrokeRound(Graphics g, RectangleF r, float radius, Color color, float width = 1f)
    {
        using var path = RoundRect(r, radius);
        using var pen = new Pen(color, width) { LineJoin = LineJoin.Round };
        g.DrawPath(pen, path);
    }

    public static void DrawText(Graphics g, string text, Font font, Color color, RectangleF rect,
        StringAlignment hAlign = StringAlignment.Near, StringAlignment vAlign = StringAlignment.Center,
        bool ellipsis = true, bool wrap = false)
    {
        using var brush = new SolidBrush(color);
        var format = (StringFormat)StringFormat.GenericTypographic.Clone();
        try
        {
            format.Alignment = hAlign;
            format.LineAlignment = vAlign;
            if (wrap)
            {
                format.FormatFlags &= ~StringFormatFlags.NoWrap;
                format.Trimming = StringTrimming.None;
            }
            else
            {
                format.FormatFlags |= StringFormatFlags.NoWrap;
                format.Trimming = ellipsis ? StringTrimming.EllipsisCharacter : StringTrimming.None;
            }
            g.DrawString(text, font, brush, rect, format);
        }
        finally
        {
            format.Dispose();
        }
    }

    public static SizeF MeasureText(Graphics g, string text, Font font)
    {
        return g.MeasureString(text, font, int.MaxValue, StringFormat.GenericTypographic);
    }

    public static Region CreateRoundedRegion(int width, int height, int radius)
    {
        using var path = RoundRect(new RectangleF(0, 0, width, height), radius);
        return new Region(path);
    }

    public static Bitmap? LoadEmbeddedBitmap(string resourceName)
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
            if (stream == null) return null;
            using var raw = new Bitmap(stream);
            return raw.Clone(new Rectangle(0, 0, raw.Width, raw.Height), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        }
        catch
        {
            return null;
        }
    }

    public static Icon? LoadEmbeddedIcon(string resourceName)
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
            return stream == null ? null : new Icon(stream);
        }
        catch
        {
            return null;
        }
    }

    public static Color A(Color color, int alpha) => Color.FromArgb(Math.Clamp(alpha, 0, 255), color.R, color.G, color.B);
}

internal sealed class DarkColorTable : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground => Color.FromArgb(22, 31, 46);
    public override Color ImageMarginGradientBegin => Color.FromArgb(22, 31, 46);
    public override Color ImageMarginGradientMiddle => Color.FromArgb(22, 31, 46);
    public override Color ImageMarginGradientEnd => Color.FromArgb(22, 31, 46);
    public override Color MenuBorder => Color.FromArgb(51, 68, 92);
    public override Color MenuItemBorder => Color.FromArgb(70, 86, 108);
    public override Color MenuItemSelected => Color.FromArgb(38, 51, 72);
    public override Color MenuItemSelectedGradientBegin => Color.FromArgb(38, 51, 72);
    public override Color MenuItemSelectedGradientEnd => Color.FromArgb(38, 51, 72);
    public override Color SeparatorDark => Color.FromArgb(47, 62, 83);
    public override Color SeparatorLight => Color.FromArgb(47, 62, 83);
}
