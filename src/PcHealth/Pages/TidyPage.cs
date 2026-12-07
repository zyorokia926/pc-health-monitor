using System.Windows;
using System.Windows.Controls;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>App updates (winget), duplicates, big old files, the downloads folder, unused apps, Windows' leftovers, the full-disk forecast, OneDrive.</summary>
public sealed class TidyPage : UserControl, IPage
{
    public string Title => "整理";
    public string Subtitle => "アプリの更新・重複ファイル・大きくて古いファイル・ダウンロード・使っていないアプリ・Windows の残り・満杯の予測・OneDrive";

    private readonly StackPanel _dups = Kit.Holder("「探す」を押すと、デスクトップ・ドキュメント・画像・ビデオ・ミュージック・ダウンロードから同じ中身のファイルを探します"),
        _big = Kit.Holder("「探す」を押すと、長いあいださわっていない大きなファイルを探します"), _dl = new(), _apps = Kit.Holder("読み込み中…"),
        _sys = Kit.Holder("「大きさを測る」を押してください"), _forecast = new(), _od = Kit.Holder("「調べる」を押すと、OneDrive のフォルダーを確かめます");
    private readonly StackPanel _upd = Kit.Holder("「更新を探す」を押すと、新しい版が出ているアプリを探します (インターネットにつなぎます)");
    private readonly TextBlock _updState = Kit.Note("");
    private List<AppUpdate> _updList = new();
    private CancellationTokenSource? _updCts;
    private readonly TextBlock _where = Kit.Note("");
    private List<string> _roots = Folders.UserFolders();
    private long _dupMin = 1024 * 1024, _bigMin = 500L * 1024 * 1024;
    private int _bigDays = 365;
    private CancellationTokenSource? _cts;
    private bool _loaded;

    public TidyPage()
    {
        _where.Text = "探す場所: " + string.Join("、", _roots.Select(Path.GetFileName));
        var left = B.V(
            Kit.Section("重複ファイル", "中身がまったく同じファイルです。いちばん古いものを残して、ほかをごみ箱へ移せます (ごみ箱から戻せます)", _where,
                Kit.Choice("この大きさ以上", new[] { ("100 KB", 100L * 1024), ("1 MB", 1024L * 1024), ("10 MB", 10L * 1024 * 1024), ("100 MB", 100L * 1024 * 1024) }, _dupMin, v => _dupMin = v),
                Kit.Buttons(Kit.Act("探す", FindDups, ""), B.Btn("場所を選ぶ", () => { if (Kit.PickFolder("重複や大きなファイルを探すフォルダー") is { } f) { _roots = new() { f }; _where.Text = "探す場所: " + f; } }, "GhostBtn", ""),
                    B.Btn("止める", () => _cts?.Cancel(), "GhostBtn", "")), _dups),
            Kit.Section("大きくて古いファイル", "しばらく開いていない大きなファイル。外付けドライブやクラウドに移すと空きが増えます",
                Kit.Choice("大きさ", new[] { ("100 MB 以上", 100L * 1024 * 1024), ("500 MB 以上", 500L * 1024 * 1024), ("1 GB 以上", 1024L * 1024 * 1024), ("5 GB 以上", 5L * 1024 * 1024 * 1024) }, _bigMin, v => _bigMin = v),
                Kit.Choice("さわっていない期間", new[] { ("半年", 180), ("1年", 365), ("2年", 730) }, _bigDays, v => _bigDays = v),
                Kit.Buttons(Kit.Act("探す", FindBig, "")), _big),
            Kit.Section("ダウンロード フォルダー", "片付けてよさそうなものを種類ごとにまとめました", _dl,
                Kit.Buttons(B.Btn("フォルダーを開く", () => Ask.Open(Folders.Downloads), "GhostBtn", ""), B.Btn("見直す", ShowDownloads, "GhostBtn", ""))));
        var right = B.V(
            Kit.Section("アプリの更新", "winget (Windows に入っているアプリの管理機能) で、新しい版が出ているアプリを探して更新します。更新すると、そのアプリの使用許諾に同意したことになります。開いているアプリは閉じてから更新してください",
                Kit.Buttons(Kit.Act("更新を探す", FindUpdates, ""), Kit.Act("まとめて更新", UpdateAll, ""), B.Btn("止める", () => _updCts?.Cancel(), "GhostBtn", "")),
                _updState, _upd),
            Kit.Section("いっぱいになる日の予測", "毎日の空き容量の記録から、このままだといつ満杯になるかを計算します", _forecast),
            Kit.Section("長いあいだ使っていないアプリ", "エクスプローラーやスタートメニューから最後に起動した日 (Windows の記録) の古い順です。記録のないアプリは「不明」です", _apps),
            Kit.Section("Windows の残りもの", "以前の Windows (Windows.old) と、古い Windows Update の部品・ダウンロードの控え", _sys,
                Kit.Buttons(Kit.Act("大きさを測る", MeasureSys, ""),
                    Kit.Act("WinSxS を調べる (管理者)", async () => { var r = await SystemClean.Analyze(); if (r != null) Ask.Info(r); }, ""),
                    Kit.Act("古い更新を片付ける (管理者)", async () =>
                    {
                        if (!Ask.Yes("古い Windows Update の部品と、更新のダウンロードの控えを削除します。\n削除すると、入っている更新をアンインストールできなくなります。数分〜数十分かかります。進めますか?", warn: true)) return;
                        var r = await SystemClean.CleanUpdates();
                        Ask.Info(r ?? "管理者の許可がなかったため、何もしていません");
                        await MeasureSys();
                    }, ""),
                    Kit.Act("Windows.old を消す (管理者)", async () =>
                    {
                        if (!Directory.Exists(SystemClean.WindowsOldPath)) { Ask.Info("Windows.old はありません"); return; }
                        if (!Ask.Yes("以前の Windows (Windows.old) を削除します。\n削除すると「前のバージョンの Windows に戻す」ができなくなります。元に戻せません。\n本当に削除しますか?", warn: true)) return;
                        var r = await SystemClean.RemoveWindowsOld();
                        Ask.Info(r ?? "管理者の許可がなかったため、何もしていません");
                        await MeasureSys();
                    }, "", "DangerBtn"))),
            Kit.Section("OneDrive", "同期できない名前・長さ・大きさのファイルと、同期がぶつかってできたコピーを探します", _od,
                Kit.Buttons(Kit.Act("調べる", CheckOneDrive, ""))));
        Content = Kit.TwoColumns(left, right);
        ShowDownloads();
        ShowForecast();
    }

