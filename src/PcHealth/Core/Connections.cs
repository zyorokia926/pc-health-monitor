using System.Collections.Concurrent;
using System.Net;
using System.Runtime.InteropServices;

namespace PcHealth.Core;

public sealed class Conn
{
    public string Proto = "TCP";
    public IPAddress Local = IPAddress.Any, Remote = IPAddress.Any;
    public int LocalPort, RemotePort, Pid;
    public string State = "";
    public bool IsListen => State == "待ち受け";
    public string Key => $"{Proto}|{Local}|{LocalPort}|{Remote}|{RemotePort}|{Pid}";
}

/// <summary>TCP/UDP connection tables with the owning process, and cached reverse-DNS names.</summary>
public static class Connections
{
    private static readonly string[] TcpStates =
    {
        "?", "閉じた", "待ち受け", "接続要求済み", "接続要求受信", "接続中", "終了待ち 1", "終了待ち 2", "クローズ待ち", "クローズ中", "最終 ACK 待ち", "時間待ち", "削除",
    };

    public static List<Conn> Read()
    {
        var list = new List<Conn>();
        ReadTcp(Native.AF_INET, list);
        ReadTcp(Native.AF_INET6, list);
        ReadUdp(Native.AF_INET, list);
        ReadUdp(Native.AF_INET6, list);
        return list;
    }

