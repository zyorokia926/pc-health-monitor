using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Win32;

namespace PcHealth.Core;

/// <summary>Runs a command as administrator and reads back what it printed (Windows shows the UAC prompt).</summary>
public static class Elevated
{
    /// <summary>The script's output, or null when the user said no.</summary>
    public static async Task<string?> Output(string script)
    {
        string file = Path.Combine(Path.GetTempPath(), "pchealth-" + Guid.NewGuid().ToString("N")[..8] + ".txt");
        string wrapped = $"[Console]::OutputEncoding = [Text.Encoding]::UTF8\n& {{\n{script}\n}} *>&1 | Out-String -Width 400 | Set-Content -LiteralPath '{file}' -Encoding UTF8";
        bool ok = await Ps.RunElevated(wrapped);
        try
        {
            if (!File.Exists(file)) return ok ? "" : null;
            var text = await File.ReadAllTextAsync(file);
            return text;
        }
        finally { try { File.Delete(file); } catch (Exception) { } }
    }

    /// <summary>Runs a console program and returns its output (console code page aware).</summary>
    public static async Task<string> Run(string exe, string args, int timeoutMs = 60000)
    {
        try
        {
            var enc = Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = enc, StandardErrorEncoding = enc };
            using var p = Process.Start(psi)!;
            var read = p.StandardOutput.ReadToEndAsync();
            var err = p.StandardError.ReadToEndAsync();
            var done = await Task.WhenAny(Task.WhenAll(read, err), Task.Delay(timeoutMs));
            if (done is not Task<string[]>) { try { p.Kill(true); } catch (Exception) { } }
            return (read.IsCompleted ? read.Result : "") + (err.IsCompleted ? err.Result : "");
        }
        catch (Exception ex) { return ex.Message; }
    }
}

// ============================================================ 1. battery

public sealed class BatteryInfo
{
    public bool Present;
    public string Name = "";
    public double? DesignWh, FullWh;
    public int? Cycles;
    public int Percent;
    public bool Charging, OnAc;
    public TimeSpan? Remaining;
    /// <summary>How much of the original capacity is gone, 0–100.</summary>
    public double? WearPct => DesignWh is > 0 && FullWh is double f ? Math.Clamp(100 - f / DesignWh.Value * 100, 0, 100) : null;
    public List<(DateTime Day, double FullWh)> CapacityHistory = new();
    public string? Error;
}

public static class Battery
{
    public static BatteryInfo Now()
    {
        var b = new BatteryInfo();
        var ps = System.Windows.Forms.SystemInformation.PowerStatus;
        b.Present = ps.BatteryChargeStatus != System.Windows.Forms.BatteryChargeStatus.NoSystemBattery && ps.BatteryChargeStatus != System.Windows.Forms.BatteryChargeStatus.Unknown;
        b.Percent = (int)Math.Round(ps.BatteryLifePercent * 100);
        b.OnAc = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        b.Charging = (ps.BatteryChargeStatus & System.Windows.Forms.BatteryChargeStatus.Charging) != 0;
        if (ps.BatteryLifeRemaining > 0) b.Remaining = TimeSpan.FromSeconds(ps.BatteryLifeRemaining);
        return b;
    }

    /// <summary>Reads Windows' battery report (powercfg /batteryreport): design and full capacity, cycles, capacity history.</summary>
    public static async Task<BatteryInfo> Report()
    {
        var b = Now();
        if (!b.Present) return b;
        string file = Path.Combine(Path.GetTempPath(), "pchealth-battery.xml");
        try
        {
            await Elevated.Run("powercfg.exe", $"/batteryreport /xml /output \"{file}\"", 30000);
            if (!File.Exists(file)) { b.Error = "電池のレポートを作れませんでした"; return b; }
            var doc = XDocument.Load(file);
            XNamespace ns = doc.Root?.Name.Namespace ?? "";
            var bat = doc.Descendants(ns + "Battery").FirstOrDefault();
            if (bat != null)
            {
                b.Name = $"{bat.Element(ns + "Manufacturer")?.Value} {bat.Element(ns + "Id")?.Value}".Trim();
                if (double.TryParse(bat.Element(ns + "DesignCapacity")?.Value, out var d)) b.DesignWh = d / 1000;
                if (double.TryParse(bat.Element(ns + "FullChargeCapacity")?.Value, out var f)) b.FullWh = f / 1000;
                if (int.TryParse(bat.Element(ns + "CycleCount")?.Value, out var c) && c > 0) b.Cycles = c;
            }
            foreach (var h in doc.Descendants(ns + "HistoryEntry"))
            {
                if (DateTime.TryParse(h.Attribute("StartDate")?.Value, out var day) && double.TryParse(h.Attribute("FullChargeCapacity")?.Value, out var full) && full > 0)
                    b.CapacityHistory.Add((day, full / 1000));
            }
        }
        catch (Exception ex) { b.Error = ex.Message; }
        finally { try { File.Delete(file); } catch (Exception) { } }
        return b;
    }

