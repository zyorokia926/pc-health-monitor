using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

public sealed class PerformancePage : UserControl, IPage
{
    private sealed class Entry
    {
        public string Key = "";
        public Border Box = null!;
        public TextBlock Name = null!, Value = null!;
        public LineChart Chart = null!;
        public TextBlock Tip = null!;
    }

    private readonly StackPanel _left = new();
    private readonly Border _right = new();
    private readonly List<Entry> _entries = new();
    private string _selected = "cpu";
    private string _layoutKey = "";
    private Action<Snapshot>? _update;
    private bool _perCore;

    public string Title => "パフォーマンス";
    public string Subtitle => "CPU・メモリ・ディスク・ネットワーク・GPU の推移と詳細";

    public PerformancePage()
    {
        var leftScroll = B.Scroll(_left);
        leftScroll.Width = 250;
        leftScroll.Margin = new Thickness(0, 0, 14, 0);
        _right.Child = null;
        Content = B.Cols("Auto,*", leftScroll, B.Scroll(_right));
    }

    public void OnSlow() { }

    private IEnumerable<(string Key, string Name, Color Color)> Devices(Snapshot s)
    {
        yield return ("cpu", "CPU", Ui.CyanC);
        yield return ("mem", "メモリ", Ui.VioletC);
        foreach (var d in s.Disks) yield return ("disk:" + d.Instance, $"ディスク {d.Number} ({d.Letters})", Ui.PinkC);
        foreach (var n in s.Nics.Take(4)) yield return ("nic:" + n.Id, n.Kind == "Wi-Fi" ? "Wi-Fi" : n.Name, Ui.SkyC);
        if (s.Gpu != null) yield return ("gpu", "GPU 0", Ui.LimeC);
    }

    public void OnTick()
    {
        var s = App.Hub.Last;
        if (s == null) return;
        var devices = Devices(s).ToList();
        string key = string.Join("|", devices.Select(d => d.Key));
        if (key != _layoutKey)
        {
            _layoutKey = key;
            BuildLeft(devices);
            if (devices.All(d => d.Key != _selected)) _selected = "cpu";
            Select(_selected);
        }
        UpdateLeft(s);
        _update?.Invoke(s);
    }

    private void BuildLeft(List<(string Key, string Name, Color Color)> devices)
    {
        _left.Children.Clear();
        _entries.Clear();
        foreach (var (key, name, color) in devices)
        {
            var e = new Entry { Key = key };
            e.Chart = new LineChart { Width = 72, Height = 40, Color = color, ShowGrid = false, Thickness = 1.2, Capacity = 60, Max = key.StartsWith("nic") ? 0 : 100 };
            e.Name = B.T(name, "Body", 13, bold: true);
            e.Value = B.T("", "Label", 11.5);
            var chartBox = new Border { Child = e.Chart, BorderBrush = new SolidColorBrush(Color.FromArgb(120, color.R, color.G, color.B)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 12, 0), ClipToBounds = true };
            e.Box = new Border
            {
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(10, 9, 10, 9),
                Margin = new Thickness(0, 0, 0, 6),
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent,
                Child = B.Cols("Auto,*", chartBox, B.V(e.Name, e.Value).With(v => v.VerticalAlignment = VerticalAlignment.Center)),
            };
            e.Box.MouseLeftButtonUp += (_, _) => Select(key);
            // the small charts are too small for marks: their average / highest / lowest show on hover
            e.Tip = new TextBlock();
            e.Box.ToolTip = e.Tip;
            bool nic = key.StartsWith("nic");
            var tipFor = e;
            e.Chart.DataChanged += c =>
            {
                string F(double v) => nic ? Fmt.Bits(v) : $"{v:0}%";
                string Line(string head, ChartStats? st) => st is { } x ? $"{head}{Loc.T("平均")} {F(x.Avg)}  ・  {Loc.T("最大")} {F(x.Max)}  ・  {Loc.T("最小")} {F(x.Min)}" : "";
                tipFor.Tip.Text = StatStrip.Recent(Math.Min(c.Capacity, c.Values?.Length ?? 0)) + "\n" + (nic ? Line("↓ ", c.Stats()) + "\n" + Line("↑ ", c.Stats(true)) : Line("", c.Stats()));
            };
            _entries.Add(e);
            _left.Children.Add(e.Box);
        }
    }

