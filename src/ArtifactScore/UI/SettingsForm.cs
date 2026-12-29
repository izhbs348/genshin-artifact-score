using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using ArtifactScore.Core;
using ArtifactScore.Native;

namespace ArtifactScore.UI;

/// <summary>
/// Weight editor. Every substat has its own configurable weight; the preview
/// updates live while typing. The default is the user's requested crit formula.
/// </summary>
public sealed class SettingsForm : Form
{
    private const float LogicalW = 680f;
    private const float LogicalH = 654f;
    private const float RowH = 44f;

    private enum HitId
    {
        None,
        Header,
        Close,
        Reset,
        Colors,
        Auto,
        Cancel,
        Save,
        Checkbox,
        WeightRow,
    }

    private readonly SettingsStore _store;
    private readonly IReadOnlyList<SubstatReading> _sampleStats;
    private readonly AppSettings _baseline;
    private readonly float _scale;
    private readonly Dictionary<StatKey, TextBox> _boxes = new();
    private readonly Dictionary<StatKey, RectangleF> _fieldRects = new();
    private readonly Dictionary<StatKey, RectangleF> _rowRects = new();
    private readonly List<StatDefinition> _percentDefs;
    private readonly List<StatDefinition> _flatDefs;
    private readonly Bitmap? _logo;
    private bool _showBreakdown;
    private string _error = "";
    private bool _previewValid = true;
    private string _previewText = "";
    private double _previewScore;
    private HitId _hover = HitId.None;
    private bool _dragging;
    private Point _dragOffset;
    private StatKey? _focusedKey;

    public SettingsForm(SettingsStore store, IReadOnlyList<SubstatReading>? sampleStats = null)
    {
        _store = store;
        _baseline = store.Current;
        _sampleStats = sampleStats is { Count: > 0 } ? sampleStats : SampleArtifact.ReferenceStats();
        _percentDefs = StatCatalog.Group(StatCatalog.PercentGroup).ToList();
        _flatDefs = StatCatalog.Group(StatCatalog.FlatGroup).ToList();
        _showBreakdown = _baseline.ShowBreakdown;
        _logo = UiTheme.LoadEmbeddedBitmap("ArtifactScore.app-logo.png");

        Text = "计分规则 · " + AppPaths.DisplayName;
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
        _scale = Math.Clamp(Math.Min(DeviceDpi / 96f, Math.Min(work.Width / (LogicalW + 24f), work.Height / (LogicalH + 24f))), 0.72f, 2.2f);
        ClientSize = new Size((int)Math.Round(LogicalW * _scale), (int)Math.Round(LogicalH * _scale));
        Region = UiTheme.CreateRoundedRegion(ClientSize.Width, ClientSize.Height, (int)Math.Round(20f * _scale));
        BuildFields();
        UpdatePreview();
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
        var screen = Owner != null ? Screen.FromHandle(Owner.Handle) : Screen.PrimaryScreen;
        Rectangle area = (Owner != null ? Screen.FromHandle(Owner.Handle) : screen)?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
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
        if (_boxes.TryGetValue(StatKey.CritRate, out var first))
        {
            first.Focus();
            first.Select(first.Text.Length, 0);
        }
    }

    private void BuildFields()
    {
        foreach (var def in _percentDefs.Concat(_flatDefs))
        {
            string initial = FormatWeight(_baseline.Weights.GetValueOrDefault(def.Key.ToString(), 0));
            var box = new TextBox
            {
                BorderStyle = BorderStyle.None,
                AutoSize = false,
                BackColor = UiTheme.Field,
                ForeColor = UiTheme.Text,
                Font = UiTheme.Font(15.5f * _scale, true, true),
                TextAlign = HorizontalAlignment.Right,
                MaxLength = 7,
                Text = initial,
                TabIndex = _boxes.Count,
                ShortcutsEnabled = true,
            };
            box.Enter += (_, _) =>
            {
                _focusedKey = def.Key;
                Invalidate();
            };
            box.Leave += (_, _) =>
            {
                if (_focusedKey == def.Key) _focusedKey = null;
                Invalidate();
            };
            box.TextChanged += (_, _) => OnWeightEdited();
            box.KeyDown += (_, ev) =>
            {
                if (ev.KeyCode == Keys.Escape)
                {
                    ev.Handled = true;
                    ev.SuppressKeyPress = true;
                    CancelDialog();
                }
                else if (ev.KeyCode == Keys.Enter)
                {
                    ev.Handled = true;
                    ev.SuppressKeyPress = true;
                    TrySave();
                }
            };
            _boxes[def.Key] = box;
            Controls.Add(box);
        }
        ApplyFieldBounds();
    }

