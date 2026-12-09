using System.Runtime.InteropServices;
using System.Text;

namespace PcHealth.Core;

/// <summary>Win32 / NT calls the app needs. All read-only except window styling.</summary>
internal static class Native
{
    // ---------------------------------------------------------------- processes
    [DllImport("ntdll.dll")]
    public static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);

    [DllImport("ntdll.dll")]
    public static extern int NtQueryInformationProcess(IntPtr process, int infoClass, IntPtr buffer, int length, out int returnLength);

    public const int SystemProcessInformation = 5;
    public const int ProcessCommandLineInformation = 60;
    public const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    public static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    // ---------------------------------------------------------------- memory
    [StructLayout(LayoutKind.Sequential)]
    public struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);

    [StructLayout(LayoutKind.Sequential)]
    public struct PERFORMANCE_INFORMATION
    {
        public uint cb;
        public UIntPtr CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
        public uint HandleCount, ProcessCount, ThreadCount;
    }

    [DllImport("psapi.dll")]
    public static extern bool GetPerformanceInfo(out PERFORMANCE_INFORMATION info, uint size);

    [DllImport("kernel32.dll")]
    public static extern ulong GetTickCount64();

    // ---------------------------------------------------------------- windows
    public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);

    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);

    public const uint GW_OWNER = 4;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);

    [DllImport("user32.dll")]
    public static extern int GetWindowTextLength(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    public static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    public static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    public const int GWL_EXSTYLE = -20;
    public const int GWLP_HWNDPARENT = -8;
    public const long WS_EX_TRANSPARENT = 0x20;
    public const long WS_EX_TOOLWINDOW = 0x80;
    public const long WS_EX_APPWINDOW = 0x40000;
    public const long WS_EX_LAYERED = 0x80000;
    public const long WS_EX_NOACTIVATE = 0x08000000;

    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const int DWMWA_CLOAKED = 14;

    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    public static readonly IntPtr HWND_BOTTOM = new(1);
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public static readonly IntPtr HWND_NOTOPMOST = new(-2);
    public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_NOOWNERZORDER = 0x200;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(string className, string? windowName);

    [DllImport("user32.dll")]
    public static extern bool DestroyIcon(IntPtr icon);

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPOS
    {
        public IntPtr hwnd, hwndInsertAfter;
        public int x, y, cx, cy;
        public uint flags;
    }

    public const int WM_WINDOWPOSCHANGING = 0x46;

    // ---------------------------------------------------------------- network
    [DllImport("iphlpapi.dll")]
    public static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, int reserved);

    [DllImport("iphlpapi.dll")]
    public static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int af, int tableClass, int reserved);

    public const int AF_INET = 2, AF_INET6 = 23;
    public const int TCP_TABLE_OWNER_PID_ALL = 5;
    public const int UDP_TABLE_OWNER_PID = 1;

    [DllImport("iphlpapi.dll")]
    public static extern int SendARP(uint destIp, uint srcIp, byte[] mac, ref int length);

    // ---------------------------------------------------------------- firmware
    [DllImport("kernel32.dll")]
    public static extern uint GetSystemFirmwareTable(uint provider, uint id, IntPtr buffer, uint size);
}

/// <summary>NVIDIA's management library (ships with the driver). Absent on other GPUs.</summary>
internal static class Nvml
{
    private const string Lib = "nvml.dll";

    [StructLayout(LayoutKind.Sequential)] private struct Util { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] private struct Mem { public ulong Total, Free, Used; }

