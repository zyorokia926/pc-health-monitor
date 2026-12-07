using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

public sealed class ConnRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Key { get; init; } = "";
    public string App { get; set; } = "";
    public ImageSource? Icon { get; set; }
    public string Host { get; set; } = "";
    public string Address { get; set; } = "";
    public string Port { get; set; } = "";
    public string Service { get; set; } = "";
    public string State { get; set; } = "";
    public string Scope { get; set; } = "";
    public string Proto { get; set; } = "";
    public string Pid { get; set; } = "";
    public Brush ScopeBrush { get; set; } = Ui.DimB;
    public void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}

/// <summary>Live connections with the app behind each, open ports, and latency to the router.</summary>
public sealed class NetworkPage : UserControl, IPage
{
    private readonly ObservableCollection<ConnRow> _active = new(), _listen = new();
    private readonly Dictionary<string, ConnRow> _cache = new();
    private readonly ContentControl _body = new();
    private readonly UIElement _activeView, _listenView, _latencyView;
    private readonly TextBox _search;
    private readonly TextBlock _summary;
    private string _tab = "active";
    private bool _showLocal;
    private readonly CheckBox _localToggle;
    private int _tick;
    private readonly LineChart _gw = new() { Color = Ui.OkC, Max = 0, AutoFloor = 10, ShowStats = true, StatsSkipZero = true, StatFormat = Ms };
    private static string Ms(double v) => v < 10 ? $"{v:0.0} ms" : $"{v:0} ms";
    private readonly LineChart _dns = new() { Color = Ui.SkyC, Max = 0, AutoFloor = 10, ShowStats = true, StatsSkipZero = true, StatFormat = Ms };
    private readonly TextBlock _gwTop = B.T("", "Label", 11), _dnsTop = B.T("", "Label", 11);
    private readonly StackPanel _latStats = new();

    public string Title => "ネットワーク";
    public string Subtitle => "どのアプリがどこと通信しているか・外から受け付けているポート・回線の応答";

    private static DataTemplate AppCell() => (DataTemplate)XamlReader.Parse(
        "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><StackPanel Orientation='Horizontal' Height='28'>" +
        "<Image Source='{Binding Icon}' Width='16' Height='16' Margin='4,0,8,0' VerticalAlignment='Center'/>" +
        "<TextBlock Text='{Binding App}' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/></StackPanel></DataTemplate>");

    private static DataTemplate ColoredCell(string text, string brush) => (DataTemplate)XamlReader.Parse(
        "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
        $"<TextBlock Text='{{Binding {text}}}' Foreground='{{Binding {brush}}}' VerticalAlignment='Center'/></DataTemplate>");

    private static DataTemplate PlainCell(string text) => (DataTemplate)XamlReader.Parse(
        "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
        $"<TextBlock Text='{{Binding {text}}}' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/></DataTemplate>");

    private static ListView Table(ObservableCollection<ConnRow> source, params (string Header, double Width, object Cell)[] cols)
    {
        var view = new GridView { ColumnHeaderContainerStyle = B.S("GridHeader") };
        foreach (var (h, w, cell) in cols)
        {
            var c = new GridViewColumn { Header = h, Width = w };
            c.CellTemplate = cell as DataTemplate ?? PlainCell((string)cell);
            view.Columns.Add(c);
        }
        return new ListView { Style = B.S("GridList"), View = view, ItemsSource = source, ItemContainerStyle = B.S("GridRow") };
    }

