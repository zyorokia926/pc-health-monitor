using System.Windows;
using System.Windows.Controls;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>Problems now, advice for this PC, the alert history, last-24h events, security and hardware.</summary>
public sealed class HealthPage : UserControl, IPage
{
    private readonly StackPanel _now = new(), _advice = new(), _alerts = new(), _events = new(), _security = new(), _hardware = new();

    public string Title => "健康チェック";
    public string Subtitle => App.Hub.Static == null ? "ハードウェア情報を読み込み中…" : $"最終確認 {DateTime.Now:HH:mm}  ・  イベントと Defender は2分ごとに確認";

    public HealthPage()
    {
        var alertsHead = B.Cols("*,Auto", B.T("警告の記録", "H2"), B.Btn("すべて既読にする", () => { App.Hub.MarkAllRead(); OnSlow(); }, "GhostBtn", ""));
        var left = B.V(
            B.Card(B.V(B.T("いま起きていること", "H2"), _now.Margin(0, 12, 0, 0))).Margin(0, 0, 12, 12),
            B.Card(B.V(B.T("このPCへの助言", "H2"), _advice.Margin(0, 12, 0, 0))).Margin(0, 0, 12, 12),
            B.Card(B.V(alertsHead, _alerts.Margin(0, 8, 0, 0))).Margin(0, 0, 12, 12));
        var right = B.V(
            B.Card(B.V(B.T("セキュリティ", "H2"), _security.Margin(0, 10, 0, 0))).Margin(0, 0, 12, 12),
            B.Card(B.V(B.T("直近24時間のできごと", "H2"), _events.Margin(0, 10, 0, 0))).Margin(0, 0, 12, 12),
            B.Card(B.V(B.T("構成", "H2"), _hardware.Margin(0, 10, 0, 0))).Margin(0, 0, 12, 12));
        Content = B.Scroll(B.Cols("*,*", left, right));
    }

    public void OnTick() { }

