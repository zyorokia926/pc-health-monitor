using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace PcHealth.Core;

/// <summary>A short state of this PC, shared with other copies on the LAN and the phone view.</summary>
public sealed class PcSummary
{
    public string Host { get; set; } = Environment.MachineName;
    public string Version { get; set; } = "";
    public int Score { get; set; }
    public string Label { get; set; } = "";
    public int Level { get; set; }
    public double Cpu { get; set; }
    public double Mem { get; set; }
    public double? Gpu { get; set; }
    public double? GpuTemp { get; set; }
    public double? Board { get; set; }
    public double? Ssd { get; set; }
    public double? Watts { get; set; }
    public double FreeC { get; set; }
    public double UptimeHours { get; set; }
    public int Unread { get; set; }
    public List<string> Problems { get; set; } = new();
    public DateTime Time { get; set; } = DateTime.Now;
    public string Address { get; set; } = "";

    public static PcSummary Build(Hub hub)
    {
        var s = hub.Last;
        var p = new PcSummary
        {
            Version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "",
            Score = hub.Verdict.Score, Label = hub.Verdict.Label, Level = (int)hub.Verdict.Level,
            Unread = hub.Alerts.Count(a => !a.IsRead), Watts = hub.Power.Current?.Wall,
            Problems = hub.Issues.Concat(hub.Advice).Where(i => i.Level >= Core.Level.Warn).Select(i => i.Title).Take(6).ToList(),
        };
        if (s != null)
        {
            p.Cpu = Math.Round(s.Cpu, 1); p.Mem = Math.Round(s.MemPercent, 1); p.Gpu = s.Gpu?.Util; p.GpuTemp = s.Gpu?.Temp; p.Board = s.Acpi;
            p.Ssd = s.Disks.Where(d => d.Temp != null).Select(d => d.Temp).DefaultIfEmpty(null).Max();
            p.UptimeHours = Math.Round(s.Uptime.TotalHours, 1);
        }
        try
        {
            var c = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
            p.FreeC = Math.Round(c.AvailableFreeSpace * 100.0 / c.TotalSize, 1);
        }
        catch (Exception) { }
        return p;
    }
}

// ============================================================ 56. other PCs on the LAN

public sealed class Peers : IDisposable
{
    public const int Port = 47811;
    private readonly Hub _hub;
    private UdpClient? _server;
    private CancellationTokenSource? _cts;
    public string SummaryJson { get; set; } = "{}";
    public Dictionary<string, PcSummary> Found { get; } = new();

    public Peers(Hub hub) => _hub = hub;

    /// <summary>Starts or stops answering other copies, following the setting.</summary>
    public void Apply()
    {
        if (_hub.Settings.ShareOnLan && _server == null)
        {
            try
            {
                _cts = new CancellationTokenSource();
                _server = new UdpClient(new IPEndPoint(IPAddress.Any, Port)) { EnableBroadcast = true };
                _ = Serve(_server, _cts.Token);
            }
            catch (Exception) { _server = null; }
        }
        else if (!_hub.Settings.ShareOnLan && _server != null) Stop();
    }

