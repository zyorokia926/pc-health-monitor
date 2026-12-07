# Builds the app and prints only the distinct errors (short form).
param([string]$Config = 'Release')
$proj = Join-Path $PSScriptRoot '..\src\PcHealth\PcHealth.csproj'
$log = Join-Path $PSScriptRoot '..\build.log'
# 試験用に動かしているビルド版が exe をつかんでいると上書きできないので止める
Get-Process PcHealth -ErrorAction SilentlyContinue | Where-Object { $_.Path -like '*\src\PcHealth\bin\*' } | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300
python (Join-Path $PSScriptRoot "make_light.py") | Out-Null
dotnet build $proj -c $Config -nologo -v q "-flp:logfile=$log;verbosity=quiet;encoding=utf-8" | Out-Null
$ok = $LASTEXITCODE -eq 0
$lines = Get-Content $log -Encoding UTF8 | Where-Object { $_ -match ': (error|warning) ' } |
  ForEach-Object { ($_ -replace '^.*?\\src\\PcHealth\\', '') -replace '\s*\[[^\]]*\]\s*$', '' } |
  Sort-Object -Unique
$errors = @($lines | Where-Object { $_ -match ': error ' })
if (-not $ok -and $errors.Count -eq 0) { $errors = @(Get-Content $log -Encoding UTF8 | Where-Object { $_ -match 'error' } | ForEach-Object { ($_ -replace '\s*\[[^\]]*\]\s*$', '') } | Sort-Object -Unique) }
$errors | Select-Object -First 60
"--- エラー: $($errors.Count) 件  警告: $(@($lines | Where-Object { $_ -match ': warning ' }).Count) 件"
if ($ok) { 'ビルド成功' } else { 'ビルド失敗' }
