using System.Drawing;

namespace ArtifactScore.Core;

public sealed class OcrTextLine
{
    public string Text { get; init; } = "";
    public RectangleF Bounds { get; init; }
}

public sealed class FrameParseResult
{
    public bool Valid { get; init; }
    public string Error { get; init; } = "";
    public IReadOnlyList<SubstatReading> Stats { get; init; } = Array.Empty<SubstatReading>();
    public int RawLineCount { get; init; }
}

public static class SubstatFrameParser
{
    public static FrameParseResult Parse(IEnumerable<OcrTextLine> lines)
    {
        var ordered = lines
            .Where(l => !string.IsNullOrWhiteSpace(l.Text))
            .OrderBy(l => l.Bounds.Top)
            .ThenBy(l => l.Bounds.Left)
            .ToList();
        if (ordered.Count == 0)
            return new FrameParseResult { Error = "OCR 未返回任何词条" };
        if (ordered.Count > 4)
            return new FrameParseResult { Error = $"词条行数异常：{ordered.Count}", RawLineCount = ordered.Count };

        var stats = new List<SubstatReading>(ordered.Count);
        var seen = new HashSet<StatKey>();
        foreach (var line in ordered)
        {
            var parsed = SubstatTextParser.ParseLine(line.Text);
            if (parsed.Label == null)
                return new FrameParseResult { Error = $"无法识别词条：{line.Text.Trim()}", RawLineCount = ordered.Count };
            if (parsed.LabelIsFuzzy)
                return new FrameParseResult { Error = $"标签置信度低：{line.Text.Trim()}", RawLineCount = ordered.Count };
            if (parsed.Value == null)
                return new FrameParseResult { Error = $"无法读取数值：{line.Text.Trim()}", RawLineCount = ordered.Count };

            var key = SubstatTextParser.ResolveStatKey(parsed.Label, parsed.Value.Value, parsed.HasPercent);
            if (key == null)
                return new FrameParseResult { Error = $"未知词条类型：{parsed.Label}", RawLineCount = ordered.Count };
            if (!SubstatTextParser.IsPlausible(key.Value, parsed.Value.Value))
                return new FrameParseResult { Error = $"数值超出合理范围：{parsed.Label} {parsed.Value.Value}", RawLineCount = ordered.Count };
            if (!seen.Add(key.Value))
                return new FrameParseResult { Error = $"词条重复：{parsed.Label}", RawLineCount = ordered.Count };

            stats.Add(new SubstatReading
            {
                Key = key.Value,
                Label = parsed.Label,
                Value = parsed.Value.Value,
                HasPercent = parsed.HasPercent,
                RawText = line.Text,
                NormalizedText = parsed.Normalized,
                Bounds = line.Bounds,
            });
        }

        if (stats.Count == 0)
            return new FrameParseResult { Error = "未解析到任何副词条", RawLineCount = ordered.Count };

        return new FrameParseResult
        {
            Valid = true,
            Stats = stats,
            RawLineCount = ordered.Count,
        };
    }

    /// <summary>
    /// v1.2.1: detail-page variant used only when the generated ROI includes the
    /// set-name line (e.g. a shorter panel / wider UI crop). It behaves exactly
    /// like <see cref="Parse"/> while the lines are substat rows; once at least
    /// two valid rows are in hand, a trailing line with no recognised stat label
    /// (the green set name like "深廊终曲：" or "炉火融炼之心：") ends the block and
    /// is ignored. Lines that DO contain a known label but are malformed,
    /// implausible, fuzzy or duplicated still fail the whole frame, so this
    /// fallback cannot silently accept a broken substat row.
    /// </summary>
    public static FrameParseResult ParseAllowTrailingProse(IEnumerable<OcrTextLine> lines)
    {
        var ordered = lines
            .Where(l => !string.IsNullOrWhiteSpace(l.Text))
            .OrderBy(l => l.Bounds.Top)
            .ThenBy(l => l.Bounds.Left)
            .ToList();
        if (ordered.Count == 0)
            return new FrameParseResult { Error = "OCR 未返回任何词条" };

        var stats = new List<SubstatReading>(ordered.Count);
        var seen = new HashSet<StatKey>();
        foreach (var line in ordered)
        {
            var parsed = SubstatTextParser.ParseLine(line.Text);
            if (parsed.Label == null)
            {
                if (stats.Count >= 2) break; // trailing set name / prose
                return new FrameParseResult { Error = $"无法识别词条：{line.Text.Trim()}", RawLineCount = ordered.Count };
            }
            if (parsed.LabelIsFuzzy)
                return new FrameParseResult { Error = $"标签置信度低：{line.Text.Trim()}", RawLineCount = ordered.Count };
            if (parsed.Value == null)
                return new FrameParseResult { Error = $"无法读取数值：{line.Text.Trim()}", RawLineCount = ordered.Count };

            var key = SubstatTextParser.ResolveStatKey(parsed.Label, parsed.Value.Value, parsed.HasPercent);
            if (key == null)
                return new FrameParseResult { Error = $"未知词条类型：{parsed.Label}", RawLineCount = ordered.Count };
            if (!SubstatTextParser.IsPlausible(key.Value, parsed.Value.Value))
                return new FrameParseResult { Error = $"数值超出合理范围：{parsed.Label} {parsed.Value.Value}", RawLineCount = ordered.Count };
            if (!seen.Add(key.Value))
                return new FrameParseResult { Error = $"词条重复：{parsed.Label}", RawLineCount = ordered.Count };

            stats.Add(new SubstatReading
            {
                Key = key.Value,
                Label = parsed.Label,
                Value = parsed.Value.Value,
                HasPercent = parsed.HasPercent,
                RawText = line.Text,
                NormalizedText = parsed.Normalized,
                Bounds = line.Bounds,
            });
            if (stats.Count >= 4) break;
        }

        if (stats.Count == 0)
            return new FrameParseResult { Error = "未解析到任何副词条", RawLineCount = ordered.Count };
        return new FrameParseResult { Valid = true, Stats = stats, RawLineCount = ordered.Count };
    }

