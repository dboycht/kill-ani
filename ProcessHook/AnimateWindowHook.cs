using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace KillAni.ProcessHook;

/// <summary>
/// 低层注入封装：把 hook.dll 注入目标进程（WriteProcessMemory + CreateRemoteThread + LoadLibraryW），
/// 或卸载（CreateRemoteThread + FreeLibrary，卸载时 hook.dll 的 DLL_PROCESS_DETACH 会先恢复 IAT）。
/// 同一登录会话、同权限级的目标进程无需管理员即可注入；权限更高或被保护的目标会失败并抛出异常。
/// </summary>
public static class AnimateWindowHook
{
    public const string HookDllName = "hook.dll";

    // OpenProcess 所需权限掩码（同用户进程无需管理员）
    private const uint PROCESS_CREATE_THREAD = 0x0002;
    private const uint PROCESS_QUERY_INFORMATION = 0x0400;
    private const uint PROCESS_VM_OPERATION = 0x0008;
    private const uint PROCESS_VM_WRITE = 0x0020;
    private const uint PROCESS_VM_READ = 0x0010;

    private const uint MEM_COMMIT = 0x1000;
    private const uint MEM_RESERVE = 0x2000;
    private const uint MEM_RELEASE = 0x8000;
    private const uint PAGE_READWRITE = 0x04;
    private const uint TH32CS_SNAPMODULE = 0x00000008;
    private const uint TH32CS_SNAPMODULE32 = 0x00000010;

    /// <summary>定位 hook.dll：优先程序目录（构建时自动复制）。</summary>
    public static string ResolveHookDllPath()
    {
        var p = Path.Combine(AppContext.BaseDirectory, HookDllName);
        if (!File.Exists(p))
            throw new FileNotFoundException(
                $"找不到 {HookDllName}。请先运行 Native/hook/build-hook.ps1 生成它，并确保它与 kill-ani.exe 同目录。", p);
        return p;
    }

    /// <summary>把 hook.dll 注入目标进程。阻塞直到注入完成（最长 15 秒）。</summary>
    public static void Inject(int pid, string dllPath)
    {
        var hProc = OpenProcess(
            PROCESS_CREATE_THREAD | PROCESS_QUERY_INFORMATION |
            PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ,
            false, pid);
        if (hProc == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(),
                $"OpenProcess 失败（PID {pid}）。目标可能权限更高（需管理员）或被系统保护。");

        IntPtr hThread = IntPtr.Zero;
        IntPtr remoteMem = IntPtr.Zero;
        try
        {
            var loadLib = GetProcAddress(GetModuleHandle("kernel32.dll"), "LoadLibraryW");
            if (loadLib == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "取 LoadLibraryW 地址失败");

            var bytes = Encoding.Unicode.GetBytes(dllPath + "\0");
            remoteMem = VirtualAllocEx(hProc, IntPtr.Zero, (nuint)bytes.Length, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (remoteMem == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "VirtualAllocEx 失败");

            if (!WriteProcessMemory(hProc, remoteMem, bytes, bytes.Length, out var bytesWritten) || bytesWritten != bytes.Length)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "WriteProcessMemory 失败");

            hThread = CreateRemoteThread(hProc, IntPtr.Zero, 0, loadLib, remoteMem, 0, out _);
            if (hThread == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateRemoteThread 失败");

            if (WaitForSingleObject(hThread, 15_000) != 0)
                throw new TimeoutException("注入超时（目标进程可能无响应）");

            if (!GetExitCodeThread(hThread, out var hmod) || hmod == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "LoadLibraryW 在目标进程中失败（可能被目标拒绝加载）");
        }
        finally
        {
            if (hThread != IntPtr.Zero) CloseHandle(hThread);
            if (remoteMem != IntPtr.Zero) VirtualFreeEx(hProc, remoteMem, 0, MEM_RELEASE);
            if (hProc != IntPtr.Zero) CloseHandle(hProc);
        }
    }

    /// <summary>从目标进程卸载 hook.dll（卸载过程会先恢复 IAT 再 FreeLibrary）。</summary>
    public static void Unload(int pid)
    {
        using var _ = Process.GetProcessById(pid); // 抛 ArgumentException 若进程不存在

        var hProc = OpenProcess(PROCESS_CREATE_THREAD | PROCESS_QUERY_INFORMATION | PROCESS_VM_OPERATION, false, pid);
        if (hProc == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"OpenProcess 失败（PID {pid}）。可能需要管理员权限。");

        IntPtr hThread = IntPtr.Zero;
        try
        {
            var hmod = FindRemoteModule(pid, HookDllName)
                ?? throw new InvalidOperationException($"目标进程（PID {pid}）中未找到 {HookDllName}（可能未注入或已退出）");

            var freeLib = GetProcAddress(GetModuleHandle("kernel32.dll"), "FreeLibrary");
            if (freeLib == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "取 FreeLibrary 地址失败");

            hThread = CreateRemoteThread(hProc, IntPtr.Zero, 0, freeLib, hmod, 0, out var threadId);
            if (threadId == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateRemoteThread 失败");

            if (WaitForSingleObject(hThread, 15_000) != 0)
                throw new TimeoutException("卸载超时（目标进程可能无响应）");
        }
        finally
        {
            if (hThread != IntPtr.Zero) CloseHandle(hThread);
            if (hProc != IntPtr.Zero) CloseHandle(hProc);
        }
    }

    /// <summary>在目标进程中查找指定模块的基址（用于 FreeLibrary）。找不到返回 null。</summary>
    private static IntPtr? FindRemoteModule(int pid, string moduleName)
    {
        var snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, (uint)pid);
        if (snap == new IntPtr(-1)) return null;

        try
        {
            var me = new MODULEENTRY32W { dwSize = (uint)Marshal.SizeOf<MODULEENTRY32W>() };
            if (!Module32FirstW(snap, ref me)) return null;
            do
            {
                if (string.Equals(me.szModule, moduleName, StringComparison.OrdinalIgnoreCase))
                    return me.hModule;
            }
            while (Module32NextW(snap, ref me));
            return null;
        }
        finally
        {
            CloseHandle(snap);
        }
    }

    // ---------- P/Invoke ----------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MODULEENTRY32W
    {
        public uint dwSize;
        public uint th32ModuleID;
        public uint th32ProcessID;
        public uint GlblcntUsage;
        public uint ProccntUsage;
        public IntPtr modBaseAddr;
        public uint modBaseSize;
        public IntPtr hModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExePath;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, nuint dwSize, uint flAllocationType, uint flProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, nuint dwSize, uint dwFreeType);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int nSize, out int lpNumberOfBytesWritten);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateRemoteThread(IntPtr hProcess, IntPtr lpThreadAttributes, nuint dwStackSize, IntPtr lpStartAddress, IntPtr lpParameter, uint dwCreationFlags, out uint lpThreadId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeThread(IntPtr hThread, out IntPtr lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Module32FirstW(IntPtr hSnapshot, ref MODULEENTRY32W lpme);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Module32NextW(IntPtr hSnapshot, ref MODULEENTRY32W lpme);
}