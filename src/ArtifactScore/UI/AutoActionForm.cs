using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using ArtifactScore.Core;
using ArtifactScore.Native;

namespace ArtifactScore.UI;

/// <summary>
/// v1.2.3 optional auto lock/favorite settings. The feature is OFF by default.
/// Auto-lock and auto-favorite are independent: each can be enabled separately
/// with its own inclusive score threshold (e.g. lock at ≥ 30.0, favorite at
/// ≥ 35.0). Actual clicking happens asynchronously in AutoActionService and
/// only after re-reading the current icon states.
/// </summary>
public sealed class AutoActionForm : Form
{
    private const float LogicalW = 680f;
    private const float LogicalH = 482f;

    private enum HitId
    {
        None,
        Header,
        Close,
        LockToggle,
        FavoriteToggle,
        Cancel,
        Save,
    }

    private readonly SettingsStore _store;
    private readonly float _scale;
    private readonly Bitmap? _logo;
    private readonly TextBox _lockBox;
    private readonly TextBox _favBox;
    private bool _autoLock;
    private bool _autoFavorite;
    private bool _lockInvalid;
    private bool _favInvalid;
    private string _error = "";
    private HitId _hover = HitId.None;
    private bool _dragging;
    private Point _dragOffset;

    public AutoActionForm(SettingsStore store)
    {
        _store = store;
        _logo = UiTheme.LoadEmbeddedBitmap("ArtifactScore.app-logo.png");
        AppSettings baseline = store.Current;
        _autoLock = baseline.AutoLockEnabled;
        _autoFavorite = baseline.AutoFavoriteEnabled;

        Text = "自动锁定 / 收藏 · " + AppPaths.DisplayName;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        BackColor = UiTheme.Background;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

        var work = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        _scale = Math.Clamp(Math.Min(DeviceDpi / 96f,
            Math.Min(work.Width / (LogicalW + 24f), work.Height / (LogicalH + 24f))), 0.72f, 2.2f);
        ClientSize = new Size((int)Math.Round(LogicalW * _scale), (int)Math.Round(LogicalH * _scale));
        Region = UiTheme.CreateRoundedRegion(ClientSize.Width, ClientSize.Height, (int)Math.Round(20f * _scale));

        _lockBox = MakeThresholdBox(baseline.AutoLockThreshold, () => { _lockInvalid = false; _error = ""; }, OnLockTextChanged);
        _favBox = MakeThresholdBox(baseline.AutoFavoriteThreshold, () => { _favInvalid = false; _error = ""; }, OnFavTextChanged);
        Controls.Add(_lockBox);
        Controls.Add(_favBox);
        ApplyFieldBounds();
    }

    private TextBox MakeThresholdBox(double value, Action onFocusOrLeave, Action onChanged)
    {
        var box = new TextBox
        {
            BorderStyle = BorderStyle.None,
            AutoSize = false,
            BackColor = UiTheme.Field,
            ForeColor = UiTheme.Text,
            Font = UiTheme.Font(15f * _scale, true, true),
            TextAlign = HorizontalAlignment.Center,
            MaxLength = 7,
            Text = FormatThreshold(value),
            ShortcutsEnabled = true,
        };
        box.Enter += (_, _) => Invalidate();
        box.Leave += (_, _) =>
        {
            NormalizeThresholdText(box);
            Invalidate();
        };
        box.TextChanged += (_, _) => onChanged();
        box.KeyDown += InputKeyDown;
        return box;
    }

    private void OnLockTextChanged()
    {
        _lockInvalid = false;
        _error = "";
        Invalidate();
    }

    private void OnFavTextChanged()
    {
        _favInvalid = false;
        _error = "";
        Invalidate();
    }

    private static string FormatThreshold(double value) =>
        Math.Round(value, 1, MidpointRounding.AwayFromZero).ToString("0.0", CultureInfo.InvariantCulture);

