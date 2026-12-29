using System.Reflection;

namespace ArtifactScore;

public static class AppPaths
{
    public const string AppName = "GenshinArtifactScore";
    public const string DisplayName = "原神圣遗物评分助手";
    public const string Version = "1.2.4";
    public const string InstanceMutexName = @"Local\GenshinArtifactScore.Main";
    public const string ActivateEventName = @"Local\GenshinArtifactScore.Activate";

    public static string DataDir { get; } = ResolveDataDir();
    public static string SettingsPath => Path.Combine(DataDir, "settings.json");
    public static string LogDir => Path.Combine(DataDir, "logs");
    public static string LogPath => Path.Combine(LogDir, "app.log");
    public static string ExeDir => Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
    public static string AssemblyDir => AppContext.BaseDirectory;

    private static string ResolveDataDir()
    {
        var candidates = new List<string>();
        try
        {
            // Optional portable/test data directory override (e.g. GAS_DATA_DIR=D:\gas-data).
            string? overrideDir = Environment.GetEnvironmentVariable("GAS_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(overrideDir))
                candidates.Add(Path.GetFullPath(overrideDir));
        }
        catch
        {
        }
        try
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(local)) candidates.Add(Path.Combine(local, AppName));
        }
        catch
        {
        }
        try { candidates.Add(Path.Combine(ExeDir, "data")); } catch { }
        try { candidates.Add(Path.Combine(Environment.CurrentDirectory, "data")); } catch { }
        try { candidates.Add(Path.Combine(Path.GetTempPath(), AppName)); } catch { }

        // Data normally lives in %LOCALAPPDATA%. If that is blocked (locked-down
        // machine, portable launch, unusual permissions), fall back to a data
        // folder beside the exe / working directory so weights still persist.
        foreach (string candidate in candidates)
        {
            try
            {
                Directory.CreateDirectory(candidate);
                string probe = Path.Combine(candidate, ".write-test-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return candidate;
            }
            catch
            {
                // try the next candidate
            }
        }
        return Path.Combine(Path.GetTempPath(), AppName);
    }
}
