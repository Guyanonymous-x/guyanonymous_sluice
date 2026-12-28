using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Sluice;

// Talks to the Windows Packet Filter driver (ndisrd.sys, by NT KERNEL).
// Control codes and structure layouts follow include/Common.h of github.com/wiresock/ndisapi (MIT).
// Everything there is packed to 1 byte.

internal readonly record struct Adapter(IntPtr Handle, string Name, uint Medium);

[Flags]
internal enum AdapterMode : uint
{
    Off = 0,
    /// <summary>Every packet is handed to us and only continues if we send it on.</summary>
    Tunnel = 0x1 | 0x2,
    /// <summary>We get a copy; the original carries on untouched.</summary>
    Listen = 0x4 | 0x8,
}

internal static unsafe class PacketLayout
{
    public const int MaxFrame = 1514;
    public const int DeviceFlags = 16;
    public const int Length = 20;
    public const int Data = 52;
    public const int Size = Data + MaxFrame;
    public const uint OnSend = 0x1;

    public static uint FlagsOf(IntPtr buffer) => *(uint*)((byte*)buffer + DeviceFlags);
    public static int LengthOf(IntPtr buffer) => (int)*(uint*)((byte*)buffer + Length);
    public static byte* DataOf(IntPtr buffer) => (byte*)buffer + Data;
}

/// <summary>Reusable native packet buffers.</summary>
internal sealed class PacketPool : IDisposable
{
    private const int BlockPackets = 512;
    private const int MaxBlocks = 64; // about 50 MB at the very most
    private readonly List<IntPtr> blocks = new();
    private readonly Stack<IntPtr> free = new();

    public bool TryRent(out IntPtr buffer)
    {
        if (free.Count == 0 && blocks.Count < MaxBlocks)
        {
            IntPtr block = Marshal.AllocHGlobal(BlockPackets * PacketLayout.Size);
            blocks.Add(block);
            for (int slot = 0; slot < BlockPackets; slot++)
            {
                free.Push(block + slot * PacketLayout.Size);
            }
        }
        return free.TryPop(out buffer);
    }

    public void Return(IntPtr buffer) => free.Push(buffer);

    public void Dispose()
    {
        foreach (IntPtr block in blocks)
        {
            Marshal.FreeHGlobal(block);
        }
        blocks.Clear();
        free.Clear();
    }
}

internal sealed unsafe class NdisDriver : IDisposable
{
    public const int BatchSize = 128;
    private const int AdapterListBytes = 8836;

    private static uint Code(uint index) => (0x8300u << 16) | ((0x830u + index) << 2);
    private static readonly uint GetVersionCode = Code(0);
    private static readonly uint GetInterfacesCode = Code(1);
    private static readonly uint SetModeCode = Code(5);
    private static readonly uint FlushQueueCode = Code(6);
    private static readonly uint SetEventCode = Code(7);
    private static readonly uint SendToAdapterCode = Code(20);
    private static readonly uint SendToStackCode = Code(21);
    private static readonly uint ReadPacketsCode = Code(22);
    private static readonly uint GetModeCode = Code(13);

    private readonly SafeFileHandle device;
    private readonly IntPtr request;

    private NdisDriver(SafeFileHandle device)
    {
        this.device = device;
        request = Marshal.AllocHGlobal(16 + 8 * BatchSize);
    }

    public static NdisDriver Open()
    {
        SafeFileHandle handle = Native.CreateFileW(@"\\.\NDISRD", 0, Native.FileShareReadWrite, IntPtr.Zero, Native.OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            throw new Win32Exception(error, error == 2
                ? "The Windows Packet Filter driver is not installed."
                : "Could not open the Windows Packet Filter driver (error " + error + ").");
        }
        return new NdisDriver(handle);
    }

    public string Version()
    {
        uint value = 0;
        if (!Native.DeviceIoControl(device, GetVersionCode, (IntPtr)(&value), 4, (IntPtr)(&value), 4, out _, IntPtr.Zero))
        {
            return "unknown";
        }
        return $"{(value >> 12) & 0xF}.{value >> 24}.{(value >> 16) & 0xFF}"; // the driver packs it this way
    }

