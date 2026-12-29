using System.Drawing;
using System.Globalization;

namespace ArtifactScore.Core;

/// <summary>One configurable score band: from <see cref="Min"/> (inclusive) until the next band's Min.</summary>
public sealed class ScoreColorTier
{
    public double Min { get; set; }
    public string Color { get; set; } = ScoreColorPalette.DefaultGoldHex;

    public ScoreColorTier Clone() => new() { Min = Min, Color = Color };
}

/// <summary>
/// Configurable "score band -> big number colour" palette. Four ordered bands
/// cover [0, +inf): band 1 starts at 0 (fixed), bands 2-4 have editable lower
/// bounds; the last band is open-ended. A single base colour per band is turned
/// into a light-to-dark gradient so the large score keeps the card's look.
/// </summary>
public static class ScoreColorPalette
{
    public const int TierCount = 4;
    public const double MinThreshold = 0.0;
    public const double MaxThreshold = 9999.0;
    public const string DefaultGoldHex = "#F6C878";

    // v1.2.4: default bands now match the first-account test settings
    // (0 / 35 / 40 / 45); the four base colours are unchanged.
    public static readonly IReadOnlyList<double> DefaultThresholds = new[] { 0.0, 35.0, 40.0, 45.0 };
    public static readonly IReadOnlyList<string> DefaultColors = new[] { "#D8E2F0", "#F6C878", "#FF9A4F", "#FF6B62" };

    /// <summary>Display labels used by the settings dialog and docs.</summary>
    public static readonly IReadOnlyList<string> DefaultColorNames = new[] { "银白", "金色", "橙金", "炽红" };

    public static List<ScoreColorTier> CreateDefaultTiers()
    {
        var list = new List<ScoreColorTier>(TierCount);
        for (int i = 0; i < TierCount; i++)
            list.Add(new ScoreColorTier { Min = DefaultThresholds[i], Color = DefaultColors[i] });
        return list;
    }

    public static Color DefaultGold => TryParseHex(DefaultGoldHex, out Color c) ? c : Color.FromArgb(246, 200, 120);

