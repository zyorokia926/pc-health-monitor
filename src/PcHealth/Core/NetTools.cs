using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PcHealth.Core;

/// <summary>Runs Windows PowerShell 5.1 (it can reach the WinRT network APIs) and returns its output.</summary>
public static class Ps
{
    public static async Task<string> Run(string script, int timeoutMs = 60000)
    {
        var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes("[Console]::OutputEncoding = [Text.Encoding]::UTF8\n" + script)))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
        using var p = Process.Start(psi)!;
        var read = p.StandardOutput.ReadToEndAsync();
        _ = p.StandardError.ReadToEndAsync();
        var done = await Task.WhenAny(read, Task.Delay(timeoutMs));
        if (done != read) { try { p.Kill(true); } catch (Exception) { } return ""; }
        return await read;
    }

    /// <summary>Runs a script as administrator (Windows shows the UAC prompt). False when cancelled.</summary>
    public static async Task<bool> RunElevated(string script)
    {
        var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)))
        { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        try
        {
            using var p = Process.Start(psi)!;
            await p.WaitForExitAsync();
            return p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}

// ---------------- per-app data usage

public sealed record AppUsage(string Id, string Name, long Down, long Up)
{
    public long Total => Down + Up;
}

/// <summary>Data used per app, as Windows counts it (Settings → Network → Data usage).</summary>
public static class NetUsage
{
    private const string Script = """
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$null = [Windows.Networking.Connectivity.NetworkInformation, Windows.Networking.Connectivity, ContentType = WindowsRuntime]
$asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
function Await($op, $type) { $t = $asTask.MakeGenericMethod($type).Invoke($null, @($op)); $null = $t.Wait(-1); $t.Result }
$states = New-Object Windows.Networking.Connectivity.NetworkUsageStates
$states.Roaming = 'Any'; $states.Shared = 'Any'
$out = @{}
foreach ($range in @(@('today', (Get-Date).Date), @('month', (Get-Date -Day 1).Date))) {
  $rows = @{}
  foreach ($p in [Windows.Networking.Connectivity.NetworkInformation]::GetConnectionProfiles()) {
    try {
      $op = $p.GetAttributedNetworkUsageAsync([DateTimeOffset]$range[1], [DateTimeOffset](Get-Date), $states)
      $list = Await $op ([System.Collections.Generic.IReadOnlyList[Windows.Networking.Connectivity.AttributedNetworkUsage]])
      foreach ($u in $list) {
        $k = [string]$u.AttributionId
        if (-not $rows.ContainsKey($k)) { $rows[$k] = @{ id = $k; name = [string]$u.AttributionName; down = 0.0; up = 0.0 } }
        $rows[$k].down += [double]$u.BytesReceived; $rows[$k].up += [double]$u.BytesSent
      }
    } catch { }
  }
  $out[$range[0]] = @($rows.Values)
}
$out | ConvertTo-Json -Depth 4 -Compress
""";

    public static async Task<(List<AppUsage> Today, List<AppUsage> Month)> Read()
    {
        string json = await Ps.Run(Script, 90000);
        var today = new List<AppUsage>();
        var month = new List<AppUsage>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            foreach (var (key, list) in new[] { ("today", today), ("month", month) })
            {
                if (!doc.RootElement.TryGetProperty(key, out var arr)) continue;
                var items = arr.ValueKind == JsonValueKind.Array ? arr.EnumerateArray().ToList() : new List<JsonElement> { arr };
                foreach (var e in items)
                {
                    string id = e.GetProperty("id").GetString() ?? "";
                    string name = e.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    list.Add(new AppUsage(id, NiceName(id, name), (long)e.GetProperty("down").GetDouble(), (long)e.GetProperty("up").GetDouble()));
                }
            }
        }
        catch (Exception) { }
        return (Merge(today), Merge(month));
    }

    private static List<AppUsage> Merge(List<AppUsage> l) =>
        l.GroupBy(a => a.Name).Select(g => new AppUsage(g.First().Id, g.Key, g.Sum(a => a.Down), g.Sum(a => a.Up))).OrderByDescending(a => a.Total).ToList();

    /// <summary>"\device\harddiskvolume3\program files\google\chrome\application\chrome.exe" → "chrome.exe"; packages → their short name.</summary>
    public static string NiceName(string id, string name)
    {
        if (!string.IsNullOrWhiteSpace(name)) return name;
        if (string.IsNullOrEmpty(id)) return "Windows (システム)";
        if (id.Contains('\\')) return Path.GetFileName(id);
        // package family name like Microsoft.WindowsStore_8wekyb3d8bbwe
        var pkg = id.Split('_')[0];
        return pkg.Replace("Microsoft.", "") + " (ストアアプリ)";
    }
}

