using System.Text.Encodings.Web;
using System.Text.Json;
using Music.Core.Library;

namespace Music.App.Models;

public enum Theme { System, Light, Dark }

/// <summary>프로그램 설정. settings.json 에 저장한다.</summary>
public sealed class Settings
{
    /// <summary>null 이면 윈도우 기본 장치</summary>
    public string? DeviceId { get; set; }
    public string? DeviceName { get; set; }
    /// <summary>독점 모드는 다른 프로그램의 소리를 막으므로 직접 켰을 때만 쓴다.</summary>
    public bool Exclusive { get; set; }
    /// <summary>DSD 를 PCM 으로 바꾸지 않고 원본 그대로 보낸다. 독점 모드에서만 된다.</summary>
    public bool DsdNative { get; set; }
    public double Volume { get; set; } = 1;
    public bool Muted { get; set; }
    public double Width { get; set; } = 1180;
    public double Height { get; set; } = 780;
    public bool Maximized { get; set; }
    /// <summary>미니 플레이어를 두었던 자리</summary>
    public double? MiniLeft { get; set; }
    public double? MiniTop { get; set; }
    public Theme Theme { get; set; }
    public bool KeepInTray { get; set; }
    /// <summary>휴대폰에서 고르고 들을 수 있게 서버를 연다.</summary>
    public bool PhoneOn { get; set; }
    public int PhonePort { get; set; } = 47800;
    public AlbumSort AlbumSort { get; set; }
    public AlbumKind AlbumKind { get; set; }
    public QualityFilter AlbumQuality { get; set; }
    public bool HideSingles { get; set; }
    public TrackSort TrackSort { get; set; }
    public QualityFilter TrackQuality { get; set; }
    /// <summary>유럽 클래식에서 접어 둔 시대</summary>
    public string[] ClosedEras { get; set; } = [];

    /// <summary>대중음악에서 접어 둔 묶음</summary>
    public string[] ClosedGenres { get; set; } = [];
    /// <summary>가수의 소개를 위키백과에서 받아 보인다.</summary>
    public bool Bios { get; set; } = true;

    static readonly JsonSerializerOptions options = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static Settings Load(string path)
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save(string path)
    {
        // 쓰다가 꺼져도 앞의 설정이 남도록 다 쓴 뒤에 바꿔치기한다.
        File.WriteAllText(path + ".new", JsonSerializer.Serialize(this, options));
        File.Move(path + ".new", path, true);
    }
}
