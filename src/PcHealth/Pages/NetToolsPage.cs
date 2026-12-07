using System.Globalization;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>Data use per app, speed test, countries, outages, Wi-Fi and blocking apps.</summary>
public sealed class NetToolsPage : UserControl, IPage
{
    public string Title => "回線・安全";
    public string Subtitle => "アプリごとの通信量・速度テスト・接続先の国・回線が切れた記録・Wi-Fi・通信の停止";

    private readonly Border _host = new();
    private string _tab = "usage";
    private readonly Dictionary<string, Func<UIElement>> _tabs;
    private CancellationTokenSource? _speedCts;
    private DateTime _lastRender = DateTime.MinValue;

    public NetToolsPage()
    {
        _tabs = new()
        {
            ["usage"] = UsageTab,
            ["speed"] = SpeedTab,
            ["country"] = CountryTab,
            ["outage"] = OutageTab,
            ["wifi"] = WifiTab,
            ["block"] = BlockTab,
        };
        var chips = B.H();
        foreach (var (label, key) in new[] { ("アプリごとの通信量", "usage"), ("速度テスト", "speed"), ("接続先の国", "country"), ("切れた記録", "outage"), ("Wi-Fi", "wifi"), ("止めているアプリ", "block") })
        {
            var rb = new RadioButton { Style = B.S("Chip"), Content = label, GroupName = "nettab", IsChecked = key == _tab };
            System.Windows.Automation.AutomationProperties.SetName(rb, label);
            rb.Checked += (_, _) => { _tab = key; Render(); };
            chips.Children.Add(rb);
        }
        Content = B.Rows("Auto,*", chips.Margin(0, 0, 0, 12), B.Scroll(_host));
        Render();
    }

    private void Render()
    {
        _lastRender = DateTime.Now;
        _host.Child = _tabs[_tab]();
    }

    private static string Mb(long bytes) => bytes >= 1e9 ? $"{bytes / 1e9:0.00} GB" : $"{bytes / 1e6:0.0} MB";

    // ---------------- usage

