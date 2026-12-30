using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Music.Core.Library;

namespace Music.App.Models;

/// <summary>즐겨찾기 전체. 바뀔 때마다 새로 만들어 화면이 알아채게 한다.</summary>
public sealed class Favorites(IReadOnlyList<string> tracks, IReadOnlyList<long> albums)
{
    readonly HashSet<string> paths = new(tracks, StringComparer.OrdinalIgnoreCase);
    readonly HashSet<long> ids = [.. albums];
    public IReadOnlyList<string> Tracks => tracks;
    public IReadOnlyList<long> Albums => albums;
    public bool Has(object? x) => x switch { string p => paths.Contains(p), TrackRow r => paths.Contains(r.Path), Album a => ids.Contains(a.Id), _ => false };
}

public sealed partial class FavoritesPage(AppModel app) : ObservableObject, IRows
{
    public AppModel App => app;
    [ObservableProperty] public partial IReadOnlyList<TrackRow> Rows { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<Album> Albums { get; set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowTracks))] public partial bool ShowAlbums { get; set; }
    public bool ShowTracks { get => !ShowAlbums; set => ShowAlbums = !value; }
}

/// <summary>나중에 들으려고 담아 둔 앨범</summary>
public sealed partial class LaterPage(AppModel app) : ObservableObject
{
    public AppModel App => app;
    [ObservableProperty] public partial IReadOnlyList<Album> Albums { get; set; } = [];
}

public sealed partial class HistoryPage(AppModel app) : ObservableObject, IRows
{
    public AppModel App => app;
    [ObservableProperty] public partial IReadOnlyList<TrackRow> Rows { get; set; } = [];
}

public sealed partial class PlaylistsPage(AppModel app) : ObservableObject, IRows
{
    int reads;

    public AppModel App => app;
    [ObservableProperty] public partial IReadOnlyList<Playlist> Playlists { get; set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NoTracks))] public partial Playlist? Selected { get; set; }
    public bool NoTracks => Selected is { Count: 0 };
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Info))] public partial IReadOnlyList<TrackRow> Rows { get; set; } = [];
    public string Info => Text.Summary(Rows);

    async partial void OnSelectedChanged(Playlist? value) => await Read();

    async Task Read()
    {
        int mine = ++reads;
        var p = Selected;
        var items = p == null ? [] : await Task.Run(() => app.Library.PlaylistItems(p.Id));
        if (mine == reads) Rows = TrackRow.Keep(Rows, items.Select((x, i) => new TrackRow(x.Path, app.Catalog.Track(x.Path), $"{i + 1}", itemId: x.Id)));
    }

    /// <param name="select">새로 만든 것처럼 골라 보일 재생목록</param>
    public async Task Refresh(IReadOnlyList<Playlist> all, long? select = null)
    {
        long? id = select ?? Selected?.Id;
        var before = Selected;
        if (!all.SequenceEqual(Playlists)) Playlists = all;
        Selected = all.FirstOrDefault(p => p.Id == id) ?? all.FirstOrDefault();
        if (Selected == before) await Read(); // 고른 것이 같으면 바뀜 알림이 오지 않는다
    }
}

// 즐겨찾기, 재생목록, 재생 기록을 바꾸고 화면에 다시 보인다.
public sealed partial class AppModel
{
    [ObservableProperty] public partial Favorites Favorites { get; set; } = new([], []);
    /// <summary>나중에 듣기에 담은 앨범. 하트와 같은 방법으로 화면에 알린다.</summary>
    [ObservableProperty] public partial Favorites LaterAlbums { get; set; } = new([], []);
    public IReadOnlyList<Playlist> Playlists => playlists.Playlists;

    int personalReads;

