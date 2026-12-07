using System.Text.Json;
using System.Windows.Threading;

namespace PcHealth.Core;

/// <summary>One power reading. CPU and GPU are measured; the rest of the PC and the power supply loss are estimated.</summary>
public sealed record PowerSample(double? Cpu, double? Dram, double? Gpu, double Rest, double Dc, double Wall, bool CpuMeasured, bool GpuMeasured);

/// <summary>
/// Reads power once a second, independent of the main sampling interval.
/// CPU package: Windows "Energy Meter" counters (Intel/AMD RAPL, no admin needed).
/// GPU: NVIDIA NVML. Motherboard, memory, disks, fans and the PSU loss are estimated.
/// </summary>
public sealed class PowerMeter : IDisposable
{
    private const double PsuEfficiency = 0.87;
    private readonly Dispatcher _ui;
    private readonly Func<Snapshot?> _last;
    private readonly Func<StaticInfo?> _static;
    private readonly CancellationTokenSource _cts = new();
    private readonly string _energyFile = Path.Combine(App.DataDir, "energy.json");
    private DateTime _day = DateTime.Today;
    private DateTime _lastSave = DateTime.Now;

    public Series Wall { get; } = new(History.Len);
    public Series Cpu { get; } = new(History.Len);
    public Series Gpu { get; } = new(History.Len);
    public PowerSample? Current { get; private set; }
    public double TodayWh { get; private set; }
    public double PeakWall { get; private set; }

    /// <summary>Raised on the UI thread after every reading (once a second).</summary>
    public event Action? Updated;

    public PowerMeter(Dispatcher ui, Func<Snapshot?> last, Func<StaticInfo?> stat)
    {
        _ui = ui;
        _last = last;
        _static = stat;
        LoadToday();
    }

    public void Start() => new Thread(Loop) { IsBackground = true, Name = "power" }.Start();

    private void Loop()
    {
        using var pdh = new PdhQuery();
        var counter = pdh.Add(@"\Energy Meter(*)\Power");
        bool gpu = Nvml.TryInit();
        pdh.Collect();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long prev = sw.ElapsedMilliseconds;
        while (!_cts.IsCancellationRequested)
        {
            _cts.Token.WaitHandle.WaitOne(1000 - (int)(sw.ElapsedMilliseconds % 1000));
            if (_cts.IsCancellationRequested) break;
            long now = sw.ElapsedMilliseconds;
            double dt = (now - prev) / 1000.0;
            prev = now;
            try
            {
                pdh.Collect();
                var e = pdh.Read(counter);
                double? pkg = Pick(e, "pkg"), dram = Pick(e, "dram");
                double? g = gpu ? Nvml.PowerW() : null;
                var sample = Estimate(pkg, dram, g, _last(), _static());
                _ui.BeginInvoke(() => Publish(sample, dt));
            }
            catch (Exception) { }
        }
    }

    /// <summary>RAPL counters come in milliwatts; instance names look like "rapl_package0_pkg".</summary>
    private static double? Pick(Dictionary<string, double> e, string suffix)
    {
        double sum = 0;
        bool any = false;
        foreach (var (k, v) in e)
            if (k.EndsWith("_" + suffix, StringComparison.OrdinalIgnoreCase)) { sum += v / 1000.0; any = true; }
        return any && sum > 0 ? sum : null;
    }

    /// <summary>Adds an estimate for everything that has no meter, then the power supply loss.</summary>
    public static PowerSample Estimate(double? pkg, double? dram, double? gpu, Snapshot? s, StaticInfo? st)
    {
        bool cpuMeasured = pkg != null;
        double cpu = pkg ?? EstimateCpu(s, st);
        int dimms = Math.Max(1, st?.Modules.Count ?? 2);
        int disks = Math.Max(1, s?.Disks.Count ?? 1);
        double diskActive = s?.Disks.Sum(d => d.Active) / 100.0 ?? 0;
        // motherboard + chipset + fans + USB ≈ 22 W, memory ≈ 3 W per module (unless metered), SSD ≈ 2.5 W idle +4 W busy
        double rest = 22 + (dram ?? dimms * 3.0) + disks * 2.5 + diskActive * 4;
        double gpuW = gpu ?? EstimateGpu(s);
        double dc = cpu + gpuW + rest;
        return new PowerSample(cpu, dram, gpuW, rest, dc, dc / PsuEfficiency, cpuMeasured, gpu != null);
    }

    private static double EstimateCpu(Snapshot? s, StaticInfo? st)
    {
        string name = st?.CpuName ?? "";
        double max = name.Contains("K ") || name.EndsWith("K") ? 250 : name.Contains("i9") || name.Contains("i7") ? 200 : name.Contains("Ryzen 9") ? 200 : 120;
        double u = (s?.Cpu ?? 0) / 100.0;
        return max * 0.05 + max * 0.95 * Math.Pow(u, 1.3);
    }

    private static double EstimateGpu(Snapshot? s) => s?.Gpu is { } g ? 10 + 1.2 * (g.Util ?? 0) : 0;

    private void Publish(PowerSample p, double dt)
    {
        if (DateTime.Today != _day) { _day = DateTime.Today; TodayWh = 0; PeakWall = 0; }
        Current = p;
        Wall.Add(p.Wall);
        Cpu.Add(p.Cpu ?? 0);
        Gpu.Add(p.Gpu ?? 0);
        if (dt > 0 && dt < 10) TodayWh += p.Wall * dt / 3600.0;
        PeakWall = Math.Max(PeakWall, p.Wall);
        if (DateTime.Now - _lastSave > TimeSpan.FromMinutes(1)) SaveToday();
        Updated?.Invoke();
    }

    private sealed record EnergyDay(string Date, double Wh, double Peak);

    private void LoadToday()
    {
        try
        {
            if (!File.Exists(_energyFile)) return;
            var d = JsonSerializer.Deserialize<EnergyDay>(File.ReadAllText(_energyFile));
            if (d != null && d.Date == DateTime.Today.ToString("yyyy-MM-dd")) { TodayWh = d.Wh; PeakWall = d.Peak; }
        }
        catch (Exception) { }
    }

    public void SaveToday()
    {
        _lastSave = DateTime.Now;
        try { File.WriteAllText(_energyFile, JsonSerializer.Serialize(new EnergyDay(DateTime.Today.ToString("yyyy-MM-dd"), TodayWh, PeakWall))); }
        catch (Exception) { }
    }

    public void Dispose()
    {
        _cts.Cancel();
        SaveToday();
    }
}
