using System.Globalization;
using System.Text.Json;
using Microsoft.Win32;

namespace PcHealth.Core;

/// <summary>One line of a check: how bad, a short title and what to do.</summary>
public sealed record Finding(Level Level, string Title, string Detail);

// =====================================================================================
// Backups: OneDrive folder backup, File History and system restore points
// =====================================================================================

public static class Backup
{
    public sealed class State
    {
        public Level Level = Level.Info;
        public string Summary = "";
        public List<Finding> Items = new();
        public DateTime? LastRestorePoint;
    }

    public static State Check()
    {
        var st = new State();
        CheckOneDrive(st);
        CheckFileHistory(st);
        CheckRestore(st);
        st.Level = st.Items.Count == 0 ? Level.Info : st.Items.Max(i => i.Level);
        st.Summary = st.Level switch
        {
            Level.Bad => "大事なファイルのバックアップが取れていません",
            Level.Warn => "バックアップに気になる点があります",
            Level.Ok => "バックアップは取れています",
            _ => "バックアップの状態",
        };
        return st;
    }

    /// <summary>The OneDrive folders of the accounts that are signed in.</summary>
    private static List<string> OneDriveRoots(out bool anyAccount)
    {
        var roots = new List<string>();
        anyAccount = false;
        try
        {
            using var acc = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts");
            if (acc == null) return roots;
            foreach (var name in acc.GetSubKeyNames())
            {
                using var k = acc.OpenSubKey(name);
                string folder = k?.GetValue("UserFolder") as string ?? "";
                string mail = k?.GetValue("UserEmail") as string ?? "";
                if (folder.Length > 0 || mail.Length > 0) anyAccount = true;
                if (folder.Length > 0) roots.Add(folder.TrimEnd('\\'));
            }
        }
        catch (Exception) { }
        return roots;
    }

