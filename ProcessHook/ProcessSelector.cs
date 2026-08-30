using System.Diagnostics;
using System.Runtime.InteropServices;

namespace KillAni.ProcessHook;

/// <summary>
/// 进程选择：枚举当前登录会话中带可见窗口的 x64 进程。
/// hook.dll 与主程序都是 x64，因此只列出同位数（非 WOW64）目标。
/// </summary>
public static class ProcessSelector
{
    public sealed record ProcessItem(int Pid, string Name, string? Title)
    {
        public override string ToString()
            => Title is { Length: > 0 } t ? $"{Name} (PID {Pid}) — {t}" : $"{Name} (PID {Pid})";
    }

    public static IReadOnlyList<ProcessItem> ListWindowedProcesses()
    {
        var list = new List<ProcessItem>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == Environment.ProcessId) continue;
                if (p.MainWindowHandle == IntPtr.Zero) continue;
                if (!IsX64(p)) continue;
                list.Add(new ProcessItem(p.Id, SafeName(p), SafeTitle(p)));
            }
            catch
            {
                // 受保护进程等读取失败 → 跳过
            }
            finally
            {
                p.Dispose();
            }
        }
        return list.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string SafeName(Process p)
    {
        try { return p.ProcessName; } catch { return "?"; }
    }

    private static string SafeTitle(Process p)
    {
        try { return p.MainWindowTitle.Length > 0 ? p.MainWindowTitle : ""; }
        catch { return ""; }
    }

    /// <summary>是否 x64 进程（与主程序同位数才可注入）。</summary>
    public static bool IsX64(Process p)
    {
        if (IntPtr.Size != 8) return false;
        if (!IsWow64Process(p.Handle, out var wow64)) return true; // 读不到视为 x64
        return !wow64;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWow64Process(IntPtr hProcess, [MarshalAs(UnmanagedType.Bool)] out bool wow64Process);
}