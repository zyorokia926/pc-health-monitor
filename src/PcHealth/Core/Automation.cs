using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PcHealth.Core;

/// <summary>"When X stays above / below Y for N minutes, do Z" (feature 36).</summary>
public sealed class Rule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public bool Enabled { get; set; } = true;
    public string Metric { get; set; } = "gputemp";
    /// <summary>"&gt;" or "&lt;".</summary>
    public string Op { get; set; } = ">";
    public double Value { get; set; } = 85;
    public int Minutes { get; set; } = 5;
    /// <summary>notify, plan:saver, plan:balanced, plan:high, run (Arg = program), widget.</summary>
    public string Action { get; set; } = "notify";
    public string Arg { get; set; } = "";
    public DateTime? LastFired { get; set; }
}

/// <summary>A job run at a set time (feature 40).</summary>
public sealed class ScheduledJob
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public bool Enabled { get; set; } = true;
    /// <summary>cleanup, checkup, report, speedtest.</summary>
    public string Kind { get; set; } = "cleanup";
    /// <summary>daily, or a weekday: mon … sun, or monthly (the 1st).</summary>
    public string When { get; set; } = "sun";
    public int Hour { get; set; } = 12;
    public DateTime? LastRun { get; set; }
    public string LastResult { get; set; } = "";
}

public static class Metrics
{
    public static readonly (string Key, string Name, string Unit)[] All =
    {
        ("cpu", "CPU の使用率", "%"), ("gpu", "GPU の使用率", "%"), ("mem", "メモリの使用率", "%"),
        ("gputemp", "GPU の温度", "°C"), ("boardtemp", "マザーボード付近の温度", "°C"), ("ssdtemp", "SSD の温度", "°C"),
        ("power", "PC 全体の消費電力", "W"), ("netdown", "受信の速さ", "Mbps"), ("cfree", "C: の空き", "%"),
    };

    public static readonly (string Key, string Name)[] Actions =
    {
        ("notify", "通知する"), ("plan:saver", "電源プランを省電力にする"), ("plan:balanced", "電源プランをバランスにする"),
        ("plan:high", "電源プランを高パフォーマンスにする"), ("run", "アプリを起動する"), ("widget", "ウィジェットを出す"),
    };

    public static string Name(string key) => All.FirstOrDefault(m => m.Key == key).Name ?? key;
    public static string Unit(string key) => All.FirstOrDefault(m => m.Key == key).Unit ?? "";
    public static string ActionName(string key) => Actions.FirstOrDefault(a => a.Key == key).Name ?? key;

    public static double? Value(string key, Snapshot s)
    {
        switch (key)
        {
            case "cpu": return s.Cpu;
            case "gpu": return s.Gpu?.Util;
            case "mem": return s.MemPercent;
            case "gputemp": return s.Gpu?.Temp;
            case "boardtemp": return s.Acpi;
            case "ssdtemp": return s.Disks.Where(d => d.Temp != null).Select(d => d.Temp).DefaultIfEmpty(null).Max();
            case "power": return App.Hub?.Power.Current?.Wall;
            case "netdown": return s.NetDown * 8 / 1e6;
            case "cfree":
                try
                {
                    var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
                    return d.TotalSize > 0 ? d.AvailableFreeSpace * 100.0 / d.TotalSize : null;
                }
                catch (Exception) { return null; }
            default: return null;
        }
    }

    public static string Describe(Rule r) =>
        $"{Name(r.Metric)} が {r.Value:0.#} {Unit(r.Metric)} {(r.Op == ">" ? "を超えた" : "を下回った")}状態が {r.Minutes} 分続いたら → {ActionName(r.Action)}{(r.Action == "run" && r.Arg.Length > 0 ? $" ({Path.GetFileName(r.Arg)})" : "")}";
}

public sealed class Automation
{
    private readonly Hub _hub;
    private readonly Dictionary<string, DateTime> _since = new();
    private DateTime _activeSince = DateTime.Now, _lastBreakNote = DateTime.MinValue;
    public string? GameName { get; private set; }
    private string? _planBeforeGame;
    private readonly List<int> _paused = new();