    private void UpdateLeft(Snapshot s)
    {
        var h = App.Hub.History;
        foreach (var e in _entries)
        {
            bool sel = e.Key == _selected;
            e.Box.Background = sel ? Ui.SelB : Brushes.Transparent;
            e.Box.BorderBrush = sel ? B.Br("Edge") : null;
            e.Box.BorderThickness = new Thickness(sel ? 1 : 0);
            if (e.Key == "cpu") { e.Chart.Values = h.Cpu.Take(60); e.Value.Text = $"{s.Cpu:0}%  {Fmt.Mhz(s.CpuMhz)}"; }
            else if (e.Key == "mem") { e.Chart.Values = h.Mem.Take(60); e.Value.Text = $"{Fmt.Bytes(s.MemUsed)} / {Fmt.Bytes(s.MemTotal)} ({s.MemPercent:0}%)"; }
            else if (e.Key == "gpu") { e.Chart.Values = h.GpuUtil.Take(60); e.Value.Text = $"{s.Gpu?.Util ?? 0:0}%"; }
            else if (e.Key.StartsWith("disk:"))
            {
                var d = s.Disks.FirstOrDefault(x => "disk:" + x.Instance == e.Key);
                if (d == null) continue;
                e.Chart.Values = h.PerDiskActive.GetValueOrDefault(d.Instance)?.Take(60);
                e.Value.Text = $"{(d.Media.Length > 0 ? d.Media : "ディスク")}  {d.Active:0}%" + (d.Temp is double t ? $"  {t:0}°C" : "");
            }
            else if (e.Key.StartsWith("nic:"))
            {
                var n = s.Nics.FirstOrDefault(x => "nic:" + x.Id == e.Key);
                if (n == null) continue;
                e.Chart.Values = h.PerNicDown.GetValueOrDefault(n.Id)?.Take(60);
                e.Chart.Values2 = h.PerNicUp.GetValueOrDefault(n.Id)?.Take(60);
                e.Value.Text = $"↓ {Fmt.Bits(n.Down)}  ↑ {Fmt.Bits(n.Up)}";
            }
        }
    }

    private void Select(string key)
    {
        _selected = key;
        var s = App.Hub.Last;
        if (s == null) return;
        if (key == "cpu") BuildCpu();
        else if (key == "mem") BuildMem();
        else if (key == "gpu") BuildGpu();
        else if (key.StartsWith("disk:")) BuildDisk(key[5..]);
        else if (key.StartsWith("nic:")) BuildNic(key[4..]);
        UpdateLeft(s);
        _update?.Invoke(s);
    }

    // ------------------------------------------------------------ shared

    private static int N => App.Settings.ChartSeconds;

    private static (Grid Grid, Func<string, TextBlock> Add) Stats(int columns = 3)
    {
        var grid = new UniformGrid { Columns = columns, Margin = new Thickness(0, 14, 0, 0) };
        var wrap = new Grid();
        wrap.Children.Add(grid);
        TextBlock Add(string label)
        {
            var v = B.T("—", "Body", 15, bold: true);
            grid.Children.Add(B.V(B.T(label, "Label", 11.5), v).Margin(0, 6, 16, 8));
            return v;
        }
        return (wrap, Add);
    }

    private static UIElement ChartBox(LineChart chart, string caption, TextBlock? top = null, double height = 240, StatStrip? stats = null)
    {
        chart.Height = height;
        var axis = top ?? B.T("100%", "Caption", 11);
        var box = new Border { Child = chart, BorderBrush = B.Br("Edge"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), ClipToBounds = true, Background = Ui.ChartWellB };
        var v = B.V(B.Cols("*,Auto", B.T(caption, "Label", 11.5), axis), box.Margin(0, 4, 0, 2), B.Cols("*,Auto", B.T($"{N} 秒", "Caption"), B.T("0", "Caption")));
        if (stats != null) v.Children.Add(stats);
        return v;
    }

    private static string Pct(double v) => $"{v:0}%";

    /// <summary>Turns on the chart's average line and marks, and makes the matching table under it.</summary>
    private static StatStrip Stat(LineChart c, Func<double, string> format, params (string, Color)[] series)
    {
        c.ShowStats = true;
        c.StatFormat = format;
        return new StatStrip(format, series).Track(c, StatStrip.Recent);
    }

