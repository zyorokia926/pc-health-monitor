# 配布用の exe を1つにまとめて作る (dist フォルダー)
$ErrorActionPreference = 'Stop'
$proj = Join-Path $PSScriptRoot '..\src\PcHealth\PcHealth.csproj'
$dist = Join-Path $PSScriptRoot '..\dist'
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
'exe を作っています…'
python (Join-Path $PSScriptRoot 'make_light.py') | Out-Null
# .NET ごと exe に入れる (買った人の PC に .NET デスクトップ ランタイムが無くても動く)。圧縮して大きさを抑える
dotnet publish $proj -c Release -r win-x64 --self-contained true -nologo -v q `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -p:PublishReadyToRun=true `
  -p:DebugType=none -o $dist | Out-Null
if ($LASTEXITCODE -ne 0) { 'exe の作成に失敗しました'; exit 1 }
$exe = Join-Path $dist 'PcHealth.exe'
$setup = Join-Path $dist 'PC健康モニター セットアップ.exe'
Copy-Item $exe $setup
# 自動更新用の情報 (この dist フォルダーを共有フォルダーや https の場所に置き、設定の「更新情報の場所」に update.json を指定する)
$ver = (Get-Item $exe).VersionInfo.ProductVersion -replace '\+.*$', ''
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash
@{ version = $ver; url = 'PC健康モニター セットアップ.exe'; sha256 = $hash; notes = '' } | ConvertTo-Json | ForEach-Object { [IO.File]::WriteAllText((Join-Path $dist 'update.json'), $_, (New-Object Text.UTF8Encoding $false)) }
Get-ChildItem $dist | ForEach-Object { '{0}  {1:N1} MB' -f $_.Name, ($_.Length / 1MB) }
'できました'