    async Task LoadPersonal(long? select = null)
    {
        int mine = ++personalReads;
        var (tracks, albumIds, laterIds, lists, played, often) = await Task.Run(() => (Library.FavoriteTracks(), Library.FavoriteAlbums(), Library.LaterAlbums(), Library.Playlists(), Library.History(), Library.OftenPlayed()));
        if (mine != personalReads && select == null) return;
        Favorites = new(tracks, albumIds);
        favorites.Rows = TrackRow.Keep(favorites.Rows, tracks.Select(p => new TrackRow(p, Catalog.Track(p))));
        favorites.Albums = albumIds.Select(Catalog.Album).OfType<Album>().ToArray();
        LaterAlbums = new([], laterIds);
        later.Albums = laterIds.Select(Catalog.Album).OfType<Album>().ToArray();
        history.Rows = TrackRow.Keep(history.Rows, played.Select(h => new TrackRow(h.Path, Catalog.Track(h.Path), note: Text.When(h.Played, DateTime.Now))));
        await playlists.Refresh(lists, select);
        home.Refresh(favorites.Albums, played, often);
    }

    async Task Change(Action change, long? select = null)
    {
        await Task.Run(change);
        await LoadPersonal(select);
    }

    /// <summary>모두 즐겨찾기에 있으면 빼고, 하나라도 없으면 모두 넣는다.</summary>
    public Task ToggleFavorite(IReadOnlyCollection<string> paths)
    {
        bool on = !paths.All(Favorites.Has);
        return Change(() => Library.SetFavorite(paths, on));
    }

    [RelayCommand]
    async Task ToggleFavoriteAlbum(Album album)
    {
        bool on = !Favorites.Has(album);
        await Change(() => Library.SetFavoriteAlbum(album.Id, on));
    }

    [RelayCommand]
    async Task ToggleLater(Album album)
    {
        bool on = !LaterAlbums.Has(album);
        await Change(() => Library.SetLater(album.Id, on));
        Notify(on ? $"'{album.Title}'을(를) 나중에 듣기에 담았습니다." : $"'{album.Title}'을(를) 나중에 듣기에서 뺐습니다.");
    }

    public async Task CreatePlaylist(string name, IReadOnlyCollection<string>? paths = null)
    {
        long id = 0;
        await Task.Run(() => { id = Library.CreatePlaylist(name); if (paths != null) Library.AddToPlaylist(id, paths); });
        await LoadPersonal(id);
        if (paths != null) Notify($"재생목록 \"{name}\"을(를) 만들고 {paths.Count:N0}곡을 넣었습니다.");
    }

    public async Task AddToPlaylist(Playlist list, IReadOnlyCollection<string> paths)
    {
        await Change(() => Library.AddToPlaylist(list.Id, paths));
        Notify($"재생목록 \"{list.Name}\"에 {paths.Count:N0}곡을 넣었습니다.");
    }

    public Task RenamePlaylist(Playlist list, string name) => Change(() => Library.RenamePlaylist(list.Id, name));
    public Task DeletePlaylist(Playlist list) => Change(() => Library.DeletePlaylist(list.Id));
    public Task RemoveFromPlaylist(IEnumerable<TrackRow> rows) { var ids = rows.Select(r => r.ItemId!.Value).ToArray(); return Change(() => Library.RemoveFromPlaylist(ids)); }

    /// <summary>고른 줄을 한 칸 위(-1)나 아래(+1)로 옮긴다. 대기열과 재생목록에서 쓴다.</summary>
    /// <returns>실제로 옮긴 줄이 있는지</returns>
    public async Task<bool> MoveRows(IReadOnlyList<TrackRow> all, IReadOnlyCollection<TrackRow> chosen, int by)
    {
        var order = all.ToList();
        foreach (var r in by < 0 ? chosen.OrderBy(order.IndexOf).ToArray() : chosen.OrderByDescending(order.IndexOf).ToArray())
        {
            int from = order.IndexOf(r), to = from + by;
            if (to < 0 || to >= order.Count || chosen.Contains(order[to])) continue; // 끝에 닿은 줄은 그대로 둔다
            (order[from], order[to]) = (order[to], order[from]);
            if (r.QueueId is { } id) Player.Move(id, to);
        }
        if (order.SequenceEqual(all)) return false;
        if (Page is PlaylistsPage { Selected: { } list } && all.All(r => r.ItemId != null))
        {
            var ids = order.Select(r => r.ItemId!.Value).ToArray();
            await Change(() => Library.OrderPlaylist(list.Id, ids));
        }
        return true;
    }

    public Task AddHistory(string path) => Change(() => Library.AddHistory(path));
    public Task ClearHistory() => Change(Library.ClearHistory);
}
