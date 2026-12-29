using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ArtifactScore.Core;
using ArtifactScore.Native;
using ArtifactScore.UI;

namespace ArtifactScore;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        bool cliMode = args.Any(a => a is "--self-test" or "--analyze" or "--ocr-dump" or "--auto-state" or "--grab-screen" or "--help" or "-h" or "--version" or "--reset-settings" or "--ui-shot" or "--game-probe");
        if (cliMode) EnableCliOutput();
        try
        {
            if (args.Any(a => a is "--help" or "-h"))
            {
                ShowHelp();
                return 0;
            }
            if (args.Any(a => a == "--version"))
            {
                Console.WriteLine($"{AppPaths.DisplayName} {AppPaths.Version}");
                return 0;
            }
            if (args.Any(a => a == "--reset-settings"))
            {
                var store = new SettingsStore();
                store.ResetToDefaults();
                Console.WriteLine("计分权重与数字颜色已恢复默认：暴击率 2.0、暴击伤害 1.0、充能 0.25、攻击% 0.5、元素精通 0.25、攻击(数值) 0.05（其余 0）；区间 0/35/40/45 银白/金/橙金/炽红；自动锁定/收藏保持关闭。");
                return 0;
            }
            if (args.Any(a => a == "--game-probe"))
            {
                InitWinForms();
                try
                {
                    var all = Process.GetProcesses();
                    var hits = all.Where(p => p.ProcessName.Contains("Yuan", StringComparison.OrdinalIgnoreCase) ||
                                              p.ProcessName.Contains("Genshin", StringComparison.OrdinalIgnoreCase)).ToList();
                    Console.WriteLine($"processes={all.Length} matching={string.Join(",", hits.Select(p => p.ProcessName + ":" + p.Id))}");
                    foreach (var p in all) p.Dispose();
                }
                catch (Exception ex)
                {
                    Console.WriteLine("process-enum-error=" + ex.GetType().Name + ": " + ex.Message);
                }
                var g = GameLocator.FindGameWindow();
                if (g == null)
                {
                    Console.WriteLine("game=null");
                }
                else
                {
                    Console.WriteLine($"game=found pid={g.ProcessId} hwnd=0x{g.Hwnd.ToInt64():X} title={g.Title} minimized={g.IsMinimized} elevated={g.IsElevated} window={g.WindowRect} monitor={g.MonitorRect}");
                    var probe = GameLocator.ProbeGame();
                    Console.WriteLine($"probe state={probe.State} headline={probe.Headline} target={(probe.Target != null)}");
                }
                return 0;
            }
            if (args.Any(a => a == "--self-test"))
            {
                string root = GetArg(args, "--root") ?? FindProjectRoot();
                string? preview = GetArg(args, "--preview-out");
                string? characterPreview = GetArg(args, "--character-preview-out");
                bool verbose = args.Any(a => a == "--verbose");
                return SelfTest.RunAsync(root, preview, characterPreview, verbose).GetAwaiter().GetResult();
            }
            if (args.Any(a => a == "--analyze"))
            {
                return RunAnalyze(args).GetAwaiter().GetResult();
            }
            if (args.Any(a => a == "--ocr-dump"))
            {
                return RunOcrDump(args).GetAwaiter().GetResult();
            }
            if (args.Any(a => a == "--auto-state"))
            {
                return RunAutoState(args).GetAwaiter().GetResult();
            }
            if (args.Any(a => a == "--grab-screen"))
            {
                return RunGrabScreen(args);
            }
            if (args.Any(a => a == "--demo"))
            {
                return RunDemo(args);
            }
            if (args.Any(a => a == "--ui-shot"))
            {
                return RunUiShot(args);
            }

            return RunMainUi(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 99;
        }
    }

    private static int RunDemo(string[] args)
    {
        InitWinForms();

        bool cycleRequested = args.Any(a => a == "--cycle");
        string? imagePath = GetArg(args, "--image");
        var imagePaths = new List<string>();
        if (!string.IsNullOrWhiteSpace(imagePath))
        {
            imagePaths.Add(imagePath);
        }
        else
        {
            string root = FindProjectRoot();
            string full = Path.Combine(root, "samples", "reference-full.png");
            string character = Path.Combine(root, "samples", "reference-character.png");
            if (!File.Exists(full))
            {
                string exeCandidate = Path.Combine(AppPaths.ExeDir, "samples", "reference-full.png");
                if (File.Exists(exeCandidate)) full = exeCandidate;
            }
            if (!File.Exists(character))
            {
                string exeCandidate = Path.Combine(AppPaths.ExeDir, "samples", "reference-character.png");
                if (File.Exists(exeCandidate)) character = exeCandidate;
            }
            if (cycleRequested && File.Exists(character))
            {
                if (File.Exists(full)) imagePaths.Add(full);
                imagePaths.Add(character);
            }
            else if (File.Exists(full))
            {
                imagePaths.Add(full);
            }
            else if (File.Exists(character))
            {
                imagePaths.Add(character);
            }
        }
        if (imagePaths.Count == 0)
        {
            Console.Error.WriteLine("找不到演示图片，请用 --image 指定。");
            return 2;
        }
        foreach (string path in imagePaths)
        {
            if (!File.Exists(path))
            {
                Console.Error.WriteLine("找不到演示图片：" + path);
                return 2;
            }
        }

        bool native = args.Any(a => a == "--native");
        bool stretch = args.Any(a => a == "--stretch");
        int exitAfter = 0;
        string? exitAfterText = GetArg(args, "--exit-after");
        if (exitAfterText != null && (!int.TryParse(exitAfterText, out exitAfter) || exitAfter < 0))
        {
            Console.Error.WriteLine("--exit-after 需要毫秒数，例如 10000");
            return 2;
        }
        string? capture = GetArg(args, "--capture");
        bool verbose = args.Any(a => a == "--verbose");
        var store = new SettingsStore();
        int cycleMs = cycleRequested && imagePaths.Count > 1 ? 5000 : 0;
        AppLog.Info($"[demo] start images={string.Join(" | ", imagePaths.Select(p => Path.GetFullPath(p)))} native={native} stretch={stretch} exitAfter={exitAfter} capture={capture} cycleMs={cycleMs}");

        using var form = new DemoForm(imagePaths, native, stretch, exitAfter, capture, cycleMs, () => store.Current, verbose);
        Application.Run(form);
        return 0;
    }

    private static int RunMainUi(string[] args)
    {
        InitWinForms();
        AppLog.Initialize();

        bool createdNew;
        var mutex = new Mutex(true, AppPaths.InstanceMutexName, out createdNew);
        bool ownsMutex = createdNew;
        if (!createdNew)
        {
            // An elevated restart starts while the old instance is still shutting
            // down and releasing this mutex; give that hand-off a short grace period.
            if (args.Any(a => a == "--elevated"))
            {
                try
                {
                    ownsMutex = mutex.WaitOne(5000);
                }
                catch (AbandonedMutexException)
                {
                    ownsMutex = true;
                }
            }
            if (!ownsMutex)
            {
                mutex.Dispose();
                if (TryActivateExistingInstance())
                {
                    AppLog.Info("检测到已有实例，已请求其显示主窗口");
                    return 0;
                }
                MessageBox.Show("评分助手已经在运行。\n\n按 Ctrl+Alt+O 或点击系统托盘中的图标可重新打开控制面板。",
                    AppPaths.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
        }

        try
        {
            var store = new SettingsStore();
            using var form = new MainForm(store);
            Application.Run(form);
            return 0;
        }
        catch (Exception ex)
        {
            AppLog.Error("主界面异常退出", ex);
            MessageBox.Show("评分助手发生错误：" + ex.Message + "\n\n日志：" + AppPaths.LogPath,
                AppPaths.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        finally
        {
            try { if (ownsMutex) mutex.ReleaseMutex(); } catch { }
            mutex.Dispose();
        }
    }

    private static bool TryActivateExistingInstance()
    {
        // A normal second launch should simply bring the existing control
        // panel back (including from the tray), never leave the user staring
        // at an "already running" box with no window.
        for (int attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                using var activate = EventWaitHandle.OpenExisting(AppPaths.ActivateEventName);
                activate.Set();
                return true;
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                Thread.Sleep(180);
            }
            catch (UnauthorizedAccessException)
            {
                // Existing instance runs at a higher integrity level; fall back
                // to the explanatory dialog so the user can use tray/hotkey.
                return false;
            }
            catch
            {
                return false;
            }
        }
        return false;
    }

    private static int RunGrabScreen(string[] args)
    {
        InitWinForms();
        string? path = GetArg(args, "--grab-screen");
        if (string.IsNullOrWhiteSpace(path))
        {
            Console.Error.WriteLine("用法：--grab-screen <输出.png>");
            return 2;
        }
        var game = GameLocator.FindGameWindow();
        Rectangle rect = game?.MonitorRect ?? (Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080));
        using var shot = ScreenCapture.Capture(rect);
        ScreenCapture.MakeOpaque(shot);
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        shot.Save(full, ImageFormat.Png);
        Console.WriteLine($"已保存屏幕截图：{full} ({shot.Width}x{shot.Height}) · 不含助手悬浮层");
        return 0;
    }

    private static int RunUiShot(string[] args)
    {
        InitWinForms();
        string outDir = Path.GetFullPath(GetArg(args, "--ui-shot") ?? Path.Combine("docs"));
        Directory.CreateDirectory(outDir);
        string tempDir = Path.Combine(outDir, ".ui-shot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new SettingsStore(Path.Combine(tempDir, "settings.json"));
            store.ResetToDefaults();
            using (var form = new MainForm(store, previewMode: true))
            {
                form.Show();
                PumpMessages(900);
                CaptureWindow(form, Path.Combine(outDir, "screenshot-main.png"));
                form.Close();
                PumpMessages(150);
            }
            using (var dialog = new SettingsForm(store, SampleArtifact.ReferenceStats()))
            {
                dialog.Show();
                PumpMessages(900);
                CaptureWindow(dialog, Path.Combine(outDir, "screenshot-settings.png"));
                dialog.Close();
                PumpMessages(150);
            }
            using (var dialog = new ScoreColorForm(store, SampleArtifact.ReferenceStats()))
            {
                dialog.Show();
                PumpMessages(900);
                CaptureWindow(dialog, Path.Combine(outDir, "screenshot-colors.png"));
                dialog.Close();
                PumpMessages(150);
            }
            using (var dialog = new AutoActionForm(store))
            {
                dialog.Show();
                PumpMessages(900);
                CaptureWindow(dialog, Path.Combine(outDir, "screenshot-auto.png"));
                dialog.Close();
                PumpMessages(150);
            }

            // Second pass: every weight is non-zero, showing how all substat types
            // contribute. This store is temporary and never touches user settings.
            var custom = AppSettings.CreateDefault();
            custom.Weights["CritRate"] = 3.0;
            custom.Weights["CritDamage"] = 1.0;
            custom.Weights["EnergyRecharge"] = 0.5;
            custom.Weights["AtkPercent"] = 0.8;
            custom.Weights["HpPercent"] = 1.0;
            custom.Weights["DefPercent"] = 0.2;
            custom.Weights["ElementalMastery"] = 0.1;
            custom.Weights["AtkFlat"] = 0.1;
            custom.Weights["HpFlat"] = 0.02;
            custom.Weights["DefFlat"] = 0.05;
            custom.AutoLockEnabled = true;
            custom.AutoFavoriteEnabled = true;
            custom.AutoLockThreshold = 30.0;
            custom.AutoFavoriteThreshold = 35.0;
            store.Save(custom);
            using (var form = new MainForm(store, previewMode: true))
            {
                form.Show();
                PumpMessages(900);
                CaptureWindow(form, Path.Combine(outDir, "screenshot-main-custom.png"));
                form.Close();
                PumpMessages(150);
            }
            using (var dialog = new SettingsForm(store, SampleArtifact.ReferenceStats()))
            {
                dialog.Show();
                PumpMessages(900);
                CaptureWindow(dialog, Path.Combine(outDir, "screenshot-settings-custom.png"));
                dialog.Close();
                PumpMessages(150);
            }
            using (var dialog = new ScoreColorForm(store, SampleArtifact.ReferenceStats()))
            {
                dialog.Show();
                PumpMessages(900);
                CaptureWindow(dialog, Path.Combine(outDir, "screenshot-colors-custom.png"));
                dialog.Close();
                PumpMessages(150);
            }
            using (var dialog = new AutoActionForm(store))
            {
                dialog.Show();
                PumpMessages(900);
                CaptureWindow(dialog, Path.Combine(outDir, "screenshot-auto-custom.png"));
                dialog.Close();
                PumpMessages(150);
            }
            Console.WriteLine("UI 截图已保存到：" + outDir);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("生成 UI 截图失败：" + ex);
            return 1;
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    private static void InitWinForms()
    {
        try { Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); }
        catch (Exception ex) { AppLog.Error("SetHighDpiMode 失败", ex); }
        try { Application.EnableVisualStyles(); }
        catch (Exception ex)
        {
            // WinForms writes a temporary activation-context manifest here.
            // Locked-down machines can deny %TEMP%; the custom-drawn UI does not
            // depend on visual styles, so carry on.
            AppLog.Error("EnableVisualStyles 不可用，使用自绘界面继续运行", ex);
        }
        try { Application.SetCompatibleTextRenderingDefault(false); } catch { }
    }

    private static void PumpMessages(int milliseconds)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < milliseconds)
        {
            Application.DoEvents();
            Thread.Sleep(20);
        }
    }

    private static void CaptureWindow(Form form, string path)
    {
        form.Activate();
        NativeMethods.SetForegroundWindow(form.Handle);
        PumpMessages(200);
        if (!NativeMethods.GetWindowRect(form.Handle, out var rect))
            throw new InvalidOperationException("无法获取窗口矩形");
        var bounds = new Rectangle(rect.Left, rect.Top, rect.Width, rect.Height);
        using var shot = ScreenCapture.Capture(bounds, includeLayeredWindows: true);
        ScreenCapture.MakeOpaque(shot);
        shot.Save(path, ImageFormat.Png);
        Console.WriteLine("  " + path);
    }

    /// <summary>
    /// Developer diagnostic: dump raw OCR lines (with bounds and parser status)
    /// for a detail-panel image. Optional --roi x,y,w,h overrides the ROI.
    /// </summary>
    private static async Task<int> RunOcrDump(string[] args)
    {
        string? imagePath = GetArg(args, "--ocr-dump");
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
        {
            Console.Error.WriteLine("找不到截图：" + imagePath);
            return 2;
        }
        using var image = AnalysisPipeline.LoadAsArgb(imagePath);
        using var ocr = SubstatOcr.TryCreate(out string ocrError);
        if (ocr == null)
        {
            Console.Error.WriteLine(ocrError);
            return 2;
        }
        Console.WriteLine($"image: {image.Width}x{image.Height}");
        Rectangle? panel = PanelDetector.Detect(image);
        Console.WriteLine(panel.HasValue
            ? $"panel: {panel.Value.X},{panel.Value.Y} {panel.Value.Width}x{panel.Value.Height}"
            : "panel: null");
        Rectangle roi;
        string? roiArg = GetArg(args, "--roi");
        if (!string.IsNullOrWhiteSpace(roiArg))
        {
            var parts = roiArg.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length != 4 || !int.TryParse(parts[0], out int rx) || !int.TryParse(parts[1], out int ry) ||
                !int.TryParse(parts[2], out int rw) || !int.TryParse(parts[3], out int rh))
            {
                Console.Error.WriteLine("--roi 需要 x,y,w,h");
                return 2;
            }
            roi = new Rectangle(rx, ry, rw, rh);
            Console.WriteLine($"roi (override): {roi.X},{roi.Y} {roi.Width}x{roi.Height}");
        }
        else if (panel.HasValue)
        {
            roi = ArtifactGeometry.SubstatRoi(panel.Value);
            Console.WriteLine($"roi: {roi.X},{roi.Y} {roi.Width}x{roi.Height}");
        }
        else
        {
            Console.Error.WriteLine("no panel; pass --roi x,y,w,h");
            return 1;
        }

        var scales = new List<double>();
        string? scaleArg = GetArg(args, "--scale");
        if (!string.IsNullOrWhiteSpace(scaleArg) && double.TryParse(scaleArg, NumberStyles.Float, CultureInfo.InvariantCulture, out double single))
            scales.Add(single);
        else
            scales.AddRange(new[] { ArtifactGeometry.OcrUpscale, ArtifactGeometry.OcrFallbackUpscale });

        foreach (double scale in scales)
        {
            OcrReadResult read = await ocr.ReadRegionAsync(image, roi, scale, whiteTextMask: false);
            Console.WriteLine($"--- {scale:0.0}x input {read.InputWidth}x{read.InputHeight} · OCR {read.OcrMs:0} ms · lines {read.Lines.Count}");
            foreach (var line in read.Lines.OrderBy(l => l.Bounds.Top).ThenBy(l => l.Bounds.Left))
            {
                var p = SubstatTextParser.ParseLine(line.Text);
                string tag = p.Label == null
                    ? "non-stat"
                    : $"label={p.Label} value={p.Value?.ToString() ?? "null"} pct={p.HasPercent} fuzzy={p.LabelIsFuzzy}";
                Console.WriteLine($"  [{line.Bounds.X:0.0},{line.Bounds.Y:0.0} {line.Bounds.Width:0.0}x{line.Bounds.Height:0.0}] {line.Text}  -> {tag}");
            }
            var strict = SubstatFrameParser.Parse(read.Lines);
            Console.WriteLine($"  strict: valid={strict.Valid} error={strict.Error} stats={strict.Stats.Count}");
            var lenient = SubstatFrameParser.ParseAllowTrailingProse(read.Lines);
            Console.WriteLine($"  lenient: valid={lenient.Valid} error={lenient.Error} stats={lenient.Stats.Count}");
        }
        return 0;
    }

    /// <summary>
    /// Developer diagnostic for the optional auto lock/favorite detector:
    /// analyzes a frame, locates the two in-game icon buttons and prints their
    /// current active/inactive state (no input is sent).
    /// </summary>
    private static async Task<int> RunAutoState(string[] args)
    {
        string? imagePath = GetArg(args, "--auto-state");
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
        {
            Console.Error.WriteLine("找不到截图：" + imagePath);
            return 2;
        }
        using var image = AnalysisPipeline.LoadAsArgb(imagePath);
        using var ocr = SubstatOcr.TryCreate(out string ocrError);
        if (ocr == null)
        {
            Console.Error.WriteLine(ocrError);
            return 2;
        }
        var settings = new SettingsStore().Current;
        var result = await AnalysisPipeline.AnalyzeAsync(image, ocr, settings.WeightMap);
        Console.WriteLine($"image: {image.Width}x{image.Height} success={result.Success} mode={result.Mode} score={result.Score?.ScoreText ?? "-"}");
        if (!result.Success || result.Score == null)
        {
            Console.Error.WriteLine("识别失败：" + result.Error);
            return 1;
        }
        var stats = result.Score.Items.Select(i => i.Reading).ToList();
        AutoActionVisualState? state = AutoActionDetector.Detect(image, result.Mode, result.Panel, result.SubstatBounds, stats);
        if (state == null)
        {
            Console.Error.WriteLine("未找到锁定/收藏按钮（图标区域超出画面或面板几何异常）");
            return 1;
        }
        Console.WriteLine($"lock: click={state.LockClick} sample={state.LockSample} dark={state.LockDarkFraction:0.00} → {(state.Locked ? "已锁定" : "未锁定")}");
        Console.WriteLine($"fav : click={state.FavoriteClick} sample={state.FavoriteSample} dark={state.FavoriteDarkFraction:0.00} → {(state.Favorited ? "已收藏" : "未收藏")}");
        var decision = AutoActionPolicy.Decide(settings, result.Score.RoundedTotal, state.Locked, state.Favorited);
        Console.WriteLine($"settings: auto={settings.AutoActionEnabled} lock={settings.AutoLockEnabled}@{settings.AutoLockThreshold:0.0} fav={settings.AutoFavoriteEnabled}@{settings.AutoFavoriteThreshold:0.0} → wouldClickLock={decision.ClickLock} wouldClickFav={decision.ClickFavorite}");
        return 0;
    }

    private static async Task<int> RunAnalyze(string[] args)
    {
        string? imagePath = GetArg(args, "--analyze");
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            Console.Error.WriteLine("用法：--analyze <截图路径> [--preview <输出.png>] [--json]");
            return 2;
        }
        if (!File.Exists(imagePath))
        {
            Console.Error.WriteLine("找不到截图：" + imagePath);
            return 2;
        }

        string? ocrError;
        using var ocr = SubstatOcr.TryCreate(out ocrError);
        if (ocr == null)
        {
            Console.Error.WriteLine(ocrError);
            return 2;
        }

        using var image = AnalysisPipeline.LoadAsArgb(imagePath);
        var savedSettings = new SettingsStore().Current;
        var result = await AnalysisPipeline.AnalyzeAsync(image, ocr, savedSettings.WeightMap);
        var stats = result.Score?.Items.Select(i => i.Reading).ToList()
                    ?? result.Parsed?.Stats.ToList()
                    ?? new List<SubstatReading>();
        var visual = result.Success
            ? OverlayVisual.FromScore(result.Score!, savedSettings.ShowBreakdown,
                OverlayVisual.MaxRowsForWidth(result.Placement!.Card.Width),
                ScoreColorPalette.ResolveColor(result.Score!.RoundedTotal, savedSettings))
            : null;
        Color scoreColor = result.Success
            ? ScoreColorPalette.ResolveColor(result.Score!.RoundedTotal, savedSettings)
            : ScoreColorPalette.DefaultGold;
        int scoreColorTier = result.Success && savedSettings.ColorScoreByRange
            ? ScoreColorPalette.FindTierIndex(result.Score!.RoundedTotal,
                ScoreColorPalette.NormalizeTiers(savedSettings.ScoreColorTiers)) + 1
            : 0;

        string? previewPath = GetArg(args, "--preview");
        if (previewPath != null && result.Success)
        {
            using var preview = AnalysisPipeline.CompositePreview(image, result, visual!);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(previewPath))!);
            preview.Save(previewPath, ImageFormat.Png);
        }

        if (args.Any(a => a == "--json"))
        {
            var payload = new
            {
                success = result.Success,
                error = result.Error,
                scoreColor = ScoreColorPalette.ToHex(scoreColor),
                scoreColorTier,
                image = imagePath,
                width = image.Width,
                height = image.Height,
                panel = Rect(result.Panel),
                substatRoi = Rect(result.SubstatRoi),
                substatBlock = new
                {
                    x = Math.Round(result.SubstatBounds.X, 1),
                    y = Math.Round(result.SubstatBounds.Y, 1),
                    width = Math.Round(result.SubstatBounds.Width, 1),
                    height = Math.Round(result.SubstatBounds.Height, 1),
                },
                mode = result.Mode.ToString(),
                artifactSlot = result.ArtifactSlot,
                card = result.Placement == null ? null : Rect(result.Placement.Card),
                overlayWindow = result.Placement == null ? null : Rect(result.Placement.Window),
                detectMs = Math.Round(result.DetectMs, 2),
                ocrMs = Math.Round(result.OcrMs, 2),
                prepMs = Math.Round(result.PrepMs, 2),
                ocrCalls = result.OcrCalls,
                totalMs = Math.Round(result.TotalMs, 2),
                ocrInput = result.OcrInput,
                score = result.Score?.ScoreText,
                stats = stats.Select(s => new
                {
                    key = s.Key.ToString(),
                    label = s.Label,
                    value = s.Value,
                    percent = StatCatalog.Get(s.Key).IsPercent,
                    text = s.Label + "+" + s.DisplayValue,
                    bounds = new[] { Math.Round(s.Bounds.X, 1), Math.Round(s.Bounds.Y, 1), Math.Round(s.Bounds.Width, 1), Math.Round(s.Bounds.Height, 1) },
                }),
            };
            Console.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        }
        else
        {
            if (!result.Success)
            {
                Console.Error.WriteLine("识别失败：" + result.Error);
                return 1;
            }
            Console.WriteLine($"图片：{image.Width}x{image.Height}");
            Console.WriteLine($"模式：{(result.Mode == ArtifactScreenMode.Character ? "角色圣遗物界面" : "圣遗物详情页")}");
            Console.WriteLine($"区域：{result.Panel.X},{result.Panel.Y} {result.Panel.Width}x{result.Panel.Height}");
            Console.WriteLine($"卡片：{result.Placement!.Card}");
            Console.WriteLine("词条：");
            foreach (var s in stats) Console.WriteLine($"  {s.Label} +{s.DisplayValue}");
            Console.WriteLine($"评分：{result.Score!.ScoreText}");
            Console.WriteLine($"耗时：检测 {result.DetectMs:0.0} ms / OCR {result.OcrMs:0.0} ms / 总计 {result.TotalMs:0.0} ms");
            if (previewPath != null) Console.WriteLine("预览：" + previewPath);
        }
        return result.Success ? 0 : 1;
    }

    private static object Rect(Rectangle r) => new { x = r.X, y = r.Y, width = r.Width, height = r.Height };

    private static string? GetArg(string[] args, string name)
    {
        int index = Array.IndexOf(args, name);
        if (index >= 0 && index + 1 < args.Length) return args[index + 1];
        return null;
    }

    private static string FindProjectRoot()
    {
        string? dir = Environment.CurrentDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "samples", "reference-full.png"))) return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }
        return Environment.CurrentDirectory;
    }

    private static void EnableCliOutput()
    {
        try
        {
            if (!Console.IsOutputRedirected)
            {
                NativeMethods.AttachConsole(NativeMethods.ATTACH_PARENT_PROCESS);
                try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }
            }
            var stdout = Console.OpenStandardOutput();
            Console.SetOut(new StreamWriter(stdout, new UTF8Encoding(false)) { AutoFlush = true });
            var stderr = Console.OpenStandardError();
            Console.SetError(new StreamWriter(stderr, new UTF8Encoding(false)) { AutoFlush = true });
        }
        catch
        {
            // Best effort only: --self-test also works when stdout is redirected.
        }
    }

    private static void ShowHelp()
    {
        Console.WriteLine($"{AppPaths.DisplayName} {AppPaths.Version}");
        Console.WriteLine();
        Console.WriteLine("用法：");
        Console.WriteLine("  GenshinArtifactScore.exe                 启动评分助手（推荐以管理员身份运行）");
        Console.WriteLine("  GenshinArtifactScore.exe --demo          在无边框全屏窗口中演示实时评分");
        Console.WriteLine("      [--cycle] [--image <图片>] [--native] [--stretch] [--capture <输出.png>] [--exit-after <毫秒>]");
        Console.WriteLine("  GenshinArtifactScore.exe --analyze <截图.png> [--preview <输出.png>] [--json]");
        Console.WriteLine("  GenshinArtifactScore.exe --grab-screen <输出.png> 保存当前屏幕（不含助手自己的悬浮层，排查用）");
        Console.WriteLine("  GenshinArtifactScore.exe --ocr-dump <截图.png> [--roi x,y,w,h] 输出 OCR 每行原文/坐标/解析状态（排查用）");
        Console.WriteLine("  GenshinArtifactScore.exe --auto-state <截图.png> 输出锁定/收藏按钮位置与当前激活状态（不点击，排查用）");
        Console.WriteLine("  GenshinArtifactScore.exe --self-test [--verbose] [--preview-out <输出.png>] [--character-preview-out <输出.png>]");
        Console.WriteLine("  GenshinArtifactScore.exe --reset-settings 恢复默认计分权重");
        Console.WriteLine("  GenshinArtifactScore.exe --ui-shot <目录> 生成界面预览截图（开发/文档用）");
        Console.WriteLine("  GenshinArtifactScore.exe --game-probe 输出原神窗口探测结果（排查用）");
        Console.WriteLine("  GenshinArtifactScore.exe --version");
        Console.WriteLine();
        Console.WriteLine("默认计分：暴击率 × 2.0 / 1% + 暴击伤害 × 1.0 / 1%（0.1% 分别计 0.2 / 0.1 分）。");
        Console.WriteLine("所有词条权重可在控制面板的「计分规则」中调整；设置保存在 %LOCALAPPDATA%\\GenshinArtifactScore\\settings.json。");
    }
}
