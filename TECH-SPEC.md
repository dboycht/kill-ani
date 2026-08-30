# kill-ani 技术规格与实现指南（交付给 Flash 模型）

> 本文档是 **kill-ani**（Windows 动画分离屏蔽工具）的详细技术规格，供后续交付给实现方（Flash 模型）编写代码使用。
> 本文档**只描述「做什么、怎么做、为什么」，不含最终代码**；实现方据此产出 C# / WinForms 源码。
>
> **架构总览（已与用户最终确认）**：kill-ani 采用**双层架构**——
> 1. **层一「按动画类型」**：对「能按单个动画独立开关」的动画，用官方 SPI / 注册表做各自独立开关（稳定可靠）。
> 2. **层二「按程序 Hook」**：对「无法按动画类型单独关闭」的动画（典型：虚拟桌面切换动画），不做成类型开关，改走「指定程序 → Hook 其窗口动画 API」的路线。
> 3. **交付顺序**：先完整交付**层一**，再做**层二 MVP**（单一 `AnimateWindow` Hook + 选进程界面，标注实验性质）。

---

## 1. 项目目标

Windows 自带的「设置 → 辅助功能 → 视觉效果 → 动画效果」开关是**全局一刀切**（要么全开、要么全关），无法只关某一类。kill-ani 的目标是提供「按动画类型」的独立开关；对无法类型化的动画（如虚拟桌面切换），提供「按程序」的屏蔽手段。

### 1.1 交付形态（已与用户确认）

| 项 | 决策 |
| --- | --- |
| 语言 / 框架 | C#（`.NET 8`）+ **WinForms** GUI |
| 项目名 | `kill-ani`，输出可执行文件 `kill-ani.exe` |
| 层一（按类型） | 3 类动画独立开关（见 §3） |
| 层二（按程序） | 单一 `AnimateWindow` Hook + 选进程界面，MVP / 实验性质 |
| 生效范围（层一） | 默认 **HKCU（当前用户）**，可选 **HKLM（全机器，需提权）** |
| 权限 | 默认免管理员；仅选 HKLM 时请求 UAC 提权 |
| 生效方式 | 写注册表 + 调用 `SystemParametersInfo` **立即生效**（无需注销） |
| 备份 / 还原 | **提供**（层一设置快照导出/还原） |
| 初始版本 | `1.0.1`（A.B.C） |

### 1.2 关键约束（务必遵守）

- **绝不删改用户与动画无关的注册表设置**：程序只动 `UserPreferencesMask` 中与动画相关的 bit，以及本项目的备份文件，其余一律保持原样。
- **HKCU 与 HKLM 数据必须分离**：同一程序不能混淆两个根键，UI 需明确显示当前目标根键。
- **默认安全**：所有操作默认作用于 `HKCU`，且提供「还原」能力，避免用户误操作无法恢复。
- **层二 Hook 必须可卸载、可崩溃隔离**：注入的目标应用崩溃时，不能连带 kill-ani 主程序或系统崩溃；提供明确的「卸载 Hook / 退出」路径。

---

## 2. 目录地图（推荐项目结构）

```
kill-ani/
├── kill-ani.csproj            # .NET 8 WinForms 项目文件（UseWindowsForms，OutputType=WinExe）
├── Program.cs                 # 入口：Main()，应用 DPI/视觉样式，启动主窗体
├── MainForm.cs                # 主窗体：层一 3 类动画开关 + 全局开关 + 备份/还原 + 根键选择 + 层二进程选择
├── MainForm.Designer.cs       # 窗体布局（或纯代码布局，见 §6）
├── Animation/                  # 层一：按类型
│   ├── AnimationType.cs       # 枚举：3 类 + 每类对应的 SPI 参数 / 注册表 bit 定义
│   ├── AnimationSettings.cs   # 核心：读/写 UserPreferencesMask、调 SystemParametersInfo
│   ├── RegistryScope.cs       # HKCU / HKLM 枚举 + 目标根键解析 + 提权检测
│   └── BackupRestore.cs       # 快照导出 / 导入还原
├── ProcessHook/                # 层二：按程序（MVP）
│   ├── ProcessSelector.cs      # 选择目标进程界面/逻辑
│   ├── AnimateWindowHook.cs   # 单一 AnimateWindow Hook（native DLL 调用封装）
│   └── HookManager.cs         # 注入/卸载、目标存活监控、崩溃隔离
├── Native/
│   ├── NativeMethods.cs       # P/Invoke：SystemParametersInfo 等 Win32 声明
│   └── hook/                   # （可选）独立的 native C++ DLL 项目，供真正 Hook 用
│       └── hook.dll
├── README.md                  # 面向用户（中文）
├── .gitignore                 # 排除 bin/ obj/ publish/ DEVELOPMENT.md 等
└── DEVELOPMENT.md             # 仅开发副本，不上传（见 §8）
```

