using System.Text.Json;
using Microsoft.Win32;

namespace PcHealth.Core;

public sealed class Settings
{
    public bool StartMinimized { get; set; } = false;
    /// <summary>Show the start-up logo when the window opens at start-up.</summary>
    public bool Splash { get; set; } = true;
    /// <summary>With two or more monitors, open the main window on one that is not the primary monitor.</summary>
    public bool OpenOnSecondary { get; set; } = true;
    /// <summary>The first-run guide was closed (set at once for people who used an older version).</summary>
    public bool WelcomeDone { get; set; }
    public bool CloseToTray { get; set; } = true;
    public bool WidgetOnStart { get; set; } = true;
    public double? WidgetLeft { get; set; }
    public double? WidgetTop { get; set; }
    public double WidgetOpacity { get; set; } = 0.94;
    public bool WidgetClickThrough { get; set; }
    public bool WidgetLocked { get; set; }
    /// <summary>"desktop" = stays on the desktop behind windows, "top" = always on top.</summary>
    public string WidgetLayer { get; set; } = "desktop";
    /// <summary>"full" or "compact".</summary>
    public string WidgetSize { get; set; } = "full";
    public int IntervalMs { get; set; } = 1000;
    public int ChartSeconds { get; set; } = 60;
    public bool Notify { get; set; } = true;
    public bool NotifyNewDevice { get; set; } = true;
    public int LanScanMinutes { get; set; } = 15;
    public double? MainLeft { get; set; }
    public double? MainTop { get; set; }
    public double MainWidth { get; set; } = 1280;
    public double MainHeight { get; set; } = 820;
    public bool MainMaximized { get; set; }
    public List<string> SeenEvents { get; set; } = new();

    // ---- power and cost
    /// <summary>Electricity price in yen per kWh.</summary>
    public double PricePerKwh { get; set; } = 31;
    // ---- network
    /// <summary>Warn when one day's total traffic passes this many MB (0 = off).</summary>
    public double DailyDataLimitMb { get; set; } = 0;
    /// <summary>Warn when one app passes this many MB in a day (0 = off).</summary>
    public double AppDailyLimitMb { get; set; } = 0;
    public bool CountryAlert { get; set; } = true;
    public List<string> KnownCountries { get; set; } = new();
    /// <summary>Until this time new countries are learned quietly (the first day after the country data is downloaded).</summary>
    public DateTime CountryLearnUntil { get; set; } = DateTime.MinValue;
    public bool LeakAlert { get; set; } = true;
    /// <summary>Count frames per second of the app in front (needs the trace permission).</summary>
    public bool FpsEnabled { get; set; } = true;
    /// <summary>Small always-on-top FPS counter in a screen corner.</summary>
    public bool FpsOverlay { get; set; } = false;
    /// <summary>Use the GPU as little as possible: numbers and charts jump instead of gliding, no widget shadow, fewer redraws.</summary>
    public bool LowGpu { get; set; } = true;
    // ---- usability
    /// <summary>"dark" or "light" (applied after restart).</summary>
    public string Theme { get; set; } = "dark";
    /// <summary>"ja" or "en" (applied after restart).</summary>
    public string Language { get; set; } = "ja";
    public bool HotkeyEnabled { get; set; } = true;
    /// <summary>Like "Ctrl+Alt+H".</summary>
    public string Hotkey { get; set; } = "Ctrl+Alt+H";
    /// <summary>JSON feed {"version":"1.2.0","url":"https://…/setup.exe","notes":"…"}; empty = no update checks.</summary>
    public string UpdateFeedUrl { get; set; } = "";
    public bool AutoUpdateCheck { get; set; } = true;
    public string? SkippedVersion { get; set; }
    /// <summary>All desktop widgets. Empty on first run: filled from the single-widget fields above.</summary>
    public List<WidgetConfig> Widgets { get; set; } = new();
    /// <summary>Overview tiles shown as a pie instead of a line chart (cpu, mem, gpu, disk, net, temp).</summary>
    public List<string> OverviewPie { get; set; } = new();
    /// <summary>Make a weekly report automatically and compare it with the week before.</summary>
    public bool WeeklyReport { get; set; } = true;
    public DateTime? LastWeeklyReport { get; set; }

    // ---- simple / detailed view
    /// <summary>"simple" hides the technical pages from the side bar, "detail" shows everything.</summary>
    public string ViewMode { get; set; } = "detail";

    // ---- security watch
    /// <summary>Warn when apps, services, scheduled tasks, hosts / DNS or administrators change.</summary>
    public bool WatchSystemChanges { get; set; } = true;
    /// <summary>When the user said the BitLocker recovery key was saved somewhere safe.</summary>
    public DateTime? RecoveryKeySaved { get; set; }

    // ---- network watch
    public bool AutoSpeedTest { get; set; } = false;
    /// <summary>Hour of the day (0-23) for the automatic speed test.</summary>
    public int AutoSpeedTestHour { get; set; } = 4;
    public DateTime? LastAutoSpeedTest { get; set; }
    /// <summary>Scan the LAN every two minutes for 30 minutes after an unknown device appears.</summary>
    public bool WatchUnknownDevices { get; set; } = true;
    /// <summary>Saved Wake-on-LAN targets: "name|mac".</summary>
    public List<string> WakeTargets { get; set; } = new();

