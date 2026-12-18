# PC健康モニター コード地図 (CODEMAP)

コードを探す前にまずここを見る。ファイルを足した・消した・役割を変えたら、この地図も直す。
(2026-12-18 時点 / v1.5.0 / 約 2.3 万行)

## 全体

- C# WPF アプリ。`net10.0-windows`、x64、WinForms も併用 (トレイ用)。画面は XAML ではなく **C# のコードで組み立てる** (`Controls/B.cs`, `Pages/Kit.cs` の部品を使う)。
- 名前空間: `PcHealth` / `PcHealth.Core` / `PcHealth.Controls` / `PcHealth.Pages`
- 画面の文字は日本語で書く。英語表示は `Assets/en.json` (日本語→英語の表) で `Core/Loc.cs` が差し替える。**新しい固定文言を足したら en.json にも足す。**
- バージョンは `src/PcHealth/PcHealth.csproj` の `<Version>`。
- 外部ライブラリ (NuGet): `LibreHardwareMonitorLib` (MPL-2.0。ファンの裏方だけが使う。マザーボードのチップは PawnIO ドライバー経由で読む)。
- 軽さ: 「GPU をできるだけ使わない」(`Settings.LowGpu`, 既定オン) では WPF をソフトウェア描画にする (`App.xaml.cs`。GPU ドライバーを読まず約 50 MB 減)。例外は「つながっている機器」の 3D 表示: 表示中だけ `LanSpace3D.SetRunning` が `RenderOptions.ProcessRenderMode` を GPU に戻し、隠れたらソフトウェアに戻す (CPU 描画では約 30 fps が上限のため)。csproj で GC は非コンカレント + `ConserveMemory=5`、配布は ReadyToRun。managed ヒープは 10 MB 前後で、メモリの大半はネイティブ (WPF/ドライバー/単一 exe の展開)。
- **外部と通信する処理を足したら**、`Pages/SettingsPage.cs` の「プライバシーと通信」の一覧も直す (売り物としての約束。実際と食い違わせない)。

## フォルダ

| 場所 | 中身 |
|---|---|
| `src/PcHealth/` | 本体。`App.xaml.cs` (起動・全体の例外の記録・閉じたらメモリを返す), `MainWindow.cs` (サイドバー+ページ切替。高さ 900 未満ではサイドバーを詰め、スコアをヘッダーに出す。`Settings.OpenOnSecondary` ならメインでないモニターに開く: `OnSecondary`), `WelcomeOverlay.cs` (初回のようこそ画面。`Settings.WelcomeDone`), `SplashOverlay.cs` (起動ロゴ約1.9秒→アイコンがサイドバーのロゴへ飛んで通常画面へ。起動時に開くウィンドウと、常駐中に exe をもう一度起動したときだけ。トレイから開くときは出ない。`Settings.Splash`), `Tray.cs`, `WidgetWindow.cs` (デスクトップウィジェット), `SetupWindow.cs` (インストール画面) |
| `src/PcHealth/Core/` | 計測・判定・保存などの中身 (画面なし) |
| `src/PcHealth/Pages/` | サイドバーの各ページ (`IPage` を実装) |
| `src/PcHealth/Controls/` | 自作の描画部品 (グラフ, ガラス背景, 3D LAN 図) |
| `src/PcHealth/Themes/` | `Theme.xaml` (暗い) と `Light.xaml` (明るい)。**Light.xaml は手で直さない**: `tools/make_light.py` が Theme.xaml の色を置換して作る |
| `src/PcHealth/Assets/` | `app.ico`, `en.json` (どちらも埋め込みリソース) |
| `tools/` | `build.ps1` (ビルド, エラーだけ表示), `publish.ps1` (dist に単一 exe + update.json), `make_light.py`, `make-icon.ps1` |
| `dist/` | 配布物: `PcHealth.exe`, `PC健康モニター セットアップ.exe` (同じ物, .NET 同梱の単体 exe 約 67 MB。ランタイム不要), `update.json` (自動更新用: version/url/sha256) |
| `build.log` | 最後のビルドの記録 |
| `../PcHealthApp_backup_20261207/` | v1.3.3 時点の丸ごとバックアップ。**編集しない・検索対象から外す** |
| `tools/WoL設定チェック.ps1` | 起こされる側の PC で Wake-on-LAN 設定を読むだけのチェック (アプリとは別。`../WoL設定チェック.ps1` にも同じ物) |
| `README.md` | GitHub 用の説明 (公開リポジトリ `pc-health-monitor`) |

