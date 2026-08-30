# kill-ani

按程序屏蔽 Windows 窗口动画的小工具（实验性质）。

Windows 自带的「动画效果」开关是全局一刀切，无法只关某个应用的动画；kill-ani 换一个思路——**针对指定进程**注入 Hook，拦截它调用的窗口动画 API，让该程序不再播放淡入淡出等窗口动画，而**系统与其他程序完全不受影响**。

> ⚠️ **实验功能**：进程注入无微软官方支持，可能被杀软拦截/隔离；目标进程理论上存在崩溃风险（本工具做了崩溃隔离：目标崩了不会拖垮 kill-ani 或系统）；虚拟桌面切换动画等**不经过 `AnimateWindow` 的实现无法拦截**。请自行评估后使用。

## 它能做什么

- 选择任意带窗口的 **x64** 进程（同登录会话），注入 Hook；
- 拦截该进程对 `user32!AnimateWindow` 的调用并**短路**（返回"动画失败"，调用方自行回退），从此该进程的窗口淡入淡出等动画不再播放；
- 随时卸载 Hook（恢复原样），进程退出后自动清理记录；
- 目标进程崩溃/被杀不影响本程序。

## 原理（30 秒版）

1. 把 `hook.dll`（x64 原生 DLL）用 `CreateRemoteThread + LoadLibraryW` 注入目标进程；
2. **DWM 过渡禁用**：枚举目标进程的所有窗口，设置 `DWMWA_TRANSITIONS_FORCEDISABLED`，直接关闭 Windows 打开/关闭/最小化/最大化窗口时的系统过渡动画（Win10/11 上这类动画由桌面窗口管理器 DWM 渲染）；
3. **SPI 动画查询拦截**：拦截目标进程对 `SystemParametersInfoW/A` 的调用，凡是查询动画状态的（`SPI_GETANIMATION`、`SPI_GETCLIENTAREAANIMATION`、`SPI_GETMENUANIMATION`、`SPI_GETCOMBOBOXANIMATION`、`SPI_GETLISTBOXSMOOTHSCROLLING`、`SPI_GETTOOLTIPANIMATION`、`SPI_GETTOOLTIPFADE`）一律答复「动画已关闭」——等效于对该进程关闭性能选项里的「窗口内的动画控件和元素」等动画项；其余参数原样转发，不影响正常行为；
4. **AnimateWindow 拦截**：遍历目标进程已加载模块的导入表（IAT），把指向 `user32!AnimateWindow` 及 `SystemParametersInfoW/A` 的槽位替换为短路/过滤函数；系统控件库（comctl32 等）与原生程序普遍走 IAT，会被覆盖；
5. **监控循环**：每 2 秒重扫——新窗口自动禁用 DWM 过渡、新加载的模块自动补打 IAT 补丁；
6. 卸载时按逆序恢复：停监控 → 恢复 IAT 槽位 → 恢复窗口 DWM 过渡 → `FreeLibrary` 卸载。

诊断日志：`%TEMP%\kill-ani-hook-<pid>.log`（`ATTACH patches=..` / `DWM windows=..` / `SPI action=..` / `BLOCK` / `DETACH patches_restored=..`）。

## 使用

1. 确认以 **x64** 运行（本机 x64）。需要管理员权限才能注入权限更高的进程。
2. 启动 `kill-ani.exe`。
3. 下拉选择目标进程 → 「注入 Hook」。
4. 列表里看到「已生效」即成功；目标进程的窗口淡入淡出动画应已停止。
5. 「卸载选中 / 全部卸载」随时恢复。

## 局限（务必知悉）

| 局限 | 说明 |
| --- | --- |
| 自绘动画无效 | **.NET/WPF、Electron 等应用自己画的动画**（非系统动画，不查系统 SPI）任何进程级手段都拦不住；它们的系统动画（DWM 过渡/DWM 相关 SPI）仍会被禁用 |
| 依赖 SPI 查询 | 内部控件动画屏蔽依赖"程序通过 IAT 查询 SPI_GET*ANIMATION"这一行为；多数原生程序与系统控件库（comctl32）会查询，能被覆盖；用 `GetProcAddress` 动态解析（如 .NET P/Invoke）的查询拦不到 |
| 动画类型覆盖 | DWM 窗口过渡（开合/最小化）+ `AnimateWindow` 淡入淡出 + SPI 动画查询族（控件/菜单/下拉/列表/工具提示动画）；系统菜单弹出动画本身由 user32/DWM 全局播放，不保证按进程生效 |
| 仅 x64 目标 | hook.dll 与主程序均为 x64，32 位进程不在列表中 |
| 管理员/权限 | 注入高权限或被保护进程会失败；请用管理员身份运行 |
| 杀软 | DLL 注入可能被杀软拦截/隔离，属正常现象 |

## 构建

环境：.NET 8 SDK（本机 9.0 亦可），Visual Studio Build Tools（MSVC x64，**无需 Windows SDK**）。

```powershell
# 1) 生成 native hook.dll（无 CRT，自建 kernel32 导入库，输出 Native/hook/build/x64/hook.dll）
pwsh -File Native/hook/build-hook.ps1

# 2) 构建主程序（自动把 hook.dll 复制到输出目录）
dotnet build kill-ani.csproj -c Release

# 产物：bin/Release/net8.0-windows/kill-ani.exe（连同同目录 hook.dll）
```

开发自测（可选）：

```powershell
pwsh -File dev/TestTarget/build-test-target.ps1   # 生成测试目标
dotnet run --project dev/HookTest                 # 端到端自动验证注入/拦截/卸载/崩溃隔离
```

## 目录结构

```
kill-ani/
├── kill-ani.csproj / Program.cs / MainForm.cs    # .NET 8 WinForms 主程序
├── ProcessHook/
│   ├── ProcessSelector.cs    # 带窗口的 x64 进程枚举
│   ├── AnimateWindowHook.cs  # P/Invoke 低层：注入 / 卸载（CreateRemoteThread）
│   └── HookManager.cs        # 高层管理：状态机、存活监控、崩溃隔离
├── Native/hook/
│   ├── hook.c                # 注入后执行 IAT Hook 的 x64 原生 DLL（无 CRT）
│   ├── kernel32-min.def      # 自建最小 kernel32 导入库
│   └── build-hook.ps1        # MSVC 构建脚本
└── dev/                      # 开发自测（TestTarget + HookTest）
```

## 许可

MIT（见 LICENSE）。

---

*2026 · 按程序屏蔽窗口动画 · 实验性质，后果自负*