using System.Drawing;
using ArtifactScore.Native;

namespace ArtifactScore.Core;

/// <summary>
/// Optional, OFF-by-default auto lock / favorite worker (v1.2.3).
///
/// Design goals:
///  * never touch the capture → OCR → score critical path: Enqueue is a lock +
///    signal only; all work (settle delay, verification OCR, icon-state pixel
///    checks, clicks) happens on a dedicated worker task;
///  * never toggle an icon that is already in the desired state: the lock and
///    favorite buttons are read from the current game frame before any click,
///    and every retry re-reads them first;
///  * only act on the artifact that triggered the request: before clicking we
///    re-analyze a fresh frame and require the same mode, slot, substat rows and
///    panel position, plus a still-foreground game window;
///  * opt-in and reversible: requires at least one of AutoLock/AutoFavorite and
///    a score meeting that action's own threshold (lock/favorite thresholds are
///    independent, e.g. lock ≥ 30.0 / favorite ≥ 35.0); clicking only ever presses the official
///    lock / favorite icon buttons (no memory, no injection).
/// </summary>
public sealed class AutoActionService : IDisposable
{
    private const int SettleDelayMs = 340;
    private const int ClickHoverMs = 72;
    private const int ClickHoldMs = 42;
    private const int ClickSettleMs = 70;
    private const int VerifyAfterClickMs = 420;
    private const int RetrySettleMs = 520;
    private const int SameArtifactCooldownMs = 1800;

    private sealed record Request(OverlayModel Model, ScanTarget Target, AppSettings Settings);

    private readonly Func<TargetProbe> _targetProbe;
    private readonly Func<AppSettings> _settingsProvider;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _worker;
    private Request? _pending;
    private SubstatOcr? _ocr;
    private volatile bool _disposed;
    private string _lastKey = "";
    private long _lastTick;

    public AutoActionService(Func<TargetProbe> targetProbe, Func<AppSettings> settingsProvider)
    {
        _targetProbe = targetProbe;
        _settingsProvider = settingsProvider;
        _worker = Task.Run(() => RunAsync(_cts.Token));
    }