// ---------------- speed test

public sealed record SpeedResult(DateTime Time, double DownMbps, double UpMbps, double PingMs, double JitterMs);

/// <summary>Speed test against Cloudflare's public test server (speed.cloudflare.com).</summary>
public static class SpeedTest
{
    private const string Host = "https://speed.cloudflare.com";
    private static string File => Path.Combine(App.DataDir, "speedtests.json");

    public static async Task<SpeedResult> Run(Action<string, double> progress, CancellationToken ct)
    {
        using var http = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(1) }) { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PcHealthMonitor/1.0");
        // latency: small requests, median and spread
        var pings = new List<double>();
        for (int i = 0; i < 12; i++)
        {
            ct.ThrowIfCancellationRequested();
            var sw = Stopwatch.StartNew();
            using (var r = await http.GetAsync($"{Host}/__down?bytes=0", HttpCompletionOption.ResponseHeadersRead, ct)) { }
            if (i > 1) pings.Add(sw.Elapsed.TotalMilliseconds);
            progress("応答の速さを測っています", (i + 1) / 12.0 * 0.15);
        }
        pings.Sort();
        double ping = pings[pings.Count / 2];
        double jitter = pings.Zip(pings.Skip(1), (a, b) => Math.Abs(b - a)).DefaultIfEmpty(0).Average();

        double down = await Transfer(http, true, s => progress("下り (ダウンロード) を測っています", 0.15 + s * 0.5), ct);
        double up = await Transfer(http, false, s => progress("上り (アップロード) を測っています", 0.65 + s * 0.35), ct);
        var res = new SpeedResult(DateTime.Now, down, up, ping, jitter);
        var all = History();
        all.Insert(0, res);
        try { System.IO.File.WriteAllText(File, JsonSerializer.Serialize(all.Take(50).ToList())); } catch (Exception) { }
        return res;
    }

    /// <summary>Four streams for about 8 seconds; returns Mbps.</summary>
    private static async Task<double> Transfer(HttpClient http, bool download, Action<double> progress, CancellationToken ct)
    {
        long total = 0;
        var sw = Stopwatch.StartNew();
        const double seconds = 8;
        var payload = new byte[4_000_000];
        Random.Shared.NextBytes(payload);
        async Task Worker()
        {
            while (sw.Elapsed.TotalSeconds < seconds && !ct.IsCancellationRequested)
            {
                if (download)
                {
                    using var r = await http.GetAsync($"{Host}/__down?bytes=25000000", HttpCompletionOption.ResponseHeadersRead, ct);
                    await using var s = await r.Content.ReadAsStreamAsync(ct);
                    var buf = new byte[81920];
                    int n;
                    while ((n = await s.ReadAsync(buf, ct)) > 0)
                    {
                        Interlocked.Add(ref total, n);
                        progress(Math.Min(1, sw.Elapsed.TotalSeconds / seconds));
                        if (sw.Elapsed.TotalSeconds >= seconds) break;
                    }
                }
                else
                {
                    using var content = new ByteArrayContent(payload);
                    using var r = await http.PostAsync($"{Host}/__up", content, ct);
                    Interlocked.Add(ref total, payload.Length);
                    progress(Math.Min(1, sw.Elapsed.TotalSeconds / seconds));
                }
            }
        }
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Worker()));
        return total * 8 / 1e6 / Math.Max(0.5, sw.Elapsed.TotalSeconds);
    }

    public static List<SpeedResult> History()
    {
        try { if (System.IO.File.Exists(File)) return JsonSerializer.Deserialize<List<SpeedResult>>(System.IO.File.ReadAllText(File)) ?? new(); }
        catch (Exception) { }
        return new();
    }
}

