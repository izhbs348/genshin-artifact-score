using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace ArtifactScore.Core;

public sealed class OcrReadResult
{
    public List<OcrTextLine> Lines { get; init; } = new();
    public double OcrMs { get; init; }
    public double PrepMs { get; init; }
    public int InputWidth { get; init; }
    public int InputHeight { get; init; }
    public Rectangle Roi { get; init; }
    public double Scale { get; init; }
}

/// <summary>How white character-screen glyphs are isolated from the scene.</summary>
public enum WhiteTextMaskMode
{
    /// <summary>Red-channel high-pass: best on the classic blue/teal scene.</summary>
    RedHighPass,
    /// <summary>min(R,G,B) high-pass: robust on warm / golden / other bright scenes.</summary>
    WhitenessHighPass,
}

/// <summary>
/// Thin wrapper around the built-in Windows.Media.Ocr Chinese engine.
/// No network access, model downloads or third-party OCR binaries are required.
/// </summary>
public sealed class SubstatOcr : IDisposable
{
    private readonly OcrEngine _engine;

    private SubstatOcr(OcrEngine engine) => _engine = engine;

    public string LanguageTag => _engine.RecognizerLanguage.LanguageTag;

    public static SubstatOcr? TryCreate(out string error)
    {
        error = "";
        try
        {
            OcrEngine? engine = null;
            try
            {
                engine = OcrEngine.TryCreateFromLanguage(new Language("zh-Hans-CN"));
            }
            catch
            {
                // Fall through to the installed-language scan below.
            }
            if (engine == null)
            {
                foreach (var lang in OcrEngine.AvailableRecognizerLanguages)
                {
                    if (lang.LanguageTag.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase) ||
                        lang.LanguageTag.StartsWith("zh-CN", StringComparison.OrdinalIgnoreCase))
                    {
                        engine = OcrEngine.TryCreateFromLanguage(lang);
                        if (engine != null) break;
                    }
                }
            }
            if (engine == null)
            {
                error = "未找到简体中文 OCR 语言包（Windows.Media.Ocr，zh-Hans-CN）。";
                return null;
            }
            return new SubstatOcr(engine);
        }
        catch (Exception ex)
        {
            error = "初始化 Windows OCR 失败：" + ex.Message;
            return null;
        }
    }

    public Task<OcrReadResult> ReadStatsAsync(Bitmap screenshot, Rectangle panel, double scale, CancellationToken ct = default)
    {
        return ReadRegionAsync(screenshot, ArtifactGeometry.SubstatRoi(panel), scale, false, ct);
    }

    /// <summary>
    /// OCR an arbitrary screen region. For the character artifact screen the
    /// right-hand text is white over a colourful scene, so whiteTextMask turns
    /// bright neutral glyphs into black-on-white before recognition.
    /// </summary>
    public Task<OcrReadResult> ReadRegionAsync(
        Bitmap screenshot, Rectangle region, double scale, bool whiteTextMask, CancellationToken ct = default)
        => ReadRegionAsync(screenshot, region, scale, whiteTextMask, WhiteTextMaskMode.RedHighPass, ct);

    public async Task<OcrReadResult> ReadRegionAsync(
        Bitmap screenshot, Rectangle region, double scale, bool whiteTextMask,
        WhiteTextMaskMode maskMode, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Rectangle roi = region;
        roi.Intersect(new Rectangle(0, 0, screenshot.Width, screenshot.Height));
        if (roi.Width < 20 || roi.Height < 20)
            throw new InvalidOperationException("词条 ROI 太小，无法识别");

        int outW = Math.Max(1, (int)Math.Round(roi.Width * scale));
        int outH = Math.Max(1, (int)Math.Round(roi.Height * scale));
        if (outW > OcrEngine.MaxImageDimension || outH > OcrEngine.MaxImageDimension)
        {
            double fit = Math.Min(OcrEngine.MaxImageDimension / (double)outW, OcrEngine.MaxImageDimension / (double)outH);
            outW = Math.Max(1, (int)Math.Floor(outW * fit));
            outH = Math.Max(1, (int)Math.Floor(outH * fit));
        }

        var prep = Stopwatch.StartNew();
        int stride;
        byte[] pixels = new byte[outW * outH * 4];
        if (scale == 1.0 && outW == roi.Width && outH == roi.Height &&
            screenshot.PixelFormat == PixelFormat.Format32bppArgb)
        {
            // 2560x1600 character page reads at 1.0x: copy the ROI straight
            // from the captured bitmap instead of allocating an intermediate
            // bitmap and going through GDI's DrawImage (saves several ms and
            // avoids any resampling of the pixels OCR is about to binarize).
            BitmapData src = screenshot.LockBits(roi, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                stride = src.Stride;
                if (stride == outW * 4)
                {
                    Marshal.Copy(src.Scan0, pixels, 0, pixels.Length);
                }
                else
                {
                    for (int y = 0; y < outH; y++)
                        Marshal.Copy(src.Scan0 + y * stride, pixels, y * outW * 4, outW * 4);
                }
            }
            finally
            {
                screenshot.UnlockBits(src);
            }
        }
        else
        {
            using var big = new Bitmap(outW, outH, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(big))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.SmoothingMode = SmoothingMode.None;
                g.DrawImage(screenshot, new Rectangle(0, 0, outW, outH), roi.X, roi.Y, roi.Width, roi.Height, GraphicsUnit.Pixel);
            }

            BitmapData bd = big.LockBits(new Rectangle(0, 0, outW, outH), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                stride = bd.Stride;
                if (stride == outW * 4)
                {
                    Marshal.Copy(bd.Scan0, pixels, 0, pixels.Length);
                }
                else
                {
                    for (int y = 0; y < outH; y++)
                        Marshal.Copy(bd.Scan0 + y * stride, pixels, y * outW * 4, outW * 4);
                }
            }
            finally
            {
                big.UnlockBits(bd);
            }
        }

        if (whiteTextMask)
        {
            ApplyWhiteTextMask(pixels, outW, outH, maskMode);
        }

        // GDI's BitBlt leaves the alpha byte at 0; OCR expects opaque pixels.
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;

        var ibuf = CryptographicBuffer.CreateFromByteArray(pixels);
        SoftwareBitmap sb = SoftwareBitmap.CreateCopyFromBuffer(
            ibuf, BitmapPixelFormat.Bgra8, outW, outH, BitmapAlphaMode.Premultiplied);
        double prepMs = prep.Elapsed.TotalMilliseconds;
        var ocr = Stopwatch.StartNew();
        OcrResult result;
        try
        {
            ct.ThrowIfCancellationRequested();
            result = await _engine.RecognizeAsync(sb);
        }
        finally
        {
            sb.Dispose();
        }
        double ocrMs = ocr.Elapsed.TotalMilliseconds;
        ct.ThrowIfCancellationRequested();

        float sx = roi.Width / (float)outW;
        float sy = roi.Height / (float)outH;
        var lines = new List<OcrTextLine>();
        foreach (var line in result.Lines)
        {
            if (line.Words.Count == 0) continue;
            float left = float.MaxValue, top = float.MaxValue, right = float.MinValue, bottom = float.MinValue;
            foreach (var word in line.Words)
            {
                var r = word.BoundingRect;
                float x0 = (float)r.X;
                float y0 = (float)r.Y;
                float x1 = (float)(r.X + r.Width);
                float y1 = (float)(r.Y + r.Height);
                if (x0 < left) left = x0;
                if (y0 < top) top = y0;
                if (x1 > right) right = x1;
                if (y1 > bottom) bottom = y1;
            }
            lines.Add(new OcrTextLine
            {
                Text = line.Text,
                Bounds = new RectangleF(
                    roi.X + left * sx,
                    roi.Y + top * sy,
                    Math.Max(1f, (right - left) * sx),
                    Math.Max(1f, (bottom - top) * sy)),
            });
        }
        return new OcrReadResult
        {
            Lines = lines,
            OcrMs = ocrMs,
            PrepMs = prepMs,
            InputWidth = outW,
            InputHeight = outH,
            Roi = roi,
            Scale = scale,
        };
    }

    public void Dispose()
    {
        // OcrEngine is a WinRT object; releasing our reference is sufficient.
    }

    /// <summary>
    /// Isolates white glyphs on the character artifacts view. The red-channel
    /// high-pass works on the classic blue scene but breaks on the bright
    /// golden "圣遗物推荐" backdrop, where R is already high everywhere and
    /// glow edges corrupt the OCR text ("暴击伤害+19.4%0", "防御力+7：3%").
    /// WhitenessHighPass uses min(R,G,B) instead: white glyphs are bright in
    /// ALL channels while both blue and golden backgrounds keep a low minimum
    /// channel. The caller picks the mode from the scene's mean R/B ratio.
    /// Both modes share the same Gaussian high-pass, which suppresses flat
    /// highlight bars and preserves glyph strokes at 720p-4K.
    /// </summary>
    private static void ApplyWhiteTextMask(byte[] pixels, int width, int height, WhiteTextMaskMode mode)
    {
        int n = width * height;
        bool whiteness = mode == WhiteTextMaskMode.WhitenessHighPass;
        float floor = whiteness ? 180f : 130f;
        float[] red = new float[n];
        for (int i = 0, p = 0; i < n; i++, p += 4)
        {
            byte b = pixels[p];
            byte g = pixels[p + 1];
            byte r = pixels[p + 2];
            red[i] = whiteness ? Math.Min(r, Math.Min(g, b)) : r;
        }

        float[] kernel = Kernel;
        const int radius = 15;

        float[] temp = new float[n];
        // The Gaussian mask used to take ~30 ms of every 65 ms character-page
        // frame on one thread. Each row/column is independent, so run both
        // separable passes in parallel; the arithmetic (and therefore the
        // exact mask pixels) is unchanged. Small recovery bands stay sequential
        // to avoid scheduling overhead.
        bool parallel = n >= 120_000;
        void BlurRow(int y)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                float acc = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    int sx = x + k;
                    if (sx < 0) sx = 0; else if (sx >= width) sx = width - 1;
                    acc += kernel[k + radius] * red[row + sx];
                }
                temp[row + x] = acc;
            }
        }
        if (parallel) Parallel.For(0, height, BlurRow);
        else for (int y = 0; y < height; y++) BlurRow(y);

        float[] blur = new float[n];
        void BlurColumn(int y)
        {
            for (int x = 0; x < width; x++)
            {
                float acc = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    int sy = y + k;
                    if (sy < 0) sy = 0; else if (sy >= height) sy = height - 1;
                    acc += kernel[k + radius] * temp[sy * width + x];
                }
                blur[y * width + x] = acc;
            }
        }
        if (parallel) Parallel.For(0, height, BlurColumn);
        else for (int y = 0; y < height; y++) BlurColumn(y);
        for (int i = 0, p = 0; i < n; i++, p += 4)
        {
            bool glyph = red[i] > floor && red[i] - blur[i] > 16f;
            byte v = glyph ? (byte)0 : (byte)255;
            pixels[p] = v;
            pixels[p + 1] = v;
            pixels[p + 2] = v;
        }
    }

    private static readonly float[] Kernel = BuildKernel();

    private static float[] BuildKernel()
    {
        const float sigma = 5f;
        const int radius = 15;
        float[] kernel = new float[radius * 2 + 1];
        double sum = 0;
        for (int k = -radius; k <= radius; k++)
        {
            double v = Math.Exp(-(k * k) / (2.0 * sigma * sigma));
            kernel[k + radius] = (float)v;
            sum += v;
        }
        for (int k = 0; k < kernel.Length; k++) kernel[k] /= (float)sum;
        return kernel;
    }
}
