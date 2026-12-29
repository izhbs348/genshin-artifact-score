using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ArtifactScore.Core;

public enum AnalysisFailureKind
{
    None,
    NoPanel,
    OcrError,
    NoSpace,
}

public sealed class AnalysisResult
{
    public bool Success { get; init; }
    public AnalysisFailureKind Failure { get; init; }
    public ArtifactScreenMode Mode { get; init; }
    public string Error { get; init; } = "";
    public Rectangle Panel { get; init; }
    public Rectangle SubstatRoi { get; init; }
    public RectangleF SubstatBounds { get; init; }
    public string ArtifactSlot { get; init; } = "";
    public int ImageWidth { get; init; }
    public int ImageHeight { get; init; }
    public double DetectMs { get; init; }
    public double OcrMs { get; init; }
    /// <summary>Total image preparation (crop/scale/white-text mask) across all OCR calls.</summary>
    public double PrepMs { get; init; }
    /// <summary>Number of Windows OCR calls made for this frame (success or failure).</summary>
    public int OcrCalls { get; init; }
    public double TotalMs { get; init; }
    public OcrReadResult? Ocr { get; init; }
    public FrameParseResult? Parsed { get; init; }
    public ScoreResult? Score { get; init; }
    public OverlayPlacement? Placement { get; init; }
    public string OcrInput { get; init; } = "";
}

/// <summary>One-shot image analysis shared by self-test, --analyze and the live loop.</summary>
public static class AnalysisPipeline
{
    public static async Task<AnalysisResult> AnalyzeAsync(
        Bitmap image,
        SubstatOcr ocr,
        IReadOnlyDictionary<StatKey, double> weights,
        CancellationToken ct = default)
        => await AnalyzeAsync(image, ocr, weights, preferredMode: null, ct).ConfigureAwait(false);

