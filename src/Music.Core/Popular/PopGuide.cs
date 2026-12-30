using System.Text.Json;
using Music.Core.Classical;
using Music.Core.Library;

namespace Music.Core.Popular;

/// <summary>갈래를 대표하는 가수. 글은 담지 않고 위키백과의 문서 이름만 적어 둔다.</summary>
/// <param name="Words">라이브러리에 적힐 다른 이름</param>
public sealed record PopArtist(string Name, string? Ko, string? En, string[] Words);
public sealed record Genre(string Key, string Group, string Name, string Years, Article? Article, PopArtist[] Artists);

/// <summary>프로그램에 담긴 대중음악 안내. tools/Popular 의 스크립트가 만든다.</summary>
public sealed class PopGuide
{
    static readonly Lazy<PopGuide> built = new(() =>
    {
        using var s = typeof(PopGuide).Assembly.GetManifestResourceStream("popular.json")!;
        return JsonSerializer.Deserialize<PopGuide>(s, JsonSerializerOptions.Web)!;
    });
    public static PopGuide Default => built.Value;

    public required Genre[] Genres { get; init; }

    /// <summary>라이브러리에 적혀 있을 이름. 이름이 통째로 같아야 한다.</summary>
    public static IEnumerable<string> Keys(PopArtist a) => new[] { a.Name, Bare(a.Ko), Bare(a.En) }.Concat(a.Words).OfType<string>().Select(TextTools.Key).Distinct();

    static string? Bare(string? title) => title?.Split(" (")[0];

    ILookup<string, (Genre Genre, PopArtist Artist)>? byName;
    /// <summary>그 이름의 가수가 든 갈래</summary>
    public IEnumerable<(Genre Genre, PopArtist Artist)> Find(string name) => (byName ??= Genres.SelectMany(g => g.Artists.SelectMany(a => Keys(a).Select(k => (k, (g, a))))).ToLookup(x => x.k, x => x.Item2))[TextTools.Key(name)];
}
