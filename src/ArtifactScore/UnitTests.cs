using System.Drawing;
using System.Drawing.Imaging;
using ArtifactScore.Core;

namespace ArtifactScore;

/// <summary>Fast, OCR-independent checks for parser, scoring, layout, renderer and settings.</summary>
internal static class UnitTests
{
    private static int _passed;
    private static int _failed;
    private static readonly List<string> Failures = new();

    public static (int passed, int failed, List<string> failures) RunAll(bool verbose)
    {
        _passed = 0;
        _failed = 0;
        Failures.Clear();

        TestNormalizationAndAllStatTypes();
        TestFrameValidation();
        TestDefaultScoring();
        TestCustomAndFlatWeights();
        TestBreakdownRows();
        TestLayoutSafety();
        TestShortDetailPanelLayout();
        TestSubstatBlockAndBannerLayout();
        TestDetectorIgnoresBackground();
        TestAutoActionPolicyAndDetector();
        TestCharacterParserAndLayout();
        TestOverlayStabilizer();
        TestRowRecoveryGeometry();
        TestRendererSizes();
        TestScoreColors();
        TestAutoMinimizeGate();
        TestSettingsPersistence();

        Console.WriteLine($"单元测试：{_passed} 通过 / {_failed} 失败");
        return (_passed, _failed, Failures.ToList());
    }

