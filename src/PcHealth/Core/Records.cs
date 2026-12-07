using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;

namespace PcHealth.Core;

/// <summary>A part of the PC with when it was put in and how long the warranty lasts (feature 46).</summary>
public sealed class Part
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime? Installed { get; set; }
    public DateTime? WarrantyUntil { get; set; }
    public string Shop { get; set; } = "";
    public string Price { get; set; } = "";
    public string Note { get; set; } = "";
}

public static class PartsLog
{
    public static readonly string[] Kinds = { "CPU", "GPU", "メモリ", "SSD / HDD", "マザーボード", "電源ユニット", "CPU クーラー", "ケース・ファン", "モニター", "周辺機器", "PC 本体", "その他" };

    /// <summary>Parts this PC already reports, to fill the list quickly.</summary>
    public static List<Part> Suggest(StaticInfo? st)
    {
        var list = new List<Part>();
        if (st == null) return list;
        if (st.CpuName.Length > 0) list.Add(new Part { Kind = "CPU", Name = st.CpuName });
        if (st.GpuName.Length > 0) list.Add(new Part { Kind = "GPU", Name = st.GpuName });
        foreach (var g in st.Modules.GroupBy(m => (m.Maker, m.Part)))
            list.Add(new Part { Kind = "メモリ", Name = $"{g.Key.Maker} {g.Key.Part} ({g.Sum(m => m.Gb):0} GB, {g.Count()} 枚)".Trim() });
        foreach (var d in st.Disks) list.Add(new Part { Kind = "SSD / HDD", Name = $"{d.Model} ({Fmt.Bytes(d.Size, 0)})" });
        if (st.Board.Length > 0) list.Add(new Part { Kind = "マザーボード", Name = st.Board });
        return list;
    }

    /// <summary>Warns 30 days before a warranty ends.</summary>
    public static IEnumerable<Alert> Due(IEnumerable<Part> parts) =>
        parts.Where(p => p.WarrantyUntil is DateTime w && w >= DateTime.Today && w <= DateTime.Today.AddDays(30))
            .Select(p => new Alert { Key = "warranty:" + p.Id, Level = Level.Info, Title = $"「{p.Name}」の保証が {p.WarrantyUntil:yyyy/M/d} に切れます", Detail = "気になる症状があれば、保証のあるうちにお店やメーカーに相談してください。" });
}

// ============================================================ 42. export the records

public static class CsvExport
{
    public static int Write(string file, DateTime from, DateTime to)
    {
        var sb = new StringBuilder();
        sb.AppendLine("日時,CPU %,メモリ %,GPU %,GPU 温度 °C,マザーボード付近 °C,SSD 温度 °C,PC 全体 W,CPU W,GPU W,受信 MB,送信 MB,読み込み MB,書き込み MB,いちばん重いアプリ,そのアプリの CPU %");
        int n = 0;
        for (var d = from.Date; d <= to.Date; d = d.AddDays(1))
            foreach (var r in Recorder.LoadDay(d).Where(r => r.Time >= from && r.Time <= to.Date.AddDays(1)))
            {
                string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
                sb.Append(r.Time.ToString("yyyy-MM-dd HH:mm")).Append(',')
                  .Append(string.Join(",", new[] { r.Cpu, r.Mem, r.Gpu, r.GpuTemp, r.Acpi, r.SsdTemp, r.Wall, r.CpuW, r.GpuW, r.NetDownMb, r.NetUpMb, r.DiskReadMb, r.DiskWriteMb }.Select(F)))
                  .Append(',').Append(Quote(r.TopApp)).Append(',').AppendLine(F(r.TopAppCpu));
                n++;
            }
        // BOM so Excel reads the Japanese headers correctly
        File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
        return n;
    }

    private static string Quote(string s) => s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
}

// ============================================================ 43 / 44. a period summed up, and two periods side by side

public sealed class PeriodSummary
{
    public DateTime From, To;
    public double HoursOn, AvgCpu, AvgMem, AvgGpu, MaxGpuTemp, AvgGpuTempBusy, MaxBoard, MaxSsd, KWh, Yen, DownGb, UpGb;
    public double? AvgBootSec;
    public int Crashes, PowerLosses, Outages, Alerts;
    public List<(string Name, double Wh)> TopApps = new();
    public bool HasData => HoursOn > 0;
}

