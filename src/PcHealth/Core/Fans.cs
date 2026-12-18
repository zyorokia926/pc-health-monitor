using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace PcHealth.Core;

// The fan page talks to the fan agent (FanAgent.cs): a copy of this exe that runs as SYSTEM, because the
// motherboard's fan chip can only be read and set with administrator rights. This file is the app side:
// the shared messages, the pipe client, and installing / removing the agent (one UAC prompt).

/// <summary>How one fan is driven.</summary>
public sealed class FanSetting
{
    /// <summary>auto (the BIOS decides) / fixed / curve.</summary>
    public string Mode { get; set; } = "auto";
    public double Percent { get; set; } = 50;
    /// <summary>cpu / gpu: the temperature the curve follows.</summary>
    public string Source { get; set; } = "cpu";
    /// <summary>Temperature (°C) → percent, four points in rising temperature.</summary>
    public List<double[]> Points { get; set; } = DefaultPoints();

    public static List<double[]> DefaultPoints() => new() { new double[] { 40, 30 }, new double[] { 60, 45 }, new double[] { 75, 70 }, new double[] { 85, 100 } };

    /// <summary>The percent for a temperature: straight lines between the points, flat outside them.</summary>
    public static double Curve(List<double[]> points, double temp)
    {
        var p = points.Where(x => x.Length >= 2).OrderBy(x => x[0]).ToList();
        if (p.Count == 0) return 100;
        if (temp <= p[0][0]) return p[0][1];
        for (int i = 1; i < p.Count; i++)
            if (temp <= p[i][0])
            {
                double span = p[i][0] - p[i - 1][0];
                return span <= 0 ? p[i][1] : p[i - 1][1] + (p[i][1] - p[i - 1][1]) * (temp - p[i - 1][0]) / span;
            }
        return p[^1][1];
    }

    public FanSetting Copy() => new() { Mode = Mode, Percent = Percent, Source = Source, Points = Points.Select(x => (double[])x.Clone()).ToList() };
}

public sealed class FanInfo
{
    /// <summary>The control's id when it can be set, otherwise the speed sensor's id (LibreHardwareMonitor identifiers).</summary>
    public string Id { get; set; } = "";
    /// <summary>The chip's own name, such as "Fan #2" or "GPU Fan 1".</summary>
    public string Name { get; set; } = "";
    /// <summary>board / gpu</summary>
    public string Group { get; set; } = "board";
    public int Index { get; set; }
    public double? Rpm { get; set; }
    /// <summary>The duty the chip is giving now (0–100).</summary>
    public double? Percent { get; set; }
    public bool Controllable { get; set; }
    public double Min { get; set; } = 20;
    public double Max { get; set; } = 100;
    public FanSetting Setting { get; set; } = new();
    public bool Testing { get; set; }
    /// <summary>This program is driving the fan now (not the BIOS).</summary>
    public bool Driven { get; set; }
}

public sealed class FanStatus
{
    public string Version { get; set; } = "";
    public DateTime Time { get; set; }
    public string Board { get; set; } = "";
    public string Chip { get; set; } = "";
    public double? CpuTemp { get; set; }
    public double? GpuTemp { get; set; }
    public bool Emergency { get; set; }
    public string? Error { get; set; }
    /// <summary>The ASUS fan service was stopped by this program (and can be put back).</summary>
    public bool AsusStoppedByUs { get; set; }
    public List<FanInfo> Fans { get; set; } = new();
}

public sealed class FanRequest
{
    /// <summary>status / set / test / asus / quit</summary>
    public string Cmd { get; set; } = "status";
    public string? Id { get; set; }
    public FanSetting? Setting { get; set; }
    /// <summary>asus: true = stop the ASUS fan service, false = put it back. quit: also put the ASUS service back.</summary>
    public bool Flag { get; set; }
}

public sealed class FanReply
{
    public bool Ok { get; set; }
    public string? Message { get; set; }
    public FanStatus? Status { get; set; }
}

/// <summary>The app side of the fan agent.</summary>
public static class Fans
{
    public const string PipeName = "PcHealth.Fans.v1";
    public const string TaskName = "pc-health fan agent";
    public const string AsusService = "AsusFanControlService";

