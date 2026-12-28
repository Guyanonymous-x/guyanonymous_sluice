using System.Diagnostics;

namespace Sluice;

internal readonly record struct HeldPacket(IntPtr Buffer, int Length, IntPtr Adapter);

/// <summary>
/// One cap in one direction: a token bucket with a short queue. Packets over the rate wait;
/// when the queue is full they are dropped, which is what tells the sender to slow down.
/// </summary>
internal sealed class Bucket
{
    private double tokens;
    private long refilledAt = Stopwatch.GetTimestamp();

    public Bucket(long bytesPerSecond)
    {
        Rate = bytesPerSecond;
        tokens = Burst;
    }

    /// <summary>Bytes per second.</summary>
    public long Rate { get; set; }

    public Queue<HeldPacket> Waiting { get; } = new();
    private int waitingBytes;

    private double Burst => Math.Max(Rate * 0.04, 4 * PacketLayout.MaxFrame);
    // About a quarter second of traffic, so a very low cap does not build up seconds of delay.
    private int QueueLimit => (int)Math.Min(Math.Max(Rate * 0.25, 16 * 1024), 8 * 1024 * 1024);

    private void Refill(long now)
    {
        tokens = Math.Min(Burst, tokens + (now - refilledAt) * (double)Rate / Stopwatch.Frequency);
        refilledAt = now;
    }

    /// <summary>True if the packet may go straight through.</summary>
    public bool TryPass(int length, long now)
    {
        Refill(now);
        if (Waiting.Count > 0 || tokens < length)
        {
            return false;
        }
        tokens -= length;
        return true;
    }

    public bool TryHold(HeldPacket packet)
    {
        if (waitingBytes + packet.Length > QueueLimit)
        {
            return false;
        }
        Waiting.Enqueue(packet);
        waitingBytes += packet.Length;
        return true;
    }

    /// <summary>Takes the next waiting packet if its turn has come.</summary>
    public bool TryRelease(long now, out HeldPacket packet)
    {
        packet = default;
        if (Waiting.Count == 0)
        {
            return false;
        }
        Refill(now);
        if (tokens < Waiting.Peek().Length)
        {
            return false;
        }
        packet = Waiting.Dequeue();
        waitingBytes -= packet.Length;
        tokens -= packet.Length;
        return true;
    }

    /// <summary>Takes the next waiting packet regardless of the rate, for when a cap is lifted.</summary>
    public bool TryDrain(out HeldPacket packet)
    {
        if (!Waiting.TryDequeue(out packet))
        {
            return false;
        }
        waitingBytes -= packet.Length;
        return true;
    }
}
