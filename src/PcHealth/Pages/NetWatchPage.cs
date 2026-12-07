using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>Outages, slow hours, the daily speed test, DNS speed, Wake-on-LAN, unknown devices and the router.</summary>
public sealed class NetWatchPage : UserControl, IPage
{
    public string Title => "回線の見張り";
    public string Subtitle => "切断の記録・遅い時間帯・自動の速度測定・DNS・Wake-on-LAN・知らない機器・ルーター";

    private readonly StackPanel _outages = new(), _speed = new(), _dns = Kit.Holder("「測る」を押すと、いまの DNS と有名な DNS の答える速さを比べます (20秒ほど)"), _wake = new(), _wolCheck = new(), _unknown = new(), _router = Kit.Holder("「調べる」を押すと、ルーターに UPnP で問い合わせます");
    private readonly Grid _heat = new();
    private readonly TextBlock _status = B.T("", "Body", 13.5, bold: true), _heatNote = Kit.Note(""), _wan = Kit.Note("");
    private RouterInfo? _routerInfo;
    private (long Rx, long Tx, DateTime At)? _lastWan;
    private int _tick;
    private CancellationTokenSource? _dnsCts;

    public NetWatchPage()
    {
        var s = App.Settings;
        var mac = Kit.Field("", 170, "MAC アドレス");
        var macName = Kit.Field("", 120, "名前");
        var left = B.V(
            Kit.Section("回線の状態と切断の記録", "1秒ごとにルーターへ、5秒ごとにインターネットへ ping を打って、切れた時刻を記録しています", _status, _outages),
            Kit.Section("遅い時間帯", "曜日と時刻ごとの、インターネット (1.1.1.1) までの応答の速さ。30秒ごとに測っています。赤いほど遅い・切れやすい時間帯です", _heat, _heatNote,
                Kit.Buttons(B.Btn("記録を消す", () => { if (Ask.Yes("遅い時間帯の記録を消して、最初から測り直しますか?")) { LatencyHeat.Reset(); ShowHeat(); } }, "GhostBtn", ""))),
            Kit.Section("毎日の自動速度測定", "決めた時刻に1日1回、回線の速さを測って記録します。1回あたり数百 MB ほど通信します", Kit.Switch("毎日自動で測る", null, s.AutoSpeedTest, v => s.AutoSpeedTest = v),
                Kit.Choice("測る時刻", new[] { ("3時", 3), ("4時", 4), ("6時", 6), ("12時", 12), ("20時", 20), ("23時", 23) }, s.AutoSpeedTestHour, v => { s.AutoSpeedTestHour = v; s.Save(); }), _speed),
            Kit.Section("DNS の速さ", "サイトの名前を住所 (IP アドレス) に変える係です。速いものに変えると、ページの開き始めが速くなることがあります", _dns,
                Kit.Buttons(Kit.Act("測る", RunDns, ""), Kit.Act("自動 (ルーター) に戻す", async () =>
                {
                    if (DnsBench.Primary() is not { } p) return;
                    if (!Ask.Yes($"{p.Name} の DNS を自動 (ルーターから受け取る) に戻しますか? (管理者の許可が要ります)")) return;
                    Ask.Info(await DnsBench.Apply(p.Index, null) ? "自動に戻しました" : "変更されませんでした");
                }, ""))));
        var right = B.V(
            Kit.Section("Wake-on-LAN (ほかの PC を起こす)", "LAN ケーブルでつながったほかの PC を、電源が切れた状態から起こします。相手の PC の設定が必要です", _wake,
                B.H(Kit.Labeled("名前", macName), Kit.Labeled("MAC", mac).Margin(8, 4, 0, 4), B.Btn("追加", () =>
                {
                    var m = mac.Text.Trim();
                    if (new string(m.Where(Uri.IsHexDigit).ToArray()).Length != 12) { Ask.Info("MAC アドレスは 00-11-22-33-44-55 の形で入れてください"); return; }
                    s.WakeTargets.Add($"{(macName.Text.Trim().Length > 0 ? macName.Text.Trim() : m)}|{m}");
                    s.Save();
                    mac.Text = macName.Text = "";
                    ShowWake();
                }, "Btn", "").Margin(8, 0, 0, 0))),
            Kit.Section("この PC が起こされる側になれるか", "この PC の Wake-on-LAN の設定を確かめます (読むだけで、何も変えません)", _wolCheck,
                Kit.Buttons(Kit.Act("確かめる", async () =>
                {
                    var list = await Wol.CheckThisPc();
                    Kit.Fill(_wolCheck, list.Select(c => Kit.Issue(c.Ok switch { true => Level.Ok, false => Level.Warn, _ => Level.Info }, c.Name, c.Ok == false ? c.Hint : c.Hint)));
                }, ""))),
            Kit.Section("知らない機器", "名前を付けていない機器です。新しく来た機器は30分のあいだ2分ごとに確かめ、いなくなったら知らせます", Kit.Switch("知らない機器を詳しく見張る", null, s.WatchUnknownDevices, v => s.WatchUnknownDevices = v), _unknown),
            Kit.Section("ルーター", null, _router, Kit.Buttons(Kit.Act("調べる", LoadRouter, ""),
                B.Btn("管理画面を開く", () => Ask.Open(Router.AdminUrl(_routerInfo, App.Hub.GatewayIp)), "GhostBtn", "")), _wan));
        Content = Kit.TwoColumns(left, right);
        ShowWake();
        ShowHeat();
        ShowSpeed();
    }

