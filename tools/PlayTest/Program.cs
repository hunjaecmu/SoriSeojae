// 재생 엔진을 실제 장치와 파일로 확인하는 콘솔 프로그램.
using System.Diagnostics;
using System.Text;
using Music.Core.Library;
using Music.Core.Playback;
using Decoder = Music.Core.Playback.Decoder;

Console.OutputEncoding = Encoding.UTF8;
var opt = args.Where(a => a.StartsWith("--")).ToHashSet();
var rest = args.Where(a => !a.StartsWith("--")).ToArray();
switch (rest.FirstOrDefault())
{
    case "devices":
        var outputs = new WasapiOutputFactory();
        foreach (var d in outputs.Devices())
            Console.WriteLine($"{(d.IsDefault ? "*" : " ")} {d.Name}  DSD 원본: {string.Join(", ", new[] { 1, 2, 4 }.Where(n => outputs.TakesDsd(d.Id, 176400 * n)).Select(n => $"DSD{64 * n}").DefaultIfEmpty("없음"))}");
        break;
    case "decode": Decode(rest[1], int.Parse(rest[2])); break;
    case "joins": Joins(rest[1], File.ReadAllLines(rest[2]), opt); break;
    case "scan": Scan(rest[1], rest[2]); break;
    case "search": Search(rest[1], string.Join(' ', rest[2..])); break;
    case "play": Play(rest[1], rest[2..], opt); break;
    default:
        Console.WriteLine("""
            devices                              소리 장치 목록
            play <장치> <파일..> [--shared]       재생 (space 일시정지, n 다음, p 이전, ←→ 10초 이동, ↑↓ 음량, q 끝)
            joins <장치> <목록.txt> [--shared|--dsd]  무음으로 곡마다 끝부분만 재생하며 이음매 확인
            scan <음악 폴더> <자료 폴더>          라이브러리를 만들고 요약
            search <자료 폴더> <검색어>           검색
            decode <폴더> <n>                    n 번째마다 한 파일씩 열기·위치 이동 확인
            """);
        break;
}

static string? Id(string name) => name == "-" ? null
    : new WasapiOutputFactory().Devices().First(d => d.Name.Contains(name, StringComparison.OrdinalIgnoreCase)).Id;

static void Scan(string music, string data)
{
    using var lib = new Library(data);
    if (lib.Folders().Count == 0) lib.AddFolder(music);
    var r = lib.Scan().GetAwaiter().GetResult();
    Console.WriteLine($"추가 {r.Added} 갱신 {r.Updated} 사라짐 {r.Missing} 건너뜀 {r.Skipped} 그대로 {r.Unchanged}, {r.Elapsed.TotalSeconds:F1}초, 동시 읽기 {TagReader.CanRunParallel}");
    foreach (var (p, why) in lib.Skipped()) Console.WriteLine($"  {why} | {p}");
    T Time<T>(string what, Func<T> f) { f(); var sw = Stopwatch.StartNew(); var x = f(); Console.WriteLine($"{what} {sw.Elapsed.TotalMilliseconds:F0}ms"); return x; }
    var albums = Time("앨범 목록", () => lib.Albums());
    var artists = Time("아티스트 목록", lib.Artists);
    var tracks = Time("곡 목록", lib.Tracks);
    foreach (var q in new[] { "봄", "사랑", "beethoven symphony", "이승환 좋은날", "a" }) { var s = Time($"검색 '{q}'", () => lib.Search(q)); Console.WriteLine($"   앨범 {s.Albums.Count} 아티스트 {s.Artists.Count} 곡 {s.Tracks.Count}"); }
    Console.WriteLine($"앨범 {albums.Count} (한 곡짜리 {albums.Count(a => a.Tracks == 1)}, 표지 없음 {albums.Count(a => a.Cover == null)}), 아티스트 {artists.Count}, 곡 {tracks.Count}");
}

static void Search(string data, string query)
{
    using var lib = new Library(data);
    var s = lib.Search(query, 12);
    foreach (var a in s.Albums) Console.WriteLine($"앨범     {a.Title} / {a.Artist} ({a.Date}) {a.Tracks}곡 {a.Quality}");
    foreach (var a in s.Artists) Console.WriteLine($"아티스트 {a.Name} 앨범 {a.Albums} 곡 {a.Tracks}");
    foreach (var a in s.Composers) Console.WriteLine($"작곡가   {a.Name} 곡 {a.Tracks}");
    foreach (var a in s.Tracks) Console.WriteLine($"곡       {a.Title} / {a.Artist} [{a.AlbumTitle}]");
}

