using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

public sealed class OverviewPage : UserControl, IPage
{
    private readonly MainWindow _main;
    private readonly RingGauge _ring;
    private readonly TextBlock _score, _label, _host, _cpuLine, _gpuLine, _osLine, _upLine;
    private readonly StackPanel _chips = new();
    private readonly Tile _cpu, _mem, _gpu, _disk, _net, _temp;
    private readonly StackPanel _issues = new();
    private readonly StackPanel _top = new();
    private int _tick;

    public string Title => "概要";
    public string Subtitle => App.Hub.Static is { } s ? $"{s.Host} ・ {s.Os}" : "このPCの状態をひと目で";

    public OverviewPage(MainWindow main)
    {
        _main = main;
        _ring = new RingGauge { Width = 150, Height = 150, RingThickness = 13 };
        _score = B.T("—", "Big", 44).With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.Margin = new Thickness(0, 34, 0, 0); });
        _label = B.T("計測中", "Body", 14, bold: true).With(t => t.HorizontalAlignment = HorizontalAlignment.Center);
        var ringBox = new Grid { Width = 150, Height = 150 };
        ringBox.Children.Add(_ring);
        ringBox.Children.Add(B.V(_score, _label));
        var ringCol = B.V(ringBox, B.T("総合スコア", "Label", 11.5).With(t => t.HorizontalAlignment = HorizontalAlignment.Center).Margin(0, -6, 0, 0));

        _host = B.T(Environment.MachineName, "H1", 26);
        _cpuLine = B.T("", "Body", 13, B.Br("Dim"));
        _gpuLine = B.T("", "Body", 13, B.Br("Dim"));
        _osLine = B.T("", "Body", 13, B.Br("Dim"));
        _upLine = B.T("", "Body", 13, B.Br("Dim"));
        var info = B.V(_host, _cpuLine.Margin(0, 8, 0, 0), _gpuLine.Margin(0, 3, 0, 0), _osLine.Margin(0, 3, 0, 0), _upLine.Margin(0, 3, 0, 0));
        info.Margin = new Thickness(26, 6, 16, 0);
        _chips.Width = 250;

        var hero = new Border
        {
            Background = B.Br("HeroBg"),
            BorderBrush = B.Br("CardEdge"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(26),
            Padding = new Thickness(24, 20, 24, 20),
            Margin = new Thickness(0, 0, 12, 12),
            Child = B.Cols("Auto,*,Auto", ringCol, info, _chips),
        };

        static string Pct(double v) => $"{v:0}%";
        _cpu = new Tile("CPU", Ui.CyanC, glyph: "\uEEA1").WithStats(Pct, StatStrip.Recent);
        _mem = new Tile("メモリ", Ui.VioletC, glyph: "\uE964").WithStats(Pct, StatStrip.Recent);
        _gpu = new Tile("GPU", Ui.LimeC, glyph: "\uF211").WithStats(Pct, StatStrip.Recent);
        _disk = new Tile("ディスク", Ui.PinkC, glyph: "\uEDA2").WithStats(Pct, StatStrip.Recent);
        _net = new Tile("ネットワーク", Ui.SkyC, Ui.PinkC, max: 0, glyph: "\uE968").WithStats(Fmt.Bits, StatStrip.Recent, ("↓ 受信", Ui.SkyC), ("↑ 送信", Ui.PinkC));
        _temp = new Tile("使用率", Ui.OrangeC, Ui.YellowC, max: 100, glyph:"\uE9CA");
        // usage card: GPU and CPU use side by side; the GPU / SSD temperatures sit on its small line
        _temp.WithStats(Pct, StatStrip.Recent, ("GPU", Ui.OrangeC), ("CPU", Ui.YellowC));
        _net.Pie.ToolTip = "速度計です。円の長さは、いまの通信の速さ (受信 + 送信) を 1 kbps から回線の上限 (リンク速度) までの対数目盛りで表しています。";
        foreach (var (key, t) in Keyed())
        {
            t.Cursor = Cursors.Hand;
            t.MouseLeftButtonUp += (_, _) => _main.Select("performance");
            t.SetPie(App.Settings.OverviewPie.Contains(key));
            t.Toggled += tile =>
            {
                App.Settings.OverviewPie.Remove(key);
                if (tile.IsPie) App.Settings.OverviewPie.Add(key);
                App.Settings.Save();
                MarkAll();
                if (App.Hub.Last is { } last) FillPies(Hub.WithFast(last, App.Hub.Fast));
            };
        }
        var tiles = B.Uniform(3, _cpu, _mem, _gpu, _disk, _net, _temp);
        _allLine = B.Btn("すべて線グラフ", () => SetAll(false), "GhostBtn", "");
        _allPie = B.Btn("すべて円グラフ", () => SetAll(true), "GhostBtn", "");
        var switchBar = B.Cols("*,Auto", B.T("グラフの表示 (各タイル右上のボタンで1つずつも切り替えられます)", "Label", 12).With(t => t.VerticalAlignment = VerticalAlignment.Center),
            B.H(_allLine, _allPie.Margin(6, 0, 0, 0)));
        switchBar.Margin = new Thickness(2, 0, 12, 8);
        MarkAll();

        var issuesCard = B.Card(B.V(B.T("いま気になること", "H2"), _issues.Margin(0, 12, 0, 0))).Margin(0, 0, 12, 12);
        var topCard = B.Card(B.V(B.Cols("*,Auto", B.T("負荷の高いアプリ", "H2"), B.Btn("すべて表示", () => _main.Select("processes"), "GhostBtn")), _top.Margin(0, 8, 0, 0))).Margin(0, 0, 12, 12);
        var bottom = B.Cols("*,*", issuesCard, topCard);

        Content = B.Scroll(B.V(hero, switchBar, tiles, bottom));
        Loaded += (_, _) => { App.Hub.FastTick -= OnFast; if (!Glide.Off) App.Hub.FastTick += OnFast; };
        Unloaded += (_, _) => App.Hub.FastTick -= OnFast;
    }

    public void OnSlow()
    {
        var st = App.Hub.Static;
        if (st != null)
        {
            _host.Text = st.Host;
            _cpuLine.Text = $"{st.CpuName}  ・  {st.Cores} コア / {st.Threads} スレッド";
            _gpuLine.Text = $"{(string.IsNullOrEmpty(st.GpuName) ? Nvml.Name : st.GpuName)}  ・  ドライバー {st.GpuDriver}";
            _osLine.Text = $"メモリ {st.RamGb:0.#} GB ({st.Modules.Count} 枚)  ・  {st.Board}";
        }
        BuildChips();
        BuildIssues();
    }

    private void BuildChips()
    {
        _chips.Children.Clear();
        var hub = App.Hub;
        void Chip(string glyph, string title, string value, Level level)
        {
            var row = B.Cols("Auto,*,Auto",
                B.Icon(glyph, 15, Ui.LevelBrush(level)).Margin(0, 0, 10, 0),
                B.T(title, "Label", 12).With(t => t.VerticalAlignment = VerticalAlignment.Center),
                B.T(value, "Body", 12.5, Ui.LevelBrush(level), bold: true));
            row.Margin = new Thickness(0, 4, 0, 4);
            _chips.Children.Add(row);
        }
        var d = hub.Defender;
        Chip("", "ウイルス対策", d == null ? "確認中" : d.Realtime && d.Antivirus ? "保護中" : "オフ", d == null ? Level.Info : d.Realtime ? Level.Ok : Level.Bad);
        bool fwOff = hub.Firewall.Values.Any(v => v == false);
        Chip("", "ファイアウォール", hub.Firewall.Count == 0 ? "確認中" : fwOff ? "一部オフ" : "オン", hub.Firewall.Count == 0 ? Level.Info : fwOff ? Level.Warn : Level.Ok);
        double lat = hub.LatencyGateway.Last;
        Chip("", "ルーターまで", hub.GatewayIp == null ? "未接続" : lat <= 0 ? "応答なし" : $"{lat:0} ms", hub.GatewayIp == null || lat <= 0 ? Level.Warn : lat > 20 ? Level.Warn : Level.Ok);
        int online = hub.Lan.Devices.Count(x => x.Online);
        Chip("", "LAN の機器", hub.Lan.LastScan == null ? (hub.Lan.IsScanning ? "調査中" : "未調査") : $"{online} 台", Level.Info);
        int unread = hub.Alerts.Count(a => !a.IsRead);
        Chip("", "未読の警告", unread == 0 ? "なし" : $"{unread} 件", unread == 0 ? Level.Ok : hub.Alerts.Where(a => !a.IsRead).Max(a => a.Level));
    }

    private void BuildIssues()
    {
        _issues.Children.Clear();
        var list = App.Hub.Issues.Concat(App.Hub.Advice.Where(a => a.Level >= Level.Warn)).Take(5).ToList();
        if (list.Count == 0)
        {
            _issues.Children.Add(B.IssueRow(Level.Ok, "問題は見つかっていません", "温度・メモリ・ディスク・セキュリティはすべて正常です。"));
            return;
        }
        foreach (var i in list) _issues.Children.Add(B.IssueRow(i.Level, i.Title, i.Detail));
    }

    public void OnTick()
    {
        var hub = App.Hub;
        if (hub.Last == null) return;
        Values(Hub.WithFast(hub.Last, hub.Fast), true);
    }

    /// <summary>Five times a second: only the numbers, gauges and pies (the charts keep their one-second steps).</summary>
    private void OnFast(FastSample f)
    {
        if (App.Hub.Last is { } last && IsVisible) Values(Hub.WithFast(last, f), false);
    }

    private bool _full;

    private void Values(Snapshot s, bool full)
    {
        _full = full;
        var hub = App.Hub;
        int n = App.Settings.ChartSeconds;
        var h = hub.History;
        var v = hub.Verdict;
        if (full) {
        _ring.Value = v.Score / 100.0;
        (_ring.StartColor, _ring.EndColor) = v.Level switch { Level.Bad => (Ui.OrangeC, Ui.BadC), Level.Warn => (Ui.YellowC, Ui.WarnC), _ => (Ui.OkC, Ui.CyanC) };
        Glide.Text(_score, v.Score.ToString());
        _label.Text = v.Label;
        _label.Foreground = Ui.LevelBrush(v.Level);
        _upLine.Text = $"起動から {Fmt.Span(s.Uptime)}  ・  プロセス {s.ProcessCount}  ・  スレッド {s.ThreadCount:N0}";
        }

        Set(_cpu, $"{s.Cpu:0}%", $"{Fmt.Mhz(s.CpuMhz)}  ・  {s.Cores.Length} スレッド", h.Cpu.Take(n), n, s.Cpu, 70, 90);
        _cpu.Right.Text = s.Acpi is double a ? $"ACPI {a:0}°C" : "";
        Set(_mem, $"{s.MemPercent:0}%", $"{Fmt.Bytes(s.MemUsed)} / {Fmt.Bytes(s.MemTotal)}", h.Mem.Take(n), n, s.MemPercent, 80, 90);
        _mem.Right.Text = $"コミット {Fmt.Bytes(s.CommitUsed)}";
        var g = s.Gpu;
        Set(_gpu, $"{g?.Util ?? 0:0}%", g == null ? "" : $"VRAM {Fmt.Bytes(g.MemUsed)} / {Fmt.Bytes(g.MemTotal)}", h.GpuUtil.Take(n), n, g?.Util ?? 0, 85, 97);
        _gpu.Right.Text = string.Join("  ・  ", new[] { g?.Temp is double gtc ? $"{gtc:0}°C" : null, g?.Power is double p ? $"{p:0} W" : null }.Where(x => x != null));
        Set(_disk, $"{s.DiskActive:0}%", $"読み {Fmt.Rate(s.DiskRead)}  ・  書き {Fmt.Rate(s.DiskWrite)}", h.DiskActive.Take(n), n, s.DiskActive, 80, 95);
        _disk.Right.Text = s.Disks.Where(d => d.Temp != null).Select(d => $"{d.Letters.Split(' ')[0]} {d.Temp:0}°C").FirstOrDefault() ?? "";
        Glide.Text(_net.Value, $"↓ {Fmt.Bits(s.NetDown)}");
        Glide.Text(_net.Sub, $"↑ {Fmt.Bits(s.NetUp)}");   // glides like the legend, so both show the same number
        if (full)
        {
            _net.Chart.Capacity = n;
            _net.Chart.Values = h.NetDown.Take(n);
            _net.Chart.Values2 = h.NetUp.Take(n);
        }
        _net.Right.Text = s.Nics.FirstOrDefault()?.Name ?? "";
        double gu = g?.Util ?? 0;
        Glide.Text(_temp.Value, $"GPU {gu:0}%");
        _temp.Value.Foreground = gu >= 97 ? Ui.BadB : gu >= 85 ? Ui.WarnB : new SolidColorBrush(Ui.OrangeC);
        _temp.Sub.Text = TempLine(s);
        _temp.Right.Text = $"CPU {s.Cpu:0}%";
        if (full)
        {
            _temp.Chart.Capacity = n;
            _temp.Chart.Values = h.GpuUtil.Take(n);
            _temp.Chart.Values2 = h.Cpu.Take(n);
        }

        FillPies(s);
        if (!full) return;
        if (_tick++ % 2 == 0) BuildTop(s);
        if (_tick % 5 == 0) { BuildChips(); BuildIssues(); }
    }

    private Button _allLine = null!, _allPie = null!;

    /// <summary>Switches every tile to the line or the pie view at once.</summary>
    private void SetAll(bool pie)
    {
        App.Settings.OverviewPie.Clear();
        foreach (var (key, t) in Keyed())
        {
            t.SetPie(pie);
            if (pie) App.Settings.OverviewPie.Add(key);
        }
        App.Settings.Save();
        MarkAll();
        if (App.Hub.Last is { } last) FillPies(Hub.WithFast(last, App.Hub.Fast));
    }

    /// <summary>The bulk button that matches the current view is drawn as chosen.</summary>
    private void MarkAll()
    {
        int pies = Keyed().Count(k => k.Tile.IsPie);
        _allPie.Style = B.S(pies == 6 ? "PrimaryBtn" : "GhostBtn");
        _allLine.Style = B.S(pies == 0 ? "PrimaryBtn" : "GhostBtn");
    }

    private IEnumerable<(string Key, Tile Tile)> Keyed() =>
        new[] { ("cpu", _cpu), ("mem", _mem), ("gpu", _gpu), ("disk", _disk), ("net", _net), ("temp", _temp) };

    /// <summary>One colored slice for the whole use, the rest is the empty track.</summary>
    private static void Usage(Tile t, double percent, Color color, string center, string usedText, string freeText, string usedLabel = "使用中", string freeLabel = "空き")
    {
        percent = Math.Clamp(double.IsNaN(percent) ? 0 : percent, 0, 100);
        t.SetPie(new[] { new PieChart.Slice(Loc.T(usedLabel), Math.Max(0.0001, percent), color), new PieChart.Slice(Loc.T(freeLabel), 100 - percent, Ui.TrackC) },
            center, Loc.T(usedLabel), sl => sl.Color == color ? usedText : freeText);
    }

    private void FillPies(Snapshot s)
    {
        if (_cpu.IsPie) Usage(_cpu, s.Cpu, Ui.CyanC, $"{s.Cpu:0}%", $"{s.Cpu:0}%", $"{100 - s.Cpu:0}%");
        if (_mem.IsPie)
        {
            ulong free = s.MemTotal > s.MemUsed ? s.MemTotal - s.MemUsed : 0;
            Usage(_mem, s.MemPercent, Ui.VioletC, $"{s.MemPercent:0}%", Fmt.Bytes(s.MemUsed), Fmt.Bytes(free));
        }
        if (_gpu.IsPie)
        {
            double u = s.Gpu?.Util ?? 0;
            Usage(_gpu, u, Ui.LimeC, $"{u:0}%", $"{u:0}%", $"{100 - u:0}%");
        }
        if (_disk.IsPie) Usage(_disk, s.DiskActive, Ui.PinkC, $"{s.DiskActive:0}%", $"{s.DiskActive:0}%", $"{100 - Math.Min(100, s.DiskActive):0}%", "稼働中", "待機");
        if (_net.IsPie)
        {
            // a speedometer: how fast data moves now (down + up), on a log scale from 1 kbps to the link speed,
            // so a few Mbps already moves the arc while a full download still reaches the end
            long link = s.Nics.Where(n => n.SpeedBps > 0).Select(n => n.SpeedBps).DefaultIfEmpty(0).Max();
            double full = link > 0 ? link : 1e9;
            double bps = Math.Max(0, (s.NetDown + s.NetUp) * 8);
            double frac = Math.Clamp(Math.Log10(1 + bps / 1000) / Math.Log10(1 + full / 1000), 0, 1);
            string now = Fmt.Bits(s.NetDown + s.NetUp);
            var c = Ui.SkyC;
            _net.SetPie(new[] { new PieChart.Slice(Loc.T("いまの速さ"), Math.Max(0.0001, frac * 100), c), new PieChart.Slice(Loc.T("回線の上限"), 100 - frac * 100, Ui.TrackC) },
                now, Loc.T("いまの速さ"), sl => sl.Color == c ? now : link > 0 ? Fmt.Bits(link / 8.0) : "—",
                new[] { (Loc.T("↓ 受信"), Fmt.Bits(s.NetDown), Ui.SkyC), (Loc.T("↑ 送信"), Fmt.Bits(s.NetUp), Ui.PinkC) });
        }
        if (_temp.IsPie)
        {
            double u = s.Gpu?.Util ?? 0;
            Usage(_temp, u, Ui.OrangeC, $"{u:0}%", $"{u:0}%", $"{100 - u:0}%", "GPU 使用中", "空き");
        }
    }

    /// <summary>GPU and SSD temperatures (plus the board sensor) for the usage card's small line.</summary>
    private static string TempLine(Snapshot s)
    {
        var parts = new List<string>();
        if (s.Gpu?.Temp is double gt) parts.Add($"GPU {gt:0}°C");
        foreach (var d in s.Disks.Where(d => d.Temp != null)) parts.Add($"{(d.Media.Length > 0 ? d.Media : "SSD")} {d.Letters.Split(' ')[0]} {d.Temp:0}°C");
        if (s.Acpi is double ac) parts.Add($"マザーボード付近 {ac:0}°C");
        return parts.Count > 0 ? "🌡 " + string.Join("  ・  ", parts) : "温度センサーなし";
    }

    private void Set(Tile t, string value, string sub, double[] values, int cap, double v, double warn, double bad)
    {
        Glide.Text(t.Value, value);
        t.Sub.Text = sub;
        if (_full)
        {
            t.Chart.Capacity = cap;
            t.Chart.Values = values;
        }
        t.Value.Foreground = v >= bad ? Ui.BadB : v >= warn ? Ui.WarnB : new SolidColorBrush(t.Chart.Color);
    }

    private void BuildTop(Snapshot s)
    {
        var groups = s.Processes
            .Where(p => p.Pid > 4 && p.Name != "Idle")
            .GroupBy(p => p.Name.ToLowerInvariant())
            .Select(g => (Name: g.First().Description ?? g.First().Name, Icon: g.First().Icon, Cpu: g.Sum(p => p.Cpu), Mem: (ulong)g.Sum(p => (double)p.PrivateWs), Count: g.Count()))
            .OrderByDescending(x => x.Cpu * 1e12 + x.Mem)
            .Take(6)
            .ToList();
        _top.Children.Clear();
        foreach (var g in groups)
        {
            var icon = new Image { Source = g.Icon, Width = 18, Height = 18, Margin = new Thickness(0, 0, 10, 0) };
            var name = B.T(g.Count > 1 ? $"{g.Name} ({g.Count})" : g.Name, "Body", 12.5);
            var (c1, c2) = Ui.Heat(g.Cpu, 30, 60);
            var bar = new BarMeter { Height = 6, Value = Math.Min(1, g.Cpu / 50), StartColor = c1, EndColor = c2, Width = 90, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            var row = B.Cols("Auto,*,Auto,52,72", icon, name, bar, B.T($"{g.Cpu:0.0}%", "Body", 12.5).With(t => t.HorizontalAlignment = HorizontalAlignment.Right),
                B.T(Fmt.Bytes(g.Mem), "Label", 12).With(t => t.HorizontalAlignment = HorizontalAlignment.Right));
            row.Margin = new Thickness(0, 6, 0, 6);
            _top.Children.Add(row);
        }
    }
}