---

## 3. 层一：按动画类型（3 类，官方 SPI / 注册表）

> 这是本项目的**核心可靠区**。务必先理解，再写代码。

Windows 的动画视觉特效主要由两个地方控制：

1. **`SystemParametersInfo`（SPI）系列 API** —— 系统级开关，有几个**相互独立**的参数，可做到真正的分离开关。
2. **注册表 `HKCU\Control Panel\Desktop\UserPreferencesMask`** —— 一个 4 字节 REG_BINARY 位掩码，多位各自控制一类特效，常与 SPI 联动。

### 3.1 三类动画 → 控制手段对照表

| # | 动画类型 | 用户语义 | 主控手段（SPI） | 关联注册表 bit / 位置 | 是否可「真正分离」 |
| --- | --- | --- | --- | --- | --- |
| A | 任务栏 / 窗口最小化、恢复动画 | 窗口最小化到任务栏、恢复时的缩放动画 | `SPI_SETCLIENTAREAANIMATION`（0x1043；GET 0x1042） | `UserPreferencesMask` 对应 bit（**待实现方核实**，见 §3.3） | ✅ 可分离 |
| B | 窗口打开 / 关闭淡入淡出 | 窗口显示/隐藏的淡入淡出、`AnimateWindow` 效果 | 受「动画」主开关 + `UserPreferencesMask` 特定 bit 控制 | `UserPreferencesMask` 中的动画相关 bit | ⚠️ 部分分离（见 §3.2 B） |
| C | 列表 / 菜单展开动画 | 菜单弹出、下拉框展开、列表滚动 | `SPI_SETMENUANIMATION`、`SPI_SETCOMBOBOXANIMATION`、`SPI_SETLISTBOXSMOOTHSCROLLING` | 对应 bit | ✅ 可分离 |

> **说明**：原需求中的「虚拟桌面切换动画」**不在层一**。因为它不能被官方 API 单独关闭，已移入**层二（按程序）** 处理（见 §3.5 与 §5）。

### 3.2 逐类实现要点

**A. 任务栏 / 最小化恢复动画（可分离）**
- 读：`SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, out bool, 0)`
- 写：`SystemParametersInfo(SPI_SETCLIENTAREAANIMATION, 0, value, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE)`
- 该调用会同步更新注册表对应 bit，并广播 `WM_SETTINGCHANGE` 立即生效。
- 值语义：`true` = 启用动画，`false` = 关闭动画。（注意：SPI 参数语义是「是否启用」，与「关闭动画」相反，命名需清晰。）

**B. 窗口淡入淡出（部分分离）**
- 微软**没有**独立的「窗口淡入淡出」SPI 参数；它主要受「显示动画」主开关 `SPI_GETANIMATION`（0x48）/ `SPI_SETANIMATION`（0x49）控制，并通过 `UserPreferencesMask` 的 bit 呈现。
- 实现策略：通过**直接读写 `UserPreferencesMask` 的对应 bit** 实现「独立于其他类型」的切换，**不触碰主开关本身**。
- ⚠️ **实现方必须核实**：`UserPreferencesMask` 中「淡入淡出」对应的确切 bit（见 §3.3），以微软官方文档和实测为准。

