using System.Diagnostics;
using System.Drawing;
using System.Text;

namespace ArtifactScore.Core;

/// <summary>
/// Background capture → detect panel → OCR → parse → score loop.
/// It emits status and overlay models; the UI thread owns all drawing.
/// </summary>
public sealed class MonitorService : IDisposable
{
    private readonly Func<TargetProbe> _targetProbe;
    private readonly Func<AppSettings> _settingsProvider;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private CancellationTokenSource? _cts;
    private Task? _task;
    private volatile bool _paused;
    private volatile bool _overlayAllowed = true;
    private bool _disposed;

    private readonly OverlayStabilizer _stabilizer = new();
    private readonly AutoActionService _autoAction;
    private bool _overlayEmitted;
    private int _panelMisses;
    private int _readFailures;
    private string _lastLoggedState = "";
    private ArtifactScreenMode? _lastMode;
    private int _consecutiveFailures;

    // v1.2.5: the character-page frame now costs ~30 ms on a 2560x1600
    // display (was ~85 ms), so the old 230 ms cadence was most of the delay
    // between an artifact appearing and the score card updating. 120 ms keeps
    // the CPU cost of the fast path below the old build while the 2-frame
    // stabilizer settles in ~0.24 s. Inventory frames still pay the full-screen
    // panel scan (~80-125 ms), so they keep a calmer 180 ms cadence. Three
    // consecutive failures (open world / loading screen / non-game desktop)
    // back off to 230 ms so the helper does not burn CPU while not looking at
    // artifacts; any successful frame restores the fast cadence immediately.
    // The loop never starts a new capture until the current one finishes
    // (+30 ms), so slow 720p / ultrawide fallbacks do not pile up.
    private const int FastLoopIntervalMs = 120;
    private const int InventoryLoopIntervalMs = 180;
    private const int SlowLoopIntervalMs = 230;
    private const int FailureBackoffThreshold = 3;

    public MonitorService(Func<TargetProbe> targetProbe, Func<AppSettings> settingsProvider)
    {
        _targetProbe = targetProbe;
        _settingsProvider = settingsProvider;
        _autoAction = new AutoActionService(targetProbe, settingsProvider);
    }

    public event Action<ScanStatus>? StatusChanged;
    public event Action<OverlayModel?>? OverlayChanged;