    private async Task Serve(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var r = await udp.ReceiveAsync(ct);
                var text = Encoding.UTF8.GetString(r.Buffer);
                if (!text.StartsWith("PCHEALTH?")) continue;
                if (text[9..] != _hub.Settings.LanKey) continue;
                var reply = Encoding.UTF8.GetBytes("PCHEALTH!" + SummaryJson);
                await udp.SendAsync(reply, reply.Length, r.RemoteEndPoint);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception) { }
        }
    }

    /// <summary>Asks the LAN who is there; answers come back within two seconds.</summary>
    public async Task<List<PcSummary>> Discover()
    {
        var list = new List<PcSummary>();
        try
        {
            using var udp = new UdpClient(0) { EnableBroadcast = true };
            var ask = Encoding.UTF8.GetBytes("PCHEALTH?" + _hub.Settings.LanKey);
            await udp.SendAsync(ask, ask.Length, new IPEndPoint(IPAddress.Broadcast, Port));
            if (LanScanner.PrimaryNetwork() is { } net)
            {
                var ip = net.Ip.GetAddressBytes();
                uint mask = net.Prefix == 0 ? 0 : uint.MaxValue << (32 - net.Prefix);
                uint bc = (uint)(ip[0] << 24 | ip[1] << 16 | ip[2] << 8 | ip[3]) | ~mask;
                await udp.SendAsync(ask, ask.Length, new IPEndPoint(new IPAddress(new[] { (byte)(bc >> 24), (byte)(bc >> 16), (byte)(bc >> 8), (byte)bc }), Port));
            }
            using var cts = new CancellationTokenSource(2000);
            while (!cts.IsCancellationRequested)
            {
                var r = await udp.ReceiveAsync(cts.Token);
                var text = Encoding.UTF8.GetString(r.Buffer);
                if (!text.StartsWith("PCHEALTH!")) continue;
                var p = JsonSerializer.Deserialize<PcSummary>(text[9..]);
                if (p == null) continue;
                p.Address = r.RemoteEndPoint.Address.ToString();
                if (!list.Any(x => x.Host == p.Host)) list.Add(p);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { }
        foreach (var p in list) Found[p.Host] = p;
        return list.OrderBy(p => p.Host).ToList();
    }

    private void Stop()
    {
        _cts?.Cancel();
        _server?.Dispose();
        _server = null;
    }

    public void Dispose() => Stop();
}

// ============================================================ 57. read-only page for a phone on the same Wi-Fi

public sealed class WebView : IDisposable
{
    private readonly Hub _hub;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    public string SummaryJson { get; set; } = "{}";
    public string? Error { get; private set; }
    public bool Running => _listener != null;

    public WebView(Hub hub) => _hub = hub;

    public string Url
    {
        get
        {
            var ip = LanScanner.PrimaryNetwork()?.Ip.ToString() ?? "localhost";
            return $"http://{ip}:{_hub.Settings.WebPort}/?k={_hub.Settings.WebToken}";
        }
    }

    public void Apply()
    {
        Stop();
        Error = null;
        if (!_hub.Settings.WebView) return;
        try
        {
            _listener = new TcpListener(IPAddress.Any, _hub.Settings.WebPort);
            _listener.Start();
            _cts = new CancellationTokenSource();
            _ = Accept(_listener, _cts.Token);
        }
        catch (Exception ex) { Error = ex.Message; _listener = null; }
    }

    private async Task Accept(TcpListener l, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await l.AcceptTcpClientAsync(ct);
                _ = Handle(client);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception) { if (!l.Server.IsBound) break; }
        }
    }

    private async Task Handle(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 3000;
                var stream = client.GetStream();
                var buf = new byte[4096];
                int n = await stream.ReadAsync(buf).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
                var req = Encoding.ASCII.GetString(buf, 0, n);
                var first = req.Split("\r\n")[0].Split(' ');
                if (first.Length < 2 || first[0] != "GET") { await Send(stream, 405, "text/plain", "method not allowed"); return; }
                var target = first[1];
                var q = target.Contains('?') ? target[(target.IndexOf('?') + 1)..] : "";
                var path = target.Split('?')[0];
                bool ok = q.Split('&').Any(p => p == "k=" + _hub.Settings.WebToken);
                if (!ok) { await Send(stream, 403, "text/plain; charset=utf-8", "鍵が違います。PC の画面に出ている URL を開いてください。"); return; }
                if (path == "/api") await Send(stream, 200, "application/json; charset=utf-8", SummaryJson);
                else await Send(stream, 200, "text/html; charset=utf-8", Page);
            }
            catch (Exception) { }
        }
    }

    private static async Task Send(NetworkStream s, int code, string type, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var head = $"HTTP/1.1 {code} {(code == 200 ? "OK" : "Error")}\r\nContent-Type: {type}\r\nContent-Length: {bytes.Length}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n";
        await s.WriteAsync(Encoding.ASCII.GetBytes(head));
        await s.WriteAsync(bytes);
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _listener?.Stop(); } catch (Exception) { }
        _listener = null;
    }

    public void Dispose() => Stop();

    private const string Page = """
<!DOCTYPE html><html lang="ja"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>PC健康モニター</title><style>
body{margin:0;font-family:system-ui,"Hiragino Sans","Yu Gothic UI",sans-serif;background:#0a0e16;color:#e6edf3}
main{max-width:520px;margin:auto;padding:18px}h1{font-size:18px;margin:0 0 2px}.sub{color:#8b98a9;font-size:13px;margin-bottom:14px}
.score{display:flex;align-items:center;gap:16px;background:#141b29;border:1px solid #232d40;border-radius:20px;padding:16px;margin-bottom:12px}
.score b{font-size:44px}.grid{display:grid;grid-template-columns:1fr 1fr;gap:10px}
.c{background:#141b29;border:1px solid #232d40;border-radius:16px;padding:12px}.c small{color:#8b98a9}.c div{font-size:24px;font-weight:600;margin-top:2px}
.p{background:#3a1620;border:1px solid #6b2333;border-radius:12px;padding:8px 12px;margin-top:8px;font-size:14px}
.ok{color:#34d399}.warn{color:#f59e0b}.bad{color:#ef4444}
</style></head><body><main><h1 id=h>PC健康モニター</h1><div class=sub id=t>読み込み中…</div>
<div class=score><b id=s>—</b><div><div id=l style="font-size:18px;font-weight:600"></div><div class=sub id=u></div></div></div>
<div class=grid id=g></div><div id=pr></div></main><script>
const k=new URLSearchParams(location.search).get('k');
function f(v,u){return v==null?'—':(Math.round(v*10)/10)+u}
async function tick(){try{const r=await fetch('/api?k='+encodeURIComponent(k),{cache:'no-store'});const d=await r.json();
document.getElementById('h').textContent=d.Host;document.getElementById('t').textContent=new Date(d.Time).toLocaleTimeString()+' 更新 ・ 5秒ごと';
document.getElementById('s').textContent=d.Score;const l=document.getElementById('l');l.textContent=d.Label;l.className=['ok','ok','warn','bad'][d.Level];
document.getElementById('u').textContent='起動から '+f(d.UptimeHours,' 時間')+' ・ 未読の警告 '+d.Unread+' 件';
const items=[['CPU',f(d.Cpu,'%')],['メモリ',f(d.Mem,'%')],['GPU',f(d.Gpu,'%')],['GPU 温度',f(d.GpuTemp,'°C')],['SSD 温度',f(d.Ssd,'°C')],['マザーボード付近',f(d.Board,'°C')],['消費電力',f(d.Watts,' W')],['C: の空き',f(d.FreeC,'%')]];
document.getElementById('g').innerHTML=items.map(i=>'<div class=c><small>'+i[0]+'</small><div>'+i[1]+'</div></div>').join('');
document.getElementById('pr').innerHTML=(d.Problems||[]).map(p=>'<div class=p>'+p.replace(/[<>&]/g,'')+'</div>').join('');
}catch(e){document.getElementById('t').textContent='PC に届きません ('+e+')'}}
tick();setInterval(tick,5000);
</script></body></html>
""";
}

