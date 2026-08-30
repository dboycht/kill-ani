using System.Diagnostics;
using System.Security.Principal;
using KillAni.ProcessHook;

namespace KillAni;

/// <summary>
/// 主窗体：进程选择 + 注入/卸载 Hook + 已屏蔽列表 + 状态栏。
/// 纯代码布局（无 Designer 文件）。
/// </summary>
public sealed class MainForm : Form
{
    private readonly HookManager _manager = new();
    private readonly System.Windows.Forms.Timer _pruneTimer;

    private ComboBox _cboProcess = null!;
    private Button _btnRefresh = null!;
    private Button _btnAttach = null!;
    private ListView _lvHooked = null!;
    private Button _btnDetachSel = null!;
    private Button _btnDetachAll = null!;
    private Label _lblAdmin = null!;
    private Button _btnElevate = null!;
    private StatusStrip _status = null!;
    private ToolStripStatusLabel _lblScope = null!;
    private ToolStripStatusLabel _lblResult = null!;

    private bool _busy; // 注入中防止重复点击

    public MainForm()
    {
        Text = "kill-ani — 按程序屏蔽窗口动画（实验）";
        ClientSize = new Size(680, 500);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;

        BuildLayout();

        _manager.EntryAdded += h => SafeUi(() => OnEntryChanged(h));
        _manager.EntryRemoved += h => SafeUi(() => OnEntryChanged(h));

        _pruneTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _pruneTimer.Tick += (_, _) => _manager.PruneExited();
        _pruneTimer.Start();

        Load += (_, _) =>
        {
            RefreshAdminUi();
            RefreshProcessList();
            RefreshListView();
            SetResult("就绪");
        };

        FormClosing += (_, _) =>
        {
            _pruneTimer.Stop();
            SetResult("正在卸载全部 Hook…");
            try { _manager.Dispose(); } catch { /* 退出清理尽力而为 */ }
        };
    }

    // ---------- 布局 ----------

    private void BuildLayout()
    {
        Font = new Font("Microsoft YaHei UI", 9F);

        var top = 12;

        var lblIntro = new Label
        {
            Text = "选择一个进程并注入 Hook，屏蔽其窗口淡入淡出动画（拦截 AnimateWindow）。\n" +
                   "实验功能：进程注入无官方支持，可能被杀软拦截；虚拟桌面等私有动画不保证生效。",
            AutoSize = true,
            ForeColor = Color.FromArgb(0x8B, 0x00, 0x00),
            Location = new Point(16, top),
        };
        Controls.Add(lblIntro);
        top += lblIntro.Height + 10;

        // ---- 目标进程 ----
        var grpTarget = new GroupBox { Text = "目标进程", Location = new Point(12, top), Size = new Size(656, 86) };
        _cboProcess = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new Point(16, 28),
            Width = 520,
        };
        _btnRefresh = new Button { Text = "刷新列表", Location = new Point(545, 26), Size = new Size(96, 28) };
        _btnRefresh.Click += (_, _) => RefreshProcessList();
        _btnAttach = new Button { Text = "注入 Hook", Location = new Point(16, 56), Size = new Size(120, 26) };
        _btnAttach.Click += async (_, _) => await OnAttachClickAsync();
        grpTarget.Controls.AddRange(new Control[] { _cboProcess, _btnRefresh, _btnAttach });
        Controls.Add(grpTarget);
        top += grpTarget.Height + 10;

