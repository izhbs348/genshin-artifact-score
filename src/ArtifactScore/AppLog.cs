using System.Text;

namespace ArtifactScore;

public static class AppLog
{
    private static readonly object Gate = new();
    private static bool _initialized;

    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        try
        {
            Directory.CreateDirectory(AppPaths.LogDir);
            string path = AppPaths.LogPath;
            if (File.Exists(path) && new FileInfo(path).Length > 2 * 1024 * 1024)
            {
                string old = path + ".old";
                File.Move(path, old, true);
            }
            lock (Gate)
            {
                File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ---- {AppPaths.DisplayName} {AppPaths.Version} 启动 ----{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch
        {
            // Logging must never break the app.
        }
    }

    public static void Info(string message)
    {
        try
        {
            Initialize();
            lock (Gate)
                File.AppendAllText(AppPaths.LogPath, $"[{DateTime.Now:HH:mm:ss.fff}] INFO  {message}{Environment.NewLine}", Encoding.UTF8);
        }
        catch
        {
        }
    }

    public static void Error(string message, Exception? ex = null)
    {
        try
        {
            Initialize();
            string text = message + (ex != null ? $" | {ex.GetType().Name}: {ex.Message}" : "");
            lock (Gate)
                File.AppendAllText(AppPaths.LogPath, $"[{DateTime.Now:HH:mm:ss.fff}] ERROR {text}{Environment.NewLine}", Encoding.UTF8);
        }
        catch
        {
        }
    }
}
