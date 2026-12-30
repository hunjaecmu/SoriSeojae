using System.Reflection;
using System.Text.RegularExpressions;
using Music.Core.Playback;

namespace Music.Core.Library;

public enum Quality { Lossy, Lossless, HiRes }

/// <summary>파일 하나에서 읽어 정리한 태그.</summary>
public sealed record TrackTags
{
    public required string Path { get; init; }
    public required string Title { get; init; }
    public string[] Artists { get; init; } = [];
    public string[] AlbumArtists { get; init; } = [];
    public string? Album { get; init; }
    public string[] Genres { get; init; } = [];
    public string[] Composers { get; init; } = [];
    /// <summary>"2023" 또는 "2023-05-01"</summary>
    public string? Date { get; init; }
    public int Track { get; init; }
    public int Disc { get; init; }
    public long DurationMs { get; init; }
    public int SampleRate { get; init; }
    public int Bits { get; init; }
    public int Bitrate { get; init; }
    public string Codec { get; init; } = "";
    /// <summary>태그를 읽지 못해 파일 이름만 쓴 이유</summary>
    public string? Warning { get; init; }

    public Quality Quality => Codec is "DSD" ? Quality.HiRes : Codec is not ("FLAC" or "WAV") ? Quality.Lossy : Bits > 16 || SampleRate > 48000 ? Quality.HiRes : Quality.Lossless;
}

/// <summary>음악 파일의 태그를 읽는다. 파일은 절대 바꾸지 않는다.</summary>
public static partial class TagReader
{
    /// <summary>정리 규칙이 바뀌면 올린다. 다음에 훑을 때 모든 파일을 다시 읽는다.</summary>
    public const int Rules = 2;

    // "정하지 않음"을 뜻하는 값. 255 는 옛 MP3 태그의 빈 번호다.
    static readonly HashSet<string> noGenre = new(["255", "Unknown", "Unknown Genre", "알 수 없음"], StringComparer.OrdinalIgnoreCase);

    static readonly string[] extensions = [".flac", ".mp3", ".m4a", ".wav", ".wma", ".ogg", ".oga", ".dsf", ".dff"];
    public static bool IsMusic(string path) => extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    static readonly Lazy<bool> prepared = new(Prepare);

    /// <summary>여러 파일을 동시에 읽어도 되는지. 아니면 한 번에 하나씩 읽어야 한다.</summary>
    public static bool CanRunParallel => prepared.Value;

