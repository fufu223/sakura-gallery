using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PrismShelf.Atelier;

/// <summary>图片附加元数据（AI 生成 Prompt / 采样参数与基础 EXIF 摘要）。</summary>
internal sealed record ImageExtraMeta(
    string? Prompt,
    string? NegativePrompt,
    string? Parameters,
    string? SourceKind,
    string? ExifSummary)
{
    public bool HasContent =>
        !string.IsNullOrWhiteSpace(Prompt) ||
        !string.IsNullOrWhiteSpace(Parameters) ||
        !string.IsNullOrWhiteSpace(ExifSummary);

    public string CopyText
    {
        get
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(Prompt)) sb.AppendLine(Prompt);
            if (!string.IsNullOrWhiteSpace(NegativePrompt))
            {
                sb.AppendLine();
                sb.AppendLine("Negative prompt: " + NegativePrompt);
            }
            if (!string.IsNullOrWhiteSpace(Parameters))
            {
                sb.AppendLine();
                sb.AppendLine(Parameters);
            }
            if (sb.Length == 0 && !string.IsNullOrWhiteSpace(ExifSummary))
            {
                sb.Append(ExifSummary);
            }
            return sb.ToString().Trim();
        }
    }
}

/// <summary>
/// 图片扩展信息读取器：纯 C# 解析 PNG <c>tEXt/zTXt/iTXt</c>（SD WebUI / ComfyUI / NovelAI）与 EXIF 摘要，
/// 并提供延迟加载的 SkiaSharp 格式降级解码（冷启动零加载 <c>libSkiaSharp.dll</c>）。
/// </summary>
internal static class AtelierImageMeta
{
    private const int MaxChunkBytes = 4 * 1024 * 1024;
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>在后台线程安全读取图片的 AI Prompt 或 EXIF 摘要。</summary>
    internal static Task<ImageExtraMeta> ReadExtraAsync(string filePath, CancellationToken token) =>
        Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(filePath)) return new ImageExtraMeta(null, null, null, null, null);
            string ext = Path.GetExtension(filePath);
            if (string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase))
            {
                var png = ReadPngMetadata(filePath, token);
                if (png.HasContent) return png;
            }
            return new ImageExtraMeta(null, null, null, null, ReadExifSummary(filePath));
        }, token);

    /// <summary>WIC 无法读取尺寸时通过 SkiaSharp 延迟读取 WebP/AVIF/HEIC 尺寸。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool TryReadSizeViaSkia(string path, out int width, out int height) =>
        SkiaFallback.TryReadSize(path, out width, out height);

    /// <summary>WIC 无法解码时通过 SkiaSharp 延迟解码并缩放为冻结 <see cref="BitmapSource"/>。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static BitmapSource DecodeViaSkia(string path, int maxEdge) =>
        SkiaFallback.Decode(path, maxEdge);

    private static ImageExtraMeta ReadPngMetadata(string filePath, CancellationToken token)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> header = stackalloc byte[8];
            if (stream.Read(header) != 8 || !header.SequenceEqual(PngSignature))
            {
                return new ImageExtraMeta(null, null, null, null, null);
            }

            Span<byte> chunkHeader = stackalloc byte[8];
            while (stream.Read(chunkHeader) == 8)
            {
                token.ThrowIfCancellationRequested();
                uint len = BinaryPrimitives.ReadUInt32BigEndian(chunkHeader[..4]);
                string type = Encoding.ASCII.GetString(chunkHeader[4..8]);
                if (type == "IEND") break;

                if (type is "tEXt" or "zTXt" or "iTXt" && len > 0 && len <= MaxChunkBytes)
                {
                    byte[] payload = new byte[len];
                    if (ReadExact(stream, payload))
                    {
                        ParsePngTextChunk(type, payload, fields);
                    }
                    stream.Seek(4, SeekOrigin.Current); // CRC
                }
                else
                {
                    long skip = (long)len + 4;
                    if (stream.Position + skip > stream.Length) break;
                    stream.Seek(skip, SeekOrigin.Current);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new ImageExtraMeta(null, null, null, null, null);
        }

        if (fields.TryGetValue("parameters", out string? sdParams) && !string.IsNullOrWhiteSpace(sdParams))
        {
            return SplitSdParameters(sdParams);
        }
        if (fields.TryGetValue("prompt", out string? comfyPrompt) && !string.IsNullOrWhiteSpace(comfyPrompt))
        {
            return new ImageExtraMeta(comfyPrompt.Trim(), null, null, "ComfyUI", null);
        }
        if (fields.TryGetValue("Description", out string? naiDesc) && !string.IsNullOrWhiteSpace(naiDesc))
        {
            fields.TryGetValue("Comment", out string? naiComment);
            return new ImageExtraMeta(naiDesc.Trim(), null, naiComment?.Trim(), "NovelAI", null);
        }
        if (fields.TryGetValue("workflow", out string? workflow) && !string.IsNullOrWhiteSpace(workflow))
        {
            return new ImageExtraMeta(workflow.Trim(), null, null, "ComfyUI Workflow", null);
        }
        return new ImageExtraMeta(null, null, null, null, null);
    }

    private static void ParsePngTextChunk(string type, byte[] data, Dictionary<string, string> target)
    {
        int nul = Array.IndexOf(data, (byte)0);
        if (nul <= 0) return;
        string key = Encoding.Latin1.GetString(data, 0, nul);
        if (key is not ("parameters" or "prompt" or "workflow" or "Description" or "Comment")) return;

        if (type == "tEXt")
        {
            string val = DecodeText(data.AsSpan(nul + 1));
            target[key] = val;
        }
        else if (type == "zTXt" && nul + 2 < data.Length && data[nul + 1] == 0)
        {
            string? val = TryDecompressZlib(data.AsSpan(nul + 2));
            if (val is not null) target[key] = val;
        }
        else if (type == "iTXt" && nul + 3 < data.Length)
        {
            bool compressed = data[nul + 1] == 1;
            int idx = nul + 3; // skip compFlag + compMethod
            int langEnd = Array.IndexOf(data, (byte)0, idx);
            if (langEnd < 0) return;
            int transEnd = Array.IndexOf(data, (byte)0, langEnd + 1);
            if (transEnd < 0 || transEnd + 1 >= data.Length) return;
            var body = data.AsSpan(transEnd + 1);
            string? val = compressed ? TryDecompressZlib(body) : Encoding.UTF8.GetString(body);
            if (val is not null) target[key] = val;
        }
    }

    private static ImageExtraMeta SplitSdParameters(string raw)
    {
        string text = raw.Trim();
        string prompt = text;
        string? negative = null;
        string? paramsLine = null;

        int negIdx = text.IndexOf("Negative prompt:", StringComparison.OrdinalIgnoreCase);
        int stepsIdx = text.IndexOf("\nSteps:", StringComparison.OrdinalIgnoreCase);
        if (stepsIdx < 0 && text.StartsWith("Steps:", StringComparison.OrdinalIgnoreCase)) stepsIdx = 0;

        if (negIdx >= 0)
        {
            prompt = text[..negIdx].Trim();
            int negStart = negIdx + "Negative prompt:".Length;
            if (stepsIdx > negStart)
            {
                negative = text[negStart..stepsIdx].Trim();
                paramsLine = text[stepsIdx..].Trim();
            }
            else
            {
                negative = text[negStart..].Trim();
            }
        }
        else if (stepsIdx >= 0)
        {
            prompt = text[..stepsIdx].Trim();
            paramsLine = text[stepsIdx..].Trim();
        }

        return new ImageExtraMeta(prompt, negative, paramsLine, "Stable Diffusion", null);
    }

    private static string? ReadExifSummary(string filePath)
    {
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder.Frames.Count == 0 || decoder.Frames[0].Metadata is not BitmapMetadata meta) return null;

            var parts = new List<string>(3);
            if (!string.IsNullOrWhiteSpace(meta.CameraModel)) parts.Add($"相机：{meta.CameraModel.Trim()}");
            if (!string.IsNullOrWhiteSpace(meta.DateTaken)) parts.Add($"时间：{meta.DateTaken.Trim()}");
            if (!string.IsNullOrWhiteSpace(meta.ApplicationName)) parts.Add($"软件：{meta.ApplicationName.Trim()}");
            return parts.Count > 0 ? string.Join("\n", parts) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException)
        {
            return null;
        }
    }

    private static string? TryDecompressZlib(ReadOnlySpan<byte> compressed)
    {
        try
        {
            using var input = new MemoryStream(compressed.ToArray());
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            zlib.CopyTo(output);
            return Encoding.UTF8.GetString(output.ToArray());
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null;
        }
    }

    private static string DecodeText(ReadOnlySpan<byte> span)
    {
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(span);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(span);
        }
    }

    private static bool ReadExact(Stream stream, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = stream.Read(buffer, total, buffer.Length - total);
            if (n == 0) return false;
            total += n;
        }
        return true;
    }

    private static class SkiaFallback
    {
        public static bool TryReadSize(string path, out int width, out int height)
        {
            width = 0;
            height = 0;
            try
            {
                using var codec = SkiaSharp.SKCodec.Create(path);
                if (codec is null) return false;
                width = codec.Info.Width;
                height = codec.Info.Height;
                return width > 0 && height > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static BitmapSource Decode(string path, int maxEdge)
        {
            using var original = SkiaSharp.SKBitmap.Decode(path)
                ?? throw new NotSupportedException($"SkiaSharp 无法解码图片：{path}");
            int w = original.Width;
            int h = original.Height;
            SkiaSharp.SKBitmap? resized = null;
            try
            {
                var source = original;
                if (maxEdge > 0 && Math.Max(w, h) > maxEdge)
                {
                    double scale = (double)maxEdge / Math.Max(w, h);
                    int nw = Math.Max(1, (int)Math.Round(w * scale));
                    int nh = Math.Max(1, (int)Math.Round(h * scale));
                    resized = original.Resize(new SkiaSharp.SKImageInfo(nw, nh, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul), SkiaSharp.SKFilterQuality.High);
                    if (resized is not null)
                    {
                        source = resized;
                        w = nw;
                        h = nh;
                    }
                }
                else if (original.ColorType != SkiaSharp.SKColorType.Bgra8888)
                {
                    resized = original.Copy(SkiaSharp.SKColorType.Bgra8888);
                    if (resized is not null) source = resized;
                }

                byte[] pixels = source.Bytes;
                var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, source.RowBytes);
                bmp.Freeze();
                return bmp;
            }
            finally
            {
                resized?.Dispose();
            }
        }
    }
}
