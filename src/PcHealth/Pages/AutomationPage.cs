using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>Rules, quiet hours, game mode, scheduled jobs, break reminders.</summary>
public sealed class AutomationPage : UserControl, IPage
{
    public string Title => "自動化";
    public string Subtitle => "ルール・通知を止める時間・ゲームモード・予定の作業・休憩のお知らせ";

    private static Settings S => App.Settings;
    private readonly StackPanel _rules = new(), _jobs = new(), _game = new(), _pause = new(), _extra = new();
    private readonly TextBlock _gameState = Kit.Note(""), _quietState = Kit.Note("");

    // the rule being written
    private string _metric = "gputemp", _op = ">", _action = "notify", _arg = "";
    private readonly TextBox _value = Kit.Field("85", 70, "しきい値"), _minutes = Kit.Field("5", 50, "続く時間 (分)");
    private readonly TextBlock _argText = Kit.Note("");

    // the job being written
    private string _jobKind = "cleanup", _jobWhen = "sun";
    private readonly TextBox _jobHour = Kit.Field("12", 50, "時刻");

    public AutomationPage()
    {
        var left = B.V(
            Kit.Section("ルール", "「○○が △△ を超えた状態が □ 分続いたら、こうする」を決めておけます。同じルールは30分に1回まで動きます", _rules,
                B.Card(B.V(
                    B.T("新しいルール", "Body", 13.5, bold: true),
                    Kit.Choice("見るもの", Metrics.All.Select(m => (m.Name, m.Key)).ToArray(), _metric, v => _metric = v),
                    Kit.Choice(null, new[] { ("を超えた", ">"), ("を下回った", "<") }, _op, v => _op = v),
                    B.H(Kit.Labeled("値", _value), Kit.Labeled("状態が", _minutes, "分続いたら")),
                    Kit.Choice("すること", Metrics.Actions.Select(a => (a.Name, a.Key)).ToArray(), _action, v => _action = v),
                    Kit.Buttons(B.Btn("起動するアプリを選ぶ", () => { if (Kit.OpenFile("アプリ|*.exe;*.bat;*.cmd;*.lnk|すべて|*.*") is { } f) { _arg = f; _argText.Text = "起動するアプリ: " + f; } }, "GhostBtn", ""),
                        B.Btn("ルールを足す", AddRule, "PrimaryBtn", "")),
                    _argText), 14).Margin(0, 8, 0, 0)),
            Kit.Section("予定の作業", "決まった日時に、掃除・点検・レポート・速度の測定をします。PC が切れていた日は、次に起動したときにします", _jobs,
                B.Card(B.V(
                    B.T("新しい予定", "Body", 13.5, bold: true),
                    Kit.Choice("すること", Automation.JobKinds.Select(k => (k.Name, k.Key)).ToArray(), _jobKind, v => _jobKind = v),
                    Kit.Choice("いつ", Automation.WhenChoices.Select(k => (k.Name, k.Key)).ToArray(), _jobWhen, v => _jobWhen = v),
                    Kit.Labeled("時刻", _jobHour, "時 以降"),
                    Kit.Buttons(B.Btn("予定を足す", AddJob, "PrimaryBtn", ""))), 14).Margin(0, 8, 0, 0)));

        var fromBox = Kit.Field(S.QuietFrom.ToString(), 50, "通知を止める開始時刻");
        var toBox = Kit.Field(S.QuietTo.ToString(), 50, "通知を止める終了時刻");
        void SaveQuiet()
        {
            if (int.TryParse(fromBox.Text, out int f) && f is >= 0 and <= 23) S.QuietFrom = f;
            if (int.TryParse(toBox.Text, out int t) && t is >= 0 and <= 23) S.QuietTo = t;
            S.Save();
            ShowQuiet();
        }
        fromBox.LostFocus += (_, _) => SaveQuiet();
        toBox.LostFocus += (_, _) => SaveQuiet();

        var breakBox = Kit.Field(S.BreakMinutes.ToString(), 50, "休憩のお知らせの間隔 (分)");
        breakBox.LostFocus += (_, _) => { if (int.TryParse(breakBox.Text, out int m) && m >= 10) { S.BreakMinutes = m; S.Save(); } else breakBox.Text = S.BreakMinutes.ToString(); };

        var pauseBox = Kit.Field("", 160, "一時停止するアプリの名前");
        var extraBox = Kit.Field("", 160, "ゲームとして扱うアプリの名前");

        var right = B.V(
            Kit.Section("通知を止める時間", "この時間は、Windows の通知を出しません (アプリの中の「お知らせ」には残ります)",
                Kit.Switch("決めた時間は通知を止める", null, S.QuietHours, v => { S.QuietHours = v; ShowQuiet(); }),
                B.H(Kit.Labeled("", fromBox, "時 から"), Kit.Labeled("", toBox, "時 まで")), _quietState),
            Kit.Section("ゲームモード", "ゲームを全画面で遊んでいるあいだ、電源プランを高パフォーマンスにし、選んだアプリを一時停止し、通知を止めます。ゲームを閉じると元に戻します",
                Kit.Switch("ゲームモードを使う", "Steam・Epic などのゲームのフォルダーにあるアプリと、全画面のアプリをゲームとみなします", S.GameMode, v => S.GameMode = v),
                Kit.Switch("電源プランを高パフォーマンスにする", null, S.GameHighPerformance, v => S.GameHighPerformance = v),
                Kit.Switch("ゲーム中は通知を止める", null, S.GameQuiet, v => S.GameQuiet = v),
                _gameState,
                B.T("ゲーム中に一時停止するアプリ", "Body", 13).Margin(0, 8, 0, 0), _pause,
                B.H(pauseBox, Kit.Small("足す", () => AddName(S.GamePause, pauseBox)).Margin(6, 0, 0, 0),
                    Kit.Small("動いているアプリから選ぶ", () => PickRunning(S.GamePause)).Margin(6, 0, 0, 0)).Margin(0, 4, 0, 0),
                Kit.Note("一時停止したアプリは、ゲームを閉じると動きだします。OneDrive やランチャーなど、裏で重いものを選ぶと効きます"),
                B.T("ゲームとして扱うアプリ (自動で見つからないもの)", "Body", 13).Margin(0, 8, 0, 0), _extra,
                B.H(extraBox, Kit.Small("足す", () => AddName(S.GameExtra, extraBox)).Margin(6, 0, 0, 0),
                    Kit.Small("動いているアプリから選ぶ", () => PickRunning(S.GameExtra)).Margin(6, 0, 0, 0)).Margin(0, 4, 0, 0)),
            Kit.Section("休憩のお知らせ", "キーボードやマウスを5分さわらないと休憩とみなし、数えなおします。ゲーム中は出しません",
                Kit.Switch("続けて使っていたら知らせる", null, S.BreakReminder, v => S.BreakReminder = v),
                Kit.Labeled("", breakBox, "分ごと")));

        Content = Kit.TwoColumns(left, right);
        ShowRules();
        ShowJobs();
        ShowNames();
        ShowQuiet();
    }