// ---------------- country of an IP address

/// <summary>
/// Country of public IP addresses, from the regional internet registries' published allocation lists
/// (downloaded only when the user asks; kept on disk). Works offline afterwards.
/// </summary>
public static class Geo
{
    private static readonly string Dir = Path.Combine(App.DataDir, "geo");
    private static readonly string[] Sources =
    {
        "https://ftp.apnic.net/stats/apnic/delegated-apnic-latest",
        "https://ftp.arin.net/pub/stats/arin/delegated-arin-extended-latest",
        "https://ftp.ripe.net/pub/stats/ripencc/delegated-ripencc-latest",
        "https://ftp.lacnic.net/pub/stats/lacnic/delegated-lacnic-latest",
        "https://ftp.afrinic.net/pub/stats/afrinic/delegated-afrinic-latest",
    };
    private static (uint Start, uint End, string Cc)[] _v4 = Array.Empty<(uint, uint, string)>();
    private static (ulong Start, ulong End, string Cc)[] _v6 = Array.Empty<(ulong, ulong, string)>();
    private static bool _loaded;

    public static bool Available => File.Exists(Path.Combine(Dir, "ranges.txt"));
    public static DateTime? Updated => Available ? File.GetLastWriteTime(Path.Combine(Dir, "ranges.txt")) : null;

    public static async Task Download(Action<string> progress)
    {
        Directory.CreateDirectory(Dir);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PcHealthMonitor/1.0");
        var sb = new StringBuilder();
        int i = 0;
        foreach (var url in Sources)
        {
            i++;
            progress($"国の情報をダウンロードしています ({i}/{Sources.Length}: {new Uri(url).Host})");
            string text = await http.GetStringAsync(url);
            foreach (var line in text.Split('\n'))
            {
                var c = line.Split('|');
                if (c.Length < 7 || c[1].Length != 2 || c[1] == "ZZ" || (c[6].Trim() != "allocated" && c[6].Trim() != "assigned")) continue;
                if (c[2] == "ipv4" || c[2] == "ipv6") sb.Append(c[2]).Append('|').Append(c[1]).Append('|').Append(c[3]).Append('|').Append(c[4]).Append('\n');
            }
        }
        File.WriteAllText(Path.Combine(Dir, "ranges.txt"), sb.ToString());
        _loaded = false;
        Load();
    }

    private static void Load()
    {
        if (_loaded || !Available) return;
        _loaded = true;
        var v4 = new List<(uint, uint, string)>();
        var v6 = new List<(ulong, ulong, string)>();
        foreach (var line in File.ReadLines(Path.Combine(Dir, "ranges.txt")))
        {
            var c = line.Split('|');
            if (c.Length < 4) continue;
            try
            {
                if (c[0] == "ipv4")
                {
                    uint start = ToUint(IPAddress.Parse(c[2]));
                    uint count = uint.Parse(c[3]);
                    v4.Add((start, start + count - 1, c[1]));
                }
                else
                {
                    ulong start = ToUlong(IPAddress.Parse(c[2]));
                    int len = int.Parse(c[3]);
                    ulong span = len >= 64 ? 0 : (len == 0 ? ulong.MaxValue : (1UL << (64 - len)) - 1);
                    v6.Add((start, start + span, c[1]));
                }
            }
            catch (Exception) { }
        }
        _v4 = v4.OrderBy(r => r.Item1).ToArray();
        _v6 = v6.OrderBy(r => r.Item1).ToArray();
    }

