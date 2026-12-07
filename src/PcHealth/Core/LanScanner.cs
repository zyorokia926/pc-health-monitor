using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace PcHealth.Core;

public sealed class LanDevice
{
    public string Mac { get; set; } = "";
    public string Ip { get; set; } = "";
    public string? DnsName { get; set; }
    public string? NetbiosName { get; set; }
    public string? MdnsName { get; set; }
    public string? UpnpName { get; set; }
    public string? UpnpMaker { get; set; }
    public string? UpnpModel { get; set; }
    public string? UpnpType { get; set; }
    public string? Vendor { get; set; }
    public string? Label { get; set; }
    public DateTime FirstSeen { get; set; }
    public DateTime LastSeen { get; set; }
    public List<int> OpenPorts { get; set; } = new();
    public bool PortsChecked { get; set; }

    // not stored
    [System.Text.Json.Serialization.JsonIgnore] public bool Online { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public double? PingMs { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool IsGateway { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool IsSelf { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool IsNew { get; set; }

    public bool RandomMac => Mac.Length >= 2 && (Convert.ToByte(Mac[..2], 16) & 0x02) != 0;

    public string DisplayName =>
        Label ?? UpnpName ?? Clean(MdnsName) ?? NetbiosName ?? Clean(DnsName) ?? (IsGateway ? "ルーター" : IsSelf ? Environment.MachineName : Vendor ?? "不明な機器");

    private static string? Clean(string? n)
    {
        if (string.IsNullOrEmpty(n)) return null;
        foreach (var suffix in new[] { ".local", ".lan", ".home", ".localdomain", ".domain", ".flets-east.jp", ".flets-west.jp" })
            if (n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return n[..^suffix.Length];
        return n;
    }

    public string Type
    {
        get
        {
            if (IsSelf) return "このPC";
            if (IsGateway) return "ルーター";
            string all = $"{Label} {UpnpName} {UpnpModel} {UpnpType} {UpnpMaker} {MdnsName} {NetbiosName} {DnsName} {Vendor}".ToLowerInvariant();
            bool Has(params string[] w) => w.Any(x => all.Contains(x));
            if (Has("iphone", "android", "galaxy", "pixel", "xperia", "aquos-phone", "arrows", "oppo", "redmi")) return "スマートフォン";
            if (Has("ipad", "tablet", "fire hd", "mediapad")) return "タブレット";
            if (Has("macbook", "laptop", "notebook", "thinkpad", "surface")) return "ノートPC";
            if (Has("imac", "mac-mini", "macmini", "desktop", "-pc", "pc-")) return "パソコン";
            if (Has("printer", "epson", "canon", "brother", "ricoh", "kyocera", "lexmark") || OpenPorts.Contains(9100) || OpenPorts.Contains(631)) return "プリンター";
            if (Has("playstation", "ps4", "ps5", "xbox", "nintendo", "switch")) return "ゲーム機";
            if (Has("chromecast", "fire tv", "firetv", "apple tv", "appletv", "roku") || OpenPorts.Contains(8008)) return "メディア機器";
            if (Has("bravia", "regza", "aquos", "viera", "tv", "mediarenderer", "dlna")) return "テレビ";
            if (Has("echo", "alexa", "google home", "nest", "homepod", "sonos", "speaker")) return "スマートスピーカー";
            if (Has("camera", "ipcam", "tapo") || OpenPorts.Contains(554)) return "カメラ";
            if (Has("nas", "synology", "qnap", "diskstation", "linkstation", "terastation")) return "NAS";
            if (Has("switchbot", "nature remo", "hue", "tuya", "espressif", "esp_", "esp-", "smart plug")) return "スマート家電";
            if (Has("router", "access point", "wlan", "wireless", "aterm", "buffalo", "tp-link", "deco")) return "ネットワーク機器";
            if (Has("apple")) return "Apple 製品";
            if (OpenPorts.Contains(62078)) return "iPhone / iPad";
            if (OpenPorts.Contains(3389) || OpenPorts.Contains(445)) return "パソコン";
            if (RandomMac) return "スマホ・タブレット (推定)";
            return "不明";
        }
    }

    public string Glyph => Type switch
    {
        "このPC" => "",
        "ルーター" or "ネットワーク機器" => "",
        "スマートフォン" or "スマホ・タブレット (推定)" or "iPhone / iPad" => "",
        "タブレット" => "",
        "ノートPC" => "",
        "パソコン" => "",
        "プリンター" => "",
        "ゲーム機" => "",
        "メディア機器" or "テレビ" => "",
        "スマートスピーカー" => "",
        "カメラ" => "",
        "NAS" => "",
        _ => "",
    };
}

/// <summary>
/// Finds the devices on this PC's local network: ARP sweep of the subnet, then names from
/// DNS, NetBIOS, mDNS and UPnP (SSDP). Talks only to addresses inside the local subnet.
/// </summary>
public sealed class LanScanner
{
    private static readonly string Dir = Paths.Data;
    private static readonly string StorePath = System.IO.Path.Combine(Dir, "devices.json");
    public static readonly string OuiPath = System.IO.Path.Combine(Dir, "oui.csv");

    private readonly Dictionary<string, LanDevice> _known = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string>? _oui;
    private readonly object _lock = new();

    public bool IsScanning { get; private set; }
    public DateTime? LastScan { get; private set; }
    public string Subnet { get; private set; } = "";
    public double Progress { get; private set; }
    public event Action? Changed;

    public LanScanner()
    {
        try
        {
            if (File.Exists(StorePath))
                foreach (var d in JsonSerializer.Deserialize<List<LanDevice>>(File.ReadAllText(StorePath)) ?? new())
                    _known[d.Mac] = d;
        }
        catch (Exception) { }
        LoadOui();
    }

    public List<LanDevice> Devices
    {
        get { lock (_lock) return _known.Values.ToList(); }
    }

    public bool HasOui => _oui != null;

    private void LoadOui()
    {
        if (!File.Exists(OuiPath)) return;
        try
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in File.ReadLines(OuiPath).Skip(1))
            {
                var f = Csv(line);
                if (f.Count >= 3 && f[1].Length == 6) map[f[1]] = f[2].Trim();
            }
            _oui = map;
            lock (_lock) foreach (var d in _known.Values) d.Vendor = VendorOf(d.Mac) ?? d.Vendor;
        }
        catch (Exception) { }
    }

    private static List<string> Csv(string line)
    {
        var r = new List<string>();
        var sb = new StringBuilder();
        bool q = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (q)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') q = false;
                else sb.Append(c);
            }
            else if (c == '"') q = true;
            else if (c == ',') { r.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        r.Add(sb.ToString());
        return r;
    }

    /// <summary>Downloads the IEEE maker list (public data) so devices show their maker.</summary>
    public async Task<bool> DownloadOui()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("PcHealth/1.0");
            var bytes = await http.GetByteArrayAsync("https://standards-oui.ieee.org/oui/oui.csv");
            if (bytes.Length < 100_000) return false;
            Directory.CreateDirectory(Dir);
            await File.WriteAllBytesAsync(OuiPath, bytes);
            LoadOui();
            Save();
            Changed?.Invoke();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private string? VendorOf(string mac)
    {
        if (_oui == null || mac.Length < 8) return null;
        if ((Convert.ToByte(mac[..2], 16) & 0x02) != 0) return null; // randomized (private) address
        var key = mac.Replace(":", "")[..6];
        return _oui.TryGetValue(key, out var v) ? Shorten(v) : null;
    }

    private static string Shorten(string maker)
    {
        foreach (var s in new[] { ", Inc.", " Inc.", " Co.,Ltd.", " Co., Ltd.", " Co.,Ltd", " Corporation", " Corp.", " CO.,LTD", " Limited", " Ltd.", " LTD", " GmbH", " LLC", " Technologies", " Technology" })
            maker = maker.Replace(s, "", StringComparison.OrdinalIgnoreCase);
        return maker.Trim().TrimEnd(',', '.');
    }

    public void SetLabel(string mac, string? label)
    {
        lock (_lock) if (_known.TryGetValue(mac, out var d)) d.Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
        Save();
        Changed?.Invoke();
    }

    public void Forget(string mac)
    {
        lock (_lock) _known.Remove(mac);
        Save();
        Changed?.Invoke();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            List<LanDevice> list;
            lock (_lock) list = _known.Values.ToList();
            SafeFile.Write(StorePath, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception) { }
    }

    public static (IPAddress Ip, int Prefix, IPAddress? Gateway, string Nic)? PrimaryNetwork()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var props = ni.GetIPProperties();
            var gw = props.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
            if (gw == null) continue;
            var u = props.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
            if (u == null) continue;
            return (u.Address, u.PrefixLength, gw, ni.Name);
        }
        return null;
    }

    private static uint ToUint(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }

    private static IPAddress FromUint(uint v) => new(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });

    /// <returns>Devices seen for the first time in this scan.</returns>
    public async Task<List<LanDevice>> Scan(CancellationToken ct = default)
    {
        if (IsScanning) return new();
        IsScanning = true;
        Progress = 0;
        Changed?.Invoke();
        var newOnes = new List<LanDevice>();
        try
        {
            var net = PrimaryNetwork();
            if (net == null) return newOnes;
            var (self, prefix, gateway, _) = net.Value;
            int p = Math.Max(prefix, 22); // never sweep more than 1022 addresses
            uint mask = p == 0 ? 0 : uint.MaxValue << (32 - p);
            uint baseAddr = ToUint(self) & mask;
            uint count = (uint)(1L << (32 - p)) - 2;
            Subnet = $"{FromUint(baseAddr)}/{p}";

            // UPnP answers arrive while the sweep runs
            var ssdpTask = Ssdp(self, ct);

            var found = new ConcurrentDictionary<string, string>(); // ip -> mac
            int done = 0;
            using var gate = new SemaphoreSlim(64);
            var tasks = new List<Task>();
            for (uint i = 1; i <= count; i++)
            {
                var ip = FromUint(baseAddr + i);
                await gate.WaitAsync(ct);
                tasks.Add(Task.Run(() =>
                {
                    try
                    {
                        var mac = new byte[6];
                        int len = 6;
                        if (Native.SendARP(BitConverter.ToUInt32(ip.GetAddressBytes(), 0), 0, mac, ref len) == 0 && len == 6)
                            found[ip.ToString()] = string.Join(":", mac.Select(b => b.ToString("X2")));
                    }
                    finally
                    {
                        gate.Release();
                        Progress = Interlocked.Increment(ref done) / (double)count * 0.7;
                    }
                }, ct));
                if (i % 32 == 0) Changed?.Invoke();
            }
            await Task.WhenAll(tasks);

            // this PC is never in its own ARP answers
            var selfNic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.GetIPProperties().UnicastAddresses.Any(u => u.Address.Equals(self)));
            if (selfNic != null)
                found[self.ToString()] = string.Join(":", selfNic.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")));

            var ssdp = await ssdpTask;
            var now = DateTime.Now;
            bool firstEver;
            lock (_lock)
            {
                firstEver = _known.Count == 0;
                foreach (var d in _known.Values) d.Online = false;
            }

            var work = new List<Task>();
            int named = 0;
            foreach (var (ip, mac) in found)
            {
                LanDevice d;
                lock (_lock)
                {
                    if (!_known.TryGetValue(mac, out d!))
                    {
                        d = new LanDevice { Mac = mac, FirstSeen = now };
                        _known[mac] = d;
                        if (!firstEver) { d.IsNew = true; newOnes.Add(d); }
                    }
                }
                d.Ip = ip;
                d.LastSeen = now;
                d.Online = true;
                d.IsSelf = ip == self.ToString();
                d.IsGateway = gateway != null && ip == gateway.ToString();
                d.Vendor = VendorOf(mac) ?? d.Vendor;
                if (ssdp.TryGetValue(ip, out var up))
                {
                    d.UpnpName = up.Name ?? d.UpnpName;
                    d.UpnpMaker = up.Maker ?? d.UpnpMaker;
                    d.UpnpModel = up.Model ?? d.UpnpModel;
                    d.UpnpType = up.Type ?? d.UpnpType;
                }
                var dev = d;
                var addr = IPAddress.Parse(ip);
                work.Add(Task.Run(async () =>
                {
                    await Task.WhenAll(
                        PingOnce(addr).ContinueWith(t => dev.PingMs = t.Result),
                        ReverseDns(addr).ContinueWith(t => { if (t.Result != null) dev.DnsName = t.Result; }),
                        NetbiosName(addr).ContinueWith(t => { if (t.Result != null) dev.NetbiosName = t.Result; }),
                        MdnsName(addr).ContinueWith(t => { if (t.Result != null) dev.MdnsName = t.Result; }));
                    Progress = 0.7 + Interlocked.Increment(ref named) / (double)Math.Max(1, found.Count) * 0.3;
                    Changed?.Invoke();
                }, ct));
            }
            await Task.WhenAll(work);
            LastScan = DateTime.Now;
            Save();
        }
        catch (OperationCanceledException) { }
        catch (Exception) { }
        finally
        {
            IsScanning = false;
            Progress = 1;
            Changed?.Invoke();
        }
        return newOnes;
    }