    /// <summary>
    /// v1.2.5 live-loop fast path. When the previous frame was the character
    /// artifacts page, passing <see cref="ArtifactScreenMode.Character"/> skips
    /// the full-screen cream-panel scan and tries only the character parser.
    /// The caller must fall back to the normal (panel-first) pipeline if this
    /// call fails, so a switch to the inventory page is still detected on the
    /// next frame. Other callers (CLI, self-test, auto-action verification) use
    /// the full two-mode pipeline.
    /// </summary>
    public static async Task<AnalysisResult> AnalyzeAsync(
        Bitmap image,
        SubstatOcr ocr,
        IReadOnlyDictionary<StatKey, double> weights,
        ArtifactScreenMode? preferredMode,
        CancellationToken ct = default)
    {
        var total = Stopwatch.StartNew();
        bool characterOnly = preferredMode == ArtifactScreenMode.Character;
        Rectangle? panel = null;
        double detectMs = 0;
        if (!characterOnly)
        {
            var detect = Stopwatch.StartNew();
            panel = PanelDetector.Detect(image);
            detect.Stop();
            detectMs = detect.Elapsed.TotalMilliseconds;
        }
        var parseErrors = new List<string>();
        double ocrMs = 0;
        double prepMs = 0;
        int ocrCalls = 0;
        OcrReadResult? lastOcr = null;
        FrameParseResult? lastParsed = null;
        string lastInput = "";
        AnalysisResult? inventoryFailure = null;

        if (panel != null)
        {
            var roi = ArtifactGeometry.SubstatRoi(panel.Value);
            var blockRoi = ArtifactGeometry.SubstatBlockRoi(panel.Value);
            FrameParseResult? bestParsed = null;
            OcrReadResult? bestRead = null;
            string bestInput = "";

            async Task TryInventoryAsync(Rectangle region, bool blockMode, double scale, string label)
            {
                var read = await ocr.ReadRegionAsync(image, region, scale, whiteTextMask: false, ct);
                ocrMs += read.OcrMs;
                prepMs += read.PrepMs;
                ocrCalls++;
                FrameParseResult parsed;
                if (blockMode)
                {
                    parsed = SubstatFrameParser.ParseSubstatBlock(read.Lines);
                    if (!parsed.Valid)
                        parseErrors.Add($"{label} {scale:0.0}x: {parsed.Error}");
                }
                else
                {
                    parsed = SubstatFrameParser.Parse(read.Lines);
                    if (!parsed.Valid && read.Lines.Count > 4)
                    {
                        // The width-anchored ROI can include the green set name
                        // below row 4; ignore only trailing prose lines that carry
                        // no stat label. Malformed stat lines still fail.
                        var lenient = SubstatFrameParser.ParseAllowTrailingProse(read.Lines);
                        if (lenient.Valid) parsed = lenient;
                        else parseErrors.Add($"{label} {scale:0.0}x: {parsed.Error}；宽容解析: {lenient.Error}");
                    }
                    else if (!parsed.Valid)
                    {
                        parseErrors.Add($"{label} {scale:0.0}x: {parsed.Error}");
                    }
                }
                if (parsed.Valid && (bestParsed == null || parsed.Stats.Count > bestParsed.Stats.Count))
                {
                    bestParsed = parsed;
                    bestRead = read;
                    bestInput = $"{label} {read.InputWidth}x{read.InputHeight} @ {scale:0.0}x";
                }
            }

            // Primary fast path: tight ROI. Try the fallback scale when fewer
            // than 4 rows were read (a clipped row or a transient OCR miss).
            foreach (double scale in new[] { ArtifactGeometry.OcrUpscale, ArtifactGeometry.OcrFallbackUpscale })
            {
                await TryInventoryAsync(roi, blockMode: false, scale, "紧 ROI");
                if (bestParsed != null && bestParsed.Stats.Count >= 4) break;
            }

            // v1.2.2 fallback: a generous block that starts at the cream-body
            // top and ends at the set-name line. It tolerates leading "+20" /
            // purple "祝圣之霜定义" banner lines and a vertically shifted
            // substat block without hard-failing on the extra OCR lines.
            if (bestParsed == null || bestParsed.Stats.Count < 4)
            {
                foreach (double scale in new[] { ArtifactGeometry.OcrUpscale, ArtifactGeometry.OcrFallbackUpscale })
                {
                    await TryInventoryAsync(blockRoi, blockMode: true, scale, "宽 ROI");
                    if (bestParsed != null && bestParsed.Stats.Count >= 4) break;
                }
            }

            if (bestParsed != null)
            {
                lastParsed = bestParsed;
                lastOcr = bestRead;
                lastInput = bestInput;
            }

            if (lastParsed != null && lastParsed.Valid)
            {
                var textRight = lastParsed.Stats.Max(s => s.Bounds.Right);
                // v1.2.2: anchor the card to the first substat row, not the
                // cream-panel top. Extra UI banners can move the cream body and
                // substats together; the card must stay aligned with the rows.
                var firstTop = lastParsed.Stats.Min(s => s.Bounds.Top);
                var placement = OverlayLayout.Compute(panel.Value, textRight, firstTop);
                if (placement != null)
                {
                    var stats = lastParsed.Stats;
                    var score = Scoring.Compute(stats, weights);
                    return new AnalysisResult
                    {
                        Success = true,
                        Mode = ArtifactScreenMode.Inventory,
                        Panel = panel.Value,
                        SubstatRoi = roi,
                        SubstatBounds = UnionBounds(stats),
                        ImageWidth = image.Width,
                        ImageHeight = image.Height,
                        DetectMs = detectMs,
                        OcrMs = ocrMs,
                        PrepMs = prepMs,
                        OcrCalls = ocrCalls,
                        TotalMs = total.Elapsed.TotalMilliseconds,
                        Ocr = lastOcr,
                        Parsed = lastParsed,
                        Score = score,
                        Placement = placement,
                        OcrInput = lastInput,
                    };
                }
                inventoryFailure = new AnalysisResult
                {
                    Success = false,
                    Mode = ArtifactScreenMode.Inventory,
                    Failure = AnalysisFailureKind.NoSpace,
                    Error = "词条右侧空间不足，无法放置评分卡",
                    Panel = panel.Value,
                    SubstatRoi = roi,
                    SubstatBounds = UnionBounds(lastParsed.Stats),
                    ImageWidth = image.Width,
                    ImageHeight = image.Height,
                    DetectMs = detectMs,
                    OcrMs = ocrMs,
                    PrepMs = prepMs,
                    OcrCalls = ocrCalls,
                    TotalMs = total.Elapsed.TotalMilliseconds,
                    Ocr = lastOcr,
                    Parsed = lastParsed,
                    OcrInput = lastInput,
                };
            }
            else
            {
                inventoryFailure = new AnalysisResult
                {
                    Success = false,
                    Mode = ArtifactScreenMode.Inventory,
                    Failure = AnalysisFailureKind.OcrError,
                    Error = parseErrors.Count > 0 ? string.Join("；", parseErrors) : "未识别到词条",
                    Panel = panel.Value,
                    SubstatRoi = roi,
                    ImageWidth = image.Width,
                    ImageHeight = image.Height,
                    DetectMs = detectMs,
                    OcrMs = ocrMs,
                    PrepMs = prepMs,
                    OcrCalls = ocrCalls,
                    TotalMs = total.Elapsed.TotalMilliseconds,
                    Ocr = lastOcr,
                    Parsed = lastParsed,
                    OcrInput = lastInput,
                };
            }
        }

        // No cream panel (or inventory OCR failed): try the character artifacts
        // view, which has white text over a colourful scene and no solid panel.
        Rectangle charRegion = CharacterGeometry.SearchRegion(image.Width, image.Height);
        CharacterFrameParseResult? bestChar = null;
        OcrReadResult? bestCharRead = null;
        string bestCharInput = "";
        double bestCharScale = 1.0;
        WhiteTextMaskMode bestCharMask = WhiteTextMaskMode.RedHighPass;
        // v1.2.5: the classic blue scene needs the red-channel mask, while the
        // bright golden "圣遗物推荐" scene loses rows/noises values under that
        // mask. Pick the primary mask from the scene's mean R/B ratio and fall
        // back to the other mask only if the primary did not yield 4 rows.
        WhiteTextMaskMode primaryMask = PreferWhitenessMask(image, charRegion)
            ? WhiteTextMaskMode.WhitenessHighPass
            : WhiteTextMaskMode.RedHighPass;
        // v1.2.5: at 1440p/1600p/4K the 1.0x pass already renders substat rows
        // 30-45 px high, far above OCR's minimum. The old 1.5x fallback added a
        // second heavy full-region OCR (mask + engine) on every failed or
        // partial frame during artifact switches, which was a major part of
        // the 2-4 s stalls. Keep the upscaled fallbacks for 720p-1200p where
        // they are actually needed, and rely on targeted row recovery above
        // 1400 px.
        double[] charScales = image.Height >= 1400
            ? new[] { 1.0 }
            : image.Height >= 900
                ? new[] { 1.5, 2.0 }
                : new[] { 2.0, 2.5 };
        string MaskLabel(WhiteTextMaskMode mask)
        {
            if (mask == WhiteTextMaskMode.WhitenessHighPass)
                return primaryMask == WhiteTextMaskMode.WhitenessHighPass ? "白字蒙版·白度" : "白字蒙版·白度回退";
            return primaryMask == WhiteTextMaskMode.WhitenessHighPass ? "白字蒙版·红通道回退" : "白字蒙版";
        }
        async Task ScanCharacterAsync(bool wide, WhiteTextMaskMode mask)
        {
            if (wide) charRegion = CharacterGeometry.WideSearchRegion(image.Width, image.Height);
            string inputPrefix = wide ? "角色界面(宽搜)" : "角色界面";
            string errorPrefix = wide ? "角色界面宽搜" : "角色界面";
            if (mask != primaryMask)
                errorPrefix += mask == WhiteTextMaskMode.WhitenessHighPass ? "(白度回退)" : "(红通道回退)";
            foreach (double scale in charScales)
            {
                var read = await ocr.ReadRegionAsync(image, charRegion, scale, whiteTextMask: true, mask, ct);
                ocrMs += read.OcrMs;
                prepMs += read.PrepMs;
                ocrCalls++;
                var parsed = CharacterFrameParser.Parse(read.Lines);
                if (parsed.Valid && (bestChar == null || parsed.Stats.Count > bestChar.Stats.Count))
                {
                    bestChar = parsed;
                    bestCharRead = read;
                    bestCharScale = scale;
                    bestCharMask = mask;
                    bestCharInput = $"{inputPrefix} {read.InputWidth}x{read.InputHeight} @ {scale:0.0}x {MaskLabel(mask)}";
                }
                if (parsed.Valid && parsed.Stats.Count >= 4) break;
                parseErrors.Add($"{errorPrefix} {scale:0.0}x: {parsed.Error}");
            }
        }
        await ScanCharacterAsync(wide: false, primaryMask);
        // Warm scenes use the whiteness mask first; the red mask is the proven
        // fallback there (it recovered 1 of the 13 real golden frames). On cool
        // scenes the red mask remains primary and we keep the old, faster
        // partial-row recovery path instead of paying for a second full pass.
        if ((bestChar == null || bestChar.Stats.Count < 4) && primaryMask == WhiteTextMaskMode.WhitenessHighPass)
            await ScanCharacterAsync(wide: false, WhiteTextMaskMode.RedHighPass);

        // Ultrawide/fit layouts can centre a 16:10 UI with pillarboxes, moving
        // the detail column away from the right edge. Retry with a wider search
        // window only in those layouts, and only when the focused pass found no
        // block at all, or (in an ultrawide layout) found an incomplete one.
        // On standard 16:10 / 16:9 / 4:3 screens a valid focused reading proves
        // the column is inside the focused window; running the wide search
        // again just burned time on every partial switch frame (and delayed
        // the next capture). Missing rows on those screens are recovered by
        // CharacterRowRecovery below instead.
        if ((bestChar == null || bestChar.Stats.Count < 4) && IsUltrawide(image))
        {
            await ScanCharacterAsync(wide: true, primaryMask);
            if ((bestChar == null || bestChar.Stats.Count < 4) && primaryMask == WhiteTextMaskMode.WhitenessHighPass)
                await ScanCharacterAsync(wide: true, WhiteTextMaskMode.RedHighPass);
        }

        // A highlighted/prettified row can be dropped by whole-region OCR. When
        // fewer than 4 rows were found (typical 5★ +20 artifacts have 4), probe
        // the next grid row above/below so a dropped row neither removes its
        // score contribution nor shifts the card anchor by one row.
        if (bestChar != null && bestChar.Stats.Count < 4)
        {
            var recovery = await CharacterRowRecovery.RecoverAsync(
                image, ocr, bestChar.Stats, charRegion, bestCharScale, bestCharMask, ct);
            ocrMs += recovery.OcrMs;
            prepMs += recovery.PrepMs;
            ocrCalls += recovery.OcrCalls;
            if (recovery.Recovered > 0)
            {
                bestChar = new CharacterFrameParseResult
                {
                    Valid = true,
                    Stats = recovery.Stats,
                    Block = recovery.Block,
                    Slot = bestChar.Slot,
                };
                bestCharInput += $" +补回{recovery.Recovered}行";
            }
        }

        if (bestChar != null)
        {
            float fourLineHeight = CharacterGeometry.EstimateFourLineBlockHeight(bestChar.Stats);
            var placement = OverlayLayout.ComputeCharacter(image.Width, image.Height, bestChar.Block, fourLineHeight);
            if (placement != null)
            {
                var score = Scoring.Compute(bestChar.Stats, weights);
                return new AnalysisResult
                {
                    Success = true,
                    Mode = ArtifactScreenMode.Character,
                    Panel = new Rectangle(0, 0, image.Width, image.Height),
                    SubstatRoi = charRegion,
                    SubstatBounds = bestChar.Block,
                    ArtifactSlot = bestChar.Slot,
                    ImageWidth = image.Width,
                    ImageHeight = image.Height,
                    DetectMs = detectMs,
                    OcrMs = ocrMs,
                    PrepMs = prepMs,
                    OcrCalls = ocrCalls,
                    TotalMs = total.Elapsed.TotalMilliseconds,
                    Ocr = bestCharRead,
                    Score = score,
                    Placement = placement,
                    OcrInput = bestCharInput,
                };
            }
            parseErrors.Add("角色界面: 词条右侧空间不足，无法放置评分卡");
        }

        if (inventoryFailure != null) return inventoryFailure;

        string error = parseErrors.Count > 0 ? string.Join("；", parseErrors) : "未检测到圣遗物详情";
        return new AnalysisResult
        {
            Success = false,
            Mode = ArtifactScreenMode.Character,
            Failure = AnalysisFailureKind.NoPanel,
            Error = error,
            SubstatRoi = charRegion,
            ImageWidth = image.Width,
            ImageHeight = image.Height,
            DetectMs = detectMs,
            OcrMs = ocrMs,
            PrepMs = prepMs,
            OcrCalls = ocrCalls,
            TotalMs = total.Elapsed.TotalMilliseconds,
            Ocr = bestCharRead,
            OcrInput = bestCharInput,
        };
    }