    private static void CheckOneDrive(State st)
    {
        var roots = OneDriveRoots(out bool signedIn);
        bool running = System.Diagnostics.Process.GetProcessesByName("OneDrive").Length > 0;
        var folders = new List<(string Name, string Path)>();
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
            foreach (var (val, name) in new[] { ("Desktop", "デスクトップ"), ("Personal", "ドキュメント"), ("My Pictures", "画像") })
            {
                string raw = k?.GetValue(val, "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
                if (raw.Length > 0) folders.Add((name, Environment.ExpandEnvironmentVariables(raw)));
            }
        }
        catch (Exception) { }

        bool InOneDriveName(string p) => p.Split('\\').Any(seg => seg.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase));
        bool InRoot(string p) => roots.Any(r => p.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase) || p.Equals(r, StringComparison.OrdinalIgnoreCase));

        var synced = folders.Where(f => InRoot(f.Path)).ToList();
        var lookAlike = folders.Where(f => !InRoot(f.Path) && InOneDriveName(f.Path)).ToList();
        // Not being signed in to OneDrive is a choice, not a fault: no warning for it. Folders under a
        // "OneDrive" path are then simply folders on this PC (the note at the end).
        if (signedIn && lookAlike.Count > 0)
        {
            st.Items.Add(new Finding(Level.Warn, $"{string.Join("・", lookAlike.Select(f => f.Name))} は同期されていない OneDrive フォルダーにあります",
                $"{string.Join("、", lookAlike.Select(f => f.Path))}\nいまサインインしている OneDrive の場所 ({string.Join("、", roots)}) とは別の場所です。"));
        }
        if (synced.Count > 0)
        {
            if (!running)
                st.Items.Add(new Finding(Level.Warn, "OneDrive が動いていません", $"{string.Join("・", synced.Select(f => f.Name))} は OneDrive に保存する設定ですが、OneDrive のアプリが止まっているので新しい変更は保存されません。スタートメニューから OneDrive を起動してください。"));
            else
                st.Items.Add(new Finding(Level.Ok, $"{string.Join("・", synced.Select(f => f.Name))} は OneDrive に保存されています", "OneDrive のアプリも動いています。"));
        }
        var local = folders.Where(f => !InOneDriveName(f.Path) || !signedIn && !InRoot(f.Path)).ToList();
        if (local.Count > 0 && synced.Count == 0)
            st.Items.Add(new Finding(Level.Info, $"{string.Join("・", local.Select(f => f.Name))} はこの PC の中だけにあります", "「設定 → アカウント → Windows バックアップ」か外付けドライブへのバックアップをおすすめします。"));
    }

    private static void CheckFileHistory(State st)
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\FileHistory\Configuration");
            if (!Directory.Exists(dir) || Directory.GetFiles(dir).Length == 0) return;
            var last = Directory.GetFiles(dir).Select(File.GetLastWriteTime).Max();
            double days = (DateTime.Now - last).TotalDays;
            st.Items.Add(days > 14
                ? new Finding(Level.Warn, $"ファイル履歴の最後のバックアップは {days:0} 日前です", $"{last:yyyy/M/d H:mm}。バックアップ先のドライブがつながっているか確認してください。")
                : new Finding(Level.Ok, "ファイル履歴でバックアップしています", $"最後は {last:M/d H:mm}"));
        }
        catch (Exception) { }
    }

    private static void CheckRestore(State st)
    {
        if (Helper.InstalledVersion < 3 || !File.Exists(Helper.RestoreFile))
        {
            st.Items.Add(new Finding(Level.Info, "システムの復元ポイントはまだ確認していません", "管理者ヘルパーを最新版 (v3) にすると、最後に作られた日が分かります (ハードウェアの画面で更新できます)。"));
            return;
        }
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Helper.RestoreFile));
            var root = doc.RootElement;
            var points = root.TryGetProperty("points", out var p) && p.ValueKind == JsonValueKind.Array
                ? p.EnumerateArray().Select(x => DateTime.TryParse(x.GetProperty("time").GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t.ToLocalTime() : (DateTime?)null).Where(t => t != null).Select(t => t!.Value).ToList()
                : new List<DateTime>();
            bool enabled = root.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.True;
            if (points.Count == 0)
            {
                st.Items.Add(new Finding(Level.Warn, enabled ? "システムの復元ポイントがありません" : "システムの復元がオフです",
                    "ドライバーや更新で調子が悪くなったとき、前の状態に戻せません。「復元ポイントの作成」を開いて C: の保護をオンにしてください。"));
                return;
            }
            var last = points.Max();
            st.LastRestorePoint = last;
            double days = (DateTime.Now - last).TotalDays;
            st.Items.Add(days > 30
                ? new Finding(Level.Warn, $"システムの復元ポイントが {days:0} 日前のものしかありません", $"最後は {last:yyyy/M/d}。「復元ポイントの作成」から今の状態を残しておくと安心です。")
                : new Finding(Level.Ok, "システムの復元ポイントがあります", $"最後は {last:yyyy/M/d H:mm} (全部で {points.Count} 個)"));
        }
        catch (Exception) { }
    }
}

// =====================================================================================
// Disks in detail: error counters from the helper and how fast they grow
// =====================================================================================

public static class DiskHealth
{
    public sealed class Disk
    {
        public string Name = "", Serial = "", Media = "", Bus = "", Firmware = "", Health = "", OpStatus = "";
        public double? Temp, MaxTemp, Wear, Hours, ReadUncorrected, ReadTotal, ReadCorrected, WriteTotal, WriteUncorrected, ReadLatencyMax, WriteLatencyMax, StartStop;
        public double? ReadGrowth, WriteGrowth;
        public int GrowthDays;
        public Level Level = Level.Ok;
        public List<string> Notes = new();
    }

    public sealed record Point(string Date, double R, double RU, double W, double WU);
    private static string HistFile => Path.Combine(App.DataDir, "disk-errors.json");
    public static bool PredictFailure { get; private set; }