    /// <summary>Checks a few well-known ports on one device to tell what it is. Only on request.</summary>
    public async Task CheckPorts(LanDevice d)
    {
        int[] ports = { 21, 22, 23, 53, 80, 139, 443, 445, 515, 548, 554, 631, 1883, 3389, 5000, 5001, 7000, 8008, 8009, 8080, 8443, 9100, 32400, 62078 };
        var open = new ConcurrentBag<int>();
        await Task.WhenAll(ports.Select(async port =>
        {
            try
            {
                using var c = new TcpClient();
                var connect = c.ConnectAsync(d.Ip, port).Observed();
                if (await Task.WhenAny(connect, Task.Delay(700)) == connect && c.Connected) open.Add(port);
            }
            catch (Exception) { }
        }));
        d.OpenPorts = open.OrderBy(x => x).ToList();
        d.PortsChecked = true;
        Save();
        Changed?.Invoke();
    }

    private static async Task<double?> PingOnce(IPAddress ip)
    {
        try
        {
            using var ping = new Ping();
            var r = await ping.SendPingAsync(ip, 800);
            return r.Status == IPStatus.Success ? r.RoundtripTime : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task<string?> ReverseDns(IPAddress ip)
    {
        try
        {
            var t = Dns.GetHostEntryAsync(ip).Observed();
            if (await Task.WhenAny(t, Task.Delay(2500)) != t || !t.IsCompletedSuccessfully) return null;
            var h = t.Result.HostName;
            return h == ip.ToString() ? null : h;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task<string?> NetbiosName(IPAddress ip)
    {
        byte[] q = new byte[50];
        q[0] = 0x13; q[1] = 0x37; // transaction id
        q[5] = 1;                 // one question
        q[12] = 0x20;
        q[13] = (byte)'C'; q[14] = (byte)'K';
        for (int i = 15; i < 45; i++) q[i] = (byte)'A';
        q[45] = 0; q[46] = 0; q[47] = 0x21; q[48] = 0; q[49] = 1; // NBSTAT, IN
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            await udp.SendAsync(q, q.Length, new IPEndPoint(ip, 137));
            var recv = udp.ReceiveAsync().Observed();
            if (await Task.WhenAny(recv, Task.Delay(1200)) != recv) return null;
            var b = recv.Result.Buffer;
            if (b.Length < 57) return null;
            int n = b[56];
            for (int i = 0; i < n && 57 + i * 18 + 18 <= b.Length; i++)
            {
                int o = 57 + i * 18;
                byte suffix = b[o + 15];
                bool group = (b[o + 16] & 0x80) != 0;
                if (suffix == 0 && !group) return Encoding.ASCII.GetString(b, o, 15).Trim();
            }
        }
        catch (Exception) { }
        return null;
    }

    private static async Task<string?> MdnsName(IPAddress ip)
    {
        var parts = ip.GetAddressBytes();
        string qname = $"{parts[3]}.{parts[2]}.{parts[1]}.{parts[0]}.in-addr.arpa";
        var q = new List<byte> { 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0, 0, 0, 0, 0, 0 };
        foreach (var label in qname.Split('.'))
        {
            q.Add((byte)label.Length);
            q.AddRange(Encoding.ASCII.GetBytes(label));
        }
        q.AddRange(new byte[] { 0, 0x00, 0x0C, 0x80, 0x01 }); // PTR, unicast-response IN
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            await udp.SendAsync(q.ToArray(), q.Count, new IPEndPoint(ip, 5353));
            var recv = udp.ReceiveAsync().Observed();
            if (await Task.WhenAny(recv, Task.Delay(1200)) != recv) return null;
            var b = recv.Result.Buffer;
            if (b.Length < 12) return null;
            int qd = b[4] << 8 | b[5], an = b[6] << 8 | b[7];
            int pos = 12;
            for (int i = 0; i < qd; i++) { ReadName(b, ref pos); pos += 4; }
            for (int i = 0; i < an && pos < b.Length; i++)
            {
                ReadName(b, ref pos);
                int type = b[pos] << 8 | b[pos + 1];
                int rdlen = b[pos + 8] << 8 | b[pos + 9];
                pos += 10;
                if (type == 12)
                {
                    int p2 = pos;
                    return ReadName(b, ref p2).TrimEnd('.');
                }
                pos += rdlen;
            }
        }
        catch (Exception) { }
        return null;
    }

    private static string ReadName(byte[] b, ref int pos)
    {
        var sb = new StringBuilder();
        int p = pos;
        bool jumped = false;
        for (int guard = 0; guard < 64 && p < b.Length; guard++)
        {
            int len = b[p];
            if (len == 0) { p++; break; }
            if ((len & 0xC0) == 0xC0)
            {
                int target = (len & 0x3F) << 8 | b[p + 1];
                if (!jumped) pos = p + 2;
                jumped = true;
                p = target;
                continue;
            }
            sb.Append(Encoding.UTF8.GetString(b, p + 1, len)).Append('.');
            p += len + 1;
        }
        if (!jumped) pos = p;
        return sb.ToString();
    }

    private sealed record Upnp(string? Name, string? Maker, string? Model, string? Type);

    private static async Task<Dictionary<string, Upnp>> Ssdp(IPAddress local, CancellationToken ct)
    {
        var locations = new ConcurrentDictionary<string, string>();
        try
        {
            using var udp = new UdpClient(new IPEndPoint(local, 0));
            var msg = Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: ssdp:all\r\n\r\n");
            var target = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
            await udp.SendAsync(msg, msg.Length, target);
            await Task.Delay(200, ct);
            await udp.SendAsync(msg, msg.Length, target);
            var until = DateTime.Now.AddSeconds(3.5);
            while (DateTime.Now < until)
            {
                var recv = udp.ReceiveAsync().Observed();
                var left = until - DateTime.Now;
                if (left <= TimeSpan.Zero || await Task.WhenAny(recv, Task.Delay(left, ct)) != recv) break;
                var r = recv.Result;
                var text = Encoding.ASCII.GetString(r.Buffer);
                var loc = text.Split("\r\n").FirstOrDefault(l => l.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase));
                if (loc == null) continue;
                var url = loc[9..].Trim();
                var ip = r.RemoteEndPoint.Address.ToString();
                // only fetch descriptions the device serves about itself
                if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host == ip && Connections.IsPrivate(r.RemoteEndPoint.Address))
                    locations.TryAdd(ip, url);
            }
        }
        catch (Exception) { }

        var result = new ConcurrentDictionary<string, Upnp>();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        await Task.WhenAll(locations.Select(async kv =>
        {
            try
            {
                var xml = await http.GetStringAsync(kv.Value, ct);
                var doc = XDocument.Parse(xml);
                var dev = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "device");
                if (dev == null) return;
                string? Get(string n) => dev.Elements().FirstOrDefault(e => e.Name.LocalName == n)?.Value?.Trim() is { Length: > 0 } v ? v : null;
                var type = Get("deviceType");
                if (type != null)
                {
                    var bits = type.Split(':');
                    type = bits.Length >= 4 ? bits[3] : type;
                }
                result[kv.Key] = new Upnp(Get("friendlyName"), Get("manufacturer"), Get("modelName") ?? Get("modelDescription"), type);
            }
            catch (Exception) { }
        }));
        return new Dictionary<string, Upnp>(result);
    }
}
