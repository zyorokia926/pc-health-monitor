using System.Windows;
using System.Windows.Controls;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>Benchmark, the fan log, monitors, the USB log, batteries of devices, and the UPS.</summary>
public sealed class DevicesPage : UserControl, IPage
{
    public string Title => "周辺機器・測定";
    public string Subtitle => "ベンチマーク・ファンの記録・モニター・USB の記録・機器の電池・UPS (停電対策)";

    private static Settings S => App.Settings;
    private readonly StackPanel _bench = new(), _fans = new(), _mon = Kit.Holder("読み込み中…"), _usb = new(), _usbNow = new(), _batt = Kit.Holder("読み込み中…"), _ups = new();
    private readonly TextBlock _benchState = Kit.Note("");
    private readonly BarMeter _benchBar = new() { Height = 6, Value = 0, StartColor = Ui.SkyC, EndColor = Ui.VioletC, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 4) };
    private string _drive = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
    private CancellationTokenSource? _cts;
    private bool _loaded;
    private int _tick;

    public DevicesPage()
    {
        var drives = DriveInfo.GetDrives().Where(d => { try { return d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable; } catch (Exception) { return false; } })
            .Select(d => (d.Name.TrimEnd('\\'), d.Name)).ToArray();
        var left = B.V(
            Kit.Section("ベンチマーク", "CPU・メモリ・ドライブの速さを測ります (約30秒)。前に測った値と比べて、遅くなっていないかがわかります。測っているあいだは PC が重くなります",
                Kit.Choice("測るドライブ", drives, _drive, v => _drive = v),
                Kit.Buttons(Kit.Act("測る", RunBench, "\uEC4A"), B.Btn("止める", () => _cts?.Cancel(), "GhostBtn", "\uE71A")),
                _benchBar, _benchState, _bench),
            Kit.Section("ファンの記録", "GPU のファンの回り方を負荷ごとに記録し、この3日と2〜6週間前を比べます。同じ負荷でファンが強く回るようになったら、ほこりがたまっているかもしれません", _fans),
            Kit.Section("モニター", "解像度・リフレッシュレート (Hz)・HDR がモニターの性能どおりに使えているかを確かめます", _mon,
                Kit.Buttons(B.Btn("ディスプレイの設定を開く", () => Ask.Open("ms-settings:display"), "GhostBtn", "\uE7F4"),
                    B.Btn("詳細設定 (Hz)", () => Ask.Open("ms-settings:display-advanced"), "GhostBtn", "\uE713"))));
        var right = B.V(
            Kit.Section("停電対策 (UPS)", "UPS (無停電電源装置) を USB でつないでいると、停電で電池に切り替わったことがわかります", _ups,
                Kit.Switch("停電が続いたら自動でシャットダウンする", "60 秒前に知らせます。ノート PC では動きません", S.UpsShutdown, v => S.UpsShutdown = v),
                UpsFields(),
                Kit.Buttons(B.Btn("シャットダウンを取り消す", () => { UpsWatch.Cancel(); Ask.Info("シャットダウンの予定を取り消しました (予定がなかったときは何も起きません)"); }, "DangerBtn", "\uE711"))),
            Kit.Section("機器の電池", "Bluetooth のマウス・キーボード・イヤホンなどの電池の残り。機器によっては Windows に知らせないものもあります", _batt,
                Kit.Buttons(Kit.Act("読みなおす", LoadBatteries, "\uE72C"), B.Btn("Bluetooth の設定", () => Ask.Open("ms-settings:bluetooth"), "GhostBtn", "\uE702"))),
            Kit.Section("いまつながっている USB 機器", null, _usbNow),
            Kit.Section("USB の抜き差しの記録", "いつ何をつないだか・外したかを残します。知らない機器がつながっていたら注意してください",
                Kit.Switch("USB の抜き差しを記録する", null, S.UsbLog, v => S.UsbLog = v), _usb));
        Content = Kit.TwoColumns(left, right);
        ShowBench(null);
        ShowFans();
        ShowUsb();
        ShowUps();
        UsbLog.Changed += OnUsb;
        Unloaded += (_, _) => UsbLog.Changed -= OnUsb;
    }

    private void OnUsb(UsbEvent e) => Dispatcher.BeginInvoke(ShowUsb);

    private UIElement UpsFields()
    {
        var pct = Kit.Field(S.UpsPercent.ToString(), 50, "電池がこれを下回ったら");
        var min = Kit.Field(S.UpsMinutes.ToString(), 50, "停電がこれだけ続いたら");
        pct.LostFocus += (_, _) => { if (int.TryParse(pct.Text, out int v) && v is >= 5 and <= 95) { S.UpsPercent = v; S.Save(); } else pct.Text = S.UpsPercent.ToString(); };
        min.LostFocus += (_, _) => { if (int.TryParse(min.Text, out int v) && v >= 0) { S.UpsMinutes = v; S.Save(); } else min.Text = S.UpsMinutes.ToString(); };
        return B.V(Kit.Labeled("電池が", pct, "% を下回るか"), Kit.Labeled("停電が", min, "分続いたら (0 = 時間では切らない)"));
    }

    public void OnTick()
    {
        if (_tick++ % 5 == 0) ShowUps();
    }

    public void OnSlow()
    {
        ShowUsbNow();
        if (_loaded) return;
        _loaded = true;
        ShowMonitors();
        _ = LoadBatteries();
    }

    private async Task RunBench()
    {
        _cts = new CancellationTokenSource();
        _benchBar.Visibility = Visibility.Visible;
        try
        {
            var r = await Bench.Run(_drive, (t, f) => Dispatcher.BeginInvoke(() => { _benchState.Text = Loc.T(t); _benchBar.Value = f; }), _cts.Token);
            _benchState.Text = $"測り終えました ({r.Time:H:mm})";
            ShowBench(r);
        }
        catch (OperationCanceledException) { _benchState.Text = "止めました"; }
        finally { _benchBar.Visibility = Visibility.Collapsed; }
    }

    private void ShowBench(BenchResult? fresh)
    {
        var all = Bench.History();
        if (all.Count == 0) { Kit.Fill(_bench, Kit.Note("まだ測っていません")); return; }
        var now = fresh ?? all[0];
        // the oldest result for the same drive is the yardstick
        var first = all.LastOrDefault(b => b.Drive == now.Drive && b != all[0]);
        UIElement Row(string name, double v, double? before, string unit, string fmt)
        {
            string right = v.ToString(fmt) + " " + unit;
            System.Windows.Media.Brush? fg = null;
            if (before is double b && b > 0)
            {
                double ch = (v - b) / b * 100;
                right += $"  ({(ch >= 0 ? "+" : "")}{ch:0}% / 初回 {b.ToString(fmt)})";
                if (ch < -15) fg = Ui.WarnB;
            }
            return Kit.Line(name, right, fg);
        }
        Kit.Fill(_bench,
            Kit.Note($"{now.Time:yyyy/M/d H:mm} の結果 ・ ドライブ {now.Drive}"),
            Row("CPU (1 スレッド)", now.CpuSingle, first?.CpuSingle, "MB/s", "0"),
            Row("CPU (全スレッド)", now.CpuMulti, first?.CpuMulti, "MB/s", "0"),
            Row("メモリのコピー", now.MemGBs, first?.MemGBs, "GB/s", "0.0"),
            Row("ドライブの書き込み", now.DiskWriteMBs, first?.DiskWriteMBs, "MB/s", "0"),
            Row("ドライブの読み込み", now.DiskReadMBs, first?.DiskReadMBs, "MB/s", "0"),
            Row("小さいファイルの読み書き (4K)", now.Disk4kIops, first?.Disk4kIops, "回/秒", "0"),
            Kit.Note("同じ PC で前回より 15% 以上遅いときは黄色にします。熱・電源プラン・裏で動くアプリ・ドライブの空き不足が原因のことが多いです"));
    }

    private void ShowFans()
    {
        var list = FanLog.Compare();
        var items = new List<UIElement>();
        if (App.Hub.Last?.Gpu?.Fan == null && FanLog.Days.Count == 0)
        {
            Kit.Fill(_fans, Kit.Note("この PC の GPU はファンの回転を知らせていません。ケースのファンの回転数は Windows からは読めないため、記録できません"));
            return;
        }
        foreach (var b in list)
        {
            double up = b.FanNow - b.FanBefore;
            var fg = up >= 10 && b.TempNow >= b.TempBefore - 1 ? Ui.WarnB : null;
            items.Add(Kit.Line(b.Band, $"ファン {b.FanBefore:0}% → {b.FanNow:0}% ・ 温度 {b.TempBefore:0} → {b.TempNow:0} °C", fg));
        }
        if (list.Any(b => b.FanNow - b.FanBefore >= 10)) items.Insert(0, Kit.Issue(Level.Warn, "同じ負荷でもファンが前より強く回っています", "ほこりがたまっているか、部屋が暑くなったのかもしれません。電源を切って、エアダスターで吸気口と GPU のファンを掃除してください"));
        var zero = FanLog.Days.Where(kv => string.CompareOrdinal(kv.Key, DateTime.Today.AddDays(-7).ToString("yyyy-MM-dd")) >= 0).Sum(kv => kv.Value.ZeroHot);
        if (zero >= 30) items.Add(Kit.Issue(Level.Warn, "GPU が 75 °C 以上なのにファンが止まっていたことがあります", "ファンの故障か、ファンの設定 (セミファンレス) を確かめてください"));
        if (list.Count == 0) items.Add(Kit.Note("比べるには、2週間以上の記録が要ります。記録はアプリを動かしているあいだに自動でたまります" + (FanLog.Days.Count > 0 ? $" (いま {FanLog.Days.Count} 日分)" : "")));
        Kit.Fill(_fans, items);
    }

    private void ShowMonitors()
    {
        var list = Monitors.Read();
        Kit.Fill(_mon, list.Select(m =>
        {
            var lines = new List<UIElement>
            {
                Kit.Line("いまの解像度", $"{m.Width} × {m.Height}" + (m.MaxWidth > m.Width ? $" (最大 {m.MaxWidth} × {m.MaxHeight})" : ""), m.MaxWidth > m.Width ? Ui.WarnB : null),
                Kit.Line("リフレッシュレート", $"{m.Hz:0.##} Hz" + (m.MaxHz > m.Hz + 1 ? $" (最大 {m.MaxHz:0.##} Hz)" : ""), m.MaxHz > m.Hz + 1 ? Ui.WarnB : null),
                Kit.Line("HDR", m.HdrSupported ? (m.HdrOn ? "オン" : "使えます (いまはオフ)") : "非対応"),
            };
            if (m.Bits > 0) lines.Add(Kit.Line("色の深さ", $"{m.Bits} bit"));
            foreach (var n in m.Notes) lines.Add(Kit.Note(n, Ui.WarnB));
            return (UIElement)B.Card(B.V(new UIElement[] { B.T(m.Name.Length > 0 ? m.Name : m.Device, "Body", 13.5, bold: true) }.Concat(lines).ToArray()), 12).Margin(0, 6, 0, 0);
        }), "モニターを読み取れませんでした");
    }

    private async Task LoadBatteries()
    {
        var list = await DeviceBatteries.Read();
        Kit.Fill(_batt, list.Select(b =>
        {
            var c = b.Percent <= 15 ? Ui.BadC : b.Percent <= 30 ? Ui.WarnC : Ui.OkC;
            return Kit.Line($"{b.Name}  ({b.Kind})", $"{b.Percent}%", b.Percent <= 30 ? (b.Percent <= 15 ? Ui.BadB : Ui.WarnB) : null, Kit.Bar(b.Percent / 100.0, c, 80));
        }), "電池の残りを知らせている機器はありません");
    }

    private void ShowUsbNow()
    {
        var now = UsbLog.Present();
        // one device often shows up as several parts (keyboard + receiver …): one line per name
        Kit.Fill(_usbNow, now.Values.GroupBy(n => n).OrderBy(g => g.Key).Select(g => (UIElement)Kit.Line(g.Key, g.Count() > 1 ? $"× {g.Count()}" : "")), "ありません");
    }

    private void ShowUsb()
    {
        Kit.Fill(_usb, UsbLog.Log.Take(60).Select(e => Kit.Line($"{Kit.Ago(e.Time)}  {(e.Connected ? "つないだ" : "外した")}", e.Name, e.Connected ? null : B.Br("Dim"))), "まだ記録はありません");
    }

    private void ShowUps()
    {
        var st = App.Hub.Ups.State;
        if (st.Laptop && !st.Present) { Kit.Fill(_ups, Kit.Note("ノート PC です。電池で動いているので、UPS の見張りは使いません")); return; }
        if (!st.Present) { Kit.Fill(_ups, Kit.Note("UPS は見つかりません (USB でつながっていないか、Windows に電池として見えていません)")); return; }
        var items = new List<UIElement>
        {
            Kit.Issue(st.OnBattery ? Level.Bad : Level.Ok, st.OnBattery ? "停電中: UPS の電池で動いています" : "コンセントから電気が来ています",
                $"電池 {st.Percent}%" + (st.Remaining is TimeSpan r ? $" ・ あと約 {Fmt.Span(r)}" : "") + (st.Since is DateTime t ? $" ・ {t:H:mm} から" : "")),
        };
        if (st.ShutdownStarted) items.Add(Kit.Issue(Level.Bad, "シャットダウンを始めました", "止めるには下の「シャットダウンを取り消す」を押してください"));
        Kit.Fill(_ups, items);
    }
}
