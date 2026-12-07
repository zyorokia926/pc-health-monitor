using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>The long-term record: any day (or last night) minute by minute, what was heavy, and apps whose memory keeps growing.</summary>
public sealed class HistoryPage : UserControl, IPage
{
    public string Title => "記録";
    public string Subtitle => "温度・消費電力・負荷を1分ごとに記録しています (何日でもさかのぼれます)";

    private readonly ComboBox _day = new() { Width = 220 };
    private readonly TextBlock _rangeText = B.T("", "Label", 12);
    private readonly LineChart _load = Chart(Ui.CyanC, Ui.LimeC, 100);
    private readonly LineChart _temp = Chart(Ui.OrangeC, Ui.SkyC, 0, 60);
    private readonly LineChart _power = Chart(Ui.YellowC, Ui.LimeC, 0, 100);
    private readonly LineChart _net = Chart(Ui.SkyC, Ui.PinkC, 0, 10);
    private readonly TextBlock _loadTop = B.T("", "Label", 11.5), _tempTop = B.T("", "Label", 11.5), _powerTop = B.T("", "Label", 11.5), _netTop = B.T("", "Label", 11.5);
    private readonly Grid _axisLoad = new(), _axisTemp = new(), _axisPower = new(), _axisNet = new();
    private readonly StackPanel _heavy = new(), _apps = new(), _growing = new();
    private readonly TextBlock _summary = B.T("", "Body", 13, wrap: true);
    private DateTime _start, _end;

    private static LineChart Chart(Color a, Color b, double max, double floor = 100) =>
        new() { Height = 120, Color = a, Color2 = b, Max = max, AutoFloor = floor, Smooth = false, Thickness = 1.2, FillOpacity = 0.3, ShowStats = true };

    /// <summary>Average / highest / lowest of both lines over the shown period (minutes with no record are left out).</summary>
    private static StatStrip Strip(LineChart c, Func<double, string> f, (string, Color) a, (string, Color) b)
    {
        c.StatFormat = f;
        var s = new StatStrip(f, a, b).Track(c);
        s.SetSpan("この期間");
        return s;
    }

