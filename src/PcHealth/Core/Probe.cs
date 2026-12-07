using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace PcHealth.Core;

public sealed class MemModule
{
    public double Gb;
    public int Speed, Configured;
    public int? Rated;
    public string Part = "", Slot = "", Maker = "";
}

public sealed class DiskStatic
{
    public int Number;
    public string Model = "", Media = "", Bus = "";
    public ulong Size;
}

public sealed class StaticInfo
{
    public string Host = Environment.MachineName;
    public string Os = "";
    public string CpuName = "";
    public int Cores, Threads = Environment.ProcessorCount, MaxMhz;
    public string? Microcode;
    public double RamGb;
    public List<MemModule> Modules = new();
    public string GpuName = "";
    public string GpuDriver = "";
    public ulong GpuVram;
    public string BiosVersion = "";
    public DateTime? BiosDate;
    public string Board = "";
    public int? Hags;
    public DateTime Boot;
    public List<DiskStatic> Disks = new();
    public DateTime? OsInstall;
}

public sealed class DefenderState
{
    public bool Realtime, Antivirus;
    public long SigAgeDays, QuickScanAgeDays, FullScanAgeDays;
    public string? SigVersion;
}

public sealed class HealthEvent
{
    public string Key = "";
    public string Kind = "";
    public Level Level;
    public int Id;
    public string Provider = "";
    public DateTime Time;
    public string Message = "";
}

/// <summary>
/// Slow, read-only checks: hardware inventory (once), Defender (every few minutes) and the
/// event logs. Inventory and Defender come from a hidden PowerShell call, since they live in WMI.
/// </summary>
public static class Probe
{
    private const string InventoryScript = @"
$ErrorActionPreference='SilentlyContinue'
function D($d) { if ($d) { ([datetime]$d).ToString('o') } else { $null } }
$cpu =Get-CimInstance Win32_Processor | Select-Object -First 1
$os = Get-CimInstance Win32_OperatingSystem
$cs = Get-CimInstance Win32_ComputerSystem
$bios = Get-CimInstance Win32_BIOS
$board = Get-CimInstance Win32_BaseBoard
$vc = Get-CimInstance Win32_VideoController | Where-Object { $_.Name -notmatch 'Virtual|Basic|Remote' } | Select-Object -First 1
$vram = (Get-ItemProperty 'HKLM:\SYSTEM\ControlSet001\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0*' -Name 'HardwareInformation.qwMemorySize' | Select-Object -First 1).'HardwareInformation.qwMemorySize'
[pscustomobject]@{
  os = ""$($os.Caption) $($os.Version)""
  osInstall = D $os.InstallDate
  boot = D $os.LastBootUpTime
  cpu = ([string]$cpu.Name).Trim(); cores = [int]$cpu.NumberOfCores; maxMhz = [int]$cpu.MaxClockSpeed
  ram = [double]$cs.TotalPhysicalMemory
  modules = @(Get-CimInstance Win32_PhysicalMemory | ForEach-Object { [pscustomobject]@{ cap=[double]$_.Capacity; speed=[int]$_.Speed; conf=[int]$_.ConfiguredClockSpeed; part=([string]$_.PartNumber).Trim(); slot=[string]$_.DeviceLocator; maker=([string]$_.Manufacturer).Trim() } })
  gpu = [string]$vc.Name; gpuDriver = [string]$vc.DriverVersion; gpuVram = [double]$vram
  bios = [string]$bios.SMBIOSBIOSVersion; biosDate = D $bios.ReleaseDate
  board = ""$($board.Manufacturer) $($board.Product)""
  disks = @(Get-PhysicalDisk | ForEach-Object { [pscustomobject]@{ n=[int]$_.DeviceId; model=[string]$_.FriendlyName; media=[string]$_.MediaType; bus=[string]$_.BusType; size=[double]$_.Size } })
} | ConvertTo-Json -Depth 4 -Compress
";

