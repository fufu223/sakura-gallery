using System.IO;
using System.Text.RegularExpressions;

namespace PrismShelf.Features.Home;

internal sealed record ShelfEpisode(string Title, string? File, TimeSpan Progress, int Shot = -1)
{
    public string Caption => Shot >= 0 ? $"分镜 {Shot + 1} · {Title}" : Title;
    public string Position => Shot >= 0 ? $"{ShelfTime.Clock(TimeSpan.FromSeconds(Shot * 6))} – {ShelfTime.Clock(TimeSpan.FromSeconds((Shot + 1) * 6))}"
        : Progress > TimeSpan.Zero ? $"断点 · {ShelfTime.Clock(Progress)}" : "从片头开始";
}

internal sealed record ShelfShow(string Title, IReadOnlyList<ShelfEpisode> Episodes, int Current, bool IsSample)
{
    public ShelfEpisode Featured => Episodes[Current];
    public bool Following => Episodes.Any(episode => episode.Progress > TimeSpan.Zero);
    public string Caption => IsSample ? Following ? $"原创样片 · {ShelfTime.Clock(Featured.Progress)} / 00:18" : "原创样片 · 三镜 / 18 秒"
        : Featured.Progress > TimeSpan.Zero ? $"{Featured.Title} · {ShelfTime.Clock(Featured.Progress)}" : $"本地视频 · {Episodes.Count} 集";
}

internal static class AnimeShelfCatalog
{
    private static readonly Regex episodic = new(@"(?:S[0-9]{1,2}\s*E|EP\.?\s*|(?<![A-Za-z])E\s*|第\s*)(?<number>[0-9]{1,4})(?:\s*[话話集])?|(?<![\p{L}\d])(?<number>[0-9]{1,3})\s*(?:[话話集]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>从宿主已索引的路径和逐集断点生成海报架。按实际子目录归组，根目录散片仅合并同名前缀的分集。</summary>
    internal static IReadOnlyList<ShelfShow> Create(IReadOnlyList<string> videos, Func<string?, TimeSpan> getProgress, string? root, string? lastVideo)
    {
        List<ShelfShow> result = [];
        string? rootPath = root == null ? null : Path.TrimEndingDirectorySeparator(root);
        var files = videos.Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(file =>
            {
                string title = Path.GetFileNameWithoutExtension(file);
                string directory = Path.GetDirectoryName(file) ?? "";
                Match match = episodic.Match(title);
                string prefix = match.Success ? title[..match.Index].Trim(' ', '_', '.', '-', '[', '【', '(') : title;
                bool inRoot = string.Equals(directory, rootPath, StringComparison.OrdinalIgnoreCase);
                string groupTitle = inRoot && prefix.Length > 0 ? prefix : Path.GetFileName(directory);
                return new { File = file, Title = title, Directory = directory, Group = groupTitle, Number = match.Success ? int.Parse(match.Groups["number"].Value) : int.MaxValue };
            });
        foreach (var directory in files.GroupBy(entry => entry.Directory, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var group in directory.GroupBy(entry => entry.Group, StringComparer.OrdinalIgnoreCase))
            {
                var episodes = group.OrderBy(entry => entry.Number).ThenBy(entry => entry.Title, StringComparer.CurrentCultureIgnoreCase)
                    .Select(entry => new ShelfEpisode(entry.Title, entry.File, ShelfTime.Normalize(getProgress(entry.File), false))).ToList();
                int resume = episodes.FindIndex(episode => string.Equals(episode.File, lastVideo, StringComparison.OrdinalIgnoreCase));
                if (resume < 0)
                {
                    resume = episodes.FindIndex(episode => episode.Progress > TimeSpan.Zero);
                }
                string title = episodes.Count == 1 || string.IsNullOrEmpty(group.Key) ? episodes[0].Title : group.Key;
                result.Add(new ShelfShow(title, episodes, Math.Max(0, resume), false));
            }
        }
        TimeSpan progress = ShelfTime.Normalize(getProgress(null), true);
        int shot = ShelfTime.Shot(progress);
        string[] shotNames = ["坡城雨后", "屋檐下", "雨声尽头"];
        var sample = shotNames.Select((name, i) => new ShelfEpisode(name, null, i == shot ? progress : TimeSpan.Zero, i)).ToArray();
        result.Add(new ShelfShow("雨停之前", sample, shot, true));
        return result;
    }
}