    public List<Adapter> Adapters()
    {
        byte* list = stackalloc byte[AdapterListBytes];
        new Span<byte>(list, AdapterListBytes).Clear();
        if (!Native.DeviceIoControl(device, GetInterfacesCode, (IntPtr)list, AdapterListBytes, (IntPtr)list, AdapterListBytes, out _, IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "The driver would not list the network adapters.");
        }
        int count = (int)Math.Min(*(uint*)list, 32u);
        var adapters = new List<Adapter>(count);
        for (int index = 0; index < count; index++)
        {
            string name = Marshal.PtrToStringAnsi((IntPtr)(list + 4 + index * 256)) ?? "";
            IntPtr handle = *(IntPtr*)(list + 8196 + index * 8);
            uint medium = *(uint*)(list + 8452 + index * 4);
            adapters.Add(new Adapter(handle, name, medium));
        }
        return adapters;
    }

    public bool SetMode(IntPtr adapter, AdapterMode mode)
    {
        byte* input = stackalloc byte[12];
        *(IntPtr*)input = adapter;
        *(uint*)(input + 8) = (uint)mode;
        return Native.DeviceIoControl(device, SetModeCode, (IntPtr)input, 12, IntPtr.Zero, 0, out _, IntPtr.Zero);
    }

    /// <summary>What the driver is doing with an adapter's traffic right now, or null if it will not say.</summary>
    public AdapterMode? GetMode(IntPtr adapter)
    {
        byte* buffer = stackalloc byte[12];
        *(IntPtr*)buffer = adapter;
        *(uint*)(buffer + 8) = 0;
        if (!Native.DeviceIoControl(device, GetModeCode, (IntPtr)buffer, 12, (IntPtr)buffer, 12, out _, IntPtr.Zero))
        {
            return null;
        }
        return (AdapterMode)(*(uint*)(buffer + 8));
    }

    public bool SetPacketEvent(IntPtr adapter, IntPtr eventHandle)
    {
        byte* input = stackalloc byte[16];
        *(IntPtr*)input = adapter;
        *(IntPtr*)(input + 8) = eventHandle;
        return Native.DeviceIoControl(device, SetEventCode, (IntPtr)input, 16, IntPtr.Zero, 0, out _, IntPtr.Zero);
    }

    public void FlushQueue(IntPtr adapter)
    {
        Native.DeviceIoControl(device, FlushQueueCode, (IntPtr)(&adapter), 8, IntPtr.Zero, 0, out _, IntPtr.Zero);
    }

    /// <summary>Fills the given buffers with queued packets and says how many arrived.</summary>
    public int Read(IntPtr adapter, IntPtr[] buffers, int capacity)
    {
        int bytes = Prepare(adapter, buffers, capacity);
        if (!Native.DeviceIoControl(device, ReadPacketsCode, request, bytes, request, bytes, out _, IntPtr.Zero))
        {
            return 0;
        }
        return (int)Math.Min(*(uint*)((byte*)request + 12), (uint)capacity);
    }

    /// <summary>Sends packets on: out to the wire, or up into Windows.</summary>
    public void Send(IntPtr adapter, IntPtr[] buffers, int count, bool toWire)
    {
        int bytes = Prepare(adapter, buffers, count);
        Native.DeviceIoControl(device, toWire ? SendToAdapterCode : SendToStackCode, request, bytes, IntPtr.Zero, 0, out _, IntPtr.Zero);
    }

    private int Prepare(IntPtr adapter, IntPtr[] buffers, int count)
    {
        byte* head = (byte*)request;
        *(IntPtr*)head = adapter;
        *(uint*)(head + 8) = (uint)count;
        *(uint*)(head + 12) = 0;
        for (int index = 0; index < count; index++)
        {
            *(IntPtr*)(head + 16 + index * 8) = buffers[index];
        }
        return 16 + 8 * count;
    }

    public void Dispose()
    {
        device.Dispose();
        Marshal.FreeHGlobal(request);
    }
}