    private static uint ToUint(IPAddress ip) { var b = ip.GetAddressBytes(); return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]); }
    private static ulong ToUlong(IPAddress ip) { var b = ip.GetAddressBytes(); ulong v = 0; for (int i = 0; i < 8; i++) v = v << 8 | b[i]; return v; }

    /// <summary>Two-letter country code, or null (private address, unknown, or no data).</summary>
    public static string? Country(string ipText)
    {
        Load();
        if (!IPAddress.TryParse(ipText, out var ip)) return null;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            uint v = ToUint(ip);
            int lo = 0, hi = _v4.Length - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (v < _v4[mid].Start) hi = mid - 1;
                else if (v > _v4[mid].End) lo = mid + 1;
                else return _v4[mid].Cc;
            }
        }
        else
        {
            ulong v = ToUlong(ip);
            int lo = 0, hi = _v6.Length - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (v < _v6[mid].Start) hi = mid - 1;
                else if (v > _v6[mid].End) lo = mid + 1;
                else return _v6[mid].Cc;
            }
        }
        return null;
    }

    // RegionInfo names come out in mixed languages (e.g. "新加坡" in Chinese), so common ones are fixed here
    private static readonly Dictionary<string, string> Ja = new(StringComparer.OrdinalIgnoreCase)
    {
        ["JP"] = "日本", ["US"] = "アメリカ", ["SG"] = "シンガポール", ["CN"] = "中国", ["KR"] = "韓国", ["TW"] = "台湾", ["HK"] = "香港",
        ["GB"] = "イギリス", ["DE"] = "ドイツ", ["FR"] = "フランス", ["NL"] = "オランダ", ["IE"] = "アイルランド", ["SE"] = "スウェーデン",
        ["FI"] = "フィンランド", ["NO"] = "ノルウェー", ["DK"] = "デンマーク", ["CH"] = "スイス", ["AT"] = "オーストリア", ["BE"] = "ベルギー",
        ["IT"] = "イタリア", ["ES"] = "スペイン", ["PT"] = "ポルトガル", ["PL"] = "ポーランド", ["CZ"] = "チェコ", ["RU"] = "ロシア", ["UA"] = "ウクライナ",
        ["TR"] = "トルコ", ["IL"] = "イスラエル", ["AE"] = "アラブ首長国連邦", ["SA"] = "サウジアラビア", ["IN"] = "インド", ["TH"] = "タイ",
        ["VN"] = "ベトナム", ["MY"] = "マレーシア", ["ID"] = "インドネシア", ["PH"] = "フィリピン", ["AU"] = "オーストラリア", ["NZ"] = "ニュージーランド",
        ["CA"] = "カナダ", ["MX"] = "メキシコ", ["BR"] = "ブラジル", ["AR"] = "アルゼンチン", ["CL"] = "チリ", ["ZA"] = "南アフリカ", ["EG"] = "エジプト",
        ["LU"] = "ルクセンブルク", ["RO"] = "ルーマニア", ["BG"] = "ブルガリア", ["HU"] = "ハンガリー", ["GR"] = "ギリシャ", ["KZ"] = "カザフスタン",
        ["EU"] = "ヨーロッパ (国の指定なし)", ["AP"] = "アジア太平洋 (国の指定なし)",
    };

    /// <summary>Country name: Japanese for common ones (English when the app is in English), otherwise the English name.</summary>
    public static string Name(string cc)
    {
        try
        {
            if (!Loc.English && Ja.TryGetValue(cc, out var ja)) return ja;
            return new RegionInfo(cc).EnglishName;
        }
        catch (Exception) { return cc; }
    }
}

// ---------------- connection outages

public sealed record Outage(DateTime Start, DateTime End, string Kind)
{
    public TimeSpan Length => End - Start;
}

/// <summary>Records when the router or the internet stopped answering.</summary>
public sealed class OutageLog
{
    private static string File => Path.Combine(App.DataDir, "outages.json");
    private DateTime? _routerDown, _netDown;
    private int _routerFails, _netFails;
    public List<Outage> Items { get; private set; } = Load();
    public bool RouterDown => _routerDown != null;
    public bool InternetDown => _netDown != null;
    public DateTime? DownSince => _routerDown ?? _netDown;

    /// <summary>Feed one router ping and (optionally) one internet ping; three misses in a row count as an outage.</summary>
    public Outage? Feed(bool routerOk, bool? internetOk)
    {
        Outage? ended = null;
        var now = DateTime.Now;
        _routerFails = routerOk ? 0 : _routerFails + 1;
        if (_routerFails >= 3 && _routerDown == null) _routerDown = now.AddSeconds(-3);
        if (routerOk && _routerDown != null) { ended = Add(new Outage(_routerDown.Value, now, "ルーターまで")); _routerDown = null; }
        if (internetOk != null)
        {
            _netFails = internetOk.Value ? 0 : _netFails + 1;
            if (_netFails >= 3 && _netDown == null && _routerDown == null) _netDown = now.AddSeconds(-10);
            if (internetOk.Value && _netDown != null) { ended = Add(new Outage(_netDown.Value, now, "インターネット")); _netDown = null; }
        }
        return ended;
    }

