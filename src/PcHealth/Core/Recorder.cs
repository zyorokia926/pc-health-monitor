using System.Globalization;
using System.Text;
using System.Text.Json;

namespace PcHealth.Core;

/// <summary>One minute of the long-term record.</summary>
public sealed class MinuteRow
{
    public DateTime Time;
    public double Cpu, Mem, Gpu, GpuTemp, Acpi, SsdTemp, Wall, CpuW, GpuW, NetDownMb, NetUpMb, DiskReadMb, DiskWriteMb;
    public string TopApp = "";
    public double TopAppCpu;
}

/// <summary>An app's estimated energy and CPU time for one day.</summary>
public sealed class AppDay
{
    public string Name { get; set; } = "";
    public double Wh { get; set; }
    public double CpuSeconds { get; set; }
    public double PeakW { get; set; }
}

/// <summary>An app whose memory keeps growing.</summary>
public sealed record GrowingApp(int Pid, string Name, double StartMb, double NowMb, double Minutes);

/// <summary>
/// Writes a long-term record: one CSV line per minute (history\yyyy-MM-dd.csv), the estimated energy
/// per app per day (history\apps-yyyy-MM-dd.json) and the energy per day (history\energy-days.json).
/// Also watches for apps whose memory keeps growing.
/// </summary>
public sealed class Recorder
{
    public static string Dir => Path.Combine(App.DataDir, "history");
    private static readonly string Header = "time,cpu,mem,gpu,gpuTemp,acpi,ssdTemp,wall,cpuW,gpuW,netDownMB,netUpMB,diskReadMB,diskWriteMB,topApp,topAppCpu";

    private readonly Hub _hub;
    private DateTime _minute = Trunc(DateTime.Now);
    private int _n, _pn;
    private double _cpu, _mem, _gpu, _gpuTemp, _acpi, _ssd, _wall, _cpuW, _gpuW, _down, _up, _dr, _dw;
    private readonly Dictionary<string, double> _appCpu = new();
    private Dictionary<string, AppDay> _apps = new();
    private DateTime _appsDay = DateTime.Today;
    private double _cpuIdleW = double.MaxValue;
    private DateTime _lastTick = DateTime.Now;

    // memory growth: per process, one sample per minute
    private readonly Dictionary<int, (string Name, List<double> Mb)> _memWatch = new();
    private readonly Dictionary<int, DateTime> _leakAlerted = new();

    /// <summary>Estimated watts per app right now (name to W), refreshed every second.</summary>
    public List<(string Name, double W, double Cpu, double Gpu)> AppWatts { get; private set; } = new();
    public List<GrowingApp> Growing { get; private set; } = new();

    public Recorder(Hub hub)
    {
        _hub = hub;
        Directory.CreateDirectory(Dir);
        _apps = LoadApps(DateTime.Today).ToDictionary(a => a.Name);
    }

    private static DateTime Trunc(DateTime t) => new(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0);

    /// <summary>Called on the UI thread after every sample.</summary>
    public void OnSample(Snapshot s)
    {
        var now = DateTime.Now;
        double dt = Math.Clamp((now - _lastTick).TotalSeconds, 0, 10);
        _lastTick = now;
        if (Trunc(now) != _minute) Flush(now);
        _n++;
        _cpu += s.Cpu;
        _mem += s.MemPercent;
        _gpu += s.Gpu?.Util ?? 0;
        _gpuTemp += s.Gpu?.Temp ?? 0;
        _acpi += s.Acpi ?? 0;
        double ssd = s.Ssd.Select(x => x.Temp ?? 0).DefaultIfEmpty(0).Max();
        ssd = Math.Max(ssd, s.Disks.Select(d => d.Temp ?? 0).DefaultIfEmpty(0).Max());
        _ssd = Math.Max(_ssd, ssd);
        _down += s.NetDown * dt;
        _up += s.NetUp * dt;
        _dr += s.DiskRead * dt;
        _dw += s.DiskWrite * dt;
        foreach (var p in s.Processes)
            if (p.Cpu > 0.05 && p.Pid > 4) _appCpu[AppName(p)] = _appCpu.GetValueOrDefault(AppName(p)) + p.Cpu * dt;
    }

    public static string AppName(ProcInfo p) =>
        !string.IsNullOrWhiteSpace(p.Description) && p.Description!.Length < 60 ? p.Description! : p.Name;

