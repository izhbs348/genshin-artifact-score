using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using ArtifactScore.Native;

namespace ArtifactScore.Core;

public sealed class GameWindowInfo
{
    public IntPtr Hwnd { get; init; }
    public int ProcessId { get; init; }
    public string ProcessName { get; init; } = "";
    public string Title { get; init; } = "";
    public bool IsMinimized { get; init; }
    public bool IsElevated { get; init; }
    public Rectangle WindowRect { get; init; }
    public Rectangle MonitorRect { get; init; }
}

public static class GameLocator
{
    private static long _lastDiagTick;

    private static void Diag(string message)
    {
        long now = Environment.TickCount64;
        if (now - _lastDiagTick < 3000) return;
        _lastDiagTick = now;
        AppLog.Info("[game] " + message);
    }

    private static readonly string[] ProcessNames =
    {
        "YuanShen", "GenshinImpact", "YuanShen_ForCN", "GenshinImpact_CN",
    };

    public static GameWindowInfo? FindGameWindow()
    {
        var candidates = new Dictionary<int, string>();
        foreach (string name in ProcessNames)
        {
            try
            {
                foreach (var process in Process.GetProcessesByName(name))
                {
                    candidates[process.Id] = name;
                    process.Dispose();
                }
            }
            catch (Exception ex)
            {
                // A process may exit between enumeration calls; log throttled
                // diagnostics so a permissions problem is visible in app.log.
                Diag("Process.GetProcessesByName(" + name + ") 失败：" + ex.GetType().Name + " " + ex.Message);
            }
        }
        var windows = new List<(IntPtr Hwnd, int Pid, string Title, string ClassName)>();
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hwnd)) return true;
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            var title = new StringBuilder(256);
            NativeMethods.GetWindowText(hwnd, title, title.Capacity);
            var cls = new StringBuilder(128);
            NativeMethods.GetClassName(hwnd, cls, cls.Capacity);
            string className = cls.ToString();
            string windowTitle = title.ToString();
            bool gameWindow = className == "UnityWndClass" ||
                              windowTitle.Contains("原神", StringComparison.Ordinal) ||
                              windowTitle.Contains("Genshin", StringComparison.OrdinalIgnoreCase);
            if (!gameWindow) return true;

            // Primary identification is the process name. On some locked-down
            // systems Process.GetProcessesByName can't see an elevated game even
            // though its top-level window is enumerable, so confirm the image
            // name through PROCESS_QUERY_LIMITED_INFORMATION as a fallback.
            if (!candidates.ContainsKey((int)pid))
            {
                string imageName = GetProcessImageName((int)pid);
                string stem = Path.GetFileNameWithoutExtension(imageName);
                if (!ProcessNames.Any(n => n.Equals(stem, StringComparison.OrdinalIgnoreCase)))
                    return true;
                candidates[(int)pid] = stem;
            }

            if (gameWindow)
            {
                windows.Add((hwnd, (int)pid, windowTitle, className));
            }
            return true;
        }, IntPtr.Zero);

        if (windows.Count == 0)
        {
            int allProcesses = 0;
            try { allProcesses = Process.GetProcesses().Length; } catch { }
            Diag($"候选进程 {candidates.Count} 个，未枚举到 UnityWndClass 窗口（可见进程总数 {allProcesses}）");
            return null;
        }

        IntPtr best = IntPtr.Zero;
        int bestPid = 0;
        string bestTitle = "";
        bool bestMinimized = true;
        long bestArea = -1;
        foreach (var candidate in windows)
        {
            bool minimized = NativeMethods.IsIconic(candidate.Hwnd);
            Rectangle normal = GetNormalOrCurrentRect(candidate.Hwnd);
            long area = (long)Math.Max(0, normal.Width) * Math.Max(0, normal.Height);
            // Prefer a restored/visible window, then the largest one.
            long score = (minimized ? 0 : 1L << 60) + area;
            if (score > bestArea)
            {
                bestArea = score;
                best = candidate.Hwnd;
                bestPid = candidate.Pid;
                bestTitle = candidate.Title;
                bestMinimized = minimized;
            }
        }

        var rect = GetNormalOrCurrentRect(best);
        return new GameWindowInfo
        {
            Hwnd = best,
            ProcessId = bestPid,
            ProcessName = candidates.GetValueOrDefault(bestPid, ""),
            Title = bestTitle,
            IsMinimized = bestMinimized,
            IsElevated = IsProcessElevated(bestPid),
            WindowRect = rect,
            MonitorRect = GetMonitorRectForWindow(best, rect),
        };
    }

    public static TargetProbe ProbeGame()
    {
        GameWindowInfo? game;
        try
        {
            game = FindGameWindow();
        }
        catch (Exception ex)
        {
            return new TargetProbe
            {
                State = ScanState.Error,
                Headline = "无法读取游戏窗口状态",
                Detail = ex.Message,
            };
        }

        if (game == null)
        {
            return new TargetProbe
            {
                State = ScanState.WaitingForGame,
                Headline = "等待原神启动",
                Detail = "请打开原神，并进入圣遗物详情页面。",
            };
        }
        if (game.IsMinimized)
        {
            return new TargetProbe
            {
                State = ScanState.GameMinimized,
                Headline = "原神已最小化",
                Detail = "切回游戏窗口后会自动开始识别。",
            };
        }

        IntPtr foreground = NativeMethods.GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            return new TargetProbe
            {
                State = ScanState.NotForeground,
                Headline = "原神不在前台",
                Detail = "点击游戏窗口使其位于前台。",
            };
        }
        NativeMethods.GetWindowThreadProcessId(foreground, out uint foregroundPid);
        if ((int)foregroundPid != game.ProcessId)
        {
            return new TargetProbe
            {
                State = ScanState.NotForeground,
                Headline = "原神不在前台",
                Detail = "点击游戏窗口使其位于前台，评分会自动显示。",
            };
        }

        return new TargetProbe
        {
            State = ScanState.SearchingPanel,
            Headline = "正在寻找圣遗物详情",
            Detail = "请打开圣遗物页面并选中一件圣遗物。",
            Target = new ScanTarget
            {
                WindowHandle = game.Hwnd,
                MonitorRect = game.MonitorRect,
                DisplayName = "原神",
            },
        };
    }

    public static Rectangle GetMonitorRectForWindow(IntPtr hwnd, Rectangle? knownWindowRect = null)
    {
        Rectangle rect = knownWindowRect ?? GetNormalOrCurrentRect(hwnd);
        var nativeRect = new NativeMethods.RECT
        {
            Left = rect.Left, Top = rect.Top, Right = rect.Right, Bottom = rect.Bottom,
        };
        IntPtr monitor = NativeMethods.MonitorFromRect(ref nativeRect, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero)
            monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (monitor != IntPtr.Zero)
        {
            var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            if (NativeMethods.GetMonitorInfo(monitor, ref info))
            {
                var r = info.rcMonitor;
                return new Rectangle(r.Left, r.Top, Math.Max(1, r.Width), Math.Max(1, r.Height));
            }
        }
        // Last resort: the current frame's logical screen origin. This path is
        // practically unreachable with a normal desktop, but avoids a crash.
        return new Rectangle(0, 0, Math.Max(1, Screen.PrimaryScreen?.Bounds.Width ?? 1920),
            Math.Max(1, Screen.PrimaryScreen?.Bounds.Height ?? 1080));
    }

    public static Rectangle GetNormalOrCurrentRect(IntPtr hwnd)
    {
        var placement = new NativeMethods.WINDOWPLACEMENT
        {
            length = Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>(),
        };
        if (NativeMethods.GetWindowPlacement(hwnd, ref placement))
        {
            var r = placement.rcNormalPosition;
            if (r.Width > 10 && r.Height > 10)
                return new Rectangle(r.Left, r.Top, r.Width, r.Height);
        }
        if (NativeMethods.GetWindowRect(hwnd, out var rect) && rect.Width > 10 && rect.Height > 10)
            return new Rectangle(rect.Left, rect.Top, rect.Width, rect.Height);
        return new Rectangle(0, 0, 1920, 1080);
    }

    public static bool IsForegroundWindow(IntPtr hwnd)
    {
        return hwnd != IntPtr.Zero && NativeMethods.GetForegroundWindow() == hwnd;
    }

    private static string GetProcessImageName(int processId)
    {
        IntPtr process = IntPtr.Zero;
        try
        {
            process = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
            if (process == IntPtr.Zero) return "";
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            if (!NativeMethods.QueryFullProcessImageName(process, 0, sb, ref size)) return "";
            return sb.ToString();
        }
        catch
        {
            return "";
        }
        finally
        {
            if (process != IntPtr.Zero) NativeMethods.CloseHandle(process);
        }
    }

    public static bool IsCurrentProcessElevated()
    {
        IntPtr token = IntPtr.Zero;
        try
        {
            if (!NativeMethods.OpenProcessToken(NativeMethods.GetCurrentProcess(), NativeMethods.TOKEN_QUERY, out token))
                return false;
            return ReadElevation(token);
        }
        finally
        {
            if (token != IntPtr.Zero) NativeMethods.CloseHandle(token);
        }
    }

    public static bool IsProcessElevated(int processId)
    {
        IntPtr process = IntPtr.Zero;
        IntPtr token = IntPtr.Zero;
        try
        {
            process = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
            if (process == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                // Access denied to a process we can enumerate usually means it is
                // running at a higher integrity level.
                return error == 5;
            }
            if (!NativeMethods.OpenProcessToken(process, NativeMethods.TOKEN_QUERY, out token))
                return false;
            return ReadElevation(token);
        }
        finally
        {
            if (token != IntPtr.Zero) NativeMethods.CloseHandle(token);
            if (process != IntPtr.Zero) NativeMethods.CloseHandle(process);
        }
    }

    private static bool ReadElevation(IntPtr token)
    {
        IntPtr buffer = Marshal.AllocHGlobal(4);
        try
        {
            if (!NativeMethods.GetTokenInformation(token, NativeMethods.TokenElevation, buffer, 4, out _))
                return false;
            return Marshal.ReadInt32(buffer) != 0;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
