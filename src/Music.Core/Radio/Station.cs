using System.Text.Json;

namespace Music.Core.Radio;

/// <param name="Id">직접 넣은 방송의 번호. 프로그램에 든 방송이면 null</param>
/// <param name="Schedule">편성표의 이름(<see cref="Schedules"/>). 모르면 null</param>
public sealed record Station(string Name, string Group, string Region, string Url, long? Id = null, string? Schedule = null)
{
    public const string Mine = "직접 넣은 방송";

    static readonly Lazy<Station[]> known = new(() =>
    {
        using var s = typeof(Station).Assembly.GetManifestResourceStream("stations.json")!;
        return JsonSerializer.Deserialize<Station[]>(s, JsonSerializerOptions.Web)!;
    });

    /// <summary>프로그램에 든 방송. 퍼블릭 도메인인 Radio Browser 에서 고르고 소리가 나는지 확인했다(tools/Radio/build.py).</summary>
    public static IReadOnlyList<Station> Known => known.Value;

    /// <summary>사람이 적은 주소를 다듬는다. 방송 주소가 될 수 없으면 null</summary>
    public static string? Address(string text)
    {
        text = text.Trim();
        if (text.Length > 0 && !text.Contains("://")) text = "http://" + text;
        return RadioDecoder.Is(text) && !text.Any(char.IsWhiteSpace) && Uri.TryCreate(text, UriKind.Absolute, out var u) && u.Host.Length > 0 ? u.AbsoluteUri : null;
    }
}
