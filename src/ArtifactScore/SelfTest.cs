using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using ArtifactScore.Core;

namespace ArtifactScore;

public static class SelfTest
{
    private sealed record Expected(string[] Lines, double Total);

    private static readonly Expected ReferenceExpected = new(new[]
    {
        "暴击伤害+13.2%",
        "元素充能效率+6.5%",
        "暴击率+12.8%",
        "生命值+4.7%",
    }, 40.4);

    private static readonly Expected CharacterExpected = new(new[]
    {
        "暴击伤害+26.4%",
        "暴击率+8.9%",
        "生命值+239",
        "防御力+7.3%",
    }, 44.2);

    // Real golden "圣遗物推荐" frame (UID redacted). Before v1.2.5 the
    // red-channel mask read only 2 of these 4 visible rows ("暴击伤害+19.4%0"
    // was rejected), which caused 4 extra recovery OCR calls and a 2-row
    // card. The whiteness mask must read all four in a single OCR call.
    private static readonly Expected WarmCharacterExpected = new(new[]
    {
        "生命值+4.1%",
        "暴击伤害+19.4%",
        "防御力+7.3%",
        "暴击率+13.2%",
    }, 45.8);

    public static async Task<int> RunAsync(string root, string? previewOut, string? characterPreviewOut, bool verbose)
    {
        string referencePath = Path.Combine(root, "samples", "reference-full.png");
        string characterReferencePath = Path.Combine(root, "samples", "reference-character.png");
        string warmCharacterPath = Path.Combine(root, "samples", "reference-character-warm.png");
        string generatedDir = Path.Combine(root, "analysis", "ocr-lab", "images");
        string characterGeneratedDir = Path.Combine(root, "analysis", "char-tests");
        if (!File.Exists(referencePath))
        {
            Console.Error.WriteLine($"找不到参考截图：{referencePath}");
            return 2;
        }

        string? ocrError;
        using var ocr = SubstatOcr.TryCreate(out ocrError);
        if (ocr == null)
        {
            Console.Error.WriteLine("OCR 初始化失败：" + ocrError);
            return 2;
        }
        if (verbose) Console.WriteLine($"OCR 引擎：Windows.Media.Ocr / {ocr.LanguageTag}");

        var weights = ScoringDefaults.Weights;
        var cases = new List<(string Name, string Path, Expected Expected, ArtifactScreenMode Mode, bool IsReference)>();
        cases.Add(("reference-inventory 2559x1599", referencePath, ReferenceExpected, ArtifactScreenMode.Inventory, true));
        if (File.Exists(characterReferencePath))
            cases.Add(("reference-character 2559x1599", characterReferencePath, CharacterExpected, ArtifactScreenMode.Character, true));
        if (File.Exists(warmCharacterPath))
            cases.Add(("reference-character-warm 2560x1600", warmCharacterPath, WarmCharacterExpected, ArtifactScreenMode.Character, false));

        if (Directory.Exists(generatedDir))
        {
            foreach (string path in Directory.GetFiles(generatedDir, "full_*.png").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                cases.Add(("inventory-" + Path.GetFileNameWithoutExtension(path), path, ReferenceExpected, ArtifactScreenMode.Inventory, false));
            }
        }
        if (Directory.Exists(characterGeneratedDir))
        {
            foreach (string path in Directory.GetFiles(characterGeneratedDir, "full_*.png").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                cases.Add(("character-" + Path.GetFileNameWithoutExtension(path), path, CharacterExpected, ArtifactScreenMode.Character, false));
            }
        }

        int passed = 0, failed = 0;
        var failures = new List<string>();

        var (unitPassed, unitFailed, unitFailures) = UnitTests.RunAll(verbose);
        passed += unitPassed;
        failed += unitFailed;
        failures.AddRange(unitFailures);

        foreach (var c in cases)
        {
            using var image = AnalysisPipeline.LoadAsArgb(c.Path);
            AnalysisResult result;
            try
            {
                result = await AnalysisPipeline.AnalyzeAsync(image, ocr, weights);
            }
            catch (Exception ex)
            {
                failed++;
                failures.Add($"{c.Name}: 异常 {ex.Message}");
                Console.WriteLine($"FAIL {c.Name} · 异常：{ex.Message}");
                continue;
            }

            string reason = Validate(result, c.Expected, c.Mode);
            var stats = result.Score?.Items.Select(i => i.Reading).ToList()
                        ?? result.Parsed?.Stats.ToList()
                        ?? new List<SubstatReading>();
            if (reason.Length == 0)
            {
                passed++;
                string geometry = result.Mode == ArtifactScreenMode.Character
                    ? $"词条块 {result.SubstatBounds.X:0},{result.SubstatBounds.Y:0} {result.SubstatBounds.Width:0}x{result.SubstatBounds.Height:0}"
                    : $"面板 {result.Panel.X},{result.Panel.Y} {result.Panel.Width}x{result.Panel.Height}";
                string line = $"PASS {c.Name} · {geometry} · " +
                              $"OCR {result.OcrMs:0.0}ms · 检测 {result.DetectMs:0.0}ms · {result.OcrInput} · 得分 {result.Score?.ScoreText}";
                Console.WriteLine(line);
                if (verbose)
                {
                    foreach (var stat in stats)
                        Console.WriteLine($"       {stat.Label} {stat.DisplayValue}  bounds=({stat.Bounds.X:0},{stat.Bounds.Y:0},{stat.Bounds.Width:0}x{stat.Bounds.Height:0})  raw={stat.RawText}");
                    Console.WriteLine($"       卡片 {result.Placement!.Card}  窗口 {result.Placement.Window}");
                }
            }
            else
            {
                failed++;
                failures.Add($"{c.Name}: {reason}");
                Console.WriteLine($"FAIL {c.Name} · {reason}");
                if (stats.Count > 0)
                {
                    Console.WriteLine("       解析: " + string.Join(" | ", stats.Select(s => s.Label + " " + s.DisplayValue)));
                }
                else if (!string.IsNullOrEmpty(result.Error))
                {
                    Console.WriteLine("       错误: " + result.Error);
                }
            }

            if (c.IsReference && result.Success && ((c.Mode == ArtifactScreenMode.Inventory && previewOut != null) ||
                                                    (c.Mode == ArtifactScreenMode.Character && characterPreviewOut != null)))
            {
                var visual = OverlayVisual.FromScore(result.Score!, showBreakdown: true,
                    maxRows: OverlayVisual.MaxRowsForWidth(result.Placement!.Card.Width),
                    scoreColor: ScoreColorPalette.ResolveColor(result.Score!.RoundedTotal, AppSettings.CreateDefault()));
                using var preview = AnalysisPipeline.CompositePreview(image, result, visual);
                string targetPreview = c.Mode == ArtifactScreenMode.Inventory ? previewOut! : characterPreviewOut!;
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(targetPreview))!);
                preview.Save(targetPreview, ImageFormat.Png);
                Console.WriteLine($"       预览已保存：{targetPreview}");
            }
        }

        // Row-recovery regression using real OCR: pretend whole-region OCR
        // dropped the top (or bottom) substat row and verify the targeted grid
        // bands recover it, restoring both the 4 rows and the original anchor.
        int recoveryChecks = 0;
        if (File.Exists(characterReferencePath))
        {
            try
            {
                using var refImage = AnalysisPipeline.LoadAsArgb(characterReferencePath);
                var baseResult = await AnalysisPipeline.AnalyzeAsync(refImage, ocr, weights);
                var all = baseResult.Score?.Items.Select(i => i.Reading).ToList();
                if (baseResult.Success && all != null && all.Count == 4)
                {
                    var region = CharacterGeometry.SearchRegion(refImage.Width, refImage.Height);
                    foreach (bool topMissing in new[] { true, false })
                    {
                        var seed = topMissing ? all.Skip(1).ToList() : all.Take(3).ToList();
                        var rr = await CharacterRowRecovery.RecoverAsync(refImage, ocr, seed, region, 1.0);
                        bool ok = rr.Recovered == 1 && rr.Stats.Count == 4 &&
                                  Math.Abs(rr.Block.Top - baseResult.SubstatBounds.Top) <= 1.5f &&
                                  Math.Abs(rr.Block.Bottom - baseResult.SubstatBounds.Bottom) <= 1.5f &&
                                  Math.Abs(Scoring.Compute(rr.Stats, weights).RoundedTotal - 44.2) < 0.001;
                        recoveryChecks++;
                        if (ok) passed++;
                        else
                        {
                            failed++;
                            failures.Add($"缺行恢复（{(topMissing ? "顶行" : "底行")}）：recovered={rr.Recovered}, count={rr.Stats.Count}, block={rr.Block}");
                        }
                        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} recovery-character-{(topMissing ? "top" : "bottom")}-missing · " +
                                          $"补回 {rr.Recovered} 行 · 词条 {rr.Stats.Count} · 块 {rr.Block.X:0},{rr.Block.Y:0} {rr.Block.Width:0}x{rr.Block.Height:0} · OCR {rr.OcrMs:0.0}ms");
                    }
                }
                else
                {
                    failed++;
                    failures.Add("缺行恢复：参考角色图基准识别失败，无法构造回归");
                }
            }
            catch (Exception ex)
            {
                failed++;
                failures.Add("缺行恢复回归异常：" + ex.Message);
            }
        }

        // v1.2.1 short-detail-panel regression using real OCR: shorten the cream
        // panel by 72 px (like a shorter set description) while keeping the same
        // substat rows. Before the fix the width-agnostic ROI cut row 4, losing
        // 生命值+4.7% and shrinking the card to 206×194. Now all 4 rows, the
        // 40.4 score (v1.2.4 defaults) and the 206×211 card must survive.
        int shortPanelChecks = 0;
        try
        {
            using var baseImage = AnalysisPipeline.LoadAsArgb(referencePath);
            var baseResult = await AnalysisPipeline.AnalyzeAsync(baseImage, ocr, weights);
            if (baseResult.Success && baseResult.Placement != null)
            {
                using var shortImage = new Bitmap(baseImage.Width, baseImage.Height, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(shortImage))
                {
                    g.DrawImage(baseImage, 0, 0);
                    int y0 = baseResult.Panel.Bottom - 72;
                    using var fill = new SolidBrush(Color.FromArgb(17, 24, 37));
                    g.FillRectangle(fill, baseResult.Panel.Left, y0, baseImage.Width - baseResult.Panel.Left, baseImage.Height - y0);
                }
                shortPanelChecks = 1;
                var rr = await AnalysisPipeline.AnalyzeAsync(shortImage, ocr, weights);
                bool ok = rr.Success && rr.Mode == ArtifactScreenMode.Inventory &&
                          rr.Panel.Height >= 820 && rr.Panel.Height <= 840 &&
                          rr.Score != null && rr.Score.Items.Count == 4 &&
                          Math.Abs(rr.Score.RoundedTotal - 40.4) < 0.001 &&
                          rr.Placement != null && rr.Placement.Card.Width == 206 && rr.Placement.Card.Height == 211;
                if (ok) passed++;
                else
                {
                    failed++;
                    failures.Add($"短面板回归：success={rr.Success}, panelH={rr.Panel.Height}, stats={rr.Score?.Items.Count}, " +
                                 $"score={rr.Score?.ScoreText}, card={(rr.Placement == null ? "null" : rr.Placement.Card.ToString())}");
                }
                Console.WriteLine($"{(ok ? "PASS" : "FAIL")} short-panel-829 · 短详情面板仍读全 4 条词条 · " +
                                  $"面板高 {rr.Panel.Height} · 得分 {rr.Score?.ScoreText} · 卡片 {(rr.Placement == null ? "null" : rr.Placement.Card.ToString())}");
            }
            else
            {
                failed++;
                failures.Add("短面板回归：参考图基准识别失败");
                shortPanelChecks = 1;
            }
        }
        catch (Exception ex)
        {
            failed++;
            failures.Add("短面板回归异常：" + ex.Message);
            shortPanelChecks = 1;
        }

        // v1.2.5 live-loop fast path: after a character-page frame the monitor
        // skips the full-screen cream panel scan and asks for the character
        // parser directly. The hint must still produce the exact same 4 rows,
        // score and card placement while making zero panel-detection calls.
        int fastPathChecks = 0;
        if (File.Exists(characterReferencePath))
        {
            try
            {
                using var fastImage = AnalysisPipeline.LoadAsArgb(characterReferencePath);
                var baseline = await AnalysisPipeline.AnalyzeAsync(fastImage, ocr, weights);
                var fast = await AnalysisPipeline.AnalyzeAsync(fastImage, ocr, weights, ArtifactScreenMode.Character);
                fastPathChecks = 1;
                bool ok = fast.Success && fast.Mode == ArtifactScreenMode.Character &&
                          fast.DetectMs == 0 && fast.OcrCalls == 1 &&
                          baseline.Success && fast.Score != null && fast.Placement != null &&
                          fast.Score.Items.Count == 4 &&
                          Math.Abs(fast.Score.RoundedTotal - baseline.Score!.RoundedTotal) < 0.0001 &&
                          fast.Placement.Card == baseline.Placement!.Card &&
                          Math.Abs(fast.SubstatBounds.X - baseline.SubstatBounds.X) < 0.01 &&
                          Math.Abs(fast.SubstatBounds.Y - baseline.SubstatBounds.Y) < 0.01 &&
                          Math.Abs(fast.SubstatBounds.Width - baseline.SubstatBounds.Width) < 0.01 &&
                          Math.Abs(fast.SubstatBounds.Height - baseline.SubstatBounds.Height) < 0.01;
                if (ok) passed++;
                else
                {
                    failed++;
                    failures.Add($"角色页快速路径：success={fast.Success}, detectMs={fast.DetectMs}, " +
                                 $"ocrCalls={fast.OcrCalls}, score={fast.Score?.ScoreText}, " +
                                 $"card={(fast.Placement == null ? "null" : fast.Placement.Card.ToString())}");
                }
                Console.WriteLine($"{(ok ? "PASS" : "FAIL")} fast-path-character · 跳过面板扫描仍读全 4 条 · " +
                                  $"detect {fast.DetectMs:0.0}ms · OCR 调用 {fast.OcrCalls} 次 · " +
                                  $"得分 {fast.Score?.ScoreText} · 卡片 {(fast.Placement == null ? "null" : fast.Placement.Card.ToString())}");
            }
            catch (Exception ex)
            {
                failed++;
                fastPathChecks = 1;
                failures.Add("角色页快速路径异常：" + ex.Message);
            }
        }

        Console.WriteLine();
        Console.WriteLine($"总计：{passed} 通过 / {failed} 失败（含单元测试、{cases.Count} 个分辨率来源、{recoveryChecks} 项缺行恢复、{shortPanelChecks} 项短面板回归与 {fastPathChecks} 项角色页快速路径）");
        if (failed > 0)
        {
            Console.WriteLine("失败明细：");
            foreach (string f in failures) Console.WriteLine("  - " + f);
            return 1;
        }
        return 0;
    }

    private static string Validate(AnalysisResult result, Expected expected, ArtifactScreenMode expectedMode)
    {
        if (!result.Success) return result.Error.Length > 0 ? result.Error : "分析失败";
        if (result.Mode != expectedMode)
            return $"界面模式不符：期望 {expectedMode}，实际 {result.Mode}";
        var texts = result.Score!.Items.Select(i => i.Reading).ToList();
        if (texts.Count != expected.Lines.Length)
            return $"词条数量不符：期望 {expected.Lines.Length}，实际 {texts.Count}";

        string[] actual = texts.Select(s =>
        {
            string val = StatCatalog.FormatValue(s.Key, s.Value);
            return s.Label + "+" + val;
        }).ToArray();
        for (int i = 0; i < expected.Lines.Length; i++)
        {
            string want = expected.Lines[i];
            // "元素充能效率+6.5%" vs "元素充能效率+6.5%" — exact, ignoring '+' normalization.
            if (!string.Equals(actual[i], want, StringComparison.Ordinal))
                return $"第 {i + 1} 条不符：期望 {want}，实际 {actual[i]}";
        }
        if (Math.Abs(result.Score!.RoundedTotal - expected.Total) > 0.0001)
            return $"得分不符：期望 {expected.Total:0.0}，实际 {result.Score.ScoreText}";

        var p = result.Placement!;
        float textRight = texts.Max(s => s.Bounds.Right);
        if (p.Card.Left <= textRight) return "评分卡压到了词条文字";
        if (expectedMode == ArtifactScreenMode.Inventory)
        {
            if (p.Card.Right > result.Panel.Right) return "评分卡超出面板右边界";
            if (p.Card.Top < result.Panel.Top) return "评分卡超出面板上边界";
            if (p.Card.Bottom > result.Panel.Bottom) return "评分卡超出面板下边界";
        }
        else
        {
            if (p.Card.Right > result.ImageWidth) return "角色界面评分卡超出屏幕右边界";
            if (p.Card.Bottom > result.ImageHeight || p.Card.Top < 0) return "角色界面评分卡超出屏幕上下边界";
            if (p.Card.Bottom > result.SubstatBounds.Bottom + result.ImageHeight * 0.06f + 2)
                return "角色界面评分卡与下方套装描述重叠";
            if (p.Window.Right > result.ImageWidth || p.Window.Bottom > result.ImageHeight)
                return "角色界面悬浮窗超出屏幕";
        }
        if (p.Window.X < 0 || p.Window.Y < 0) return "悬浮窗位置非法";
        return "";
    }
}
