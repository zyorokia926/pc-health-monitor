using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>Every device on the home network, with names, makers, kinds and history.</summary>
public sealed class LanPage : UserControl, IPage
{
    private readonly WrapPanel _cards = new();
    private readonly StackPanel _details = new();
    private readonly Border _detailCard;
    private readonly TextBlock _status;
    private readonly BarMeter _progress;
    private readonly Button _scanBtn, _ouiBtn;
    private string? _selected;
    private string _filter = "space";
    private readonly LanSpace3D _space = new();
    private readonly Grid _spaceBox = new();
    private ScrollViewer _list = null!;
    private DateTime _lastBuild;
    private bool _pending;

    public string Title => "つながっている機器";
    public string Subtitle => "このPCと同じネットワーク (家の Wi-Fi や LAN) にいる機器の一覧";

    public LanPage()
    {
        _scanBtn = B.Btn("今すぐ調べる", async () => await App.Hub.ScanLan(), "PrimaryBtn", "");
        _ouiBtn = B.Btn("メーカー名を表示できるようにする", async () => await GetOui(), "Btn", "");
        _ouiBtn.ToolTip = "IEEE (機器メーカーの番号を管理する団体) の公開リスト oui.csv を一度だけダウンロードします (約 3MB)";
        _progress = new BarMeter { Height = 6, Width = 160, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, StartColor = Ui.CyanC, EndColor = Ui.PinkC };
        _status = B.T("", "Label", 12).With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(14, 0, 0, 0); });
        var chips = B.H(Chip("space", "3D で見る"), Chip("all", "すべて"), Chip("online", "オンライン"), Chip("new", "新しい機器"), Chip("history", "来た・帰った記録"));
        var bar = B.Cols("Auto,Auto,*,Auto,Auto", _scanBtn, _progress, _status, chips.Margin(0, 0, 10, 0), _ouiBtn);
        bar.Margin = new Thickness(0, 0, 0, 14);

        _detailCard = B.Card(B.Scroll(_details), 18).Margin(12, 0, 0, 0);
        _detailCard.Width = 340;
        _detailCard.Visibility = Visibility.Collapsed;
        // 3D view: the space itself plus a short how-to in the corner
        _spaceBox.Children.Add(_space);
        _spaceBox.Children.Add(B.T("ドラッグで回転・傾き  ・  ホイールで拡大・縮小  ・  機器をクリックで詳細  ・  ダブルクリックで元の視点", "Label", 11.5).With(t =>
        {
            t.HorizontalAlignment = HorizontalAlignment.Right; t.VerticalAlignment = VerticalAlignment.Bottom; t.Margin = new Thickness(0, 0, 14, 12); t.IsHitTestVisible = false;
        }));
        System.Windows.Automation.AutomationProperties.SetName(_space, "機器の 3D 表示");
        _space.DeviceClicked += mac => { _selected = mac; ShowDetails(); };
        _space.EmptyClicked += CloseDetails;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && _selected != null) { CloseDetails(); e.Handled = true; } };
        _list = B.Scroll(_cards);
        var host = new Grid();
        host.Children.Add(_list);
        host.Children.Add(_spaceBox);
        Content = B.Rows("Auto,*", bar, B.Cols("*,Auto", host, _detailCard));
    }

    private void BuildHistory()
    {
        var ev = App.Hub.Presence.Events;
        var ja = new System.Globalization.CultureInfo("ja-JP");
        var panel = new StackPanel { Margin = new Thickness(0, 0, 12, 0), Width = Math.Max(480, _cards.ActualWidth - 16) };
        panel.Children.Add(B.T("1分ごとに家の LAN の機器に問い合わせ、つながった時刻と、5分以上いなくなった時刻を記録しています。", "Label", 12, wrap: true).Margin(0, 0, 0, 10));
        DateTime? day = null;
        foreach (var e in ev.Take(300))
        {
            if (day != e.Time.Date)
            {
                day = e.Time.Date;
                panel.Children.Add(B.T(e.Time.ToString("M月d日 (ddd)", ja), "H2", 14).Margin(0, 10, 0, 4));
            }
            var name = App.Hub.Lan.Devices.FirstOrDefault(x => x.Mac == e.Mac)?.DisplayName ?? e.Name;
            panel.Children.Add(B.Cols("70,Auto,*,Auto",
                B.T(e.Time.ToString("H:mm"), "Body", 12.5),
                B.Pill(e.Arrived ? "来た" : "帰った", e.Arrived ? Ui.OkB : Ui.DimB, 11).Margin(0, 0, 10, 0),
                B.T(name, "Body", 12.5),
                B.T(e.Ip, "Label", 12)).Margin(0, 2, 0, 2));
        }
        if (ev.Count == 0) panel.Children.Add(B.T("まだ記録はありません。機器がつながったり離れたりすると、ここに出ます。", "Label", 13));
        _cards.Children.Add(panel);
    }

    private RadioButton Chip(string key, string text)
    {
        var rb = new RadioButton { Style = B.S("Chip"), Content = text, GroupName = "lanfilter", IsChecked = key == _filter };
        rb.Checked += (_, _) => { _filter = key; Build(); };
        return rb;
    }

    private async Task GetOui()
    {
        _ouiBtn.IsEnabled = false;
        _status.Text = "メーカーのリストを取得しています…";
        bool ok = await App.Hub.Lan.DownloadOui();
        _status.Text = ok ? "メーカー名を表示できるようになりました" : "取得できませんでした。インターネット接続を確認してください";
        _ouiBtn.IsEnabled = true;
        Build();
    }

    public void OnTick()
    {
        var lan = App.Hub.Lan;
        _progress.Value = lan.IsScanning ? lan.Progress : 0;
        _progress.Visibility = lan.IsScanning ? Visibility.Visible : Visibility.Collapsed;
        _scanBtn.IsEnabled = !lan.IsScanning;
        _ouiBtn.Visibility = lan.HasOui ? Visibility.Collapsed : Visibility.Visible;
        _space.Scanning = lan.IsScanning;
        _space.Progress = lan.Progress;
        if (_pending && DateTime.Now - _lastBuild > BuildGap) Build();
    }

    /// <summary>The 3D view is cheap to update, so devices appear there one by one while a scan runs.</summary>
    private TimeSpan BuildGap => TimeSpan.FromMilliseconds(_filter == "space" ? 200 : 600);

    public void OnSlow()
    {
        _space.Scanning = App.Hub.Lan.IsScanning;
        _space.Progress = App.Hub.Lan.Progress;
        if (DateTime.Now - _lastBuild < BuildGap)
        {
            if (!_pending) { _pending = true; _ = Dispatcher.BeginInvoke(async () => { await Task.Delay(BuildGap); if (_pending) Build(); }); }
            return;
        }
        Build();
    }

    private void Build()
    {
        _pending = false;
        _lastBuild = DateTime.Now;
        var lan = App.Hub.Lan;
        var all = lan.Devices;
        int online = all.Count(d => d.Online);
        _status.Text = lan.IsScanning ? $"{(lan.Subnet.Length > 0 ? lan.Subnet : "ネットワーク")} を調べています… {lan.Progress * 100:0}%"
            : lan.LastScan is DateTime t ? $"{lan.Subnet}  ・  オンライン {online} 台 / 記録 {all.Count} 台  ・  {t:HH:mm} に確認 (自動: {App.Settings.LanScanMinutes} 分ごと)"
            : "まだ調べていません";
        var list = all.Where(d => _filter switch { "online" => d.Online, "new" => IsRecent(d, all), _ => true })
            .OrderByDescending(d => d.IsSelf).ThenByDescending(d => d.IsGateway).ThenByDescending(d => d.Online)
            .ThenBy(d => IpKey(d.Ip)).ToList();
        _cards.Children.Clear();
        bool space = _filter == "space";
        _spaceBox.Visibility = space ? Visibility.Visible : Visibility.Collapsed;
        _list.Visibility = space ? Visibility.Collapsed : Visibility.Visible;
        if (space)
        {
            _space.Selected = _selected;
            _space.Subnet = lan.Subnet;
            _space.SetDevices(all);
            ShowDetails();
            return;
        }
        if (_filter == "history") { BuildHistory(); ShowDetails(); return; }
        foreach (var d in list) _cards.Children.Add(Card(d));
        if (list.Count == 0) _cards.Children.Add(B.T(lan.IsScanning ? "調べています…" : "機器が見つかっていません。「今すぐ調べる」を押してください。", "Label", 13).Margin(4, 10, 0, 0));
        ShowDetails();
    }

    /// <summary>New = appeared after the very first scan (devices of the first scan are the baseline, not "new").</summary>
    internal static bool IsRecent(LanDevice d, IReadOnlyCollection<LanDevice> all)
    {
        if (d.IsSelf) return false;
        if (d.IsNew) return true;
        if (all.Count == 0 || DateTime.Now - d.FirstSeen > TimeSpan.FromDays(1)) return false;
        var baseline = all.Min(x => x.FirstSeen);
        return d.FirstSeen - baseline > TimeSpan.FromMinutes(10);
    }

    private static long IpKey(string ip) =>
        System.Net.IPAddress.TryParse(ip, out var a) ? a.GetAddressBytes().Aggregate(0L, (acc, b) => acc * 256 + b) : long.MaxValue;

    internal static Color TypeColor(string type) => type switch
    {
        "このPC" => Ui.CyanC,
        "ルーター" or "ネットワーク機器" => Ui.OkC,
        "スマートフォン" or "スマホ・タブレット (推定)" or "iPhone / iPad" or "タブレット" => Ui.VioletC,
        "パソコン" or "ノートPC" => Ui.SkyC,
        "テレビ" or "メディア機器" or "ゲーム機" => Ui.PinkC,
        "プリンター" or "NAS" => Ui.YellowC,
        "スマートスピーカー" or "スマート家電" or "カメラ" => Ui.OrangeC,
        _ => Ui.DimC,
    };

    private Border Card(LanDevice d)
    {
        var c = TypeColor(d.Type);
        var iconBg = new Border
        {
            Width = 42, Height = 42, CornerRadius = new CornerRadius(12),
            Background = new LinearGradientBrush(Color.FromArgb(70, c.R, c.G, c.B), Color.FromArgb(25, c.R, c.G, c.B), 45),
            Child = B.Icon(d.Glyph, 20, new SolidColorBrush(c)).With(t => t.HorizontalAlignment = HorizontalAlignment.Center),
            Margin = new Thickness(0, 0, 12, 0),
        };
        var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = d.Online ? Ui.OkB : B.Br("Faint"), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        var badges = B.H();
        if (IsRecent(d, App.Hub.Lan.Devices)) badges.Children.Add(B.Pill("NEW", Ui.WarnB, 10).Margin(0, 0, 4, 0));
        badges.Children.Add(B.Pill(d.Type, new SolidColorBrush(c), 10));
        var head = B.Cols("Auto,*", iconBg, B.V(B.T(d.DisplayName, "Body", 13.5, bold: true), badges.Margin(0, 4, 0, 0)));
        var ipLine = B.H(dot, B.T(d.Online ? d.Ip : App.Hub.Lan.LastScan == null ? $"{d.Ip} (確認中)" : $"{d.Ip} (オフライン)", "Label", 12));
        var meta = B.T(d.Vendor ?? (d.RandomMac ? "ランダム MAC (プライバシー保護)" : d.Mac), "Label", 11.5);
        var ping = B.T(d.PingMs is double p ? $"{p:0} ms" : d.Online ? "ping 応答なし" : $"最後: {Fmt.Ago(d.LastSeen)}", "Label", 11.5).With(t => t.HorizontalAlignment = HorizontalAlignment.Right);
        bool sel = d.Mac == _selected;
        var card = new Border
        {
            Width = 272,
            Margin = new Thickness(0, 0, 12, 12),
            Padding = new Thickness(14, 13, 14, 12),
            CornerRadius = new CornerRadius(20),
            Background = sel ? B.Br("LensFill") : B.Br("CardFill"),
            BorderBrush = sel ? new SolidColorBrush(c) : B.Br("CardEdge"),
            BorderThickness = new Thickness(1),
            Opacity = d.Online ? 1 : 0.55,
            Cursor = Cursors.Hand,
            Child = B.V(head, B.Cols("*,Auto", ipLine, ping).Margin(0, 10, 0, 0), meta.Margin(0, 3, 0, 0)),
        };
        card.MouseLeftButtonUp += (_, _) => { _selected = d.Mac; Build(); };
        return card;
    }

    /// <summary>Hides the details panel and clears the selection (× button, Esc, or a click on empty space in 3D).</summary>
    private void CloseDetails()
    {
        _selected = null;
        _space.Selected = null;
        ShowDetails();
        if (_filter != "space") Build();
    }

    private void ShowDetails()
    {
        var d = App.Hub.Lan.Devices.FirstOrDefault(x => x.Mac == _selected);
        if (d == null) { _detailCard.Visibility = Visibility.Collapsed; return; }
        _detailCard.Visibility = Visibility.Visible;
        _details.Children.Clear();
        var c = TypeColor(d.Type);
        var close = new Button { Style = B.S("GhostBtn"), Content = B.Icon("", 12), Padding = new Thickness(8, 6, 8, 6), ToolTip = Loc.T("閉じる"), VerticalAlignment = VerticalAlignment.Top };
        System.Windows.Automation.AutomationProperties.SetName(close, "詳細を閉じる");
        close.Click += (_, _) => CloseDetails();
        _details.Children.Add(B.Cols("Auto,*,Auto", B.Icon(d.Glyph, 26, new SolidColorBrush(c)).Margin(0, 0, 12, 0), B.V(B.T(d.DisplayName, "H2", 16, wrap: true), B.T(d.Type, "Label", 12)), close));
        _details.Children.Add(B.Divider());

        var label = new TextBox { Style = B.S("Field"), Text = d.Label ?? "", Margin = new Thickness(0, 0, 8, 0) };
        var save = B.Btn("保存", () => App.Hub.Lan.SetLabel(d.Mac, label.Text), "Btn");
        _details.Children.Add(B.T("自分でつける名前", "Label", 11.5).Margin(0, 0, 0, 4));
        _details.Children.Add(B.Cols("*,Auto", label, save).Margin(0, 0, 0, 12));

        _details.Children.Add(B.KV("状態", d.Online ? $"オンライン{(d.PingMs is double p ? $" ・ 応答 {p:0} ms" : "")}" : $"オフライン (最後に見た: {d.LastSeen:MM/dd HH:mm})", d.Online ? Ui.OkB : Ui.DimB));
        _details.Children.Add(B.KV("IP アドレス", d.Ip));
        _details.Children.Add(B.KV("MAC アドレス", d.Mac + (d.RandomMac ? "\n(ランダム: スマホ等がプライバシー保護のため使う番号)" : "")));
        _details.Children.Add(B.KV("メーカー", d.Vendor ?? (App.Hub.Lan.HasOui ? "不明" : "(メーカーのリスト未取得)")));
        if (d.DnsName != null) _details.Children.Add(B.KV("DNS 名", d.DnsName));
        if (d.NetbiosName != null) _details.Children.Add(B.KV("NetBIOS 名", d.NetbiosName));
        if (d.MdnsName != null) _details.Children.Add(B.KV("mDNS 名", d.MdnsName));
        if (d.UpnpName != null) _details.Children.Add(B.KV("UPnP の名前", d.UpnpName));
        if (d.UpnpMaker != null || d.UpnpModel != null) _details.Children.Add(B.KV("UPnP の機種", $"{d.UpnpMaker} {d.UpnpModel}".Trim()));
        if (d.UpnpType != null) _details.Children.Add(B.KV("UPnP の種類", d.UpnpType));
        _details.Children.Add(B.KV("初めて見た", d.FirstSeen.ToString("yyyy/MM/dd HH:mm")));
        _details.Children.Add(B.KV("最後に見た", d.LastSeen.ToString("yyyy/MM/dd HH:mm")));

        _details.Children.Add(B.Divider());
        _details.Children.Add(B.T("開いているポート", "H2", 13).Margin(0, 0, 0, 6));
        if (d.PortsChecked)
        {
            if (d.OpenPorts.Count == 0) _details.Children.Add(B.T("よく使われるポートはすべて閉じていました", "Label", 12));
            foreach (var port in d.OpenPorts)
            {
                string svc = Connections.Service(port) is { Length: > 0 } s ? s : port == 62078 ? "iPhone / iPad の同期" : port == 548 ? "Mac のファイル共有" : port == 32400 ? "Plex" : "—";
                bool risky = port is 23 or 21 or 3389 or 5900;
                _details.Children.Add(risky ? B.KV(port.ToString(), svc + "  ⚠", Ui.WarnB) : B.KV(port.ToString(), svc));
            }
            if (d.OpenPorts.Any(p => p is 23 or 21 or 3389 or 5900))
                _details.Children.Add(B.T("⚠ 暗号化されない古い管理用の入口 (Telnet / FTP) や遠隔操作の入口が開いています。使っていなければ機器の設定で無効にし、ファームウェアを最新にしてください。", "Label", 11.5, Ui.WarnB, wrap: true).Margin(0, 6, 0, 0));
        }
        else _details.Children.Add(B.T("この機器が何をしているか、よく使われる 24 個のポートが開いているかを確かめます。", "Label", 12, wrap: true));
        var check = B.Btn(d.PortsChecked ? "もう一度調べる" : "詳しく調べる", async () => { await App.Hub.Lan.CheckPorts(d); }, "Btn", "");
        _details.Children.Add(check.Margin(0, 8, 0, 0).With(b => b.HorizontalAlignment = HorizontalAlignment.Left));

        if (!d.IsSelf)
        {
            _details.Children.Add(B.Divider());
            _details.Children.Add(B.T("Wake-on-LAN", "H2", 13).Margin(0, 0, 0, 4));
            _details.Children.Add(B.T("電源の切れた PC などを LAN 越しに起こす合図 (マジックパケット) を送ります。起こされる側の BIOS と LAN の設定で Wake-on-LAN が有効になっている必要があります。", "Label", 11.5, wrap: true));
            var wolMsg = B.T("", "Label", 12, wrap: true);
            _details.Children.Add(B.Btn("起動の合図を送る", () =>
            {
                try { int n = LanPresence.Wake(d.Mac, d.Ip); wolMsg.Text = $"{DateTime.Now:H:mm:ss} に合図を {n} 回送りました"; wolMsg.Foreground = Ui.OkB; }
                catch (Exception ex) { wolMsg.Text = "送れませんでした: " + ex.Message; wolMsg.Foreground = Ui.WarnB; }
            }, "Btn", "").Margin(0, 8, 0, 4).With(b => b.HorizontalAlignment = HorizontalAlignment.Left));
            _details.Children.Add(wolMsg);
            var mine = App.Hub.Presence.Events.Where(e => e.Mac == d.Mac).Take(12).ToList();
            _details.Children.Add(B.Divider());
            _details.Children.Add(B.T("来た・帰った記録", "H2", 13).Margin(0, 0, 0, 4));
            foreach (var e in mine)
                _details.Children.Add(B.KV(e.Time.ToString("M/d (ddd) H:mm", new System.Globalization.CultureInfo("ja-JP")), e.Arrived ? "来た (つながった)" : "帰った (いなくなった)", e.Arrived ? Ui.OkB : Ui.DimB));
            if (mine.Count == 0) _details.Children.Add(B.T("まだ記録はありません (1分ごとに確かめています)", "Label", 12));
        }

        if (!d.IsSelf && !d.IsGateway)
        {
            _details.Children.Add(B.Divider());
            var forget = B.Btn("この機器の記録を消す", () => { App.Hub.Lan.Forget(d.Mac); _selected = null; }, "GhostBtn", "");
            _details.Children.Add(forget.With(b => b.HorizontalAlignment = HorizontalAlignment.Left));
        }
    }
}
