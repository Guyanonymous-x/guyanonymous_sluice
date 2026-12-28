using System.Diagnostics;
using System.Net;

namespace Sluice;

/// <summary>Running totals for one program. Every process of the same program file shares one.</summary>
internal sealed class AppTraffic
{
    public required string Path { get; init; }
    public required string Name { get; init; }
    public long Down;
    public long Up;
    public long DownRate;
    public long UpRate;
    public long CountedDown;
    public long CountedUp;
    /// <summary>Acknowledgements let through a cap without counting against it (also included in Down and Up).</summary>
    public long FreeDown;
    public long FreeUp;
    public long FreeDownRate;
    public long FreeUpRate;
    public long CountedFreeDown;
    public long CountedFreeUp;
    public int Connections;
    public DateTime LastActive = DateTime.Now;
    public Bucket? DownBucket;
    public Bucket? UpBucket;
    public bool Blocked;
    /// <summary>Packets thrown away because the app is blocked.</summary>
    public long Stopped;

    public void Count(bool outbound, int bytes)
    {
        if (outbound)
        {
            Up += bytes;
        }
        else
        {
            Down += bytes;
        }
    }
}

internal sealed record AppView(string Path, string Name, long DownRate, long UpRate, long Down, long Up, int Connections, DateTime LastActive, bool Capped,
    long FreeDownRate = 0, long FreeUpRate = 0, bool Blocked = false, long Stopped = 0);

/// <summary>
/// The packet loop. With no cap switched on it only looks at copies of the traffic.
/// With a cap on, every packet on the adapter passes through here and capped apps are paced.
/// </summary>
internal sealed class Engine : IDisposable
{
    public const string UnknownPath = "";

    private sealed class Flow
    {
        public required AppTraffic App;
        public long CheckedAt;
        public long SeenAt;
        public long RetryAfter;
    }

    private readonly object gate = new();
    private readonly UsageStore usage;
    private readonly NdisDriver driver;
    private readonly PacketPool pool = new();
    private readonly ProcessMap processes = new();
    private readonly Dictionary<string, AppTraffic> apps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<FlowKey, Flow> flows = new();
    private readonly Dictionary<int, (AppTraffic App, long CheckedAt)> owners = new();
    private readonly AutoResetEvent packetsReady = new(false);
    private readonly ManualResetEvent stopping = new(false);
    private readonly PreciseTimer timer = new();
    private readonly IntPtr[] batch = new IntPtr[NdisDriver.BatchSize];
    private readonly IntPtr[] toWire = new IntPtr[NdisDriver.BatchSize];
    private readonly IntPtr[] toStack = new IntPtr[NdisDriver.BatchSize];
    private readonly AppTraffic unknown = new() { Path = UnknownPath, Name = "(unidentified)" };

    private Thread? worker;
    private Thread? watchdog;
    private volatile Adapter[] adapters = Array.Empty<Adapter>();
    private volatile AdapterMode mode = AdapterMode.Off;
    private List<AppRule> rules = new();
    private bool capsOn;
    private volatile bool rulesChanged = true;
    private long heartbeat = Environment.TickCount64;
    private int toWireCount;
    private int toStackCount;
    private int held;
    private long lastTick = Stopwatch.GetTimestamp();
    private int ticks;

    public Engine(UsageStore usage)
    {
        this.usage = usage;
        driver = NdisDriver.Open();
        DriverVersion = driver.Version();
        apps[UnknownPath] = unknown;
    }

    public string DriverVersion { get; }

    /// <summary>Set when the loop had to give up. The adapter is released by then.</summary>
    public string? Fault { get; private set; }

    public long Dropped { get; private set; }

    public bool Intercepting => mode == AdapterMode.Tunnel;

    public void Start()
    {
        worker = new Thread(Run) { IsBackground = true, Name = "Sluice packets", Priority = ThreadPriority.AboveNormal };
        worker.Start();
        watchdog = new Thread(Watch) { IsBackground = true, Name = "Sluice watchdog" };
        watchdog.Start();
    }

