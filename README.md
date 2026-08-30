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
2. `hook.dll` 遍历目标进程所有已加载模块的导入表（IAT），把指向 `user32!AnimateWindow` 的槽位替换成自己的短路函数；
3. 目标进程再调用 `AnimateWindow` 时直接返回 `FALSE`，不播动画；
4. 卸载时先恢复 IAT 槽位，再 `FreeLibrary` 卸载 DLL。

诊断日志：`%TEMP%\kill-ani-hook-<pid>.log`。

## 使用

1. 确认以 **x64** 运行（本机 x64）。需要管理员权限才能注入权限更高的进程。
2. 启动 `kill-ani.exe`。
3. 下拉选择目标进程 → 「注入 Hook」。
4. 列表里看到「已生效」即成功；目标进程的窗口淡入淡出动画应已停止。
5. 「卸载选中 / 全部卸载」随时恢复。

## 局限（务必知悉）

| 局限 | 说明 |
| --- | --- |
| 仅拦截 IAT 调用 | 用 `GetProcAddress` 动态解析的调用（如 **.NET 程序的 P/Invoke**）不走导入表，**拦不到**；对 .NET/WPF 等应用效果有限 |
| 只处理 `AnimateWindow` | 仅拦截这一种动画 API；菜单动画、DWM 过渡、虚拟桌面切换等**不保证**生效 |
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