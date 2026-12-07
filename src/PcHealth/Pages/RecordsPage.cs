using System.Windows;
using System.Windows.Controls;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>Exporting the records, the monthly report, comparing two periods, a summary for support, parts and warranties, and the undo history.</summary>
public sealed class RecordsPage : UserControl, IPage
{
    public string Title => "レポート";
    public string Subtitle => "記録の書き出し・月ごとのまとめ・期間の比較・サポート用のまとめ・部品と保証・変更の履歴";

    private static Settings S => App.Settings;
    private readonly StackPanel _compare = Kit.Holder("読み込み中…"), _parts = new(), _changes = new();
    private string _csvRange = "7";
    private string _compareKind = "month";
    private bool _loaded;

    // the part being written
    private string _partKind = "SSD / HDD";
    private readonly TextBox _pName = Kit.Field("", 260, "部品の名前"), _pInstalled = Kit.Field("", 100, "取り付けた日"), _pWarranty = Kit.Field("", 100, "保証が切れる日"),
        _pShop = Kit.Field("", 140, "買ったお店"), _pPrice = Kit.Field("", 90, "値段"), _pNote = Kit.Field("", 260, "メモ");

    public RecordsPage()
    {
        var left = B.V(
            Kit.Section("記録を書き出す (CSV)", "1分ごとの記録 (使用率・温度・電力・通信量) を Excel で開けるファイルにします",
                Kit.Choice("期間", new[] { ("きょう", "1"), ("7日", "7"), ("30日", "30"), ("今月", "this"), ("先月", "last") }, _csvRange, v => _csvRange = v),
                Kit.Buttons(Kit.Act("書き出す", ExportCsv, ""))),
            Kit.Section("月ごとのまとめ", "1か月の使った時間・電気代・温度・トラブルを前の月と比べた1枚のページを作ります。毎月のまとめは「自動化」の予定の作業でも作れます",
                Kit.Buttons(
                    Kit.Act("先月のまとめを作る", async () => Ask.Open(await Task.Run(() => Periods.MonthlyHtml(1))), ""),
                    Kit.Act("今月のまとめ (途中まで) を作る", async () => Ask.Open(await Task.Run(() => Periods.MonthlyHtml(0))), ""),
                    B.Btn("フォルダーを開く", () => { Directory.CreateDirectory(Report.Dir); Ask.Open(Report.Dir); }, "GhostBtn", ""))),
            Kit.Section("期間をくらべる", "今の期間と前の期間を並べます。赤は悪くなったもの、緑はよくなったものです",
                Kit.Choice(null, new[] { ("今月と先月", "month"), ("今週と先週", "week"), ("先月と先々月", "month1") }, _compareKind, v => { _compareKind = v; _ = LoadCompare(); }),
                _compare),
            Kit.Section("サポートに見せるまとめ", "PC の構成・状態・最近のトラブルを1枚にまとめます。ユーザー名・PC 名・IP アドレス・シリアル番号などは伏せ字にします。修理の相談や質問のときに添付できます",
                Kit.Buttons(
                    Kit.Act("PDF で作る", async () => Ask.Reveal(await SupportSummary.Create(true)), ""),
                    Kit.Act("Web ページで作る", async () => Ask.Open(await SupportSummary.Create(false)), ""))));
        var right = B.V(
            Kit.Section("部品と保証", "買った日・保証が切れる日を書いておくと、切れる30日前にお知らせします", _parts,
                B.Card(B.V(
                    B.T("部品を足す", "Body", 13.5, bold: true),
                    Kit.Choice("種類", PartsLog.Kinds.Select(k => (k, k)).ToArray(), _partKind, v => _partKind = v),
                    Kit.Labeled("名前", _pName),
                    B.H(Kit.Labeled("取り付けた日", _pInstalled), Kit.Labeled("  保証が切れる日", _pWarranty)),
                    B.H(Kit.Labeled("お店", _pShop), Kit.Labeled("  値段", _pPrice)),
                    Kit.Labeled("メモ", _pNote),
                    Kit.Note("日付は 2026/4/1 のように書いてください"),
                    Kit.Buttons(B.Btn("足す", AddPart, "PrimaryBtn", ""),
                        B.Btn("この PC の部品を読み取って足す", AddSuggested, "GhostBtn", ""))), 14).Margin(0, 8, 0, 0)),
            Kit.Section("変更の履歴", "このアプリが PC に加えた変更です。戻せるものは「元に戻す」で戻せます", _changes));
        Content = Kit.TwoColumns(left, right);
        ShowParts();
        ShowChanges();
        ChangeLog.Changed += OnChanged;
        Unloaded += (_, _) => ChangeLog.Changed -= OnChanged;
    }