// ============================================================ 55 / 59. settings to a file, and the portable copy

public static class Transfer
{
    /// <summary>Writes the settings (with rules, parts, wake targets…) to a file to take to another PC.</summary>
    public static void Export(string file)
    {
        App.Settings.Save();
        File.Copy(Paths.File("settings.json"), file, true);
    }

    /// <summary>Reads settings from a file; the app restarts to use them. Returns an error, or null.</summary>
    public static string? Import(string file)
    {
        try
        {
            var text = File.ReadAllText(file);
            var s = JsonSerializer.Deserialize<Settings>(text);
            if (s == null) return "設定のファイルではありません。";
            // the window spots belong to the other PC's screens
            s.MainLeft = s.MainTop = null;
            s.WidgetLeft = s.WidgetTop = null;
            foreach (var w in s.Widgets) w.Left = w.Top = null;
            s.SeenEvents = App.Settings.SeenEvents;
            s.KnownCountries = App.Settings.KnownCountries;
            SafeFile.Write(Paths.File("settings.json"), JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
            return null;
        }
        catch (Exception ex) { return "読み込めませんでした: " + ex.Message; }
    }

    /// <summary>Copies the program into a folder (a USB stick) with the marker that keeps its data next to it.</summary>
    public static string? MakePortable(string folder, bool withSettings)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var src = Paths.ExeDir;
            foreach (var f in Directory.GetFiles(src))
            {
                var name = Path.GetFileName(f);
                if (name.Equals(Paths.PortableMarker, StringComparison.OrdinalIgnoreCase) || name.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) continue;
                File.Copy(f, Path.Combine(folder, name), true);
            }
            foreach (var sub in new[] { "runtimes", "ja", "Themes" }.Select(d => Path.Combine(src, d)).Where(Directory.Exists))
                CopyDir(sub, Path.Combine(folder, Path.GetFileName(sub)));
            File.WriteAllText(Path.Combine(folder, Paths.PortableMarker), "このファイルがあると、PC健康モニターは設定と記録をこのフォルダーの PcHealthData に保存します。\r\n消すと、ふつうの版と同じく %LOCALAPPDATA%\\PcHealth を使います。\r\n.NET は exe の中に入っているので、ほかに入れるものはありません。\r\n", Encoding.UTF8);
            if (withSettings)
            {
                App.Settings.Save();
                Directory.CreateDirectory(Path.Combine(folder, "PcHealthData"));
                File.Copy(Paths.File("settings.json"), Path.Combine(folder, "PcHealthData", "settings.json"), true);
            }
            ChangeLog.Add("other", "ポータブル版を作りました", folder);
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    private static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
    }
}

