using System.Drawing;

namespace ArtifactScore.Core;

/// <summary>
/// On the real character-artifacts screen, Windows OCR occasionally omits one
/// highlighted/prettified substat line while still reading the other three.
/// A 4-row artifact then looked like a 3-row block: the score dropped by that
/// row and the card (anchored to the block) jumped a whole row down/up.
///
/// The rows form a regular vertical grid. When fewer than 4 rows were found,
/// this class OCRs only the expected adjacent-row bands (one row above the
/// first found row, one below the last), validates any candidate strictly
/// (label + value + same left alignment + expected top), and merges it. For a
/// genuine 3-stat artifact those bands contain the level badge / set text,
/// which never pass the strict substat-line parser, so nothing is added.
/// </summary>
public static class CharacterRowRecovery
{
    private static readonly bool Trace = Environment.GetEnvironmentVariable("GAS_TRACE") == "1";
    public sealed class Result
    {
        public required IReadOnlyList<SubstatReading> Stats { get; init; }
        public required RectangleF Block { get; init; }
        public int Recovered { get; init; }
        public double OcrMs { get; init; }
        public double PrepMs { get; init; }
        public int OcrCalls { get; init; }
    }

    public static (float Above, float Below, float Pitch, float LineHeight) AdjacentRowTops(
        IReadOnlyList<SubstatReading> stats)
    {
        if (stats.Count == 0) return (0, 0, 0, 0);
        var sorted = stats.OrderBy(s => s.Bounds.Top).ToList();
        var heights = sorted.Select(s => s.Bounds.Height).OrderBy(h => h).ToList();
        float lineH = heights[heights.Count / 2];
        float pitch = sorted.Count >= 2
            ? (sorted[^1].Bounds.Top - sorted[0].Bounds.Top) / (sorted.Count - 1)
            : lineH * 1.55f;
        return (sorted[0].Bounds.Top - pitch, sorted[^1].Bounds.Top + pitch, pitch, lineH);
    }

    public static async Task<Result> RecoverAsync(
        Bitmap image, SubstatOcr ocr, IReadOnlyList<SubstatReading> seed,
        Rectangle searchRegion, double scale,
        WhiteTextMaskMode maskMode = WhiteTextMaskMode.RedHighPass,
        CancellationToken ct = default)
    {
        var stats = seed.OrderBy(s => s.Bounds.Top).ToList();
        double ocrMs = 0;
        double prepMs = 0;
        int ocrCalls = 0;
        int recovered = 0;

        while (stats.Count >= 2 && stats.Count < 4)
        {
            var (above, below, pitch, lineH) = AdjacentRowTops(stats);
            if (pitch < lineH * 1.05f || pitch > lineH * 2.1f) break;

            bool added = false;
            foreach (bool isAbove in new[] { true, false })
            {
                float expectedTop = isAbove ? above : below;
                if (expectedTop < searchRegion.Top - pitch * 0.35f ||
                    expectedTop > searchRegion.Bottom - lineH * 0.5f)
                    continue;

                int y0 = (int)Math.Round(expectedTop - lineH * 0.35f);
                int y1 = (int)Math.Round(expectedTop + lineH * 1.40f);
                var band = Rectangle.FromLTRB(
                    searchRegion.Left,
                    Math.Max(0, y0),
                    searchRegion.Right,
                    Math.Min(image.Height, y1));
                if (band.Width < 40 || band.Height < 16) continue;

                float leftAnchor = stats[0].Bounds.Left;
                float leftTolerance = Math.Max(16f, 1.2f * lineH);
                float topTolerance = Math.Max(8f, 0.38f * pitch);
                SubstatReading? best = null;
                float bestDelta = float.MaxValue;
                double[] bandScales = scale < 1.4 ? new[] { scale, 1.5 } : new[] { scale, 2.0 };
                foreach (double bandScale in bandScales)
                {
                    var read = await ocr.ReadRegionAsync(image, band, bandScale, whiteTextMask: true, maskMode, ct);
                    ocrMs += read.OcrMs;
                    prepMs += read.PrepMs;
                    ocrCalls++;
                    if (Trace)
                    {
                        AppLog.Info($"[recovery] seed={stats.Count} pitch={pitch:0.0} lineH={lineH:0.0} " +
                                    $"expectedTop={expectedTop:0.0} band={band} x{bandScale:0.0} lines={read.Lines.Count}: " +
                                    string.Join(" || ", read.Lines.Select(l => l.Text + "@" + l.Bounds.X.ToString("0") + "," + l.Bounds.Y.ToString("0"))));
                    }
                    foreach (var line in read.Lines)
                    {
                        var r = CharacterFrameParser.ParseStrictLine(line);
                        if (r == null) continue;
                        if (stats.Any(s => s.Key == r.Key)) continue;
                        if (Math.Abs(r.Bounds.Top - expectedTop) > topTolerance) continue;
                        if (Math.Abs(r.Bounds.Left - leftAnchor) > leftTolerance) continue;
                        if (isAbove && r.Bounds.Top >= stats[0].Bounds.Top) continue;
                        if (!isAbove && r.Bounds.Top <= stats[^1].Bounds.Top) continue;
                        float delta = Math.Abs(r.Bounds.Top - expectedTop);
                        if (delta < bestDelta)
                        {
                            bestDelta = delta;
                            best = r;
                        }
                    }
                    if (best != null) break;
                }

                if (best != null)
                {
                    if (Trace) AppLog.Info($"[recovery] added {(isAbove ? "above" : "below")}: {best.Label}{best.Value}{(best.HasPercent ? "%" : "")} at {best.Bounds}");
                    stats.Add(best);
                    stats = stats.OrderBy(s => s.Bounds.Top).ToList();
                    recovered++;
                    added = true;
                    break;
                }
            }

            if (!added) break;
        }

        float left = stats.Count > 0 ? stats.Min(s => s.Bounds.Left) : 0;
        float top = stats.Count > 0 ? stats.Min(s => s.Bounds.Top) : 0;
        float right = stats.Count > 0 ? stats.Max(s => s.Bounds.Right) : 0;
        float bottom = stats.Count > 0 ? stats.Max(s => s.Bounds.Bottom) : 0;
        return new Result
        {
            Stats = stats,
            Block = RectangleF.FromLTRB(left, top, right, bottom),
            Recovered = recovered,
            OcrMs = ocrMs,
            PrepMs = prepMs,
            OcrCalls = ocrCalls,
        };
    }
}
