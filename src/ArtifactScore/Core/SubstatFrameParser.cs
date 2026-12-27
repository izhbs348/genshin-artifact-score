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
}
