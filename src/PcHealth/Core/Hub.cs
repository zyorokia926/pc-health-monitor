using System.Net;
using System.Net.NetworkInformation;
using System.Windows.Threading;

namespace PcHealth.Core;

/// <summary>
/// The app's single source of truth: samples the machine on a worker thread, keeps history,
/// runs the slow checks and raises alerts. UI code reads it on the UI thread after <see cref="Tick"/>.
/// </summary>
public sealed class Hub : IDisposable
{
    private readonly Dispatcher _ui;
    private readonly SystemSampler _sampler = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, DateTime> _cooldown = new();

    public Settings Settings { get; }
    public History History { get; } = new();
    public Snapshot? Last { get; private set; }
    public StaticInfo? Static { get; private set; }
    public DefenderState? Defender { get; private set; }
    public bool PendingReboot { get; private set; }
    public Dictionary<string, bool?> Firewall { get; private set; } = new();
    public List<HealthEvent> Events { get; private set; } = new();
    public List<Conn> Conns { get; private set; } = new();
    public List<Alert> Alerts { get; } = new();
    public List<Issue> Issues { get; private set; } = new();
    public List<Issue> Advice { get; private set; } = new();
    public (int Score, Level Level, string Label) Verdict { get; private set; } = (100, Level.Ok, "計測中");
    public LanScanner Lan { get; } = new();
    public LanPresence Presence { get; }
    public PowerMeter Power { get; }
    public Recorder Recorder { get; }
    public Fps Fps { get; } = new();
    public OutageLog Outages { get; } = new();
    public NetWatch NetWatch { get; }
    public Automation Automation { get; }
    public UpsWatch Ups { get; }
    public Peers Peers { get; }
    public WebView Web { get; }
    public List<AppUsage> UsageToday { get; private set; } = new();
    public List<AppUsage> UsageMonth { get; private set; } = new();
    public DateTime? UsageTime { get; private set; }
    /// <summary>Country code per remote address seen in current connections.</summary>
    public Dictionary<string, string> RemoteCountry { get; } = new();
    private int _countryTick;

    // latency to the router and the DNS server
    public Series LatencyGateway { get; } = new(History.Len);
    public Series LatencyDns { get; } = new(History.Len);
    public int PingsSent, PingsLost;
    public string? GatewayIp, DnsIp;

    public event Action? Tick;
    /// <summary>Five times a second while anyone listens: the big numbers (see <see cref="FastSampler"/>).</summary>
    public event Action<FastSample>? FastTick;
    public FastSample? Fast { get; private set; }
    public event Action? SlowUpdated;
    public event Action<Alert>? AlertRaised;

    public Hub(Dispatcher ui, Settings settings)
    {
        _ui = ui;
        Settings = settings;
        Lan.Changed += () => _ui.BeginInvoke(() => SlowUpdated?.Invoke());
        Power = new PowerMeter(ui, () => Last, () => Static);
        Recorder = new Recorder(this);
        Presence = new LanPresence(Lan);
        NetWatch = new NetWatch(this);
        Automation = new Automation(this);
        Ups = new UpsWatch(this);
        Peers = new Peers(this);
        Web = new WebView(this);
        Power.Updated += () =>
        {
            if (Power.Current is { } p) Recorder.OnPower(p);
            if (Fps.Running) Fps.Tick();
        };
    }

    public void Start()
    {
        var t = new Thread(SampleLoop) { IsBackground = true, Name = "sampler", Priority = ThreadPriority.AboveNormal };
        t.Start();
        new Thread(FastLoop) { IsBackground = true, Name = "fast sampler" }.Start();
        Power.Start();
        if (Settings.FpsEnabled) Task.Run(() => Fps.Start());
        _ = SlowLoop(_cts.Token);
        _ = LatencyLoop(_cts.Token);
        _ = LanLoop(_cts.Token);
        _ = UsageLoop(_cts.Token);
        _ = PresenceLoop(_cts.Token);
        _ = NetWatch.Loop(_cts.Token);
        _ = Automation.Loop(_cts.Token);
        _ = ExtrasLoop(_cts.Token);
        _ = WifiLoop(_cts.Token);
        Peers.Apply();
        Web.Apply();
    }

