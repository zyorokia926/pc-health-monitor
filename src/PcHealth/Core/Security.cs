using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.ServiceProcess;
using Microsoft.Win32;

namespace PcHealth.Core;

// ============================================================ 11 / 12. drive encryption and its recovery key

public sealed record DriveCrypt(string Drive, int State, string Text, Level Level);

public static class Encryption
{
    /// <summary>BitLocker / device encryption per fixed drive, from the shell (no admin needed).</summary>
    public static async Task<List<DriveCrypt>> Read()
    {
        var json = await Ps.Run("""
$sh = New-Object -ComObject Shell.Application
@(Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' | ForEach-Object {
  $v = $null
  try { $v = $sh.NameSpace($_.DeviceID + '\').Self.ExtendedProperty('System.Volume.BitLockerProtection') } catch { }
  [ordered]@{ d = $_.DeviceID; s = if ($v -ne $null) { [int]$v } else { -1 } }
}) | ConvertTo-Json -Compress
""");
        var list = new List<DriveCrypt>();
        foreach (var e in J.Items(J.Parse(json)))
        {
            int s = (int)(J.N(e, "s") ?? -1);
            var (text, level) = s switch
            {
                1 or 6 => ("暗号化されています (BitLocker オン)", Level.Ok),
                3 => ("暗号化の途中です", Level.Info),
                4 => ("暗号化を解除している途中です", Level.Info),
                5 => ("暗号化は一時停止中です (保護が止まっています)", Level.Warn),
                2 => ("暗号化されていません", Level.Info),
                0 => ("暗号化できないドライブです", Level.Info),
                _ => ("状態を読み取れませんでした", Level.Info),
            };
            list.Add(new DriveCrypt(J.S(e, "d"), s, text, level));
        }
        return list;
    }

    /// <summary>Windows' record that the recovery key was sent to the Microsoft account / Entra ID (event 845).</summary>
    public static List<Ev> KeyBackups() =>
        EventReader.Read("Microsoft-Windows-BitLocker/BitLocker Management", "(EventID=845 or EventID=846 or EventID=847)", 3650, 20);

    /// <summary>Shows the recovery key ids (and numbers) of drive C: — needs admin. Nothing is written to disk except a temp file that is deleted right away.</summary>
    public static Task<string?> ShowKeys() => Elevated.Output("manage-bde -protectors -get C:");

    public const string AccountKeysUrl = "https://account.microsoft.com/devices/recoverykey";
}

// ============================================================ 13. listening ports

public sealed record OpenPort(string Proto, int Port, string Address, bool AllInterfaces, int Pid, string App, string? Path, string Service, Level Level);

public static class Ports
{
    private static readonly HashSet<int> Usual = new() { 135, 139, 445, 5040, 5357, 7680, 49664, 49665, 49666, 49667, 49668, 49669, 49670 };

    public static List<OpenPort> Listening(IEnumerable<Conn> conns, Snapshot? s)
    {
        var procs = s?.Processes.ToDictionary(p => p.Pid) ?? new();
        var list = new List<OpenPort>();
        foreach (var c in conns.Where(c => c.IsListen || (c.Proto == "UDP" && c.RemotePort == 0)).GroupBy(c => (c.Proto, c.LocalPort, c.Pid)).Select(g => g.First()))
        {
            bool loop = IPAddress.IsLoopback(c.Local);
            if (loop) continue;
            bool all = c.Local.Equals(IPAddress.Any) || c.Local.Equals(IPAddress.IPv6Any);
            procs.TryGetValue(c.Pid, out var p);
            string app = p != null ? Recorder.AppName(p) : c.Pid == 4 ? "Windows (システム)" : $"PID {c.Pid}";
            bool system = c.Pid == 4 || p?.Kind == ProcKind.Windows || Usual.Contains(c.LocalPort) || c.LocalPort >= 49664;
            var level = c.Proto == "TCP" && all && !system ? Level.Warn : Level.Info;
            list.Add(new OpenPort(c.Proto, c.LocalPort, c.Local.ToString(), all, c.Pid, app, p?.Path, Connections.Service(c.LocalPort, c.Proto), level));
        }
        return list.OrderByDescending(p => p.Level).ThenBy(p => p.Proto).ThenBy(p => p.Port).ToList();
    }
}