    private void ApplyFieldBounds()
    {
        foreach (var def in _percentDefs.Concat(_flatDefs))
        {
            var row = GetRowRect(def);
            _rowRects[def.Key] = row;
            var field = new RectangleF(row.Right - 12f - 96f, row.Y + (RowH - 32f) / 2f, 96f, 32f);
            _fieldRects[def.Key] = field;
            if (_boxes.TryGetValue(def.Key, out var box))
            {
                var phys = ToPhysical(field);
                var inset = new RectangleF(phys.X + 8f * _scale, phys.Y + 4f * _scale,
                    phys.Width - 16f * _scale, phys.Height - 8f * _scale);
                box.Bounds = Rectangle.Round(inset);
            }
        }
    }

    private RectangleF GetRowRect(StatDefinition def)
    {
        bool percent = def.Group == StatCatalog.PercentGroup;
        var list = percent ? _percentDefs : _flatDefs;
        int index = list.IndexOf(def);
        int col = index % 2;
        int row = index / 2;
        float startY = percent ? 168f : 358f;
        float x = 24f + col * (310f + 12f);
        float y = startY + row * 52f;
        return new RectangleF(x, y, 310f, RowH);
    }

    private RectangleF ToPhysical(RectangleF logical)
    {
        return new RectangleF(logical.X * _scale, logical.Y * _scale, logical.Width * _scale, logical.Height * _scale);
    }

    private PointF ToPhysical(PointF logical)
    {
        return new PointF(logical.X * _scale, logical.Y * _scale);
    }

    private RectangleF ToLogical(PointF physical)
    {
        return new RectangleF(physical.X / _scale, physical.Y / _scale, 0, 0);
    }