    public void OnSlow()
    {
        var hub = App.Hub;
        _now.Children.Clear();
        if (hub.Issues.Count == 0) _now.Children.Add(B.IssueRow(Level.Ok, "問題は見つかっていません", "温度・メモリ・ディスク・セキュリティは正常です。"));
        foreach (var i in hub.Issues) _now.Children.Add(B.IssueRow(i.Level, i.Title, i.Detail));

        _advice.Children.Clear();
        if (hub.Static == null) _advice.Children.Add(B.T("ハードウェア情報を読み込み中…", "Label"));
        foreach (var a in hub.Advice) _advice.Children.Add(B.IssueRow(a.Level, a.Title, a.Detail));

        _alerts.Children.Clear();
        if (hub.Alerts.Count == 0) _alerts.Children.Add(B.T("警告はまだありません", "Label"));
        foreach (var a in hub.Alerts.Take(40))
        {
            var row = B.Cols("Auto,*,Auto",
                B.Icon(Ui.LevelGlyph(a.Level), 14, Ui.LevelBrush(a.Level)).Margin(0, 2, 10, 0).With(t => t.VerticalAlignment = VerticalAlignment.Top),
                B.V(B.T(a.Title, "Body", 12.5, bold: !a.IsRead, wrap: true), B.T(a.Detail, "Label", 11.5, wrap: true)),
                B.T(a.Time.ToString("MM/dd HH:mm"), "Label", 11).Margin(10, 0, 0, 0));
            row.Margin = new Thickness(0, 6, 0, 6);
            row.Opacity = a.IsRead ? 0.6 : 1;
            _alerts.Children.Add(row);
        }

        _security.Children.Clear();
        var d = hub.Defender;
        if (d == null) _security.Children.Add(B.KV("Microsoft Defender", "確認中 (または他社のウイルス対策を使用中)"));
        else
        {
            _security.Children.Add(B.KV("リアルタイム保護", d.Realtime ? "オン" : "オフ", d.Realtime ? Ui.OkB : Ui.BadB));
            _security.Children.Add(B.KV("ウイルス対策", d.Antivirus ? "有効" : "無効", d.Antivirus ? Ui.OkB : Ui.BadB));
            _security.Children.Add(B.KV("定義の更新", d.SigAgeDays == 0 ? "今日" : $"{d.SigAgeDays} 日前", d.SigAgeDays >= 3 ? Ui.WarnB : Ui.OkB));
            if (d.SigVersion != null) _security.Children.Add(B.KV("定義のバージョン", d.SigVersion));
            _security.Children.Add(B.KV("クイック スキャン", d.QuickScanAgeDays > 10000 ? "未実行" : d.QuickScanAgeDays == 0 ? "今日" : $"{d.QuickScanAgeDays} 日前"));
            _security.Children.Add(B.KV("フル スキャン", d.FullScanAgeDays > 10000 ? "未実行" : $"{d.FullScanAgeDays} 日前", d.FullScanAgeDays > 10000 ? Ui.InfoB : null));
        }
        foreach (var (profile, on) in hub.Firewall)
            _security.Children.Add(B.KV($"ファイアウォール ({profile})", on == null ? "不明" : on.Value ? "オン" : "オフ", on == false ? Ui.WarnB : Ui.OkB));
        _security.Children.Add(B.KV("再起動の待ち", hub.PendingReboot ? "更新のための再起動が必要です" : "なし", hub.PendingReboot ? Ui.InfoB : Ui.OkB));

        _events.Children.Clear();
        var important = hub.Events.Where(e => e.Level >= Level.Warn).Take(20).ToList();
        int crashes = hub.Events.Count(e => e.Level == Level.Info);
        if (important.Count == 0) _events.Children.Add(B.IssueRow(Level.Ok, "重大なできごとはありません", "予期しないシャットダウン・停止エラー・ハードウェアやディスクのエラーは記録されていません。"));
        foreach (var e in important)
            _events.Children.Add(B.IssueRow(e.Level, $"{Health.TitleOf(e)}  ・  {e.Time:MM/dd HH:mm}", $"{e.Provider} (ID {e.Id})  {e.Message}"));
        if (crashes > 0)
        {
            var apps = hub.Events.Where(e => e.Level == Level.Info).GroupBy(e => e.Message).OrderByDescending(g => g.Count()).Take(5)
                .Select(g => $"{g.Key} ×{g.Count()}");
            _events.Children.Add(B.IssueRow(Level.Info, $"アプリのクラッシュ・応答なし: {crashes} 件", string.Join("、", apps)));
        }

        _hardware.Children.Clear();
        var s = hub.Static;
        if (s == null) { _hardware.Children.Add(B.T("読み込み中…", "Label")); return; }
        _hardware.Children.Add(B.KV("コンピューター名", s.Host));
        _hardware.Children.Add(B.KV("OS", s.Os));
        if (s.OsInstall is DateTime inst) _hardware.Children.Add(B.KV("OS のインストール日", inst.ToString("yyyy/MM/dd")));
        _hardware.Children.Add(B.KV("CPU", $"{s.CpuName}\n{s.Cores} コア / {s.Threads} スレッド  ・  マイクロコード {s.Microcode ?? "—"}"));
        _hardware.Children.Add(B.KV("メモリ", $"{s.RamGb:0.#} GB  ・  " + string.Join(" / ", s.Modules.Select(m => $"{m.Slot} {m.Gb:0}GB {m.Configured}MT/s"))));
        _hardware.Children.Add(B.KV("GPU", $"{(string.IsNullOrEmpty(s.GpuName) ? Nvml.Name : s.GpuName)}  ・  ドライバー {Nvml.Driver ?? s.GpuDriver}"));
        _hardware.Children.Add(B.KV("マザーボード", s.Board));
        _hardware.Children.Add(B.KV("BIOS", $"{s.BiosVersion}" + (s.BiosDate is DateTime bd ? $" ({bd:yyyy/MM/dd})" : "")));
        foreach (var disk in s.Disks.OrderBy(x => x.Number))
            _hardware.Children.Add(B.KV($"ディスク {disk.Number}", $"{disk.Model}  ・  {disk.Media} {disk.Bus}  ・  {Fmt.Bytes(disk.Size)}"));
        _hardware.Children.Add(B.KV("GPU スケジューリング", s.Hags == 2 ? "オン" : s.Hags == 1 ? "オフ" : "—"));
        _hardware.Children.Add(B.KV("起動した時刻", s.Boot.ToString("yyyy/MM/dd HH:mm")));
    }
}
