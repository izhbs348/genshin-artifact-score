using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using ArtifactScore.Core;
using ArtifactScore.Native;
using Timer = System.Windows.Forms.Timer;

namespace ArtifactScore.UI;

/// <summary>
/// A borderless fullscreen mock of the Genshin artifact page. It lets the
/// complete capture → OCR → overlay pipeline be verified without touching the
/// real game, and is also a friendly interactive demo for the user.
/// </summary>
public sealed class DemoForm : Form
{
    private readonly List<Bitmap> _images;
    private int _imageIndex;
    private readonly bool _nativeSize;
    private readonly bool _stretch;
    private readonly int _exitAfterMs;
    private readonly int _cycleMs;
    private readonly string? _capturePath;
    private readonly Func<AppSettings> _settingsProvider;
    private readonly bool _verbose;

    private MonitorService? _monitor;
    private LayeredOverlayWindow? _overlay;
    private Timer? _topMostTimer;
    private Timer? _exitTimer;
    private Timer? _captureTimer;
    private Timer? _cycleTimer;
    private Rectangle _monitorRect;
    private bool _captureDone;
    private bool _closing;
    private string _lastLogState = "";
    private DateTime _shownAt;

    private const string HintTextBase = "演示模式 · 按 Esc 退出";

    public DemoForm(IReadOnlyList<string> imagePaths, bool nativeSize, bool stretch, int exitAfterMs, string? capturePath,
        int cycleMs, Func<AppSettings> settingsProvider, bool verbose)
    {
        if (imagePaths.Count == 0) throw new ArgumentException("至少需要一张演示图片", nameof(imagePaths));
        _images = imagePaths.Select(AnalysisPipeline.LoadAsArgb).ToList();
        ImagePaths = imagePaths.ToList();
        _nativeSize = nativeSize;
        _stretch = stretch;
        _exitAfterMs = exitAfterMs;
        _cycleMs = cycleMs;
        _capturePath = capturePath;
        _settingsProvider = settingsProvider;
        _verbose = verbose;

        Text = AppPaths.DisplayName + " · 演示模式";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = true;
        TopMost = true;
        KeyPreview = true;
        BackColor = Color.Black;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    public IReadOnlyList<string> ImagePaths { get; }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var screen = Screen.FromHandle(Handle);
        _monitorRect = screen.Bounds;
        Bounds = _monitorRect;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _shownAt = DateTime.Now;
        // Form.TopMost set in the constructor is not always reflected in the
        // native window style for this process. Re-assert it explicitly; the
        // demo must cover the desktop so screen capture always sees its image.
        TopMost = true;
        ReassertTopMost();
        NativeMethods.SetForegroundWindow(Handle);
        Activate();

        _overlay = new LayeredOverlayWindow();
        _monitor = new MonitorService(DemoProbe, _settingsProvider);
        _monitor.StatusChanged += OnStatusChanged;
        _monitor.OverlayChanged += OnOverlayChanged;

        _topMostTimer = new Timer { Interval = 500 };
        _topMostTimer.Tick += (_, _) =>
        {
            ReassertTopMost();
            _overlay?.ReassertTopMost();
        };
        _topMostTimer.Start();

        if (_exitAfterMs > 0)
        {
            _exitTimer = new Timer { Interval = Math.Clamp(_exitAfterMs, 1500, 3_600_000) };
            _exitTimer.Tick += (_, _) =>
            {
                _exitTimer!.Stop();
                Close();
            };
            _exitTimer.Start();
        }

        if (_cycleMs > 0 && _images.Count > 1)
        {
            _cycleTimer = new Timer { Interval = _cycleMs };
            _cycleTimer.Tick += (_, _) =>
            {
                _imageIndex = (_imageIndex + 1) % _images.Count;
                _overlay?.Hide();
                AppLog.Info($"[demo] cycle to image {_imageIndex + 1}/{_images.Count}: {ImagePaths[_imageIndex]}");
                Invalidate();
            };
            _cycleTimer.Start();
        }

        _monitor.Start();
    }

    private void ReassertTopMost()
    {
        if (!IsHandleCreated || IsDisposed) return;
        NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE |
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
    }

    private TargetProbe DemoProbe()
    {
        if (_closing || IsDisposed)
        {
            return new TargetProbe
            {
                State = ScanState.Paused,
                Headline = "演示结束",
                Detail = "",
            };
        }
        return new TargetProbe
        {
            State = ScanState.SearchingPanel,
            Headline = "演示模式",
            Detail = "",
            Target = new ScanTarget
            {
                WindowHandle = Handle,
                MonitorRect = _monitorRect,
                DisplayName = "演示模式",
                IsDemo = true,
            },
        };
    }

    private void OnStatusChanged(ScanStatus status)
    {
        if (_closing || IsDisposed) return;
        string key = status.State + "|" + status.Headline;
        if (key != _lastLogState)
        {
            _lastLogState = key;
            AppLog.Info($"[demo] {status.State}: {status.Headline} · {status.Detail}");
        }
        if (!IsHandleCreated) return;
        try
        {
            BeginInvoke(new Action(Invalidate));
        }
        catch
        {
        }
    }

    private void OnOverlayChanged(OverlayModel? model)
    {
        if (_closing || IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(new Action(() => ApplyOverlay(model)));
        }
        catch
        {
        }
    }

