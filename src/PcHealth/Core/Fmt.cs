namespace PcHealth.Core;

public static class Fmt
{
    public static string Bytes(double b, int digits = 1)
    {
        string[] u = { "B", "KB", "MB", "GB", "TB" };
        int i = 0;
        while (b >= 1024 && i < u.Length - 1) { b /= 1024; i++; }
        return i == 0 ? $"{b:0} {u[i]}" : b >= 100 ? $"{b:0} {u[i]}" : $"{b.ToString("F" + digits)} {u[i]}";
    }

    public static string Bytes(ulong b, int digits = 1) => Bytes((double)b, digits);

    public static string Rate(double bytesPerSec)
    {
        if (bytesPerSec < 1) return "0 B/s";
        return Bytes(bytesPerSec) + "/s";
    }

    /// <summary>Network speed in bits, as adapters advertise it.</summary>
    public static string Bits(double bytesPerSec)
    {
        double bits = bytesPerSec * 8;
        if (bits < 1000) return $"{bits:0} bps";
        if (bits < 1e6) return $"{bits / 1e3:0.#} Kbps";
        if (bits < 1e9) return $"{bits / 1e6:0.#} Mbps";
        return $"{bits / 1e9:0.##} Gbps";
    }

    public static string Pct(double? v) => v is double d ? $"{d:0}%" : "—";
    public static string Temp(double? v) => v is double d ? $"{d:0}°C" : "—";
    public static string Mhz(double v) => v >= 1000 ? $"{v / 1000:0.00} GHz" : $"{v:0} MHz";

    public static string Span(TimeSpan t)
    {
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays}日 {t.Hours}時間";
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours}時間 {t.Minutes}分";
        if (t.TotalMinutes >= 1) return $"{(int)t.TotalMinutes}分";
        return $"{(int)t.TotalSeconds}秒";
    }

    public static string Clock(TimeSpan t) => $"{(int)t.TotalDays}:{t.Hours:00}:{t.Minutes:00}:{t.Seconds:00}";

    public static string Ago(DateTime when)
    {
        var d = DateTime.Now - when;
        if (d.TotalSeconds < 60) return "たった今";
        if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes}分前";
        if (d.TotalHours < 24) return $"{(int)d.TotalHours}時間前";
        return $"{(int)d.TotalDays}日前";
    }
}