    public static string AgentDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "pc-health", "fan");
    public static string AgentExe => Path.Combine(AgentDir, "PcHealth.exe");
    public static bool Installed => File.Exists(AgentExe);

    public static string AppVersion => typeof(Fans).Assembly.GetName().Version?.ToString(3) ?? "";

    /// <summary>The ASUS fan service (Armoury Crate / AI Suite) is installed.</summary>
    public static bool AsusPresent
    {
        get { try { using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + AsusService); return k != null; } catch (Exception) { return false; } }
    }

    public static bool AsusRunning
    {
        get
        {
            var list = Process.GetProcessesByName(AsusService);
            bool any = list.Length > 0;
            foreach (var p in list) p.Dispose();
            return any;
        }
    }

    private static readonly JsonSerializerOptions Json = new();

    /// <summary>One request, one reply. Null when the agent is not running.</summary>
    public static async Task<FanReply?> Call(FanRequest req, int timeoutMs = 1500)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var cts = new CancellationTokenSource(timeoutMs + 3000);
            await pipe.ConnectAsync(timeoutMs, cts.Token);
            var line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(req, Json) + "\n");
            await pipe.WriteAsync(line, cts.Token);
            await pipe.FlushAsync(cts.Token);
            using var reader = new StreamReader(pipe, Encoding.UTF8);
            var text = await reader.ReadLineAsync(cts.Token);
            return string.IsNullOrEmpty(text) ? null : JsonSerializer.Deserialize<FanReply>(text, Json);
        }
        catch (Exception) { return null; }
    }

    public static async Task<FanStatus?> Status() => (await Call(new FanRequest { Cmd = "status" }))?.Status;

    public static Task<FanReply?> Set(string id, FanSetting s) => Call(new FanRequest { Cmd = "set", Id = id, Setting = s });
    public static Task<FanReply?> Test(string id) => Call(new FanRequest { Cmd = "test", Id = id });
    /// <summary>Starts stopping (true) or putting back (false) the ASUS fan service; it finishes within about 10 seconds.</summary>
    public static Task<FanReply?> Asus(bool stop) => Call(new FanRequest { Cmd = "asus", Flag = stop });

    /// <summary>Copies this exe to Program Files and registers a SYSTEM task that starts it at boot (one UAC prompt).</summary>
    public static async Task<(bool Ok, string Message)> Install()
    {
        string exe = Environment.ProcessPath ?? "";
        if (!File.Exists(exe)) return (false, "このアプリの exe が見つかりません");
        // an agent that is already running gives the fans back to the BIOS before it is replaced
        if (await Call(new FanRequest { Cmd = "quit" }) != null) await Task.Delay(1500);
        string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? "";
        // a framework-dependent build (while developing) needs its whole folder; the shipped exe is one file
        bool folder = File.Exists(Path.Combine(Path.GetDirectoryName(exe)!, "PcHealth.dll"));
        string Q(string s) => "'" + s.Replace("'", "''") + "'";
        string script = $$"""
$ErrorActionPreference = 'Stop'
$name = {{Q(TaskName)}}
$src = {{Q(exe)}}
$bin = Join-Path $env:ProgramFiles 'pc-health\fan'
$data = Join-Path $env:ProgramData 'pc-health\fans'
try {
  Stop-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue
  Get-Process PcHealth -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$bin\*" } | Stop-Process -Force -ErrorAction SilentlyContinue
  Start-Sleep -Milliseconds 700
  New-Item -ItemType Directory -Path $bin -Force | Out-Null
  New-Item -ItemType Directory -Path $data -Force | Out-Null
  # only SYSTEM and administrators may change the agent's settings; users may read them
  icacls $data /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' | Out-Null
  if ({{(folder ? "$true" : "$false")}}) { Copy-Item -Path (Join-Path (Split-Path $src) '*') -Destination $bin -Recurse -Force }
  else { Copy-Item -LiteralPath $src -Destination (Join-Path $bin 'PcHealth.exe') -Force }
  $action = New-ScheduledTaskAction -Execute (Join-Path $bin 'PcHealth.exe') -Argument '--fan-agent --user {{sid}}'
  $trigger = New-ScheduledTaskTrigger -AtStartup
  $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
  $settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1)
  Register-ScheduledTask -TaskName $name -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Description 'PC Health Monitor: reads fan speeds and sets them as chosen in the app.' -Force | Out-Null
  Start-ScheduledTask -TaskName $name
  'DONE'
} catch { 'ERROR ' + $_.Exception.Message }
""";
        var text = await Elevated.Output(script);
        if (text == null) return (false, "キャンセルされました (管理者の許可が必要です)");
        if (text.Contains("ERROR ")) return (false, "導入に失敗しました: " + text[(text.IndexOf("ERROR ") + 6)..].Split('\n')[0].Trim());
        if (!text.Contains("DONE")) return (false, "導入の結果を確かめられませんでした");
        for (int i = 0; i < 30; i++)
        {
            if (await Status() != null) return (true, "ファンの裏方を導入しました。PC を起動するたびに自動で動きます。");
            await Task.Delay(1000);
        }
        return (false, "裏方を登録しましたが、まだ応答がありません。少し待ってからページを開き直してください");
    }

    /// <summary>Gives every fan back to the BIOS, puts the ASUS service back if this program stopped it, and removes the agent.</summary>
    public static async Task<(bool Ok, string Message)> Uninstall()
    {
        if (await Call(new FanRequest { Cmd = "quit", Flag = true }, 3000) != null) await Task.Delay(2500);
        string script = $$"""
$name = '{{TaskName}}'
$bin = Join-Path $env:ProgramFiles 'pc-health\fan'
Stop-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue
Get-Process PcHealth -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$bin\*" } | Stop-Process -Force -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName $name -Confirm:$false -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 700
Remove-Item -LiteralPath $bin -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath (Join-Path $env:ProgramData 'pc-health\fans') -Recurse -Force -ErrorAction SilentlyContinue
'DONE'
""";
        var text = await Elevated.Output(script);
        if (text == null) return (false, "キャンセルされました");
        return text.Contains("DONE") ? (true, "ファンの裏方を削除しました。ファンは BIOS の設定に戻りました") : (false, "削除できませんでした");
    }
}
