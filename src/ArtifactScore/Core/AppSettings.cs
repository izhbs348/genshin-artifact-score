using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ArtifactScore.Core;

public sealed class AppSettings
{
    public int Version { get; set; } = 2;

    /// <summary>Points per 1% for percentage stats and per 1 point for flat stats.</summary>
    public Dictionary<string, double> Weights { get; set; } = DefaultWeightDictionary();

    public bool ShowBreakdown { get; set; } = true;

    /// <summary>Colour the big score number according to the bands below.</summary>
    public bool ColorScoreByRange { get; set; } = true;

    /// <summary>Four ordered bands: Min is inclusive; the last band is open-ended.</summary>
    public List<ScoreColorTier> ScoreColorTiers { get; set; } = ScoreColorPalette.CreateDefaultTiers();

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
        if (Version < 2) Version = 2;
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
