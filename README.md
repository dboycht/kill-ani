# kill-ani

**⚠️ 本项目已停止开发（2026-08-30，用户决定）。**

按程序屏蔽 Windows 窗口动画的小工具（实验性质）。当前代码可构建、可运行，对**原生 x64 程序**的部分系统动画有效；但**无法实现其核心目标**（屏蔽浏览器 / Steam++ 等现代程序的全部内部动画），原因见下文「停止开发声明」。

---

## 停止开发声明

本项目最初目标：只关闭**指定程序**的窗口动画（包括窗口内部控件动画），等效于对该程序关闭性能选项里的动画项，而不影响系统与其他程序。

实测结论：**该目标对现代主流程序不可实现**，因为：

- **浏览器（Chrome / Edge / Firefox）** 的内部动画（标签页、按钮、菜单、滚动条等）由 Chromium 自行渲染，**不调用** `AnimateWindow`、**不查询** `SPI_GET*ANIMATION`，也**不是** DWM 窗口过渡——它自己画自己的动画；
- **Steam++（Watt Toolkit）** 是 .NET WPF 应用，WPF 动画是 `Storyboard`/依赖属性自绘，同样完全不经过系统动画 API；
- 系统级「性能选项关闭动画控件和元素」之所以对所有程序有效，是因为**系统控件库（comctl32 / user32 菜单）**尊重 `SPI` 设置——而 Chromium / WPF 不依赖这些系统控件做动画。

由于项目按用户要求定位为「**按程序**屏蔽」（不做系统级全局开关），而按程序只能拦截「目标进程经过系统动画 API 的调用」，因此对上述自绘程序**不存在可拦截的路径**。此路不通，遂停止开发。

**结论**：想关掉浏览器 / WPF 等自绘程序内部动画，只能由这些程序自身支持（如 Chromium 的 `prefers-reduced-motion`、系统无障碍设置），任何第三方进程级手段都做不到。系统级全局关闭动画应使用 Windows 原生的「性能选项」或注册表（本项目早期方案的一部分，已按用户要求移除）。

---

## 已实现（归档说明）

当前代码仍然可用，对以下场景有效：

- 选择任意带窗口的 **x64** 原生进程（同登录会话），注入 Hook；
- **DWM 窗口过渡禁用**：关闭窗口打开/关闭/最小化/最大化的系统过渡动画；
- **SPI 动画查询拦截**：拦截 `SystemParametersInfoW/A`，对动画查询（`SPI_GETANIMATION`、`SPI_GETCLIENTAREAANIMATION`、`SPI_GETMENUANIMATION`、`SPI_GETCOMBOBOXANIMATION`、`SPI_GETLISTBOXSMOOTHSCROLLING`、`SPI_GETTOOLTIPANIMATION`、`SPI_GETTOOLTIPFADE`）一律答复「已关闭」，其余参数透传；
- **AnimateWindow 拦截**：短路 `user32!AnimateWindow` 调用；
- 监控循环：新窗口 / 新加载模块自动处理；卸载时全部恢复；目标崩溃不影响本程序。

**无效场景（无法拦截）**：Chromium / WPF / Electron 等一切**自绘动画**；用 `GetProcAddress` 动态解析（如 .NET P/Invoke）的系统函数调用。

## 原理（30 秒版）

1. 把 `hook.dll`（x64 原生 DLL）用 `CreateRemoteThread + LoadLibraryW` 注入目标进程；
2. **DWM 过渡禁用**：`DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED)` 关闭窗口开合/最小化的系统过渡动画；
3. **SPI 动画查询过滤**：IAT Hook `SystemParametersInfoW/A`，动画查询返回「已关闭」，其余转发真实函数；
4. **AnimateWindow 拦截**：遍历目标进程已加载模块的导入表（IAT），把指向 `AnimateWindow` / `SystemParametersInfoW/A` 的槽位替换为 stub；
5. **监控循环**：每 2 秒重扫，新窗口自动禁用 DWM、新模块自动补 IAT 补丁；
6. 卸载按逆序恢复：停监控 → 恢复 IAT → 恢复 DWM 过渡 → `FreeLibrary`。

诊断日志：`%TEMP%\kill-ani-hook-<pid>.log`（`ATTACH patches=..` / `DWM windows=..` / `SPI action=..` / `BLOCK` / `DETACH patches_restored=..`）。

## 构建（归档）

环境：.NET 8 SDK（9.0 亦可），Visual Studio Build Tools（MSVC x64，**无需 Windows SDK**）。

```powershell
# 1) 生成 native hook.dll（无 CRT，自建 kernel32 导入库）
pwsh -File Native/hook/build-hook.ps1

# 2) 构建主程序
dotnet build kill-ani.csproj -c Release

# 产物：bin/Release/net8.0-windows/kill-ani.exe（连同同目录 hook.dll）
```

开发自测（可选）：

```powershell
pwsh -File dev/TestTarget/build-test-target.ps1
dotnet run --project dev/HookTest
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

## 历史

| 版本 | 说明 |
| --- | --- |
| 1.0.1 | 首版：按程序屏蔽窗口动画（层二），AnimateWindow IAT Hook + WinForms GUI |
| 1.0.1+ | 增强：DWM 过渡禁用；SystemParametersInfo 动画查询过滤（覆盖系统控件动画）；监控循环 |
| — | **停止开发**：自绘程序（Chromium / WPF）动画无按进程手段可拦截（2026-08-30） |

## 许可

MIT（见 LICENSE）。

---

*2026 · 按程序屏蔽窗口动画（已停止开发） · 实验性质，后果自负*