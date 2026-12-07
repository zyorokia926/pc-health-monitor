using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PcHealth.Core;

/// <summary>
/// Reads every process in one NtQuerySystemInformation call (as Task Manager does) and turns
/// counters into rates: CPU %, private working set, disk bytes/s, threads, handles.
/// </summary>
internal sealed class ProcessSampler : IDisposable
{
    private IntPtr _buf;
    private int _size = 2 * 1024 * 1024;
    private readonly Dictionary<int, ProcInfo> _procs = new();
    private long _lastStamp;
    private readonly int _ncpu = Environment.ProcessorCount;
    private Dictionary<int, string> _windows = new();
    private long _lastWindowScan;
    private static readonly string WinDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
    private static readonly ConcurrentDictionary<string, (string? Desc, string? Company, ImageSource? Icon)> Meta = new(StringComparer.OrdinalIgnoreCase);

    public ProcessSampler() => _buf = Marshal.AllocHGlobal(_size);

    public List<ProcInfo> Sample()
    {
        int status;
        while ((status = Native.NtQuerySystemInformation(Native.SystemProcessInformation, _buf, _size, out int needed)) == Native.STATUS_INFO_LENGTH_MISMATCH)
        {
            Marshal.FreeHGlobal(_buf);
            _size = Math.Max(needed + 256 * 1024, _size * 2);
            _buf = Marshal.AllocHGlobal(_size);
        }
        if (status != 0) return _procs.Values.ToList();

        long stamp = Stopwatch.GetTimestamp();
        double elapsed100ns = _lastStamp == 0 ? 0 : (stamp - _lastStamp) * 10_000_000.0 / Stopwatch.Frequency;
        _lastStamp = stamp;

        if (Stopwatch.GetElapsedTime(_lastWindowScan).TotalSeconds >= 2 || _lastWindowScan == 0)
        {
            _windows = ScanWindows();
            _lastWindowScan = stamp;
        }

        var seen = new HashSet<int>();
        int offset = 0;
        while (true)
        {
            IntPtr p = _buf + offset;
            int next = Marshal.ReadInt32(p, 0);
            int threads = Marshal.ReadInt32(p, 4);
            long privateWs = Marshal.ReadInt64(p, 8);
            long create = Marshal.ReadInt64(p, 32);
            long user = Marshal.ReadInt64(p, 40);
            long kernel = Marshal.ReadInt64(p, 48);
            ushort nameLen = (ushort)Marshal.ReadInt16(p, 56);
            IntPtr namePtr = Marshal.ReadIntPtr(p, 64);
            int basePri = Marshal.ReadInt32(p, 72);
            int pid = (int)Marshal.ReadIntPtr(p, 80);
            int ppid = (int)Marshal.ReadIntPtr(p, 88);
            int handles = Marshal.ReadInt32(p, 96);
            int session = Marshal.ReadInt32(p, 100);
            long ws = Marshal.ReadInt64(p, 144);
            long commit = Marshal.ReadInt64(p, 184);
            long readBytes = Marshal.ReadInt64(p, 232);
            long writeBytes = Marshal.ReadInt64(p, 240);

            if (pid != 0)
            {
                seen.Add(pid);
                if (!_procs.TryGetValue(pid, out var pi) || pi.CreateTime != create)
                {
                    pi = new ProcInfo { Pid = pid, CreateTime = create };
                    pi.Name = pid == 4 ? "System" : namePtr != IntPtr.Zero ? Marshal.PtrToStringUni(namePtr, nameLen / 2) : "";
                    pi.LastCpuTime = user + kernel;
                    pi.LastIo = readBytes + writeBytes;
                    _procs[pid] = pi;
                }
                long cpuTime = user + kernel;
                long io = readBytes + writeBytes;
                if (elapsed100ns > 0)
                {
                    pi.Cpu = Math.Clamp((cpuTime - pi.LastCpuTime) * 100.0 / (elapsed100ns * _ncpu), 0, 100);
                    pi.DiskBps = Math.Max(0, (io - pi.LastIo) * 1e7 / elapsed100ns);
                }
                pi.LastCpuTime = cpuTime;
                pi.LastIo = io;
                pi.ParentPid = ppid;
                pi.Threads = threads;
                pi.Handles = handles;
                pi.SessionId = session;
                pi.Priority = basePri;
                pi.PrivateWs = (ulong)Math.Max(0, privateWs);
                pi.WorkingSet = (ulong)Math.Max(0, ws);
                pi.Commit = (ulong)Math.Max(0, commit);
                pi.IsSuspended = threads > 0 && AllThreadsSuspended(p, threads);
                pi.WindowTitle = _windows.TryGetValue(pid, out var title) ? title : null;
                if (!pi.MetaLoaded) LoadMeta(pi);
                pi.Kind = pi.WindowTitle != null ? ProcKind.App
                    : (pi.Path == null || pi.Path.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase) || session == 0 && pi.Path.Contains("\\Windows", StringComparison.OrdinalIgnoreCase)) ? ProcKind.Windows
                    : ProcKind.Background;
            }
            if (next == 0) break;
            offset += next;
        }
        foreach (var dead in _procs.Keys.Where(k => !seen.Contains(k)).ToList()) _procs.Remove(dead);
        return _procs.Values.ToList();
    }

    private static bool AllThreadsSuspended(IntPtr proc, int threads)
    {
        // SYSTEM_THREAD_INFORMATION entries (80 bytes) follow the 256-byte process record.
        for (int i = 0; i < threads; i++)
        {
            IntPtr t = proc + 256 + i * 80;
            int state = Marshal.ReadInt32(t, 68);
            int reason = Marshal.ReadInt32(t, 72);
            if (state != 5 || reason != 5) return false;
        }
        return true;
    }

    private static void LoadMeta(ProcInfo pi)
    {
        pi.MetaLoaded = true;
        pi.Path = ImagePath(pi.Pid);
        if (pi.Path == null) return;
        var m = Meta.GetOrAdd(pi.Path, path =>
        {
            string? desc = null, company = null;
            try
            {
                var v = FileVersionInfo.GetVersionInfo(path);
                desc = string.IsNullOrWhiteSpace(v.FileDescription) ? null : v.FileDescription.Trim();
                company = string.IsNullOrWhiteSpace(v.CompanyName) ? null : v.CompanyName.Trim();
            }
            catch (Exception) { }
            return (desc, company, IconFor(path));
        });
        pi.Description = m.Desc;
        pi.Company = m.Company;
        pi.Icon = m.Icon;
    }

    public static string? ImagePath(int pid)
    {
        IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int len = sb.Capacity;
            return Native.QueryFullProcessImageName(h, 0, sb, ref len) ? sb.ToString(0, len) : null;
        }
        finally { Native.CloseHandle(h); }
    }

    public static ImageSource? IconFor(string path)
    {
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon == null) return null;
            var src = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
            src.Freeze();
            return src;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The command line, read from the process (works for our own user's processes).</summary>
    public static string? CommandLine(int pid)
    {
        IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        IntPtr buf = Marshal.AllocHGlobal(65536);
        try
        {
            if (Native.NtQueryInformationProcess(h, Native.ProcessCommandLineInformation, buf, 65536, out _) != 0) return null;
            ushort len = (ushort)Marshal.ReadInt16(buf, 0);
            IntPtr str = Marshal.ReadIntPtr(buf, 8);
            return str == IntPtr.Zero ? null : Marshal.PtrToStringUni(str, len / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
            Native.CloseHandle(h);
        }
    }

    private static Dictionary<int, string> ScanWindows()
    {
        var result = new Dictionary<int, string>();
        Native.EnumWindows((hwnd, _) =>
        {
            if (!Native.IsWindowVisible(hwnd)) return true;
            if (Native.GetWindow(hwnd, Native.GW_OWNER) != IntPtr.Zero) return true;
            long ex = (long)Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE);
            if ((ex & Native.WS_EX_TOOLWINDOW) != 0) return true;
            if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return true;
            int len = Native.GetWindowTextLength(hwnd);
            if (len == 0) return true;
            var sb = new StringBuilder(len + 1);
            Native.GetWindowText(hwnd, sb, sb.Capacity);
            Native.GetWindowThreadProcessId(hwnd, out int pid);
            if (!result.ContainsKey(pid)) result[pid] = sb.ToString();
            return true;
        }, IntPtr.Zero);
        return result;
    }

    public void Dispose()
    {
        if (_buf != IntPtr.Zero) Marshal.FreeHGlobal(_buf);
        _buf = IntPtr.Zero;
    }
}
