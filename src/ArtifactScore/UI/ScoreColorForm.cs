using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using ArtifactScore.Core;
using ArtifactScore.Native;

namespace ArtifactScore.UI;

/// <summary>
/// Score-band colour editor (v1.2.0). Four ordered bands: band 1 starts at 0
/// (fixed), bands 2-4 have editable lower bounds; each band picks one base
/// colour that is rendered as a glossy gradient on the big score digits.
/// </summary>
public sealed class ScoreColorForm : Form
{
    private const float LogicalW = 680f;
    private const float LogicalH = 690f;

    private enum HitId
    {
        None,
        Header,
        Close,
        Reset,
        Cancel,
        Save,
        Checkbox,
        Swatch,
    }

    private readonly SettingsStore _store;
    private readonly IReadOnlyList<SubstatReading> _sampleStats;
    private readonly IReadOnlyDictionary<StatKey, double>? _previewWeights;
    private readonly bool? _previewShowBreakdown;
    private readonly float _scale;
    private readonly Bitmap? _logo;
    private readonly Color[] _tierColors = new Color[ScoreColorPalette.TierCount];
    private readonly TextBox?[] _thresholdBoxes = new TextBox?[ScoreColorPalette.TierCount];
    private readonly TextBox?[] _hexBoxes = new TextBox?[ScoreColorPalette.TierCount];
    private readonly bool[] _hexInvalid = new bool[ScoreColorPalette.TierCount];
    private readonly RectangleF[] _swatchRects = new RectangleF[ScoreColorPalette.TierCount];
    private double[] _previewThresholds = ScoreColorPalette.DefaultThresholds.ToArray();
    private bool _enabled;
    private string _error = "";
    private Bitmap? _previewCard;
    private string _previewScoreText = "—";
    private Color _previewColor = ScoreColorPalette.DefaultGold;
    private int _previewTier = -1;
    private bool _previewCardShowsBreakdown;
    private HitId _hover = HitId.None;
    private int _hoverSwatch = -1;
    private bool _dragging;
    private Point _dragOffset;

    public ScoreColorForm(SettingsStore store, IReadOnlyList<SubstatReading>? sampleStats = null,
        IReadOnlyDictionary<StatKey, double>? previewWeights = null, bool? previewShowBreakdown = null)
    {
        _store = store;
        _sampleStats = sampleStats is { Count: > 0 } ? sampleStats : SampleArtifact.ReferenceStats();
        _previewWeights = previewWeights;
        _previewShowBreakdown = previewShowBreakdown;
        _logo = UiTheme.LoadEmbeddedBitmap("ArtifactScore.app-logo.png");
        AppSettings baseline = store.Current;
        _enabled = baseline.ColorScoreByRange;
        var tiers = ScoreColorPalette.NormalizeTiers(baseline.ScoreColorTiers);
        for (int i = 0; i < ScoreColorPalette.TierCount; i++)
        {
            _previewThresholds[i] = tiers[i].Min;
            _tierColors[i] = ScoreColorPalette.TryParseHex(tiers[i].Color, out Color c) ? c : ScoreColorPalette.DefaultGold;
        }

        Text = "数字颜色 · " + AppPaths.DisplayName;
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
        // Avoid an arbitrary threshold textbox showing a blue selection on open.
        ActiveControl = null;
        Invalidate();
    }

    // ===================== fields =====================

    private void BuildFields()
    {
        for (int i = 1; i < ScoreColorPalette.TierCount; i++)
        {
            int index = i;
            var box = MakeBox(ScoreColorPalette.FormatThreshold(_previewThresholds[i]), HorizontalAlignment.Right, 5);
            box.Enter += (_, _) => Invalidate();
            box.Leave += (_, _) => Invalidate();
            box.TextChanged += (_, _) => OnThresholdEdited();
            box.KeyDown += InputKeyDown;
            _thresholdBoxes[index] = box;
            Controls.Add(box);
        }

        for (int i = 0; i < ScoreColorPalette.TierCount; i++)
        {
            int index = i;
            var box = MakeBox(ScoreColorPalette.ToHex(_tierColors[i]), HorizontalAlignment.Left, 7);
            box.Enter += (_, _) => Invalidate();
            box.Leave += (_, _) => Invalidate();
            box.TextChanged += (_, _) => OnHexEdited(index);
            box.KeyDown += InputKeyDown;
            _hexBoxes[index] = box;
            Controls.Add(box);
        }
        ApplyFieldBounds();
    }

