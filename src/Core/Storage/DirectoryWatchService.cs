using System.IO;
using PrismShelf.Core.Diagnostics;

namespace PrismShelf.Core.Storage;

/// <summary>
/// 轻量只读目录监听服务，内置可配置防抖（默认 500ms）。
/// 监听新增、删除、重命名与修改事件，缓冲区溢出时触发一次防抖刷新。
/// </summary>
internal sealed class DirectoryWatchService : IDisposable
{
    private readonly object gate = new();
    private FileSystemWatcher? watcher;
    private Timer? debounceTimer;
    private IReadOnlySet<string>? allowedExtensions;
    private Action? callback;
    private string currentDirectory = "";
    private int debounceMs = 500;
    private bool disposed;

    /// <summary>开始或切换监听指定目录；目录不存在或无权限时静默跳过。</summary>
    public void Watch(
        string? directory,
        bool includeSubdirectories,
        IReadOnlySet<string>? extensions,
        Action onChanged,
        int debounceMilliseconds = 500)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            string normalized = string.IsNullOrWhiteSpace(directory) ? "" : Path.GetFullPath(directory);
            if (normalized.Length > 0 &&
                string.Equals(currentDirectory, normalized, StringComparison.OrdinalIgnoreCase) &&
                watcher is not null)
            {
                callback = onChanged;
                allowedExtensions = extensions;
                debounceMs = Math.Max(100, debounceMilliseconds);
                return;
            }

            StopLocked();
            if (normalized.Length == 0 || !Directory.Exists(normalized))
            {
                return;
            }

            try
            {
                var next = new FileSystemWatcher(normalized)
                {
                    IncludeSubdirectories = includeSubdirectories,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    InternalBufferSize = 32768,
                };
                next.Created += OnFileEvent;
                next.Deleted += OnFileEvent;
                next.Changed += OnFileEvent;
                next.Renamed += OnRenamedEvent;
                next.Error += OnErrorEvent;

                allowedExtensions = extensions;
                callback = onChanged;
                debounceMs = Math.Max(100, debounceMilliseconds);
                debounceTimer = new Timer(OnDebounceElapsed, null, Timeout.Infinite, Timeout.Infinite);
                watcher = next;
                currentDirectory = normalized;
                next.EnableRaisingEvents = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                AppLogger.Warn($"无法监听目录变化：{normalized}", ex);
                StopLocked();
            }
        }
    }

    /// <summary>停止监听并释放底层句柄。</summary>
    public void Stop()
    {
        lock (gate)
        {
            StopLocked();
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            StopLocked();
        }
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        if (ShouldTrigger(e.FullPath))
        {
            Schedule();
        }
    }

    private void OnRenamedEvent(object sender, RenamedEventArgs e)
    {
        if (ShouldTrigger(e.OldFullPath) || ShouldTrigger(e.FullPath))
        {
            Schedule();
        }
    }

    private void OnErrorEvent(object sender, ErrorEventArgs e)
    {
        // 缓冲区溢出等瞬时错误直接触发一次全量防抖同步。
        Schedule();
    }

    private bool ShouldTrigger(string fullPath)
    {
        IReadOnlySet<string>? exts;
        lock (gate)
        {
            exts = allowedExtensions;
        }
        if (exts is null || exts.Count == 0) return true;
        string ext = Path.GetExtension(fullPath);
        // 目录新建/删除/重命名无文件扩展名，也需要触发同步。
        return ext.Length == 0 || exts.Contains(ext);
    }

    private void Schedule()
    {
        lock (gate)
        {
            if (disposed || debounceTimer is null) return;
            debounceTimer.Change(debounceMs, Timeout.Infinite);
        }
    }

    private void OnDebounceElapsed(object? state)
    {
        Action? action;
        lock (gate)
        {
            if (disposed) return;
            action = callback;
        }
        try
        {
            action?.Invoke();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLogger.Warn("目录变更回调执行失败", ex);
        }
    }

    private void StopLocked()
    {
        if (watcher is not null)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Created -= OnFileEvent;
            watcher.Deleted -= OnFileEvent;
            watcher.Changed -= OnFileEvent;
            watcher.Renamed -= OnRenamedEvent;
            watcher.Error -= OnErrorEvent;
            watcher.Dispose();
            watcher = null;
        }
        debounceTimer?.Dispose();
        debounceTimer = null;
        callback = null;
        allowedExtensions = null;
        currentDirectory = "";
    }
}
