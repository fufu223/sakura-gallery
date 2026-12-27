namespace PrismShelf.Features.Audio;

internal sealed partial class AudioPlaybackController
{
    internal IReadOnlyList<AudioTrack> QueueSnapshot => queue;
    internal bool FollowsLibrary { get; private set; } = true;

    /// <summary>在界面线程整体替换只读快照，后台预加载只观察一个版本。</summary>
    internal void SetQueue(IEnumerable<AudioTrack> tracks, bool followsLibrary = false)
    {
        FollowsLibrary = followsLibrary;
        queue = tracks.DistinctBy(t => t.FilePath, StringComparer.OrdinalIgnoreCase).ToArray();
        engine.Queue.InvalidatePreload();
    }

    /// <summary>按最新索引刷新元数据，不把歌单或已编辑的队列扩展为整个曲库。</summary>
    internal void RefreshQueue(AudioCollection library, List<string>? savedPaths)
    {
        var paths = savedPaths ?? (FollowsLibrary ? null : queue.Select(t => t.FilePath).ToList());
        if (paths is null) SetQueue(library.Tracks, true);
        else SetQueue(library.Resolve(paths));
        if (CurrentTrack is not { } current) return;
        if (library.FindTrack(current.FilePath) is { } updated) CurrentTrack = updated;
        else StopTrack();
    }

    /// <summary>追加曲目，或将已在队列中的曲目移到当前曲目之后。</summary>
    internal void Enqueue(AudioTrack track, bool playNext = false)
    {
        if (CurrentTrack?.FilePath == track.FilePath) return;
        var items = queue.ToList();
        int existing = FindQueueIndex(track.FilePath);
        if (existing >= 0)
        {
            if (!playNext) return;
            items.RemoveAt(existing);
        }
        int insert = playNext ? items.FindIndex(t => t.FilePath == CurrentTrack?.FilePath) + 1 : items.Count;
        items.Insert(insert, track);
        SetQueue(items);
        if (playNext) PlayMode = AudioPlayMode.Loop;
    }

    /// <summary>移除当前项时按原位置衔接后继；清空时释放音轨，不影响氛围声。</summary>
    internal void EditQueue(IReadOnlyList<AudioTrack> items)
    {
        int index = CurrentTrack is null ? -1 : FindQueueIndex(CurrentTrack.FilePath);
        SetQueue(items);
        if (CurrentTrack is null || FindQueueIndex(CurrentTrack.FilePath) >= 0) return;
        if (items.Count == 0) StopTrack();
        else if (IsPlaying) PlayTrack(items[Math.Max(0, index) % items.Count]);
        else PrepareTrack(items[Math.Max(0, index) % items.Count], TimeSpan.Zero);
    }

    private void StopTrack()
    {
        engine.Pause();
        engine.Queue.Unload();
        IsPlaying = false;
        CurrentTrack = null;
        Position = Duration = TimeSpan.Zero;
        LoopA = LoopB = null;
        sleepAfterTrack = false;
        SyncTimer();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private string? ResolveNextTrackPath(string fromPath)
    {
        var snapshot = queue;
        if (sleepAfterTrack || snapshot.Count == 0) return null;
        if (playMode == AudioPlayMode.Single) return fromPath;
        int index = FindQueueIndex(fromPath, snapshot);
        int step = playMode == AudioPlayMode.Shuffle && snapshot.Count > 1 ? Random.Shared.Next(1, snapshot.Count) : 1;
        return snapshot[(index + step) % snapshot.Count].FilePath;
    }

    private void Step(int direction)
    {
        if (queue.Count == 0) return;
        if (playMode == AudioPlayMode.Shuffle)
        {
            PlayRandom();
            return;
        }
        int index = CurrentTrack is null ? -1 : FindQueueIndex(CurrentTrack.FilePath);
        if (index < 0 && direction < 0) index = 0;
        PlayTrack(queue[(index + direction + queue.Count) % queue.Count]);
    }

    private int FindQueueIndex(string path, IReadOnlyList<AudioTrack>? snapshot = null)
    {
        snapshot ??= queue;
        for (int i = 0; i < snapshot.Count; i++)
        {
            if (string.Equals(snapshot[i].FilePath, path, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }
}
