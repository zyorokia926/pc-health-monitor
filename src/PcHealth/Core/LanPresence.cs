using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace PcHealth.Core;

public sealed record PresenceEvent(DateTime Time, string Mac, string Name, string Ip, bool Arrived);

/// <summary>
/// Notes when devices join and leave the home network: every minute it asks each known device
/// for its hardware address (ARP, which phones answer even when they ignore ping). A device counts
/// as gone after 5 missed minutes, so a sleeping phone does not flicker.
/// </summary>
public sealed class LanPresence
{
    private static string File => Path.Combine(App.DataDir, "lan-history.json");
    private readonly LanScanner _lan;
    private readonly Dictionary<string, (bool Online, int Misses, DateTime LastSeen)> _state = new();
    private bool _first = true;
    public List<PresenceEvent> Events { get; } = Load();
    public event Action<PresenceEvent>? Changed;

    public LanPresence(LanScanner lan) => _lan = lan;

    public async Task Check(CancellationToken ct)
    {
        var devices = _lan.Devices.Where(d => !d.IsSelf && d.LastSeen > DateTime.Now.AddDays(-14) && IPAddress.TryParse(d.Ip, out _)).ToList();
        if (devices.Count == 0 || devices.Count > 254) return;
        var results = await Task.WhenAll(devices.Select(d => Task.Run(() => (Dev: d, Mac: Arp(d.Ip)), ct)));
        var now = DateTime.Now;
        foreach (var (d, mac) in results)
        {
            bool here = mac != null && mac.Equals(d.Mac, StringComparison.OrdinalIgnoreCase);
            if (!_state.TryGetValue(d.Mac, out var st)) st = (d.Online, 0, d.LastSeen);
            if (here)
            {
                d.Online = true;
                d.LastSeen = now;
                if (!st.Online && !_first) Add(new PresenceEvent(now, d.Mac, d.DisplayName, d.Ip, true));
                st = (true, 0, now);
            }
            else
            {
                st.Misses++;
                if (st.Online && st.Misses >= 5)
                {
                    d.Online = false;
                    if (!_first) Add(new PresenceEvent(st.LastSeen, d.Mac, d.DisplayName, d.Ip, false));
                    st.Online = false;
                }
            }
            _state[d.Mac] = st;
        }
        _first = false;
    }

    private void Add(PresenceEvent e)
    {
        Events.Insert(0, e);
        if (Events.Count > 3000) Events.RemoveRange(3000, Events.Count - 3000);
        try { System.IO.File.WriteAllText(File, JsonSerializer.Serialize(Events)); } catch (Exception) { }
        Changed?.Invoke(e);
    }

    private static List<PresenceEvent> Load()
    {
        try { if (System.IO.File.Exists(File)) return JsonSerializer.Deserialize<List<PresenceEvent>>(System.IO.File.ReadAllText(File)) ?? new(); }
        catch (Exception) { }
        return new();
    }

    /// <summary>The hardware address that answers for this IPv4 address, or null.</summary>
    private static string? Arp(string ip)
    {
        try
        {
            var addr = IPAddress.Parse(ip);
            if (addr.AddressFamily != AddressFamily.InterNetwork) return null;
            uint dest = BitConverter.ToUInt32(addr.GetAddressBytes(), 0);
            var mac = new byte[6];
            int len = mac.Length;
            if (SendARP(dest, 0, mac, ref len) != 0 || len < 6) return null;
            return string.Join(":", mac.Take(6).Select(b => b.ToString("X2")));
        }
        catch (Exception) { return null; }
    }

    [DllImport("iphlpapi.dll")] private static extern int SendARP(uint dest, uint src, byte[] mac, ref int len);

    /// <summary>Wake-on-LAN: sends the "magic packet" (6 × FF then the MAC 16 times) as a broadcast.</summary>
    public static int Wake(string macText, string? ip)
    {
        var mac = macText.Split(':', '-').Select(h => Convert.ToByte(h, 16)).ToArray();
        if (mac.Length != 6) throw new ArgumentException("MAC アドレスの形が正しくありません");
        var packet = new byte[102];
        for (int i = 0; i < 6; i++) packet[i] = 0xFF;
        for (int i = 1; i <= 16; i++) Array.Copy(mac, 0, packet, i * 6, 6);
        using var udp = new UdpClient { EnableBroadcast = true };
        var targets = new List<IPAddress> { IPAddress.Broadcast };
        if (LanScanner.PrimaryNetwork() is { } net && net.Ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var a = net.Ip.GetAddressBytes();
            uint mask = net.Prefix == 0 ? 0 : uint.MaxValue << (32 - net.Prefix);
            var m = new[] { (byte)(mask >> 24), (byte)(mask >> 16), (byte)(mask >> 8), (byte)mask };
            targets.Add(new IPAddress(a.Select((x, i) => (byte)(x | ~m[i])).ToArray()));
        }
        int sent = 0;
        foreach (var t in targets.Distinct())
            foreach (var port in new[] { 9, 7 })
            {
                udp.Send(packet, packet.Length, new IPEndPoint(t, port));
                sent++;
            }
        return sent;
    }
}