    /// <summary>Called on the UI thread after every power reading (once a second).</summary>
    public void OnPower(PowerSample ps)
    {
        _pn++;
        _wall += ps.Wall;
        _cpuW += ps.Cpu ?? 0;
        _gpuW += ps.Gpu ?? 0;
        if (DateTime.Today != _appsDay) { SaveApps(); _apps = new(); _appsDay = DateTime.Today; }
        var s = _hub.Last;
        if (s == null) return;
        // the CPU's own idle draw is not any app's fault: only the part above the lowest seen is shared out
        double cpuW = ps.Cpu ?? 0, gpuW = ps.Gpu ?? 0;
        if (cpuW > 0) _cpuIdleW = Math.Min(_cpuIdleW, cpuW);
        double cpuActive = Math.Max(0, cpuW - (_cpuIdleW == double.MaxValue ? 0 : _cpuIdleW));
        double gpuActive = Math.Max(0, gpuW - 10);
        double cpuSum = Math.Max(0.1, s.Processes.Where(p => p.Pid > 4).Sum(p => p.Cpu));
        double gpuSum = Math.Max(0.1, s.Processes.Sum(p => p.Gpu));
        var list = new List<(string, double, double, double)>();
        foreach (var g in s.Processes.Where(p => p.Pid > 4 && (p.Cpu > 0.05 || p.Gpu > 0.05)).GroupBy(AppName))
        {
            double c = g.Sum(p => p.Cpu), gu = g.Sum(p => p.Gpu);
            double w = cpuActive * c / cpuSum + gpuActive * gu / gpuSum;
            list.Add((g.Key, w, c, gu));
            if (!_apps.TryGetValue(g.Key, out var day)) _apps[g.Key] = day = new AppDay { Name = g.Key };
            day.Wh += w / 3600.0;
            day.CpuSeconds += c / 100.0 * Environment.ProcessorCount;
            day.PeakW = Math.Max(day.PeakW, w);
        }
        AppWatts = list.OrderByDescending(x => x.Item2).ToList();
    }

    public IReadOnlyCollection<AppDay> TodayApps => _apps.Values;

    private void Flush(DateTime now)
    {
        if (_n > 0)
        {
            var top = _appCpu.OrderByDescending(kv => kv.Value).FirstOrDefault();
            double secs = Math.Max(1, _n * _hub.Settings.IntervalMs / 1000.0);
            var line = string.Join(",", new[]
            {
                _minute.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                F(_cpu / _n), F(_mem / _n), F(_gpu / _n), F(_gpuTemp / _n), F(_acpi / _n), F(_ssd),
                F(_pn > 0 ? _wall / _pn : 0), F(_pn > 0 ? _cpuW / _pn : 0), F(_pn > 0 ? _gpuW / _pn : 0),
                F(_down / 1e6), F(_up / 1e6), F(_dr / 1e6), F(_dw / 1e6),
                Csv(top.Key ?? ""), F(top.Key == null ? 0 : top.Value / secs),
            });
            try
            {
                var file = Path.Combine(Dir, _minute.ToString("yyyy-MM-dd") + ".csv");
                if (!File.Exists(file)) File.WriteAllText(file, Header + "\n", new UTF8Encoding(true));
                File.AppendAllText(file, line + "\n");
            }
            catch (Exception) { }
            SaveApps();
            SaveEnergyDay(DateTime.Today, _hub.Power.TodayWh);
            WatchMemory();
        }
        _minute = Trunc(now);
        _n = _pn = 0;
        _cpu = _mem = _gpu = _gpuTemp = _acpi = _ssd = _wall = _cpuW = _gpuW = _down = _up = _dr = _dw = 0;
        _appCpu.Clear();
    }

    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    private static string Csv(string s) => s.Replace(",", " ").Replace("\n", " ").Replace("\r", " ");

    // ---------------- memory growth

    private void WatchMemory()
    {
        var s = _hub.Last;
        if (s == null) return;
        var alive = new HashSet<int>();
        foreach (var p in s.Processes)
        {
            if (p.Pid <= 4) continue;
            alive.Add(p.Pid);
            if (!_memWatch.TryGetValue(p.Pid, out var e) || e.Name != p.Name) _memWatch[p.Pid] = e = (p.Name, new List<double>());
            e.Mb.Add(p.PrivateWs / 1048576.0);
            if (e.Mb.Count > 120) e.Mb.RemoveAt(0);
        }
        foreach (var dead in _memWatch.Keys.Where(k => !alive.Contains(k)).ToList()) _memWatch.Remove(dead);

        var growing = new List<GrowingApp>();
        foreach (var (pid, (name, mb)) in _memWatch)
        {
            if (!IsGrowing(mb)) continue;
            var proc = s.Processes.FirstOrDefault(p => p.Pid == pid);
            string shown = proc != null ? AppName(proc) : name;
            growing.Add(new GrowingApp(pid, shown, mb[0], mb[^1], mb.Count - 1));
            if (_hub.Settings.LeakAlert && (!_leakAlerted.TryGetValue(pid, out var at) || DateTime.Now - at > TimeSpan.FromHours(2)))
            {
                _leakAlerted[pid] = DateTime.Now;
                _hub.Raise(new Alert
                {
                    Key = "leak:" + pid,
                    Level = Level.Warn,
                    Title = $"「{shown}」のメモリが増え続けています",
                    Detail = $"{mb.Count - 1} 分で {mb[0]:0} MB → {mb[^1]:0} MB。長く開いたままだと PC が重くなります。一度閉じて開き直すと元に戻ります。",
                });
            }
        }
        Growing = growing.OrderByDescending(g => g.NowMb - g.StartMb).ToList();
    }

