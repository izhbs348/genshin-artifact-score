using System.Globalization;
using System.Text;

namespace ArtifactScore.Core;

/// <summary>
/// Temporal filter for the live overlay. OCR bounds are inherently noisy from
/// frame to frame (1–10 px shifts), and a single frame can miss a substat row.
/// Emitting raw placements every frame made the character-page card jitter or
/// jump a whole row.
///
/// Rules:
///  * first appearance / after a hide requires 2 identical frames;
///  * same content + same placement (within tolerance) is ignored;
///  * a content change (artifact / screen / score) requires 3 identical frames
///    (4 when a row appears to be missing), so a one-frame OCR miss never
///    updates the score or moves the card;
///  * a pure placement shift with identical content requires 2 identical frames;
///  * a content change whose placement is within the jitter tolerance keeps the
///    previous placement (sticky card), so switching between artifacts with the
///    same layout does not move the card by the OCR's 3–5 px noise; a real
///    layout change (e.g. the purple banner shifting the rows ~50 px) still moves;
///  * "identical" means the same content key and placements within ~8% of the
///    card window size.
/// </summary>
public sealed class OverlayStabilizer
{
    private const int InitialFrames = 2;
    private const int PlacementFrames = 2;
    private const int ContentFrames = 2;
    private const int MissingRowFrames = 6;

    private OverlayModel? _last;
    private string _lastKey = "";
    private OverlayModel? _candidate;
    private string _candidateKey = "";
    private int _candidateFrames;

    public void Reset()
    {
        _last = null;
        _lastKey = "";
        _candidate = null;
        _candidateKey = "";
        _candidateFrames = 0;
    }

    /// <summary>
    /// Observe one successful frame. Returns true (with the model to draw) only
    /// when the overlay should be emitted or updated.
    /// </summary>
    public bool Observe(OverlayModel model, AppSettings settings, out OverlayModel? emit)
    {
        emit = null;
        string key = ContentKey(model, settings);

        if (_last != null && key == _lastKey && PlacementsNear(model.Placement, _last.Placement))
        {
            // Same artifact, same score, same position (±jitter): keep the
            // already-visible badge exactly where it is.
            ClearCandidate();
            return false;
        }

        if (_candidate != null && _candidateKey == key && PlacementsNear(model.Placement, _candidate.Placement))
            _candidateFrames++;
        else
        {
            _candidate = model;
            _candidateKey = key;
            _candidateFrames = 1;
        }

        bool slotChanged = _last != null &&
                           !string.IsNullOrEmpty(model.ArtifactSlot) &&
                           !string.IsNullOrEmpty(_last.ArtifactSlot) &&
                           model.ArtifactSlot != _last.ArtifactSlot;

        int required;
        if (_last == null) required = InitialFrames;
        else if (key != _lastKey)
        {
            // Flower→feather (different slot) is definitely a new artifact.
            // With a complete four-row reading, switch on the first frame; a
            // 2/3-row reading still needs one confirmation frame.
            if (slotChanged) required = model.Stats.Count >= 4 ? 1 : 2;
            else
            {
                required = ContentFrames;
                // A missing substat row inside the same artifact is the classic
                // OCR glitch (highlight/animation can hide one row for several
                // frames). Demand a long stable window before dropping a row.
                if (model.Stats.Count < _last.Stats.Count) required = MissingRowFrames;
            }
        }
        else required = PlacementFrames;

        if (_candidateFrames < required) return false;

        // v1.2.2: same-layout artifact switches keep the previous card position
        // when the new placement is only OCR-noise apart (≤ ~8 px, tighter than
        // the 18 px same-content jitter tolerance). A real layout change (purple
        // banner → rows ~50 px lower) moves, and a transitional frame that is
        // 7 px off / 2 px larger is corrected by the next artifact instead of
        // being kept for the rest of the session.
        var emitModel = model;
        int stickyTolerance = Math.Clamp(
            (int)Math.Round(Math.Max(model.Placement.Window.Width, model.Placement.Window.Height) * 0.035), 4, 12);
        if (_last != null && PlacementsNear(model.Placement, _last.Placement, stickyTolerance))
            emitModel = model.WithPlacement(_last.Placement);
        Commit(emitModel, key);
        emit = emitModel;
        return true;
    }

    private void Commit(OverlayModel model, string key)
    {
        _last = model;
        _lastKey = key;
        ClearCandidate();
    }

    private void ClearCandidate()
    {
        _candidate = null;
        _candidateKey = "";
        _candidateFrames = 0;
    }

    public static bool PlacementsNear(OverlayPlacement a, OverlayPlacement b)
    {
        int tolerance = Math.Clamp(
            (int)Math.Round(Math.Max(a.Window.Width, a.Window.Height) * 0.08), 10, 28);
        return PlacementsNear(a, b, tolerance);
    }

    public static bool PlacementsNear(OverlayPlacement a, OverlayPlacement b, int tolerance)
    {
        if (a == b) return true;
        return RectNear(a.Window, b.Window, tolerance) && RectNear(a.Card, b.Card, tolerance);
    }

    private static bool RectNear(Rectangle a, Rectangle b, int tolerance)
    {
        return Math.Abs(a.X - b.X) <= tolerance && Math.Abs(a.Y - b.Y) <= tolerance &&
               Math.Abs(a.Right - b.Right) <= tolerance && Math.Abs(a.Bottom - b.Bottom) <= tolerance;
    }

    public static string ContentKey(OverlayModel model, AppSettings settings)
    {
        var sb = new StringBuilder(256);
        sb.Append((int)model.Mode).Append('|');
        sb.Append(model.ArtifactSlot).Append('|');
        sb.Append(settings.ShowBreakdown ? '1' : '0').Append('|');
        foreach (var pair in settings.Weights.OrderBy(p => p.Key, StringComparer.Ordinal))
            sb.Append(pair.Key).Append(':').Append(pair.Value.ToString("0.####", CultureInfo.InvariantCulture)).Append(';');
        sb.Append('|').Append(model.Score.ScoreText).Append('|').Append(model.Score.UsesNonCritWeights ? '1' : '0').Append('|');
        foreach (var item in model.Score.Items)
        {
            var r = item.Reading;
            sb.Append(r.Key).Append(':').Append(r.Value.ToString("0.###", CultureInfo.InvariantCulture))
              .Append(':').Append(r.HasPercent ? '%' : '#').Append(':').Append(r.Label).Append(':')
              .Append(item.Weight.ToString("0.###", CultureInfo.InvariantCulture)).Append(';');
        }
        sb.Append('|').Append(model.Score.Items.Count);
        return sb.ToString();
    }
}
