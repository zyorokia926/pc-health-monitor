using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace PcHealth.Core;

/// <summary>
/// The fan agent: <c>PcHealth.exe --fan-agent --user SID</c>, started as SYSTEM at boot by a scheduled task
/// (see <see cref="Fans.Install"/>). Reads the motherboard's fan chip and the GPU's fans with
/// LibreHardwareMonitor (the chip needs the PawnIO driver), drives each fan as set in the app, and answers
/// the app over a named pipe that only SYSTEM, administrators and the user who installed it may open.
/// Safety: never below 20% (GPU: its own minimum), full speed when the temperature a curve follows cannot
/// be read, full speed for every driven fan when the CPU reaches 90°C or the GPU 87°C, and every fan is
/// given back to the BIOS when the agent stops.
/// </summary>
public static class FanAgent
{
    private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "pc-health", "fans");
    private static string ConfigPath => Path.Combine(Dir, "config.json");
    private static string LogPath => Path.Combine(Dir, "agent.log");

    private const double FloorPercent = 20, CpuHot = 90, CpuCool = 80, GpuHot = 87, GpuCool = 77;

    private sealed class AgentConfig
    {
        public Dictionary<string, FanSetting> Fans { get; set; } = new();
        /// <summary>The ASUS service's start type (registry Start value) before this program stopped it; null = not stopped by us.</summary>
        public int? AsusStart { get; set; }
    }

    private sealed class Slot
    {
        public required ISensor Control;
        public ISensor? Speed;
        public required string Group;
        public bool Driven;
        public float? Applied;
        public double Smoothed = -1;
        public DateTime TestUntil;
    }

    private static readonly object Gate = new();
    private static AgentConfig _config = new();
    private static readonly List<Slot> Slots = new();
    private static readonly List<(ISensor Speed, string Group)> SpeedOnly = new();
    private static FanStatus _status = new();
    private static volatile bool _quit;
    private static bool _emergency;

    public static bool IsAgentRun(string[] args) => args.Contains("--fan-agent");

    public static void Run(string[] args)
    {
        using var single = new Mutex(true, @"Global\PcHealth.FanAgent", out bool first);
        if (!first) return;
        int u = Array.IndexOf(args, "--user");
        string? userSid = u >= 0 && u + 1 < args.Length ? args[u + 1] : null;
        Directory.CreateDirectory(Dir);
        Log("start " + Fans.AppVersion);
        _config = SafeFile.LoadJson<AgentConfig>(ConfigPath) ?? new AgentConfig();

        var computer = new Computer { IsMotherboardEnabled = true, IsGpuEnabled = true, IsCpuEnabled = true };
        string? openError = null;
        try { computer.Open(); }
        catch (Exception ex) { openError = ex.Message; Log("open: " + ex); }
        Discover(computer);

        AppDomain.CurrentDomain.ProcessExit += (_, _) => GiveBack();
        var server = new Thread(() => Serve(userSid)) { IsBackground = true, Name = "fan pipe" };
        server.Start();

        int tick = 0;
        while (!_quit)
        {
            try
            {
                foreach (var h in computer.Hardware) Update(h);
                lock (Gate) { Apply(computer, tick % 10 == 0); _status = Build(computer, openError); }
            }
            catch (Exception ex) { Log("loop: " + ex.Message); }
            tick++;
            for (int i = 0; i < 10 && !_quit; i++) Thread.Sleep(100);
        }
        GiveBack();
        try { computer.Close(); } catch (Exception) { }
        Log("stop");
    }

    private static void Update(IHardware h)
    {
        h.Update();
        foreach (var s in h.SubHardware) Update(s);
    }

    private static IEnumerable<IHardware> All(IEnumerable<IHardware> list) => list.SelectMany(h => new[] { h }.Concat(All(h.SubHardware)));

    private static void Discover(Computer c)
    {
        foreach (var h in All(c.Hardware))
        {
            string group = h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel ? "gpu" : h.HardwareType == HardwareType.SuperIO || h.HardwareType == HardwareType.EmbeddedController ? "board" : "";
            if (group == "") continue;
            h.Update();
            var speeds = h.Sensors.Where(s => s.SensorType == SensorType.Fan).ToList();
            foreach (var ctl in h.Sensors.Where(s => s.SensorType == SensorType.Control && s.Control != null))
            {
                var speed = speeds.FirstOrDefault(s => s.Index == ctl.Index);
                if (speed != null) speeds.Remove(speed);
                Slots.Add(new Slot { Control = ctl, Speed = speed, Group = group });
            }
            foreach (var s in speeds) SpeedOnly.Add((s, group));
        }
        Log($"found {Slots.Count} controllable, {SpeedOnly.Count} read-only");
    }

    private static double? Temp(Computer c, Func<HardwareType, bool> type, params string[] names)
    {
        var sensors = All(c.Hardware).Where(h => type(h.HardwareType)).SelectMany(h => h.Sensors).Where(s => s.SensorType == SensorType.Temperature && s.Value is > 0 and < 150).ToList();
        foreach (var n in names)
            if (sensors.FirstOrDefault(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) is { } s) return s.Value;
        return null;
    }

    private static double? CpuTemp(Computer c) =>
        Temp(c, t => t == HardwareType.Cpu, "CPU Package", "Core (Tctl/Tdie)", "Core Max", "Core Average")
        ?? Temp(c, t => t == HardwareType.SuperIO, "CPU Core", "CPU");

    private static double? GpuTemp(Computer c) =>
        Temp(c, t => t is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel, "GPU Core", "GPU Hot Spot");

    private static double Floor(Slot s) => Math.Max(FloorPercent, s.Control.Control.MinSoftwareValue);

    private static void Apply(Computer c, bool refresh)
    {
        double? cpu = CpuTemp(c), gpu = GpuTemp(c);
        bool anyDriven = Slots.Any(s => s.Driven);
        if (!_emergency && anyDriven && (cpu >= CpuHot || gpu >= GpuHot)) { _emergency = true; Log($"emergency cpu={cpu} gpu={gpu}"); }
        else if (_emergency && (cpu ?? 0) < CpuCool && (gpu ?? 0) < GpuCool) _emergency = false;

        var now = DateTime.UtcNow;
        foreach (var s in Slots)
        {
            var ctl = s.Control.Control;
            _config.Fans.TryGetValue(s.Control.Identifier.ToString(), out var set);
            double max = ctl.MaxSoftwareValue, floor = Floor(s);
            double? target = null;
            if (s.TestUntil > now) target = max;
            else if (set == null || set.Mode == "auto") target = null;
            else if (_emergency) target = max;
            else if (set.Mode == "fixed") target = Math.Clamp(set.Percent, floor, max);
            else if (set.Mode == "curve")
            {
                double? t = set.Source == "gpu" ? gpu : cpu;
                double want = t is double v ? Math.Clamp(FanSetting.Curve(set.Points, v), floor, max) : max;
                // speed up at once, slow down 2% a second, so the fan does not pump with every spike
                s.Smoothed = s.Smoothed < 0 || want >= s.Smoothed ? want : Math.Max(want, s.Smoothed - 2);
                target = Math.Round(s.Smoothed);
            }
            if (target is double f)
            {
                if (refresh || s.Applied != (float)f)
                {
                    ctl.SetSoftware((float)f);
                    s.Applied = (float)f;
                    s.Driven = true;
                }
            }
            else if (s.Driven) Release(s);
        }
    }

    private static void Release(Slot s)
    {
        try { s.Control.Control.SetDefault(); } catch (Exception ex) { Log("default: " + ex.Message); }
        s.Driven = false;
        s.Applied = null;
        s.Smoothed = -1;
    }

    private static void GiveBack()
    {
        lock (Gate) foreach (var s in Slots.Where(s => s.Driven)) Release(s);
    }

    private static FanStatus Build(Computer c, string? error)
    {
        var st = new FanStatus
        {
            Version = Fans.AppVersion,
            Time = DateTime.Now,
            Board = c.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Motherboard)?.Name ?? "",
            Chip = All(c.Hardware).FirstOrDefault(h => h.HardwareType == HardwareType.SuperIO)?.Name ?? "",
            CpuTemp = CpuTemp(c),
            GpuTemp = GpuTemp(c),
            Emergency = _emergency,
            Error = error,
            AsusStoppedByUs = _config.AsusStart != null,
        };
        var now = DateTime.UtcNow;
        foreach (var s in Slots)
        {
            var id = s.Control.Identifier.ToString();
            st.Fans.Add(new FanInfo
            {
                Id = id, Name = s.Speed?.Name ?? s.Control.Name, Group = s.Group, Index = s.Control.Index,
                Rpm = s.Speed?.Value, Percent = s.Control.Value, Controllable = true,
                Min = Floor(s), Max = s.Control.Control.MaxSoftwareValue,
                Setting = _config.Fans.TryGetValue(id, out var set) ? set.Copy() : new FanSetting(),
                Testing = s.TestUntil > now, Driven = s.Driven,
            });
        }
        foreach (var (speed, group) in SpeedOnly)
            st.Fans.Add(new FanInfo { Id = speed.Identifier.ToString(), Name = speed.Name, Group = group, Index = speed.Index, Rpm = speed.Value });
        return st;
    }

    // ---------------------------------------------------------------- pipe

    private static void Serve(string? userSid)
    {
        var sec = new PipeSecurity();
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        if (!string.IsNullOrEmpty(userSid))
            try { sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(userSid), PipeAccessRights.ReadWrite, AccessControlType.Allow)); }
            catch (Exception ex) { Log("sid: " + ex.Message); }
        while (!_quit)
        {
            try
            {
                using var pipe = NamedPipeServerStreamAcl.Create(Fans.PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.None, 4096, 65536, sec);
                pipe.WaitForConnection();
                var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
                var line = ReadLine(reader, 65536);
                FanReply reply;
                try { reply = Handle(line == null ? null : JsonSerializer.Deserialize<FanRequest>(line)); }
                catch (Exception ex) { reply = new FanReply { Ok = false, Message = ex.Message }; }
                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(reply) + "\n");
                pipe.Write(bytes);
                pipe.Flush();
                try { pipe.WaitForPipeDrain(); } catch (Exception) { }
            }
            catch (Exception ex) { Log("pipe: " + ex.Message); Thread.Sleep(500); }
        }
    }

    private static string? ReadLine(StreamReader r, int max)
    {
        var sb = new StringBuilder();
        int ch;
        while ((ch = r.Read()) >= 0)
        {
            if (ch == '\n') return sb.ToString();
            if (sb.Length >= max) return null;
            sb.Append((char)ch);
        }
        return sb.Length > 0 ? sb.ToString() : null;
    }

    private static FanReply Handle(FanRequest? req)
    {
        if (req == null) return new FanReply { Ok = false, Message = "bad request" };
        if (req.Cmd == "asus")
        {
            // stopping a service takes seconds: answer now, the page sees the result on its next look
            bool stop = req.Flag;
            Task.Run(() => { try { if (stop) StopAsus(); else StartAsus(); } catch (Exception ex) { Log("asus: " + ex.Message); } });
            return new FanReply { Ok = true };
        }
        lock (Gate)
        {
            switch (req.Cmd)
            {
                case "status":
                    return new FanReply { Ok = true, Status = _status };
                case "set":
                {
                    var slot = Slots.FirstOrDefault(s => s.Control.Identifier.ToString() == req.Id);
                    if (slot == null || req.Setting == null) return new FanReply { Ok = false, Message = "そのファンは調整できません" };
                    var clean = Clean(req.Setting);
                    if (clean.Mode == "auto") _config.Fans.Remove(req.Id!); else _config.Fans[req.Id!] = clean;
                    slot.Smoothed = -1;
                    SaveConfig();
                    return new FanReply { Ok = true };
                }
                case "test":
                {
                    var slot = Slots.FirstOrDefault(s => s.Control.Identifier.ToString() == req.Id);
                    if (slot == null) return new FanReply { Ok = false, Message = "そのファンは調整できません" };
                    slot.TestUntil = DateTime.UtcNow.AddSeconds(6);
                    return new FanReply { Ok = true };
                }
                case "quit":
                    if (req.Flag && _config.AsusStart != null) StartAsus();
                    _quit = true;
                    return new FanReply { Ok = true };
                default:
                    return new FanReply { Ok = false, Message = "unknown command" };
            }
        }
    }

    /// <summary>Keeps only sane values: known modes, percents within 0–100, four points of 0–110°C.</summary>
    private static FanSetting Clean(FanSetting s)
    {
        var mode = s.Mode is "fixed" or "curve" ? s.Mode : "auto";
        var pts = (s.Points ?? new()).Where(p => p != null && p.Length >= 2 && double.IsFinite(p[0]) && double.IsFinite(p[1]))
            .Select(p => new[] { Math.Clamp(Math.Round(p[0]), 0, 110), Math.Clamp(Math.Round(p[1]), 0, 100) }).OrderBy(p => p[0]).Take(8).ToList();
        if (pts.Count < 2) pts = FanSetting.DefaultPoints();
        return new FanSetting { Mode = mode, Percent = double.IsFinite(s.Percent) ? Math.Clamp(Math.Round(s.Percent), 0, 100) : 50, Source = s.Source == "gpu" ? "gpu" : "cpu", Points = pts };
    }

    private static void SaveConfig()
    {
        try { SafeFile.Write(ConfigPath, JsonSerializer.Serialize(_config, new JsonSerializerOptions { WriteIndented = true }), backup: true); }
        catch (Exception ex) { Log("save: " + ex.Message); }
    }

    // ---------------------------------------------------------------- the ASUS fan service

    private static int? AsusStartValue()
    {
        try { using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + Fans.AsusService); return k?.GetValue("Start") as int?; }
        catch (Exception) { return null; }
    }

    private static string Sc(string args)
    {
        try
        {
            var psi = new ProcessStartInfo("sc.exe", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(15000);
            return o;
        }
        catch (Exception ex) { return ex.Message; }
    }

    private static FanReply StopAsus()
    {
        var start = AsusStartValue();
        if (start == null) return new FanReply { Ok = false, Message = "ASUS のファン制御サービスが見つかりません" };
        lock (Gate) if (_config.AsusStart == null) { _config.AsusStart = start; SaveConfig(); }
        Sc($"config {Fans.AsusService} start= disabled");
        Sc($"stop {Fans.AsusService}");
        for (int i = 0; i < 20 && Fans.AsusRunning; i++) Thread.Sleep(500);
        if (Fans.AsusRunning)
            foreach (var p in Process.GetProcessesByName(Fans.AsusService)) { try { p.Kill(); } catch (Exception) { } p.Dispose(); }
        Log("asus stopped");
        return new FanReply { Ok = !Fans.AsusRunning, Message = Fans.AsusRunning ? "ASUS のファン制御を止められませんでした" : null };
    }

    private static FanReply StartAsus()
    {
        int start = _config.AsusStart ?? 2;
        Sc($"config {Fans.AsusService} start= {(start switch { 3 => "demand", 4 => "disabled", _ => "auto" })}");
        if (start != 4) Sc($"start {Fans.AsusService}");
        lock (Gate) { _config.AsusStart = null; SaveConfig(); }
        Log("asus restored");
        return new FanReply { Ok = true };
    }

    private static void Log(string text)
    {
        try
        {
            var fi = new FileInfo(LogPath);
            if (fi.Exists && fi.Length > 256 * 1024) File.Move(LogPath, LogPath + ".old", true);
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}\n");
        }
        catch (Exception) { }
    }
}
