using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PrismShelf.Features.Reading;

public partial class ReaderView : UserControl
{
    private readonly ReadingSession session;
    private readonly string? target;
    private int? targetChapter;
    private readonly bool targetSample;
    private CancellationTokenSource? lifetime;
    private CancellationTokenSource? bookWork;
    private CancellationTokenSource? chapterWork;
    private EpubBook? book;
    private int firstCard;
    private readonly Dictionary<int, (string title, BitmapSource? image)> previews = [];
    private CancellationTokenSource? cardWork;

    /// <summary>创建文库视图。装入时扫描，卸载时取消本页的读取。</summary>
    internal ReaderView(ReadingSession session, string? target, int? chapter, bool sample)
    {
        this.session = session;
        this.target = target;
        targetChapter = chapter;
        targetSample = sample;
        InitializeComponent();
        Previous.IsEnabled = false;
        Next.IsEnabled = false;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (lifetime != null)
        {
            return;
        }
        lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        session.Changed += UpdateCompanion;
        UpdateCompanion();
        var root = session.NovelRoot;
        List<ShelfFile> files;
        try
        {
            files = await Task.Run(() => LocalShelf.Scan(root, false, token), token);
            SourceHint.Text = files.Count > 0 ? $"本地书架 · {files.Count} 本 EPUB" : "书架暂无 EPUB · 当前提供原创试读";
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            files = [];
            SourceHint.Text = "书架目录不可读取 · 当前提供原创试读";
        }
        if (token.IsCancellationRequested)
        {
            return;
        }
        files.Add(ShelfFile.Sample);
        string? wanted = target ?? session.Book?.FilePath;
        var choice = targetSample || (target == null && session.Book is { FilePath: null }) ? ShelfFile.Sample : files.FirstOrDefault(f => wanted != null && string.Equals(f.Path, wanted, StringComparison.OrdinalIgnoreCase));
        if (target != null && choice == null)
        {
            SourceHint.Text = "当前文库中未找到目标 EPUB，请检查目录。";
            targetChapter = null;
        }
        Books.ItemsSource = files;
        Books.SelectedItem = choice ?? files[0];
    }

    private static void Cancel(ref CancellationTokenSource? work)
    {
        work?.Cancel();
        work?.Dispose();
        work = null;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        session.Changed -= UpdateCompanion;
        Cancel(ref cardWork);
        Cancel(ref lifetime);
        Cancel(ref bookWork);
        Cancel(ref chapterWork);
    }

