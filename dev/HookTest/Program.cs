using System.Diagnostics;
using KillAni.ProcessHook;

namespace HookTest;

/// <summary>
/// 端到端验证 kill-ani 的层二 Hook：
///   1) 启动 dev TestTarget（native，IAT 调用 AnimateWindow）
///   2) HookManager.Attach 注入 hook.dll
///   3) 等待 3.5s —— TestTarget 每 1.5s 调一次 AnimateWindow
///   4) 读 %TEMP%\kill-ani-hook-&lt;pid&gt;.log，验证 ATTACH + BLOCK（拦截成功）
///   5) Detach 卸载，验证 DETACH + 目标进程未崩溃（崩溃隔离）
/// 退出码：0 通过，1 失败。
/// </summary>
internal static class Program
{
    private const string HookLogPrefix = "kill-ani-hook-";

    private static int Main()
    {
        Console.WriteLine("== kill-ani HookTest ==");
        var log = new List<string>();
        bool ok = true;

        try
        {
            // 1. 定位并启动 TestTarget
            var targetExe = LocateTestTarget();
            Console.WriteLine($"[1] TestTarget: {targetExe}");
            using var target = Process.Start(new ProcessStartInfo
            {
                FileName = targetExe,
                UseShellExecute = true,
            }) ?? throw new InvalidOperationException("启动 TestTarget 失败");
            log.Add($"launched pid={target.Id}");

            // 2. 等窗口出现
            var deadline = DateTime.Now.AddSeconds(10);
            while (DateTime.Now < deadline && target.MainWindowHandle == IntPtr.Zero)
            {
                target.Refresh();
                if (target.HasExited)
                    throw new InvalidOperationException($"TestTarget 提前退出，code={target.ExitCode}");
                Thread.Sleep(200);
            }
            if (target.MainWindowHandle == IntPtr.Zero)
                throw new InvalidOperationException("TestTarget 窗口 10s 内未出现");
            Console.WriteLine($"[2] TestTarget 窗口就绪 (pid={target.Id})");

            // 3. 注入
            var mgr = new HookManager();
            mgr.Attach(target.Id, "test-target", null);
            var entry = mgr.GetEntry(target.Id);
            if (entry == null || entry.State != HookState.Active)
                throw new InvalidOperationException($"注入未生效：{(entry?.Error ?? "无条目")}");
            Console.WriteLine("[3] 注入成功（状态 Active）");

            // 4. 等 3.5s（TestTarget 触发 2 次 AnimateWindow），目标应仍存活
            Thread.Sleep(3500);
            if (target.HasExited)
                throw new InvalidOperationException("注入后目标进程崩溃（崩溃隔离失败）！");
            Console.WriteLine("[4] 3.5s 后目标仍存活（无崩溃）");

            // 5. 验证日志：ATTACH + BLOCK
            var attachLog = ReadHookLog(target.Id);
            log.Add($"attach-log: {attachLog}");
            Console.WriteLine($"[5] hook 日志: {attachLog}");
            if (!attachLog.Contains("ATTACH"))
                throw new InvalidOperationException("日志缺少 ATTACH（hook.dll 未注入？）");
            if (!attachLog.Contains("BLOCK"))
                throw new InvalidOperationException("日志缺少 BLOCK（AnimateWindow 未被拦截？）");
            if (!attachLog.Contains("SPI action="))
                throw new InvalidOperationException("日志缺少 SPI 拦截记录（SystemParametersInfo 动画查询未被拦截？）");
            var dwmMatch = System.Text.RegularExpressions.Regex.Match(attachLog, @"DWM windows=(\d+)");
            if (!dwmMatch.Success || int.Parse(dwmMatch.Groups[1].Value) < 1)
                throw new InvalidOperationException("日志缺少 DWM 窗口禁用（DWM 过渡未生效？）");

            // 6. 卸载，验证 DETACH + 目标未崩
            mgr.Detach(target.Id);
            Thread.Sleep(1000);
            if (target.HasExited)
                throw new InvalidOperationException("卸载后目标崩溃！");
            var detachLog = ReadHookLog(target.Id);
            log.Add($"detach-log: {detachLog}");
            Console.WriteLine($"[6] 卸载后日志: {detachLog}");
            if (!detachLog.Contains("DETACH"))
                throw new InvalidOperationException("日志缺少 DETACH（卸载未执行？）");

            Console.WriteLine("[7] 清理目标进程");
            try { target.Kill(); } catch { }
            target.WaitForExit(3000);

            Console.WriteLine();
            Console.WriteLine("== PASS：AnimateWindow 拦截/卸载/崩溃隔离 全部验证通过 ==");
        }
        catch (Exception ex)
        {
            ok = false;
            Console.Error.WriteLine($"== FAIL：{ex.Message}");
        }

        // 兜底清理：杀掉可能残留的 TestTarget
        foreach (var p in Process.GetProcessesByName("test-target"))
        {
            try { p.Kill(); } catch { }
            p.Dispose();
        }

        Console.WriteLine("--- 事件日志 ---");
        foreach (var l in log) Console.WriteLine(l);
        return ok ? 0 : 1;
    }

    private static string LocateTestTarget()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "TestTarget", "build", "x64", "test-target.exe"),
            Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "dev", "TestTarget", "build", "x64", "test-target.exe")),
            Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "TestTarget", "build", "x64", "test-target.exe")),
        };
        foreach (var c in candidates)
            if (File.Exists(c)) return c;
        throw new FileNotFoundException("找不到 test-target.exe（请先运行 dev/TestTarget/build-test-target.ps1）\n   尝试过: " + string.Join("\n    ", candidates));
    }

    private static string ReadHookLog(int pid)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{HookLogPrefix}{pid}.log");
        if (!File.Exists(path)) return "(无日志文件 " + path + ")";

        // hook.dll 在目标进程卸载前一直持有该句柄；用 FileShare.ReadWrite 并重试（防御性，兼顾杀软瞬时占用）
        var deadline = DateTime.Now.AddSeconds(4);
        while (true)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var sr = new StreamReader(fs);
                return sr.ReadToEnd().Replace("\r", "").Replace("\n", "\\n");
            }
            catch (IOException) when (DateTime.Now < deadline)
            {
                Thread.Sleep(150);
            }
        }
    }
}