    public Automation(Hub hub) => _hub = hub;

    public static class Plans
    {
        public const string Saver = "a1841308-3541-4fab-bc81-f71556f20b4a", Balanced = "381b4222-f694-41f0-9685-ff5bb260df2e", High = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

        /// <summary>The plan for "saver" / "balanced" / "high", by its well-known id, else by its name.</summary>
        public static string? Find(string kind)
        {
            var list = PowerPlan.List();
            string id = kind switch { "saver" => Saver, "high" => High, _ => Balanced };
            if (list.Any(p => p.Guid.Equals(id, StringComparison.OrdinalIgnoreCase))) return id;
            var words = kind switch { "saver" => new[] { "省電力", "saver" }, "high" => new[] { "高パフォーマンス", "究極", "high", "ultimate" }, _ => new[] { "バランス", "balanced" } };
            return list.FirstOrDefault(p => words.Any(w => p.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))?.Guid;
        }

        public static string? Active() => PowerPlan.List().FirstOrDefault(p => p.Active)?.Guid;
    }

    /// <summary>Notifications are held back in the quiet hours and while a game runs (feature 38).</summary>
    public bool Quiet
    {
        get
        {
            var s = _hub.Settings;
            if (s.GameMode && s.GameQuiet && GameName != null) return true;
            if (!s.QuietHours) return false;
            int h = DateTime.Now.Hour;
            return s.QuietFrom <= s.QuietTo ? h >= s.QuietFrom && h < s.QuietTo : h >= s.QuietFrom || h < s.QuietTo;
        }
    }

    // ------------------------------------------------------------ every sample

    public void OnSample(Snapshot s)
    {
        foreach (var r in _hub.Settings.Rules.Where(r => r.Enabled))
        {
            var v = Metrics.Value(r.Metric, s);
            bool hit = v is double x && (r.Op == ">" ? x > r.Value : x < r.Value);
            if (!hit) { _since.Remove(r.Id); continue; }
            if (!_since.TryGetValue(r.Id, out var since)) { _since[r.Id] = DateTime.Now; continue; }
            if (DateTime.Now - since < TimeSpan.FromMinutes(Math.Max(0, r.Minutes))) continue;
            if (r.LastFired is DateTime lf && DateTime.Now - lf < TimeSpan.FromMinutes(30)) continue;
            r.LastFired = DateTime.Now;
            _ = Fire(r, v!.Value);
        }
    }

    private async Task Fire(Rule r, double value)
    {
        string what = $"{Metrics.Name(r.Metric)} {value:0.#} {Metrics.Unit(r.Metric)}";
        try
        {
            switch (r.Action)
            {
                case "notify":
                    break;
                case "plan:saver" or "plan:balanced" or "plan:high":
                {
                    var before = Plans.Active();
                    var target = Plans.Find(r.Action[5..]);
                    if (target != null && target != before && PowerPlan.SetActive(target) && before != null)
                        ChangeLog.Add("powerplan", $"ルールで電源プランを切り替えました ({Metrics.ActionName(r.Action)})", what, undo: before);
                    break;
                }
                case "run":
                    if (r.Arg.Length > 0) Process.Start(new ProcessStartInfo(r.Arg) { UseShellExecute = true });
                    break;
                case "widget":
                    await _hub.UiInvoke(() => App.Current.ShowWidget(true));
                    break;
            }
        }
        catch (Exception) { }
        await _hub.UiInvoke(() => _hub.Raise(new Alert { Key = "rule:" + r.Id, Level = Level.Info, Title = "ルールが動きました: " + Metrics.ActionName(r.Action), Detail = Metrics.Describe(r) + $"\nいま: {what}" }));
        _hub.Settings.Save();
    }

    // ------------------------------------------------------------ every few seconds: games, breaks, jobs