    public NetworkPage()
    {
        var activeList = Table(_active, ("アプリ", 230, AppCell()), ("相手", 250, "Host"), ("相手のアドレス", 200, "Address"), ("ポート", 64, "Port"),
            ("サービス", 150, "Service"), ("状態", 100, "State"), ("相手の場所", 120, ColoredCell("Scope", "ScopeBrush")), ("PID", 64, "Pid"));
        var listenList = Table(_listen, ("アプリ", 240, AppCell()), ("受け付けるアドレス", 220, "Address"), ("ポート", 70, "Port"), ("プロトコル", 80, "Proto"),
            ("サービス", 200, "Service"), ("公開範囲", 200, ColoredCell("Scope", "ScopeBrush")), ("PID", 64, "Pid"));
        _activeView = new Border { Style = B.S("CardBorder"), Padding = new Thickness(0), Child = activeList, ClipToBounds = true };
        var note = B.T("「すべてのネットワーク」のポートは、ファイアウォールが許可していれば同じネットワークの他の機器から接続できます。心当たりのないアプリがあれば確認してください。", "Label", 12, wrap: true);
        _listenView = B.Rows("Auto,*", note.Margin(2, 0, 0, 10), new Border { Style = B.S("CardBorder"), Padding = new Thickness(0), Child = listenList, ClipToBounds = true });

        _latencyView = B.Scroll(B.V(
            B.Card(B.V(B.Cols("*,Auto", B.T("ルーターまでの応答時間", "H2"), _gwTop), Framed(_gw, 160), new StatStrip(Ms).Track(_gw, StatStrip.Recent))).Margin(0, 0, 0, 12),
            B.Card(B.V(B.Cols("*,Auto", B.T("DNS サーバーまでの応答時間", "H2"), _dnsTop), Framed(_dns, 160), new StatStrip(Ms).Track(_dns, StatStrip.Recent))).Margin(0, 0, 0, 12),
            B.Card(_latStats)));

        var tabs = B.H(
            Tab("active", "通信中"),
            Tab("listen", "待ち受けポート"),
            Tab("latency", "回線の応答"));
        _localToggle = new CheckBox { Style = B.S("Chip"), Content = "PC 内の通信も表示", Margin = new Thickness(12, 0, 0, 0), ToolTip = "アプリ同士がこのPCの中だけで行う通信 (127.0.0.1) も一覧に出します" };
        RoutedEventHandler localChanged = (_, _) => { _showLocal = _localToggle.IsChecked == true; Refresh(true); };
        _localToggle.Checked += localChanged; _localToggle.Unchecked += localChanged;
        tabs.Children.Add(_localToggle);
        _search = new TextBox { Style = B.S("Search"), Tag = "アプリ・相手・ポートで絞り込み", Width = 300 };
        _search.TextChanged += (_, _) => Refresh(true);
        _summary = B.T("", "Label", 12).With(t => t.VerticalAlignment = VerticalAlignment.Center);
        var bar = B.Cols("Auto,*,Auto", tabs, _summary.Margin(16, 0, 0, 0), _search);
        bar.Margin = new Thickness(0, 0, 0, 12);
        _body.Content = _activeView;
        Content = B.Rows("Auto,*", bar, _body);
    }

    private static UIElement Framed(LineChart c, double h)
    {
        c.Height = h;
        return new Border { Child = c, BorderBrush = B.Br("Edge"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), ClipToBounds = true, Margin = new Thickness(0, 10, 0, 0), Background = Ui.ChartWellB };
    }

    private RadioButton Tab(string key, string text)
    {
        var rb = new RadioButton { Style = B.S("Chip"), Content = text, GroupName = "nettab", IsChecked = key == _tab };
        rb.Checked += (_, _) =>
        {
            _tab = key;
            _body.Content = key == "active" ? _activeView : key == "listen" ? _listenView : _latencyView;
            _search.Visibility = key == "latency" ? Visibility.Collapsed : Visibility.Visible;
            Refresh(true);
        };
        return rb;
    }

    public void OnSlow() { }

    public void OnTick()
    {
        if (_tab == "latency") UpdateLatency();
        if (_tick++ % 3 == 0) Refresh(false);
    }

    private void UpdateLatency()
    {
        var hub = App.Hub;
        int n = Math.Max(60, App.Settings.ChartSeconds);
        _gw.Capacity = _dns.Capacity = n;
        _gw.Values = hub.LatencyGateway.Take(n);
        _dns.Values = hub.LatencyDns.Take(n);
        _gwTop.Text = $"{hub.GatewayIp}  ・  今 {hub.LatencyGateway.Last:0} ms  ・  目盛り {_gw.UsedMax:0} ms";
        _dnsTop.Text = $"{hub.DnsIp}  ・  今 {hub.LatencyDns.Last:0} ms  ・  目盛り {_dns.UsedMax:0} ms";
        _latStats.Children.Clear();
        _latStats.Children.Add(B.T("接続の状態", "H2").Margin(0, 0, 0, 8));
        double loss = hub.PingsSent == 0 ? 0 : hub.PingsLost * 100.0 / hub.PingsSent;
        var net = LanScanner.PrimaryNetwork();
        _latStats.Children.Add(B.KV("使っているアダプター", net?.Nic ?? "なし"));
        _latStats.Children.Add(B.KV("このPCのアドレス", net != null ? $"{net.Value.Ip}/{net.Value.Prefix}" : "—"));
        _latStats.Children.Add(B.KV("ルーター", hub.GatewayIp ?? "—"));
        _latStats.Children.Add(B.KV("DNS サーバー", hub.DnsIp ?? "—"));
        _latStats.Children.Add(B.KV("応答がなかった割合", $"{loss:0.0}%  ({hub.PingsLost} / {hub.PingsSent})", loss > 2 ? Ui.WarnB : Ui.OkB));
        var last = hub.LatencyGateway.Take(30);
        double jitter = last.Length > 2 ? last.Zip(last.Skip(1), (a, b) => Math.Abs(a - b)).Average() : 0;
        _latStats.Children.Add(B.KV("ゆらぎ (ジッター)", $"{jitter:0.0} ms", jitter > 10 ? Ui.WarnB : Ui.OkB));
        _latStats.Children.Add(B.T("ルーターまでが 5ms を超える・ゆらぎが大きい場合は、Wi-Fi の電波や LAN ケーブル・ルーターの負荷を疑ってください。", "Label", 12, wrap: true).Margin(0, 10, 0, 0));
    }

