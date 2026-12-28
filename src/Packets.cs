namespace Sluice;

/// <summary>One side of a conversation, seen from this PC.</summary>
internal readonly record struct FlowKey(byte Protocol, bool Ipv6, ushort LocalPort, ushort RemotePort, ulong RemoteHigh, ulong RemoteLow);

internal struct PacketInfo
{
    public byte Protocol;
    public bool Ipv6;
    public ushort SourcePort;
    public ushort TargetPort;
    public ulong SourceHigh, SourceLow, TargetHigh, TargetLow;
    /// <summary>A TCP acknowledgement carrying no data, or a tiny UDP datagram. These are never held back.</summary>
    public bool BareAcknowledgement;
    /// <summary>A packet that opens a TCP connection.</summary>
    public bool Opening;

    public readonly FlowKey Flow(bool outbound) => outbound
        ? new FlowKey(Protocol, Ipv6, SourcePort, TargetPort, TargetHigh, TargetLow)
        : new FlowKey(Protocol, Ipv6, TargetPort, SourcePort, SourceHigh, SourceLow);
}

internal static unsafe class Packets
{
    private const byte Tcp = 6;
    private const byte Udp = 17;
    private const int SmallDatagram = 32;

    private static ushort Read16(byte* at) => (ushort)((at[0] << 8) | at[1]);

    /// <summary>Reads addresses and ports from an Ethernet frame. False for anything that is not TCP or UDP.</summary>
    public static bool TryParse(byte* frame, int length, out PacketInfo info)
    {
        info = default;
        if (length < 34)
        {
            return false;
        }

        int offset = 14;
        ushort type = Read16(frame + 12);
        if (type == 0x8100)
        {
            type = Read16(frame + 16);
            offset = 18;
        }

        int transport;
        int transportLength;
        byte protocol;

        if (type == 0x0800)
        {
            byte* ip = frame + offset;
            int headerLength = (ip[0] & 0x0F) * 4;
            if ((ip[0] >> 4) != 4 || headerLength < 20 || (Read16(ip + 6) & 0x1FFF) != 0)
            {
                return false;
            }
            protocol = ip[9];
            int total = Read16(ip + 2);
            if (total == 0 || total > length - offset)
            {
                total = length - offset;
            }
            info.SourceLow = *(uint*)(ip + 12);
            info.TargetLow = *(uint*)(ip + 16);
            transport = offset + headerLength;
            transportLength = total - headerLength;
        }
        else if (type == 0x86DD)
        {
            if (length < offset + 40)
            {
                return false;
            }
            byte* ip = frame + offset;
            protocol = ip[6];
            int payload = Read16(ip + 4);
            if (payload == 0 || payload > length - offset - 40)
            {
                payload = length - offset - 40;
            }
            info.Ipv6 = true;
            info.SourceHigh = *(ulong*)(ip + 8);
            info.SourceLow = *(ulong*)(ip + 16);
            info.TargetHigh = *(ulong*)(ip + 24);
            info.TargetLow = *(ulong*)(ip + 32);
            transport = offset + 40;
            transportLength = payload;

            // Step over extension headers to reach TCP or UDP.
            while (protocol is 0 or 43 or 44 or 51 or 60)
            {
                if (transport + 8 > length)
                {
                    return false;
                }
                byte* extension = frame + transport;
                int size;
                if (protocol == 44)
                {
                    if ((Read16(extension + 2) >> 3) != 0)
                    {
                        return false; // a later fragment has no ports
                    }
                    size = 8;
                }
                else if (protocol == 51)
                {
                    size = (extension[1] + 2) * 4;
                }
                else
                {
                    size = (extension[1] + 1) * 8;
                }
                protocol = extension[0];
                transport += size;
                transportLength -= size;
            }
        }
        else
        {
            return false;
        }

        if ((protocol != Tcp && protocol != Udp) || transport + 8 > length)
        {
            return false;
        }

        byte* segment = frame + transport;
        info.Protocol = protocol;
        info.SourcePort = Read16(segment);
        info.TargetPort = Read16(segment + 2);

        // Over UDP (torrents, QUIC) acknowledgements look like any datagram, only tiny.
        if (protocol == Udp)
        {
            info.BareAcknowledgement = transportLength - 8 <= SmallDatagram;
        }

        if (protocol == Tcp && transport + 20 <= length)
        {
            int headerLength = (segment[12] >> 4) * 4;
            info.BareAcknowledgement = segment[13] == 0x10 && transportLength <= headerLength;
            info.Opening = (segment[13] & 0x02) != 0;
        }
        return true;
    }
}
