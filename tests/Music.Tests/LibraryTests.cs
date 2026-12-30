using Music.Core.Library;
using Music.Core.Playback;
using Lib = Music.Core.Library.Library;

namespace Music.Tests;

public class TextTests
{
    [Fact]
    public void 오류를_알아들을_말로_바꾼다()
    {
        static Exception Hr(uint code) => System.Runtime.InteropServices.Marshal.GetExceptionForHR(unchecked((int)code))!;
        Assert.Equal("지원하지 않는 형식이거나 손상된 파일", Music.Core.Errors.Text(Hr(0xC00D36C4)));
        Assert.Equal("다른 프로그램이 이 장치를 독점하고 있음", Music.Core.Errors.Text(new AggregateException(Hr(0x8889000A))));
        Assert.Equal("다른 프로그램이 쓰고 있음", Music.Core.Errors.Text(new IOException("in use", unchecked((int)0x80070020))));
        Assert.Equal("열거나 쓸 권한이 없음", Music.Core.Errors.Text(new UnauthorizedAccessException()));
        Assert.Equal("라이브러리 파일이 손상됨", Music.Core.Errors.Text(new Microsoft.Data.Sqlite.SqliteException("malformed", 11)));
        Assert.Equal("소리가 없는 파일", Music.Core.Errors.Text(new InvalidDataException("소리가 없는 파일")));
        Assert.Equal("알 수 없는 문제 0x80131509", Music.Core.Errors.Text(new InvalidOperationException("Sequence contains no elements")));
    }

    [Theory]
    [InlineData("Âù¾ç", "찬양")] [InlineData("³Ú", "넬")] [InlineData("ÆÀ (TIM)", "팀 (TIM)")] [InlineData("5Áý  - air", "5집  - air")]
    [InlineData("°\u00adµ¿È\u00ad", "강동화")] [InlineData("«ì«Ù«Ã««", "レベッカ")] [InlineData("«Ó«Ð¡Ú«í«Ã«¯", "ビバ★ロック")] [InlineData("ê°\u0095ì¤\u0080ë¯¼", "강준민")] [InlineData("BeyoncÃ©", "Beyoncé")]
    public void 깨진_글자를_되살린다(string bad, string good) => Assert.Equal(good, TextTools.FixKorean(bad));

    [Theory]
    [InlineData("Beyoncé")] [InlineData("Motörhead")] [InlineData("Sigur Rós")] [InlineData("Ángel")] [InlineData("Århus")] [InlineData("Flößt, mein Heiland, flößt")]
    [InlineData("Années de pèlerinage: Première année")] [InlineData("찬양")] [InlineData("宇多田ヒカル")] [InlineData("AC/DC")] [InlineData("zu Få»»en")] [InlineData("")]
    public void 멀쩡한_글자는_그대로(string s) => Assert.Equal(s, TextTools.FixKorean(s));

    [Theory]
    [InlineData("Beyoncé", "beyonce")] [InlineData("좋은 날", "좋은날")] [InlineData("HUNTR/X", "huntrx")] [InlineData("!!!", "!!!")] [InlineData("ＡＢＣ", "abc")]
    public void 비교용_모양(string s, string key) => Assert.Equal(key, TextTools.Key(s));

    [Theory]
    [InlineData("아이유", "ㅇㅇㅇ", 1)] [InlineData("아이유", "ㅇㅇ유", 1)] [InlineData("좋은 날", "ㅇㄴ", 2)] [InlineData("아이유", "ㅇㄱ", 0)] [InlineData("아이유", "ㅇㅇㅇㅇ", 0)]
    [InlineData("감사", "ㄳ", 1)] [InlineData("빨간 맛", "ㅃㄱㅁ", 1)] [InlineData("ㅋㅋㅋ", "ㅋㅋ", 1)] [InlineData("Real 나얼", "real ㄴㅇ", 0)] [InlineData("Beyoncé", "ㅂ", 0)]
    public void 초성으로_찾는다(string text, string query, int at) => Assert.Equal(at, TextTools.Terms(query).Select(t => TextTools.Find(TextTools.Key(text), t)).Aggregate((a, b) => a == b ? a : 0));

