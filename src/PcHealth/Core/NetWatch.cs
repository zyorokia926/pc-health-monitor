using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;

namespace PcHealth.Core;

// ============================================================ 22. slow hours (ping to the internet by weekday × hour)

public sealed class HeatCell
{
    public double SumMs { get; set; }
    public int Count { get; set; }
    public int Lost { get; set; }
    public double? Avg => Count > 0 ? SumMs / Count : null;
    public double LossPct => Count + Lost > 0 ? Lost * 100.0 / (Count + Lost) : 0;
}

public static class LatencyHeat
{
    private const string FileName = "latency_heat.json";
    private static List<HeatCell>? _cells;
    private static int _unsaved;

    /// <summary>7 × 24 cells, Monday first.</summary>
    public static List<HeatCell> Cells
    {
        get
        {
            _cells ??= Store.Load<List<HeatCell>>(FileName);
            while (_cells.Count < 7 * 24) _cells.Add(new HeatCell());
            return _cells;
        }
    }

    public static int Index(DateTime t) => ((int)t.DayOfWeek + 6) % 7 * 24 + t.Hour;

    public static void Add(DateTime t, double ms)
    {
        var c = Cells[Index(t)];
        if (ms < 0) c.Lost++;
        else { c.SumMs += ms; c.Count++; }
        // keep the numbers from growing forever: old weeks fade out slowly
        if (c.Count > 2000) { c.SumMs /= 2; c.Count /= 2; c.Lost /= 2; }
        if (++_unsaved >= 10) Save();
    }

    public static void Save()
    {
        _unsaved = 0;
        if (_cells != null) Store.Save(FileName, _cells);
    }

    public static void Reset()
    {
        _cells = new();
        Save();
    }
}

/// <summary>Background jobs of the network watch: internet ping for the heat map, the daily speed test, unknown devices.</summary>
public sealed class NetWatch
{
    private readonly Hub _hub;
    public double? LastInternetMs { get; private set; }
    public string? SpeedTestState { get; private set; }

    public NetWatch(Hub hub) => _hub = hub;

    public async Task Loop(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { return; }
        using var ping = new Ping();
        int n = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                double ms = await PingMs(ping, "1.1.1.1");
                if (ms < 0) ms = await PingMs(ping, "8.8.8.8");
                // with no router at all the PC is simply offline: not a slow hour
                if (_hub.GatewayIp != null) LatencyHeat.Add(DateTime.Now, ms);
                LastInternetMs = ms >= 0 ? ms : null;
                if (n % 2 == 0) await SpeedTestIfDue(ct);
                if (n % 4 == 0) await WatchUnknown();
            }
            catch (Exception) { }
            n++;
            try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { return; }
        }
    }

    private async Task SpeedTestIfDue(CancellationToken ct)
    {
        var s = _hub.Settings;
        if (!s.AutoSpeedTest || DateTime.Now.Hour != s.AutoSpeedTestHour || s.LastAutoSpeedTest?.Date == DateTime.Today) return;
        s.LastAutoSpeedTest = DateTime.Now;
        s.Save();
        SpeedTestState = "自動の速度測定中…";
        try
        {
            var r = await SpeedTest.Run((_, _) => { }, ct);
            SpeedTestState = $"{r.Time:M/d H:mm} 自動測定: ↓ {r.DownMbps:0.0} Mbps / ↑ {r.UpMbps:0.0} Mbps / 応答 {r.PingMs:0} ms";
            var hist = SpeedTest.History().Where(h => h.Time < r.Time).Take(14).ToList();
            if (hist.Count >= 5 && r.DownMbps < hist.Average(h => h.DownMbps) * 0.4)
                _hub.Raise(new Alert { Key = "speed:" + DateTime.Today.ToString("yyyyMMdd"), Level = Level.Warn, Title = "回線がいつもより遅くなっています", Detail = $"今日 {r.DownMbps:0.0} Mbps (最近の平均 {hist.Average(h => h.DownMbps):0.0} Mbps)" });
        }
        catch (Exception ex) { SpeedTestState = "自動の速度測定に失敗: " + ex.Message; }
    }

    /// <summary>For 30 minutes after an unknown device appears, look every two minutes whether it is still there.</summary>
    private async Task WatchUnknown()
    {
        if (!_hub.Settings.WatchUnknownDevices || _hub.Lan.IsScanning) return;
        var fresh = _hub.Lan.Devices.Where(d => d.Label == null && d.FirstSeen > DateTime.Now.AddMinutes(-30) && d.FirstSeen < DateTime.Now.AddMinutes(-1)).ToList();
        if (fresh.Count == 0) return;
        await _hub.ScanLan();
        foreach (var d in fresh.Where(d => d.LastSeen < DateTime.Now.AddMinutes(-5)))
            _hub.Raise(new Alert { Key = "lanleft:" + d.Mac, Level = Level.Info, Title = "知らない機器がネットワークから離れました", Detail = $"{d.DisplayName} ({d.Ip}) は {d.FirstSeen:H:mm} 〜 {d.LastSeen:H:mm} にいました" }, cooldown: TimeSpan.FromHours(6));
    }

    public static async Task<double> PingMs(Ping ping, string ip)
    {
        try
        {
            var r = await ping.SendPingAsync(IPAddress.Parse(ip), 1500);
            return r.Status == IPStatus.Success ? Math.Max(0.5, r.RoundtripTime) : -1;
        }
        catch (Exception) { return -1; }
    }
}

