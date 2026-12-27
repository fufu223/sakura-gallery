using System.Net.Http;
using System.Windows;

namespace PrismShelf.Features.Anime;

public partial class AnimeShelfView
{
    private static readonly string[] NetworkModes = ["system", "direct", "http", "socks5"];

    private void InitializeAnimeNetwork(AnimePreferences prefs)
    {
        var options = prefs.Network is { IsValid: true } value ? value : new AnimeNetworkOptions();
        AnimeNetwork.Apply(options);
        ProxyMode.SelectedIndex = Array.IndexOf(NetworkModes, options.Mode);
        ProxyHost.Text = options.Host;
        ProxyPort.Text = options.Port.ToString();
        ProxySources.IsChecked = options.ProxySources;
        ProxyMedia.IsChecked = options.ProxyMedia;
    }

    private AnimeNetworkOptions? ReadNetworkOptions()
    {
        string mode = NetworkModes[Math.Max(0, ProxyMode.SelectedIndex)];
        if (mode is "system" or "direct") return new(mode);
        int.TryParse(ProxyPort.Text, out int port);
        var options = new AnimeNetworkOptions(mode, ProxyHost.Text.Trim(), port,
            ProxySources.IsChecked == true, ProxyMedia.IsChecked == true);
        if (options.IsValid) return options;
        NetworkHint.Text = "请输入主机名或 IP 地址和 1–65535 的端口。";
        return null;
    }

    private async void TestNetworkClick(object sender, RoutedEventArgs e)
    {
        if (ReadNetworkOptions() is not { } options) return;
        NetworkTest.IsEnabled = false;
        NetworkHint.Text = "正在连接 Bangumi…";
        try
        {
            long ms = await AnimeNetwork.TestAsync(options);
            NetworkHint.Text = $"目录服务可达 · {ms} ms";
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or UriFormatException)
        {
            NetworkHint.Text = "连接失败，请检查代理或网络设置。";
        }
        finally
        {
            NetworkTest.IsEnabled = true;
        }
    }

    private void SaveNetworkClick(object sender, RoutedEventArgs e)
    {
        if (store is null || ReadNetworkOptions() is not { } options) return;
        var prefs = store.AnimeSettings;
        var previous = prefs.Network;
        prefs.Network = options;
        if (!store.SaveAnimeSettings(prefs))
        {
            prefs.Network = previous;
            NetworkHint.Text = "未能保存，仍使用原网络设置。";
            return;
        }
        AnimeNetwork.Apply(options);
        EmitSourceStatus();
        RenderSourcesDrawer();
        if (previous != options)
        {
            PlayerView.RefreshSourceList();
            bool reloadHome = !IsInPlayer && (homeFailed || calendarFailed || homePending || calendarPending);
            if (reloadHome) _ = ReloadAllAsync();
            // 首页重载只会连带默认目录，不能漏掉单独失败的筛选或翻页请求。
            if (activeRoute == AnimeRoute.Catalog && !IsInPlayer && !searchDebounce.IsEnabled &&
                (!reloadHome || BuildCurrentFilter() != AnimeCatalogFilter.Default))
            {
                if (moreFailed) _ = LoadMoreCatalogAsync();
                else _ = ReloadCatalogAsync();
            }
        }
        NetworkHint.Text = "已保存，新请求将使用此设置。";
    }
}
