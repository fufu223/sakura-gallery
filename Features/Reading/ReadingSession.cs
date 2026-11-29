using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PrismShelf.Features.Reading;

/// <summary>主窗口在 UI 线程持有的阅读与原声会话。同一实例的页面共用一个播放器。</summary>
public sealed class ReadingSession : IDisposable
{
    private readonly MediaPlayer player = new() { Volume = 0.65 };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly Dictionary<string, string> bindings = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TimeSpan> progress = new(StringComparer.OrdinalIgnoreCase);
    private string? novelRoot;
    private string? musicRoot;
    private string? pendingBook;
    private int? pendingChapter;
    private bool pendingSample;
    private bool ready;
    private bool playOnOpen;
    private bool restoreOnExit;
    private bool suspended;
    private bool disposed;
    private bool failed;
    private DateTime lastReport;
    private CancellationTokenSource? extras;

    /// <summary>创建单个媒体播放器。切换页面时由窗口保留此会话。</summary>
    public ReadingSession()
    {
        player.MediaOpened += OnMediaOpened;
        player.MediaEnded += OnMediaEnded;
        player.MediaFailed += OnMediaFailed;
        timer.Tick += OnTick;
    }

    /// <summary>只读 EPUB 库的根目录。空值时展示明确标记的原创试读。</summary>
    public string? NovelRoot
    {
        get => novelRoot;
        set
        {
            if (!Same(novelRoot, value))
            {
                novelRoot = value;
                Book = null;
                ChapterNumber = 0;
                ChapterTitle = "";
                pendingBook = null;
                pendingChapter = null;
                pendingSample = false;
                bindings.Clear();
                Changed?.Invoke();
            }
        }
    }

    /// <summary>只读音频库的根目录。实际切源时关闭旧音轨。</summary>
    public string? MusicRoot
    {
        get => musicRoot;
        set
        {
            if (!Same(musicRoot, value))
            {
                musicRoot = value;
                CloseTrack();
                bindings.Clear();
                Changed?.Invoke();
            }
        }
    }

    /// <summary>请求窗口打开媒体目录设置。</summary>
    public event Action? PathsRequested;
    /// <summary>请求窗口显示当前阅读页。</summary>
    public event Action? ReaderRequested;
    /// <summary>请求窗口显示原声页。</summary>
    public event Action? MusicRequested;
    /// <summary>请求窗口返回首页。</summary>
    public event Action? HomeRequested;
    /// <summary>交给窗口一张冻结的位图和可回溯的原书章标，由窗口选择出片位置。</summary>
    public event Action<BitmapSource, string>? IllustrationRequested;
    /// <summary>音轨断点使用真实时间，书内进度以秒存储零基章节索引。</summary>
    public event Action<string, TimeSpan>? ProgressChanged;
    /// <summary>按 novel: 或 audio: 标识取得上次进度，缺失时返回 TimeSpan.Zero。</summary>
    public Func<string, TimeSpan>? LookupProgress { get; set; }