    private void OnChanged() => Dispatcher.BeginInvoke(ShowChanges);

    public void OnTick() { }

    public void OnSlow()
    {
        if (_loaded) return;
        _loaded = true;
        _ = LoadCompare();
    }

    private async Task ExportCsv()
    {
        var today = DateTime.Today;
        var (from, to) = _csvRange switch
        {
            "this" => Periods.Month(0),
            "last" => Periods.Month(1),
            _ => (today.AddDays(1 - int.Parse(_csvRange)), today.AddDays(1)),
        };
        to = to.AddSeconds(-1);
        var file = Kit.SaveFile($"pc-record-{from:yyyyMMdd}-{to:yyyyMMdd}.csv", "CSV|*.csv");
        if (file == null) return;
        int n = await Task.Run(() => CsvExport.Write(file, from, to));
        if (n == 0) Ask.Info("この期間の記録はありませんでした");
        else Ask.Reveal(file);
    }

    private async Task LoadCompare()
    {
        Kit.Fill(_compare, Kit.Note("計算しています…"));
        var (ra, rb, la, lb) = _compareKind switch
        {
            "week" => (Periods.Week(0), Periods.Week(1), "今週", "先週"),
            "month1" => (Periods.Month(1), Periods.Month(2), "先月", "先々月"),
            _ => (Periods.Month(0), Periods.Month(1), "今月", "先月"),
        };
        var (a, b) = await Task.Run(() => (Periods.Compute(ra.From, ra.To), Periods.Compute(rb.From, rb.To)));
        var items = new List<UIElement>
        {
            B.Cols("*,90,90,90", B.T("", "Label", 12), Head(la), Head(lb), Head("差")).Margin(0, 4, 0, 4),
        };
        foreach (var (name, x, y, unit, fmt, worse) in Periods.Rows(a, b))
        {
            string X(double? v, bool has) => v is double d && has ? d.ToString(fmt) + " " + unit : "—";
            System.Windows.Media.Brush? fg = null;
            string diff = "";
            if (x is double xv && y is double yv && a.HasData && b.HasData)
            {
                double d = xv - yv;
                diff = (d > 0 ? "+" : "") + d.ToString(fmt);
                if (Math.Abs(d) > 0.0001 && unit is not "時間" and not "GB") fg = (d > 0) == worse ? Ui.BadB : Ui.OkB;
            }
            items.Add(B.Cols("*,90,90,90", B.T(name, "Body", 12.5, wrap: true), Cell(X(x, a.HasData)), Cell(X(y, b.HasData)), Cell(diff, fg)).Margin(0, 3, 0, 3));
        }
        if (!a.HasData && !b.HasData) items.Add(Kit.Note("まだ記録がありません。アプリを動かしているあいだ、1分ごとに記録します"));
        if (a.TopApps.Count > 0) items.Add(Kit.Note($"{la}に電気をいちばん使ったアプリ: " + string.Join("、", a.TopApps.Select(t => $"{t.Name} ({t.Wh / 1000:0.00} kWh)"))));
        Kit.Fill(_compare, items);
    }

    private static TextBlock Head(string t) => B.T(t, "Label", 12, bold: true).With(x => x.TextAlignment = TextAlignment.Right);
    private static TextBlock Cell(string t, System.Windows.Media.Brush? fg = null) => B.T(t, "Body", 12.5, fg ?? B.Br("Dim")).With(x => x.TextAlignment = TextAlignment.Right);

