using System.Text.Json;

namespace Music.Core.Classical;

/// <summary>위키백과에서 가져온 설명</summary>
/// <param name="Lang">문서의 언어. "ko" 가 아니면 그 언어의 문서를 번역한 것이다.</param>
/// <param name="Revision">가져온 판의 번호. 누가 썼는지는 이 판의 역사에 남아 있다.</param>
public sealed record Article(string Lang, string Title, long Revision, string Text)
{
    public string Url => $"https://{Lang}.wikipedia.org/w/index.php?title={Uri.EscapeDataString(Title.Replace(' ', '_'))}&oldid={Revision}";
}

public sealed record Composer(string Key, string Era, string Name, string Life, string[] Words, string[] Not, Article? Article);
public sealed record Work(string Id, string Composer, int Year, string Title, string[] Words, Article? Article);
/// <summary>연주자, 지휘자, 악단</summary>
public sealed record Performer(string Name, string[] Words, Article? Article);

/// <summary>프로그램에 담긴 클래식 안내. tools/Classical 의 스크립트가 만든다.</summary>
public sealed class Guide
{
    static readonly Lazy<Guide> built = new(() =>
    {
        using var s = typeof(Guide).Assembly.GetManifestResourceStream("classical.json")!;
        return JsonSerializer.Deserialize<Guide>(s, JsonSerializerOptions.Web)!;
    });
    public static Guide Default => built.Value;

    /// <summary>자료를 가져온 날</summary>
    public required string Made { get; init; }
    public required Composer[] Composers { get; init; }
    public required Work[] Works { get; init; }
    public required Performer[] Performers { get; init; }

    Dictionary<string, Work>? byId;
    public Work? Work(string? id) => id == null ? null : (byId ??= Works.ToDictionary(w => w.Id)).GetValueOrDefault(id);
    public Composer Of(Work w) => Composers.First(c => c.Key == w.Composer);
}