    public static string Verdict(BatteryInfo b) => b.WearPct switch
    {
        null => "劣化の度合いは読み取れませんでした",
        >= 40 => "かなり劣化しています。交換を考える時期です",
        >= 20 => "少し劣化しています。満充電のまま使い続けないと長持ちします",
        _ => "良好です",
    };
}

// ============================================================ 2. memory errors

public static class MemoryErrors
{
    public sealed record Item(DateTime Time, string Kind, string Detail, Level Level);

    public static List<Item> Read(int days = 365)
    {
        var list = new List<Item>();
        foreach (var e in EventReader.Read("System", "Provider[@Name='Microsoft-Windows-WHEA-Logger']", days, 100))
        {
            string kind = e.Id switch
            {
                1 or 18 => "致命的なハードウェアエラー",
                17 or 19 => "修正されたハードウェアエラー",
                47 => "修正されたメモリエラー",
                46 => "修正できなかったメモリエラー",
                _ => $"ハードウェアエラー ({e.Id})",
            };
            var level = e.Id is 1 or 18 or 46 ? Level.Bad : Level.Warn;
            list.Add(new Item(e.Time, kind, EventReader.FirstLine(e.Message, 220), level));
        }
        foreach (var e in EventReader.Read("System", "Provider[@Name='Microsoft-Windows-MemoryDiagnostics-Results']", days, 20))
        {
            bool bad = e.Id is 1102 or 1202;
            list.Add(new Item(e.Time, bad ? "Windows メモリ診断: エラーあり" : "Windows メモリ診断: エラーなし", EventReader.FirstLine(e.Message, 220), bad ? Level.Bad : Level.Ok));
        }
        return list.OrderByDescending(i => i.Time).ToList();
    }

    /// <summary>Opens the Windows memory test (it runs at the next restart).</summary>
    public static void StartTest() => Ask.Open(Path.Combine(Environment.SystemDirectory, "MdSched.exe"));
}

// ============================================================ 3. why is it slow

public static class WhySlow
{
    public sealed record Reason(Level Level, string Title, string Detail, double Weight);