    private static void Check(string name, bool condition, string? detail = null)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine($"PASS [unit] {name}");
        }
        else
        {
            _failed++;
            string message = name + (detail != null ? " — " + detail : "");
            Failures.Add(message);
            Console.WriteLine($"FAIL [unit] {message}");
        }
    }

    private static OcrTextLine Line(string text, float y = 0) => new()
    {
        Text = text,
        Bounds = new RectangleF(10, y, 240, 24),
    };

    private static void TestNormalizationAndAllStatTypes()
    {
        var cases = new (string raw, string label, StatKey key, double value, bool pct)[]
        {
            ("· 暴 击 伤 害 + 13 · 2 ％", "暴击伤害", StatKey.CritDamage, 13.2, true),
            ("。 元 素 充 能 效 率 + 6 ． 5 ％", "元素充能效率", StatKey.EnergyRecharge, 6.5, true),
            ("． 暴 击 率 + 12 ， 8 ％", "暴击率", StatKey.CritRate, 12.8, true),
            ("· 生 命 值 十 4 · 7 ％", "生命值", StatKey.HpPercent, 4.7, true),
            ("· 攻 击 力 + 19", "攻击力", StatKey.AtkFlat, 19, false),
            ("· 攻 击 力 + 19.2 ％", "攻击力", StatKey.AtkPercent, 19.2, true),
            ("· 生 命 值 + 239", "生命值", StatKey.HpFlat, 239, false),
            ("· 防 御 力 + 23", "防御力", StatKey.DefFlat, 23, false),
            ("· 防 御 力 + 5.8 ％", "防御力", StatKey.DefPercent, 5.8, true),
            ("· 元 素 精 通 + 21", "元素精通", StatKey.ElementalMastery, 21, false),
            ("· 生 命 值 + 4.7", "生命值", StatKey.HpPercent, 4.7, false),
            ("元 素 充 能 效 率 中 6.5%", "元素充能效率", StatKey.EnergyRecharge, 6.5, true),
        };
        bool ok = true;
        string detail = "";
        foreach (var c in cases)
        {
            var parsed = SubstatTextParser.ParseLine(c.raw);
            var key = parsed.Label == null || parsed.Value == null
                ? null
                : SubstatTextParser.ResolveStatKey(parsed.Label, parsed.Value.Value, parsed.HasPercent);
            if (parsed.Label != c.label || key != c.key || parsed.Value == null || Math.Abs(parsed.Value.Value - c.value) > 1e-6)
            {
                ok = false;
                detail += $"[{c.raw} -> {parsed.Label ?? "null"}/{key?.ToString() ?? "null"}/{parsed.Value?.ToString() ?? "null"}] ";
            }
        }
        Check("归一化 + 10 种词条类型映射", ok, detail);
    }

    private static void TestFrameValidation()
    {
        var good = SubstatFrameParser.Parse(new[]
        {
            Line("· 暴 击 伤 害 + 13 · 2 ％", 0),
            Line("· 元 素 充 能 效 率 + 6 · 5 ％", 30),
            Line("· 暴 击 率 + 12 · 8 ％", 60),
            Line("· 生 命 值 十 4 · 7 ％", 90),
        });
        Check("标准四词条解析", good.Valid && good.Stats.Count == 4 && Math.Abs(good.Stats[0].Value - 13.2) < 1e-6 && good.Stats[2].Key == StatKey.CritRate,
            good.Error);

        var three = SubstatFrameParser.Parse(new[]
        {
            Line("· 暴 击 伤 害 + 13.2 ％", 0),
            Line("· 暴 击 率 + 12.8 ％", 30),
            Line("· 生 命 值 + 4.7 ％", 60),
        });
        Check("三词条圣遗物同样有效", three.Valid && three.Stats.Count == 3, three.Error);

        var fuzzy = SubstatFrameParser.Parse(new[]
        {
            Line("· 暴 击 伤 軎 + 13.2 ％", 0),
            Line("· 元 素 充 能 效 率 + 6.5 ％", 30),
            Line("· 暴 击 率 + 12.8 ％", 60),
            Line("· 生 命 值 + 4.7 ％", 90),
        });
        Check("标签错字会被拒绝（等待重试）", !fuzzy.Valid && fuzzy.Error.Contains("置信度"), fuzzy.Error);

        var malformed = SubstatFrameParser.Parse(new[]
        {
            Line("· 暴 击 伤 害 + 1&2 ％", 0),
            Line("· 暴 击 率 + 12.8 ％", 30),
            Line("· 生 命 值 + 4.7 ％", 60),
        });
        Check("损坏数值/越界值会被拒绝", !malformed.Valid, malformed.Error);

        var outlier = SubstatFrameParser.Parse(new[]
        {
            Line("· 暴 击 伤 害 + 132 ％", 0),
            Line("· 暴 击 率 + 12.8 ％", 30),
        });
        Check("小数点丢失的 132% 不会被当作有效暴伤", !outlier.Valid, outlier.Error);

        var duplicate = SubstatFrameParser.Parse(new[]
        {
            Line("· 暴 击 率 + 12.8 ％", 0),
            Line("· 暴 击 率 + 3.9 ％", 30),
        });
        Check("重复词条会被拒绝", !duplicate.Valid, duplicate.Error);

        // v1.2.1: the width-anchored detail ROI may include the green set name
        // right below row 4. Only trailing prose without a stat label is ignored;
        // malformed/duplicate stat rows still fail.
        var withSetName = new[]
        {
            Line("· 暴 击 伤 害 + 13.2 ％", 0),
            Line("· 元 素 充 能 效 率 + 6.5 ％", 30),
            Line("· 暴 击 率 + 12.8 ％", 60),
            Line("· 生 命 值 + 4.7 ％", 90),
            Line("深 廊 终 曲 ：", 120),
        };
        var lenient4 = SubstatFrameParser.ParseAllowTrailingProse(withSetName);
        Check("详情页 ROI 带入套装名时忽略尾部说明并保留 4 条词条",
            !SubstatFrameParser.Parse(withSetName).Valid && lenient4.Valid && lenient4.Stats.Count == 4);
        var threeWithName = SubstatFrameParser.ParseAllowTrailingProse(new[]
        {
            Line("· 攻 击 力 + 18", 0),
            Line("· 生 命 值 + 4.7 ％", 30),
            Line("· 元 素 充 能 效 率 + 11 ％", 60),
            Line("炉 火 融 炼 之 心 ：", 90),
            Line("2 件 套 ： 攻 击 力 提 高 18 ％", 120),
        });
        Check("尾部套装说明不会被误当作词条", threeWithName.Valid && threeWithName.Stats.Count == 3 &&
            threeWithName.Stats.Select(s => s.Key).SequenceEqual(new[] { StatKey.AtkFlat, StatKey.HpPercent, StatKey.EnergyRecharge }) &&
            Math.Abs(threeWithName.Stats[0].Value - 18) < 0.001, $"count={threeWithName.Stats.Count}");
        var malformedTrailing = SubstatFrameParser.ParseAllowTrailingProse(new[]
        {
            Line("· 暴 击 伤 害 + 13.2 ％", 0),
            Line("· 元 素 充 能 效 率 + 6.5 ％", 30),
            Line("· 暴 击 率 + 12.8 ％", 60),
            Line("· 暴 击 伤 害 + 132 ％", 90),
            Line("深 廊 终 曲 ：", 120),
        });
        Check("尾部宽容解析不会掩盖损坏/越界的词条行", !malformedTrailing.Valid, malformedTrailing.Error);
    }

    private static void TestDefaultScoring()
    {
        var stats = SampleArtifact.ReferenceStats();
        var score = Scoring.Compute(stats, ScoringDefaults.Weights);
        // v1.2.4 defaults: CR 2.0, CD 1.0, ER 0.25, ATK% 0.5, EM 0.25, flat ATK 0.05.
        // Reference: 13.2 + 6.5×0.25 + 12.8×2 = 40.425 → 40.4.
        Check("默认评分（含充能）= 40.4", Math.Abs(score.RoundedTotal - 40.4) < 1e-9 && score.ScoreText == "40.4",
            $"actual={score.ScoreText}");
        Check("默认权重：充能 0.25 / 攻击% 0.5 / 精通 0.25 / 攻击数值 0.05，生命% 仍为 0 且标记为非双暴",
            Math.Abs(ScoringDefaults.Weights[StatKey.EnergyRecharge] - 0.25) < 1e-9 &&
            Math.Abs(ScoringDefaults.Weights[StatKey.AtkPercent] - 0.5) < 1e-9 &&
            Math.Abs(ScoringDefaults.Weights[StatKey.ElementalMastery] - 0.25) < 1e-9 &&
            Math.Abs(ScoringDefaults.Weights[StatKey.AtkFlat] - 0.05) < 1e-9 &&
            ScoringDefaults.Weights[StatKey.HpPercent] == 0 &&
            score.UsesNonCritWeights &&
            Math.Abs(score.Items.First(i => i.Reading.Key == StatKey.EnergyRecharge).Points - 1.625) < 1e-9 &&
            score.Items.First(i => i.Reading.Key == StatKey.HpPercent).Points == 0,
            $"ER={ScoringDefaults.Weights[StatKey.EnergyRecharge]} usesNonCrit={score.UsesNonCritWeights}");
    }

    private static void TestCustomAndFlatWeights()
    {
        var custom = AppSettings.CreateDefault().WeightMap;
        custom[StatKey.CritRate] = 3.0;
        custom[StatKey.CritDamage] = 1.0;
        custom[StatKey.EnergyRecharge] = 0.5;
        custom[StatKey.HpPercent] = 1.0;
        var score = Scoring.Compute(SampleArtifact.ReferenceStats(), custom);
        // 12.8*3 + 13.2 + 6.5*0.5 + 4.7 = 59.55 -> 59.6
        Check("自定义四项权重 = 59.6", Math.Abs(score.Total - 59.55) < 1e-6 && score.ScoreText == "59.6",
            $"total={score.Total} text={score.ScoreText}");
        Check("非双暴权重会被标记", score.UsesNonCritWeights);

        var flatLines = new[]
        {
            Line("· 元 素 精 通 + 21", 0),
            Line("· 攻 击 力 + 19", 30),
            Line("· 生 命 值 + 239", 60),
            Line("· 防 御 力 + 23", 90),
        };
        var parsed = SubstatFrameParser.Parse(flatLines);
        var flatWeights = AppSettings.CreateDefault().WeightMap;
        flatWeights[StatKey.ElementalMastery] = 0.1;
        flatWeights[StatKey.AtkFlat] = 0.1;
        flatWeights[StatKey.HpFlat] = 0.02;
        flatWeights[StatKey.DefFlat] = 0.05;
        var flatScore = Scoring.Compute(parsed.Stats, flatWeights);
        // 2.1 + 1.9 + 4.78 + 1.15 = 9.93 -> 9.9
        Check("数值词条（精通/攻击/生命/防御）可独立加权", parsed.Valid &&
            parsed.Stats.Select(s => s.Key).SequenceEqual(new[] { StatKey.ElementalMastery, StatKey.AtkFlat, StatKey.HpFlat, StatKey.DefFlat }) &&
            Math.Abs(flatScore.Total - 9.93) < 1e-6 && flatScore.ScoreText == "9.9",
            $"total={flatScore.Total} err={parsed.Error}");

        var percentLines = new[]
        {
            Line("· 攻 击 力 + 19.2 ％", 0),
            Line("· 生 命 值 + 4.7 ％", 30),
            Line("· 防 御 力 + 5.8 ％", 60),
        };
        var percentParsed = SubstatFrameParser.Parse(percentLines);
        Check("攻击/生命/防御百分比与数值分属不同权重", percentParsed.Valid &&
            percentParsed.Stats.Select(s => s.Key).SequenceEqual(new[] { StatKey.AtkPercent, StatKey.HpPercent, StatKey.DefPercent }),
            percentParsed.Error);
    }

    private static void TestBreakdownRows()
    {
        var custom = AppSettings.CreateDefault().WeightMap;
        custom[StatKey.CritRate] = 3.0;
        custom[StatKey.EnergyRecharge] = 0.5;
        custom[StatKey.HpPercent] = 1.0;
        var score = Scoring.Compute(SampleArtifact.ReferenceStats(), custom);

        var compact = OverlayVisual.FromScore(score, true, maxRows: 3);
        Check("窄卡片明细压缩为 3 行", compact.Rows.Count == 3 && compact.Rows[2].FullLabel == "其余 2 项" &&
            Math.Abs(compact.Rows[2].Points - 7.95) < 1e-6, $"rows={compact.Rows.Count}");
        var wide = OverlayVisual.FromScore(score, true, maxRows: 4);
        Check("宽卡片完整显示 4 项贡献", wide.Rows.Count == 4 && wide.Rows.All(r => !r.FullLabel.StartsWith("其余")) &&
            Math.Abs(wide.Rows.Sum(r => r.Points) - 59.55) < 1e-6, $"rows={wide.Rows.Count}");
        var hidden = OverlayVisual.FromScore(score, false);
        Check("关闭明细后显示综合评分 caption", hidden.Rows.Count == 0 && hidden.Caption == "综合评分");
        var defaultHidden = OverlayVisual.FromScore(Scoring.Compute(SampleArtifact.ReferenceStats(), ScoringDefaults.Weights), false);
        Check("默认隐藏明细显示综合评分 caption（默认含非双暴权重）", defaultHidden.Caption == "综合评分",
            defaultHidden.Caption);
        var zero = AppSettings.CreateDefault().WeightMap;
        foreach (var key in zero.Keys.ToList()) zero[key] = 0;
        var zeroVisual = OverlayVisual.FromScore(Scoring.Compute(SampleArtifact.ReferenceStats(), zero), true, 4);
        Check("全部权重为 0 时给出明确提示", zeroVisual.Rows.Count == 0 && zeroVisual.Caption.Contains("未设置"));

        // v1.2.1: the "未设置计分权重" caption must not appear when the user has
        // crit weights configured but the recognised rows are all non-crit
        // (e.g. the crit row was missed / the artifact really has only non-crit stats).
        var onlyNonCrit = new List<SubstatReading>
        {
            new() { Key = StatKey.AtkFlat, Label = "攻击力", Value = 18, HasPercent = false },
            new() { Key = StatKey.HpPercent, Label = "生命值", Value = 4.7, HasPercent = true },
            new() { Key = StatKey.EnergyRecharge, Label = "元素充能效率", Value = 11.0, HasPercent = true },
        };
        var critOnly = AppSettings.CreateDefault().WeightMap;
        critOnly[StatKey.AtkFlat] = 0;
        critOnly[StatKey.AtkPercent] = 0;
        critOnly[StatKey.EnergyRecharge] = 0;
        critOnly[StatKey.ElementalMastery] = 0;
        var nonCritScore = Scoring.Compute(onlyNonCrit, critOnly);
        var nonCritVisual = OverlayVisual.FromScore(nonCritScore, true, 4);
        Check("已设置权重但识别词条均不计分时不误报未设置权重",
            nonCritScore.HasPositiveWeight && nonCritScore.UsesNonCritWeights == false &&
            nonCritVisual.Rows.Count == 0 && nonCritVisual.Caption == "已识别词条均不计分",
            nonCritVisual.Caption);
        Check("全部权重为 0 时 HasPositiveWeight=false",
            !Scoring.Compute(SampleArtifact.ReferenceStats(), zero).HasPositiveWeight);

        // v1.2.1 regression from the user's screenshot: 4-stat artifact
        // (ATK 18 / HP% 4.7 / ER 11.0 / Crit DMG 28.0) lost its 4th row and
        // scored 0.0 with a wrong "未设置计分权重" caption. With all four rows
        // parsed, the Crit DMG row still contributes 28.0 under v1.2.4 defaults;
        // ER (11×0.25=2.75) and flat ATK (18×0.05=0.9) add 3.65 → 31.7.
        var userCase = new List<SubstatReading>
        {
            new() { Key = StatKey.AtkFlat, Label = "攻击力", Value = 18, HasPercent = false },
            new() { Key = StatKey.HpPercent, Label = "生命值", Value = 4.7, HasPercent = true },
            new() { Key = StatKey.EnergyRecharge, Label = "元素充能效率", Value = 11.0, HasPercent = true },
            new() { Key = StatKey.CritDamage, Label = "暴击伤害", Value = 28.0, HasPercent = true },
        };
        var userScore = Scoring.Compute(userCase, ScoringDefaults.Weights);
        var userVisual = OverlayVisual.FromScore(userScore, true, 4);
        Check("用户截图同款四词条（补回暴伤28.0%）新默认得分=31.7且暴伤仍为第一贡献",
            userScore.ScoreText == "31.7" && userVisual.Rows.Count == 3 &&
            userVisual.Rows[0].FullLabel == "暴击伤害" && userVisual.Rows[0].PointsText == "28.0" &&
            string.IsNullOrEmpty(userVisual.Caption),
            $"score={userScore.ScoreText} rows={userVisual.Rows.Count} caption={userVisual.Caption}");
    }

    private static void TestLayoutSafety()
    {
        var panels = new[]
        {
            new Rectangle(0, 0, 656, 902),       // 16:10 2560
            new Rectangle(0, 0, 655, 829),       // real shorter detail panel (shorter set text)
            new Rectangle(0, 0, 656, 880),       // intermediate real panel height
            new Rectangle(320, 260, 442, 608),   // 16:9 1080 fit
            new Rectangle(320, 260, 295, 406),   // 16:9 720 fit
            new Rectangle(0, 0, 887, 1218),      // 16:9 4K fit
            new Rectangle(0, 0, 328, 451),       // 16:9 720 fill
        };
        bool ok = true;
        string detail = "";
        foreach (var p in panels)
        {
            float textRight = p.Left + 0.555f * p.Width;
            var placement = OverlayLayout.Compute(p, textRight);
            if (placement == null)
            {
                ok = false;
                detail += $"[{p.Width}x{p.Height}:null] ";
                continue;
            }
            var c = placement.Card;
            bool safe = c.Left > textRight && c.Left >= p.Left + 0.64 * p.Width &&
                        c.Right <= p.Right && c.Top >= p.Top + 0.09 * p.Height &&
                        c.Bottom <= p.Bottom &&
                        c.Bottom <= p.Top + Math.Max(0.34 * p.Height, 0.48 * p.Width) && c.Width >= 80;
            if (!safe)
            {
                ok = false;
                detail += $"[{p.Width}x{p.Height}: {c}] ";
            }
        }
        Check("不同纵横比下面板安全区布局不压字、不越界", ok, detail);
    }

    private static void TestShortDetailPanelLayout()
    {
        // Real 5-star detail panels vary in height (829–901 px at 2560×1600)
        // because the set description length differs, while the substat rows
        // stay at the same y positions. v1.2.1 anchors the ROI bottom and the
        // card vertically to panel WIDTH so row 4 is never clipped and the card
        // stays 206×211 for every artifact.
        var tall = new Rectangle(1744, 538, 655, 901);
        var shortPanel = new Rectangle(1744, 538, 655, 829);
        var roiTall = ArtifactGeometry.SubstatRoi(tall);
        var roiShort = ArtifactGeometry.SubstatRoi(shortPanel);
        Check("短详情面板 ROI 与高面板同底，仍完整覆盖第 4 行（y≈799–832）",
            roiShort.Bottom == roiTall.Bottom && roiShort.Bottom >= 848 && roiShort.Bottom <= 856 &&
            roiShort.Top <= 630,
            $"tall={roiTall} short={roiShort}");

        var tallCard = OverlayLayout.Compute(tall, 2110f);
        var shortCard = OverlayLayout.Compute(shortPanel, 2110f);
        Check("短详情面板卡片仍为 206×211，位置与高面板一致",
            tallCard != null && shortCard != null && shortCard.Card == tallCard.Card &&
            shortCard.Card.Width == 206 && shortCard.Card.Height == 211,
            shortCard == null ? "null" : $"{shortCard.Card}");
        Check("短详情面板卡片不压词条、不超出面板且仍位于词条右侧",
            shortCard != null && shortCard.Card.Left > 2110 && shortCard.Card.Bottom <= shortPanel.Bottom &&
            shortCard.Card.Top < 642 && shortCard.Card.Top >= 538 + 80,
            shortCard == null ? "null" : $"{shortCard.Card}");
    }

    private static void TestSubstatBlockAndBannerLayout()
    {
        // Reproduces the real "止于宏伟梦醒的时刻" detail page: a purple
        // "祝圣之霜定义" banner sits above "+20", and the 4 substats are 52 px
        // lower than on the reference artifact. The generous block ROI reads
        // "+20" + 4 stats + set name; the block parser skips the leading header
        // lines and stops at the set name.
        var lines = new List<OcrTextLine>
        {
            Line("+ 20", 0),
            Line("· 暴 击 率 + 9 · 3 ％", 47),
            Line("· 暴 击 伤 害 + 7 · 0 ％", 99),
            Line("· 元 素 充 能 效 率 + 5 · 2 ％", 151),
            Line("· 生 命 值 + 807", 203),
            Line("影 中 沉 凝 的 幻 灭 ：", 255),
            Line("2 件 套 ： 攻 击 力 提 高 18 ％", 306),
        };
        var block = SubstatFrameParser.ParseSubstatBlock(lines);
        Check("宽块解析：跳过 +20 与套装名，读全 4 条词条",
            block.Valid && block.Stats.Count == 4 &&
            block.Stats.Select(s => s.Key).SequenceEqual(new[]
            {
                StatKey.CritRate, StatKey.CritDamage, StatKey.EnergyRecharge, StatKey.HpFlat,
            }) &&
            Math.Abs(block.Stats[0].Value - 9.3) < 1e-6 && Math.Abs(block.Stats[2].Value - 5.2) < 1e-6 &&
            Math.Abs(block.Stats[3].Value - 807) < 1e-6 &&
            !SubstatFrameParser.Parse(lines).Valid &&
            !SubstatFrameParser.ParseAllowTrailingProse(lines).Valid,
            $"valid={block.Valid} count={block.Stats.Count} err={block.Error}");

        var banner = new List<OcrTextLine> { Line("祝 圣 之 霜 定 义", -46) };
        banner.AddRange(lines);
        var bannerBlock = SubstatFrameParser.ParseSubstatBlock(banner);
        Check("宽块解析：紫色横幅等前置说明被跳过且不影响 4 条词条",
            bannerBlock.Valid && bannerBlock.Stats.Count == 4, bannerBlock.Error);

        var five = new List<OcrTextLine>
        {
            Line("+ 20", 0),
            Line("· 暴 击 率 + 9.3 ％", 47),
            Line("· 暴 击 伤 害 + 7.0 ％", 99),
            Line("· 元 素 充 能 效 率 + 5.2 ％", 151),
            Line("· 生 命 值 + 807", 203),
            Line("· 攻 击 力 + 18", 255),
        };
        var fiveParsed = SubstatFrameParser.ParseSubstatBlock(five);
        Check("宽块解析：出现第 5 条词条时拒绝而不是静默截断",
            !fiveParsed.Valid && fiveParsed.Error.Contains("行数异常"), fiveParsed.Error);

        var malformed = new List<OcrTextLine>
        {
            Line("+ 20", 0),
            Line("· 暴 击 率 + 9.3 ％", 47),
            Line("· 暴 击 伤 害 + 1&2 ％", 99),
            Line("· 元 素 充 能 效 率 + 5.2 ％", 151),
            Line("· 生 命 值 + 807", 203),
            Line("影 中 沉 凝 的 幻 灭 ：", 255),
        };
        Check("宽块解析：损坏的词条行仍整帧失败，不会被套装名提前收尾掩盖",
            !SubstatFrameParser.ParseSubstatBlock(malformed).Valid);

        // Card placement follows the first substat row when the cream body is
        // shifted down by the purple banner.
        var shiftedPanel = new Rectangle(1744, 596, 655, 843);
        var shifted = OverlayLayout.Compute(shiftedPanel, 2108.5f, 691.5f);
        Check("带紫色横幅的详情面板：评分卡按词条块锚定，仍为 206×211 且完整包住 4 行",
            shifted != null && shifted.Card == new Rectangle(2173, 677, 206, 211) &&
            shifted.Card.Top < 691.5f && shifted.Card.Bottom > 879.5f,
            shifted == null ? "null" : shifted.Card.ToString());
        var referenceCard = OverlayLayout.Compute(new Rectangle(1744, 538, 655, 901), 2110f, 642.5f);
        Check("常规详情面板：卡片位置保持 2173,628 206×211",
            referenceCard != null && referenceCard.Card == new Rectangle(2173, 628, 206, 211),
            referenceCard == null ? "null" : referenceCard.Card.ToString());

        var blockRoi = ArtifactGeometry.SubstatBlockRoi(shiftedPanel);
        var tightRoi = ArtifactGeometry.SubstatRoi(shiftedPanel);
        Check("宽块 ROI 从面板顶部附近开始并覆盖前 4 行与套装名，且不伸入 2 件套说明",
            blockRoi.Top <= tightRoi.Top && blockRoi.Bottom >= 930 && blockRoi.Bottom <= 952 &&
            blockRoi.Bottom > tightRoi.Bottom,
            $"block={blockRoi} tight={tightRoi}");
    }

    private static void TestDetectorIgnoresBackground()
    {
        // Bright in-game backgrounds used to be classified as cream and merge
        // with the detail panel, inflating its width from 655 to ~838 px
        // (v1.2.2: 190,177,161, ~0.018 from reference). v1.2.4 found a second
        // failure mode after switching game accounts: a misty beige scene whose
        // pixels are even closer in chroma (~0.004) but clearly darker than the
        // panel. Without the absolute-RGB guard the 654×896 panel merged into a
        // ~892×900 component (aspect 0.99 → rejected → false "no panel").
        // All of these beige / near-white backgrounds must stay out of a normal
        // cream panel's connected component.
        bool ok = true;
        string detail = "";
        foreach (var (name, bg) in new[]
        {
            ("beige", Color.FromArgb(190, 177, 161)),
            ("mist-beige", Color.FromArgb(200, 193, 180)),
            ("pale-beige", Color.FromArgb(211, 204, 196)),
            ("pale-beige-2", Color.FromArgb(215, 208, 196)),
            ("near-white", Color.FromArgb(250, 249, 246)),
        })
        {
            using var bmp = new Bitmap(1280, 800, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(bg);
                using var cream = new SolidBrush(Color.FromArgb(236, 229, 216));
                g.FillRectangle(cream, new Rectangle(860, 270, 328, 451));
            }
            var p = PanelDetector.Detect(bmp);
            bool good = p != null &&
                        Math.Abs(p.Value.Width - 328) <= 4 && Math.Abs(p.Value.Height - 451) <= 4 &&
                        Math.Abs(p.Value.Left - 860) <= 4 && Math.Abs(p.Value.Top - 270) <= 4;
            if (!good)
            {
                ok = false;
                detail += $"{name}:{p} ";
            }
        }
        Check("面板检测不被米色/亮雾米色/近白背景粘连（宽度不会被撑大或被误拒绝）", ok, detail);
    }

    private static void TestRendererSizes()
    {
        var custom = AppSettings.CreateDefault().WeightMap;
        custom[StatKey.CritRate] = 3.0;
        custom[StatKey.EnergyRecharge] = 0.5;
        custom[StatKey.HpPercent] = 1.0;
        var score = Scoring.Compute(SampleArtifact.ReferenceStats(), custom);
        var sizes = new (int w, int h)[]
        {
            (93, 95), (116, 119), (139, 142), (155, 158), (206, 211), (309, 317),
        };
        bool ok = true;
        string detail = "";
        foreach (var (w, h) in sizes)
        {
            try
            {
                int rows = OverlayVisual.MaxRowsForWidth(w);
                var visual = OverlayVisual.FromScore(score, true, rows);
                using var bmp = OverlayRenderer.Render(visual, w, h, Math.Max(3, (int)Math.Round(w * 0.032)));
                var center = bmp.GetPixel(bmp.Width / 2, bmp.Height / 2);
                if (bmp.Width < w || bmp.Height < h || center.A < 200) throw new Exception("尺寸或透明度异常");
            }
            catch (Exception ex)
            {
                ok = false;
                detail += $"[{w}x{h}: {ex.Message}] ";
            }
        }
        Check("渲染器在 720p → 4K 的卡片尺寸下均可正常绘制", ok, detail);
    }

    private static void TestAutoActionPolicyAndDetector()
    {
        // ---- policy: opt-in, separate inclusive thresholds, never toggle an active icon ----
        var defaults = new AppSettings();
        Check("自动操作默认关闭且两个阈值均为 40.0",
            !defaults.AutoActionEnabled && !defaults.AutoLockEnabled && !defaults.AutoFavoriteEnabled &&
            Math.Abs(defaults.AutoLockThreshold - 40.0) < 1e-9 && Math.Abs(defaults.AutoFavoriteThreshold - 40.0) < 1e-9);
        Check("自动操作关闭时高分也不触发", !AutoActionPolicy.Qualifies(99.9, defaults));

        // The user's example: lock at ≥ 30.0, favorite at ≥ 35.0 — independent!
        var split = new AppSettings
        {
            AutoLockEnabled = true, AutoLockThreshold = 30.0,
            AutoFavoriteEnabled = true, AutoFavoriteThreshold = 35.0,
        };
        Check("独立阈值：29.9 不触发任何操作；30.0 仅锁定达标；34.9 仅锁定达标；35.0 两者都达标",
            !AutoActionPolicy.Qualifies(29.9, split) &&
            AutoActionPolicy.Qualifies(30.0, split) && !AutoActionPolicy.FavoriteQualifies(34.9, split) &&
            AutoActionPolicy.LockQualifies(34.9, split) &&
            AutoActionPolicy.LockQualifies(35.0, split) && AutoActionPolicy.FavoriteQualifies(35.0, split));
        Check("独立阈值：30.0 分只点锁定、不点收藏；34.9 分也只点锁定",
            AutoActionPolicy.Decide(split, 30.0, locked: false, favorited: false) == new AutoActionDecision(true, false) &&
            AutoActionPolicy.Decide(split, 34.9, locked: false, favorited: false) == new AutoActionDecision(true, false));
        Check("独立阈值：35.0 分未锁未收藏 → 锁定与收藏各点一次",
            AutoActionPolicy.Decide(split, 35.0, locked: false, favorited: false) == new AutoActionDecision(true, true));
        Check("独立阈值：42.8 分已锁定未收藏 → 只点收藏；已收藏未锁定 → 只点锁定",
            AutoActionPolicy.Decide(split, 42.8, locked: true, favorited: false) == new AutoActionDecision(false, true) &&
            AutoActionPolicy.Decide(split, 42.8, locked: false, favorited: true) == new AutoActionDecision(true, false));
        Check("独立阈值：42.8 分已锁定且已收藏 → 两个都不点",
            !AutoActionPolicy.Decide(split, 42.8, locked: true, favorited: true).Any);
        var favOnly = new AppSettings { AutoFavoriteEnabled = true, AutoFavoriteThreshold = 35.0 };
        Check("仅开启自动收藏时不会去点锁定图标",
            AutoActionPolicy.Decide(favOnly, 50.0, locked: false, favorited: false) == new AutoActionDecision(false, true));
        var lockOnly = new AppSettings { AutoLockEnabled = true, AutoLockThreshold = 30.0 };
        Check("仅开启自动锁定时不会去点收藏图标，即使尚未收藏",
            AutoActionPolicy.Decide(lockOnly, 50.0, locked: false, favorited: false) == new AutoActionDecision(true, false));
        Check("自动操作描述包含两个独立阈值",
            AutoActionPolicy.Describe(split) == "锁定≥30.0 / 收藏≥35.0", AutoActionPolicy.Describe(split));

        // ---- inventory icon geometry & state detection (synthetic 655-wide panel) ----
        using var inv = new Bitmap(1100, 760, PixelFormat.Format24bppRgb);
        var panel = new Rectangle(100, 100, 655, 500);
        AutoActionGeometry.TryGetButtons(new Rectangle(0, 0, inv.Width, inv.Height), ArtifactScreenMode.Inventory,
            panel, RectangleF.Empty, Array.Empty<SubstatReading>(),
            out Point lockPt, out Point favPt, out _, out _);
        using (var g = Graphics.FromImage(inv))
        {
            g.Clear(Color.FromArgb(30, 40, 60));
            using var dark = new SolidBrush(Color.FromArgb(73, 83, 102));
            using var light = new SolidBrush(Color.FromArgb(243, 239, 234));
            g.FillRectangle(dark, lockPt.X - 28, lockPt.Y - 28, 56, 56);   // locked
            g.FillRectangle(light, favPt.X - 28, favPt.Y - 28, 56, 56);   // not favorited
        }
        var mixed = AutoActionDetector.Detect(inv, ArtifactScreenMode.Inventory, panel, RectangleF.Empty, Array.Empty<SubstatReading>());
        Check("图标检测（背包）：锁定激活/收藏未激活可区分，点击点位于两个按钮中心",
            mixed != null && mixed.Locked && !mixed.Favorited &&
            mixed.LockDarkFraction > 0.5 && mixed.FavoriteDarkFraction < 0.1 &&
            mixed.LockClick == lockPt && mixed.FavoriteClick == favPt &&
            lockPt.X < favPt.X && Math.Abs(lockPt.Y - favPt.Y) <= 1,
            mixed == null ? "null" : $"lock={mixed.LockDarkFraction:0.00} fav={mixed.FavoriteDarkFraction:0.00} pts={mixed.LockClick}/{mixed.FavoriteClick}");

        using (var g = Graphics.FromImage(inv))
        {
            using var dark = new SolidBrush(Color.FromArgb(73, 83, 102));
            using var light = new SolidBrush(Color.FromArgb(243, 239, 234));
            g.FillRectangle(dark, favPt.X - 28, favPt.Y - 28, 56, 56);      // now favorite also active
            var bothActive = AutoActionDetector.Detect(inv, ArtifactScreenMode.Inventory, panel, RectangleF.Empty, Array.Empty<SubstatReading>());
            Check("图标检测（背包）：已锁定且已收藏 → 两个状态都识别为激活（不会重复点击）",
                bothActive != null && bothActive.Locked && bothActive.Favorited, $"{bothActive?.LockDarkFraction:0.00}/{bothActive?.FavoriteDarkFraction:0.00}");
            g.FillRectangle(light, lockPt.X - 28, lockPt.Y - 28, 56, 56);
            g.FillRectangle(light, favPt.X - 28, favPt.Y - 28, 56, 56);
            var noneActive = AutoActionDetector.Detect(inv, ArtifactScreenMode.Inventory, panel, RectangleF.Empty, Array.Empty<SubstatReading>());
            Check("图标检测（背包）：未锁定且未收藏 → 两个状态都识别为未激活",
                noneActive != null && !noneActive.Locked && !noneActive.Favorited, $"{noneActive?.LockDarkFraction:0.00}/{noneActive?.FavoriteDarkFraction:0.00}");
        }

        // ---- character-page icon geometry & state detection (reference 2560×1600 layout) ----
        var stats = new List<SubstatReading>
        {
            new() { Key = StatKey.CritRate, Label = "暴击率", Value = 8.9, HasPercent = true, Bounds = new RectangleF(1965, 471, 200, 30) },
            new() { Key = StatKey.CritDamage, Label = "暴击伤害", Value = 26.4, HasPercent = true, Bounds = new RectangleF(1965, 516, 200, 30) },
            new() { Key = StatKey.HpFlat, Label = "生命值", Value = 239, Bounds = new RectangleF(1965, 562, 200, 30) },
            new() { Key = StatKey.DefPercent, Label = "防御力", Value = 7.3, HasPercent = true, Bounds = new RectangleF(1965, 607, 200, 30) },
        };
        var charBlock = new RectangleF(1965, 471, 290, 166);
        using var charBmp = new Bitmap(2560, 1600, PixelFormat.Format24bppRgb);
        AutoActionGeometry.TryGetButtons(new Rectangle(0, 0, 2560, 1600), ArtifactScreenMode.Character, Rectangle.Empty,
            charBlock, stats, out Point cLock, out Point cFav, out _, out _);
        using (var g = Graphics.FromImage(charBmp))
        {
            g.Clear(Color.FromArgb(22, 110, 150));
            using var dark = new SolidBrush(Color.FromArgb(73, 83, 102));
            g.FillRectangle(dark, cLock.X - 22, cLock.Y - 22, 44, 44);
            g.FillRectangle(dark, cFav.X - 22, cFav.Y - 22, 44, 44);
        }
        var charState = AutoActionDetector.Detect(charBmp, ArtifactScreenMode.Character, Rectangle.Empty, charBlock, stats);
        Check("图标检测（角色页）：按钮位置与真实参考帧校准误差 ≤6px 且两个激活状态可识别",
            charState != null && charState.Locked && charState.Favorited &&
            Math.Abs(cLock.X - 2406) <= 6 && Math.Abs(cFav.X - 2470) <= 6 && Math.Abs(cLock.Y - 250.5) <= 6,
            $"{cLock}/{cFav} state={charState?.Locked}/{charState?.Favorited}");
    }

    private static void TestCharacterParserAndLayout()
    {
        // OCR shape observed from the high-pass mask on the character screen.
        var lines = new[]
        {
            Line("+ 20", 420),
            Line("． 暴 击 伤 害 + 26 · 4 ％", 470),
            Line("。 暴 击 率 十 8 · 9 ％", 515),
            Line("生 命 值 + 239", 559),
            Line("· 防 御 力 十 7 · 3 ％", 603),
        };
        var lineYs = new[] { 420f, 470f, 515f, 559f, 603f };
        for (int i = 0; i < lines.Length; i++)
            lines[i] = new OcrTextLine { Text = lines[i].Text, Bounds = new RectangleF(1965, lineYs[i], 300, 30) };
        var parsed = CharacterFrameParser.Parse(lines);
        Check("角色界面四词条白字蒙版解析", parsed.Valid && parsed.Stats.Count == 4 &&
            parsed.Stats.Select(s => s.Key).SequenceEqual(new[] { StatKey.CritDamage, StatKey.CritRate, StatKey.HpFlat, StatKey.DefPercent }) &&
            Math.Abs(parsed.Stats[1].Value - 8.9) < 1e-6 && Math.Abs(parsed.Stats[3].Value - 7.3) < 1e-6,
            parsed.Error);
        var charScore = Scoring.Compute(parsed.Stats, ScoringDefaults.Weights);
        Check("角色界面参考圣遗物默认得分 = 44.2", charScore.ScoreText == "44.2", $"actual={charScore.ScoreText}");

        var withProse = new[]
        {
            Line("+ 20", 420),
            Line("· 暴 击 伤 害 + 26.4 ％", 470),
            Line("· 暴 击 率 + 8.9 ％", 515),
            Line("后 ， 暴 击 率 提 高 40 ％ ， 持 续 6 秒 。 该", 610),
            Line("并 且 在 场 上 时 ， 造 成 的 伤 害 提 高 15 ％", 650),
            Line("· 生 命 值 + 239", 560),
            Line("· 防 御 力 + 7.3 ％", 604),
            Line("黑 曜 秘 典 ： (1)", 700),
        };
        for (int i = 0; i < withProse.Length; i++)
            withProse[i] = new OcrTextLine { Text = withProse[i].Text, Bounds = new RectangleF(1965, withProse[i].Bounds.Top, 500, 30) };
        var proseParsed = CharacterFrameParser.Parse(withProse);
        Check("角色界面套装说明不会被误认为词条", proseParsed.Valid && proseParsed.Stats.Count == 4 &&
            proseParsed.Stats.Select(s => s.Key).SequenceEqual(new[]
            {
                StatKey.CritDamage, StatKey.CritRate, StatKey.HpFlat, StatKey.DefPercent,
            }), proseParsed.Error);

        var proseOnly = new[]
        {
            Line("后 ， 暴 击 率 提 高 40 ％ ， 持 续 6 秒 。 该", 610),
            Line("攻 击 力 提 高 20 ％ ， 持 续 6 秒 。", 650),
        };
        Check("仅有说明文字时不会触发评分", !CharacterFrameParser.Parse(proseOnly).Valid);

        var noisy = new[]
        {
            new OcrTextLine { Text = "+ 20", Bounds = new RectangleF(1965, 420, 80, 30) },
            new OcrTextLine { Text = "· 暴 击 伤 害 + 26 · 4 ％ -", Bounds = new RectangleF(1965, 470, 300, 30) },
            new OcrTextLine { Text = "拿 防 御 力 + 7 · 3 ％", Bounds = new RectangleF(1965, 515, 300, 30) },
        };
        var noisyParsed = CharacterFrameParser.Parse(noisy);
        Check("角色界面尾随噪点/前导粘字可恢复", noisyParsed.Valid && noisyParsed.Stats.Count == 2 &&
            noisyParsed.Stats[0].Key == StatKey.CritDamage && noisyParsed.Stats[1].Key == StatKey.DefPercent,
            noisyParsed.Error);

        // v1.2.5 golden "圣遗物推荐" OCR quirks: a stray trailing zero after
        // '%', a dropped '+', and a colon used as the decimal separator all
        // describe the same four visible substats.
        var warmNoise = new[]
        {
            new OcrTextLine { Text = "+ 20", Bounds = new RectangleF(1965, 420, 80, 30) },
            new OcrTextLine { Text = "。 生 命 值 + 4 · 1 ％", Bounds = new RectangleF(1965, 470, 300, 30) },
            new OcrTextLine { Text = "· 暴 击 伤 害 + 19 · 4 ％ 0", Bounds = new RectangleF(1965, 515, 330, 30) },
            new OcrTextLine { Text = "。 防 御 力 + 7 ： 3 ％", Bounds = new RectangleF(1965, 560, 300, 30) },
            new OcrTextLine { Text = "· 暴 击 率 3 · 2 ％", Bounds = new RectangleF(1965, 605, 300, 30) },
        };
        var warmParsed = CharacterFrameParser.Parse(warmNoise);
        Check("角色界面金色场景 OCR 噪点（%0 / 缺加号 / 冒号小数）可恢复 4 条",
            warmParsed.Valid && warmParsed.Stats.Count == 4 &&
            warmParsed.Stats.Select(s => s.Key).SequenceEqual(new[]
            {
                StatKey.HpPercent, StatKey.CritDamage, StatKey.DefPercent, StatKey.CritRate,
            }) &&
            Math.Abs(warmParsed.Stats[1].Value - 19.4) < 1e-6 &&
            Math.Abs(warmParsed.Stats[2].Value - 7.3) < 1e-6 &&
            Math.Abs(warmParsed.Stats[3].Value - 3.2) < 1e-6,
            warmParsed.Error);

        var blockRef = new RectangleF(1965, 470, 300, 160);
        var p = OverlayLayout.ComputeCharacter(2559, 1599, blockRef, 165f);
        Check("角色界面评分卡位于词条右侧且不越界", p != null && p.Card.Left > blockRef.Right &&
            p.Card.Right <= 2559 && p.Card.Top >= 0 && p.Card.Bottom <= 1599 &&
            p.Window.Right <= 2559 && p.Window.Bottom <= 1599 && p.Card.Width == 206 && p.Card.Height == 211,
            p == null ? "null" : $"{p.Card}");
        bool responsive = true;
        string responsiveDetail = "";
        foreach (var (w, h) in new[] { (1280, 720), (1920, 1080), (1920, 1200), (3840, 2160) })
        {
            var block = new RectangleF(w * 0.77f, h * 0.29f, w * 0.115f, h * 0.10f);
            var pl = OverlayLayout.ComputeCharacter(w, h, block, block.Height);
            if (pl == null || pl.Card.Left <= block.Right || pl.Card.Right > w || pl.Card.Bottom > h || pl.Window.Right > w)
            {
                responsive = false;
                responsiveDetail += $" [{w}x{h}: {pl?.Card}]";
            }
        }
        Check("角色界面评分卡随分辨率保持右侧安全区", responsive, responsiveDetail);

        // Text-scale based sizing: the 1080p fill UI scale (block ~124.6 px)
        // yields the same 155×158 card as the inventory screen at the same UI scale.
        var fillBlock = new RectangleF(1450, 300, 240, 125);
        var fillPlacement = OverlayLayout.ComputeCharacter(1920, 1080, fillBlock, 124.6f);
        Check("角色页按 OCR 文字尺度匹配详情页填充布局卡片尺寸（155×158）",
            fillPlacement != null && fillPlacement.Card.Width == 155 && fillPlacement.Card.Height == 158,
            fillPlacement == null ? "null" : $"{fillPlacement.Card}");

        var estimated = CharacterGeometry.EstimateFourLineBlockHeight(new[]
        {
            new SubstatReading { Bounds = new RectangleF(0, 0, 200, 29) },
            new SubstatReading { Bounds = new RectangleF(0, 45, 200, 30) },
            new SubstatReading { Bounds = new RectangleF(0, 91, 200, 29) },
            new SubstatReading { Bounds = new RectangleF(0, 136, 200, 29) },
        });
        Check("四行词条块尺度估计 = 165", Math.Abs(estimated - 165f) < 0.01f, $"estimated={estimated}");

        // Fixed column anchor: a long 元素充能效率 row changes block.Right by
        // ~80 px, but the card's left edge must stay identical.
        var blockNoEr = new RectangleF(1965, 471, 250, 165);
        var blockWithEr = new RectangleF(1965, 471, 331, 165);
        var pNoEr = OverlayLayout.ComputeCharacter(2559, 1599, blockNoEr, 165f);
        var pWithEr = OverlayLayout.ComputeCharacter(2559, 1599, blockWithEr, 165f);
        Check("角色页卡片位置不随充能等最长词条变化（同一 X）",
            pNoEr != null && pWithEr != null && pNoEr.Card.Left == pWithEr.Card.Left &&
            pNoEr.Card.Width == 206 && pNoEr.Card.Left > blockWithEr.Right &&
            pNoEr.Card.Left > blockNoEr.Right,
            pNoEr == null || pWithEr == null ? "null" : $"noER={pNoEr.Card} withER={pWithEr.Card}");

        var detectedSlot = CharacterFrameParser.DetectSlot(new[]
        {
            Line("角 斗 士 的 酣 醉", 100),
            Line("· 空 之 杯", 150),
        });
        Check("角色页识别圣遗物部位（空之杯）", detectedSlot == "空之杯", $"slot={detectedSlot}");
    }

    private static OverlayModel StabilizerModel(int statCount, double critRate, Rectangle window, string slot = "")
    {
        var stats = new List<SubstatReading>
        {
            new() { Key = StatKey.CritRate, Label = "暴击率", Value = critRate, HasPercent = true, Bounds = new RectangleF(1965, 471, 200, 29) },
            new() { Key = StatKey.CritDamage, Label = "暴击伤害", Value = 26.4, HasPercent = true, Bounds = new RectangleF(1965, 516, 200, 29) },
            new() { Key = StatKey.HpFlat, Label = "生命值", Value = 239, HasPercent = false, Bounds = new RectangleF(1965, 562, 200, 29) },
        };
        if (statCount >= 4)
            stats.Add(new SubstatReading { Key = StatKey.DefPercent, Label = "防御力", Value = 7.3, HasPercent = true, Bounds = new RectangleF(1965, 607, 200, 29) });
        var score = Scoring.Compute(stats, ScoringDefaults.Weights);
        var card = Rectangle.Inflate(window, -7, -7);
        return new OverlayModel
        {
            Stats = stats,
            Score = score,
            Placement = new OverlayPlacement(card, window, 7),
            PanelRect = new Rectangle(0, 0, 2559, 1599),
            SubstatRoi = new Rectangle(1840, 112, 700, 624),
            Mode = ArtifactScreenMode.Character,
            ArtifactSlot = slot,
        };
    }

    private static void TestOverlayStabilizer()
    {
        var settings = AppSettings.CreateDefault();
        var window = new Rectangle(2304, 442, 220, 225);
        var model = StabilizerModel(4, 8.9, window);
        var jitter = StabilizerModel(4, 8.9, new Rectangle(window.X + 3, window.Y - 2, window.Width, window.Height));
        var shifted = StabilizerModel(4, 8.9, new Rectangle(window.X + 36, window.Y + 44, window.Width, window.Height));
        var changed = StabilizerModel(4, 9.4, window);
        var dropped = StabilizerModel(3, 8.9, window);

        var st = new OverlayStabilizer();
        Check("稳定性：首帧不发出", !st.Observe(model, settings, out _));
        Check("稳定性：连续2帧后发出", st.Observe(model, settings, out var first) && first != null);
        Check("稳定性：1–5px OCR 抖动不重绘", !st.Observe(jitter, settings, out _));
        Check("稳定性：单帧大位移被忽略", !st.Observe(shifted, settings, out _));
        Check("稳定性：回到原位置仍保持原卡", !st.Observe(model, settings, out _));
        Check("稳定性：大位移需连续2帧（第1帧）", !st.Observe(shifted, settings, out _));
        Check("稳定性：大位移连续2帧后更新", st.Observe(shifted, settings, out var moved) && moved != null);
        Check("稳定性：单帧缺行不改变评分/位置", !st.Observe(dropped, settings, out _));
        Check("稳定性：缺行恢复后保持原卡", !st.Observe(shifted, settings, out _));
        Check("稳定性：缺行需连续6帧（1/6）", !st.Observe(dropped, settings, out _));
        Check("稳定性：缺行需连续6帧（2/6）", !st.Observe(dropped, settings, out _));
        Check("稳定性：缺行需连续6帧（3/6）", !st.Observe(dropped, settings, out _));
        Check("稳定性：缺行需连续6帧（4/6）", !st.Observe(dropped, settings, out _));
        Check("稳定性：缺行需连续6帧（5/6）", !st.Observe(dropped, settings, out _));
        Check("稳定性：缺行持续6帧才接受", st.Observe(dropped, settings, out var dropEmit) && dropEmit != null);
        Check("稳定性：同部位换圣遗物需连续2帧（1/2）", !st.Observe(changed, settings, out _));
        Check("稳定性：同部位换圣遗物连续2帧后更新", st.Observe(changed, settings, out var changedEmit) && changedEmit != null);
        Check("稳定性：权重变化改变内容键", OverlayStabilizer.ContentKey(model, settings) !=
            OverlayStabilizer.ContentKey(model, new AppSettings { Weights = new Dictionary<string, double>(settings.Weights) { ["CritRate"] = 3.0 }, ShowBreakdown = true }));

        st.Reset();
        Check("稳定性：Reset 后首帧不发出", !st.Observe(model, settings, out _));
        Check("稳定性：Reset 后连续2帧重新发出", st.Observe(model, settings, out _));

        // v1.2.5: a short miss run hides the overlay but keeps stabilizer state.
        var stReemit = new OverlayStabilizer();
        stReemit.Observe(model, settings, out _);
        stReemit.Observe(model, settings, out _);
        Check("稳定性：短暂隐藏后同内容单帧立即恢复显示",
            stReemit.Observe(model, settings, out var reemit, reemitUnchanged: true) &&
            reemit != null && reemit.Score.ScoreText == model.Score.ScoreText);

        var stTransient = new OverlayStabilizer();
        var transientFlower = StabilizerModel(4, 8.9, window, "生之花");
        var transientFeather = StabilizerModel(4, 12.3, window, "死之羽");
        stTransient.Observe(transientFlower, settings, out _);
        stTransient.Observe(transientFlower, settings, out _);
        Check("稳定性：短暂隐藏后换部位且4行完整时首帧立即更新",
            stTransient.Observe(transientFeather, settings, out var instantFeather, reemitUnchanged: true) &&
            instantFeather != null && instantFeather.ArtifactSlot == "死之羽");

        // Slot change (生之花 → 死之羽) is definitive: a complete 4-row reading
        // updates on the very first frame, a partial reading after 2 frames.
        var stSlot = new OverlayStabilizer();
        var flower = StabilizerModel(4, 8.9, window, "生之花");
        var feather = StabilizerModel(4, 12.3, window, "死之羽");
        var featherPartial = StabilizerModel(3, 12.3, window, "死之羽");
        Check("稳定性：花→羽毛首帧前初始化（1/2）", !stSlot.Observe(flower, settings, out _));
        Check("稳定性：花→羽毛首帧前初始化（2/2）", stSlot.Observe(flower, settings, out _));
        Check("稳定性：换到不同部位且4行完整时首帧立即更新", stSlot.Observe(feather, settings, out var instant) &&
            instant != null && instant.ArtifactSlot == "死之羽");
        stSlot.Reset();
        stSlot.Observe(flower, settings, out _);
        stSlot.Observe(flower, settings, out _);
        bool partialBlocked = true;
        for (int i = 0; i < 5; i++)
            partialBlocked &= !stSlot.Observe(featherPartial, settings, out _);
        Check("稳定性：换部位但仅3行时需连续6帧（前5帧不显示）", partialBlocked);
        Check("稳定性：换部位但仅3行时第6帧才接受", stSlot.Observe(featherPartial, settings, out _));

        var stPartialInit = new OverlayStabilizer();
        bool initPartialBlocked = true;
        for (int i = 0; i < 5; i++)
            initPartialBlocked &= !stPartialInit.Observe(dropped, settings, out _);
        Check("稳定性：首次出现仅3行时需连续6帧（前5帧不显示）", initPartialBlocked);
        Check("稳定性：首次出现3行时第6帧才显示", stPartialInit.Observe(dropped, settings, out _));

        // v1.2.2: switching between artifacts with the same layout used to move
        // the card by the OCR's 3–5 px row-top noise. Same-layout changes now
        // reuse the previous placement; a ~50 px layout shift still moves.
        var stSticky = new OverlayStabilizer();
        var stickyBase = StabilizerModel(4, 8.9, window);
        stSticky.Observe(stickyBase, settings, out _);
        stSticky.Observe(stickyBase, settings, out _);
        var nearNext = StabilizerModel(4, 12.3, new Rectangle(window.X, window.Y + 5, window.Width, window.Height));
        Check("稳定性：同布局换圣遗物（位置差5px）需2帧确认（1/2）", !stSticky.Observe(nearNext, settings, out _));
        Check("稳定性：同布局换圣遗物沿用上一位置，评分已更新且卡片不抖动",
            stSticky.Observe(nearNext, settings, out var stickyEmit) && stickyEmit != null &&
            stickyEmit.Placement.Window == window && Math.Abs(stickyEmit.Score.Total - 51.0) < 0.01,
            stickyEmit == null ? "null" : $"window={stickyEmit.Placement.Window} score={stickyEmit.Score.ScoreText}");

        var stFar = new OverlayStabilizer();
        var farBase = StabilizerModel(4, 8.9, window);
        stFar.Observe(farBase, settings, out _);
        stFar.Observe(farBase, settings, out _);
        var bannerNext = StabilizerModel(4, 12.3, new Rectangle(window.X, window.Y + 50, window.Width, window.Height));
        Check("稳定性：真实布局变化（+50px 紫色横幅）需2帧（1/2）", !stFar.Observe(bannerNext, settings, out _));
        Check("稳定性：真实布局变化连续2帧后卡片跟随移动",
            stFar.Observe(bannerNext, settings, out var farEmit) && farEmit != null &&
            farEmit.Placement.Window.Y == window.Y + 50,
            farEmit == null ? "null" : farEmit.Placement.Window.ToString());

        // A transitional frame 7 px right / 2 px larger must not be kept sticky:
        // the next artifact corrects the card back to its proper geometry.
        var stCorr = new OverlayStabilizer();
        var corrBase = StabilizerModel(4, 8.9, window);
        stCorr.Observe(corrBase, settings, out _);
        stCorr.Observe(corrBase, settings, out _);
        var tiny5 = StabilizerModel(4, 12.3, new Rectangle(window.X, window.Y + 5, window.Width, window.Height));
        stCorr.Observe(tiny5, settings, out _);
        stCorr.Observe(tiny5, settings, out _);
        var off7 = StabilizerModel(4, 15.5, new Rectangle(window.X + 7, window.Y + 3, window.Width + 2, window.Height + 2));
        Check("稳定性：偏7px/大2px的过渡帧需2帧确认（1/2）", !stCorr.Observe(off7, settings, out _));
        Check("稳定性：偏7px/大2px的过渡帧不被粘住，下一件圣遗物会回正",
            stCorr.Observe(off7, settings, out var corrEmit) && corrEmit != null &&
            corrEmit.Placement.Window == new Rectangle(window.X + 7, window.Y + 3, 222, 227),
            corrEmit == null ? "null" : corrEmit.Placement.Window.ToString());
    }

    private static void TestRowRecoveryGeometry()
    {
        var threeRows = new List<SubstatReading>
        {
            new() { Bounds = new RectangleF(1965, 516, 220, 30) },
            new() { Bounds = new RectangleF(1965, 562, 200, 29) },
            new() { Bounds = new RectangleF(1965, 607, 220, 29) },
        };
        var g = CharacterRowRecovery.AdjacentRowTops(threeRows);
        Check("缺行恢复：由后三行推回第一行位置", Math.Abs(g.Above - 470.5f) < 0.6f && Math.Abs(g.Pitch - 45.5f) < 0.1f,
            $"above={g.Above:0.0} pitch={g.Pitch:0.0}");

        var firstThree = new List<SubstatReading>
        {
            new() { Bounds = new RectangleF(1965, 471, 220, 29) },
            new() { Bounds = new RectangleF(1965, 516, 220, 30) },
            new() { Bounds = new RectangleF(1965, 562, 200, 29) },
        };
        var g2 = CharacterRowRecovery.AdjacentRowTops(firstThree);
        Check("缺行恢复：由前三行推出第四行位置", Math.Abs(g2.Below - 607.5f) < 0.7f && Math.Abs(g2.Pitch - 45.5f) < 0.3f,
            $"below={g2.Below:0.0} pitch={g2.Pitch:0.0}");
    }

    private static void TestScoreColors()
    {
        var defaults = AppSettings.CreateDefault();
        Check("数字颜色：默认启用 4 档区间 (0/35/40/45)",
            defaults.ColorScoreByRange && defaults.ScoreColorTiers.Count == 4 &&
            defaults.ScoreColorTiers.Select(t => t.Min).SequenceEqual(new[] { 0.0, 35.0, 40.0, 45.0 }) &&
            defaults.ScoreColorTiers.Select(t => t.Color).SequenceEqual(new[] { "#D8E2F0", "#F6C878", "#FF9A4F", "#FF6B62" }));

        string Resolve(double score, bool enabled = true, IReadOnlyList<ScoreColorTier>? tiers = null) =>
            ScoreColorPalette.ToHex(ScoreColorPalette.ResolveColor(score, enabled, tiers));

        Check("数字颜色：0 / 34.9 → 银白，35.0 → 金，39.9 → 金",
            Resolve(0) == "#D8E2F0" && Resolve(34.9) == "#D8E2F0" && Resolve(35.0) == "#F6C878" && Resolve(39.9) == "#F6C878");
        Check("数字颜色：40.0 → 橙金，44.9 → 橙金，45.0 / 100 → 炽红",
            Resolve(40.0) == "#FF9A4F" && Resolve(44.9) == "#FF9A4F" && Resolve(45.0) == "#FF6B62" && Resolve(100) == "#FF6B62");
        Check("数字颜色：关闭区间变色时固定默认金色", Resolve(60, false) == "#F6C878" && Resolve(0, false) == "#F6C878");

        var custom = new List<ScoreColorTier>
        {
            new() { Min = 0, Color = "#AABBCC" },
            new() { Min = 30, Color = "#112233" },
            new() { Min = 45, Color = "#445566" },
            new() { Min = 70, Color = "#778899" },
        };
        Check("数字颜色：自定义区间与颜色生效",
            Resolve(29.9, true, custom) == "#AABBCC" && Resolve(30, true, custom) == "#112233" &&
            Resolve(44.9, true, custom) == "#112233" && Resolve(45, true, custom) == "#445566" &&
            Resolve(69.9, true, custom) == "#445566" && Resolve(70, true, custom) == "#778899");

        var repaired = ScoreColorPalette.NormalizeTiers(new[]
        {
            new ScoreColorTier { Min = 0, Color = "#AABBCC" },
            new ScoreColorTier { Min = 50, Color = "not-a-color" },
            new ScoreColorTier { Min = 40, Color = "#445566" },
            new ScoreColorTier { Min = 60, Color = "#778899" },
        });
        Check("数字颜色：损坏/乱序区间回退默认下限并修复颜色",
            repaired.Select(t => t.Min).SequenceEqual(new[] { 0.0, 35.0, 40.0, 45.0 }) &&
            repaired[0].Color == "#AABBCC" && repaired[1].Color == "#F6C878" &&
            repaired[2].Color == "#445566" && repaired[3].Color == "#778899");
        Check("数字颜色：缺失区间补全为 4 档默认值",
            ScoreColorPalette.NormalizeTiers(null).Select(t => t.Min).SequenceEqual(new[] { 0.0, 35.0, 40.0, 45.0 }) &&
            ScoreColorPalette.NormalizeTiers(Array.Empty<ScoreColorTier>()).Count == 4);

        Check("数字颜色：十六进制颜色解析（# 可省略）",
            ScoreColorPalette.TryParseHex("f6c878", out Color parsedHex) && ScoreColorPalette.ToHex(parsedHex) == "#F6C878" &&
            !ScoreColorPalette.TryParseHex("red", out _) && !ScoreColorPalette.TryParseHex("#12345", out _));

        Check("数字颜色：区间文案", ScoreColorPalette.DescribeBand(0, new[] { 0.0, 40.0, 50.0, 60.0 }) == "0.0–39.9 分" &&
            ScoreColorPalette.DescribeBand(3, new[] { 0.0, 40.0, 50.0, 60.0 }) == "60.0 分及以上" &&
            ScoreColorPalette.DescribeBand(1, new[] { 0.0, 33.5, 50.0, 60.0 }) == "33.5–49.9 分");

        var goldGrad = ScoreColorPalette.BuildGradient(Color.FromArgb(246, 200, 120));
        bool topBrighter = goldGrad.Top.R + goldGrad.Top.G + goldGrad.Top.B > goldGrad.Bottom.R + goldGrad.Bottom.G + goldGrad.Bottom.B;
        Check("数字颜色：基准色生成上亮下深渐变", topBrighter && goldGrad.Top != goldGrad.Bottom);

        var score = Scoring.Compute(SampleArtifact.ReferenceStats(), ScoringDefaults.Weights);
        var coloredVisual = OverlayVisual.FromScore(score, true, 4, Color.FromArgb(80, 170, 255));
        Check("数字颜色：OverlayVisual 携带所选颜色",
            coloredVisual.ScoreColor == Color.FromArgb(80, 170, 255) &&
            OverlayVisual.FromScore(score, true, 4).ScoreColor == null);

        // Render the same card once in classic gold and once in bright blue and
        // look for saturated blue glyph pixels in the big-score band.
        static int CountBrightBlue(Bitmap bmp)
        {
            int count = 0;
            int y0 = (int)(bmp.Height * 0.14), y1 = (int)(bmp.Height * 0.62);
            for (int y = y0; y < y1; y++)
            for (int x = 0; x < bmp.Width; x++)
            {
                Color p = bmp.GetPixel(x, y);
                if (p.B > 160 && p.B > p.R + 35 && p.B > p.G + 20) count++;
            }
            return count;
        }
        using var goldBmp = OverlayRenderer.Render(OverlayVisual.FromScore(score, true, 4), 206, 211, 7);
        using var blueBmp = OverlayRenderer.Render(coloredVisual, 206, 211, 7);
        int goldBlue = CountBrightBlue(goldBmp);
        int blueBlue = CountBrightBlue(blueBmp);
        Check("数字颜色：渲染器按所选颜色绘制大数字（不改变其他卡片样式）",
            blueBlue > goldBlue + 300 && blueBlue > 500, $"goldBlue={goldBlue} blueBlue={blueBlue}");
    }

    private static void TestAutoMinimizeGate()
    {
        var gate = new AutoMinimizeGate();
        Check("自动最小化：游戏未启动/最小化/不在前台不触发",
            !gate.Observe(ScanState.WaitingForGame) && !gate.Observe(ScanState.GameMinimized) &&
            !gate.Observe(ScanState.NotForeground));
        Check("自动最小化：从未前台 → 游戏前台时触发一次",
            gate.Observe(ScanState.SearchingPanel) && !gate.Observe(ScanState.Detected) &&
            !gate.Observe(ScanState.SearchingPanel));
        Check("自动最小化：切回桌面后再进入游戏会再次触发",
            !gate.Observe(ScanState.NotForeground) && gate.Observe(ScanState.SearchingPanel));
        Check("自动最小化：Paused/OcrMissing/Error 不改变边缘状态、不误触发",
            !gate.Observe(ScanState.Paused) && !gate.Observe(ScanState.OcrMissing) && !gate.Observe(ScanState.Error) &&
            gate.GameForeground && !gate.Observe(ScanState.Detected));
        gate.Reset();
        Check("自动最小化：Reset 后恢复可触发状态", !gate.GameForeground && gate.Observe(ScanState.SearchingPanel));
        gate.Reset();
        Check("自动最小化：演示模式状态忽略",
            !gate.Observe(ScanState.Detected, demo: true) && !gate.GameForeground &&
            gate.Observe(ScanState.SearchingPanel));
        var statusGate = new AutoMinimizeGate();
        Check("自动最小化：ScanStatus 重载正常工作",
            statusGate.Observe(new ScanStatus { State = ScanState.SearchingPanel }) &&
            !statusGate.Observe(new ScanStatus { State = ScanState.Detected }));
    }

    private static void TestSettingsPersistence()
    {
        // Use the working directory: a published exe may be blocked from writing
        // to %TEMP% by endpoint policy, while its own folder is writable.
        string dir = Path.Combine(Environment.CurrentDirectory, ".selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "settings.json");
            var store = new SettingsStore(path);
            var def = store.Current;
            Check("新安装默认权重正确（双暴 + 充能/攻击%/精通/攻击数值）",
                Math.Abs(def.WeightMap[StatKey.CritRate] - 2.0) < 1e-9 &&
                Math.Abs(def.WeightMap[StatKey.CritDamage] - 1.0) < 1e-9 &&
                Math.Abs(def.WeightMap[StatKey.EnergyRecharge] - 0.25) < 1e-9 &&
                Math.Abs(def.WeightMap[StatKey.AtkPercent] - 0.5) < 1e-9 &&
                Math.Abs(def.WeightMap[StatKey.ElementalMastery] - 0.25) < 1e-9 &&
                Math.Abs(def.WeightMap[StatKey.AtkFlat] - 0.05) < 1e-9 &&
                def.WeightMap[StatKey.HpPercent] == 0 &&
                !def.AutoLockEnabled && !def.AutoFavoriteEnabled);

            def.Weights["CritRate"] = 3.0;
            def.Weights["HpPercent"] = 1.0;
            def.Weights["EnergyRecharge"] = 0.5;
            def.ShowBreakdown = false;
            def.ColorScoreByRange = true;
            def.ScoreColorTiers = new List<ScoreColorTier>
            {
                new() { Min = 0, Color = "#AABBCC" },
                new() { Min = 25, Color = "#112233" },
                new() { Min = 45.5, Color = "#445566" },
                new() { Min = 65, Color = "#778899" },
            };
            store.Save(def);
            var reloaded = new SettingsStore(path).Current;
            Check("权重与明细开关能持久化并重新读取", reloaded.WeightMap[StatKey.CritRate] == 3.0 &&
                reloaded.WeightMap[StatKey.HpPercent] == 1.0 && !reloaded.ShowBreakdown);
            Check("数字颜色区间/颜色能持久化并重新读取", reloaded.ColorScoreByRange &&
                reloaded.ScoreColorTiers.Select(t => t.Min).SequenceEqual(new[] { 0.0, 25.0, 45.5, 65.0 }) &&
                reloaded.ScoreColorTiers.Select(t => t.Color).SequenceEqual(new[] { "#AABBCC", "#112233", "#445566", "#778899" }));
            var clone = reloaded.Clone();
            clone.ScoreColorTiers[0].Color = "#000000";
            Check("数字颜色配置 Clone 为深拷贝", reloaded.ScoreColorTiers[0].Color == "#AABBCC");

            var off = reloaded;
            off.ColorScoreByRange = false;
            store.Save(off);
            Check("数字颜色启用开关能持久化", !new SettingsStore(path).Current.ColorScoreByRange);

            var withAuto = reloaded;
            withAuto.AutoLockEnabled = true;
            withAuto.AutoFavoriteEnabled = true;
            withAuto.AutoLockThreshold = 30.04;
            withAuto.AutoFavoriteThreshold = 35.06;
            store.Save(withAuto);
            var autoReloaded = new SettingsStore(path).Current;
            Check("自动锁定/收藏开关与独立阈值能持久化（阈值规范为 1 位小数 30.0 / 35.1）",
                autoReloaded.AutoLockEnabled && autoReloaded.AutoFavoriteEnabled &&
                autoReloaded.AutoActionEnabled &&
                Math.Abs(autoReloaded.AutoLockThreshold - 30.0) < 1e-9 &&
                Math.Abs(autoReloaded.AutoFavoriteThreshold - 35.1) < 1e-9,
                $"auto={autoReloaded.AutoLockEnabled}/{autoReloaded.AutoFavoriteEnabled} lock={autoReloaded.AutoLockThreshold} fav={autoReloaded.AutoFavoriteThreshold}");
            var autoClone = autoReloaded.Clone();
            autoClone.AutoLockEnabled = false;
            autoClone.AutoFavoriteThreshold = 99.0;
            Check("自动操作配置 Clone 为独立副本", autoReloaded.AutoLockEnabled &&
                Math.Abs(autoReloaded.AutoFavoriteThreshold - 35.1) < 1e-9);

            // Legacy v1 settings had no colour fields at all: they must gain the
            // default bands rather than null / empty tiers.
            File.WriteAllText(path,
                "{\"Version\":1,\"Weights\":{\"CritRate\":2.0,\"CritDamage\":1.0},\"ShowBreakdown\":true}");
            var legacy = new SettingsStore(path).Current;
            Check("旧版设置文件自动补默认数字颜色", legacy.Version >= 2 && legacy.ColorScoreByRange &&
                legacy.ScoreColorTiers.Count == 4 &&
                legacy.ScoreColorTiers.Select(t => t.Min).SequenceEqual(new[] { 0.0, 35.0, 40.0, 45.0 }));
            Check("旧版设置文件自动补默认自动操作（关闭、两个阈值均为 40.0）",
                legacy.Version >= 3 && !legacy.AutoLockEnabled && !legacy.AutoFavoriteEnabled &&
                Math.Abs(legacy.AutoLockThreshold - 40.0) < 1e-9 &&
                Math.Abs(legacy.AutoFavoriteThreshold - 40.0) < 1e-9);

            // Legacy v2 settings had colours but no auto-action fields.
            File.WriteAllText(path,
                "{\"Version\":2,\"Weights\":{\"CritRate\":2.0,\"CritDamage\":1.0},\"ShowBreakdown\":true," +
                "\"ColorScoreByRange\":true,\"ScoreColorTiers\":[{\"Min\":0.0,\"Color\":\"#D8E2F0\"}," +
                "{\"Min\":40.0,\"Color\":\"#F6C878\"},{\"Min\":50.0,\"Color\":\"#FF9A4F\"},{\"Min\":60.0,\"Color\":\"#FF6B62\"}]}");
            var legacy2 = new SettingsStore(path).Current;
            Check("v1.2.2 的 v2 设置升级后自动操作保持关闭、颜色与阈值保留",
                legacy2.Version >= 3 && !legacy2.AutoActionEnabled &&
                Math.Abs(legacy2.AutoLockThreshold - 40.0) < 1e-9 &&
                Math.Abs(legacy2.AutoFavoriteThreshold - 40.0) < 1e-9 && legacy2.ColorScoreByRange &&
                legacy2.ScoreColorTiers[1].Color == "#F6C878");

            var odd = AppSettings.CreateDefault();
            odd.Weights["CritRate"] = -5;
            odd.Weights["HpPercent"] = 1000;
            odd.Weights.Remove("DefFlat");
            odd.ScoreColorTiers = new List<ScoreColorTier>
            {
                new() { Min = 0, Color = "#ABC" },
                new() { Min = 0, Color = "#123456" },
                new() { Min = -2, Color = "#654321" },
                new() { Min = 99999, Color = "oops" },
            };
            odd.AutoLockEnabled = true;
            odd.AutoFavoriteEnabled = true;
            odd.AutoLockThreshold = 99999.5;
            odd.AutoFavoriteThreshold = -5;
            store.Save(odd);
            var clamped = new SettingsStore(path).Current;
            Check("非法/缺失权重会被夹紧或补默认值", clamped.WeightMap[StatKey.CritRate] == 0 &&
                clamped.WeightMap[StatKey.HpPercent] == 100 && clamped.WeightMap[StatKey.DefFlat] == 0);
            Check("非法数字颜色区间/颜色保存时会被修复", clamped.ScoreColorTiers.Count == 4 &&
                clamped.ScoreColorTiers.Select(t => t.Min).SequenceEqual(new[] { 0.0, 35.0, 40.0, 45.0 }) &&
                clamped.ScoreColorTiers[0].Color == "#D8E2F0" &&
                clamped.ScoreColorTiers[1].Color == "#123456" &&
                clamped.ScoreColorTiers[3].Color == "#FF6B62");
            Check("非法自动操作阈值保存时分别夹紧到 0–9999",
                Math.Abs(clamped.AutoLockThreshold - 9999.0) < 1e-9 &&
                Math.Abs(clamped.AutoFavoriteThreshold - 0.0) < 1e-9 &&
                clamped.AutoLockEnabled && clamped.AutoFavoriteEnabled,
                $"lock={clamped.AutoLockThreshold} fav={clamped.AutoFavoriteThreshold}");

            File.WriteAllText(path, "{ this is not valid json");
            var recovered = new SettingsStore(path).Current;
            Check("设置文件损坏时自动回退默认权重", recovered.WeightMap[StatKey.CritRate] == 2.0 &&
                recovered.WeightMap[StatKey.CritDamage] == 1.0);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