// ============================================================ 14–16, 18. what changed on the system

public sealed class Baseline
{
    public DateTime Time { get; set; }
    public List<string> Apps { get; set; } = new();
    public List<string> Services { get; set; } = new();
    public List<string> Tasks { get; set; } = new();
    public string HostsHash { get; set; } = "";
    public List<string> Dns { get; set; } = new();
    public List<string> Admins { get; set; } = new();
}

public sealed class SysChange
{
    public DateTime Time { get; set; } = DateTime.Now;
    /// <summary>app, service, task, hosts, dns, admin.</summary>
    public string Kind { get; set; } = "";
    public bool Added { get; set; }
    public string Name { get; set; } = "";
}

public static class SystemWatch
{
    private const string BaseFile = "baseline.json", LogFile = "syschanges.json";
    private static List<SysChange>? _log;
    public static List<SysChange> Log => _log ??= Store.Load<List<SysChange>>(LogFile);
    public static DateTime? LastCheck { get; private set; }

    public static string KindName(string k) => k switch
    {
        "app" => "アプリ", "service" => "サービス", "task" => "タスク スケジューラ", "hosts" => "hosts ファイル", "dns" => "DNS の設定", "admin" => "管理者アカウント", _ => k,
    };

    /// <summary>Takes a fresh look and returns what changed since the last look (nothing on the first run).</summary>
    public static async Task<List<SysChange>> Check()
    {
        var now = await Take();
        var old = Store.Load<Baseline>(BaseFile);
        var changes = new List<SysChange>();
        if (old.Time != default)
        {
            Diff(changes, "app", old.Apps, now.Apps);
            Diff(changes, "service", old.Services, now.Services);
            if (now.Tasks.Count > 0 && old.Tasks.Count > 0) Diff(changes, "task", old.Tasks, now.Tasks);
            if (old.HostsHash.Length > 0 && old.HostsHash != now.HostsHash) changes.Add(new SysChange { Kind = "hosts", Added = true, Name = "hosts ファイルの中身が変わりました" });
            if (old.Dns.Count > 0 && now.Dns.Count > 0 && !old.Dns.SequenceEqual(now.Dns))
                changes.Add(new SysChange { Kind = "dns", Added = true, Name = $"{string.Join(", ", old.Dns)} → {string.Join(", ", now.Dns)}" });
            if (now.Admins.Count > 0) Diff(changes, "admin", old.Admins, now.Admins);
        }
        Store.Save(BaseFile, now);
        LastCheck = DateTime.Now;
        if (changes.Count > 0)
        {
            Log.InsertRange(0, changes);
            if (Log.Count > 400) Log.RemoveRange(400, Log.Count - 400);
            Store.Save(LogFile, Log);
        }
        return changes;
    }