    private void Show(string title, string sub, UIElement body, Action<Snapshot> update)
    {
        _right.Child = B.Card(B.V(B.Cols("*,Auto", B.T(title, "H1", 22), B.T(sub, "Label", 12.5).With(t => { t.VerticalAlignment = VerticalAlignment.Bottom; t.MaxWidth = 420; })), body), 22);
        _update = update;
    }

    // ------------------------------------------------------------ CPU

    private void BuildCpu()
    {
        var st = App.Hub.Static;
        var chart = new LineChart { Color = Ui.CyanC, Max = 100 };
        var coreGrid = new UniformGrid { Margin = new Thickness(0, 4, 0, 0) };
        var coreCharts = new List<LineChart>();
        var totalBtn = new RadioButton { Style = B.S("Chip"), Content = "全体", IsChecked = !_perCore, GroupName = "cpuview" };
        var coreBtn = new RadioButton { Style = B.S("Chip"), Content = "論理プロセッサごと", IsChecked = _perCore, GroupName = "cpuview" };
        var chartArea = new ContentControl();
        var totalBox = ChartBox(chart, "% 使用率", stats: Stat(chart, Pct));
        void Layout()
        {
            chartArea.Content = _perCore ? coreGrid : totalBox;
        }
        totalBtn.Checked += (_, _) => { _perCore = false; Layout(); };
        coreBtn.Checked += (_, _) => { _perCore = true; Layout(); };
        Layout();

        var (stats, add) = Stats(4);
        var use = add("使用率");
        var speed = add("速度");
        var baseSpeed = add("基本速度");
        var procs = add("プロセス");
        var threads = add("スレッド");
        var handles = add("ハンドル");
        var up = add("稼働時間");
        var temp = add("マザーボード付近の温度");
        var topo = add("コア / 論理プロセッサ");
        var micro = add("マイクロコード");
        baseSpeed.Text = st?.MaxMhz > 0 ? Fmt.Mhz(st.MaxMhz) : "—";
        topo.Text = st != null ? $"{st.Cores} / {st.Threads}" : Environment.ProcessorCount.ToString();
        micro.Text = st?.Microcode ?? "—";

        var body = B.V(B.H(totalBtn, coreBtn).Margin(0, 14, 0, 10), chartArea, stats);
        Show(st?.CpuName ?? "CPU", "", body, s =>
        {
            var h = App.Hub.History;
            if (App.Hub.Static is { } st2)
            {
                baseSpeed.Text = st2.MaxMhz > 0 ? Fmt.Mhz(st2.MaxMhz) : "—";
                topo.Text = $"{st2.Cores} / {st2.Threads}";
                micro.Text = st2.Microcode ?? "—";
            }
            chart.Capacity = N;
            chart.Values = h.Cpu.Take(N);
            if (_perCore)
            {
                int cols = s.Cores.Length <= 8 ? 4 : s.Cores.Length <= 16 ? 4 : 6;
                coreGrid.Columns = cols;
                while (coreCharts.Count < s.Cores.Length)
                {
                    var c = new LineChart { Height = 70, Max = 100, Color = Ui.CyanC, Thickness = 1.2, ShowGrid = false, ShowStats = true };
                    int idx = coreCharts.Count;
                    var label = B.T($"{idx}", "Caption", 10).With(t => { t.Margin = new Thickness(6, 3, 6, 0); t.VerticalAlignment = VerticalAlignment.Top; t.IsHitTestVisible = false; });
                    c.DataChanged += ch => label.Text = ch.Stats() is { } st ? $"{idx}   {Loc.T("平均")} {st.Avg:0}  {Loc.T("最大")} {st.Max:0}  {Loc.T("最小")} {st.Min:0} %" : $"{idx}";
                    coreCharts.Add(c);
                    var cell = new Grid();
                    cell.Children.Add(c);
                    cell.Children.Add(label);
                    coreGrid.Children.Add(new Border { Child = cell, BorderBrush = B.Br("Edge"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 6, 6), ClipToBounds = true, Background = Ui.ChartWellB });
                }
                for (int i = 0; i < coreCharts.Count && i < h.Cores.Count; i++)
                {
                    coreCharts[i].Capacity = N;
                    coreCharts[i].Values = h.Cores[i].Take(N);
                    var (a, b) = Ui.Heat(s.Cores.ElementAtOrDefault(i), 70, 90);
                    coreCharts[i].Color = s.Cores.ElementAtOrDefault(i) >= 70 ? b : Ui.CyanC;
                }
            }
            Glide.Text(use, $"{s.Cpu:0}%");
            speed.Text = Fmt.Mhz(s.CpuMhz);
            procs.Text = s.ProcessCount.ToString("N0");
            threads.Text = s.ThreadCount.ToString("N0");
            handles.Text = s.HandleCount.ToString("N0");
            up.Text = Fmt.Clock(s.Uptime);
            temp.Text = Fmt.Temp(s.Acpi);
        });
    }

