using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PrismShelf.Features.Reading;

namespace PrismShelf.Features.Novels;

/// <summary>在艺术室内读取一册本地 EPUB，导航和进度存储由宿主提供。</summary>
public partial class NovelReaderView : UserControl
{
    private readonly NovelShelfEntry entry;
    private readonly int initialChapter;
    private readonly Func<int, bool> saveProgress;
    private readonly Action back;
    private CancellationTokenSource? loadWork;
    private CancellationTokenSource? chapterWork;
    private EpubBook? book;

    /// <summary>创建阅读页。章节读完并显示后通过回调保存零基章节索引。</summary>
    internal NovelReaderView(NovelShelfEntry entry, int initialChapter, Func<int, bool> saveProgress, Action back)
    {
        this.entry = entry;
        this.initialChapter = initialChapter;
        this.saveProgress = saveProgress;
        this.back = back;
        InitializeComponent();
        BookTitle.Text = entry.Title;
        BookMeta.Text = entry.Meta;
    }

    private async void ReaderLoaded(object sender, RoutedEventArgs e)
    {
        if (loadWork is not null)
        {
            return;
        }
        loadWork = new CancellationTokenSource();
        CancellationToken token = loadWork.Token;
        ReadingStatus.Text = "正在打开 EPUB…";
        try
        {
            var file = new ShelfFile(entry.File, Path.GetFileNameWithoutExtension(entry.File));
            var opened = await Task.Run(() => EpubBook.Open(file, token), token);
            token.ThrowIfCancellationRequested();
            book = opened;
            BookTitle.Text = opened.Title;
            BookMeta.Text = $"{(opened.Author.Length == 0 ? "佚名" : opened.Author)} · {opened.Chapters.Count} 章";
            Chapters.ItemsSource = opened.Chapters;
            Chapters.SelectedIndex = Math.Clamp(initialChapter, 0, opened.Chapters.Count - 1);
            Chapters.ScrollIntoView(Chapters.SelectedItem);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !token.IsCancellationRequested)
        {
            ReadingStatus.Text = "无法打开此书。" + ex.Message;
        }
    }

    private async void ChapterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (book is not { } opened || Chapters.SelectedIndex is not (>= 0 and var index))
        {
            return;
        }
        Cancel(ref chapterWork);
        chapterWork = new CancellationTokenSource();
        CancellationToken token = chapterWork.Token;
        Previous.IsEnabled = index > 0;
        Next.IsEnabled = index + 1 < opened.Chapters.Count;
        Chapters.ScrollIntoView(Chapters.SelectedItem);
        ProgressHint.Text = "";
        ChapterCount.Text = $"第 {index + 1} / {opened.Chapters.Count} 章";
        ChapterTitle.Text = opened.Chapters[index].Title;
        ReadingBody.ItemsSource = null;
        ReadingStatus.Text = "正在载入章节…";
        ReadingScroll.ScrollToTop();
        try
        {
            ChapterPage page = await Task.Run(() => opened.ReadChapter(index, token), token);
            token.ThrowIfCancellationRequested();
            ChapterTitle.Text = page.Title;
            ReadingBody.ItemsSource = page.Blocks;
            ReadingStatus.Text = page.Blocks.Count == 0 ? "本章没有可显示的正文或插画。" : "";
            ProgressHint.Text = saveProgress(index) ? "已保存阅读进度" : "进度暂存于当前窗口，未能写入本地设置。";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !token.IsCancellationRequested)
        {
            ReadingStatus.Text = "本章无法读取。" + ex.Message;
        }
    }

    private void ReaderUnloaded(object sender, RoutedEventArgs e)
    {
        book = null;
        Cancel(ref loadWork);
        Cancel(ref chapterWork);
        Chapters.ItemsSource = null;
    }

    private static void Cancel(ref CancellationTokenSource? work)
    {
        work?.Cancel();
        work?.Dispose();
        work = null;
    }

    private void ReaderKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            back();
            e.Handled = true;
        }
    }

    private void BackClick(object sender, RoutedEventArgs e) => back();
    private void PreviousClick(object sender, RoutedEventArgs e) => Chapters.SelectedIndex--;
    private void NextClick(object sender, RoutedEventArgs e) => Chapters.SelectedIndex++;
}
