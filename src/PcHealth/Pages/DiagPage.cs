using System.Windows;
using System.Windows.Controls;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>Why it is slow, battery, memory errors, boot, sleep, heat trend, throttling, power loss, reliability, extensions.</summary>
public sealed class DiagPage : UserControl, IPage
{
    public string Title => "診断";
    public string Subtitle => "重い原因・電池・メモリ・起動・スリープ・温度の上がり方・電源・ブラウザーの拡張機能";

    private readonly StackPanel _why = new(), _battery = Kit.Holder(), _mem = Kit.Holder("読み込み中…"), _boot = Kit.Holder("読み込み中…"), _sleep = Kit.Holder("読み込み中…"),
        _heat = Kit.Holder("読み込み中…"), _throttle = Kit.Holder("読み込み中…"), _power = Kit.Holder("読み込み中…"), _rel = Kit.Holder(), _ext = Kit.Holder("読み込み中…");
    private readonly TextBlock _sleepDetail = Kit.Note("");
    private bool _loaded;
    private int _tick;

    public DiagPage()
    {
        var left = B.V(
            Kit.Section("いま重い原因", "CPU・メモリ・ディスク・GPU・温度・空き容量から、重くなっている理由を順に出します (5秒ごとに更新)", _why),
            Kit.Section("バッテリーの劣化", "新品のときと比べて、いまどれだけ電気をためられるか (ノートPC)", _battery,
                Kit.Buttons(Kit.Act("調べる", LoadBattery, ""))),
            Kit.Section("メモリとハードウェアのエラー", "Windows が記録したハードウェアのエラー (WHEA) と、Windows メモリ診断の結果 (1年分)", _mem,
                Kit.Buttons(B.Btn("Windows メモリ診断を始める", () => { if (Ask.Yes("Windows メモリ診断を開きます。「今すぐ再起動して問題を確認する」を選ぶと PC が再起動し、10〜20分ほど検査します。作業を保存してから進めてください。")) MemoryErrors.StartTest(); }, "Btn", ""))),
            Kit.Section("起動の遅さの内訳", "Windows が「起動を遅くした」と記録したアプリ・ドライバー・サービス (60日分)", _boot),
            Kit.Section("スリープと復帰", "いつ・何が PC を起こしたか (14日分)。眠らない原因は「詳しく調べる」で出ます (管理者)", _sleep,
                Kit.Buttons(Kit.Act("詳しく調べる (管理者)", async () =>
                {
                    var r = await SleepInfo.Requests();
                    _sleepDetail.Text = r ?? "管理者の許可がなかったため調べられませんでした";
                }, "")), _sleepDetail));
        var right = B.V(
            Kit.Section("温度の上がり方 (ほこり・グリスの劣化)", "同じくらいの負荷のときの温度を60日分比べて、少しずつ熱くなっていないかを見ます", _heat),
            Kit.Section("CPU の速度低下 (スロットリング)", "CPU が忙しいのに本来の速さの6割を下回った時間と、ファームウェアが速度を抑えた記録", _throttle),
            Kit.Section("電源が急に切れた記録", "停電・長押し・電源の不調などで、Windows が終わる前に電気が止まった記録 (1年分)", _power),
            Kit.Section("Windows の信頼性", "Windows が毎日つけている安定度 (10点満点)。アプリの異常終了や更新の失敗で下がります", _rel,
                Kit.Buttons(Kit.Act("グラフを読み込む", LoadReliability, ""), B.Btn("信頼性モニターを開く", Reliability.OpenMonitor, "GhostBtn", ""))),
            Kit.Section("ブラウザーの拡張機能", "Chrome・Edge・Brave・Firefox の拡張機能。権限の強いものと、1年以上更新されていないものを上に出します", _ext,
                Kit.Buttons(Kit.Act("読み直す", LoadExtensions, ""))));
        Content = Kit.TwoColumns(left, right);
        if (Battery.Now().Present) _ = LoadBattery();
        else Kit.Fill(_battery, Kit.Note("この PC には電池がありません (デスクトップ PC)"));
    }

    public void OnTick()
    {
        if (_tick++ % 5 == 0) ShowWhy();
    }

    public void OnSlow()
    {
        if (_loaded) return;
        _loaded = true;
        _ = LoadAll();
    }

    private void ShowWhy()
    {
        var reasons = WhySlow.Analyze(App.Hub.Last, App.Hub.History, App.Hub.Static);
        Kit.Fill(_why, reasons.Select(r => Kit.Issue(r.Level, r.Title, r.Detail)));
    }