    public void OnTick() { }

    public void OnSlow()
    {
        var g = App.Hub.Automation.GameName;
        _gameState.Text = g != null ? $"いまゲーム中: {g}" : S.GameMode ? "ゲームを待っています" : "";
        ShowQuiet();
        ShowJobs();
    }

    private void ShowQuiet() =>
        _quietState.Text = App.Hub.Automation.Quiet ? "いま、通知を止めています" : S.QuietHours ? $"{S.QuietFrom}:00 〜 {S.QuietTo}:00 は通知を止めます" : "";

    private void ShowRules()
    {
        Kit.Fill(_rules, S.Rules.Select(r =>
        {
            var on = new CheckBox { Style = B.S("Switch"), IsChecked = r.Enabled, VerticalAlignment = VerticalAlignment.Center, ToolTip = Loc.T("オン / オフ") };
            System.Windows.Automation.AutomationProperties.SetName(on, Metrics.Describe(r));
            on.Checked += (_, _) => { r.Enabled = true; S.Save(); };
            on.Unchecked += (_, _) => { r.Enabled = false; S.Save(); };
            var text = B.V(B.T(Metrics.Describe(r), "Body", 12.5, wrap: true), r.LastFired is DateTime t ? B.T($"最後に動いた時刻: {Kit.Ago(t)}", "Label", 11) : null);
            var del = Kit.Small("消す", () => { S.Rules.Remove(r); S.Save(); ShowRules(); });
            return (UIElement)B.Cols("Auto,*,Auto", on, text.Margin(8, 0, 8, 0), del).Margin(0, 4, 0, 4);
        }), "まだルールはありません。下で作れます (例: GPU の温度が 85 °C を超えた状態が 5 分続いたら → 通知する)");
    }

