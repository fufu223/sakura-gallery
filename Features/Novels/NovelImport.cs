using System.IO;

namespace PrismShelf.Features.Novels;

/// <summary>一次导入的结果：写入的 EPUB 路径与抓取到的作品。</summary>
internal sealed record NovelImportResult(string Path, NovelWork Work);

/// <summary>把在线来源抓成 EPUB 并落到指定目录，供现有 EPUB 阅读链路直接打开。</summary>
internal static class NovelImport
{
    /// <summary>抓取作品页并写成一个 EPUB 文件。</summary>
    /// <param name="page">作品页地址。</param>
    /// <param name="folder">EPUB 输出目录；不存在时创建。</param>
    /// <param name="progress">抓取进度，逐章回调。</param>
    /// <param name="token">取消令牌。仅在完整 EPUB 写好后才发布到书架。</param>
    /// <returns>实际写入的路径（重名时自动加序号）与抓取结果。</returns>
    /// <exception cref="IOException">目录不可写或同名文件无法确定。</exception>
    internal static async Task<NovelImportResult> FetchAsync(Uri page, string folder, IProgress<string>? progress, CancellationToken token)
    {
        INovelSource source = NovelSources.Match(page) ?? throw new InvalidDataException("暂不支持这个来源的地址。");
        NovelWork work = await source.FetchAsync(page, progress, token).ConfigureAwait(false);
        Directory.CreateDirectory(folder);
        string path = UniquePath(folder, SafeName(work.Title, source.Id), token);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            EpubWriter.Write(temporary, work, token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path);
            return new(path, work);
        }
        catch
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
            }
            throw;
        }
    }

    private static string UniquePath(string folder, string name, CancellationToken token)
    {
        string path = Path.Combine(folder, name + ".epub");
        for (int index = 2; File.Exists(path); index++)
        {
            token.ThrowIfCancellationRequested();
            path = Path.Combine(folder, $"{name} ({index}).epub");
            if (index > 500)
            {
                throw new IOException("同名作品过多，无法确定输出文件名。");
            }
        }
        return path;
    }

    /// <summary>去掉路径分隔符与保留字符，限制长度，避免书名直接成为非法文件名。</summary>
    private static string SafeName(string title, string sourceId)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new System.Text.StringBuilder(title.Length);
        foreach (char ch in title.Trim())
        {
            builder.Append(Array.IndexOf(invalid, ch) >= 0 || ch is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|' ? '_' : ch);
        }
        string name = builder.ToString().Trim(' ', '.');
        if (name.Length > 80)
        {
            name = name[..80].TrimEnd(' ', '.');
        }
        return name.Length == 0 ? sourceId + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") : name;
    }
}