    public static List<Reason> Analyze(Snapshot? s, History h, StaticInfo? st)
    {
        var list = new List<Reason>();
        if (s == null) return list;
        var procs = s.Processes.Where(p => p.Pid > 4 && p.Name != "Idle").ToList();
        string Name(ProcInfo p) => p.Description ?? p.Name;

        double cpuAvg = h.Cpu.Take(30).DefaultIfEmpty(0).Average();
        if (cpuAvg >= 80)
        {
            var top = procs.OrderByDescending(p => p.Cpu).Take(3).ToList();
            list.Add(new Reason(cpuAvg >= 95 ? Level.Bad : Level.Warn, $"CPU がほぼ使い切られています (この30秒の平均 {cpuAvg:0}%)",
                "いちばん使っているのは " + string.Join("、", top.Select(p => $"{Name(p)} ({p.Cpu:0}%)")) + "。使っていなければ閉じると軽くなります。", cpuAvg));
        }
        if (s.MemPercent >= 85)
        {
            var top = procs.OrderByDescending(p => p.PrivateWs).Take(3).ToList();
            list.Add(new Reason(s.MemPercent >= 93 ? Level.Bad : Level.Warn, $"メモリが足りなくなっています ({s.MemPercent:0}%)",
                "ディスクに逃がす動きが増えて全体が遅くなります。多く使っているのは " + string.Join("、", top.Select(p => $"{Name(p)} ({Fmt.Bytes(p.PrivateWs)})")) + "。ブラウザのタブを減らすのが効きます。", s.MemPercent));
        }
        double diskAvg = h.DiskActive.Take(30).DefaultIfEmpty(0).Average();
        if (diskAvg >= 85)
        {
            var top = procs.OrderByDescending(p => p.DiskBps).Take(3).Where(p => p.DiskBps > 0).ToList();
            list.Add(new Reason(Level.Warn, $"ディスクが休みなく動いています (平均 {diskAvg:0}%)",
                (top.Count > 0 ? "読み書きが多いのは " + string.Join("、", top.Select(p => $"{Name(p)} ({Fmt.Rate(p.DiskBps)})")) + "。" : "") + "Windows Update やウイルス検査、同期アプリが終わるまで待つと戻ることが多いです。", diskAvg * 0.9));
        }
        if (s.Gpu?.Util is double gu && gu >= 95)
        {
            var top = procs.OrderByDescending(p => p.Gpu).FirstOrDefault(p => p.Gpu > 5);
            list.Add(new Reason(Level.Info, $"GPU がいっぱいです ({gu:0}%)", top != null ? $"{Name(top)} が使っています。ゲーム中ならふつうです。" : "ゲームや動画の処理中ならふつうです。", 60));
        }
        if (st?.MaxMhz is > 0 && s.Cpu >= 60 && s.CpuMhz > 0 && s.CpuMhz < st.MaxMhz * 0.6)
            list.Add(new Reason(Level.Warn, $"CPU の速度が落ちています ({Fmt.Mhz(s.CpuMhz)} / 本来 {Fmt.Mhz(st.MaxMhz)})",
                "熱すぎるか、電源プランや電源の設定で速度が抑えられています。ノートPCなら電源につなぐと戻ることがあります。", 85));
        double hot = Math.Max(s.Gpu?.Temp ?? 0, s.Acpi ?? 0);
        if (hot >= 88) list.Add(new Reason(Level.Bad, $"とても熱くなっています ({hot:0}°C)", "熱くなると部品は自分で速度を落とします。吸気口のほこりと、PC のまわりの風通しを確かめてください。", 90));
        var c = s.Disks.Where(d => d.Letters.Contains("C:")).FirstOrDefault();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
        {
            double freePct = d.TotalSize > 0 ? d.AvailableFreeSpace * 100.0 / d.TotalSize : 100;
            if (freePct < 8) list.Add(new Reason(Level.Warn, $"{d.Name.TrimEnd('\\')} の空きが {freePct:0}% しかありません", "空きが少ないと Windows の動きが重くなります。「整理」の画面で大きなファイルを探せます。", 70));
        }
        if (s.Uptime.TotalDays >= 7) list.Add(new Reason(Level.Info, $"{s.Uptime.TotalDays:0} 日間 再起動していません", "長く動かし続けると、少しずつ重くなることがあります。一度再起動すると軽くなることがあります。", 30));
        var growing = App.Hub?.Recorder.Growing.FirstOrDefault();
        if (growing != null) list.Add(new Reason(Level.Warn, $"{growing.Name} のメモリが増え続けています", $"{growing.Minutes:0} 分で {growing.StartMb:0} MB → {growing.NowMb:0} MB。開き直すと戻ります。", 65));
        if (list.Count == 0) list.Add(new Reason(Level.Ok, "いまは重くなる原因が見当たりません", "CPU・メモリ・ディスク・温度・空き容量のどれにも余裕があります。重いと感じたときに、もう一度見てください。", 0));
        return list.OrderByDescending(r => r.Level).ThenByDescending(r => r.Weight).ToList();
    }
}

// ============================================================ 5. sleep and wake

public static class SleepInfo
{
    public sealed record Wake(DateTime Time, string Source);

    /// <summary>When the PC woke up and what woke it (from the System log, no admin needed).</summary>
    public static List<Wake> Wakes(int days = 14)
    {
        var list = new List<Wake>();
        foreach (var e in EventReader.Read("System", "Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and (EventID=1)", days, 60))
        {
            var src = e.Message.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("スリープ解除元") || l.StartsWith("Wake Source", StringComparison.OrdinalIgnoreCase));
            list.Add(new Wake(e.Time, src != null ? src.Split(':', 2).Last().Trim() : EventReader.FirstLine(e.Message, 120)));
        }
        return list;
    }

    /// <summary>What kept the PC awake or would wake it (powercfg /requests, /waketimers, /lastwake; needs admin).</summary>
    public static Task<string?> Requests() => Elevated.Output("""
'=== 眠るのを止めているもの (powercfg /requests) ==='
powercfg /requests
'=== 起こす予定のタイマー (powercfg /waketimers) ==='
powercfg /waketimers
'=== 最後に起こしたもの (powercfg /lastwake) ==='
powercfg /lastwake
'=== PC を起こせる機器 (powercfg /devicequery wake_armed) ==='
powercfg /devicequery wake_armed
""");

    public static async Task<string> LastWake() => await Elevated.Run("powercfg.exe", "/lastwake");

    public static async Task<string> WakeArmed() => await Elevated.Run("powercfg.exe", "/devicequery wake_armed");
}