    [DllImport(Lib, EntryPoint = "nvmlInit_v2")] private static extern int Init();
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetHandleByIndex_v2")] private static extern int GetHandle(uint index, out IntPtr device);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetName")] private static extern int GetName(IntPtr device, byte[] name, uint length);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetTemperature")] private static extern int GetTemperature(IntPtr device, int sensor, out uint temp);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetUtilizationRates")] private static extern int GetUtilization(IntPtr device, out Util util);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetMemoryInfo")] private static extern int GetMemory(IntPtr device, out Mem mem);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetPowerUsage")] private static extern int GetPower(IntPtr device, out uint milliwatts);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetEnforcedPowerLimit")] private static extern int GetPowerLimit(IntPtr device, out uint milliwatts);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetFanSpeed")] private static extern int GetFan(IntPtr device, out uint percent);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetClockInfo")] private static extern int GetClock(IntPtr device, int type, out uint mhz);
    [DllImport(Lib, EntryPoint = "nvmlSystemGetDriverVersion")] private static extern int GetDriver(byte[] version, uint length);

    private static IntPtr _device;
    private static bool _ready;
    private static bool _tried;

    public static string? Name { get; private set; }
    public static string? Driver { get; private set; }

    public static bool TryInit()
    {
        if (_tried) return _ready;
        _tried = true;
        try
        {
            if (Init() != 0) return false;
            if (GetHandle(0, out _device) != 0) return false;
            var buf = new byte[96];
            if (GetName(_device, buf, (uint)buf.Length) == 0) Name = Cstr(buf);
            var drv = new byte[80];
            if (GetDriver(drv, (uint)drv.Length) == 0) Driver = Cstr(drv);
            _ready = true;
        }
        catch (Exception)
        {
            _ready = false;
        }
        return _ready;
    }

    private static string Cstr(byte[] b)
    {
        int n = Array.IndexOf(b, (byte)0);
        return Encoding.ASCII.GetString(b, 0, n < 0 ? b.Length : n);
    }

    /// <summary>Board power draw in watts, or null.</summary>
    public static double? PowerW()
    {
        if (!_ready) return null;
        try { return GetPower(_device, out var p) == 0 ? p / 1000.0 : null; }
        catch (Exception) { return null; }
    }

    // ---- details for the sensors page (each call may be missing on older drivers)

    [StructLayout(LayoutKind.Sequential)] private struct FanInfo { public uint Version, Fan, Speed; }
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetNumFans")] private static extern int GetNumFans(IntPtr d, out uint n);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetFanSpeed_v2")] private static extern int GetFanV2(IntPtr d, uint fan, out uint pct);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetTargetFanSpeed")] private static extern int GetTargetFan(IntPtr d, uint fan, out uint pct);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetFanSpeedRPM")] private static extern int GetFanRpm(IntPtr d, ref FanInfo info);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetPerformanceState")] private static extern int GetPState(IntPtr d, out int p);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetMaxClockInfo")] private static extern int GetMaxClock(IntPtr d, int type, out uint mhz);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetCurrPcieLinkGeneration")] private static extern int GetPcieGen(IntPtr d, out uint v);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetCurrPcieLinkWidth")] private static extern int GetPcieWidth(IntPtr d, out uint v);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetMaxPcieLinkGeneration")] private static extern int GetPcieGenMax(IntPtr d, out uint v);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetMaxPcieLinkWidth")] private static extern int GetPcieWidthMax(IntPtr d, out uint v);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetPcieThroughput")] private static extern int GetPcieTp(IntPtr d, int counter, out uint kbps);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetVbiosVersion")] private static extern int GetVbios(IntPtr d, byte[] v, uint len);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetCurrentClocksThrottleReasons")] private static extern int GetThrottle(IntPtr d, out ulong reasons);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetPowerManagementDefaultLimit")] private static extern int GetDefaultLimit(IntPtr d, out uint mw);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetTotalEnergyConsumption")] private static extern int GetEnergy(IntPtr d, out ulong mj);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetEncoderUtilization")] private static extern int GetEnc(IntPtr d, out uint util, out uint period);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetDecoderUtilization")] private static extern int GetDec(IntPtr d, out uint util, out uint period);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetTemperatureThreshold")] private static extern int GetTempThr(IntPtr d, int thr, out uint t);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetMemoryBusWidth")] private static extern int GetBusWidth(IntPtr d, out uint bits);
    [DllImport(Lib, EntryPoint = "nvmlDeviceGetNumGpuCores")] private static extern int GetCores(IntPtr d, out uint n);

    public sealed class Detail
    {
        public List<(int Fan, uint? Percent, uint? Target, uint? Rpm)> Fans = new();
        public int? PState;
        public uint? Clock, ClockMax, SmClock, MemClock, MemClockMax, VideoClock;
        public uint? PcieGen, PcieWidth, PcieGenMax, PcieWidthMax, PcieTxKBs, PcieRxKBs;
        public string? Vbios;
        public ulong? Throttle;
        public double? Power, PowerLimit, PowerDefault, EnergyKwh;
        public uint? Encoder, Decoder, SlowdownTemp, ShutdownTemp, BusWidth, Cores, Temp, Util, MemUtil;
    }

    private static readonly HashSet<string> Missing = new();

    private static T? Try<T>(string name, Func<(int Rc, T Value)> call) where T : struct
    {
        if (Missing.Contains(name)) return null;
        try { var (rc, v) = call(); return rc == 0 ? v : null; }
        catch (EntryPointNotFoundException) { Missing.Add(name); return null; }
        catch (Exception) { return null; }
    }

    public static Detail? ReadDetail()
    {
        if (!_ready) return null;
        var d = new Detail();
        var dev = _device;
        uint n = Try("fans", () => (GetNumFans(dev, out var x), x)) ?? 0;
        for (uint i = 0; i < Math.Min(n, 8); i++)
        {
            uint fi = i;
            uint? pct = Try("fan2", () => (GetFanV2(dev, fi, out var x), x));
            uint? target = Try("fant", () => (GetTargetFan(dev, fi, out var x), x));
            uint? rpm = Try("rpm", () => { var info = new FanInfo { Version = (uint)(Marshal.SizeOf<FanInfo>() | (1 << 24)), Fan = fi }; int rc = GetFanRpm(dev, ref info); return (rc, info.Speed); });
            d.Fans.Add(((int)i, pct, target, rpm));
        }
        if (n == 0 && Try("fan", () => (GetFan(dev, out var x), x)) is uint only) d.Fans.Add((0, only, null, null));
        d.PState = Try("pstate", () => (GetPState(dev, out var x), x));
        d.Clock = Try("clk", () => (GetClock(dev, 0, out var x), x));
        d.SmClock = Try("clk", () => (GetClock(dev, 1, out var x), x));
        d.MemClock = Try("clk", () => (GetClock(dev, 2, out var x), x));
        d.VideoClock = Try("clk", () => (GetClock(dev, 3, out var x), x));
        d.ClockMax = Try("maxclk", () => (GetMaxClock(dev, 0, out var x), x));
        d.MemClockMax = Try("maxclk", () => (GetMaxClock(dev, 2, out var x), x));
        d.PcieGen = Try("pgen", () => (GetPcieGen(dev, out var x), x));
        d.PcieWidth = Try("pwid", () => (GetPcieWidth(dev, out var x), x));
        d.PcieGenMax = Try("pgenm", () => (GetPcieGenMax(dev, out var x), x));
        d.PcieWidthMax = Try("pwidm", () => (GetPcieWidthMax(dev, out var x), x));
        d.PcieTxKBs = Try("ptp", () => (GetPcieTp(dev, 0, out var x), x));
        d.PcieRxKBs = Try("ptp", () => (GetPcieTp(dev, 1, out var x), x));
        d.Throttle = Try("thr", () => (GetThrottle(dev, out var x), x));
        d.Power = Try("pw", () => (GetPower(dev, out var x), x)) is uint p ? p / 1000.0 : null;
        d.PowerLimit = Try("pl", () => (GetPowerLimit(dev, out var x), x)) is uint pl ? pl / 1000.0 : null;
        d.PowerDefault = Try("pld", () => (GetDefaultLimit(dev, out var x), x)) is uint pd ? pd / 1000.0 : null;
        d.EnergyKwh = Try("en", () => (GetEnergy(dev, out var x), x)) is ulong e ? e / 3.6e9 : null;
        d.Encoder = Try("enc", () => (GetEnc(dev, out var x, out _), x));
        d.Decoder = Try("dec", () => (GetDec(dev, out var x, out _), x));
        d.ShutdownTemp = Try("tthr", () => (GetTempThr(dev, 0, out var x), x));
        d.SlowdownTemp = Try("tthr", () => (GetTempThr(dev, 1, out var x), x));
        d.BusWidth = Try("bus", () => (GetBusWidth(dev, out var x), x));
        d.Cores = Try("cores", () => (GetCores(dev, out var x), x));
        d.Temp = Try("temp", () => (GetTemperature(dev, 0, out var x), x));
        if (Try("util", () => (GetUtilization(dev, out var u), u)) is Util uu) { d.Util = uu.Gpu; d.MemUtil = uu.Memory; }
        if (d.Vbios == null)
        {
            try { var b = new byte[64]; if (GetVbios(dev, b, (uint)b.Length) == 0) d.Vbios = Cstr(b); } catch (Exception) { }
        }
        return d;
    }

    /// <summary>Cheap reading for the fast (5 times a second) sampler: temperature and power.</summary>
    public static (double? Temp, double? Power) Quick()
    {
        if (!_ready) return (null, null);
        try
        {
            double? t = GetTemperature(_device, 0, out var tt) == 0 ? tt : null;
            double? p = GetPower(_device, out var pw) == 0 ? pw / 1000.0 : null;
            return (t, p);
        }
        catch (Exception) { return (null, null); }
    }

    /// <summary>Why the GPU is running slower than it could, in plain words.</summary>
    public static List<string> ThrottleText(ulong r)
    {
        var l = new List<string>();
        if ((r & 0x1) != 0) l.Add("使われていないので省電力");
        if ((r & 0x2) != 0) l.Add("アプリが速度を指定");
        if ((r & 0x4) != 0) l.Add("電力の上限");
        if ((r & 0x8) != 0) l.Add("ブースト停止");
        if ((r & 0x20) != 0) l.Add("温度による減速 (ソフト)");
        if ((r & 0x40) != 0) l.Add("温度による減速 (ハード)");
        if ((r & 0x80) != 0) l.Add("電源による減速");
        if ((r & 0x100) != 0) l.Add("表示のための同期");
        return l;
    }

    public static void Read(GpuSample g)
    {
        if (!_ready) return;
        try
        {
            if (GetTemperature(_device, 0, out var t) == 0) g.Temp = t;
            if (GetUtilization(_device, out var u) == 0) g.Util = u.Gpu;
            if (GetMemory(_device, out var m) == 0) { g.MemUsed = m.Used; g.MemTotal = m.Total; }
            if (GetPower(_device, out var p) == 0) g.Power = p / 1000.0;
            if (GetPowerLimit(_device, out var pl) == 0) g.PowerLimit = pl / 1000.0;
            if (GetFan(_device, out var f) == 0) g.Fan = f;
            else if (!Missing.Contains("fan2")) { try { if (GetFanV2(_device, 0, out var f2) == 0) g.Fan = f2; } catch (EntryPointNotFoundException) { Missing.Add("fan2"); } }
            if (GetClock(_device, 0, out var c) == 0) g.Clock = c;
            if (GetClock(_device, 2, out var mc) == 0) g.MemClock = mc;
        }
        catch (Exception)
        {
            // the driver can be updated under us; keep the app alive
        }
    }
}