    /// <summary>
    /// ATL 8.2.0 은 표 셋(코덱 이름, 파일 형식과 코덱의 짝, WMA 항목)을 처음 쓰일 때 채우는데 여러 스레드가 동시에 채우면 표가 깨져 뒤의 파일이 계속 실패한다.
    /// 한 스레드에서 모두 채워 두면 그 뒤로는 읽기만 하므로 안전하다.
    /// </summary>
    static bool Prepare()
    {
        ATL.Settings.OutputStacktracesToConsole = false;
        try
        {
            var atl = typeof(ATL.Track).Assembly;
            var registry = atl.GetType("ATL.Registries.FormatRegistry", true)!;
            var get = registry.GetMethod("GetFormat", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var resource = registry.GetField("resourcePath", BindingFlags.Instance | BindingFlags.NonPublic)!;
            int filled = 0;
            var formats = new List<ATL.Format>();
            foreach (var type in atl.GetTypes().Where(t => t.BaseType == registry))
            {
                const BindingFlags any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                object? one = type.GetProperties(any).FirstOrDefault(p => p.PropertyType == type)?.GetValue(null)
                    ?? type.GetFields(any).FirstOrDefault(f => f.FieldType == type)?.GetValue(null)
                    ?? type.GetMethods(any).FirstOrDefault(m => m.ReturnType == type && m.GetParameters().Length == 0)?.Invoke(null, null);
                if (one == null) return false;
                using var reader = new StreamReader(atl.GetManifestResourceStream((string)resource.GetValue(one)!)!);
                while (reader.ReadLine() is { } line)
                {
                    var p = line.Split(',');
                    if (p.Length < 3 || !short.TryParse(p[0], out short main) || !byte.TryParse(p[1], out byte sub)) continue;
                    formats.Add((ATL.Format)get.Invoke(one, [main, sub])!);
                    filled++;
                }
            }

            var factory = atl.GetType("ATL.AudioData.AudioDataIOFactory", true)!;
            object f = factory.GetMethod("GetInstance", BindingFlags.Static | BindingFlags.Public)!.Invoke(null, null)!;
            var combine = factory.GetMethod("GetAudioFormatInstance")!;
            formats.Add(ATL.Format.UNKNOWN_FORMAT);
            // 확장자와 실제 내용이 다른 파일도 있으므로 모든 파일 형식과 코덱의 짝을 채운다.
            var byExtension = (System.Collections.IDictionary)Field(factory, "formatListByExt").GetValue(f)!;
            foreach (var container in byExtension.Values.Cast<System.Collections.IEnumerable>().SelectMany(x => x.Cast<ATL.Format>()).OfType<ATL.AudioFormat>().Distinct().ToArray())
                foreach (var x in formats) combine.Invoke(f, [container, x]);

            var wma = atl.GetType("ATL.AudioData.IO.WMA", true)!;
            wma.GetMethod("generateLowerMappings", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null);
            return filled > 0;
        }
        catch (Exception)
        {
            return false; // 라이브러리 안쪽이 바뀌었으면 느리더라도 하나씩 읽는다
        }

        static FieldInfo Field(Type? t, string name)
        {
            for (; t != null; t = t.BaseType)
                if (t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) is { } x) return x;
            throw new MissingFieldException(name);
        }
    }

    /// <summary>재생할 수 없는 파일이면 예외를 던진다.</summary>
    public static TrackTags Read(string path)
    {
        _ = prepared.Value;
        if (Path.GetExtension(path).Equals(".dff", StringComparison.OrdinalIgnoreCase)) return FromDsd(path);
        ATL.Track t;
        try { t = new ATL.Track(path); }
        catch (Exception e) when (e is not (FileNotFoundException or UnauthorizedAccessException))
        {
            // 태그만 망가진 파일일 수 있다. 소리가 열리면 파일 이름으로 넣는다.
            using var d = Decoder.Open(path);
            return FromName(path) with { DurationMs = d.Length * 1000 / d.SampleRate, SampleRate = d.SampleRate, Codec = Path.GetExtension(path)[1..].ToUpperInvariant(), Warning = "태그를 읽지 못해 파일 이름으로 넣음" };
        }
        if (Path.GetExtension(path).Equals(".dsf", StringComparison.OrdinalIgnoreCase)) FromDsd(path); // 소리 부분이 망가졌으면 여기서 걸러진다
        if (t.DurationMs <= 0) throw new InvalidDataException("소리가 없는 파일");

        var name = FromName(path);
        // ATL 은 제목이 없으면 파일 이름을 준다.
        string? title = One(t.Title);
        bool named = title == null || title == Path.GetFileNameWithoutExtension(path).Trim() || Meaningless().IsMatch(title);
        return new TrackTags
        {
            Path = path,
            Title = named ? name.Title : title!,
            Artists = Many(t.Artist),
            AlbumArtists = Many(t.AlbumArtist),
            Album = One(t.Album),
            Genres = Many(t.Genre).Where(g => !noGenre.Contains(g)).ToArray(),
            Composers = Many(t.Composer),
            Date = DateOf(t),
            Track = t.TrackNumber is > 0 and < 10000 ? t.TrackNumber.Value : name.Track,
            Disc = t.DiscNumber is > 0 and < 1000 ? t.DiscNumber.Value : DiscFolder(Path.GetDirectoryName(path)!) ?? 0,
            DurationMs = (long)t.DurationMs,
            SampleRate = (int)t.SampleRate,
            Bits = Math.Max(0, t.BitDepth),
            Bitrate = t.Bitrate,
            Codec = CodecOf(t.AudioFormat.ShortName),
        };
    }

