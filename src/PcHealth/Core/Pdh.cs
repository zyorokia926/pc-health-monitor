using System.Runtime.InteropServices;

namespace PcHealth.Core;

/// <summary>Thin wrapper over the Performance Data Helper API (the source Task Manager uses).</summary>
internal sealed class PdhQuery : IDisposable
{
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQuery(string? source, IntPtr user, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize, out uint count, IntPtr buffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);

    private const uint PDH_FMT_DOUBLE = 0x200;
    private const uint PDH_FMT_NOCAP100 = 0x8000;
    private const uint PDH_MORE_DATA = 0x800007D2;

    private IntPtr _query;
    private IntPtr _buffer = IntPtr.Zero;
    private uint _bufferSize;

    public PdhQuery()
    {
        if (PdhOpenQuery(null, IntPtr.Zero, out _query) != 0) _query = IntPtr.Zero;
    }

    public sealed class Counter
    {
        internal IntPtr Handle;
        public string Path = "";
    }

    public Counter? Add(string path)
    {
        if (_query == IntPtr.Zero) return null;
        return PdhAddEnglishCounter(_query, path, IntPtr.Zero, out var c) == 0 ? new Counter { Handle = c, Path = path } : null;
    }

    public void Collect()
    {
        if (_query != IntPtr.Zero) PdhCollectQueryData(_query);
    }

    /// <summary>All instances of a wildcard counter, by instance name. Duplicate names are summed.</summary>
    public Dictionary<string, double> Read(Counter? counter)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (counter == null) return result;
        uint size = _bufferSize;
        uint status = PdhGetFormattedCounterArray(counter.Handle, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out uint count, _buffer);
        if (status == PDH_MORE_DATA)
        {
            if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
            _bufferSize = size + 4096;
            _buffer = Marshal.AllocHGlobal((int)_bufferSize);
            size = _bufferSize;
            status = PdhGetFormattedCounterArray(counter.Handle, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out count, _buffer);
        }
        if (status != 0) return result;
        // PDH_FMT_COUNTERVALUE_ITEM_W: LPWSTR name; { DWORD status; (pad); double value }  = 24 bytes on x64
        const int itemSize = 24;
        for (int i = 0; i < count; i++)
        {
            IntPtr item = _buffer + i * itemSize;
            string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "";
            int cstatus = Marshal.ReadInt32(item, 8);
            if (cstatus != 0 && cstatus != 0x00000001) continue; // PDH_CSTATUS_VALID_DATA / NEW_DATA
            double v = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16));
            if (double.IsNaN(v) || double.IsInfinity(v)) continue;
            result[name] = result.TryGetValue(name, out var prev) ? prev + v : v;
        }
        return result;
    }

    public double? ReadOne(Counter? counter, string instance = "")
    {
        var all = Read(counter);
        if (all.Count == 0) return null;
        if (instance.Length == 0) return all.Values.First();
        return all.TryGetValue(instance, out var v) ? v : null;
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        _query = IntPtr.Zero;
        if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
        _buffer = IntPtr.Zero;
    }
}