    // ------------------------------------------------------------ memory

    private void BuildMem()
    {
        var st = App.Hub.Static;
        var chart = new LineChart { Color = Ui.VioletC, Max = 100 };
        var bar = new StackBar { Height = 26, Margin = new Thickness(0, 6, 0, 6) };
        Brush inUse = new SolidColorBrush(Ui.VioletC), modified = new SolidColorBrush(Ui.OrangeC), standby = new SolidColorBrush(Color.FromRgb(0x3B, 0x4A, 0x6B)), free = new SolidColorBrush(Ui.Light ? Color.FromRgb(0xE8, 0xED, 0xF4) : Color.FromRgb(0x1A, 0x22, 0x33));
        var legend = B.H(Legend(inUse, "使用中"), Legend(modified, "変更済み"), Legend(standby, "スタンバイ"), Legend(free, "空き"));
        var (stats, add) = Stats(4);
        var used = add("使用中");
        var avail = add("利用可能");
        var commit = add("コミット済み");
        var cached = add("キャッシュ済み");
        var paged = add("ページ プール");
        var nonpaged = add("非ページ プール");
        var speed = add("速度");
        var slots = add("使用スロット");

        var mods = B.V();
        if (st != null)
        {
            int sp = st.Modules.Count > 0 ? st.Modules.Min(m => m.Configured > 0 ? m.Configured : m.Speed) : 0;
            speed.Text = sp > 0 ? $"{sp} MT/s" : "—";
            slots.Text = $"{st.Modules.Count}";
            mods.Children.Add(B.T("メモリ モジュール", "H2", 13).Margin(0, 16, 0, 6));
            foreach (var m in st.Modules)
                mods.Children.Add(B.KV(m.Slot, $"{m.Gb:0} GB  ・  {m.Configured} / {m.Speed} MT/s{(m.Rated is int r ? $" (定格 {r})" : "")}  ・  {m.Maker} {m.Part}"));
        }

        var body = B.V(ChartBox(chart, "メモリ使用率", stats: Stat(chart, Pct)).Margin(0, 14, 0, 0), B.T("メモリの構成", "Label", 11.5).Margin(0, 14, 0, 0), bar, legend, stats, mods);
        Show("メモリ", st != null ? $"{st.RamGb:0.#} GB" : "", body, s =>
        {
            chart.Capacity = N;
            chart.Values = App.Hub.History.Mem.Take(N);
            double inUseBytes = Math.Max(0, (double)s.MemUsed - s.Modified);
            bar.SetParts((inUseBytes, inUse), (s.Modified, modified), (s.Standby, standby), (s.Free, free));
            used.Text = $"{Fmt.Bytes(s.MemUsed)} ({s.MemPercent:0}%)";
            avail.Text = Fmt.Bytes(s.MemAvail);
            commit.Text = $"{Fmt.Bytes(s.CommitUsed)} / {Fmt.Bytes(s.CommitLimit)}";
            cached.Text = Fmt.Bytes(s.Cached);
            paged.Text = Fmt.Bytes(s.PagedPool);
            nonpaged.Text = Fmt.Bytes(s.NonPagedPool);
        });
    }

