using Microsoft.Data.Sqlite;

namespace Music.Core;

/// <summary>예외를 사용자가 읽고 다음 행동을 정할 수 있는 짧은 말로 바꾼다. 자세한 내용은 log.txt 에 남긴다.</summary>
public static class Errors
{
    public static string Text(Exception e)
    {
        for (Exception? x = e; x != null; x = x.InnerException)
            if (Known(x) is { } text) return text;
        // 이 프로그램이 직접 쓴 우리말 문장은 그대로 보인다.
        if (e is (InvalidOperationException or InvalidDataException or NotSupportedException) && e.Message.Any(c => c is >= '가' and <= '힣')) return e.Message.Trim().TrimEnd('.');
        return $"알 수 없는 문제 0x{e.HResult:X8}";
    }

    static string? Known(Exception e) => e switch
    {
        SqliteException s => s.SqliteErrorCode switch
        {
            5 or 6 => "라이브러리 파일을 다른 프로그램이 쓰고 있음",
            8 or 14 => "라이브러리 파일을 열거나 쓸 수 없음",
            11 or 26 => "라이브러리 파일이 손상됨",
            13 => "디스크에 빈 공간이 없음",
            _ => $"라이브러리 파일 문제 {s.SqliteExtendedErrorCode}",
        },
        HttpRequestException { StatusCode: { } code } => (int)code is 404 or 410 ? "방송 주소가 없어졌거나 바뀌었음" : $"방송국 서버가 거절함 ({(int)code})",
        HttpRequestException h => h.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError => "주소를 찾을 수 없음. 인터넷 연결이나 주소를 확인해 주세요",
            HttpRequestError.SecureConnectionError => "안전한 연결을 만들지 못함",
            _ => "방송국 서버에 연결할 수 없음",
        },
        OperationCanceledException => "방송국 서버가 응답하지 않음",
        UriFormatException => "주소 형식이 잘못됨",
        UnauthorizedAccessException => "열거나 쓸 권한이 없음",
        FileNotFoundException => "파일이 없음",
        DirectoryNotFoundException => Own(e) ?? "폴더가 없음",
        DllNotFoundException when e.Message.Contains("mf", StringComparison.OrdinalIgnoreCase) => "윈도우의 미디어 기능이 없음. 윈도우 설정의 선택적 기능에서 \"미디어 기능 팩\"을 설치해 주세요",
        EndOfStreamException => "파일이 중간에 끊겨 있음",
        _ => Code(e.HResult),
    };

    static string? Own(Exception e) => e.Message.StartsWith("폴더를 찾을 수 없습니다") ? e.Message : null;

    static string? Code(int code) => unchecked((uint)code) switch
    {
        // 파일
        0x80070002 => "파일이 없음",
        0x80070003 => "폴더가 없음",
        0x80070005 => "열거나 쓸 권한이 없음",
        0x80070020 or 0x80070021 => "다른 프로그램이 쓰고 있음",
        0x80070070 or 0x80070027 => "디스크에 빈 공간이 없음",
        0x80070015 or 0x80070035 or 0x80070037 or 0x8007003A or 0x80070040 or 0x80070043 or 0x80070079 or 0x800704CF => "드라이브나 네트워크 폴더에 연결할 수 없음",
        0x80070017 or 0x8007045D => "디스크에서 읽지 못함",
        // 소리 파일 (Media Foundation)
        0xC00D36C4 or 0xC00D36C3 or 0xC00D36B4 or 0xC00D5212 or 0xC00D36B3 or 0xC00D3E85 or 0xC00D36CB => "지원하지 않는 형식이거나 손상된 파일",
        0xC00D2EFE => "복사 방지가 걸린 파일",
        // 소리 장치 (WASAPI)
        0x88890004 or 0x80070490 or 0x8889001C => "소리 장치가 연결되어 있지 않음",
        0x8889000A or 0x88890017 => "다른 프로그램이 이 장치를 독점하고 있음",
        0x88890008 => "장치가 이 곡의 샘플레이트를 지원하지 않음",
        0x8889000E => "윈도우 소리 설정에서 이 장치의 독점 사용이 꺼져 있음",
        0x88890010 => "윈도우의 오디오 서비스가 꺼져 있음",
        _ => null,
    };
}
