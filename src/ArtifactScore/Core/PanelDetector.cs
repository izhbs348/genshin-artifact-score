using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ArtifactScore.Core;

/// <summary>
/// Finds the cream-colored artifact detail panel by chroma, without relying on
/// fixed screen coordinates. A coarse 1/3–1/4 scale pass identifies the panel;
/// a full-resolution pass then refines its bounding box to within about one pixel.
/// </summary>
public static class PanelDetector
{
    private const double RefR = 0.34655;
    private const double RefG = 0.33627;
    private const double RefB = 0.31718;
    // The cream detail panel is an exact UI colour (#ECE5D8): 236,229,216.
    // 0.020 used to be far too loose — bright beige in-game backgrounds (e.g.
    // 190,177,161, distance ≈ 0.018) were classified as panel pixels and merged
    // with the cream body. That inflated the detected width from 655 to ~838 px
    // (moving/resizing the overlay card) and sometimes broke the aspect filter,
    // causing "未检测到圣遗物详情面板". Real UI pixels sit well inside 0.010.
    //
    // v1.2.4: chroma alone is still not enough for bright misty beige scenes
    // (e.g. a different account's inventory background). Pixels like
    // (200,193,180) are only ~0.004 from the reference chroma but are ~60 RGB
    // away from the cream panel, and they merged with the panel into a
    // ~892×900 component (aspect 0.99 → rejected → false "no panel" and a
    // character-page fallback with a misplaced card). Therefore the first pass
    // now also requires absolute RGB closeness to the real panel colour. If
    // that strict pass finds no panel (dimmed / colour-shifted / HDR captures),
    // we fall back to the old chroma-only mask and then to near-white, exactly
    // as before.
    private const double CreamTolerance = 0.010;
    private const int RefR8 = 236;
    private const int RefG8 = 229;
    private const int RefB8 = 216;
    private const double CreamRgbTolerance = 32.0;

    private enum MaskMode
    {
        /// <summary>Preferred: exact cream hue + close absolute RGB to #ECE5D8.</summary>
        StrictCream,
        /// <summary>Legacy chroma-only mask for tinted / dimmed UI.</summary>
        Cream,
        /// <summary>Legacy chroma-only mask plus near-white fallback for overexposure.</summary>
        CreamOrNearWhite,
    }

    private readonly struct Component
    {
        public readonly int Area;
        public readonly Rectangle Bounds;

        public Component(int area, Rectangle bounds)
        {
            Area = area;
            Bounds = bounds;
        }
    }

    public static Rectangle? Detect(Bitmap screenshot)
    {
        if (screenshot.Width < 320 || screenshot.Height < 200) return null;

        // Coarse pass. Keep the thumbnail around 700 px wide (320–1000 px).
        double scale = Math.Min(1.0, 720.0 / screenshot.Width);
        int tw = Math.Max(1, (int)Math.Round(screenshot.Width * scale));
        int th = Math.Max(1, (int)Math.Round(screenshot.Height * scale));

        using var thumb = new Bitmap(tw, th, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(thumb))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.SmoothingMode = SmoothingMode.None;
            g.DrawImage(screenshot, new Rectangle(0, 0, tw, th), 0, 0, screenshot.Width, screenshot.Height, GraphicsUnit.Pixel);
        }

        Component? best = null;
        MaskMode mode = MaskMode.StrictCream;
        foreach (MaskMode candidateMode in new[]
                 {
                     MaskMode.StrictCream, MaskMode.Cream, MaskMode.CreamOrNearWhite,
                 })
        {
            byte[] candidateMask = BuildMask(thumb, candidateMode);
            Component? candidate = PickBest(candidateMask, tw, th);
            if (candidate == null) continue;
            best = candidate;
            mode = candidateMode;
            break;
        }
        if (best == null) return null;

        // Refine at full resolution around the coarse bounding box.
        double fx = screenshot.Width / (double)tw;
        double fy = screenshot.Height / (double)th;
        int pad = Math.Max(10, (int)Math.Ceiling(Math.Max(fx, fy) * 7));
        int lx = Math.Max(0, (int)Math.Floor(best.Value.Bounds.Left * fx) - pad);
        int ly = Math.Max(0, (int)Math.Floor(best.Value.Bounds.Top * fy) - pad);
        int rx = Math.Min(screenshot.Width, (int)Math.Ceiling(best.Value.Bounds.Right * fx) + pad);
        int ry = Math.Min(screenshot.Height, (int)Math.Ceiling(best.Value.Bounds.Bottom * fy) + pad);
        if (rx - lx < 20 || ry - ly < 20) return null;

