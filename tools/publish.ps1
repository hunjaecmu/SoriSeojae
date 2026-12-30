# 배포본을 만든다: publish\SoriSeojae-<버전>-win-x64 폴더와 같은 이름의 zip
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$app = ([xml](Get-Content (Join-Path $root 'src\Music.App\Music.App.csproj') -Encoding UTF8)).Project.PropertyGroup.Version
$out = Join-Path $root "publish\SoriSeojae-$app-win-x64"
# 이 폴더에서 프로그램을 써 왔으면 라이브러리(data)가 들어 있다. 지우지도 배포본에 담지도 않게 잠시 비켜 두었다가 되돌린다.
$data = Join-Path $out 'data'
$kept = "$out.data"
if (Test-Path $kept) { throw "지난번에 비켜 둔 라이브러리가 남아 있습니다. 확인한 뒤 옮겨 주세요: $kept" }
if (Test-Path $data) { Move-Item $data $kept }
try {
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
dotnet publish (Join-Path $root 'src\Music.App') -p:PublishProfile=portable --nologo
if ($LASTEXITCODE) { throw '배포본을 만들지 못했습니다.' }

Copy-Item (Join-Path $PSScriptRoot 'publish\읽어보세요.txt') $out
$legal = New-Item -ItemType Directory (Join-Path $out '라이선스')
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $legal '소리서재 (MIT).txt')
Copy-Item (Join-Path $PSScriptRoot 'publish\오픈소스 고지.txt'), (Join-Path $PSScriptRoot 'publish\Apache-2.0.txt') $legal
# .NET 런타임이 담고 있는 것들의 고지. 배포본에 든 것과 같은 버전에서 가져온다.
$assets = Get-Content (Join-Path $root 'src\Music.App\obj\project.assets.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$cache = @($assets.packageFolders.PSObject.Properties.Name)[0]
$runtime = $assets.project.frameworks.PSObject.Properties.Value.downloadDependencies | Where-Object name -eq 'Microsoft.NETCore.App.Runtime.win-x64'
$version = $runtime.version.Trim('[', ']').Split(',')[0].Trim()
Copy-Item (Join-Path $cache "microsoft.netcore.app.runtime.win-x64\$version\THIRD-PARTY-NOTICES.TXT") (Join-Path $legal 'dotnet-THIRD-PARTY-NOTICES.txt')
Copy-Item (Join-Path $cache "microsoft.aspnetcore.app.runtime.win-x64\$version\THIRD-PARTY-NOTICES.TXT") (Join-Path $legal 'aspnetcore-THIRD-PARTY-NOTICES.txt')

# 백신이 막은 파일은 읽을 수 없다. 그대로 배포하지 않도록 여기서 확인한다.
if ((Get-Item (Join-Path $out 'SoriSeojae.exe')).VersionInfo.ProductVersion -notlike "$app*") { throw 'SoriSeojae.exe 를 읽지 못했습니다. 백신이 막았는지 확인하세요.' }
$zip = "$out.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive $out $zip -CompressionLevel Optimal
}
finally { if (Test-Path $kept) { [void](New-Item -ItemType Directory -Force $out); Move-Item $kept $data } }
'{0}  {1:N0}MB' -f $zip, ((Get-Item $zip).Length / 1MB)
