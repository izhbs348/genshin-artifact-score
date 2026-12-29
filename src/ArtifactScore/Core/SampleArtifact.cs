using System.Drawing;

namespace ArtifactScore.Core;

public static class SampleArtifact
{
    /// <summary>The substats visible in the supplied reference screenshot (40.4 points with v1.2.4 defaults).</summary>
    public static IReadOnlyList<SubstatReading> ReferenceStats() => new[]
    {
        new SubstatReading { Key = StatKey.CritDamage, Label = "暴击伤害", Value = 13.2, HasPercent = true, NormalizedText = "暴击伤害+13.2%" },
        new SubstatReading { Key = StatKey.EnergyRecharge, Label = "元素充能效率", Value = 6.5, HasPercent = true, NormalizedText = "元素充能效率+6.5%" },
        new SubstatReading { Key = StatKey.CritRate, Label = "暴击率", Value = 12.8, HasPercent = true, NormalizedText = "暴击率+12.8%" },
        new SubstatReading { Key = StatKey.HpPercent, Label = "生命值", Value = 4.7, HasPercent = true, NormalizedText = "生命值+4.7%" },
    };
}