    public HistoryPage()
    {
        _day.SelectionChanged += (_, _) => { if (!_syncing && _day.SelectedItem is ComboBoxItem { Tag: DateTime d }) Show(d, d.AddDays(1)); };
        System.Windows.Automation.AutomationProperties.SetName(_day, "日付");
        var buttons = B.H(
            B.T("日付", "Body", 13).With(t => t.VerticalAlignment = VerticalAlignment.Center), _day.Margin(10, 0, 12, 0),
            B.Btn("今日", () => Show(DateTime.Today, DateTime.Today.AddDays(1)), "Btn"),
            B.Btn("昨日", () => Show(DateTime.Today.AddDays(-1), DateTime.Today), "Btn").Margin(8, 0, 0, 0),
            B.Btn("昨夜 (22時〜朝6時)", () => Show(DateTime.Today.AddDays(-1).AddHours(22), DateTime.Today.AddHours(6)), "Btn", "\uE708").Margin(8, 0, 0, 0),
            B.Btn("直近 3 時間", () => Show(DateTime.Now.AddHours(-3), DateTime.Now), "Btn").Margin(8, 0, 0, 0),
            B.Btn("フォルダーを開く", () => System.Diagnostics.Process.Start("explorer.exe", $"\"{Recorder.Dir}\""), "GhostBtn", "\uE838").Margin(8, 0, 0, 0));
        var head = B.Card(B.V(buttons, _rangeText.Margin(0, 8, 0, 0), _summary.Margin(0, 6, 0, 0))).Margin(0, 0, 12, 12);

        Border ChartCard(string title, string legend, LineChart c, TextBlock top, Grid axis, StatStrip stats) =>
            B.Card(B.V(B.Cols("*,Auto", B.T(title, "H2", 14), top), B.T(legend, "Label", 11), c.Margin(0, 8, 0, 2), axis, stats)).Margin(0, 0, 12, 12);

        _temp.StatsSkipZero = true;   // 0 = the sensor gave no value that minute
        var charts = B.Cols("*,*",
            B.V(ChartCard("負荷", "水色: CPU %  ・  黄緑: GPU %", _load, _loadTop, _axisLoad, Strip(_load, v => $"{v:0}%", ("CPU", Ui.CyanC), ("GPU", Ui.LimeC))),
                ChartCard("消費電力 (推定)", "黄色: PC 全体 W  ・  黄緑: GPU W", _power, _powerTop, _axisPower, Strip(_power, v => $"{v:0} W", ("PC 全体", Ui.YellowC), ("GPU", Ui.LimeC)))),
            B.V(ChartCard("温度", "橙: GPU ℃  ・  空色: SSD ℃ (取れたとき)", _temp, _tempTop, _axisTemp, Strip(_temp, v => $"{v:0}°C", ("GPU", Ui.OrangeC), ("SSD", Ui.SkyC))),
                ChartCard("通信量", "空色: 受信 MB/分  ・  桃色: 送信 MB/分", _net, _netTop, _axisNet, Strip(_net, v => $"{v:0.0} MB/分", ("受信", Ui.SkyC), ("送信", Ui.PinkC)))));

        var heavyCard = B.Card(B.V(B.T("重かった時間", "H2"), B.T("CPU が高かった時間と、そのとき一番 CPU を使っていたアプリ", "Label", 11.5).Margin(0, 4, 0, 8), _heavy)).Margin(0, 0, 12, 12);
        var appsCard = B.Card(B.V(B.T("その日に電気を多く使ったアプリ (推定)", "H2"), _apps.Margin(0, 8, 0, 0))).Margin(0, 0, 12, 12);
        var growCard = B.Card(B.V(B.T("メモリが増え続けているアプリ", "H2"),
            B.T("20 分以上ずっと増え続け、300 MB 以上かつ 1.4 倍以上になったアプリを知らせます (設定でオフにできます)。", "Label", 11.5, wrap: true).Margin(0, 4, 0, 8), _growing)).Margin(0, 0, 12, 12);

        Content = B.Scroll(B.V(head, charts, B.Cols("*,*", heavyCard, B.V(appsCard, growCard))));
        FillDays();
        Show(DateTime.Today, DateTime.Today.AddDays(1));
    }

    private void FillDays()
    {
        var days = Recorder.Days();
        if (!days.Contains(DateTime.Today)) days.Insert(0, DateTime.Today);
        _day.Items.Clear();
        var ja = new CultureInfo("ja-JP");
        foreach (var d in days)
            _day.Items.Add(new ComboBoxItem { Content = d.ToString("yyyy年M月d日 (ddd)", ja) + (d == DateTime.Today ? " 今日" : ""), Tag = d });
    }

    private bool _syncing;