    private static void Diff(List<SysChange> list, string kind, List<string> before, List<string> after)
    {
        var a = before.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var b = after.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var x in after.Where(x => !a.Contains(x))) list.Add(new SysChange { Kind = kind, Added = true, Name = x });
        foreach (var x in before.Where(x => !b.Contains(x))) list.Add(new SysChange { Kind = kind, Added = false, Name = x });
    }

    public static async Task<Baseline> Take()
    {
        var b = new Baseline { Time = DateTime.Now };
        b.Apps = InstalledApps.Read().Select(a => a.Name).Distinct().OrderBy(x => x).ToList();
        b.Services = Services();
        b.Tasks = await ScheduledTasks();
        try
        {
            var hosts = Path.Combine(Environment.SystemDirectory, @"drivers\etc\hosts");
            b.HostsHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(hosts)));
        }
        catch (Exception) { }
        try
        {
            b.Dns = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().DnsAddresses).Where(a => !a.IsIPv6SiteLocal).Select(a => a.ToString()).Distinct().OrderBy(x => x).ToList();
        }
        catch (Exception) { }
        var admins = await Ps.Run("@(Get-LocalGroupMember -SID 'S-1-5-32-544' -ErrorAction SilentlyContinue | ForEach-Object { $_.Name }) | ConvertTo-Json -Compress", 30000);
        b.Admins = J.Items(J.Parse(admins)).Select(e => e.GetString() ?? "").Where(x => x.Length > 0).OrderBy(x => x).ToList();
        if (b.Admins.Count == 0 && J.Parse(admins) is { ValueKind: System.Text.Json.JsonValueKind.String } one) b.Admins.Add(one.GetString() ?? "");
        return b;
    }

    /// <summary>Services and enabled kernel drivers, from the registry (no admin needed).</summary>
    private static List<string> Services()
    {
        var list = new List<string>();
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            foreach (var name in root?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                using var k = root!.OpenSubKey(name);
                if (k?.GetValue("Type") is not int type || k.GetValue("ImagePath") == null) continue;
                // per-user service copies (name_1a2b3c) come and go with each sign-in
                if (System.Text.RegularExpressions.Regex.IsMatch(name, @"_[0-9a-f]{4,8}$")) continue;
                string display = k.GetValue("DisplayName") as string ?? name;
                if (display.StartsWith('@')) display = name;
                if ((type & 0x30) != 0) list.Add($"{display} ({name})");
                else if ((type & 0x3) != 0 && k.GetValue("Start") is int start && start != 4) list.Add($"ドライバー: {display} ({name})");
            }
        }
        catch (Exception) { }
        return list.OrderBy(x => x).ToList();
    }

    /// <summary>Scheduled tasks outside \Microsoft\ (schtasks works without admin for most tasks).</summary>
    private static async Task<List<string>> ScheduledTasks()
    {
        var text = await Elevated.Run("schtasks.exe", "/query /fo csv /nh", 60000);
        var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n'))
        {
            var t = line.Trim();
            if (!t.StartsWith("\"\\")) continue;
            var name = t.Split("\",\"")[0].Trim('"');
            if (name.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)) continue;
            set.Add(name);
        }
        return set.ToList();
    }
}

// ============================================================ installed apps (used by 14 and 32)

public sealed class InstalledApp
{
    public string Name = "", Publisher = "", Version = "", Location = "", Uninstall = "", Key = "";
    public DateTime? Installed;
    public long SizeKb;
    public DateTime? LastUsed;
    public int RunCount;
    public bool System;
}

public static class InstalledApps
{
    public static List<InstalledApp> Read()
    {
        var list = new List<InstalledApp>();
        foreach (var (hive, path) in new[]
        {
            (Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
        })
        {
            try
            {
                using var root = hive.OpenSubKey(path);
                if (root == null) continue;
                foreach (var sub in root.GetSubKeyNames())
                {
                    using var k = root.OpenSubKey(sub);
                    if (k == null) continue;
                    var name = k.GetValue("DisplayName") as string;
                    if (string.IsNullOrWhiteSpace(name) || k.GetValue("ParentKeyName") != null) continue;
                    bool sys = (k.GetValue("SystemComponent") is int sc && sc == 1) || name.StartsWith("Microsoft Visual C++") || name.StartsWith("Windows Software Development Kit");
                    var app = new InstalledApp
                    {
                        Name = name.Trim(),
                        Publisher = k.GetValue("Publisher") as string ?? "",
                        Version = k.GetValue("DisplayVersion") as string ?? "",
                        Location = (k.GetValue("InstallLocation") as string ?? "").Trim('"', ' '),
                        Uninstall = k.GetValue("UninstallString") as string ?? "",
                        Key = $"{(hive == Registry.CurrentUser ? "HKCU" : "HKLM")}\\{path}\\{sub}",
                        SizeKb = k.GetValue("EstimatedSize") is int sz ? sz : 0,
                        System = sys,
                    };
                    if (k.GetValue("InstallDate") is string d && DateTime.TryParseExact(d, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var dt)) app.Installed = dt;
                    if (app.Location.Length == 0 && k.GetValue("DisplayIcon") is string icon)
                    {
                        var exe = icon.Split(',')[0].Trim('"');
                        if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) app.Location = Path.GetDirectoryName(exe) ?? "";
                    }
                    list.Add(app);
                }
            }
            catch (Exception) { }
        }
        return list.GroupBy(a => a.Name).Select(g => g.First()).OrderBy(a => a.Name).ToList();
    }
}

// ============================================================ 17. unsigned programs that run in the background