    private static UIElement Legend(Brush b, string text) =>
        B.H(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(3), Background = b, Margin = new Thickness(0, 0, 6, 0) }, B.T(text, "Label", 11.5)).Margin(0, 0, 16, 0);

    // ------------------------------------------------------------ disk

    private void BuildDisk(string instance)
    {
        var s0 = App.Hub.Last!;
        var d0 = s0.Disks.FirstOrDefault(d => d.Instance == instance);
        var active = new LineChart { Color = Ui.PinkC, Max = 100 };
        var xfer = new LineChart { Color = Ui.SkyC, Color2 = Ui.PinkC, Max = 0, AutoFloor = 1024 * 1024 };
        var xferTop = B.T("", "Label", 11);
        var (stats, add) = Stats(4);
        var act = add("アクティブな時間");
        var resp = add("平均応答時間");
        var read = add("読み取り速度");
        var write = add("書き込み速度");
        var cap = add("容量");
        var type = add("種類");
        var temp = add("温度");
        var wear = add("消耗");
        var body = B.V(ChartBox(active, "アクティブな時間", stats: Stat(active, Pct)).Margin(0, 14, 0, 0),
            ChartBox(xfer, "転送速度 (水色: 読み取り / ピンク: 書き込み)", xferTop, 130, Stat(xfer, Fmt.Rate, ("読み取り", Ui.SkyC), ("書き込み", Ui.PinkC))).Margin(0, 12, 0, 0), stats);
        string note = d0 != null && d0.Temp == null ? "SSD の温度は管理者ヘルパー (pc-health SSD helper) があると表示されます" : "";
        Show($"ディスク {d0?.Number} ({d0?.Letters})", d0?.Model ?? "", B.V(body, B.T(note, "Label", 11.5).Margin(0, 8, 0, 0)), s =>
        {
            var d = s.Disks.FirstOrDefault(x => x.Instance == instance);
            if (d == null) return;
            var h = App.Hub.History;
            active.Capacity = xfer.Capacity = N;
            active.Values = h.PerDiskActive.GetValueOrDefault(instance)?.Take(N);
            xfer.Values = h.PerDiskRead.GetValueOrDefault(instance)?.Take(N);
            xfer.Values2 = h.PerDiskWrite.GetValueOrDefault(instance)?.Take(N);
            xferTop.Text = Fmt.Rate(xfer.UsedMax);
            Glide.Text(act, $"{d.Active:0}%");
            resp.Text = $"{d.ResponseMs:0.0} ms";
            read.Text = Fmt.Rate(d.Read);
            write.Text = Fmt.Rate(d.Write);
            cap.Text = d.Size > 0 ? Fmt.Bytes(d.Size) : "—";
            var bus = App.Hub.Static?.Disks.FirstOrDefault(x => x.Number == d.Number)?.Bus;
            type.Text = $"{d.Media} {bus}".Trim();
            temp.Text = d.Temp is double t ? $"{t:0}°C" + (d.TempLimit is double l ? $" (警告 {l:0}°C)" : "") : "—";
            temp.Foreground = d.Temp is double tt ? Ui.HeatText(tt, 70, 80) : Ui.InkB;
            wear.Text = d.Wear is double w ? $"{w:0}%" : "—";
        });
    }

    // ------------------------------------------------------------ network adapter

    private void BuildNic(string id)
    {
        var chart = new LineChart { Color = Ui.SkyC, Color2 = Ui.PinkC, Max = 0 };
        var top = B.T("", "Label", 11);
        var (stats, add) = Stats(4);
        var down = add("受信");
        var up = add("送信");
        var speed = add("リンク速度");
        var kind = add("種類");
        var totalDown = add("受信の合計");
        var totalUp = add("送信の合計");
        var dhcp = add("IP の割り当て");
        var mac = add("MAC アドレス");
        var addr = B.V();
        var n0 = App.Hub.Last!.Nics.FirstOrDefault(n => n.Id == id);
        if (n0 != null)
        {
            addr.Children.Add(B.T("アドレス", "H2", 13).Margin(0, 16, 0, 6));
            addr.Children.Add(B.KV("IPv4", string.Join(", ", n0.IPv4)));
            if (n0.IPv6.Count > 0) addr.Children.Add(B.KV("IPv6", string.Join("\n", n0.IPv6.Take(4))));
            addr.Children.Add(B.KV("デフォルト ゲートウェイ", n0.Gateways.Count > 0 ? string.Join(", ", n0.Gateways) : "なし"));
            addr.Children.Add(B.KV("DNS サーバー", string.Join(", ", n0.Dns.Take(4))));
            if (n0.DnsSuffix != null) addr.Children.Add(B.KV("DNS サフィックス", n0.DnsSuffix));
        }
        var body = B.V(ChartBox(chart, "スループット (水色: 受信 / ピンク: 送信)", top, 240, Stat(chart, Fmt.Bits, ("↓ 受信", Ui.SkyC), ("↑ 送信", Ui.PinkC))).Margin(0, 14, 0, 0), stats, addr);
        Show(n0?.Name ?? "ネットワーク", n0?.Description ?? "", body, s =>
        {
            var n = s.Nics.FirstOrDefault(x => x.Id == id);
            if (n == null) return;
            var h = App.Hub.History;
            chart.Capacity = N;
            chart.Values = h.PerNicDown.GetValueOrDefault(id)?.Take(N);
            chart.Values2 = h.PerNicUp.GetValueOrDefault(id)?.Take(N);
            top.Text = Fmt.Bits(chart.UsedMax);
            down.Text = Fmt.Bits(n.Down);
            up.Text = Fmt.Bits(n.Up);
            speed.Text = n.SpeedBps > 0 ? Fmt.Bits(n.SpeedBps / 8.0).Replace("bps", "bps") : "—";
            kind.Text = n.Kind;
            totalDown.Text = Fmt.Bytes((ulong)Math.Max(0, n.TotalDown));
            totalUp.Text = Fmt.Bytes((ulong)Math.Max(0, n.TotalUp));
            dhcp.Text = n.IsDhcp ? "自動 (DHCP)" : "手動";
            mac.Text = n.Mac;
        });
    }

    // ------------------------------------------------------------ GPU

    private void BuildGpu()
    {
        var st = App.Hub.Static;
        var engineGrid = new UniformGrid { Columns = 2 };
        var engineCharts = new Dictionary<string, (LineChart Chart, TextBlock Value)>();
        foreach (var e in new[] { "3D", "Copy", "Video Decode", "Video Encode" })
        {
            var c = new LineChart { Color = Ui.LimeC, Max = 100 };
            var v = B.T("", "Label", 11);
            engineCharts[e] = (c, v);
            engineGrid.Children.Add(ChartBox(c, e, v, 110, Stat(c, Pct)).Margin(0, 0, 10, 10));
        }
        var vram = new LineChart { Color = Ui.VioletC, Max = 100 };
        var (stats, add) = Stats(4);
        var util = add("使用率");
        var temp = add("温度");
        var power = add("消費電力");
        var fan = add("ファン");
        var clock = add("コア クロック");
        var memClock = add("メモリ クロック");
        var mem = add("専用 GPU メモリ");
        var driver = add("ドライバー");
        driver.Text = Nvml.Driver ?? st?.GpuDriver ?? "—";
        var body = B.V(engineGrid.Margin(0, 14, 0, 0), ChartBox(vram, "専用 GPU メモリの使用率", null, 100, Stat(vram, Pct)), stats);
        Show(App.Hub.Last?.Gpu?.Name ?? st?.GpuName ?? "GPU", "", body, s =>
        {
            var g = s.Gpu;
            if (g == null) return;
            var h = App.Hub.History;
            foreach (var (name, (c, v)) in engineCharts)
            {
                c.Capacity = N;
                c.Values = h.GpuEngines.GetValueOrDefault(name)?.Take(N) ?? Array.Empty<double>();
                v.Text = $"{g.Engines.GetValueOrDefault(name):0}%";
            }
            vram.Capacity = N;
            vram.Values = h.GpuMem.Take(N);
            util.Text = Fmt.Pct(g.Util);
            temp.Text = Fmt.Temp(g.Temp);
            temp.Foreground = Ui.HeatText(g.Temp ?? 0, 80, 88);
            power.Text = g.Power is double p ? $"{p:0} W" + (g.PowerLimit is double pl ? $" / {pl:0} W" : "") : "—";
            fan.Text = g.Fan is double f ? (f == 0 ? "0% (停止中)" : $"{f:0}%") : "—";
            clock.Text = g.Clock is double c2 ? $"{c2:0} MHz" : "—";
            memClock.Text = g.MemClock is double m ? $"{m:0} MHz" : "—";
            mem.Text = g.MemTotal > 0 ? $"{Fmt.Bytes(g.MemUsed)} / {Fmt.Bytes(g.MemTotal)}" : Fmt.Bytes(g.DedicatedUsed);
        });
    }
}