// ============================================================ 24. DNS speed

public sealed record DnsResult(string Name, string Server, double? Ms, int Failed, bool Current);

public static class DnsBench
{
    public static readonly (string Name, string Ip)[] Servers =
    {
        ("Cloudflare", "1.1.1.1"), ("Google", "8.8.8.8"), ("Quad9", "9.9.9.9"), ("OpenDNS", "208.67.222.222"),
        ("AdGuard", "94.140.14.14"), ("IIJ Public DNS", "103.2.57.5"),
    };

    private static readonly string[] Domains = { "www.google.com", "www.yahoo.co.jp", "www.amazon.co.jp", "www.youtube.com", "www.microsoft.com", "www.nhk.or.jp" };

    public static (int Index, string Name, List<string> Dns, bool Dhcp)? Primary()
    {
        var net = LanScanner.PrimaryNetwork();
        var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up && n.Name == net?.Nic)
            ?? NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0);
        if (nic == null) return null;
        int index;
        try { index = nic.GetIPProperties().GetIPv4Properties().Index; } catch (Exception) { return null; }
        var dns = nic.GetIPProperties().DnsAddresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToList();
        bool dhcp = true;
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{nic.Id}");
            dhcp = string.IsNullOrWhiteSpace(k?.GetValue("NameServer") as string);
        }
        catch (Exception) { }
        return (index, nic.Name, dns, dhcp);
    }

    public static async Task<List<DnsResult>> Run(Action<string> progress, CancellationToken ct)
    {
        var list = new List<(string Name, string Ip, bool Current)>();
        var p = Primary();
        foreach (var d in p?.Dns ?? new()) list.Add(($"いまの設定{(p!.Value.Dhcp ? " (ルーター)" : "")}", d, true));
        foreach (var (n, ip) in Servers) if (!list.Any(x => x.Ip == ip)) list.Add((n, ip, false));
        var results = new List<DnsResult>();
        foreach (var (name, ip, current) in list)
        {
            ct.ThrowIfCancellationRequested();
            progress($"{name} ({ip}) を測っています");
            var times = new List<double>();
            int failed = 0;
            for (int round = 0; round < 2; round++)
                foreach (var dom in Domains)
                {
                    var ms = await Query(ip, dom, ct);
                    if (ms is double m) times.Add(m); else failed++;
                }
            // the first round may fill the server's cache; take the median of all
            times.Sort();
            results.Add(new DnsResult(name, ip, times.Count > 0 ? times[times.Count / 2] : null, failed, current));
        }
        return results.OrderBy(r => r.Ms ?? 99999).ToList();
    }

    /// <summary>One A-record question over UDP; the time until the answer, or null.</summary>
    public static async Task<double?> Query(string server, string domain, CancellationToken ct)
    {
        try
        {
            var id = (ushort)Random.Shared.Next(ushort.MaxValue);
            var q = new List<byte> { (byte)(id >> 8), (byte)id, 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 };
            foreach (var label in domain.Split('.'))
            {
                q.Add((byte)label.Length);
                q.AddRange(Encoding.ASCII.GetBytes(label));
            }
            q.AddRange(new byte[] { 0, 0, 1, 0, 1 });
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await udp.SendAsync(q.ToArray(), q.Count, new IPEndPoint(IPAddress.Parse(server), 53));
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(1500);
            var r = await udp.ReceiveAsync(cts.Token);
            if (r.Buffer.Length < 12 || r.Buffer[0] != (byte)(id >> 8) || r.Buffer[1] != (byte)id) return null;
            if ((r.Buffer[3] & 0x0F) != 0) return null; // server error
            return sw.Elapsed.TotalMilliseconds;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Sets the DNS servers of one adapter (null = back to automatic). Needs admin; recorded so it can be undone.</summary>
    public static async Task<bool> Apply(int ifIndex, string[]? servers, bool record = true)
    {
        var before = Primary();
        string script = servers == null
            ? $"Set-DnsClientServerAddress -InterfaceIndex {ifIndex} -ResetServerAddresses; Clear-DnsClientCache"
            : $"Set-DnsClientServerAddress -InterfaceIndex {ifIndex} -ServerAddresses {string.Join(",", servers.Select(s => $"'{IPAddress.Parse(s)}'"))}; Clear-DnsClientCache";
        bool ok = await Ps.RunElevated(script);
        if (ok && record && before is { } b)
            ChangeLog.Add("dns", servers == null ? "DNS を自動 (ルーター) に戻しました" : $"DNS を {string.Join(", ", servers)} にしました", $"{b.Name}: 変更前 {(b.Dhcp ? "自動" : string.Join(", ", b.Dns))}",
                undo: $"{ifIndex}|{(b.Dhcp ? "dhcp" : string.Join(",", b.Dns))}");
        return ok;
    }
}

// ============================================================ 25. Wake-on-LAN

public sealed record WolCheck(string Name, bool? Ok, string Hint);

public static class Wol
{
    /// <summary>Sends the magic packet (6 × FF, then the MAC 16 times) to the broadcast addresses, three times.</summary>
    public static async Task<string?> Send(string mac)
    {
        var hex = new string(mac.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length != 12) return "MAC アドレスの形が正しくありません (例: 00-11-22-33-44-55)";
        var macBytes = Convert.FromHexString(hex);
        var packet = new byte[102];
        for (int i = 0; i < 6; i++) packet[i] = 0xFF;
        for (int i = 0; i < 16; i++) Buffer.BlockCopy(macBytes, 0, packet, 6 + i * 6, 6);
        var targets = new List<IPAddress> { IPAddress.Broadcast };
        if (LanScanner.PrimaryNetwork() is { } net)
        {
            var ip = net.Ip.GetAddressBytes();
            uint mask = net.Prefix == 0 ? 0 : uint.MaxValue << (32 - net.Prefix);
            uint addr = (uint)(ip[0] << 24 | ip[1] << 16 | ip[2] << 8 | ip[3]);
            uint bc = addr | ~mask;
            targets.Add(new IPAddress(new[] { (byte)(bc >> 24), (byte)(bc >> 16), (byte)(bc >> 8), (byte)bc }));
        }
        try
        {
            using var udp = new UdpClient { EnableBroadcast = true };
            for (int round = 0; round < 3; round++)
            {
                foreach (var t in targets)
                {
                    await udp.SendAsync(packet, packet.Length, new IPEndPoint(t, 9));
                    await udp.SendAsync(packet, packet.Length, new IPEndPoint(t, 7));
                }
                await Task.Delay(150);
            }
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Whether this PC can be woken over the LAN (reads only, changes nothing).</summary>
    public static async Task<List<WolCheck>> CheckThisPc()
    {
        var json = await Ps.Run("""
function On($v) { "$v" -match '有効|Enabled|オン|^On$' }
$out = @()
$wired = @(Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object { $_.MediaType -eq '802.3' -and $_.InterfaceDescription -notmatch 'Wi-?Fi|Wireless|Bluetooth' })
$out += [ordered]@{ n = '有線 LAN がある'; ok = ($wired.Count -gt 0); h = '有線 LAN のアダプターが見つかりません。Wi-Fi では Wake-on-LAN はほぼ使えません。' }
$armed = @(powercfg /devicequery wake_armed | ForEach-Object { $_.Trim() })
foreach ($a in $wired) {
  $out += [ordered]@{ n = "[$($a.Name)] LAN ケーブルがつながっている (MAC $($a.MacAddress))"; ok = ($a.Status -eq 'Up'); h = 'LAN ケーブルを挿してください。' }
  $props = @(Get-NetAdapterAdvancedProperty -Name $a.Name -ErrorAction SilentlyContinue)
  $magic = @($props | Where-Object { $_.DisplayName -match 'Magic Packet' -and $_.DisplayName -notmatch 'S5|Shutdown|シャットダウン' })
  if ($magic.Count -gt 0) { foreach ($p in $magic) { $out += [ordered]@{ n = "[$($a.Name)] $($p.DisplayName) = $($p.DisplayValue)"; ok = (On $p.DisplayValue); h = 'デバイスマネージャー → このアダプター → 詳細設定 で有効にしてください。' } } }
  else { $out += [ordered]@{ n = "[$($a.Name)] Wake on Magic Packet の項目はありません (ドライバーによっては項目がありません)"; ok = $null; h = '' } }
  foreach ($p in @($props | Where-Object { $_.DisplayName -match 'S5|Shutdown|シャットダウン' -and $_.DisplayName -match 'Wake|WOL|ウェイク' -and $_.DisplayName -notmatch 'Speed|速度' })) {
    $out += [ordered]@{ n = "[$($a.Name)] $($p.DisplayName) = $($p.DisplayValue)"; ok = (On $p.DisplayValue); h = 'シャットダウン状態から起こすのに必要です。詳細設定で有効にしてください。' } }
  foreach ($p in @($props | Where-Object { $_.DisplayName -match 'Energy|Green|省電力' })) {
    if (On $p.DisplayValue) { $out += [ordered]@{ n = "[$($a.Name)] $($p.DisplayName) = $($p.DisplayValue)"; ok = $null; h = '起動しないときはオフにすると直ることがあります' } } }
  $out += [ordered]@{ n = "[$($a.Name)] このアダプターでスタンバイ解除できる (電源の管理)"; ok = ($armed -contains $a.InterfaceDescription); h = 'デバイスマネージャー → このアダプター → 電源の管理 で「このデバイスで、コンピューターのスタンバイ状態を解除できるようにする」にチェックしてください。' }
}
$hb = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power' -Name HiberbootEnabled -ErrorAction SilentlyContinue).HiberbootEnabled
$he = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Power' -Name HibernateEnabled -ErrorAction SilentlyContinue).HibernateEnabled
$out += [ordered]@{ n = '高速スタートアップが無効'; ok = (($hb -ne 1) -or ($he -eq 0)); h = 'コントロールパネル → 電源オプション → 電源ボタンの動作を選択する → 現在利用可能ではない設定を変更します → 「高速スタートアップを有効にする」のチェックを外す' }
$out | ConvertTo-Json -Compress
""", 60000);
        var list = new List<WolCheck>();
        foreach (var e in J.Items(J.Parse(json)))
        {
            bool? ok = e.TryGetProperty("ok", out var v) ? v.ValueKind switch { System.Text.Json.JsonValueKind.True => true, System.Text.Json.JsonValueKind.False => false, _ => null } : null;
            list.Add(new WolCheck(J.S(e, "n"), ok, J.S(e, "h")));
        }
        list.Add(new WolCheck("BIOS の設定は Windows からは確認できません。ASUS: Advanced → APM Configuration → ErP Ready = Disabled、Power On By PCI-E = Enabled / ASRock: Advanced → ACPI Configuration → PCIE Devices Power On = Enabled", null, ""));
        return list;
    }
}

// ============================================================ 27 / 28 / 13. the router (UPnP)

public sealed record PortMap(string Proto, int External, string Internal, int InternalPort, string Description, bool Enabled);

public sealed class RouterInfo
{
    public string Ip = "", Name = "", Maker = "", Model = "", ModelNumber = "", Url = "", ExternalIp = "";
    public string? CommonUrl, ConnUrl, ConnType;
    public long? Received, Sent;
    public List<PortMap> Maps = new();
    public string? Error;
}

public static class Router
{
    /// <summary>Finds the router by UPnP (SSDP) and reads its name, model, traffic counters and opened ports.</summary>
    public static async Task<RouterInfo> Read(CancellationToken ct = default)
    {
        var info = new RouterInfo { Ip = LanScanner.PrimaryNetwork()?.Gateway?.ToString() ?? "" };
        string? location = await Discover(ct);
        if (location == null) { info.Error = "ルーターが UPnP に答えませんでした (ルーターの設定で UPnP がオフになっていると読み取れません)"; return info; }
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var xml = XDocument.Parse(await http.GetStringAsync(location, ct));
            XNamespace ns = xml.Root?.Name.Namespace ?? "";
            var dev = xml.Root?.Element(ns + "device");
            info.Name = dev?.Element(ns + "friendlyName")?.Value ?? "";
            info.Maker = dev?.Element(ns + "manufacturer")?.Value ?? "";
            info.Model = dev?.Element(ns + "modelName")?.Value ?? "";
            info.ModelNumber = dev?.Element(ns + "modelNumber")?.Value ?? "";
            info.Url = dev?.Element(ns + "presentationURL")?.Value ?? "";
            var baseUri = new Uri(location);
            foreach (var svc in xml.Descendants(ns + "service"))
            {
                var type = svc.Element(ns + "serviceType")?.Value ?? "";
                var ctrl = svc.Element(ns + "controlURL")?.Value ?? "";
                if (ctrl.Length == 0) continue;
                var url = new Uri(baseUri, ctrl).ToString();
                if (type.Contains("WANCommonInterfaceConfig")) info.CommonUrl = url;
                else if (type.Contains("WANIPConnection") || type.Contains("WANPPPConnection")) { info.ConnUrl ??= url; info.ConnType ??= type; }
            }
            await ReadCounters(info, ct);
            if (info.ConnUrl != null)
            {
                var ext = await Soap(info.ConnUrl, info.ConnType!, "GetExternalIPAddress", "", ct);
                info.ExternalIp = Tag(ext, "NewExternalIPAddress");
                for (int i = 0; i < 100; i++)
                {
                    var r = await Soap(info.ConnUrl, info.ConnType!, "GetGenericPortMappingEntry", $"<NewPortMappingIndex>{i}</NewPortMappingIndex>", ct);
                    if (r == null || !r.Contains("NewExternalPort")) break;
                    info.Maps.Add(new PortMap(Tag(r, "NewProtocol"), int.TryParse(Tag(r, "NewExternalPort"), out var ep) ? ep : 0, Tag(r, "NewInternalClient"),
                        int.TryParse(Tag(r, "NewInternalPort"), out var ip) ? ip : 0, Tag(r, "NewPortMappingDescription"), Tag(r, "NewEnabled") is "1" or "true"));
                }
            }
        }
        catch (Exception ex) { info.Error = ex.Message; }
        return info;
    }

    /// <summary>Total bytes the router passed to and from the internet (the whole home, not per device).</summary>
    public static async Task ReadCounters(RouterInfo info, CancellationToken ct = default)
    {
        if (info.CommonUrl == null) return;
        const string t = "urn:schemas-upnp-org:service:WANCommonInterfaceConfig:1";
        var rx = await Soap(info.CommonUrl, t, "GetTotalBytesReceived", "", ct);
        var tx = await Soap(info.CommonUrl, t, "GetTotalBytesSent", "", ct);
        info.Received = long.TryParse(Tag(rx, "NewTotalBytesReceived"), out var r) ? r : null;
        info.Sent = long.TryParse(Tag(tx, "NewTotalBytesSent"), out var s) ? s : null;
    }

    private static async Task<string?> Discover(CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.ReceiveTimeout = 2500;
            foreach (var st in new[] { "urn:schemas-upnp-org:device:InternetGatewayDevice:1", "urn:schemas-upnp-org:device:InternetGatewayDevice:2" })
            {
                var msg = Encoding.ASCII.GetBytes($"M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: {st}\r\n\r\n");
                await udp.SendAsync(msg, msg.Length, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900));
            }
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(3000);
            while (!cts.IsCancellationRequested)
            {
                var r = await udp.ReceiveAsync(cts.Token);
                var text = Encoding.ASCII.GetString(r.Buffer);
                var loc = text.Split("\r\n").FirstOrDefault(l => l.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase));
                if (loc != null) return loc[9..].Trim();
            }
        }
        catch (Exception) { }
        return null;
    }

    private static async Task<string?> Soap(string url, string service, string action, string args, CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
            var body = $"<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:{action} xmlns:u=\"{service}\">{args}</u:{action}></s:Body></s:Envelope>";
            var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8, "text/xml") };
            req.Headers.TryAddWithoutValidation("SOAPAction", $"\"{service}#{action}\"");
            var res = await http.SendAsync(req, ct);
            return res.IsSuccessStatusCode ? await res.Content.ReadAsStringAsync(ct) : null;
        }
        catch (Exception) { return null; }
    }

    private static string Tag(string? xml, string tag)
    {
        if (xml == null) return "";
        int a = xml.IndexOf("<" + tag + ">", StringComparison.Ordinal);
        if (a < 0) return "";
        a += tag.Length + 2;
        int b = xml.IndexOf("</" + tag + ">", a, StringComparison.Ordinal);
        return b > a ? WebUtility.HtmlDecode(xml[a..b]) : "";
    }

    public static string AdminUrl(RouterInfo? info, string? gateway) =>
        info?.Url is { Length: > 0 } u && u.StartsWith("http") ? u : $"http://{gateway ?? info?.Ip}/";

    /// <summary>A web search for the router's latest firmware (opened only when the user presses the button).</summary>
    public static string FirmwareSearchUrl(RouterInfo info) =>
        "https://www.bing.com/search?q=" + Uri.EscapeDataString($"{info.Maker} {info.Model} {info.ModelNumber} ファームウェア 最新");
}
