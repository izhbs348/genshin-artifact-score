using System.Drawing;

namespace ArtifactScore.Core;

public sealed record OverlayPlacement(Rectangle Card, Rectangle Window, int ShadowPad);

public static class OverlayLayout
{
    /// <summary>
    /// Places the score card in the empty right-hand column of the detail panel.
    /// The panel and text bounds are physical screen pixels, so the result adapts
    /// to resolution, aspect ratio and UI scale without hard-coded coordinates.
    /// </summary>
    public static OverlayPlacement? Compute(Rectangle panel, float substatTextRight, float? substatTop = null)
    {
        if (panel.Width < 120 || panel.Height < 160) return null;

        double pw = panel.Width;
        double ph = panel.Height;

        int cardLeft = panel.Left + (int)Math.Round(ArtifactGeometry.CardLeft * pw);
        int safeLeft = (int)Math.Ceiling(substatTextRight + Math.Max(8.0, 0.030 * pw));
        if (safeLeft > cardLeft) cardLeft = safeLeft;

        int cardRight = panel.Right - (int)Math.Round(ArtifactGeometry.CardRightMargin * pw);
        int cardTop = substatTop.HasValue
            ? (int)Math.Round(substatTop.Value - ArtifactGeometry.CardTopOffsetFromWidth * pw)
            : panel.Top + (int)Math.Round(ArtifactGeometry.CardTopFromWidth * pw);
        cardTop = Math.Max(cardTop, panel.Top + 4);
        int cardHeight = (int)Math.Round(ArtifactGeometry.CardHeightFromWidth * pw);
        int cardWidth = cardRight - cardLeft;

        if (cardWidth < Math.Max(40, (int)Math.Round(0.22 * pw)) || cardHeight < 48)
            return null;
        // Never let the card run past the panel on unusually short panels.
        int maxHeight = panel.Bottom - cardTop - 4;
        if (maxHeight < 48) return null;
        if (cardHeight > maxHeight) cardHeight = maxHeight;

        var card = new Rectangle(cardLeft, cardTop, cardWidth, cardHeight);
        int shadowPad = Math.Max(3, (int)Math.Round(cardWidth * 0.032));
        var window = Rectangle.Inflate(card, shadowPad, shadowPad);
        return new OverlayPlacement(card, window, shadowPad);
    }

    /// <summary>
    /// Places the card to the right of the substat block on the character
    /// artifacts screen. Card dimensions come from the OCR-measured text UI
    /// scale (estimated 4-line block height), calibrated so a 165 px reference
    /// block yields the same 206×211 card as the inventory screen. This keeps
    /// badge size and font scale identical across both screens for fit/fill
    /// layouts. There is no cream panel here. The card is anchored to the
    /// **stable left edge of the substat column** plus a fixed offset sized for
    /// the longest possible substat line ("元素充能效率+…"), NOT to the current
    /// text's right edge. That keeps the card in exactly the same place whether
    /// or not an ER line is present; a minimum-gap safety only shifts it in the
    /// rare case where a line would otherwise be overlapped.
    /// </summary>
    public static OverlayPlacement? ComputeCharacter(int screenWidth, int screenHeight,
        RectangleF substatBlock, float fourLineBlockHeight)
    {
        if (screenWidth < 400 || screenHeight < 300) return null;

        // Two estimates of the current UI scale:
        //  (a) screen-height scale, which matches the inventory fit layout;
        //  (b) OCR text scale (4-line block height), which matches fill layouts.
        // When the two agree within ~2.5%, use the height estimate for exact
        // fit parity; otherwise the text scale wins (e.g. 1080p fill).
        int fitW = Math.Max(60, (int)Math.Round(screenHeight * 0.1290));
        int fitH = Math.Max(64, (int)Math.Round(screenHeight * 0.13186));
        double uiScale = Math.Clamp(fourLineBlockHeight / 165.0, 0.35, 2.4);
        int textW = Math.Max(60, (int)Math.Floor(206.0 * uiScale + 1e-6));
        bool useFit = Math.Abs(textW - fitW) <= Math.Max(2, (int)Math.Round(fitW * 0.025));
        int desiredW = useFit ? fitW : textW;
        int desiredH = useFit ? fitH : Math.Max(64, (int)Math.Floor(desiredW * 211.0 / 206.0 + 1e-6));
        // 356 px at the 165 px UI-scale reference: 331 px for the widest real
        // line (元素充能效率+17.5%) + ~25 px gap. Anchoring from block.Left
        // means adding/removing ER or any other long stat does not move the card.
        int fixedOffset = (int)Math.Round(356.0 * uiScale);
        int left = (int)Math.Ceiling(substatBlock.Left + fixedOffset);
        int minGap = Math.Max(10, (int)Math.Round(screenWidth * 0.004));
        int safeLeft = (int)Math.Ceiling(substatBlock.Right) + minGap;
        if (left < safeLeft) left = safeLeft; // safety only for unexpectedly wide text

        int rightMargin = Math.Max(8, (int)Math.Round(screenWidth * 0.004));
        int available = screenWidth - rightMargin - left;
        if (available < 70) return null;
        int cardW = Math.Min(desiredW, available);
        int cardH = cardW == desiredW
            ? desiredH
            : Math.Max(64, (int)Math.Floor(cardW * (double)desiredH / desiredW + 0.5));

        int centerY = (int)Math.Round((substatBlock.Top + substatBlock.Bottom) / 2f);
        int top = centerY - cardH / 2;
        int minTop = (int)Math.Round(screenHeight * 0.050);
        // The set name/description begins a little below the substat block.
        // Keep the card above that row so it never covers prose text.
        int maxBottom = (int)Math.Round(substatBlock.Bottom + Math.Max(16, screenHeight * 0.030));
        if (top + cardH > maxBottom) top = maxBottom - cardH;
        top = Math.Max(minTop, top);
        if (top + cardH > screenHeight - 6) return null;

        var card = new Rectangle(left, top, cardW, cardH);
        int shadowPad = Math.Max(3, (int)Math.Round(cardW * 0.032));
        var window = Rectangle.Inflate(card, shadowPad, shadowPad);
        if (window.Right > screenWidth - 2 || window.Bottom > screenHeight - 2) return null;
        return new OverlayPlacement(card, window, shadowPad);
    }
}
