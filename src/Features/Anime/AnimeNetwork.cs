using System.Net;
using System.Net.Http;

namespace PrismShelf.Features.Anime;

/// <summary>番剧馆独立的出站网络偏好；未纳入显式代理的流量沿用系统设置。</summary>
internal sealed record AnimeNetworkOptions(string Mode = "system", string Host = "127.0.0.1", int Port = 7890,
    bool ProxySources = false, bool ProxyMedia = false)
{
    internal bool IsValid => Mode is "system" or "direct" ||
        (Mode is "http" or "socks5" && Port is > 0 and <= 65535 &&
         Uri.CheckHostName(Host) is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6);
}

/// <summary>在一次配置切换中替换整组连接池，保留媒体代理逐跳校验的重定向边界。</summary>
internal static class AnimeNetwork
{
    private const string BrowserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36";
    private static volatile Clients current = new(new(), 0);

    internal static HttpClient Catalog => current.Catalog;
    internal static HttpClient Rules => current.Rules;
    internal static HttpClient Sources => current.Sources;
    internal static HttpClient Media => current.Media;
    internal static int Version => current.Version;
    internal static bool ForceMediaProxy => current.Options.Mode == "direct" || current.Options.ProxyMedia;

    /// <summary>在界面线程应用已校验的偏好；不改变系统或其他馆的默认代理。</summary>
    internal static void Apply(AnimeNetworkOptions options)
    {
        if (!options.IsValid || options == current.Options) return;
        var previous = current;
        current = new Clients(options, previous.Version + 1);
        _ = RetireAsync(previous);
    }

    private static async Task RetireAsync(Clients previous)
    {
        // 给已取得客户端的请求留出最长响应头预算，避免设置刚保存就中断当前请求。
        await Task.Delay(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        previous.Catalog.Dispose();
        previous.Rules.Dispose();
        previous.Sources.Dispose();
        previous.Media.Dispose();
    }

    /// <summary>使用临时连接池测试未保存的目录代理，返回响应头耗时（毫秒）。</summary>
    internal static async Task<long> TestAsync(AnimeNetworkOptions options)
    {
        using var http = Create(options, 8, catalog: true);
        string? customApi = Environment.GetEnvironmentVariable("PRISMSHELF_ANIME_API_BASE");
        string api = string.IsNullOrWhiteSpace(customApi) ? "https://api.bgm.tv" : customApi.TrimEnd('/');
        var timer = System.Diagnostics.Stopwatch.StartNew();
        using var response = await http.GetAsync(api + "/calendar", HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return timer.ElapsedMilliseconds;
    }

    private static HttpClient Create(AnimeNetworkOptions options, int seconds, bool catalog = false, bool media = false)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(media ? 4 : 3),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AllowAutoRedirect = !media,
            UseProxy = options.Mode != "direct",
        };
        if (options.Mode is "http" or "socks5")
        {
            handler.Proxy = new WebProxy(new UriBuilder(options.Mode, options.Host, options.Port).Uri);
        }
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(seconds) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(catalog ? "SakuraGallery/5.0 (https://github.com/sakura-gallery)" : BrowserAgent);
        return client;
    }

    private sealed class Clients(AnimeNetworkOptions options, int version)
    {
        internal AnimeNetworkOptions Options { get; } = options;
        internal int Version { get; } = version;
        internal HttpClient Catalog { get; } = Create(options, 8, catalog: true);
        internal HttpClient Rules { get; } = Create(options, 10);
        internal HttpClient Sources { get; } = Create(options.ProxySources || options.Mode == "direct" ? options : new(), 10);
        internal HttpClient Media { get; } = Create(options.ProxyMedia || options.Mode == "direct" ? options : new(), 20, media: true);
    }
}
