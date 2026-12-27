using System.IO;
using System.Text;
using PrismShelf.Core.Storage;

namespace PrismShelf.Features.Audio;

/// <summary>仅交换本地曲目路径，不解析流媒体地址，不向素材目录回写。</summary>
internal static class AudioPlaylistFile
{
    /// <summary>从 UTF-8 清单导入已入库的绝对路径和相对路径；不打开清单引用的文件。</summary>
    internal static List<string> Read(string file, AudioCollection library)
    {
        string root = Path.GetDirectoryName(file)!;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<string>();
        if (new FileInfo(file).Length > 8 * 1024 * 1024) throw new IOException("清单超过 8 MiB。");
        foreach (string raw in File.ReadLines(file, new UTF8Encoding(false, true)))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.Contains("://")) continue;
            string path = Path.GetFullPath(line, root);
            if (library.FindTrack(path) is { } track && paths.Add(path)) items.Add(track.FilePath);
        }
        return items;
    }

    /// <summary>只在隔离数据根的 playlists 子目录新建文件，不接受歌单名作为路径。</summary>
    internal static string Export(AudioPlaylist playlist, params string[] protectedRoots)
    {
        string folder = Path.Combine(AppDatabase.Shared.DataRootDirectory, "playlists");
        foreach (var root in protectedRoots.Where(r => !string.IsNullOrWhiteSpace(r)))
        {
            string relative = Path.GetRelativePath(root, folder);
            if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith("..\\", StringComparison.Ordinal))
            {
                throw new IOException("导出位置与只读素材目录重叠。");
            }
        }
        for (var dir = new DirectoryInfo(folder); dir is not null; dir = dir.Parent)
        {
            if (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("导出目录不可为链接。");
        }
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, $"映集-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.m3u8");
        using var writer = new StreamWriter(new FileStream(file, FileMode.CreateNew, FileAccess.Write), new UTF8Encoding(false));
        writer.WriteLine("#EXTM3U");
        foreach (var path in playlist.Paths) writer.WriteLine(path);
        return file;
    }
}