static void Decode(string root, int every)
{
    string[] ext = [".flac", ".mp3", ".m4a", ".wma", ".wav", ".ogg", ".dsf", ".dff"];
    var files = Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true })
        .Where(f => ext.Contains(Path.GetExtension(f).ToLowerInvariant())).GroupBy(f => Path.GetExtension(f).ToLowerInvariant())
        .SelectMany(g => g.Count() < 200 ? g : g.Where((_, i) => i % every == 0)).ToArray();
    int ok = 0, bad = 0, trimmed = 0, wrong = 0;
    var sw = Stopwatch.StartNew();
    Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 6 }, f =>
    {
        try
        {
            using var d = Decoder.Open(f);
            if (d is TrimDecoder) Interlocked.Increment(ref trimmed);
            var b = new int[d.SampleRate * 2];
            if (d.Read(b) == 0) throw new InvalidDataException("소리 없음");
            // 같은 곳을 처음부터 읽은 것과 위치 이동으로 읽은 것을 비교한다.
            int from = d.SampleRate * 4, n;
            if (d.Length > from * 2)
            {
                d.Seek(0);
                var all = new List<int>();
                while (all.Count < (from + d.SampleRate) * 2 && (n = d.Read(b)) > 0) all.AddRange(b.AsSpan(0, n * 2));
                d.Seek(from);
                var part = new List<int>();
                while (part.Count < d.SampleRate && (n = d.Read(b)) > 0) part.AddRange(b.AsSpan(0, n * 2));
                // 0.25초 뒤 구간이 원본의 어디와 가장 비슷한지 ±50ms 안에서 찾는다.
                int at = d.SampleRate / 4, max = d.SampleRate / 20, best = max + 1;
                double least = double.MaxValue, energy = 0;
                for (int i = 0; i < 400; i++) energy += Math.Pow(part[(at + i) * 2], 2);
                for (int lag = -max; lag <= max; lag++)
                {
                    double e = 0;
                    for (int i = 0; i < 400 && e < least; i++) e += Math.Pow((double)part[(at + i) * 2] - all[(from + at + lag + i) * 2], 2);
                    if (e < least || (e == least && Math.Abs(lag) < Math.Abs(best))) { least = e; best = lag; }
                }
                double ms = Math.Abs(best) * 1000.0 / d.SampleRate;
                if (energy > 1e15 && (ms > 10 || least > energy * 0.05)) { Interlocked.Increment(ref wrong); Console.WriteLine($"이동 어긋남 {ms:F1}ms 다름 {least / energy:F2} {f}"); }
            }
            Interlocked.Increment(ref ok);
        }
        catch (Exception e) { Interlocked.Increment(ref bad); Console.WriteLine($"실패 {e.GetType().Name} {e.Message.Trim()} {f}"); }
    });
    Console.WriteLine($"열림 {ok}, 실패 {bad}, 이동 어긋남 {wrong}, 무음 자른 MP3 {trimmed}, {sw.Elapsed.TotalSeconds:F0}초");
}

static void Joins(string device, string[] files, HashSet<string> opt)
{
    using var p = new Player();
    int started = 0, failed = 0;
    p.TrackStarted += i => { started++; Console.WriteLine($"  시작 {Path.GetFileName(i.Path)}"); };
    p.TrackFailed += (i, e) => { failed++; Console.WriteLine($"  실패 {Path.GetFileName(i.Path)}: {e.Message.Trim()}"); };
    p.DeviceFailed += e => Console.WriteLine($"  장치 오류 {e.Message}");
    p.SetVolume(0);
    p.SetDsdNative(opt.Contains("--dsd"));
    p.SetOutput(Id(device), !opt.Contains("--shared"));
    p.Play(files);
    long seeked = 0;
    string format = "";
    var sw = Stopwatch.StartNew();
    while (sw.Elapsed.TotalSeconds < 100)
    {
        Thread.Sleep(30);
        var s = p.Status;
        if (s.State == PlayState.Stopped && started + failed >= files.Length) break;
        if (s.Device != null && format != (format = $"{s.Device} {s.SampleRate} {s.Format} {(s.Exclusive ? "독점" : "공유")}{(s.Dsd ? " DSD 원본" : "")}")) Console.WriteLine("  " + format);
        if (s.Item is { } i && i.Id != seeked && s.Duration.TotalSeconds > 6 && s.Position.TotalSeconds < 5) { seeked = i.Id; p.Seek(s.Duration - TimeSpan.FromSeconds(4)); }
    }
    Console.WriteLine($"  시작 {started}, 실패 {failed}, 버퍼 바닥 {p.Underruns}회, 상태 {p.Status.State}, {sw.Elapsed.TotalSeconds:F1}초");
}

static void Play(string device, string[] files, HashSet<string> opt)
{
    using var p = new Player();
    p.TrackFailed += (i, e) => Console.WriteLine($"\n실패 {i.Path}: {e.Message}");
    p.DeviceFailed += e => Console.WriteLine($"\n장치 오류: {e.Message}");
    p.SetOutput(Id(device), !opt.Contains("--shared"));
    p.SetVolume(0.7);
    p.SetDsdNative(opt.Contains("--dsd"));
    p.Play(files);
    while (true)
    {
        Thread.Sleep(100);
        var s = p.Status;
        Console.Write($"\r{s.State} {s.Position:m\\:ss}/{s.Duration:m\\:ss} {s.SampleRate} {s.Format} {(s.Exclusive ? "독점" : "공유")} 음량 {s.Volume:P0} {Path.GetFileName(s.Item?.Path)}          ");
        if (!Console.KeyAvailable) continue;
        switch (Console.ReadKey(true).Key)
        {
            case ConsoleKey.Spacebar: if (s.State == PlayState.Playing) p.Pause(); else p.Resume(); break;
            case ConsoleKey.N: p.Next(); break;
            case ConsoleKey.P: p.Previous(); break;
            case ConsoleKey.RightArrow: p.Seek(s.Position + TimeSpan.FromSeconds(10)); break;
            case ConsoleKey.LeftArrow: p.Seek(s.Position - TimeSpan.FromSeconds(10)); break;
            case ConsoleKey.UpArrow: p.SetVolume(s.Volume + 0.05); break;
            case ConsoleKey.DownArrow: p.SetVolume(s.Volume - 0.05); break;
            case ConsoleKey.Q: return;
        }
    }
}