    private void Refresh(bool force)
    {
        if (_tab == "latency") return;
        var hub = App.Hub;
        var procs = hub.Last?.Processes.ToDictionary(p => p.Pid) ?? new();
        string q = _search.Text.Trim();
        var want = new List<ConnRow>();
        bool listen = _tab == "listen";
        foreach (var c in hub.Conns.Where(c => c.IsListen == listen))
        {
            if (!listen && (c.State == "時間待ち" && c.Pid == 0)) continue;
            if (!listen && !_showLocal && IPAddress.IsLoopback(c.Remote)) continue;
            var key = c.Key;
            if (!_cache.TryGetValue(key, out var r)) _cache[key] = r = new ConnRow { Key = key };
            procs.TryGetValue(c.Pid, out var p);
            r.App = c.Pid == 0 ? "システム" : p != null ? (p.Description ?? p.Name) : $"PID {c.Pid}";
            r.Icon = p?.Icon;
            r.Proto = c.Proto;
            r.Pid = c.Pid.ToString();
            r.State = c.State;
            if (listen)
            {
                r.Address = c.Local.ToString();
                r.Port = c.LocalPort.ToString();
                r.Service = Connections.Service(c.LocalPort, c.Proto);
                bool any = c.Local.Equals(IPAddress.Any) || c.Local.Equals(IPAddress.IPv6Any);
                bool loop = IPAddress.IsLoopback(c.Local);
                r.Scope = loop ? "このPCのみ" : any ? "すべてのネットワーク" : "特定のネットワーク";
                r.ScopeBrush = loop ? Ui.OkB : any ? Ui.WarnB : Ui.InfoB;
            }
            else
            {
                var name = Connections.NameOf(c.Remote);
                r.Host = name is { Length: > 0 } ? name
                    : Connections.IsPrivate(c.Remote) ? "LAN の機器"
                    : name == null ? "(名前を調べています)" : "(名前の登録なし)";
                r.Address = c.Remote.ToString();
                r.Port = c.RemotePort.ToString();
                r.Service = Connections.Service(c.RemotePort, c.Proto);
                bool lan = Connections.IsPrivate(c.Remote);
                r.Scope = IPAddress.IsLoopback(c.Remote) ? "このPC内" : lan ? "家の中 (LAN)" : "インターネット";
                r.ScopeBrush = IPAddress.IsLoopback(c.Remote) ? Ui.DimB : lan ? Ui.OkB : Ui.InfoB;
            }
            if (q.Length > 0 && !($"{r.App} {r.Host} {r.Address} {r.Port} {r.Service}").Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
            r.Changed();
            want.Add(r);
        }
        want = want.OrderBy(r => r.Scope == "インターネット" ? 0 : r.Scope == "家の中 (LAN)" ? 1 : 2).ThenBy(r => r.App,StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Host).ThenBy(r => r.Port).Distinct().ToList(); // the same connection can be listed twice
        var target = listen ? _listen : _active;
        for (int i = 0; i < want.Count; i++)
        {
            if (i < target.Count && ReferenceEquals(target[i], want[i])) continue;
            int at = target.IndexOf(want[i]);
            if (at >= 0) target.Move(at, i); else target.Insert(i, want[i]);
        }
        while (target.Count > want.Count) target.RemoveAt(target.Count - 1);

        var all = hub.Conns;
        int est = all.Count(c => c.State == "接続中");
        int apps = all.Where(c => c.State == "接続中").Select(c => c.Pid).Distinct().Count();
        int open = all.Count(c => c.IsListen && (c.Local.Equals(IPAddress.Any) || c.Local.Equals(IPAddress.IPv6Any)));
        _summary.Text = $"接続中 {est} 件 ({apps} アプリ)  ・  外部に開いているポート {open}";
        if (_cache.Count > 4000) _cache.Clear();
    }
}