    public static List<Disk> Read()
    {
        var list = new List<Disk>();
        try
        {
            var file = Helper.SsdFile;
            if (!File.Exists(file)) return list;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var root = doc.RootElement;
            PredictFailure = root.TryGetProperty("predict", out var pr) && pr.ValueKind == JsonValueKind.Array && pr.EnumerateArray().Any(x => x.TryGetProperty("fail", out var f) && f.ValueKind == JsonValueKind.True);
            var hist = Load();
            bool changed = false;
            string today = DateTime.Today.ToString("yyyy-MM-dd");
            foreach (var d in root.GetProperty("disks").EnumerateArray())
            {
                var x = new Disk
                {
                    Name = S(d, "name"), Serial = S(d, "serial"), Media = S(d, "media"), Bus = S(d, "bus"), Firmware = S(d, "firmware"), Health = S(d, "health"), OpStatus = S(d, "opStatus"),
                    Temp = N(d, "temp"), MaxTemp = N(d, "maxTemp"), Wear = N(d, "wear"), Hours = N(d, "hours"), ReadUncorrected = N(d, "readErrors"),
                    ReadTotal = N(d, "readErrorsTotal"), ReadCorrected = N(d, "readErrorsCorrected"), WriteTotal = N(d, "writeErrorsTotal"), WriteUncorrected = N(d, "writeErrorsUncorrected"),
                    ReadLatencyMax = N(d, "readLatencyMax"), WriteLatencyMax = N(d, "writeLatencyMax"), StartStop = N(d, "startStop"),
                };
                string key = x.Serial.Length > 0 ? x.Serial : x.Name;
                if (x.ReadTotal != null || x.ReadUncorrected != null || x.WriteTotal != null)
                {
                    if (!hist.TryGetValue(key, out var h)) hist[key] = h = new();
                    var pt = new Point(today, x.ReadTotal ?? 0, x.ReadUncorrected ?? 0, x.WriteTotal ?? 0, x.WriteUncorrected ?? 0);
                    if (h.Count == 0 || h[^1].Date != today) { h.Add(pt); changed = true; }
                    else if (h[^1] != pt) { h[^1] = pt; changed = true; }
                    if (h.Count > 400) h.RemoveRange(0, h.Count - 400);
                    // growth over about the last 30 days
                    var since = DateTime.Today.AddDays(-30).ToString("yyyy-MM-dd");
                    var first = h.FirstOrDefault(p => string.CompareOrdinal(p.Date, since) >= 0) ?? h[0];
                    if (first != h[^1] && DateTime.TryParse(first.Date, out var fd))
                    {
                        x.GrowthDays = (int)(DateTime.Today - fd).TotalDays;
                        x.ReadGrowth = (h[^1].R + h[^1].RU) - (first.R + first.RU);
                        x.WriteGrowth = (h[^1].W + h[^1].WU) - (first.W + first.WU);
                    }
                }
                Judge(x);
                list.Add(x);
            }
            if (changed) Save(hist);
        }
        catch (Exception) { }
        return list;
    }

    private static void Judge(Disk x)
    {
        void Note(Level l, string s) { x.Notes.Add(s); if (l > x.Level) x.Level = l; }
        if (x.Health.Length > 0 && x.Health != "Healthy") Note(Level.Bad, $"Windows の判定が「{x.Health}」です。すぐに大事なデータを別の場所にコピーしてください");
        if (x.OpStatus.Length > 0 && x.OpStatus != "OK") Note(Level.Warn, $"動作状態: {x.OpStatus}");
        if (x.ReadUncorrected is > 0) Note(Level.Warn, $"直せなかった読み取りエラー {x.ReadUncorrected:0} 回 (不良セクターの可能性)");
        if (x.WriteUncorrected is > 0) Note(Level.Warn, $"直せなかった書き込みエラー {x.WriteUncorrected:0} 回");
        if (x.ReadGrowth is > 0 || x.WriteGrowth is > 0)
            Note(Level.Warn, $"この {x.GrowthDays} 日でエラーが増えています (読み取り +{x.ReadGrowth ?? 0:0} / 書き込み +{x.WriteGrowth ?? 0:0})。バックアップを急いでください");
        if (x.Wear is >= 90) Note(Level.Bad, $"寿命の {x.Wear:0}% を使いました");
        else if (x.Wear is >= 70) Note(Level.Warn, $"寿命の {x.Wear:0}% を使いました");
        if (x.Media == "HDD" && x.ReadLatencyMax is > 2000) Note(Level.Warn, $"読み込みに最大 {x.ReadLatencyMax / 1000:0.0} 秒かかったことがあります (傷み始めのサイン)");
        if (x.Temp is double t && x.MaxTemp is double mt && mt > 0 && t >= mt - 5) Note(Level.Warn, $"温度 {t:0}°C が上限 {mt:0}°C に近づいています");
        if (x.Notes.Count == 0) x.Notes.Add(x.ReadTotal == null && x.ReadUncorrected == null ? "エラーの記録は出していません" : "エラーは見つかっていません");
    }