    /// <summary>At least 20 minutes, +300 MB and +40 %, and it rose in at least 3 of every 4 minutes.</summary>
    public static bool IsGrowing(IReadOnlyList<double> mb)
    {
        if (mb.Count < 21) return false;
        double start = mb[0], end = mb[^1];
        if (end - start < 300 || end < start * 1.4) return false;
        int up = 0;
        for (int i = 1; i < mb.Count; i++) if (mb[i] >= mb[i - 1] - 1) up++;
        return up >= (mb.Count - 1) * 0.75;
    }

    // ---------------- files

    private void SaveApps()
    {
        try
        {
            var file = Path.Combine(Dir, $"apps-{_appsDay:yyyy-MM-dd}.json");
            File.WriteAllText(file, JsonSerializer.Serialize(_apps.Values.OrderByDescending(a => a.Wh).Take(300).ToList()));
        }
        catch (Exception) { }
    }

    public static List<AppDay> LoadApps(DateTime day)
    {
        try
        {
            var file = Path.Combine(Dir, $"apps-{day:yyyy-MM-dd}.json");
            if (File.Exists(file)) return JsonSerializer.Deserialize<List<AppDay>>(File.ReadAllText(file)) ?? new();
        }
        catch (Exception) { }
        return new();
    }

    private static readonly object EnergyLock = new();

    public static Dictionary<string, double> LoadEnergyDays()
    {
        lock (EnergyLock)
        {
            try
            {
                var file = Path.Combine(Dir, "energy-days.json");
                if (File.Exists(file)) return JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(file)) ?? new();
            }
            catch (Exception) { }
            return new();
        }
    }

    private static Dictionary<string, double>? _energyCache;
    private static DateTime _energyCacheAt;

    /// <summary>Same as <see cref="LoadEnergyDays"/>, read from disk at most every 10 seconds.</summary>
    public static Dictionary<string, double> LoadEnergyDaysCached()
    {
        if (_energyCache == null || DateTime.Now - _energyCacheAt > TimeSpan.FromSeconds(10))
        {
            _energyCache = LoadEnergyDays();
            _energyCacheAt = DateTime.Now;
        }
        return _energyCache;
    }

    public static void SaveEnergyDay(DateTime day, double wh)
    {
        lock (EnergyLock)
        {
            var d = LoadEnergyDays();
            d[day.ToString("yyyy-MM-dd")] = Math.Round(wh, 1);
            try { File.WriteAllText(Path.Combine(Dir, "energy-days.json"), JsonSerializer.Serialize(d)); } catch (Exception) { }
        }
    }

    /// <summary>Days that have a record, newest first.</summary>
    public static List<DateTime> Days() =>
        Directory.Exists(Dir)
            ? Directory.GetFiles(Dir, "????-??-??.csv")
                .Select(f => DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : (DateTime?)null)
                .Where(d => d != null).Select(d => d!.Value).OrderByDescending(d => d).ToList()
            : new();

    public static List<MinuteRow> LoadDay(DateTime day)
    {
        var rows = new List<MinuteRow>();
        var file = Path.Combine(Dir, $"{day:yyyy-MM-dd}.csv");
        if (!File.Exists(file)) return rows;
        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var r = new StreamReader(fs, Encoding.UTF8);
            r.ReadLine();
            string? line;
            while ((line = r.ReadLine()) != null)
            {
                var c = line.Split(',');
                if (c.Length < 16) continue;
                if (!DateTime.TryParseExact(c[0], "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) continue;
                double D(int i) => double.TryParse(c[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
                rows.Add(new MinuteRow
                {
                    Time = t, Cpu = D(1), Mem = D(2), Gpu = D(3), GpuTemp = D(4), Acpi = D(5), SsdTemp = D(6), Wall = D(7), CpuW = D(8), GpuW = D(9),
                    NetDownMb = D(10), NetUpMb = D(11), DiskReadMb = D(12), DiskWriteMb = D(13), TopApp = c[14], TopAppCpu = D(15),
                });
            }
        }
        catch (Exception) { }
        return rows;
    }

    /// <summary>Saves what is in memory (on exit).</summary>
    public void Save()
    {
        SaveApps();
        SaveEnergyDay(DateTime.Today, _hub.Power.TodayWh);
    }
}