        int cropW = rx - lx;
        int cropH = ry - ly;
        // Refine at up to ~0.55 MP so a 4K screen stays cheap. Mapping the bbox
        // back costs at most ~1.5 px, far below our ROI/placement margins.
        double refineScale = Math.Min(1.0, Math.Sqrt(550_000.0 / (cropW * (double)cropH)));
        int refineW = Math.Max(20, (int)Math.Round(cropW * refineScale));
        int refineH = Math.Max(20, (int)Math.Round(cropH * refineScale));
        using var crop = new Bitmap(refineW, refineH, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(crop))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = refineScale >= 0.999 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = refineScale >= 0.999 ? PixelOffsetMode.Half : PixelOffsetMode.HighQuality;
            g.DrawImage(screenshot, new Rectangle(0, 0, crop.Width, crop.Height), lx, ly, cropW, cropH, GraphicsUnit.Pixel);
        }

        byte[] fullMask = BuildMask(crop, mode);
        var fullComponents = FindComponents(fullMask, crop.Width, crop.Height, Math.Max(64, (int)(crop.Width * (double)crop.Height * 0.015)));
        Component? refined = null;
        foreach (var c in fullComponents)
        {
            double ratio = c.Bounds.Width / (double)c.Bounds.Height;
            if (ratio < 0.55 || ratio > 0.95) continue;
            if (c.Bounds.Height < crop.Height * 0.40) continue;
            if (refined == null || c.Area > refined.Value.Area) refined = c;
        }
        if (refined != null)
        {
            var b = refined.Value.Bounds;
            double mx = cropW / (double)refineW;
            double my = cropH / (double)refineH;
            return new Rectangle(
                lx + (int)Math.Round(b.X * mx),
                ly + (int)Math.Round(b.Y * my),
                Math.Max(1, (int)Math.Round(b.Width * mx)),
                Math.Max(1, (int)Math.Round(b.Height * my)));
        }

        // Fallback to the coarse bounding box mapped back to physical pixels.
        var cb = best.Value.Bounds;
        return new Rectangle(
            (int)Math.Round(cb.X * fx),
            (int)Math.Round(cb.Y * fy),
            Math.Max(1, (int)Math.Round(cb.Width * fx)),
            Math.Max(1, (int)Math.Round(cb.Height * fy)));
    }

    private static Component? PickBest(byte[] mask, int w, int h)
    {
        var components = FindComponents(mask, w, h, Math.Max(32, (int)(w * (double)h * 0.002)));
        Component? best = null;
        int areaFloor = (int)(w * (double)h * 0.020);
        foreach (var c in components)
        {
            if (c.Area < areaFloor) continue;
            double ratio = c.Bounds.Width / (double)c.Bounds.Height;
            if (ratio < 0.55 || ratio > 0.95) continue;
            if (c.Bounds.Height < h * 0.20) continue;
            if (best == null || c.Area > best.Value.Area) best = c;
        }
        return best;
    }

    private static byte[] BuildMask(Bitmap bmp, MaskMode mode)
    {
        bool includeNearWhite = mode == MaskMode.CreamOrNearWhite;
        bool requireRgbClose = mode == MaskMode.StrictCream;
        int w = bmp.Width, h = bmp.Height;
        byte[] mask = new byte[w * h];
        BitmapData data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            byte[] row = new byte[w * 4];
            for (int y = 0; y < h; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, w * 4);
                int o = y * w;
                for (int x = 0; x < w; x++, o++)
                {
                    int i = x * 4;
                    int b = row[i];
                    int g = row[i + 1];
                    int r = row[i + 2];
                    int sum = r + g + b;
                    bool cream = false;
                    if (sum > 0)
                    {
                        double luminance = 0.299 * r + 0.587 * g + 0.114 * b;
                        if (luminance >= 145.0)
                        {
                            double dr = r / (double)sum - RefR;
                            double dg = g / (double)sum - RefG;
                            double db = b / (double)sum - RefB;
                            cream = dr * dr + dg * dg + db * db <= CreamTolerance * CreamTolerance;
                            if (cream && requireRgbClose)
                            {
                                // The UI panel is the exact colour #ECE5D8. Real
                                // panel interiors sit essentially at zero RGB
                                // distance; the 32-unit allowance tolerates mild
                                // colour-management shifts while rejecting bright
                                // beige fog that happens to share the same hue.
                                double er = r - RefR8;
                                double eg = g - RefG8;
                                double eb = b - RefB8;
                                cream = er * er + eg * eg + eb * eb <= CreamRgbTolerance * CreamRgbTolerance;
                            }
                        }
                    }
                    if (!cream && includeNearWhite)
                    {
                        int mn = Math.Min(r, Math.Min(g, b));
                        int mx = Math.Max(r, Math.Max(g, b));
                        // Overexposed / HDR-tone-mapped cream can become near white.
                        cream = mn >= 240 && mx - mn <= 15;
                    }
                    mask[o] = cream ? (byte)1 : (byte)0;
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return mask;
    }

    private static List<Component> FindComponents(byte[] mask, int w, int h, int minArea)
    {
        var result = new List<Component>();
        int n = w * h;
        bool[] visited = new bool[n];
        int[] queue = new int[n];
        for (int start = 0; start < n; start++)
        {
            if (mask[start] == 0 || visited[start]) continue;
            int head = 0, tail = 0;
            queue[tail++] = start;
            visited[start] = true;
            int area = 0;
            int minX = w, minY = h, maxX = -1, maxY = -1;
            while (head < tail)
            {
                int p = queue[head++];
                area++;
                int x = p % w;
                int y = p / w;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;

                if (x > 0)
                {
                    int q = p - 1;
                    if (mask[q] != 0 && !visited[q]) { visited[q] = true; queue[tail++] = q; }
                }
                if (x + 1 < w)
                {
                    int q = p + 1;
                    if (mask[q] != 0 && !visited[q]) { visited[q] = true; queue[tail++] = q; }
                }
                if (y > 0)
                {
                    int q = p - w;
                    if (mask[q] != 0 && !visited[q]) { visited[q] = true; queue[tail++] = q; }
                }
                if (y + 1 < h)
                {
                    int q = p + w;
                    if (mask[q] != 0 && !visited[q]) { visited[q] = true; queue[tail++] = q; }
                }
            }
            if (area >= minArea)
                result.Add(new Component(area, new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1)));
        }
        return result;
    }
}
