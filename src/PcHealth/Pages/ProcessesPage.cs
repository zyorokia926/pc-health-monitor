using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>One line of the process table: a section header, an app group, or one process.</summary>
public sealed class ProcRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Key { get; init; } = "";
    public bool IsSection { get; init; }
    public bool IsChild { get; init; }
    public bool HasChildren { get; set; }
    public bool Expanded { get; set; }
    public string Name { get; set; } = "";
    public ImageSource? Icon { get; set; }
    public string CpuText { get; set; } = "";
    public string MemText { get; set; } = "";
    public string DiskText { get; set; } = "";
    public string GpuText { get; set; } = "";
    public string NetText { get; set; } = "";
    public string PidText { get; set; } = "";
    public string Status { get; set; } = "";
    public Brush? CpuBg { get; set; }
    public Brush? MemBg { get; set; }
    public Brush? DiskBg { get; set; }
    public Brush? GpuBg { get; set; }
    public Brush StatusBrush { get; set; } = Ui.DimB;
    public Thickness Indent => new(IsChild ? 30 : IsSection ? 6 : 8, 0, 0, 0);
    public string ExpandGlyph => HasChildren ? (Expanded ? "" : "") : "";
    public FontWeight Weight => IsSection ? FontWeights.SemiBold : FontWeights.Normal;
    public Brush NameBrush => IsSection ? Ui.DimB : Ui.InkB;
    public double IconSize => IsSection ? 0 : 16;
    public List<int> Pids { get; set; } = new();
    public ProcKind Kind { get; set; }
    public double Cpu, Disk, Gpu;
    public ulong Mem;
    public int Net;

    public void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}

public sealed class ProcessesPage : UserControl, IPage
{
    private readonly ObservableCollection<ProcRow> _rows = new();
    private readonly Dictionary<string, ProcRow> _cache = new();
    private readonly HashSet<string> _expanded = new();
    private readonly ListView _list;
    private readonly TextBox _search;
    private readonly TextBlock _footer;
    private readonly Dictionary<string, (TextBlock Value, TextBlock Name)> _headers = new();
    private string _sort = "cpu";
    private bool _desc = true;
    private readonly StackPanel _details = new();
    private readonly Border _detailCard;
    private int _tick;

    public string Title => "プロセス";
    public string Subtitle => "動いているアプリとバックグラウンドの処理。右クリックで終了・場所を開く・優先度";

    private static DataTemplate MakeTemplate(string xaml) => (DataTemplate)XamlReader.Parse(
        "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>" + xaml + "</DataTemplate>");

    private static string Num(string text, string bg) =>
        $"<Border Background='{{Binding {bg}}}' Margin='-6,0,-6,0' Padding='10,7,10,7'><TextBlock Text='{{Binding {text}}}' HorizontalAlignment='Right' FontFamily='Segoe UI Variable Text, Segoe UI'/></Border>";

