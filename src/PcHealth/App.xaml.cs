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
    private bool _splash;
    private readonly Dictionary<string, WidgetWindow> _widgets = new();

    public static new App Current => (App)Application.Current;

    public static readonly string DataDir = Paths.Data;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (FanAgent.IsAgentRun(e.Args))
        {
            // the fan agent (SYSTEM, no window): Core/FanAgent.cs
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            new Thread(() =>
            {
                try { FanAgent.Run(e.Args); }
                finally { Dispatcher.BeginInvoke(() => Shutdown()); }
            }) { Name = "fan agent" }.Start();
            return;
        }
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
        bool first = true;
        int splashShots = Array.IndexOf(e.Args, "--splash-shots");
        int lanTest = Array.IndexOf(e.Args, "--lan-test");
        bool shotRun = e.Args.Contains("--shots") || splashShots >= 0 || lanTest >= 0; // test copy runs beside the installed one
        _mutex = shotRun ? null : new Mutex(true, "PcHealth.SingleInstance.v1", out first);
        if (!first)
        {
            // already running: ask that copy to show its window
            try { EventWaitHandle.OpenExisting("PcHealth.Show.v1").Set(); } catch (Exception) { }
            Shutdown();
            return;
        }
        if (!shotRun)
        {
            _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "PcHealth.Show.v1");
            new Thread(() =>
            {
                while (_showSignal.WaitOne()) Dispatcher.BeginInvoke(() => ShowMain(launched: true)); // the exe was started again: a start-up, so the logo plays
            }) { IsBackground = true, Name = "show-signal" }.Start();
        }

        DispatcherUnhandledException += OnUnhandled;
        // errors on worker threads and in fire-and-forget tasks are recorded too (the app keeps running where it can)
        AppDomain.CurrentDomain.UnhandledException += (_, ev) =>
        {
            if (ev.ExceptionObject is Exception ex) ErrorLog.Write(ev.IsTerminating ? "fatal" : "thread", ex);
            if (ev.IsTerminating) try { Settings?.Save(); } catch (Exception) { }
        };
        TaskScheduler.UnobservedTaskException += (_, ev) => { ErrorLog.Write("task", ev.Exception); ev.SetObserved(); };
        Directory.CreateDirectory(DataDir);

        bool fresh = !File.Exists(Paths.File("settings.json")) && !File.Exists(Paths.File("settings.json.bak"));
        Settings = Settings.Load();
        Settings.Migrate();
        if (fresh) Settings.ViewMode = "simple"; // new users start with the shorter menu; the welcome guide lets them switch
        else Settings.WelcomeDone = true;          // people updating from an older version skip the guide
        Controls.Glide.Off = Settings.LowGpu;
        if (Settings.LowGpu)
        {
            // drawn by the CPU: the graphics driver (D3D, shader compiler) is never loaded, about 50 MB less memory
            // while the app waits in the tray with its widget; the window costs a few % more CPU while it is open
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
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
        if (!shotRun) Hotkey.Apply();
        _ = Updater.Loop(_stop.Token);

        bool minimized = e.Args.Contains("--minimized");
        _splash = (!shotRun && Settings.Splash) || splashShots >= 0; // only the window opened at start-up shows the logo
        if (splashShots >= 0 && splashShots + 1 < e.Args.Length) { RunSplashShots(e.Args[splashShots + 1]); return; }
        if (lanTest >= 0 && lanTest + 1 < e.Args.Length) { RunLanTest(e.Args[lanTest + 1]); return; }
        if (Settings.WidgetOnStart || e.Args.Contains("--widget")) ShowWidget(true);
        if (!minimized && !Settings.StartMinimized) ShowMain();
        int pageArg = Array.IndexOf(e.Args, "--page");
        if (pageArg >= 0 && pageArg + 1 < e.Args.Length)
        {
            ShowMain();
            _main?.Select(e.Args[pageArg + 1]);
        }
        _splash = false;
        int shots = Array.IndexOf(e.Args, "--shots");
        if (shots >= 0 && shots + 1 < e.Args.Length)
            RunShots(e.Args[shots + 1], shots + 2 < e.Args.Length && !e.Args[shots + 2].StartsWith("--") ? e.Args[shots + 2].Split(',') : null);
    }

    /// <summary>Test hook: opens the window with the start-up logo and saves a picture every 150 ms (splash_NN.png) for 2.7 s, then quits.</summary>
    private void RunSplashShots(string dir)
    {
        Directory.CreateDirectory(dir);
        ShowMain();
        _splash = false;
        int n = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) =>
        {
            try
            {
                if (_main?.Content is FrameworkElement root && root.ActualWidth > 0)
                {
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    bmp.Render(root);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    using var fs = File.Create(System.IO.Path.Combine(dir, $"splash_{n++:00}_{sw.ElapsedMilliseconds}ms.png"));
                    enc.Save(fs);
                }
            }
            catch (Exception ex) { File.AppendAllText(System.IO.Path.Combine(dir, "shots-error.txt"), ex + Environment.NewLine); }
            if (sw.ElapsedMilliseconds < 2700) return;
            timer.Stop();
            File.WriteAllText(System.IO.Path.Combine(dir, "errors.txt"), $"errors: {ErrorLog.Count}");
            ExitApp();
        };
        timer.Start();
    }

    /// <summary>
    /// Test hook: opens the device page in 3D, measures the CPU the 3D view costs for 5 s, then runs one
    /// network scan (how long, how many devices, when they appeared), saves pictures (lan_*.png) and lan-test.txt, then quits.
    /// </summary>
    private void RunLanTest(string dir)
    {
        Directory.CreateDirectory(dir);
        ShowMain();
        _main?.CloseWelcome();
        _main?.Select("lan");
        var log = new System.Text.StringBuilder();
        void Shot(string name)
        {
            try
            {
                if (_main?.Content is not FrameworkElement root || root.ActualWidth < 1) return;
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bmp.Render(root);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                using var fs = File.Create(System.IO.Path.Combine(dir, name + ".png"));
                enc.Save(fs);
            }
            catch (Exception ex) { log.AppendLine($"{name}: {ex.Message}"); }
        }
        async void Run()
        {
            try
            {
                var me = System.Diagnostics.Process.GetCurrentProcess();
                await Task.Delay(1500);
                me.Refresh();
                var cpu0 = me.TotalProcessorTime;
                int frames0 = Controls.LanSpace3D.FramesDrawn;
                var wall = System.Diagnostics.Stopwatch.StartNew();
                await Task.Delay(5000);
                me.Refresh();
                log.AppendLine($"3D view CPU: {(me.TotalProcessorTime - cpu0).TotalMilliseconds / wall.Elapsed.TotalMilliseconds * 100:0.0}% of one core (low GPU: {Settings.LowGpu}, {Environment.ProcessorCount} cores)");
                log.AppendLine($"3D view: {(Controls.LanSpace3D.FramesDrawn - frames0) / wall.Elapsed.TotalSeconds:0.0} frames a second");
                Shot("lan_idle");

                // after the opening swoop: the view just turning by itself, and which threads pay for it
                await Task.Delay(1000);
                me.Refresh();
                var threads0 = me.Threads.Cast<System.Diagnostics.ProcessThread>().ToDictionary(t => t.Id, t => { try { return t.TotalProcessorTime; } catch { return TimeSpan.Zero; } });
                cpu0 = me.TotalProcessorTime;
                frames0 = Controls.LanSpace3D.FramesDrawn;
                wall.Restart();
                await Task.Delay(5000);
                me.Refresh();
                log.AppendLine($"3D view CPU, steady: {(me.TotalProcessorTime - cpu0).TotalMilliseconds / wall.Elapsed.TotalMilliseconds * 100:0.0}% of one core, {(Controls.LanSpace3D.FramesDrawn - frames0) / wall.Elapsed.TotalSeconds:0.0} frames a second");
                var busy = me.Threads.Cast<System.Diagnostics.ProcessThread>()
                    .Select(t => { try { return (t.Id, Used: t.TotalProcessorTime - threads0.GetValueOrDefault(t.Id)); } catch { return (t.Id, Used: TimeSpan.Zero); } })
                    .OrderByDescending(t => t.Used).Take(3);
                foreach (var (id, used) in busy)
                    log.AppendLine($"  thread {id}: {used.TotalMilliseconds / wall.Elapsed.TotalMilliseconds * 100:0.0}%");
                log.AppendLine($"  (UI thread: {GetCurrentThreadId()})");
                Shot("lan_steady");

                var sw = System.Diagnostics.Stopwatch.StartNew();
                var steps = new List<string>();
                int last = -1;
                void Seen()
                {
                    int n = Hub.Lan.Devices.Count(d => d.Online);
                    lock (steps) if (n != last) { last = n; steps.Add($"  {sw.ElapsedMilliseconds,6} ms: online {n}"); }
                }
                Hub.Lan.Changed += Seen;
                var scan = Hub.ScanLan();
                await Task.Delay(500); Shot("lan_scan_0500ms");
                await Task.Delay(700); Shot("lan_scan_1200ms");
                await scan;
                long ms = sw.ElapsedMilliseconds;
                Hub.Lan.Changed -= Seen;
                var all = Hub.Lan.Devices;
                log.AppendLine($"scan: {ms} ms, subnet {Hub.Lan.Subnet}, online {all.Count(d => d.Online)} / known {all.Count}");
                lock (steps) foreach (var s in steps) log.AppendLine(s);
                foreach (var d in all.Where(d => d.Online).OrderBy(d => d.Ip, StringComparer.Ordinal))
                    log.AppendLine($"  {d.Ip,-15} {d.Type,-12} {d.DisplayName}");
                await Task.Delay(1500);
                Shot("lan_after");
            }
            catch (Exception ex) { log.AppendLine(ex.ToString()); }
            log.AppendLine($"errors: {ErrorLog.Count}");
            File.WriteAllText(System.IO.Path.Combine(dir, "lan-test.txt"), log.ToString());
            ExitApp();
        }
        Run();
    }

    /// <summary>Test hook: opens every page in turn and saves a picture of the window (pageKey.png) into the folder, then quits.</summary>
    private void RunShots(string dir, string[]? only)
    {
        Directory.CreateDirectory(dir);
        ShowMain();
        var keys = new Queue<string>(only ?? PcHealth.MainWindow.PageKeys);
        string? pending = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) =>
        {
            try
            {
                if (pending != null && _main?.Content is FrameworkElement root)
                {
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    bmp.Render(root);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    using var fs = File.Create(System.IO.Path.Combine(dir, pending + ".png"));
                    enc.Save(fs);
                }
            }
            catch (Exception ex) { File.AppendAllText(System.IO.Path.Combine(dir, "shots-error.txt"), $"{pending}: {ex}\n"); }
            if (keys.Count == 0)
            {
                // also records how much memory the copy keeps once the window is closed to the tray
                timer.Stop();
                var me = System.Diagnostics.Process.GetCurrentProcess();
                long open = me.WorkingSet64, openPriv = me.PrivateMemorySize64, openHeap = GC.GetTotalMemory(false);
                _main?.Hide();
                _main?.Close();
                var after = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
                after.Tick += (_, _) =>
                {
                    after.Stop();
                    me.Refresh();
                    File.WriteAllText(System.IO.Path.Combine(dir, "memory.txt"), $"window open: WS {open >> 20} MB / private {openPriv >> 20} MB / managed {openHeap >> 20} MB\nclosed to tray: WS {me.WorkingSet64 >> 20} MB / private {me.PrivateMemorySize64 >> 20} MB / managed {GC.GetTotalMemory(false) >> 20} MB\nerrors: {ErrorLog.Count}\n");
                    ExitApp();
                };
                after.Start();
                return;
            }
            if (pending != null) _main?.CloseWelcome(); // the guide is pictured once, on the first page
            pending = keys.Dequeue();
            _main?.Select(pending);
        };
        timer.Start();
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // one faulty card or page must not take the whole monitor down: record it and keep going
        ErrorLog.Write("UI", e.Exception);
        e.Handled = true;
    }

    /// <param name="launched">The exe was started again while this copy waits in the tray (plays the logo like a start-up).</param>
    public void ShowMain(bool launched = false)
    {
        if (_main == null)
        {
            _main = new MainWindow(_splash || (launched && Settings.Splash));
            _splash = false;
            _main.Closed += (_, _) => { _main = null; TrimSoon(); };
            _main.StateChanged += (_, _) => { if (_main?.WindowState == WindowState.Minimized) TrimSoon(); };
        }
        _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
        _main.Topmost = true;
        _main.Topmost = false;
        _main.Focus();
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

    /// <summary>
    /// After the window is closed to the tray or minimized, gives the pages' memory back to Windows, so the
    /// copy that keeps watching in the background stays small in Task Manager.
    /// </summary>
    private void TrimSoon()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (_main?.IsVisible == true && _main.WindowState != WindowState.Minimized) return;
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
            GC.WaitForPendingFinalizers();
            try { SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, -1, -1); } catch (Exception) { }
        };
        t.Start();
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