    public void SetRules(IEnumerable<AppRule> newRules, bool on)
    {
        lock (gate)
        {
            rules = newRules.Select(rule => rule.Copy()).ToList();
            capsOn = on;
            rulesChanged = true;
        }
        packetsReady.Set();
    }

    public List<AppView> Snapshot()
    {
        lock (gate)
        {
            return apps.Values
                .Where(app => app.Down > 0 || app.Up > 0 || app.Connections > 0 || app.Stopped > 0)
                .Select(app => new AppView(app.Path, app.Name, app.DownRate, app.UpRate, app.Down, app.Up, app.Connections, app.LastActive,
                    app.DownBucket != null || app.UpBucket != null, app.FreeDownRate, app.FreeUpRate, app.Blocked, app.Stopped))
                .ToList();
        }
    }

    /// <summary>The far ends an app has exchanged packets with in the last half minute.</summary>
    public List<string> Peers(string path)
    {
        long cutoff = Stopwatch.GetTimestamp() - 30 * Stopwatch.Frequency;
        lock (gate)
        {
            return flows
                .Where(pair => pair.Value.SeenAt > cutoff && string.Equals(pair.Value.App.Path, path, StringComparison.OrdinalIgnoreCase))
                .Select(pair => Describe(pair.Key))
                .Distinct()
                .OrderBy(text => text, StringComparer.Ordinal)
                .ToList();
        }
    }

    private static string Describe(FlowKey flow)
    {
        byte[] address;
        if (flow.Ipv6)
        {
            address = new byte[16];
            BitConverter.GetBytes(flow.RemoteHigh).CopyTo(address, 0);
            BitConverter.GetBytes(flow.RemoteLow).CopyTo(address, 8);
        }
        else
        {
            address = BitConverter.GetBytes((uint)flow.RemoteLow);
        }
        string protocol = flow.Protocol == 6 ? "TCP" : "UDP";
        return $"{protocol}  {new IPEndPoint(new IPAddress(address), flow.RemotePort)}";
    }

    private void Run()
    {
        try
        {
            lock (gate)
            {
                processes.Refresh();
                RefreshAdapters();
            }
            var waits = new WaitHandle[] { stopping, packetsReady, timer };
            while (true)
            {
                if (held > 0)
                {
                    timer.Arm(1.0);
                }
                if (WaitHandle.WaitAny(waits, 100) == 0)
                {
                    break;
                }
                lock (gate)
                {
                    Volatile.Write(ref heartbeat, Environment.TickCount64);
                    if (rulesChanged)
                    {
                        ApplyRules();
                    }
                    ReadPackets();
                    ReleaseDue();
                    if (Stopwatch.GetTimestamp() - lastTick >= Stopwatch.Frequency)
                    {
                        Tick();
                    }
                }
            }
        }
        catch (Exception error)
        {
            Fault = error.Message;
        }
        finally
        {
            lock (gate)
            {
                ChangeMode(AdapterMode.Off);
                foreach (Adapter adapter in adapters)
                {
                    driver.SetPacketEvent(adapter.Handle, IntPtr.Zero);
                }
            }
        }
    }

    // If the packet loop ever stalls while it is holding the network, let the network go.
    private void Watch()
    {
        while (!stopping.WaitOne(500))
        {
            if (mode == AdapterMode.Tunnel && Environment.TickCount64 - Volatile.Read(ref heartbeat) > 3000)
            {
                foreach (Adapter adapter in adapters)
                {
                    driver.SetMode(adapter.Handle, AdapterMode.Off);
                }
                mode = AdapterMode.Off;
                rulesChanged = true;
            }
        }
    }

    private void RefreshAdapters()
    {
        // Medium 0 is Ethernet, which includes Wi-Fi.
        Adapter[] found = driver.Adapters().Where(adapter => adapter.Medium == 0).ToArray();
        if (found.Select(adapter => adapter.Handle).SequenceEqual(adapters.Select(adapter => adapter.Handle)))
        {
            return;
        }
        adapters = found;
        foreach (Adapter adapter in adapters)
        {
            driver.SetPacketEvent(adapter.Handle, packetsReady.SafeWaitHandle.DangerousGetHandle());
            driver.SetMode(adapter.Handle, mode);
        }
    }