        // ---- 已屏蔽列表 ----
        var grpHooked = new GroupBox { Text = "已屏蔽进程", Location = new Point(12, top), Size = new Size(656, 220) };
        _lvHooked = new ListView
        {
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            MultiSelect = false,
            Location = new Point(16, 24),
            Size = new Size(624, 160),
        };
        _lvHooked.Columns.Add("进程", 140);
        _lvHooked.Columns.Add("PID", 70);
        _lvHooked.Columns.Add("状态", 200);
        _lvHooked.Columns.Add("注入时间", 120);
        _lvHooked.Columns.Add("错误", 180);
        _btnDetachSel = new Button { Text = "卸载选中", Location = new Point(16, 190), Size = new Size(100, 26) };
        _btnDetachSel.Click += (_, _) => OnDetachSelected();
        _btnDetachAll = new Button { Text = "全部卸载", Location = new Point(124, 190), Size = new Size(100, 26) };
        _btnDetachAll.Click += (_, _) => OnDetachAll();
        grpHooked.Controls.AddRange(new Control[] { _lvHooked, _btnDetachSel, _btnDetachAll });
        Controls.Add(grpHooked);
        top += grpHooked.Height + 8;

        // ---- 权限提示 ----
        _lblAdmin = new Label
        {
            Text = "",
            AutoSize = true,
            ForeColor = Color.FromArgb(0x8B, 0x00, 0x00),
            Location = new Point(16, top),
        };
        _btnElevate = new Button
        {
            Text = "以管理员身份重启",
            Location = new Point(320, top - 2),
            Size = new Size(150, 26),
            Visible = false,
        };
        _btnElevate.Click += (_, _) => RelaunchElevated();
        Controls.Add(_lblAdmin);
        Controls.Add(_btnElevate);
        top += 34;