    [Theory]
    [InlineData("아이유", "ㅇ")] [InlineData("빅뱅", "ㅂ")] [InlineData("까만 안경", "ㄱ")] [InlineData("씨스타", "ㅅ")] [InlineData("adele", "A")] [InlineData("Édith Piaf", "E")] [InlineData(" ㅋㅋ", "ㅋ")]
    [InlineData("2NE1", "#")] [InlineData("(여자)아이들", "#")] [InlineData("宇多田ヒカル", "#")] [InlineData("", "#")] [InlineData(null, "#")]
    public void 건너뛸_첫_글자(string? name, string letter) => Assert.Equal(letter, TextTools.Initial(name));

    [Theory]
    [InlineData("01. 무적전설", "무적전설", 1)] [InlineData("03 - Uno", "Uno", 3)] [InlineData("02 The Palpitation", "The Palpitation", 2)] [InlineData("07_곡", "곡", 7)]
    [InlineData("7 rings", "7 rings", 0)] [InlineData("2.0", "2.0", 0)] [InlineData("1979", "1979", 0)] [InlineData("24 Hours", "24 Hours", 0)] [InlineData("100% 순정", "100% 순정", 0)]
    public void 파일_이름에서_번호를_뗀다(string file, string title, int n)
    {
        var t = TagReader.FromName($@"C:\a\{file}.mp3");
        Assert.Equal((title, n), (t.Title, t.Track));
    }

    // 거짓이면 ATL 안쪽이 바뀌어 미리 채우기가 실패한 것이다. 느려질 뿐 틀리지는 않지만 TagReader.Prepare 를 고쳐야 한다.
    [Fact] public void 태그를_동시에_읽을_준비가_된다() => Assert.True(TagReader.CanRunParallel);

    static (string, string) Key(string path, string? album = null, params string[] aa) => AlbumRules.Album(new() { Path = path, Title = "x", Album = album, AlbumArtists = aa });

    [Fact]
    public void 앨범_묶기_규칙()
    {
        Assert.Equal(Key(@"C:\a\1.mp3", "Best", "가", "나").Item1, Key(@"D:\b\1.mp3", "best ", "나", "가").Item1);
        Assert.NotEqual(Key(@"C:\a\1.mp3", "Best", "가").Item1, Key(@"C:\a\1.mp3", "Best", "나").Item1);
        Assert.Equal(Key(@"C:\a\CD1\1.mp3", "Best").Item1, Key(@"C:\a\CD 2\1.mp3", "Best").Item1);
        Assert.NotEqual(Key(@"C:\a\1.mp3", "Best").Item1, Key(@"C:\b\1.mp3", "Best").Item1);
        Assert.Equal("앨범폴더", Key(@"C:\앨범폴더\Disc2\1.mp3").Item2);
    }
}

