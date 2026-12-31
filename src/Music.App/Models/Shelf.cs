using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Music.Core.Library;

namespace Music.App.Models;

/// <summary>유럽 클래식과 대중음악의 앨범 칸. 앨범을 누르면 소개 글을 그대로 둔 채 그 아래에 곡을 펼치고 재생한다.</summary>
public sealed partial class Shelf(AppModel app) : ObservableObject
{
    int runs;

    /// <summary>펼친 앨범. 없으면 null</summary>
    [ObservableProperty] public partial AlbumPage? Opened { get; set; }

    [RelayCommand]
    async Task Open(Album album)
    {
        if (!await Show(album)) return;
        var rows = Opened!.Rows;
        // 듣고 있는 앨범을 다시 누르면 처음으로 돌리지 않는다.
        bool same = !app.Bar.Live && app.Player.Queue.Order.Select(q => q.Path).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(rows.Select(r => r.Path));
        if (!same) app.Play(rows, 0);
        else if (!app.Bar.IsPlaying) app.Player.Resume();
    }

    /// <summary>재생하지 않고 펼치기만 한다. 라이브러리를 새로 읽은 뒤에도 쓴다.</summary>
    public async Task<bool> Show(Album album)
    {
        int mine = ++runs;
        var list = await Task.Run(() => app.Library.AlbumTracks(album.Id));
        if (mine != runs) return false; // 그 사이 다른 것을 골랐다
        Opened = list.Count == 0 ? null : new(app, album, list, []);
        if (list.Count == 0) app.Notify("이 앨범의 파일을 찾지 못했습니다.");
        return list.Count > 0;
    }

    [RelayCommand] public void Close() { ++runs; Opened = null; }
}