    public Task UiInvoke(Action a) => _ui.InvokeAsync(a).Task;

    private int _extraTick;

    /// <summary>Per-sample work of the added features: throttling and fan records, rules, the shared summary.</summary>
    private void Extras(Snapshot s)
    {
        Throttle.OnSample(s, Static, Settings.IntervalMs);
        FanLog.OnSample(s);
        Automation.OnSample(s);
        if (_extraTick++ % 5 == 0)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(PcSummary.Build(this));
            Peers.SummaryJson = json;
            Web.SummaryJson = json;
        }
    }

    /// <summary>Slower checks of the added features: USB, UPS, system changes, disk forecast, warranties.</summary>
    private async Task ExtrasLoop(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(15), ct); } catch (OperationCanceledException) { return; }
        int n = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (Settings.UsbLog) UsbLog.Poll();
                Ups.Poll();
                if (n % 360 == 1 && Settings.WatchSystemChanges)
                {
                    // every 30 minutes
                    var changes = await SystemWatch.Check();
                    foreach (var g in changes.GroupBy(c => c.Kind))
                    {
                        var added = g.Where(c => c.Added).ToList();
                        var removed = g.Where(c => !c.Added).ToList();
                        var lvl = g.Key is "admin" or "hosts" or "dns" or "task" ? Level.Warn : Level.Info;
                        string detail = string.Join("\n", added.Take(5).Select(c => "+ " + c.Name).Concat(removed.Take(5).Select(c => "− " + c.Name)));
                        await UiInvoke(() => Raise(new Alert { Key = "sys:" + g.Key + ":" + DateTime.Now.Ticks, Level = lvl, Title = $"{SystemWatch.KindName(g.Key)}が変わりました ({added.Count} 個増 / {removed.Count} 個減)", Detail = detail + "\n心当たりがなければ「セキュリティ」の画面で確かめてください。" }));
                    }
                }
                if (n % 720 == 2)
                {
                    // every hour
                    DiskForecast.Record();
                    foreach (var f in DiskForecast.Compute().Where(f => f.DaysLeft is < 30))
                        await UiInvoke(() => Raise(new Alert { Key = "full:" + f.Drive, Level = Level.Warn, Title = $"{f.Drive} があと {f.DaysLeft:0} 日ほどでいっぱいになりそうです", Detail = $"1日に {Fmt.Bytes(f.BytesPerDay)} ずつ減っています (空き {Fmt.Bytes(f.Free)})。「整理」の画面で大きなファイルを探せます。" }, cooldown: TimeSpan.FromDays(3)));
                    foreach (var a in PartsLog.Due(Settings.Parts)) await UiInvoke(() => Raise(a, cooldown: TimeSpan.FromDays(7)));
                }
            }
            catch (Exception) { }
            n++;
            try { await Task.Delay(TimeSpan.FromSeconds(5), ct); } catch (OperationCanceledException) { return; }
        }
    }

    private void SampleLoop()
    {
        int n = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!_cts.IsCancellationRequested)
        {
            long start = sw.ElapsedMilliseconds;
            try
            {
                var s = _sampler.Sample();
                if (n % 3 == 0)
                {
                    var conns = Connections.Read();
                    var counts = conns.Where(c => !c.IsListen).GroupBy(c => c.Pid).ToDictionary(g => g.Key, g => g.Count());
                    foreach (var p in s.Processes) p.Connections = counts.GetValueOrDefault(p.Pid);
                    Conns = conns;
                }
                else
                {
                    var prev = Last?.Processes.ToDictionary(p => p.Pid, p => p.Connections);
                    if (prev != null) foreach (var p in s.Processes) p.Connections = prev.GetValueOrDefault(p.Pid);
                }
                n++;
                _ui.BeginInvoke(DispatcherPriority.Background, () => OnSample(s));
            }
            catch (Exception)
            {
                // a bad sample must not stop the monitor
            }
            int wait = Settings.IntervalMs - (int)(sw.ElapsedMilliseconds - start);
            if (wait > 0) _cts.Token.WaitHandle.WaitOne(wait);
        }
    }

    private void FastLoop()
    {
        FastSampler? fs = null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!_cts.IsCancellationRequested)
        {
            if (FastTick == null) { _cts.Token.WaitHandle.WaitOne(300); continue; }
            long start = sw.ElapsedMilliseconds;
            try
            {
                fs ??= new FastSampler();
                var f = fs.Sample();
                _ui.BeginInvoke(DispatcherPriority.Render, () => { Fast = f; FastTick?.Invoke(f); });
            }
            catch (Exception) { }
            int wait = FastSampler.PeriodMs - (int)(sw.ElapsedMilliseconds - start);
            if (wait > 0) _cts.Token.WaitHandle.WaitOne(wait);
        }
        fs?.Dispose();
    }

    /// <summary>The last full snapshot with the fast numbers put in (for pages that show both).</summary>
    public static Snapshot WithFast(Snapshot s, FastSample? f)
    {
        if (f == null || (DateTime.Now - f.Time).TotalSeconds > 1.5) return s;
        var gpu = s.Gpu == null ? null : new GpuSample
        {
            Name = s.Gpu.Name, Temp = f.GpuTemp ?? s.Gpu.Temp, Util = s.Gpu.Util, Power = f.GpuPower ?? s.Gpu.Power, PowerLimit = s.Gpu.PowerLimit,
            Fan = s.Gpu.Fan, Clock = s.Gpu.Clock, MemClock = s.Gpu.MemClock, MemUsed = s.Gpu.MemUsed, MemTotal = s.Gpu.MemTotal, Engines = s.Gpu.Engines, DedicatedUsed = s.Gpu.DedicatedUsed,
        };
        return new Snapshot
        {
            Time = f.Time, Cpu = f.Cpu, Cores = s.Cores, CpuMhz = s.CpuMhz,
            MemTotal = f.MemTotal > 0 ? f.MemTotal : s.MemTotal, MemUsed = f.MemTotal > 0 ? f.MemUsed : s.MemUsed, MemAvail = f.MemTotal > 0 ? f.MemTotal - f.MemUsed : s.MemAvail,
            CommitUsed = s.CommitUsed, CommitLimit = s.CommitLimit, Cached = s.Cached, PagedPool = s.PagedPool, NonPagedPool = s.NonPagedPool, Modified = s.Modified, Standby = s.Standby, Free = s.Free,
            Disks = s.Disks, Nics = s.Nics, Gpu = gpu, Acpi = s.Acpi, Ssd = s.Ssd, ProcessCount = s.ProcessCount, ThreadCount = s.ThreadCount, HandleCount = s.HandleCount,
            NetDown = f.NetDown, NetUp = f.NetUp, DiskRead = f.DiskRead, DiskWrite = f.DiskWrite, DiskActive = f.DiskActive, Uptime = s.Uptime, Processes = s.Processes,
        };
    }

    private void OnSample(Snapshot s)
    {
        Last = s;
        History.Add(s);
        try { Recorder.OnSample(s); } catch (Exception) { }
        Issues = Health.Current(s, History, Defender, PendingReboot);
        Verdict = Health.Verdict(Issues, Alerts, Advice);
        foreach (var i in Issues.Where(i => i.Level >= Level.Warn)) Raise(new Alert { Key = "issue:" + i.Key, Level = i.Level, Title = i.Title, Detail = i.Detail }, cooldown: TimeSpan.FromMinutes(10));
        if (++_countryTick % 15 == 0) try { CheckCountries(); } catch (Exception) { }
        if (TempWatch.OnSample(s) is { } fan) Raise(fan, cooldown: TimeSpan.FromHours(6));
        try { Extras(s); } catch (Exception) { }
        Tick?.Invoke();
    }

    /// <summary>Learns which countries this PC talks to; warns about a new one after the first day.</summary>
    private void CheckCountries()
    {
        if (!Geo.Available) return;
        var known = Settings.KnownCountries;
        bool learning = DateTime.Now < Settings.CountryLearnUntil;
        var names = Last?.Processes.ToDictionary(p => p.Pid, p => Recorder.AppName(p)) ?? new();
        bool changed = false;
        foreach (var c in Conns.Where(c => !c.IsListen && c.State == "接続中"))
        {
            if (Connections.IsPrivate(c.Remote) || c.Remote.Equals(IPAddress.Any) || c.Remote.Equals(IPAddress.IPv6Any)) continue;
            string ip = c.Remote.ToString();
            if (!RemoteCountry.TryGetValue(ip, out var cc)) RemoteCountry[ip] = cc = Geo.Country(ip) ?? "";
            if (cc.Length == 0 || known.Contains(cc)) continue;
            known.Add(cc);
            changed = true;
            if (!learning && Settings.CountryAlert)
                Raise(new Alert
                {
                    Key = "country:" + cc,
                    Level = Level.Warn,
                    Title = $"これまでなかった国 ({Geo.Name(cc)}) と通信しています",
                    Detail = $"{names.GetValueOrDefault(c.Pid, "PID " + c.Pid)} → {ip}:{c.RemotePort}。心当たりがなければ「回線・安全」で通信を止められます。",
                });
        }
        if (changed) Settings.Save();
    }

    /// <summary>Keeps the Wi-Fi signal once a minute (netsh, a few ms; nothing when the PC has no Wi-Fi).</summary>
    private async Task WifiLoop(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { return; }
        bool? has = null;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // a PC without Wi-Fi is asked again only once an hour
                if (has != false || DateTime.Now.Minute == 0) has = await Task.Run(WifiLog.Sample, ct);
            }
            catch (Exception) { }
            try { await Task.Delay(TimeSpan.FromSeconds(60), ct); } catch (OperationCanceledException) { return; }
        }
    }

    private async Task PresenceLoop(CancellationToken ct)
    {
        // start after the first full scan has filled the device list
        try { await Task.Delay(TimeSpan.FromSeconds(90), ct); } catch (OperationCanceledException) { return; }
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!Lan.IsScanning) await Presence.Check(ct);
                _ = _ui.BeginInvoke(() => SlowUpdated?.Invoke());
            }
            catch (Exception) { }
            try { await Task.Delay(TimeSpan.FromSeconds(60), ct); } catch (OperationCanceledException) { return; }
        }
    }

    private async Task UsageLoop(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(20), ct); } catch (OperationCanceledException) { return; }
        while (!ct.IsCancellationRequested)
        {
            await RefreshUsage();
            try { await Task.Delay(TimeSpan.FromMinutes(10), ct); } catch (OperationCanceledException) { return; }
        }
    }

    public async Task RefreshUsage()
    {
        try
        {
            var (today, month) = await NetUsage.Read();
            await _ui.InvokeAsync(() =>
            {
                if (today.Count == 0 && month.Count == 0) return;
                UsageToday = today;
                UsageMonth = month;
                UsageTime = DateTime.Now;
                double totalMb = today.Sum(a => a.Total) / 1e6;
                if (Settings.DailyDataLimitMb > 0 && totalMb > Settings.DailyDataLimitMb)
                    Raise(new Alert { Key = "data:" + DateTime.Today.ToString("yyyyMMdd"), Level = Level.Warn, Title = "今日の通信量が上限を超えました", Detail = $"{totalMb / 1000:0.00} GB (上限 {Settings.DailyDataLimitMb / 1000:0.##} GB)" }, cooldown: TimeSpan.FromHours(20));
                if (Settings.AppDailyLimitMb > 0)
                    foreach (var a in today.Where(a => a.Total / 1e6 > Settings.AppDailyLimitMb))
                        Raise(new Alert { Key = "appdata:" + a.Name + DateTime.Today.ToString("yyyyMMdd"), Level = Level.Warn, Title = $"「{a.Name}」の通信量が多くなっています", Detail = $"今日 {a.Total / 1e9:0.00} GB (アプリごとの上限 {Settings.AppDailyLimitMb / 1000:0.##} GB)" }, cooldown: TimeSpan.FromHours(20));
            });
        }
        catch (Exception) { }
    }

    private async Task SlowLoop(CancellationToken ct)
    {
        Static = await Probe.Inventory();
        _sampler.Static = Static;
        Firewall = Probe.Firewall();
        var since = DateTime.Now.AddDays(-1);
        bool first = true;
        int round = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (round % 5 == 0)
                {
                    Defender = await Probe.Defender();
                    PendingReboot = Probe.PendingReboot();
                    Firewall = Probe.Firewall();
                }
                var events = await Task.Run(() => Probe.Events(DateTime.Now.AddDays(-1)), ct);
                foreach (var e in events.Where(e => e.Level >= Level.Warn && !Settings.SeenEvents.Contains(e.Key)))
                {
                    Settings.SeenEvents.Add(e.Key);
                    if (!first || e.Time > DateTime.Now.AddMinutes(-10))
                        Raise(new Alert { Key = "event:" + e.Key, Level = e.Level, Title = Health.TitleOf(e), Detail = e.Message, Time = e.Time }, toast: !first);
                    else
                        Alerts.Add(new Alert { Key = "event:" + e.Key, Level = e.Level, Title = Health.TitleOf(e), Detail = e.Message, Time = e.Time });
                }
                Events = events;
                Advice = await Task.Run(() => Health.Advice(Static, Defender, Events, Firewall), ct);
                if (round % 30 == 1) await Hourly(ct);
                Settings.Save();
                first = false;
                _ui.Invoke(() => SlowUpdated?.Invoke());
            }
            catch (Exception) { }
            round++;
            try { await Task.Delay(TimeSpan.FromMinutes(2), ct); } catch (OperationCanceledException) { return; }
        }
    }

    public Backup.State? BackupState { get; private set; }
    public List<DiskHealth.Disk> DiskDetails { get; private set; } = new();

    /// <summary>Once an hour: backups, heat compared with the past, disk errors, the weekly report.</summary>
    private async Task Hourly(CancellationToken ct)
    {
        try
        {
            var (bk, disks) = await Task.Run(() =>
            {
                TempWatch.Run();
                return (Backup.Check(), DiskHealth.Read());
            }, ct);
            BackupState = bk;
            DiskDetails = disks;
            foreach (var f in TempWatch.Findings)
                Raise(new Alert { Key = "heat:" + f.Title.Split(' ')[0], Level = f.Level, Title = f.Title, Detail = f.Detail }, cooldown: TimeSpan.FromHours(12));
            foreach (var f in bk.Items.Where(i => i.Level >= Level.Warn))
                Raise(new Alert { Key = "backup:" + f.Title, Level = f.Level, Title = f.Title, Detail = f.Detail }, cooldown: TimeSpan.FromDays(3));
            foreach (var d in disks.Where(d => d.Level >= Level.Warn))
                Raise(new Alert { Key = "disk:" + d.Name, Level = d.Level, Title = $"{d.Name} に気になる点があります", Detail = string.Join("\n", d.Notes) }, cooldown: TimeSpan.FromDays(1));
            if (await Weekly.MaybeRun() is { } file)
                Raise(new Alert { Key = "weekly", Level = Level.Info, Title = "週のレポートができました", Detail = "点検の画面の「週のレポートを開く」で見られます。" + "\n" + Path.GetFileName(file) }, cooldown: TimeSpan.FromDays(6));
            _ui.Invoke(() => SlowUpdated?.Invoke());
        }
        catch (Exception) { }
    }

    private async Task LatencyLoop(CancellationToken ct)
    {
        using var ping = new Ping();
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var net = LanScanner.PrimaryNetwork();
                GatewayIp = net?.Gateway?.ToString();
                if (DnsIp == null || PingsSent % 30 == 0)
                {
                    DnsIp = NetworkInterface.GetAllNetworkInterfaces()
                        .Where(n => n.OperationalStatus == OperationalStatus.Up)
                        .SelectMany(n => n.GetIPProperties().DnsAddresses)
                        .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)?.ToString();
                }
                double gw = GatewayIp != null ? await PingMs(ping, GatewayIp) : -1;
                double dns = DnsIp != null && DnsIp != GatewayIp ? await PingMs(ping, DnsIp) : gw;
                PingsSent++;
                if (gw < 0) PingsLost++;
                bool? internet = PingsSent % 5 == 0 ? await PingMs(ping, "1.1.1.1") >= 0 || await PingMs(ping, "8.8.8.8") >= 0 : null;
                if (GatewayIp != null)
                {
                    var ended = Outages.Feed(gw >= 0, internet);
                    if (ended != null)
                        _ui.Invoke(() => Raise(new Alert
                        {
                            Key = "outage:" + ended.Start.Ticks,
                            Level = Level.Warn,
                            Title = $"{ended.Kind}の回線が切れていました",
                            Detail = $"{ended.Start:H:mm:ss} 〜 {ended.End:H:mm:ss} ({Fmt.Span(ended.Length)})",
                            Time = ended.End,
                        }));
                }
                await _ui.InvokeAsync(() => { LatencyGateway.Add(Math.Max(0, gw)); LatencyDns.Add(Math.Max(0, dns)); });
            }
            catch (Exception) { }
            try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { return; }
        }
    }

    private static async Task<double> PingMs(Ping ping, string ip)
    {
        try
        {
            var r = await ping.SendPingAsync(IPAddress.Parse(ip), 1000);
            return r.Status == IPStatus.Success ? Math.Max(0.5, r.RoundtripTime) : -1;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    private async Task LanLoop(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(8), ct); } catch (OperationCanceledException) { return; }
        while (!ct.IsCancellationRequested)
        {
            await ScanLan();
            try { await Task.Delay(TimeSpan.FromMinutes(Math.Max(1, Settings.LanScanMinutes)), ct); } catch (OperationCanceledException) { return; }
        }
    }

    public async Task ScanLan()
    {
        var fresh = await Task.Run(() => Lan.Scan(_cts.Token));
        if (Settings.NotifyNewDevice)
            foreach (var d in fresh)
                _ui.Invoke(() => Raise(new Alert { Key = "lan:" + d.Mac, Level = Level.Warn, Title = "新しい機器がネットワークにつながりました", Detail = $"{d.DisplayName} ({d.Ip}, {d.Mac})" }));
    }

    public void Raise(Alert a, TimeSpan? cooldown = null, bool toast = true)
    {
        if (cooldown != null && _cooldown.TryGetValue(a.Key, out var at) && DateTime.Now - at < cooldown) return;
        _cooldown[a.Key] = DateTime.Now;
        Alerts.Insert(0, a);
        if (Alerts.Count > 200) Alerts.RemoveRange(200, Alerts.Count - 200);
        if (toast && Settings.Notify && !Automation.Quiet) AlertRaised?.Invoke(a);
    }

    public void MarkAllRead()
    {
        foreach (var a in Alerts) a.IsRead = true;
        Verdict = Health.Verdict(Issues, Alerts, Advice);
        SlowUpdated?.Invoke();
    }

    public void Dispose()
    {
        _cts.Cancel();
        Automation.EndGame();
        Peers.Dispose();
        Web.Dispose();
        Throttle.Save();
        FanLog.Save();
        WifiLog.Flush();
        LatencyHeat.Save();
        Power.Dispose();
        Recorder.Save();
        Fps.Dispose();
        _sampler.Dispose();
    }
}