    private (string? weights, bool valid, string error) ReadWeights()
    {
        var dict = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var def in _percentDefs.Concat(_flatDefs))
        {
            string raw = _boxes[def.Key].Text.Trim().Replace('，', '.').Replace(',', '.');
            if (raw.Length == 0 || !double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
                double.IsNaN(value) || double.IsInfinity(value) || value < 0 || value > 100)
            {
                return (null, false, $"{def.WeightName} 的权重需要填写 0～100 的数字");
            }
            dict[def.Key.ToString()] = Math.Round(value, 3, MidpointRounding.AwayFromZero);
        }
        return (null, true, "");
    }

    private void OnWeightEdited()
    {
        _error = "";
        UpdatePreview();
        Invalidate();
    }

    private void OpenColorDialog()
    {
        Dictionary<StatKey, double>? previewWeights = null;
        var read = ReadWeights();
        if (read.valid)
        {
            previewWeights = new Dictionary<StatKey, double>();
            foreach (var def in StatCatalog.All)
            {
                string raw = _boxes[def.Key].Text.Trim().Replace('，', '.').Replace(',', '.');
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                    previewWeights[def.Key] = v;
            }
        }
        using var dialog = new ScoreColorForm(_store, _sampleStats, previewWeights, _showBreakdown);
        dialog.ShowDialog(this);
        _error = "";
        UpdatePreview();
        Invalidate();
    }

    private void OpenAutoDialog()
    {
        using var dialog = new AutoActionForm(_store);
        dialog.ShowDialog(this);
        _error = "";
        Invalidate();
    }

    private void UpdatePreview()
    {
        var weights = new Dictionary<StatKey, double>();
        bool valid = true;
        foreach (var def in StatCatalog.All)
        {
            string raw = _boxes[def.Key].Text.Trim().Replace('，', '.').Replace(',', '.');
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
                double.IsNaN(value) || double.IsInfinity(value) || value < 0 || value > 100)
            {
                valid = false;
                break;
            }
            weights[def.Key] = value;
        }
        _previewValid = valid;
        if (!valid)
        {
            _previewText = "请输入 0～100 之间的有效数字";
            return;
        }
        ScoreResult score = Scoring.Compute(_sampleStats, weights);
        var counted = score.Items.Where(i => i.Counts).OrderByDescending(i => i.Points).ToList();
        if (counted.Count == 0)
        {
            _previewScore = 0;
            _previewText = "当前权重下所有词条均不计分，总分为 0.0 分";
            return;
        }
        var terms = counted.Take(4).Select(i => $"{StatCatalog.Get(i.Reading.Key).ShortName} {Scoring.FormatPoints(i.Points)}").ToList();
        if (counted.Count > 4) terms.Add($"其余 {counted.Count - 4} 项");
        _previewText = string.Join(" + ", terms) + $" = {score.ScoreText} 分";
        _previewScore = score.RoundedTotal;
    }

    private void ResetDefaults()
    {
        foreach (var def in StatCatalog.All)
        {
            if (_boxes.TryGetValue(def.Key, out var box))
                box.Text = FormatWeight(ScoringDefaults.Weights[def.Key]);
        }
        _showBreakdown = true;
        _error = "";
        UpdatePreview();
        Invalidate();
        if (_boxes.TryGetValue(StatKey.CritRate, out var first)) first.Focus();
    }

    private static string FormatWeight(double value)
    {
        return Math.Round(value, 3, MidpointRounding.AwayFromZero).ToString("0.0##", CultureInfo.InvariantCulture);
    }

    private void TrySave()
    {
        var read = ReadWeights();
        if (!read.valid)
        {
            _error = read.error;
            Invalidate();
            return;
        }
        var settings = _store.Current;
        settings.ShowBreakdown = _showBreakdown;
        foreach (var def in StatCatalog.All)
        {
            string raw = _boxes[def.Key].Text.Trim().Replace('，', '.').Replace(',', '.');
            double value = double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture);
            settings.Weights[def.Key.ToString()] = Math.Round(value, 3, MidpointRounding.AwayFromZero);
        }
        _store.Save(settings);
        DialogResult = DialogResult.OK;
        Close();
    }

    private void CancelDialog()
    {
        DialogResult = DialogResult.Cancel;
        Close();
    }

    private HitId HitTest(Point client)
    {
        float x = client.X / _scale;
        float y = client.Y / _scale;
        if (x >= 620 && x <= 656 && y >= 16 && y <= 52) return HitId.Close;
        if (y >= LogicalH - 64 && y <= LogicalH - 20)
        {
            if (x >= 24 && x <= 134) return HitId.Reset;
            if (x >= 142 && x <= 292) return HitId.Colors;
            if (x >= 300 && x <= 450) return HitId.Auto;
            if (x >= 458 && x <= 546) return HitId.Cancel;
            if (x >= 554 && x <= 656) return HitId.Save;
        }
        if (x >= 24 && x <= 430 && y >= 470 && y <= 497) return HitId.Checkbox;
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
        Cursor = hit == HitId.None || hit == HitId.WeightRow ? Cursors.Default :
            hit == HitId.Header ? Cursors.SizeAll : Cursors.Hand;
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
        else if (hit == HitId.Reset) ResetDefaults();
        else if (hit == HitId.Colors) OpenColorDialog();
        else if (hit == HitId.Auto) OpenAutoDialog();
        else if (hit == HitId.Cancel) CancelDialog();
        else if (hit == HitId.Save) TrySave();
        else if (hit == HitId.Checkbox)
        {
            _showBreakdown = !_showBreakdown;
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
        using (var edge = new Pen(UiTheme.Border, Math.Max(1f, _scale)))
        {
            g.DrawRectangle(edge, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        // Header
        if (_logo != null)
        {
            var lr = ToPhysical(new RectangleF(24, 14, 34, 34));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(_logo, lr.X, lr.Y, lr.Width, lr.Height);
        }
        UiTheme.DrawText(g, "计分规则", UiTheme.Font(20f * _scale, true), UiTheme.Text,
            ToPhysical(new RectangleF(68, 11, 360, 30)), vAlign: StringAlignment.Center);
        UiTheme.DrawText(g, "每个词条独立权重 · 数字颜色/区间可调 · 自动锁定/收藏可选", UiTheme.Font(10.8f * _scale), UiTheme.TextMuted,
            ToPhysical(new RectangleF(69, 38, 400, 18)));
        DrawWindowClose(g);

        // Intro card
        var intro = ToPhysical(new RectangleF(24, 70, 632, 64));
        UiTheme.FillRound(g, intro, 12f * _scale, Color.FromArgb(242, 23, 34, 51));
        UiTheme.StrokeRound(g, intro, 12f * _scale, Color.FromArgb(190, 62, 79, 104), Math.Max(1f, _scale));
        UiTheme.FillRound(g, ToPhysical(new RectangleF(24, 82, 3.5f, 40)), 1.8f * _scale, UiTheme.Gold);
        UiTheme.DrawText(g, "默认评分：暴击率×2、暴伤×1、充能×0.25、攻击%×0.5、精通×0.25、攻击(数值)×0.05。",
            UiTheme.Font(11.5f * _scale, true), UiTheme.GoldBright, ToPhysical(new RectangleF(40, 78, 600, 23)));
        UiTheme.DrawText(g, "所有词条可自由调整；填 0 表示不计分。默认数字颜色区间：0 / 35 / 40 / 45 分。",
            UiTheme.Font(10.5f * _scale), UiTheme.TextSecondary, ToPhysical(new RectangleF(40, 101, 600, 21)));

        // Group titles
        DrawGroupTitle(g, "百分比词条", "按每 1% 记分", 140);
        DrawGroupTitle(g, "数值词条", "按每 1 点记分", 330);

        DrawWeightRows(g, _percentDefs);
        DrawWeightRows(g, _flatDefs);

        DrawCheckbox(g);
        DrawPreview(g);

        // Error or hint line
        if (!string.IsNullOrEmpty(_error))
        {
            UiTheme.DrawText(g, "！ " + _error, UiTheme.Font(10.8f * _scale, true), UiTheme.Red,
                ToPhysical(new RectangleF(24, 555, 632, 24)));
        }
        else
        {
            UiTheme.DrawText(g, "权重与数字颜色均保存在本机；点击「保存设置」后立即应用到悬浮窗与预览。",
                UiTheme.Font(10.5f * _scale), UiTheme.TextDim, ToPhysical(new RectangleF(24, 557, 632, 22)));
        }

        DrawFooterButtons(g);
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

    private void DrawGroupTitle(Graphics g, string title, string hint, float y)
    {
        UiTheme.DrawText(g, title, UiTheme.Font(12.5f * _scale, true), UiTheme.Text,
            ToPhysical(new RectangleF(24, y, 150, 20)));
        UiTheme.DrawText(g, hint, UiTheme.Font(10.2f * _scale), UiTheme.TextDim,
            ToPhysical(new RectangleF(104, y + 2, 240, 18)));
        using var pen = new Pen(UiTheme.BorderSoft, Math.Max(1f, _scale));
        g.DrawLine(pen, ToPhysical(new PointF(206, y + 10)).X, ToPhysical(new PointF(206, y + 10)).Y,
            ToPhysical(new PointF(656, y + 10)).X, ToPhysical(new PointF(656, y + 10)).Y);
    }

    private void DrawWeightRows(Graphics g, List<StatDefinition> defs)
    {
        foreach (var def in defs)
        {
            var row = _rowRects[def.Key];
            var rowPhys = ToPhysical(row);
            bool focused = _focusedKey == def.Key;
            UiTheme.FillRound(g, rowPhys, 11f * _scale, UiTheme.Surface);
            UiTheme.StrokeRound(g, rowPhys, 11f * _scale, focused ? UiTheme.Gold : UiTheme.BorderSoft, Math.Max(1f, _scale));

            UiTheme.DrawText(g, def.WeightName, UiTheme.Font(13.5f * _scale, true), UiTheme.Text,
                ToPhysical(new RectangleF(row.X + 14, row.Y + 5, row.Width - 118, 21)));
            string hint = def.IsPercent ? "每 1% 记分" : "每 1 点记分";
            UiTheme.DrawText(g, hint, UiTheme.Font(9.5f * _scale), UiTheme.TextDim,
                ToPhysical(new RectangleF(row.X + 14, row.Y + 24, row.Width - 118, 16)));

            var field = _fieldRects[def.Key];
            var fp = ToPhysical(field);
            UiTheme.FillRound(g, fp, 8f * _scale, UiTheme.Field);
            UiTheme.StrokeRound(g, fp, 8f * _scale, focused ? UiTheme.Gold : UiTheme.Border, Math.Max(1f, _scale));
            string suffix = def.IsPercent ? "%" : "";
            if (suffix.Length > 0)
            {
                UiTheme.DrawText(g, suffix, UiTheme.Font(11f * _scale, false, true), UiTheme.TextMuted,
                    ToPhysical(new RectangleF(field.X + 10, field.Y + 6, 18, 20)), StringAlignment.Near);
            }
        }
    }

    private void DrawCheckbox(Graphics g)
    {
        var box = ToPhysical(new RectangleF(24, 472, 22, 22));
        UiTheme.FillRound(g, box, 6f * _scale, _showBreakdown ? UiTheme.Gold : UiTheme.Field);
        UiTheme.StrokeRound(g, box, 6f * _scale, _showBreakdown ? UiTheme.GoldBright : UiTheme.Border, Math.Max(1.2f, _scale));
        if (_showBreakdown)
        {
            using var pen = new Pen(Color.FromArgb(38, 28, 12), Math.Max(2f, 2.1f * _scale))
            {
                StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round,
            };
            PointF p1 = ToPhysical(new PointF(29, 483));
            PointF p2 = ToPhysical(new PointF(34, 488));
            PointF p3 = ToPhysical(new PointF(42, 478));
            g.DrawLines(pen, new[] { p1, p2, p3 });
        }
        UiTheme.DrawText(g, "在评分悬浮层中显示计分明细", UiTheme.Font(13f * _scale, true), UiTheme.Text,
            ToPhysical(new RectangleF(56, 470, 320, 26)));
        UiTheme.DrawText(g, "关闭后悬浮窗只显示总分", UiTheme.Font(10f * _scale), UiTheme.TextDim,
            ToPhysical(new RectangleF(56, 491, 360, 18)));
        UiTheme.DrawText(g, _hover == HitId.Checkbox ? "点击切换" : "", UiTheme.Font(9.8f * _scale), UiTheme.TextDim,
            ToPhysical(new RectangleF(520, 474, 136, 20)), StringAlignment.Far);
    }

    private void DrawPreview(Graphics g)
    {
        var r = ToPhysical(new RectangleF(24, 512, 632, 40));
        UiTheme.FillRound(g, r, 10f * _scale, Color.FromArgb(210, 18, 27, 41));
        UiTheme.StrokeRound(g, r, 10f * _scale, UiTheme.BorderSoft, Math.Max(1f, _scale));
        UiTheme.DrawText(g, "按当前权重试算", UiTheme.Font(9.8f * _scale, true), UiTheme.TextDim,
            ToPhysical(new RectangleF(38, 516, 140, 18)));
        UiTheme.DrawText(g, _previewText, UiTheme.Font(12f * _scale, true, false), _previewValid ? UiTheme.GoldBright : UiTheme.Red,
            ToPhysical(new RectangleF(38, 531, 602, 18)), ellipsis: true);
    }

    private void DrawFooterButtons(Graphics g)
    {
        DrawFooterButton(g, HitId.Reset, new RectangleF(24, 590, 110, 44), "恢复默认", false);
        DrawFooterButton(g, HitId.Colors, new RectangleF(142, 590, 150, 44), "数字颜色…", false);
        DrawFooterButton(g, HitId.Auto, new RectangleF(300, 590, 150, 44), "自动操作…", false);
        DrawFooterButton(g, HitId.Cancel, new RectangleF(458, 590, 88, 44), "取消", false);
        DrawFooterButton(g, HitId.Save, new RectangleF(554, 590, 102, 44), "保存设置", true);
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

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        foreach (var box in _boxes.Values) box.Dispose();
        _boxes.Clear();
        _logo?.Dispose();
        base.OnFormClosed(e);
    }
}