    private static RectangleF UnionBounds(IReadOnlyList<SubstatReading> stats)
    {
        float l = stats.Min(s => s.Bounds.Left);
        float t = stats.Min(s => s.Bounds.Top);
        float r = stats.Max(s => s.Bounds.Right);
        float b = stats.Max(s => s.Bounds.Bottom);
        return RectangleF.FromLTRB(l, t, r, b);
    }

    /// <summary>
    /// 21:9 and wider fit-layout captures can pillarbox the 16:10 game UI, so
    /// the artifact column may sit left of the normal right-edge search region.
    /// 16:9-adjacent fits (including 3840x2160 fit) do not need the wide retry.
    /// </summary>
    private static bool IsUltrawide(Bitmap image) => image.Width >= image.Height * 2.2;

    /// <summary>
    /// Warm/bright scenes (the golden "圣遗物推荐" backdrop has mean R-B ≈ +80)
    /// need the whiteness mask; the classic blue scene (mean R-B ≈ -100) reads
    /// better with the red-channel mask. Sampling a coarse grid is enough to
    /// separate them and costs well under a millisecond.
    /// </summary>
    private static bool PreferWhitenessMask(Bitmap image, Rectangle region)
    {
        region.Intersect(new Rectangle(0, 0, image.Width, image.Height));
        if (region.Width < 20 || region.Height < 20) return false;
        try
        {
            int step = Math.Max(8, Math.Min(region.Width, region.Height) / 28);
            long sumR = 0, sumB = 0, count = 0;
            if (image.PixelFormat == PixelFormat.Format32bppArgb)
            {
                BitmapData data = image.LockBits(region, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    byte[] row = new byte[region.Width * 4];
                    for (int y = 0; y < region.Height; y += step)
                    {
                        Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                        for (int x = 0; x < region.Width; x += step)
                        {
                            int i = x * 4;
                            sumB += row[i];
                            sumR += row[i + 2];
                            count++;
                        }
                    }
                }
                finally
                {
                    image.UnlockBits(data);
                }
            }
            else
            {
                for (int y = region.Top; y < region.Bottom; y += step)
                {
                    for (int x = region.Left; x < region.Right; x += step)
                    {
                        Color c = image.GetPixel(x, y);
                        sumR += c.R;
                        sumB += c.B;
                        count++;
                    }
                }
            }
            return count > 0 && sumR > sumB + 15 * count;
        }
        catch
        {
            return false;
        }
    }

