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
    public const double RoiBottom = 0.335;

    public const double CardLeft = 0.655;
    public const double CardRightMargin = 0.030;
    public const double CardTop = 0.100;
    public const double CardHeight = 0.234;

    public const double OcrUpscale = 2.0;
    public const double OcrFallbackUpscale = 1.5;

    public static Rectangle SubstatRoi(Rectangle panel)
    {
        int x = panel.Left + (int)Math.Round(RoiLeft * panel.Width);
        int y = panel.Top + (int)Math.Round(RoiTop * panel.Height);
        int right = panel.Left + (int)Math.Round(RoiRight * panel.Width);
        int bottom = panel.Top + (int)Math.Round(RoiBottom * panel.Height);
        return Rectangle.FromLTRB(x, y, right, bottom);
    }
}