    private void ApplyRule(AppTraffic app)
    {
        AppRule? rule = capsOn ? AppRule.Find(rules, app.Path) : null;
        app.Blocked = rule is { Blocked: true };
        if (app.Blocked)
        {
            // Anything waiting its turn must not get out now.
            Discard(app.DownBucket);
            Discard(app.UpBucket);
            app.DownBucket = null;
            app.UpBucket = null;
            return;
        }
        bool active = rule is { Enabled: true };
        app.DownBucket = Adjust(app.DownBucket, active ? rule!.DownLimit : 0);
        app.UpBucket = Adjust(app.UpBucket, active ? rule!.UpLimit : 0);
    }

    private void Discard(Bucket? bucket)
    {
        while (bucket != null && bucket.TryDrain(out HeldPacket packet))
        {
            held--;
            pool.Return(packet.Buffer);
        }
    }

    private Bucket? Adjust(Bucket? bucket, long rate)
    {
        if (rate > 0)
        {
            if (bucket == null)
            {
                return new Bucket(rate);
            }
            bucket.Rate = rate;
            return bucket;
        }
        if (bucket != null)
        {
            ReleaseAll(bucket);
        }
        return null;
    }

    private void ApplyRules()
    {
        rulesChanged = false;
        foreach (AppTraffic app in apps.Values)
        {
            ApplyRule(app);
        }
        Flush();
        bool needed = capsOn && rules.Any(rule => rule.Blocked || (rule.Enabled && rule.HasLimit()));
        ChangeMode(needed ? AdapterMode.Tunnel : AdapterMode.Listen);
    }

    private void ChangeMode(AdapterMode wanted)
    {
        if (mode == wanted)
        {
            return;
        }
        // Always pass through "off", so packets we hold and mere copies can never be confused.
        bool wasHolding = mode == AdapterMode.Tunnel;
        foreach (Adapter adapter in adapters)
        {
            driver.SetMode(adapter.Handle, AdapterMode.Off);
        }
        if (wasHolding)
        {
            foreach (AppTraffic app in apps.Values)
            {
                if (app.DownBucket != null)
                {
                    ReleaseAll(app.DownBucket);
                }
                if (app.UpBucket != null)
                {
                    ReleaseAll(app.UpBucket);
                }
            }
            Flush();
        }
        foreach (Adapter adapter in adapters)
        {
            EmptyQueue(adapter.Handle, wasHolding);
            driver.FlushQueue(adapter.Handle);
        }
        mode = wanted;
        if (wanted != AdapterMode.Off)
        {
            foreach (Adapter adapter in adapters)
            {
                driver.SetMode(adapter.Handle, wanted);
            }
        }
    }

    private int RentBatch()
    {
        int count = 0;
        while (count < batch.Length && pool.TryRent(out IntPtr buffer))
        {
            batch[count++] = buffer;
        }
        return count;
    }

    // Takes whatever the driver still has queued, sending it on if it was being held.
    private void EmptyQueue(IntPtr adapter, bool sendOn)
    {
        for (int round = 0; round < 64; round++)
        {
            int capacity = RentBatch();
            int count = capacity == 0 ? 0 : driver.Read(adapter, batch, capacity);
            for (int index = 0; index < capacity; index++)
            {
                IntPtr buffer = batch[index];
                if (index < count && sendOn)
                {
                    Queue(buffer, (PacketLayout.FlagsOf(buffer) & PacketLayout.OnSend) != 0, adapter);
                }
                else
                {
                    pool.Return(buffer);
                }
            }
            Flush();
            if (count == 0)
            {
                break;
            }
        }
    }

    private IntPtr wireAdapter;
    private IntPtr stackAdapter;

    private void Queue(IntPtr buffer, bool outbound, IntPtr adapter)
    {
        if (outbound)
        {
            if (toWireCount == toWire.Length || (toWireCount > 0 && wireAdapter != adapter))
            {
                Flush();
            }
            wireAdapter = adapter;
            toWire[toWireCount++] = buffer;
        }
        else
        {
            if (toStackCount == toStack.Length || (toStackCount > 0 && stackAdapter != adapter))
            {
                Flush();
            }
            stackAdapter = adapter;
            toStack[toStackCount++] = buffer;
        }
    }