    public static Bitmap CompositePreview(Bitmap source, AnalysisResult result, OverlayVisual visual, bool includeShadow = true)
    {
        var copy = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(copy))
        {
            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            // Always use pixel rectangles: DrawImageUnscaled honours the source
            // PNG's DPI metadata and silently shrinks 144-DPI screenshots.
            g.DrawImage(source, new Rectangle(0, 0, copy.Width, copy.Height),
                0, 0, source.Width, source.Height, GraphicsUnit.Pixel);
            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;
            if (result.Placement != null)
            {
                var p = result.Placement;
                int shadow = includeShadow ? p.ShadowPad : 0;
                using var badge = OverlayRenderer.Render(visual, p.Card.Width, p.Card.Height, shadow);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                g.DrawImage(badge,
                    new Rectangle(p.Window.X + (p.ShadowPad - shadow), p.Window.Y + (p.ShadowPad - shadow), badge.Width, badge.Height),
                    0, 0, badge.Width, badge.Height, GraphicsUnit.Pixel);
            }
        }
        return copy;
    }

    public static Bitmap LoadAsArgb(string path)
    {
        using var raw = new Bitmap(path);
        // Bitmap.Clone copies pixels 1:1 and does not apply DPI metadata scaling.
        var copy = raw.Clone(new Rectangle(0, 0, raw.Width, raw.Height), PixelFormat.Format32bppArgb);
        copy.SetResolution(96f, 96f);
        return copy;
    }
}
