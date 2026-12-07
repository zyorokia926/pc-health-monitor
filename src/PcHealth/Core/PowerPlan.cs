using System.Diagnostics;
using System.Text.RegularExpressions;

namespace PcHealth.Core;

/// <summary>Windows power plans through powercfg (switching needs no admin).</summary>
public static class PowerPlan
{
    public sealed record Plan(string Guid, string Name, bool Active);

    public static List<Plan> List()
    {
        var list = new List<Plan>();
        string text = Run("/list");
        foreach (Match m in Regex.Matches(text, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s+\((.+?)\)\s*(\*)?"))
            list.Add(new Plan(m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value.Trim(), m.Groups[3].Success));
        return list;
    }

    public static bool SetActive(string guid)
    {
        Run("/setactive " + guid);
        return List().Any(p => p.Guid == guid && p.Active);
    }

    private static string Run(string args)
    {
        try
        {
            var psi = new ProcessStartInfo("powercfg.exe", args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                StandardOutputEncoding = System.Text.Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage),
            };
            using var p = Process.Start(psi)!;
            string s = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            return s;
        }
        catch (Exception) { return ""; }
    }

    /// <summary>A short note on what the plan does, by its well-known GUID.</summary>
    public static string Note(string guid) => guid switch
    {
        "381b4222-f694-41f0-9685-ff5bb260df2e" => "ふだん使い向け。使わないときは自動で省電力になります",
        "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c" => "いつも全力。反応は速いですが、何もしていなくても電気を多く使います",
        "a1841308-3541-4fab-bc81-f71556f20b4a" => "性能を抑えて電気を節約します",
        "e9a42b02-d5df-448d-aa00-03f14749eb61" => "最高の性能 (電気をいちばん使います)",
        _ => "",
    };
}
