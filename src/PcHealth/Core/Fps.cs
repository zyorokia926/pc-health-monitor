using System.Runtime.InteropServices;

namespace PcHealth.Core;

/// <summary>
/// Frame rate of the app in front, counted from the DirectX "Present" events (ETW, like PresentMon).
/// Needs the right to start a trace session: administrators or members of "Performance Log Users".
/// Covers DirectX 9–12 (most games); Vulkan and OpenGL games are not counted.
/// </summary>
public sealed class Fps : IDisposable
{
    private static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3d9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private const string SessionName = "PcHealthFps";

    private readonly Dictionary<int, int> _counts = new();
    private readonly object _lock = new();
    private ulong _session;
    private ulong _trace;
    private Thread? _thread;
    private EventRecordCallback? _callback;
    private System.Diagnostics.Stopwatch _window = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>Frames per second per process id over the last second.</summary>
    public Dictionary<int, double> Rates { get; private set; } = new();
    public bool Running { get; private set; }
    /// <summary>Why it is not running (Japanese), or null.</summary>
    public string? Problem { get; private set; }

    public bool Start()
    {
        if (Running) return true;
        StopSession();
        int propsSize = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>() + 1024;
        IntPtr props = Marshal.AllocHGlobal(propsSize);
        try
        {
            Fill(props, propsSize);
            uint err = StartTrace(out _session, SessionName, props);
            if (err == 5)
            {
                Problem = "FPS を測る許可がありません。「FPS を測れるようにする」を押して、サインインし直してください。";
                return false;
            }
            if (err != 0) { Problem = $"計測を始められませんでした (コード {err})"; return false; }
            foreach (var g in new[] { Dxgi, D3d9 })
            {
                var guid = g;
                EnableTraceEx2(_session, ref guid, 1 /*enable*/, 4 /*info*/, 0, 0, 0, IntPtr.Zero);
            }
        }
        finally { Marshal.FreeHGlobal(props); }

        _callback = OnEvent;
        var log = new EVENT_TRACE_LOGFILE
        {
            LoggerName = SessionName,
            ProcessTraceMode = 0x00000100 | 0x10000000, // real time + EVENT_RECORD callback
            EventRecordCallback = Marshal.GetFunctionPointerForDelegate(_callback),
            CurrentEvent = new byte[88],
            LogfileHeader = new byte[280],
        };
        _trace = OpenTrace(ref log);
        if (_trace == ulong.MaxValue || _trace == 0xFFFFFFFF) { Problem = "計測を開けませんでした"; StopSession(); return false; }
        _thread = new Thread(() =>
        {
            var handles = new[] { _trace };
            ProcessTrace(handles, 1, IntPtr.Zero, IntPtr.Zero);
        }) { IsBackground = true, Name = "fps-etw" };
        _thread.Start();
        Running = true;
        Problem = null;
        return true;
    }

    private void OnEvent(IntPtr record)
    {
        // EVENT_RECORD: EVENT_HEADER first; Id at offset 40 (EVENT_DESCRIPTOR), ProcessId at 12, ProviderId at 24
        int pid = Marshal.ReadInt32(record, 12);
        var provider = new Guid(ReadBytes(record, 24, 16));
        ushort id = (ushort)Marshal.ReadInt16(record, 40);
        bool present = (provider == Dxgi && id == 42) || (provider == D3d9 && id == 1);
        if (!present) return;
        lock (_lock) _counts[pid] = _counts.GetValueOrDefault(pid) + 1;
    }

    private static byte[] ReadBytes(IntPtr p, int offset, int n)
    {
        var b = new byte[n];
        Marshal.Copy(p + offset, b, 0, n);
        return b;
    }

    /// <summary>Call about once a second: turns the counts into rates.</summary>
    public void Tick()
    {
        double secs = Math.Max(0.2, _window.Elapsed.TotalSeconds);
        _window.Restart();
        lock (_lock)
        {
            Rates = _counts.ToDictionary(kv => kv.Key, kv => kv.Value / secs);
            _counts.Clear();
        }
    }

