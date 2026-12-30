using System.Globalization;
using Music.Core.Playback;

namespace Music.Core.Library;

public sealed record Playlist(long Id, string Name, int Count);
public sealed record PlaylistItem(long Id, string Path);
public sealed record HistoryItem(string Path, DateTime Played);

// 개인 기록: 즐겨찾기, 재생목록, 재생 기록, 대기열.
// 곡 번호가 아니라 경로로(앨범은 묶음 키로) 저장한다. 폴더를 뺐다가 다시 넣어도 그대로 살아난다.
public sealed partial class Library
{
    void Write(Action<Microsoft.Data.Sqlite.SqliteConnection> act)
    {
        lock (db.Writing)
        {
            using var c = db.Open();
            using var t = c.BeginTransaction();
            act(c);
            t.Commit();
        }
    }

    // ── 즐겨찾기 ─────────────────────────────────────────

    /// <summary>즐겨찾기한 곡의 경로. 나중에 넣은 것이 앞에 온다.</summary>
    public IReadOnlyList<string> FavoriteTracks()
    {
        using var c = db.Open();
        return c.All("SELECT key FROM favorites WHERE album=0 ORDER BY id DESC", r => r.GetString(0));
    }

    /// <summary>즐겨찾기한 앨범의 번호. 지금 라이브러리에 없는 앨범은 빠진다.</summary>
    public IReadOnlyList<long> FavoriteAlbums()
    {
        using var c = db.Open();
        return c.All("SELECT a.id FROM favorites f JOIN albums a ON a.key=f.key WHERE f.album=1 ORDER BY f.id DESC", r => r.GetInt64(0));
    }

    public void SetFavorite(IEnumerable<string> paths, bool on) => Write(c =>
    {
        foreach (var p in paths.Reverse()) c.Run(on ? "INSERT OR IGNORE INTO favorites(album, key, added) VALUES(0,$0,$1)" : "DELETE FROM favorites WHERE album=0 AND key=$0 AND $1<>''", p, Scanner.Now());
    });

    public void SetFavoriteAlbum(long album, bool on) => Write(c => c.Run(on
        ? "INSERT OR IGNORE INTO favorites(album, key, added) SELECT 1, key, $1 FROM albums WHERE id=$0"
        : "DELETE FROM favorites WHERE album=1 AND key=(SELECT key FROM albums WHERE id=$0) AND $1<>''", album, Scanner.Now()));

    // ── 라디오 ───────────────────────────────────────────

    /// <summary>직접 넣은 방송. 나중에 넣은 것이 앞에 온다.</summary>
    public IReadOnlyList<Radio.Station> Stations()
    {
        using var c = db.Open();
        return c.All("SELECT id, name, url FROM stations ORDER BY id DESC", r => new Radio.Station(r.GetString(1), Radio.Station.Mine, "", r.GetString(2), r.GetInt64(0)));
    }

    public void AddStation(string name, string url) => Write(c => c.Run("INSERT OR IGNORE INTO stations(name, url, added) VALUES($0,$1,$2)", name, url, Scanner.Now()));

    public void EditStation(long id, string name, string url) => Write(c =>
    {
        c.Run("UPDATE OR IGNORE station_favorites SET url=$1 WHERE url=(SELECT url FROM stations WHERE id=$0)", id, url);
        c.Run("UPDATE stations SET name=$1, url=$2 WHERE id=$0", id, name, url);
    });

    public void RemoveStation(long id) => Write(c =>
    {
        c.Run("DELETE FROM station_favorites WHERE url=(SELECT url FROM stations WHERE id=$0)", id);
        c.Run("DELETE FROM stations WHERE id=$0", id);
    });

    public IReadOnlyList<string> RadioFavorites()
    {
        using var c = db.Open();
        return c.All("SELECT url FROM station_favorites ORDER BY id DESC", r => r.GetString(0));
    }

    public void SetRadioFavorite(string url, bool on) => Write(c => { if (on) c.Run("INSERT OR IGNORE INTO station_favorites(url, added) VALUES($0,$1)", url, Scanner.Now()); else c.Run("DELETE FROM station_favorites WHERE url=$0", url); });

    // ── 나중에 듣기 ──────────────────────────────────────

    /// <summary>나중에 들으려고 담아 둔 앨범의 번호. 나중에 담은 것이 앞에 온다. 지금 라이브러리에 없는 앨범은 빠진다.</summary>
    public IReadOnlyList<long> LaterAlbums()
    {
        using var c = db.Open();
        return c.All("SELECT a.id FROM later l JOIN albums a ON a.key=l.key ORDER BY l.id DESC", r => r.GetInt64(0));
    }