        // ---- 状态栏 ----
        _status = new StatusStrip();
        _lblScope = new ToolStripStatusLabel("未启动");
        _lblResult = new ToolStripStatusLabel("") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        _status.Items.Add(_lblScope);
        _status.Items.Add(_lblResult);
        Controls.Add(_status);
    }

    // ---------- 数据 ----------

    private void RefreshAdminUi()
    {
        var isAdmin = IsAdministrator();
        _lblAdmin.Text = isAdmin
            ? "权限：管理员。"
            : "权限：普通用户。注入权限更高的进程可能失败，可点击右侧按钮以管理员身份重启。";
        _lblAdmin.Visible = true;
        _btnElevate.Visible = !isAdmin;
        _lblScope.Text = isAdmin ? "管理员" : "普通用户";
    }

    private static bool IsAdministrator()
        => new WindowsPrincipal(WindowsIdentity.GetCurrent())
            .IsInRole(WindowsBuiltInRole.Administrator);

    private void RelaunchElevated()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = Application.ExecutablePath,
                UseShellExecute = true,
                Verb = "runas",
            };
            Process.Start(psi);
            Application.Exit();
        }
        catch (Exception ex)
        {
            SetResult($"提权重启失败：{ex.Message}");
        }
    }

    private void RefreshProcessList()
    {
        var items = ProcessSelector.ListWindowedProcesses();
        var selected = _cboProcess.SelectedItem as ProcessSelector.ProcessItem;

        _cboProcess.BeginUpdate();
        _cboProcess.Items.Clear();
        foreach (var it in items) _cboProcess.Items.Add(it);
        if (selected != null)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Pid == selected.Pid)
                {
                    _cboProcess.SelectedIndex = i;
                    break;
                }
            }
        }
        _cboProcess.EndUpdate();

        // 列表为空且进程较少时给提示
        if (_cboProcess.Items.Count == 0)
            SetResult("没有找到可注入的窗口进程（仅列出 x64 且带窗口的进程）。");
        else
            SetResult($"已刷新进程列表（{_cboProcess.Items.Count} 个）。");
    }

    private async Task OnAttachClickAsync()
    {
        if (_busy) return;
        if (_cboProcess.SelectedItem is not ProcessSelector.ProcessItem item)
        {
            SetResult("请先选择一个目标进程。");
            return;
        }
        if (_manager.Contains(item.Pid))
        {
            SetResult($"PID {item.Pid} 已在屏蔽列表中。");
            return;
        }
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, AnimateWindowHook.HookDllName)))
        {
            SetResult($"缺少 {AnimateWindowHook.HookDllName}！请先运行 Native\\hook\\build-hook.ps1 生成。");
            return;
        }

        _busy = true;
        _btnAttach.Enabled = false;
        SetResult($"正在注入 PID {item.Pid}（{item.Name}）…");
        try
        {
            await Task.Run(() => _manager.Attach(item.Pid, item.Name, item.Title));
            var e = _manager.GetEntry(item.Pid);
            if (e != null && e.State == HookState.Active)
                SetResult($"注入成功：{item.Name}（PID {item.Pid}）的 AnimateWindow 已被屏蔽。");
            else
                SetResult($"注入失败：{e?.Error ?? "未知错误"}");
        }
        catch (Exception ex)
        {
            SetResult($"注入出错：{ex.Message}");
        }
        finally
        {
            _busy = false;
            _btnAttach.Enabled = true;
        }
    }

    private void OnDetachSelected()
    {
        if (_lvHooked.SelectedItems.Count == 0)
        {
            SetResult("请先在列表中选择要卸载的进程。");
            return;
        }
        if (_lvHooked.SelectedItems[0].Tag is not HookEntry entry) return;
        _busyOp(_ => _manager.Detach(entry.Pid), $"正在卸载 PID {entry.Pid}…");
    }

    private void OnDetachAll()
    {
        if (_manager.Entries.Count == 0)
        {
            SetResult("当前没有已屏蔽的进程。");
            return;
        }
        _busyOp(_ => _manager.DetachAll(), "正在全部卸载…");
    }

    private void _busyOp(Action<object?> op, string busyMsg)
    {
        if (_busy) return;
        _busy = true;
        _btnDetachSel.Enabled = false;
        _btnDetachAll.Enabled = false;
        SetResult(busyMsg);
        try
        {
            Task.Run(() =>
            {
                try { op(null); }
                catch (Exception ex) { SafeUi(() => SetResult($"操作出错：{ex.Message}")); }
            }).ContinueWith(_ =>
            {
                SafeUi(() =>
                {
                    _busy = false;
                    _btnDetachSel.Enabled = true;
                    _btnDetachAll.Enabled = true;
                });
            });
        }
        catch
        {
            _busy = false;
            _btnDetachSel.Enabled = true;
            _btnDetachAll.Enabled = true;
        }
    }

    private void OnEntryChanged(HookEntry entry)
    {
        RefreshListView();
        if (entry.State == HookState.Active)
            SetResult($"已屏蔽 {entry.ProcessName}（PID {entry.Pid}）。");
        else if (entry.State == HookState.Failed && entry.Error != null)
            SetResult($"操作未完成（PID {entry.Pid}）：{entry.Error}");
    }

    private void RefreshListView()
    {
        _lvHooked.BeginUpdate();
        _lvHooked.Items.Clear();
        foreach (var e in _manager.Entries)
        {
            var status = e.State switch
            {
                HookState.Injecting => "注入中…",
                HookState.Active => "已生效（AnimateWindow 已拦截）",
                HookState.Failed => $"失败",
                HookState.Removed => "已移除",
                _ => e.State.ToString(),
            };
            var item = new ListViewItem(new[]
            {
                e.ProcessName,
                e.Pid.ToString(),
                status,
                e.HookedAt.ToString("HH:mm:ss"),
                e.Error ?? "",
            });
            item.Tag = e;
            if (e.State == HookState.Failed) item.ForeColor = Color.Firebrick;
            _lvHooked.Items.Add(item);
        }
        _lvHooked.EndUpdate();
    }

    private void SafeUi(Action action)
    {
        if (IsDisposed) return;
        try
        {
            if (InvokeRequired) BeginInvoke(action);
            else action();
        }
        catch (ObjectDisposedException) { }
    }

    private void SetResult(string text)
    {
        if (_lblResult == null) return;
        _lblResult.Text = text;
    }
}