using Microsoft.Data.Sqlite;

namespace Music.Core.Library;

/// <summary>SQLite 파일 하나. 읽기는 여러 스레드에서, 쓰기는 한 번에 하나만 한다.</summary>
sealed class Db
{
    readonly string connection;
    public readonly Lock Writing = new();

    // 배열 순서가 곧 버전이다. 이미 배포한 것은 고치지 말고 뒤에 덧붙인다.
    static readonly string[] migrations =
    [
        """
        CREATE TABLE folders(id INTEGER PRIMARY KEY, path TEXT NOT NULL UNIQUE, online INTEGER NOT NULL DEFAULT 1, scanned TEXT);
        CREATE TABLE albums(
            id INTEGER PRIMARY KEY, key TEXT NOT NULL UNIQUE, title TEXT NOT NULL, artist TEXT, date TEXT, added TEXT,
            quality INTEGER NOT NULL DEFAULT 0, tracks INTEGER NOT NULL DEFAULT 0, duration INTEGER NOT NULL DEFAULT 0,
            cover TEXT, cover_checked INTEGER NOT NULL DEFAULT 0, search TEXT NOT NULL DEFAULT '');
        CREATE TABLE tracks(
            id INTEGER PRIMARY KEY, folder INTEGER NOT NULL REFERENCES folders(id) ON DELETE CASCADE, path TEXT NOT NULL UNIQUE,
            size INTEGER NOT NULL, modified INTEGER NOT NULL, rules INTEGER NOT NULL, missing INTEGER NOT NULL DEFAULT 0, copy INTEGER NOT NULL DEFAULT 0, added TEXT NOT NULL,
            album INTEGER NOT NULL REFERENCES albums(id), title TEXT NOT NULL, artist TEXT, date TEXT, disc INTEGER NOT NULL, track INTEGER NOT NULL,
            duration INTEGER NOT NULL, codec TEXT NOT NULL, rate INTEGER NOT NULL, bits INTEGER NOT NULL, bitrate INTEGER NOT NULL, quality INTEGER NOT NULL,
            title_key TEXT NOT NULL, search TEXT NOT NULL);
        CREATE INDEX tracks_album ON tracks(album);
        CREATE INDEX tracks_folder ON tracks(folder);
        CREATE TABLE people(id INTEGER PRIMARY KEY, key TEXT NOT NULL UNIQUE, name TEXT NOT NULL);
        CREATE TABLE track_people(track INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE, person INTEGER NOT NULL REFERENCES people(id),
            role INTEGER NOT NULL, position INTEGER NOT NULL, PRIMARY KEY(track, role, person)) WITHOUT ROWID;
        CREATE INDEX track_people_person ON track_people(person, role);
        CREATE TABLE genres(id INTEGER PRIMARY KEY, key TEXT NOT NULL UNIQUE, name TEXT NOT NULL);
        CREATE TABLE track_genres(track INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE, genre INTEGER NOT NULL REFERENCES genres(id),
            PRIMARY KEY(track, genre)) WITHOUT ROWID;
        CREATE INDEX track_genres_genre ON track_genres(genre);
        CREATE TABLE skipped(path TEXT PRIMARY KEY, folder INTEGER NOT NULL REFERENCES folders(id) ON DELETE CASCADE, reason TEXT NOT NULL) WITHOUT ROWID;
        """,
        """
        CREATE TABLE favorites(id INTEGER PRIMARY KEY, album INTEGER NOT NULL, key TEXT NOT NULL COLLATE NOCASE, added TEXT NOT NULL, UNIQUE(album, key));
        CREATE TABLE playlists(id INTEGER PRIMARY KEY, name TEXT NOT NULL, created TEXT NOT NULL);
        CREATE TABLE playlist_items(id INTEGER PRIMARY KEY, playlist INTEGER NOT NULL REFERENCES playlists(id) ON DELETE CASCADE, position INTEGER NOT NULL, path TEXT NOT NULL);
        CREATE INDEX playlist_items_playlist ON playlist_items(playlist, position);
        CREATE TABLE history(id INTEGER PRIMARY KEY, path TEXT NOT NULL COLLATE NOCASE, played TEXT NOT NULL);
        CREATE INDEX history_path ON history(path);
        CREATE TABLE queue(position INTEGER PRIMARY KEY, turn INTEGER NOT NULL, path TEXT NOT NULL);
        CREATE TABLE queue_state(id INTEGER PRIMARY KEY, current INTEGER NOT NULL, seconds REAL NOT NULL, shuffle INTEGER NOT NULL, repeat INTEGER NOT NULL);
        """,
        """
        CREATE TABLE classical(path TEXT PRIMARY KEY COLLATE NOCASE, work TEXT NOT NULL) WITHOUT ROWID;
        """,
        // 플레이리스트 폴더의 곡은 폴더 하나가 앨범 한 장이 되므로 다시 읽게 한다. 그런 곡뿐이던 앨범의 즐겨찾기는 곡의 즐겨찾기로 옮긴다.
        """
        ALTER TABLE albums ADD COLUMN compilation INTEGER NOT NULL DEFAULT -1;
        ALTER TABLE tracks ADD COLUMN source TEXT;
        ALTER TABLE tracks ADD COLUMN source_artist TEXT;
        CREATE TABLE compilations(key TEXT PRIMARY KEY, yes INTEGER NOT NULL) WITHOUT ROWID;
        INSERT OR IGNORE INTO favorites(album, key, added) SELECT 0, t.path, f.added FROM favorites f JOIN albums a ON a.key=f.key JOIN tracks t ON t.album=a.id
            WHERE f.album=1 AND NOT EXISTS(SELECT 1 FROM tracks o WHERE o.album=a.id AND NOT playlist(o.path));
        UPDATE tracks SET rules=0 WHERE playlist(path);
        """,
        """
        CREATE TABLE later(id INTEGER PRIMARY KEY, key TEXT NOT NULL UNIQUE COLLATE NOCASE, added TEXT NOT NULL);
        CREATE TABLE waves(path TEXT PRIMARY KEY COLLATE NOCASE, size INTEGER NOT NULL, modified INTEGER NOT NULL, wave BLOB NOT NULL) WITHOUT ROWID;
        """,
        """
        CREATE TABLE stations(id INTEGER PRIMARY KEY, name TEXT NOT NULL, url TEXT NOT NULL UNIQUE, added TEXT NOT NULL);
        CREATE TABLE station_favorites(id INTEGER PRIMARY KEY, url TEXT NOT NULL UNIQUE, added TEXT NOT NULL);
        """,
    ];