    public void OnTick()
    {
        var h = App.Hub;
        var o = h.Outages;
        _status.Text = o.RouterDown ? $"ルーターにつながっていません ({Fmt.Ago(o.DownSince ?? DateTime.Now)} から)" : o.InternetDown ? $"インターネットにつながっていません ({Fmt.Ago(o.DownSince ?? DateTime.Now)} から)" : $"つながっています ・ インターネットまで {(h.NetWatch.LastInternetMs is double ms ? $"{ms:0} ms" : "—")}";
        _status.Foreground = o.RouterDown || o.InternetDown ? Ui.BadB : Ui.OkB;
        if (_tick++ % 5 == 0 && _routerInfo?.CommonUrl != null) _ = Wan();
    }

    public void OnSlow()
    {
        var items = App.Hub.Outages.Items.OrderByDescending(i => i.Start).ToList();
        var list = new List<UIElement>
        {
            Kit.Line("この7日", $"{items.Count(i => i.Start > DateTime.Now.AddDays(-7))} 回 ・ 合計 {Fmt.Span(TimeSpan.FromSeconds(items.Where(i => i.Start > DateTime.Now.AddDays(-7)).Sum(i => i.Length.TotalSeconds)))}"),
            Kit.Line("この30日", $"{items.Count(i => i.Start > DateTime.Now.AddDays(-30))} 回"),
        };
        list.AddRange(items.Take(15).Select(i => Kit.Line($"{i.Start:M/d (ddd) H:mm:ss}  {i.Kind}", Fmt.Span(i.Length), i.Length.TotalMinutes >= 1 ? Ui.WarnB : null)));
        Kit.Fill(_outages, list);
        ShowUnknown();
        ShowHeat();
        ShowSpeed();
    }

    private void ShowHeat()
    {
        _heat.Children.Clear();
        _heat.ColumnDefinitions.Clear();
        _heat.RowDefinitions.Clear();
        _heat.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        for (int h = 0; h < 24; h++) _heat.ColumnDefinitions.Add(new ColumnDefinition());
        for (int d = 0; d < 8; d++) _heat.RowDefinitions.Add(new RowDefinition { Height = new GridLength(d == 7 ? 16 : 18) });
        var cells = LatencyHeat.Cells;
        var avgs = cells.Where(c => c.Avg != null).Select(c => c.Avg!.Value).ToList();
        double lo = avgs.DefaultIfEmpty(10).Min(), hi = Math.Max(lo + 5, avgs.DefaultIfEmpty(30).Max());
        string[] days = { "月", "火", "水", "木", "金", "土", "日" };
        for (int d = 0; d < 7; d++)
        {
            var label = B.T(days[d], "Label", 11).With(t => t.VerticalAlignment = VerticalAlignment.Center);
            Grid.SetRow(label, d);
            _heat.Children.Add(label);
            for (int h = 0; h < 24; h++)
            {
                var c = cells[d * 24 + h];
                double frac = c.Avg is double a ? Math.Clamp((a - lo) / (hi - lo) + c.LossPct / 20, 0, 1) : 0;
                var cell = new Border
                {
                    Margin = new Thickness(1), CornerRadius = new CornerRadius(3),
                    Background = c.Avg == null ? new SolidColorBrush(Ui.TrackC) : new SolidColorBrush(Ui.Blend(Ui.OkC, frac > 0.5 ? Ui.BadC : Ui.WarnC, frac > 0.5 ? (frac - 0.5) * 2 : frac * 2)),
                    ToolTip = c.Avg is double avg ? $"{days[d]}曜 {h}時台: 平均 {avg:0} ms ・ 失敗 {c.LossPct:0.#}% ({c.Count + c.Lost} 回)" : $"{days[d]}曜 {h}時台: まだ記録がありません",
                };
                Grid.SetRow(cell, d);
                Grid.SetColumn(cell, h + 1);
                _heat.Children.Add(cell);
            }
        }
        for (int h = 0; h < 24; h += 3)
        {
            var t = B.T($"{h}", "Caption", 10);
            Grid.SetRow(t, 7);
            Grid.SetColumn(t, h + 1);
            _heat.Children.Add(t);
        }
        var worst = cells.Select((c, i) => (c, i)).Where(x => x.c.Count >= 20).OrderByDescending(x => (x.c.Avg ?? 0) * (1 + x.c.LossPct / 10)).FirstOrDefault();
        _heatNote.Text = avgs.Count < 10 ? "記録が集まると、遅い時間帯が色でわかります (数日かかります)"
            : worst.c != null ? $"いちばん遅いのは {days[worst.i / 24]}曜 {worst.i % 24}時台 (平均 {worst.c.Avg:0} ms)。いちばん速い時間帯は平均 {lo:0} ms です" : "";
    }

