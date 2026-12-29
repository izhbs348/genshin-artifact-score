using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using ArtifactScore.Core;
using ArtifactScore.Native;
using Timer = System.Windows.Forms.Timer;

namespace ArtifactScore.UI;

/// <summary>Control panel and tray/hotkey coordinator for the live overlay.</summary>
public sealed class MainForm : Form
{
    private const float LogicalW = 640f;
    private const float LogicalH = 664f;

    private enum HitId
    {
        None,
        Header,
        Min,
        Close,
        Pause,
        Settings,
        Colors,
        Demo,
        NoticeAction,
    }

    private enum NoticeAction
    {
        None,
        ToggleOverlay,
        Elevate,
        OpenLanguage,
        OpenLogs,
    }

    private sealed record NoticeInfo(string Kind, string Title, string Detail, string Button, NoticeAction Action);

    private readonly SettingsStore _store;
    private AppSettings _settings;
    private readonly Dictionary<(float, bool, bool), Font> _fonts = new();
    private readonly Bitmap? _logo;
    private readonly Icon? _ownedIcon;
    private readonly Icon _icon;
    private readonly bool _previewMode;

    private MonitorService? _monitor;
    private LayeredOverlayWindow? _overlay;
    private NotifyIcon? _tray;
    private ContextMenuStrip? _trayMenu;
    private ToolStripMenuItem? _trayPauseItem;
    private ToolStripMenuItem? _trayOverlayItem;
    private ToolStripMenuItem? _trayAutoItem;
    private Timer? _topMostTimer;
    private Timer? _elevationTimer;
    private Bitmap? _previewBadge;
    private int _previewPad;

    private ScanStatus _status = new()
    {
        State = ScanState.Starting,
        Headline = "正在启动…",
        Detail = "初始化 Windows OCR 与实时识别。",
    };

    private OverlayModel? _model;
    private bool _overlayAllowed = true;
    private bool _overlayShown;
    private bool _elevationNeeded;
    private string _elevationMessage = "";
    private bool _hotkeysRegistered;
    private bool _trayHintShown;
    private bool _cleaningUp;
    private bool _exitRequested;
    private bool _settingsOpen;
    private readonly AutoMinimizeGate _autoMinimizeGate = new();
    private EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _activateWait;
    private float _scale = 1f;
    private HitId _hover = HitId.None;
    private HitId _pressed = HitId.None;
    private bool _dragging;
    private Point _dragOffset;

    private const int HotkeyPause = 0x5101;
    private const int HotkeyOverlay = 0x5102;
    private const int HotkeyPanel = 0x5103;