    private void ShowParts()
    {
        Kit.Fill(_parts, S.Parts.Select(p =>
        {
            var lines = new List<string>();
            if (p.Installed is DateTime i) lines.Add($"取り付け {i:yyyy/M/d} ({Age(i)})");
            if (p.WarrantyUntil is DateTime w) lines.Add(w < DateTime.Today ? $"保証は {w:yyyy/M/d} に切れました" : $"保証 {w:yyyy/M/d} まで (あと {(w - DateTime.Today).TotalDays:0} 日)");
            if (p.Shop.Length > 0) lines.Add(p.Shop);
            if (p.Price.Length > 0) lines.Add(p.Price);
            var fg = p.WarrantyUntil is DateTime ww && ww >= DateTime.Today && ww <= DateTime.Today.AddDays(30) ? Ui.WarnB : null;
            var text = B.V(B.T($"{p.Kind}  ・  {p.Name}", "Body", 12.5, bold: true, wrap: true), B.T(string.Join(" ・ ", lines), "Label", 11.5, fg, wrap: true),
                p.Note.Length > 0 ? B.T(p.Note, "Label", 11, wrap: true) : null);
            return (UIElement)B.Cols("*,Auto", text, Kit.Small("消す", () => { if (Ask.Yes($"「{p.Name}」を一覧から消しますか?")) { S.Parts.Remove(p); S.Save(); ShowParts(); } })).Margin(0, 4, 0, 4);
        }), "まだ部品はありません");
    }

    private static string Age(DateTime d)
    {
        var days = (DateTime.Today - d).TotalDays;
        return days >= 365 ? $"{days / 365:0.#} 年" : $"{days:0} 日";
    }

    private static DateTime? Date(TextBox t) => t.Text.Trim().Length == 0 ? null : DateTime.TryParse(t.Text.Trim(), out var d) ? d : DateTime.MinValue;

    private void AddPart()
    {
        if (_pName.Text.Trim().Length == 0) { Ask.Info("名前を入れてください"); return; }
        var inst = Date(_pInstalled);
        var war = Date(_pWarranty);
        if (inst == DateTime.MinValue || war == DateTime.MinValue) { Ask.Info("日付は 2026/4/1 のように書いてください"); return; }
        S.Parts.Add(new Part { Kind = _partKind, Name = _pName.Text.Trim(), Installed = inst, WarrantyUntil = war, Shop = _pShop.Text.Trim(), Price = _pPrice.Text.Trim(), Note = _pNote.Text.Trim() });
        S.Save();
        foreach (var t in new[] { _pName, _pInstalled, _pWarranty, _pShop, _pPrice, _pNote }) t.Text = "";
        ShowParts();
    }

    private void AddSuggested()
    {
        var found = PartsLog.Suggest(App.Hub.Static).Where(p => !S.Parts.Any(x => x.Name == p.Name)).ToList();
        if (found.Count == 0) { Ask.Info("新しく足せる部品は見つかりませんでした"); return; }
        if (!Ask.Yes($"次の {found.Count} 個を足しますか? 日付や保証はあとで書き足せません (消して足し直してください)。\n\n" + string.Join("\n", found.Select(p => $"{p.Kind}: {p.Name}")))) return;
        S.Parts.AddRange(found);
        S.Save();
        ShowParts();
    }

    private void ShowChanges()
    {
        Kit.Fill(_changes, ChangeLog.Items.Take(80).Select(c =>
        {
            var text = B.V(B.T(c.Title, "Body", 12.5, c.Undone ? B.Br("Dim") : null, wrap: true),
                B.T($"{Kit.Ago(c.Time)}{(c.Detail.Length > 0 ? " ・ " + c.Detail : "")}{(c.Undone ? " ・ 元に戻しました" : "")}", "Label", 11, wrap: true));
            UIElement? act = null;
            if (c.CanUndo)
            {
                var b = Kit.Act(c.Kind == "delete" ? "ごみ箱を開く" : "元に戻す", async () =>
                {
                    if (c.Kind != "delete" && !Ask.Yes($"「{c.Title}」を元に戻しますか?")) return;
                    Ask.Info(await ChangeLog.UndoAsync(c));
                    ShowChanges();
                });
                b.Padding = new Thickness(10, 3, 10, 4);
                act = b;
            }
            return (UIElement)B.Cols("*,Auto", text, act).Margin(0, 4, 0, 4);
        }), "まだ変更はありません");
    }
}