## ビルド・配布

```powershell
powershell -File tools/build.ps1          # ビルド (動作中の bin\ の PcHealth を止めてから)
powershell -File tools/publish.ps1        # dist を作り直す (dist は一度消える)
```

## 起動の流れと引数 (`App.xaml.cs`)

- `--clean-test <dir>` / `--report-test <path> [--weekly]`: テスト用フック
- `--shots <dir> [key,key…]`: 全ページ (または指定ページ) を順に開いて `<key>.png` を保存し、最後に `memory.txt` (開いた時/トレイに閉じた後のメモリとエラー数) を書いて終了。二重起動チェックを外すので、インストール版が動いていても使える。exe の隣に `portable.txt` を置くと本物の設定を汚さない
- `--lan-test <dir>`: 「つながっている機器」を 3D で開き、開いた直後の 5 秒 (カメラが降りてくる間) と、落ち着いた後の 5 秒の CPU 使用率と fps (`LanSpace3D.FramesDrawn`)、重いスレッド上位 3 つ (UI スレッドの番号つき) を測ってから LAN を1回走査 (かかった時間・台数・見つかった順) し、`lan_*.png` と `lan-test.txt` を保存して終了 (二重起動チェックなし)
- `--splash-shots <dir>`: 起動ロゴ付きでウィンドウを開き、150ms ごとに `splash_NN_xxxms.png` を保存して終了 (二重起動チェックなし)
- `--uninstall [--quiet]`, `--install --quiet` (サイレントインストール。`--quiet` だけでは入らない): `Core/Installer.cs`
- `--fan-agent --user <SID>`: ファンの裏方 (`Core/FanAgent.cs`)。窓を出さず、WPF の初期化より前に分岐する。SYSTEM のタスク `pc-health fan agent` が起動時に `C:\Program Files\pc-health\fan\PcHealth.exe` を動かす
- `--minimized`, `--widget`, `--page <key>`: 起動時の表示
- 二重起動時は既存のウィンドウを前に出す。

## データの流れ

- **`Core/Hub.cs` が唯一の中心**。ワーカースレッドで計測し、UI スレッドで次のイベントを出す:
  - `Tick` (約1秒ごと) → 表示中ページの `IPage` 更新
  - `FastTick` (0.2秒ごと, `FastSampler`) → 大きな数字・ゲージだけ
  - `SlowUpdated` (イベントログ, Defender, LAN 走査など遅いもの)
  - `AlertRaised` → トレイの通知
- Hub の主なプロパティ: `Settings`, `History`, `Last` (Snapshot), `Static`, `Defender`, `Issues`/`Advice`/`Verdict` (スコア), `Alerts`, `Conns`, `Lan`, `Presence`, `Power`, `Recorder`, `Fps`, `Outages`, `NetWatch`, `Automation`, `Ups`, `Peers`, `Web`, `UsageToday/Month`
- 計測: `SystemSampler` (1秒スナップショット) / `FastSampler` / `ProcessSampler` (NtQuerySystemInformation) / `Pdh` (性能カウンタ) / `GpuUsage` (タスクマネージャ方式) / `PowerMeter` (RAPL + NVML) / `Fps` (ETW)
- 判定: `Health.cs` (Issue/Alert/スコア)
- 管理者でしか読めない値: `Helper.cs` = SYSTEM で毎分動くタスクが `C:\ProgramData\pc-health` に書く (ssd/boot/crash/restore.json)
- ファン: `FanAgent` (SYSTEM で常駐) が LibreHardwareMonitor でマザーボード (Nuvoton など) と GPU のファンを1秒ごとに読み・設定どおりに回す。アプリは名前付きパイプ `PcHealth.Fans.v1` (SYSTEM・管理者・導入したユーザーだけ開ける) に1行 JSON で聞く (`Fans.Call`: status/set/test/asus/quit)。設定は `C:\ProgramData\pc-health\fans\config.json`、記録は同じ場所の `agent.log`。安全: 20% 未満にしない・CPU 90°C/GPU 87°C で調整中のファンを全開・温度が読めないカーブは全開・裏方が止まると BIOS に戻す