// ============================================================ 6. heat trend (dust)

public static class HeatTrend
{
    public sealed record Line(string Part, double SlopePer30Days, double First, double Last, int Days, List<(DateTime Day, double Temp)> Points);

    private static List<Line>? _cache;
    private static DateTime _cacheDay;

    /// <summary>Daily median temperature at a similar load over 60 days, and how fast it rises.</summary>
    public static List<Line> Compute()
    {
        if (_cache != null && _cacheDay == DateTime.Today) return _cache;
        var gpu = new List<(DateTime, double)>();
        var board = new List<(DateTime, double)>();
        foreach (var day in Recorder.Days().Where(d => d >= DateTime.Today.AddDays(-60)).OrderBy(d => d))
        {
            var rows = Recorder.LoadDay(day);
            var g = rows.Where(r => r.Gpu >= 40 && r.GpuTemp > 0).Select(r => r.GpuTemp).ToList();
            if (g.Count >= 20) gpu.Add((day, Median(g)));
            var b = rows.Where(r => r.Cpu >= 25 && r.Acpi > 0).Select(r => r.Acpi).ToList();
            if (b.Count >= 20) board.Add((day, Median(b)));
        }
        var list = new List<Line>();
        if (Fit("GPU (負荷 40% 以上のとき)", gpu) is { } a) list.Add(a);
        if (Fit("マザーボード付近 (CPU 25% 以上のとき)", board) is { } c) list.Add(c);
        _cache = list;
        _cacheDay = DateTime.Today;
        return list;
    }

    private static Line? Fit(string name, List<(DateTime Day, double Temp)> pts)
    {
        if (pts.Count < 7) return null;
        double x0 = pts[0].Day.ToOADate();
        var xs = pts.Select(p => p.Day.ToOADate() - x0).ToArray();
        var ys = pts.Select(p => p.Temp).ToArray();
        double mx = xs.Average(), my = ys.Average();
        double sxx = xs.Sum(x => (x - mx) * (x - mx));
        if (sxx <= 0) return null;
        double slope = xs.Zip(ys).Sum(t => (t.First - mx) * (t.Second - my)) / sxx;
        return new Line(name, slope * 30, ys.Take(5).Average(), ys.TakeLast(5).Average(), pts.Count, pts);
    }

    public static (Level, string) Judge(Line l) => l.SlopePer30Days switch
    {
        >= 3 => (Level.Warn, $"同じ負荷でも 1か月に {l.SlopePer30Days:0.0}°C ずつ熱くなっています。ほこりの詰まりやグリスの劣化が考えられます。吸気口とファンの掃除をおすすめします"),
        >= 1.5 => (Level.Info, $"同じ負荷で 1か月に {l.SlopePer30Days:0.0}°C ほど上がっています。季節 (室温) の変化でも起こるので、様子を見てください"),
        _ => (Level.Ok, "同じ負荷での温度は安定しています"),
    };

    private static double Median(List<double> v)
    {
        v.Sort();
        return v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
    }
}

// ============================================================ 7. CPU slow-down (throttling)

public static class Throttle
{
    private const string FileName = "throttle.json";
    private static Dictionary<string, int>? _days;
    private static int _unsaved;
    public static bool Now { get; private set; }

    public static Dictionary<string, int> Days => _days ??= Store.Load<Dictionary<string, int>>(FileName);

    /// <summary>Counts seconds where the CPU is busy but runs far below its rated speed.</summary>
    public static void OnSample(Snapshot s, StaticInfo? st, int intervalMs)
    {
        Now = st?.MaxMhz is > 0 && s.Cpu >= 70 && s.CpuMhz > 0 && s.CpuMhz < st.MaxMhz * 0.6;
        if (!Now) return;
        var key = DateTime.Today.ToString("yyyy-MM-dd");
        Days[key] = Days.GetValueOrDefault(key) + Math.Max(1, intervalMs / 1000);
        if (++_unsaved >= 30) Save();
    }