    /// <summary>FPS of the window in front, with its process id (null when it draws nothing through DirectX).</summary>
    public (int Pid, double Fps)? Foreground()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero) return null;
        GetWindowThreadProcessId(h, out uint pid);
        return Rates.TryGetValue((int)pid, out var f) && f > 0 ? ((int)pid, f) : null;
    }

    public void Stop()
    {
        if (!Running) return;
        Running = false;
        if (_trace != 0) CloseTrace(_trace);
        StopSession();
    }

    private void StopSession()
    {
        int size = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>() + 1024;
        IntPtr props = Marshal.AllocHGlobal(size);
        try
        {
            Fill(props, size);
            ControlTrace(0, SessionName, props, 1 /*stop*/);
        }
        finally { Marshal.FreeHGlobal(props); }
    }

    private static void Fill(IntPtr props, int size)
    {
        var zero = new byte[size];
        Marshal.Copy(zero, 0, props, size);
        var p = new EVENT_TRACE_PROPERTIES
        {
            Wnode = new WNODE_HEADER { BufferSize = (uint)size, Flags = 0x00020000 /*WNODE_FLAG_TRACED_GUID*/, ClientContext = 1 },
            LogFileMode = 0x00000100 /*real time*/,
            BufferSize = 64,
            MinimumBuffers = 4,
            MaximumBuffers = 16,
            FlushTimer = 1,
            LoggerNameOffset = (uint)Marshal.SizeOf<EVENT_TRACE_PROPERTIES>(),
        };
        Marshal.StructureToPtr(p, props, false);
    }

    public void Dispose() => Stop();

    // ---------------- interop

    [StructLayout(LayoutKind.Sequential)]
    private struct WNODE_HEADER
    {
        public uint BufferSize, ProviderId;
        public ulong HistoricalContext;
        public long TimeStamp;
        public Guid Guid;
        public uint ClientContext, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_TRACE_PROPERTIES
    {
        public WNODE_HEADER Wnode;
        public uint BufferSize, MinimumBuffers, MaximumBuffers, MaximumFileSize, LogFileMode, FlushTimer, EnableFlags;
        public int AgeLimit;
        public uint NumberOfBuffers, FreeBuffers, EventsLost, BuffersWritten, LogBuffersLost, RealTimeBuffersLost;
        public IntPtr LoggerThreadId;
        public uint LogFileNameOffset, LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct EVENT_TRACE_LOGFILE
    {
        public string? LogFileName;
        public string LoggerName;
        public long CurrentTime;
        public uint BuffersRead;
        public uint ProcessTraceMode;
        // EVENT_TRACE CurrentEvent (88 bytes on x64)
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 88)] public byte[] CurrentEvent;
        // TRACE_LOGFILE_HEADER (280 bytes on x64)
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 280)] public byte[] LogfileHeader;
        public IntPtr BufferCallback;
        public uint BufferSize, Filled, EventsLost;
        public IntPtr EventRecordCallback;
        public uint IsKernelTrace;
        public IntPtr Context;
    }

    private delegate void EventRecordCallback(IntPtr record);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern uint StartTrace(out ulong handle, string name, IntPtr props);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern uint ControlTrace(ulong handle, string name, IntPtr props, uint code);
    [DllImport("advapi32.dll")] private static extern uint EnableTraceEx2(ulong handle, ref Guid provider, uint control, byte level, ulong any, ulong all, uint timeout, IntPtr parameters);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "OpenTraceW")] private static extern ulong OpenTrace(ref EVENT_TRACE_LOGFILE log);
    [DllImport("advapi32.dll")] private static extern uint ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);
    [DllImport("advapi32.dll")] private static extern uint CloseTrace(ulong handle);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
}
