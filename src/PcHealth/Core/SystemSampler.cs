using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Win32;

namespace PcHealth.Core;

/// <summary>Takes one full snapshot of the machine. Called once a second on a worker thread.</summary>
internal sealed class SystemSampler : IDisposable
{
    private readonly PdhQuery _q = new();
    private readonly PdhQuery.Counter? _cpuTotal, _cpuCores, _cpuPerf, _diskIdle, _diskRead, _diskWrite, _diskLatency,
        _gpuEngine, _gpuProcMem, _gpuAdapterMem, _thermal, _memModified, _memStandbyCore, _memStandbyNormal, _memStandbyReserve, _memFree;
    private readonly ProcessSampler _procs = new();
    private readonly double _baseMhz;
    private readonly Dictionary<string, (long Rx, long Tx, long Stamp)> _nicLast = new();
    private Dictionary<string, NicSample> _nicStatic = new();
    private long _nicStaticAt;
    private List<SsdTemp> _ssd = new();
    private long _ssdAt;
    private readonly bool _nvml;

    public StaticInfo? Static { get; set; }

    public SystemSampler()
    {
        // "% Processor Time", as Task Manager shows it since Windows 11 24H2/25H2. "% Processor Utility"
        // also counts turbo clocks and reads about twice as high on a boosting CPU.
        _cpuTotal = _q.Add(@"\Processor Information(_Total)\% Processor Time");
        _cpuCores = _q.Add(@"\Processor Information(*)\% Processor Time");
        _cpuPerf = _q.Add(@"\Processor Information(_Total)\% Processor Performance");
        _diskIdle = _q.Add(@"\PhysicalDisk(*)\% Idle Time");
        _diskRead = _q.Add(@"\PhysicalDisk(*)\Disk Read Bytes/sec");
        _diskWrite = _q.Add(@"\PhysicalDisk(*)\Disk Write Bytes/sec");
        _diskLatency = _q.Add(@"\PhysicalDisk(*)\Avg. Disk sec/Transfer");
        _gpuEngine = _q.Add(@"\GPU Engine(*)\Utilization Percentage");
        _gpuProcMem = _q.Add(@"\GPU Process Memory(*)\Dedicated Usage");
        _gpuAdapterMem = _q.Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
        _thermal = _q.Add(@"\Thermal Zone Information(*)\High Precision Temperature");
        _memModified = _q.Add(@"\Memory\Modified Page List Bytes");
        _memStandbyCore = _q.Add(@"\Memory\Standby Cache Core Bytes");
        _memStandbyNormal = _q.Add(@"\Memory\Standby Cache Normal Priority Bytes");
        _memStandbyReserve = _q.Add(@"\Memory\Standby Cache Reserve Bytes");
        _memFree = _q.Add(@"\Memory\Free & Zero Page List Bytes");
        _q.Collect();
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        _baseMhz = key?.GetValue("~MHz") is int mhz ? mhz : 0;
        _nvml = Nvml.TryInit();
    }

