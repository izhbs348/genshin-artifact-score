using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace ArtifactScore.Core;

/// <summary>
/// Draws the dark navy / gold score card that floats to the right of the
/// substat column. Everything is rendered in physical pixels with per-pixel
/// alpha, so the same routine serves both the layered overlay window and the
/// control-panel preview.
/// </summary>
public static class OverlayRenderer
{
    private static readonly Color GoldTop = Color.FromArgb(255, 238, 195);
    private static readonly Color GoldBottom = Color.FromArgb(226, 168, 85);
    private static readonly Color GoldBorder = Color.FromArgb(216, 170, 96);
    private static readonly Color TitleColor = Color.FromArgb(243, 231, 209);
    private static readonly Color RowLabelColor = Color.FromArgb(214, 201, 178);
    private static readonly Color RowValueColor = Color.FromArgb(248, 232, 199);
    private static readonly Color CaptionColor = Color.FromArgb(206, 188, 156);

    private static readonly Lazy<HashSet<string>> InstalledFamilies = new(() =>
    {
        try
        {
            return new HashSet<string>(FontFamily.Families.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    });

    private static readonly string ChineseFamily = ResolveFamily(
        "Microsoft YaHei UI", "Microsoft YaHei", "Microsoft YaHei UI Light", "SimHei", "Segoe UI");

    private static readonly string NumberFamily = ResolveFamily(
        "Bahnschrift", "Segoe UI Semibold", "Segoe UI", "Arial");

    private static string ResolveFamily(params string[] candidates)
    {
        foreach (string name in candidates)
        {
            if (InstalledFamilies.Value.Contains(name)) return name;
        }
        return candidates[^1];
    }

    public static Bitmap Render(OverlayVisual visual, int cardWidth, int cardHeight, int shadowPad)
    {
        cardWidth = Math.Max(24, cardWidth);
        cardHeight = Math.Max(28, cardHeight);
        shadowPad = Math.Max(0, shadowPad);
        int width = cardWidth + shadowPad * 2;
        int height = cardHeight + shadowPad * 2;

        var bmp = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.CompositingQuality = CompositingQuality.HighQuality;

        var card = new RectangleF(shadowPad, shadowPad, cardWidth, cardHeight);
        float radius = Math.Max(5f, cardWidth * 0.073f);

        // ---- soft layered shadow inside the transparent margin ----
        if (shadowPad > 0)
        {
            for (int i = 0; i < 5; i++)
            {
                float grow = (shadowPad - 1f) * (1f - i * 0.19f);
                if (grow <= 0) continue;
                var sr = RectangleF.Inflate(card, grow, grow);
                using var sp = RoundedRect(sr, radius + grow);
                using var sb = new SolidBrush(Color.FromArgb(8 + i * 9, 2, 5, 10));
                g.FillPath(sb, sp);
            }
        }

        // ---- card body ----
        var cardPath = RoundedRect(card, radius);
        using (cardPath)
        {
            using (var fill = new LinearGradientBrush(
                       new PointF(card.Left, card.Top), new PointF(card.Left, card.Bottom),
                       Color.FromArgb(247, 35, 43, 61), Color.FromArgb(247, 19, 25, 37)))
            {
                g.FillPath(fill, cardPath);
            }

            // A faint warm sheen across the upper portion gives the card depth.
            var sheenRect = new RectangleF(card.Left + 1, card.Top + 1, card.Width - 2, card.Height * 0.42f);
            using (var sheen = new LinearGradientBrush(
                       new PointF(0, sheenRect.Top), new PointF(0, sheenRect.Bottom),
                       Color.FromArgb(19, 255, 238, 200), Color.FromArgb(0, 255, 238, 200)))
            using (var clip = RoundedRect(card, radius))
            {
                g.SetClip(clip);
                g.FillRectangle(sheen, sheenRect);
                g.ResetClip();
            }

            float borderWidth = Math.Max(1.15f, cardWidth * 0.0088f);
            using (var border = new Pen(GoldBorder, borderWidth))
            {
                border.LineJoin = LineJoin.Round;
                g.DrawPath(border, cardPath);
            }
            float inset = borderWidth + 2.0f;
            if (card.Width > inset * 2 + 4 && card.Height > inset * 2 + 4)
            {
                var inner = new RectangleF(card.Left + inset, card.Top + inset, card.Width - inset * 2, card.Height - inset * 2);
                using var innerPath = RoundedRect(inner, Math.Max(2f, radius - inset));
                using var innerPen = new Pen(Color.FromArgb(30, 255, 239, 204), Math.Max(0.8f, borderWidth * 0.55f));
                g.DrawPath(innerPen, innerPath);
            }
        }

        float padX = Math.Max(7f, cardWidth * 0.068f);
        float padTop = Math.Max(7f, cardWidth * 0.054f);
        float padBottom = padTop;
        float contentW = cardWidth - padX * 2;
        float baseX = card.Left + padX;
        float baseY = card.Top;
        float u = cardWidth / 208f;

        float titlePx = Math.Max(10f, cardWidth * 0.081f);
        float rowPx = Math.Max(9.4f, cardWidth * 0.0625f);
        float captionPx = Math.Max(9.2f, cardWidth * 0.058f);
        float scoreBasePx = Math.Max(28f, cardWidth * 0.360f);

        using var titleFont = CreateFont(ChineseFamily, titlePx, FontStyle.Bold);
        using var rowFont = CreateFont(ChineseFamily, rowPx, FontStyle.Regular);
        using var rowValueFont = CreateFont(ChineseFamily, rowPx, FontStyle.Bold);
        using var captionFont = CreateFont(ChineseFamily, captionPx, FontStyle.Regular);
        using var typographic = StringFormat.GenericTypographic;
        typographic.FormatFlags |= StringFormatFlags.NoWrap;

        var scorePath = BuildScorePath(visual.ScoreText, scoreBasePx, contentW, out float usedScorePx, out RectangleF scoreBounds);
        float titleHeight = titleFont.GetHeight(g);
        float gapTitleScore = Math.Max(1.5f, cardWidth * 0.007f);
        float sepBefore = cardWidth * 0.032f;
        float sepAfter = cardWidth * 0.046f;
        float rowStep = rowPx * 1.54f;
        bool hasRows = visual.Rows.Count > 0;
        bool hasCaption = !string.IsNullOrEmpty(visual.Caption);
        float captionGap = hasRows ? 0.020f * cardWidth : cardWidth * 0.030f;
        float captionHeight = hasCaption ? captionFont.GetHeight(g) : 0f;
        float separatorThickness = Math.Max(1f, cardWidth * 0.0065f);

        float contentHeight = titleHeight + gapTitleScore + scoreBounds.Height;
        if (hasRows)
            contentHeight += sepBefore + separatorThickness + sepAfter + rowStep * visual.Rows.Count;
        if (hasCaption)
            contentHeight += captionGap + captionHeight;

        float available = cardHeight - padTop - padBottom;
        float top = padTop + (visual.Placeholder
            ? Math.Max(0f, (available - contentHeight) * 0.30f)
            : Math.Max(0f, (available - contentHeight) * 0.04f));

        float y = baseY + top;
        float titleTop = y;

        // ---- diamond + title ----
        float diamondR = Math.Max(2.6f, titlePx * 0.29f);
        float diamondCx = baseX + diamondR * 1.05f;
        float diamondCy = titleTop + titleHeight * 0.50f;
        using (var diamondBrush = new LinearGradientBrush(
                   new PointF(diamondCx, diamondCy - diamondR), new PointF(diamondCx, diamondCy + diamondR),
                   GoldTop, GoldBottom))
        {
            g.FillPolygon(diamondBrush, new[]
            {
                new PointF(diamondCx, diamondCy - diamondR),
                new PointF(diamondCx + diamondR * 0.82f, diamondCy),
                new PointF(diamondCx, diamondCy + diamondR),
                new PointF(diamondCx - diamondR * 0.82f, diamondCy),
            });
        }

        using (var titleBrush = new SolidBrush(TitleColor))
        {
            float titleX = baseX + diamondR * 2.75f;
            g.DrawString("圣遗物评分", titleFont, titleBrush, new PointF(titleX, titleTop - titlePx * 0.18f), typographic);
        }

        y += titleHeight + gapTitleScore;

        // ---- big gradient score ----
        float scoreY = y;
        var translated = TranslatePath(scorePath, baseX - scorePath.GetBounds().X, scoreY - scorePath.GetBounds().Y);
        scorePath.Dispose();
        scorePath = translated;
        // v1.2.0: the big number can use a configurable band colour. The chosen
        // base colour is expanded into the same light→deep glossy gradient that
        // the classic gold digits used; everything else on the card stays gold.
        (Color chosenTop, Color chosenBottom) = visual.ScoreColor is Color chosen
            ? ScoreColorPalette.BuildGradient(chosen)
            : (GoldTop, GoldBottom);
        var scoreFillTop = visual.Placeholder ? Color.FromArgb(140, chosenTop) : chosenTop;
        var scoreFillBottom = visual.Placeholder ? Color.FromArgb(140, chosenBottom) : chosenBottom;
        using (var scoreBrush = new LinearGradientBrush(
                   new PointF(scorePath.GetBounds().Left, scorePath.GetBounds().Top),
                   new PointF(scorePath.GetBounds().Left, scorePath.GetBounds().Bottom),
                   scoreFillTop, scoreFillBottom))
        {
            // A faint glow in the chosen hue makes the number read well even at 720p.
            using (var glow = new Pen(visual.Placeholder
                       ? Color.FromArgb(0, scoreFillTop)
                       : Color.FromArgb(32, scoreFillTop),
                                      Math.Max(1f, usedScorePx * 0.017f)))
            {
                g.DrawPath(glow, scorePath);
            }
            g.FillPath(scoreBrush, scorePath);
        }
        RectangleF scoreDrawn = scorePath.GetBounds();
        scorePath.Dispose();
        y += scoreBounds.Height;

        // ---- separator, breakdown rows, or a caption ----
        if (hasRows)
        {
            float sepY = y + sepBefore;
            using (var sepBrush = new LinearGradientBrush(
                       new PointF(baseX, sepY), new PointF(baseX + contentW, sepY),
                       Color.FromArgb(0, 216, 170, 96), Color.FromArgb(120, 216, 170, 96)))
            using (var sepPen = new Pen(sepBrush, separatorThickness))
            {
                // Draw a symmetric, fading rule.
                using var full = new LinearGradientBrush(
                    new PointF(baseX, 0), new PointF(baseX + contentW, 0),
                    Color.FromArgb(0, 216, 170, 96), Color.FromArgb(0, 216, 170, 96));
                var blend = new ColorBlend(3)
                {
                    Colors = new[] { Color.FromArgb(0, 216, 170, 96), Color.FromArgb(135, 216, 170, 96), Color.FromArgb(0, 216, 170, 96) },
                    Positions = new[] { 0f, 0.5f, 1f },
                };
                full.InterpolationColors = blend;
                sepPen.Brush = full;
                g.DrawLine(sepPen, baseX, sepY, baseX + contentW, sepY);
            }

            y = sepY + separatorThickness + sepAfter;
            bool useFull = cardWidth >= 128f;
            for (int i = 0; i < visual.Rows.Count; i++)
            {
                var row = visual.Rows[i];
                string label = useFull ? row.FullLabel : row.ShortLabel;
                if (string.IsNullOrEmpty(label)) label = row.FullLabel;

                float rowY = y + rowStep * i - rowFont.GetHeight(g) * 0.08f;
                using var labelBrush = new SolidBrush(RowLabelColor);
                g.DrawString(label, rowFont, labelBrush, new PointF(baseX, rowY), typographic);

                string points = row.PointsText;
                SizeF valueSize = g.MeasureString(points, rowValueFont, int.MaxValue, typographic);
                using var valueBrush = new SolidBrush(RowValueColor);
                g.DrawString(points, rowValueFont, valueBrush,
                    new PointF(baseX + contentW - valueSize.Width, rowY), typographic);
            }
            y += rowStep * visual.Rows.Count;
        }

        if (hasCaption)
        {
            float capY = y + captionGap;
            using var capBrush = new SolidBrush(CaptionColor);
            var capSize = g.MeasureString(visual.Caption, captionFont, int.MaxValue, typographic);
            float centerX = card.Left + cardWidth / 2f;
            g.DrawString(visual.Caption, captionFont, capBrush,
                new PointF(centerX - capSize.Width / 2f, capY - captionFont.GetHeight(g) * 0.07f), typographic);

            float lineGap = Math.Max(6f, cardWidth * 0.034f);
            float lineLen = Math.Max(8f, (contentW - capSize.Width) / 2f - lineGap);
            if (lineLen > 10f)
            {
                float lineY = capY + captionFont.GetHeight(g) * 0.48f;
                using var capPen = new Pen(Color.FromArgb(85, 216, 170, 96), Math.Max(1f, cardWidth * 0.0045f));
                g.DrawLine(capPen, baseX, lineY, baseX + lineLen, lineY);
                g.DrawLine(capPen, baseX + contentW - lineLen, lineY, baseX + contentW, lineY);
            }
        }

        return bmp;
    }

    private static GraphicsPath BuildScorePath(string text, float basePx, float maxWidth, out float usedPx, out RectangleF bounds)
    {
        float px = basePx;
        GraphicsPath path;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            path = MakeTextPath(text, NumberFamily, px, FontStyle.Bold);
            bounds = path.GetBounds();
            if (bounds.Width <= maxWidth || px <= 10f)
            {
                usedPx = px;
                return path;
            }
            path.Dispose();
            px *= maxWidth / bounds.Width * 0.985f;
        }
        usedPx = px;
        path = MakeTextPath(text, NumberFamily, px, FontStyle.Bold);
        bounds = path.GetBounds();
        return path;
    }

    private static GraphicsPath MakeTextPath(string text, string familyName, float px, FontStyle style)
    {
        var family = new FontFamily(familyName);
        try
        {
            FontStyle actual = family.IsStyleAvailable(style) ? style : FontStyle.Regular;
        var path = new GraphicsPath();
        // Bahnschrift's "4" (and some other glyphs) is built from overlapping
        // strokes. GraphicsPath defaults to the Alternate (even-odd) fill rule,
        // which leaves a small dark hole where the crossbar meets the stem.
        // The glyphs' real counters are wound the opposite way, so Winding
        // fills the overlap solid while keeping counters (8, 0, 9, 6...) open.
        path.FillMode = FillMode.Winding;
        path.AddString(text, family, (int)actual, px, PointF.Empty, StringFormat.GenericTypographic);
        return path;
        }
        finally
        {
            family.Dispose();
        }
    }

    private static GraphicsPath TranslatePath(GraphicsPath path, float dx, float dy)
    {
        var clone = (GraphicsPath)path.Clone();
        using var matrix = new Matrix();
        matrix.Translate(dx, dy);
        clone.Transform(matrix);
        return clone;
    }

    private static Font CreateFont(string family, float px, FontStyle style)
    {
        try
        {
            return new Font(family, Math.Max(1f, px), style, GraphicsUnit.Pixel);
        }
        catch
        {
            return new Font(FontFamily.GenericSansSerif, Math.Max(1f, px), style, GraphicsUnit.Pixel);
        }
    }

    private static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        if (radius <= 0.01f)
        {
            path.AddRectangle(rect);
            return path;
        }
        float d = radius * 2f;
        if (d > rect.Width) d = rect.Width;
        if (d > rect.Height) d = rect.Height;
        path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
        path.CloseFigure();
        return path;
    }
}
