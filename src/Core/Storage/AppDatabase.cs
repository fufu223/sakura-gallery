using System.IO;
using Microsoft.Data.Sqlite;
using PrismShelf.Core.Diagnostics;

namespace PrismShelf.Core.Storage;

/// <summary>跨馆统一 SQLite 索引库接口。</summary>
public interface IAppDatabase : IDisposable
{
    /// <summary>异步确保数据库打开并完成表结构迁移。</summary>
    Task InitializeAsync(CancellationToken ct = default);
}

/// <summary>画集作品索引行（对应 <c>gallery_items</c> 表）。</summary>
internal sealed record GalleryIndexRow(
    string Path,
    long Size,
    long MtimeUtc,
    int Width,
    int Height,
    string Format,
    int? DominantRgb,
    long? Phash,
    string? ExifJson,
    string? PngPrompt,
    double Score,
    string? TagsJson,
    string? Author,
    string? Series);

/// <summary>轻小说索引行（对应 <c>novel_books</c> 表）。</summary>
internal sealed record NovelIndexRow(
    string ContentHash,
    string PrimaryPath,
    long Size,
    long MtimeUtc,
    string Title,
    string? Author,
    int ChapterCount,
    int TotalChars,
    string? CoverCachePath,
    long AddedAt);

/// <summary>原声曲目索引行（对应 <c>audio_tracks</c> 表）。</summary>
internal sealed record AudioIndexRow(
    string Path,
    long Size,
    long MtimeUtc,
    string Title,
    string? Artist,
    string? Album,
    string? AlbumArtist,
    int DiscNo,
    int TrackNo,
    int? Year,
    int DurationMs,
    int SampleRate,
    int BitDepth,
    int BitrateKbps,
    double? ReplayGainTrack,
    string? CoverCachePath,
    string? ExtraJson);