    private async Task LoadAll()
    {
        var mem = await Task.Run(() => MemoryErrors.Read());
        Kit.Fill(_mem, mem.Take(30).Select(m => Kit.Issue(m.Level, $"{m.Time:yyyy/M/d H:mm}  {m.Kind}", m.Detail)), "エラーの記録はありません。メモリもハードウェアも、Windows が気づいた範囲では問題ありません");
        if (mem.Count(m => m.Level == Level.Bad) > 0) _mem.Children.Insert(0, Kit.Issue(Level.Bad, "直せなかったエラーがあります", "メモリの差し直しや、1枚ずつにして Windows メモリ診断を試すと原因の部品がわかります"));

        var (boots, culprits) = await Task.Run(BootBreakdown.Read);
        var bootItems = new List<UIElement>();
        if (boots.Count > 0)
        {
            var recent = boots.OrderByDescending(b => b.Time).Take(10).ToList();
            bootItems.Add(Kit.Line("最近の起動時間 (平均)", $"{recent.Average(b => b.BootSec):0.0} 秒  (最新 {recent[0].BootSec:0.0} 秒)"));
            bootItems.Add(Kit.Line("  うち Windows の準備", $"{recent.Average(b => b.MainSec):0.0} 秒"));
            bootItems.Add(Kit.Line("  うちサインイン後 (デスクトップが使えるまで)", $"{recent.Average(b => b.PostSec):0.0} 秒"));
        }
        foreach (var c in culprits) bootItems.Add(Kit.Line($"{c.Name}  ({c.Kind})", $"+{c.AvgMs / 1000:0.0} 秒 × {c.Times} 回", c.AvgMs > 3000 ? Ui.WarnB : null));
        if (culprits.Count > 0) bootItems.Add(Kit.Note("アプリなら「スタートアップ」の画面でオフにすると速くなります。ドライバーやサービスは、メーカーの新しい版で直ることがあります"));
        Kit.Fill(_boot, bootItems, "起動の記録がありません (管理者ヘルパーを入れると詳しく記録されます)");

        var wakes = await Task.Run(() => SleepInfo.Wakes());
        Kit.Fill(_sleep, wakes.Take(12).Select(w => Kit.Line(w.Time.ToString("M/d (ddd) H:mm"), w.Source)), "この14日間、スリープから起きた記録はありません");

        var heat = await Task.Run(HeatTrend.Compute);
        var heatItems = new List<UIElement>();
        foreach (var l in heat)
        {
            var (lv, text) = HeatTrend.Judge(l);
            heatItems.Add(Kit.Issue(lv, $"{l.Part}: {l.First:0}°C → {l.Last:0}°C ({l.Days} 日分)", text));
            var chart = new LineChart { Height = 60, Color = Ui.OrangeC, Max = 0, Capacity = l.Points.Count, Values = l.Points.Select(p => p.Temp).ToArray(), Margin = new Thickness(0, 0, 0, 8) };
            heatItems.Add(chart);
        }
        Kit.Fill(_heat, heatItems, "記録がまだ足りません (1週間ほど使うと見られます)");

        ShowThrottle();

        var losses = await Task.Run(() => PowerLoss.Read());
        var (plv, ptext) = PowerLoss.Judge(losses);
        var pItems = new List<UIElement> { Kit.Issue(plv, ptext) };
        pItems.AddRange(losses.Take(12).Select(l => Kit.Line($"{l.Time:yyyy/M/d H:mm}  {l.Kind}", "")));
        Kit.Fill(_power, pItems);

        await LoadExtensions();
    }

    private void ShowThrottle()
    {
        var items = new List<UIElement>();
        if (Throttle.Now) items.Add(Kit.Issue(Level.Warn, "いま CPU の速度が落ちています", "熱・電源プラン・ノートPCの電池駆動などが原因です"));
        var days = Throttle.Days.Where(kv => DateTime.TryParse(kv.Key, out var d) && d >= DateTime.Today.AddDays(-14)).OrderByDescending(kv => kv.Key).ToList();
        foreach (var (day, sec) in days.Take(10)) items.Add(Kit.Line(DateTime.Parse(day).ToString("M/d (ddd)"), $"{sec / 60.0:0.0} 分", sec > 600 ? Ui.WarnB : null));
        var fw = Throttle.FirmwareLimits();
        if (fw.Count > 0) items.Add(Kit.Issue(Level.Warn, $"この30日で {fw.Count} 回、ファームウェア (BIOS) が CPU の速度を抑えました", "熱すぎるか、電源 (ACアダプター・電源ユニット) の力が足りないときに起きます。最新: " + fw[0].Time.ToString("M/d H:mm")));
        if (items.Count == 0) items.Add(Kit.Issue(Level.Ok, "この2週間、CPU の速度低下は記録されていません"));
        Kit.Fill(_throttle, items);
    }