    private Outage Add(Outage o)
    {
        Items.Insert(0, o);
        if (Items.Count > 500) Items.RemoveRange(500, Items.Count - 500);
        try { System.IO.File.WriteAllText(File, JsonSerializer.Serialize(Items)); } catch (Exception) { }
        return o;
    }

    private static List<Outage> Load()
    {
        try { if (System.IO.File.Exists(File)) return JsonSerializer.Deserialize<List<Outage>>(System.IO.File.ReadAllText(File)) ?? new(); }
        catch (Exception) { }
        return new();
    }
}

// ---------------- Wi-Fi

public sealed record WifiNow(string Ssid, int Signal, int Channel, string Band, string Radio, string Rate);
public sealed record WifiNet(string Ssid, int Signal, int Channel);

public static class Wifi
{
    private static string Netsh(string args)
    {
        try
        {
            var psi = new ProcessStartInfo("netsh.exe", args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage),
            };
            using var p = Process.Start(psi)!;
            string s = p.StandardOutput.ReadToEnd();
            p.WaitForExit(8000);
            return s;
        }
        catch (Exception) { return ""; }
    }

    /// <summary>The Wi-Fi this PC is connected to now (interfaces only, no scan). HasWifi is false without Wi-Fi.</summary>
    public static (bool HasWifi, WifiNow? Now) Current()
    {
        string iface = Netsh("wlan show interfaces");
        if (iface.Length == 0 || Regex.IsMatch(iface, "wlansvc|実行されていません|is not running", RegexOptions.IgnoreCase) || !iface.Contains("SSID"))
            return (false, null);
        string V(string pattern) => Regex.Match(iface, pattern, RegexOptions.Multiline) is { Success: true } m ? m.Groups[1].Value.Trim() : "";
        string ssid = V(@"^\s*SSID\s*:\s*(.+)$");
        if (ssid.Length == 0) return (true, null);
        int.TryParse(V(@"(?:信号|Signal)\s*:\s*(\d+)"), out int sig);
        int.TryParse(V(@"(?:チャネル|Channel)\s*:\s*(\d+)"), out int ch);
        return (true, new WifiNow(ssid, sig, ch, V(@"(?:バンド|Band)\s*:\s*(.+)$"), V(@"(?:無線の種類|Radio type)\s*:\s*(.+)$"), V(@"(?:受信速度|Receive rate).*:\s*(.+)$")));
    }

    /// <summary>Null when this PC has no Wi-Fi (or the Wi-Fi service is off).</summary>
    public static (WifiNow? Now, List<WifiNet> Nearby, string? Problem) Read()
    {
        var (has, now) = Current();
        if (!has) return (null, new(), "この PC には Wi-Fi がないか、Wi-Fi のサービスが動いていません (有線でつながっています)");
        var nets = new List<WifiNet>();
        string scan = Netsh("wlan show networks mode=bssid");
        string? cur = null;
        foreach (var line in scan.Split('\n'))
        {
            var m = Regex.Match(line, @"^SSID \d+\s*:\s*(.*)$");
            if (m.Success) { cur = m.Groups[1].Value.Trim(); continue; }
            var sm = Regex.Match(line, @"(?:信号|Signal)\s*:\s*(\d+)%");
            if (sm.Success && cur != null) { nets.Add(new WifiNet(cur.Length == 0 ? "(名前なし)" : cur, int.Parse(sm.Groups[1].Value), 0)); continue; }
            var cm = Regex.Match(line, @"(?:チャネル|Channel)\s*:\s*(\d+)");
            if (cm.Success && nets.Count > 0 && nets[^1].Channel == 0) nets[^1] = nets[^1] with { Channel = int.Parse(cm.Groups[1].Value) };
        }
        return (now, nets, null);
    }
}