// ============================================================ 54. search the app

public sealed record SearchEntry(string Page, string Title, string Words);

public static class AppSearch
{
    /// <summary>Feature names and words people may type, per page.</summary>
    public static readonly SearchEntry[] Index =
    {
        new("overview", "概要", "ダッシュボード まとめ スコア CPU メモリ GPU 使用率 温度"),
        new("processes", "プロセス", "アプリ 終了 タスク 重い 一時停止 中断"),
        new("performance", "パフォーマンス", "グラフ コア クロック ディスク ネットワーク GPU エンジン VRAM"),
        new("power", "電力・電気代", "消費電力 ワット 電気代 円 kWh 電源プラン 省電力 高パフォーマンス"),
        new("history", "記録", "履歴 過去 グラフ 一日 温度の記録"),
        new("hardware", "ハードウェア", "部品 SSD 寿命 ブルースクリーン クラッシュ ドライバー BIOS 起動時間"),
        new("cleanup", "掃除・容量", "一時ファイル キャッシュ ごみ箱 空き容量 フォルダーの大きさ"),
        new("tidy", "整理", "アプリの更新 アップデート 一括更新 winget 新しい版 重複 同じファイル 大きいファイル 古いファイル ダウンロード インストーラー 使っていないアプリ アンインストール WinSxS Windows.old 満杯 予測 OneDrive 同期"),
        new("network", "ネットワーク", "通信量 アプリごと 接続 IP アドレス 速度"),
        new("nettools", "回線・安全", "速度測定 スピードテスト 応答 ping 国 ファイアウォール Wi-Fi 電波 電波の強さ 移り変わり チャネル"),
        new("netwatch", "回線の見張り", "切断 途切れ 遅い時間帯 ヒートマップ 自動測定 DNS 速い Wake-on-LAN WoL 起動 ルーター 管理画面 ファームウェア UPnP ポート 通信量 知らない機器"),
        new("lan", "つながっている機器", "LAN Wi-Fi 機器 スマホ 新しい機器 MAC"),
        new("startup", "スタートアップ", "起動 自動起動 常駐 オフ"),
        new("health", "健康チェック", "警告 通知 気になる点 アドバイス Defender"),
        new("checkup", "点検", "バックアップ 復元ポイント 温度の比較 週のレポート Windows Update デバイスの問題"),
        new("diag", "診断", "なぜ重い 遅い 原因 バッテリー 電池 劣化 メモリエラー WHEA メモリ診断 起動の遅さ スリープ 起きる 復帰 ほこり 温度の上昇 速度低下 スロットリング 電源が切れる Kernel-Power 41 信頼性 拡張機能 ブラウザー"),
        new("security", "セキュリティ", "BitLocker 暗号化 回復キー ポート 開いている 新しいアプリ サービス タスク hosts DNS 管理者 署名 Wi-Fi 暗号 公衆 VPN 漏れ IP"),
        new("automation", "自動化", "ルール 条件 自動 通知を止める おやすみ 時間帯 ゲームモード 予定 スケジュール 定期 掃除 休憩"),
        new("records", "レポート", "CSV Excel 書き出し 月 レポート 比較 PDF サポート まとめ 部品 保証 変更の記録 元に戻す 履歴"),
        new("devices", "周辺機器・測定", "ベンチマーク 速さ 測定 ファン 回転 モニター リフレッシュレート Hz HDR USB 抜き差し マウス イヤホン バッテリー残量 UPS 停電 シャットダウン"),
        new("sensors", "センサー・詳細", "センサー 温度 ファン 詳細 クロック"),
        new("multipc", "ほかの PC", "複数 PC まとめて LAN 共有 スマホ 携帯 Web 見る"),
        new("settings", "設定", "起動 ウィジェット テーマ ダーク ライト 言語 ショートカット 通知 電気代 単価 更新 かんたん 詳しい 書き出し 読み込み ポータブル USB"),
    };

    public static List<SearchEntry> Find(string text)
    {
        var words = text.Trim().Split(' ', '　').Where(w => w.Length > 0).ToArray();
        if (words.Length == 0) return new();
        return Index.Select(e => (e, score: words.Sum(w => (e.Title.Contains(w, StringComparison.OrdinalIgnoreCase) ? 3 : 0) + (e.Words.Contains(w, StringComparison.OrdinalIgnoreCase) ? 1 : 0))))
            .Where(x => x.score > 0 && words.All(w => (x.e.Title + " " + x.e.Words).Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(x => x.score).Select(x => x.e).Take(8).ToList();
    }
}