public static class Periods
{
    public static PeriodSummary Compute(DateTime from, DateTime to)
    {
        var p = new PeriodSummary { From = from, To = to };
        var rows = new List<MinuteRow>();
        for (var d = from.Date; d < to.Date; d = d.AddDays(1)) rows.AddRange(Recorder.LoadDay(d));
        if (rows.Count > 0)
        {
            p.HoursOn = rows.Count / 60.0;
            p.AvgCpu = rows.Average(r => r.Cpu);
            p.AvgMem = rows.Average(r => r.Mem);
            p.AvgGpu = rows.Average(r => r.Gpu);
            p.MaxGpuTemp = rows.Max(r => r.GpuTemp);
            var busy = rows.Where(r => r.Gpu >= 50 && r.GpuTemp > 0).ToList();
            p.AvgGpuTempBusy = busy.Count > 0 ? busy.Average(r => r.GpuTemp) : 0;
            p.MaxBoard = rows.Max(r => r.Acpi);
            p.MaxSsd = rows.Max(r => r.SsdTemp);
            p.DownGb = rows.Sum(r => r.NetDownMb) / 1000;
            p.UpGb = rows.Sum(r => r.NetUpMb) / 1000;
        }
        var energy = Recorder.LoadEnergyDaysCached();
        for (var d = from.Date; d < to.Date; d = d.AddDays(1)) p.KWh += energy.GetValueOrDefault(d.ToString("yyyy-MM-dd")) / 1000;
        if (to.Date > DateTime.Today && from.Date <= DateTime.Today && App.Hub != null) p.KWh += App.Hub.Power.TodayWh / 1000 - energy.GetValueOrDefault(DateTime.Today.ToString("yyyy-MM-dd")) / 1000;
        p.KWh = Math.Max(0, p.KWh);
        p.Yen = p.KWh * (App.Settings?.PricePerKwh ?? 31);
        var apps = new Dictionary<string, double>();
        for (var d = from.Date; d < to.Date; d = d.AddDays(1))
            foreach (var a in Recorder.LoadApps(d)) apps[a.Name] = apps.GetValueOrDefault(a.Name) + a.Wh;
        p.TopApps = apps.OrderByDescending(kv => kv.Value).Take(5).Select(kv => (kv.Key, kv.Value)).ToList();
        try
        {
            var (boots, _) = Hardware.Boots();
            var b = boots.Where(x => x.Time >= from && x.Time < to).ToList();
            if (b.Count > 0) p.AvgBootSec = b.Average(x => x.BootSec);
        }
        catch (Exception) { }
        try { p.Crashes = Hardware.Crashes(400).Count(c => c.Time >= from && c.Time < to); } catch (Exception) { }
        try { p.PowerLosses = PowerLoss.Read(400).Count(c => c.Time >= from && c.Time < to); } catch (Exception) { }
        p.Outages = App.Hub?.Outages.Items.Count(o => o.Start >= from && o.Start < to) ?? 0;
        return p;
    }