/// <summary>The Wi-Fi signal once a minute, kept for 7 days, to see when and where it gets weak.</summary>
public static class WifiLog
{
    public sealed record Point(DateTime Time, int Signal, int Channel, string Ssid);

    private const string FileName = "wifi-signal.json";
    private static readonly object Gate = new();
    private static List<Point>? _points;
    private static DateTime _saved = DateTime.MinValue;

    public static List<Point> Points
    {
        get { lock (Gate) return (_points ??= Store.Load<List<Point>>(FileName)).ToList(); }
    }

    /// <summary>Reads the signal and keeps it; keeps nothing when the PC is not on Wi-Fi. False when it has no Wi-Fi at all.</summary>
    public static bool Sample()
    {
        var (has, now) = Wifi.Current();
        if (!has || now == null || now.Signal <= 0) return has;
        lock (Gate)
        {
            _points ??= Store.Load<List<Point>>(FileName);
            _points.Add(new Point(DateTime.Now, now.Signal, now.Channel, now.Ssid));
            _points.RemoveAll(p => p.Time < DateTime.Now.AddDays(-7));
            if (DateTime.Now - _saved > TimeSpan.FromMinutes(10)) { Store.Save(FileName, _points); _saved = DateTime.Now; }
        }
        return true;
    }

    public static void Flush()
    {
        lock (Gate) if (_points != null) Store.Save(FileName, _points);
    }
}

// ---------------- blocking an app's network access

/// <summary>Firewall rules made by this app (group "PC健康モニター"); adding or removing one asks for UAC.</summary>
public static class Firewall
{
    private const string Group = "PC健康モニター";
    private static string File => Path.Combine(App.DataDir, "blocked.json");

    public static List<string> Blocked()
    {
        try { if (System.IO.File.Exists(File)) return JsonSerializer.Deserialize<List<string>>(System.IO.File.ReadAllText(File)) ?? new(); }
        catch (Exception) { }
        return new();
    }

    private static void Save(List<string> l) { try { System.IO.File.WriteAllText(File, JsonSerializer.Serialize(l)); } catch (Exception) { } }

    private static string Q(string s) => "'" + s.Replace("'", "''") + "'";

    public static async Task<bool> Block(string exePath)
    {
        string name = $"{Group}: {Path.GetFileName(exePath)} の通信を止める";
        string script = $"""
$ErrorActionPreference = 'Stop'
Remove-NetFirewallRule -DisplayName {Q(name)} -ErrorAction SilentlyContinue
New-NetFirewallRule -DisplayName {Q(name)} -Group {Q(Group)} -Direction Outbound -Program {Q(exePath)} -Action Block -Profile Any | Out-Null
New-NetFirewallRule -DisplayName {Q(name)} -Group {Q(Group)} -Direction Inbound -Program {Q(exePath)} -Action Block -Profile Any | Out-Null
exit 0
""";
        bool ok = await Ps.RunElevated(script) && await IsBlocked(exePath);
        if (ok) { var l = Blocked(); if (!l.Contains(exePath, StringComparer.OrdinalIgnoreCase)) l.Add(exePath); Save(l); }
        return ok;
    }

    public static async Task<bool> Unblock(string exePath)
    {
        string name = $"{Group}: {Path.GetFileName(exePath)} の通信を止める";
        bool ok = await Ps.RunElevated($"Remove-NetFirewallRule -DisplayName {Q(name)} -ErrorAction SilentlyContinue\nexit 0") && !await IsBlocked(exePath);
        if (ok) { var l = Blocked(); l.RemoveAll(p => p.Equals(exePath, StringComparison.OrdinalIgnoreCase)); Save(l); }
        return ok;
    }

    /// <summary>Whether a rule of ours blocks this program (reading rules needs no admin).</summary>
    public static async Task<bool> IsBlocked(string exePath)
    {
        string out_ = await Ps.Run($"(Get-NetFirewallRule -Group {Q(Group)} -ErrorAction SilentlyContinue | Get-NetFirewallApplicationFilter | Where-Object {{ $_.Program -eq {Q(exePath)} }} | Measure-Object).Count", 30000);
        return int.TryParse(out_.Trim(), out int n) && n > 0;
    }
}