public sealed record SignInfo(string Name, string Path, string Status, string Signer, string Where);

public static class Signatures
{
    /// <summary>Checks the signature of start-up items and running background apps (Get-AuthenticodeSignature knows catalog signatures too).</summary>
    public static async Task<List<SignInfo>> Check(Snapshot? s)
    {
        var targets = new Dictionary<string, (string Name, string Where)>(StringComparer.OrdinalIgnoreCase);
        foreach (var st in Startup.Read().Where(i => i.Enabled && i.Path != null && File.Exists(i.Path)))
            targets.TryAdd(st.Path!, (st.Name, "スタートアップ"));
        foreach (var p in s?.Processes.Where(p => p.Kind == ProcKind.Background && p.Path != null) ?? Enumerable.Empty<ProcInfo>())
            if (!p.Path!.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase))
                targets.TryAdd(p.Path!, (p.Description ?? p.Name, "常駐"));
        if (targets.Count == 0) return new();
        var listFile = Path.Combine(Path.GetTempPath(), "pchealth-sign.txt");
        await File.WriteAllLinesAsync(listFile, targets.Keys);
        try
        {
            var json = await Ps.Run($$"""
@(Get-Content -LiteralPath '{{listFile}}' -Encoding UTF8 | ForEach-Object {
  $s = Get-AuthenticodeSignature -LiteralPath $_ -ErrorAction SilentlyContinue
  [ordered]@{ p = $_; s = [string]$s.Status; n = if ($s.SignerCertificate) { $s.SignerCertificate.GetNameInfo('SimpleName', $false) } else { '' } }
}) | ConvertTo-Json -Compress
""", 120000);
            var list = new List<SignInfo>();
            foreach (var e in J.Items(J.Parse(json)))
            {
                var path = J.S(e, "p");
                var (name, where) = targets.GetValueOrDefault(path, (Path.GetFileName(path), ""));
                list.Add(new SignInfo(name, path, J.S(e, "s"), J.S(e, "n"), where));
            }
            return list.OrderBy(x => x.Status == "Valid").ThenBy(x => x.Name).ToList();
        }
        finally { try { File.Delete(listFile); } catch (Exception) { } }
    }

    public static string StatusText(string s) => s switch
    {
        "Valid" => "署名あり",
        "NotSigned" => "署名なし",
        "HashMismatch" => "署名とファイルが一致しない (改ざんの疑い)",
        "NotTrusted" => "信頼されていない署名",
        "UnknownError" => "署名を確かめられない",
        _ => s,
    };
}

// ============================================================ 19. Wi-Fi security

public sealed record WifiSecurity(string Ssid, string Auth, string Cipher, string Category, Level Level, string Advice);

public static class WifiSec
{
    public static async Task<WifiSecurity?> Read()
    {
        var text = await Elevated.Run("netsh.exe", "wlan show interfaces");
        string Get(params string[] keys)
        {
            foreach (var line in text.Split('\n'))
            {
                var i = line.IndexOf(':');
                if (i < 0) continue;
                var k = line[..i].Trim();
                if (keys.Any(x => k.Equals(x, StringComparison.OrdinalIgnoreCase))) return line[(i + 1)..].Trim();
            }
            return "";
        }
        var ssid = Get("SSID");
        if (ssid.Length == 0) return null;
        var auth = Get("認証", "Authentication");
        var cipher = Get("暗号", "Cipher");
        var cat = (await Ps.Run("(Get-NetConnectionProfile | Where-Object { $_.InterfaceAlias -match 'Wi-?Fi|ワイヤレス|Wireless' } | Select-Object -First 1).NetworkCategory", 20000)).Trim();
        Level level;
        string advice;
        if (auth.Contains("オープン") || auth.Equals("Open", StringComparison.OrdinalIgnoreCase))
        { level = Level.Bad; advice = "暗号化されていない Wi-Fi です。通信が周りから見える可能性があります。大事なサイトへのログインは避けるか VPN を使ってください"; }
        else if (auth.Contains("WEP") || cipher.Contains("WEP") || cipher.Contains("TKIP"))
        { level = Level.Bad; advice = "古い暗号 (WEP / TKIP) です。数分で破られることがあります。ルーターの設定を WPA2 (AES) 以上にしてください"; }
        else if (auth.Contains("WPA3"))
        { level = Level.Ok; advice = "いちばん新しい暗号 (WPA3) です"; }
        else if (auth.Contains("WPA2"))
        { level = Level.Ok; advice = "安全な暗号 (WPA2) です。ルーターが対応していれば WPA3 にするとさらに安全です"; }
        else { level = Level.Info; advice = "暗号の種類を確かめられませんでした"; }
        if (cat == "Public" && level == Level.Ok) advice += "。このネットワークは「パブリック」として扱われています (共有がオフになり安全側です)";
        if (cat == "Private" && ssid.Length > 0 && Looks(ssid)) { level = Level.Warn; advice += "。公衆 Wi-Fi のような名前なのに「プライベート」になっています。設定 → ネットワーク で「パブリック」にしてください"; }
        return new WifiSecurity(ssid, auth, cipher, cat switch { "Public" => "パブリック", "Private" => "プライベート", "DomainAuthenticated" => "ドメイン", _ => cat }, level, advice);
    }

