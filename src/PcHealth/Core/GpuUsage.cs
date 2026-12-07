namespace PcHealth.Core;

/// <summary>
/// GPU use worked out the way Task Manager does it, from the "GPU Engine" counters: for each engine
/// of an adapter, add up what every process uses on it; the adapter's use is its busiest engine.
/// NVIDIA's own figure (NVML) measures something else and can be tens of percent away from
/// Task Manager, so it is not used for the percentage.
/// </summary>
internal static class GpuUsage
{
    public sealed class Result
    {
        /// <summary>Busiest engine of the main adapter, 0–100.</summary>
        public double Util;
        /// <summary>Per engine type of the main adapter: its busiest engine of that type.</summary>
        public Dictionary<string, double> Engines = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Per process: its busiest engine on any adapter (Task Manager's GPU column).</summary>
        public Dictionary<int, double> PerPid = new();
    }

    /// <summary>
    /// The adapter Task Manager calls "GPU 0" on a PC with one real card: the one with the most
    /// dedicated memory in use (virtual display adapters have none). Instance names look like
    /// "luid_0x00000000_0x00013197_phys_0".
    /// </summary>
    public static string? MainAdapter(Dictionary<string, double> adapterMemory)
    {
        if (adapterMemory.Count == 0) return null;
        var best = adapterMemory.OrderByDescending(kv => kv.Value).First().Key;
        return Luid(best);
    }

    /// <param name="engines">"\GPU Engine(*)\Utilization Percentage", instance → value.</param>
    /// <param name="mainLuid">From <see cref="MainAdapter"/>; null = every adapter counts.</param>
    public static Result Compute(Dictionary<string, double> engines, string? mainLuid)
    {
        var r = new Result();
        // instance: pid_1234_luid_0x00000000_0x00013197_phys_0_eng_0_engtype_3D
        var perEngine = new Dictionary<string, (string Type, double Sum)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (inst, raw) in engines)
        {
            double v = Math.Clamp(raw, 0, 100);
            string luid = Luid(inst) ?? "";
            int e = inst.IndexOf("_eng_", StringComparison.Ordinal);
            int t = inst.IndexOf("_engtype_", StringComparison.Ordinal);
            if (e < 0 || t < e) continue;
            string type = inst[(t + "_engtype_".Length)..];
            int pid = Pid(inst);
            if (pid > 0) r.PerPid[pid] = Math.Max(r.PerPid.GetValueOrDefault(pid), v);
            if (mainLuid != null && !luid.Equals(mainLuid, StringComparison.OrdinalIgnoreCase)) continue;
            int l = inst.IndexOf("luid_", StringComparison.Ordinal);
            string key = l >= 0 ? inst[l..t] : inst[..t];    // luid + phys + engine number
            double before = perEngine.TryGetValue(key, out var cur) ? cur.Sum : 0;
            perEngine[key] = (type, before + v);
        }
        foreach (var (type, sum) in perEngine.Values)
        {
            double v = Math.Clamp(sum, 0, 100);
            r.Util = Math.Max(r.Util, v);
            string nice = Nice(type);
            r.Engines[nice] = Math.Max(r.Engines.GetValueOrDefault(nice), v);
        }
        return r;
    }

    private static string? Luid(string inst)
    {
        int l = inst.IndexOf("luid_", StringComparison.Ordinal);
        if (l < 0) return null;
        int p = inst.IndexOf("_phys", l, StringComparison.Ordinal);
        return p < 0 ? inst[(l + 5)..] : inst[(l + 5)..p];
    }

    private static int Pid(string inst)
    {
        if (!inst.StartsWith("pid_", StringComparison.Ordinal)) return -1;
        int j = 4;
        while (j < inst.Length && char.IsDigit(inst[j])) j++;
        return int.TryParse(inst.AsSpan(4, j - 4), out var v) ? v : -1;
    }

    public static string Nice(string t)
    {
        if (t.StartsWith("Compute", StringComparison.OrdinalIgnoreCase)) return "Compute";
        return t switch
        {
            "VideoDecode" => "Video Decode",
            "VideoEncode" => "Video Encode",
            "VideoProcessing" => "Video Processing",
            _ => t,
        };
    }
}
