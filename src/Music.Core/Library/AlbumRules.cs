namespace Music.Core.Library;

/// <summary>곡을 앨범으로 묶는 규칙.</summary>
public static class AlbumRules
{
    static readonly HashSet<string> playlists = new(StringComparer.OrdinalIgnoreCase) { "Playlist", "Playlists", "플레이리스트", "재생목록" };
    static readonly HashSet<string> various = [.. new[] { Library.VariousArtists, "Various Artists", "Various", "V.A.", "여러 가수", "Varios Artistas", "Verschiedene Interpreten" }.Select(TextTools.Key)];

    /// <summary>스트리밍 서비스의 플레이리스트를 받아 둔 폴더("…\Playlist\80년대 팝"). 곡마다 원래 앨범이 달라 폴더를 한 장으로 본다. 아니면 null</summary>
    public static string? Playlist(string path) =>
        Path.GetDirectoryName(path) is { } folder && Path.GetDirectoryName(folder) is { } up && playlists.Contains(Path.GetFileName(up)) ? folder : null;

    /// <summary>앨범 아티스트가 한 사람이 아니라 "여러 아티스트"를 뜻하는 말인가</summary>
    public static bool Various(string? artist) => artist != null && various.Contains(TextTools.Key(artist));

    /// <summary>
    /// 앨범 아티스트가 있으면 앨범 아티스트와 제목으로 묶어 폴더가 나뉘어도 한 장이 된다.
    /// 없으면 같은 폴더(CD1, CD2 는 위 폴더)의 같은 제목을 한 장으로 본다. 앨범 이름도 없으면 폴더 하나가 한 장이다.
    /// </summary>
    public static (string Key, string Title) Album(TrackTags t)
    {
        if (Playlist(t.Path) is { } list) return ("p|" + list.ToLowerInvariant(), Path.GetFileName(list).Normalize());
        string folder = Path.GetDirectoryName(t.Path)!;
        if (TagReader.DiscFolder(folder) != null && Path.GetDirectoryName(folder) is { } up) folder = up;
        if (t.Album == null)
        {
            string name = Path.GetFileName(folder);
            return ("d|" + folder.ToLowerInvariant(), name.Length > 0 ? name.Normalize() : folder);
        }
        string title = TextTools.Key(t.Album);
        return t.AlbumArtists.Length > 0
            ? ("a|" + string.Join('+', t.AlbumArtists.Select(TextTools.Key).Order(StringComparer.Ordinal)) + "|" + title, t.Album)
            : ("f|" + folder.ToLowerInvariant() + "|" + title, t.Album);
    }
}