## 保存先

- `Core/Common.cs` の `Paths.Data` = `%LOCALAPPDATA%\PcHealth` (exe の隣に `portable.txt` があれば `exe隣\PcHealthData`)
- 読み書きは `Store.Load<T>("x.json")` / `Store.Save`。**JSON を直接 `File.WriteAllText` しない**: `SafeFile.Write` (tmp に書いてディスクへ確定 → 差し替え。停電でも空ファイルにならない) を使う。`Store` と `settings.json` は `.bak` を残し、壊れていたら `.bak` から読む (`SafeFile.LoadJson`)。
- アプリ自身のエラーは `ErrorLog.Write(場所, 例外)` → `error.log` (同じエラーは1分に1回、512 KB で `error.old.log` へ)。Task.WhenAny で時間切れにして置き去りにするタスクには `.Observed()` を付ける (付けないと後で「未監視の例外」として記録される)。設定は `settings.json` (`Core/Settings.cs`, ウィジェット設定は `WidgetConfig`)
- 長期記録: `Recorder.cs` が `history\yyyy-MM-dd.csv` に1分1行
- 主な json → 担当ファイル: devices/oui.csv=LanScanner, lan-history=LanPresence, energy/energy-days=PowerMeter/Recorder, outages/speedtests/wifi-signal/blocked=NetTools, latency_heat=NetWatch, bench/fans/usb_log=Devices, baseline/syschanges=Security, changes=Common(ChangeLog), throttle/extensions=Diag, disk-errors/windows-update=Checkup, diskfree=Tidy, ssd-wear=Hardware, app-update-skip=AppUpdates

## ページ (サイドバーの順) → ファイル → 主に使う Core

キーは `MainWindow.cs` の一覧と `--page` で使う名前。

