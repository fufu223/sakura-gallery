using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace PrismShelf.Features.Anime;

/// <summary>首个可用快照；只有过期命中才附带一次独立的后台更新。</summary>
internal sealed record AnimeJsonResult<T>(T Value, Task<T>? Refresh = null);

/// <summary>按文件和网络配置合并目录读取。共享请求自带截止时间，不由首个等待者控制。</summary>
internal static class AnimeJsonCache
{
    private const int MaxResponseBytes = 8 * 1024 * 1024;
    private static readonly object commitLock = new();

    private static class Pending<T>
    {
        internal static readonly Dictionary<(string Path, HttpClient Client), Task<AnimeJsonResult<T>>> Reads = [];
    }

    /// <summary>在工作线程读取并校验旧数据，过期时先返回快照，未命中时等待下载。</summary>
    /// <remarks>取消只中止本次等待。网络、超时或数据格式错误统一报告为请求失败，不写入缓存。</remarks>
    internal static Task<AnimeJsonResult<T>> ReadAsync<T>(string path, TimeSpan ttl, Func<string, T> parse,
        Func<HttpClient, CancellationToken, Task<string>> fetch, CancellationToken token, TimeSpan? timeout = null)
    {
        token.ThrowIfCancellationRequested();
        var http = AnimeNetwork.Catalog;
        var key = (Path: Path.GetFullPath(path), Client: http);
        var reads = Pending<T>.Reads;
        lock (reads)
        {
            if (!reads.TryGetValue(key, out var read))
            {
                read = Task.Run(() => ReadCoreAsync(key.Path, ttl, parse, fetch, http, timeout ?? http.Timeout));
                reads.Add(key, read);
                _ = ReleaseAsync(key, read);
            }
            return read.WaitAsync(token);
        }
    }

    private static async Task ReleaseAsync<T>((string, HttpClient) key, Task<AnimeJsonResult<T>> read)
    {
        try
        {
            var result = await read.ConfigureAwait(false);
            if (result.Refresh is not null) await result.Refresh.ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            // 即使所有页面都已离开，也要观察后台失败；仍在等待的调用者可从原任务取得异常。
        }
        finally
        {
            var reads = Pending<T>.Reads;
            lock (reads)
            {
                reads.Remove(key);
            }
        }
    }

    private static async Task<AnimeJsonResult<T>> ReadCoreAsync<T>(string path, TimeSpan ttl, Func<string, T> parse,
        Func<HttpClient, CancellationToken, Task<string>> fetch, HttpClient http, TimeSpan timeout)
    {
        try
        {
            var file = new FileInfo(path);
            if (file.Exists && file.Length is > 0 and <= MaxResponseBytes)
            {
                var value = parse(File.ReadAllText(path));
                bool fresh = DateTime.UtcNow - file.LastWriteTimeUtc < ttl;
                return new(value, fresh ? null : Task.Run(RefreshAsync));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
        {
            // 兼容历史非原子写入留下的残片，按未命中处理。
        }
        return new(await RefreshAsync().ConfigureAwait(false));

        async Task<T> RefreshAsync()
        {
            try
            {
                // 同一页的所有尝试、地区别名回退和正文读取共用一次截止时间。
                using var budget = new CancellationTokenSource(timeout);
                string json = await fetch(http, budget.Token).ConfigureAwait(false);
                var value = parse(json);
                Save(path, json, http);
                return value;
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or JsonException or InvalidOperationException or FormatException)
            {
                throw new HttpRequestException("番剧目录请求超时或响应无效。", ex);
            }
        }
    }

    private static void Save(string path, string json, HttpClient http)
    {
        string temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temp, json);
            // 同目录替换；用户切换代理后，旧连接池的晚到响应不得覆盖新缓存。
            lock (commitLock)
            {
                if (ReferenceEquals(http, AnimeNetwork.Catalog)) File.Move(temp, path, overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 缓存不可写不影响展示已校验的网络结果。
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 残留临时文件由目录清理任务回收。
            }
        }
    }

    /// <summary>发送只读目录请求；对瞬时连接错误和服务端故障在剩余预算内重试一次。</summary>
    /// <remarks>首轮单独超时时抛出超时异常供调用方缩小分页；限流等待和重试仅受外层总预算约束。</remarks>
    internal static async Task<string> FetchAsync(HttpClient http, string url, string? payload, CancellationToken token,
        bool retryTransient = true, TimeSpan? firstTimeout = null)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var round = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (attempt == 0 && firstTimeout.HasValue) round.CancelAfter(firstTimeout.Value);
            TimeSpan delay = TimeSpan.FromMilliseconds(350);
            bool mayRetry = retryTransient && attempt == 0;
            try
            {
                using var request = new HttpRequestMessage(payload is null ? HttpMethod.Get : HttpMethod.Post, url);
                if (payload is not null) request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, round.Token).ConfigureAwait(false);
                if (attempt == 0 && (int)response.StatusCode is 429 or 503)
                {
                    var retry = response.Headers.RetryAfter;
                    var wait = retry?.Delta ?? retry?.Date - DateTimeOffset.UtcNow ?? TimeSpan.FromSeconds(1);
                    // 较长的服务端冷却交还界面，不自动提前重发。
                    if (wait > TimeSpan.FromSeconds(5)) mayRetry = false;
                    if (wait > delay) delay = wait;
                }
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength > MaxResponseBytes) throw new JsonException("目录响应过大。");
                using var stream = await response.Content.ReadAsStreamAsync(round.Token).ConfigureAwait(false);
                using var buffer = new MemoryStream();
                byte[] block = new byte[16384];
                int read;
                while ((read = await stream.ReadAsync(block, round.Token).ConfigureAwait(false)) > 0)
                {
                    if (buffer.Length + read > MaxResponseBytes) throw new JsonException("目录响应过大。");
                    buffer.Write(block, 0, read);
                }
                return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length).TrimStart('\uFEFF');
            }
            catch (OperationCanceledException ex) when (round.IsCancellationRequested && !token.IsCancellationRequested)
            {
                throw new TimeoutException("目录首轮查询超时。", ex);
            }
            catch (Exception ex) when (mayRetry && !token.IsCancellationRequested &&
                (ex is IOException or OperationCanceledException ||
                 ex is HttpRequestException httpError && (httpError.StatusCode is null || (int)httpError.StatusCode is 408 or 429 or >= 500)))
            {
                await Task.Delay(delay, token).ConfigureAwait(false);
            }
        }
    }
}