    public static void Save()
    {
        _unsaved = 0;
        if (_days == null) return;
        foreach (var k in _days.Keys.Where(k => string.CompareOrdinal(k, DateTime.Today.AddDays(-90).ToString("yyyy-MM-dd")) < 0).ToList()) _days.Remove(k);
        Store.Save(FileName, _days);
    }

    /// <summary>Windows' own record that the firmware limited the CPU speed (Kernel-Processor-Power 37).</summary>
    public static List<Ev> FirmwareLimits(int days = 30) =>
        EventReader.Read("System", "Provider[@Name='Microsoft-Windows-Kernel-Processor-Power'] and (EventID=37)", days, 50);
}

// ============================================================ 8. sudden power loss

public static class PowerLoss
{
    public sealed record Item(DateTime Time, string Kind, string Detail);

    public static List<Item> Read(int days = 365)
    {
        var list = new List<Item>();
        foreach (var e in EventReader.Read("System", "Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=41)", days, 200))
        {
            // BugcheckCode (property 0) is 0 when the power simply went away
            long code = e.Props.Count > 0 && e.Props[0] is IConvertible c ? Convert.ToInt64(c) : 0;
            list.Add(new Item(e.Time, code == 0 ? "電源が急に切れた (Kernel-Power 41)" : $"ブルースクリーンのあと再起動 (停止コード 0x{code:X})",
                code == 0 ? "停電・電源ボタン長押し・電源ユニットやコンセントの不調などで、Windows が終わる前に電気が止まりました" : Hardware.Meaning($"0x{code:X8}")));
        }
        foreach (var e in EventReader.Read("System", "Provider[@Name='EventLog'] and (EventID=6008)", days, 200))
            if (!list.Any(i => Math.Abs((i.Time - e.Time).TotalMinutes) < 10))
                list.Add(new Item(e.Time, "前回のシャットダウンが予期せず終わった (6008)", EventReader.FirstLine(e.Message, 200)));
        return list.OrderByDescending(i => i.Time).ToList();
    }

    public static (Level, string) Judge(List<Item> items)
    {
        int recent = items.Count(i => i.Time > DateTime.Now.AddDays(-30));
        return recent switch
        {
            >= 3 => (Level.Bad, $"この30日で {recent} 回、電源が急に切れています。電源ユニット・コンセント・電源タップ・ケーブルの接触を確かめてください。UPS (無停電電源装置) も効果があります"),
            >= 1 => (Level.Warn, $"この30日で {recent} 回、電源が急に切れました。停電や長押しで切った覚えがなければ、電源まわりを確かめてください"),
            _ => (Level.Ok, "この30日は電源が急に切れたことはありません"),
        };
    }
}

// ============================================================ 9. reliability index

public static class Reliability
{
    public sealed record Point(DateTime Time, double Index);

    public static async Task<List<Point>> Read()
    {
        var json = await Ps.Run("""
$m = Get-CimInstance Win32_ReliabilityStabilityMetrics -ErrorAction SilentlyContinue | Select-Object -First 400
@($m | ForEach-Object { [ordered]@{ t = $_.TimeGenerated.ToUniversalTime().ToString('o'); v = [double]$_.SystemStabilityIndex } }) | ConvertTo-Json -Compress
""", 90000);
        var list = new List<Point>();
        foreach (var e in J.Items(J.Parse(json)))
            if (J.D(e, "t") is DateTime t && J.N(e, "v") is double v) list.Add(new Point(t, v));
        // the metric is written every hour; keep the last value of each day
        return list.GroupBy(p => p.Time.Date).Select(g => g.OrderBy(p => p.Time).Last()).OrderBy(p => p.Time).TakeLast(60).ToList();
    }

    /// <summary>Opens Windows' own reliability monitor.</summary>
    public static void OpenMonitor() => Ask.Open("perfmon.exe /rel");
}

// ============================================================ 10. browser extensions

public sealed class Extension
{
    public string Browser = "", Profile = "", Id = "", Name = "", Version = "", Path = "";
    public DateTime Updated;
    public List<string> Risky = new();
    public bool Enabled = true;
    public bool Old => Updated < DateTime.Now.AddDays(-365);
    public Level Level => Risky.Count >= 3 || (Risky.Count > 0 && Old) ? Level.Warn : Risky.Count > 0 || Old ? Level.Info : Level.Ok;
}