/// <summary>
/// Windows' own table of LAN neighbours (the ARP cache: IPv4 address → hardware address).
/// Reading it sends nothing; <see cref="Resolve"/> asks one address again.
/// </summary>
internal static class Neighbors
{
    public const int Unreachable = 0, Incomplete = 1, Probe = 2, Delay = 3, Stale = 4, Reachable = 5, Permanent = 6;
    private const int RowSize = 88; // MIB_IPNET_ROW2 on x64

    public readonly record struct Entry(uint Ip, string Mac, int State);

    [DllImport("iphlpapi.dll")] private static extern int GetIpNetTable2(ushort family, out IntPtr table);
    [DllImport("iphlpapi.dll")] private static extern void FreeMibTable(IntPtr table);
    [DllImport("iphlpapi.dll")] private static extern int ResolveIpNetEntry2(IntPtr row, IntPtr source);

    /// <summary>IPv4 entries of one network adapter that carry a real (unicast) hardware address. Ip is in host order.</summary>
    public static List<Entry> Read(int ifIndex)
    {
        var list = new List<Entry>();
        if (GetIpNetTable2(2, out var table) != 0 || table == IntPtr.Zero) return list;
        try
        {
            int n = Marshal.ReadInt32(table);
            var mac = new byte[6];
            for (int i = 0; i < n; i++)
            {
                IntPtr row = table + 8 + i * RowSize;
                if (Marshal.ReadInt16(row) != 2 || Marshal.ReadInt32(row + 28) != ifIndex) continue;
                if (Marshal.ReadInt32(row + 72) != 6) continue;
                Marshal.Copy(row + 40, mac, 0, 6);
                if ((mac[0] & 1) != 0 || mac.All(b => b == 0)) continue; // broadcast / multicast / not known yet
                uint ip = (uint)(Marshal.ReadByte(row + 4) << 24 | Marshal.ReadByte(row + 5) << 16 | Marshal.ReadByte(row + 6) << 8 | Marshal.ReadByte(row + 7));
                list.Add(new Entry(ip, string.Join(":", mac.Select(b => b.ToString("X2"))), Marshal.ReadInt32(row + 76)));
            }
        }
        finally { FreeMibTable(table); }
        return list;
    }

