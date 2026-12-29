using System.Drawing;
using System.Text.RegularExpressions;

namespace ArtifactScore.Core;

public static class CharacterGeometry
{
    // Character → artifacts page: the detail column sits on the right over a
    // colourful scene. This region covers title/slot/main stat/+20/substats on
    // normal 16:10 and 16:9 layouts, but stays clear of the set description.
    public const double SearchLeft = 0.720;
    public const double SearchRight = 0.995;
    public const double SearchTop = 0.070;
    public const double SearchBottom = 0.460;

    // Fallback for ultrawide/fit layouts where the UI column can sit further
    // from the right edge because the whole 16:10 frame is centred.
    public const double WideSearchLeft = 0.640;

    public static Rectangle SearchRegion(int width, int height)
    {
        return Rectangle.FromLTRB(
            (int)Math.Round(SearchLeft * width),
            (int)Math.Round(SearchTop * height),
            (int)Math.Round(SearchRight * width),
            (int)Math.Round(SearchBottom * height));
    }

    public static Rectangle WideSearchRegion(int width, int height)
    {
        return Rectangle.FromLTRB(
            (int)Math.Round(WideSearchLeft * width),
            (int)Math.Round(0.060 * height),
            (int)Math.Round(0.998 * width),
            (int)Math.Round(0.500 * height));
    }

    /// <summary>
    /// Estimates the height a 4-line substat block would occupy at the current
    /// UI scale, from the OCR line heights and row pitch actually observed.
    /// This lets the character screen derive the same card size/font scale as
    /// the inventory screen regardless of resolution and fit/fill scaling, and
    /// remains stable for artifacts with 2 or 3 substats.
    /// </summary>
    public static float EstimateFourLineBlockHeight(IReadOnlyList<SubstatReading> stats)
    {
        if (stats.Count == 0) return 0;
        var heights = stats.Select(s => s.Bounds.Height).OrderBy(h => h).ToList();
        float lineH = heights[heights.Count / 2];
        if (stats.Count == 1) return lineH * 5.5f;
        var tops = stats.Select(s => s.Bounds.Top).OrderBy(t => t).ToList();
        float pitch = (tops[^1] - tops[0]) / (stats.Count - 1);
        return 3f * pitch + lineH;
    }
}

public sealed class CharacterFrameParseResult
{
    public bool Valid { get; init; }
    public string Error { get; init; } = "";
    public IReadOnlyList<SubstatReading> Stats { get; init; } = Array.Empty<SubstatReading>();
    public RectangleF Block { get; init; }
    /// <summary>生之花 / 死之羽 / 时之沙 / 空之杯 / 理之冠 (empty if OCR missed it).</summary>
    public string Slot { get; init; } = "";
}

/// <summary>
/// The character-screen details are white text on a busy background. After the
/// white-text mask, lines like `· 暴击率 + 8.9 %` are recognised; this parser
/// accepts only well-formed substat lines and groups consecutive, left-aligned
/// lines into the score block. It deliberately rejects set-description prose
/// such as `暴击率提高40%`.
/// </summary>
public static class CharacterFrameParser
{
    private static readonly string[] SlotNames = { "生之花", "死之羽", "时之沙", "空之杯", "理之冠" };
    // OCR sometimes drops the '+' ("暴击率 3.2%") or appends a stray zero
    // after the percent sign on the golden "圣遗物推荐" scene
    // ("暴击伤害+19.4%0"). Both still describe the same substat value; set
    // prose ("暴击率提高40%") still fails because of the extra words.
    private static readonly Regex TailRe = new(@"^\+?[0-9]+(?:\.[0-9]+)?(?:%0*)?$", RegexOptions.Compiled);
    private static readonly Regex LevelRe = new(@"^[+十中]?[0-9]{1,2}$", RegexOptions.Compiled);

    /// <summary>
    /// Parses one OCR line only if it is exactly a substat line:
    /// a known label, then "+value[%]" with nothing but the recognized prefix
    /// junk. Used both for the main cluster pass and for targeted row recovery.
    /// </summary>
    public static SubstatReading? ParseStrictLine(OcrTextLine line)
    {
        if (string.IsNullOrWhiteSpace(line.Text)) return null;
        var parsed = SubstatTextParser.ParseLine(line.Text);
        if (parsed.Label == null || parsed.LabelIsFuzzy || parsed.Value == null) return null;
        int labelIndex = parsed.Normalized.IndexOf(parsed.Label, StringComparison.Ordinal);
        if (labelIndex < 0) return null;
        string tail = parsed.Normalized.Substring(labelIndex + parsed.Label.Length);
        if (!TailRe.IsMatch(tail)) return null;
        var key = SubstatTextParser.ResolveStatKey(parsed.Label, parsed.Value.Value, parsed.HasPercent);
        if (key == null || !SubstatTextParser.IsPlausible(key.Value, parsed.Value.Value)) return null;
        return new SubstatReading
        {
            Key = key.Value,
            Label = parsed.Label,
            Value = parsed.Value.Value,
            HasPercent = parsed.HasPercent,
            RawText = line.Text,
            NormalizedText = parsed.Normalized,
            Bounds = line.Bounds,
        };
    }