    private void Flush()
    {
        if (toWireCount > 0)
        {
            driver.Send(wireAdapter, toWire, toWireCount, true);
            for (int index = 0; index < toWireCount; index++)
            {
                pool.Return(toWire[index]);
            }
            toWireCount = 0;
        }
        if (toStackCount > 0)
        {
            driver.Send(stackAdapter, toStack, toStackCount, false);
            for (int index = 0; index < toStackCount; index++)
            {
                pool.Return(toStack[index]);
            }
            toStackCount = 0;
        }
    }

    private void ReadPackets()
    {
        if (mode == AdapterMode.Off)
        {
            return;
        }
        foreach (Adapter adapter in adapters)
        {
            for (int round = 0; ; round++)
            {
                int capacity = RentBatch();
                if (capacity == 0)
                {
                    break;
                }
                int count = driver.Read(adapter.Handle, batch, capacity);
                long now = Stopwatch.GetTimestamp();
                for (int index = 0; index < count; index++)
                {
                    Handle(adapter.Handle, batch[index], now);
                }
                for (int index = count; index < capacity; index++)
                {
                    pool.Return(batch[index]);
                }
                Flush();
                if (count < capacity)
                {
                    break;
                }
                if (round == 8)
                {
                    packetsReady.Set(); // more to do; come straight back after the timers
                    break;
                }
            }
        }
    }

    private unsafe void Handle(IntPtr adapter, IntPtr buffer, long now)
    {
        bool outbound = (PacketLayout.FlagsOf(buffer) & PacketLayout.OnSend) != 0;
        int length = PacketLayout.LengthOf(buffer);
        AppTraffic? app = null;
        bool bare = false;
        if (length <= PacketLayout.MaxFrame && Packets.TryParse(PacketLayout.DataOf(buffer), length, out PacketInfo info))
        {
            app = Resolve(info.Flow(outbound), now, info.Opening);
            bare = info.BareAcknowledgement;
        }

        if (mode != AdapterMode.Tunnel)
        {
            app?.Count(outbound, length);
            pool.Return(buffer);
            return;
        }

        if (app is { Blocked: true })
        {
            app.Stopped++;
            pool.Return(buffer);
            return;
        }

        Bucket? bucket = outbound ? app?.UpBucket : app?.DownBucket;
        if (bucket != null && bare)
        {
            if (outbound)
            {
                app!.FreeUp += length;
            }
            else
            {
                app!.FreeDown += length;
            }
        }
        if (bucket == null || bare || bucket.TryPass(length, now))
        {
            app?.Count(outbound, length);
            Queue(buffer, outbound, adapter);
        }
        else if (bucket.TryHold(new HeldPacket(buffer, length, adapter)))
        {
            held++;
        }
        else
        {
            Dropped++;
            pool.Return(buffer);
        }
    }

    private void Release(HeldPacket packet)
    {
        held--;
        bool outbound = (PacketLayout.FlagsOf(packet.Buffer) & PacketLayout.OnSend) != 0;
        Queue(packet.Buffer, outbound, packet.Adapter);
    }

    private void ReleaseAll(Bucket bucket)
    {
        while (bucket.TryDrain(out HeldPacket packet))
        {
            Release(packet);
        }
    }

    private void ReleaseDue()
    {
        if (held == 0)
        {
            return;
        }
        long now = Stopwatch.GetTimestamp();
        foreach (AppTraffic app in apps.Values)
        {
            if (app.DownBucket is { } down)
            {
                while (down.TryRelease(now, out HeldPacket packet))
                {
                    app.Count(false, packet.Length);
                    Release(packet);
                }
            }
            if (app.UpBucket is { } up)
            {
                while (up.TryRelease(now, out HeldPacket packet))
                {
                    app.Count(true, packet.Length);
                    Release(packet);
                }
            }
        }
        Flush();
    }

    private AppTraffic AppAt(string path)
    {
        if (!apps.TryGetValue(path, out AppTraffic? app))
        {
            app = new AppTraffic { Path = path, Name = AppNames.For(path) };
            apps[path] = app;
            ApplyRule(app);
        }
        return app;
    }