    public async Task Loop(CancellationToken ct)
    {
        int n = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                Game();
                Break();
                if (n % 12 == 0) await Jobs(ct);
            }
            catch (Exception) { }
            n++;
            try { await Task.Delay(TimeSpan.FromSeconds(5), ct); } catch (OperationCanceledException) { break; }
        }
        EndGame();
    }

    private static readonly string[] GamePaths = { @"\steamapps\", @"\Epic Games\", @"\Riot Games\", @"\XboxGames\", @"\HoYoPlay\games\", @"\Battle.net\", @"\Ubisoft Game Launcher\games\", @"\EA Games\", @"\GOG Galaxy\Games\", @"\SEGA\", @"\Minecraft" };
    private static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase) { "explorer", "chrome", "msedge", "firefox", "brave", "opera", "vlc", "mpc-hc64", "Video.UI", "Microsoft.Media.Player", "ApplicationFrameHost", "PcHealth", "powerpnt", "Teams", "Zoom", "obs64", "steam", "EpicGamesLauncher", "Battle.net" };

    private void Game()
    {
        var s = _hub.Settings;
        if (!s.GameMode) { if (GameName != null) EndGame(); return; }
        var (name, path) = Foreground();
        bool game = name != null && !NotGames.Contains(name) &&
            (s.GameExtra.Contains(name, StringComparer.OrdinalIgnoreCase) || (path != null && GamePaths.Any(g => path.Contains(g, StringComparison.OrdinalIgnoreCase))) || IsFullscreen());
        if (game && GameName == null) StartGame(name!);
        // a game that is only in the background (alt-tab) still counts while its process runs
        else if (!game && GameName != null && Process.GetProcessesByName(GameName).Length == 0) EndGame();
    }

    private void StartGame(string name)
    {
        var s = _hub.Settings;
        GameName = name;
        if (s.GameHighPerformance)
        {
            _planBeforeGame = Plans.Active();
            if (Plans.Find("high") is { } high && high != _planBeforeGame) PowerPlan.SetActive(high);
        }
        foreach (var p in s.GamePause.SelectMany(Process.GetProcessesByName))
        {
            try
            {
                if (NtSuspendProcess(p.Handle) == 0) _paused.Add(p.Id);
            }
            catch (Exception) { }
        }
        _ = _hub.UiInvoke(() => _hub.Raise(new Alert { Key = "game", Level = Level.Info, Title = $"ゲームモード: {name}", Detail = (s.GameHighPerformance ? "電源プランを高パフォーマンスにしました。" : "") + (_paused.Count > 0 ? $"{_paused.Count} 個のアプリを一時停止しました。" : "") + (s.GameQuiet ? "ゲーム中は通知を止めます。" : "") }, toast: false));
    }

    public void EndGame()
    {
        if (GameName == null) return;
        foreach (var pid in _paused)
        {
            try { using var p = Process.GetProcessById(pid); NtResumeProcess(p.Handle); } catch (Exception) { }
        }
        _paused.Clear();
        if (_planBeforeGame != null) { PowerPlan.SetActive(_planBeforeGame); _planBeforeGame = null; }
        GameName = null;
    }

    private void Break()
    {
        var s = _hub.Settings;
        var idle = IdleTime();
        if (idle > TimeSpan.FromMinutes(5)) { _activeSince = DateTime.Now; return; }
        if (!s.BreakReminder || GameName != null) return;
        var active = DateTime.Now - _activeSince;
        if (active >= TimeSpan.FromMinutes(Math.Max(10, s.BreakMinutes)) && DateTime.Now - _lastBreakNote > TimeSpan.FromMinutes(Math.Max(10, s.BreakMinutes)))
        {
            _lastBreakNote = DateTime.Now;
            _ = _hub.UiInvoke(() => _hub.Raise(new Alert { Key = "break", Level = Level.Info, Title = "ひと休みしませんか", Detail = $"{active.TotalMinutes:0} 分つづけて使っています。目と肩を休めましょう。" }));
        }
    }

    // ------------------------------------------------------------ scheduled jobs

    public static readonly (string Key, string Name)[] JobKinds =
    {
        ("cleanup", "一時ファイルなどの掃除 (ごみ箱は除く)"), ("checkup", "点検 (ディスク・バックアップ・温度)"), ("report", "診断レポートを作る"), ("speedtest", "回線の速度を測る"),
    };

    public static readonly (string Key, string Name)[] WhenChoices =
    {
        ("daily", "毎日"), ("mon", "毎週月曜"), ("tue", "毎週火曜"), ("wed", "毎週水曜"), ("thu", "毎週木曜"), ("fri", "毎週金曜"), ("sat", "毎週土曜"), ("sun", "毎週日曜"), ("monthly", "毎月1日"),
    };

    public static bool Due(ScheduledJob j, DateTime now)
    {
        if (!j.Enabled || now.Hour < j.Hour) return false;
        bool today = j.When switch
        {
            "daily" => true,
            "monthly" => now.Day == 1,
            _ => now.DayOfWeek.ToString()[..3].Equals(j.When, StringComparison.OrdinalIgnoreCase),
        };
        return today && j.LastRun?.Date != now.Date;
    }

    private async Task Jobs(CancellationToken ct)
    {
        foreach (var j in _hub.Settings.Jobs.Where(j => Due(j, DateTime.Now)).ToList())
        {
            j.LastRun = DateTime.Now;
            j.LastResult = await RunJob(j.Kind, ct);
            _hub.Settings.Save();
            await _hub.UiInvoke(() => _hub.Raise(new Alert { Key = "job:" + j.Id, Level = Level.Info, Title = "予定の作業をしました: " + JobKinds.FirstOrDefault(k => k.Key == j.Kind).Name, Detail = j.LastResult }));
        }
    }

    public static async Task<string> RunJob(string kind, CancellationToken ct = default)
    {
        try
        {
            switch (kind)
            {
                case "cleanup":
                {
                    var (files, bytes) = await Task.Run(() =>
                    {
                        int f = 0; long b = 0;
                        foreach (var item in Cleaner.Items().Where(i => i.DefaultOn && !i.IsRecycleBin))
                        {
                            var (nf, nb) = Cleaner.Clean(item);
                            f += nf; b += nb;
                        }
                        return (f, b);
                    }, ct);
                    ChangeLog.Add("cleanup", "予定の掃除", $"{files:N0} 個 / {Fmt.Bytes(bytes)} を削除");
                    return $"{files:N0} 個のファイル ({Fmt.Bytes(bytes)}) を削除しました";
                }
                case "checkup":
                {
                    var (bk, disks) = await Task.Run(() => { TempWatch.Run(); return (Backup.Check(), DiskHealth.Read()); }, ct);
                    int warn = bk.Items.Count(i => i.Level >= Level.Warn) + disks.Count(d => d.Level >= Level.Warn) + TempWatch.Findings.Count(f => f.Level >= Level.Warn);
                    return warn == 0 ? "気になる点はありませんでした" : $"気になる点が {warn} 件あります。「点検」の画面で確かめてください";
                }
                case "report":
                {
                    var file = await Report.Create();
                    return "レポートを作りました: " + Path.GetFileName(file);
                }
                case "speedtest":
                {
                    var r = await SpeedTest.Run((_, _) => { }, ct);
                    return $"↓ {r.DownMbps:0.0} Mbps / ↑ {r.UpMbps:0.0} Mbps / 応答 {r.PingMs:0} ms";
                }
            }
        }
        catch (Exception ex) { return "失敗しました: " + ex.Message; }
        return "";
    }

    // ------------------------------------------------------------ Win32

    private static (string? Name, string? Path) Foreground()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero) return (null, null);
        GetWindowThreadProcessId(h, out uint pid);
        try
        {
            using var p = Process.GetProcessById((int)pid);
            string? path = null;
            try { path = p.MainModule?.FileName; } catch (Exception) { }
            return (p.ProcessName, path);
        }
        catch (Exception) { return (null, null); }
    }

    private static bool IsFullscreen()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero || h == GetShellWindow() || h == GetDesktopWindow()) return false;
        if (!GetWindowRect(h, out var r)) return false;
        var mon = MonitorFromWindow(h, 2);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref mi)) return false;
        return r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top && r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
    }

    public static TimeSpan IdleTime()
    {
        var li = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref li)) return TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - li.dwTime));
    }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)] private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO li);
    [DllImport("ntdll.dll")] private static extern int NtSuspendProcess(IntPtr process);
    [DllImport("ntdll.dll")] private static extern int NtResumeProcess(IntPtr process);
}