    private void AddRule()
    {
        if (!double.TryParse(_value.Text, out double v)) { Ask.Info("値には数字を入れてください"); return; }
        if (!int.TryParse(_minutes.Text, out int m) || m < 0) { Ask.Info("続く時間には 0 以上の数字を入れてください"); return; }
        if (_action == "run" && _arg.Length == 0) { Ask.Info("「起動するアプリを選ぶ」でアプリを選んでください"); return; }
        S.Rules.Add(new Rule { Metric = _metric, Op = _op, Value = v, Minutes = m, Action = _action, Arg = _action == "run" ? _arg : "" });
        S.Save();
        ShowRules();
    }

    private void ShowJobs()
    {
        Kit.Fill(_jobs, S.Jobs.Select(j =>
        {
            string kind = Automation.JobKinds.FirstOrDefault(k => k.Key == j.Kind).Name ?? j.Kind;
            string when = Automation.WhenChoices.FirstOrDefault(k => k.Key == j.When).Name ?? j.When;
            var on = new CheckBox { Style = B.S("Switch"), IsChecked = j.Enabled, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(on, $"{when} {j.Hour}時 {kind}");
            on.Checked += (_, _) => { j.Enabled = true; S.Save(); };
            on.Unchecked += (_, _) => { j.Enabled = false; S.Save(); };
            var text = B.V(B.T($"{when} {j.Hour}:00 以降 ・ {kind}", "Body", 12.5, wrap: true),
                j.LastRun is DateTime t && j.LastResult.Length > 0 ? B.T($"前回 {Kit.Ago(t)}: {j.LastResult}", "Label", 11, wrap: true) : B.T("まだ動いていません", "Label", 11));
            var now = Kit.Act("今する", async () =>
            {
                j.LastResult = await Automation.RunJob(j.Kind);
                j.LastRun = DateTime.Now;
                S.Save();
                ShowJobs();
            });
            now.Padding = new Thickness(10, 3, 10, 4);
            var del = Kit.Small("消す", () => { S.Jobs.Remove(j); S.Save(); ShowJobs(); });
            return (UIElement)B.Cols("Auto,*,Auto,Auto", on, text.Margin(8, 0, 8, 0), now, del.Margin(6, 0, 0, 0)).Margin(0, 4, 0, 4);
        }), "まだ予定はありません");
    }

    private void AddJob()
    {
        if (!int.TryParse(_jobHour.Text, out int h) || h is < 0 or > 23) { Ask.Info("時刻には 0〜23 の数字を入れてください"); return; }
        // a job added after today's hour waits for its next day instead of starting at once
        var job = new ScheduledJob { Kind = _jobKind, When = _jobWhen, Hour = h };
        if (Automation.Due(job, DateTime.Now)) job.LastRun = DateTime.Now;
        S.Jobs.Add(job);
        S.Save();
        ShowJobs();
    }

    private void ShowNames()
    {
        Kit.Fill(_pause, S.GamePause.Select(n => NameRow(n, S.GamePause)), "まだありません");
        Kit.Fill(_extra, S.GameExtra.Select(n => NameRow(n, S.GameExtra)), "まだありません");
    }

    private UIElement NameRow(string name, List<string> list) =>
        Kit.Line(name, "", null, Kit.Small("外す", () => { list.Remove(name); S.Save(); ShowNames(); }));

    private void AddName(List<string> list, TextBox box)
    {
        var name = Path.GetFileNameWithoutExtension(box.Text.Trim());
        if (name.Length == 0 || list.Contains(name, StringComparer.OrdinalIgnoreCase)) return;
        list.Add(name);
        S.Save();
        box.Text = "";
        ShowNames();
    }

    /// <summary>A menu of the apps with a window that are running now.</summary>
    private void PickRunning(List<string> list)
    {
        var menu = new ContextMenu();
        var names = Process.GetProcesses().Where(p => { try { return p.MainWindowHandle != IntPtr.Zero && p.ProcessName != "PcHealth"; } catch (Exception) { return false; } })
            .Select(p => p.ProcessName).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n).ToList();
        foreach (var n in names)
        {
            var item = new MenuItem { Header = n };
            item.Click += (_, _) => { if (!list.Contains(n, StringComparer.OrdinalIgnoreCase)) { list.Add(n); S.Save(); ShowNames(); } };
            menu.Items.Add(item);
        }
        if (names.Count == 0) menu.Items.Add(new MenuItem { Header = Loc.T("ありません"), IsEnabled = false });
        menu.IsOpen = true;
    }
}
