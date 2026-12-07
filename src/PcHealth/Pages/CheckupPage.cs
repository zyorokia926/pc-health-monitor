using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>Backups, early signs of heat trouble, disks in detail, Windows Update and drivers, resident software, the weekly report.</summary>
public sealed class CheckupPage : UserControl, IPage
{
    public string Title => "点検";
    public string Subtitle => "バックアップ・温度の前ぶれ・ディスクの詳しい健康状態・Windows Update とドライバー・常駐ソフト・週のレポート";

    private readonly StackPanel _backup = new(), _heat = new(), _disks = new(), _wu = new(), _devices = new(), _resident = new(), _weekly = new();
    private readonly TextBlock _wuMsg = B.T("", "Label", 12, wrap: true);
    private bool _wuBusy, _devLoaded;

    public CheckupPage()
    {
        var backupCard = B.Card(B.V(B.T("バックアップ", "H2"), _backup.Margin(0, 8, 0, 0),
            B.H(B.Btn("Windows バックアップの設定", () => Open("ms-settings:backup"), "GhostBtn", ""),
                B.Btn("復元ポイントの作成", () => Open("SystemPropertiesProtection.exe"), "GhostBtn", "").Margin(8, 0, 0, 0)).Margin(0, 6, 0, 0))).Margin(0, 0, 12, 12);
        var heatCard = B.Card(B.V(B.T("温度の異常の前ぶれ", "H2"),
            B.T("同じくらいの負荷のときの温度を、この2週間と最近2時間で比べます。ファンが止まったまま GPU が熱くなったときも知らせます。", "Label", 11.5, wrap: true).Margin(0, 4, 0, 8),
            _heat)).Margin(0, 0, 12, 12);
        var diskCard = B.Card(B.V(B.T("ディスクの詳しい健康状態", "H2"),
            B.T("読み書きのエラー (不良セクターのサイン) とその増え方、反応の遅さ、温度を見ます。管理者ヘルパー v3 が必要です。", "Label", 11.5, wrap: true).Margin(0, 4, 0, 8),
            _disks)).Margin(0, 0, 12, 12);
        var weeklyCard = B.Card(B.V(B.T("週のレポート", "H2"), _weekly.Margin(0, 8, 0, 0))).Margin(0, 0, 12, 12);

        var check = B.Btn("更新を確認する", async () => await SearchUpdates(), "PrimaryBtn", "");
        var wuCard = B.Card(B.V(B.T("Windows Update とドライバー", "H2"),
            B.T("「更新を確認する」を押したときだけ Windows Update (Microsoft) に問い合わせます。数分かかることがあります。", "Label", 11.5, wrap: true).Margin(0, 4, 0, 8),
            B.H(check, B.Btn("Windows Update を開く", () => Open("ms-settings:windowsupdate"), "GhostBtn", "").Margin(8, 0, 0, 0)),
            _wuMsg.Margin(0, 6, 0, 0), _wu.Margin(0, 6, 0, 0),
            B.T("調子の悪い機器と主なドライバー", "Body", 13, bold: true).Margin(0, 12, 0, 4), _devices)).Margin(0, 0, 12, 12);
        var residentCard = B.Card(B.V(B.Cols("*,Auto", B.T("常駐ソフトの点検", "H2"), B.Btn("スタートアップを見る", () => (Window.GetWindow(this) as MainWindow)?.Select("startup"), "GhostBtn", "")),
            B.T("いつも裏で動いているアプリと、Windows の起動時に始まるアプリです。電力と電気代は、このモニターが見ている間の平均から出した目安です (1日の使用時間 × 30 日)。", "Label", 11.5, wrap: true).Margin(0, 4, 0, 8),
            _resident)).Margin(0, 0, 12, 12);

        Content = B.Scroll(B.Cols("*,*", B.V(backupCard, heatCard, diskCard, weeklyCard), B.V(wuCard, residentCard)));
        Loaded += async (_, _) =>
        {
            Refresh();
            if (!_devLoaded) { _devLoaded = true; await LoadDevices(); }
        };
    }

