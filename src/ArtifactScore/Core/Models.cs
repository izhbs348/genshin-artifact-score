using System.Drawing;
using System.Globalization;

namespace ArtifactScore.Core;

/// <summary>Every substat that can occur on a Genshin Impact artifact.</summary>
public enum StatKey
{
    CritRate,
    CritDamage,
    EnergyRecharge,
    ElementalMastery,
    AtkPercent,
    AtkFlat,
    HpPercent,
    HpFlat,
    DefPercent,
    DefFlat,
}

public sealed record StatDefinition(
    StatKey Key,
    string DisplayName,
    string ShortName,
    string WeightName,
    string GameLabel,
    bool IsPercent,
    string Group);

public static class StatCatalog
{
    public const string PercentGroup = "百分比词条";
    public const string FlatGroup = "数值词条";

    public static readonly IReadOnlyList<StatDefinition> All = new[]
    {
        new StatDefinition(StatKey.CritRate, "暴击率", "暴击", "暴击率", "暴击率", true, PercentGroup),
        new StatDefinition(StatKey.CritDamage, "暴击伤害", "暴伤", "暴击伤害", "暴击伤害", true, PercentGroup),
        new StatDefinition(StatKey.EnergyRecharge, "元素充能效率", "充能", "元素充能效率", "元素充能效率", true, PercentGroup),
        new StatDefinition(StatKey.AtkPercent, "攻击力%", "攻击%", "攻击力 %", "攻击力", true, PercentGroup),
        new StatDefinition(StatKey.HpPercent, "生命值%", "生命%", "生命值 %", "生命值", true, PercentGroup),
        new StatDefinition(StatKey.DefPercent, "防御力%", "防御%", "防御力 %", "防御力", true, PercentGroup),
        new StatDefinition(StatKey.ElementalMastery, "元素精通", "精通", "元素精通", "元素精通", false, FlatGroup),
        new StatDefinition(StatKey.AtkFlat, "攻击力", "攻击", "攻击力（数值）", "攻击力", false, FlatGroup),
        new StatDefinition(StatKey.HpFlat, "生命值", "生命", "生命值（数值）", "生命值", false, FlatGroup),
        new StatDefinition(StatKey.DefFlat, "防御力", "防御", "防御力（数值）", "防御力", false, FlatGroup),
    };

    public static readonly IReadOnlyList<string> KnownLabels = new[]
    {
        "元素充能效率", "暴击伤害", "暴击率", "元素精通", "攻击力", "防御力", "生命值",
    };

    private static readonly Dictionary<StatKey, StatDefinition> ByKey = All.ToDictionary(d => d.Key);

    public static StatDefinition Get(StatKey key) => ByKey[key];

    public static IEnumerable<StatDefinition> Group(string group) => All.Where(d => d.Group == group);

    public static string FormatValue(StatKey key, double value)
    {
        string text = FormatNumber(value);
        return Get(key).IsPercent ? text + "%" : text;
    }

    public static string FormatNumber(double value)
    {
        double rounded = Math.Round(value, 1, MidpointRounding.AwayFromZero);
        if (Math.Abs(rounded - Math.Round(rounded)) < 0.0001)
            return Math.Round(rounded).ToString("0", CultureInfo.InvariantCulture);
        return rounded.ToString("0.0", CultureInfo.InvariantCulture);
    }
}

/// <summary>A substat read from the artifact detail panel.</summary>
public sealed class SubstatReading
{
    public StatKey Key { get; init; }
    public string Label { get; init; } = "";
    public double Value { get; init; }
    public bool HasPercent { get; init; }
    public string RawText { get; init; } = "";
    public string NormalizedText { get; init; } = "";
    public RectangleF Bounds { get; init; }

    public string DisplayValue => StatCatalog.FormatValue(Key, Value);
    public string DisplayName => StatCatalog.Get(Key).DisplayName;
}

public sealed class ScoredSubstat
{
    public required SubstatReading Reading { get; init; }
    public double Weight { get; init; }
    public double Points { get; init; }
    public bool Counts => Weight > 0.000001 && Math.Abs(Points) > 0.000001;
}

/// <summary>Result of the scoring formula for one artifact.</summary>
public sealed class ScoreResult
{
    public IReadOnlyList<ScoredSubstat> Items { get; init; } = Array.Empty<ScoredSubstat>();
    public double Total { get; init; }
    public bool UsesNonCritWeights { get; init; }
    /// <summary>True when at least one substat has a positive configured weight (regardless of what was recognised).</summary>
    public bool HasPositiveWeight { get; init; }

    public double RoundedTotal => Math.Round(Total, 1, MidpointRounding.AwayFromZero);
    public string ScoreText => RoundedTotal.ToString("0.0", CultureInfo.InvariantCulture);
    public double TotalPoints => Total;
}

public sealed class ScanTarget
{
    public required IntPtr WindowHandle { get; init; }
    public required Rectangle MonitorRect { get; init; }
    public string DisplayName { get; init; } = "";
    public bool IsDemo { get; init; }
}

public sealed class TargetProbe
{
    public ScanState State { get; init; }
    public string Headline { get; init; } = "";
    public string Detail { get; init; } = "";
    public ScanTarget? Target { get; init; }
}

public enum ScanState
{
    Starting,
    Paused,
    WaitingForGame,
    GameMinimized,
    NotForeground,
    SearchingPanel,
    Detected,
    OcrMissing,
    Error,
}

public enum ArtifactScreenMode
{
    Inventory,
    Character,
}

public sealed class ScanStatus
{
    public ScanState State { get; init; }
    public string Headline { get; init; } = "";
    public string Detail { get; init; } = "";
    public double DetectMs { get; init; }
    public double OcrMs { get; init; }
    public double FrameMs { get; init; }
    public bool Demo { get; init; }
    public DateTime Timestamp { get; init; } = DateTime.Now;
}

public sealed class OverlayModel
{
    public required IReadOnlyList<SubstatReading> Stats { get; init; }
    public required ScoreResult Score { get; init; }
    public required OverlayPlacement Placement { get; init; }
      public required Rectangle PanelRect { get; init; }
      public required Rectangle SubstatRoi { get; init; }
      public RectangleF SubstatBounds { get; init; }
      public string ArtifactSlot { get; init; } = "";
    public double DetectMs { get; init; }
    public double OcrMs { get; init; }
    public double FrameMs { get; init; }
    public bool Demo { get; init; }
      public ArtifactScreenMode Mode { get; init; }
    public DateTime Timestamp { get; init; } = DateTime.Now;

    /// <summary>Shallow copy with a replacement placement (used for sticky positioning).</summary>
    public OverlayModel WithPlacement(OverlayPlacement placement) => new()
    {
        Stats = Stats,
        Score = Score,
        Placement = placement,
        PanelRect = PanelRect,
        SubstatRoi = SubstatRoi,
        SubstatBounds = SubstatBounds,
        ArtifactSlot = ArtifactSlot,
        DetectMs = DetectMs,
        OcrMs = OcrMs,
        FrameMs = FrameMs,
        Demo = Demo,
        Mode = Mode,
        Timestamp = Timestamp,
    };
}
