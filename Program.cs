namespace KillAni;

/// <summary>
/// kill-ani 入口。
/// 项目定位：按程序（进程）屏蔽 Windows 窗口动画——对目标进程注入 hook.dll，
/// 用 IAT Hook 拦截 user32!AnimateWindow 并短路，使其不再播放淡入淡出等窗口动画。
/// 实验性质：DLL 注入无官方支持，可能被杀软拦截；目标崩溃不影响本程序。
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}