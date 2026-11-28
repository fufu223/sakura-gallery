using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace PrismShelf;

public partial class CollectionPages : UserControl
{
    public event Action<string>? TagChosen, ChangeTheme;
    public event Action? ChangeSource;
    public event Action<Photo>? OpenPhoto;
    public event Action<double>? ChangeDensity;
    public event Action<bool>? ChangeFeatured;

    public sealed record Plate(string Title, string Caption, Photo Photo, string? Label, ImageSource? Image)
    {
        public string AccessibleName => Title;
        public string AutomationId => Label == null ? "SourcePlate." + Photo.Id : "TagPlate." + Label;
        public string Hint => Title;
    }

    private Plate[] albums = [];
    private Photo? first;
    private int page;
    private bool setting;
    private CancellationTokenSource? thumbnails;

    public CollectionPages()
    {
        InitializeComponent();
        SizeChanged += (_, _) => ResizeAlbums();
        Unloaded += (_, _) => thumbnails?.Cancel();
    }

    private void ResizeAlbums()
    {
        int count = Math.Clamp((int)((ActualWidth - 40) / 270), 2, 5);
        TagAlbums.Tag = SourcePreviews.Tag = count;
    }

    private void Switch(FrameworkElement active)
    {
        thumbnails?.Cancel();
        foreach (var element in new[] { TagsPage, SourcesPage, SettingsPage })
            element.Visibility = element == active ? Visibility.Visible : Visibility.Collapsed;
        PageScroll.ScrollToTop();
        ResizeAlbums();
    }

    public void ShowTags(IReadOnlyList<Photo> photos, Preferences prefs)
    {
        Switch(TagsPage);
        first = photos.MaxBy(p => p.Added);
        page = 0;
        albums = photos.OrderByDescending(p => p.Added)
            .SelectMany(p => prefs.GetTags(p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Select(t => (Tag: t, Photo: p)))
            .GroupBy(x => x.Tag, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .Select(g => new Plate(g.Key, $"{g.Count()} 幅作品", g.First().Photo, g.Key, null)).ToArray();

        TagSummary.Text = $"共 {albums.Length} 个标签";
        TagEmpty.Visibility = albums.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        TagEmptyHint.Text = "在作品鉴赏面板中添加标签，即可在此以画册封面形式分类浏览。";
        TagFirstWork.IsEnabled = first != null;
        ShowAlbumPage();
    }

    private void ShowAlbumPage()
    {
        int total = Math.Max(1, (albums.Length + 17) / 18);
        page = Math.Clamp(page, 0, total - 1);
        TagPager.Visibility = total > 1 ? Visibility.Visible : Visibility.Collapsed;
        PreviousTags.IsEnabled = page > 0;
        NextTags.IsEnabled = page + 1 < total;
        TagPageNumber.Text = $"{page + 1} / {total}";
        Load(TagAlbums, albums.Skip(page * 18).Take(18).ToArray());
    }

    private async void Load(ItemsControl control, Plate[] plates)
    {
        thumbnails?.Cancel();
        var cts = thumbnails = new();
        var items = new System.Collections.ObjectModel.ObservableCollection<Plate>(plates);
        control.ItemsSource = items;
        try
        {
            await Task.WhenAll(plates.Select(async (plate, index) =>
            {
                try
                {
                    var bmp = await Pictures.Read(plate.Photo, 420, true, cts.Token);
                    if (!cts.IsCancellationRequested) items[index] = plate with { Image = bmp };
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) when (ex is not OutOfMemoryException) { }
            }));
        }
        finally
        {
            if (thumbnails == cts) thumbnails = null;
            cts.Dispose();
        }
    }

    public void ShowSources(IReadOnlyList<Photo> photos, string currentSource, bool isGallery)
    {
        Switch(SourcesPage);
        SourceTitle.Text = isGallery ? "生图工作台画廊" : "本地图片文件夹";
        SourcePath.Text = currentSource;
        SourceStats.Text = $"共收录 {photos.Count} 幅作品";
        var latest = photos.OrderByDescending(p => p.Added).Take(8).ToArray();
        SourcePreviewCount.Text = $"最新 {latest.Length} 幅";
        SourceEmpty.Visibility = latest.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SourceEmpty.Text = "此来源还没有可浏览的作品。";
        Load(SourcePreviews, latest.Select(p => new Plate(p.Title, p.Pixels, p, null, null)).ToArray());
    }

    public void ShowSettings(Preferences prefs)
    {
        Switch(SettingsPage);
        setting = true;
        SakuraThemeChoice.IsChecked = Theme.IsAnime;
        NightThemeChoice.IsChecked = Theme.Current == Theme.Night;
        YozakuraThemeChoice.IsChecked = Theme.IsYozakura;
        DensitySlider.Value = prefs.RowHeight;
        DensityValue.Text = $"{prefs.RowHeight:0} px";
        FeaturedToggle.IsChecked = !prefs.CompactCover;
        setting = false;
    }

    private void PlateClick(object s, RoutedEventArgs e)
    {
        if (s is Button { DataContext: Plate plate })
        {
            if (plate.Label != null) TagChosen?.Invoke(plate.Label);
            else OpenPhoto?.Invoke(plate.Photo);
        }
    }

    private void ThemeChecked(object s, RoutedEventArgs e)
    {
        if (!setting && IsLoaded && s is RadioButton { Tag: string key }) ChangeTheme?.Invoke(key);
    }

    private void DensityChanged(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (DensityValue == null) return;
        DensityValue.Text = $"{e.NewValue:0} px";
        if (!setting && IsLoaded) ChangeDensity?.Invoke(e.NewValue);
    }

    private void FeaturedClick(object s, RoutedEventArgs e) => ChangeFeatured?.Invoke(FeaturedToggle.IsChecked == true);
    private void FirstWorkClick(object s, RoutedEventArgs e) { if (first != null) OpenPhoto?.Invoke(first); }
    private void SourceClick(object s, RoutedEventArgs e) => ChangeSource?.Invoke();
    private void PreviousTagsClick(object s, RoutedEventArgs e) { page--; ShowAlbumPage(); }
    private void NextTagsClick(object s, RoutedEventArgs e) { page++; ShowAlbumPage(); }
    private void ViewportChanged(object s, ScrollChangedEventArgs e) { }
}