    public bool IsPaused => _paused;
    public bool IsOverlayAllowed => _overlayAllowed;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_task != null) return;
        _cts = new CancellationTokenSource();
        _task = Task.Run(() => RunAsync(_cts.Token));
    }

    public void SetPaused(bool paused)
    {
        if (_disposed || _paused == paused) return;
        _paused = paused;
        Wake();
    }

    public void SetOverlayAllowed(bool allowed)
    {
        if (_disposed || _overlayAllowed == allowed) return;
        _overlayAllowed = allowed;
        Wake();
    }

    /// <summary>
    /// Forget the last emitted overlay state, so the next successful frame is
    /// emitted even if its content is identical. Used after the UI hides the
    /// badge manually (pause / hide hotkey) and wants it back immediately.
    /// </summary>
    public void ResetOverlayEmission()
    {
        _overlayEmitted = false;
        _stabilizer.Reset();
        Wake();
    }

    public void Wake()
    {
        if (_disposed) return;
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        SubstatOcr? ocr = null;
        string ocrError = "";
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (_paused)
                    {
                        HideOverlay();
                        _panelMisses = 0;
                        _readFailures = 0;
                        _lastMode = null;
                        _consecutiveFailures = 0;
                        PublishStatus(ScanState.Paused, "已暂停监控", "点击「继续监控」或按 Ctrl+Alt+P 恢复。");
                        await DelayAsync(350, ct);
                        continue;
                    }

                    if (ocr == null)
                    {
                        ocr = SubstatOcr.TryCreate(out ocrError);
                        if (ocr == null)
                        {
                            HideOverlay();
                            PublishStatus(ScanState.OcrMissing, "缺少简体中文 OCR 语言包",
                                "请在 Windows「设置 → 时间和语言 → 语言和区域 → 中文(简体) → 语言选项」中安装 OCR 后重启。");
                            await DelayAsync(2000, ct);
                            continue;
                        }
                        AppLog.Info("Windows OCR 就绪：" + ocr.LanguageTag);
                    }

                    TargetProbe probe = _targetProbe();
                    if (probe.Target == null)
                    {
                        _panelMisses = 0;
                        _readFailures = 0;
                        _lastMode = null;
                        _consecutiveFailures = 0;
                        HideOverlay();
                        PublishStatus(probe.State, probe.Headline, probe.Detail);
                        await DelayAsync(300, ct);
                        continue;
                    }

                    ScanTarget target = probe.Target;
                    AppSettings settings = _settingsProvider();
                    var weights = settings.WeightMap;
                    var frameSw = Stopwatch.StartNew();

                    Bitmap screen;
                    try
                    {
                        screen = ScreenCapture.Capture(target.MonitorRect);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error("屏幕捕获失败", ex);
                        HideOverlay();
                        _lastMode = null;
                        _consecutiveFailures = 0;
                        PublishStatus(ScanState.Error, "无法抓取屏幕画面", "请将原神显示模式设为「无边框」，并关闭 HDR / 画面滤镜。");
                        await DelayAsync(500, ct);
                        continue;
                    }

                    using (screen)
                    {
                        if (ScreenCapture.IsMostlyBlack(screen))
                        {
                            _panelMisses = 0;
                            _readFailures = 0;
                            _lastMode = null;
                            _consecutiveFailures = 0;
                            HideOverlay();
                            PublishStatus(ScanState.Error, "无法读取游戏画面",
                                "请将原神显示模式设为「无边框」（独占全屏无法叠加），并关闭 HDR。",
                                demo: target.IsDemo);
                            await DelayAsync(500, ct);
                            continue;
                        }

                        AnalysisResult analysis;
                        try
                        {
                            // After a character-page frame, skip the full-screen
                            // panel scan and try the character fast path first.
                            // A failure clears the hint so the next frame runs
                            // the full panel + character pipeline (inventory
                            // transition, transition animation, etc.).
                            var preferredMode = _lastMode == ArtifactScreenMode.Character
                                ? ArtifactScreenMode.Character
                                : (ArtifactScreenMode?)null;
                            analysis = await AnalysisPipeline.AnalyzeAsync(screen, ocr, weights, preferredMode, ct);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            AppLog.Error("识别流程异常", ex);
                            _readFailures++;
                            _consecutiveFailures++;
                            if (_readFailures >= 2) HideOverlay();
                            PublishStatus(ScanState.Error, "识别暂时不可用，正在重试", ex.Message, demo: target.IsDemo);
                            await DelayAsync(450, ct);
                            continue;
                        }
                        frameSw.Stop();

                        if (!analysis.Success)
                        {
                            await HandleAnalysisFailureAsync(analysis, target, frameSw.Elapsed.TotalMilliseconds, ct);
                            continue;
                        }

                        _panelMisses = 0;
                        _readFailures = 0;
                        _lastMode = analysis.Mode;
                        _consecutiveFailures = 0;
                        var score = analysis.Score!;
                        var placement = analysis.Placement!;
                        var stats = analysis.Parsed?.Stats ?? score.Items.Select(i => i.Reading).ToList();
                        var frameMs = frameSw.Elapsed.TotalMilliseconds;

                        var model = new OverlayModel
                        {
                            Stats = stats,
                            Score = score,
                            Placement = placement,
                            PanelRect = analysis.Panel,
                            SubstatRoi = analysis.SubstatRoi,
                            SubstatBounds = analysis.SubstatBounds,
                            ArtifactSlot = analysis.ArtifactSlot,
                            DetectMs = analysis.DetectMs,
                            OcrMs = analysis.OcrMs,
                            FrameMs = frameMs,
                            Demo = target.IsDemo,
                            Mode = analysis.Mode,
                        };

                        if (_paused || !_overlayAllowed)
                        {
                            HideOverlay();
                        }
                        else
                        {
                            // Keep the stabilizer's last confirmed state when a
                            // short run of misses hides the overlay. The next
                            // same-content frame can then re-show immediately,
                            // and a different-slot full reading updates on its
                            // first frame instead of re-paying InitialFrames.
                            if (_stabilizer.Observe(model, settings, out OverlayModel? stable,
                                    reemitUnchanged: !_overlayEmitted))
                            {
                                _overlayEmitted = true;
                                SafeOverlay(stable);
                                AppLog.Info($"悬浮层更新: mode={stable!.Mode} slot={stable.ArtifactSlot} score={stable.Score.ScoreText} " +
                                            $"region={stable.SubstatBounds} card={stable.Placement.Card} " +
                                            $"window={stable.Placement.Window} stats={stable.Stats.Count} " +
                                            $"({string.Join("|", stable.Stats.Select(s => s.Label + s.Value + (s.HasPercent ? "%" : "")))})");
                                // Optional auto lock/favorite: Enqueue only records a request and
                                // signals a separate worker; it never waits for OCR/capture/click,
                                // so the score detection loop is unaffected.
                                _autoAction.Enqueue(stable, target, settings);
                            }
                        }

                        if (Environment.GetEnvironmentVariable("GAS_TRACE") == "1")
                        {
                            AppLog.Info($"[trace] mode={analysis.Mode} slot={analysis.ArtifactSlot} score={score.ScoreText} region={analysis.SubstatBounds} " +
                                        $"card={placement.Card} window={placement.Window} stats={stats.Count} " +
                                        $"({string.Join("|", stats.Select(s => s.Label + s.Value + (s.HasPercent ? "%" : "")))}) " +
                                        $"detectMs={analysis.DetectMs:0} prepMs={analysis.PrepMs:0} ocrMs={analysis.OcrMs:0} ocrCalls={analysis.OcrCalls} frameMs={frameMs:0}");
                        }

                        string headline = target.IsDemo ? "演示模式 · 实时评分中" : "已识别 · 实时评分中";
                        string detail = $"{stats.Count} 条词条 · OCR {analysis.OcrMs:0} ms · 检测 {analysis.DetectMs:0} ms · 单帧 {frameMs:0} ms";
                        PublishStatus(ScanState.Detected, headline, detail, analysis.DetectMs, analysis.OcrMs, frameMs, target.IsDemo);
                        LogStateOnce("detected", $"识别成功 mode={analysis.Mode} slot={analysis.ArtifactSlot} score={score.ScoreText} region={analysis.SubstatBounds} stats={string.Join("|", stats.Select(s => s.Label + s.Value + (s.HasPercent ? "%" : "")))}");
                    }

                    int wait = WaitForNextFrame(frameSw.Elapsed.TotalMilliseconds);
                    await DelayAsync(wait, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    AppLog.Error("监控循环异常", ex);
                    HideOverlay();
                    PublishStatus(ScanState.Error, "识别暂时不可用", ex.Message);
                    await DelayAsync(600, ct);
                }
            }
        }
        finally
        {
            try { ocr?.Dispose(); } catch { }
            HideOverlay();
        }
    }

    private async Task HandleAnalysisFailureAsync(AnalysisResult analysis, ScanTarget target, double frameMs, CancellationToken ct)
    {
        _lastMode = null;
        _consecutiveFailures++;
        if (Environment.GetEnvironmentVariable("GAS_TRACE") == "1")
        {
            AppLog.Info($"[trace] fail kind={analysis.Failure} mode={analysis.Mode} detectMs={analysis.DetectMs:0} " +
                        $"prepMs={analysis.PrepMs:0} ocrMs={analysis.OcrMs:0} ocrCalls={analysis.OcrCalls} frameMs={frameMs:0} " +
                        $"error={analysis.Error}");
        }
        if (analysis.Failure == AnalysisFailureKind.NoPanel)
        {
            _readFailures = 0;
            _panelMisses++;
            if (_panelMisses >= 2) HideOverlay(resetStabilizer: false);
            string headline = target.IsDemo ? "演示模式 · 未找到圣遗物详情" : "正在寻找圣遗物详情";
            string detail = "请打开圣遗物页面，并在左侧选中一件圣遗物。";
            PublishStatus(ScanState.SearchingPanel, headline, detail, analysis.DetectMs, analysis.OcrMs, frameMs, target.IsDemo);
            LogStateOnce("no-panel", "未检测到圣遗物详情面板");
            await DelayAsync(WaitForNextFrame(frameMs), ct);
            return;
        }

        _panelMisses = 0;
        _readFailures++;
        if (_readFailures >= 3) HideOverlay(resetStabilizer: false);
        string reason = analysis.Failure == AnalysisFailureKind.NoSpace
            ? "词条右侧空间不足，请尝试其他分辨率或窗口大小。"
            : "OCR 结果不稳定，正在自动重试…";
        if (_readFailures < 3)
        {
            PublishStatus(ScanState.SearchingPanel, "正在识别词条", reason, analysis.DetectMs, analysis.OcrMs, frameMs, target.IsDemo);
        }
        else
        {
            PublishStatus(ScanState.Error, "识别失败，正在重试",
                "请确认面板完整可见；关闭 HDR / 画面滤镜，或将显示模式改为「无边框」。",
                analysis.DetectMs, analysis.OcrMs, frameMs, target.IsDemo);
        }
        LogStateOnce("ocr-fail-" + Math.Min(_readFailures, 3), $"OCR 解析失败: {analysis.Error}");
        await DelayAsync(WaitForNextFrame(frameMs), ct);
    }

    private int CurrentLoopIntervalMs
    {
        get
        {
            if (_consecutiveFailures >= FailureBackoffThreshold) return SlowLoopIntervalMs;
            if (_lastMode == ArtifactScreenMode.Inventory) return InventoryLoopIntervalMs;
            return FastLoopIntervalMs;
        }
    }

    private int WaitForNextFrame(double frameMs)
        => Math.Max(30, CurrentLoopIntervalMs - (int)frameMs);

    private void PublishStatus(ScanState state, string headline, string detail,
        double detectMs = 0, double ocrMs = 0, double frameMs = 0, bool demo = false)
    {
        var status = new ScanStatus
        {
            State = state,
            Headline = headline,
            Detail = detail,
            DetectMs = detectMs,
            OcrMs = ocrMs,
            FrameMs = frameMs,
            Demo = demo,
        };
        try
        {
            StatusChanged?.Invoke(status);
        }
        catch (Exception ex)
        {
            AppLog.Error("StatusChanged 订阅者异常", ex);
        }
    }

    private void SafeOverlay(OverlayModel? model)
    {
        try
        {
            OverlayChanged?.Invoke(model);
        }
        catch (Exception ex)
        {
            AppLog.Error("OverlayChanged 订阅者异常", ex);
        }
    }

    private void HideOverlay(bool resetStabilizer = true)
    {
        if (resetStabilizer) _stabilizer.Reset();
        if (!_overlayEmitted) return;
        _overlayEmitted = false;
        SafeOverlay(null);
    }

    private void LogStateOnce(string key, string message)
    {
        if (_lastLoggedState == key) return;
        _lastLoggedState = key;
        AppLog.Info(message);
    }

    private async Task DelayAsync(int milliseconds, CancellationToken ct)
    {
        if (milliseconds <= 0) return;
        try
        {
            await _wake.WaitAsync(milliseconds, ct);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _cts?.Cancel();
            Wake();
            _task?.Wait(1500);
        }
        catch
        {
        }
        try { _cts?.Dispose(); } catch { }
        try { _wake.Dispose(); } catch { }
        try { _autoAction.Dispose(); } catch { }
    }
}
