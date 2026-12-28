namespace ArtifactScore.Core;

/// <summary>
/// Edge detector for "Genshin just came to the foreground while our panel was
/// open". When the game was previously minimised/not foreground and the monitor
/// reports it as active, the control panel should get out of the way and hide
/// to the tray. Only the not→foreground transition triggers, so reopening the
/// panel from the tray/hotkey while the game is already active stays open
/// until the user switches back to the game again.
/// </summary>
public sealed class AutoMinimizeGate
{
    private bool _gameForeground;

    public bool GameForeground => _gameForeground;

    public void Reset() => _gameForeground = false;

    public bool Observe(ScanStatus status) => Observe(status.State, status.Demo);

    public bool Observe(ScanState state, bool demo = false)
    {
        if (demo) return false;

        switch (state)
        {
            // The monitor only probes the target after confirming that the game
            // is restored and in the foreground. Reaching a panel state therefore
            // means the game is foreground right now (even while still loading).
            case ScanState.SearchingPanel:
            case ScanState.Detected:
                bool rising = !_gameForeground;
                _gameForeground = true;
                return rising;

            case ScanState.WaitingForGame:
            case ScanState.GameMinimized:
            case ScanState.NotForeground:
                _gameForeground = false;
                return false;

            // Starting / Paused / OcrMissing / Error do not tell us reliably
            // whether the game is foreground; leave the previous edge state alone.
            default:
                return false;
        }
    }
}
