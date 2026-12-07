using System.Windows.Media;

namespace PcHealth.Core;

public enum Level { Ok, Info, Warn, Bad }

public sealed class GpuSample
{
    public string Name = "GPU";
    public double? Temp, Util, Power, PowerLimit, Fan, Clock, MemClock;
    public ulong MemUsed, MemTotal;
    /// <summary>Engine type (3D, Copy, VideoDecode…) to busy percent.</summary>
    public Dictionary<string, double> Engines = new();
    public ulong DedicatedUsed;
}

public sealed class DiskSample
{
    public int Number;
    public string Instance = "";
    public string Letters = "";
    public string Model = "";
    public string Media = "";
    public double Active, Read, Write, ResponseMs;
    public double? Temp, TempLimit, Wear;
    public ulong Size;
}

public sealed class NicSample
{
    public string Id = "";
    public string Name = "";
    public string Description = "";
    public string Kind = "";
    public double Down, Up;
    public long SpeedBps;
    public string Mac = "";
    public List<string> IPv4 = new();
    public List<string> IPv6 = new();
    public List<string> Gateways = new();
    public List<string> Dns = new();
    public string? DnsSuffix;
    public long TotalDown, TotalUp;
    public bool IsDhcp;
}

public sealed class SsdTemp
{
    public string Name = "";
    public double? Temp, MaxTemp, Wear, Hours;
}

public enum ProcKind { App, Background, Windows }

public sealed class ProcInfo
{
    public int Pid, ParentPid, SessionId, Threads, Handles, Priority;
    public string Name = "";
    public long CreateTime;
    public double Cpu, DiskBps, Gpu;
    public ulong PrivateWs, WorkingSet, Commit, GpuMem;
    public string? Path, Description, Company;
    public ImageSource? Icon;
    public string? WindowTitle;
    public int Connections;
    public ProcKind Kind;
    public bool IsSuspended;
    internal long LastCpuTime, LastIo;
    internal bool MetaLoaded;
}

public sealed class Snapshot
{
    public DateTime Time = DateTime.Now;
    public double Cpu;
    public double[] Cores = Array.Empty<double>();
    public double CpuMhz;
    public ulong MemTotal, MemUsed, MemAvail, CommitUsed, CommitLimit, Cached, PagedPool, NonPagedPool, Modified, Standby, Free;
    public List<DiskSample> Disks = new();
    public List<NicSample> Nics = new();
    public GpuSample? Gpu;
    public double? Acpi;
    public List<SsdTemp> Ssd = new();
    public int ProcessCount, ThreadCount, HandleCount;
    public double NetDown, NetUp, DiskRead, DiskWrite, DiskActive;
    public TimeSpan Uptime;
    public List<ProcInfo> Processes = new();

    public double MemPercent => MemTotal > 0 ? MemUsed * 100.0 / MemTotal : 0;
}

/// <summary>Fixed-size history of one metric.</summary>
public sealed class Series
{
    private readonly double[] _buf;
    private int _start, _count;

    public Series(int capacity) => _buf = new double[capacity];

    public int Capacity => _buf.Length;
    public int Count => _count;

    public void Add(double v)
    {
        if (_count < _buf.Length) { _buf[(_start + _count) % _buf.Length] = v; _count++; }
        else { _buf[_start] = v; _start = (_start + 1) % _buf.Length; }
    }

    public double Last => _count == 0 ? 0 : _buf[(_start + _count - 1) % _buf.Length];

    public double[] Take(int n)
    {
        n = Math.Min(n, _count);
        var r = new double[n];
        for (int i = 0; i < n; i++) r[i] = _buf[(_start + _count - n + i) % _buf.Length];
        return r;
    }

    public double Max(int n)
    {
        var a = Take(n);
        return a.Length == 0 ? 0 : a.Max();
    }
}

public sealed class History
{
    public const int Len = 300; // 5 minutes at 1 s
    public readonly Series Cpu = new(Len), Mem = new(Len), GpuUtil = new(Len), GpuTemp = new(Len), GpuMem = new(Len),
        NetDown = new(Len), NetUp = new(Len), DiskActive = new(Len), DiskRead = new(Len), DiskWrite = new(Len),
        Commit = new(Len), Acpi = new(Len), CpuMhz = new(Len);
    public readonly List<Series> Cores = new();
    public readonly Dictionary<string, Series> PerDiskActive = new(), PerDiskRead = new(), PerDiskWrite = new();
    public readonly Dictionary<string, Series> PerNicDown = new(), PerNicUp = new();
    public readonly Dictionary<string, Series> GpuEngines = new();

    private static Series Get(Dictionary<string, Series> d, string key)
    {
        if (!d.TryGetValue(key, out var s)) d[key] = s = new Series(Len);
        return s;
    }

    public void Add(Snapshot s)
    {
        Cpu.Add(s.Cpu);
        CpuMhz.Add(s.CpuMhz);
        Mem.Add(s.MemPercent);
        Commit.Add(s.CommitLimit > 0 ? s.CommitUsed * 100.0 / s.CommitLimit : 0);
        GpuUtil.Add(s.Gpu?.Util ?? 0);
        GpuTemp.Add(s.Gpu?.Temp ?? 0);
        GpuMem.Add(s.Gpu is { MemTotal: > 0 } g ? g.MemUsed * 100.0 / g.MemTotal : 0);
        NetDown.Add(s.NetDown);
        NetUp.Add(s.NetUp);
        DiskActive.Add(s.DiskActive);
        DiskRead.Add(s.DiskRead);
        DiskWrite.Add(s.DiskWrite);
        Acpi.Add(s.Acpi ?? 0);
        while (Cores.Count < s.Cores.Length) Cores.Add(new Series(Len));
        for (int i = 0; i < s.Cores.Length; i++) Cores[i].Add(s.Cores[i]);
        foreach (var d in s.Disks)
        {
            Get(PerDiskActive, d.Instance).Add(d.Active);
            Get(PerDiskRead, d.Instance).Add(d.Read);
            Get(PerDiskWrite, d.Instance).Add(d.Write);
        }
        foreach (var n in s.Nics)
        {
            Get(PerNicDown, n.Id).Add(n.Down);
            Get(PerNicUp, n.Id).Add(n.Up);
        }
        if (s.Gpu != null)
            foreach (var e in s.Gpu.Engines) Get(GpuEngines, e.Key).Add(e.Value);
    }
}