    // ---- automation
    public List<Rule> Rules { get; set; } = new();
    public bool QuietHours { get; set; } = false;
    public int QuietFrom { get; set; } = 23;
    public int QuietTo { get; set; } = 7;
    public bool GameMode { get; set; } = false;
    /// <summary>Process names (without .exe) paused while a game runs.</summary>
    public List<string> GamePause { get; set; } = new();
    /// <summary>Extra process names treated as games.</summary>
    public List<string> GameExtra { get; set; } = new();
    public bool GameHighPerformance { get; set; } = true;
    public bool GameQuiet { get; set; } = true;
    public List<ScheduledJob> Jobs { get; set; } = new();
    public bool BreakReminder { get; set; } = false;
    public int BreakMinutes { get; set; } = 60;

    // ---- records
    public List<Part> Parts { get; set; } = new();

    // ---- devices
    public bool UpsShutdown { get; set; } = false;
    /// <summary>Shut down when the UPS battery falls to this percent.</summary>
    public int UpsPercent { get; set; } = 30;
    /// <summary>…or after this many minutes on battery (0 = only the percent).</summary>
    public int UpsMinutes { get; set; } = 10;
    public bool UsbLog { get; set; } = true;
    /// <summary>Names the user gave the fans (fan id → name), see Pages/FansPage.cs.</summary>
    public Dictionary<string, string> FanNames { get; set; } = new();

    // ---- other PCs and the phone view
    /// <summary>Answer other copies of this app on the LAN with a short summary.</summary>
    public bool ShareOnLan { get; set; } = false;
    /// <summary>Only copies that know this word see each other (empty = any copy on the LAN).</summary>
    public string LanKey { get; set; } = "";
    public bool WebView { get; set; } = false;
    public int WebPort { get; set; } = 8787;
    public string WebToken { get; set; } = Guid.NewGuid().ToString("N")[..12];

    private static readonly string Dir = Paths.Data;
    private static readonly string FilePath = System.IO.Path.Combine(Dir, "settings.json");

    public static Settings Load()
    {
        // falls back to settings.json.bak when the file was cut off by a power loss
        return SafeFile.LoadJson<Settings>(FilePath) ?? new Settings();
    }

    /// <summary>Set after settings were imported from a file: the app is about to restart, and must not write its old settings over them.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public static bool Frozen { get; set; }

    public void Save()
    {
        if (Frozen) return;
        try
        {
            Directory.CreateDirectory(Dir);
            if (SeenEvents.Count > 2000) SeenEvents = SeenEvents.Skip(SeenEvents.Count - 2000).ToList();
            SafeFile.Write(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }), backup: true);
        }
        catch (Exception ex) { ErrorLog.Write("settings save", ex); }
    }

    /// <summary>Moves the old single-widget settings into <see cref="Widgets"/> once.</summary>
    public void Migrate()
    {
        if (Widgets.Count == 0)
            Widgets.Add(new WidgetConfig
            {
                Id = "main", Left = WidgetLeft, Top = WidgetTop, Opacity = WidgetOpacity, ClickThrough = WidgetClickThrough,
                Locked = WidgetLocked, Layer = WidgetLayer, Size = WidgetSize, Visible = WidgetOnStart,
            });
    }

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "PcHealth";

    public static bool StartsWithWindows
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(RunName) != null;
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey, true);
            if (value) k.SetValue(RunName, $"\"{Environment.ProcessPath}\" --minimized");
            else k.DeleteValue(RunName, false);
        }
    }
}

/// <summary>One desktop widget: where it sits, how it looks and which rows it shows.</summary>
public sealed class WidgetConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public bool Visible { get; set; } = true;
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double Opacity { get; set; } = 0.94;
    public bool ClickThrough { get; set; }
    public bool Locked { get; set; }
    public string Layer { get; set; } = "desktop";
    public string Size { get; set; } = "full";
    /// <summary>Rows to show, in order. Keys: cpu, mem, gpu, temp, disk, net, power, fps, score, cost, clock.</summary>
    public List<string> Items { get; set; } = new() { "score", "cpu", "mem", "gpu", "temp", "disk", "net", "power" };
    /// <summary>Panel look: "glass" (default), "solid", "clear" (see-through), "light", "dark".</summary>
    public string Look { get; set; } = "glass";
    /// <summary>Accent for the rings and bars: "auto" keeps each row's own colors.</summary>
    public string Accent { get; set; } = "auto";

    public static readonly (string Key, string Name)[] AllItems =
    {
        ("score", "総合スコア"), ("cpu", "CPU"), ("mem", "メモリ"), ("gpu", "GPU"), ("temp", "温度"), ("disk", "ディスク"),
        ("net", "ネットワーク"), ("power", "消費電力"), ("cost", "今日の電気代"), ("fps", "フレームレート (FPS)"), ("clock", "時計"),
    };
}