    private static Dictionary<string, List<Point>> Load()
    {
        try { if (File.Exists(HistFile)) return JsonSerializer.Deserialize<Dictionary<string, List<Point>>>(File.ReadAllText(HistFile)) ?? new(); }
        catch (Exception) { }
        return new();
    }

    private static void Save(Dictionary<string, List<Point>> h)
    {
        try { File.WriteAllText(HistFile, JsonSerializer.Serialize(h)); } catch (Exception) { }
    }

    private static string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static double? N(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
}

// =====================================================================================
// Early signs of heat trouble: hotter than before at the same load, a fan not turning
// =====================================================================================

public static class TempWatch
{
    public sealed record Row(string Part, string Load, double Before, double Now, int Minutes);

    public static List<Row> Compare { get; private set; } = new();
    public static List<Finding> Findings { get; private set; } = new();
    public static DateTime? Checked { get; private set; }

    private static readonly string[] Bands = { "軽い (0〜25%)", "ふつう (25〜50%)", "重い (50〜75%)", "全開 (75%〜)" };
    private static int Band(double load) => Math.Clamp((int)(load / 25), 0, 3);

    /// <summary>Compares the last 2 hours with the 14 days before today, at the same load.</summary>
    public static void Run()
    {
        var before = new List<MinuteRow>();
        foreach (var d in Recorder.Days().Where(d => d < DateTime.Today && d >= DateTime.Today.AddDays(-14))) before.AddRange(Recorder.LoadDay(d));
        var recent = Recorder.LoadDay(DateTime.Today).Where(r => r.Time >= DateTime.Now.AddHours(-2)).ToList();
        var rows = new List<Row>();
        var finds = new List<Finding>();
        void Part(string name, Func<MinuteRow, double> load, Func<MinuteRow, double> temp, double warnDelta)
        {
            for (int b = 0; b < 4; b++)
            {
                var a = before.Where(r => temp(r) > 0 && Band(load(r)) == b).Select(temp).ToList();
                var n = recent.Where(r => temp(r) > 0 && Band(load(r)) == b).Select(temp).ToList();
                if (a.Count < 60 || n.Count < 10) continue;
                double ma = Median(a), mn = Median(n);
                rows.Add(new Row(name, Bands[b], ma, mn, n.Count));
                if (mn - ma >= warnDelta)
                    finds.Add(new Finding(mn - ma >= warnDelta * 1.6 ? Level.Bad : Level.Warn, $"{name}が前より {mn - ma:0}°C 熱くなっています",
                        $"負荷が{Bands[b]}のとき、これまでは {ma:0}°C くらいでしたが、最近は {mn:0}°C です。ほこりの詰まり、ファンの不調、部屋の温度を確かめてください。"));
            }
        }
        Part("GPU ", r => r.Gpu, r => r.GpuTemp, 8);
        Part("マザーボード付近 ", r => r.Cpu, r => r.Acpi, 6);
        Part("SSD ", r => r.Cpu, r => r.SsdTemp, 8);
        Compare = rows;
        Findings = finds;
        Checked = DateTime.Now;
    }

    private static double Median(List<double> v)
    {
        v.Sort();
        return v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
    }

    // ---- live fan check (called every sample)
    private static int _stillHot;