    /// <summary>
    /// Called from the monitor thread only after a stable overlay model was
    /// emitted. O(1), non-blocking; no capture/OCR happens here.
    /// </summary>
    public void Enqueue(OverlayModel model, ScanTarget target, AppSettings settings)
    {
        if (_disposed || target.IsDemo) return;
        if (!AutoActionPolicy.Qualifies(model, settings)) return;
        lock (_gate)
        {
            _pending = new Request(model, target, settings.Clone());
        }
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await _signal.WaitAsync(ct).ConfigureAwait(false);
                Request? request;
                lock (_gate)
                {
                    request = _pending;
                    _pending = null;
                }
                if (request == null) continue;
                try
                {
                    await ProcessAsync(request, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    AppLog.Error("自动操作：处理失败", ex);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLog.Error("自动操作：后台线程异常", ex);
        }
    }

    private async Task ProcessAsync(Request request, CancellationToken ct)
    {
        // Give the new artifact frame a moment to settle; the monitor keeps
        // running independently during this delay.
        await Task.Delay(SettleDelayMs, ct).ConfigureAwait(false);

        AppSettings settings = _settingsProvider();
        if (!settings.AutoActionEnabled) return;
        if (!AutoActionPolicy.Qualifies(request.Model.Score.RoundedTotal, settings))
        {
            AppLog.Info($"自动操作：跳过（当前设置不再满足阈值：{request.Model.Score.ScoreText} 分，{AutoActionPolicy.Describe(settings)}）");
            return;
        }
        // v1.2.4 safety: only the inventory detail page has been validated
        // end-to-end for automated clicks. If the inventory cream panel is not
        // recognised and the parser falls back to the character layout, the
        // character-page geometry would otherwise click arbitrary coordinates
        // (observed with a bright mist background after switching accounts).
        // Keep the feature disabled on unverified screens until that path has
        // its own live validation.
        if (request.Model.Mode != ArtifactScreenMode.Inventory)
        {
            AppLog.Info("自动操作：跳过（当前仅在背包圣遗物详情页执行；角色页自动操作尚未通过真机验证）");
            return;
        }

        string key = OverlayStabilizer.ContentKey(request.Model, settings);
        long now = Environment.TickCount64;
        if (key == _lastKey && now - _lastTick < SameArtifactCooldownMs) return;

        TargetProbe probe = _targetProbe();
        if (probe.Target == null || probe.Target.IsDemo ||
            probe.Target.WindowHandle != request.Target.WindowHandle ||
            probe.Target.MonitorRect != request.Target.MonitorRect)
        {
            AppLog.Info("自动操作：跳过（原神不在前台或目标窗口已变化）");
            return;
        }
        ScanTarget target = probe.Target;

        bool selfElevated = GameLocator.IsCurrentProcessElevated();
        if (!selfElevated)
        {
            GameWindowInfo? gameInfo = null;
            try { gameInfo = GameLocator.FindGameWindow(); } catch { }
            if (gameInfo?.IsElevated == true)
            {
                AppLog.Info("自动操作：跳过（原神以管理员身份运行，本工具需要以管理员身份重启后才能点击游戏按钮）");
                return;
            }
        }

        using Bitmap verifiedScreen = ScreenCapture.Capture(target.MonitorRect);
        if (ScreenCapture.IsMostlyBlack(verifiedScreen))
        {
            AppLog.Info("自动操作：跳过（无法读取游戏画面）");
            return;
        }

        SubstatOcr? ocr = EnsureOcr();
        if (ocr == null)
        {
            AppLog.Info("自动操作：跳过（本机 Windows OCR 不可用）");
            return;
        }

        AnalysisResult analysis = await AnalysisPipeline.AnalyzeAsync(verifiedScreen, ocr, settings.WeightMap, ct).ConfigureAwait(false);
        if (!analysis.Success || analysis.Score == null)
        {
            AppLog.Info("自动操作：跳过（当前画面未识别到同一件圣遗物）");
            return;
        }

        var currentStats = analysis.Score.Items.Select(i => i.Reading).ToList();
        if (!SameArtifact(request.Model, analysis, currentStats))
        {
            AppLog.Info("自动操作：跳过（当前画面与触发时的圣遗物不一致）");
            return;
        }
        if (!AutoActionPolicy.Qualifies(analysis.Score.RoundedTotal, settings))
        {
            AppLog.Info($"自动操作：跳过（当前得分 {analysis.Score.ScoreText} 分，未达对应阈值：{AutoActionPolicy.Describe(settings)}）");
            return;
        }

        AutoActionVisualState? state = DetectState(verifiedScreen, analysis, currentStats);
        if (state == null)
        {
            AppLog.Info("自动操作：跳过（未找到锁定/收藏按钮）");
            return;
        }

        AutoActionDecision decision = AutoActionPolicy.Decide(settings, analysis.Score.RoundedTotal, state.Locked, state.Favorited);
        string stateText = $"锁定={(state.Locked ? "已锁定" : "未锁定")}、收藏={(state.Favorited ? "已收藏" : "未收藏")}";
        string thresholds = AutoActionPolicy.Describe(settings);
        if (!decision.Any)
        {
            AppLog.Info($"自动操作：{analysis.Score.ScoreText} 分（{thresholds}），{stateText} → 已达对应阈值的目标状态，无需点击");
            _lastKey = key;
            _lastTick = Environment.TickCount64;
            return;
        }

        string plan = (decision.ClickLock ? "锁定" : "") + (decision.ClickLock && decision.ClickFavorite ? "+" : "") +
                      (decision.ClickFavorite ? "收藏" : "");
        AppLog.Info($"自动操作：{analysis.Score.ScoreText} 分（{thresholds}），{stateText} → 准备自动{plan}");

        // Re-check the game window immediately before touching the mouse.
        probe = _targetProbe();
        if (probe.Target == null || probe.Target.WindowHandle != target.WindowHandle ||
            probe.Target.MonitorRect != target.MonitorRect)
        {
            AppLog.Info("自动操作：取消（点击前原神已不在前台）");
            return;
        }

        NativeMethods.POINT originalCursor;
        bool haveCursor = NativeMethods.GetCursorPos(out originalCursor);
        bool lockSuccess = !decision.ClickLock;
        bool favoriteSuccess = !decision.ClickFavorite;
        try
        {
            if (decision.ClickLock)
                lockSuccess = await ClickUntilAsync(target, verifiedScreen, analysis, currentStats, lockAction: true,
                    originalCursor, haveCursor, ct).ConfigureAwait(false);
            if (decision.ClickFavorite)
                favoriteSuccess = await ClickUntilAsync(target, verifiedScreen, analysis, currentStats, lockAction: false,
                    originalCursor, haveCursor, ct).ConfigureAwait(false);
        }
        finally
        {
            if (haveCursor) NativeMethods.SetCursorPos(originalCursor.X, originalCursor.Y);
        }

        _lastKey = key;
        _lastTick = Environment.TickCount64;
        string result = (decision.ClickLock ? $"锁定={(lockSuccess ? "成功" : "未生效")} " : "") +
                        (decision.ClickFavorite ? $"收藏={(favoriteSuccess ? "成功" : "未生效")}" : "");
        AppLog.Info($"自动操作完成：{analysis.Score.ScoreText} 分（{thresholds}）→ {result.Trim()}");
    }

    /// <summary>
    /// Click one icon, re-reading its current state before every attempt so an
    /// already-active button is never toggled off, and restoring the mouse
    /// cursor afterwards.
    /// </summary>
    private async Task<bool> ClickUntilAsync(
        ScanTarget target, Bitmap verifiedScreen, AnalysisResult analysis,
        IReadOnlyList<SubstatReading> stats, bool lockAction,
        NativeMethods.POINT originalCursor, bool haveCursor, CancellationToken ct)
    {
        for (int attempt = 1; attempt <= AutoActionPolicy.MaxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            TargetProbe probe = _targetProbe();
            if (probe.Target == null || probe.Target.WindowHandle != target.WindowHandle ||
                probe.Target.MonitorRect != target.MonitorRect)
            {
                AppLog.Info("自动操作：取消（点击前原神已不在前台）");
                return false;
            }

            using Bitmap current = ScreenCapture.Capture(target.MonitorRect);
            if (analysis.Mode == ArtifactScreenMode.Inventory && !InventoryRegionStillMatches(verifiedScreen, current, analysis))
            {
                AppLog.Info("自动操作：取消（点击前画面已切换到其他圣遗物）");
                return false;
            }
            AutoActionVisualState? state = DetectState(current, analysis, stats);
            if (state == null)
            {
                AppLog.Info("自动操作：取消（点击前未找到锁定/收藏按钮）");
                return false;
            }
            bool alreadyDesired = lockAction ? state.Locked : state.Favorited;
            if (alreadyDesired) return true;

            Point point = lockAction ? state.LockClick : state.FavoriteClick;
            int screenX = target.MonitorRect.X + point.X;
            int screenY = target.MonitorRect.Y + point.Y;
            NativeMethods.SetCursorPos(screenX, screenY);
            // Let the game register the hover position for a couple of frames
            // before pressing, so the click reliably lands on the icon.
            await Task.Delay(ClickHoverMs, ct).ConfigureAwait(false);
            NativeMethods.mouse_event(NativeMethods.MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(ClickHoldMs, ct).ConfigureAwait(false);
            NativeMethods.mouse_event(NativeMethods.MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
            // Move the cursor away before reading the icon back, so a hover
            // highlight can never be mistaken for an active icon state.
            await Task.Delay(ClickSettleMs, ct).ConfigureAwait(false);
            if (haveCursor) NativeMethods.SetCursorPos(originalCursor.X, originalCursor.Y);
            await Task.Delay(VerifyAfterClickMs, ct).ConfigureAwait(false);

            using Bitmap after = ScreenCapture.Capture(target.MonitorRect);
            AutoActionVisualState? afterState = DetectState(after, analysis, stats);
            bool activated = afterState != null && (lockAction ? afterState.Locked : afterState.Favorited);
            string actionName = lockAction ? "锁定" : "收藏";
            AppLog.Info($"自动操作：第 {attempt} 次点击{actionName}图标（屏幕坐标 {screenX},{screenY}）→ " +
                        (afterState == null ? "未找到按钮" : activated ? "已生效" : "状态未变化"));
            if (activated) return true;
            if (attempt < AutoActionPolicy.MaxAttempts)
            {
                // Give a lagging icon animation time to appear before the retry
                // re-reads the state; if it turned active meanwhile the retry
                // returns true without clicking a second time.
                await Task.Delay(RetrySettleMs, ct).ConfigureAwait(false);
            }
        }

        // Final read-back after the last click.
        using Bitmap final = ScreenCapture.Capture(target.MonitorRect);
        AutoActionVisualState? finalState = DetectState(final, analysis, stats);
        if (finalState == null) return false;
        return lockAction ? finalState.Locked : finalState.Favorited;
    }

    private static bool InventoryRegionStillMatches(Bitmap reference, Bitmap current, AnalysisResult analysis)
    {
        // Compare the substat text area (static in the inventory panel; excludes
        // the icon buttons, which may show a hover highlight under the cursor).
        Rectangle roi = ArtifactGeometry.SubstatRoi(analysis.Panel);
        roi.Intersect(new Rectangle(0, 0, reference.Width, reference.Height));
        if (roi.Width < 20 || roi.Height < 20 || current.Width != reference.Width || current.Height != reference.Height)
            return false;
        long diff = 0, samples = 0;
        for (int y = roi.Top; y < roi.Bottom; y += 4)
        {
            for (int x = roi.Left; x < roi.Right; x += 4)
            {
                Color a = reference.GetPixel(x, y);
                Color b = current.GetPixel(x, y);
                diff += Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
                samples++;
            }
        }
        // Static cream panel: identical frames differ by only a few levels of
        // antialiasing noise. A different artifact changes the glyph pattern.
        return samples > 0 && diff / (double)samples <= 24.0;
    }

    private static AutoActionVisualState? DetectState(Bitmap screen, AnalysisResult analysis, IReadOnlyList<SubstatReading> stats)
    {
        Rectangle panel = analysis.Panel;
        if (analysis.Mode == ArtifactScreenMode.Inventory)
        {
            Rectangle? detected = PanelDetector.Detect(screen);
            if (detected == null) return null;
            if (Math.Abs(detected.Value.Left - analysis.Panel.Left) > 10 ||
                Math.Abs(detected.Value.Top - analysis.Panel.Top) > 12 ||
                Math.Abs(detected.Value.Width - analysis.Panel.Width) > 10)
                return null;
            panel = detected.Value;
        }
        return AutoActionDetector.Detect(screen, analysis.Mode, panel, analysis.SubstatBounds, stats);
    }

    private static bool SameArtifact(OverlayModel expected, AnalysisResult actual, IReadOnlyList<SubstatReading> currentStats)
    {
        if (actual.Mode != expected.Mode) return false;
        if (!string.Equals(actual.ArtifactSlot ?? "", expected.ArtifactSlot ?? "", StringComparison.Ordinal)) return false;
        if (currentStats.Count != expected.Stats.Count) return false;
        var a = currentStats.OrderBy(s => s.Key).ToList();
        var b = expected.Stats.OrderBy(s => s.Key).ToList();
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].Key != b[i].Key || a[i].HasPercent != b[i].HasPercent) return false;
            double tolerance = b[i].HasPercent ? 0.15 : 1.5;
            if (Math.Abs(a[i].Value - b[i].Value) > tolerance) return false;
        }
        if (actual.Mode == ArtifactScreenMode.Inventory)
        {
            if (actual.Panel.Width <= 0) return false;
            if (Math.Abs(actual.Panel.Left - expected.PanelRect.Left) > 16 ||
                Math.Abs(actual.Panel.Top - expected.PanelRect.Top) > 16 ||
                Math.Abs(actual.Panel.Width - expected.PanelRect.Width) > 16)
                return false;
        }
        return true;
    }

    private SubstatOcr? EnsureOcr()
    {
        if (_ocr != null) return _ocr;
        _ocr = SubstatOcr.TryCreate(out string error);
        if (_ocr == null) AppLog.Info("自动操作：Windows OCR 初始化失败：" + error);
        return _ocr;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts.Cancel(); } catch { }
        try { _signal.Release(); } catch { }
        try { _worker.Wait(2500); } catch { }
        try { _ocr?.Dispose(); } catch { }
        _ocr = null;
        try { _cts.Dispose(); } catch { }
        try { _signal.Dispose(); } catch { }
    }
}