    public Db(string path)
    {
        connection = new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true, DefaultTimeout = 30 }.ToString();
        using var c = Open();
        c.Run("PRAGMA journal_mode=WAL");
        c.CreateFunction("playlist", (string p) => AlbumRules.Playlist(p) != null, isDeterministic: true);
        long version = c.One<long>("PRAGMA user_version");
        if (version > migrations.Length) throw new InvalidOperationException("더 새로운 버전의 프로그램에서 만든 라이브러리입니다.");
        for (long v = version; v < migrations.Length; v++)
        {
            using var t = c.BeginTransaction();
            c.Run(migrations[v]);
            c.Run($"PRAGMA user_version={v + 1}");
            t.Commit();
        }
    }

    /// <summary>쓰는 중이어도 온전한 한 벌을 만든다. 더 새로운 버전에서 만든 것이면 하지 않는다. 원본은 읽기만 한다.</summary>
    public static bool Copy(string from, string to)
    {
        static SqliteConnection Connect(string path, SqliteOpenMode mode) { var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false }.ToString()); c.Open(); return c; }
        using var a = Connect(from, SqliteOpenMode.ReadOnly);
        if (a.One<long>("PRAGMA user_version") > migrations.Length) return false;
        using var b = Connect(to, SqliteOpenMode.ReadWriteCreate);
        a.BackupDatabase(b);
        return true;
    }

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(connection);
        c.Open();
        c.Run("PRAGMA synchronous=NORMAL");
        return c;
    }

    public void Close() { using var c = new SqliteConnection(connection); SqliteConnection.ClearPool(c); }
}

static class DbExtensions
{
    /// <summary>값은 SQL 안에서 $0, $1 … 로 쓴다.</summary>
    public static SqliteCommand Command(this SqliteConnection c, string sql, params object?[] values)
    {
        var k = c.CreateCommand();
        k.CommandText = sql;
        for (int i = 0; i < values.Length; i++) k.Parameters.AddWithValue("$" + i, values[i] ?? DBNull.Value);
        return k;
    }

    public static int Run(this SqliteConnection c, string sql, params object?[] values) { using var k = c.Command(sql, values); return k.ExecuteNonQuery(); }

    public static T? One<T>(this SqliteConnection c, string sql, params object?[] values)
    {
        using var k = c.Command(sql, values);
        return k.ExecuteScalar() is { } v and not DBNull ? (T)v : default;
    }

    public static List<T> All<T>(this SqliteConnection c, string sql, Func<SqliteDataReader, T> map, params object?[] values)
    {
        using var k = c.Command(sql, values);
        using var r = k.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }

    public static string? Text(this SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
}