    /// <summary>A GPU that is hot and busy while its fan reports 0% for a minute: the fan may be stuck.</summary>
    public static Alert? OnSample(Snapshot s)
    {
        var g = s.Gpu;
        if (g?.Temp is double t && g.Fan is double f && g.Util is double u && t >= 75 && u >= 40 && f <= 0) _stillHot++;
        else _stillHot = 0;
        if (_stillHot != 60) return null;
        return new Alert { Key = "fanstop", Level = Level.Bad, Title = "GPU のファンが回っていないようです", Detail = $"GPU は {g!.Temp:0}°C で動いているのに、ファンの回転が 0% のままです。ケースを開けてファンが回るか確かめてください。" };
    }
}

// =====================================================================================
// Weekly summary and report
// =====================================================================================

public sealed class WeekSummary
{
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    public double HoursOn { get; set; }
    public double AvgCpu { get; set; }
    public double AvgGpuTempBusy { get; set; }
    public double MaxGpuTemp { get; set; }
    public double AvgAcpi { get; set; }
    public double MaxSsdTemp { get; set; }
    public double EnergyKwh { get; set; }
    public double? AvgBootSec { get; set; }
    public int Crashes { get; set; }
    public Dictionary<string, double> SsdWear { get; set; } = new();
    public int Alerts { get; set; }
}

public static class Weekly
{
    public static string Dir => Path.Combine(Report.Dir, "weekly");

    public static WeekSummary Compute(DateTime to)
    {
        var from = to.Date.AddDays(-7);
        var rows = new List<MinuteRow>();
        for (var d = from; d < to.Date.AddDays(1); d = d.AddDays(1)) rows.AddRange(Recorder.LoadDay(d).Where(r => r.Time >= from && r.Time < to));
        var w = new WeekSummary { From = from, To = to, HoursOn = rows.Count / 60.0 };
        if (rows.Count > 0)
        {
            w.AvgCpu = rows.Average(r => r.Cpu);
            var busy = rows.Where(r => r.Gpu >= 50 && r.GpuTemp > 0).ToList();
            w.AvgGpuTempBusy = busy.Count > 0 ? busy.Average(r => r.GpuTemp) : 0;
            w.MaxGpuTemp = rows.Max(r => r.GpuTemp);
            var ac = rows.Where(r => r.Acpi > 0).ToList();
            w.AvgAcpi = ac.Count > 0 ? ac.Average(r => r.Acpi) : 0;
            w.MaxSsdTemp = rows.Max(r => r.SsdTemp);
        }
        try
        {
            var e = Recorder.LoadEnergyDays();
            for (var d = from; d <= to.Date; d = d.AddDays(1))
            {
                double wh = e.GetValueOrDefault(d.ToString("yyyy-MM-dd"));
                if (d == DateTime.Today) wh = Math.Max(wh, App.Hub.Power.TodayWh);
                w.EnergyKwh += wh / 1000;
            }
        }
        catch (Exception) { }
        try
        {
            var (boots, _) = Hardware.Boots();
            var b = boots.Where(x => x.Time >= from && x.Time < to).ToList();
            if (b.Count > 0) w.AvgBootSec = b.Average(x => x.BootSec);
            else
            {
                var basic = Hardware.BootsFromSystemLog().Where(x => x.Start >= from && x.Start < to).ToList();
                if (basic.Count > 0) w.AvgBootSec = basic.Average(x => x.Seconds);
            }
        }
        catch (Exception) { }
        try { w.Crashes = Hardware.Crashes(8).Count(c => c.Time >= from && c.Time < to); } catch (Exception) { }
        try { foreach (var s in Hardware.SsdLives()) if (s.Wear is double we) w.SsdWear[s.Name] = we; } catch (Exception) { }
        try { w.Alerts = App.Hub.Alerts.Count(a => a.Time >= from && a.Time < to && a.Level >= Level.Warn); } catch (Exception) { }
        return w;
    }

    public static WeekSummary? Previous(DateTime before)
    {
        try
        {
            if (!Directory.Exists(Dir)) return null;
            var f = Directory.GetFiles(Dir, "week-*.json").OrderByDescending(x => x)
                .Select(x => JsonSerializer.Deserialize<WeekSummary>(File.ReadAllText(x)))
                .FirstOrDefault(x => x != null && x.To <= before.AddHours(-24));
            return f;
        }
        catch (Exception) { return null; }
    }

