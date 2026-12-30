using System.Globalization;
using System.Text;

namespace Music.Core.Library;

public static class TextTools
{
    static readonly Encoding Latin1 = Encoding.GetEncoding("iso-8859-1", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    static readonly Encoding Cp949;

    static TextTools()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Cp949 = Encoding.GetEncoding(949, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    /// <summary>
    /// 한글(CP949)이나 UTF-8 로 적혔는데 서유럽 글자로 읽힌 태그를 되살린다("Âù¾ç" → "찬양").
    /// Beyoncé, Motörhead, flößt 같은 진짜 서유럽 글자는 그대로 둔다.
    /// </summary>
    public static string FixKorean(string s)
    {
        if (!s.Any(c => c >= 0x80)) return s;
        byte[] b;
        string d;
        try { b = Latin1.GetBytes(s); }
        catch (EncoderFallbackException) { return s; }
        try
        {
            // 우연히 올바른 UTF-8 이 되는 일은 드물다. 한자 한 글자만 나오면 우연으로 본다("Få»»en" 의 å»» → 廻).
            string u = Utf8.GetString(b);
            return u.Count(c => c >= 0x80) == 1 && u.Any(c => c is >= '\u4E00' and <= '\u9FFF') ? s : u;
        }
        catch (DecoderFallbackException) { }
        try { d = Cp949.GetString(b); }
        catch (DecoderFallbackException) { return s; }

        // 완성형(두 바이트 모두 0xA1 이상)이 확장 글자보다 많아야 한다. "Ángel" 같은 우연한 해석을 거른다.
        int full = 0, extended = 0, run = 0, longest = 0;
        for (int i = 0; i < b.Length; i++)
        {
            if (b[i] < 0x80) { run = 0; continue; }
            if (b[i] >= 0xA1 && b[i + 1] >= 0xA1) full++; else extended++;
            longest = Math.Max(longest, ++run);
            i++;
        }
        if (full <= extended) return s;
        if (d.Any(c => c is >= '가' and <= '힣')) return d;
        // 한글이 없으면 일본어·한자가 두 글자 이상 이어질 때만 바꾼다.
        return extended == 0 && longest >= 2 && d.Where(c => c >= 0x80).All(c => c is >= '\u2000' and <= '\u2BFF' or >= '\u3000' and <= '\u30FF' or >= '\u4E00' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF' or >= '\uFF00' and <= '\uFFEF') && d.Any(c => c is >= '\u3041' and <= '\u9FFF') ? d : s;
    }

    /// <summary>비교와 검색에 쓰는 모양. 대소문자, 띄어쓰기, 문장 부호, 서유럽 글자의 악센트를 무시한다.</summary>
    public static string Key(string s)
    {
        var b = new StringBuilder(s.Length);
        foreach (char c in s.Normalize(NormalizationForm.FormKD))
        {
            if (char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark && c is not ('\u3099' or '\u309A')) continue;
            if (char.IsLetterOrDigit(c) || c is '\u3099' or '\u309A' || char.IsSurrogate(c)) b.Append(char.ToLowerInvariant(c));
        }
        return b.Length > 0 ? b.ToString().Normalize(NormalizationForm.FormC) : s.Trim().ToLowerInvariant(); // "!!!" 같은 이름
    }

    /// <summary>검색어를 띄어쓰기로 나눠 각각 <see cref="Key"/> 모양으로 만든다.</summary>
    public static string[] Terms(string query) =>
        string.Concat(query.Select(c => Joined.GetValueOrDefault(c) ?? c.ToString())).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Key).Where(t => t.Length > 0).Distinct().ToArray();

    // 입력기는 이어 친 초성을 겹받침 한 글자로 묶기도 한다.
    static readonly Dictionary<char, string> Joined = new()
    {
        ['ㄳ'] = "ㄱㅅ", ['ㄵ'] = "ㄴㅈ", ['ㄶ'] = "ㄴㅎ", ['ㄺ'] = "ㄹㄱ", ['ㄻ'] = "ㄹㅁ", ['ㄼ'] = "ㄹㅂ", ['ㄽ'] = "ㄹㅅ", ['ㄾ'] = "ㄹㅌ", ['ㄿ'] = "ㄹㅍ", ['ㅀ'] = "ㄹㅎ", ['ㅄ'] = "ㅂㅅ",
    };

    const char FirstLead = '\u1100', LastLead = '\u1112'; // Key 를 거친 초성 ㄱ~ㅎ

    /// <summary>한글 음절의 초성. 아니면 그 글자 그대로</summary>
    static char Lead(char c) => c is >= '가' and <= '힣' ? (char)(FirstLead + (c - '가') / 588) : c;

    /// <summary>찾는 말에 초성만 적은 글자가 있는가. <see cref="Key"/>를 거친 말을 받는다.</summary>
    public static bool HasLead(string term) => term.Any(c => c is >= FirstLead and <= LastLead);

    /// <summary>찾는 말이 처음 나오는 자리(1부터). 없으면 0. 초성은 그 초성으로 시작하는 음절과도 맞는다("ㅇㅇ유" → "아이유").</summary>
    public static int Find(string text, string term)
    {
        for (int i = 0; i + term.Length <= text.Length; i++)
        {
            int k = 0;
            while (k < term.Length && (text[i + k] == term[k] || Lead(text[i + k]) == term[k])) k++;
            if (k == term.Length) return i + 1;
        }
        return 0;
    }

    /// <summary>목록에서 건너뛸 첫 글자. 한글은 초성(된소리는 예사소리와 함께), 로마자는 대문자, 나머지는 #</summary>
    public static string Initial(string? name)
    {
        char c = (name ?? "").Trim().Normalize(NormalizationForm.FormKD).FirstOrDefault();
        if (c is >= FirstLead and <= LastLead) return "ㄱㄱㄴㄷㄷㄹㅁㅂㅂㅅㅅㅇㅈㅈㅊㅋㅌㅍㅎ"[c - FirstLead].ToString();
        c = char.ToUpperInvariant(c);
        return c is >= 'A' and <= 'Z' ? c.ToString() : "#";
    }
}