    private async Task LoadBattery()
    {
        Kit.Fill(_battery, Kit.Note("調べています…"));
        var b = await Battery.Report();
        if (!b.Present) { Kit.Fill(_battery, Kit.Note("この PC には電池がありません (デスクトップ PC)")); return; }
        var items = new List<UIElement>
        {
            Kit.Issue(b.WearPct is >= 40 ? Level.Bad : b.WearPct is >= 20 ? Level.Warn : Level.Ok, b.WearPct is double w ? $"劣化 {w:0}%  (いまの満充電 {b.FullWh:0.0} Wh / 新品 {b.DesignWh:0.0} Wh)" : "劣化の度合いは読み取れませんでした", Battery.Verdict(b)),
            Kit.Line("いまの残り", $"{b.Percent}%" + (b.Charging ? " (充電中)" : b.OnAc ? " (電源につながっています)" : "") + (b.Remaining is TimeSpan r ? $"  ・  あと約 {Fmt.Span(r)}" : "")),
        };
        if (b.Cycles is int c) items.Add(Kit.Line("充放電の回数", $"{c} 回"));
        if (b.Name.Length > 0) items.Add(Kit.Line("電池", b.Name));
        if (b.CapacityHistory.Count >= 3)
            items.Add(new LineChart { Height = 60, Color = Ui.LimeC, Max = 0, Capacity = b.CapacityHistory.Count, Values = b.CapacityHistory.Select(h => h.FullWh).ToArray(), Margin = new Thickness(0, 6, 0, 0), ToolTip = "満充電でためられる量 (Wh) の移り変わり" });
        if (b.Error != null) items.Add(Kit.Note(b.Error, Ui.WarnB));
        Kit.Fill(_battery, items);
    }

    private async Task LoadReliability()
    {
        Kit.Fill(_rel, Kit.Note("読み込んでいます (数十秒かかることがあります)…"));
        var pts = await Reliability.Read();
        if (pts.Count == 0) { Kit.Fill(_rel, Kit.Note("記録がありません (Windows の「信頼性の記録」が止まっている可能性があります)")); return; }
        var chart = new BarChart { Height = 110, Color = Ui.CyanC, Format = v => v.ToString("0.0"), LabelEvery = Math.Max(1, pts.Count / 8) };
        chart.SetData(pts.Select(p => p.Index).ToArray(), pts.Select(p => p.Time.ToString("M/d")).ToArray());
        var last = pts[^1].Index;
        Kit.Fill(_rel, Kit.Issue(last >= 8 ? Level.Ok : last >= 5 ? Level.Warn : Level.Bad, $"いまの信頼性 {last:0.0} / 10", last >= 8 ? "安定しています" : "最近、異常終了や失敗が続いています。「信頼性モニターを開く」で日ごとの出来事が見られます"), chart);
    }

    private async Task LoadExtensions()
    {
        var list = await Task.Run(Extensions.Read);
        var items = new List<UIElement>();
        foreach (var e in list.Take(60))
        {
            string detail = $"{e.Browser} ({e.Profile}) ・ 版 {e.Version} ・ 更新 {e.Updated:yyyy/M/d}" + (e.Enabled ? "" : " ・ 無効") +
                (e.Risky.Count > 0 ? "\n権限: " + string.Join("、", e.Risky) : "") + (e.Old ? "\n1年以上更新されていません。作者が手放した拡張は乗っ取られることがあります" : "");
            var row = Kit.Issue(e.Level, e.Name, detail);
            var open = Kit.Small("管理画面", () => { System.Windows.Clipboard.SetText(Extensions.ManagePage(e.Browser)); Ask.Info($"「{Extensions.ManagePage(e.Browser)}」をコピーしました。{e.Browser} のアドレス欄に貼り付けて開いてください (ブラウザーの安全のため、外から直接は開けません)"); });
            items.Add(B.Cols("*,Auto", row, open.Margin(8, 0, 0, 8)));
        }
        Kit.Fill(_ext, items, "拡張機能は見つかりませんでした");
    }
}