    private static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch (Exception) { }
    }

    private void Refresh()
    {
        _ = LoadChecks();
        BuildWeekly();
        BuildResident();
        BuildWu(Updates.Cached());
    }

    private async Task LoadChecks()
    {
        var (bk, disks) = await Task.Run(() =>
        {
            Backup.State b; List<DiskHealth.Disk> d;
            try { b = Backup.Check(); } catch (Exception) { b = new Backup.State(); }
            try { d = DiskHealth.Read(); } catch (Exception) { d = new(); }
            try { TempWatch.Run(); } catch (Exception) { }
            return (b, d);
        });
        _backup.Children.Clear();
        _backup.Children.Add(B.T(bk.Summary, "Body", 13.5, Ui.LevelBrush(bk.Level), bold: true).Margin(0, 0, 0, 6));
        foreach (var f in bk.Items) _backup.Children.Add(B.IssueRow(f.Level, f.Title, f.Detail));

        _heat.Children.Clear();
        foreach (var f in TempWatch.Findings) _heat.Children.Add(B.IssueRow(f.Level, f.Title, f.Detail));
        if (TempWatch.Compare.Count == 0)
            _heat.Children.Add(B.IssueRow(Level.Info, "まだ比べられません", "比べるには、これまでの記録 (1日以上) と、最近2時間の記録が必要です。PC を使っているうちに自動で始まります。"));
        else
        {
            if (TempWatch.Findings.Count == 0) _heat.Children.Add(B.IssueRow(Level.Ok, "温度はこれまでと同じくらいです", "同じ負荷のとき、前より熱くなっている部分はありません。"));
            _heat.Children.Add(B.Cols("*,Auto,Auto,Auto", B.T("部分・負荷", "Label", 11.5), B.T("これまで", "Label", 11.5).Margin(12, 0, 0, 0), B.T("最近", "Label", 11.5).Margin(12, 0, 0, 0), B.T("差", "Label", 11.5).Margin(12, 0, 0, 0)).Margin(0, 8, 0, 2));
            foreach (var r in TempWatch.Compare)
            {
                double d = r.Now - r.Before;
                _heat.Children.Add(B.Cols("*,Auto,Auto,Auto", B.T($"{r.Part.Trim()} ・ {r.Load}", "Body", 12.5), B.T($"{r.Before:0}°C", "Body", 12.5).Margin(12, 0, 0, 0),
                    B.T($"{r.Now:0}°C", "Body", 12.5).Margin(12, 0, 0, 0), B.T($"{(d >= 0 ? "+" : "")}{d:0}°C", "Body", 12.5, d >= 6 ? Ui.WarnB : d <= -3 ? Ui.OkB : B.Br("Dim")).Margin(12, 0, 0, 0)).Margin(0, 2, 0, 2));
            }
        }
        var g = App.Hub.Last?.Gpu;
        _heat.Children.Add(B.T(g?.Fan is double fan ? $"GPU のファン: いま {fan:0}% (温度 {g.Temp:0}°C)。止まったまま熱くなると通知します。" : "GPU のファンの回転は読み取れません。", "Label", 11.5, wrap: true).Margin(0, 8, 0, 0));

        _disks.Children.Clear();
        if (Helper.InstalledVersion < 3)
            _disks.Children.Add(B.IssueRow(Level.Info, Helper.InstalledVersion == 0 ? "管理者ヘルパーが入っていません" : "管理者ヘルパーを最新版 (v3) に更新してください",
                "ハードウェアの画面の「管理者ヘルパー」で入れる・更新すると、エラーの回数や反応の遅さが分かります (Windows の確認画面で「はい」を押します)。"));
        if (DiskHealth.PredictFailure) _disks.Children.Add(B.IssueRow(Level.Bad, "ディスクが故障の前ぶれを出しています", "S.M.A.R.T. が故障を予測しています。大事なデータをすぐ別の場所にコピーしてください。"));
        foreach (var d in disks)
        {
            var facts = new List<string>();
            if (d.Bus.Length > 0) facts.Add(d.Bus);
            if (d.Firmware.Length > 0) facts.Add($"ファームウェア {d.Firmware}");
            if (d.Hours is double h) facts.Add($"通電 {h:#,0} 時間");
            if (d.Temp is double t) facts.Add($"{t:0}°C" + (d.MaxTemp is double mt && mt > 0 ? $" (上限 {mt:0}°C)" : ""));
            if (d.ReadTotal != null || d.ReadUncorrected != null) facts.Add($"読み取りエラー {d.ReadTotal ?? 0:0} (直せなかった {d.ReadUncorrected ?? 0:0})");
            if (d.WriteTotal != null || d.WriteUncorrected != null) facts.Add($"書き込みエラー {d.WriteTotal ?? 0:0} (直せなかった {d.WriteUncorrected ?? 0:0})");
            if (d.ReadLatencyMax is double rl) facts.Add($"最大の反応時間 読み {rl:#,0} ms / 書き {d.WriteLatencyMax ?? 0:#,0} ms");
            if (d.StartStop is double ss) facts.Add($"電源の入り切り {ss:#,0} 回");
            _disks.Children.Add(B.V(
                B.Cols("Auto,*", B.Icon(Ui.LevelGlyph(d.Level), 14, Ui.LevelBrush(d.Level)).Margin(0, 2, 8, 0), B.T(d.Name, "Body", 13, bold: true)),
                B.T(string.Join(" ・ ", facts), "Label", 11.5, wrap: true).Margin(22, 2, 0, 0),
                B.T(string.Join("\n", d.Notes), "Body", 12.5, Ui.LevelBrush(d.Level), wrap: true).Margin(22, 2, 0, 0)).Margin(0, 0, 0, 12));
        }
    }

    private void BuildWeekly()
    {
        _weekly.Children.Clear();
        var sw = new CheckBox { Style = B.S("Switch"), IsChecked = App.Settings.WeeklyReport, Content = B.V(B.T("週に1回、自動でレポートを作る", "Body", 13), B.T("温度・起動時間・SSD の減り方・電気代などを先週と比べます。できたら通知します (PC の中に保存するだけで、どこにも送りません)。", "Label", 11.5, wrap: true)) };
        System.Windows.Automation.AutomationProperties.SetName(sw, "週に1回、自動でレポートを作る");
        RoutedEventHandler h = (_, _) => { App.Settings.WeeklyReport = sw.IsChecked == true; App.Settings.Save(); };
        sw.Checked += h; sw.Unchecked += h;
        _weekly.Children.Add(sw);
        var last = App.Settings.LastWeeklyReport;
        _weekly.Children.Add(B.KV("前回作った日", last is DateTime l ? $"{l:yyyy/M/d H:mm} (次は {l.AddDays(7):M/d} ごろ)" : "まだありません (記録が3日分たまると作ります)").Margin(0, 8, 0, 0));
        var msg = B.T("", "Label", 12, wrap: true);
        _weekly.Children.Add(B.H(
            B.Btn("いま作る", async () =>
            {
                msg.Text = "作っています…";
                try
                {
                    var file = await Weekly.Make();
                    msg.Text = "できました: " + Path.GetFileName(file);
                    Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
                    BuildWeekly();
                }
                catch (Exception ex) { msg.Text = "作れませんでした: " + ex.Message; }
            }, "Btn", ""),
            B.Btn("週のレポートを開く", () => { if (Weekly.LatestReport() is { } f) Open(f); else msg.Text = "まだ週のレポートはありません"; }, "GhostBtn", "").Margin(8, 0, 0, 0),
            B.Btn("フォルダーを開く", () => { Directory.CreateDirectory(Report.Dir); Open(Report.Dir); }, "GhostBtn", "").Margin(8, 0, 0, 0)).Margin(0, 8, 0, 0));
        _weekly.Children.Add(msg.Margin(0, 6, 0, 0));
    }

    private void BuildResident()
    {
        _resident.Children.Clear();
        var list = Resident.List();
        if (list.Count == 0) { _resident.Children.Add(B.T("計測中…", "Label", 12)); return; }
        double totalW = list.Sum(a => a.Watts), totalYen = list.Sum(a => a.YenMonth);
        ulong totalMem = (ulong)list.Sum(a => (double)a.Memory);
        _resident.Children.Add(B.T($"{list.Count} 個が常駐 ・ メモリ合計 {Fmt.Bytes(totalMem)} ・ 電力 約 {totalW:0.0} W ・ 月 約 {totalYen:#,0} 円", "Body", 13, bold: true).Margin(0, 0, 0, 8));
        _resident.Children.Add(B.Cols("*,74,64,74,90", B.T("名前", "Label", 11.5), R(B.T("メモリ", "Label", 11.5)), R(B.T("電力", "Label", 11.5)), R(B.T("月の電気代", "Label", 11.5)), R(B.T("起動時", "Label", 11.5))).Margin(0, 0, 0, 4));
        foreach (var a in list.Take(25))
        {
            var name = B.V(B.T(a.Count > 1 ? $"{a.Name} ({a.Count})" : a.Name, "Body", 12.5).With(t => t.TextTrimming = TextTrimming.CharacterEllipsis),
                B.T(a.Company ?? (a.Path != null ? Path.GetFileName(a.Path) : ""), "Label", 10.5).With(t => t.TextTrimming = TextTrimming.CharacterEllipsis));
            name.ToolTip = a.Path;
            _resident.Children.Add(B.Cols("*,74,64,74,90", name,
                R(B.T(Fmt.Bytes(a.Memory), "Body", 12.5, a.Memory > 500e6 ? Ui.WarnB : null)),
                R(B.T($"{a.Watts:0.0} W", "Body", 12.5, a.Watts >= 3 ? Ui.WarnB : null)),
                R(B.T($"{a.YenMonth:#,0} 円", "Body", 12.5)),
                R(a.AtStartup ? B.Pill("自動で開始", Ui.InfoB) : B.T("", "Label", 11))).Margin(0, 3, 0, 3));
        }
        var heavy = list.Where(a => a.AtStartup && (a.Watts >= 2 || a.Memory > 300e6)).Take(3).ToList();
        if (heavy.Count > 0)
            _resident.Children.Add(B.IssueRow(Level.Info, "使っていなければ、起動時に開始しないようにできます",
                $"{string.Join("、", heavy.Select(a => a.Name))} は起動時に始まり、電力かメモリを多めに使っています。スタートアップの画面でオフにできます。").Margin(0, 8, 0, 0));
    }

    private static FrameworkElement R(FrameworkElement e) { e.HorizontalAlignment = HorizontalAlignment.Right; return e; }

    private async Task SearchUpdates()
    {
        if (_wuBusy) return;
        _wuBusy = true;
        _wuMsg.Text = "Windows Update に問い合わせています… (数分かかることがあります)";
        _wuMsg.Foreground = B.Br("Dim");
        try { BuildWu(await Updates.Search()); }
        finally { _wuBusy = false; }
    }

    private void BuildWu(Updates.Result? r)
    {
        _wu.Children.Clear();
        if (r == null) { _wuMsg.Text = "まだ確認していません。"; return; }
        _wuMsg.Text = r.Ok ? $"{r.Time:M/d H:mm} に確認しました" : $"確認できませんでした: {r.Error}";
        _wuMsg.Foreground = r.Ok ? B.Br("Dim") : Ui.WarnB;
        if (r.Ok)
        {
            var drivers = r.Pending.Where(p => p.Driver).ToList();
            var others = r.Pending.Where(p => !p.Driver).ToList();
            if (r.Pending.Count == 0) _wu.Children.Add(B.IssueRow(Level.Ok, "入れていない更新はありません", "Windows もドライバーも最新です。"));
            foreach (var u in others)
                _wu.Children.Add(B.IssueRow(u.Severity is "Critical" or "Important" ? Level.Warn : Level.Info, u.Title,
                    $"Windows の更新{(u.Kb.Length > 0 ? $" ・ KB{u.Kb}" : "")}{(u.Size > 0 ? $" ・ {Fmt.Bytes((ulong)u.Size)}" : "")}{(u.Downloaded ? " ・ ダウンロード済み" : "")}{(u.Reboot ? " ・ 再起動が必要" : "")}"));
            foreach (var u in drivers)
                _wu.Children.Add(B.IssueRow(Level.Info, u.Title, $"ドライバーの更新{(u.Size > 0 ? $" ・ {Fmt.Bytes((ulong)u.Size)}" : "")}"));
        }
        var lastOk = r.History.Where(h => h.Result == 2).OrderByDescending(h => h.Date).FirstOrDefault();
        var failed = r.History.Where(h => h.Result >= 4 && h.Date > DateTime.Now.AddDays(-30)).ToList();
        if (lastOk != null)
        {
            double days = (DateTime.Now - lastOk.Date).TotalDays;
            _wu.Children.Add(B.KV("最後に入った更新", $"{lastOk.Date:yyyy/M/d} ({days:0} 日前)", days > 45 ? Ui.WarnB : null).Margin(0, 6, 0, 0));
        }
        foreach (var f in failed.Take(3)) _wu.Children.Add(B.IssueRow(Level.Warn, "失敗した更新", $"{f.Date:M/d} {f.Title}"));
    }

    private async Task LoadDevices()
    {
        _devices.Children.Clear();
        _devices.Children.Add(B.T("調べています…", "Label", 12));
        var (bad, drivers) = await Updates.Devices();
        _devices.Children.Clear();
        if (bad.Count == 0) _devices.Children.Add(B.IssueRow(Level.Ok, "調子の悪い機器はありません", "デバイスマネージャーに警告の出ている機器はありません。"));
        foreach (var d in bad.Take(8))
            _devices.Children.Add(B.IssueRow(d.Code == 22 ? Level.Info : Level.Warn, d.Name, $"{Updates.ClassName(d.Class)} ・ {Updates.CodeMeaning(d.Code)}"));
        foreach (var d in drivers.Take(12))
        {
            double years = d.Date is DateTime dt ? (DateTime.Now - dt).TotalDays / 365 : 0;
            _devices.Children.Add(B.Cols("*,Auto", B.V(B.T(d.Device, "Body", 12.5).With(t => t.TextTrimming = TextTrimming.CharacterEllipsis), B.T($"{Updates.ClassName(d.Class)} ・ {d.Maker} ・ 版 {d.Version}", "Label", 11).With(t => t.TextTrimming = TextTrimming.CharacterEllipsis)),
                B.T(d.Date is DateTime dd ? $"{dd:yyyy/M/d}" + (years >= 3 ? $" ({Math.Floor(years):0} 年前)" : "") : d.Version.StartsWith("10.0.") ? "Windows 標準" : "日付なし", "Body", 12, years >= 3 ? Ui.WarnB : d.Date == null ? Ui.DimB : null).With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(10, 0, 0, 0); })).Margin(0, 3, 0, 3));
        }
        if (drivers.Any(d => d.Date is DateTime x && (DateTime.Now - x).TotalDays > 365 * 3))
            _devices.Children.Add(B.T("3年以上前のドライバーは、メーカーのサイトに新しい版があることがあります。", "Label", 11.5, wrap: true).Margin(0, 6, 0, 0));
    }

    public void OnTick() { }

    private int _slow;

    public void OnSlow()
    {
        if (++_slow % 3 == 0) BuildResident();
    }
}
