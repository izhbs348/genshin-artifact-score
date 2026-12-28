using System.Drawing;

namespace ArtifactScore.Core;

/// <summary>Detected in-game lock/favorite button positions and states.</summary>
public sealed record AutoActionVisualState(
    Rectangle LockSample,
    Rectangle FavoriteSample,
    Point LockClick,
    Point FavoriteClick,
    bool Locked,
    bool Favorited,
    double LockDarkFraction,
    double FavoriteDarkFraction);

/// <summary>
/// Geometry of the two icon buttons shown on the artifact detail panel:
/// the inventory cream panel has them at the top-right of the cream body
/// (aligned with the "+20" row); the character artifacts page has them above
/// the main-stat row at the right edge. Fractions/offsets were calibrated from
/// real 2560×1600 frames and verified against the 16:9 / 16:10 / 4K derived
/// character images (see analysis/auto-action/).
/// </summary>
public static class AutoActionGeometry
{
    // Inventory: panel.Width is the UI scale. Real 2560×1600 frame (panel 657 wide):
    // lock center (2262, 637.5), favorite center (2336, 637.5) → fractions below.
    public const double InventoryLockCenterX = 0.790;
    public const double InventoryFavoriteCenterX = 0.905;
    public const double InventoryCenterY = 0.064;
    public const double InventorySampleSize = 0.060;

    // Character: reference block = (1965, 471, 290×165); icon centers at
    // (2406, 250.5) and (2470, 250.5) → offsets +441 / +505 and −220.5 px at a
    // 165 px 4-line block height (uiScale = blockHeight / 165).
    public const double CharacterReferenceBlockHeight = 165.0;
    public const double CharacterLockOffsetX = 441.0;
    public const double CharacterFavoriteOffsetX = 505.0;
    public const double CharacterOffsetY = -220.5;
    public const double CharacterSampleSize = 30.0;

    public static bool TryGetButtons(
        Rectangle screen,
        ArtifactScreenMode mode,
        Rectangle panel,
        RectangleF substatBlock,
        IReadOnlyList<SubstatReading> stats,
        out Point lockClick,
        out Point favoriteClick,
        out Rectangle lockSample,
        out Rectangle favoriteSample)
    {
        lockClick = favoriteClick = Point.Empty;
        lockSample = favoriteSample = Rectangle.Empty;
        int lockCx, favCx, cy, side;

        if (mode == ArtifactScreenMode.Inventory)
        {
            if (panel.Width < 120 || panel.Height < 160) return false;
            double w = panel.Width;
            lockCx = panel.Left + (int)Math.Round(InventoryLockCenterX * w);
            favCx = panel.Left + (int)Math.Round(InventoryFavoriteCenterX * w);
            cy = panel.Top + (int)Math.Round(InventoryCenterY * w);
            side = Math.Max(10, (int)Math.Round(InventorySampleSize * w));
        }
        else
        {
            if (stats.Count == 0 || substatBlock.Width <= 0 || substatBlock.Height <= 0) return false;
            double ui = Math.Clamp(CharacterGeometry.EstimateFourLineBlockHeight(stats) / CharacterReferenceBlockHeight, 0.35, 2.4);
            lockCx = (int)Math.Round(substatBlock.Left + CharacterLockOffsetX * ui);
            favCx = (int)Math.Round(substatBlock.Left + CharacterFavoriteOffsetX * ui);
            cy = (int)Math.Round(substatBlock.Top + CharacterOffsetY * ui);
            side = Math.Max(8, (int)Math.Round(CharacterSampleSize * ui));
        }

        lockClick = new Point(lockCx, cy);
        favoriteClick = new Point(favCx, cy);
        lockSample = Centered(lockCx, cy, side);
        favoriteSample = Centered(favCx, cy, side);

        bool inside = screen.Contains(lockSample) && screen.Contains(favoriteSample) &&
                      screen.Contains(lockClick) && screen.Contains(favoriteClick);
        return inside;
    }

    private static Rectangle Centered(int cx, int cy, int side)
    {
        side = Math.Max(2, side);
        int half = side / 2;
        return new Rectangle(cx - half, cy - half, side, side);
    }
}

/// <summary>
/// Reads the active/inactive state of the lock and favorite icon buttons.
/// Active buttons have a dark slate background (#495366-ish); inactive buttons
/// are light beige (#F3EFEA-ish). Sampling the dark-pixel fraction inside a
/// box inset from the button edges is independent of the glyph shape and of
/// small geometry errors: measured 0.54–0.74 active vs 0.00 inactive on real
/// frames/crops, so 0.30 separates them with a wide margin.
/// </summary>
public static class AutoActionDetector
{
    public const double DarkLuminance = 130.0;
    public const double ActiveDarkFraction = 0.30;

    public static AutoActionVisualState? Detect(
        Bitmap screen,
        ArtifactScreenMode mode,
        Rectangle panel,
        RectangleF substatBlock,
        IReadOnlyList<SubstatReading> stats)
    {
        ArgumentNullException.ThrowIfNull(screen);
        var bounds = new Rectangle(0, 0, screen.Width, screen.Height);
        if (!AutoActionGeometry.TryGetButtons(bounds, mode, panel, substatBlock, stats,
                out Point lockClick, out Point favoriteClick, out Rectangle lockSample, out Rectangle favoriteSample))
            return null;

        (double lockDark, _) = Measure(screen, lockSample);
        (double favDark, _) = Measure(screen, favoriteSample);
        return new AutoActionVisualState(
            lockSample, favoriteSample, lockClick, favoriteClick,
            lockDark >= ActiveDarkFraction, favDark >= ActiveDarkFraction,
            lockDark, favDark);
    }

    public static (double darkFraction, double meanLuminance) Measure(Bitmap screen, Rectangle sample)
    {
        sample.Intersect(new Rectangle(0, 0, screen.Width, screen.Height));
        if (sample.Width < 2 || sample.Height < 2) return (0, 0);
        int dark = 0, total = 0;
        double sum = 0;
        for (int y = sample.Top; y < sample.Bottom; y += 2)
        {
            for (int x = sample.Left; x < sample.Right; x += 2)
            {
                Color c = screen.GetPixel(x, y);
                double lum = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
                if (lum < DarkLuminance) dark++;
                sum += lum;
                total++;
            }
        }
        return total == 0 ? (0, 0) : (dark / (double)total, sum / total);
    }
}