    private AppTraffic AppOf(int processId, long now)
    {
        if (owners.TryGetValue(processId, out var owner) && now - owner.CheckedAt < 5 * Stopwatch.Frequency)
        {
            return owner.App;
        }
        string path = ProcessMap.OwnerPathOf(processId);
        AppTraffic app = path.Length == 0 ? unknown : AppAt(path);
        owners[processId] = (app, now);
        return app;
    }

    private AppTraffic Resolve(FlowKey key, long now, bool opening)
    {
        flows.TryGetValue(key, out Flow? flow);
        if (flow != null && !opening)
        {
            flow.SeenAt = now;
            // An unidentified connection is looked up again: soon at first, then less and less often.
            if (flow.App != unknown || now - flow.CheckedAt < flow.RetryAfter)
            {
                return flow.App;
            }
        }

        // The owner has to be known from the first packet, or a capped app gets a head start at full speed.
        // So a new connection has Windows' tables read again straight away.
        int processId = 0;
        bool found = !opening && processes.TryFind(key, out processId);
        long stale = Stopwatch.Frequency / (opening ? 2000 : 500);
        if (!found && Stopwatch.GetTimestamp() - processes.RefreshedAt > stale)
        {
            processes.Refresh();
        }
        if (!found)
        {
            processes.TryFind(key, out processId);
        }

        AppTraffic app = processId == 0 ? unknown : AppOf(processId, now);
        long retry = flow == null || opening ? Stopwatch.Frequency / 200 : Math.Min(flow.RetryAfter * 2, Stopwatch.Frequency / 2);
        flows[key] = new Flow { App = app, CheckedAt = now, SeenAt = now, RetryAfter = retry };
        return app;
    }

    private void Tick()
    {
        long now = Stopwatch.GetTimestamp();
        double seconds = (now - lastTick) / (double)Stopwatch.Frequency;
        lastTick = now;
        ticks++;

        if (ticks % 2 == 0)
        {
            processes.Refresh();
            foreach (AppTraffic app in apps.Values)
            {
                app.Connections = 0;
            }
            foreach (var (key, processId) in processes.Connections)
            {
                if (key.RemotePort == 0)
                {
                    continue;
                }
                AppTraffic app = AppOf(processId, now);
                app.Connections++;
                if (flows.TryGetValue(key, out Flow? flow) && flow.App != app)
                {
                    flows.Remove(key); // the port now belongs to another program
                }
            }
            foreach (FlowKey stale in flows.Where(pair => now - pair.Value.SeenAt > 60 * Stopwatch.Frequency).Select(pair => pair.Key).ToList())
            {
                flows.Remove(stale);
            }
        }

        foreach (AppTraffic app in apps.Values)
        {
            long down = app.Down - app.CountedDown;
            long up = app.Up - app.CountedUp;
            app.CountedDown = app.Down;
            app.CountedUp = app.Up;
            app.DownRate = (long)(down / seconds);
            app.UpRate = (long)(up / seconds);
            app.FreeDownRate = (long)((app.FreeDown - app.CountedFreeDown) / seconds);
            app.FreeUpRate = (long)((app.FreeUp - app.CountedFreeUp) / seconds);
            app.CountedFreeDown = app.FreeDown;
            app.CountedFreeUp = app.FreeUp;
            if (down > 0 || up > 0)
            {
                app.LastActive = DateTime.Now;
                usage.Add(app.Path, app.Name, down, up);
            }
        }

        if (ticks % 3 == 0)
        {
            RefreshAdapters();
        }

        if (owners.Count > 2000)
        {
            owners.Clear(); // process numbers from long ago
        }
    }

    /// <summary>Releases the adapter and everything being held.</summary>
    public void Dispose()
    {
        stopping.Set();
        packetsReady.Set();
        bool finished = worker?.Join(5000) ?? true;
        watchdog?.Join(2000);
        if (!finished)
        {
            foreach (Adapter adapter in adapters)
            {
                driver.SetMode(adapter.Handle, AdapterMode.Off);
            }
        }
        driver.Dispose();
        if (finished)
        {
            pool.Dispose();
        }
    }
}