    /// <summary>DFF 에는 널리 쓰는 태그가 없다. 파일과 폴더 이름만 쓴다.</summary>
    static TrackTags FromDsd(string path)
    {
        using var d = DsdFile.TryOpen(path) ?? throw new InvalidDataException("지원하지 않는 DSD 형식입니다.");
        if (d.Length == 0) throw new InvalidDataException("소리가 없는 파일");
        string folder = Path.GetDirectoryName(path)!;
        int? disc = DiscFolder(folder);
        return FromName(path) with
        {
            Album = One(Path.GetFileName(disc == null ? folder : Path.GetDirectoryName(folder))), Disc = disc ?? 0,
            DurationMs = d.Length * 8000 / d.Rate, SampleRate = d.Rate, Bits = 1, Bitrate = (int)((long)d.Rate * d.Channels / 1000), Codec = "DSD",
        };
    }

    public static TrackTags FromName(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path).Normalize().Trim();
        var m = NumberPrefix().Match(name);
        return new TrackTags { Path = path, Title = m.Success ? m.Groups[2].Value : name, Track = m.Success ? int.Parse(m.Groups[1].Value) : 0 };
    }

    /// <summary>"CD1", "Disc 2" 같은 폴더면 그 번호</summary>
    public static int? DiscFolder(string folder) =>
        DiscName().Match(Path.GetFileName(folder)) is { Success: true } m ? int.Parse(m.Groups[1].Value) : null;

    /// <summary>표지로 쓸 그림. 앞표지를 먼저 고른다.</summary>
    public static byte[]? ReadPicture(string path)
    {
        _ = prepared.Value;
        var all = new ATL.Track(path).EmbeddedPictures;
        return (all.FirstOrDefault(p => p.PicType == ATL.PictureInfo.PIC_TYPE.Front) ?? all.FirstOrDefault())?.PictureData;
    }

    static string? One(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = TextTools.FixKorean(s).Replace('\0', ' ').Normalize().Trim();
        return s.Length == 0 ? null : s;
    }

    static string[] Many(string? s) => s == null ? [] : s.Split([';' /* ATL 이 여러 값을 잇는 글자 */, '\0'], StringSplitOptions.RemoveEmptyEntries)
        .Select(One).OfType<string>().DistinctBy(TextTools.Key).ToArray();

    static string? DateOf(ATL.Track t)
    {
        if (t.Date is not { } d || d.Year < 1000) return null;
        return d is { Month: 1, Day: 1 } ? d.ToString("yyyy") : d.ToString("yyyy-MM-dd"); // 1월 1일은 대개 연도만 적은 것
    }

    static string CodecOf(string s) => s switch
    {
        "MPEG" => "MP3",
        _ when s.StartsWith("DSD") || s.StartsWith("DSF") => "DSD",
        _ when s.StartsWith("MPEG-4") => s.Contains("ALAC", StringComparison.OrdinalIgnoreCase) ? "ALAC" : "AAC",
        _ when s.StartsWith("WAV") => "WAV",
        _ when s.StartsWith("OGG") => "OGG",
        _ => s,
    };

    // 구분 글자 없이 띄어쓰기만 있으면 "01 곡"처럼 0 으로 시작할 때만 번호로 본다("7 rings" 는 제목).
    [GeneratedRegex(@"^(\d{1,3}(?=\s*[\-_)]|\s*\.(?!\d))|0\d{1,2}(?=\s))[\s.\-_)]+(\S.*)$")] private static partial Regex NumberPrefix();
    [GeneratedRegex(@"^(?:track|audio ?track|트랙)\s*\d+$", RegexOptions.IgnoreCase)] private static partial Regex Meaningless();
    [GeneratedRegex(@"^(?:cd|disc|disk|디스크)\s*[-_#.]?\s*(\d{1,2})\b", RegexOptions.IgnoreCase)] private static partial Regex DiscName();
}
