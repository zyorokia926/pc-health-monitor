using System.Windows;
using System.Windows.Threading;
using PcHealth.Core;

namespace PcHealth;

public partial class App : Application
{
    public static Hub Hub { get; private set; } = null!;
    public static Settings Settings { get; private set; } = null!;
    public static Tray? Tray { get; private set; }

    private static Mutex? _mutex;
    private readonly CancellationTokenSource _stop = new();
    private static EventWaitHandle? _showSignal;
    private MainWindow? _main;
    private readonly Dictionary<string, WidgetWindow> _widgets = new();

    public static new App Current => (App)Application.Current;

    public static readonly string DataDir = Paths.Data;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // powercfg / netsh print in the console code page (Shift_JIS on Japanese Windows)
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        // test hook: runs the same delete routine the cleanup page uses on a test folder, writes the result next to it
        int ct = Array.IndexOf(e.Args, "--clean-test");
        if (ct >= 0 && ct + 1 < e.Args.Length)
        {
            int files = 0; long bytes = 0;
            Cleaner.CleanFolder(e.Args[ct + 1], DateTime.Now.AddHours(-24), ref files, ref bytes);
            File.WriteAllText(e.Args[ct + 1].TrimEnd('\\') + ".result.txt", $"{files} {bytes}");
            Shutdown();
            return;
        }
        int rt = Array.IndexOf(e.Args, "--report-test");
        if (rt >= 0 && rt + 1 < e.Args.Length)
        {
            // test hook: writes a diagnostic report from a short sampling run, copies it to the given path
            Settings = Settings.Load();
            Settings.Migrate();
            Hub = new Hub(Dispatcher, Settings);
            Hub.Start();
            var target = e.Args[rt + 1];
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            timer.Tick += async (_, _) =>
            {
                timer.Stop();
                try { File.Copy(e.Args.Contains("--weekly") ? await Report.Create(Weekly.Compute(DateTime.Now), Weekly.Previous(DateTime.Now)) : await Report.Create(), target, true); } catch (Exception ex) { File.WriteAllText(target + ".error.txt", ex.ToString()); }
                Hub.Dispose();
                Shutdown();
            };
            timer.Start();
            return;
        }
        bool uninstall = e.Args.Contains("--uninstall");
        if (uninstall || Installer.IsSetupRun(e.Args))
        {
            if (uninstall && e.Args.Contains("--quiet")) { Installer.Uninstall(false); Shutdown(); return; }
            if (!uninstall && e.Args.Contains("--quiet"))
            {
                // silent install: desktop shortcut + start with Windows, then launch the installed copy
                Installer.Install(true, true, _ => { });
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Installer.InstalledExe) { UseShellExecute = true, WorkingDirectory = Installer.InstallDir });
                Shutdown();
                return;
            }
            var setup = new SetupWindow(uninstall);
            setup.Closed += (_, _) => Shutdown();
            setup.Show();
            return;
        }
        _mutex = new Mutex(true, "PcHealth.SingleInstance.v1", out bool first);
        if (!first)
        {
            // already running: ask that copy to show its window
            try { EventWaitHandle.OpenExisting("PcHealth.Show.v1").Set(); } catch (Exception) { }
            Shutdown();
            return;
        }
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "PcHealth.Show.v1");
        new Thread(() =>
        {
            while (_showSignal.WaitOne()) Dispatcher.BeginInvoke(ShowMain);
        }) { IsBackground = true, Name = "show-signal" }.Start();

        DispatcherUnhandledException += OnUnhandled;
        Directory.CreateDirectory(DataDir);

        Settings = Settings.Load();
        Settings.Migrate();
        Controls.Glide.Off = Settings.LowGpu;
        if (Settings.LowGpu)
        {
            // the few animations left (page fades, hover colors) draw at most 20 frames a second
            System.Windows.Media.Animation.Timeline.DesiredFrameRateProperty.OverrideMetadata(
                typeof(System.Windows.Media.Animation.Timeline), new FrameworkPropertyMetadata { DefaultValue = 20 });
        }
        if (Settings.Theme == "light")
            Resources.MergedDictionaries[0] = new ResourceDictionary { Source = new Uri("pack://application:,,,/Themes/Light.xaml") };
        // glass cards cast a soft shadow on the light theme; low-GPU mode leaves it out (each shadow is drawn off-screen)
        if (!Settings.LowGpu && Controls.Glass.Shadow(Settings.Theme == "light") is { } shadow)
        {
            shadow.Freeze();
            Resources["CardShadow"] = shadow;
        }
        Loc.Init(Settings.Language);
        Hub = new Hub(Dispatcher, Settings);
        Tray = new Tray();
        Hub.AlertRaised += a => Tray?.Notify(a);
        Hub.Start();
        Pages.FpsOverlay.Apply();
        Hotkey.Apply();
        _ = Updater.Loop(_stop.Token);

        bool minimized = e.Args.Contains("--minimized");
        if (Settings.WidgetOnStart || e.Args.Contains("--widget")) ShowWidget(true);
        if (!minimized && !Settings.StartMinimized) ShowMain();
        int pageArg = Array.IndexOf(e.Args, "--page");
        if (pageArg >= 0 && pageArg + 1 < e.Args.Length)
        {
            ShowMain();
            _main?.Select(e.Args[pageArg + 1]);
        }
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try { File.AppendAllText(System.IO.Path.Combine(DataDir, "error.log"), $"{DateTime.Now:s} {e.Exception}\n\n"); } catch (Exception) { }
        e.Handled = true;
    }

    public void ShowMain()
    {
        if (_main == null)
        {
            _main = new MainWindow();
            _main.Closed += (_, _) => _main = null;
        }
        _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
        _main.Topmost = true;
        _main.Topmost = false;
        _main.Focus();
    }

    public bool WidgetVisible => _widgets.Values.Any(w => w.IsVisible);

    /// <summary>Shows every widget marked visible (the first one if none is), or closes them all.</summary>
    public void ShowWidget(bool show)
    {
        var all = Settings.Widgets;
        if (show)
        {
            if (all.Count == 0) Settings.Migrate();
            if (!all.Any(w => w.Visible)) all[0].Visible = true;
            foreach (var c in all.Where(w => w.Visible)) Open(c);
        }
        else CloseAll();
        Settings.WidgetOnStart = show;
        Settings.Save();
        WidgetChanged?.Invoke();
    }

    private void Open(WidgetConfig c)
    {
        if (!_widgets.TryGetValue(c.Id, out var w))
        {
            w = new WidgetWindow(c);
            _widgets[c.Id] = w;
            w.Closed += (_, _) => { if (_widgets.TryGetValue(c.Id, out var x) && x == w) _widgets.Remove(c.Id); };
        }
        w.Show();
    }

    private void CloseAll()
    {
        foreach (var w in _widgets.Values.ToList()) w.Close();
        _widgets.Clear();
    }

    /// <summary>Hides one widget; hiding the last one turns widgets off.</summary>
    public void HideWidget(WidgetConfig c)
    {
        if (_widgets.Values.Count(w => w.IsVisible) <= 1) { ShowWidget(false); return; }
        c.Visible = false;
        if (_widgets.TryGetValue(c.Id, out var w)) w.Close();
        Settings.Save();
        WidgetChanged?.Invoke();
    }

    public void SetWidgetVisible(WidgetConfig c, bool visible)
    {
        if (!visible) { HideWidget(c); return; }
        c.Visible = true;
        Open(c);
        Settings.WidgetOnStart = true;
        Settings.Save();
        WidgetChanged?.Invoke();
    }

    public WidgetConfig AddWidget()
    {
        var c = new WidgetConfig { Size = "compact", Items = new() { "clock", "power", "cost", "fps", "temp" } };
        var wa = SystemParameters.WorkArea;
        c.Left = wa.Left + 40 + 30 * Settings.Widgets.Count;
        c.Top = wa.Top + 40 + 30 * Settings.Widgets.Count;
        Settings.Widgets.Add(c);
        SetWidgetVisible(c, true);
        return c;
    }

    public void RemoveWidget(WidgetConfig c)
    {
        if (_widgets.TryGetValue(c.Id, out var w)) w.Close();
        Settings.Widgets.Remove(c);
        if (Settings.Widgets.Count == 0) Settings.Migrate();
        Settings.Save();
        WidgetChanged?.Invoke();
    }

    /// <summary>Re-creates one widget (or all) after its look changed.</summary>
    public void RebuildWidget(WidgetConfig? c = null)
    {
        foreach (var cfg in c != null ? new[] { c } : Settings.Widgets.ToArray())
        {
            if (!_widgets.TryGetValue(cfg.Id, out var w)) continue;
            w.Close();
            _widgets.Remove(cfg.Id);
            Open(cfg);
        }
    }

    public event Action? WidgetChanged;

    /// <summary>Closes this copy and starts a new one (after a theme or language change).</summary>
    public void Restart()
    {
        Settings.Save();
        try { _mutex?.ReleaseMutex(); _mutex?.Dispose(); _mutex = null; } catch (Exception) { }
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false });
        ExitApp();
    }

    public void ExitApp()
    {
        _stop.Cancel();
        Hotkey.Dispose();
        Settings.Save();
        CloseAll();
        _main?.Close();
        Tray?.Dispose();
        Hub.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Tray?.Dispose();
        base.OnExit(e);
    }
}