    public static (DateTime From, DateTime To) Month(int back)
    {
        var first = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-back);
        return (first, first.AddMonths(1));
    }

    public static (DateTime From, DateTime To) Week(int back)
    {
        int dow = ((int)DateTime.Today.DayOfWeek + 6) % 7;
        var monday = DateTime.Today.AddDays(-dow - 7 * back);
        return (monday, monday.AddDays(7));
    }

    /// <summary>Rows for the side-by-side view: name, A, B, unit, whether higher is worse.</summary>
    public static List<(string Name, double? A, double? B, string Unit, string Format, bool HigherIsWorse)> Rows(PeriodSummary a, PeriodSummary b) => new()
    {
        ("使った時間", a.HoursOn, b.HoursOn, "時間", "0.0", false),
        ("電気の量", a.KWh, b.KWh, "kWh", "0.00", true),
        ("電気代", a.Yen, b.Yen, "円", "0", true),
        ("CPU の平均", a.AvgCpu, b.AvgCpu, "%", "0.0", true),
        ("メモリの平均", a.AvgMem, b.AvgMem, "%", "0.0", true),
        ("GPU の平均", a.AvgGpu, b.AvgGpu, "%", "0.0", false),
        ("GPU の温度 (負荷が高いとき)", a.AvgGpuTempBusy, b.AvgGpuTempBusy, "°C", "0.0", true),
        ("GPU の最高温度", a.MaxGpuTemp, b.MaxGpuTemp, "°C", "0", true),
        ("マザーボード付近の最高温度", a.MaxBoard, b.MaxBoard, "°C", "0", true),
        ("SSD の最高温度", a.MaxSsd, b.MaxSsd, "°C", "0", true),
        ("受信した量", a.DownGb, b.DownGb, "GB", "0.0", false),
        ("送信した量", a.UpGb, b.UpGb, "GB", "0.0", false),
        ("起動にかかった時間 (平均)", a.AvgBootSec, b.AvgBootSec, "秒", "0.0", true),
        ("ブルースクリーン・強制終了", a.Crashes, b.Crashes, "回", "0", true),
        ("電源が急に切れた", a.PowerLosses, b.PowerLosses, "回", "0", true),
        ("回線が切れた", a.Outages, b.Outages, "回", "0", true),
    };

    /// <summary>The monthly report as an HTML page in the reports folder.</summary>
    public static string MonthlyHtml(int back = 1)
    {
        var (from, to) = Month(back);
        var a = Compute(from, to);
        var (pf, pt) = Month(back + 1);
        var b = Compute(pf, pt);
        var sb = new StringBuilder();
        sb.Append(Html.Head($"{from:yyyy年M月} の PC のまとめ"));
        sb.Append($"<h1>{from:yyyy年M月} の PC のまとめ</h1><p class=sub>{Environment.MachineName} ・ 作成 {DateTime.Now:yyyy/M/d H:mm} ・ 前の月 ({pf:yyyy年M月}) と比べています</p>");
        if (!a.HasData) sb.Append("<p>この月の記録はありません。</p>");
        sb.Append("<table><tr><th>項目</th><th>この月</th><th>前の月</th><th>差</th></tr>");
        foreach (var (name, x, y, unit, fmt, worse) in Rows(a, b))
        {
            string diff = "";
            string cls = "";
            if (x is double xv && y is double yv && b.HasData)
            {
                double d = xv - yv;
                diff = (d > 0 ? "+" : "") + d.ToString(fmt) + " " + unit;
                if (Math.Abs(d) > 0.0001) cls = (d > 0) == worse ? "bad" : "good";
            }
            sb.Append($"<tr><td>{name}</td><td>{(x is double v ? v.ToString(fmt) + " " + unit : "—")}</td><td>{(y is double w && b.HasData ? w.ToString(fmt) + " " + unit : "—")}</td><td class={cls}>{diff}</td></tr>");
        }
        sb.Append("</table>");
        if (a.TopApps.Count > 0)
        {
            sb.Append("<h2>電気をいちばん使ったアプリ</h2><table><tr><th>アプリ</th><th>電気の量</th><th>電気代</th></tr>");
            foreach (var (name, wh) in a.TopApps) sb.Append($"<tr><td>{WebUtility.HtmlEncode(name)}</td><td>{wh / 1000:0.00} kWh</td><td>{wh / 1000 * (App.Settings?.PricePerKwh ?? 31):0} 円</td></tr>");
            sb.Append("</table>");
        }
        sb.Append("</body></html>");
        Directory.CreateDirectory(Report.Dir);
        var file = Path.Combine(Report.Dir, $"monthly-{from:yyyy-MM}.html");
        File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
        return file;
    }
}