    /// <summary>
    /// Forgets what Windows remembers for this address and asks it again (ARP). Blocks until it answers
    /// (milliseconds) or Windows gives up (about 3 s). Returns its hardware address, or null.
    /// </summary>
    public static string? Resolve(uint ip, int ifIndex)
    {
        IntPtr row = Marshal.AllocHGlobal(RowSize);
        try
        {
            for (int i = 0; i < RowSize; i++) Marshal.WriteByte(row, i, 0);
            Marshal.WriteInt16(row, 2);
            Marshal.WriteByte(row + 4, (byte)(ip >> 24)); Marshal.WriteByte(row + 5, (byte)(ip >> 16));
            Marshal.WriteByte(row + 6, (byte)(ip >> 8)); Marshal.WriteByte(row + 7, (byte)ip);
            Marshal.WriteInt32(row + 28, ifIndex);
            if (ResolveIpNetEntry2(row, IntPtr.Zero) != 0 || Marshal.ReadInt32(row + 72) != 6) return null;
            var mac = new byte[6];
            Marshal.Copy(row + 40, mac, 0, 6);
            return mac.All(b => b == 0) ? null : string.Join(":", mac.Select(b => b.ToString("X2")));
        }
        catch (Exception) { return null; }
        finally { Marshal.FreeHGlobal(row); }
    }
}