/// <summary>
/// 统一本地派生索引库（<c>prism.db</c>，SQLite WAL 模式），随 <c>PRISMSHELF_DATA</c> 隔离。
/// 仅存放可无损重建的缓存与扩展元数据，绝不写入任何用户源目录；遇库损坏时自动隔离重建。
/// </summary>
internal sealed class AppDatabase : IAppDatabase
{
    private const string SchemaSql = """
        CREATE TABLE IF NOT EXISTS kv_meta (
            key TEXT PRIMARY KEY,
            value TEXT NOT NULL,
            updated_at INTEGER NOT NULL
        );

        CREATE TABLE IF NOT EXISTS gallery_items (
            path TEXT PRIMARY KEY,
            size INTEGER NOT NULL,
            mtime_utc INTEGER NOT NULL,
            width INTEGER NOT NULL DEFAULT 0,
            height INTEGER NOT NULL DEFAULT 0,
            format TEXT NOT NULL,
            dominant_rgb INTEGER,
            phash INTEGER,
            exif_json TEXT,
            png_prompt TEXT,
            score REAL NOT NULL DEFAULT 0,
            tags_json TEXT,
            author TEXT,
            series TEXT
        );
        CREATE INDEX IF NOT EXISTS idx_gallery_mtime ON gallery_items(mtime_utc DESC);
        CREATE INDEX IF NOT EXISTS idx_gallery_phash ON gallery_items(phash);

        CREATE TABLE IF NOT EXISTS gallery_user_meta (
            path TEXT PRIMARY KEY,
            rating INTEGER NOT NULL DEFAULT 0,
            user_tags_json TEXT,
            note TEXT,
            updated_at INTEGER NOT NULL
        );

        CREATE TABLE IF NOT EXISTS gallery_shelves (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            sort_order INTEGER NOT NULL DEFAULT 0
        );
        CREATE TABLE IF NOT EXISTS gallery_shelf_items (
            shelf_id TEXT NOT NULL,
            piece_path TEXT NOT NULL,
            added_at INTEGER NOT NULL,
            PRIMARY KEY (shelf_id, piece_path)
        );

        CREATE TABLE IF NOT EXISTS novel_books (
            content_hash TEXT PRIMARY KEY,
            primary_path TEXT NOT NULL,
            size INTEGER NOT NULL,
            mtime_utc INTEGER NOT NULL,
            title TEXT NOT NULL,
            author TEXT,
            chapter_count INTEGER NOT NULL DEFAULT 0,
            total_chars INTEGER NOT NULL DEFAULT 0,
            cover_cache_path TEXT,
            custom_title TEXT,
            custom_author TEXT,
            custom_cover_path TEXT,
            status INTEGER NOT NULL DEFAULT 0,
            reading_seconds INTEGER NOT NULL DEFAULT 0,
            added_at INTEGER NOT NULL
        );

        CREATE TABLE IF NOT EXISTS novel_annotations (
            id TEXT PRIMARY KEY,
            content_hash TEXT NOT NULL,
            kind TEXT NOT NULL,
            cfi_or_anchor TEXT NOT NULL,
            chapter_index INTEGER NOT NULL,
            excerpt TEXT,
            note TEXT,
            color TEXT,
            created_at INTEGER NOT NULL
        );
        CREATE INDEX IF NOT EXISTS idx_novel_ann_book ON novel_annotations(content_hash, chapter_index);

        CREATE TABLE IF NOT EXISTS audio_tracks (
            path TEXT PRIMARY KEY,
            size INTEGER NOT NULL,
            mtime_utc INTEGER NOT NULL,
            title TEXT NOT NULL,
            artist TEXT,
            album TEXT,
            album_artist TEXT,
            disc_no INTEGER NOT NULL DEFAULT 1,
            track_no INTEGER NOT NULL DEFAULT 0,
            year INTEGER,
            duration_ms INTEGER NOT NULL DEFAULT 0,
            sample_rate INTEGER NOT NULL DEFAULT 0,
            bit_depth INTEGER NOT NULL DEFAULT 0,
            bitrate_kbps INTEGER NOT NULL DEFAULT 0,
            replay_gain_track REAL,
            cover_cache_path TEXT,
            extra_json TEXT
        );
        CREATE INDEX IF NOT EXISTS idx_audio_album ON audio_tracks(album, disc_no, track_no);

        CREATE TABLE IF NOT EXISTS audio_playlists (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            sort_order INTEGER NOT NULL DEFAULT 0,
            created_at INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS audio_playlist_items (
            playlist_id TEXT NOT NULL,
            track_path TEXT NOT NULL,
            sort_order INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (playlist_id, track_path)
        );

        CREATE TABLE IF NOT EXISTS anime_cache_meta (
            cache_key TEXT PRIMARY KEY,
            kind TEXT NOT NULL,
            file_path TEXT NOT NULL,
            bytes INTEGER NOT NULL,
            last_access_utc INTEGER NOT NULL
        );
        """;

    private static readonly Lazy<AppDatabase> Instance = new(() => new AppDatabase(ResolveDataRoot()));

    private readonly object gate = new();
    private readonly string dbPath;
    private SqliteConnection? connection;
    private bool disposed;

    private AppDatabase(string dataRoot)
    {
        DataRootDirectory = dataRoot;
        dbPath = Path.Combine(dataRoot, "prism.db");
    }

    /// <summary>进程内共享数据库实例。</summary>
    internal static AppDatabase Shared => Instance.Value;

    /// <summary>当前个人数据根目录（已遵循 <c>PRISMSHELF_DATA</c> 隔离）。</summary>
    internal string DataRootDirectory { get; }