    private void ApplyOverlay(OverlayModel? model)
    {
        if (_closing || IsDisposed || _overlay == null) return;
        if (model == null)
        {
            _overlay.Hide();
            return;
        }

        var settings = _settingsProvider();
        var card = model.Placement.Card;
        var visual = OverlayVisual.FromScore(model.Score, settings.ShowBreakdown, OverlayVisual.MaxRowsForWidth(card.Width),
            ScoreColorPalette.ResolveColor(model.Score.RoundedTotal, settings));
        using var badge = OverlayRenderer.Render(visual, card.Width, card.Height, model.Placement.ShadowPad);
        _overlay.Update(badge, model.Placement.Window.Location);
        AppLog.Info($"[demo] overlay updated: {model.Score.ScoreText} at {model.Placement.Window}, stats={model.Stats.Count}");

        if (_capturePath != null && !_captureDone && _captureTimer == null)
        {
            _captureTimer = new Timer { Interval = 750 };
            _captureTimer.Tick += (_, _) =>
            {
                _captureTimer!.Stop();
                _captureTimer.Dispose();
                _captureTimer = null;
                CaptureDemoScreenshot();
            };
            _captureTimer.Start();
        }
        Invalidate();
    }

    private void CaptureDemoScreenshot()
    {
        if (_captureDone || _capturePath == null) return;
        _captureDone = true;
        try
        {
              // The live scanner excludes the badge from capture. For this one
              // explicit demo PNG we want it baked in, so temporarily allow it.
              _overlay?.SetCaptureExclusion(false);
              using var shot = ScreenCapture.Capture(_monitorRect, includeLayeredWindows: true);
              _overlay?.SetCaptureExclusion(true);
            ScreenCapture.MakeOpaque(shot);
            string full = Path.GetFullPath(_capturePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            shot.Save(full, ImageFormat.Png);
            AppLog.Info("[demo] screenshot saved: " + full);
        }
        catch (Exception ex)
        {
            AppLog.Error("[demo] 截图失败", ex);
        }

        if (_exitAfterMs <= 0 && !_closing)
        {
            var t = new Timer { Interval = 450 };
            t.Tick += (_, _) =>
            {
                t.Stop();
                t.Dispose();
                Close();
            };
            t.Start();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        g.Clear(Color.Black);
        Bitmap image = _images[_imageIndex];
        if (image.Width <= 0 || image.Height <= 0) return;

        Rectangle client = ClientRectangle;
        Rectangle dest;
        if (_stretch)
        {
            dest = client;
        }
        else if (_nativeSize)
        {
            dest = new Rectangle((client.Width - image.Width) / 2, (client.Height - image.Height) / 2,
                image.Width, image.Height);
        }
        else
        {
            double scale = Math.Min(client.Width / (double)image.Width, client.Height / (double)image.Height);
            int w = Math.Max(1, (int)Math.Round(image.Width * scale));
            int h = Math.Max(1, (int)Math.Round(image.Height * scale));
            dest = new Rectangle((client.Width - w) / 2, (client.Height - h) / 2, w, h);
        }

        g.CompositingMode = CompositingMode.SourceCopy;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(image, dest, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
        g.CompositingMode = CompositingMode.SourceOver;

        DrawDemoHint(g, client);
    }

    private void DrawDemoHint(Graphics g, Rectangle client)
    {
        float scale = Math.Clamp(client.Height / 1600f, 0.72f, 1.35f);
        float fontSize = 15f * scale;
        using var family = new FontFamily("Microsoft YaHei UI");
        using var font = new Font(family, fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
        string text = HintTextBase;
        if (_images.Count > 1) text = $"演示模式 {_imageIndex + 1}/{_images.Count} · 按 Esc 退出";
        if (_exitAfterMs > 0) text += $" · {Math.Ceiling(_exitAfterMs / 1000.0):0} 秒后自动退出";

        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        var size = g.MeasureString(text, font, int.MaxValue, StringFormat.GenericTypographic);
        float padX = 16f * scale;
        float padY = 8f * scale;
        float w = size.Width + padX * 2;
        float h = size.Height + padY * 2;
        var pill = new RectangleF((client.Width - w) / 2f, 18f * scale, w, h);
        using var path = RoundedRect(pill, h / 2f);
        using var fill = new SolidBrush(Color.FromArgb(226, 18, 25, 38));
        using var border = new Pen(Color.FromArgb(205, 209, 166, 96), Math.Max(1f, 1.4f * scale));
        g.FillPath(fill, path);
        g.DrawPath(border, path);
        using var brush = new SolidBrush(Color.FromArgb(247, 236, 213));
        g.DrawString(text, font, brush,
            new PointF(pill.X + padX, pill.Y + padY - size.Height * 0.06f), StringFormat.GenericTypographic);
        g.TextRenderingHint = TextRenderingHint.SystemDefault;
    }

    private static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
        path.CloseFigure();
        return path;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _closing = true;
        base.OnFormClosing(e);
        try { _monitor?.Dispose(); } catch { }
        _monitor = null;
        try { _overlay?.Dispose(); } catch { }
        _overlay = null;
        _topMostTimer?.Stop();
        _topMostTimer?.Dispose();
        _exitTimer?.Stop();
        _exitTimer?.Dispose();
        _captureTimer?.Stop();
        _captureTimer?.Dispose();
        _cycleTimer?.Stop();
        _cycleTimer?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var image in _images) image.Dispose();
        }
        base.Dispose(disposing);
    }
}