    private void ShowSpeed()
    {
        var hist = SpeedTest.History().Take(14).ToList();
        var items = new List<UIElement>();
        if (App.Hub.NetWatch.SpeedTestState is { } st) items.Add(Kit.Note(st));
        if (hist.Count >= 3)
        {
            var ordered = hist.OrderBy(h => h.Time).ToList();
            var chart = new BarChart { Height = 90, Color = Ui.SkyC, Format = v => $"{v:0}", LabelEvery = 1 };
            chart.SetData(ordered.Select(h => h.DownMbps).ToArray(), ordered.Select(h => h.Time.ToString("M/d")).ToArray(), ordered.Select(h => $"{h.Time:M/d H:mm}  ↓ {h.DownMbps:0.0} / ↑ {h.UpMbps:0.0} Mbps / {h.PingMs:0} ms").ToArray());
            items.Add(chart);
        }
        items.AddRange(hist.Take(5).Select(h => Kit.Line(h.Time.ToString("M/d (ddd) H:mm"), $"↓ {h.DownMbps:0.0}  ↑ {h.UpMbps:0.0} Mbps  ・  {h.PingMs:0} ms")));
        Kit.Fill(_speed, items, "まだ測った記録がありません (「回線・安全」の画面からも測れます)");
    }

    private async Task RunDns()
    {
        _dnsCts?.Cancel();
        _dnsCts = new CancellationTokenSource();
        var note = Kit.Note("測っています…");
        Kit.Fill(_dns, note);
        var results = await DnsBench.Run(t => Dispatcher.Invoke(() => note.Text = t), _dnsCts.Token);
        var best = results.FirstOrDefault(r => r.Ms != null);
        var cur = results.Where(r => r.Current && r.Ms != null).Select(r => r.Ms!.Value).DefaultIfEmpty(double.NaN).Min();
        var items = new List<UIElement>();
        foreach (var r in results)
        {
            var use = r.Current ? null : Kit.Small("これにする", async () =>
            {
                if (DnsBench.Primary() is not { } p) return;
                var second = results.FirstOrDefault(x => !x.Current && x.Ms != null && x.Server != r.Server)?.Server;
                var servers = second != null ? new[] { r.Server, second } : new[] { r.Server };
                if (!Ask.Yes($"{p.Name} の DNS を {string.Join(", ", servers)} にしますか?\n(管理者の許可が要ります。「レポート」の画面の「変更の記録」からいつでも元に戻せます)")) return;
                Ask.Info(await DnsBench.Apply(p.Index, servers) ? "変更しました" : "変更されませんでした");
            });
            items.Add(Kit.Line($"{r.Name}  ({r.Server})", r.Ms is double ms ? $"{ms:0} ms" + (r.Failed > 0 ? $" ・ 失敗 {r.Failed}" : "") : "答えませんでした", r == best ? Ui.OkB : r.Ms == null ? Ui.WarnB : null, use));
        }
        if (best != null && !double.IsNaN(cur) && !best.Current && best.Ms < cur * 0.7)
            items.Insert(0, Kit.Issue(Level.Info, $"{best.Name} ({best.Server}) がいまの設定より速いです", $"{cur:0} ms → {best.Ms:0} ms。「これにする」で変えられます"));
        else if (best != null) items.Insert(0, Kit.Issue(Level.Ok, "いまの DNS で十分な速さです"));
        Kit.Fill(_dns, items);
    }

