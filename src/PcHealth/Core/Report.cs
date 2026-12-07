using System.Diagnostics;
using System.Net;
using System.Text;
using System.Windows;

namespace PcHealth.Core;

/// <summary>
/// One-page diagnostic report (HTML) of everything the app knows: the PC, its health, problems,
/// temperatures, disks, crashes, start-up time, power and cost, data use and outages. Opens in the
/// browser, where "印刷 → PDF に保存" makes a PDF to send to a repair shop or a friend.
/// </summary>
public static class Report
{
    public static string Dir => Path.Combine(App.DataDir, "reports");

    public static async void CreateAndOpen()
    {
        try
        {
            string file = await Create();
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"診断レポートを作れませんでした。\n{ex.Message}", "PC健康モニター", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Writes the report and returns its path.</summary>
    public static async Task<string> Create(WeekSummary? week = null, WeekSummary? prev = null)
    {
        var hub = App.Hub;
        var st = hub.Static;
        var s = hub.Last;
        var v = hub.Verdict;
        // the slow parts (event logs, helper files) off the UI thread
        var (ssd, crashes, boots, outages) = await Task.Run(() =>
        {
            List<Hardware.SsdLife> a = new(); List<Hardware.Crash> b = new(); List<(DateTime Start, double Seconds)> c = new();
            try { a = Hardware.SsdLives(); } catch (Exception) { }
            try { b = Hardware.Crashes(180); } catch (Exception) { }
            try { c = Hardware.BootsFromSystemLog(); } catch (Exception) { }
            return (a, b, c, hub.Outages.Items.ToList());
        });
        var (backup, disks) = await Task.Run(() =>
        {
            Backup.State? bk = null; List<DiskHealth.Disk> dk = new();
            try { bk = Backup.Check(); } catch (Exception) { }
            try { dk = DiskHealth.Read(); } catch (Exception) { }
            try { TempWatch.Run(); } catch (Exception) { }
            return (bk, dk);
        });
        List<Resident.App> resident = new();
        try { resident = Resident.List(); } catch (Exception) { }
        var wu = Updates.Cached();

        var h = new StringBuilder();
        string E(string? x) => WebUtility.HtmlEncode(x ?? "");
        void Section(string title) => h.Append($"<h2>{E(title)}</h2>");
        void Kv(string k, string? val) { if (!string.IsNullOrWhiteSpace(val)) h.Append($"<tr><th>{E(k)}</th><td>{E(val)}</td></tr>"); }
        string LevelClass(Level l) => l switch { Level.Bad => "bad", Level.Warn => "warn", Level.Info => "info", _ => "ok" };

        var now = DateTime.Now;
        string docTitle = week != null ? "週のレポート" : "PC 診断レポート";
        h.Append("<!DOCTYPE html><html lang=\"ja\"><head><meta charset=\"utf-8\"><title>").Append(E(docTitle)).Append(' ')
         .Append(E(now.ToString("yyyy/MM/dd HH:mm"))).Append("</title><style>")
         .Append("body{font-family:'Segoe UI','Yu Gothic UI','Meiryo',sans-serif;max-width:900px;margin:24px auto;padding:0 20px;color:#1a2230;line-height:1.55}")
         .Append("h1{font-size:24px;margin:0 0 4px}h2{font-size:17px;border-bottom:2px solid #22d3ee;padding-bottom:4px;margin-top:28px}")
         .Append("table{border-collapse:collapse;width:100%;font-size:13.5px}th,td{text-align:left;padding:5px 8px;border-bottom:1px solid #e3e8ef;vertical-align:top}th{width:32%;color:#5b6778;font-weight:600}")
         .Append("table.list th{width:auto;background:#f3f5f9}.num{text-align:right;font-variant-numeric:tabular-nums}")
         .Append(".score{display:inline-block;font-size:34px;font-weight:700;margin-right:12px}.ok{color:#059669}.warn{color:#d97706}.bad{color:#dc2626}.info{color:#2563eb}")
         .Append(".issue{padding:6px 10px;border-left:4px solid;margin:6px 0;background:#f8fafc}.issue.ok{border-color:#059669}.issue.warn{border-color:#d97706}.issue.bad{border-color:#dc2626}.issue.info{border-color:#2563eb}")
         .Append(".muted{color:#5b6778;font-size:12.5px}button{font-size:14px;padding:6px 14px;margin:8px 0}@media print{button{display:none}body{margin:0}}")
         .Append("</style></head><body>");
        h.Append("<h1>").Append(E(docTitle)).Append("</h1><div class=\"muted\">").Append(E($"{now:yyyy年M月d日 HH:mm} 作成 ・ PC健康モニター {Updater.Current.ToString(3)}")).Append("</div>");
        h.Append("<button onclick=\"window.print()\">印刷 / PDF に保存</button>");

        // ---- verdict
        Section("総合判定");
        h.Append($"<div><span class=\"score {LevelClass(v.Level)}\">{v.Score}</span><span class=\"{LevelClass(v.Level)}\" style=\"font-size:20px;font-weight:600\">{E(v.Label)}</span></div>");
        var issues = hub.Issues.Concat(hub.Advice).ToList();
        if (issues.Count == 0) h.Append("<p>気になる点は見つかりませんでした。</p>");
        foreach (var i in issues) h.Append($"<div class=\"issue {LevelClass(i.Level)}\"><b>{E(i.Title)}</b><br><span class=\"muted\">{E(i.Detail)}</span></div>");

        // ---- this week against the last
        if (week != null)
        {
            Section($"この1週間 ({week.From:M/d}〜{week.To:M/d}) と先週の比較");
            if (prev == null) h.Append("<p class=\"muted\">はじめての週のレポートです。来週から先週との比較が出ます。</p>");
            h.Append("<table class=\"list\"><tr><th>項目</th><th class=\"num\">この1週間</th><th class=\"num\">先週</th><th>変化</th></tr>");
            void Cmp(string name, double now, double? before, string unit, string fmt, double worse, bool higherIsWorse = true)
            {
                string Fm(double x) => x.ToString(fmt) + unit;
                string change = "";
                string cls = "";
                if (before is double b && b > 0 && now > 0)
                {
                    double d = now - b;
                    change = (d >= 0 ? "+" : "") + d.ToString(fmt) + unit;
                    if (Math.Abs(d) >= worse) cls = (d > 0) == higherIsWorse ? "warn" : "ok";
                    if (cls == "warn") change += " (悪くなっています)"; else if (cls == "ok") change += " (良くなっています)";
                }
                h.Append($"<tr><td>{E(name)}</td><td class=\"num\">{(now > 0 ? E(Fm(now)) : "—")}</td><td class=\"num\">{(before is double bb && bb > 0 ? E(Fm(bb)) : "—")}</td><td class=\"{cls}\">{E(change)}</td></tr>");
            }
            Cmp("記録した時間 (このモニターが動いていた時間)", week.HoursOn, prev?.HoursOn, " 時間", "0.0", 1e9);
            Cmp("CPU の平均使用率", week.AvgCpu, prev?.AvgCpu, "%", "0.0", 1e9);
            Cmp("GPU の温度 (負荷が高いとき平均)", week.AvgGpuTempBusy, prev?.AvgGpuTempBusy, "°C", "0.0", 4);
            Cmp("GPU の最高温度", week.MaxGpuTemp, prev?.MaxGpuTemp, "°C", "0", 5);
            Cmp("マザーボード付近の平均温度", week.AvgAcpi, prev?.AvgAcpi, "°C", "0.0", 3);
            Cmp("SSD の最高温度", week.MaxSsdTemp, prev?.MaxSsdTemp, "°C", "0", 5);
            Cmp("起動時間 (平均)", week.AvgBootSec ?? 0, prev?.AvgBootSec, " 秒", "0.0", 5);
            Cmp("電力量", week.EnergyKwh, prev?.EnergyKwh, " kWh", "0.00", 1e9);
            h.Append($"<tr><td>電気代 (目安)</td><td class=\"num\">{week.EnergyKwh * hub.Settings.PricePerKwh:#,0} 円</td><td class=\"num\">{(prev != null && prev.EnergyKwh > 0 ? $"{prev.EnergyKwh * hub.Settings.PricePerKwh:#,0} 円" : "—")}</td><td></td></tr>");
            h.Append($"<tr><td>ブルースクリーン・突然の電源断</td><td class=\"num {(week.Crashes > 0 ? "bad" : "")}\">{week.Crashes} 回</td><td class=\"num\">{(prev != null ? $"{prev.Crashes} 回" : "—")}</td><td></td></tr>");
            h.Append($"<tr><td>警告の数</td><td class=\"num\">{week.Alerts} 件</td><td class=\"num\">{(prev != null ? $"{prev.Alerts} 件" : "—")}</td><td></td></tr>");
            foreach (var (name, wear) in week.SsdWear)
            {
                double? before = prev != null && prev.SsdWear.TryGetValue(name, out var pwear) ? pwear : null;
                h.Append($"<tr><td>SSD の使用量 {E(name)}</td><td class=\"num\">{wear:0}%</td><td class=\"num\">{(before is double b2 ? $"{b2:0}%" : "—")}</td><td>{(before is double b3 && wear > b3 ? $"+{wear - b3:0}%" : "")}</td></tr>");
            }
            h.Append("</table>");
        }

        // ---- checks: backups, heat, disks in detail
        Section("点検");
        h.Append("<div>");
        foreach (var f in (backup?.Items ?? new()).Concat(TempWatch.Findings))
            h.Append($"<div class=\"issue {LevelClass(f.Level)}\"><b>{E(f.Title)}</b><br><span class=\"muted\">{E(f.Detail).Replace("\n", "<br>")}</span></div>");
        if (TempWatch.Findings.Count == 0 && TempWatch.Compare.Count > 0)
            h.Append("<div class=\"issue ok\"><b>温度はこれまでと同じくらいです</b><br><span class=\"muted\">同じ負荷のときの温度を、この2週間と比べました。</span></div>");
        foreach (var d in disks)
            h.Append($"<div class=\"issue {LevelClass(d.Level)}\"><b>{E(d.Name)}</b><br><span class=\"muted\">{E(string.Join(" ・ ", d.Notes))}</span></div>");
        h.Append("</div>");
        if (wu != null)
        {
            Section($"Windows Update ({wu.Time:M/d H:mm} に確認)");
            if (wu.Pending.Count == 0) h.Append("<p>入れていない更新はありません。</p>");
            else
            {
                h.Append("<table class=\"list\"><tr><th>まだ入れていない更新</th><th>種類</th></tr>");
                foreach (var u in wu.Pending) h.Append($"<tr><td>{E(u.Title)}</td><td>{(u.Driver ? "ドライバー" : "Windows")}</td></tr>");
                h.Append("</table>");
            }
        }
        if (resident.Count > 0)
        {
            Section("常駐ソフト (いつも動いているもの)");
            h.Append("<table class=\"list\"><tr><th>名前</th><th class=\"num\">メモリ</th><th class=\"num\">電力</th><th class=\"num\">月の電気代</th><th>起動時</th></tr>");
            foreach (var r in resident.Take(15))
                h.Append($"<tr><td>{E(r.Name)}</td><td class=\"num\">{E(Fmt.Bytes(r.Memory))}</td><td class=\"num\">{r.Watts:0.0} W</td><td class=\"num\">{r.YenMonth:#,0} 円</td><td>{(r.AtStartup ? "自動で開始" : "")}</td></tr>");
            h.Append("</table>");
        }

        // ---- PC
        Section("この PC");
        h.Append("<table>");
        if (st != null)
        {
            Kv("名前", st.Host);
            Kv("Windows", st.Os);
            Kv("CPU", $"{st.CpuName} ({st.Cores} コア / {st.Threads} スレッド)");
            Kv("メモリ", $"{st.RamGb:0.#} GB" + (st.Modules.Count > 0 ? $" ({st.Modules.Count} 枚)" : ""));
            Kv("GPU", $"{st.GpuName}  ドライバー {st.GpuDriver}" + (st.GpuVram > 0 ? $"  VRAM {st.GpuVram / 1073741824.0:0.#} GB" : ""));
            Kv("マザーボード", st.Board);
            Kv("BIOS", st.BiosVersion + (st.BiosDate is DateTime bd ? $" ({bd:yyyy/MM/dd})" : ""));
            Kv("最後に起動した時刻", st.Boot.ToString("yyyy/MM/dd HH:mm"));
            if (st.OsInstall is DateTime oi) Kv("Windows を入れた日", oi.ToString("yyyy/MM/dd"));
        }
        else Kv("情報", "まだ読み込み中でした");
        h.Append("</table>");

        // ---- now
        if (s != null)
        {
            Section("いまの状態");
            h.Append("<table>");
            Kv("CPU 使用率", $"{s.Cpu:0}%  ({Fmt.Mhz(s.CpuMhz)})");
            Kv("メモリ", $"{s.MemPercent:0}%  ({s.MemUsed / 1073741824.0:0.0} / {s.MemTotal / 1073741824.0:0.0} GB)");
            if (s.Gpu != null) Kv("GPU", $"{s.Gpu.Util ?? 0:0}%" + (s.Gpu.Temp is double gt ? $"  {gt:0}°C" : "") + (s.Gpu.Power is double gp ? $"  {gp:0} W" : ""));
            if (s.Acpi is double a) Kv("マザーボードの温度", $"{a:0}°C");
            foreach (var d in s.Disks) Kv($"ディスク {d.Letters}", $"{d.Model}  使用 {d.Active:0}%" + (d.Temp is double t ? $"  {t:0}°C" : "") + (d.Wear is double w ? $"  消耗 {w:0}%" : ""));
            Kv("動いているプロセス", $"{s.ProcessCount} 個");
            Kv("連続稼働", $"{(int)s.Uptime.TotalDays} 日 {s.Uptime.Hours} 時間");
            h.Append("</table>");
            var top = s.Processes.Where(p => p.Pid > 4).OrderByDescending(p => p.Cpu).Take(8).ToList();
            if (top.Count > 0)
            {
                h.Append("<h3 style=\"font-size:14px\">CPU を多く使っているアプリ</h3><table class=\"list\"><tr><th>アプリ</th><th class=\"num\">CPU</th><th class=\"num\">メモリ</th></tr>");
                foreach (var p in top) h.Append($"<tr><td>{E(p.Description ?? p.Name)}</td><td class=\"num\">{p.Cpu:0.0}%</td><td class=\"num\">{p.WorkingSet / 1048576.0:#,0} MB</td></tr>");
                h.Append("</table>");
            }
        }

        // ---- SSD
        if (ssd.Count > 0)
        {
            Section("ディスクの寿命");
            h.Append("<table class=\"list\"><tr><th>ディスク</th><th class=\"num\">消耗</th><th class=\"num\">使用時間</th><th>判定</th></tr>");
            foreach (var d in ssd) h.Append($"<tr><td>{E(d.Name)}</td><td class=\"num\">{(d.Wear is double w ? $"{w:0}%" : "—")}</td><td class=\"num\">{(d.Hours is double hr ? $"{hr:#,0} 時間" : "—")}</td><td class=\"{LevelClass(d.Level)}\">{E(d.Verdict)}</td></tr>");
            h.Append("</table>");
        }

        // ---- crashes
        Section("ブルースクリーン・突然の電源断 (過去 180 日)");
        if (crashes.Count == 0) h.Append("<p>記録はありません。</p>");
        else
        {
            h.Append("<table class=\"list\"><tr><th>日時</th><th>種類</th><th>内容</th></tr>");
            foreach (var c in crashes.Take(20)) h.Append($"<tr><td>{c.Time:yyyy/MM/dd HH:mm}</td><td>{E(c.Kind)}</td><td>{E(c.Meaning)}{(c.Driver != null ? $"<br><span class=\"muted\">原因の可能性: {E(c.Driver)}</span>" : "")}</td></tr>");
            h.Append("</table>");
        }

        // ---- boot
        if (boots.Count > 0)
        {
            Section("Windows の起動時間 (最近)");
            h.Append("<table class=\"list\"><tr><th>日時</th><th class=\"num\">デスクトップが出るまで</th></tr>");
            foreach (var b in boots.Take(10)) h.Append($"<tr><td>{b.Start:yyyy/MM/dd HH:mm}</td><td class=\"num\">{b.Seconds:0} 秒</td></tr>");
            h.Append("</table>");
        }

        // ---- power and cost
        Section("電力と電気代");
        double price = App.Settings.PricePerKwh;
        var days = Recorder.LoadEnergyDaysCached();
        double monthWh = days.Where(kv => kv.Key.StartsWith(now.ToString("yyyy-MM")) && kv.Key != now.ToString("yyyy-MM-dd")).Sum(kv => kv.Value) + hub.Power.TodayWh;
        h.Append("<table>");
        if (hub.Power.Current is { } pw) Kv("いまの消費電力 (推定)", $"{pw.Wall:0} W");
        Kv("今日", $"{hub.Power.TodayWh / 1000:0.00} kWh ・ {hub.Power.TodayWh / 1000 * price:#,0.0} 円");
        Kv("今月", $"{monthWh / 1000:0.00} kWh ・ {monthWh / 1000 * price:#,0} 円");
        Kv("単価", $"{price:0.##} 円/kWh");
        h.Append("</table>");
        var apps = hub.Recorder.TodayApps.OrderByDescending(x => x.Wh).Take(8).ToList();
        if (apps.Count > 0)
        {
            h.Append("<h3 style=\"font-size:14px\">今日、電気を多く使ったアプリ (推定)</h3><table class=\"list\"><tr><th>アプリ</th><th class=\"num\">電力量</th><th class=\"num\">電気代</th></tr>");
            foreach (var x in apps) h.Append($"<tr><td>{E(x.Name)}</td><td class=\"num\">{x.Wh:0.0} Wh</td><td class=\"num\">{x.Wh / 1000 * price:0.00} 円</td></tr>");
            h.Append("</table>");
        }
        if (hub.Recorder.Growing.Count > 0)
        {
            Section("メモリが増え続けているアプリ");
            h.Append("<table class=\"list\"><tr><th>アプリ</th><th class=\"num\">増え方</th></tr>");
            foreach (var g in hub.Recorder.Growing) h.Append($"<tr><td>{E(g.Name)}</td><td class=\"num\">{g.StartMb:#,0} MB → {g.NowMb:#,0} MB ({g.Minutes:0} 分)</td></tr>");
            h.Append("</table>");
        }

        // ---- network
        if (hub.UsageToday.Count > 0 || hub.UsageMonth.Count > 0)
        {
            Section("通信量");
            h.Append("<table>");
            Kv("今日", Fmt.Bytes(hub.UsageToday.Sum(x => x.Total)));
            Kv("今月", Fmt.Bytes(hub.UsageMonth.Sum(x => x.Total)));
            h.Append("</table><h3 style=\"font-size:14px\">今月たくさん通信したアプリ</h3><table class=\"list\"><tr><th>アプリ</th><th class=\"num\">受信</th><th class=\"num\">送信</th></tr>");
            foreach (var u in hub.UsageMonth.OrderByDescending(x => x.Total).Take(10)) h.Append($"<tr><td>{E(u.Name)}</td><td class=\"num\">{E(Fmt.Bytes(u.Down))}</td><td class=\"num\">{E(Fmt.Bytes(u.Up))}</td></tr>");
            h.Append("</table>");
        }
        Section("ネットが切れた記録 (最近)");
        if (outages.Count == 0) h.Append("<p>記録はありません。</p>");
        else
        {
            h.Append("<table class=\"list\"><tr><th>始まり</th><th>長さ</th><th>どこが</th></tr>");
            foreach (var o in outages.OrderByDescending(o => o.Start).Take(15)) h.Append($"<tr><td>{o.Start:yyyy/MM/dd HH:mm:ss}</td><td>{(o.Length.TotalMinutes >= 1 ? $"{(int)o.Length.TotalMinutes} 分 {o.Length.Seconds} 秒" : $"{o.Length.TotalSeconds:0} 秒")}</td><td>{E(o.Kind)}</td></tr>");
            h.Append("</table>");
        }

        // ---- alerts
        var alerts = hub.Alerts.OrderByDescending(a => a.Time).Take(15).ToList();
        if (alerts.Count > 0)
        {
            Section("最近の警告");
            h.Append("<table class=\"list\"><tr><th>日時</th><th>内容</th></tr>");
            foreach (var a in alerts) h.Append($"<tr><td>{a.Time:MM/dd HH:mm}</td><td class=\"{LevelClass(a.Level)}\">{E(a.Title)}<br><span class=\"muted\">{E(a.Detail)}</span></td></tr>");
            h.Append("</table>");
        }
        h.Append("<p class=\"muted\" style=\"margin-top:30px\">このレポートはこの PC の中だけで作られ、どこにも送信されていません。</p></body></html>");

        Directory.CreateDirectory(Dir);
        string file = Path.Combine(Dir, $"{(week != null ? "週のレポート" : "診断レポート")}-{now:yyyyMMdd-HHmmss}.html");
        await File.WriteAllTextAsync(file, h.ToString(), new UTF8Encoding(true));
        return file;
    }
}