public static class Extensions
{
    private static readonly Dictionary<string, string> RiskyPerm = new()
    {
        ["<all_urls>"] = "すべてのサイト", ["*://*/*"] = "すべてのサイト", ["http://*/*"] = "すべてのサイト", ["https://*/*"] = "すべてのサイト",
        ["webRequest"] = "通信の監視", ["webRequestBlocking"] = "通信の書き換え", ["cookies"] = "Cookie", ["history"] = "閲覧履歴",
        ["tabs"] = "開いているタブ", ["debugger"] = "デバッガー", ["proxy"] = "プロキシ", ["nativeMessaging"] = "PC のアプリと通信",
        ["management"] = "ほかの拡張の管理", ["clipboardRead"] = "クリップボードの読み取り", ["downloads"] = "ダウンロード", ["privacy"] = "プライバシー設定",
        ["declarativeNetRequestWithHostAccess"] = "通信の書き換え", ["scripting"] = "ページへのスクリプト注入",
    };

    public static List<Extension> Read()
    {
        var list = new List<Extension>();
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        ReadChromium(list, "Chrome", Path.Combine(local, @"Google\Chrome\User Data"));
        ReadChromium(list, "Edge", Path.Combine(local, @"Microsoft\Edge\User Data"));
        ReadChromium(list, "Brave", Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data"));
        ReadFirefox(list, Path.Combine(roaming, @"Mozilla\Firefox\Profiles"));
        return list.OrderByDescending(e => e.Level).ThenBy(e => e.Browser).ThenBy(e => e.Name).ToList();
    }

    private static void ReadChromium(List<Extension> list, string browser, string userData)
    {
        if (!Directory.Exists(userData)) return;
        foreach (var profile in Directory.GetDirectories(userData))
        {
            string pn = System.IO.Path.GetFileName(profile);
            if (pn != "Default" && !pn.StartsWith("Profile ")) continue;
            var root = System.IO.Path.Combine(profile, "Extensions");
            if (!Directory.Exists(root)) continue;
            var disabled = DisabledIds(System.IO.Path.Combine(profile, "Preferences"), System.IO.Path.Combine(profile, "Secure Preferences"));
            foreach (var idDir in SafeDirs(root))
            {
                var verDir = SafeDirs(idDir).OrderByDescending(d => Directory.GetLastWriteTime(d)).FirstOrDefault();
                if (verDir == null) continue;
                var manifest = System.IO.Path.Combine(verDir, "manifest.json");
                if (!File.Exists(manifest)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(manifest), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                    var m = doc.RootElement;
                    string id = System.IO.Path.GetFileName(idDir);
                    var ext = new Extension
                    {
                        Browser = browser, Profile = pn, Id = id, Path = verDir,
                        Name = Resolve(J.S(m, "name"), verDir, J.S(m, "default_locale")),
                        Version = J.S(m, "version"),
                        Updated = Directory.GetLastWriteTime(verDir),
                        Enabled = !disabled.Contains(id),
                    };
                    // Chrome's own helper apps (web store, docs offline …) are not interesting
                    if (ext.Name.Length == 0 || id is "nmmhkkegccagdldgiimedpiccmgmieda" or "ghbmnnjooekpmoecnnnilnnbdlolhkhi" or "mhjfbmdgcfjbbpaeojofohoefgiehjai") continue;
                    var perms = new List<string>();
                    foreach (var key in new[] { "permissions", "host_permissions", "optional_permissions" })
                        if (m.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
                            foreach (var p in arr.EnumerateArray()) if (p.ValueKind == JsonValueKind.String) perms.Add(p.GetString()!);
                    if (m.TryGetProperty("content_scripts", out var cs) && cs.ValueKind == JsonValueKind.Array)
                        foreach (var c in cs.EnumerateArray())
                            if (c.TryGetProperty("matches", out var mm) && mm.ValueKind == JsonValueKind.Array)
                                foreach (var p in mm.EnumerateArray()) if (p.ValueKind == JsonValueKind.String) perms.Add(p.GetString()!);
                    ext.Risky = perms.Where(RiskyPerm.ContainsKey).Select(p => RiskyPerm[p]).Distinct().ToList();
                    list.Add(ext);
                }
                catch (Exception) { }
            }
        }
    }

    private static HashSet<string> DisabledIds(params string[] prefFiles)
    {
        var set = new HashSet<string>();
        foreach (var f in prefFiles)
        {
            try
            {
                if (!File.Exists(f)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(f));
                if (!doc.RootElement.TryGetProperty("extensions", out var ex) || !ex.TryGetProperty("settings", out var st)) continue;
                foreach (var p in st.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("state", out var s) && s.ValueKind == JsonValueKind.Number && s.GetInt32() == 0) set.Add(p.Name);
                    else if (p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("disable_reasons", out var r) && r.ValueKind == JsonValueKind.Number && r.GetInt32() != 0) set.Add(p.Name);
            }
            catch (Exception) { }
        }
        return set;
    }

    /// <summary>"__MSG_appName__" → the text from _locales.</summary>
    private static string Resolve(string name, string dir, string defaultLocale)
    {
        if (!name.StartsWith("__MSG_")) return name;
        string key = name[6..^2];
        foreach (var loc in new[] { "ja", defaultLocale, "en", "en_US" }.Where(l => l.Length > 0))
        {
            var f = System.IO.Path.Combine(dir, "_locales", loc, "messages.json");
            try
            {
                if (!File.Exists(f)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(f), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                foreach (var p in doc.RootElement.EnumerateObject())
                    if (p.Name.Equals(key, StringComparison.OrdinalIgnoreCase) && p.Value.TryGetProperty("message", out var msg)) return msg.GetString() ?? key;
            }
            catch (Exception) { }
        }
        return key;
    }

    private static void ReadFirefox(List<Extension> list, string profiles)
    {
        if (!Directory.Exists(profiles)) return;
        foreach (var profile in SafeDirs(profiles))
        {
            var f = System.IO.Path.Combine(profile, "extensions.json");
            if (!File.Exists(f)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(f));
                foreach (var a in J.Items(doc.RootElement, "addons"))
                {
                    if (J.S(a, "type") != "extension" || J.S(a, "location") is "app-builtin" or "app-system-defaults") continue;
                    string name = a.TryGetProperty("defaultLocale", out var dl) ? J.S(dl, "name") : "";
                    var perms = new List<string>();
                    if (a.TryGetProperty("userPermissions", out var up) && up.ValueKind == JsonValueKind.Object)
                        foreach (var key in new[] { "permissions", "origins" })
                            if (up.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
                                foreach (var p in arr.EnumerateArray()) if (p.ValueKind == JsonValueKind.String) perms.Add(p.GetString()!);
                    double ms = J.N(a, "updateDate") ?? 0;
                    list.Add(new Extension
                    {
                        Browser = "Firefox", Profile = System.IO.Path.GetFileName(profile), Id = J.S(a, "id"), Name = name.Length > 0 ? name : J.S(a, "id"),
                        Version = J.S(a, "version"), Path = J.S(a, "path"), Enabled = J.B(a, "active"),
                        Updated = ms > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((long)ms).LocalDateTime : File.GetLastWriteTime(f),
                        Risky = perms.Where(RiskyPerm.ContainsKey).Select(p => RiskyPerm[p]).Distinct().ToList(),
                    });
                }
            }
            catch (Exception) { }
        }
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.GetDirectories(dir); } catch (Exception) { return Array.Empty<string>(); }
    }

    public static string ManagePage(string browser) => browser switch
    {
        "Chrome" => "chrome://extensions",
        "Edge" => "edge://extensions",
        "Brave" => "brave://extensions",
        _ => "about:addons",
    };
}

// ============================================================ 4. boot breakdown (summary of what Windows recorded)

public static class BootBreakdown
{
    public sealed record Culprit(string Name, string Kind, double AvgMs, int Times);

    public static (List<Hardware.Boot> Boots, List<Culprit> Culprits) Read()
    {
        var (boots, slow) = Hardware.Boots();
        var culprits = slow.Where(s => s.Time > DateTime.Now.AddDays(-60))
            .GroupBy(s => (s.Name.Length > 0 ? s.Name : s.File, s.Kind))
            .Select(g => new Culprit(g.Key.Item1, g.Key.Kind, g.Average(x => x.DegradeMs > 0 ? x.DegradeMs : x.TotalMs), g.Count()))
            .OrderByDescending(c => c.AvgMs * c.Times).Take(15).ToList();
        return (boots, culprits);
    }
}