    /// <inheritdoc/>
    public Task InitializeAsync(CancellationToken ct = default) =>
        Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            lock (gate)
            {
                EnsureOpenLocked();
            }
        }, ct);

    /// <summary>读取指定键的元数据字符串。</summary>
    internal string? GetKv(string key)
    {
        lock (gate)
        {
            var conn = EnsureOpenLocked();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM kv_meta WHERE key = $k;";
            cmd.Parameters.AddWithValue("$k", key);
            return cmd.ExecuteScalar() as string;
        }
    }

    /// <summary>写入或更新元数据键值。</summary>
    internal void SetKv(string key, string value)
    {
        lock (gate)
        {
            var conn = EnsureOpenLocked();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO kv_meta(key, value, updated_at)
                VALUES($k, $v, $t)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at;
                """;
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>加载指定画集根目录下的全部已索引记录。</summary>
    internal Dictionary<string, GalleryIndexRow> LoadGalleryRows(string rootFolder)
    {
        string prefix = NormalizePrefix(rootFolder);
        var map = new Dictionary<string, GalleryIndexRow>(StringComparer.OrdinalIgnoreCase);
        lock (gate)
        {
            var conn = EnsureOpenLocked();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT path, size, mtime_utc, width, height, format, dominant_rgb, phash,
                       exif_json, png_prompt, score, tags_json, author, series
                FROM gallery_items
                WHERE path LIKE $prefix ESCAPE '\' COLLATE NOCASE;
                """;
            cmd.Parameters.AddWithValue("$prefix", EscapeLike(prefix) + "%");
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var row = new GalleryIndexRow(
                    reader.GetString(0),
                    reader.GetInt64(1),
                    reader.GetInt64(2),
                    reader.GetInt32(3),
                    reader.GetInt32(4),
                    reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetInt32(6),
                    reader.IsDBNull(7) ? null : reader.GetInt64(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.IsDBNull(9) ? null : reader.GetString(9),
                    reader.GetDouble(10),
                    reader.IsDBNull(11) ? null : reader.GetString(11),
                    reader.IsDBNull(12) ? null : reader.GetString(12),
                    reader.IsDBNull(13) ? null : reader.GetString(13));
                map[row.Path] = row;
            }
        }
        return map;
    }

    /// <summary>在单一事务中批量写入画集索引变更并清理已移除文件。</summary>
    internal void SyncGalleryRows(IReadOnlyList<GalleryIndexRow> upserts, IReadOnlyList<string> removedPaths)
    {
        if (upserts.Count == 0 && removedPaths.Count == 0) return;
        lock (gate)
        {
            var conn = EnsureOpenLocked();
            using var tx = conn.BeginTransaction();
            if (upserts.Count > 0)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO gallery_items(path, size, mtime_utc, width, height, format, dominant_rgb, phash,
                                              exif_json, png_prompt, score, tags_json, author, series)
                    VALUES($path, $size, $mtime, $w, $h, $fmt, $rgb, $phash, $exif, $prompt, $score, $tags, $author, $series)
                    ON CONFLICT(path) DO UPDATE SET
                        size = excluded.size, mtime_utc = excluded.mtime_utc, width = excluded.width,
                        height = excluded.height, format = excluded.format, score = excluded.score,
                        tags_json = excluded.tags_json, author = excluded.author, series = excluded.series;
                    """;
                var pPath = cmd.Parameters.Add("$path", SqliteType.Text);
                var pSize = cmd.Parameters.Add("$size", SqliteType.Integer);
                var pMtime = cmd.Parameters.Add("$mtime", SqliteType.Integer);
                var pW = cmd.Parameters.Add("$w", SqliteType.Integer);
                var pH = cmd.Parameters.Add("$h", SqliteType.Integer);
                var pFmt = cmd.Parameters.Add("$fmt", SqliteType.Text);
                var pRgb = cmd.Parameters.Add("$rgb", SqliteType.Integer);
                var pPhash = cmd.Parameters.Add("$phash", SqliteType.Integer);
                var pExif = cmd.Parameters.Add("$exif", SqliteType.Text);
                var pPrompt = cmd.Parameters.Add("$prompt", SqliteType.Text);
                var pScore = cmd.Parameters.Add("$score", SqliteType.Real);
                var pTags = cmd.Parameters.Add("$tags", SqliteType.Text);
                var pAuthor = cmd.Parameters.Add("$author", SqliteType.Text);
                var pSeries = cmd.Parameters.Add("$series", SqliteType.Text);
                cmd.Prepare();

                foreach (var r in upserts)
                {
                    pPath.Value = r.Path;
                    pSize.Value = r.Size;
                    pMtime.Value = r.MtimeUtc;
                    pW.Value = r.Width;
                    pH.Value = r.Height;
                    pFmt.Value = r.Format;
                    pRgb.Value = (object?)r.DominantRgb ?? DBNull.Value;
                    pPhash.Value = (object?)r.Phash ?? DBNull.Value;
                    pExif.Value = (object?)r.ExifJson ?? DBNull.Value;
                    pPrompt.Value = (object?)r.PngPrompt ?? DBNull.Value;
                    pScore.Value = r.Score;
                    pTags.Value = (object?)r.TagsJson ?? DBNull.Value;
                    pAuthor.Value = (object?)r.Author ?? DBNull.Value;
                    pSeries.Value = (object?)r.Series ?? DBNull.Value;
                    cmd.ExecuteNonQuery();
                }
            }

            DeleteByKeys(conn, tx, "gallery_items", "path", removedPaths);
            tx.Commit();
        }
    }

    /// <summary>按主路径加载全部轻小说缓存行。</summary>
    internal Dictionary<string, NovelIndexRow> LoadNovelRowsByPath()
    {
        var map = new Dictionary<string, NovelIndexRow>(StringComparer.OrdinalIgnoreCase);
        lock (gate)
        {
            var conn = EnsureOpenLocked();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT content_hash, primary_path, size, mtime_utc, title, author,
                       chapter_count, total_chars, cover_cache_path, added_at
                FROM novel_books;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var row = new NovelIndexRow(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetInt64(2),
                    reader.GetInt64(3),
                    reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.GetInt32(6),
                    reader.GetInt32(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.GetInt64(9));
                map[row.PrimaryPath] = row;
            }
        }
        return map;
    }

    /// <summary>在单一事务中批量写入轻小说索引并移除失效哈希。</summary>
    internal void SyncNovelRows(IReadOnlyList<NovelIndexRow> upserts, IReadOnlyList<string> removedHashes)
    {
        if (upserts.Count == 0 && removedHashes.Count == 0) return;
        lock (gate)
        {
            var conn = EnsureOpenLocked();
            using var tx = conn.BeginTransaction();
            if (upserts.Count > 0)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO novel_books(content_hash, primary_path, size, mtime_utc, title, author,
                                            chapter_count, total_chars, cover_cache_path, added_at)
                    VALUES($hash, $path, $size, $mtime, $title, $author, $ch, $chars, $cover, $added)
                    ON CONFLICT(content_hash) DO UPDATE SET
                        primary_path = excluded.primary_path, size = excluded.size,
                        mtime_utc = excluded.mtime_utc, title = excluded.title,
                        author = excluded.author, chapter_count = excluded.chapter_count,
                        total_chars = excluded.total_chars, cover_cache_path = excluded.cover_cache_path;
                    """;
                var pHash = cmd.Parameters.Add("$hash", SqliteType.Text);
                var pPath = cmd.Parameters.Add("$path", SqliteType.Text);
                var pSize = cmd.Parameters.Add("$size", SqliteType.Integer);
                var pMtime = cmd.Parameters.Add("$mtime", SqliteType.Integer);
                var pTitle = cmd.Parameters.Add("$title", SqliteType.Text);
                var pAuthor = cmd.Parameters.Add("$author", SqliteType.Text);
                var pCh = cmd.Parameters.Add("$ch", SqliteType.Integer);
                var pChars = cmd.Parameters.Add("$chars", SqliteType.Integer);
                var pCover = cmd.Parameters.Add("$cover", SqliteType.Text);
                var pAdded = cmd.Parameters.Add("$added", SqliteType.Integer);
                cmd.Prepare();

                foreach (var r in upserts)
                {
                    pHash.Value = r.ContentHash;
                    pPath.Value = r.PrimaryPath;
                    pSize.Value = r.Size;
                    pMtime.Value = r.MtimeUtc;
                    pTitle.Value = r.Title;
                    pAuthor.Value = (object?)r.Author ?? DBNull.Value;
                    pCh.Value = r.ChapterCount;
                    pChars.Value = r.TotalChars;
                    pCover.Value = (object?)r.CoverCachePath ?? DBNull.Value;
                    pAdded.Value = r.AddedAt;
                    cmd.ExecuteNonQuery();
                }
            }

            DeleteByKeys(conn, tx, "novel_books", "content_hash", removedHashes);
            tx.Commit();
        }
    }

    /// <summary>加载指定原声目录下的全部已索引曲目。</summary>
    internal Dictionary<string, AudioIndexRow> LoadAudioRows(string rootFolder)
    {
        string prefix = NormalizePrefix(rootFolder);
        var map = new Dictionary<string, AudioIndexRow>(StringComparer.OrdinalIgnoreCase);
        lock (gate)
        {
            var conn = EnsureOpenLocked();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT path, size, mtime_utc, title, artist, album, album_artist, disc_no, track_no,
                       year, duration_ms, sample_rate, bit_depth, bitrate_kbps, replay_gain_track,
                       cover_cache_path, extra_json
                FROM audio_tracks
                WHERE path LIKE $prefix ESCAPE '\' COLLATE NOCASE;
                """;
            cmd.Parameters.AddWithValue("$prefix", EscapeLike(prefix) + "%");
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var row = new AudioIndexRow(
                    reader.GetString(0),
                    reader.GetInt64(1),
                    reader.GetInt64(2),
                    reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.GetInt32(7),
                    reader.GetInt32(8),
                    reader.IsDBNull(9) ? null : reader.GetInt32(9),
                    reader.GetInt32(10),
                    reader.GetInt32(11),
                    reader.GetInt32(12),
                    reader.GetInt32(13),
                    reader.IsDBNull(14) ? null : reader.GetDouble(14),
                    reader.IsDBNull(15) ? null : reader.GetString(15),
                    reader.IsDBNull(16) ? null : reader.GetString(16));
                map[row.Path] = row;
            }
        }
        return map;
    }

    /// <summary>在单一事务中批量写入原声曲目索引并清理已删除文件。</summary>
    internal void SyncAudioRows(IReadOnlyList<AudioIndexRow> upserts, IReadOnlyList<string> removedPaths)
    {
        if (upserts.Count == 0 && removedPaths.Count == 0) return;
        lock (gate)
        {
            var conn = EnsureOpenLocked();
            using var tx = conn.BeginTransaction();
            if (upserts.Count > 0)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO audio_tracks(path, size, mtime_utc, title, artist, album, album_artist,
                                             disc_no, track_no, year, duration_ms, sample_rate, bit_depth,
                                             bitrate_kbps, replay_gain_track, cover_cache_path, extra_json)
                    VALUES($path, $size, $mtime, $title, $artist, $album, $albumArtist,
                           $disc, $track, $year, $dur, $sr, $bd, $br, $rg, $cover, $extra)
                    ON CONFLICT(path) DO UPDATE SET
                        size = excluded.size, mtime_utc = excluded.mtime_utc, title = excluded.title,
                        artist = excluded.artist, album = excluded.album, album_artist = excluded.album_artist,
                        disc_no = excluded.disc_no, track_no = excluded.track_no, year = excluded.year,
                        duration_ms = excluded.duration_ms, sample_rate = excluded.sample_rate,
                        bit_depth = excluded.bit_depth, bitrate_kbps = excluded.bitrate_kbps,
                        replay_gain_track = excluded.replay_gain_track, cover_cache_path = excluded.cover_cache_path,
                        extra_json = excluded.extra_json;
                    """;
                var pPath = cmd.Parameters.Add("$path", SqliteType.Text);
                var pSize = cmd.Parameters.Add("$size", SqliteType.Integer);
                var pMtime = cmd.Parameters.Add("$mtime", SqliteType.Integer);
                var pTitle = cmd.Parameters.Add("$title", SqliteType.Text);
                var pArtist = cmd.Parameters.Add("$artist", SqliteType.Text);
                var pAlbum = cmd.Parameters.Add("$album", SqliteType.Text);
                var pAlbumArtist = cmd.Parameters.Add("$albumArtist", SqliteType.Text);
                var pDisc = cmd.Parameters.Add("$disc", SqliteType.Integer);
                var pTrack = cmd.Parameters.Add("$track", SqliteType.Integer);
                var pYear = cmd.Parameters.Add("$year", SqliteType.Integer);
                var pDur = cmd.Parameters.Add("$dur", SqliteType.Integer);
                var pSr = cmd.Parameters.Add("$sr", SqliteType.Integer);
                var pBd = cmd.Parameters.Add("$bd", SqliteType.Integer);
                var pBr = cmd.Parameters.Add("$br", SqliteType.Integer);
                var pRg = cmd.Parameters.Add("$rg", SqliteType.Real);
                var pCover = cmd.Parameters.Add("$cover", SqliteType.Text);
                var pExtra = cmd.Parameters.Add("$extra", SqliteType.Text);
                cmd.Prepare();

                foreach (var r in upserts)
                {
                    pPath.Value = r.Path;
                    pSize.Value = r.Size;
                    pMtime.Value = r.MtimeUtc;
                    pTitle.Value = r.Title;
                    pArtist.Value = (object?)r.Artist ?? DBNull.Value;
                    pAlbum.Value = (object?)r.Album ?? DBNull.Value;
                    pAlbumArtist.Value = (object?)r.AlbumArtist ?? DBNull.Value;
                    pDisc.Value = r.DiscNo;
                    pTrack.Value = r.TrackNo;
                    pYear.Value = (object?)r.Year ?? DBNull.Value;
                    pDur.Value = r.DurationMs;
                    pSr.Value = r.SampleRate;
                    pBd.Value = r.BitDepth;
                    pBr.Value = r.BitrateKbps;
                    pRg.Value = (object?)r.ReplayGainTrack ?? DBNull.Value;
                    pCover.Value = (object?)r.CoverCachePath ?? DBNull.Value;
                    pExtra.Value = (object?)r.ExtraJson ?? DBNull.Value;
                    cmd.ExecuteNonQuery();
                }
            }

            DeleteByKeys(conn, tx, "audio_tracks", "path", removedPaths);
            tx.Commit();
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            connection?.Dispose();
            connection = null;
        }
    }

    private SqliteConnection EnsureOpenLocked()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (connection is not null) return connection;

        Directory.CreateDirectory(DataRootDirectory);
        try
        {
            connection = OpenAndMigrate();
            return connection;
        }
        catch (SqliteException ex)
        {
            string quarantine = QuarantineCorruptDb();
            AppLogger.Error($"SQLite 索引库损坏，已隔离至 {quarantine} 并重建", ex);
            connection = OpenAndMigrate();
            return connection;
        }
    }

    private SqliteConnection OpenAndMigrate()
    {
        var conn = new SqliteConnection($"Data Source={dbPath};Cache=Shared");
        conn.Open();
        using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA temp_store = MEMORY; PRAGMA busy_timeout = 5000;";
            pragma.ExecuteNonQuery();
        }
        using (var ddl = conn.CreateCommand())
        {
            ddl.CommandText = SchemaSql;
            ddl.ExecuteNonQuery();
        }
        return conn;
    }

    private string QuarantineCorruptDb()
    {
        connection?.Dispose();
        connection = null;
        SqliteConnection.ClearAllPools();
        string stamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss");
        string target = Path.Combine(DataRootDirectory, $"prism.corrupt.{stamp}.db");
        foreach (string suffix in new[] { "", "-wal", "-shm" })
        {
            string src = dbPath + suffix;
            if (!File.Exists(src)) continue;
            try
            {
                File.Move(src, target + suffix, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLogger.Warn($"隔离损坏索引文件失败：{src}", ex);
            }
        }
        return target;
    }

    private static void DeleteByKeys(SqliteConnection conn, SqliteTransaction tx, string table, string keyColumn, IReadOnlyList<string> keys)
    {
        if (keys.Count == 0) return;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"DELETE FROM {table} WHERE {keyColumn} = $k;";
        var param = cmd.Parameters.Add("$k", SqliteType.Text);
        cmd.Prepare();
        foreach (string k in keys)
        {
            param.Value = k;
            cmd.ExecuteNonQuery();
        }
    }

    private static string NormalizePrefix(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return "";
        return Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static string ResolveDataRoot()
    {
        string? isolated = Environment.GetEnvironmentVariable("PRISMSHELF_DATA");
        return !string.IsNullOrWhiteSpace(isolated)
            ? Path.GetFullPath(isolated)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PrismShelf");
    }
}
