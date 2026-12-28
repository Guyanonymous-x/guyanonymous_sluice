using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Sluice;

internal static class Native
{
    public const uint FileShareReadWrite = 3;
    public const uint OpenExisting = 3;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern SafeFileHandle CreateFileW(string fileName, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr input, int inputSize, IntPtr output, int outputSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool SetWaitableTimer(SafeWaitHandle timer, in long dueTime, int period, IntPtr routine, IntPtr argument, bool resume);

    [DllImport("iphlpapi.dll")]
    public static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll")]
    public static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, char[] name, ref int size);

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessBasicInformation
    {
        public IntPtr ExitStatus, PebBaseAddress, AffinityMask, BasePriority, ProcessId, ParentProcessId;
    }

    [DllImport("ntdll.dll")]
    public static extern int NtQueryInformationProcess(SafeProcessHandle process, int informationClass, ref ProcessBasicInformation information, int size, out int returned);
}

/// <summary>A one-shot timer precise to about a millisecond, used to release paced packets.</summary>
internal sealed class PreciseTimer : WaitHandle
{
    private const uint HighResolution = 0x00000002;
    private const uint AllAccess = 0x1F0003;

    public PreciseTimer()
    {
        SafeWaitHandle handle = Native.CreateWaitableTimerExW(IntPtr.Zero, null, HighResolution, AllAccess);
        if (handle.IsInvalid)
        {
            throw new InvalidOperationException("Windows would not create a timer (error " + Marshal.GetLastWin32Error() + ").");
        }
        SafeWaitHandle = handle;
    }

    public void Arm(double milliseconds)
    {
        long dueTime = -(long)(milliseconds * 10_000);
        Native.SetWaitableTimer(SafeWaitHandle, in dueTime, 0, IntPtr.Zero, IntPtr.Zero, false);
    }
}
