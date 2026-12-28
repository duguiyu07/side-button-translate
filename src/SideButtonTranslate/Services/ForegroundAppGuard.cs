using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using SideButtonTranslate.Models;
using SideButtonTranslate.Native;

namespace SideButtonTranslate.Services;

internal readonly record struct ForegroundAppInfo(string ProcessName, bool IsFullscreen);

internal static class ForegroundAppGuard
{
    private const long QunsCacheTtlMs = 500;
    private static readonly object CacheLock = new();
    private static IntPtr _cachedHwnd;
    private static string _cachedProcessName = string.Empty;
    private static long _cachedQunsTick;
    private static bool _cachedQunsFullscreen;

    public static readonly HashSet<string> BuiltInTerminalProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "windowsterminal",
        "wt",
        "cmd",
        "powershell",
        "pwsh",
        "conhost",
        "mintty",
        "alacritty",
        "wezterm-gui",
        "kitty",
        "hyper",
        "tabby",
        "conemu",
        "conemu64",
        "conemuc",
        "conemuc64",
        "cmder",
        "putty",
        "mobaxterm",
        "xshell",
        "securecrt",
        "git-bash",
        "bash",
        "wsl"
    };

    private static readonly HashSet<string> ShellWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd"
    };

    public static string NormalizeProcessName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string trimmed = raw.Trim().Trim('"');
        if (trimmed.Length == 0)
            return string.Empty;

        try
        {
            if (trimmed.IndexOfAny(['\\', '/']) >= 0)
                trimmed = Path.GetFileName(trimmed);
        }
        catch
        {
            // Keep trimmed string if path parsing fails.
        }

        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4];

        return trimmed.Trim().ToLowerInvariant();
    }

    public static bool ShouldBypass(string? processName, bool isFullscreen, AppSettings settings)
    {
        if (!settings.EnableAppExclusions)
            return false;

        string norm = NormalizeProcessName(processName);
        if (string.Equals(norm, "sidebuttontranslate", StringComparison.OrdinalIgnoreCase))
            return false;

        if (settings.AutoPauseInFullscreen && isFullscreen)
            return true;

        if (settings.ProtectTerminals && !string.IsNullOrEmpty(norm) && BuiltInTerminalProcesses.Contains(norm))
            return true;

        if (!string.IsNullOrEmpty(norm) && settings.ExcludedProcesses is { Count: > 0 } excluded)
        {
            for (int i = 0; i < excluded.Count; i++)
            {
                if (string.Equals(NormalizeProcessName(excluded[i]), norm, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    public static bool ShouldBypassCurrentForeground(AppSettings settings)
    {
        if (!settings.EnableAppExclusions)
            return false;

        IntPtr hwnd = Win32Methods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return false;

        string processName = GetCachedProcessName(hwnd);
        if (string.Equals(processName, "sidebuttontranslate", StringComparison.OrdinalIgnoreCase))
            return false;

        if (settings.ProtectTerminals && !string.IsNullOrEmpty(processName) && BuiltInTerminalProcesses.Contains(processName))
            return true;

        if (!string.IsNullOrEmpty(processName) && settings.ExcludedProcesses is { Count: > 0 } excluded)
        {
            for (int i = 0; i < excluded.Count; i++)
            {
                if (string.Equals(NormalizeProcessName(excluded[i]), processName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        if (settings.AutoPauseInFullscreen && IsWindowFullscreen(hwnd, processName))
            return true;

        return false;
    }

    public static ForegroundAppInfo GetForegroundAppInfo()
    {
        IntPtr hwnd = Win32Methods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return new ForegroundAppInfo(string.Empty, false);

        string processName = GetCachedProcessName(hwnd);
        bool isFullscreen = IsWindowFullscreen(hwnd, processName);
        return new ForegroundAppInfo(processName, isFullscreen);
    }

    private static string GetCachedProcessName(IntPtr hwnd)
    {
        lock (CacheLock)
        {
            if (hwnd == _cachedHwnd)
                return _cachedProcessName;
        }

        Win32Methods.GetWindowThreadProcessId(hwnd, out uint pid);
        string processName = NormalizeProcessName(Win32Methods.GetProcessNameByPid(pid));

        lock (CacheLock)
        {
            _cachedHwnd = hwnd;
            _cachedProcessName = processName;
        }

        return processName;
    }

    private static bool IsQunsFullscreenCached()
    {
        long now = Environment.TickCount64;
        lock (CacheLock)
        {
            if (_cachedQunsTick != 0 && now - _cachedQunsTick < QunsCacheTtlMs)
                return _cachedQunsFullscreen;
        }

        bool isFs = false;
        try
        {
            if (Win32Methods.SHQueryUserNotificationState(out int quns) == 0 &&
                quns is Win32Methods.QUNS_RUNNING_D3D_FULL_SCREEN or Win32Methods.QUNS_PRESENTATION_MODE)
            {
                isFs = true;
            }
        }
        catch
        {
            // Ignore shell query errors.
        }

        lock (CacheLock)
        {
            _cachedQunsTick = now;
            _cachedQunsFullscreen = isFs;
        }

        return isFs;
    }

    private static bool IsWindowFullscreen(IntPtr hwnd, string normalizedProcessName)
    {
        if (string.Equals(normalizedProcessName, "sidebuttontranslate", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!Win32Methods.IsWindowVisible(hwnd) || Win32Methods.IsIconic(hwnd))
            return false;

        var classBuf = new StringBuilder(128);
        if (Win32Methods.GetClassName(hwnd, classBuf, classBuf.Capacity) > 0)
        {
            if (ShellWindowClasses.Contains(classBuf.ToString()))
                return false;
        }

        try
        {
            if (Win32Methods.GetWindowRect(hwnd, out Win32Methods.RECT rc))
            {
                IntPtr hMonitor = Win32Methods.MonitorFromWindow(hwnd, Win32Methods.MONITOR_DEFAULTTONEAREST);
                if (hMonitor != IntPtr.Zero)
                {
                    var mi = new Win32Methods.MONITORINFO { cbSize = Marshal.SizeOf<Win32Methods.MONITORINFO>() };
                    if (Win32Methods.GetMonitorInfo(hMonitor, ref mi))
                    {
                        Win32Methods.RECT mon = mi.rcMonitor;
                        if (rc.Left <= mon.Left &&
                            rc.Top <= mon.Top &&
                            rc.Right >= mon.Right &&
                            rc.Bottom >= mon.Bottom)
                        {
                            return true;
                        }
                    }
                }
            }
        }
        catch
        {
            // Fall through to shell notification check.
        }

        return IsQunsFullscreenCached();
    }

    public static IReadOnlyList<string> GetRunningWindowedProcessNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch
        {
            return [];
        }

        foreach (Process proc in processes)
        {
            try
            {
                if (proc.MainWindowHandle != IntPtr.Zero)
                {
                    string norm = NormalizeProcessName(proc.ProcessName);
                    if (!string.IsNullOrEmpty(norm) &&
                        !string.Equals(norm, "sidebuttontranslate", StringComparison.OrdinalIgnoreCase))
                    {
                        names.Add(norm);
                    }
                }
            }
            catch
            {
                // Skip inaccessible or exited processes.
            }
            finally
            {
                proc.Dispose();
            }
        }

        var sorted = names.ToList();
        sorted.Sort(StringComparer.OrdinalIgnoreCase);
        return sorted;
    }
}