    public static CharacterFrameParseResult Parse(IEnumerable<OcrTextLine> lines)
    {
        var allLines = lines.Where(l => !string.IsNullOrWhiteSpace(l.Text)).ToList();
        var candidates = new List<SubstatReading>();
        foreach (var line in allLines)
        {
            var reading = ParseStrictLine(line);
            if (reading != null) candidates.Add(reading);
        }

        if (candidates.Count == 0)
            return new CharacterFrameParseResult { Error = "未找到严格匹配的副词条行" };
        if (candidates.Count == 1)
            return new CharacterFrameParseResult { Error = "仅找到 1 条副词条，无法确认词条块" };

        var ordered = candidates.OrderBy(c => c.Bounds.Top).ThenBy(c => c.Bounds.Left).ToList();
        List<SubstatReading> best = new();
        for (int i = 0; i < ordered.Count; i++)
        {
            var chain = new List<SubstatReading> { ordered[i] };
            for (int j = i + 1; j < ordered.Count; j++)
            {
                var prev = chain[^1];
                var cur = ordered[j];
                float h = Math.Max(8f, (prev.Bounds.Height + cur.Bounds.Height) * 0.5f);
                float gap = cur.Bounds.Top - prev.Bounds.Top;
                float leftFromFirst = Math.Abs(cur.Bounds.Left - chain[0].Bounds.Left);
                if (gap > 2.35f * h) break;
                if (gap < 0.85f * h) continue;
                if (leftFromFirst > Math.Max(14f, 0.90f * h)) continue;
                chain.Add(cur);
            }
            if (chain.Count > best.Count) best = chain;
        }

        if (best.Count < 2)
            return new CharacterFrameParseResult { Error = "未形成连续的词条块（至少 2 行）" };
        if (best.Count > 4)
            return new CharacterFrameParseResult { Error = $"词条行数异常：{best.Count}" };

        var seen = new HashSet<StatKey>();
        foreach (var item in best)
        {
            if (!seen.Add(item.Key))
                return new CharacterFrameParseResult { Error = "词条重复：" + item.Label };
        }

        float left = best.Min(s => s.Bounds.Left);
        float top = best.Min(s => s.Bounds.Top);
        float right = best.Max(s => s.Bounds.Right);
        float bottom = best.Max(s => s.Bounds.Bottom);

        // Guard against mistaking unrelated stat text (for example a character
        // attributes panel) for artifact substats. The artifact detail column
        // always shows either a level badge above the substats or the set
        // name/2-piece/4-piece text below them; both are in the search region.
        bool hasLevel = false;
        bool hasSet = false;
        foreach (var line in allLines)
        {
            string norm = SubstatTextParser.NormalizeLine(line.Text);
            if (norm.Contains("件套", StringComparison.Ordinal) || norm.Contains("套装", StringComparison.Ordinal) ||
                norm.Contains("套裝", StringComparison.Ordinal))
                hasSet = true;
            if (LineAboveSubstats(line, top) && LevelRe.IsMatch(norm) && int.TryParse(
                    norm.TrimStart('+', '十', '中'), out int level) && level >= 0 && level <= 20)
                hasLevel = true;
        }
        if (!hasLevel && !hasSet)
            return new CharacterFrameParseResult { Error = "缺少圣遗物上下文（等级徽章/套装名）" };

        return new CharacterFrameParseResult
        {
            Valid = true,
            Stats = best,
            Block = RectangleF.FromLTRB(left, top, right, bottom),
            Slot = DetectSlot(allLines),
        };
    }

    /// <summary>
    /// Reads the artifact slot label ("生之花"/"死之羽"/"时之沙"/"空之杯"/"理之冠").
    /// A slot change is a definitive artifact switch: the UI can update the card
    /// on the very next frame instead of waiting for several stable frames.
    /// </summary>
    public static string DetectSlot(IEnumerable<OcrTextLine> lines)
    {
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text)) continue;
            string norm = SubstatTextParser.NormalizeLine(line.Text);
            foreach (string slot in SlotNames)
                if (norm.Contains(slot, StringComparison.Ordinal)) return slot;
        }
        return "";
    }

    private static bool LineAboveSubstats(OcrTextLine line, float substatTop)
    {
        return line.Bounds.Bottom <= substatTop + 4f;
    }
}