    public Snapshot Sample()
    {
        _q.Collect();
        var s = new Snapshot();

        // CPU
        s.Cpu = Math.Clamp(_q.ReadOne(_cpuTotal) ?? 0, 0, 100);
        var cores = _q.Read(_cpuCores)
            .Where(kv => !kv.Key.Contains("_Total"))
            .Select(kv => (Key: kv.Key, Value: kv.Value))
            .OrderBy(kv => ParseCoreIndex(kv.Key))
            .Select(kv => Math.Clamp(kv.Value, 0, 100))
            .ToArray();
        s.Cores = cores;
        s.CpuMhz = _baseMhz * (_q.ReadOne(_cpuPerf) ?? 0) / 100;

        // memory
        var ms = new Native.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        if (Native.GlobalMemoryStatusEx(ref ms))
        {
            s.MemTotal = ms.ullTotalPhys;
            s.MemAvail = ms.ullAvailPhys;
            s.MemUsed = ms.ullTotalPhys - ms.ullAvailPhys;
        }
        if (Native.GetPerformanceInfo(out var pi, (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.PERFORMANCE_INFORMATION>()))
        {
            ulong page = (ulong)pi.PageSize;
            s.CommitUsed = (ulong)pi.CommitTotal * page;
            s.CommitLimit = (ulong)pi.CommitLimit * page;
            s.PagedPool = (ulong)pi.KernelPaged * page;
            s.NonPagedPool = (ulong)pi.KernelNonpaged * page;
            s.HandleCount = (int)pi.HandleCount;
            s.ProcessCount = (int)pi.ProcessCount;
            s.ThreadCount = (int)pi.ThreadCount;
        }
        s.Modified = (ulong)(_q.ReadOne(_memModified) ?? 0);
        s.Standby = (ulong)((_q.ReadOne(_memStandbyCore) ?? 0) + (_q.ReadOne(_memStandbyNormal) ?? 0) + (_q.ReadOne(_memStandbyReserve) ?? 0));
        s.Free = (ulong)(_q.ReadOne(_memFree) ?? 0);
        s.Cached = s.Standby + s.Modified;

        // disks
        var idle = _q.Read(_diskIdle);
        var rd = _q.Read(_diskRead);
        var wr = _q.Read(_diskWrite);
        var lat = _q.Read(_diskLatency);
        if (Environment.TickCount64 - _ssdAt > 30_000) { _ssd = ReadSsd(); _ssdAt = Environment.TickCount64; }
        foreach (var inst in idle.Keys.Where(k => k != "_Total").OrderBy(k => k))
        {
            var d = new DiskSample { Instance = inst };
            var parts = inst.Split(' ', 2);
            d.Number = int.TryParse(parts[0], out var n) ? n : -1;
            d.Letters = parts.Length > 1 ? parts[1] : "";
            d.Active = Math.Clamp(100 - idle[inst], 0, 100);
            d.Read = rd.GetValueOrDefault(inst);
            d.Write = wr.GetValueOrDefault(inst);
            d.ResponseMs = lat.GetValueOrDefault(inst) * 1000;
            var st = Static?.Disks.FirstOrDefault(x => x.Number == d.Number);
            if (st != null) { d.Model = st.Model; d.Media = st.Media; d.Size = st.Size; }
            foreach (var t in _ssd)
            {
                if (d.Letters.Length == 0) continue;
                var first = d.Letters.Split(' ')[0];
                if (t.Name.Contains("(" + first, StringComparison.OrdinalIgnoreCase) || t.Name.Contains(" " + first, StringComparison.OrdinalIgnoreCase))
                { d.Temp = t.Temp; d.TempLimit = t.MaxTemp; d.Wear = t.Wear; }
            }
            s.Disks.Add(d);
        }
        s.DiskActive = s.Disks.Count == 0 ? 0 : s.Disks.Max(d => d.Active);
        s.DiskRead = s.Disks.Sum(d => d.Read);
        s.DiskWrite = s.Disks.Sum(d => d.Write);
        s.Ssd = _ssd;

        // network
        SampleNics(s);

        // temperatures
        var tz = _q.Read(_thermal).Values.Select(v => v / 10 - 273.15).Where(v => v > 0 && v < 150).ToList();
        s.Acpi = tz.Count > 0 ? Math.Round(tz.Max(), 1) : null;

        // processes + GPU per process
        var procs = _procs.Sample();
        var adapterMem = _q.Read(_gpuAdapterMem);
        var use = GpuUsage.Compute(_q.Read(_gpuEngine), GpuUsage.MainAdapter(adapterMem));
        var procMem = new Dictionary<int, double>();
        foreach (var (inst, v) in _q.Read(_gpuProcMem))
        {
            int pid = ParseInt(inst, "pid_");
            if (pid > 0) procMem[pid] = procMem.GetValueOrDefault(pid) + v;
        }
        foreach (var p in procs)
        {
            p.Gpu = use.PerPid.GetValueOrDefault(p.Pid);
            p.GpuMem = (ulong)procMem.GetValueOrDefault(p.Pid);
        }
        s.Processes = procs;

        var gpu = new GpuSample { Name = Nvml.Name ?? Static?.GpuName ?? "GPU" };
        foreach (var (k, v) in use.Engines) gpu.Engines[k] = v;
        gpu.DedicatedUsed = (ulong)adapterMem.Values.DefaultIfEmpty(0).Max();
        if (_nvml) Nvml.Read(gpu);   // temperature, power, fan, clocks, memory
        else
        {
            gpu.MemUsed = gpu.DedicatedUsed;
            gpu.MemTotal = Static?.GpuVram ?? 0;
        }
        gpu.Util = use.Util;          // always Task Manager's figure, also on NVIDIA
        s.Gpu = gpu;

        s.Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        return s;
    }

    private void SampleNics(Snapshot s)
    {
        long now = Environment.TickCount64;
        bool refreshStatic = now - _nicStaticAt > 10_000;
        var fresh = new Dictionary<string, NicSample>();
        NetworkInterface[] all;
        try { all = NetworkInterface.GetAllNetworkInterfaces(); }
        catch (NetworkInformationException) { return; }
        foreach (var ni in all)
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            if (all.Any(o => !ReferenceEquals(o, ni) && ni.Name.StartsWith(o.Name + "-", StringComparison.Ordinal))) continue; // filter drivers (WFP, QoS…)
            NicSample n;
            if (!refreshStatic && _nicStatic.TryGetValue(ni.Id, out var cached))
            {
                n = new NicSample
                {
                    Id = cached.Id, Name = cached.Name, Description = cached.Description, Kind = cached.Kind, SpeedBps = cached.SpeedBps, Mac = cached.Mac,
                    IPv4 = cached.IPv4, IPv6 = cached.IPv6, Gateways = cached.Gateways, Dns = cached.Dns, DnsSuffix = cached.DnsSuffix, IsDhcp = cached.IsDhcp,
                };
            }
            else
            {
                n = new NicSample { Id = ni.Id, Name = ni.Name, Description = ni.Description, SpeedBps = ni.Speed, Kind = KindName(ni) };
                var mac = ni.GetPhysicalAddress().GetAddressBytes();
                n.Mac = string.Join(":", mac.Select(b => b.ToString("X2")));
                try
                {
                    var ip = ni.GetIPProperties();
                    foreach (var u in ip.UnicastAddresses)
                    {
                        if (u.Address.AddressFamily == AddressFamily.InterNetwork) n.IPv4.Add($"{u.Address}/{u.PrefixLength}");
                        else if (u.Address.AddressFamily == AddressFamily.InterNetworkV6) n.IPv6.Add(u.Address.ToString());
                    }
                    n.Gateways = ip.GatewayAddresses.Select(g => g.Address.ToString()).Where(a => a != "0.0.0.0" && a != "::").ToList();
                    n.Dns = ip.DnsAddresses.Select(a => a.ToString()).ToList();
                    n.DnsSuffix = string.IsNullOrEmpty(ip.DnsSuffix) ? null : ip.DnsSuffix;
                    try { n.IsDhcp = ip.GetIPv4Properties()?.IsDhcpEnabled ?? false; } catch (NetworkInformationException) { }
                }
                catch (NetworkInformationException) { }
            }
            fresh[ni.Id] = n;
            try
            {
                var st = ni.GetIPStatistics();
                n.TotalDown = st.BytesReceived;
                n.TotalUp = st.BytesSent;
                if (_nicLast.TryGetValue(ni.Id, out var last) && now > last.Stamp)
                {
                    double sec = (now - last.Stamp) / 1000.0;
                    n.Down = Math.Max(0, (st.BytesReceived - last.Rx) / sec);
                    n.Up = Math.Max(0, (st.BytesSent - last.Tx) / sec);
                }
                _nicLast[ni.Id] = (st.BytesReceived, st.BytesSent, now);
            }
            catch (NetworkInformationException) { }
            // hide virtual adapters with no network (Wi-Fi Direct etc.): no gateway and no routable IPv4
            bool usable = n.Gateways.Count > 0 || n.IPv4.Any(a => !a.StartsWith("169.254.", StringComparison.Ordinal));
            if (!usable) continue;
            s.Nics.Add(n);
        }
        if (refreshStatic) { _nicStatic = fresh; _nicStaticAt = now; }
        s.NetDown = s.Nics.Sum(n => n.Down);
        s.NetUp = s.Nics.Sum(n => n.Up);
        s.Nics.Sort((a, b) => (b.Gateways.Count > 0).CompareTo(a.Gateways.Count > 0));
    }

