using System.Globalization;
using System.Drawing;

namespace ArtifactScore.Core;

public static class ScoringDefaults
{
    // v1.2.4: defaults now mirror the weights the author settled on after
    // testing with the first game account (double-crit core + ER / ATK% /
    // elemental mastery / flat ATK). Existing settings files keep their own
    // saved values; this only changes new installations, --reset-settings and
    // values filled in for missing keys. Optional auto lock/favorite remain
    // OFF by default.
    public static readonly IReadOnlyDictionary<StatKey, double> Weights = new Dictionary<StatKey, double>
    {
        [StatKey.CritRate] = 2.0,
        [StatKey.CritDamage] = 1.0,
        [StatKey.EnergyRecharge] = 0.25,
        [StatKey.ElementalMastery] = 0.25,
        [StatKey.AtkPercent] = 0.5,
        [StatKey.AtkFlat] = 0.05,
        [StatKey.HpPercent] = 0.0,
        [StatKey.HpFlat] = 0.0,
        [StatKey.DefPercent] = 0.0,
        [StatKey.DefFlat] = 0.0,
    };
}

public static class Scoring
{
    public static ScoreResult Compute(IReadOnlyList<SubstatReading> stats, IReadOnlyDictionary<StatKey, double> weights)
    {
        var items = new List<ScoredSubstat>(stats.Count);
        double total = 0;
        foreach (var stat in stats)
        {
            double weight = 0;
            if (weights.TryGetValue(stat.Key, out double configured))
                weight = Math.Max(0, configured);

            double points = stat.Value * weight;
            total += points;
            items.Add(new ScoredSubstat { Reading = stat, Weight = weight, Points = points });
        }

        bool nonCrit = false;
        foreach (var item in items)
        {
            if (item.Weight > 0 && item.Reading.Key is not (StatKey.CritRate or StatKey.CritDamage))
            {
                nonCrit = true;
                break;
            }
        }
        if (!nonCrit)
        {
            foreach (var pair in weights)
            {
                if (pair.Value > 0 && pair.Key is not (StatKey.CritRate or StatKey.CritDamage))
                {
                    nonCrit = true;
                    break;
                }
            }
        }

        bool hasPositiveWeight = false;
        foreach (var pair in weights)
        {
            if (!double.IsNaN(pair.Value) && !double.IsInfinity(pair.Value) && pair.Value > 0.000001)
            {
                hasPositiveWeight = true;
                break;
            }
        }

        return new ScoreResult
        {
            Items = items,
            Total = total,
            UsesNonCritWeights = nonCrit,
            HasPositiveWeight = hasPositiveWeight,
        };
    }

    public static string FormatPoints(double points) =>
        Math.Round(points, 1, MidpointRounding.AwayFromZero).ToString("0.0", CultureInfo.InvariantCulture);
}

public sealed record BreakdownRow(string FullLabel, string ShortLabel, double Points)
{
    public string PointsText => Scoring.FormatPoints(Points);
}

/// <summary>Rendering-independent model of the overlay badge content.</summary>
public sealed class OverlayVisual
{
    public string ScoreText { get; init; } = "—";
    public IReadOnlyList<BreakdownRow> Rows { get; init; } = Array.Empty<BreakdownRow>();
    public string Caption { get; init; } = "";
    public bool Placeholder { get; init; }
    /// <summary>Optional base colour for the big score digits; null keeps the classic gold gradient.</summary>
    public Color? ScoreColor { get; init; }

    /// <summary>How many breakdown lines fit legibly in a card of this pixel width.</summary>
    public static int MaxRowsForWidth(int cardWidth) => cardWidth >= 180 ? 4 : cardWidth >= 115 ? 3 : 2;

    public static OverlayVisual FromScore(ScoreResult score, bool showBreakdown, int maxRows = 3, Color? scoreColor = null)
    {
        var rows = new List<BreakdownRow>();
        string caption = "";
        maxRows = Math.Max(1, maxRows);
        if (showBreakdown)
        {
            var contributors = score.Items.Where(i => i.Counts).OrderByDescending(i => i.Points).ToList();
            if (contributors.Count == 0)
            {
                // v1.2.1: "未设置计分权重" was misleading when weights ARE set but
                // the recognised rows simply produce no points (e.g. the last
                // row with the only crit stat was missed). Only say that when all
                // configured weights really are zero.
                caption = score.HasPositiveWeight ? "已识别词条均不计分" : "未设置计分权重";
            }
            else if (contributors.Count <= maxRows)
            {
                foreach (var item in contributors)
                {
                    var def = StatCatalog.Get(item.Reading.Key);
                    rows.Add(new BreakdownRow(def.DisplayName, def.ShortName, item.Points));
                }
            }
            else
            {
                for (int i = 0; i < maxRows - 1; i++)
                {
                    var item = contributors[i];
                    var def = StatCatalog.Get(item.Reading.Key);
                    rows.Add(new BreakdownRow(def.DisplayName, def.ShortName, item.Points));
                }
                int restCount = contributors.Count - (maxRows - 1);
                double restPoints = contributors.Skip(maxRows - 1).Sum(i => i.Points);
                rows.Add(new BreakdownRow($"其余 {restCount} 项", "其余", restPoints));
            }
        }
        else
        {
            caption = score.UsesNonCritWeights ? "综合评分" : "双暴评分";
        }
        return new OverlayVisual { ScoreText = score.ScoreText, Rows = rows, Caption = caption, ScoreColor = scoreColor };
    }

    public static OverlayVisual PlaceholderVisual() => new()
    {
        ScoreText = "?",
        Caption = "等待识别词条",
        Placeholder = true,
    };
}