    private static bool Looks(string ssid) => new[] { "free", "guest", "public", "wi2", "docomo", "au_wi-fi", "0000", "starbucks", "7spot", "famima", "lawson", "airport", "station", "hotel" }
        .Any(x => ssid.Contains(x, StringComparison.OrdinalIgnoreCase));
}

// ============================================================ 20. VPN and leaks

public sealed record VpnState(bool On, List<string> Adapters, List<string> Notes, Level Level);

public static class Vpn
{
    private static readonly string[] Words = { "vpn", "tap-windows", "tap-", "wireguard", "openvpn", "nordlynx", "anyconnect", "fortinet", "globalprotect", "proton", "expressvpn", "surfshark", "mullvad", "tunnel", "softether", "zerotier", "tailscale", "ppp", "wan miniport (ikev2)", "wan miniport (sstp)", "wan miniport (l2tp)" };

    public static VpnState Read()
    {
        var notes = new List<string>();
        var nics = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up).ToList();
        var vpn = nics.Where(n => n.NetworkInterfaceType == NetworkInterfaceType.Ppp || Words.Any(w => (n.Description + " " + n.Name).Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        if (vpn.Count == 0) return new VpnState(false, new(), new() { "VPN はつながっていません" }, Level.Info);
        var level = Level.Ok;
        var physical = nics.Except(vpn).Where(n => n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211).ToList();
        // DNS: queries should go through the tunnel, not to the home router or the ISP
        var physDns = physical.SelectMany(n => n.GetIPProperties().DnsAddresses).Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).Distinct().ToList();
        var vpnDns = vpn.SelectMany(n => n.GetIPProperties().DnsAddresses).Distinct().ToList();
        if (vpnDns.Count == 0 && physDns.Count > 0) { level = Level.Warn; notes.Add($"DNS の問い合わせが VPN の外 ({string.Join(", ", physDns)}) に出ている可能性があります (DNS 漏れ)"); }
        else notes.Add("DNS は VPN 側の設定を使っています");
        // IPv6: many VPNs only carry IPv4
        var v6 = physical.SelectMany(n => n.GetIPProperties().UnicastAddresses).Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && !a.Address.IsIPv6LinkLocal && !a.Address.IsIPv6SiteLocal && !a.Address.ToString().StartsWith("fd")).ToList();
        bool vpnV6 = vpn.Any(n => n.GetIPProperties().UnicastAddresses.Any(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && !a.Address.IsIPv6LinkLocal));
        if (v6.Count > 0 && !vpnV6) { level = Level.Warn; notes.Add("VPN は IPv4 だけで、IPv6 の通信は VPN を通らずに出ていく可能性があります (IPv6 漏れ)"); }
        return new VpnState(true, vpn.Select(n => $"{n.Name} ({n.Description})").ToList(), notes, level);
    }

    /// <summary>The address the internet sees (asks a public echo service only when the user presses the button).</summary>
    public static async Task<string?> PublicIp()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            return (await http.GetStringAsync("https://api.ipify.org")).Trim();
        }
        catch (Exception) { return null; }
    }
}
