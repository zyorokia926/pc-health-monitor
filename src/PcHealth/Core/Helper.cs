using System.Diagnostics;
using System.Text;

namespace PcHealth.Core;

/// <summary>
/// The admin helper: a scheduled task that runs as SYSTEM once a minute and writes what only an
/// administrator can read (SSD temperature and wear, boot timing, crash dumps) to C:\ProgramData\pc-health,
/// a folder only administrators can change. Installing, updating or removing it asks for UAC.
/// </summary>
public static class Helper
{
    public const string TaskName = "pc-health SSD helper";
    public const int Version = 3;
    public static readonly string OutDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "pc-health");
    private static readonly string OldDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "pc-health");

    /// <summary>The freshest ssd.json (the new place first, then the one the first helper wrote).</summary>
    public static string SsdFile => Fresh("ssd.json");
    public static string BootFile => Fresh("boot.json");
    public static string CrashFile => Fresh("crash.json");
    public static string RestoreFile => Path.Combine(OutDir, "restore.json");

    private static string Fresh(string name)
    {
        string a = Path.Combine(OutDir, name), b = Path.Combine(OldDir, name);
        if (!File.Exists(a)) return b;
        if (!File.Exists(b)) return a;
        return File.GetLastWriteTimeUtc(a) >= File.GetLastWriteTimeUtc(b) ? a : b;
    }

    /// <summary>0 = not installed, 1 = the first helper (SSD only), 2 = this version.</summary>
    public static int InstalledVersion
    {
        get
        {
            try
            {
                var v = Path.Combine(OutDir, "version.txt");
                if (File.Exists(v) && int.TryParse(File.ReadAllText(v).Trim(), out int n) && File.Exists(Path.Combine(OutDir, "ssd.json"))) return n;
            }
            catch (Exception) { }
            var old = Path.Combine(OldDir, "ssd.json");
            return File.Exists(old) && DateTime.UtcNow - File.GetLastWriteTimeUtc(old) < TimeSpan.FromMinutes(10) ? 1 : 0;
        }
    }

    // Kept ASCII-only: Windows PowerShell 5.1 reads BOM-less files as ANSI.
    private const string HelperScript = """
# PC Health Monitor admin helper (v3). Runs as SYSTEM once a minute. Read-only on the system:
# writes disk reliability counters, boot timing, crash dump names and restore points as JSON into -Dir.
param([Parameter(Mandatory = $true)][string]$Dir)
$ErrorActionPreference = 'Continue'
function Save($name, $obj) {
  $json = $obj | ConvertTo-Json -Depth 5 -Compress
  $tmp = Join-Path $Dir "$name.tmp"
  [IO.File]::WriteAllText($tmp, $json, (New-Object Text.UTF8Encoding $false))
  Move-Item -LiteralPath $tmp -Destination (Join-Path $Dir $name) -Force
}
$now = [double][DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
$disks = @()
foreach ($pd in Get-PhysicalDisk) {
  $rc = $null
  try { $rc = $pd | Get-StorageReliabilityCounter } catch { }
  $letters = @()
  try { $letters = @(Get-Partition -DiskNumber ([int]$pd.DeviceId) -ErrorAction Stop | Where-Object { $_.DriveLetter } | ForEach-Object { "$($_.DriveLetter):" }) } catch { }
  $name = [string]$pd.FriendlyName
  if ($letters.Count) { $name = "$name ($($letters -join ' '))" }
  $disks += [ordered]@{
    name = $name; media = [string]$pd.MediaType; serial = ([string]$pd.SerialNumber).Trim(); size = [double]$pd.Size
    temp = $(if ($rc -and $rc.Temperature) { [double]$rc.Temperature } else { $null })
    maxTemp = $(if ($rc -and $rc.TemperatureMax) { [double]$rc.TemperatureMax } else { $null })
    wear = $(if ($rc -and $null -ne $rc.Wear) { [double]$rc.Wear } else { $null })
    hours = $(if ($rc -and $null -ne $rc.PowerOnHours) { [double]$rc.PowerOnHours } else { $null })
    readErrors = $(if ($rc -and $null -ne $rc.ReadErrorsUncorrected) { [double]$rc.ReadErrorsUncorrected } else { $null })
    health = [string]$pd.HealthStatus
    opStatus = [string]($pd.OperationalStatus -join ', ')
    bus = [string]$pd.BusType; firmware = [string]$pd.FirmwareVersion
    readErrorsTotal = $(if ($rc -and $null -ne $rc.ReadErrorsTotal) { [double]$rc.ReadErrorsTotal } else { $null })
    readErrorsCorrected = $(if ($rc -and $null -ne $rc.ReadErrorsCorrected) { [double]$rc.ReadErrorsCorrected } else { $null })
    writeErrorsTotal = $(if ($rc -and $null -ne $rc.WriteErrorsTotal) { [double]$rc.WriteErrorsTotal } else { $null })
    writeErrorsUncorrected = $(if ($rc -and $null -ne $rc.WriteErrorsUncorrected) { [double]$rc.WriteErrorsUncorrected } else { $null })
    readLatencyMax = $(if ($rc -and $null -ne $rc.ReadLatencyMax) { [double]$rc.ReadLatencyMax } else { $null })
    writeLatencyMax = $(if ($rc -and $null -ne $rc.WriteLatencyMax) { [double]$rc.WriteLatencyMax } else { $null })
    startStop = $(if ($rc -and $null -ne $rc.StartStopCycleCount) { [double]$rc.StartStopCycleCount } else { $null })
    loadUnload = $(if ($rc -and $null -ne $rc.LoadUnloadCycleCount) { [double]$rc.LoadUnloadCycleCount } else { $null })
  }
}
$predict = @()
try { foreach ($f in Get-CimInstance -Namespace root\wmi -ClassName MSStorageDriver_FailurePredictStatus -ErrorAction Stop) { $predict += [ordered]@{ instance = [string]$f.InstanceName; fail = [bool]$f.PredictFailure; reason = [double]$f.Reason } } } catch { }
Save 'ssd.json' ([ordered]@{ ms = $now; disks = $disks; predict = $predict })

$restoreFile = Join-Path $Dir 'restore.json'
if (-not (Test-Path $restoreFile) -or ((Get-Date) - (Get-Item $restoreFile).LastWriteTime).TotalMinutes -gt 30) {
  $points = @(); $enabled = $null
  try {
    foreach ($r in @(Get-ComputerRestorePoint -ErrorAction Stop)) {
      $points += [ordered]@{ time = ([Management.ManagementDateTimeConverter]::ToDateTime($r.CreationTime)).ToString('o'); name = [string]$r.Description; type = [int]$r.RestorePointType }
    }
  } catch { }
  try { $k = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\SPP\Clients' -ErrorAction Stop; $enabled = @($k.PSObject.Properties | Where-Object { $_.Name -like '{*' }).Count -gt 0 } catch { $enabled = $false }
  Save 'restore.json' ([ordered]@{ ms = $now; enabled = $enabled; points = $points })
}

$bootFile = Join-Path $Dir 'boot.json'
if (-not (Test-Path $bootFile) -or ((Get-Date) - (Get-Item $bootFile).LastWriteTime).TotalMinutes -gt 30) {
  $boots = @(); $slow = @()
  try {
    $events = Get-WinEvent -LogName 'Microsoft-Windows-Diagnostics-Performance/Operational' -MaxEvents 400 -ErrorAction Stop
    foreach ($e in $events) {
      $x = [xml]$e.ToXml(); $d = @{}
      foreach ($n in $x.Event.EventData.Data) { $d[[string]$n.Name] = [string]$n.'#text' }
      if ($e.Id -eq 100 -and $boots.Count -lt 20) {
        $boots += [ordered]@{ time = $e.TimeCreated.ToString('o'); bootMs = [double]$d['BootTime']; mainMs = [double]$d['MainPathBootTime']; postMs = [double]$d['BootPostBootTime'] }
      } elseif ($e.Id -ge 101 -and $e.Id -le 110 -and $slow.Count -lt 80) {
        $fn = $d['FriendlyName']; if (-not $fn) { $fn = $d['Name'] }
        $slow += [ordered]@{ time = $e.TimeCreated.ToString('o'); id = $e.Id; name = [string]$fn; file = [string]$d['Name']; totalMs = [double]$d['TotalTime']; degradeMs = [double]$d['DegradationTime'] }
      }
    }
  } catch { }
  Save 'boot.json' ([ordered]@{ ms = $now; boots = $boots; slow = $slow })
}

$crashFile = Join-Path $Dir 'crash.json'
$dumpFiles = @(Get-ChildItem "$env:SystemRoot\Minidump" -Filter *.dmp -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 30)
if (-not (Test-Path $crashFile) -or ((Get-Date) - (Get-Item $crashFile).LastWriteTime).TotalMinutes -gt 30 -or ($dumpFiles.Count -gt 0 -and $dumpFiles[0].LastWriteTime -gt (Get-Item $crashFile).LastWriteTime)) {
  $dumps = @()
  foreach ($f in $dumpFiles) { $dumps += [ordered]@{ file = $f.Name; time = $f.LastWriteTime.ToString('o'); size = [double]$f.Length } }
  Save 'crash.json' ([ordered]@{ ms = $now; dumps = $dumps })
}
""";

    private const string InstallScript = """
# Installs or updates the PC Health Monitor admin helper. Runs elevated. ASCII-only.
param([string]$Source, [string]$Log, [switch]$PerfLog, [string]$User)
$ErrorActionPreference = 'Stop'
Start-Transcript -Path $Log -Force | Out-Null
try {
  $taskName = 'pc-health SSD helper'
  $bin = Join-Path $env:ProgramFiles 'pc-health'
  $out = Join-Path $env:ProgramData 'pc-health'
  New-Item -ItemType Directory -Path $bin -Force | Out-Null
  New-Item -ItemType Directory -Path $out -Force | Out-Null
  # only SYSTEM and administrators may change these folders; users may read the output
  icacls $out /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' | Out-Null
  Copy-Item -LiteralPath (Join-Path $Source 'helper.ps1') -Destination (Join-Path $bin 'helper.ps1') -Force
  Copy-Item -LiteralPath (Join-Path $Source 'uninstall.ps1') -Destination (Join-Path $bin 'uninstall.ps1') -Force
  Remove-Item (Join-Path $bin 'ssd-helper.ps1') -ErrorAction SilentlyContinue
  $script = Join-Path $bin 'helper.ps1'
  $arg = "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$script`" -Dir `"$out`""
  $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument $arg
  $trigger = New-ScheduledTaskTrigger -Once -At (Get-Date).AddSeconds(20) -RepetitionInterval (New-TimeSpan -Minutes 1)
  $boot = New-ScheduledTaskTrigger -AtStartup
  $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
  $settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit (New-TimeSpan -Minutes 2) -MultipleInstances IgnoreNew -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable
  Register-ScheduledTask -TaskName $taskName -Action $action -Trigger @($trigger, $boot) -Principal $principal -Settings $settings -Description 'PC Health Monitor: reads SSD health, boot timing and crash dump names (read-only).' -Force | Out-Null
  Set-Content -Path (Join-Path $out 'version.txt') -Value '3' -Encoding ASCII
  Start-ScheduledTask -TaskName $taskName
  $deadline = (Get-Date).AddSeconds(60)
  do { Start-Sleep -Milliseconds 500 } while ((Get-ScheduledTask -TaskName $taskName).State -eq 'Running' -and (Get-Date) -lt $deadline)
  Write-Output ("RESULT " + (Get-ScheduledTaskInfo -TaskName $taskName).LastTaskResult)
  if ($PerfLog -and $User) {
    try { Add-LocalGroupMember -SID 'S-1-5-32-559' -Member $User -ErrorAction Stop; Write-Output 'PERFLOG ADDED' }
    catch { if ($_.Exception.Message -match 'already|既に|すでに') { Write-Output 'PERFLOG ALREADY' } else { Write-Output ("PERFLOG ERROR " + $_.Exception.Message) } }
  }
  Write-Output 'DONE'
} catch { Write-Output ("ERROR " + $_.Exception.Message) }
finally { Stop-Transcript | Out-Null }
""";

    private const string UninstallScript = """
# Removes the PC Health Monitor admin helper. Runs elevated. ASCII-only.
param([string]$Log)
Start-Transcript -Path $Log -Force | Out-Null
Unregister-ScheduledTask -TaskName 'pc-health SSD helper' -Confirm:$false -ErrorAction SilentlyContinue
Remove-Item -LiteralPath (Join-Path $env:ProgramFiles 'pc-health') -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath (Join-Path $env:ProgramData 'pc-health') -Recurse -Force -ErrorAction SilentlyContinue
Write-Output 'DONE'
Stop-Transcript | Out-Null
""";

    /// <summary>Runs an elevated PowerShell script (Windows shows the UAC prompt). Returns the transcript text.</summary>
    private static async Task<string> RunElevated(string script, string args)
    {
        string dir = Path.Combine(Path.GetTempPath(), "PcHealthHelper-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "helper.ps1"), HelperScript, Encoding.ASCII);
        File.WriteAllText(Path.Combine(dir, "uninstall.ps1"), UninstallScript, Encoding.ASCII);
        File.WriteAllText(Path.Combine(dir, "run.ps1"), script, Encoding.ASCII);
        string log = Path.Combine(dir, "log.txt");
        var psi = new ProcessStartInfo("powershell.exe",
            $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{Path.Combine(dir, "run.ps1")}\" -Log \"{log}\" {args.Replace("{dir}", dir)}")
        { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        try
        {
            using var p = Process.Start(psi)!;
            await p.WaitForExitAsync();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return "CANCELLED";
        }
        string text = File.Exists(log) ? File.ReadAllText(log) : "";
        try { Directory.Delete(dir, true); } catch (Exception) { }
        return text;
    }

    /// <summary>Installs or updates the helper. With <paramref name="perfLog"/> also lets this user read performance traces (for FPS; takes effect after signing in again).</summary>
    public static async Task<(bool Ok, string Message)> Install(bool perfLog)
    {
        string user = Environment.UserDomainName + "\\" + Environment.UserName;
        string text = await RunElevated(InstallScript, $"-Source \"{{dir}}\"" + (perfLog ? $" -PerfLog -User \"{user}\"" : ""));
        if (text == "CANCELLED") return (false, "キャンセルされました (管理者の許可が必要です)");
        if (text.Contains("ERROR ")) return (false, "導入に失敗しました: " + text[(text.IndexOf("ERROR ") + 6)..].Split('\n')[0].Trim());
        if (!text.Contains("DONE")) return (false, "導入の結果を確かめられませんでした");
        string msg = "管理者ヘルパーを導入しました。1分ごとに SSD の状態・起動時間・ブルースクリーンの記録を読み取ります。";
        if (text.Contains("PERFLOG ADDED")) msg += " FPS の計測は、一度サインアウトしてサインインし直すと使えます。";
        else if (text.Contains("PERFLOG ALREADY")) msg += " FPS の計測の許可はすでにあります。";
        else if (text.Contains("PERFLOG ERROR")) msg += " FPS の計測の許可は追加できませんでした。";
        return (true, msg);
    }

    public static async Task<(bool Ok, string Message)> Uninstall()
    {
        string text = await RunElevated(UninstallScript.Replace("param([string]$Log)", "param([string]$Log, [string]$Source)"), "");
        if (text == "CANCELLED") return (false, "キャンセルされました");
        return (text.Contains("DONE"), text.Contains("DONE") ? "管理者ヘルパーを削除しました" : "削除できませんでした");
    }
}