**C. 菜单 / 列表动画（可分离）**
- `SPI_GET/SETMENUANIMATION`（菜单淡入）
- `SPI_GET/SETCOMBOBOXANIMATION`（下拉框动画）
- `SPI_GET/SETLISTBOXSMOOTHSCROLLING`（列表平滑滚动）
- 三者相互独立，可分别控制。

### 3.3 `UserPreferencesMask` 位掩码参考（实现方必须核实）

> 注册表位置：`HKCU\Control Panel\Desktop\UserPreferencesMask`，类型 `REG_BINARY`，长度 4 字节（小端）。
> 以下 bit 描述来自[微软官方 UserPreferencesMask 文档](https://learn.microsoft.com/zh-cn/previous-versions/windows/it-pro/windows-2000-server/cc957204(v=technet.10))与社区整理，**实现方必须在代码中逐位实测核实**，因为不同 Windows 版本略有差异。

| Bit（低位起） | 含义（官方/社区整理） | 与动画关系 |
| --- | --- | --- |
| 0 | 菜单动画（Active Window/ComboBox 相关历史遗留） | 菜单动画一类 |
| 1 | 拖拽时显示窗口内容（Drag full windows） | 与「最小/恢复」效果相关 |
| 2 | 字体平滑 / 平滑滚动相关 | 字体/列表平滑 |
| 3 | 下拉框滑开动画（ComboBox animation） | 列表/菜单动画 |
| …（3 以上） | 阴影、字体平滑、光标等非动画项 | 本程序**不动** |

> **重要安全边界**：只修改「动画相关」bit，其余 bit（阴影、字体、光标等）**必须保留原值**。实现时采用「读 → 改对应 bit → 写回」的掩码方式，而不是整体覆盖。

### 3.4 权威参考链接（实现方阅读）

- [SystemParametersInfoW 函数（winuser.h）——UI 效果参数表，含 SPI_xxxANIMATION](https://learn.microsoft.com/zh-cn/windows/win32/api/winuser/nf-winuser-systemparametersinfow)
- [UserPreferencesMask（微软官方 previous-versions 文档）](https://learn.microsoft.com/zh-cn/previous-versions/windows/it-pro/windows-2000-server/cc957204(v=technet.10))
- [Client area animation parameter（SPI_GET/SETCLIENTAREAANIMATION）](https://learn.microsoft.com/windows/win32/winauto/client-area-animation)
- [OpenJDK/JavaFX reducedMotion 实现（参考 SPI_GETCLIENTAREAANIMATION 用法）](https://github.com/openjdk/jfx/pull/1592/files)

### 3.5 虚拟桌面切换动画 → 归入层二

- Windows **没有官方公开 API** 能单独关闭虚拟桌面切换动画（`Win+Ctrl+←/→` 的滑动过渡），它由壳（`explorer.exe`）内部私有实现。
- 因此**不在层一做类型开关**，改由**层二**处理：用户可**对 `explorer.exe` 等进程做 Hook（尽力而为，不保证成功）**。

---

## 4. 核心 API 定义（实现方 P/Invoke 声明，层一）

实现方需在 `NativeMethods.cs` 中声明至少以下 Win32 函数：

```text
// 动画参数读取/设置（BOOL 参数，语义 = 是否启用动画）
SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, ref bool, 0)
SystemParametersInfo(SPI_SETCLIENTAREAANIMATION, 0, bool, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE)
SystemParametersInfo(SPI_GETMENUANIMATION, 0, ref bool, 0)
SystemParametersInfo(SPI_SETMENUANIMATION, 0, bool, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE)
SystemParametersInfo(SPI_GETCOMBOBOXANIMATION, 0, ref bool, 0)
SystemParametersInfo(SPI_SETCOMBOBOXANIMATION, 0, bool, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE)
SystemParametersInfo(SPI_GETLISTBOXSMOOTHSCROLLING, 0, ref bool, 0)
SystemParametersInfo(SPI_SETLISTBOXSMOOTHSCROLLING, 0, bool, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE)
SystemParametersInfo(SPI_GETANIMATION, 0, ref bool, 0)   // 全局动画主开关
SystemParametersInfo(SPI_SETANIMATION, 0, bool, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE)
```

常量值（实现方必须对照官方 `winuser.h` 核实）：

| 常量 | 值 | 说明 |
| --- | --- | --- |
| `SPI_GETCLIENTAREAANIMATION` | `0x1042` | 读窗口内容区动画 |
| `SPI_SETCLIENTAREAANIMATION` | `0x1043` | 写窗口内容区动画 |
| `SPI_GETMENUANIMATION` | `0x1004` | 读菜单动画 |
| `SPI_SETMENUANIMATION` | `0x1005` | 写菜单动画 |
| `SPI_GETCOMBOBOXANIMATION` | `0x1006` | 读下拉框动画 |
| `SPI_SETCOMBOBOXANIMATION` | `0x1007` | 写下拉框动画 |
| `SPI_GETLISTBOXSMOOTHSCROLLING` | `0x1008` | 读列表平滑滚动 |
| `SPI_SETLISTBOXSMOOTHSCROLLING` | `0x1009` | 写列表平滑滚动 |
| `SPI_GETANIMATION` | `0x0048` | 读全局动画主开关 |
| `SPI_SETANIMATION` | `0x0049` | 写全局动画主开关 |
| `SPIF_UPDATEINIFILE` | `0x01` | 持久化到注册表 |
| `SPIF_SENDCHANGE` | `0x02` | 广播 WM_SETTINGCHANGE 立即生效 |

> ⚠️ **实现方必须用微软官方 `winuser.h` 逐一核实上述十六进制值**，上述为社区/文档整理参考，个别值可能因文档版本有出入（例如 MENUANIMATION/COMBOBOXANIMATION 的 GET/SET 数值序号需对照官方文档确认）。

---

## 5. 层二：按程序 Hook（MVP，实验性质）

> 目的：对**指定程序**屏蔽其窗口动画。原理是**拦截（Hook）该程序调用的动画 API**，让它以为「系统动画已关闭」，从而不播动画。**与层一的「改系统设置」是两套完全不同的机制。**

### 5.1 技术原理与关键事实

- **Hook 目标 API**：`AnimateWindow()`（窗口淡入淡出动画用的正是它）。MVP 阶段**只 Hook 这一个 API**。
- **Hook 手段**：对目标进程注入 DLL，用 `SetWindowsHookEx`（`WH_CALLWNDPROC`）或 MinHook/IAT Hook 拦截 `AnimateWindow` 调用。
- **效果**：让 `AnimateWindow` 对目标进程返回「动画已禁用」或直接短路（不执行），该程序就不再播窗口动画；系统和其他进程**完全不受影响**。

### 5.2 关键风险（必须如实告知实现方与用户）

| 维度 | 说明 |
| --- | --- |
| 无官方支持 | DLL 注入 + Hook 无微软官方支持，不同目标程序表现不一 |
| 杀软误报 | 进程注入常被安全软件拦截/隔离 |
| 崩溃风险 | Hook 可能导致目标程序崩溃，需**崩溃隔离**（目标崩了不能拖垮 kill-ani / 系统） |
| 提权要求 | 注入其他进程通常需管理员权限 |
| **虚拟桌面局限** | 虚拟桌面切换动画是 `explorer.exe` 内部私有实现，**大概率不经过 `AnimateWindow`**，MVP 阶段**不保证**能拦到；明确标注为「尽力而为」 |

### 5.3 MVP 交付范围

1. **进程选择界面**（`ProcessSelector.cs`）：列出当前运行的进程，用户选择目标（如浏览器、Office、`explorer.exe`）。
2. **单一 `AnimateWindow` Hook**（`AnimateWindowHook.cs` + 可选 native DLL）：拦截目标进程的 `AnimateWindow` 调用并短路。
3. **Hook 管理**（`HookManager.cs`）：
   - `Attach(pid)` / `Detach(pid)` 注入与卸载
   - 目标进程退出时自动清理
   - 崩溃隔离：Hook 注入失败或目标崩溃时，kill-ani 主程序不崩溃
4. **UI 标注**：层二面板明确标注「实验功能，可能被安全软件拦截；虚拟桌面动画不保证生效」。

### 5.4 后续（非本期）扩展方向

- Hook 更多动画 API（`SystemParametersInfo(SPI_GETANIMATION)`、菜单相关、DWM 过渡）。
- 针对 `explorer.exe` 深挖虚拟桌面切换动画的内部实现（专属 Hook）。
- 白名单/黑名单批量管理。

---

## 6. 核心引擎设计（层一，AnimationSettings.cs）

### 6.1 数据模型

```text
enum AnimationType {
    MinimizeRestore,   // A：任务栏/最小化恢复    → SPI_CLIENTAREAANIMATION
    WindowFade,        // B：窗口淡入淡出          → UserPreferencesMask bit
    MenuList,          // C：菜单/列表展开         → SPI_MENUANIMATION 等
}
```

### 6.2 核心方法（实现方按此签名实现）

```text
class AnimationSettings {
    void SetScope(RegistryScope scope);              // HKCU / HKLM
    RegistryScope CurrentScope { get; }

    bool GetState(AnimationType t);                  // true=启用，false=关闭
    void SetState(AnimationType t, bool enabled);    // 立即生效
    void SetAll(bool enabled);                       // 一键全开/全关

    byte[] ReadRawMask();                            // UserPreferencesMask 原始快照
    void WriteRawMask(byte[] mask);                  // 掩码写回，只改动画 bit
}
```

### 6.3 写回策略（关键）

- **SPI 参数**：优先用 `SystemParametersInfo(SPI_SETxxx, ...)`，自动同时写注册表并广播刷新，最可靠。
- **`UserPreferencesMask`**：只对「无对应 SPI」的动画（B 类淡入淡出）用「读 4 字节 → `&`/`|` 掩码改目标 bit → 写回」，**其余 bit 原样保留**。
- **写回后**：若直接写注册表，需手动广播 `WM_SETTINGCHANGE`（`SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, ...)`）；走 SPI 则已自动广播。

---

## 7. GUI 设计（MainForm.cs）

### 7.1 界面布局（自上而下）

1. **顶部 GroupBox「生效范围」（层一）**：两个单选 `当前用户 (HKCU)` / `所有用户 (HKLM)`。切 HKLM 时若未提权，弹 UAC 并提权重启。
2. **中部 GroupBox「按动画类型开关」（层一）**：3 个 `CheckBox`：
   - `[ ] 任务栏 / 最小化恢复动画`
   - `[ ] 窗口打开 / 关闭淡入淡出`
   - `[ ] 列表 / 菜单展开动画`
   - 勾选 = **启用动画**，不勾选 = **关闭动画**。
3. **全局操作区（层一）**：按钮「全部启用」「全部禁用」「立即应用」。
4. **GroupBox「按程序屏蔽（实验）」（层二）**：进程选择下拉框 + 「注入 Hook」「卸载 Hook」按钮，并标注实验/风险说明。
5. **备份 / 还原区（层一）**：
   - 「导出当前设置快照…」→ JSON（3 类状态 + UserPreferencesMask 4 字节 + 根键 + 时间戳）
   - 「从快照还原…」→ 读取 JSON 恢复
6. **底部状态栏**：当前根键、上次操作结果（成功/失败 + 错误信息）。

### 7.2 交互逻辑要点

- 层一复选框变化**不立即写**，等「立即应用」或「全部启用/禁用」后批量应用；「全部启用/禁用」可即时生效。
- 读取当前状态在 `Form_Load` 执行并反射到复选框。
- **HKLM 提权**：检测是否管理员；选 HKLM 且非管理员时，提示并 `ProcessStartInfo.Verb = "runas"` 重启自身。
- 层二 Hook 注入前需确认管理员；注入失败/目标崩溃时给出明确提示，不崩溃。

---

## 8. 备份 / 还原格式（层一，BackupRestore.cs）

快照 JSON 结构（示例，字段名实现方可调整但需稳定）：

```json
{
  "schemaVersion": 1,
  "savedAt": "2026-08-01T12:00:00+08:00",
  "scope": "HKCU",
  "states": {
    "MinimizeRestore": true,
    "WindowFade": true,
    "MenuList": true
  },
  "userPreferencesMaskHex": "9E1E0780"
}
```

- `userPreferencesMaskHex`：`UserPreferencesMask` 的 4 字节十六进制，用于精确还原。
- 还原时：按 `states` 逐类 `SetState`，可选恢复 `UserPreferencesMask`（仅当用户确认）。
- 层二（Hook）**不纳入备份**（进程状态动态变化，无备份意义）。

---

## 9. 项目文档与发布（按 AGENTS.md 约定）

1. **README.md**：面向用户（中文），说明用途、三层能力（类型开关 + 按程序 Hook）、局限（虚拟桌面尽力而为）、备份还原、权限、风险。
2. **DEVELOPMENT.md**：仅留开发副本，**不上传 GitHub**，包含目录地图、核心机制、易踩坑、发布流程、已知问题。
3. **.gitignore**：排除 `bin/`、`obj/`、`publish/`、`*.user`、`.vs/`、`DEVELOPMENT.md`、`Native/hook/build/` 等。
4. **版本号**：`csproj` 中 `Version` = `1.0.1`（只在用户明确说「定版/打 tag」时才升号打 tag）。
5. **上传位置**（canonical）：`D:\code\github_repository\kill-ani`；GitHub 地址待用户提供/创建后确认。开发副本 `D:\code\DeepSeekHarness\kill-ani` 与 canonical 保持同步（排除 DEVELOPMENT.md、bin/obj/publish）。

---

## 10. 实现方（Flash 模型）的编写任务清单

**层一（本期完整交付）：**

- [ ] 1. `kill-ani.csproj`（.NET 8，WinForms，`OutputType=WinExe`，`TargetFramework=net8.0-windows`，`UseWindowsForms=true`）
- [ ] 2. `Program.cs`（入口 + 授权上下文初始化）
- [ ] 3. `Native/NativeMethods.cs`（P/Invoke SystemParametersInfo + SendMessageTimeout）
- [ ] 4. `Animation/AnimationType.cs`（枚举 + SPI 常量映射，3 类）
- [ ] 5. `Animation/RegistryScope.cs`（HKCU/HKLM + 提权检测）
- [ ] 6. `Animation/AnimationSettings.cs`（读/写状态、掩码写回 UserPreferencesMask）
- [ ] 7. `Animation/BackupRestore.cs`（JSON 快照导出/导入）
- [ ] 8. `MainForm.cs` + `MainForm.Designer.cs`（GUI，见 §7）

**层二（本期 MVP / 实验）：**

- [ ] 9. `ProcessHook/ProcessSelector.cs`（进程选择）
- [ ] 10. `ProcessHook/AnimateWindowHook.cs`（单一 AnimateWindow Hook 封装）
- [ ] 11. `ProcessHook/HookManager.cs`（注入/卸载、崩溃隔离）
- [ ] 12. （可选）`Native/hook/` native DLL 项目（真正 Hook 用）

**收尾：**

- [ ] 13. `README.md`、`.gitignore`
- [ ] 14. `DEVELOPMENT.md`（仅开发副本）
- [ ] 15. `dotnet build` 编译通过，产出 `kill-ani.exe`

---

## 11. 待实现方回到本文档确认的「开放问题」

1. `SPI_GET/SETMENUANIMATION`、`COMBOBOXANIMATION`、`LISTBOXSMOOTHSCROLLING` 的**确切常量值**（务必对照官方 `winuser.h`）。
2. `UserPreferencesMask` 中「窗口淡入淡出」对应的**确切 bit 位**（需实测验证）。
3. 层二 Hook 的 native DLL 采用**托管层 vs 独立 C++ DLL** 哪种实现（MVP 建议独立 C++ DLL，注入更可靠；需实现方与用户确认）。
4. 层二对 `explorer.exe` 的 Hook 是否纳入 MVP（默认纳入「尽力而为」项，UI 标注不保证生效）。
