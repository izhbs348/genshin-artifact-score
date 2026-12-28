namespace ArtifactScore.Core;

/// <summary>Which icon buttons the auto-action worker still needs to click.</summary>
public readonly record struct AutoActionDecision(bool ClickLock, bool ClickFavorite)
{
    public bool Any => ClickLock || ClickFavorite;
}

/// <summary>
/// Pure sizing/decision rules for the optional auto lock/favorite feature.
/// Lock and favorite have independent, configurable thresholds (v1.2.3):
/// e.g. "lock at ≥ 30.0" and "favorite at ≥ 35.0" can be enabled separately.
/// Kept free of UI and Win32 so the threshold boundaries and the
/// "already locked / already favorited → never click" rules are unit-testable.
/// </summary>
public static class AutoActionPolicy
{
    public const double MinThreshold = 0.0;
    public const double MaxThreshold = 9999.0;
    public const int MaxAttempts = 2;

    public static bool LockQualifies(double displayedScore, AppSettings settings)
        => settings.AutoLockEnabled && displayedScore >= settings.AutoLockThreshold - 1e-9;

    public static bool FavoriteQualifies(double displayedScore, AppSettings settings)
        => settings.AutoFavoriteEnabled && displayedScore >= settings.AutoFavoriteThreshold - 1e-9;

    /// <summary>
    /// True when at least one enabled action's own threshold is met by the
    /// displayed 1-decimal score (inclusive).
    /// </summary>
    public static bool Qualifies(double displayedScore, AppSettings settings)
        => LockQualifies(displayedScore, settings) || FavoriteQualifies(displayedScore, settings);

    public static bool Qualifies(OverlayModel model, AppSettings settings)
        => Qualifies(model.Score.RoundedTotal, settings);

    /// <summary>
    /// Decide which buttons to press from the freshly detected icon states and
    /// the current score. Each action compares against its own threshold, and
    /// an icon already in its desired state is never clicked (clicking would
    /// toggle it off). An action that is disabled or below its threshold is
    /// never clicked either.
    /// </summary>
    public static AutoActionDecision Decide(AppSettings settings, double displayedScore, bool locked, bool favorited)
        => new(
            LockQualifies(displayedScore, settings) && !locked,
            FavoriteQualifies(displayedScore, settings) && !favorited);

    public static string Describe(AppSettings settings)
    {
        var parts = new List<string>(2);
        if (settings.AutoLockEnabled) parts.Add($"锁定≥{settings.AutoLockThreshold:0.0}");
        if (settings.AutoFavoriteEnabled) parts.Add($"收藏≥{settings.AutoFavoriteThreshold:0.0}");
        return parts.Count == 0 ? "关闭" : string.Join(" / ", parts);
    }
}
