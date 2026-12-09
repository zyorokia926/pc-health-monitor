# Wake-on-LAN 設定チェック (起こされる側の PC で実行する)
# 設定は何も変えない。読むだけ。
param([switch]$NoPause)

$script:ok = 0; $script:ng = 0
function Show-Result($name, $pass, $hint) {
    if ($pass) { Write-Host "[OK] $name" -ForegroundColor Green; $script:ok++ }
    else {
        Write-Host "[NG] $name" -ForegroundColor Red
        if ($hint) { Write-Host "     -> $hint" -ForegroundColor Yellow }
        $script:ng++
    }
}
function Show-Info($text) { Write-Host "[--] $text" -ForegroundColor Gray }
function Test-On($value) { "$value" -match '有効|Enabled|オン|^On$' }

$board = Get-CimInstance Win32_BaseBoard
Write-Host ""
Write-Host "マザーボード: $($board.Manufacturer) $($board.Product)"
Write-Host ""

# 有線 LAN
$wired = @(Get-NetAdapter -Physical | Where-Object {
    $_.MediaType -eq '802.3' -and $_.InterfaceDescription -notmatch 'Wi-?Fi|Wireless|Bluetooth' })
Show-Result "有線 LAN がある" ($wired.Count -gt 0) "有線 LAN のアダプターが見つかりません。Wi-Fi では Wake-on-LAN はほぼ使えません。"

$armed = @(powercfg /devicequery wake_armed | ForEach-Object { $_.Trim() })

foreach ($a in $wired) {
    Write-Host ""
    Write-Host "== $($a.Name) : $($a.InterfaceDescription) ==" -ForegroundColor Cyan
    Write-Host "     MAC アドレス: $($a.MacAddress)"
    Show-Result "LAN ケーブルがつながっている" ($a.Status -eq 'Up') "LAN ケーブルを挿してください。"

    $props = @(Get-NetAdapterAdvancedProperty -Name $a.Name -ErrorAction SilentlyContinue)

    $magic = @($props | Where-Object { $_.DisplayName -match 'Magic Packet' -and $_.DisplayName -notmatch 'S5|Shutdown|シャットダウン' })
    if ($magic.Count -gt 0) {
        foreach ($p in $magic) { Show-Result "$($p.DisplayName) = $($p.DisplayValue)" (Test-On $p.DisplayValue) "デバイスマネージャー → このアダプター → 詳細設定 で有効にしてください。" }
    } else { Show-Info "Wake on Magic Packet の項目はありません (ドライバーによっては項目がありません)" }

    $s5 = @($props | Where-Object { $_.DisplayName -match 'S5|Shutdown|シャットダウン' -and $_.DisplayName -match 'Wake|WOL|ウェイク' -and $_.DisplayName -notmatch 'Speed|速度' })
    foreach ($p in @($props | Where-Object { $_.DisplayName -match 'WOL|Wake|ウェイク' -and $_.DisplayName -match 'Speed|速度' })) {
        Show-Info "$($p.DisplayName) = $($p.DisplayValue)  (待機中の通信速度。このままで大丈夫です)"
    }
    if ($s5.Count -gt 0) {
        foreach ($p in $s5) { Show-Result "$($p.DisplayName) = $($p.DisplayValue)" (Test-On $p.DisplayValue) "シャットダウン状態から起こすのに必要です。詳細設定で有効にしてください。" }
    } else { Show-Info "シャットダウンから起こす専用の項目はありません (なくても動く機種が多いです)" }

    foreach ($p in @($props | Where-Object { $_.DisplayName -match 'Energy|Green|省電力' })) {
        if (Test-On $p.DisplayValue) { Show-Info "$($p.DisplayName) = $($p.DisplayValue)  (起動しないときはオフにすると直ることがあります)" }
        else { Show-Result "$($p.DisplayName) = $($p.DisplayValue)" $true $null }
    }

    Show-Result "このアダプターでスタンバイ解除できる (電源の管理)" ($armed -contains $a.InterfaceDescription) "デバイスマネージャー → このアダプター → 電源の管理 で「このデバイスで、コンピューターのスタンバイ状態を解除できるようにする」にチェックしてください。"
}

# 高速スタートアップ
Write-Host ""
Write-Host "== Windows ==" -ForegroundColor Cyan
$hiberboot = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power' -Name HiberbootEnabled -ErrorAction SilentlyContinue).HiberbootEnabled
$hibernate = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Power' -Name HibernateEnabled -ErrorAction SilentlyContinue).HibernateEnabled
$fastOff = ($hiberboot -ne 1) -or ($hibernate -eq 0)
Show-Result "高速スタートアップが無効" $fastOff "コントロールパネル → 電源オプション → 電源ボタンの動作を選択する → 現在利用可能ではない設定を変更します → 「高速スタートアップを有効にする」のチェックを外す"

# BIOS
Write-Host ""
Write-Host "== BIOS ==" -ForegroundColor Cyan
Show-Info "BIOS の設定は Windows からは確認できません。"
Show-Info "ASRock: Advanced → ACPI Configuration → PCIE Devices Power On = Enabled"
Show-Info "ASUS  : Advanced → APM Configuration → ErP Ready = Disabled, Power On By PCI-E = Enabled"

Write-Host ""
if ($script:ng -eq 0) { Write-Host "すべて OK です。シャットダウンして、LAN ポートのランプが点いているか見てください。" -ForegroundColor Green }
else { Write-Host "NG が $($script:ng) 個あります。黄色の説明どおりに直してください。" -ForegroundColor Red }
Write-Host ""
if (-not $NoPause) { Read-Host "Enter キーで閉じます" | Out-Null }
