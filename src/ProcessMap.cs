using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Sluice;

/// <summary>Works out which program owns each connection, from the tables Windows keeps.</summary>
internal sealed unsafe class ProcessMap
{
    private const int Ipv4 = 2;
    private const int Ipv6 = 23;
    private const int TcpTableOwnerPidAll = 5;
    private const int UdpTableOwnerPid = 1;

    private readonly Dictionary<FlowKey, int> connections = new();
    private readonly Dictionary<(byte Protocol, bool Ipv6, ushort Port), int> ports = new();
    private IntPtr table;
    private int tableSize;

    /// <summary>The connections open right now, by owning process.</summary>
    public IEnumerable<KeyValuePair<FlowKey, int>> Connections => connections;

    public long RefreshedAt { get; private set; }

    public void Refresh()
    {
        connections.Clear();
        ports.Clear();
        ReadTcp(Ipv4);
        ReadTcp(Ipv6);
        ReadUdp(Ipv4);
        ReadUdp(Ipv6);
        RefreshedAt = Stopwatch.GetTimestamp();
    }

    public bool TryFind(FlowKey flow, out int processId)
    {
        if (connections.TryGetValue(flow, out processId))
        {
            return true;
        }
        if (ports.TryGetValue((flow.Protocol, flow.Ipv6, flow.LocalPort), out processId))
        {
            return true;
        }
        // A dual-mode socket is listed under IPv6 but can carry IPv4 traffic.
        return !flow.Ipv6 && ports.TryGetValue((flow.Protocol, true, flow.LocalPort), out processId);
    }

    private static ushort PortOf(uint raw) => (ushort)(((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF));

    private bool Load(bool tcp, int family)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            int size = tableSize;
            uint result = tcp
                ? Native.GetExtendedTcpTable(table, ref size, false, family, TcpTableOwnerPidAll, 0)
                : Native.GetExtendedUdpTable(table, ref size, false, family, UdpTableOwnerPid, 0);
            if (result == 0 && table != IntPtr.Zero)
            {
                return true;
            }
            if (result != 122 && result != 0)
            {
                return false;
            }
            if (table != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(table);
            }
            tableSize = size + 16 * 1024;
            table = Marshal.AllocHGlobal(tableSize);
        }
        return false;
    }

    private void ReadTcp(int family)
    {
        if (!Load(true, family))
        {
            return;
        }
        byte* start = (byte*)table;
        int count = *(int*)start;
        byte* row = start + 4;
        for (int index = 0; index < count; index++)
        {
            FlowKey flow;
            uint state;
            int owner;
            if (family == Ipv4)
            {
                // state, local address, local port, remote address, remote port, process
                state = *(uint*)row;
                flow = new FlowKey(6, false, PortOf(*(uint*)(row + 8)), PortOf(*(uint*)(row + 16)), 0, *(uint*)(row + 12));
                owner = *(int*)(row + 20);
                row += 24;
            }
            else
            {
                // local address, scope, port, remote address, scope, port, state, process
                flow = new FlowKey(6, true, PortOf(*(uint*)(row + 20)), PortOf(*(uint*)(row + 44)), *(ulong*)(row + 24), *(ulong*)(row + 32));
                state = *(uint*)(row + 48);
                owner = *(int*)(row + 52);
                row += 56;
            }
            if (owner == 0)
            {
                continue;
            }
            if (state == 2) // listening
            {
                ports[(6, flow.Ipv6, flow.LocalPort)] = owner;
            }
            else
            {
                connections[flow] = owner;
            }
        }
    }

    private void ReadUdp(int family)
    {
        if (!Load(false, family))
        {
            return;
        }
        byte* start = (byte*)table;
        int count = *(int*)start;
        byte* row = start + 4;
        for (int index = 0; index < count; index++)
        {
            ushort port;
            int owner;
            if (family == Ipv4)
            {
                port = PortOf(*(uint*)(row + 4));
                owner = *(int*)(row + 8);
                row += 12;
            }
            else
            {
                port = PortOf(*(uint*)(row + 20));
                owner = *(int*)(row + 24);
                row += 28;
            }
            if (owner != 0)
            {
                ports[(17, family == Ipv6, port)] = owner;
            }
        }
    }

    // Many apps do their networking in Windows' shared web component. That traffic belongs to the app
    // that started it, or blocking and limiting the app would miss it.
    private static bool IsWebComponent(string path) => path.EndsWith("\\msedgewebview2.exe", StringComparison.OrdinalIgnoreCase);

    private static int ParentOf(int processId)
    {
        using SafeProcessHandle process = Native.OpenProcess(0x1000, false, processId);
        if (process.IsInvalid)
        {
            return 0;
        }
        var information = new Native.ProcessBasicInformation();
        int result = Native.NtQueryInformationProcess(process, 0, ref information, Marshal.SizeOf<Native.ProcessBasicInformation>(), out _);
        return result == 0 ? (int)information.ParentProcessId : 0;
    }

    /// <summary>The program a process's traffic should be counted against.</summary>
    public static string OwnerPathOf(int processId)
    {
        string path = PathOf(processId);
        if (!IsWebComponent(path))
        {
            return path;
        }
        int current = processId;
        for (int step = 0; step < 4; step++)
        {
            current = ParentOf(current);
            if (current == 0)
            {
                break;
            }
            string parent = PathOf(current);
            if (parent.Length == 0)
            {
                break;
            }
            if (!IsWebComponent(parent))
            {
                return parent;
            }
        }
        return path;
    }

    /// <summary>The full path of a process's program file, or just its name when Windows will not say.</summary>
    public static string PathOf(int processId)
    {
        if (processId == 4)
        {
            return "System";
        }
        using (SafeProcessHandle process = Native.OpenProcess(0x1000, false, processId))
        {
            if (!process.IsInvalid)
            {
                char[] name = new char[1024];
                int size = name.Length;
                if (Native.QueryFullProcessImageNameW(process, 0, name, ref size))
                {
                    return new string(name, 0, size);
                }
            }
        }
        try
        {
            using Process found = Process.GetProcessById(processId);
            return found.ProcessName + ".exe";
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            return "";
        }
    }
}
