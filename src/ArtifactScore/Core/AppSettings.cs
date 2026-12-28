using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ArtifactScore.Core;

public sealed class AppSettings
{
    public int Version { get; set; } = 3;

    /// <summary>Points per 1% for percentage stats and per 1 point for flat stats.</summary>
    public Dictionary<string, double> Weights { get; set; } = DefaultWeightDictionary();

    public bool ShowBreakdown { get; set; } = true;

    /// <summary>Colour the big score number according to the bands below.</summary>
    public bool ColorScoreByRange { get; set; } = true;

    /// <summary>Four ordered bands: Min is inclusive; the last band is open-ended.</summary>
    public List<ScoreColorTier> ScoreColorTiers { get; set; } = ScoreColorPalette.CreateDefaultTiers();

    // ---- v1.2.3: optional in-game auto lock / favorite (default OFF, separate thresholds) ----
    /// <summary>When true, artifacts scoring at or above <see cref="AutoLockThreshold"/> are auto-locked.</summary>
    public bool AutoLockEnabled { get; set; }

    /// <summary>Inclusive score threshold for auto-lock, compared with the displayed 1-decimal score.</summary>
    public double AutoLockThreshold { get; set; } = 40.0;

    /// <summary>When true, artifacts scoring at or above <see cref="AutoFavoriteThreshold"/> are auto-favorited.</summary>
    public bool AutoFavoriteEnabled { get; set; }

    /// <summary>Inclusive score threshold for auto-favorite, compared with the displayed 1-decimal score.</summary>
    public double AutoFavoriteThreshold { get; set; } = 40.0;

    [JsonIgnore]
    public bool AutoActionEnabled => AutoLockEnabled || AutoFavoriteEnabled;

    [JsonIgnore]
    public Dictionary<StatKey, double> WeightMap
    {
        get
        {
            var map = new Dictionary<StatKey, double>();
            foreach (var def in StatCatalog.All)
            {
                double value = 0;
                if (Weights.TryGetValue(def.Key.ToString(), out double stored) && !double.IsNaN(stored) && !double.IsInfinity(stored))
                    value = Math.Clamp(stored, 0.0, 100.0);
                map[def.Key] = value;
            }
            return map;
        }
    }

    public static Dictionary<string, double> DefaultWeightDictionary()
    {
        var result = new Dictionary<string, double>();
        foreach (var def in StatCatalog.All)
            result[def.Key.ToString()] = ScoringDefaults.Weights[def.Key];
        return result;
    }

    public AppSettings Clone()
    {
        return new AppSettings
        {
            Version = Version,
            Weights = new Dictionary<string, double>(Weights, StringComparer.Ordinal),
            ShowBreakdown = ShowBreakdown,
            ColorScoreByRange = ColorScoreByRange,
            ScoreColorTiers = ScoreColorTiers?.Select(t => t?.Clone() ?? new ScoreColorTier()).ToList()
                              ?? ScoreColorPalette.CreateDefaultTiers(),
            AutoLockEnabled = AutoLockEnabled,
            AutoLockThreshold = AutoLockThreshold,
            AutoFavoriteEnabled = AutoFavoriteEnabled,
            AutoFavoriteThreshold = AutoFavoriteThreshold,
        };
    }

    public void Normalize()
    {
        var defaults = DefaultWeightDictionary();
        var normalized = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var pair in defaults)
        {
            double value = pair.Value;
            if (Weights.TryGetValue(pair.Key, out double stored) && !double.IsNaN(stored) && !double.IsInfinity(stored))
                value = Math.Clamp(stored, 0.0, 100.0);
            normalized[pair.Key] = Math.Round(value, 3, MidpointRounding.AwayFromZero);
        }
        Weights = normalized;
        ScoreColorTiers = ScoreColorPalette.NormalizeTiers(ScoreColorTiers);
        if (double.IsNaN(AutoLockThreshold) || double.IsInfinity(AutoLockThreshold))
            AutoLockThreshold = 40.0;
        if (double.IsNaN(AutoFavoriteThreshold) || double.IsInfinity(AutoFavoriteThreshold))
            AutoFavoriteThreshold = 40.0;
        AutoLockThreshold = Math.Round(Math.Clamp(AutoLockThreshold, 0.0, 9999.0), 1, MidpointRounding.AwayFromZero);
        AutoFavoriteThreshold = Math.Round(Math.Clamp(AutoFavoriteThreshold, 0.0, 9999.0), 1, MidpointRounding.AwayFromZero);
        if (Version < 2) Version = 2;
        if (Version < 3) Version = 3;
    }

    public static AppSettings CreateDefault()
    {
        return new AppSettings();
    }
}

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly object _gate = new();
    private AppSettings _current;

    public event Action? Changed;

    public SettingsStore(string? settingsPath = null)
    {
        SettingsPath = settingsPath ?? AppPaths.SettingsPath;
        _current = LoadFromDisk();
    }

    public string SettingsPath { get; }

    public AppSettings Current
    {
        get
        {
            lock (_gate) return _current.Clone();
        }
    }

    public void Save(AppSettings settings)
    {
        var normalized = settings.Clone();
        normalized.Normalize();
        lock (_gate)
        {
            _current = normalized;
            try
            {
                string? dir = Path.GetDirectoryName(SettingsPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = SettingsPath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(normalized, JsonOptions));
                File.Move(tmp, SettingsPath, true);
            }
            catch (Exception ex)
            {
                AppLog.Error("保存设置失败", ex);
            }
        }
        Changed?.Invoke();
    }

    public void ResetToDefaults()
    {
        Save(AppSettings.CreateDefault());
    }

    private AppSettings LoadFromDisk()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), JsonOptions);
                if (loaded != null)
                {
                    loaded.Normalize();
                    return loaded;
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("读取设置失败，已恢复默认权重", ex);
        }
        return AppSettings.CreateDefault();
    }
}