public sealed class LibraryTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("music-lib-").FullName;
    readonly string music;
    Lib lib;

    public LibraryTests() { music = Directory.CreateDirectory(Path.Combine(root, "음악")).FullName; lib = new Lib(Path.Combine(root, "data")); }
    public void Dispose() { lib.Dispose(); Directory.Delete(root, true); }

    static readonly byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    string Song(string path, string? title = null, string? artist = null, string? album = null, string? aa = null, int n = 0, int bits = 16, bool cover = false, string? composer = null, string? genre = null, int year = 0)
    {
        path = Path.GetFullPath(Path.Combine(music, path));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Wav.Write(path, 44100, bits, 2, 4410, (i, _) => Math.Sin(i * 0.05) * 0.3);
        if (title == null && artist == null && album == null && !cover) return path;
        var t = new ATL.Track(path);
        if (title != null) t.Title = title;
        if (artist != null) t.Artist = artist;
        if (album != null) t.Album = album;
        if (aa != null) t.AlbumArtist = aa;
        if (composer != null) t.Composer = composer;
        if (genre != null) t.Genre = genre;
        if (n > 0) t.TrackNumber = n;
        if (year > 0) t.Year = year;
        if (cover) t.EmbeddedPictures.Add(ATL.PictureInfo.fromBinaryData(png, ATL.PictureInfo.PIC_TYPE.Front));
        Assert.True(t.Save());
        return path;
    }

    async Task<ScanResult> Scan() { if (lib.Folders().Count == 0) lib.AddFolder(music); return await lib.Scan(cancel: TestContext.Current.CancellationToken); }

    [Fact]
    public async Task 처음_훑고_다시_훑으면_바뀐_것만_읽는다()
    {
        var a = Song("앨범/1.wav", "봄", "아이유", "꽃", "아이유", 1, year: 2017);
        Song("앨범/2.wav", "여름", "아이유", "꽃", "아이유", 2);
        File.WriteAllText(Path.Combine(music, "앨범", "메모.txt"), "x");
        Assert.Equal((2, 0, 0), ((await Scan()) is var r) ? (r.Added, r.Updated, r.Skipped) : default);
        var album = Assert.Single(lib.Albums());
        Assert.Equal(("꽃", "아이유", "2017", 2, Quality.Lossless), (album.Title, album.Artist, album.Date, album.Tracks, album.Quality));
        Assert.Equal(["봄", "여름"], lib.AlbumTracks(album.Id).Select(t => t.Title));

        r = await Scan();
        Assert.Equal((0, 0, 0, 2), (r.Added, r.Updated, r.Missing, r.Unchanged));

        long id = lib.AlbumTracks(album.Id)[0].Id;
        var t = new ATL.Track(a) { Title = "가을" };
        t.Save();
        File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddMinutes(1));
        r = await Scan();
        Assert.Equal((0, 1, 1), (r.Added, r.Updated, r.Unchanged));
        Assert.Equal((id, "가을"), lib.AlbumTracks(album.Id).Select(x => (x.Id, x.Title)).First());
    }

    [Fact]
    public async Task 음악_파일과_폴더를_바꾸지_않는다()
    {
        Song("a/1.wav", "봄", "아이유", "꽃", cover: true);
        Song("a/2.wav");
        var before = Snapshot();
        await Scan();
        lib.RemoveFolder(lib.Folders()[0].Id);
        Assert.Equal(before, Snapshot());
        Assert.Empty(lib.Albums());
        string[] Snapshot() => Directory.GetFileSystemEntries(music, "*", SearchOption.AllDirectories).Order()
            .Select(f => $"{f} {File.GetLastWriteTimeUtc(f).Ticks} {(File.Exists(f) ? Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(File.ReadAllBytes(f))) : "")}").ToArray();
    }

    [Fact]
    public async Task 사라진_곡은_숨기고_돌아오면_같은_번호로_되살린다()
    {
        var a = Song("a/1.wav", "봄", "아이유", "꽃");
        await Scan();
        long id = lib.Tracks()[0].Id;
        File.Move(a, a + ".bak");
        Assert.Equal(1, (await Scan()).Missing);
        Assert.Empty(lib.Tracks());
        Assert.Empty(lib.Albums());
        File.Move(a + ".bak", a);
        await Scan();
        Assert.Equal(id, lib.Tracks()[0].Id);
        Assert.Single(lib.Albums());
    }

    [Fact]
    public async Task 폴더가_통째로_안_보이면_곡을_지키고_연결_안_됨으로_표시한다()
    {
        Song("a/1.wav", "봄", "아이유", "꽃");
        await Scan();
        Directory.Move(music, music + "_");
        var r = await Scan();
        Assert.Equal(music, Assert.Single(r.OfflineFolders));
        Assert.Equal(0, r.Missing);
        Assert.False(Assert.Single(lib.Tracks()).Online);
        Directory.Move(music + "_", music);
        await Scan();
        Assert.True(Assert.Single(lib.Tracks()).Online);
    }

    [Fact]
    public async Task 망가진_파일은_건너뛰고_기록한다()
    {
        Song("a/1.wav", "봄", "아이유", "꽃");
        File.WriteAllText(Path.Combine(music, "a", "깨짐.mp3"), new string('x', 3000));
        File.WriteAllBytes(Path.Combine(music, "a", "빈파일.flac"), []);
        var r = await Scan();
        Assert.Equal((1, 2), (r.Added, r.Skipped));
        Assert.Equal(["깨짐.mp3", "빈파일.flac"], lib.Skipped().Select(s => Path.GetFileName(s.Path)));
        File.Delete(Path.Combine(music, "a", "깨짐.mp3"));
        await Scan();
        Assert.Single(lib.Skipped());
    }

    [Fact]
    public async Task 태그가_없으면_폴더와_파일_이름을_쓴다()
    {
        Song("오래된 노래/02. 두번째.wav");
        Song("오래된 노래/01. 첫번째.wav");
        await Scan();
        var a = Assert.Single(lib.Albums());
        Assert.Equal(("오래된 노래", null), (a.Title, a.Artist));
        Assert.Equal(["첫번째", "두번째"], lib.AlbumTracks(a.Id).Select(t => t.Title));
    }

    [Fact]
    public async Task 앨범_아티스트가_없고_가수가_여럿이면_여러_아티스트()
    {
        Song("ost/1.wav", "ㄱ", "가", "드라마");
        Song("ost/2.wav", "ㄴ", "나", "드라마");
        Song("solo/1.wav", "ㄷ", "가", "독집");
        await Scan();
        Assert.Equal([("독집", "가"), ("드라마", Lib.VariousArtists)], lib.Albums().Select(a => (a.Title, a.Artist!)).Order());
    }

    [Fact]
    public async Task 같은_곡이_겹치면_음질_좋은_것만_앨범에_보인다()
    {
        Song("a/1.wav", "봄", "아이유", "꽃", "아이유", 1, 16);
        var good = Song("b/1.wav", "봄", "아이유", "꽃", "아이유", 1, 24);
        await Scan();
        var a = Assert.Single(lib.Albums());
        Assert.Equal((1, Quality.HiRes), (a.Tracks, a.Quality));
        Assert.Equal(good, Assert.Single(lib.AlbumTracks(a.Id)).Path);
        Assert.Equal(2, lib.Tracks().Count);
    }

    [Fact]
    public async Task 제목과_번호가_같아도_다른_곡이면_숨기지_않는다()
    {
        Song("a/1.wav", "봄", "아이유", "꽃", "아이유");
        Song("a/2.wav", "봄", "아이유", "꽃", "아이유");
        var other = Song("b/1.wav", "봄", "아이유", "꽃", "아이유");
        Wav.Write(other, 44100, 16, 2, 44100 * 5, (i, _) => 0.1);
        var t = new ATL.Track(other) { Title = "봄", Artist = "아이유", Album = "꽃", AlbumArtist = "아이유" };
        t.Save();
        await Scan();
        Assert.Equal(3, lib.AlbumTracks(Assert.Single(lib.Albums()).Id).Count);
    }

    [Fact]
    public async Task 폴더를_빼면_숨겼던_같은_곡이_다시_보인다()
    {
        lib.AddFolder(Path.GetDirectoryName(Song("a/1.wav", "봄", "아이유", "꽃", "아이유", 1, 16))!);
        lib.AddFolder(Path.GetDirectoryName(Song("b/1.wav", "봄", "아이유", "꽃", "아이유", 1, 24))!);
        await Scan();
        Assert.Equal(Quality.HiRes, Assert.Single(lib.Albums()).Quality);
        lib.RemoveFolder(lib.Folders()[1].Id);
        var a = Assert.Single(lib.Albums());
        Assert.Equal((1, Quality.Lossless), (a.Tracks, a.Quality));
        Assert.Single(lib.AlbumTracks(a.Id));
    }

    [Fact]
    public async Task 의미_없는_제목이면_파일_이름을_쓴다()
    {
        Song("a/Edith Piaf - Hymne.wav", "Track  1", "Edith Piaf", "Movie");
        await Scan();
        Assert.Equal("Edith Piaf - Hymne", lib.Tracks()[0].Title);
    }

    [Fact]
    public async Task 표지는_곡_안의_것_다음_폴더의_것()
    {
        Song("a/1.wav", "봄", "아이유", "꽃", cover: true);
        Song("b/1.wav", "봄", "나얼", "길");
        File.WriteAllBytes(Path.Combine(music, "b", "Cover.png"), [.. png, 0]);
        Song("c/1.wav", "봄", "다", "섞임1");
        Song("c/2.wav", "봄", "라", "섞임2");
        File.WriteAllBytes(Path.Combine(music, "c", "cover.png"), png);
        Song("d/1.wav", "봄", "마", "깨진표지");
        File.WriteAllText(Path.Combine(music, "d", "cover.jpg"), "x");
        await Scan();
        var c = lib.Albums().ToDictionary(a => a.Title, a => a.Cover);
        Assert.True(File.Exists(Path.Combine(lib.CoverFolder, c["꽃"]!)));
        Assert.NotNull(c["길"]);
        Assert.Null(c["섞임1"]);
        Assert.Null(c["섞임2"]);
        Assert.Null(c["깨진표지"]);
        Assert.Equal(2, Directory.GetFiles(lib.CoverFolder).Length);
    }

    [Fact]
    public async Task 검색()
    {
        Song("a/1.wav", "좋은 날", "아이유", "Real", "아이유", 1, composer: "이민수");
        Song("a/2.wav", "봄", "아이유;나얼", "Real", "아이유", 2);
        Song("b/1.wav", "봄 사랑 벚꽃 말고", "Beyoncé", "100% (Live)", "Beyoncé", 1);
        await Scan();
        Assert.Equal(["봄", "봄 사랑 벚꽃 말고"], lib.Search("봄").Tracks.Select(t => t.Title));
        Assert.Equal("좋은 날", Assert.Single(lib.Search("좋은날").Tracks).Title);
        Assert.Equal("좋은 날", Assert.Single(lib.Search("아이유 날").Tracks).Title);
        Assert.Equal("Beyoncé", Assert.Single(lib.Search("beyonce").Artists).Name);
        Assert.Equal("나얼", Assert.Single(lib.Search("나얼").Artists).Name);
        Assert.Equal("이민수", Assert.Single(lib.Search("이민수").Composers).Name);
        Assert.Equal("Real", Assert.Single(lib.Search("real 아이유").Albums).Title);
        Assert.Equal("100% (Live)", Assert.Single(lib.Search("100% live").Albums).Title);
        Assert.Empty(lib.Search("없는말").Tracks);
        // 초성만 적어도 찾고, 정확히 맞는 이름이 앞에 온다.
        Assert.Equal(["봄", "봄 사랑 벚꽃 말고"], lib.Search("ㅂ").Tracks.Select(t => t.Title).Where(t => t[0] == '봄'));
        Assert.Equal("봄", lib.Search("ㅂ").Tracks[0].Title);
        Assert.Equal("좋은 날", Assert.Single(lib.Search("ㅇㅇㅇ ㅈㅇㄴ").Tracks).Title);
        Assert.Equal("나얼", Assert.Single(lib.Search("ㄴㅇ").Artists).Name);
        Assert.Empty(lib.Search("ㅎㅎㅎㅎ").Tracks);
        Assert.Empty(lib.Search("  ").Tracks);
        Assert.Empty(lib.Search("' OR 1=1 --").Tracks);
    }

    [Fact]
    public async Task 아티스트와_참여한_앨범()
    {
        Song("a/1.wav", "ㄱ", "아이유", "꽃", "아이유", 1);
        Song("b/1.wav", "ㄴ", "나얼;아이유", "길", "나얼", 1);
        await Scan();
        Assert.Equal([("나얼", 1), ("아이유", 1)], lib.Artists().Select(p => (p.Name, p.Albums)));
        Assert.Equal(["길", "꽃"], lib.AlbumsBy(lib.Artists().First(p => p.Name == "아이유").Id).Select(a => a.Title).Order());
    }

    [Fact]
    public async Task 폴더_등록_규칙()
    {
        var a = Song("a/1.wav", "봄", "아이유", "꽃");
        Song("b/1.wav", "봄", "나얼", "길");
        lib.AddFolder(Path.GetDirectoryName(a)!);
        await lib.Scan(cancel: TestContext.Current.CancellationToken);
        long id = lib.Tracks()[0].Id;
        lib.AddFolder(music + @"\");
        Assert.Equal(music, Assert.Single(lib.Folders()).Path);
        await Scan();
        Assert.Equal(2, lib.Tracks().Count);
        Assert.Contains(lib.Tracks(), t => t.Id == id);
        Assert.Throws<InvalidOperationException>(() => lib.AddFolder(music.ToUpperInvariant()));
        Assert.Throws<InvalidOperationException>(() => lib.AddFolder(Path.Combine(music, "b")));
        Assert.Throws<DirectoryNotFoundException>(() => lib.AddFolder(Path.Combine(root, "없음")));
    }

    [Fact]
    public async Task 중간에_멈춰도_읽은_만큼_남고_이어서_훑는다()
    {
        for (int i = 0; i < 700; i++) File.Copy(i == 0 ? Song("a/0.wav") : Path.Combine(music, "a", "0.wav"), Path.Combine(music, "a", $"x{i}.wav"));
        lib.AddFolder(music);
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lib.Scan(new Direct(p => { if (p.Step == ScanStep.Reading) stop.Cancel(); }), stop.Token));
        int had = lib.Tracks().Count;
        Assert.InRange(had, 1, 700);
        Assert.Equal(701 - had, (await Scan()).Added);
        Assert.Equal(701, lib.Tracks().Count);
    }

    sealed class Direct(Action<ScanProgress> f) : IProgress<ScanProgress> { public void Report(ScanProgress p) => f(p); }

    [Fact]
    public async Task 껐다_켜도_남아_있다()
    {
        Song("a/1.wav", "봄", "아이유", "꽃");
        await Scan();
        lib.Dispose();
        lib = new Lib(Path.Combine(root, "data"));
        Assert.Single(lib.Albums());
        Assert.Equal(1, (await Scan()).Unchanged);
    }

    [Fact]
    public async Task 장르와_작곡가로_묶고_장르_없는_곡도_찾는다()
    {
        Song("a/1.wav", "봄", "아이유", "꽃", composer: "김작곡", genre: "Pop");
        Song("a/2.wav", "여름", "아이유", "꽃", composer: "김작곡", genre: "Jazz");
        Song("b/1.wav", "겨울", "김작곡", "눈", genre: "Unknown");
        await Scan();
        Assert.Equal([("Jazz", 1, 1), ("Pop", 1, 1), ("장르 없음", 1, 1)], lib.Genres().Select(g => (g.Name, g.Albums, g.Tracks)));
        Assert.Equal(["겨울"], lib.TracksBy(0, GroupKind.Genre).Select(t => t.Title));
        Assert.Equal("눈", Assert.Single(lib.AlbumsBy(0, GroupKind.Genre)).Title);
        var kim = Assert.Single(lib.Composers());
        Assert.Equal((1, 2), (kim.Albums, kim.Tracks));
        Assert.Equal(["봄", "여름"], lib.TracksBy(kim.Id, GroupKind.Composer).Select(t => t.Title).Order());
        Assert.Equal(2, lib.AlbumsBy(kim.Id).Count); // 사람으로 보면 부른 앨범까지
        Assert.Single(lib.AlbumsBy(kim.Id, GroupKind.Composer));
    }

    [Fact]
    public async Task 폴더를_뺐다_다시_넣어도_개인_기록이_남는다()
    {
        string a = Song("a/1.wav", "봄", "아이유", "꽃"), b = Song("a/2.wav", "여름", "아이유", "꽃");
        await Scan();
        lib.SetFavorite([a, b], true);
        lib.SetFavorite([a], true);
        lib.SetFavoriteAlbum(lib.Albums()[0].Id, true);
        long p = lib.CreatePlaylist("목록");
        lib.AddToPlaylist(p, [b, a, b]);
        lib.AddHistory(a);
        lib.RemoveFolder(lib.Folders()[0].Id);
        Assert.Empty(lib.FavoriteAlbums());
        await Scan();
        Assert.Equal([a, b], lib.FavoriteTracks());
        Assert.Equal(lib.Albums()[0].Id, Assert.Single(lib.FavoriteAlbums()));
        Assert.Equal([b, a, b], lib.PlaylistItems(p).Select(i => i.Path));
        Assert.Equal(a, Assert.Single(lib.History()).Path);
        lib.SetFavorite([a.ToUpperInvariant()], false); // 윈도우 경로는 대소문자를 가리지 않는다
        Assert.Equal([b], lib.FavoriteTracks());
        lib.SetFavoriteAlbum(lib.Albums()[0].Id, false);
        Assert.Empty(lib.FavoriteAlbums());
    }

    [Fact]
    public void 재생목록을_고치고_지운다()
    {
        long p = lib.CreatePlaylist("나"), q = lib.CreatePlaylist("가");
        lib.AddToPlaylist(p, ["1", "2", "3"]);
        lib.AddToPlaylist(q, ["9"]);
        var i = lib.PlaylistItems(p).Select(x => x.Id).ToArray();
        lib.OrderPlaylist(p, [i[2], i[0], i[1]]);
        Assert.Equal(["3", "1", "2"], lib.PlaylistItems(p).Select(x => x.Path));
        lib.RemoveFromPlaylist([i[0]]);
        lib.AddToPlaylist(p, ["4"]);
        Assert.Equal(["3", "2", "4"], lib.PlaylistItems(p).Select(x => x.Path));
        lib.RenamePlaylist(p, "다");
        Assert.Equal([("가", 1), ("다", 3)], lib.Playlists().Select(x => (x.Name, x.Count)));
        lib.DeletePlaylist(p);
        Assert.Equal("9", Assert.Single(lib.PlaylistItems(Assert.Single(lib.Playlists()).Id)).Path);
        Assert.Empty(lib.PlaylistItems(p));
    }

    [Fact]
    public void 재생_기록은_곡마다_마지막_한_번만_보인다()
    {
        foreach (var x in new[] { "a", "b", "a", "c" }) lib.AddHistory(x);
        Assert.Equal(["c", "a", "b"], lib.History().Select(h => h.Path));
        Assert.InRange(lib.History()[0].Played, DateTime.Now.AddMinutes(-1), DateTime.Now.AddSeconds(1)); // 한국 시각으로
        lib.ClearHistory();
        Assert.Empty(lib.History());
    }

    [Fact]
    public void 대기열을_저장하고_읽는다()
    {
        Assert.Null(lib.LoadQueue());
        lib.SaveQueue(new(["a", "b", "a"], [2, 0, 1], 1, 33.5, true, Music.Core.Playback.RepeatMode.One));
        lib.SavePosition(2, 40);
        var s = lib.LoadQueue()!;
        Assert.Equal(["a", "b", "a"], s.Paths);
        Assert.Equal([2, 0, 1], s.Order);
        Assert.Equal((2, 40.0, true, Music.Core.Playback.RepeatMode.One), (s.Current, s.Seconds, s.Shuffle, s.Repeat));
    }

    [Fact]
    public async Task 플레이리스트_폴더는_한_장이_된다()
    {
        Song("Playlist/80년대 팝/02. 둘.wav", "둘", "나", "원래 앨범 나", "나", 9);
        Song("Playlist/80년대 팝/01. 하나.wav", "하나", "가", "원래 앨범 가", "가", 11);
        Song("Playlist/90년대 팝/01. 셋.wav", "셋", "가", "원래 앨범 가", "가", 1);
        Song("보통/1.wav", "넷", "가", "원래 앨범 가", "가", 2);
        await Scan();
        var all = lib.Albums().ToDictionary(a => a.Title);
        Assert.Equal(["80년대 팝", "90년대 팝", "원래 앨범 가"], all.Keys.Order());
        Assert.Equal((2, Lib.VariousArtists, true), (all["80년대 팝"].Tracks, all["80년대 팝"].Artist, all["80년대 팝"].Compilation));
        Assert.False(all["원래 앨범 가"].Compilation);
        var tracks = lib.AlbumTracks(all["80년대 팝"].Id);
        Assert.Equal(["하나", "둘"], tracks.Select(t => t.Title));
        Assert.Equal(("원래 앨범 가", "가"), (tracks[0].Source, tracks[0].SourceArtist));
        Assert.Null(lib.AlbumTracks(all["원래 앨범 가"].Id)[0].Source);
        Assert.Contains("하나", lib.Search("원래 앨범 가").Tracks.Select(t => t.Title)); // 원래 앨범 이름으로도 찾는다
    }

    [Fact]
    public async Task 컴필레이션을_알아보고_직접_고친_것을_지킨다()
    {
        Song("a/1.wav", "ㄱ", "가", "모음", "Various Artists", 1);
        string[] mixed = ["Beethoven: Symphony No. 5 in C Minor, Op. 67", "Mozart: Requiem in D Minor, K. 626", "Vivaldi: The Four Seasons"];
        for (int i = 0; i < 3; i++) Song($"b/{i}.wav", mixed[i], "연주자", "소품집", "연주자", i + 1);
        for (int i = 0; i < 3; i++) Song($"c/{i}.wav", mixed[i % 2], "연주자", "두 사람", "연주자", i + 1);
        await Scan();
        bool Of(string title) => lib.Albums().Single(a => a.Title == title).Compilation;
        long Id(string title) => lib.Albums().Single(a => a.Title == title).Id;
        Assert.Equal((true, true, false), (Of("모음"), Of("소품집"), Of("두 사람")));
        lib.SetCompilation(Id("소품집"), false);
        lib.SetCompilation(Id("두 사람"), true);
        Song("d/1.wav", "새 곡", "다", "새 앨범");
        await Scan();
        Assert.Equal((false, true), (Of("소품집"), Of("두 사람")));
        lib.RemoveFolder(lib.Folders()[0].Id);
        await Scan();
        Assert.Equal((false, true), (Of("소품집"), Of("두 사람")));
        lib.SetCompilation(Id("소품집"), true);
        Assert.True(Of("소품집"));
    }

    [Fact]
    public async Task 앞_버전에서_흩어진_플레이리스트를_모으고_즐겨찾기를_옮긴다()
    {
        string a = Song("Playlist/팝/01. 하나.wav", "하나", "가", "앨범 가", "가", 5);
        Song("Playlist/팝/02. 둘.wav", "둘", "나", "앨범 나", "나", 6);
        Song("보통/1.wav", "셋", "다", "앨범 다", "다", 1);
        await Scan();
        lib.Dispose();
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection("Pooling=False;Data Source=" + Path.Combine(root, "data", "library.db")))
        {
            c.Open();
            using var k = c.CreateCommand();
            // 앞 버전처럼 원래 앨범으로 묶인 모양을 만든다.
            k.CommandText = """
                INSERT INTO albums(key, title) VALUES('a|가|앨범가', '앨범 가');
                UPDATE tracks SET album=(SELECT id FROM albums WHERE key='a|가|앨범가') WHERE title='하나';
                INSERT INTO favorites(album, key, added) VALUES(1, 'a|가|앨범가', '2026-01-01T00:00:00Z');
                INSERT INTO favorites(album, key, added) SELECT 1, key, '2026-01-01T00:00:00Z' FROM albums WHERE title='앨범 다';
                DROP TABLE stations; DROP TABLE station_favorites; DROP TABLE later; DROP TABLE waves; DROP TABLE compilations; ALTER TABLE albums DROP COLUMN compilation; ALTER TABLE tracks DROP COLUMN source; ALTER TABLE tracks DROP COLUMN source_artist; PRAGMA user_version=3
                """;
            k.ExecuteNonQuery();
        }
        lib = new Lib(Path.Combine(root, "data"));
        var r = await Scan();
        Assert.Equal((2, 1), (r.Updated, r.Unchanged));
        Assert.Equal(["앨범 다", "팝"], lib.Albums().Select(x => x.Title).Order());
        Assert.Equal([a], lib.FavoriteTracks());
        Assert.Equal("앨범 다", lib.Albums().Single(x => x.Id == Assert.Single(lib.FavoriteAlbums())).Title);
    }

    [Fact]
    public async Task 나중에_듣기는_폴더를_뺐다_넣어도_남는다()
    {
        Song("a/1.wav", "봄", "아이유", "꽃", "아이유");
        Song("b/1.wav", "길", "나얼", "시간", "나얼");
        await Scan();
        foreach (var a in lib.Albums()) { lib.SetLater(a.Id, true); lib.SetLater(a.Id, true); }
        string[] Titles() => lib.LaterAlbums().Select(id => lib.Albums().Single(a => a.Id == id).Title).ToArray();
        Assert.Equal(lib.Albums().Select(a => a.Title).Reverse(), Titles()); // 나중에 담은 것이 앞
        lib.SetLater(lib.Albums().Single(a => a.Title == "꽃").Id, false);
        Assert.Equal(["시간"], Titles());
        lib.RemoveFolder(lib.Folders()[0].Id);
        Assert.Empty(lib.LaterAlbums());
        await Scan();
        Assert.Equal(["시간"], Titles());
        Assert.Empty(lib.FavoriteAlbums());
    }

    [Fact]
    public void 파형은_저장해_두고_파일이_바뀌면_다시_만든다()
    {
        string p = Song("a/1.wav");
        Assert.Null(lib.Wave(p));
        var made = lib.MakeWave(p, TestContext.Current.CancellationToken);
        Assert.Equal(Waveform.Points, made.Length);
        Assert.Equal(made, lib.Wave(p));
        File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(1));
        Assert.Null(lib.Wave(p));
        Assert.Null(lib.Wave(p + ".없음"));
    }

    [Fact]
    public async Task 앞_버전의_라이브러리를_그대로_이어_쓴다()
    {
        Song("a/1.wav", "봄", "아이유", "꽃");
        await Scan();
        lib.Dispose();
        // 3단계까지의 모양으로 되돌린다.
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection("Pooling=False;Data Source=" + Path.Combine(root, "data", "library.db")))
        {
            c.Open();
            using var k = c.CreateCommand();
            k.CommandText = "DROP TABLE stations; DROP TABLE station_favorites; DROP TABLE later; DROP TABLE waves; DROP TABLE favorites; DROP TABLE playlist_items; DROP TABLE playlists; DROP TABLE history; DROP TABLE queue; DROP TABLE queue_state; DROP TABLE classical; DROP TABLE compilations; ALTER TABLE albums DROP COLUMN compilation; ALTER TABLE tracks DROP COLUMN source; ALTER TABLE tracks DROP COLUMN source_artist; PRAGMA user_version=1";
            k.ExecuteNonQuery();
        }
        lib = new Lib(Path.Combine(root, "data"));
        Assert.Single(lib.Tracks());
        lib.CreatePlaylist("새것");
        Assert.Equal(1, (await Scan()).Unchanged);
    }
}
