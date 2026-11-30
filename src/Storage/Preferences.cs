using System.IO;
using System.Text.Json;
namespace PrismShelf;

public sealed class Preferences
{
    public string? Folder { get; set; }
    public string Appearance { get; set; } = Theme.Sakura;
    public double RowHeight { get; set; } = 190;
    public bool CompactCover { get; set; }
    public bool PetalsEnabled { get; set; } = true;
    public HashSet<string> Favorites { get; set; } = new();
    public Dictionary<string, string[]> Tags { get; set; } = new();
    private static string StateFile => Path.Combine(Environment.GetEnvironmentVariable("PRISMSHELF_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PrismShelf"), "library.json");
    public static Preferences Load()
    {
        if (!File.Exists(StateFile)) return new();
        var value = JsonSerializer.Deserialize<Preferences>(File.ReadAllBytes(StateFile)) ?? throw new InvalidDataException("个人设置为空。");
        value.Favorites ??= new(); value.Tags ??= new();
        value.RowHeight = Math.Clamp(value.RowHeight, 110, 310);
        return value;
    }
    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StateFile)!);
        string tmp = StateFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(this));
            File.Move(tmp, StateFile, true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
    public string[] GetTags(string id) => Tags.TryGetValue(id, out var tags) ? tags ?? [] : [];
}
