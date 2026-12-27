using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using PrismShelf.Core.Diagnostics;
using PrismShelf.Core.Storage;

namespace PrismShelf;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        AppLogger.Initialize();
        AppLogger.AttachGlobalHandlers(this);
        AppLogger.Info($"映集启动（args={e.Args.Length}）");

        if (Environment.GetEnvironmentVariable("PRISMSHELF_SOFTWARE_RENDER") == "1")
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        base.OnStartup(e);

        string? dir = e.Args.Contains("--empty") ? "" : null;
        double? width = null;
        double? height = null;
        for (int i = 0; i < e.Args.Length; i++)
        {
            if (e.Args[i] == "--dir" && i + 1 < e.Args.Length) dir = e.Args[++i];
            else if (e.Args[i] == "--width" && i + 1 < e.Args.Length && double.TryParse(e.Args[++i], out double w)) width = w;
            else if (e.Args[i] == "--height" && i + 1 < e.Args.Length && double.TryParse(e.Args[++i], out double h)) height = h;
        }

        dir ??= Environment.GetEnvironmentVariable("PRISMSHELF_ATELIER_DIR");
        new Atelier.AtelierWindow(dir, width, height).Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppDatabase.Shared.Dispose();
        AppLogger.Info($"映集退出（exitCode={e.ApplicationExitCode}）");
        AppLogger.CloseAndFlush();
        base.OnExit(e);
    }
}