    public void SetLater(long album, bool on) => Write(c => c.Run(on
        ? "INSERT OR IGNORE INTO later(key, added) SELECT key, $1 FROM albums WHERE id=$0"
        : "DELETE FROM later WHERE key=(SELECT key FROM albums WHERE id=$0) AND $1<>''", album, Scanner.Now()));

    // ── 파형 ─────────────────────────────────────────────

    /// <summary>전에 그려 둔 파형. 없거나 그 뒤에 파일이 바뀌었으면 null</summary>
    public byte[]? Wave(string path)
    {
        var f = new FileInfo(path);
        if (!f.Exists) return null;
        using var c = db.Open();
        return c.One<byte[]>("SELECT wave FROM waves WHERE path=$0 AND size=$1 AND modified=$2", path, f.Length, f.LastWriteTimeUtc.Ticks);
    }

    /// <summary>곡 전체를 읽어 파형을 만들고 저장한다. 곡에 따라 몇 초가 걸린다.</summary>
    public byte[] MakeWave(string path, CancellationToken cancel)
    {
        var f = new FileInfo(path);
        var (size, modified) = (f.Length, f.LastWriteTimeUtc.Ticks);
        byte[] wave;
        using (var d = Decoder.Open(path)) wave = Waveform.Read(d, cancel);
        Write(c => c.Run("INSERT OR REPLACE INTO waves(path, size, modified, wave) VALUES($0,$1,$2,$3)", path, size, modified, wave));
        return wave;
    }

    // ── 재생목록 ─────────────────────────────────────────

    public IReadOnlyList<Playlist> Playlists()
    {
        using var c = db.Open();
        return c.All("SELECT id, name, (SELECT count(*) FROM playlist_items WHERE playlist=playlists.id) FROM playlists", r => new Playlist(r.GetInt64(0), r.GetString(1), r.GetInt32(2)))
            .OrderBy(p => p.Name, Korean).ThenBy(p => p.Id).ToArray();
    }

    public IReadOnlyList<PlaylistItem> PlaylistItems(long playlist)
    {
        using var c = db.Open();
        return c.All("SELECT id, path FROM playlist_items WHERE playlist=$0 ORDER BY position", r => new PlaylistItem(r.GetInt64(0), r.GetString(1)), playlist);
    }

    public long CreatePlaylist(string name)
    {
        long id = 0;
        Write(c => id = c.One<long>("INSERT INTO playlists(name, created) VALUES($0,$1) RETURNING id", name, Scanner.Now()));
        return id;
    }

    public void RenamePlaylist(long id, string name) => Write(c => c.Run("UPDATE playlists SET name=$1 WHERE id=$0", id, name));
    public void DeletePlaylist(long id) => Write(c => c.Run("DELETE FROM playlists WHERE id=$0", id));

    public void AddToPlaylist(long id, IEnumerable<string> paths) => Write(c =>
    {
        long at = c.One<long>("SELECT coalesce(max(position)+1,0) FROM playlist_items WHERE playlist=$0", id);
        foreach (var p in paths) c.Run("INSERT INTO playlist_items(playlist, position, path) VALUES($0,$1,$2)", id, at++, p);
    });

    public void RemoveFromPlaylist(IEnumerable<long> items) => Write(c => { foreach (long i in items) c.Run("DELETE FROM playlist_items WHERE id=$0", i); });

    /// <summary>재생목록의 순서를 통째로 정한다. 여기 없는 항목은 뒤로 간다.</summary>
    public void OrderPlaylist(long playlist, IReadOnlyList<long> items) => Write(c =>
    {
        c.Run("UPDATE playlist_items SET position=position+$1 WHERE playlist=$0", playlist, items.Count);
        for (int i = 0; i < items.Count; i++) c.Run("UPDATE playlist_items SET position=$2 WHERE id=$1 AND playlist=$0", playlist, items[i], i);
    });

    // ── 재생 기록 ────────────────────────────────────────

    public void AddHistory(string path) => Write(c => c.Run("INSERT INTO history(path, played) VALUES($0,$1)", path, Scanner.Now()));