    /// <summary>
    /// v1.2.2: generous-block parser. Used as a fallback when the tight ROI
    /// misses or misaligns: its input can start above the substat block (so it
    /// may contain "+20" and the purple "祝圣之霜定义" banner) and can end at
    /// the green set-name line. Lines without a known stat label before the
    /// first substat are skipped; collection starts at the first valid stat row
    /// and stops at the first non-stat line after it (the set name). While
    /// collecting, a line that carries a known stat label but has a bad value,
    /// is fuzzy, implausible, duplicated or would be a 5th stat row fails the
    /// frame instead of being silently dropped.
    /// </summary>
    public static FrameParseResult ParseSubstatBlock(IEnumerable<OcrTextLine> lines)
    {
        var ordered = lines
            .Where(l => !string.IsNullOrWhiteSpace(l.Text))
            .OrderBy(l => l.Bounds.Top)
            .ThenBy(l => l.Bounds.Left)
            .ToList();
        if (ordered.Count == 0)
            return new FrameParseResult { Error = "OCR 未返回任何词条" };

        var stats = new List<SubstatReading>(4);
        var seen = new HashSet<StatKey>();
        bool started = false;
        foreach (var line in ordered)
        {
            var parsed = SubstatTextParser.ParseLine(line.Text);
            if (parsed.Label == null)
            {
                if (started) break; // green set name / prose below the substats
                continue;           // "+20", purple banner, level row, etc.
            }
            if (parsed.LabelIsFuzzy)
                return new FrameParseResult { Error = $"标签置信度低：{line.Text.Trim()}", RawLineCount = ordered.Count };
            if (parsed.Value == null)
                return new FrameParseResult { Error = $"无法读取数值：{line.Text.Trim()}", RawLineCount = ordered.Count };

            var key = SubstatTextParser.ResolveStatKey(parsed.Label, parsed.Value.Value, parsed.HasPercent);
            if (key == null)
                return new FrameParseResult { Error = $"未知词条类型：{parsed.Label}", RawLineCount = ordered.Count };
            if (!SubstatTextParser.IsPlausible(key.Value, parsed.Value.Value))
                return new FrameParseResult { Error = $"数值超出合理范围：{parsed.Label} {parsed.Value.Value}", RawLineCount = ordered.Count };
            if (!seen.Add(key.Value))
                return new FrameParseResult { Error = $"词条重复：{parsed.Label}", RawLineCount = ordered.Count };
            if (stats.Count >= 4)
                return new FrameParseResult { Error = $"词条行数异常：{stats.Count + 1}", RawLineCount = ordered.Count };

            stats.Add(new SubstatReading
            {
                Key = key.Value,
                Label = parsed.Label,
                Value = parsed.Value.Value,
                HasPercent = parsed.HasPercent,
                RawText = line.Text,
                NormalizedText = parsed.Normalized,
                Bounds = line.Bounds,
            });
            started = true;
        }

        if (stats.Count == 0)
            return new FrameParseResult { Error = "未解析到任何副词条", RawLineCount = ordered.Count };
        return new FrameParseResult { Valid = true, Stats = stats, RawLineCount = ordered.Count };
    }
}