    public MainForm(SettingsStore store, bool previewMode = false)
    {
        _store = store;
        _settings = store.Current;
        _previewMode = previewMode;
        _logo = UiTheme.LoadEmbeddedBitmap("ArtifactScore.app-logo.png");
        _ownedIcon = UiTheme.LoadEmbeddedIcon("ArtifactScore.app.ico");
        _icon = _ownedIcon ?? SystemIcons.Application;

        Text = AppPaths.DisplayName;
        Icon = _icon;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        KeyPreview = true;
        BackColor = UiTheme.Background;
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.None;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        _store.Changed += OnStoreChanged;

        if (_previewMode)
        {
            _hotkeysRegistered = true;
            var stats = SampleArtifact.ReferenceStats();
            var score = Scoring.Compute(stats, _settings.WeightMap);
            var panel = new Rectangle(1744, 538, 656, 902);
            var placement = OverlayLayout.Compute(panel, 2108f) ??
                            new OverlayPlacement(new Rectangle(2174, 628, 206, 211), new Rectangle(2167, 621, 220, 225), 7);
            _model = new OverlayModel
            {
                Stats = stats,
                Score = score,
                Placement = placement,
                PanelRect = panel,
                SubstatRoi = ArtifactGeometry.SubstatRoi(panel),
                DetectMs = 8.4,
                OcrMs = 15.2,
                FrameMs = 27.3,
            };
            _status = new ScanStatus
            {
                State = ScanState.Detected,
                Headline = "已识别 · 实时评分中",
                Detail = "4 条词条 · OCR 15 ms · 检测 8 ms · 单帧 27 ms",
            };
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= NativeMethods.CS_DROPSHADOW;
            return cp;
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ApplyScale();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        NativeMethods.SetForegroundWindow(Handle);
        Activate();

        if (_previewMode)
        {
            _elevationNeeded = false;
            RebuildPreviewCache();
            Invalidate();
            return;
        }

        _overlay = new LayeredOverlayWindow();
        _monitor = new MonitorService(GameLocator.ProbeGame, () => _store.Current);
        _monitor.StatusChanged += OnMonitorStatus;
        _monitor.OverlayChanged += OnMonitorOverlay;
        _monitor.Start();

        _topMostTimer = new Timer { Interval = 500 };
        _topMostTimer.Tick += (_, _) => _overlay?.ReassertTopMost();
        _topMostTimer.Start();

        UpdateElevationState();
        _elevationTimer = new Timer { Interval = 3000 };
        _elevationTimer.Tick += (_, _) =>
        {
            _elevationMessage = "";
            UpdateElevationState();
            Invalidate();
        };
        _elevationTimer.Start();

        CreateTray();
        RegisterHotKeys();
        CreateActivationListener();
        RebuildPreviewCache();
        Invalidate();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (!IsHandleCreated) return;
        BeginInvoke(new Action(ApplyScale));
    }

    private void ApplyScale()
    {
        Rectangle area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        float dpiScale = DeviceDpi / 96f;
        _scale = Math.Clamp(Math.Min(dpiScale,
            Math.Min(area.Width / (LogicalW + 28f), area.Height / (LogicalH + 28f))), 0.72f, 2.2f);
        int w = (int)Math.Round(LogicalW * _scale);
        int h = (int)Math.Round(LogicalH * _scale);
        ClientSize = new Size(w, h);
        Region = UiTheme.CreateRoundedRegion(w, h, (int)Math.Round(20f * _scale));
        Location = new Point(area.Left + (area.Width - w) / 2, area.Top + (area.Height - h) / 2);
        ClearFonts();
        RebuildPreviewCache();
        Invalidate();
    }

    private Font F(float logicalPx, bool bold = false, bool numeric = false)
    {
        var key = (logicalPx, bold, numeric);
        if (!_fonts.TryGetValue(key, out var font))
        {
            font = UiTheme.Font(logicalPx * _scale, bold, numeric);
            _fonts[key] = font;
        }
        return font;
    }

    private void ClearFonts()
    {
        foreach (var font in _fonts.Values) font.Dispose();
        _fonts.Clear();
    }

    private RectangleF ToPhysical(RectangleF r) =>
        new(r.X * _scale, r.Y * _scale, r.Width * _scale, r.Height * _scale);

    private PointF ToPhysical(PointF p) => new(p.X * _scale, p.Y * _scale);

    private bool IsPausedNow => _monitor?.IsPaused ?? false;

    // ===================== monitor / settings events =====================

    private void UI(Action action)
    {
        if (_cleaningUp || IsDisposed || Disposing || !IsHandleCreated) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(action); } catch { }
        }
        else
        {
            action();
        }
    }

    private void OnMonitorStatus(ScanStatus status)
    {
        UI(() =>
        {
            // Bug fix (v1.2.0): when Genshin is launched/switched to while the
            // control panel is open, get the panel out of the way automatically.
            // Only the not-foreground → game-foreground transition triggers.
            bool autoMinimize = _autoMinimizeGate.Observe(status);
            _status = status;
            RefreshTrayTexts();
            if (autoMinimize) TryAutoMinimizeOnGameForeground();
            Invalidate();
        });
    }

    private void TryAutoMinimizeOnGameForeground()
    {
        if (_previewMode || _cleaningUp || _settingsOpen || _dragging) return;
        if (!Visible || WindowState == FormWindowState.Minimized) return;
        AppLog.Info("原神进入前台，自动最小化控制面板");
        MinimizeToTray(auto: true);
    }

    private void OnMonitorOverlay(OverlayModel? model)
    {
        UI(() =>
        {
            if (model == null)
            {
                _overlay?.Hide();
                _overlayShown = false;
                Invalidate();
                return;
            }
            _model = model;
            RebuildPreviewCache();
            if (_overlayAllowed && !IsPausedNow)
                ApplyOverlay(model);
            Invalidate();
        });
    }

    private void OnStoreChanged()
    {
        UI(ApplySettingsChange);
    }

    private void ApplySettingsChange()
    {
        _settings = _store.Current;
        if (_model != null)
        {
            var score = Scoring.Compute(_model.Stats, _settings.WeightMap);
            _model = new OverlayModel
            {
                Stats = _model.Stats,
                Score = score,
                Placement = _model.Placement,
                PanelRect = _model.PanelRect,
                SubstatRoi = _model.SubstatRoi,
                SubstatBounds = _model.SubstatBounds,
                ArtifactSlot = _model.ArtifactSlot,
                DetectMs = _model.DetectMs,
                OcrMs = _model.OcrMs,
                FrameMs = _model.FrameMs,
                Demo = _model.Demo,
                Mode = _model.Mode,
                Timestamp = _model.Timestamp,
            };
        }
        RebuildPreviewCache();
        if (_overlayShown && _overlayAllowed && !IsPausedNow && _model != null)
            ApplyOverlay(_model);
        _monitor?.Wake();
        Invalidate();
    }

    private void ApplyOverlay(OverlayModel model)
    {
        if (_overlay == null || _cleaningUp) return;
        var card = model.Placement.Card;
        var visual = OverlayVisual.FromScore(model.Score, _settings.ShowBreakdown,
            OverlayVisual.MaxRowsForWidth(card.Width), ScoreColorPalette.ResolveColor(model.Score.RoundedTotal, _settings));
        using var badge = OverlayRenderer.Render(visual, card.Width, card.Height, model.Placement.ShadowPad);
        _overlay.Update(badge, model.Placement.Window.Location);
        _overlayShown = true;
    }

    private void RebuildPreviewCache()
    {
        _previewBadge?.Dispose();
        _previewBadge = null;
        int cardW = Math.Max(80, (int)Math.Round(182f * _scale));
        int cardH = Math.Max(90, (int)Math.Round(200f * _scale));
        var visual = _model == null
            ? OverlayVisual.PlaceholderVisual()
            : OverlayVisual.FromScore(_model.Score, _settings.ShowBreakdown, OverlayVisual.MaxRowsForWidth(cardW),
                ScoreColorPalette.ResolveColor(_model.Score.RoundedTotal, _settings));
        _previewPad = Math.Max(3, (int)Math.Round(cardW * 0.032));
        _previewBadge = OverlayRenderer.Render(visual, cardW, cardH, _previewPad);
    }

    // ===================== actions =====================

    private void TogglePaused()
    {
        if (_monitor == null) return;
        bool target = !_monitor.IsPaused;
        _monitor.SetPaused(target);
        if (target)
        {
            _overlay?.Hide();
            _overlayShown = false;
            _monitor.ResetOverlayEmission();
            _status = new ScanStatus
            {
                State = ScanState.Paused,
                Headline = "已暂停监控",
                Detail = "点击「继续监控」或按 Ctrl+Alt+P 恢复。",
            };
        }
        else
        {
            _monitor.ResetOverlayEmission();
            _status = new ScanStatus
            {
                State = ScanState.Starting,
                Headline = "正在恢复监控…",
                Detail = "等待下一帧识别结果。",
            };
        }
        AppLog.Info(target ? "用户暂停监控" : "用户恢复监控");
        RefreshTrayTexts();
        Invalidate();
    }

    private void ToggleOverlayAllowed()
    {
        _overlayAllowed = !_overlayAllowed;
        _monitor?.SetOverlayAllowed(_overlayAllowed);
        if (_overlayAllowed)
        {
            _monitor?.ResetOverlayEmission();
        }
        else
        {
            _overlay?.Hide();
            _overlayShown = false;
            _monitor?.ResetOverlayEmission();
        }
        AppLog.Info(_overlayAllowed ? "显示评分悬浮层" : "隐藏评分悬浮层");
        RefreshTrayTexts();
        Invalidate();
    }

    private void OpenSettings()
    {
        if (_settingsOpen || _cleaningUp) return;
        _settingsOpen = true;
        try
        {
            using var dialog = new SettingsForm(_store, _model?.Stats);
            dialog.ShowDialog(this);
        }
        catch (Exception ex)
        {
            AppLog.Error("打开计分规则失败", ex);
            MessageBox.Show(this, "打开计分规则失败：" + ex.Message, AppPaths.DisplayName,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _settingsOpen = false;
            if (!_cleaningUp && !IsDisposed)
            {
                Activate();
                NativeMethods.SetForegroundWindow(Handle);
                Invalidate();
            }
        }
    }

    private void OpenColorSettings()
    {
        if (_settingsOpen || _cleaningUp) return;
        _settingsOpen = true;
        try
        {
            using var dialog = new ScoreColorForm(_store, _model?.Stats);
            dialog.ShowDialog(this);
        }
        catch (Exception ex)
        {
            AppLog.Error("打开数字颜色设置失败", ex);
            MessageBox.Show(this, "打开数字颜色设置失败：" + ex.Message, AppPaths.DisplayName,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _settingsOpen = false;
            if (!_cleaningUp && !IsDisposed)
            {
                Activate();
                NativeMethods.SetForegroundWindow(Handle);
                Invalidate();
            }
        }
    }

    private void OpenAutoSettings()
    {
        if (_settingsOpen || _cleaningUp) return;
        _settingsOpen = true;
        try
        {
            using var dialog = new AutoActionForm(_store);
            dialog.ShowDialog(this);
        }
        catch (Exception ex)
        {
            AppLog.Error("打开自动锁定/收藏设置失败", ex);
            MessageBox.Show(this, "打开自动锁定/收藏设置失败：" + ex.Message, AppPaths.DisplayName,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _settingsOpen = false;
            if (!_cleaningUp && !IsDisposed)
            {
                Activate();
                NativeMethods.SetForegroundWindow(Handle);
                Invalidate();
            }
        }
    }

    private void LaunchDemo()
    {
        try
        {
            Hide();
            var psi = SelfLauncher.Create("--demo --cycle", false);
            Process? process = Process.Start(psi);
            if (process != null)
            {
                process.EnableRaisingEvents = true;
                process.Exited += (_, _) => UI(ShowMain);
                AppLog.Info("已启动演示模式进程 PID=" + process.Id);
            }
            else
            {
                ShowMain();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("启动演示模式失败", ex);
            ShowMain();
            MessageBox.Show(this, "启动演示模式失败：" + ex.Message, AppPaths.DisplayName,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void TryElevate()
    {
        try
        {
            var psi = SelfLauncher.Create("--elevated", true);
            Process.Start(psi);
            ExitApplication();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            _elevationMessage = "已取消管理员授权，可再次点击按钮重试。";
            Invalidate();
        }
        catch (Exception ex)
        {
            AppLog.Error("请求管理员权限失败", ex);
            _elevationMessage = "无法请求管理员权限：" + ex.Message;
            Invalidate();
        }
    }

    private void OpenLanguageSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:regionlanguage") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Error("打开语言设置失败", ex);
            MessageBox.Show(this, "请手动打开 Windows 设置 → 时间和语言 → 语言和区域，安装中文(简体) OCR。",
                AppPaths.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogDir);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + AppPaths.LogDir + "\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Error("打开日志目录失败", ex);
            MessageBox.Show(this, "日志目录：" + AppPaths.LogDir, AppPaths.DisplayName,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private void InvokeNoticeAction()
    {
        NoticeInfo notice = GetNotice();
        switch (notice.Action)
        {
            case NoticeAction.ToggleOverlay:
                ToggleOverlayAllowed();
                break;
            case NoticeAction.Elevate:
                TryElevate();
                break;
            case NoticeAction.OpenLanguage:
                OpenLanguageSettings();
                break;
            case NoticeAction.OpenLogs:
                OpenLogFolder();
                break;
        }
    }

    private void MinimizeToTray(bool auto = false)
    {
        if (_cleaningUp) return;
        AppLog.Info(auto ? "控制面板已自动最小化到托盘" : "窗口最小化到托盘");
        Hide();
        if (!auto && !_trayHintShown && _tray != null)
        {
            _trayHintShown = true;
            try
            {
                _tray.ShowBalloonTip(2400, AppPaths.DisplayName,
                    "仍在后台运行。按 Ctrl+Alt+O 或点击托盘图标可重新打开控制面板。", ToolTipIcon.Info);
            }
            catch
            {
            }
        }
    }

    private void ShowMain()
    {
        if (_cleaningUp || IsDisposed) return;
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Show();
        TopMost = true;
        Activate();
        NativeMethods.SetForegroundWindow(Handle);
        Invalidate();
    }

    private void ExitApplication()
    {
        if (_cleaningUp || _exitRequested) return;
        _exitRequested = true;
        AppLog.Info("用户请求退出应用");
        try
        {
            Close();
            Application.Exit();
        }
        catch (Exception ex)
        {
            AppLog.Error("退出应用异常，强制结束", ex);
            Environment.Exit(0);
        }
        // Safety net: if a CDO/timer/thread blocks FormClosed for any reason,
        // make sure "X" cannot leave a background process holding the mutex.
        _ = Task.Run(async () =>
        {
            await Task.Delay(2500).ConfigureAwait(false);
            Environment.Exit(0);
        });
    }

    private void CreateActivationListener()
    {
        try
        {
            _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, AppPaths.ActivateEventName);
            _activateWait = ThreadPool.RegisterWaitForSingleObject(_activateEvent, (_, timedOut) =>
            {
                if (!timedOut && !_cleaningUp)
                {
                    AppLog.Info("收到已有实例唤起请求，显示主窗口");
                    UI(ShowMain);
                }
            }, null, Timeout.Infinite, false);
        }
        catch (Exception ex)
        {
            AppLog.Error("创建已有实例唤起监听失败", ex);
        }
    }

    // ===================== tray / hotkeys =====================

    private void CreateTray()
    {
        _trayMenu = new ContextMenuStrip
        {
            Renderer = new ToolStripProfessionalRenderer(new DarkColorTable()) { RoundedEdges = false },
            BackColor = Color.FromArgb(22, 31, 46),
            ForeColor = UiTheme.Text,
            ShowImageMargin = false,
            Font = new Font("Microsoft YaHei UI", 9.5f),
        };
        var open = CreateMenuItem("打开控制面板", "Ctrl+Alt+O", ShowMain);
        _trayPauseItem = CreateMenuItem("暂停监控", "Ctrl+Alt+P", TogglePaused);
        _trayOverlayItem = CreateMenuItem("隐藏评分悬浮层", "Ctrl+Alt+H", ToggleOverlayAllowed);
        var settings = CreateMenuItem("计分规则…", null, () => { ShowMain(); OpenSettings(); });
        var colors = CreateMenuItem("数字颜色…", null, () => { ShowMain(); OpenColorSettings(); });
        _trayAutoItem = CreateMenuItem("自动锁定 / 收藏…", null, () => { ShowMain(); OpenAutoSettings(); });
        var demo = CreateMenuItem("演示模式", null, LaunchDemo);
        var logs = CreateMenuItem("打开日志目录", null, OpenLogFolder);
        var exit = CreateMenuItem("退出", null, ExitApplication);
        _trayMenu.Items.Add(open);
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add(_trayPauseItem);
        _trayMenu.Items.Add(_trayOverlayItem);
        _trayMenu.Items.Add(settings);
        _trayMenu.Items.Add(colors);
        _trayMenu.Items.Add(_trayAutoItem);
        _trayMenu.Items.Add(demo);
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add(logs);
        _trayMenu.Items.Add(exit);
        _trayMenu.Opening += (_, _) => RefreshTrayTexts();

        _tray = new NotifyIcon
        {
            Icon = _icon,
            Text = AppPaths.DisplayName,
            Visible = true,
            ContextMenuStrip = _trayMenu,
        };
        _tray.DoubleClick += (_, _) => ShowMain();
        _tray.BalloonTipClicked += (_, _) => ShowMain();
        RefreshTrayTexts();
    }

    private ToolStripMenuItem CreateMenuItem(string text, string? shortcut, Action onClick)
    {
        var item = new ToolStripMenuItem(text)
        {
            ForeColor = Color.FromArgb(240, 232, 216),
            BackColor = Color.FromArgb(22, 31, 46),
            Padding = new Padding(4, 4, 12, 4),
        };
        if (!string.IsNullOrEmpty(shortcut)) item.ShortcutKeyDisplayString = shortcut;
        item.Click += (_, _) => onClick();
        return item;
    }

    private void RefreshTrayTexts()
    {
        if (_trayPauseItem != null)
            _trayPauseItem.Text = IsPausedNow ? "继续监控" : "暂停监控";
        if (_trayOverlayItem != null)
            _trayOverlayItem.Text = _overlayAllowed ? "隐藏评分悬浮层" : "显示评分悬浮层";
        if (_trayAutoItem != null)
            _trayAutoItem.Text = "自动锁定 / 收藏…（" + AutoActionPolicy.Describe(_store.Current) + "）";
    }

    private void RegisterHotKeys()
    {
        uint mods = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT;
        bool p = NativeMethods.RegisterHotKey(Handle, HotkeyPause, mods, (uint)Keys.P);
        bool h = NativeMethods.RegisterHotKey(Handle, HotkeyOverlay, mods, (uint)Keys.H);
        bool o = NativeMethods.RegisterHotKey(Handle, HotkeyPanel, mods, (uint)Keys.O);
        _hotkeysRegistered = p && h && o;
        AppLog.Info($"注册热键：P={p} H={h} O={o}");
    }

    private void UnregisterHotKeys()
    {
        if (!IsHandleCreated) return;
        NativeMethods.UnregisterHotKey(Handle, HotkeyPause);
        NativeMethods.UnregisterHotKey(Handle, HotkeyOverlay);
        NativeMethods.UnregisterHotKey(Handle, HotkeyPanel);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WM_HOTKEY)
        {
            int id = m.WParam.ToInt32();
            if (id == HotkeyPause) TogglePaused();
            else if (id == HotkeyOverlay) ToggleOverlayAllowed();
            else if (id == HotkeyPanel) ShowMain();
            return;
        }
        base.WndProc(ref m);
    }

    private void UpdateElevationState()
    {
        bool needed = false;
        try
        {
            bool selfElevated = GameLocator.IsCurrentProcessElevated();
            if (!selfElevated)
            {
                var game = GameLocator.FindGameWindow();
                needed = game != null && game.IsElevated;
            }
        }
        catch
        {
            needed = false;
        }
        if (_elevationNeeded != needed)
        {
            _elevationNeeded = needed;
            Invalidate();
        }
    }

    // ===================== painting =====================

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        using (var bg = new LinearGradientBrush(new RectangleF(0, 0, ClientSize.Width, ClientSize.Height),
                   UiTheme.BackgroundTop, UiTheme.Background, 90f))
        {
            g.FillRectangle(bg, ClientRectangle);
        }
        using (var edge = new Pen(Color.FromArgb(110, 56, 71, 94), Math.Max(1f, _scale)))
        {
            g.DrawRectangle(edge, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        DrawHeader(g);
        DrawStatus(g);
        DrawScoreCard(g);
        DrawActions(g);
        DrawNotice(g);
        DrawFooter(g);
    }

    private void DrawHeader(Graphics g)
    {
        if (_logo != null)
        {
            var lr = ToPhysical(new RectangleF(28, 18, 38, 38));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(_logo, new Rectangle((int)lr.X, (int)lr.Y, (int)Math.Round(lr.Width), (int)Math.Round(lr.Height)),
                0, 0, _logo.Width, _logo.Height, GraphicsUnit.Pixel);
        }
        UiTheme.DrawText(g, "原神圣遗物评分助手", F(20f, true), UiTheme.Text,
            ToPhysical(new RectangleF(78, 14, 430, 29)));
        UiTheme.DrawText(g, "全屏实时识别 · 圣遗物页 / 角色页 · 10 项权重可调", F(10.8f), UiTheme.TextMuted,
            ToPhysical(new RectangleF(79, 43, 470, 18)));

        DrawWindowButton(g, HitId.Min, new RectangleF(566, 18, 28, 28), isClose: false);
        DrawWindowButton(g, HitId.Close, new RectangleF(600, 18, 28, 28), isClose: true);
    }

    private void DrawWindowButton(Graphics g, HitId id, RectangleF logical, bool isClose)
    {
        var r = ToPhysical(logical);
        bool hover = _hover == id;
        float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
        if (hover)
        {
            using var b = new SolidBrush(isClose ? Color.FromArgb(180, 132, 66, 72) : UiTheme.SurfaceHigh);
            g.FillEllipse(b, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
        }
        using var pen = new Pen(hover ? UiTheme.Text : UiTheme.TextMuted, Math.Max(1.5f, 1.5f * _scale));
        if (isClose)
        {
            float d = 4.6f * _scale;
            g.DrawLine(pen, cx - d, cy - d, cx + d, cy + d);
            g.DrawLine(pen, cx + d, cy - d, cx - d, cy + d);
        }
        else
        {
            float d = 5.2f * _scale;
            g.DrawLine(pen, cx - d, cy, cx + d, cy);
        }
    }

    private void DrawStatus(Graphics g)
    {
        var r = ToPhysical(new RectangleF(28, 88, 584, 74));
        UiTheme.FillRound(g, r, 14f * _scale, Color.FromArgb(247, 21, 30, 45));
        UiTheme.StrokeRound(g, r, 14f * _scale, Color.FromArgb(200, 42, 58, 80), Math.Max(1f, _scale));

        bool paused = IsPausedNow;
        ScanState state = paused ? ScanState.Paused : _status.State;
        string headline = paused ? "已暂停监控" : _status.Headline;
        string detail = paused ? "点击「继续监控」或按 Ctrl+Alt+P 恢复。" : _status.Detail;
        if (!paused && !_overlayAllowed && state == ScanState.Detected)
        {
            headline = "已识别 · 评分悬浮层已隐藏";
            detail = "按 Ctrl+Alt+H 或点击托盘菜单可重新显示评分。";
        }
        if (!paused && state == ScanState.Detected && _elevationNeeded)
        {
            // Keep the status stable; the elevation hint lives in the notice card.
        }

        (Color dot, Color glow) = StateColors(state);
        float cx = 52f * _scale, cy = 125f * _scale;
        using (var glowBrush = new SolidBrush(Color.FromArgb(34, glow)))
            g.FillEllipse(glowBrush, cx - 12f * _scale, cy - 12f * _scale, 24f * _scale, 24f * _scale);
        using (var ringPen = new Pen(Color.FromArgb(110, dot), Math.Max(1f, 1.1f * _scale)))
            g.DrawEllipse(ringPen, cx - 8f * _scale, cy - 8f * _scale, 16f * _scale, 16f * _scale);
        using (var dotBrush = new SolidBrush(dot))
            g.FillEllipse(dotBrush, cx - 4.5f * _scale, cy - 4.5f * _scale, 9f * _scale, 9f * _scale);

        UiTheme.DrawText(g, headline, F(15.5f, true), UiTheme.Text,
            ToPhysical(new RectangleF(72, 100, 504, 25)));
        UiTheme.DrawText(g, detail, F(10.8f), UiTheme.TextMuted,
            ToPhysical(new RectangleF(72, 124, 522, 21)));
    }

    private static (Color dot, Color glow) StateColors(ScanState state)
    {
        return state switch
        {
            ScanState.Detected => (UiTheme.Green, UiTheme.Green),
            ScanState.Paused => (UiTheme.Amber, UiTheme.Amber),
            ScanState.SearchingPanel => (UiTheme.GoldBright, UiTheme.Gold),
            ScanState.OcrMissing or ScanState.Error => (UiTheme.Red, UiTheme.Red),
            ScanState.WaitingForGame or ScanState.GameMinimized or ScanState.NotForeground => (UiTheme.Blue, UiTheme.Blue),
            _ => (UiTheme.Blue, UiTheme.Blue),
        };
    }

    private void DrawScoreCard(Graphics g)
    {
        var card = ToPhysical(new RectangleF(28, 176, 584, 284));
        using (var fill = new LinearGradientBrush(card,
                   Color.FromArgb(255, 26, 38, 57), Color.FromArgb(255, 14, 22, 34), 90f))
        using (var path = UiTheme.RoundRect(card, 16f * _scale))
        {
            g.FillPath(fill, path);
        }
        UiTheme.StrokeRound(g, card, 16f * _scale, Color.FromArgb(230, 45, 62, 86), Math.Max(1f, _scale));

        // Badge preview (rendered by the exact same renderer as the overlay).
        if (_previewBadge != null)
        {
            int x = (int)Math.Round(50f * _scale) - _previewPad;
            int y = (int)Math.Round(200f * _scale) - _previewPad;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(_previewBadge, new Rectangle(x, y, _previewBadge.Width, _previewBadge.Height),
                0, 0, _previewBadge.Width, _previewBadge.Height, GraphicsUnit.Pixel);
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        }

        // Right column heading.
        UiTheme.FillRound(g, ToPhysical(new RectangleF(264, 202, 3, 15)), 1.5f * _scale, UiTheme.Gold);
        UiTheme.DrawText(g, "当前识别", F(12.3f, true), UiTheme.TextSecondary,
            ToPhysical(new RectangleF(275, 198, 160, 22)));

        var model = _model;
        if (model == null)
        {
            UiTheme.DrawText(g, "等待识别圣遗物词条", F(14.5f, true), UiTheme.TextSecondary,
                ToPhysical(new RectangleF(274, 247, 310, 28)));
            UiTheme.DrawText(g, "打开原神圣遗物详情页，评分与明细会实时显示在这里。", F(10.8f), UiTheme.TextMuted,
                ToPhysical(new RectangleF(274, 279, 320, 22)));
            UiTheme.DrawText(g, "也可以点击下方「演示模式」，先在参考截图上预览效果。", F(10.3f), UiTheme.TextDim,
                ToPhysical(new RectangleF(274, 301, 320, 22)));
            UiTheme.DrawText(g, "全部 10 项词条权重均可自由调节，默认值见「计分规则」。", F(10.2f), UiTheme.TextDim,
                ToPhysical(new RectangleF(274, 408, 320, 22)));
            return;
        }

        // Count pill.
        string countText = $"{model.Score.Items.Count} 条词条";
        var countFont = F(10.1f, true);
        float cw = UiTheme.MeasureText(g, countText, countFont).Width + 18f * _scale;
        var pill = ToPhysical(new RectangleF(588 - cw / _scale, 198, cw / _scale, 22));
        UiTheme.FillRound(g, pill, 11f * _scale, Color.FromArgb(255, 25, 39, 56));
        UiTheme.StrokeRound(g, pill, 11f * _scale, UiTheme.Border, Math.Max(1f, _scale));
        UiTheme.DrawText(g, countText, countFont, UiTheme.TextMuted, pill, StringAlignment.Center);

        // Rows: raw stat and points earned under the current weights.
        float rowTop = 231f;
        const float rowH = 34f;
        for (int i = 0; i < model.Score.Items.Count && i < 4; i++)
        {
            var item = model.Score.Items[i];
            float top = rowTop + i * rowH;
            if (i > 0)
            {
                using var sep = new Pen(Color.FromArgb(52, 56, 76, 102), Math.Max(1f, _scale));
                g.DrawLine(sep, ToPhysical(new PointF(274, top)).X, ToPhysical(new PointF(274, top)).Y,
                    ToPhysical(new PointF(588, top)).X, ToPhysical(new PointF(588, top)).Y);
            }
            Color rowColor = item.Counts ? UiTheme.Text : UiTheme.TextSecondary;
            Color dotColor = item.Counts ? UiTheme.Gold : UiTheme.TextDim;
            using (var dot = new SolidBrush(dotColor))
                g.FillEllipse(dot, ToPhysical(new PointF(278, top + 17)).X - 2.6f * _scale,
                    ToPhysical(new PointF(278, top + 17)).Y - 2.6f * _scale, 5.2f * _scale, 5.2f * _scale);

            UiTheme.DrawText(g, StatCatalog.Get(item.Reading.Key).GameLabel, F(13.1f, item.Counts), rowColor,
                ToPhysical(new RectangleF(288, top, 120, rowH)));
            UiTheme.DrawText(g, "+" + item.Reading.DisplayValue, F(13.1f, true), rowColor,
                ToPhysical(new RectangleF(410, top, 86, rowH)));
            if (item.Counts)
            {
                UiTheme.DrawText(g, Scoring.FormatPoints(item.Points) + " 分", F(11.6f, true), UiTheme.GoldBright,
                    ToPhysical(new RectangleF(500, top, 88, rowH)), StringAlignment.Far);
            }
            else
            {
                UiTheme.DrawText(g, "不计分", F(10.2f), UiTheme.TextDim,
                    ToPhysical(new RectangleF(500, top, 88, rowH)), StringAlignment.Far);
            }
        }

        if (model.Score.Items.Count > 4)
        {
            UiTheme.DrawText(g, $"+ 其余 {model.Score.Items.Count - 4} 条", F(10.2f), UiTheme.TextDim,
                ToPhysical(new RectangleF(500, rowTop + 4 * rowH - 2, 88, 18)), StringAlignment.Far);
        }

        // Divider + formula summary.
        using (var sep = new Pen(Color.FromArgb(60, 56, 76, 102), Math.Max(1f, _scale)))
            g.DrawLine(sep, ToPhysical(new PointF(272, 378)).X, ToPhysical(new PointF(272, 378)).Y,
                ToPhysical(new PointF(588, 378)).X, ToPhysical(new PointF(588, 378)).Y);
        UiTheme.DrawText(g, "评分合计", F(10.3f), UiTheme.TextDim,
            ToPhysical(new RectangleF(272, 387, 86, 22)));

        var counted = model.Score.Items.Where(i => i.Counts).OrderByDescending(i => i.Points).ToList();
        if (counted.Count == 0)
        {
            UiTheme.DrawText(g, $"当前权重下不计分 · 总分 {model.Score.ScoreText} 分", F(11f, true), UiTheme.TextMuted,
                ToPhysical(new RectangleF(330, 386, 258, 23)), StringAlignment.Far);
        }
        else
        {
            var terms = counted.Take(4).Select(i => Scoring.FormatPoints(i.Points)).ToList();
            string formula = string.Join(" + ", terms) + (counted.Count > 4 ? " + …" : "") +
                             $" = {model.Score.ScoreText} 分";
            UiTheme.DrawText(g, formula, F(12.2f, true), UiTheme.GoldBright,
                ToPhysical(new RectangleF(300, 386, 288, 23)), StringAlignment.Far);
        }
        UiTheme.DrawText(g, "「计分规则」可调权重、颜色与自动锁定/收藏；填 0 即不计分。", F(10f), UiTheme.TextDim,
            ToPhysical(new RectangleF(272, 410, 316, 20)));
    }

    private void DrawActions(Graphics g)
    {
        bool paused = IsPausedNow;
        // Primary button
        var primary = ToPhysical(new RectangleF(28, 474, 176, 52));
        bool hp = _hover == HitId.Pause;
        bool pressed = _pressed == HitId.Pause;
        using (var fill = new LinearGradientBrush(primary,
                   hp ? Color.FromArgb(255, 232, 178) : Color.FromArgb(247, 212, 148),
                   hp ? Color.FromArgb(231, 183, 106) : Color.FromArgb(211, 163, 87), 90f))
        using (var path = UiTheme.RoundRect(primary, 13f * _scale))
        {
            g.FillPath(fill, path);
        }
        if (pressed)
            UiTheme.StrokeRound(g, primary, 13f * _scale, UiTheme.GoldBright, Math.Max(1.3f, _scale));
        else if (hp)
            UiTheme.StrokeRound(g, primary, 13f * _scale, Color.FromArgb(240, 255, 239, 200), Math.Max(1f, _scale));

        string primaryText = paused ? "继续监控" : "暂停监控";
        var pFont = F(15.2f, true);
        float pTextW = UiTheme.MeasureText(g, primaryText, pFont).Width;
        float iconW = 11f * _scale;
        float gap = 11f * _scale;
        float startX = primary.X + (primary.Width - (iconW + gap + pTextW)) / 2f;
        float cy = primary.Y + primary.Height / 2f;
        using (var iconBrush = new SolidBrush(Color.FromArgb(44, 32, 15)))
        {
            if (paused)
            {
                g.FillPolygon(iconBrush, new[]
                {
                    new PointF(startX, cy - 7f * _scale),
                    new PointF(startX + 10.5f * _scale, cy),
                    new PointF(startX, cy + 7f * _scale),
                });
            }
            else
            {
                g.FillRectangle(iconBrush, startX + 1f * _scale, cy - 7f * _scale, 3.6f * _scale, 14f * _scale);
                g.FillRectangle(iconBrush, startX + 6.4f * _scale, cy - 7f * _scale, 3.6f * _scale, 14f * _scale);
            }
        }
        using (var textBrush = new SolidBrush(Color.FromArgb(45, 32, 14)))
        {
            using var sf = (StringFormat)StringFormat.GenericTypographic.Clone();
            sf.LineAlignment = StringAlignment.Center;
            g.DrawString(primaryText, pFont, textBrush,
                new RectangleF(startX + iconW + gap, primary.Y, pTextW + 4, primary.Height), sf);
        }

        DrawSecondaryButton(g, HitId.Settings, new RectangleF(214, 474, 144, 52), "计分规则", "sliders");
        DrawSecondaryButton(g, HitId.Colors, new RectangleF(368, 474, 132, 52), "数字颜色", "palette");
        DrawSecondaryButton(g, HitId.Demo, new RectangleF(510, 474, 102, 52), "演示模式", "play");
    }

    private void DrawSecondaryButton(Graphics g, HitId id, RectangleF logical, string text, string icon)
    {
        var r = ToPhysical(logical);
        bool hover = _hover == id;
        bool pressed = _pressed == id;
        UiTheme.FillRound(g, r, 13f * _scale, hover ? Color.FromArgb(255, 31, 45, 65) : Color.FromArgb(255, 23, 34, 51));
        UiTheme.StrokeRound(g, r, 13f * _scale,
            pressed ? UiTheme.GoldBright : hover ? UiTheme.Gold : Color.FromArgb(255, 50, 68, 92), Math.Max(1f, _scale));
        var font = F(14f, true);
        float textW = UiTheme.MeasureText(g, text, font).Width;
        float iconW = 15f * _scale;
        float gap = 10f * _scale;
        float startX = r.X + (r.Width - (iconW + gap + textW)) / 2f;
        float cy = r.Y + r.Height / 2f;
        Color color = hover || pressed ? UiTheme.GoldBright : UiTheme.TextSecondary;
        using (var pen = new Pen(color, Math.Max(1.4f, 1.4f * _scale)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        using (var brush = new SolidBrush(color))
        {
            if (icon == "sliders")
            {
                for (int i = 0; i < 3; i++)
                {
                    float y = cy + (i - 1) * 4.6f * _scale;
                    g.DrawLine(pen, startX, y, startX + iconW, y);
                    float kx = startX + (i == 0 ? 4.5f : i == 1 ? 10f : 6.5f) * _scale;
                    g.FillEllipse(brush, kx - 2.1f * _scale, y - 2.1f * _scale, 4.2f * _scale, 4.2f * _scale);
                }
            }
            else if (icon == "palette")
            {
                // Three dots: silver → gold → coral, a small cue for the score bands.
                var dots = new[]
                {
                    (startX + 4.2f * _scale, Color.FromArgb(216, 226, 240)),
                    (startX + 9.0f * _scale, Color.FromArgb(246, 200, 120)),
                    (startX + 13.8f * _scale, Color.FromArgb(255, 107, 98)),
                };
                foreach (var (dx, dotColor) in dots)
                {
                    using var dotBrush = new SolidBrush(dotColor);
                    g.FillEllipse(dotBrush, dx - 3f * _scale, cy - 3f * _scale, 6f * _scale, 6f * _scale);
                }
                using var ring = new Pen(color, Math.Max(1f, 1f * _scale));
                g.DrawEllipse(ring, startX - 1.6f * _scale, cy - 7.4f * _scale, 19.2f * _scale, 14.8f * _scale);
            }
            else
            {
                g.DrawEllipse(pen, startX + 1.2f * _scale, cy - 6f * _scale, 12f * _scale, 12f * _scale);
                g.FillPolygon(brush, new[]
                {
                    new PointF(startX + 6.2f * _scale, cy - 2.6f * _scale),
                    new PointF(startX + 10.2f * _scale, cy),
                    new PointF(startX + 6.2f * _scale, cy + 2.6f * _scale),
                });
            }
        }
        using var textBrush = new SolidBrush(color);
        using var sf = (StringFormat)StringFormat.GenericTypographic.Clone();
        sf.LineAlignment = StringAlignment.Center;
        g.DrawString(text, font, textBrush, new RectangleF(startX + iconW + gap, r.Y, textW + 4, r.Height), sf);
    }

    private NoticeInfo GetNotice()
    {
        if (_status.State == ScanState.OcrMissing)
        {
            return new NoticeInfo("danger", "缺少简体中文 OCR 语言包",
                "请在 Windows 设置 → 时间和语言 中安装中文(简体) OCR，然后重启本工具。",
                "打开语言设置", NoticeAction.OpenLanguage);
        }
        if (_status.State == ScanState.Error && (_status.Headline.Contains("无法") || _status.Headline.Contains("失败")))
        {
            return new NoticeInfo("danger", "画面读取或识别异常",
                "请改用「无边框」并关闭 HDR / 画面滤镜；仍失败时可查看日志。",
                "打开日志", NoticeAction.OpenLogs);
        }
        if (_elevationNeeded)
        {
            string detail = !string.IsNullOrEmpty(_elevationMessage)
                ? _elevationMessage
                : "原神正以管理员身份运行。建议重启本工具以稳定显示悬浮层与热键。";
            return new NoticeInfo("warm", "原神以管理员权限运行",
                detail, "以管理员身份重启", NoticeAction.Elevate);
        }
        if (!_overlayAllowed)
        {
            return new NoticeInfo("tip", "评分悬浮层已隐藏",
                "识别仍在继续；需要时可用热键或按钮重新显示评分。",
                "重新显示", NoticeAction.ToggleOverlay);
        }
        return new NoticeInfo("tip", "全屏请选择「无边框」",
            "「独占全屏」下系统不允许叠加悬浮窗；识别异常时请关闭 HDR / 画面滤镜。",
            "", NoticeAction.None);
    }

    private void DrawNotice(Graphics g)
    {
        NoticeInfo notice = GetNotice();
        var r = ToPhysical(new RectangleF(28, 538, 584, 64));
        Color fill, border, accent;
        if (notice.Kind == "warm")
        {
            fill = Color.FromArgb(247, 29, 29, 31);
            border = UiTheme.WarmBorder;
            accent = UiTheme.Gold;
        }
        else if (notice.Kind == "danger")
        {
            fill = Color.FromArgb(247, 34, 25, 29);
            border = UiTheme.RedBorder;
            accent = UiTheme.Red;
        }
        else
        {
            fill = Color.FromArgb(247, 18, 28, 42);
            border = UiTheme.Border;
            accent = UiTheme.GoldSoft;
        }
        UiTheme.FillRound(g, r, 12f * _scale, fill);
        UiTheme.StrokeRound(g, r, 12f * _scale, border, Math.Max(1f, _scale));
        UiTheme.FillRound(g, ToPhysical(new RectangleF(28, 550, 3, 40)), 1.5f * _scale, accent);

        // Small diamond icon.
        float ix = 49f * _scale, iy = 570f * _scale, ir = 5.6f * _scale;
        using (var glow = new SolidBrush(Color.FromArgb(28, accent)))
            g.FillEllipse(glow, ix - 11f * _scale, iy - 11f * _scale, 22f * _scale, 22f * _scale);
        using (var ib = new SolidBrush(accent))
        {
            g.FillPolygon(ib, new[]
            {
                new PointF(ix, iy - ir), new PointF(ix + ir * 0.82f, iy),
                new PointF(ix, iy + ir), new PointF(ix - ir * 0.82f, iy),
            });
        }

        bool hasButton = !string.IsNullOrEmpty(notice.Button);
        float textWidth = hasButton ? 356f : 528f;
        UiTheme.DrawText(g, notice.Title, F(12.3f, true), UiTheme.Text,
            ToPhysical(new RectangleF(66, 546, textWidth, 22)));
        UiTheme.DrawText(g, notice.Detail, F(10.2f), UiTheme.TextSecondary,
            ToPhysical(new RectangleF(66, 567, textWidth, 21)));

        if (hasButton)
        {
            var b = ToPhysical(new RectangleF(440, 554, 156, 32));
            bool hover = _hover == HitId.NoticeAction;
            UiTheme.FillRound(g, b, 8f * _scale, hover ? UiTheme.A(accent, 40) : UiTheme.A(accent, 16));
            UiTheme.StrokeRound(g, b, 8f * _scale, UiTheme.A(accent, hover ? 245 : 170), Math.Max(1f, _scale));
            UiTheme.DrawText(g, notice.Button, F(11f, true), hover ? UiTheme.GoldBright : UiTheme.GoldSoft,
                b, StringAlignment.Center);
        }
    }

    private void DrawFooter(Graphics g)
    {
        string left = _hotkeysRegistered
            ? "Ctrl+Alt+P 暂停 · Ctrl+Alt+H 隐藏评分 · Ctrl+Alt+O 唤起面板"
            : "全局热键被占用 · 请使用托盘菜单操作";
        UiTheme.DrawText(g, left, F(10f), UiTheme.TextDim,
            ToPhysical(new RectangleF(28, 616, 468, 22)));
        string footer = _store.Current.AutoActionEnabled
            ? $"v{AppPaths.Version} · 自动锁定/收藏已开启"
            : $"v{AppPaths.Version} · 仅读屏 · 自动操作关闭";
        UiTheme.DrawText(g, footer, F(9.8f), UiTheme.TextDim,
            ToPhysical(new RectangleF(452, 616, 160, 22)), StringAlignment.Far);
    }

    // ===================== mouse / keyboard =====================

    private HitId HitTest(Point client)
    {
        float x = client.X / _scale, y = client.Y / _scale;
        if (x >= 566 && x <= 594 && y >= 18 && y <= 46) return HitId.Min;
        // Generous hit area around the drawn X (600..628): edge clicks must
        // always close, not silently do nothing.
        if (x >= 596 && x <= 640 && y >= 10 && y <= 54) return HitId.Close;
        if (x >= 28 && x <= 204 && y >= 474 && y <= 526) return HitId.Pause;
        if (x >= 214 && x <= 358 && y >= 474 && y <= 526) return HitId.Settings;
        if (x >= 368 && x <= 500 && y >= 474 && y <= 526) return HitId.Colors;
        if (x >= 510 && x <= 612 && y >= 474 && y <= 526) return HitId.Demo;
        if (y < 68 && x < 560) return HitId.Header;
        if (x >= 440 && x <= 596 && y >= 554 && y <= 586 && !string.IsNullOrEmpty(GetNotice().Button))
            return HitId.NoticeAction;
        return HitId.None;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
        {
            Point p = Cursor.Position;
            Location = new Point(p.X - _dragOffset.X, p.Y - _dragOffset.Y);
            return;
        }
        HitId hit = HitTest(e.Location);
        Cursor = hit == HitId.None ? Cursors.Default : hit == HitId.Header ? Cursors.SizeAll : Cursors.Hand;
        if (hit != _hover)
        {
            _hover = hit;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || _cleaningUp) return;
        HitId hit = HitTest(e.Location);
        if (hit == HitId.Header)
        {
            _dragging = true;
            _dragOffset = new Point(Cursor.Position.X - Left, Cursor.Position.Y - Top);
            Capture = true;
            return;
        }
        if (hit != HitId.None)
        {
            _pressed = hit;
            Capture = true;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        if (_dragging)
        {
            _dragging = false;
            Capture = false;
            return;
        }
        HitId pressed = _pressed;
        _pressed = HitId.None;
        if (pressed != HitId.None)
        {
            Capture = false;
            Invalidate();
            if (pressed == HitId.Close || HitTest(e.Location) == pressed)
            {
                switch (pressed)
                {
                    case HitId.Min: MinimizeToTray(); break;
                    case HitId.Close: ExitApplication(); break;
                    case HitId.Pause: TogglePaused(); break;
                    case HitId.Settings: OpenSettings(); break;
                    case HitId.Colors: OpenColorSettings(); break;
                    case HitId.Demo: LaunchDemo(); break;
                    case HitId.NoticeAction: InvokeNoticeAction(); break;
                }
            }
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover != HitId.None && !_dragging)
        {
            _hover = HitId.None;
            Invalidate();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape && !_settingsOpen)
        {
            e.Handled = true;
            MinimizeToTray();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        Cleanup();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        // Closing the control panel is the app's exit action (tray Exit uses
        // the same path). Make sure the WinForms message loop terminates.
        Application.ExitThread();
    }

    private void Cleanup()
    {
        if (_cleaningUp) return;
        _cleaningUp = true;
        AppLog.Info("主窗口关闭，清理资源");
        try { UnregisterHotKeys(); } catch { }
        _topMostTimer?.Stop();
        _topMostTimer?.Dispose();
        _elevationTimer?.Stop();
        _elevationTimer?.Dispose();
        _store.Changed -= OnStoreChanged;
        try { _monitor?.Dispose(); } catch { }
        _monitor = null;
        try { _overlay?.Dispose(); } catch { }
        _overlay = null;
        _overlayShown = false;
        if (_tray != null)
        {
            _tray.Visible = false;
        }
        _tray?.Dispose();
        _tray = null;
        _trayMenu?.Dispose();
        _trayMenu = null;
        try { _activateWait?.Unregister(null); } catch { }
        _activateWait = null;
        try { _activateEvent?.Dispose(); } catch { }
        _activateEvent = null;
        _previewBadge?.Dispose();
        _previewBadge = null;
        _logo?.Dispose();
        ClearFonts();
        _ownedIcon?.Dispose();
    }
}