    private void ShowWake()
    {
        var s = App.Settings;
        var items = new List<UIElement>();
        foreach (var t in s.WakeTargets.ToList())
        {
            var parts = t.Split('|');
            if (parts.Length < 2) continue;
            var wake = Kit.Small("起こす", async () => { var err = await Wol.Send(parts[1]); Ask.Info(err ?? $"「{parts[0]}」に起動の合図 (マジックパケット) を送りました。起きるまで数十秒かかります"); }, "Btn");
            var del = Kit.Small("削除", () => { s.WakeTargets.Remove(t); s.Save(); ShowWake(); });
            items.Add(B.Cols("*,Auto,Auto", Kit.Line(parts[0], parts[1]), wake.Margin(8, 0, 0, 0), del.Margin(4, 0, 0, 0)));
        }
        // devices found on the LAN that look like PCs can be added with one click
        var pcs = App.Hub.Lan.Devices.Where(d => d.Type is "PC" or "パソコン" || (d.Vendor ?? "").Contains("ASUS") || (d.Vendor ?? "").Contains("Intel") || (d.Vendor ?? "").Contains("Realtek") || (d.Vendor ?? "").Contains("Micro-Star"))
            .Where(d => !s.WakeTargets.Any(t => t.EndsWith(d.Mac, StringComparison.OrdinalIgnoreCase))).Take(5).ToList();
        foreach (var d in pcs)
            items.Add(B.Cols("*,Auto", Kit.Line($"候補: {d.DisplayName}", d.Mac, Ui.DimB), Kit.Small("追加", () => { s.WakeTargets.Add($"{d.DisplayName}|{d.Mac}"); s.Save(); ShowWake(); }).Margin(8, 0, 0, 0)));
        Kit.Fill(_wake, items, "まだ登録がありません。下で MAC アドレスを入れて追加してください");
    }

    private void ShowUnknown()
    {
        var lan = App.Hub.Lan;
        var list = lan.Devices.Where(d => d.Label == null).OrderByDescending(d => d.FirstSeen).Take(20).ToList();
        Kit.Fill(_unknown, list.Select(d => (UIElement)B.Cols("*,Auto", Kit.Line($"{d.DisplayName}  ({d.Ip})", $"{d.Vendor ?? "メーカー不明"} ・ 最初 {Kit.Ago(d.FirstSeen)} ・ 最後 {Kit.Ago(d.LastSeen)}", d.FirstSeen > DateTime.Now.AddDays(-1) ? Ui.WarnB : null),
            Kit.Small("知っている機器にする", () => { lan.SetLabel(d.Mac, d.DisplayName); ShowUnknown(); }).Margin(8, 0, 0, 0))), "名前のない機器はありません");
    }

    private async Task LoadRouter()
    {
        Kit.Fill(_router, Kit.Note("問い合わせています…"));
        var r = await Router.Read();
        _routerInfo = r;
        var items = new List<UIElement>();
        if (r.Error != null) items.Add(Kit.Note(r.Error, Ui.WarnB));
        if (r.Model.Length > 0 || r.Name.Length > 0)
        {
            items.Add(Kit.Line("ルーター", $"{r.Maker} {r.Model} {r.ModelNumber}".Trim()));
            if (r.Name.Length > 0) items.Add(Kit.Line("名前", r.Name));
            items.Add(Kit.Line("アドレス", r.Ip));
            if (r.ExternalIp.Length > 0) items.Add(Kit.Line("インターネット側のアドレス", r.ExternalIp));
            if (r.Received is long rx && r.Sent is long tx) items.Add(Kit.Line("ルーターを通った量 (家全体・ルーター起動から)", $"↓ {Fmt.Bytes(rx)} ・ ↑ {Fmt.Bytes(tx)}"));
            else items.Add(Kit.Note("このルーターは通信量を教えてくれません"));
            items.Add(Kit.Note("ファームウェアの日付は UPnP では読めません。下のボタンで最新版を探し、管理画面の表示と見比べてください。機器ごとの通信量はルーターの管理画面 (トラフィック表示がある機種) で見られます"));
            items.Add(Kit.Buttons(B.Btn("最新のファームウェアを探す", () => Ask.Open(Router.FirmwareSearchUrl(r)), "GhostBtn", "")));
            _lastWan = r.Received is long a && r.Sent is long b ? (a, b, DateTime.Now) : null;
        }
        Kit.Fill(_router, items);
    }

    private async Task Wan()
    {
        if (_routerInfo == null) return;
        await Router.ReadCounters(_routerInfo);
        if (_routerInfo.Received is long rx && _routerInfo.Sent is long tx)
        {
            if (_lastWan is { } last && rx >= last.Rx && tx >= last.Tx)
            {
                double sec = (DateTime.Now - last.At).TotalSeconds;
                _wan.Text = $"家全体のいまの通信: ↓ {Fmt.Bits((rx - last.Rx) / sec)} ・ ↑ {Fmt.Bits((tx - last.Tx) / sec)} (ルーターの数字から)";
            }
            _lastWan = (rx, tx, DateTime.Now);
        }
    }
}
