using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Music.Core.Classical;

/// <summary>
/// 제목마다 다른 표기를 한 가지 모양으로 바꾼다. 작품을 찾는 말(tools/Classical/works.txt)도 이 모양으로 적는다.
/// "Sinfonie Nr.9 D-Moll OP.125" → " symphony 9 d moll op125 "
/// </summary>
public static partial class Words
{
    public static string Normalize(string text)
    {
        var b = new StringBuilder(text.Length + 2).Append(' ');
        foreach (char c in text.Normalize(NormalizationForm.FormKD))
        {
            if (char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark && c is not ('\u3099' or '\u309A')) continue;
            if (c == 'ß') b.Append("ss");
            else if (c == 'ø' || c == 'Ø') b.Append('o');
            else if (c == 'ł' || c == 'Ł') b.Append('l');
            else b.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        }
        // 한글은 자모로 풀렸으므로 다시 모은다.
        string s = Spaces().Replace(b.Append(' ').ToString().Normalize(NormalizationForm.FormC), " ");
        s = Counted().Replace(s, " $1 ");
        s = Attached().Replace(s, "$1 $2");
        s = Number().Replace(s, " ");
        s = Catalogue().Replace(s, m => $" {(m.Groups[1].Value switch { "opus" or "opp" => "op", "kv" => "k", var x => x })}{m.Groups[2].Value}");
        foreach (var (find, name) in kinds) s = find.Replace(s, name);
        return Spaces().Replace(s, " ");
    }

    public static bool Has(string normalized, string phrase) => At(normalized, phrase) >= 0;
    /// <summary>찾는 말이 있는 자리. 낱말의 일부만 같은 것은 세지 않는다. 없으면 -1</summary>
    public static int At(string normalized, string phrase) => normalized.IndexOf($" {phrase} ", StringComparison.Ordinal);

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    // "제5번", "5번", "第7番"
    [GeneratedRegex(@"\s*(?:제|第)?\s*(\d+)\s*(?:번(?!\w)|番)")] private static partial Regex Counted();
    // "No5", "op61", "BWV988"
    [GeneratedRegex(@"(?<= )(op|opus|bwv|kv?|d|rv|s|no|nr|wab|fwv|woo)(\d+[a-z]?)(?= )")] private static partial Regex Attached();
    [GeneratedRegex(@" (?:no|nr|nos|num|numero|number|n) (?=\d)")] private static partial Regex Number();
    [GeneratedRegex(@" (op|opus|opp|bwv|kv?|d|rv|s|wab|fwv|woo) (\d+[a-z]?)(?= )")] private static partial Regex Catalogue();

    static (Regex, string) Kind(string name, string pattern) => (new($"(?<= )(?:{pattern})(?= )", RegexOptions.Compiled), name);

    // 여러 곡을 함께 가리키는 말("Symphonies Nos. 39, 40 & 41")은 따로 두어 한 곡으로 잘못 잇지 않는다.
    static readonly (Regex Find, string Name)[] kinds =
    [
        Kind("symphony", "symphony|symphonie|sinfonie|sinfonia|sym|symph|sympony|교향곡|シンフォニー|交響曲"),
        Kind("symphonies", "symphonien|sinfonien|sinfonias"),
        Kind("pianoconcerto", "(?:piano|klavier) ?(?:concerto|conc|konzert|concert)|concerto for (?:the )?(?:piano|fortepiano)(?: and orchestra)?|concerto pour piano|피아노 ?협주곡|ピアノ協奏曲"),
        Kind("pianoconcertos", "(?:piano|klavier) ?(?:concertos|concerti|konzerte)"),
        Kind("violinconcerto", "(?:violin|vionlin) ?(?:concerto|conc|konzert|concert)|concerto for violin(?: and orchestra)?|바이올린 ?협주곡|ヴァイオリン協奏曲"),
        Kind("violinconcertos", "violin ?(?:concertos|concerti|konzerte)"),
        Kind("celloconcerto", "cello ?(?:concerto|conc|konzert|concert)|concerto for cello(?: and orchestra)?|첼로 ?협주곡"),
        Kind("pianosonata", "(?:piano|klavier) ?(?:sonata|sonate|sonatl)|(?:sonata|sonate) for piano|피아노 ?소나타|ピアノ ?ソナタ"),
        Kind("violinsonata", "violin ?(?:sonata|sonate)|(?:sonata|sonate) for (?:violin and piano|piano and violin)|바이올린 ?소나타"),
        Kind("cellosonata", "(?:cello|violoncello) ?(?:sonata|sonate)|(?:sonata|sonate) for (?:cello and piano|piano and cello)|첼로 ?소나타"),
        Kind("cellosuite", "cello ?suite|suite for (?:solo )?cello|첼로 ?모음곡"),
        Kind("cellosuites", "cello ?suiten|cello suites|suites for (?:solo )?cello"),
        Kind("stringquartet", "string quartet|streichquartett|현악 ?(?:4|사)중주곡?"),
    ];
}
