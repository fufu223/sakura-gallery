using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace PrismShelf;

public partial class EditionCover : UserControl
{
    private sealed record Tile(Photo Photo, Button Button, Image Image, TextBlock Error);

    private readonly List<Tile> tiles = [];
    private CancellationTokenSource? loading;
    private bool retryMissing;

    public event Action<Photo>? OpenPhoto;

    public EditionCover()
    {
        InitializeComponent();
        Loaded += (_, _) => LoadThumbnails();
        Unloaded += (_, _) => StopLoading();
    }

    public void SetContext(string title)
    {
        Heading.Text = string.IsNullOrWhiteSpace(title) ? "最近入藏" : title.Trim();
        Heading.ToolTip = Heading.Text;
    }

    public void SetPhotos(IReadOnlyList<Photo> photos)
    {
        ArgumentNullException.ThrowIfNull(photos);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var next = new List<Photo>(12);
        foreach (var photo in photos.OrderByDescending(p => p.Added))
        {
            if (string.IsNullOrWhiteSpace(photo.FilePath) || paths.Contains(photo.FilePath) || ids.Contains(photo.Id)) continue;
            paths.Add(photo.FilePath);
            ids.Add(photo.Id);
            next.Add(photo);
            if (next.Count == 12) break;
        }
        if (tiles.Select(t => t.Photo).SequenceEqual(next))
        {
            if (retryMissing && IsLoaded) LoadThumbnails();
            return;
        }

        StopLoading();
        retryMissing = false;
        tiles.Clear();
        Artworks.Children.Clear();
        for (int i = 0; i < next.Count; i++)
        {
            var photo = next[i];
            var tile = MakeTile(photo);
            tiles.Add(tile);
            tile.Button.Width = 148;
            tile.Button.Margin = new Thickness(0,0,12,0);
            Artworks.Children.Add(tile.Button);
        }
        if (IsLoaded) LoadThumbnails();
    }

    public bool FocusPhoto(string id)
    {
        if (!IsVisible) return false;
        return tiles.FirstOrDefault(t => t.Photo.Id == id)?.Button.Focus() == true;
    }

    private void ClipArtwork(object sender, SizeChangedEventArgs e)
    {
        ((UIElement)sender).Clip = new RectangleGeometry(new Rect(e.NewSize), 12, 12);
    }

    private Tile MakeTile(Photo photo)
    {
        string name = string.IsNullOrWhiteSpace(photo.Title) ? Path.GetFileNameWithoutExtension(photo.FilePath) : photo.Title;
        name = name.Replace('\r', ' ').Replace('\n', ' ');
        var button = new Button { Style = (Style)FindResource("ArtworkButton"), Tag = name, ToolTip = $"{name}\n{photo.Pixels}" };
        AutomationProperties.SetName(button, $"打开作品 {name}");
        AutomationProperties.SetAutomationId(button, "Featured." + photo.Id);
        AutomationProperties.SetHelpText(button, photo.Pixels);
        button.Click += (_, _) => OpenPhoto?.Invoke(photo);

        var image = new Image { Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var error = new TextBlock
        {
            Text = "预览不可用", FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed
        };
        error.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var content = new Grid { ClipToBounds = true, IsHitTestVisible = false };
        content.Children.Add(image);
        content.Children.Add(error);
        button.Content = content;
        return new(photo, button, image, error);
    }

    private void StopLoading()
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
    }

    private void LoadThumbnails()
    {
        StopLoading();
        if (tiles.Count == 0) return;
        loading = new CancellationTokenSource();
        retryMissing = false;
        for (int i = 0; i < tiles.Count; i++)
            if (tiles[i].Image.Source == null) _ = ReadThumbnail(tiles[i], i == 0 ? 900 : 600, loading.Token);
    }

    private async Task ReadThumbnail(Tile tile, int edge, CancellationToken token)
    {
        try
        {
            var bitmap = await Pictures.Read(tile.Photo, edge, true, token);
            if (token.IsCancellationRequested) return;
            tile.Image.Source = bitmap;
            tile.Error.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (token.IsCancellationRequested) return;
            tile.Error.Visibility = Visibility.Visible;
            retryMissing = true;
        }
    }
}
