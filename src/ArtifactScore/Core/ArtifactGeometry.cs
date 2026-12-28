using System.Drawing;

namespace ArtifactScore.Core;

/// <summary>
/// All values are fractions of the detected cream detail-panel rectangle.
/// They came from pixel measurements of the 2559x1599 reference and the OCR lab.
/// </summary>
public static class ArtifactGeometry
{
    // The OCR crop deliberately ends at 0.62 of the panel: the longest substat
    // line ends around 0.555, while our score badge starts at 0.655. This keeps
    // the overlay (and its shadow) completely out of the OCR input.
    public const double RoiLeft = 0.040;
    public const double RoiTop = 0.100;
    public const double RoiRight = 0.620;
    /// <summary>
    /// Legacy height-based bottom (kept for reference). Real 5-star artifacts can
    /// have shorter detail panels (shorter set descriptions), so the bottom of the
    /// cream panel is NOT a stable anchor for the substat rows.
    /// </summary>
    public const double RoiBottom = 0.335;
    /// <summary>
    /// v1.2.1: the 4-row substat area is anchored to the panel TOP and scales
    /// with the UI width (same 655 px panel width at 2560×1600 even when the
    /// panel height varies from ~829 to ~901 px). 0.48 × 655 = 314 px covers
    /// row 4 (bottom ≈ 832 px from screen top / 294 px from panel top) with a
    /// comfortable margin; it can just touch the set name (top ≈ 853.5 px) on
    /// some layouts, which is handled by SubstatFrameParser.ParseAllowTrailingProse.
    /// Previously 0.335 × 829 = 278 px cut row 4 off, so the last substat
    /// vanished and e.g. Crit DMG +28.0% produced a 0.0 score.
    /// </summary>
    public const double RoiBottomFromWidth = 0.48;

    public const double CardLeft = 0.655;
    public const double CardRightMargin = 0.030;
    // Legacy height-based placement (panel height varies with set-description length).
    public const double CardTop = 0.100;
    public const double CardHeight = 0.234;
    // v1.2.1: anchor card vertical geometry to panel WIDTH (i.e. the UI scale)
    // so artifacts with a shorter detail panel keep the exact same 206×211 card
    // as taller ones instead of shrinking to 206×194 / moving up. Reference:
    // top offset 90 px / 655 = 0.1374; height 211 px / 655 = 0.3221.
    public const double CardTopFromWidth = 0.1374;
    public const double CardHeightFromWidth = 0.3221;
    // v1.2.2: inventory card top is anchored to the OCR-measured first substat
    // row instead of the cream-panel top. Reference: first row top 642.5 px,
    // card top 628 px → gap 14.5 px = 0.0221 × 655. If a new UI banner (e.g.
    // "祝圣之霜定义") pushes the cream body and the substats down, the card
    // follows the substats instead of drifting relative to them.
    public const double CardTopOffsetFromWidth = 0.0221;

    public const double OcrUpscale = 2.0;
    public const double OcrFallbackUpscale = 1.5;

    // v1.2.2: generous block fallback. It starts at the cream-body top (which
    // may be just below the purple "祝圣之霜定义" banner) and ends just below
    // the green set-name line, excluding the set-bonus prose. This lets the
    // block parser see the "+20" row, all substat rows and the set name even
    // when the tight ROI is off by a row or the panel has an extra banner.
    public const double BlockRoiTopFromWidth = 0.010;
    public const double BlockRoiBottomFromWidth = 0.540;

    public static Rectangle SubstatRoi(Rectangle panel)
    {
        int x = panel.Left + (int)Math.Round(RoiLeft * panel.Width);
        int y = panel.Top + (int)Math.Round(RoiTop * panel.Height);
        int right = panel.Left + (int)Math.Round(RoiRight * panel.Width);
        int bottom = panel.Top + (int)Math.Round(RoiBottomFromWidth * panel.Width);
        // Guard against pathological panels; for real layouts this is a no-op.
        bottom = Math.Clamp(bottom, Math.Min(panel.Bottom, y + 24), panel.Bottom);
        return Rectangle.FromLTRB(x, y, right, bottom);
    }

    public static Rectangle SubstatBlockRoi(Rectangle panel)
    {
        int x = panel.Left + (int)Math.Round(RoiLeft * panel.Width);
        int y = panel.Top + (int)Math.Round(BlockRoiTopFromWidth * panel.Width);
        int right = panel.Left + (int)Math.Round(RoiRight * panel.Width);
        int bottom = panel.Top + (int)Math.Round(BlockRoiBottomFromWidth * panel.Width);
        bottom = Math.Clamp(bottom, Math.Min(panel.Bottom, y + 24), panel.Bottom);
        return Rectangle.FromLTRB(x, y, right, bottom);
    }
}
