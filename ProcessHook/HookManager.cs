using System.Diagnostics;

namespace KillAni.ProcessHook;

public enum HookState
{
    /// <summary>注入进行中（阻塞注入未返回）。</summary>
    Injecting,
    /// <summary>已生效：hook.dll 已注入，IAT 已打补丁。</summary>
    Active,
    /// <summary>注入失败（权限/目标拒绝等），Error 有详情。</summary>
    Failed,
    /// <summary>已卸载或目标已退出，条目待移除。</summary>
    Removed,
}

/// <summary>一条「已屏蔽进程」记录。</summary>
public sealed class HookEntry
{
    public required int Pid { get; init; }
    public required string ProcessName { get; init; }
    public string? Title { get; init; }
    public HookState State { get; internal set; } = HookState.Injecting;
    public string? Error { get; internal set; }
    public DateTime HookedAt { get; init; } = DateTime.Now;
}

/// <summary>
/// 层二高层管理：注入/卸载、目标存活监控、崩溃隔离。
/// 崩溃隔离原则：所有 P/Invoke 都包裹在 try/catch 里；目标进程崩溃/被关闭只影响该条目，
/// 绝不影响主程序。注入或卸载失败时以 State=Failed + Error 呈现，不抛到 UI 线程。
/// 线程安全：本类可被 UI 线程与任务线程并发调用（内部加锁）。
/// </summary>
public sealed class HookManager : IDisposable
{
    private readonly Dictionary<int, HookEntry> _entries = new();
    private readonly object _gate = new();
    private volatile bool _disposed;

    public event Action<HookEntry>? EntryAdded;
    public event Action<HookEntry>? EntryRemoved;

    public bool IsDisposed => _disposed;

    public IReadOnlyList<HookEntry> Entries
    {
        get { lock (_gate) return _entries.Values.OrderBy(e => e.Pid).ToList(); }
    }

    public HookEntry? GetEntry(int pid)
    {
        lock (_gate) return _entries.TryGetValue(pid, out var e) ? e : null;
    }

    public bool Contains(int pid)
    {
        lock (_gate) return _entries.ContainsKey(pid);
    }

    /// <summary>注入 hook.dll 到目标进程。阻塞最多 15 秒；结果通过条目状态 + 事件反映。</summary>
    public void Attach(int pid, string processName, string? title)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(HookManager));

        lock (_gate)
        {
            if (_entries.ContainsKey(pid))
                throw new InvalidOperationException($"PID {pid} 已在屏蔽列表中");
            _entries.Add(pid, new HookEntry { Pid = pid, ProcessName = processName, Title = title });
        }
        var entry = _entries[pid];
        EntryAdded?.Invoke(entry);

        try
        {
            var dll = AnimateWindowHook.ResolveHookDllPath();
            AnimateWindowHook.Inject(pid, dll);
            lock (_gate) { entry.State = HookState.Active; entry.Error = null; }
        }
        catch (Exception ex)
        {
            lock (_gate) { entry.State = HookState.Failed; entry.Error = ex.Message; }
        }
    }

    /// <summary>卸载目标进程中的 hook。失败时把条目标为 Failed（保留，供查看错误）。</summary>
    public void Detach(int pid)
    {
        if (_disposed) return;

        HookEntry? entry;
        lock (_gate)
        {
            if (!_entries.TryGetValue(pid, out entry)) return;
        }

        try
        {
            AnimateWindowHook.Unload(pid);
            RemoveEntry(pid);
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                entry.State = HookState.Failed;
                entry.Error = $"卸载失败：{ex.Message}";
            }
        }
    }

    /// <summary>移出已失效条目（目标进程退出）或全部条目；不触碰远程进程。</summary>
    public void RemoveEntry(int pid)
    {
        HookEntry? entry;
        lock (_gate)
        {
            if (!_entries.Remove(pid, out entry)) return;
            if (entry.State != HookState.Removed) entry.State = HookState.Removed;
        }
        EntryRemoved?.Invoke(entry);
    }

    /// <summary>
    /// 清理目标进程已退出的条目（崩溃隔离的一环）。
    /// 注意：hook.dll 注入的目标进程退出后，其内存随进程消失，无需也无法远程卸载。
    /// </summary>
    public void PruneExited()
    {
        List<HookEntry> gone = new();
        lock (_gate)
        {
            foreach (var (pid, e) in _entries)
            {
                if (e.State == HookState.Removed) { gone.Add(e); continue; }
                try
                {
                    using var p = Process.GetProcessById(pid);
                    if (p.HasExited) gone.Add(e);
                }
                catch (ArgumentException) { gone.Add(e); } // 进程不存在
                catch (InvalidOperationException) { }       // 状态读取失败，稍后再试
            }
            foreach (var e in gone) _entries.Remove(e.Pid);
        }
        foreach (var e in gone) EntryRemoved?.Invoke(e);
    }

    /// <summary>逐个卸载全部条目（尽力而为，不抛异常）。用于程序退出前清理。</summary>
    public void DetachAll()
    {
        var pids = Entries.Select(e => e.Pid).ToList();
        foreach (var pid in pids)
        {
            try { AnimateWindowHook.Unload(pid); }
            catch { /* 目标可能已退出/拒绝，忽略 */ }
            RemoveEntry(pid);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { DetachAll(); }
        catch { /* 退出清理尽力而为 */ }
    }
}