    /// <summary>최근에 들은 곡. 여러 번 들은 곡은 마지막 한 번만 나온다.</summary>
    public IReadOnlyList<HistoryItem> History(int limit = 500)
    {
        using var c = db.Open();
        return c.All("SELECT path, max(played) FROM history GROUP BY path ORDER BY max(id) DESC LIMIT $0",
            r => new HistoryItem(r.GetString(0), DateTime.Parse(r.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToLocalTime()), limit);
    }

    /// <summary>두 번 이상 들은 곡. 많이 들은 것이 앞에 온다.</summary>
    public IReadOnlyList<(string Path, int Times)> OftenPlayed(int limit = 50)
    {
        using var c = db.Open();
        return c.All("SELECT path, count(*) FROM history GROUP BY path HAVING count(*)>1 ORDER BY count(*) DESC, max(id) DESC LIMIT $0", r => (r.GetString(0), r.GetInt32(1)), limit);
    }

    public void ClearHistory() => Write(c => c.Run("DELETE FROM history"));

    // ── 컴필레이션 ───────────────────────────────────────

    /// <summary>앨범을 컴필레이션으로 볼지 직접 정한다. 자동으로 판단한 것과 같으면 정한 것을 지운다.</summary>
    public void SetCompilation(long album, bool on) => Write(c =>
    {
        c.Run("DELETE FROM compilations WHERE key=(SELECT key FROM albums WHERE id=$0)", album);
        c.Run("INSERT INTO compilations(key, yes) SELECT key, $1 FROM albums WHERE id=$0 AND (compilation>0)<>$1", album, on);
    });

    // ── 클래식 작품 ──────────────────────────────────────

    /// <summary>사용자가 직접 정한 작품. 작품 번호가 비어 있으면 클래식이 아니라고 정한 것이다.</summary>
    public IReadOnlyDictionary<string, string> ChosenWorks()
    {
        using var c = db.Open();
        return c.All("SELECT path, work FROM classical", r => (Path: r.GetString(0), Work: r.GetString(1))).ToDictionary(x => x.Path, x => x.Work, StringComparer.OrdinalIgnoreCase);
    }

    /// <param name="work">null 이면 다시 자동으로 찾는다.</param>
    public void ChooseWork(IEnumerable<string> paths, string? work) => Write(c =>
    {
        foreach (var p in paths)
            if (work == null) c.Run("DELETE FROM classical WHERE path=$0", p);
            else c.Run("INSERT OR REPLACE INTO classical(path, work) VALUES($0,$1)", p, work);
    });

    /// <summary>곡 번호마다 태그에 적힌 작곡가. 여럿이면 이어 적는다.</summary>
    public IReadOnlyDictionary<long, string> ComposerTags()
    {
        using var c = db.Open();
        return c.All("SELECT x.track, group_concat(p.name, ' / ') FROM track_people x JOIN people p ON p.id=x.person WHERE x.role=2 GROUP BY x.track", r => (r.GetInt64(0), r.GetString(1))).ToDictionary(x => x.Item1, x => x.Item2);
    }

    // ── 대기열 ───────────────────────────────────────────

    public void SaveQueue(QueueState s) => Write(c =>
    {
        c.Run("DELETE FROM queue");
        var turn = new int[s.Paths.Count];
        for (int i = 0; i < s.Order.Count; i++) turn[s.Order[i]] = i;
        using (var add = c.Command("INSERT INTO queue(position, turn, path) VALUES($0,$1,$2)", 0, 0, ""))
            for (int i = 0; i < s.Paths.Count; i++)
            {
                (add.Parameters[0].Value, add.Parameters[1].Value, add.Parameters[2].Value) = (i, turn[i], s.Paths[i]);
                add.ExecuteNonQuery();
            }
        c.Run("INSERT OR REPLACE INTO queue_state(id, current, seconds, shuffle, repeat) VALUES(1,$0,$1,$2,$3)", s.Current, s.Seconds, s.Shuffle, (int)s.Repeat);
    });

    /// <summary>대기열은 그대로이고 위치만 바뀌었을 때</summary>
    public void SavePosition(int current, double seconds) => Write(c => c.Run("UPDATE queue_state SET current=$0, seconds=$1", current, seconds));

    public QueueState? LoadQueue()
    {
        using var c = db.Open();
        var rows = c.All("SELECT turn, path FROM queue ORDER BY position", r => (Turn: r.GetInt32(0), Path: r.GetString(1)));
        var order = Enumerable.Range(0, rows.Count).OrderBy(i => rows[i].Turn).ToArray();
        return c.All("SELECT current, seconds, shuffle, repeat FROM queue_state", r => new QueueState(rows.Select(x => x.Path).ToArray(), order, r.GetInt32(0), r.GetDouble(1), r.GetBoolean(2), (RepeatMode)r.GetInt32(3))).FirstOrDefault();
    }
}