public static class Html
{
    public static string Head(string title) => $$"""
<!DOCTYPE html><html lang="ja"><head><meta charset="utf-8"><title>{{WebUtility.HtmlEncode(title)}}</title>
<style>
body{font-family:"Yu Gothic UI","Meiryo",sans-serif;margin:32px auto;max-width:900px;color:#1a2230;line-height:1.6}
h1{font-size:24px;margin:0 0 4px}h2{font-size:17px;margin:28px 0 8px;border-bottom:2px solid #e3e8ef;padding-bottom:4px}
.sub{color:#5b6778;margin:0 0 18px}table{border-collapse:collapse;width:100%;margin:6px 0 12px;font-size:14px}
th,td{border-bottom:1px solid #e3e8ef;padding:6px 8px;text-align:left;vertical-align:top}th{background:#f3f5f9;font-weight:600}
.bad{color:#b91c1c;font-weight:600}.good{color:#047857;font-weight:600}.warn{color:#b45309;font-weight:600}.ok{color:#047857}
.note{color:#5b6778;font-size:12.5px}@media print{body{margin:0} }
</style></head><body>
""";
}

// ============================================================ 45. one-page summary for support (with personal details masked)

public static class SupportSummary
{
    public static async Task<string> Create(bool pdf)
    {
        var hub = App.Hub;
        var st = hub.Static;
        var s = hub.Last;
        string user = Environment.UserName;
        string host = Environment.MachineName;
        string Mask(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            text = text.Replace(user, "ユーザー", StringComparison.OrdinalIgnoreCase).Replace(host, "このPC", StringComparison.OrdinalIgnoreCase);
            text = System.Text.RegularExpressions.Regex.Replace(text, @"\b(\d{1,3})\.(\d{1,3})\.\d{1,3}\.\d{1,3}\b", "$1.$2.x.x");
            text = System.Text.RegularExpressions.Regex.Replace(text, @"\b([0-9A-Fa-f]{2})[-:]([0-9A-Fa-f]{2})[-:][0-9A-Fa-f]{2}[-:][0-9A-Fa-f]{2}[-:][0-9A-Fa-f]{2}[-:][0-9A-Fa-f]{2}\b", "$1-$2-xx-xx-xx-xx");
            text = System.Text.RegularExpressions.Regex.Replace(text, @"[\w.+-]+@[\w-]+\.[\w.]+", "(メール)");
            return WebUtility.HtmlEncode(text);
        }
        var sb = new StringBuilder();
        sb.Append(Html.Head("PC の状態のまとめ"));
        sb.Append($"<h1>PC の状態のまとめ</h1><p class=sub>作成 {DateTime.Now:yyyy/M/d H:mm} ・ PC健康モニター ・ PC の名前・ユーザー名・IP アドレスの後半・MAC アドレス・メールアドレスは伏せてあります</p>");
        sb.Append("<h2>構成</h2><table>");
        void Row(string k, string v) => sb.Append($"<tr><th style='width:30%'>{k}</th><td>{Mask(v)}</td></tr>");
        if (st != null)
        {
            Row("Windows", st.Os);
            Row("CPU", $"{st.CpuName} ({st.Cores} コア / {st.Threads} スレッド)");
            Row("メモリ", $"{st.RamGb:0} GB" + (st.Modules.Count > 0 ? $" ({string.Join(", ", st.Modules.Select(m => $"{m.Gb:0}GB {m.Configured}MHz"))})" : ""));
            Row("GPU", $"{st.GpuName} (ドライバー {st.GpuDriver})");
            Row("マザーボード / BIOS", $"{st.Board} / {st.BiosVersion} {st.BiosDate:yyyy/M/d}");
            Row("ディスク", string.Join(" ・ ", st.Disks.Select(d => $"{d.Model} {Fmt.Bytes(d.Size, 0)} {d.Media}")));
            Row("Windows を入れた日", st.OsInstall?.ToString("yyyy/M/d") ?? "—");
        }
        if (s != null)
        {
            Row("起動してから", Fmt.Span(s.Uptime));
            Row("いまの CPU / メモリ / GPU", $"{s.Cpu:0}% / {s.MemPercent:0}% ({Fmt.Bytes(s.MemUsed)} / {Fmt.Bytes(s.MemTotal)}) / {s.Gpu?.Util ?? 0:0}%");
            Row("いまの温度", string.Join(" ・ ", new[] { s.Gpu?.Temp is double g ? $"GPU {g:0}°C" : null, s.Acpi is double a ? $"マザーボード付近 {a:0}°C" : null }.Concat(s.Disks.Where(d => d.Temp != null).Select(d => $"{d.Model} {d.Temp:0}°C")).Where(x => x != null)!));
        }
        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
            Row($"空き容量 {d.Name.TrimEnd('\\')}", $"{Fmt.Bytes(d.AvailableFreeSpace)} / {Fmt.Bytes(d.TotalSize)}");
        sb.Append("</table>");

        sb.Append("<h2>気になる点</h2><table>");
        var issues = hub.Issues.Concat(hub.Advice).Where(i => i.Level >= Level.Warn).ToList();
        if (issues.Count == 0) sb.Append("<tr><td class=ok>いま気になる点はありません</td></tr>");
        foreach (var i in issues) sb.Append($"<tr><td class={(i.Level == Level.Bad ? "bad" : "warn")}>{Mask(i.Title)}</td><td>{Mask(i.Detail)}</td></tr>");
        sb.Append("</table>");

        sb.Append("<h2>最近のトラブル (180日)</h2><table><tr><th>日時</th><th>種類</th><th>内容</th></tr>");
        var troubles = new List<(DateTime, string, string)>();
        try { troubles.AddRange(Hardware.Crashes(180).Select(c => (c.Time, c.Kind, $"{c.Code} {c.Meaning} {c.Driver}"))); } catch (Exception) { }
        try { troubles.AddRange(PowerLoss.Read(180).Select(p => (p.Time, p.Kind, p.Detail))); } catch (Exception) { }
        try { troubles.AddRange(MemoryErrors.Read(180).Where(m => m.Level >= Level.Warn).Select(m => (m.Time, m.Kind, m.Detail))); } catch (Exception) { }
        if (troubles.Count == 0) sb.Append("<tr><td colspan=3 class=ok>記録はありません</td></tr>");
        foreach (var (t, k, d) in troubles.OrderByDescending(x => x.Item1).Take(25)) sb.Append($"<tr><td>{t:yyyy/M/d H:mm}</td><td>{Mask(k)}</td><td>{Mask(d)}</td></tr>");
        sb.Append("</table>");

        sb.Append("<h2>ディスクの健康</h2><table>");
        foreach (var d in hub.DiskDetails) sb.Append($"<tr><td>{Mask(d.Name)}</td><td class={(d.Level >= Level.Warn ? "warn" : "ok")}>{Mask(string.Join(" / ", d.Notes))}</td></tr>");
        if (hub.DiskDetails.Count == 0) sb.Append("<tr><td>まだ読み取っていません</td></tr>");
        sb.Append("</table><p class=note>この資料は PC健康モニターが自動で作りました。</p></body></html>");

        Directory.CreateDirectory(Report.Dir);
        string html = Path.Combine(Report.Dir, $"summary-{DateTime.Now:yyyyMMdd-HHmm}.html");
        await File.WriteAllTextAsync(html, sb.ToString(), Encoding.UTF8);
        if (!pdf) return html;
        var pdfFile = Path.ChangeExtension(html, ".pdf");
        return await ToPdf(html, pdfFile) ? pdfFile : html;
    }

    /// <summary>Prints an HTML file to PDF with Microsoft Edge (headless). False when Edge is not found.</summary>
    public static async Task<bool> ToPdf(string html, string pdf)
    {
        var edge = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
        }.FirstOrDefault(File.Exists);
        if (edge == null) return false;
        try
        {
            var tmpProfile = Path.Combine(Path.GetTempPath(), "pchealth-edge");
            var psi = new ProcessStartInfo(edge, $"--headless --disable-gpu --no-pdf-header-footer --user-data-dir=\"{tmpProfile}\" --print-to-pdf=\"{pdf}\" \"{new Uri(html).AbsoluteUri}\"") { UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi)!;
            await Task.WhenAny(p.WaitForExitAsync(), Task.Delay(30000));
            return File.Exists(pdf);
        }
        catch (Exception) { return false; }
    }
}
