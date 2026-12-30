using CommunityToolkit.Mvvm.ComponentModel;
using Music.Core.Library;
using Library = Music.Core.Library.Library;

namespace Music.App.Models;

/// <summary>폴더 나무의 한 마디</summary>
public sealed partial class FolderNode(string path, string name) : ObservableObject
{
    readonly List<FolderNode> children = [];
    readonly List<Track> tracks = [];

    public string Path => path;
    public string Name => name;
    public IReadOnlyList<FolderNode> Children => children;
    /// <summary>하위 폴더까지 합친 곡 수</summary>
    public int Count { get; private set; }
    [ObservableProperty] public partial bool IsExpanded { get; set; }
    [ObservableProperty] public partial bool IsSelected { get; set; }
    public override string ToString() => name;

    /// <summary>이 폴더의 곡 다음에 하위 폴더의 곡이 온다.</summary>
    public IEnumerable<Track> All => tracks.Concat(children.SelectMany(c => c.All));
    public IEnumerable<FolderNode> Nodes => children.SelectMany(c => c.Nodes).Prepend(this);

    public static IReadOnlyList<FolderNode> Build(IEnumerable<string> roots, IEnumerable<Track> tracks)
    {
        var nodes = new Dictionary<string, FolderNode>(StringComparer.OrdinalIgnoreCase);
        var top = roots.Select(r => nodes[r] = new FolderNode(r, r)).ToArray();
        FolderNode? At(string? dir)
        {
            if (string.IsNullOrEmpty(dir)) return null;
            if (nodes.TryGetValue(dir, out var n)) return n;
            // 드라이브 전체를 등록하면 폴더 이름이 "E:\" 처럼 끝난다. 부모를 차례로 찾으면 그것도 맞는다.
            if (At(System.IO.Path.GetDirectoryName(dir)) is not { } parent) return null;
            parent.children.Add(n = nodes[dir] = new FolderNode(dir, System.IO.Path.GetFileName(dir)));
            return n;
        }
        foreach (var t in tracks) At(System.IO.Path.GetDirectoryName(t.Path))?.tracks.Add(t);
        foreach (var n in top) n.Finish();
        return top;
    }

    void Finish()
    {
        children.Sort((a, b) => Library.Korean.Compare(a.Name, b.Name));
        tracks.Sort((a, b) => Library.Korean.Compare(System.IO.Path.GetFileName(a.Path), System.IO.Path.GetFileName(b.Path)));
        foreach (var c in children) c.Finish();
        Count = tracks.Count + children.Sum(c => c.Count);
    }
}

public sealed partial class FoldersPage(AppModel app) : ObservableObject, IRows
{
    public AppModel App => app;
    [ObservableProperty] public partial IReadOnlyList<FolderNode> Roots { get; set; } = [];
    [ObservableProperty] public partial FolderNode? Selected { get; set; }
    [ObservableProperty] public partial IReadOnlyList<TrackRow> Rows { get; set; } = [];

    partial void OnSelectedChanged(FolderNode? value) => Rows = value?.All.Select(t => new TrackRow(t)).ToArray() ?? [];

    /// <summary>새로 읽어도 펼친 폴더와 고른 폴더는 그대로 둔다.</summary>
    public void Refresh(IReadOnlyList<FolderNode> roots)
    {
        bool first = Roots.Count == 0;
        var open = Roots.SelectMany(r => r.Nodes).Where(n => n.IsExpanded).Select(n => n.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string? chosen = Selected?.Path;
        var all = roots.SelectMany(r => r.Nodes).ToArray();
        foreach (var n in all) n.IsExpanded = first ? roots.Contains(n) : open.Contains(n.Path);
        var now = all.FirstOrDefault(n => n.Path.Equals(chosen, StringComparison.OrdinalIgnoreCase)) ?? (roots.Count > 0 ? roots[0] : null);
        if (now != null) now.IsSelected = true;
        Roots = roots;
        Selected = now;
    }
}