    private TextBox MakeBox(string text, HorizontalAlignment align, int maxLength)
    {
        return new TextBox
        {
            BorderStyle = BorderStyle.None,
            AutoSize = false,
            BackColor = UiTheme.Field,
            ForeColor = UiTheme.Text,
            Font = UiTheme.Font(13.2f * _scale, true, true),
            TextAlign = align,
            MaxLength = maxLength,
            Text = text,
            ShortcutsEnabled = true,
        };
    }

    private static float RowY(int index) => 152f + index * 58f;

    private void ApplyFieldBounds()
    {
        for (int i = 1; i < ScoreColorPalette.TierCount; i++)
        {
            if (_thresholdBoxes[i] is not TextBox box) continue;
            var field = new RectangleF(126f, RowY(i) + 11f, 66f, 28f);
            var phys = ToPhysical(field);
            box.Bounds = Rectangle.Round(new RectangleF(phys.X + 6f * _scale, phys.Y + 4f * _scale,
                phys.Width - 12f * _scale, phys.Height - 8f * _scale));
        }
        for (int i = 0; i < ScoreColorPalette.TierCount; i++)
        {
            if (_hexBoxes[i] is not TextBox box) continue;
            var field = new RectangleF(512f, RowY(i) + 11f, 112f, 28f);
            var phys = ToPhysical(field);
            box.Bounds = Rectangle.Round(new RectangleF(phys.X + 10f * _scale, phys.Y + 4f * _scale,
                phys.Width - 20f * _scale, phys.Height - 8f * _scale));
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

    // ===================== input handling =====================

    private bool ReadThresholds(out double[] values)
    {
        values = new double[ScoreColorPalette.TierCount];
        values[0] = 0;
        for (int i = 1; i < ScoreColorPalette.TierCount; i++)
        {
            string raw = _thresholdBoxes[i]?.Text.Trim().Replace('，', '.').Replace(',', '.') ?? "";
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ||
                double.IsNaN(v) || double.IsInfinity(v) || v < 0 || v > ScoreColorPalette.MaxThreshold)
                return false;
            values[i] = Math.Round(v, 1, MidpointRounding.AwayFromZero);
        }
        for (int i = 1; i < ScoreColorPalette.TierCount; i++)
            if (values[i] <= values[i - 1]) return false;
        return true;
    }

    private List<ScoreColorTier> ReadTiersForPreview()
    {
        var tiers = new List<ScoreColorTier>(ScoreColorPalette.TierCount);
        for (int i = 0; i < ScoreColorPalette.TierCount; i++)
        {
            string hex = _hexBoxes[i]?.Text.Trim() ?? "";
            string color = ScoreColorPalette.TryParseHex(hex, out Color parsed)
                ? ScoreColorPalette.ToHex(parsed)
                : ScoreColorPalette.ToHex(_tierColors[i]);
            tiers.Add(new ScoreColorTier { Min = _previewThresholds[i], Color = color });
        }
        return tiers;
    }

    private void OnThresholdEdited()
    {
        _error = "";
        UpdatePreview();
        Invalidate();
    }

    private void OnHexEdited(int index)
    {
        string raw = _hexBoxes[index]?.Text.Trim() ?? "";
        if (ScoreColorPalette.TryParseHex(raw, out Color c))
        {
            _tierColors[index] = c;
            _hexInvalid[index] = false;
        }
        else
        {
            _hexInvalid[index] = true;
        }
        _error = "";
        UpdatePreview();
        Invalidate();
    }

    private void UpdatePreview()
    {
        if (ReadThresholds(out double[] values)) _previewThresholds = values;
        var tiers = ReadTiersForPreview();
        var weights = _previewWeights ?? _store.Current.WeightMap;
        var score = Scoring.Compute(_sampleStats, weights);
        _previewScoreText = score.ScoreText;
        _previewColor = ScoreColorPalette.ResolveColor(score.RoundedTotal, _enabled, tiers);
        _previewTier = _enabled ? ScoreColorPalette.FindTierIndex(score.RoundedTotal, tiers) : -1;
        bool show = _previewShowBreakdown ?? _store.Current.ShowBreakdown;
        _previewCardShowsBreakdown = show;
        int cardW = 152, cardH = 158, pad = 6;
        var visual = OverlayVisual.FromScore(score, show, OverlayVisual.MaxRowsForWidth(cardW), _previewColor);
        _previewCard?.Dispose();
        _previewCard = OverlayRenderer.Render(visual, cardW, cardH, pad);
    }

    private void ResetDefaults()
    {
        _enabled = true;
        var defaults = ScoreColorPalette.CreateDefaultTiers();
        for (int i = 0; i < ScoreColorPalette.TierCount; i++)
        {
            _tierColors[i] = ScoreColorPalette.TryParseHex(defaults[i].Color, out Color c) ? c : ScoreColorPalette.DefaultGold;
            _hexInvalid[i] = false;
            if (i > 0 && _thresholdBoxes[i] is TextBox tb)
                tb.Text = ScoreColorPalette.FormatThreshold(defaults[i].Min);
            if (_hexBoxes[i] is TextBox hb)
                hb.Text = ScoreColorPalette.ToHex(_tierColors[i]);
        }
        _previewThresholds = defaults.Select(t => t.Min).ToArray();
        _error = "";
        UpdatePreview();
        Invalidate();
    }

    private void TrySave()
    {
        if (!ReadThresholds(out double[] values))
        {
            _error = "分数下限需为 0–9999 的数字，且第 2–4 档必须依次增大（第 1 档固定从 0 分起）";
            Invalidate();
            return;
        }
        var tiers = new List<ScoreColorTier>(ScoreColorPalette.TierCount);
        for (int i = 0; i < ScoreColorPalette.TierCount; i++)
        {
            string raw = _hexBoxes[i]?.Text.Trim() ?? "";
            if (!ScoreColorPalette.TryParseHex(raw, out Color c))
            {
                _error = $"第 {i + 1} 档的颜色格式应为 #RRGGBB（例如 #F6C878）";
                _hexInvalid[i] = true;
                Invalidate();
                return;
            }
            _tierColors[i] = c;
            tiers.Add(new ScoreColorTier { Min = values[i], Color = ScoreColorPalette.ToHex(c) });
        }
        var settings = _store.Current;
        settings.ColorScoreByRange = _enabled;
        settings.ScoreColorTiers = tiers;
        _store.Save(settings);
        DialogResult = DialogResult.OK;
        Close();
    }

    private void CancelDialog()
    {
        DialogResult = DialogResult.Cancel;
        Close();
    }

    private void OpenColorPicker(int index)
    {
        using var dialog = new ColorDialog
        {
            Color = _tierColors[index],
            FullOpen = true,
            AnyColor = true,
            AllowFullOpen = true,
            SolidColorOnly = false,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _tierColors[index] = dialog.Color;
        _hexInvalid[index] = false;
        if (_hexBoxes[index] is TextBox box) box.Text = ScoreColorPalette.ToHex(dialog.Color);
        _error = "";
        UpdatePreview();
        Invalidate();
    }

    // ===================== hit testing / mouse =====================

    private int SwatchAt(Point client)
    {
        float x = client.X / _scale, y = client.Y / _scale;
        for (int i = 0; i < ScoreColorPalette.TierCount; i++)
        {
            var r = _swatchRects[i];
            if (x >= r.Left - 4 && x <= r.Right + 4 && y >= r.Top - 4 && y <= r.Bottom + 4) return i;
        }
        return -1;
    }

    private HitId HitTest(Point client)
    {
        float x = client.X / _scale, y = client.Y / _scale;
        if (x >= 620 && x <= 656 && y >= 16 && y <= 52) return HitId.Close;
        if (y >= LogicalH - 68 && y <= LogicalH - 24)
        {
            if (x >= 24 && x <= 174) return HitId.Reset;
            if (x >= 392 && x <= 512) return HitId.Cancel;
            if (x >= 524 && x <= 656) return HitId.Save;
        }
        if (x >= 24 && x <= 440 && y >= 74 && y <= 108) return HitId.Checkbox;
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
        int sw = SwatchAt(e.Location);
        HitId hit = sw >= 0 ? HitId.Swatch : HitTest(e.Location);
        Cursor = hit == HitId.None ? Cursors.Default : hit == HitId.Header ? Cursors.SizeAll : Cursors.Hand;
        if (hit != _hover || sw != _hoverSwatch)
        {
            _hover = hit;
            _hoverSwatch = sw;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        int sw = SwatchAt(e.Location);
        if (sw >= 0)
        {
            OpenColorPicker(sw);
            return;
        }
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
        else if (hit == HitId.Cancel) CancelDialog();
        else if (hit == HitId.Save) TrySave();
        else if (hit == HitId.Checkbox)
        {
            _enabled = !_enabled;
            _error = "";
            UpdatePreview();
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
        if (_hover != HitId.None || _hoverSwatch >= 0)
        {
            _hover = HitId.None;
            _hoverSwatch = -1;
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

        // Header
        if (_logo != null)
        {
            var lr = ToPhysical(new RectangleF(24, 14, 34, 34));
            g.DrawImage(_logo, lr.X, lr.Y, lr.Width, lr.Height);
        }
        UiTheme.DrawText(g, "数字颜色", UiTheme.Font(20f * _scale, true), UiTheme.Text,
            ToPhysical(new RectangleF(68, 11, 360, 30)), vAlign: StringAlignment.Center);
        UiTheme.DrawText(g, "按分数区间改变大数字颜色 · 区间下限可自由调整", UiTheme.Font(10.8f * _scale), UiTheme.TextMuted,
            ToPhysical(new RectangleF(69, 38, 520, 18)));
        DrawWindowClose(g);

        DrawEnableRow(g);
        DrawSectionTitle(g);
        DrawTierRows(g);
        DrawPreviewPanel(g);

        if (!string.IsNullOrEmpty(_error))
            UiTheme.DrawText(g, "！ " + _error, UiTheme.Font(10.8f * _scale, true), UiTheme.Red,
                ToPhysical(new RectangleF(24, 586, 632, 24)));
        else
            UiTheme.DrawText(g, "点击色块用系统取色器选色，或直接输入 #RRGGBB；从下限起生效（含），到下一档前为止。",
                UiTheme.Font(10.3f * _scale), UiTheme.TextDim, ToPhysical(new RectangleF(24, 587, 632, 22)));

        DrawFooterButtons(g);
    }

    private RectangleF ToPhysical(RectangleF r) =>
        new(r.X * _scale, r.Y * _scale, r.Width * _scale, r.Height * _scale);

    private PointF ToPhysical(PointF p) => new(p.X * _scale, p.Y * _scale);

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

    private void DrawEnableRow(Graphics g)
    {
        var box = ToPhysical(new RectangleF(24, 80, 22, 22));
        UiTheme.FillRound(g, box, 6f * _scale, _enabled ? UiTheme.Gold : UiTheme.Field);
        UiTheme.StrokeRound(g, box, 6f * _scale, _enabled ? UiTheme.GoldBright : UiTheme.Border, Math.Max(1.2f, _scale));
        if (_enabled)
        {
            using var pen = new Pen(Color.FromArgb(38, 28, 12), Math.Max(2f, 2.1f * _scale))
            {
                StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round,
            };
            g.DrawLines(pen, new[]
            {
                ToPhysical(new PointF(29, 91)), ToPhysical(new PointF(34, 96)), ToPhysical(new PointF(42, 86)),
            });
        }
        UiTheme.DrawText(g, "启用分数区间数字颜色", UiTheme.Font(13f * _scale, true), UiTheme.Text,
            ToPhysical(new RectangleF(56, 76, 320, 26)));
        UiTheme.DrawText(g, "关闭后大数字固定为默认金色（不影响权重设置）", UiTheme.Font(10f * _scale), UiTheme.TextDim,
            ToPhysical(new RectangleF(56, 99, 360, 18)));
        UiTheme.DrawText(g, _enabled ? "区间变色：已启用" : "区间变色：已关闭",
            UiTheme.Font(10f * _scale, true), _enabled ? UiTheme.GoldSoft : UiTheme.TextDim,
            ToPhysical(new RectangleF(452, 82, 204, 22)), StringAlignment.Far);
    }

    private void DrawSectionTitle(Graphics g)
    {
        UiTheme.DrawText(g, "分数区间与数字颜色", UiTheme.Font(12.5f * _scale, true), UiTheme.Text,
            ToPhysical(new RectangleF(24, 124, 200, 20)));
        UiTheme.DrawText(g, "第 1 档固定从 0 分起 · 其余下限可改", UiTheme.Font(10.2f * _scale), UiTheme.TextDim,
            ToPhysical(new RectangleF(378, 126, 278, 18)), StringAlignment.Far);
    }

    private void DrawTierRows(Graphics g)
    {
        bool thresholdsValid = ReadThresholds(out double[] thresholds);
        for (int i = 0; i < ScoreColorPalette.TierCount; i++)
        {
            float ry = RowY(i);
            var row = ToPhysical(new RectangleF(24, ry, 632, 50));
            bool hoveringSwatch = _hoverSwatch == i;
            UiTheme.FillRound(g, row, 11f * _scale, hoveringSwatch ? UiTheme.SurfaceHigh : UiTheme.Surface);
            UiTheme.StrokeRound(g, row, 11f * _scale, hoveringSwatch ? UiTheme.Gold : UiTheme.BorderSoft, Math.Max(1f, _scale));

            // tier marker dot
            var dc = ToPhysical(new PointF(39, ry + 25));
            float dr = 5f * _scale;
            using (var db = new SolidBrush(_tierColors[i])) g.FillEllipse(db, dc.X - dr, dc.Y - dr, dr * 2, dr * 2);
            using (var dp = new Pen(Color.FromArgb(200, 255, 255, 255), Math.Max(1f, _scale))) g.DrawEllipse(dp, dc.X - dr, dc.Y - dr, dr * 2, dr * 2);

            UiTheme.DrawText(g, $"第 {i + 1} 档", UiTheme.Font(11.5f * _scale, true), UiTheme.TextSecondary,
                ToPhysical(new RectangleF(50, ry + 14, 60, 22)));

            // lower bound
            UiTheme.DrawText(g, "≥", UiTheme.Font(11.5f * _scale, true), UiTheme.TextDim,
                ToPhysical(new RectangleF(110, ry + 15, 16, 20)), StringAlignment.Center);
            var boundField = ToPhysical(new RectangleF(126, ry + 11, 66, 28));
            UiTheme.FillRound(g, boundField, 8f * _scale, UiTheme.Field);
            bool boundFocused = i > 0 && _thresholdBoxes[i]?.Focused == true;
            UiTheme.StrokeRound(g, boundField, 8f * _scale,
                i == 0 ? UiTheme.BorderSoft : boundFocused ? UiTheme.Gold : UiTheme.Border, Math.Max(1f, _scale));
            if (i == 0)
            {
                UiTheme.DrawText(g, "0.0", UiTheme.Font(13f * _scale, true, true), UiTheme.TextSecondary,
                    ToPhysical(new RectangleF(126, ry + 11, 66, 28)), StringAlignment.Center);
            }
            UiTheme.DrawText(g, "分起", UiTheme.Font(10.5f * _scale), i == 0 ? UiTheme.TextDim : UiTheme.TextMuted,
                ToPhysical(new RectangleF(198, ry + 15, 40, 20)));

            // computed band
            string rangeText = thresholdsValid ? ScoreColorPalette.DescribeBand(i, thresholds) : "—";
            UiTheme.DrawText(g, rangeText, UiTheme.Font(11.5f * _scale), thresholdsValid ? UiTheme.TextSecondary : UiTheme.Red,
                ToPhysical(new RectangleF(246, ry + 15, 208, 20)));

            // colour swatch
            var sw = ToPhysical(new RectangleF(466, ry + 10, 38, 30));
            _swatchRects[i] = new RectangleF(466, ry + 10, 38, 30);
            UiTheme.FillRound(g, sw, 8f * _scale, _tierColors[i]);
            UiTheme.StrokeRound(g, sw, 8f * _scale,
                hoveringSwatch ? UiTheme.GoldBright : Color.FromArgb(150, 255, 255, 255), Math.Max(1.2f, 1.3f * _scale));
            // tiny dropdown cue in the swatch corner
            using (var cue = new SolidBrush(Color.FromArgb(190, 20, 20, 20)))
                g.FillPolygon(cue, new[]
                {
                    ToPhysical(new PointF(492, ry + 32)), ToPhysical(new PointF(498, ry + 32)), ToPhysical(new PointF(495, ry + 36)),
                });

            // hex field
            var hexField = ToPhysical(new RectangleF(512, ry + 11, 112, 28));
            UiTheme.FillRound(g, hexField, 8f * _scale, UiTheme.Field);
            bool hexFocused = _hexBoxes[i]?.Focused == true;
            var hexBorder = _hexInvalid[i] ? UiTheme.Red : hexFocused ? UiTheme.Gold : UiTheme.Border;
            UiTheme.StrokeRound(g, hexField, 8f * _scale, hexBorder, Math.Max(1f, _scale));
        }
    }

    private void DrawPreviewPanel(Graphics g)
    {
        var panel = ToPhysical(new RectangleF(24, 390, 632, 188));
        using (var fill = new LinearGradientBrush(panel, Color.FromArgb(250, 20, 29, 44), Color.FromArgb(250, 13, 20, 31), 90f))
        using (var path = UiTheme.RoundRect(panel, 13f * _scale))
            g.FillPath(fill, path);
        UiTheme.StrokeRound(g, panel, 13f * _scale, UiTheme.BorderSoft, Math.Max(1f, _scale));
        UiTheme.FillRound(g, ToPhysical(new RectangleF(24, 404, 3.5f, 44)), 1.8f * _scale, UiTheme.Gold);

        UiTheme.DrawText(g, "实时效果预览", UiTheme.Font(10.3f * _scale, true), UiTheme.TextDim,
            ToPhysical(new RectangleF(40, 400, 200, 18)));
        UiTheme.DrawText(g, "当前圣遗物试算", UiTheme.Font(10.5f * _scale), UiTheme.TextMuted,
            ToPhysical(new RectangleF(40, 422, 200, 18)));

        // Big score preview in the resolved band colour.
        using (var scoreFont = UiTheme.Font(42f * _scale, true, true))
        {
            float numW = UiTheme.MeasureText(g, _previewScoreText, scoreFont).Width;
            UiTheme.DrawText(g, _previewScoreText, scoreFont, _previewColor,
                ToPhysical(new RectangleF(40, 438, 190, 56)), StringAlignment.Near, StringAlignment.Center);
            UiTheme.DrawText(g, "分", UiTheme.Font(14f * _scale, true), _previewColor,
                new RectangleF(ToPhysical(new RectangleF(40, 438, 190, 56)).X + numW + 5f * _scale,
                    ToPhysical(new RectangleF(40, 438, 190, 56)).Y, 100 * _scale, 56f * _scale),
                StringAlignment.Near, StringAlignment.Center);
        }

        string tierText;
        if (!_enabled) tierText = "未启用区间变色 · 使用默认金色";
        else if (_previewTier >= 0) tierText = $"命中：第 {_previewTier + 1} 档 · {ColorName(_previewTier, _previewColor)}";
        else tierText = "未命中任何区间 · 使用默认金色";
        UiTheme.DrawText(g, tierText, UiTheme.Font(11.8f * _scale, true), _enabled ? UiTheme.Text : UiTheme.TextSecondary,
            ToPhysical(new RectangleF(40, 498, 410, 22)));

        if (_enabled && _previewTier >= 0)
            UiTheme.DrawText(g, "区间：" + ScoreColorPalette.DescribeBand(_previewTier, _previewThresholds) +
                               " · 基准色 " + ScoreColorPalette.ToHex(_previewColor),
                UiTheme.Font(10.4f * _scale), UiTheme.TextMuted, ToPhysical(new RectangleF(40, 520, 420, 20)));

        UiTheme.DrawText(g, "修改区间或颜色立即预览；点击「保存颜色」后应用到悬浮层。",
            UiTheme.Font(10f * _scale), UiTheme.TextDim, ToPhysical(new RectangleF(40, 546, 420, 20)));

        if (_previewCard != null)
            g.DrawImage(_previewCard, ToPhysical(new RectangleF(476, 398, 164, 168)));
    }

    private static string ColorName(int tierIndex, Color color)
    {
        string hex = ScoreColorPalette.ToHex(color);
        for (int i = 0; i < ScoreColorPalette.DefaultColors.Count; i++)
            if (string.Equals(ScoreColorPalette.DefaultColors[i], hex, StringComparison.OrdinalIgnoreCase))
                return ScoreColorPalette.DefaultColorNames[i];
        return "自定义颜色";
    }

    private void DrawFooterButtons(Graphics g)
    {
        DrawFooterButton(g, HitId.Reset, new RectangleF(24, 622, 150, 44), "恢复默认颜色", false);
        DrawFooterButton(g, HitId.Cancel, new RectangleF(392, 622, 120, 44), "取消", false);
        DrawFooterButton(g, HitId.Save, new RectangleF(524, 622, 132, 44), "保存颜色", true);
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
        foreach (var box in _thresholdBoxes) box?.Dispose();
        foreach (var box in _hexBoxes) box?.Dispose();
        _previewCard?.Dispose();
        _previewCard = null;
        _logo?.Dispose();
        base.OnFormClosed(e);
    }
}