    private void Show(DateTime start, DateTime end)
    {
        _start = start;
        _end = end;
        // the date box shows the day being viewed (empty for ranges like "last night")
        _syncing = true;
        _day.SelectedItem = start.TimeOfDay == TimeSpan.Zero && end == start.AddDays(1)
            ? _day.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is DateTime t && t == start) : null;
        _syncing = false;
        var rows = new List<MinuteRow>();
        for (var d = start.Date; d < end; d = d.AddDays(1)) rows.AddRange(Recorder.LoadDay(d));
        rows = rows.Where(r => r.Time >= start && r.Time < end).ToList();
        int n = Math.Max(2, (int)Math.Round((end - start).TotalMinutes));
        double[] A(Func<MinuteRow, double> f)
        {
            // minutes with no record stay empty (a gap in the line), not 0
            var a = new double[n];
            Array.Fill(a, double.NaN);
            foreach (var r in rows)
            {
                int i = (int)(r.Time - start).TotalMinutes;
                if (i >= 0 && i < n) a[i] = f(r);
            }
            return a;
        }
        foreach (var c in new[] { _load, _temp, _power, _net }) c.Capacity = n;
        _load.Values = A(r => r.Cpu); _load.Values2 = A(r => r.Gpu);
        _temp.Values = A(r => r.GpuTemp); _temp.Values2 = A(r => r.SsdTemp);
        _power.Values = A(r => r.Wall); _power.Values2 = A(r => r.GpuW);
        _net.Values = A(r => r.NetDownMb); _net.Values2 = A(r => r.NetUpMb);
        foreach (var (g, c) in new[] { (_axisLoad, _load), (_axisTemp, _temp), (_axisPower, _power), (_axisNet, _net) }) Axis(g, start, end);
        int over = rows.Count(r => r.Cpu >= 50 || r.Gpu >= 50);
        _loadTop.Text = rows.Count == 0 ? "" : Loc.English ? $"over 50%: {over} min" : $"50% 超え {over} 分";
        _tempTop.Text = "";
        double wh = rows.Sum(r => r.Wall / 60.0);
        _powerTop.Text = rows.Count > 0 ? $"{wh / 1000:0.00} kWh ・ 約 {wh / 1000 * App.Settings.PricePerKwh:0} 円" : "";
        _netTop.Text = rows.Count > 0 ? $"受信 {rows.Sum(r => r.NetDownMb) / 1000:0.00} GB ・ 送信 {rows.Sum(r => r.NetUpMb) / 1000:0.00} GB" : "";

        var ja = new CultureInfo("ja-JP");
        _rangeText.Text = $"{start.ToString("M月d日(ddd) H:mm", ja)} 〜 {end.ToString("M月d日(ddd) H:mm", ja)}  ・  記録 {rows.Count} 分";
        if (rows.Count == 0)
            _summary.Text = "この時間の記録はありません。PC が止まっていたか、アプリが動いていませんでした。記録はこの版から始まっています。";
        else
        {
            var heavy = rows.Where(r => r.Cpu >= 50 || r.Gpu >= 50).ToList();
            var topApp = rows.Where(r => r.TopApp.Length > 0).GroupBy(r => r.TopApp).OrderByDescending(g => g.Sum(r => r.TopAppCpu)).FirstOrDefault();
            _summary.Text = heavy.Count == 0
                ? $"重い時間はありませんでした (CPU・GPU が 50% を超えた分はゼロ)。{(topApp != null ? $"一番 CPU を使ったのは「{topApp.Key}」でした。" : "")}"
                : $"CPU か GPU が 50% を超えたのは {heavy.Count} 分 ({heavy.First().Time:H:mm} 〜 {heavy.Last().Time:H:mm} のあいだ)。{(topApp != null ? $"一番 CPU を使ったのは「{topApp.Key}」でした。" : "")}";
        }

        _heavy.Children.Clear();
        var picked = new List<MinuteRow>();
        foreach (var r in rows.OrderByDescending(r => Math.Max(r.Cpu, r.Gpu)))
        {
            if (picked.Count >= 10 || Math.Max(r.Cpu, r.Gpu) < 15) break;
            if (picked.Any(p => Math.Abs((p.Time - r.Time).TotalMinutes) < 10)) continue;
            picked.Add(r);
        }
        foreach (var r in picked.OrderBy(r => r.Time))
            _heavy.Children.Add(B.Cols("110,*,Auto",
                B.T(r.Time.ToString("M/d H:mm"), "Body", 12.5),
                B.T(r.TopApp.Length > 0 ? $"{r.TopApp} ({r.TopAppCpu:0}%)" : "—", "Body", 12.5),
                B.T($"CPU {r.Cpu:0}% ・ GPU {r.Gpu:0}% ・ {r.Wall:0} W", "Label", 12)).Margin(0, 3, 0, 3));
        if (picked.Count == 0) _heavy.Children.Add(B.T("この時間に重かったところはありません", "Label", 12));

