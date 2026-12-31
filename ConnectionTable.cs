using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace NetQosManager;

/// <summary>One row of the TCP or UDP table. Kept as raw numbers; addresses are only built when asked for.</summary>
internal readonly record struct TableEntry(ConnKey Conn, uint LocalScope, uint RemoteScope, string State)
{
    public int Pid => Conn.Pid;
    public bool IsTcp => Conn.Proto == 6;
    public string Proto => IsTcp ? "TCP" : "UDP";
    public IPAddress LocalIp => ConnKey.ToIp(Conn.V6, Conn.L0, Conn.L1, LocalScope);
    public int LocalPort => NetworkMonitor.Swap(Conn.LPortRaw);
    public IPAddress? RemoteIp => IsTcp ? ConnKey.ToIp(Conn.V6, Conn.R0, Conn.R1, RemoteScope) : null;
    public int RemotePort => NetworkMonitor.Swap(Conn.RPortRaw);
}

/// <summary>
/// Reads the TCP/UDP connection tables with owning process IDs (GetExtendedTcpTable / GetExtendedUdpTable).
/// Works without administrator rights, but has no byte counts.
/// </summary>
internal static unsafe class ConnectionTable
{
    private const int AF_INET = 2, AF_INET6 = 23;
    private const int TCP_TABLE_OWNER_PID_ALL = 5;
    private const int UDP_TABLE_OWNER_PID = 1;
    private const uint ERROR_INSUFFICIENT_BUFFER = 122;

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);

    private static readonly string[] TcpStates =
    {
        "", "Closed", "Listening", "SYN sent", "SYN received", "Established", "FIN wait 1", "FIN wait 2",
        "Close wait", "Closing", "Last ACK", "Time wait", "Delete TCB",
    };

    private static byte[] _buffer = new byte[32 * 1024]; // grows as needed; only used on the UI thread

    public static List<TableEntry> Read()
    {
        var list = new List<TableEntry>();
        Fill(true, AF_INET, list);
        Fill(true, AF_INET6, list);
        Fill(false, AF_INET, list);
        Fill(false, AF_INET6, list);
        return list;
    }

    /// <summary>Replaces the contents of a list with the TCP entries only.</summary>
    public static void ReadTcp(List<TableEntry> list)
    {
        list.Clear();
        Fill(true, AF_INET, list);
        Fill(true, AF_INET6, list);
    }

    private static string State(uint s) => s < TcpStates.Length ? TcpStates[s] : s.ToString();

    private static void Fill(bool tcp, int af, List<TableEntry> list)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            int size = _buffer.Length;
            fixed (byte* buf = _buffer)
            {
                uint err = tcp
                    ? GetExtendedTcpTable((IntPtr)buf, ref size, false, af, TCP_TABLE_OWNER_PID_ALL, 0)
                    : GetExtendedUdpTable((IntPtr)buf, ref size, false, af, UDP_TABLE_OWNER_PID, 0);
                if (err == 0) Parse(tcp, af, buf, list);
                if (err != ERROR_INSUFFICIENT_BUFFER) return;
            }
            _buffer = new byte[size + 4096]; // the table can grow between calls
        }
    }

    private static void Parse(bool tcp, int af, byte* buf, List<TableEntry> list)
    {
        uint count = *(uint*)buf;
        byte* row = buf + 4;
        for (uint i = 0; i < count; i++)
        {
            if (tcp && af == AF_INET)
            {
                // MIB_TCPROW_OWNER_PID: state, localAddr, localPort, remoteAddr, remotePort, pid
                uint* r = (uint*)row;
                list.Add(new TableEntry(new ConnKey((int)r[5], 6, false, r[1], 0, (ushort)r[2], r[3], 0, (ushort)r[4]), 0, 0, State(r[0])));
                row += 24;
            }
            else if (tcp)
            {
                // MIB_TCP6ROW_OWNER_PID: localAddr[16], localScope, localPort, remoteAddr[16], remoteScope, remotePort, state, pid
                ulong* local = (ulong*)row, remote = (ulong*)(row + 24);
                uint localScope = *(uint*)(row + 16), localPort = *(uint*)(row + 20);
                uint remoteScope = *(uint*)(row + 40), remotePort = *(uint*)(row + 44);
                uint state = *(uint*)(row + 48), pid = *(uint*)(row + 52);
                list.Add(new TableEntry(new ConnKey((int)pid, 6, true, local[0], local[1], (ushort)localPort,
                    remote[0], remote[1], (ushort)remotePort), localScope, remoteScope, State(state)));
                row += 56;
            }
            else if (af == AF_INET)
            {
                // MIB_UDPROW_OWNER_PID: localAddr, localPort, pid
                uint* r = (uint*)row;
                list.Add(new TableEntry(new ConnKey((int)r[2], 17, false, r[0], 0, (ushort)r[1], 0, 0, 0), 0, 0, ""));
                row += 12;
            }
            else
            {
                // MIB_UDP6ROW_OWNER_PID: localAddr[16], localScope, localPort, pid
                ulong* local = (ulong*)row;
                uint scope = *(uint*)(row + 16), port = *(uint*)(row + 20), pid = *(uint*)(row + 24);
                list.Add(new TableEntry(new ConnKey((int)pid, 17, true, local[0], local[1], (ushort)port, 0, 0, 0), scope, 0, ""));
                row += 28;
            }
        }
    }
}

/// <summary>Total upload/download speed of all active physical adapters (no admin needed).</summary>
internal sealed class AdapterCounter
{
    private List<NetworkInterface> _adapters = new();
    private long _refreshedAt;
    private int _version = -1; // stale until the first refresh

    private Dictionary<string, (long Sent, long Recv)> _last = new();
    private long _tick;

    public (double Up, double Down) Sample()
    {
        if (NetworkWatch.IsStale(_version, _refreshedAt)) Refresh();

        long sent = 0, recv = 0;
        var current = new Dictionary<string, (long, long)>(_adapters.Count);
        foreach (var ni in _adapters)
        {
            try
            {
                var s = ni.GetIPStatistics();
                current[ni.Id] = (s.BytesSent, s.BytesReceived);
                if (!_last.TryGetValue(ni.Id, out var p)) continue; // new adapter: its history isn't current traffic
                sent += Math.Max(0, s.BytesSent - p.Sent);
                recv += Math.Max(0, s.BytesReceived - p.Recv);
            }
            catch (NetworkInformationException)
            {
            }
        }

        long now = Environment.TickCount64;
        double secs = (now - _tick) / 1000.0;
        _last = current;
        _tick = now;
        return secs > 0 ? (sent / secs, recv / secs) : (0, 0);
    }

    private void Refresh()
    {
        _version = NetworkWatch.Version;
        _refreshedAt = Environment.TickCount64;
        _adapters = NetworkInterface.GetAllNetworkInterfaces()
            .Where(ni => ni.OperationalStatus == OperationalStatus.Up &&
                         ni.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .ToList();
    }
}