    public ProcessesPage()
    {
        var view = new GridView { ColumnHeaderContainerStyle = B.S("GridHeader") };
        view.Columns.Add(Column("name", "名前", 330, MakeTemplate(
            "<Grid Margin='{Binding Indent}' Height='30'><Grid.ColumnDefinitions><ColumnDefinition Width='20'/><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>" +
            "<TextBlock Tag='exp' Text='{Binding ExpandGlyph}' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='10' Foreground='#8B98A9' VerticalAlignment='Center' Cursor='Hand' Background='Transparent'/>" +
            "<Image Grid.Column='1' Source='{Binding Icon}' Width='{Binding IconSize}' Height='16' Margin='0,0,9,0' VerticalAlignment='Center'/>" +
            "<TextBlock Grid.Column='2' Text='{Binding Name}' FontWeight='{Binding Weight}' Foreground='{Binding NameBrush}' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/></Grid>"), false));
        view.Columns.Add(Column("status", "状態", 80, MakeTemplate("<TextBlock Text='{Binding Status}' Foreground='{Binding StatusBrush}' VerticalAlignment='Center' Margin='4,0,0,0'/>"), false));
        view.Columns.Add(Column("cpu", "CPU", 82, MakeTemplate(Num("CpuText", "CpuBg"))));
        view.Columns.Add(Column("mem", "メモリ", 96, MakeTemplate(Num("MemText", "MemBg"))));
        view.Columns.Add(Column("disk", "ディスク", 96, MakeTemplate(Num("DiskText", "DiskBg"))));
        view.Columns.Add(Column("gpu", "GPU", 72, MakeTemplate(Num("GpuText", "GpuBg"))));
        view.Columns.Add(Column("net", "通信の数", 78, MakeTemplate(Num("NetText", "Nothing"))));
        view.Columns.Add(Column("pid", "PID", 70, MakeTemplate("<TextBlock Text='{Binding PidText}' Foreground='#8B98A9' HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,4,0'/>")));

        _list = new ListView { Style = B.S("GridList"), View = view, ItemsSource = _rows, ItemContainerStyle = B.S("GridRow") };
        _list.AddHandler(GridViewColumnHeader.ClickEvent, new RoutedEventHandler(OnHeaderClick));
        _list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is TextBlock { Tag: "exp" } tb && tb.DataContext is ProcRow r && r.HasChildren) Toggle(r);
        };
        _list.MouseDoubleClick += (_, _) => { if (_list.SelectedItem is ProcRow r && r.HasChildren) Toggle(r); };
        _list.KeyDown += (_, e) =>
        {
            if (_list.SelectedItem is not ProcRow r) return;
            if (e.Key == Key.Delete) EndTask(r, false);
            if (e.Key == Key.Right && r.HasChildren && !r.Expanded) Toggle(r);
            if (e.Key == Key.Left && r.HasChildren && r.Expanded) Toggle(r);
        };
        _list.SelectionChanged += (_, _) => ShowDetails();
        _list.ContextMenuOpening += OnMenu;
        _list.ContextMenu = new ContextMenu();

        _search = new TextBox { Style = B.S("Search"), Tag = "名前・説明・PID で検索", Width = 320 };
        _search.TextChanged += (_, _) => Refresh();
        var endBtn = B.Btn("タスクを終了", () => { if (_list.SelectedItem is ProcRow r) EndTask(r, false); }, "DangerBtn", "");
        _footer = B.T("", "Label", 12).With(t => t.VerticalAlignment = VerticalAlignment.Center);
        var toolbar = B.Cols("Auto,*,Auto", _search, _footer.Margin(16, 0, 0, 0), endBtn);
        toolbar.Margin = new Thickness(0, 0, 0, 12);

        var table = new Border { Style = B.S("CardBorder"), Padding = new Thickness(0), Child = _list, ClipToBounds = true };
        _detailCard = B.Card(B.Scroll(_details), 18).Margin(12, 0, 0, 0);
        _detailCard.Width = 330;
        _detailCard.Visibility = Visibility.Collapsed;

        Content = B.Rows("Auto,*", toolbar, B.Cols("*,Auto", table, _detailCard));
    }

    private GridViewColumn Column(string key, string name, double width, DataTemplate cell, bool numeric = true)
    {
        var value = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = B.Br("Ink"), HorizontalAlignment = numeric ? HorizontalAlignment.Right : HorizontalAlignment.Left };
        var label = new TextBlock { Text = name, FontSize = 11.5, Foreground = B.Br("Dim"), HorizontalAlignment = numeric ? HorizontalAlignment.Right : HorizontalAlignment.Left };
        _headers[key] = (value, label);
        var header = new GridViewColumnHeader { Content = new StackPanel { Children = { value, label } }, Tag = key, HorizontalContentAlignment = numeric ? HorizontalAlignment.Stretch : HorizontalAlignment.Left };
        return new GridViewColumn { Header = header, Width = width, CellTemplate = cell };
    }

    private void OnHeaderClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Tag: string key } || key == "status") return;
        if (_sort == key) _desc = !_desc;
        else { _sort = key; _desc = key != "name"; }
        Refresh();
    }

    private void Toggle(ProcRow r)
    {
        if (!_expanded.Remove(r.Key)) _expanded.Add(r.Key);
        Refresh();
    }

    public void OnSlow() { }

    public void OnTick()
    {
        Refresh();
        if (_tick++ % 3 == 0) ShowDetails();
    }

    private void Refresh()
    {
        var s = App.Hub.Last;
        if (s == null) return;
        string q = _search.Text.Trim();
        var procs = s.Processes.Where(p => p.Pid != 0).ToList();
        if (q.Length > 0)
            procs = procs.Where(p => p.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || (p.Description?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                || p.Pid.ToString() == q || (p.WindowTitle?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();

        double cores = 100;
        ulong memTotal = Math.Max(1, s.MemTotal);
        _headers["cpu"].Value.Text = $"{s.Cpu:0}%";
        _headers["mem"].Value.Text = $"{s.MemPercent:0}%";
        _headers["disk"].Value.Text = $"{s.DiskActive:0}%";
        _headers["gpu"].Value.Text = $"{s.Gpu?.Util ?? 0:0}%";
        _headers["net"].Value.Text = App.Hub.Conns.Count(c => !c.IsListen).ToString();
        foreach (var (k, (_, label)) in _headers)
            label.Text = label.Text.TrimEnd(' ', '▲', '▼') + (k == _sort ? (_desc ? " ▼" : " ▲") : "");

        var desired = new List<ProcRow>();
        foreach (var kind in new[] { ProcKind.App, ProcKind.Background, ProcKind.Windows })
        {
            var groups = procs.Where(p => p.Kind == kind).GroupBy(p => p.Name.ToLowerInvariant()).ToList();
            if (groups.Count == 0) continue;
            string secKey = "sec:" + kind;
            var sec = Row(secKey, () => new ProcRow { Key = secKey, IsSection = true });
            sec.Name = (kind switch { ProcKind.App => "アプリ", ProcKind.Background => "バックグラウンド プロセス", _ => "Windows プロセス" }) + $" ({groups.Sum(g => g.Count())})";
            sec.Changed();
            desired.Add(sec);

            var groupRows = new List<(ProcRow Row, List<ProcInfo> Members)>();
            foreach (var g in groups)
            {
                var members = g.ToList();
                string key = $"grp:{kind}:{g.Key}";
                var row = Row(key, () => new ProcRow { Key = key });
                var first = members.OrderByDescending(p => p.WindowTitle != null).ThenBy(p => p.CreateTime).First();
                string name = first.Description ?? first.Name;
                if (kind == ProcKind.App && first.WindowTitle != null && members.Count == 1 && first.Description == null) name = first.WindowTitle;
                row.HasChildren = members.Count > 1;
                row.Expanded = row.HasChildren && (_expanded.Contains(key) || q.Length > 0 && members.Count <= 8);
                row.Name = members.Count > 1 ? $"{name} ({members.Count})" : name;
                row.Icon = first.Icon;
                row.Kind = kind;
                row.Pids = members.Select(p => p.Pid).ToList();
                Fill(row, members.Sum(p => p.Cpu), (ulong)members.Sum(p => (double)p.PrivateWs), members.Sum(p => p.DiskBps), members.Max(p => p.Gpu), members.Sum(p => p.Connections), memTotal, cores);
                row.PidText = members.Count == 1 ? first.Pid.ToString() : "";
                row.Status = members.All(p => p.IsSuspended) ? "中断" : "";
                row.StatusBrush = Ui.InfoB;
                row.Changed();
                groupRows.Add((row, members));
            }
            foreach (var (row, members) in Sort(groupRows, x => x.Row))
            {
                desired.Add(row);
                if (!row.Expanded) continue;
                var children = members.Select(p =>
                {
                    string key = $"pid:{p.Pid}:{p.CreateTime}";
                    var c = Row(key, () => new ProcRow { Key = key, IsChild = true });
                    c.Name = p.WindowTitle ?? p.Description ?? p.Name;
                    c.Icon = p.Icon;
                    c.Kind = kind;
                    c.Pids = new List<int> { p.Pid };
                    Fill(c, p.Cpu, p.PrivateWs, p.DiskBps, p.Gpu, p.Connections, memTotal, cores);
                    c.PidText = p.Pid.ToString();
                    c.Status = p.IsSuspended ? "中断" : "";
                    c.StatusBrush = Ui.InfoB;
                    c.Changed();
                    return c;
                }).ToList();
                desired.AddRange(Sort(children, x => x));
            }
        }

        Sync(desired);
        foreach (var dead in _cache.Keys.Except(desired.Select(d => d.Key)).ToList()) _cache.Remove(dead);
        _footer.Text = $"プロセス {s.ProcessCount}  ・  スレッド {s.ThreadCount:N0}  ・  ハンドル {s.HandleCount:N0}  ・  稼働 {Fmt.Clock(s.Uptime)}";
    }

    private ProcRow Row(string key, Func<ProcRow> make)
    {
        if (!_cache.TryGetValue(key, out var r)) _cache[key] = r = make();
        return r;
    }

    private static void Fill(ProcRow r, double cpu, ulong mem, double disk, double gpu, int net, ulong memTotal, double cores)
    {
        r.Cpu = cpu; r.Mem = mem; r.Disk = disk; r.Gpu = gpu; r.Net = net;
        r.CpuText = cpu < 0.05 ? "0%" : $"{cpu:0.0}%";
        r.MemText = Fmt.Bytes(mem);
        r.DiskText = disk < 1024 ? "0 MB/s" : $"{disk / 1048576:0.0} MB/s";
        r.GpuText = gpu < 0.05 ? "0%" : $"{gpu:0.0}%";
        r.NetText = net == 0 ? "" : net.ToString();
        r.CpuBg = Ui.Cell(cpu / 40);
        r.MemBg = Ui.Cell(mem / (double)memTotal * 8);
        r.DiskBg = Ui.Cell(disk / (40 * 1048576.0));
        r.GpuBg = Ui.Cell(gpu / 60);
    }

    private IEnumerable<T> Sort<T>(List<T> items, Func<T, ProcRow> row)
    {
        Func<T, IComparable> key = _sort switch
        {
            "name" => x => row(x).Name.ToLowerInvariant(),
            "mem" => x => row(x).Mem,
            "disk" => x => row(x).Disk,
            "gpu" => x => row(x).Gpu,
            "net" => x => row(x).Net,
            "pid" => x => row(x).Pids.FirstOrDefault(),
            _ => x => Math.Round(row(x).Cpu, 1) * 1e13 + row(x).Mem / 1024.0,
        };
        return _desc ? items.OrderByDescending(key) : items.OrderBy(key);
    }

    private void Sync(List<ProcRow> desired)
    {
        desired = desired.Distinct().ToList(); // Move() breaks if a row appears twice
        for (int i = 0; i < desired.Count; i++)
        {
            var row = desired[i];
            if (i < _rows.Count && ReferenceEquals(_rows[i], row)) continue;
            int at = _rows.IndexOf(row);
            if (at >= 0) _rows.Move(at, i);
            else _rows.Insert(i, row);
        }
        while (_rows.Count > desired.Count) _rows.RemoveAt(_rows.Count - 1);
    }

    // ------------------------------------------------------------ actions

    private static readonly HashSet<string> Critical = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "smss.exe", "csrss.exe", "wininit.exe", "winlogon.exe", "services.exe", "lsass.exe", "svchost.exe", "dwm.exe", "registry", "memory compression", "fontdrvhost.exe", "lsaiso.exe",
    };

    private void EndTask(ProcRow r, bool tree)
    {
        if (r.IsSection || r.Pids.Count == 0) return;
        var s = App.Hub.Last;
        var names = r.Pids.Select(pid => s?.Processes.FirstOrDefault(p => p.Pid == pid)?.Name ?? "").ToList();
        if (names.Any(n => Critical.Contains(n)) || r.Kind == ProcKind.Windows)
        {
            var ok = MessageBox.Show(Window.GetWindow(this)!, $"「{r.Name}」は Windows の動作に関わるプロセスです。終了すると Windows が不安定になったり再起動したりすることがあります。\n\n本当に終了しますか？", "PC健康モニター", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (ok != MessageBoxResult.Yes) return;
        }
        var failed = new List<string>();
        foreach (var pid in r.Pids)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                p.Kill(tree);
            }
            catch (Exception e) { failed.Add($"PID {pid}: {e.Message}"); }
        }
        if (failed.Count > 0)
            MessageBox.Show(Window.GetWindow(this)!, "終了できなかったプロセスがあります。管理者権限が必要な場合があります。\n\n" + string.Join("\n", failed.Take(5)), "PC健康モニター", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnMenu(object sender, ContextMenuEventArgs e)
    {
        var menu = _list.ContextMenu!;
        menu.Items.Clear();
        if (_list.SelectedItem is not ProcRow r || r.IsSection) { e.Handled = true; return; }
        var info = App.Hub.Last?.Processes.FirstOrDefault(p => p.Pid == r.Pids.FirstOrDefault());
        MenuItem Item(string text, string glyph, Action a, bool enabled = true)
        {
            var mi = new MenuItem { Header = text, Icon = B.Icon(glyph, 13), IsEnabled = enabled };
            mi.Click += (_, _) => a();
            return mi;
        }
        menu.Items.Add(Item("タスクを終了", "", () => EndTask(r, false)));
        menu.Items.Add(Item("プロセス ツリーを終了", "", () => EndTask(r, true)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("ファイルの場所を開く", "", () => Process.Start("explorer.exe", $"/select,\"{info?.Path}\""), info?.Path != null));
        var pri = new MenuItem { Header = "優先度の設定", Icon = B.Icon("", 13) };
        foreach (var (label, cls) in new[] { ("高", ProcessPriorityClass.High), ("通常以上", ProcessPriorityClass.AboveNormal), ("通常", ProcessPriorityClass.Normal), ("通常以下", ProcessPriorityClass.BelowNormal), ("低", ProcessPriorityClass.Idle) })
        {
            var mi = new MenuItem { Header = label };
            mi.Click += (_, _) =>
            {
                foreach (var pid in r.Pids)
                {
                    try { using var p = Process.GetProcessById(pid); p.PriorityClass = cls; }
                    catch (Exception ex) { MessageBox.Show(Window.GetWindow(this)!, ex.Message, "PC健康モニター"); break; }
                }
            };
            pri.Items.Add(mi);
        }
        menu.Items.Add(pri);
        if (info?.Path is { } exe)
        {
            bool blocked = Firewall.Blocked().Contains(exe, StringComparer.OrdinalIgnoreCase);
            menu.Items.Add(Item(blocked ? "通信を戻す (ファイアウォール)" : "通信を止める (ファイアウォール)", blocked ? "" : "", async () => await NetToolsPage.ToggleBlock(Window.GetWindow(this), exe, r.Name)));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("詳細をコピー", "", () => Clipboard.SetText(DetailText(r))));
    }

    private string DetailText(ProcRow r)
    {
        var s = App.Hub.Last;
        var p = s?.Processes.FirstOrDefault(x => x.Pid == r.Pids.FirstOrDefault());
        if (p == null) return r.Name;
        return $"{r.Name}\nPID: {string.Join(", ", r.Pids)}\nパス: {p.Path}\n会社: {p.Company}\nCPU: {r.CpuText}  メモリ: {r.MemText}\nコマンド: {ProcessSampler.CommandLine(p.Pid)}";
    }

    private void ShowDetails()
    {
        if (_list.SelectedItem is not ProcRow r || r.IsSection)
        {
            _detailCard.Visibility = Visibility.Collapsed;
            return;
        }
        var s = App.Hub.Last;
        var p = s?.Processes.FirstOrDefault(x => x.Pid == r.Pids.FirstOrDefault());
        _detailCard.Visibility = Visibility.Visible;
        _details.Children.Clear();
        var icon = new Image { Source = r.Icon, Width = 32, Height = 32, Margin = new Thickness(0, 0, 12, 0) };
        _details.Children.Add(B.Cols("Auto,*", icon, B.V(B.T(r.Name, "H2", 15, wrap: true), B.T(p?.Name ?? "", "Label", 12))));
        _details.Children.Add(B.Divider());
        if (p == null) return;
        var members = s!.Processes.Where(x => r.Pids.Contains(x.Pid)).ToList();
        _details.Children.Add(B.KV("CPU", r.CpuText));
        _details.Children.Add(B.KV("メモリ (専用)", r.MemText));
        _details.Children.Add(B.KV("ワーキング セット", Fmt.Bytes((ulong)members.Sum(x => (double)x.WorkingSet))));
        _details.Children.Add(B.KV("コミット サイズ", Fmt.Bytes((ulong)members.Sum(x => (double)x.Commit))));
        _details.Children.Add(B.KV("ディスク", r.DiskText));
        _details.Children.Add(B.KV("GPU", $"{r.GpuText}  ・  専用メモリ {Fmt.Bytes((ulong)members.Sum(x => (double)x.GpuMem))}"));
        _details.Children.Add(B.KV("スレッド / ハンドル", $"{members.Sum(x => x.Threads):N0} / {members.Sum(x => x.Handles):N0}"));
        _details.Children.Add(B.KV("PID", string.Join(", ", r.Pids.Take(12)) + (r.Pids.Count > 12 ? " …" : "")));
        _details.Children.Add(B.KV("親 PID", p.ParentPid.ToString()));
        _details.Children.Add(B.KV("開始", DateTime.FromFileTime(p.CreateTime).ToString("yyyy/MM/dd HH:mm:ss")));
        _details.Children.Add(B.KV("セッション", p.SessionId == 0 ? "0 (サービス)" : p.SessionId.ToString()));
        if (p.Company != null) _details.Children.Add(B.KV("発行元", p.Company));
        _details.Children.Add(B.KV("場所", p.Path ?? "(読み取れません: 保護されたプロセス)"));
        var cmd = ProcessSampler.CommandLine(p.Pid);
        if (cmd != null) _details.Children.Add(B.KV("コマンド", cmd.Length > 400 ? cmd[..400] + "…" : cmd));

        var conns = App.Hub.Conns.Where(c => r.Pids.Contains(c.Pid)).ToList();
        _details.Children.Add(B.Divider());
        _details.Children.Add(B.T($"通信 ({conns.Count(c => !c.IsListen)} 件)  ・  待ち受け {conns.Count(c => c.IsListen)} 件", "H2", 13).Margin(0, 0, 0, 6));
        foreach (var c in conns.Where(c => !c.IsListen).Take(12))
        {
            string host = Connections.NameOf(c.Remote) is { Length: > 0 } nm ? nm : c.Remote.ToString();
            string svc = Connections.Service(c.RemotePort, c.Proto);
            _details.Children.Add(B.V(
                B.T(host, "Body", 12),
                B.T($"{c.Remote}:{c.RemotePort}  {svc}  ・  {c.State}", "Label", 11)).Margin(0, 3, 0, 5));
        }
    }
}