    private UIElement UsageTab()
    {
        var hub = App.Hub;
        var s = App.Settings;
        var list = new StackPanel();
        var refresh = B.Btn("今すぐ更新", async () => { list.Children.Insert(0, B.T("Windows に問い合わせています…", "Label", 12)); await hub.RefreshUsage(); Render(); }, "GhostBtn", "");
        double today = hub.UsageToday.Sum(a => a.Total), month = hub.UsageMonth.Sum(a => a.Total);
        var head = B.Uniform(3,
            B.Card(B.V(B.T("今日の合計", "Label", 12), B.T(Mb((long)today), "Big", 24, new SolidColorBrush(Ui.SkyC)))).Margin(0, 0, 12, 12),
            B.Card(B.V(B.T("今月の合計", "Label", 12), B.T(Mb((long)month), "Big", 24, new SolidColorBrush(Ui.VioletC)))).Margin(0, 0, 12, 12),
            B.Card(B.V(B.T("最終更新", "Label", 12), B.T(hub.UsageTime?.ToString("H:mm") ?? "まだ", "Big", 24), refresh.Margin(0, 6, 0, 0))).Margin(0, 0, 12, 12));

        TextBox Field(double v) => new() { Style = B.S("Field"), Width = 80, Text = v > 0 ? (v / 1000).ToString("0.##", CultureInfo.InvariantCulture) : "" };
        var day = Field(s.DailyDataLimitMb);
        var app = Field(s.AppDailyLimitMb);
        System.Windows.Automation.AutomationProperties.SetName(day, "1日の上限");
        System.Windows.Automation.AutomationProperties.SetName(app, "アプリごとの上限");
        var msg = B.T("", "Label", 12).Margin(10, 0, 0, 0);
        void Save()
        {
            double P(TextBox t) => double.TryParse(t.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v * 1000 : 0;
            s.DailyDataLimitMb = P(day);
            s.AppDailyLimitMb = P(app);
            s.Save();
            msg.Text = "保存しました";
            msg.Foreground = Ui.OkB;
        }
        var limits = B.Card(B.V(B.T("使いすぎの警告", "H2", 14),
            B.H(B.T("1日の合計が", "Body", 13).With(t => t.VerticalAlignment = VerticalAlignment.Center), day.Margin(8, 0, 6, 0), B.T("GB を超えたら", "Body", 13).With(t => t.VerticalAlignment = VerticalAlignment.Center),
                B.T("  ・  1つのアプリが", "Body", 13).With(t => t.VerticalAlignment = VerticalAlignment.Center), app.Margin(8, 0, 6, 0), B.T("GB を超えたら知らせる", "Body", 13).With(t => t.VerticalAlignment = VerticalAlignment.Center),
                B.Btn("保存", Save, "Btn").Margin(12, 0, 0, 0), msg.With(t => t.VerticalAlignment = VerticalAlignment.Center)).Margin(0, 8, 0, 0),
            B.T("空欄にすると警告しません。テザリングや容量制限のある回線で役立ちます。", "Label", 11.5).Margin(0, 6, 0, 0))).Margin(0, 0, 12, 12);

        var month_ = hub.UsageMonth.ToDictionary(a => a.Name);
        var names = hub.UsageToday.Select(a => a.Name).Concat(hub.UsageMonth.Select(a => a.Name)).Distinct()
            .OrderByDescending(n => hub.UsageToday.FirstOrDefault(a => a.Name == n)?.Total ?? 0).ThenByDescending(n => month_.GetValueOrDefault(n)?.Total ?? 0).Take(40).ToList();
        long max = Math.Max(1, hub.UsageToday.Select(a => a.Total).DefaultIfEmpty(0).Max());
        list.Children.Add(B.Cols("*,110,110,110", B.T("アプリ", "Label", 11.5), B.T("今日 受信", "Label", 11.5).With(t => t.TextAlignment = TextAlignment.Right),
            B.T("今日 送信", "Label", 11.5).With(t => t.TextAlignment = TextAlignment.Right), B.T("今月の合計", "Label", 11.5).With(t => t.TextAlignment = TextAlignment.Right)));
        list.Children.Add(B.Divider().Margin(0, 6, 0, 4));
        foreach (var n in names)
        {
            var t = hub.UsageToday.FirstOrDefault(a => a.Name == n);
            var m = month_.GetValueOrDefault(n);
            list.Children.Add(B.Cols("*,110,110,110",
                B.V(B.T(n, "Body", 12.5), new BarMeter { Height = 4, Value = (t?.Total ?? 0) / (double)max, StartColor = Ui.SkyC, EndColor = Ui.VioletC, Margin = new Thickness(0, 3, 12, 0) }),
                B.T(t != null ? Mb(t.Down) : "—", "Body", 12.5).With(x => x.TextAlignment = TextAlignment.Right),
                B.T(t != null ? Mb(t.Up) : "—", "Body", 12.5).With(x => x.TextAlignment = TextAlignment.Right),
                B.T(m != null ? Mb(m.Total) : "—", "Body", 12.5).With(x => x.TextAlignment = TextAlignment.Right)).Margin(0, 4, 0, 4));
        }
        if (names.Count == 0) list.Children.Add(B.T(hub.UsageTime == null ? "起動して 20 秒ほどで Windows から読み取ります…" : "記録がありません", "Label", 12));
        return B.V(head, limits, B.Card(B.V(B.T("アプリごと", "H2", 14), B.T("Windows が数えている通信量です (設定 → ネットワーク → データ使用状況 と同じ)。10 分ごとに更新します。", "Label", 11.5, wrap: true).Margin(0, 4, 0, 8), list)).Margin(0, 0, 12, 12));
    }

    // ---------------- speed test

    private UIElement SpeedTab()
    {
        var down = B.T("—", "Big", 34, new SolidColorBrush(Ui.SkyC));
        var up = B.T("—", "Big", 34, new SolidColorBrush(Ui.VioletC));
        var ping = B.T("—", "Big", 34, new SolidColorBrush(Ui.LimeC));
        var status = B.T("Cloudflare の速度テスト用サーバー (speed.cloudflare.com) と通信して測ります。約 20 秒、100〜500 MB ほど通信します。", "Label", 12, wrap: true);
        var bar = new BarMeter { Height = 6, Value = 0, StartColor = Ui.SkyC, EndColor = Ui.VioletC, Margin = new Thickness(0, 10, 0, 0) };
        var history = new StackPanel();
        void ShowHistory()
        {
            history.Children.Clear();
            foreach (var r in SpeedTest.History().Take(12))
                history.Children.Add(B.Cols("150,*,*,*", B.T(r.Time.ToString("M/d H:mm"), "Body", 12.5), B.T($"↓ {r.DownMbps:0.0} Mbps", "Body", 12.5), B.T($"↑ {r.UpMbps:0.0} Mbps", "Body", 12.5), B.T($"応答 {r.PingMs:0} ms (ゆらぎ {r.JitterMs:0})", "Label", 12)).Margin(0, 3, 0, 3));
            if (history.Children.Count == 0) history.Children.Add(B.T("まだ測っていません", "Label", 12));
        }
        ShowHistory();
        Button? start = null;
        start = B.Btn("測定を始める", async () =>
        {
            if (_speedCts != null) { _speedCts.Cancel(); return; }
            _speedCts = new CancellationTokenSource();
            start!.Content = "中止";
            down.Text = up.Text = ping.Text = "…";
            var started = DateTime.Now;
            try
            {
                var r = await SpeedTest.Run((what, p) => Dispatcher.BeginInvoke(() =>
                {
                    bar.Value = p;
                    double el = (DateTime.Now - started).TotalSeconds;
                    status.Text = $"{what}… {p * 100:0}%" + (p > 0.05 ? $"  ・  残り約 {Math.Max(1, el / p - el):0} 秒" : "");
                }), _speedCts.Token);
                down.Text = $"{r.DownMbps:0.0}";
                up.Text = $"{r.UpMbps:0.0}";
                ping.Text = $"{r.PingMs:0}";
                status.Text = $"測り終えました ({DateTime.Now:H:mm})。" + (r.DownMbps < 10 ? " 下りが 10 Mbps 未満です。動画や大きなダウンロードは遅く感じます。" : r.DownMbps > 300 ? " とても速い回線です。" : "");
                bar.Value = 1;
            }
            catch (OperationCanceledException) { status.Text = "中止しました"; }
            catch (Exception ex) { status.Text = "測れませんでした: " + ex.Message; }
            _speedCts = null;
            start.Content = "もう一度測る";
            ShowHistory();
        }, "PrimaryBtn", "");
        UIElement Big(string label, TextBlock v, string unit) => B.Card(B.V(B.T(label, "Label", 12), B.H(v, B.T(unit, "Label", 13).With(t => { t.VerticalAlignment = VerticalAlignment.Bottom; t.Margin = new Thickness(6, 0, 0, 8); })))).Margin(0, 0, 12, 12);
        return B.V(
            B.Uniform(3, Big("下り (ダウンロード)", down, "Mbps"), Big("上り (アップロード)", up, "Mbps"), Big("応答の速さ", ping, "ms")),
            B.Card(B.V(start, bar, status.Margin(0, 8, 0, 0))).Margin(0, 0, 12, 12),
            B.Card(B.V(B.T("これまでの結果", "H2", 14), history.Margin(0, 8, 0, 0))).Margin(0, 0, 12, 12));
    }

    // ---------------- countries

    private UIElement CountryTab()
    {
        var hub = App.Hub;
        var s = App.Settings;
        var panel = new StackPanel();
        var msg = B.T("", "Label", 12, wrap: true);
        var dl = B.Btn(Geo.Available ? "国の情報を更新する" : "国の情報をダウンロードする", async () =>
        {
            try
            {
                await Geo.Download(t => Dispatcher.BeginInvoke(() => msg.Text = t));
                if (s.KnownCountries.Count == 0) s.CountryLearnUntil = DateTime.Now.AddDays(1);
                s.Save();
                hub.RemoteCountry.Clear();
                Render();
            }
            catch (Exception ex) { msg.Text = "ダウンロードできませんでした: " + ex.Message; }
        }, Geo.Available ? "GhostBtn" : "PrimaryBtn", "");
        var alert = new CheckBox { Style = B.S("Switch"), IsChecked = s.CountryAlert, Content = B.V(B.T("見慣れない国との通信を知らせる", "Body", 13), B.T("最初の1日はふだん通信する国を覚え、その後で初めての国と通信したら通知します", "Label", 11.5, wrap: true)) };
        System.Windows.Automation.AutomationProperties.SetName(alert, "見慣れない国との通信を知らせる");
        RoutedEventHandler ah = (_, _) => { s.CountryAlert = alert.IsChecked == true; s.Save(); };
        alert.Checked += ah; alert.Unchecked += ah;
        var head = B.Card(B.V(B.T("接続先の国", "H2", 14),
            B.T("IP アドレスの割り当て記録 (世界の5つの登録機関が公開しているもの) から国を調べます。ダウンロードは押したときだけで、調べるのは PC の中です。", "Label", 11.5, wrap: true).Margin(0, 4, 0, 8),
            B.H(dl, B.T(Geo.Updated is { } u ? $"  最終更新 {u:yyyy/M/d}" : "", "Label", 12).With(t => t.VerticalAlignment = VerticalAlignment.Center)), msg.Margin(0, 6, 0, 0),
            alert.Margin(0, 8, 0, 0),
            B.T(s.KnownCountries.Count > 0 ? "これまでに通信した国: " + string.Join("、", s.KnownCountries.Select(Geo.Name)) + (DateTime.Now < s.CountryLearnUntil ? $"  (覚えている途中: {s.CountryLearnUntil:M/d H:mm} まで)" : "") : "", "Label", 11.5, wrap: true).Margin(0, 8, 0, 0))).Margin(0, 0, 12, 12);
        if (!Geo.Available) return B.V(head);
        var procs = hub.Last?.Processes.ToDictionary(p => p.Pid) ?? new();
        var rows = hub.Conns.Where(c => !c.IsListen && c.State == "接続中" && !Connections.IsPrivate(c.Remote) && !c.Remote.Equals(IPAddress.Any) && !c.Remote.Equals(IPAddress.IPv6Any))
            .Select(c => (Conn: c, Cc: Geo.Country(c.Remote.ToString()) ?? "??", App: procs.TryGetValue(c.Pid, out var p) ? Recorder.AppName(p) : $"PID {c.Pid}", Path: procs.TryGetValue(c.Pid, out var pp) ? pp.Path : null))
            .GroupBy(r => r.Cc).OrderByDescending(g => g.Count()).ToList();
        foreach (var g in rows)
        {
            bool known = s.KnownCountries.Contains(g.Key);
            var apps = g.GroupBy(r => r.App).Select(a => $"{a.Key} ({a.Count()})");
            var box = B.V(B.Cols("*,Auto", B.T($"{(g.Key == "??" ? "不明" : Geo.Name(g.Key))}  {g.Count()} 件", "Body", 13.5, bold: true), known ? B.Pill("いつもの国", Ui.OkB) : B.Pill("初めて", Ui.WarnB)),
                B.T(string.Join("、", apps), "Label", 12, wrap: true).Margin(0, 2, 0, 4));
            foreach (var a in g.GroupBy(r => r.App).Where(a => a.First().Path != null).Take(6))
            {
                var path = a.First().Path!;
                var ips = string.Join("  ", a.Select(r => r.Conn.Remote + ":" + r.Conn.RemotePort).Distinct().Take(4));
                box.Children.Add(B.Cols("*,Auto", B.T($"{a.Key}: {ips}", "Label", 11.5), BlockButton(path, a.Key)).Margin(0, 2, 0, 2));
            }
            panel.Children.Add(B.Card(box, 12).Margin(0, 0, 12, 10));
        }
        if (rows.Count == 0) panel.Children.Add(B.T("いまインターネットの相手と通信しているアプリはありません", "Label", 12));
        return B.V(head, panel);
    }

    // ---------------- outages

    private UIElement OutageTab()
    {
        var log = App.Hub.Outages;
        var list = new StackPanel();
        var ja = new CultureInfo("ja-JP");
        string state = log.RouterDown ? $"いまルーターまで届いていません ({log.DownSince:H:mm:ss} から)" : log.InternetDown ? $"いまインターネットに届いていません ({log.DownSince:H:mm:ss} から)" : "いまはつながっています";
        var head = B.Card(B.V(B.T("回線が切れた記録", "H2", 14),
            B.T("ルーターには 1 秒ごと、インターネット (1.1.1.1 と 8.8.8.8) には 5 秒ごとに応答を確かめ、3 回続けて届かなかったら「切れた」と記録します。", "Label", 11.5, wrap: true).Margin(0, 4, 0, 8),
            B.T(state, "Body", 13.5, log.RouterDown || log.InternetDown ? Ui.BadB : Ui.OkB, bold: true))).Margin(0, 0, 12, 12);
        var week = log.Items.Where(o => o.Start > DateTime.Now.AddDays(-7)).ToList();
        list.Children.Add(B.T($"この 7 日間: {week.Count} 回、合計 {Fmt.Span(TimeSpan.FromSeconds(week.Sum(o => o.Length.TotalSeconds)))}", "Body", 13).Margin(0, 0, 0, 8));
        foreach (var o in log.Items.Take(60))
            list.Children.Add(B.Cols("220,140,*", B.T(o.Start.ToString("M/d (ddd) H:mm:ss", ja), "Body", 12.5), B.T(o.Kind, "Body", 12.5, o.Kind == "ルーターまで" ? Ui.BadB : Ui.WarnB), B.T($"{Fmt.Span(o.Length)} 切れていました (〜{o.End:H:mm:ss})", "Label", 12)).Margin(0, 3, 0, 3));
        if (log.Items.Count == 0) list.Children.Add(B.T("切れた記録はありません", "Label", 12));
        return B.V(head, B.Card(list).Margin(0, 0, 12, 12));
    }

    // ---------------- Wi-Fi

    private UIElement WifiTab()
    {
        var (now, nearby, problem) = Wifi.Read();
        if (problem != null) return B.Card(B.V(B.T("Wi-Fi", "H2", 14), B.IssueRow(Level.Info, "Wi-Fi はありません", problem).Margin(0, 8, 0, 0))).Margin(0, 0, 12, 12);
        var head = new StackPanel();
        if (now != null)
        {
            var (a, b) = now.Signal >= 70 ? (Ui.OkC, Ui.CyanC) : now.Signal >= 40 ? (Ui.YellowC, Ui.WarnC) : (Ui.OrangeC, Ui.BadC);
            head.Children.Add(B.T($"{now.Ssid}", "Big", 22));
            head.Children.Add(new BarMeter { Height = 8, Value = now.Signal / 100.0, StartColor = a, EndColor = b, Margin = new Thickness(0, 8, 0, 6) });
            head.Children.Add(B.T($"電波の強さ {now.Signal}% ・ チャネル {now.Channel} ({now.Band}) ・ {now.Radio} ・ 受信速度 {now.Rate}", "Label", 12, wrap: true));
            int same = nearby.Count(n => n.Channel == now.Channel && n.Ssid != now.Ssid);
            head.Children.Add(B.T(same >= 3 ? $"同じチャネルを使う Wi-Fi が近くに {same} 個あり、混雑しています。ルーターの設定で空いているチャネルにすると速くなることがあります。" : $"同じチャネルの Wi-Fi は近くに {same} 個です。", "Body", 12.5, same >= 3 ? Ui.WarnB : Ui.OkB, wrap: true).Margin(0, 6, 0, 0));
        }
        else head.Children.Add(B.T("Wi-Fi につながっていません", "Body", 13));
        var chans = nearby.Where(n => n.Channel > 0).GroupBy(n => n.Channel).OrderBy(g => g.Key).ToList();
        var bars = new BarChart { Height = 160, Color = Ui.SkyC, Format = v => $"{v:0} 個" };
        bars.SetData(chans.Select(g => (double)g.Count()).ToArray(), chans.Select(g => g.Key.ToString()).ToArray(), chans.Select(g => $"チャネル {g.Key}: {string.Join("、", g.Select(n => $"{n.Ssid} {n.Signal}%"))}").ToArray());
        if (now != null) bars.Highlight = chans.FindIndex(g => g.Key == now.Channel);
        var list = new StackPanel();
        foreach (var n in nearby.OrderByDescending(n => n.Signal).Take(30))
            list.Children.Add(B.Cols("*,80,80", B.T(n.Ssid, "Body", 12.5), B.T($"ch {n.Channel}", "Label", 12), B.T($"{n.Signal}%", "Body", 12.5)).Margin(0, 2, 0, 2));
        return B.V(B.Card(head).Margin(0, 0, 12, 12),
            B.Card(WifiHistory()).Margin(0, 0, 12, 12),
            B.Card(B.V(B.T("チャネルの混み具合 (近くの Wi-Fi の数)", "H2", 14), bars.Margin(0, 8, 0, 0))).Margin(0, 0, 12, 12),
            B.Card(B.V(B.T("近くの Wi-Fi", "H2", 14), list.Margin(0, 8, 0, 0))).Margin(0, 0, 12, 12));
    }

    /// <summary>The signal recorded once a minute over the last 7 days, and when it tends to be weak.</summary>
    private static UIElement WifiHistory()
    {
        var box = B.V(B.T("電波の強さの移り変わり (この 7 日)", "H2", 14),
            B.T("アプリが動いているあいだ、1 分ごとに電波の強さを記録しています。", "Label", 11.5, wrap: true).Margin(0, 4, 0, 6));
        var pts = WifiLog.Points;
        if (pts.Count < 5)
        {
            box.Children.Add(B.T("まだ記録が少ないため、グラフは出せません。しばらくすると表示されます。", "Label", 12, wrap: true));
            return box;
        }
        var values = pts.Select(p => (double)p.Signal).ToArray();
        box.Children.Add(new LineChart { Height = 120, Color = Ui.SkyC, Max = 100, Capacity = values.Length, Values = values, ShowStats = true, StatFormat = v => $"{v:0}%", Margin = new Thickness(0, 4, 0, 4) });
        box.Children.Add(B.T($"{pts[0].Time:M/d H:mm} 〜 {pts[^1].Time:M/d H:mm}", "Label", 11));
        var low = pts.MinBy(p => p.Signal)!;
        int weak = pts.Count(p => p.Signal < 40);
        box.Children.Add(B.KV("平均", $"{pts.Average(p => p.Signal):0}%").Margin(0, 6, 0, 0));
        box.Children.Add(B.KV("いちばん弱かったとき", $"{low.Signal}% ({low.Time:M/d H:mm} ・ {low.Ssid})", low.Signal < 40 ? Ui.WarnB : null));
        box.Children.Add(B.KV("弱かった時間 (40% 未満)", weak == 0 ? "ありません" : $"約 {Fmt.Span(TimeSpan.FromMinutes(weak))}", weak >= 30 ? Ui.WarnB : null));
        var hours = pts.GroupBy(p => p.Time.Hour).Where(g => g.Count() >= 10).Select(g => (Hour: g.Key, Avg: g.Average(p => p.Signal))).OrderBy(h => h.Avg).ToList();
        if (hours.Count >= 3 && hours[0].Avg < 50 && hours[^1].Avg - hours[0].Avg >= 15)
            box.Children.Add(B.T($"{hours[0].Hour} 時台に弱くなりやすいです (平均 {hours[0].Avg:0}%、いちばん強い {hours[^1].Hour} 時台は {hours[^1].Avg:0}%)。電子レンジや家族の通信が重なる時間かもしれません。", "Body", 12.5, Ui.WarnB, wrap: true).Margin(0, 6, 0, 0));
        else if (weak >= 30)
            box.Children.Add(B.T("電波が弱い時間が長めです。ルーターとの間の壁や家具を減らすか、ルーターを近くに置くと安定します。", "Body", 12.5, Ui.WarnB, wrap: true).Margin(0, 6, 0, 0));
        return box;
    }

    // ---------------- blocked apps

    private UIElement BlockTab()
    {
        var list = new StackPanel();
        var blocked = Firewall.Blocked();
        foreach (var path in blocked)
            list.Children.Add(B.Cols("*,Auto", B.V(B.T(Path.GetFileName(path), "Body", 13, bold: true), B.T(path, "Label", 11.5)), BlockButton(path, Path.GetFileName(path))).Margin(0, 4, 0, 8));
        if (blocked.Count == 0) list.Children.Add(B.T("止めているアプリはありません。「プロセス」で右クリック →「通信を止める」、または「接続先の国」の各アプリの「止める」から止められます。", "Label", 12, wrap: true));
        return B.Card(B.V(B.T("通信を止めているアプリ", "H2", 14),
            B.T("Windows ファイアウォールに「PC健康モニター」の名前で規則を作り、送受信を止めます。止める・戻すときに管理者の許可を求めます。", "Label", 11.5, wrap: true).Margin(0, 4, 0, 10), list)).Margin(0, 0, 12, 12);
    }

    /// <summary>"止める" / "戻す" button for one program.</summary>
    private UIElement BlockButton(string path, string name)
    {
        bool blocked = Firewall.Blocked().Contains(path, StringComparer.OrdinalIgnoreCase);
        return B.Btn(blocked ? "通信を戻す" : "止める", async () =>
        {
            await ToggleBlock(Window.GetWindow(this), path, name);
            Render();
        }, blocked ? "Btn" : "DangerBtn", blocked ? "" : "");
    }

    /// <summary>Blocks or unblocks one program after asking; used here and from the process list.</summary>
    public static async Task ToggleBlock(Window? owner, string path, string name)
    {
        bool blocked = Firewall.Blocked().Contains(path, StringComparer.OrdinalIgnoreCase);
        string q = blocked
            ? $"「{name}」の通信を元に戻しますか？\n\n{path}"
            : $"「{name}」のインターネットと LAN の通信をすべて止めますか？\n\n{path}\n\nWindows ファイアウォールに規則を作ります。あとで「回線・安全」→「止めているアプリ」から戻せます。Windows の確認画面で「はい」を押してください。";
        if (MessageBox.Show(owner!, q, "PC健康モニター", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        bool ok = blocked ? await Firewall.Unblock(path) : await Firewall.Block(path);
        MessageBox.Show(owner!, ok ? (blocked ? $"「{name}」の通信を戻しました。" : $"「{name}」の通信を止めました。") : "できませんでした (キャンセルされたか、管理者の許可がありません)。", "PC健康モニター", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    public void OnTick()
    {
        // the country list follows the live connections; others change slowly
        if (_tab == "country" && DateTime.Now - _lastRender > TimeSpan.FromSeconds(15)) Render();
        else if (_tab == "outage" && DateTime.Now - _lastRender > TimeSpan.FromSeconds(5)) Render();
    }

    public void OnSlow()
    {
        if (_tab is "usage" or "block") Render();
    }
}
