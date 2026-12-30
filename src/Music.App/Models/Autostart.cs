using Microsoft.Win32;

namespace Music.App.Models;

/// <summary>윈도우를 켤 때 함께 시작하기. 값은 레지스트리에만 두어 실제 상태와 어긋나지 않게 한다.</summary>
/// <param name="root">시험할 때만 다른 곳을 준다</param>
public sealed class Autostart(string root = @"Software\Microsoft\Windows\CurrentVersion")
{
    const string Name = "SoriSeojae", OldName = "MusicPlayer";
    readonly string run = root + @"\Run", approved = root + @"\Explorer\StartupApproved\Run";

    public static string Command => $"\"{Environment.ProcessPath}\" --hidden";

    public bool On
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(run);
            using var a = Registry.CurrentUser.OpenSubKey(approved);
            // 작업 관리자에서 끄면 Run 의 값은 남고 여기 첫 바이트가 홀수가 된다.
            return k?.GetValue(Name) is string && !(a?.GetValue(Name) is byte[] { Length: > 0 } b && b[0] % 2 == 1);
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(run);
            using var a = Registry.CurrentUser.OpenSubKey(approved, true);
            a?.DeleteValue(Name, false);
            if (value) k.SetValue(Name, Command);
            else k.DeleteValue(Name, false);
        }
    }

    /// <summary>옛 이름으로 켜 둔 것을 이어받고, 프로그램을 다른 폴더로 옮겼으면 새 위치로 고친다.</summary>
    public void Repair()
    {
        using var k = Registry.CurrentUser.OpenSubKey(run, true);
        // 이름이 흔해서 다른 회사의 프로그램일 수도 있다. 우리 것만 옮긴다.
        if (k?.GetValue(OldName) is string before && before.EndsWith(@"\MusicPlayer.exe"" --hidden", StringComparison.OrdinalIgnoreCase))
        {
            using var a = Registry.CurrentUser.OpenSubKey(approved, true);
            if (k.GetValue(Name) == null)
            {
                if (a?.GetValue(OldName) is byte[] state) a.SetValue(Name, state); // 작업 관리자에서 꺼 두었으면 꺼진 채로
                k.SetValue(Name, Command);
            }
            a?.DeleteValue(OldName, false);
            k.DeleteValue(OldName);
        }
        if (k?.GetValue(Name) is string old && old != Command) k.SetValue(Name, Command);
    }
}