| キー | 表示名 | ページ | 主な Core |
|---|---|---|---|
| overview | 概要 | `OverviewPage.cs` | Hub, FastSampler |
| processes | プロセス | `ProcessesPage.cs` | ProcessSampler |
| performance | パフォーマンス | `PerformancePage.cs` | SystemSampler, Charts |
| power | 電力・電気代 | `PowerPage.cs` | PowerMeter, PowerPlan |
| history | 記録 | `HistoryPage.cs` | Recorder |
| hardware | ハードウェア | `HardwarePage.cs` (+ `FpsOverlay`) | Hardware, Helper, Fps |
| fans | ファン | `FansPage.cs` (名前の変更は `Settings.FanNames`) | Fans, FanAgent |
| cleanup | 掃除・容量 | `CleanupPage.cs` | Cleaner (CleanItem, SizeScanner) |
| tidy | 整理 | `TidyPage.cs` | Tidy, AppUpdates (winget) |
| network | ネットワーク | `NetworkPage.cs` | Connections, Security(Ports) |
| nettools | 回線・安全 | `NetToolsPage.cs` | NetTools (NetUsage, SpeedTest, Geo, OutageLog, Wifi, Firewall) |
| netwatch | 回線の見張り | `NetWatchPage.cs` | NetWatch (LatencyHeat, DnsBench, Wol, Router, PortMap) |
| lan | つながっている機器 | `LanPage.cs` | LanScanner, LanPresence, Controls/LanSpace3D |
| startup | スタートアップ | `StartupPage.cs` | Startup |
| health | 健康チェック | `HealthPage.cs` | Health, Probe |
| checkup | 点検 | `CheckupPage.cs` | Checkup (Backup, TempWatch, DiskHealth, Updates, Resident, Weekly) |
| diag | 診断 | `DiagPage.cs` | Diag (WhySlow, Battery, MemoryErrors, BootBreakdown, SleepInfo, HeatTrend, Throttle, PowerLoss, Reliability, Extensions) |
| security | セキュリティ | `SecurityPage.cs` | Security (Encryption, Ports, SystemWatch, Signatures, WifiSecurity, Vpn) |
| automation | 自動化 | `AutomationPage.cs` | Automation (Rule, ScheduledJob) |
| records | レポート | `RecordsPage.cs` | Records (CsvExport, Periods, SupportSummary, PartsLog), Report |
| devices | 周辺機器・測定 | `DevicesPage.cs` | Devices (Bench, FanLog, Monitors, UsbLog, DeviceBatteries, UpsWatch) |
| multipc | ほかの PC | `MultiPcPage.cs` | Usability (Peers, WebView, PcSummary) |
| sensors | センサー・詳細 | `SensorsPage.cs` | Probe, SystemSampler |
| settings | 設定 | `SettingsPage.cs` | Settings, Hotkey, Updater, Installer |

ページを作るときに例外が出ると `Pages/ErrorPage.cs` (もう一度開く・エラーをコピー) が代わりに出る。

新しいページを足すとき: `Pages/XxxPage.cs` (`UserControl, IPage`) を作り、`MainWindow.cs` の項目一覧 (38行目付近) と `switch` (374行目付近) の両方に足す。

## Core ファイル早見表 (中の型)

| ファイル | 型 / 役割 |
|---|---|
| AppUpdates | winget の更新一覧 (表は表示幅で切る) |
| Automation | Rule, ScheduledJob, Automation, Metrics, Plans |
| Checkup | Finding, Backup, TempWatch, DiskHealth, Updates/Driver, Resident, Weekly/WeekSummary |
| Cleaner | CleanItem, Cleaner (完全削除), SizeScanner/SizeNode (フォルダ地図) |
| Common | Paths, J (PowerShell の JSON), Store, SafeFile (停電に強い保存), ErrorLog (error.log), EventReader/Ev, ChangeLog/Change (元に戻す履歴), Recycle, Ask, TaskExt (.Observed) |
| Connections | Conn, Connections (TCP/UDP 表 + 逆引き) |
| Devices | Bench, FanLog, Monitors, UsbLog, DeviceBatteries, UpsWatch, BandCompare |
| Diag | Elevated (UAC 実行), Battery, WhySlow, MemoryErrors, BootBreakdown, SleepInfo, HeatTrend, Throttle, PowerLoss, Reliability, Extensions |
| FanAgent | ファンの裏方 (SYSTEM): 読み取り・自動/固定/温度カーブ・確かめる (6秒全開)・ASUS の AsusFanControlService を止める/戻す・パイプの受け答え |
| Fans | アプリ側: FanSetting/FanInfo/FanStatus (やりとりの形), パイプの呼び出し, 裏方の導入/削除 (UAC 1回) |
| FastSampler / SystemSampler / ProcessSampler | 計測 (上記) |
| Fmt | 数値の表示形式 |
| Fps | ETW で前面アプリの FPS |
| GpuUsage / Pdh / Native | 低レベル API (Native に Nvml, Neighbors = Windows の ARP 表の読み取り・再確認 も) |
| Hardware | SsdLife, Crash (ブルースクリーン), Boot, UpdateInfo |
| Health | Issue, Alert, Health (スコア) |
| Helper | 管理者タスク (SYSTEM) の設置・読み取り |
| Hotkey | 全体ショートカット (既定 Ctrl+Alt+H) |
| Hub | 中心 (上記) |
| Installer | ユーザー単位インストール/アンインストール |
| LanPresence / LanScanner | LAN の出入り記録 / 機器探索 (約 1.5 秒: ARP 表を読む → 全アドレスに小さな UDP を1つずつ送り Windows に一斉に ARP させ、答えを表で拾う。名前は DNS (ルーターに直接 PTR)・NetBIOS・mDNS・UPnP を見つけた順に並行) |
| Loc | 英語表示 |
| Models | Level, Snapshot, History, Series, GpuSample, DiskSample, NicSample, ProcInfo… |
| NetTools | Ps (PowerShell 5.1 実行), NetUsage, SpeedTest, Geo, OutageLog, Wifi/WifiLog, Firewall |
| NetWatch | LatencyHeat, NetWatch, DnsBench, Wol/WolCheck, Router, PortMap |
| PowerMeter / PowerPlan | 電力計測 / 電源プラン (powercfg) |
| Probe | StaticInfo (機器一覧), DefenderState, HealthEvent (イベントログ) |
| Recorder | MinuteRow, AppDay, GrowingApp (長期記録) |
| Records | PartsLog, CsvExport, Periods, SupportSummary, Html |
| Report | 1ページ HTML 診断レポート |
| Security | Encryption, Ports, SystemWatch/Baseline, Signatures, InstalledApps, WifiSecurity, Vpn |
| Settings | Settings, WidgetConfig |
| Startup | スタートアップ項目の一覧と ON/OFF |
| Tidy | Folders, Duplicates, BigOld, DownloadsTidy, UnusedApps, SystemLeftovers, DiskForecast, OneDriveCheck |
| Updater | update.json を見て自動更新 (SHA-256 確認) |
| Usability | PcSummary, Peers (LAN の他 PC), WebView (スマホ用閲覧ページ), AppSearch, Transfer |