    private static bool TryReadBox(TextBox box, out double value)
    {
        value = 0;
        string raw = box.Text.Trim().Replace('，', '.').Replace(',', '.');
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
            double.IsNaN(value) || double.IsInfinity(value) ||
            value < AutoActionPolicy.MinThreshold || value > AutoActionPolicy.MaxThreshold)
            return false;
        value = Math.Round(value, 1, MidpointRounding.AwayFromZero);
        return true;
    }

    private static void NormalizeThresholdText(TextBox box)
    {
        if (TryReadBox(box, out double value) && box.Text.Trim() != FormatThreshold(value))
            box.Text = FormatThreshold(value);
    }

    private void ApplyFieldBounds()
    {
        foreach (var (box, x) in new[] { (_lockBox, 108f), (_favBox, 434f) })
        {
            var field = new RectangleF(x, 200, 92, 34);
            var phys = ToPhysical(field);
            box.Bounds = Rectangle.Round(new RectangleF(phys.X + 7f * _scale, phys.Y + 4f * _scale,
                phys.Width - 14f * _scale, phys.Height - 8f * _scale));
        }
    }

    private void InputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            CancelDialog();
        }
        else if (e.KeyCode == Keys.Enter)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            TrySave();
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
        var area = (Owner != null ? Screen.FromHandle(Owner.Handle) : Screen.PrimaryScreen)?.WorkingArea
                   ?? new Rectangle(0, 0, 1920, 1080);
        int x, y;
        if (Owner != null && Owner.Visible)
        {
            x = Owner.Left + (Owner.Width - Width) / 2;
            y = Owner.Top + (Owner.Height - Height) / 2;
        }
        else
        {
            x = area.Left + (area.Width - Width) / 2;
            y = area.Top + (area.Height - Height) / 2;
        }
        x = Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - Width));
        y = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - Height));
        Location = new Point(x, y);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        NativeMethods.SetForegroundWindow(Handle);
        Activate();
        ActiveControl = null;
        Invalidate();
    }

    // ===================== validation / save =====================

    private void TrySave()
    {
        bool lockOk = TryReadBox(_lockBox, out double lockThreshold);
        bool favOk = TryReadBox(_favBox, out double favThreshold);
        // A disabled action's threshold is irrelevant: only enabled actions need
        // a valid number, so an emptied disabled field never blocks saving.
        _lockInvalid = _autoLock && !lockOk;
        _favInvalid = _autoFavorite && !favOk;
        if (_lockInvalid || _favInvalid)
        {
            _error = "锁定/收藏阈值需为 0–9999 的数字（最多 1 位小数），按界面显示的 1 位小数比较";
            Invalidate();
            return;
        }
        var settings = _store.Current;
        settings.AutoLockEnabled = _autoLock;
        settings.AutoLockThreshold = lockOk ? lockThreshold : settings.AutoLockThreshold;
        settings.AutoFavoriteEnabled = _autoFavorite;
        settings.AutoFavoriteThreshold = favOk ? favThreshold : settings.AutoFavoriteThreshold;
        _store.Save(settings);
        DialogResult = DialogResult.OK;
        Close();
    }

    private void CancelDialog()
    {
        DialogResult = DialogResult.Cancel;
        Close();
    }

    // ===================== hit testing / mouse =====================

    private HitId HitTest(Point client)
    {
        float x = client.X / _scale, y = client.Y / _scale;
        if (x >= 620 && x <= 656 && y >= 16 && y <= 52) return HitId.Close;
        if (y >= 418 && y <= 462)
        {
            if (x >= 392 && x <= 512) return HitId.Cancel;
            if (x >= 524 && x <= 656) return HitId.Save;
        }
        if (y >= 148 && y <= 292)
        {
            if (x >= 24 && x <= 330) return HitId.LockToggle;
            if (x >= 350 && x <= 656) return HitId.FavoriteToggle;
        }
        if (y < 62 && x < 620) return HitId.Header;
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
        if (e.Button != MouseButtons.Left) return;
        HitId hit = HitTest(e.Location);
        if (hit == HitId.Header)
        {
            _dragging = true;
            _dragOffset = new Point(Cursor.Position.X - Left, Cursor.Position.Y - Top);
            Capture = true;
            return;
        }
        if (hit == HitId.None)
        {
            ActiveControl = null;
            return;
        }
        if (hit == HitId.Close) CancelDialog();
        else if (hit == HitId.Cancel) CancelDialog();
        else if (hit == HitId.Save) TrySave();
        else if (hit == HitId.LockToggle)
        {
            _autoLock = !_autoLock;
            _error = "";
            Invalidate();
        }
        else if (hit == HitId.FavoriteToggle)
        {
            _autoFavorite = !_autoFavorite;
            _error = "";
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragging)
        {
            _dragging = false;
            Capture = false;
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover != HitId.None)
        {
            _hover = HitId.None;
            Invalidate();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            CancelDialog();
        }
    }

    // ===================== paint =====================

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;

        using (var bg = new LinearGradientBrush(new RectangleF(0, 0, ClientSize.Width, ClientSize.Height),
                   UiTheme.BackgroundTop, UiTheme.Background, 90f))
            g.FillRectangle(bg, ClientRectangle);
        using (var edge = new Pen(UiTheme.Border, Math.Max(1f, _scale)))
            g.DrawRectangle(edge, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);

        if (_logo != null)
        {
            var lr = ToPhysical(new RectangleF(24, 14, 34, 34));
            g.DrawImage(_logo, lr.X, lr.Y, lr.Width, lr.Height);
        }
        UiTheme.DrawText(g, "自动锁定 / 收藏", UiTheme.Font(20f * _scale, true), UiTheme.Text,
            ToPhysical(new RectangleF(68, 11, 400, 30)), vAlign: StringAlignment.Center);
        UiTheme.DrawText(g, "锁定与收藏各自独立设阈值 · 可选功能 · 默认关闭", UiTheme.Font(10.8f * _scale),
            UiTheme.TextMuted, ToPhysical(new RectangleF(69, 38, 530, 18)));
        DrawWindowClose(g);

        DrawIntro(g);
        DrawActionCards(g);
        DrawNotes(g);
        DrawMessage(g);
        DrawFooterButtons(g);
    }

    private void DrawIntro(Graphics g)
    {
        var r = ToPhysical(new RectangleF(24, 70, 632, 66));
        UiTheme.FillRound(g, r, 12f * _scale, Color.FromArgb(242, 23, 34, 51));
        UiTheme.StrokeRound(g, r, 12f * _scale, Color.FromArgb(190, 62, 79, 104), Math.Max(1f, _scale));
        UiTheme.FillRound(g, ToPhysical(new RectangleF(24, 82, 3.5f, 42)), 1.8f * _scale, UiTheme.Gold);
        UiTheme.DrawText(g, "它做什么", UiTheme.Font(11.2f * _scale, true), UiTheme.GoldBright,
            ToPhysical(new RectangleF(40, 76, 300, 22)));
        UiTheme.DrawText(g, "分数达到各自阈值时，自动点击当前圣遗物详情里的锁定 / 收藏按钮。",
            UiTheme.Font(11f * _scale, true), UiTheme.Text, ToPhysical(new RectangleF(40, 99, 600, 22)));
        UiTheme.DrawText(g, "例如锁定 ≥ 30.0、收藏 ≥ 35.0；点击前先读状态，已锁定 / 已收藏绝不会再点。",
            UiTheme.Font(10f * _scale), UiTheme.TextSecondary, ToPhysical(new RectangleF(40, 119, 600, 18)));
    }

    private void DrawActionCards(Graphics g)
    {
        DrawActionCard(g, HitId.LockToggle, new RectangleF(24, 148, 306, 144), _autoLock,
            "自动锁定", "未锁定时点击锁定图标；已锁定不重复点击。", "橙色实心锁 = 已锁定；灰色开锁 = 未锁定",
            _lockBox, _lockInvalid, 108f, "锁");
        DrawActionCard(g, HitId.FavoriteToggle, new RectangleF(350, 148, 306, 144), _autoFavorite,
            "自动收藏", "未收藏时点击星标；已收藏不重复点击。", "黄色实心星 = 已收藏；灰色星 = 未收藏",
            _favBox, _favInvalid, 434f, "藏");
    }

    private void DrawActionCard(Graphics g, HitId id, RectangleF logical, bool selected, string title,
        string line1, string line2, TextBox box, bool invalid, float fieldX, string _)
    {
        var r = ToPhysical(logical);
        bool hover = _hover == id;
        UiTheme.FillRound(g, r, 12f * _scale, hover ? UiTheme.SurfaceHigh : UiTheme.Surface);
        UiTheme.StrokeRound(g, r, 12f * _scale,
            selected ? UiTheme.Gold : hover ? UiTheme.GoldSoft : UiTheme.BorderSoft, Math.Max(1f, _scale));

        var cb = ToPhysical(new RectangleF(logical.X + 16, logical.Y + 16, 24, 24));
        UiTheme.FillRound(g, cb, 7f * _scale, selected ? UiTheme.Gold : UiTheme.Field);
        UiTheme.StrokeRound(g, cb, 7f * _scale, selected ? UiTheme.GoldBright : UiTheme.Border, Math.Max(1.2f, _scale));
        if (selected)
        {
            using var pen = new Pen(Color.FromArgb(38, 28, 12), Math.Max(2f, 2.2f * _scale))
            {
                StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round,
            };
            g.DrawLines(pen, new[]
            {
                ToPhysical(new PointF(logical.X + 22, logical.Y + 28)),
                ToPhysical(new PointF(logical.X + 27, logical.Y + 33)),
                ToPhysical(new PointF(logical.X + 36, logical.Y + 23)),
            });
        }
        UiTheme.DrawText(g, title, UiTheme.Font(14f * _scale, true), selected ? UiTheme.GoldBright : UiTheme.Text,
            ToPhysical(new RectangleF(logical.X + 50, logical.Y + 14, 200, 26)));
        UiTheme.DrawText(g, selected ? "已启用" : "未启用", UiTheme.Font(9.8f * _scale, true),
            selected ? UiTheme.GoldSoft : UiTheme.TextDim,
            ToPhysical(new RectangleF(logical.X + 220, logical.Y + 18, 70, 18)), StringAlignment.Far);

        UiTheme.DrawText(g, "分数 ≥", UiTheme.Font(11.5f * _scale, true), UiTheme.TextSecondary,
            ToPhysical(new RectangleF(logical.X + 16, logical.Y + 60, 62, 22)));
        var field = ToPhysical(new RectangleF(fieldX, 200, 92, 34));
        UiTheme.FillRound(g, field, 8f * _scale, UiTheme.Field);
        UiTheme.StrokeRound(g, field, 8f * _scale,
            invalid ? UiTheme.Red : box.Focused ? UiTheme.Gold : selected ? UiTheme.Border : UiTheme.BorderSoft,
            Math.Max(1f, _scale));
        UiTheme.DrawText(g, "分时触发", UiTheme.Font(11.5f * _scale, true), UiTheme.TextSecondary,
            ToPhysical(new RectangleF(fieldX + 102, logical.Y + 60, 90, 22)));

        UiTheme.DrawText(g, line1, UiTheme.Font(10f * _scale), UiTheme.TextSecondary,
            ToPhysical(new RectangleF(logical.X + 16, logical.Y + 94, logical.Width - 30, 18)));
        UiTheme.DrawText(g, line2, UiTheme.Font(9.6f * _scale), UiTheme.TextDim,
            ToPhysical(new RectangleF(logical.X + 16, logical.Y + 113, logical.Width - 30, 18)));
    }

    private void DrawNotes(Graphics g)
    {
        var r = ToPhysical(new RectangleF(24, 304, 632, 74));
        UiTheme.FillRound(g, r, 12f * _scale, Color.FromArgb(242, 22, 31, 46));
        UiTheme.StrokeRound(g, r, 12f * _scale, UiTheme.BorderSoft, Math.Max(1f, _scale));
        UiTheme.FillRound(g, ToPhysical(new RectangleF(24, 316, 3.5f, 50)), 1.8f * _scale, UiTheme.GoldSoft);
        UiTheme.DrawText(g, "只在原神前台、识别稳定且分数达到对应阈值时执行；同一件圣遗物只处理一次。",
            UiTheme.Font(10f * _scale), UiTheme.TextSecondary, ToPhysical(new RectangleF(40, 312, 600, 18)));
        UiTheme.DrawText(g, "需要本工具以管理员身份运行；执行时会短暂移动鼠标并点击游戏内按钮。",
            UiTheme.Font(10f * _scale), UiTheme.TextSecondary, ToPhysical(new RectangleF(40, 331, 600, 18)));
        UiTheme.DrawText(g, "自动操作在独立后台线程运行，不阻塞、不延长分数检测（OCR 主循环不变）。",
            UiTheme.Font(10f * _scale), UiTheme.TextSecondary, ToPhysical(new RectangleF(40, 350, 600, 18)));
    }

    private void DrawMessage(Graphics g)
    {
        if (!string.IsNullOrEmpty(_error))
        {
            UiTheme.DrawText(g, "！ " + _error, UiTheme.Font(10f * _scale, true), UiTheme.Red,
                ToPhysical(new RectangleF(24, 386, 632, 22)), ellipsis: true);
            return;
        }
        if (!GameLocator.IsCurrentProcessElevated())
        {
            UiTheme.DrawText(g, "提示：当前本工具不是管理员权限；若原神以管理员运行，自动点击会被跳过，建议以管理员身份重启。",
                UiTheme.Font(9.6f * _scale), UiTheme.GoldSoft,
                ToPhysical(new RectangleF(24, 386, 632, 22)), ellipsis: true);
            return;
        }
        var current = new AppSettings
        {
            AutoLockEnabled = _autoLock,
            AutoLockThreshold = TryReadBox(_lockBox, out double lt) ? lt : 40.0,
            AutoFavoriteEnabled = _autoFavorite,
            AutoFavoriteThreshold = TryReadBox(_favBox, out double ft) ? ft : 40.0,
        };
        string hint = current.AutoActionEnabled
            ? $"已启用：{AutoActionPolicy.Describe(current)}；保存后立即生效。"
            : "当前未启用：勾选「自动锁定」和/或「自动收藏」并保存后才生效；两项都不勾选即完全关闭。";
        UiTheme.DrawText(g, hint, UiTheme.Font(9.8f * _scale), UiTheme.TextDim,
            ToPhysical(new RectangleF(24, 386, 632, 22)), ellipsis: true);
    }

    private void DrawWindowClose(Graphics g)
    {
        bool hover = _hover == HitId.Close;
        var r = ToPhysical(new RectangleF(620, 16, 36, 36));
        if (hover) UiTheme.FillRound(g, r, 10f * _scale, UiTheme.SurfaceHigh);
        using var pen = new Pen(hover ? UiTheme.Text : UiTheme.TextMuted, Math.Max(1.6f, 1.6f * _scale));
        float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, d = 5.2f * _scale;
        g.DrawLine(pen, cx - d, cy - d, cx + d, cy + d);
        g.DrawLine(pen, cx + d, cy - d, cx - d, cy + d);
    }

    private void DrawFooterButtons(Graphics g)
    {
        DrawFooterButton(g, HitId.Cancel, new RectangleF(392, 418, 120, 44), "取消", false);
        DrawFooterButton(g, HitId.Save, new RectangleF(524, 418, 132, 44), "保存设置", true);
    }

    private void DrawFooterButton(Graphics g, HitId id, RectangleF logical, string text, bool primary)
    {
        var r = ToPhysical(logical);
        bool hover = _hover == id;
        if (primary)
        {
            using var fill = new LinearGradientBrush(r, hover ? Color.FromArgb(255, 227, 167) : Color.FromArgb(247, 212, 148),
                hover ? Color.FromArgb(228, 178, 99) : Color.FromArgb(211, 163, 87), 90f);
            using var path = UiTheme.RoundRect(r, 11f * _scale);
            g.FillPath(fill, path);
            if (hover) UiTheme.StrokeRound(g, r, 11f * _scale, UiTheme.GoldBright, Math.Max(1.2f, _scale));
            UiTheme.DrawText(g, text, UiTheme.Font(13.5f * _scale, true), Color.FromArgb(43, 31, 14), r, StringAlignment.Center);
        }
        else
        {
            UiTheme.FillRound(g, r, 11f * _scale, hover ? UiTheme.SurfaceHigh : UiTheme.Surface);
            UiTheme.StrokeRound(g, r, 11f * _scale, hover ? UiTheme.Gold : UiTheme.Border, Math.Max(1f, _scale));
            UiTheme.DrawText(g, text, UiTheme.Font(13f * _scale, true), hover ? UiTheme.GoldBright : UiTheme.TextSecondary, r, StringAlignment.Center);
        }
    }

    private RectangleF ToPhysical(RectangleF r) => new(r.X * _scale, r.Y * _scale, r.Width * _scale, r.Height * _scale);
    private PointF ToPhysical(PointF p) => new(p.X * _scale, p.Y * _scale);

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _lockBox.Dispose();
        _favBox.Dispose();
        _logo?.Dispose();
        base.OnFormClosed(e);
    }
}
