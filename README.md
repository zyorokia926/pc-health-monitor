# PC健康モニター / PC Health Monitor

[日本語](#日本語) | [English](#english)

---

## 日本語

Windows の PC の状態をひとつの画面で見張るアプリです (C# / WPF)。
CPU・メモリ・GPU・ディスク・温度・電力・ネットワーク・LAN の機器・セキュリティなどを計測し、スコアと「何をすればいいか」を出します。

### ダウンロード

[Releases](../../releases) から `PcHealth.exe` をダウンロードして実行してください。
.NET を同梱した単体の exe なので、ランタイムのインストールは要りません (Windows 10/11, x64)。

### 主な機能

| ページ | 内容 |
|---|---|
| 概要 / パフォーマンス / プロセス | CPU・メモリ・GPU・ディスク・ネットワークの今と推移 |
| 電力・電気代 | 消費電力 (RAPL / NVML) と電気代の目安、電源プラン |
| 記録 / レポート | 1分ごとの長期記録、CSV 出力、1ページの診断レポート |
| ハードウェア / センサー | SSD の寿命、ブルースクリーン、起動時間、FPS 表示 |
| ファン | マザーボードと GPU のファンの回転数、自動・固定・温度カーブでの調整 (初回だけ管理者の許可) |
| 掃除・容量 / 整理 | 不要ファイル、フォルダ地図、重複・古い大きなファイル、アプリの更新 (winget) |
| ネットワーク / 回線・安全 / 回線の見張り | 接続一覧、速度測定、切断記録、Wi-Fi、遅延の記録、DNS 比較、Wake-on-LAN |
| つながっている機器 | LAN の機器を探して 3D で表示、出入りの記録 |
| 健康チェック / 点検 / 診断 | 問題の判定、バックアップ・更新・温度の点検、「なぜ遅い?」 |
| セキュリティ | 暗号化、開いているポート、システムの変化、署名、VPN |
| 自動化 / 周辺機器 / ほかの PC | ルールで自動実行、ベンチマーク、USB 記録、LAN の他の PC、スマホ用閲覧ページ |

画面は日本語と英語に対応しています。

### ビルド

必要: .NET 10 SDK (Windows)

```powershell
powershell -File tools/build.ps1      # ビルド
powershell -File tools/publish.ps1    # dist/ に単体 exe と update.json を作る
```

コードの構成は [CODEMAP.md](CODEMAP.md) を見てください。

### そのほか

- `tools/WoL設定チェック.ps1`: Wake-on-LAN で起こされる側の PC で、設定を読むだけのチェック (何も変更しません)。
- 外部との通信の一覧は、アプリの「設定」→「プライバシーと通信」に書いてあります。

### ライセンス

[MIT License](LICENSE)

ファンの読み取り・調整に [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0) を使っています。

---

## English

A Windows app that watches your PC's health on one screen (C# / WPF).
It measures CPU, memory, GPU, disks, temperatures, power, network, LAN devices and security, then shows a score and what to do next.

### Download

Download `PcHealth.exe` from [Releases](../../releases) and run it.
It is a single self-contained exe with .NET included, so no runtime install is needed (Windows 10/11, x64).

### Features

| Page | What it does |
|---|---|
| Overview / Performance / Processes | Live and recent CPU, memory, GPU, disk and network usage |
| Power & cost | Power draw (RAPL / NVML), estimated electricity cost, power plans |
| History / Reports | Long-term per-minute log, CSV export, one-page diagnostic report |
| Hardware / Sensors | SSD life, blue screens, boot time, FPS overlay |
| Fans | Motherboard and GPU fan speeds; set each fan to auto, a fixed speed or a temperature curve (admin permission once) |
| Cleanup / Tidy | Junk files, folder size map, duplicates and old large files, app updates (winget) |
| Network / Line & safety / Line watch | Connection list, speed test, outage log, Wi-Fi, latency log, DNS comparison, Wake-on-LAN |
| Connected devices | Finds LAN devices and shows them in 3D, logs when they come and go |
| Health check / Checkup / Diagnostics | Problem detection, backup/update/temperature checks, "Why is it slow?" |
| Security | Encryption, open ports, system changes, signatures, VPN |
| Automation / Devices / Other PCs | Rule-based actions, benchmarks, USB log, other PCs on the LAN, phone view page |

The UI is available in Japanese and English.

### Build

Requires: .NET 10 SDK (Windows)

```powershell
powershell -File tools/build.ps1      # build
powershell -File tools/publish.ps1    # make the single exe and update.json in dist/
```

See [CODEMAP.md](CODEMAP.md) (Japanese) for the code layout.

### Other

- `tools/WoL設定チェック.ps1`: read-only Wake-on-LAN settings check, run on the PC to be woken (changes nothing).
- The list of all outside connections the app makes is in the app under Settings → Privacy and network.

### License

[MIT License](LICENSE)

Fan reading and control use [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0).
