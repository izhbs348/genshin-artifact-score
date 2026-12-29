using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ArtifactScore.Core;

public sealed class ParsedTextLine
{
    public string Raw { get; init; } = "";
    public string Normalized { get; init; } = "";
    public string? LeadingCjk { get; init; }
    public string? Label { get; init; }
    public bool LabelIsFuzzy { get; init; }
    public double? Value { get; init; }
    public string? NumberText { get; init; }
    public bool HasPercent { get; init; }
    public char? Sign { get; init; }
}

/// <summary>
/// Normalization and fuzzy-safe parsing of Genshin substat lines returned by Windows OCR.
/// The rules were validated against 344 OCR samples in the OCR lab experiments.
/// </summary>
public static class SubstatTextParser
{
    private static readonly Regex WsRe = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex DecCommaRe = new(@"(?<=[0-9])[，,、](?=[0-9])", RegexOptions.Compiled);
    private static readonly Regex DecColonRe = new(@"(?<=[0-9])[:：;；](?=[0-9])", RegexOptions.Compiled);
    private static readonly Regex ShiRe = new(@"(?<=[\u4e00-\u9fff])十(?=[0-9])", RegexOptions.Compiled);
    private static readonly Regex LeadNoiseRe = new(@"^[^\u4e00-\u9fffA-Za-z0-9]+", RegexOptions.Compiled);
    private static readonly Regex TrailingRe = new("[。.:：·•‧∙⋅・･,，、;；\\-—–_~“”\"'‘’()（）\\[\\]【】《》]+$", RegexOptions.Compiled);
    private static readonly Regex CjkRunRe = new(@"^([\u4e00-\u9fff]+)", RegexOptions.Compiled);
    private static readonly Regex NumberRe = new(@"([+\-])?([0-9]+(?:\.[0-9]+)?)(%?)", RegexOptions.Compiled);

    public static string NormalizeLine(string text)
    {
        if (text == null) return "";
        string s = text.Normalize(NormalizationForm.FormKC);
        s = s.Replace('·', '.').Replace('•', '.').Replace('‧', '.').Replace('∙', '.')
             .Replace('⋅', '.').Replace('。', '.').Replace('・', '.').Replace('･', '.');
        s = WsRe.Replace(s, "");
        s = DecCommaRe.Replace(s, ".");
        s = DecColonRe.Replace(s, ".");
        s = ShiRe.Replace(s, "+");
        s = LeadNoiseRe.Replace(s, "");
        s = TrailingRe.Replace(s, "");
        return s;
    }

    public static int EditDistance(string? a, string? b)
    {
        if (a == null) return b == null ? 0 : b.Length;
        if (b == null) return a.Length;
        if (a == b) return 0;
        if (Math.Abs(a.Length - b.Length) > 2) return 3;
        int[] prev = new int[b.Length + 1];
        int[] cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                int v = prev[j] + 1;
                if (cur[j - 1] + 1 < v) v = cur[j - 1] + 1;
                if (prev[j - 1] + cost < v) v = prev[j - 1] + cost;
                cur[j] = v;
            }
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    public static ParsedTextLine ParseLine(string raw)
    {
        string normalized = NormalizeLine(raw ?? "");
        if (normalized.Length == 0)
            return new ParsedTextLine { Raw = raw ?? "", Normalized = normalized };

        Match rm = CjkRunRe.Match(normalized);
        string? run = rm.Success ? rm.Groups[1].Value : null;
        string? label = null;
        bool fuzzy = false;

        if (run != null)
        {
            foreach (string candidate in StatCatalog.KnownLabels)
            {
                if (run == candidate)
                {
                    label = candidate;
                    break;
                }
            }
            if (label == null)
            {
                string? bestContains = null;
                foreach (string candidate in StatCatalog.KnownLabels)
                {
                    if (run.Contains(candidate, StringComparison.Ordinal) &&
                        (bestContains == null || candidate.Length > bestContains.Length))
                    {
                        bestContains = candidate;
                    }
                }
                label = bestContains;
            }
            if (label == null)
            {
                string? best = null;
                int bestDistance = 2;
                foreach (string candidate in StatCatalog.KnownLabels)
                {
                    int d = EditDistance(run, candidate);
                    if (d < bestDistance)
                    {
                        bestDistance = d;
                        best = candidate;
                    }
                }
                if (best != null)
                {
                    label = best;
                    fuzzy = true;
                }
            }
        }

        Match? chosen = null;
        int afterLabel = run == null ? 0 : rm.Groups[1].Index + rm.Groups[1].Length;
        foreach (Match m in NumberRe.Matches(normalized))
        {
            if (m.Index >= afterLabel)
            {
                chosen = m;
                break;
            }
        }
        chosen ??= NumberRe.Matches(normalized).Cast<Match>().FirstOrDefault();

        double? value = null;
        string? numberText = null;
        bool hasPercent = false;
        char? sign = null;
        if (chosen != null)
        {
            numberText = chosen.Groups[2].Value;
            hasPercent = chosen.Groups[3].Value == "%";
            if (chosen.Groups[1].Value.Length > 0) sign = chosen.Groups[1].Value[0];
            if (double.TryParse(numberText, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                value = v;
        }

        return new ParsedTextLine
        {
            Raw = raw ?? "",
            Normalized = normalized,
            LeadingCjk = run,
            Label = label,
            LabelIsFuzzy = fuzzy,
            Value = value,
            NumberText = numberText,
            HasPercent = hasPercent,
            Sign = sign,
        };
    }

    public static StatKey? ResolveStatKey(string label, double value, bool hasPercent)
    {
        switch (label)
        {
            case "暴击率": return StatKey.CritRate;
            case "暴击伤害": return StatKey.CritDamage;
            case "元素充能效率": return StatKey.EnergyRecharge;
            case "元素精通": return StatKey.ElementalMastery;
            case "攻击力": return hasPercent ? StatKey.AtkPercent : StatKey.AtkFlat;
            case "防御力": return hasPercent ? StatKey.DefPercent : StatKey.DefFlat;
            case "生命值":
                // Flat HP rolls are >= ~167 even on 4-star artifacts, so a small value
                // without a readable '%' can still be safely classified as HP%.
                return hasPercent || value < 100 ? StatKey.HpPercent : StatKey.HpFlat;
            default: return null;
        }
    }

    public static bool IsPlausible(StatKey key, double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return false;
        return key switch
        {
            StatKey.CritRate => value >= 1.0 && value <= 30.0,
            StatKey.CritDamage => value >= 2.0 && value <= 60.0,
            StatKey.EnergyRecharge => value >= 2.0 && value <= 50.0,
            StatKey.ElementalMastery => value >= 8.0 && value <= 300.0,
            StatKey.AtkPercent => value >= 1.0 && value <= 60.0,
            StatKey.HpPercent => value >= 1.0 && value <= 60.0,
            StatKey.DefPercent => value >= 1.0 && value <= 70.0,
            StatKey.HpFlat => value >= 50.0 && value <= 2000.0,
            StatKey.AtkFlat => value >= 5.0 && value <= 100.0,
            StatKey.DefFlat => value >= 5.0 && value <= 100.0,
            _ => false,
        };
    }
}