        _apps.Children.Clear();
        var days = new List<AppDay>();
        for (var d = start.Date; d < end; d = d.AddDays(1))
            days.AddRange(d == DateTime.Today ? App.Hub.Recorder.TodayApps : Recorder.LoadApps(d));
        var apps = days.GroupBy(a => a.Name).Select(g => (Name: g.Key, Wh: g.Sum(a => a.Wh), Cpu: g.Sum(a => a.CpuSeconds))).OrderByDescending(a => a.Wh).Take(10).ToList();
        double maxWh = Math.Max(0.01, apps.Select(a => a.Wh).DefaultIfEmpty(0).Max());
        foreach (var a in apps)
            _apps.Children.Add(B.Cols("*,90,90",
                B.V(B.T(a.Name, "Body", 12.5), new BarMeter { Height = 4, Value = a.Wh / maxWh, StartColor = Ui.YellowC, EndColor = Ui.OrangeC, Margin = new Thickness(0, 3, 12, 0) }),
                B.T($"{a.Wh:0.0} Wh", "Body", 12.5).With(t => t.TextAlignment = TextAlignment.Right),
                B.T($"CPU {a.Cpu / 60:0} 分", "Label", 12).With(t => t.TextAlignment = TextAlignment.Right)).Margin(0, 3, 0, 3));
        if (apps.Count == 0) _apps.Children.Add(B.T("記録はまだありません (日付が変わると前の日も見られます)", "Label", 12));
        UpdateGrowing();
    }

    private static void Axis(Grid g, DateTime start, DateTime end)
    {
        g.Children.Clear();
        g.ColumnDefinitions.Clear();
        double hours = (end - start).TotalHours;
        int step = hours > 12 ? 3 : hours > 4 ? 1 : 0;
        var marks = new List<DateTime>();
        if (step > 0)
        {
            var t = new DateTime(start.Year, start.Month, start.Day, start.Hour, 0, 0);
            if (t < start) t = t.AddHours(1);
            for (; t <= end; t = t.AddHours(1)) if (t.Hour % step == 0) marks.Add(t);
        }
        else
            for (var t = start.AddMinutes(30 - start.Minute % 30); t <= end; t = t.AddMinutes(30)) marks.Add(t);
        var canvas = new Canvas { Height = 16 };
        canvas.SizeChanged += (_, _) =>
        {
            canvas.Children.Clear();
            foreach (var m in marks)
            {
                double x = canvas.ActualWidth * (m - start).TotalMinutes / (end - start).TotalMinutes;
                var tb = B.T(m.ToString(m.Minute == 0 ? "H時" : "H:mm"), "Label", 10.5);
                tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(tb, Math.Clamp(x - tb.DesiredSize.Width / 2, 0, Math.Max(0, canvas.ActualWidth - tb.DesiredSize.Width)));
                canvas.Children.Add(tb);
            }
        };
        g.Children.Add(canvas);
    }

    private void UpdateGrowing()
    {
        _growing.Children.Clear();
        var list = App.Hub.Recorder.Growing;
        foreach (var a in list.Take(8))
            _growing.Children.Add(B.IssueRow(Level.Warn, $"{a.Name} (PID {a.Pid})", $"{a.Minutes:0} 分で {a.StartMb:0} MB → {a.NowMb:0} MB"));
        if (list.Count == 0) _growing.Children.Add(B.T("いまは見つかっていません (起動から 20 分たつと調べ始めます)", "Label", 12));
    }

    private DateTime _lastRefresh = DateTime.Now;

    public void OnTick()
    {
        // follow "today" and "last 3 hours" as new minutes are written
        if (DateTime.Now - _lastRefresh < TimeSpan.FromSeconds(60)) return;
        _lastRefresh = DateTime.Now;
        if (_end >= DateTime.Now.AddMinutes(-1)) Show(_start, _end > DateTime.Now.AddHours(1) ? _end : DateTime.Now);
        else UpdateGrowing();
    }

    public void OnSlow() { }
}
