using System.Net.NetworkInformation;

namespace PcHealth.Core;

/// <summary>The few numbers the screen shows big, measured five times a second.</summary>
/// <remarks>GPU use is not here: it comes from the one-second snapshot, the same way Task Manager measures it.</remarks>
public sealed record FastSample(DateTime Time, double Cpu, ulong MemUsed, ulong MemTotal, double? GpuTemp, double? GpuPower,
    double DiskActive, double DiskRead, double DiskWrite, double NetDown, double NetUp);

/// <summary>
/// A light sampler next to the full one-second snapshot: CPU, memory, disk and network only,
/// every 200 ms, and only while something on screen listens. The big numbers, gauges and pies
/// follow it, so they move with the machine instead of jumping once a second.
/// Each number is the average of the last second (five readings), so it matches Task Manager,
/// which measures over one second; a single 200 ms reading jumps far above and below that.
/// </summary>
internal sealed class FastSampler : IDisposable
{
    public const int PeriodMs = 200;
    private const int Window = 1000 / PeriodMs;
    private readonly PdhQuery _q = new();
    private readonly PdhQuery.Counter? _cpu, _diskIdle, _diskRead, _diskWrite;
    private readonly Dictionary<string, (long Rx, long Tx)> _nicLast = new();
    private long _nicAt;
    private NetworkInterface[] _nics = Array.Empty<NetworkInterface>();
    private long _nicsAt;
    private readonly Queue<double[]> _recent = new();

    public FastSampler()
    {
        // "% Processor Time", as Task Manager shows it (see SystemSampler)
        _cpu = _q.Add(@"\Processor Information(_Total)\% Processor Time");
        _diskIdle = _q.Add(@"\PhysicalDisk(*)\% Idle Time");
        _diskRead = _q.Add(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
        _diskWrite = _q.Add(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
        _q.Collect();
    }

    public FastSample Sample()
    {
        _q.Collect();
        double cpu = Math.Clamp(_q.ReadOne(_cpu) ?? 0, 0, 100);
        // per disk: active time over the last second, then the busiest disk (Task Manager's "Disk" column)
        var idle = _q.Read(_diskIdle).Where(kv => kv.Key != "_Total").Select(kv => Math.Clamp(100 - kv.Value, 0, 100)).DefaultIfEmpty(0).Max();
        double rd = _q.ReadOne(_diskRead) ?? 0, wr = _q.ReadOne(_diskWrite) ?? 0;
        ulong used = 0, total = 0;
        var ms = new Native.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        if (Native.GlobalMemoryStatusEx(ref ms)) { total = ms.ullTotalPhys; used = ms.ullTotalPhys - ms.ullAvailPhys; }
        var (gt, gp) = Nvml.Quick();
        var (down, up) = Net();

        _recent.Enqueue(new[] { cpu, idle, rd, wr, down, up });
        while (_recent.Count > Window) _recent.Dequeue();
        double Avg(int i) => _recent.Average(r => r[i]);
        return new FastSample(DateTime.Now, Avg(0), used, total, gt, gp, Avg(1), Avg(2), Avg(3), Avg(4), Avg(5));
    }

    private (double Down, double Up) Net()
    {
        long now = Environment.TickCount64;
        if (now - _nicsAt > 10_000)
        {
            try
            {
                var all = NetworkInterface.GetAllNetworkInterfaces();
                _nics = all.Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    && !all.Any(o => !ReferenceEquals(o, n) && n.Name.StartsWith(o.Name + "-", StringComparison.Ordinal))).ToArray();
            }
            catch (NetworkInformationException) { }
            _nicsAt = now;
        }
        double secs = _nicAt == 0 ? 0 : (now - _nicAt) / 1000.0;
        _nicAt = now;
        double down = 0, up = 0;
        foreach (var n in _nics)
        {
            try
            {
                var st = n.GetIPStatistics();
                long rx = st.BytesReceived, tx = st.BytesSent;
                if (secs > 0 && _nicLast.TryGetValue(n.Id, out var last) && rx >= last.Rx && tx >= last.Tx)
                {
                    down += (rx - last.Rx) / secs;
                    up += (tx - last.Tx) / secs;
                }
                _nicLast[n.Id] = (rx, tx);
            }
            catch (NetworkInformationException) { }
        }
        return (down, up);
    }

    public void Dispose() => _q.Dispose();
}