    public void OnTick() { }

    public void OnSlow()
    {
        if (_loaded) return;
        _loaded = true;
        _ = LoadApps();
    }

    private UIElement FileRow(FileHit f, Action? removed = null)
    {
        var name = B.V(B.T(Path.GetFileName(f.Path), "Body", 12.5), B.T($"{Path.GetDirectoryName(f.Path)} ・ {f.Written:yyyy/M/d}", "Label", 11).With(t => t.ToolTip = f.Path));
        var size = B.T(Fmt.Bytes(f.Size), "Stat", 12.5).With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(8, 0, 8, 0); });
        var open = Kit.Small("場所", () => Ask.Reveal(f.Path));
        Button? del = null;
        del = Kit.Small("ごみ箱へ", () =>
        {
            var (n, _, failed) = Recycle.Files(new[] { f.Path }, "整理");
            if (n > 0) { del!.IsEnabled = false; del.Content = Loc.T("移動済み"); removed?.Invoke(); }
            else if (failed > 0) Ask.Info("移動できませんでした (使用中か、権限がありません)");
        });
        return B.Cols("*,Auto,Auto,Auto", name, size, open, del.Margin(4, 0, 0, 0)).Margin(0, 3, 0, 3);
    }

    private async Task FindDups()
    {
        _cts = new CancellationTokenSource();
        var note = Kit.Note("探しています…");
        Kit.Fill(_dups, note);
        try
        {
            var roots = _roots;
            long min = _dupMin;
            var groups = await Task.Run(() => Duplicates.Find(roots, min, t => Dispatcher.BeginInvoke(() => note.Text = t), _cts.Token));
            var items = new List<UIElement> { Kit.Note($"{groups.Count} 組 ・ 消せる量 {Fmt.Bytes(groups.Sum(g => g.Wasted))}") };
            foreach (var g in groups.Take(40))
            {
                var box = B.V(B.Cols("*,Auto", B.T($"{g.Files.Count} 個 ・ 各 {Fmt.Bytes(g.Size)}", "Body", 13, bold: true),
                    Kit.Small("古い1つを残して ごみ箱へ", () =>
                    {
                        if (!Ask.Yes($"「{Path.GetFileName(g.Files[0].Path)}」({g.Files[0].Written:yyyy/M/d}) を残して、ほかの {g.Files.Count - 1} 個をごみ箱へ移しますか?")) return;
                        var (n, b, _) = Recycle.Files(g.Files.Skip(1).Select(f => f.Path), "重複ファイル");
                        Ask.Info($"{n} 個 ({Fmt.Bytes(b)}) をごみ箱へ移しました");
                    }, "Btn")));
                foreach (var f in g.Files) box.Children.Add(FileRow(f));
                items.Add(B.Card(box, 12).Margin(0, 6, 0, 0));
            }
            Kit.Fill(_dups, items);
        }
        catch (OperationCanceledException) { Kit.Fill(_dups, Kit.Note("止めました")); }
    }

    private async Task FindBig()
    {
        _cts = new CancellationTokenSource();
        var note = Kit.Note("探しています…");
        Kit.Fill(_big, note);
        try
        {
            var roots = _roots;
            long min = _bigMin; int days = _bigDays;
            var list = await Task.Run(() => BigOld.Find(roots, min, days, t => Dispatcher.BeginInvoke(() => note.Text = t), _cts.Token));
            var items = new List<UIElement> { Kit.Note($"{list.Count} 個 ・ 合計 {Fmt.Bytes(list.Sum(f => f.Size))}") };
            items.AddRange(list.Take(60).Select(f => FileRow(f)));
            Kit.Fill(_big, items);
        }
        catch (OperationCanceledException) { Kit.Fill(_big, Kit.Note("止めました")); }
    }

    private void ShowDownloads()
    {
        var groups = DownloadsTidy.Analyze();
        var items = new List<UIElement>();
        foreach (var g in groups)
        {
            var box = B.V(B.Cols("*,Auto", B.V(B.T($"{g.Title}  ・  {g.Files.Count} 個 / {Fmt.Bytes(g.Bytes)}", "Body", 13, bold: true), Kit.Note(g.Advice)),
                Kit.Small("まとめて ごみ箱へ", () =>
                {
                    if (!Ask.Yes($"「{g.Title}」の {g.Files.Count} 個 ({Fmt.Bytes(g.Bytes)}) をごみ箱へ移しますか? (ごみ箱から戻せます)")) return;
                    var (n, b, _) = Recycle.Files(g.Files.Select(f => f.Path), "ダウンロードの整理");
                    Ask.Info($"{n} 個 ({Fmt.Bytes(b)}) をごみ箱へ移しました");
                    ShowDownloads();
                }, "Btn")));
            foreach (var f in g.Files.Take(8)) box.Children.Add(FileRow(f));
            if (g.Files.Count > 8) box.Children.Add(Kit.Note($"ほか {g.Files.Count - 8} 個"));
            items.Add(B.Card(box, 12).Margin(0, 6, 0, 0));
        }
        Kit.Fill(_dl, items, "片付けが必要なものは見当たりません");
    }

    private void ShowForecast()
    {
        var list = DiskForecast.Compute();
        Kit.Fill(_forecast, list.Select(f =>
        {
            string text = f.Points < 5 ? "記録が足りません (5日ほどで出ます)"
                : f.DaysLeft is double d ? $"あと約 {d:0} 日で満杯 (1日 {Fmt.Bytes(f.BytesPerDay)} ずつ減少)"
                : f.BytesPerDay < -1e6 ? $"空きは増えています (1日 {Fmt.Bytes(-f.BytesPerDay)})" : "空きはほとんど変わっていません";
            var lv = f.DaysLeft is < 30 ? Ui.BadB : f.DaysLeft is < 90 ? Ui.WarnB : null;
            return (UIElement)B.V(Kit.Line($"{f.Drive}  空き {Fmt.Bytes(f.Free)} / {Fmt.Bytes(f.Total)}", text, lv), Kit.Bar(1 - f.Free / (double)Math.Max(1, f.Total), f.Free < f.Total * 0.1 ? Ui.BadC : Ui.SkyC, 300));
        }));
    }

    // ---------------- app updates (winget)

    private async Task FindUpdates()
    {
        _updCts = new CancellationTokenSource();
        _updState.Text = "winget で探しています… (1〜2 分かかることがあります)";
        try
        {
            var (apps, problem) = await AppUpdates.Available(_updCts.Token);
            _updList = apps;
            _updState.Text = problem ?? $"{DateTime.Now:H:mm} に確認しました";
            ShowUpdates();
        }
        catch (OperationCanceledException) { _updState.Text = "止めました"; }
    }

    private void ShowUpdates()
    {
        var skip = AppUpdates.Skipped;
        var items = new List<UIElement>();
        int n = _updList.Count(a => !skip.Contains(a.Id));
        if (_updList.Count > 0) items.Add(Kit.Note(n > 0 ? $"{n} 個のアプリに新しい版があります" + (_updList.Count > n ? $" (ほかに対象外 {_updList.Count - n} 個)" : "") : "対象のアプリはすべて最新です"));
        foreach (var a in _updList.OrderBy(a => skip.Contains(a.Id)).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            bool skipped = skip.Contains(a.Id);
            string ver = a.Version.Equals("Unknown", StringComparison.OrdinalIgnoreCase) || a.Version == "不明" ? "版が不明" : a.Version;
            var info = B.V(B.T(a.Name, "Body", 12.5, skipped ? B.Br("Dim") : null, bold: !skipped),
                B.T($"{ver} → {a.Available} ・ {a.Id}" + (skipped ? " ・ 対象外" : "") + (a.Truncated ? " ・ 名前が長く、ここからは更新できません" : ""), "Label", 11));
            var up = Kit.Act("更新", async () => await UpdateOne(a), style: "GhostBtn");
            up.Padding = new Thickness(10, 3, 10, 4);
            up.FontSize = 12;
            up.VerticalAlignment = VerticalAlignment.Center;
            up.IsEnabled = !a.Truncated;
            var sk = Kit.Small(skipped ? "対象に戻す" : "対象外", () => { AppUpdates.SetSkipped(a.Id, !skipped); ShowUpdates(); });
            sk.ToolTip = "対象外にしたアプリは「まとめて更新」で更新しません";
            sk.Margin = new Thickness(6, 0, 0, 0);
            items.Add(B.Cols("*,Auto,Auto", info, up, sk).Margin(0, 4, 0, 4));
        }
        Kit.Fill(_upd, items, "新しい版が出ているアプリはありません");
    }

    private async Task UpdateOne(AppUpdate a)
    {
        _updState.Text = $"{a.Name} を更新しています… (管理者の確認が出たら「はい」を押してください)";
        var (ok, msg) = await AppUpdates.Upgrade(a);
        _updState.Text = (ok ? $"{a.Name} を更新しました: " : $"{a.Name}: ") + msg;
        if (ok) { _updList.Remove(a); ShowUpdates(); }
    }

    private async Task UpdateAll()
    {
        if (_updList.Count == 0) await FindUpdates();
        var skip = AppUpdates.Skipped;
        var todo = _updList.Where(a => !skip.Contains(a.Id) && !a.Truncated).ToList();
        if (todo.Count == 0) { Ask.Info("更新するアプリはありません"); return; }
        if (!Ask.Yes($"{todo.Count} 個のアプリを順に更新します。\n\n・ 数分〜数十分かかります\n・ アプリによっては管理者の確認が出ます\n・ 開いているアプリは閉じておいてください\n・ 更新すると、それぞれのアプリの使用許諾に同意したことになります\n\n進めますか?")) return;
        _updCts = new CancellationTokenSource();
        var failed = new List<string>();
        int done = 0;
        try
        {
            for (int i = 0; i < todo.Count; i++)
            {
                var a = todo[i];
                _updState.Text = $"{i + 1}/{todo.Count}  {a.Name} を更新しています…";
                var (ok, msg) = await AppUpdates.Upgrade(a, _updCts.Token);
                if (ok) { done++; _updList.Remove(a); ShowUpdates(); }
                else failed.Add($"・ {a.Name}: {msg}");
            }
        }
        catch (OperationCanceledException) { failed.Add("・ 途中で止めました"); }
        _updState.Text = $"{done} 個を更新しました" + (failed.Count > 0 ? $" ・ {failed.Count} 個はできませんでした" : "");
        Ask.Info($"{done} 個のアプリを更新しました。" + (failed.Count > 0 ? "\n\nできなかったもの:\n" + string.Join("\n", failed.Take(15)) : ""));
    }

    private async Task LoadApps()
    {
        var apps = await Task.Run(UnusedApps.Read);
        var items = new List<UIElement>();
        foreach (var a in apps.Take(60))
        {
            string last = a.LastUsed is DateTime d ? $"最後に使った日 {d:yyyy/M/d} ({(DateTime.Now - d).TotalDays:0} 日前)" : "使った記録なし";
            string meta = string.Join(" ・ ", new[] { a.Publisher, a.SizeKb > 0 ? Fmt.Bytes(a.SizeKb * 1024.0) : null, a.Installed is DateTime i ? $"入れた日 {i:yyyy/M/d}" : null }.Where(x => !string.IsNullOrEmpty(x)));
            bool stale = a.LastUsed is DateTime lu ? lu < DateTime.Now.AddDays(-180) : a.Installed is DateTime inst && inst < DateTime.Now.AddDays(-180);
            var un = Kit.Small("アンインストール", () =>
            {
                if (Ask.Yes($"「{a.Name}」のアンインストーラーを開きますか? (アプリ自身の画面で確認してから消えます)")) UnusedApps.Uninstall(a);
            });
            items.Add(B.Cols("*,Auto", B.V(B.T(a.Name, "Body", 12.5, bold: true), B.T(last, "Label", 11.5, stale ? Ui.WarnB : null), B.T(meta, "Label", 11)), un).Margin(0, 4, 0, 4));
        }
        Kit.Fill(_apps, items, "アプリが見つかりませんでした");
    }

    private async Task MeasureSys()
    {
        Kit.Fill(_sys, Kit.Note("測っています…"));
        var r = await Task.Run(() => SystemClean.Measure(CancellationToken.None));
        Kit.Fill(_sys,
            Kit.Line("以前の Windows (Windows.old)", r.WindowsOldExists ? Fmt.Bytes(r.WindowsOld) + (r.WindowsOld == 0 ? " (権限がなく大きさを測れません)" : "") : "ありません", r.WindowsOld > 1e9 ? Ui.WarnB : null),
            Kit.Line("更新のダウンロードの控え", Fmt.Bytes(r.UpdateDownloads)),
            Kit.Line("配信の最適化のキャッシュ", Fmt.Bytes(r.DeliveryOptimization)),
            Kit.Note("WinSxS (Windows の部品置き場) は大きく見えますが、ほとんどは Windows 自身の部品で消せません。「WinSxS を調べる」で、片付けられる量がわかります"));
    }

    private async Task CheckOneDrive()
    {
        var note = Kit.Note("調べています…");
        Kit.Fill(_od, note);
        var r = await Task.Run(() => OneDriveCheck.Check(t => Dispatcher.BeginInvoke(() => note.Text = t), CancellationToken.None));
        if (r.Roots.Count == 0) { Kit.Fill(_od, Kit.Note("OneDrive にサインインしていません")); return; }
        var items = new List<UIElement>
        {
            Kit.Issue(r.Running ? Level.Ok : Level.Warn, r.Running ? "OneDrive は動いています" : "OneDrive が動いていません", r.Running ? "" : "動いていないあいだは何も同期されません。スタートメニューから OneDrive を起動してください"),
            Kit.Line("この PC にもあるファイル", $"{r.LocalFiles:N0} 個 / {Fmt.Bytes(r.LocalBytes)}" + (r.Pinned > 0 ? $" (常に保持 {r.Pinned:N0} 個)" : "")),
            Kit.Line("クラウドにだけあるファイル", $"{r.CloudOnlyFiles:N0} 個 / {Fmt.Bytes(r.CloudOnlyBytes)}"),
        };
        if (r.Problems.Count > 0) items.Add(Kit.Issue(Level.Warn, $"同期できないファイルが {r.Problems.Count} 個あります", "名前を変えるか、場所を浅くしてください"));
        foreach (var p in r.Problems.Take(20)) items.Add(B.Cols("*,Auto", Kit.Line(Path.GetFileName(p.Path), p.Why, Ui.WarnB), Kit.Small("場所", () => Ask.Reveal(p.Path)).Margin(8, 0, 0, 0)));
        if (r.Conflicts.Count > 0) items.Add(Kit.Issue(Level.Info, $"同期がぶつかってできたコピーが {r.Conflicts.Count} 個あります", $"名前の最後に「-{Environment.MachineName}」が付いたファイルです。中身を見比べて、要らない方を消してください"));
        foreach (var f in r.Conflicts.Take(15)) items.Add(FileRow(f));
        Kit.Fill(_od, items);
    }
}
