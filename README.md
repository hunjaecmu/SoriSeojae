# 소리서재 (SoriSeojae)

PC와 NAS 폴더에 모아 둔 음악을 앨범과 아티스트로 정리하고, 좋은 음질로 끊김 없이 들려주는 윈도우용 음악 플레이어입니다. 클래식 작품 안내와 인터넷 라디오가 들어 있고, 휴대폰 브라우저로 조작하거나 휴대폰에서 들을 수도 있습니다.

음악 파일은 읽기만 하고 고치지 않습니다.

## 할 수 있는 것

**정리하고 찾기**
- 폴더를 등록하면 앨범, 아티스트, 트랙, 장르, 작곡가, 폴더로 나누어 보여 줍니다.
- 통합 검색은 `ㅇㅇㅇ`처럼 초성만 적어도 됩니다.
- 플레이리스트 폴더, 여러 아티스트 앨범, 소품집은 컴필레이션으로 따로 봅니다.
- 즐겨찾기, 재생목록, 나중에 듣기, 재생 기록이 있습니다.

**듣기**
- 곡 사이가 끊기지 않습니다. 끄고 다시 켜도 대기열이 그대로 있습니다.
- 소리 장치마다 공유 모드와 독점 모드(WASAPI)를 고릅니다.
- DSD는 PCM으로 바꾸거나, DAC가 지원하면 원본 그대로(DoP) 보냅니다.
- 같은 네트워크의 재생 기기(DLNA)로 소리를 보냅니다.
- 파형 막대, 미니 플레이어, 미디어 키를 씁니다.

**유럽 클래식**
- 시대, 작곡가, 작품별로 소개를 읽고, 가진 음반 가운데 그 작품만 골라 듣습니다.
- 다른 화면에서 클래식 곡을 누르면 그 작품으로 갑니다.

**라디오**
- 인터넷 라디오를 듣습니다. 일부 방송은 하루 편성표도 봅니다. 목록에 없는 방송은 주소를 직접 넣습니다.

**휴대폰**
- QR 코드로 등록한 휴대폰의 브라우저에서 곡을 고르고 조작합니다. 휴대폰에서 바로 들을 수도 있습니다.

### 지원 형식

FLAC, MP3, M4A(AAC), WAV, WMA, OGG Vorbis, DSD(DSF, DFF)

SACD ISO와 압축된 DFF(DST)는 재생하지 않습니다. ALAC, AIFF, Opus는 확인하지 못했습니다.

## 설치

64비트 윈도우 10(1809 이상) 또는 11이 필요합니다. 이름에 N이 붙은 윈도우는 "미디어 기능 팩"도 설치해야 합니다.

1. `SoriSeojae-<버전>-win-x64.zip`을 원하는 폴더에 모두 풉니다. [직접 만들 수도 있습니다](#배포본-만들기).
2. `SoriSeojae.exe`를 실행합니다. .NET을 따로 설치할 필요는 없습니다.
3. 설정의 "음악 폴더"에서 음악이 있는 폴더를 등록합니다.

전자 서명이 없어 처음 실행할 때 윈도우의 "PC 보호" 창이 뜰 수 있습니다. 네트워크 기기나 휴대폰으로 들으려면 방화벽이 물을 때 허용해 주세요.

**앞 버전에서 올리기:** 앞 버전을 끄고, 새 폴더를 앞 버전의 폴더 옆에 풀어 실행하면 라이브러리와 설정을 베껴 옵니다. 옛 이름인 `MusicPlayer-*` 폴더도 찾습니다.

단축키와 자세한 사용법은 [읽어보세요.txt](tools/publish/읽어보세요.txt)에 있습니다.

## 데이터와 개인 정보

라이브러리와 설정은 실행 파일 옆의 `data` 폴더에 저장합니다. 쓸 수 없는 폴더에 풀었으면 `%APPDATA%\MusicPlayer`(옛 이름)를 씁니다.

| 파일 | 내용 |
|---|---|
| `library.db` | 곡 정보, 즐겨찾기, 재생목록, 재생 기록, 대기열 |
| `settings.json` | 설정 |
| `art\` | 줄인 앨범 표지 |
| `log.txt` | 문제가 생겼을 때의 기록 |

휴대폰 연결은 처음에 꺼져 있습니다. 켜면 집 안의 주소에서 온, 등록된 휴대폰의 요청만 받습니다. 암호화하지 않는 http를 쓰므로 여럿이 쓰는 와이파이에서는 꺼 두세요.

## 개발

[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)와 윈도우가 필요합니다. 명령은 저장소의 맨 위 폴더에서 실행합니다.

```powershell
# 빌드
dotnet build Music.slnx

# 실행 (평소 쓰는 라이브러리와 섞이지 않게 시험용 폴더를 씁니다)
dotnet run --project src/Music.App -- --data "$env:TEMP\SoriSeojae-dev"

# 테스트
dotnet run --project tests/Music.Tests
```

### 배포본 만들기

```powershell
powershell -ExecutionPolicy Bypass -File tools/publish.ps1
```

`publish\SoriSeojae-<버전>-win-x64` 폴더와 zip이 생깁니다. 버전은 `src/Music.App/Music.App.csproj`와 `app.manifest`에서 함께 올립니다.

### 폴더 구조

| 위치 | 내용 |
|---|---|
| `src/Music.Core` | 화면과 무관한 기능: 라이브러리, 재생, 클래식, 라디오, 네트워크 |
| `src/Music.App` | WPF 화면과 화면의 상태 |
| `tests/Music.Tests` | 자동 테스트 (xUnit v3) |
| `tools/PlayTest`, `tools/PerfTest` | 재생 엔진과 성능을 확인하는 도구 |
| `tools/Classical` | 클래식 안내 자료를 만드는 스크립트 |
| `tools/Radio` | 라디오 방송 목록과 그것을 만드는 스크립트 |
| `spikes/Stage0` | 초기 기술 시험 (보관용) |

`NAudio`와 `z440.atl.core`는 까닭이 있어 버전을 고정했습니다. 올리기 전에 `src/Music.Core/Music.Core.csproj`의 설명을 읽어 주세요.

## 라이선스와 출처

이 저장소의 코드는 [MIT 라이선스](LICENSE)를 따릅니다. 누구나 쓰고 고치고 배포할 수 있습니다. 아래의 것에는 각자의 조건이 따로 있습니다.

- 함께 쓰는 오픈소스는 [오픈소스 고지.txt](tools/publish/오픈소스%20고지.txt)에 적었습니다.
- 유럽 클래식의 설명 글은 위키백과에서 발췌하거나 번역한 것으로, [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/deed.ko)을 따릅니다. 글마다 화면에 원래 문서의 주소가 나옵니다. 저장소에서는 `src/Music.Core/Classical/classical.json`과 `tools/Classical/translations.txt`입니다.
- 라디오 방송 목록은 퍼블릭 도메인인 [Radio Browser](https://www.radio-browser.info)에서 골랐습니다. 방송의 저작권은 각 방송국에 있습니다.