    public static string? LatestReport()
    {
        try
        {
            return Directory.Exists(Report.Dir)
                ? Directory.GetFiles(Report.Dir, "週のレポート-*.html").OrderByDescending(x => x).FirstOrDefault()
                : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Makes this week's summary and report now. Returns the report file.</summary>
    public static async Task<string> Make()
    {
        var now = DateTime.Now;
        var prev = await Task.Run(() => Previous(now));
        var cur = await Task.Run(() => Compute(now));
        Directory.CreateDirectory(Dir);
        await File.WriteAllTextAsync(Path.Combine(Dir, $"week-{now:yyyyMMdd-HHmm}.json"), JsonSerializer.Serialize(cur));
        string file = await Report.Create(cur, prev);
        App.Settings.LastWeeklyReport = now;
        App.Settings.Save();
        return file;
    }

    /// <summary>Called once an hour: makes the report when a week has passed (or the first time, once there are 3 days of records).</summary>
    public static async Task<string?> MaybeRun()
    {
        var s = App.Settings;
        if (!s.WeeklyReport) return null;
        if (s.LastWeeklyReport is DateTime last ? DateTime.Now - last < TimeSpan.FromDays(7) : Recorder.Days().Count < 3) return null;
        return await Make();
    }
}

// =====================================================================================
// Windows Update and drivers
// =====================================================================================

public static class Updates
{
    public sealed class Pending { public string Title { get; set; } = ""; public bool Driver { get; set; } public string Kb { get; set; } = ""; public double Size { get; set; } public string Severity { get; set; } = ""; public bool Downloaded { get; set; } public bool Reboot { get; set; } }
    public sealed class Done { public string Title { get; set; } = ""; public DateTime Date { get; set; } public int Result { get; set; } }
    public sealed class Result
    {
        public DateTime Time { get; set; }
        public bool Ok { get; set; }
        public string? Error { get; set; }
        public List<Pending> Pending { get; set; } = new();
        public List<Done> History { get; set; } = new();
    }
    public sealed record Device(string Name, string Class, int Code);
    public sealed record Driver(string Device, string Class, string Version, DateTime? Date, string Maker);

    private static string CacheFile => Path.Combine(App.DataDir, "windows-update.json");

    public static Result? Cached()
    {
        try { return File.Exists(CacheFile) ? JsonSerializer.Deserialize<Result>(File.ReadAllText(CacheFile)) : null; }
        catch (Exception) { return null; }
    }

    private const string SearchScript = """
$out = [ordered]@{ ok = $true; error = $null; pending = @(); history = @() }
try {
  $session = New-Object -ComObject Microsoft.Update.Session
  $searcher = $session.CreateUpdateSearcher()
  try {
    $r = $searcher.Search("IsInstalled=0 and IsHidden=0")
    foreach ($u in $r.Updates) {
      $out.pending += [ordered]@{ title = [string]$u.Title; driver = ($u.Type -eq 2); kb = (@($u.KBArticleIDs) -join ','); size = [double]$u.MaxDownloadSize; severity = [string]$u.MsrcSeverity; downloaded = [bool]$u.IsDownloaded; reboot = [bool]$u.RebootRequired }
    }
  } catch { $out.ok = $false; $out.error = $_.Exception.Message }
  try {
    $n = $searcher.GetTotalHistoryCount()
    if ($n -gt 0) { foreach ($h in $searcher.QueryHistory(0, [Math]::Min(40, $n))) { if ($h.Title) { $out.history += [ordered]@{ title = [string]$h.Title; date = $h.Date.ToUniversalTime().ToString('o'); result = [int]$h.ResultCode } } } }
  } catch { }
} catch { $out.ok = $false; $out.error = $_.Exception.Message }
$out | ConvertTo-Json -Depth 4 -Compress
""";

    /// <summary>Asks Windows Update what is waiting (it contacts Microsoft; takes up to a few minutes).</summary>
    public static async Task<Result> Search()
    {
        string json = await Ps.Run(SearchScript, 300000);
        var res = new Result { Time = DateTime.Now };
        try
        {
            using var doc = JsonDocument.Parse(json.Trim().Length > 0 ? json : "{}");
            var r = doc.RootElement;
            res.Ok = r.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;
            res.Error = r.TryGetProperty("error", out var er) && er.ValueKind == JsonValueKind.String ? er.GetString() : (json.Length == 0 ? "時間内に終わりませんでした" : null);
            foreach (var p in Arr(r, "pending"))
                res.Pending.Add(new Pending
                {
                    Title = p.GetProperty("title").GetString() ?? "", Driver = p.GetProperty("driver").ValueKind == JsonValueKind.True, Kb = p.GetProperty("kb").GetString() ?? "",
                    Size = p.GetProperty("size").GetDouble(), Severity = p.GetProperty("severity").GetString() ?? "", Downloaded = p.GetProperty("downloaded").ValueKind == JsonValueKind.True, Reboot = p.GetProperty("reboot").ValueKind == JsonValueKind.True,
                });
            foreach (var h in Arr(r, "history"))
                res.History.Add(new Done
                {
                    Title = h.GetProperty("title").GetString() ?? "", Result = h.GetProperty("result").GetInt32(),
                    Date = DateTime.TryParse(h.GetProperty("date").GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d.ToLocalTime() : DateTime.MinValue,
                });
        }
        catch (Exception ex) { res.Ok = false; res.Error ??= ex.Message; }
        try { File.WriteAllText(CacheFile, JsonSerializer.Serialize(res)); } catch (Exception) { }
        return res;
    }

    private static IEnumerable<JsonElement> Arr(JsonElement r, string n)
    {
        if (!r.TryGetProperty(n, out var a)) yield break;
        if (a.ValueKind == JsonValueKind.Array) foreach (var x in a.EnumerateArray()) yield return x;
        else if (a.ValueKind == JsonValueKind.Object) yield return a;
    }

    private const string DeviceScript = """
$bad = @(Get-CimInstance Win32_PnPEntity -Filter 'ConfigManagerErrorCode <> 0' -ErrorAction SilentlyContinue | ForEach-Object { [ordered]@{ name = [string]$_.Name; cls = [string]$_.PNPClass; code = [int]$_.ConfigManagerErrorCode } })
$drv = @(Get-CimInstance Win32_PnPSignedDriver -ErrorAction SilentlyContinue | Where-Object { $_.DeviceClass -in @('DISPLAY','NET','MEDIA','SYSTEM','HDC','SCSIADAPTER','BLUETOOTH','USB') -and $_.DriverProviderName -and $_.DriverProviderName -ne 'Microsoft' -and $_.DeviceName } | ForEach-Object { [ordered]@{ name = [string]$_.DeviceName; cls = [string]$_.DeviceClass; ver = [string]$_.DriverVersion; date = $(if ($_.DriverDate) { $_.DriverDate.ToString('yyyy-MM-dd') } else { '' }); maker = [string]$_.DriverProviderName } })
[ordered]@{ bad = $bad; drivers = $drv } | ConvertTo-Json -Depth 4 -Compress
""";

    /// <summary>Devices with a problem and the age of the main drivers (local, no internet).</summary>
    public static async Task<(List<Device> Bad, List<Driver> Drivers)> Devices()
    {
        var bad = new List<Device>();
        var drivers = new List<Driver>();
        try
        {
            string json = await Ps.Run(DeviceScript, 90000);
            using var doc = JsonDocument.Parse(json.Trim().Length > 0 ? json : "{}");
            foreach (var b in Arr(doc.RootElement, "bad")) bad.Add(new Device(b.GetProperty("name").GetString() ?? "", b.GetProperty("cls").GetString() ?? "", b.GetProperty("code").GetInt32()));
            foreach (var d in Arr(doc.RootElement, "drivers"))
                drivers.Add(new Driver(d.GetProperty("name").GetString() ?? "", d.GetProperty("cls").GetString() ?? "", d.GetProperty("ver").GetString() ?? "",
                    DateTime.TryParse(d.GetProperty("date").GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) ? dt : null, d.GetProperty("maker").GetString() ?? ""));
        }
        catch (Exception) { }
        // Intel's chipset files carry a placeholder date (1968): treat dates before 2000 as unknown,
        // and show one line per driver package instead of one per device it covers
        // Windows' own inbox drivers all carry 2006/6/21: that is not their age either
        drivers = drivers.Select(d => d.Date is DateTime x && (x.Year < 2000 || x.Date == new DateTime(2006, 6, 21)) ? d with { Date = null } : d).ToList();
        var grouped = drivers.GroupBy(d => (d.Class, d.Maker, d.Version))
            .Select(g => g.Count() > 1 ? g.First() with { Device = $"{g.First().Device} ほか {g.Count() - 1} 個" } : g.First())
            .OrderBy(d => d.Date ?? DateTime.MaxValue).ToList();
        return (bad, grouped);
    }

    public static string CodeMeaning(int code) => code switch
    {
        1 => "正しく設定されていません",
        3 => "ドライバーが壊れているかメモリ不足です",
        10 => "開始できません",
        12 => "使える資源が足りません",
        18 => "ドライバーの入れ直しが必要です",
        22 => "無効になっています",
        24 => "見つからないか、正しく動いていません",
        28 => "ドライバーが入っていません",
        31 => "正しく動いていません",
        43 => "問題があり Windows が止めました",
        45 => "いまはつながっていません",
        _ => $"問題があります (コード {code})",
    };

    public static string ClassName(string c) => c.ToUpperInvariant() switch
    {
        "DISPLAY" => "画面 (GPU)", "NET" => "ネットワーク", "MEDIA" => "音声", "SYSTEM" => "システム・チップセット", "HDC" => "ディスク制御",
        "SCSIADAPTER" => "ストレージ制御", "BLUETOOTH" => "Bluetooth", "USB" => "USB", _ => c,
    };
}

// =====================================================================================
// Resident software: what keeps running in the background, its memory and power cost
// =====================================================================================

public static class Resident
{
    public sealed record App(string Name, int Count, ulong Memory, double Cpu, double Watts, double YenMonth, bool AtStartup, bool HasWindow, string? Company, string? Path);

    private static HashSet<string>? _startup;
    private static DateTime _startupTime;

    public static List<App> List()
    {
        var hub = PcHealth.App.Hub;
        var s = hub.Last;
        if (s == null) return new();
        if (_startup == null || DateTime.Now - _startupTime > TimeSpan.FromMinutes(10))
        {
            try
            {
                _startup = Startup.Read().Where(i => i.Enabled)
                    .Select(i => i.Path ?? Startup.ExeOf(i.Command))
                    .Where(p => !string.IsNullOrEmpty(p)).Select(p => System.IO.Path.GetFileName(p!).ToLowerInvariant()).ToHashSet();
            }
            catch (Exception) { _startup = new(); }
            _startupTime = DateTime.Now;
        }
        var watts = hub.Recorder.AppWatts.ToDictionary(a => a.Name, a => a.W);
        var today = hub.Recorder.TodayApps.ToDictionary(a => a.Name);
        double hours = Hardware.RecordedHoursPerDay();
        double price = PcHealth.App.Settings.PricePerKwh;
        if (DateTime.Now - _watchedTime > TimeSpan.FromMinutes(10))
        {
            // hours this monitor has recorded today (the energy per app is summed over the same time)
            _watchedHours = Math.Max(0.25, Recorder.LoadDay(DateTime.Today).Count / 60.0);
            _watchedTime = DateTime.Now;
        }
        double hoursToday = _watchedHours;
        var list = new List<App>();
        foreach (var g in s.Processes.Where(p => p.Kind != ProcKind.Windows && p.Pid > 4).GroupBy(Recorder.AppName))
        {
            var procs = g.ToList();
            bool window = procs.Any(p => !string.IsNullOrEmpty(p.WindowTitle));
            bool startup = procs.Any(p => p.Path != null && _startup!.Contains(System.IO.Path.GetFileName(p.Path).ToLowerInvariant()));
            if (window && !startup) continue; // an app the user opened is not "resident"
            ulong mem = (ulong)procs.Sum(p => (double)p.PrivateWs);
            double cpu = procs.Sum(p => p.Cpu);
            // average power: today's energy over the hours this monitor has been watching, else the current share
            double w = today.TryGetValue(g.Key, out var day) ? Math.Max(day.Wh / hoursToday, 0) : watts.GetValueOrDefault(g.Key);
            double yen = w * hours * 30 / 1000 * price;
            var first = procs.First();
            list.Add(new App(g.Key, procs.Count, mem, cpu, w, yen, startup, window, first.Company, first.Path));
        }
        return list.OrderByDescending(a => a.Watts * 200 + a.Memory / 1e6).ToList();
    }

    private static double _watchedHours = 1;
    private static DateTime _watchedTime;
}