    private static IntPtr Table(bool tcp, int af, out int rows)
    {
        rows = 0;
        int size = 0;
        uint r = tcp ? Native.GetExtendedTcpTable(IntPtr.Zero, ref size, true, af, Native.TCP_TABLE_OWNER_PID_ALL, 0)
                     : Native.GetExtendedUdpTable(IntPtr.Zero, ref size, true, af, Native.UDP_TABLE_OWNER_PID, 0);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            size += 4096;
            IntPtr buf = Marshal.AllocHGlobal(size);
            r = tcp ? Native.GetExtendedTcpTable(buf, ref size, true, af, Native.TCP_TABLE_OWNER_PID_ALL, 0)
                    : Native.GetExtendedUdpTable(buf, ref size, true, af, Native.UDP_TABLE_OWNER_PID, 0);
            if (r == 0)
            {
                rows = Marshal.ReadInt32(buf);
                return buf;
            }
            Marshal.FreeHGlobal(buf);
            if (r != 122) break; // ERROR_INSUFFICIENT_BUFFER
        }
        return IntPtr.Zero;
    }

    private static int Port(int raw) => ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF);

    private static void ReadTcp(int af, List<Conn> list)
    {
        IntPtr buf = Table(true, af, out int rows);
        if (buf == IntPtr.Zero) return;
        try
        {
            if (af == Native.AF_INET)
            {
                // MIB_TCPROW_OWNER_PID: state, localAddr, localPort, remoteAddr, remotePort, pid  (24 bytes)
                for (int i = 0; i < rows; i++)
                {
                    IntPtr r = buf + 4 + i * 24;
                    int state = Marshal.ReadInt32(r, 0);
                    list.Add(new Conn
                    {
                        Proto = "TCP",
                        State = state >= 0 && state < TcpStates.Length ? TcpStates[state] : "?",
                        Local = new IPAddress((uint)Marshal.ReadInt32(r, 4)),
                        LocalPort = Port(Marshal.ReadInt32(r, 8)),
                        Remote = new IPAddress((uint)Marshal.ReadInt32(r, 12)),
                        RemotePort = Port(Marshal.ReadInt32(r, 16)),
                        Pid = Marshal.ReadInt32(r, 20),
                    });
                }
            }
            else
            {
                // MIB_TCP6ROW_OWNER_PID: local[16], scope, port, remote[16], scope, port, state, pid  (56 bytes)
                for (int i = 0; i < rows; i++)
                {
                    IntPtr r = buf + 4 + i * 56;
                    int state = Marshal.ReadInt32(r, 48);
                    list.Add(new Conn
                    {
                        Proto = "TCP",
                        State = state >= 0 && state < TcpStates.Length ? TcpStates[state] : "?",
                        Local = Ip6(r, 0),
                        LocalPort = Port(Marshal.ReadInt32(r, 20)),
                        Remote = Ip6(r, 24),
                        RemotePort = Port(Marshal.ReadInt32(r, 44)),
                        Pid = Marshal.ReadInt32(r, 52),
                    });
                }
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static void ReadUdp(int af, List<Conn> list)
    {
        IntPtr buf = Table(false, af, out int rows);
        if (buf == IntPtr.Zero) return;
        try
        {
            int size = af == Native.AF_INET ? 12 : 28;
            for (int i = 0; i < rows; i++)
            {
                IntPtr r = buf + 4 + i * size;
                list.Add(af == Native.AF_INET
                    ? new Conn { Proto = "UDP", State = "待ち受け", Local = new IPAddress((uint)Marshal.ReadInt32(r, 0)), LocalPort = Port(Marshal.ReadInt32(r, 4)), Pid = Marshal.ReadInt32(r, 8) }
                    : new Conn { Proto = "UDP", State = "待ち受け", Local = Ip6(r, 0), LocalPort = Port(Marshal.ReadInt32(r, 20)), Pid = Marshal.ReadInt32(r, 24) });
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static IPAddress Ip6(IntPtr p, int offset)
    {
        var b = new byte[16];
        Marshal.Copy(p + offset, b, 0, 16);
        var ip = new IPAddress(b);
        return ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
    }

    // ---------------------------------------------------------------- names

    private static readonly ConcurrentDictionary<string, string?> Names = new();
    private static readonly SemaphoreSlim Lookups = new(6);

    /// <summary>The cached host name; null while the lookup runs, "" when the address has no name.</summary>
    public static string? NameOf(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return "このPC";
        if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return null;
        string key = ip.ToString();
        if (Names.TryGetValue(key, out var name)) return name;
        Names[key] = null;
        _ = Task.Run(async () =>
        {
            await Lookups.WaitAsync();
            try
            {
                var lookup = Dns.GetHostEntryAsync(ip).Observed();
                if (await Task.WhenAny(lookup, Task.Delay(4000)) == lookup && lookup.IsCompletedSuccessfully)
                {
                    var host = lookup.Result.HostName;
                    Names[key] = !string.IsNullOrEmpty(host) && host != key ? host : "";
                }
                else Names[key] = "";
            }
            catch (Exception) { Names[key] = ""; }
            finally { Lookups.Release(); }
        });
        return null;
    }

    public static bool IsPrivate(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] >= 16 && b[1] <= 31 || b[0] == 169 && b[1] == 254 || b[0] == 100 && b[1] >= 64 && b[1] <= 127;
    }

    public static string Service(int port, string proto = "TCP") => port switch
    {
        20 or 21 => "FTP",
        22 => "SSH",
        23 => "Telnet",
        25 or 465 or 587 => "メール送信 (SMTP)",
        53 => "DNS",
        67 or 68 => "DHCP",
        80 => "Web (HTTP)",
        110 or 995 => "メール受信 (POP3)",
        123 => "時刻同期 (NTP)",
        135 => "Windows RPC",
        137 or 138 or 139 => "NetBIOS (ファイル共有)",
        143 or 993 => "メール受信 (IMAP)",
        443 => proto == "UDP" ? "Web (QUIC)" : "Web (HTTPS)",
        445 => "ファイル共有 (SMB)",
        554 => "映像配信 (RTSP)",
        631 => "プリンター (IPP)",
        1900 => "機器の発見 (SSDP)",
        3389 => "リモート デスクトップ",
        3478 or 3479 => "通話・ゲーム (STUN)",
        5040 => "Windows 接続デバイス",
        5050 => "Windows 接続デバイス",
        5222 or 5223 => "プッシュ通知",
        5228 => "Google のプッシュ通知",
        5353 => "機器の名前解決 (mDNS)",
        5355 => "名前解決 (LLMNR)",
        7680 => "Windows Update の配信最適化",
        8008 or 8009 => "Chromecast",
        8080 or 8443 => "Web (代替ポート)",
        9100 => "プリンター",
        27015 or 27036 => "Steam",
        _ => "",
    };
}