## Controls

| ファイル | 役割 |
|---|---|
| B.cs | 画面部品のビルダー (Grid の列指定, 行, アイコン, 等幅フォント判定) |
| Charts.cs | LineChart ほかグラフ (滑らかに流れる) |
| StatStrip.cs | グラフ下の平均/最高/最低 |
| Glass.cs | ガラス背景 (GlassBackdrop) |
| Motion.cs | 動きの量の設定 (描画設定に連動) |
| LanSpace3D.cs | LAN の 3D 表示。中心のルーターは回る正二十面体の光の籠 (辺を火花が走る)・光柱・回るリング・光の筋。機器はガラス球 (ルーター側の縁がルーターの光で光る、底に集光、鋭いハイライト)、オフラインは点線の幽霊。光の線はルーターの色→機器の色のグラデーションで光の粒が流れる。床は映り込み・細かい同心円・種類ごとの色の弧と名札 (`Groups`)・地図のような影の線。数秒ごとの鼓動の波 (触れた機器が光る)、このPC の足元に現在地の波紋、流れ星。走査中はレーダー・波紋・縁の進み具合の弧 (`Progress`)。開くと床が中心から立ち上がる。ラベルは球の下/上/右/左の空いた側に置く (`LayoutLabels`)。左上に台数の輪のパネル、左下に種類の凡例。操作: ドラッグ (離すと慣性)・ホイール・矢印キー/+-/Home、機器クリックでカメラが回り込み少し寄る、空きのダブルクリックで元の視点。空と床は傾き/拡大が変わったときだけ描き直す画像にして保持 (左右に回しても同じに見えるものだけを入れる)。ぼかし光は楕円でなく四角形に丸いグラデーションで描く (軽い)。60 fps 固定: `CompositionTarget.Rendering` をフレーム時刻で間引き、120/240 Hz の画面でも 60 コマ。低 GPU 設定でも表示中だけ GPU 描画 |
| `Pages/Kit.cs` | ページ共通部品 (カード, 処理中ボタン, チップ選択, 2列スクロール) |
