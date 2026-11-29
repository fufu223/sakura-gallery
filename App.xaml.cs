using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace PrismShelf;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        if (Environment.GetEnvironmentVariable("PRISMSHELF_SOFTWARE_RENDER") == "1")
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        base.OnStartup(e);
        // 显式入口优先于兼容环境变量开关；未指定时进入当前 Atelier 版本。
        bool atelier = e.Args.Contains("--atelier");
        bool studio = e.Args.Contains("--studio");
        bool classic = e.Args.Contains("--classic");
        if (!atelier && studio)
        {
            new Shell.StudioWindow().Show();
            return;
        }
        if (!atelier && (classic || (Environment.GetEnvironmentVariable("PRISMSHELF_ATELIER") != "1" &&
            Environment.GetEnvironmentVariable("PRISMSHELF_CLASSIC") == "1")))
        {
            new MainWindow().Show();
            return;
        }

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
}