    /// <summary>创建常驻窗口的跨页伴读条。调用一次并置于 Auto 高度行，播放时自动显示。</summary>
    public UserControl CreateMiniPlayer()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return new MiniPlayer(this);
    }

    /// <summary>打开文库并恢复最近阅读的章节。</summary>
    public UserControl OpenReader() => OpenReader(null);

    /// <summary>打开文库并在本地目录中定位指定的 EPUB 完整路径。</summary>
    public UserControl OpenReader(string? requestedFile)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var view = new ReaderView(this, requestedFile?.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar) ?? pendingBook, requestedFile == null ? pendingChapter : null,
            requestedFile == null && pendingSample);
        pendingBook = null;
        pendingChapter = null;
        pendingSample = false;
        return view;
    }

    /// <summary>打开原声页并保留当前播放状态。</summary>
    public UserControl OpenMusic() => OpenMusic(null);

    /// <summary>打开原声页并播放库中的指定文件。空值保留当前播放状态。</summary>
    public UserControl OpenMusic(string? requestedFile)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return new MusicView(this, requestedFile?.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar));
    }

    /// <summary>根据出片时的章标请求阅读页定位，书籍仍在当前根目录下的原相对位置时可跨启动恢复。</summary>
    public void GoToIllustration(string label)
    {
        var parts = label.Split(" | ", StringSplitOptions.None);
        if (parts.Length >= 3 && int.TryParse(parts[^1], out int number) && number > 0)
        {
            string relative = parts[^2];
            pendingSample = relative == "[原创试读]";
            if (pendingSample || (novelRoot != null && !Path.IsPathRooted(relative)))
            {
                pendingBook = pendingSample ? null : Path.Combine(novelRoot!, relative);
                pendingChapter = number - 1;
            }
        }
        ReaderRequested?.Invoke();
    }

    /// <summary>影院取得声音焦点时暂停原声，并记住当时的播放意图。</summary>
    public void SuspendForTheater()
    {
        if (suspended || disposed)
        {
            return;
        }
        suspended = true;
        restoreOnExit = IsPlaying || playOnOpen;
        if (restoreOnExit)
        {
            Pause();
        }
    }

    /// <summary>归还声音焦点，仅恢复进入影院前正在播放且未被手动取消的音轨。</summary>
    public void RestoreAfterTheater()
    {
        suspended = false;
        if (restoreOnExit && Track != null && !disposed && !failed)
        {
            Resume();
        }
        restoreOnExit = false;
    }

    internal EpubBook? Book { get; private set; }
    internal int ChapterNumber { get; private set; }
    internal string ChapterTitle { get; private set; } = "";
    internal string? Track { get; private set; }
    internal bool IsPlaying { get; private set; }
    internal bool Loading => !ready && !failed && Track != null;
    internal TimeSpan Position => ready ? player.Position : TimeSpan.Zero;
    internal TimeSpan Duration => ready && player.NaturalDuration.HasTimeSpan ? player.NaturalDuration.TimeSpan : TimeSpan.Zero;
    internal double Volume
    {
        get => player.Volume;
        set
        {
            double next = Math.Clamp(value, 0, 1);
            if (Math.Abs(player.Volume - next) > 0.001)
            {
                player.Volume = next;
                Changed?.Invoke();
            }
        }
    }
    internal string AudioNotice { get; private set; } = "";
    internal BitmapSource? Cover { get; private set; }
    internal IReadOnlyList<Lyric> Lyrics { get; private set; } = [];
    internal event Action? Changed;
    internal event Action? Tick;
    internal string ChapterCaption => Book == null ? "尚未打开章节" : $"{Book.Title}  /  {ChapterTitle}";
    private string BookId => Book?.FilePath is { } path ? "novel:" + path.ToUpperInvariant() : "novel:sample:rain";
    private string ChapterKey => BookId + "#" + ChapterNumber;
    internal string? BoundTrack => bindings.GetValueOrDefault(ChapterKey);
    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static string TrackId(string path) => "audio:" + path.ToUpperInvariant();
    private TimeSpan Lookup(string key) => progress.TryGetValue(key, out var pos) ? pos : LookupProgress?.Invoke(key) ?? TimeSpan.Zero;

    /// <summary>由页面在解析完成后切换书籍并取得有效的章节位置。</summary>
    internal int InitialChapter(EpubBook book)
    {
        string id = book.FilePath == null ? "novel:sample:rain" : "novel:" + book.FilePath.ToUpperInvariant();
        return (int)Math.Clamp(Lookup(id).TotalSeconds, 0, book.Chapters.Count - 1);
    }

    /// <summary>检查已读或主动揭开的章节。宿主提供进度存储时可跨启动恢复。</summary>
    internal bool IsRevealed(EpubBook book, int index) => Lookup(PreviewKey(book, index)) > TimeSpan.Zero;

    /// <summary>揭开指定章节的纸封，阅读断点仍由打开章节的操作决定。</summary>
    internal void Reveal(EpubBook book, int index)
    {
        if (!IsRevealed(book, index))
        {
            Report(PreviewKey(book, index), TimeSpan.FromSeconds(1));
        }
    }

    private static string PreviewKey(EpubBook book, int index) => "novel-revealed:" + (book.FilePath?.ToUpperInvariant() ?? "sample:rain") + "#" + index;

    /// <summary>提交用户实际打开的章节，供音频绑定、出片和下次续读使用。</summary>
    internal void SetChapter(EpubBook book, int number, string title)
    {
        Reveal(book, number);
        Book = book;
        ChapterNumber = number;
        ChapterTitle = title;
        Report(BookId, TimeSpan.FromSeconds(number));
        Changed?.Invoke();
    }

    /// <summary>将当前位图连同原书相对路径和章节位置交给宿主。</summary>
    internal void Export(BitmapSource image)
    {
        if (Book != null)
        {
            string location = Book.FilePath == null ? "[原创试读]" : Path.GetRelativePath(novelRoot!, Book.FilePath);
            IllustrationRequested?.Invoke(image, $"{ChapterCaption} | {location} | {ChapterNumber + 1}");
        }
    }

    /// <summary>请求宿主按按钮的目标导航。</summary>
    internal void Navigate(string target)
    {
        switch (target)
        {
            case "paths": PathsRequested?.Invoke(); break;
            case "reader": ReaderRequested?.Invoke(); break;
            case "music": MusicRequested?.Invoke(); break;
            case "home": HomeRequested?.Invoke(); break;
        }
    }

    /// <summary>在本次会话中将真实音轨绑定到当前正文，再次选择相同音轨则解除。</summary>
    internal void Bind(string path)
    {
        if (Book == null)
        {
            return;
        }
        if (Same(BoundTrack, path))
        {
            bindings.Remove(ChapterKey);
        }
        else
        {
            bindings[ChapterKey] = path;
        }
        Changed?.Invoke();
    }

    /// <summary>切换指定本地音轨的播放状态。同一路径沿用播放器和当前断点。</summary>
    internal void Toggle(string path)
    {
        if (disposed)
        {
            return;
        }
        bool previousIntent = restoreOnExit;
        restoreOnExit = false;
        if (!Same(Track, path) || failed)
        {
            CloseTrack();
            Track = path;
            playOnOpen = !suspended;
            restoreOnExit = suspended;
            try
            {
                player.Open(new Uri(path, UriKind.Absolute));
                extras = new CancellationTokenSource();
                _ = LoadExtrasAsync(path, extras.Token);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                SetFailed();
            }
        }
        else if (IsPlaying || playOnOpen || previousIntent)
        {
            Pause();
        }
        else if (suspended)
        {
            restoreOnExit = true;
        }
        else
        {
            Resume();
        }
        Changed?.Invoke();
    }

    private async Task LoadExtrasAsync(string path, CancellationToken token)
    {
        try
        {
            var result = await Task.Run(() =>
            {
                IReadOnlyList<Lyric> lyrics = [];
                BitmapSource? cover = null;
                try
                {
                    lyrics = LocalShelf.ReadLyrics(path, token);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
                {
                    // 损坏的附属文件不改变音频状态。
                }
                cover = LocalShelf.ReadCover(path, token);
                return (lyrics, cover);
            }, token);
            if (!token.IsCancellationRequested && Same(Track, path))
            {
                Lyrics = result.lyrics;
                Cover = result.cover;
                Changed?.Invoke();
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            // 切曲、卸载或目录离线时不回写过期封面与歌词。
        }
    }

    /// <summary>就当前已打开的媒体时长限制拖动位置，并记下新断点。</summary>
    internal void Seek(TimeSpan position)
    {
        if (Duration > TimeSpan.Zero)
        {
            player.Position = TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0, Duration.Ticks));
            SaveAudio();
            Tick?.Invoke();
        }
    }

    private void OnMediaOpened(object? sender, EventArgs e)
    {
        if (Track == null || !Same(player.Source?.LocalPath, Track) || disposed)
        {
            return;
        }
        ready = true;
        var saved = Lookup(TrackId(Track));
        player.Position = saved > TimeSpan.Zero && saved < Duration ? saved : TimeSpan.Zero;
        if (playOnOpen && !suspended)
        {
            Resume();
        }
        Changed?.Invoke();
    }

    private void OnMediaEnded(object? sender, EventArgs e)
    {
        if (Track == null || !ready)
        {
            return;
        }
        player.Pause();
        player.Position = TimeSpan.Zero;
        playOnOpen = false;
        IsPlaying = false;
        timer.Stop();
        Report(TrackId(Track), TimeSpan.Zero);
        Changed?.Invoke();
    }

    private void OnMediaFailed(object? sender, ExceptionEventArgs e) => SetFailed();

    private void SetFailed()
    {
        ready = false;
        failed = true;
        IsPlaying = false;
        playOnOpen = false;
        restoreOnExit = false;
        timer.Stop();
        AudioNotice = "无法播放此文件，请检查文件及 Windows 音频解码器。";
        Changed?.Invoke();
    }

    private void Pause()
    {
        playOnOpen = false;
        if (ready)
        {
            player.Pause();
            SaveAudio();
        }
        timer.Stop();
        IsPlaying = false;
        Changed?.Invoke();
    }

    private void Resume()
    {
        playOnOpen = true;
        if (ready)
        {
            player.Play();
            IsPlaying = true;
            timer.Start();
        }
        Changed?.Invoke();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if ((DateTime.UtcNow - lastReport).TotalSeconds >= 10)
        {
            SaveAudio();
        }
        Tick?.Invoke();
    }

    private void Report(string key, TimeSpan value)
    {
        if (!progress.TryGetValue(key, out var old) || old != value)
        {
            progress[key] = value;
            ProgressChanged?.Invoke(key, value);
        }
    }

    private void SaveAudio()
    {
        if (Track != null && ready)
        {
            Report(TrackId(Track), player.Position);
            lastReport = DateTime.UtcNow;
        }
    }

    private void CloseTrack()
    {
        SaveAudio();
        timer.Stop();
        extras?.Cancel();
        extras?.Dispose();
        extras = null;
        Track = null;
        ready = false;
        failed = false;
        IsPlaying = false;
        playOnOpen = false;
        restoreOnExit = false;
        AudioNotice = "";
        Cover = null;
        Lyrics = [];
        player.Close();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        timer.Tick -= OnTick;
        player.MediaOpened -= OnMediaOpened;
        player.MediaEnded -= OnMediaEnded;
        player.MediaFailed -= OnMediaFailed;
        CloseTrack();
    }
}