    private const string DefenderScript = @"
$ErrorActionPreference='Stop'
try { $m = Get-MpComputerStatus } catch { 'null'; exit }
[pscustomobject]@{ rt=[bool]$m.RealTimeProtectionEnabled; av=[bool]$m.AntivirusEnabled; sig=[long]$m.AntivirusSignatureAge; quick=[long]$m.QuickScanAge; full=[long]$m.FullScanAge; ver=[string]$m.AntivirusSignatureVersion } | ConvertTo-Json -Compress
";

    public static async Task<string?> RunPowerShell(string script, int timeoutMs = 60_000)
    {
        var psi = new ProcessStartInfo("powershell.exe",
            "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(
                "[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);" + script)))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        try
        {
            using var p = Process.Start(psi)!;
            var read = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(timeoutMs);
            await p.WaitForExitAsync(cts.Token);
            return (await read).Trim();
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static async Task<StaticInfo> Inventory()
    {
        var info = new StaticInfo
        {
            CpuName = Reg(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString")?.ToString()?.Trim() ?? "",
            Boot = DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64),
        };
        if (Reg(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "Update Revision") is byte[] rev && rev.Length >= 4)
            info.Microcode = "0x" + BitConverter.ToUInt32(rev, rev.Length >= 8 ? 4 : 0).ToString("X");
        if (Reg(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode") is int hags) info.Hags = hags;

        var json = await RunPowerShell(InventoryScript);
        if (string.IsNullOrEmpty(json)) return info;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            info.Os = Str(r, "os");
            info.OsInstall = Date(r, "osInstall");
            info.Boot = Date(r, "boot") ?? info.Boot;
            if (Str(r, "cpu") is { Length: > 0 } cpu) info.CpuName = cpu;
            info.Cores = Int(r, "cores");
            info.MaxMhz = Int(r, "maxMhz");
            info.RamGb = Math.Round(Dbl(r, "ram") / (1024.0 * 1024 * 1024), 1);
            foreach (var m in Arr(r, "modules"))
            {
                var part = Str(m, "part");
                var mod = new MemModule { Gb = Math.Round(Dbl(m, "cap") / (1024.0 * 1024 * 1024)), Speed = Int(m, "speed"), Configured = Int(m, "conf"), Part = part, Slot = Str(m, "slot"), Maker = Str(m, "maker") };
                var match = System.Text.RegularExpressions.Regex.Match(part, "(2133|2400|2666|2800|2933|3000|3200|3333|3466|3600|3733|3866|4000|4133|4266|4400|4800|5200|5600|6000|6400|6800|7200|7600|8000)");
                if (match.Success) mod.Rated = int.Parse(match.Value);
                info.Modules.Add(mod);
            }
            info.GpuName = Str(r, "gpu");
            info.GpuDriver = Str(r, "gpuDriver");
            info.GpuVram = (ulong)Dbl(r, "gpuVram");
            info.BiosVersion = Str(r, "bios");
            info.BiosDate = Date(r, "biosDate");
            info.Board = Str(r, "board").Trim();
            foreach (var d in Arr(r, "disks"))
                info.Disks.Add(new DiskStatic { Number = Int(d, "n"), Model = Str(d, "model"), Media = Str(d, "media"), Bus = Str(d, "bus"), Size = (ulong)Dbl(d, "size") });
        }
        catch (JsonException) { }
        return info;
    }

    public static async Task<DefenderState?> Defender()
    {
        var json = await RunPowerShell(DefenderScript, 30_000);
        if (string.IsNullOrEmpty(json) || json == "null") return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            return new DefenderState
            {
                Realtime = r.GetProperty("rt").GetBoolean(),
                Antivirus = r.GetProperty("av").GetBoolean(),
                SigAgeDays = r.GetProperty("sig").GetInt64(),
                QuickScanAgeDays = r.GetProperty("quick").GetInt64(),
                FullScanAgeDays = r.GetProperty("full").GetInt64(),
                SigVersion = Str(r, "ver"),
            };
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static bool PendingReboot()
    {
        using var a = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
        using var b = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
        return a != null || b != null;
    }

    /// <summary>Windows Firewall on/off per profile (Domain, Private, Public).</summary>
    public static Dictionary<string, bool?> Firewall()
    {
        var result = new Dictionary<string, bool?>();
        foreach (var (name, key) in new[] { ("ドメイン", "DomainProfile"), ("プライベート", "StandardProfile"), ("パブリック", "PublicProfile") })
        {
            var v = Reg(@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\" + key, "EnableFirewall");
            result[name] = v is int i ? i != 0 : null;
        }
        return result;
    }

    private static readonly (string Log, string Query, string Kind, Level Level)[] EventQueries =
    {
        ("System", "*[System[(EventID=41)]]", "unexpected-shutdown", Level.Bad),
        ("System", "*[System[Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and (EventID=1001)]]", "bluescreen", Level.Bad),
        ("System", "*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger'] and (Level=1 or Level=2 or Level=3)]]", "hardware-error", Level.Bad),
        ("System", "*[System[Provider[@Name='disk' or @Name='stornvme' or @Name='storahci' or @Name='Ntfs'] and (Level=1 or Level=2 or Level=3)]]", "disk-error", Level.Bad),
        ("Microsoft-Windows-Windows Defender/Operational", "*[System[(EventID=1116 or EventID=1117)]]", "threat", Level.Bad),
        ("Microsoft-Windows-Windows Defender/Operational", "*[System[(EventID=5001 or EventID=5010 or EventID=5012)]]", "defender-off", Level.Bad),
        ("System", "*[System[Provider[@Name='Service Control Manager'] and (EventID=7031 or EventID=7034)]]", "service-crash", Level.Warn),
        ("Application", "*[System[(EventID=1000 or EventID=1002)]]", "app-crash", Level.Info),
    };

    public static List<HealthEvent> Events(DateTime since)
    {
        var list = new List<HealthEvent>();
        long ms = (long)Math.Max(1000, (DateTime.Now - since).TotalMilliseconds);
        foreach (var (log, q, kind, level) in EventQueries)
        {
            // "*[System[...]]" -> add the time filter inside System[...]
            string query = q[..^2] + $" and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
            try
            {
                using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, query) { ReverseDirection = true });
                int n = 0;
                for (var e = reader.ReadEvent(); e != null && n < 60; e = reader.ReadEvent(), n++)
                {
                    using (e)
                    {
                        string msg;
                        string k = kind;
                        if (kind == "app-crash")
                        {
                            msg = e.Properties.Count > 0 ? e.Properties[0].Value?.ToString() ?? "" : "";
                            if (e.Id == 1002) k = "app-hang";
                        }
                        else
                        {
                            try { msg = e.FormatDescription() ?? ""; } catch (Exception) { msg = ""; }
                        }
                        msg = FirstLine(msg, 200);
                        list.Add(new HealthEvent
                        {
                            Key = $"{log}#{e.RecordId}",
                            Kind = k,
                            Level = level,
                            Id = e.Id,
                            Provider = e.ProviderName ?? "",
                            Time = e.TimeCreated ?? DateTime.Now,
                            Message = msg,
                        });
                    }
                }
            }
            catch (Exception)
            {
                // a log can be missing or locked; skip it
            }
        }
        return list.OrderByDescending(e => e.Time).Take(150).ToList();
    }

    private static string FirstLine(string s, int max)
    {
        var line = s.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        return line.Length > max ? line[..max] + "…" : line;
    }

    public static object? Reg(string path, string name)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(path);
            return k?.GetValue(name);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static int Int(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? (int)v.GetDouble() : 0;
    private static double Dbl(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    private static DateTime? Date(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && DateTime.TryParse(v.GetString(), out var d) ? d : null;

    private static IEnumerable<JsonElement> Arr(JsonElement e, string n)
    {
        if (!e.TryGetProperty(n, out var v)) yield break;
        if (v.ValueKind == JsonValueKind.Array) foreach (var x in v.EnumerateArray()) yield return x;
        else if (v.ValueKind == JsonValueKind.Object) yield return v;
    }
}