    private static string KindName(NetworkInterface ni) => ni.NetworkInterfaceType switch
    {
        NetworkInterfaceType.Wireless80211 => "Wi-Fi",
        NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT => ni.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) || ni.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ? "仮想アダプター" : "イーサネット",
        NetworkInterfaceType.Ppp => "PPP",
        _ => ni.NetworkInterfaceType.ToString(),
    };

    private static List<SsdTemp> ReadSsd()
    {
        try
        {
            var path = Helper.SsdFile;
            if (!File.Exists(path)) return new();
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            double ms = root.GetProperty("ms").GetDouble();
            if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - ms > 300_000) return new();
            var list = new List<SsdTemp>();
            foreach (var d in root.GetProperty("disks").EnumerateArray())
            {
                list.Add(new SsdTemp
                {
                    Name = d.GetProperty("name").GetString() ?? "",
                    Temp = Num(d, "temp"),
                    MaxTemp = Num(d, "maxTemp"),
                    Wear = Num(d, "wear"),
                    Hours = Num(d, "hours"),
                });
            }
            return list;
        }
        catch (Exception)
        {
            return new();
        }
    }

    private static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static int ParseCoreIndex(string inst)
    {
        var parts = inst.Split(',');
        return parts.Length == 2 && int.TryParse(parts[0], out var g) && int.TryParse(parts[1], out var c) ? g * 1000 + c : int.MaxValue;
    }

    private static int ParseInt(string s, string marker)
    {
        int i = s.IndexOf(marker, StringComparison.Ordinal);
        if (i < 0) return -1;
        i += marker.Length;
        int j = i;
        while (j < s.Length && char.IsDigit(s[j])) j++;
        return int.TryParse(s.AsSpan(i, j - i), out var v) ? v : -1;
    }

    public void Dispose()
    {
        _q.Dispose();
        _procs.Dispose();
    }
}