    private async void OnBookChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Books.SelectedItem is not ShelfFile file || lifetime == null)
        {
            return;
        }
        Cancel(ref bookWork);
        Cancel(ref chapterWork);
        bookWork = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var token = bookWork.Token;
        Cancel(ref cardWork);
        Chapters.ItemsSource = null;
        Cards.Children.Clear();
        previews.Clear();
        BookCover.Source = null;
        ArtPage.Children.Clear();
        CoverTitle.Text = file.Name;
        Edition.Text = "";
        book = null;
        Previous.IsEnabled = false;
        Next.IsEnabled = false;
        Body.Children.Clear();
        Headline.Text = file.Name;
        Byline.Text = "正在打开书籍…";
        BookStamp.Text = file.Path == null ? "映集原创试读" : "本地 EPUB";
        try
        {
            var opened = await Task.Run(() => EpubBook.Open(file, token), token);
            token.ThrowIfCancellationRequested();
            book = opened;
            int number = Math.Clamp(targetChapter ?? session.InitialChapter(opened), 0, opened.Chapters.Count - 1);
            targetChapter = null;
            BookCover.Source = opened.Cover;
            CoverTitle.Text = opened.Title;
            Edition.Text = opened.FilePath == null ? "映集原创试读" : $"{opened.Author}  ·  {opened.Chapters.Count} 节".TrimStart(' ', '·');
            firstCard = number / 3 * 3;
            Chapters.ItemsSource = opened.Chapters;
            Chapters.SelectedIndex = number;
            Chapters.ScrollIntoView(Chapters.SelectedItem);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!token.IsCancellationRequested)
            {
                Byline.Text = $"无法打开此书。{ex.Message} 可从书架切换其他书籍或原创试读。";
            }
        }
    }

    private async void OnChapterChanged(object sender, SelectionChangedEventArgs e)
    {
        int number = Chapters.SelectedIndex;
        if (book is not { } selected || number < 0 || bookWork == null)
        {
            return;
        }
        Cancel(ref chapterWork);
        chapterWork = CancellationTokenSource.CreateLinkedTokenSource(bookWork.Token);
        var token = chapterWork.Token;
        Previous.IsEnabled = number > 0;
        Next.IsEnabled = number + 1 < selected.Chapters.Count;
        Scroll.ScrollToTop();
        Body.Children.Clear();
        ArtPage.Children.Clear();
        BookStamp.Text = selected.Title;
        Headline.Text = selected.Chapters[number].Title;
        Byline.Text = "正在载入章节…";
        try
        {
            ChapterPage page = await Task.Run(() => selected.ReadChapter(number, token), token);
            token.ThrowIfCancellationRequested();
            Headline.Text = page.Title;
            Byline.Text = $"第 {number + 1} / {selected.Chapters.Count} 节" + (selected.Author.Length > 0 ? $"    ·    {selected.Author}" : "");
            int imageNumber = 0;
            foreach (var block in page.Blocks)
            {
                if (block.Image is { } illustration)
                {
                    AddImage(illustration, block.Text, ++imageNumber);
                }
                else
                {
                    Body.Children.Add(new TextBlock
                    {
                        Text = block.Text,
                        FontFamily = (FontFamily)FindResource("ShelfSerif"),
                        FontSize = 18,
                        LineHeight = 32,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 0, 0, 12)
                    });
                }
            }
            if (page.Blocks.Count == 0)
            {
                Body.Children.Add(new TextBlock { Text = "本节没有可显示的正文或插画。" });
            }
            var firstImage = page.Blocks.FirstOrDefault(block => block.Image != null)?.Image;
            if (selected.FilePath == null)
            {
                BookCover.Source = firstImage;
            }
            RememberPreview(number, page.Title, firstImage);
            session.SetChapter(selected, number, page.Title);
            firstCard = number / 3 * 3;
            RefreshLayout();
            await RefreshCardsAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!token.IsCancellationRequested)
            {
                Byline.Text = $"本章无法读取。{ex.Message} 可从目录选择其他章节。";
            }
        }
    }

    private void AddImage(BitmapSource illustration, string caption, int number)
    {
        var panel = new Grid { Background = (Brush)FindResource("ShelfLavender"), Margin = new Thickness(0, 0, 0, 5) };
        var image = new Image { Source = illustration, Stretch = Stretch.Uniform, MaxHeight = 510, MinHeight = 76 };
        AutomationProperties.SetName(image, caption);
        panel.Children.Add(image);
        var export = new Button
        {
            Content = "保存本章插画",
            Style = (Style)FindResource("ShelfAction"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(7)
        };
        AutomationProperties.SetAutomationId(export, number == 1 ? "ReaderSaveIllustration" : $"ReaderSaveIllustration{number}");
        export.Click += (_, _) => session.Export(illustration);
        panel.Children.Add(export);
        ArtPage.Children.Add(panel);
    }

    private void LayoutChanged(object sender, SizeChangedEventArgs e) => RefreshLayout();

    private void RefreshLayout()
    {
        if (ArtPage == null)
        {
            return;
        }
        bool narrow = ActualWidth < 650;
        CoverStack.Width = narrow ? 68 : 127;
        PreviewColumn.Width = new GridLength(narrow ? 0.92 : 1.2, GridUnitType.Star);
        bool spread = ActualWidth - IndexColumn.ActualWidth > 750 && ArtPage.Children.Count != 0;
        ArtColumn.Width = spread ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(ArtPage, spread ? 1 : 0);
        Grid.SetRow(ArtPage, spread ? 0 : 1);
        ArtPage.Margin = spread ? new Thickness(4, 0, 0, 0) : new Thickness(0, 5, 0, 0);
    }

    private void RememberPreview(int index, string title, BitmapSource? image)
    {
        if (previews.Count > 24)
        {
            previews.Clear();
        }
        BitmapSource? thumb = null;
        if (image != null)
        {
            double scale = Math.Min(1, 220d / Math.Max(image.PixelWidth, image.PixelHeight));
            var transformed = new TransformedBitmap(image, new ScaleTransform(scale, scale));
            transformed.Freeze();
            thumb = transformed;
        }
        previews[index] = (title, thumb);
    }

    private async Task RefreshCardsAsync()
    {
        Cancel(ref cardWork);
        if (book is not { } selected || bookWork == null)
        {
            return;
        }
        cardWork = CancellationTokenSource.CreateLinkedTokenSource(bookWork.Token);
        var token = cardWork.Token;
        int start = firstCard;
        int end = Math.Min(start + 3, selected.Chapters.Count);
        Cards.Children.Clear();
        EarlierCards.IsEnabled = start > 0;
        LaterCards.IsEnabled = end < selected.Chapters.Count;
        for (int index = start; index < end; index++)
        {
            bool revealed = session.IsRevealed(selected, index);
            var card = new Button
            {
                Style = (Style)FindResource("ShelfAction"),
                Margin = new Thickness(3),
                Padding = new Thickness(3),
                Tag = index,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = (Brush)FindResource(revealed ? "ShelfPaper" : "ShelfLavender"),
                BorderBrush = (Brush)FindResource(index == Chapters.SelectedIndex ? "ShelfAccent" : "ShelfLine")
            };
            string label = $"第 {index + 1} 章";
            AutomationProperties.SetAutomationId(card, $"ReaderCard{index + 1}");
            AutomationProperties.SetName(card, revealed ? label + " · 打开章节" : label + " · 揭开纸封");
            card.Click += CardClicked;
            Cards.Children.Add(card);
            if (!revealed)
            {
                card.Content = new TextBlock { Text = label + "\n揭开", TextAlignment = TextAlignment.Center, FontSize = 15, FontWeight = FontWeights.SemiBold };
                continue;
            }
            if (!previews.TryGetValue(index, out var preview))
            {
                try
                {
                    var page = await Task.Run(() => selected.ReadChapter(index, token), token);
                    token.ThrowIfCancellationRequested();
                    RememberPreview(index, page.Title, page.Blocks.FirstOrDefault(b => b.Image != null)?.Image);
                    preview = previews[index];
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }
                    preview = (selected.Chapters[index].Title, null);
                }
            }
            var content = new StackPanel();
            if (preview.image != null)
            {
                content.Children.Add(new Image { Source = preview.image, Height = 55, Stretch = Stretch.UniformToFill });
            }
            else
            {
                content.Children.Add(new TextBlock { Text = preview.title, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 7, 0, 5) });
            }
            content.Children.Add(new TextBlock { Text = label + "  ✓", HorizontalAlignment = HorizontalAlignment.Center, Foreground = (Brush)FindResource("ShelfAccent"), FontSize = 12 });
            card.Content = content;
            card.ToolTip = preview.title;
        }
    }

    private async void CardClicked(object sender, RoutedEventArgs e)
    {
        if (book == null || ((Button)sender).Tag is not int index)
        {
            return;
        }
        if (!session.IsRevealed(book, index))
        {
            session.Reveal(book, index);
            await RefreshCardsAsync();
        }
        else
        {
            Chapters.SelectedIndex = index;
        }
    }

    private async void EarlierCardsClick(object sender, RoutedEventArgs e)
    {
        firstCard = Math.Max(0, firstCard - 3);
        await RefreshCardsAsync();
    }

    private async void LaterCardsClick(object sender, RoutedEventArgs e)
    {
        firstCard += 3;
        await RefreshCardsAsync();
    }

    private void ToggleIndex(object sender, RoutedEventArgs e)
    {
        bool open = IndexPanel.Visibility != Visibility.Visible;
        IndexPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        IndexColumn.Width = new GridLength(open ? 155 : 0);
        Scroll.UpdateLayout();
        RefreshLayout();
    }

    private void UpdateCompanion()
    {
        string? path = session.BoundTrack ?? session.Track;
        string label = session.BoundTrack == null ? "在播" : "伴读";
        bool playing = session.IsPlaying && string.Equals(path, session.Track, StringComparison.OrdinalIgnoreCase);
        Companion.Content = path == null ? "选择伴读原声" : $"{(playing ? "暂停" : "播放")} · {Path.GetFileNameWithoutExtension(path)}";
        Companion.ToolTip = path == null ? "前往原声页选择音轨" : $"{label} · {Path.GetFileName(path)}";
    }

    private void CompanionClick(object sender, RoutedEventArgs e)
    {
        if ((session.BoundTrack ?? session.Track) is { } path)
        {
            session.Toggle(path);
        }
        else
        {
            session.Navigate("music");
        }
    }

    private void PreviousClick(object sender, RoutedEventArgs e) => Chapters.SelectedIndex--;
    private void NextClick(object sender, RoutedEventArgs e) => Chapters.SelectedIndex++;
    private void Navigate(object sender, RoutedEventArgs e) => session.Navigate((string)((Button)sender).Tag);
}