    public static bool TryParseHex(string? text, out Color color)
    {
        color = Color.FromArgb(246, 200, 120);
        if (string.IsNullOrWhiteSpace(text)) return false;
        string s = text.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length != 6) return false;
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            bool hex = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F');
            if (!hex) return false;
        }
        if (!int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb)) return false;
        color = Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
        return true;
    }

    public static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    /// <summary>Repairs missing / corrupt / mis-ordered bands from disk or old settings.</summary>
    public static List<ScoreColorTier> NormalizeTiers(IEnumerable<ScoreColorTier>? source)
    {
        var input = source?.Take(TierCount).ToList() ?? new List<ScoreColorTier>();
        if (input.Count == 0) return CreateDefaultTiers();

        var mins = new double[TierCount];
        var colors = new string[TierCount];
        for (int i = 0; i < TierCount; i++)
        {
            mins[i] = DefaultThresholds[i];
            colors[i] = DefaultColors[i];
            if (i < input.Count && input[i] != null)
            {
                double m = input[i].Min;
                if (double.IsNaN(m) || double.IsInfinity(m)) m = DefaultThresholds[i];
                mins[i] = Math.Round(Math.Clamp(m, MinThreshold, MaxThreshold), 1, MidpointRounding.AwayFromZero);
                colors[i] = TryParseHex(input[i].Color, out Color parsed) ? ToHex(parsed) : DefaultColors[i];
            }
        }

        bool thresholdsOk = Math.Abs(mins[0] - MinThreshold) < 0.0001;
        for (int i = 1; i < TierCount && thresholdsOk; i++)
            if (mins[i] <= mins[i - 1]) thresholdsOk = false;
        if (!thresholdsOk)
        {
            for (int i = 0; i < TierCount; i++) mins[i] = DefaultThresholds[i];
        }

        var result = new List<ScoreColorTier>(TierCount);
        for (int i = 0; i < TierCount; i++)
            result.Add(new ScoreColorTier { Min = mins[i], Color = colors[i] });
        return result;
    }

    /// <summary>Index of the band a rounded score falls into (0-based); -1 if score is invalid/negative.</summary>
    public static int FindTierIndex(double roundedScore, IReadOnlyList<ScoreColorTier>? tiers)
    {
        if (double.IsNaN(roundedScore) || double.IsInfinity(roundedScore) || roundedScore < MinThreshold) return -1;
        var normalized = tiers == null || tiers.Count == 0 ? CreateDefaultTiers() : tiers;
        int hit = 0;
        for (int i = 0; i < normalized.Count && i < TierCount; i++)
        {
            if (roundedScore + 0.0001 >= normalized[i].Min) hit = i;
            else break;
        }
        return hit;
    }

    public static Color ResolveColor(double roundedScore, bool enabled, IReadOnlyList<ScoreColorTier>? tiers)
    {
        if (!enabled) return DefaultGold;
        var normalized = NormalizeTiers(tiers);
        int idx = FindTierIndex(roundedScore, normalized);
        if (idx < 0) return DefaultGold;
        string hex = normalized[Math.Min(idx, normalized.Count - 1)].Color;
        return TryParseHex(hex, out Color c) ? c : DefaultGold;
    }

    public static Color ResolveColor(double roundedScore, AppSettings settings) =>
        ResolveColor(roundedScore, settings.ColorScoreByRange, settings.ScoreColorTiers);

    /// <summary>
    /// Light at the top / deeper at the bottom. Derived in HSL from the chosen base
    /// colour: the hue is preserved (slightly warmer on top), so any user colour
    /// reads as a glossy gradient of that colour rather than a flat fill.
    /// </summary>
    public static (Color Top, Color Bottom) BuildGradient(Color baseColor)
    {
        ToHsl(baseColor, out double h, out double s, out double l);
        double topHue = h + 3.0;
        double topSat = Math.Clamp(s * 1.08 + 0.04, 0.0, 1.0);
        double topLight = l + (1.0 - l) * 0.52;
        double bottomHue = Math.Max(0.0, h - 1.0);
        double bottomSat = Math.Clamp(s * 1.10 + 0.02, 0.0, 1.0);
        double bottomLight = l * 0.84;
        return (FromHsl(topHue % 360.0, topSat, topLight), FromHsl(bottomHue, bottomSat, bottomLight));
    }

    /// <summary>Human summary of a band, e.g. "0.0–39.9 分" or "60.0 分及以上".</summary>
    public static string DescribeBand(int index, IReadOnlyList<double> thresholds)
    {
        if (index < 0 || index >= thresholds.Count) return "";
        string lo = FormatThreshold(thresholds[index]);
        if (index == thresholds.Count - 1) return $"{lo} 分及以上";
        double hi = Math.Max(thresholds[index], thresholds[index + 1] - 0.1);
        return $"{lo}–{FormatThreshold(hi)} 分";
    }

    public static string FormatThreshold(double value) =>
        Math.Round(value, 1, MidpointRounding.AwayFromZero).ToString("0.0", CultureInfo.InvariantCulture);

    private static void ToHsl(Color color, out double h, out double s, out double l)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;
        l = (max + min) / 2.0;
        if (delta < 1e-9)
        {
            h = 0;
            s = 0;
            return;
        }
        s = l > 0.5 ? delta / (2.0 - max - min) : delta / (max + min);
        if (Math.Abs(max - r) < 1e-9) h = 60.0 * (((g - b) / delta) % 6.0);
        else if (Math.Abs(max - g) < 1e-9) h = 60.0 * ((b - r) / delta + 2.0);
        else h = 60.0 * ((r - g) / delta + 4.0);
        if (h < 0) h += 360.0;
    }

    private static Color FromHsl(double h, double s, double l)
    {
        h = ((h % 360.0) + 360.0) % 360.0;
        s = Math.Clamp(s, 0.0, 1.0);
        l = Math.Clamp(l, 0.0, 1.0);
        double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = l - c / 2.0;
        double r1, g1, b1;
        if (h < 60) { r1 = c; g1 = x; b1 = 0; }
        else if (h < 120) { r1 = x; g1 = c; b1 = 0; }
        else if (h < 180) { r1 = 0; g1 = c; b1 = x; }
        else if (h < 240) { r1 = 0; g1 = x; b1 = c; }
        else if (h < 300) { r1 = x; g1 = 0; b1 = c; }
        else { r1 = c; g1 = 0; b1 = x; }
        static int Byte(double v) => (int)Math.Round(Math.Clamp(v, 0.0, 1.0) * 255.0);
        return Color.FromArgb(255, Byte(r1 + m), Byte(g1 + m), Byte(b1 + m));
    }
}
