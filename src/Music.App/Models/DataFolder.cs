using Library = Music.Core.Library.Library;

namespace Music.App.Models;

/// <summary>라이브러리와 설정을 두는 곳. 실행 파일 옆의 data 폴더를 쓴다.</summary>
public static class DataFolder
{
    public static string Home => Path.Combine(AppContext.BaseDirectory, "data");
    /// <summary>1.1.1 까지 쓰던 곳. 쓸 수 없는 폴더에 풀었을 때도 쓴다. 쓰던 것이 이어지게 프로그램의 옛 이름을 그대로 둔다.</summary>
    public static string Old => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MusicPlayer");

    /// <summary>
    /// 쓸 폴더를 정한다. 라이브러리가 아직 없으면 앞 버전의 것을 베껴 온다. 앞 버전의 것은 그대로 둔다.
    /// </summary>
    /// <returns>쓸 폴더와, 베껴 왔으면 그 원래 폴더</returns>
    public static (string Folder, string? From) Prepare(string home, string old, Action<Exception> failed)
    {
        if (Library.Exists(home)) return (home, null);
        try
        {
            // Program Files 처럼 쓸 수 없는 곳에 풀었으면 예전 자리를 쓴다.
            string probe = Path.Combine(Directory.CreateDirectory(home).FullName, "쓰기 시험");
            File.WriteAllText(probe, "");
            File.Delete(probe);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed(e); return (old, null); }

        foreach (string from in Before(home, old))
        {
            try { if (Library.Copy(from, home)) return (home, from); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
            {
                // 빈 라이브러리로 시작하면 잃어버린 것처럼 보인다. 이번에는 있던 자리에서 쓰고 다음에 다시 해 본다.
                failed(e);
                return (from, null);
            }
        }
        return (home, null);
    }

    /// <summary>앞 버전이 쓰던 폴더. 나란히 풀어 둔 다른 버전(SoriSeojae-…, 옛 이름은 MusicPlayer-…)과 예전 자리 가운데 최근에 쓴 것부터</summary>
    static IEnumerable<string> Before(string home, string old)
    {
        var all = new List<string> { old };
        var program = Directory.GetParent(home)!;
        try { if (program.Parent is { } beside) all.AddRange(new[] { "SoriSeojae-*", "MusicPlayer-*" }.SelectMany(beside.EnumerateDirectories).Where(d => !d.FullName.Equals(program.FullName, StringComparison.OrdinalIgnoreCase)).Select(d => Path.Combine(d.FullName, "data"))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* 옆을 볼 수 없으면 예전 자리만 본다 */ }
        return all.Where(Library.Exists).OrderByDescending(Library.Used).ToArray();
    }
}
