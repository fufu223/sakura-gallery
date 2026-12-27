using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Serilog;
using Serilog.Events;

namespace PrismShelf.Core.Diagnostics;

/// <summary>
/// 应用级结构化滚动文件日志与全局未捕获异常防护。
/// 日志默认写入 <c>%LOCALAPPDATA%\PrismShelf\logs\app-*.log</c>（受 <c>PRISMSHELF_DATA</c> 隔离），
/// 按日滚动保留 14 天，单文件上限 10 MB。
/// </summary>
public static class AppLogger
{
    private const long MaxLogFileBytes = 10 * 1024 * 1024;
    private const int RetainedLogDays = 14;

    private static readonly object InitLock = new();
    private static int initialized;
    private static int handlersAttached;
    private static int handlingCrash;
    private static string logDirectory = ResolveLogDirectory();

    /// <summary>获取当前生效的日志目录路径。</summary>
    public static string LogDirectory => logDirectory;

    /// <summary>幂等初始化滚动文件日志器；初始化失败时不会阻断应用启动。</summary>
    public static void Initialize()
    {
        if (Volatile.Read(ref initialized) == 1)
        {
            return;
        }

        lock (InitLock)
        {
            if (initialized == 1)
            {
                return;
            }

            try
            {
                logDirectory = ResolveLogDirectory();
                Directory.CreateDirectory(logDirectory);
                string template = Path.Combine(logDirectory, "app-.log");
                Log.Logger = new LoggerConfiguration()
                    .MinimumLevel.Information()
                    .Enrich.FromLogContext()
                    .WriteTo.File(
                        path: template,
                        rollingInterval: RollingInterval.Day,
                        retainedFileCountLimit: RetainedLogDays,
                        fileSizeLimitBytes: MaxLogFileBytes,
                        rollOnFileSizeLimit: true,
                        shared: true,
                        flushToDiskInterval: TimeSpan.FromSeconds(2),
                        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
                    .CreateLogger();
                Volatile.Write(ref initialized, 1);
            }
            catch
            {
                // 日志系统异常不得阻止客户端进入主界面。
            }
        }
    }

    /// <summary>为 WPF 调度器、AppDomain 与未观察后台任务挂载统一异常捕获。</summary>
    public static void AttachGlobalHandlers(Application app)
    {
        if (Interlocked.Exchange(ref handlersAttached, 1) == 1)
        {
            return;
        }

        app.DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    /// <summary>记录一般信息日志。</summary>
    public static void Info(string message)
    {
        if (Volatile.Read(ref initialized) == 1)
        {
            Log.Information("{Message}", message);
        }
    }

    /// <summary>记录警告日志。</summary>
    public static void Warn(string message, Exception? exception = null)
    {
        if (Volatile.Read(ref initialized) != 1)
        {
            return;
        }

        if (exception is null)
        {
            Log.Warning("{Message}", message);
        }
        else
        {
            Log.Warning(exception, "{Message}", message);
        }
    }

    /// <summary>记录错误日志。</summary>
    public static void Error(string message, Exception? exception = null)
    {
        if (Volatile.Read(ref initialized) != 1)
        {
            return;
        }

        if (exception is null)
        {
            Log.Error("{Message}", message);
        }
        else
        {
            Log.Error(exception, "{Message}", message);
        }
    }

    /// <summary>记录致命错误日志。</summary>
    public static void Fatal(string message, Exception? exception = null)
    {
        if (Volatile.Read(ref initialized) != 1)
        {
            return;
        }

        if (exception is null)
        {
            Log.Fatal("{Message}", message);
        }
        else
        {
            Log.Fatal(exception, "{Message}", message);
        }
    }

    /// <summary>刷新并关闭底层日志文件句柄。</summary>
    public static void CloseAndFlush()
    {
        if (Interlocked.Exchange(ref initialized, 0) == 1)
        {
            try
            {
                Log.CloseAndFlush();
            }
            catch
            {
                // 退出阶段忽略日志句柄关闭异常。
            }
        }
    }

    private static string ResolveLogDirectory()
    {
        string? isolated = Environment.GetEnvironmentVariable("PRISMSHELF_DATA");
        string root = !string.IsNullOrWhiteSpace(isolated)
            ? isolated
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PrismShelf");
        return Path.Combine(root, "logs");
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Fatal("未捕获的界面线程异常", e.Exception);

        // 自动化隔离环境直接落盘并退出，避免弹窗阻塞无人值守回归脚本。
        bool isAutomated = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PRISMSHELF_DATA"));
        if (isAutomated)
        {
            CloseAndFlush();
            e.Handled = false;
            return;
        }

        // 重入防护：若弹框或恢复阶段再次异常，直接退出避免死循环。
        if (Interlocked.Exchange(ref handlingCrash, 1) == 1)
        {
            CloseAndFlush();
            return;
        }

        try
        {
            string summary = $"映集遇到了未预期的错误，详细信息已写入日志：\n{logDirectory}\n\n" +
                             $"错误摘要：{e.Exception.Message}\n\n" +
                             "点击「是」打开日志目录并退出；\n" +
                             "点击「否」立即尝试继续运行；\n" +
                             "点击「取消」直接退出应用。";

            MessageBoxResult choice = MessageBox.Show(
                summary,
                "映集 · 异常恢复",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Error);

            if (choice == MessageBoxResult.No)
            {
                e.Handled = true;
                return;
            }

            if (choice == MessageBoxResult.Yes)
            {
                TryOpenLogDirectory();
            }

            e.Handled = true;
            CloseAndFlush();
            Application.Current?.Shutdown(1);
        }
        finally
        {
            Interlocked.Exchange(ref handlingCrash, 0);
        }
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        Exception? exception = e.ExceptionObject as Exception;
        string note = e.IsTerminating ? "未捕获的应用程序域致命异常（进程即将终止）" : "未捕获的应用程序域异常";
        Fatal(note, exception ?? new Exception(e.ExceptionObject?.ToString() ?? "未知异常对象"));
        if (e.IsTerminating)
        {
            CloseAndFlush();
        }
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Error("未观察的后台任务异常", e.Exception);
        e.SetObserved();
    }

    private static void TryOpenLogDirectory()
    {
        try
        {
            Directory.CreateDirectory(logDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = logDirectory,
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Warn("无法自动打开日志目录", ex);
        }
    }
}
