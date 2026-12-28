using System.Diagnostics;

namespace Sluice;

internal static class Program
{
    private const string Usage = "Sluice.exe [--data <folder>] [--headless --seconds <n> --log <file>] [--check <file>]";

    [STAThread]
    private static int Main(string[] args)
    {
        string? Option(string name)
        {
            int at = Array.IndexOf(args, name);
            return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
        }

        // "Is anything still being held?" Safe to run while Sluice is open or closed.
        string? checkFile = Option("--check");
        if (checkFile != null)
        {
            return Check(checkFile);
        }

        // "Sluice.exe --exit" asks the running copy to quit and release everything, for scripts and updates.
        using var quit = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Guyanonymous.Sluice.Exit");
        if (args.Contains("--exit"))
        {
            quit.Set();
            return 0;
        }

        // Two copies would fight over the network adapter.
        using var only = new Mutex(true, @"Local\Guyanonymous.Sluice", out bool first);
        bool headless = args.Contains("--headless");
        using var showMe = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Guyanonymous.Sluice.Show");
        if (!first)
        {
            if (!headless)
            {
                showMe.Set(); // the running copy brings its window up
            }
            return 2;
        }

        string dataFolder = Option("--data") ?? Storage.DataFolder();

        if (headless)
        {
            return Headless(dataFolder, Option("--log"), int.TryParse(Option("--seconds"), out int seconds) ? seconds : 0,
                int.TryParse(Option("--crash-after"), out int crash) ? crash : 0);
        }

        ApplicationConfiguration.Initialize();
        using var form = new MainForm(dataFolder) { StartHidden = args.Contains("--minimized") };
        ThreadPool.RegisterWaitForSingleObject(showMe, (_, _) =>
        {
            if (form.IsHandleCreated && !form.IsDisposed)
            {
                form.BeginInvoke(form.Restore);
            }
        }, null, Timeout.Infinite, false);
        ThreadPool.RegisterWaitForSingleObject(quit, (_, _) =>
        {
            if (form.IsHandleCreated && !form.IsDisposed)
            {
                form.BeginInvoke(form.Exit);
            }
        }, null, Timeout.Infinite, false);

        // Build aid: Sluice.exe --picture <file.png> [--page 1] saves a picture of the window and closes.
        string? picture = Option("--picture");
        if (picture != null)
        {
            form.Opacity = 0; // the picture is drawn without putting a window on the screen
            form.ShowInTaskbar = false;
            var later = new System.Windows.Forms.Timer { Interval = int.TryParse(Option("--after"), out int wait) ? wait * 1000 : 4000 };
            later.Tick += (_, _) =>
            {
                later.Stop();
                form.SelectFirstLimited();
                Application.DoEvents();
                form.SavePicture(picture, Option("--page") == "1" ? 1 : 0);
                form.Exit();
            };
            form.Shown += (_, _) => later.Start();
        }

        Application.Run(form);
        return 0;
    }

    /// <summary>Writes what the driver is doing with each adapter: Off means it is not touching the traffic.</summary>
    private static int Check(string file)
    {
        var lines = new List<string>();
        int result = 0;
        try
        {
            using NdisDriver driver = NdisDriver.Open();
            lines.Add("driver " + driver.Version());
            foreach (Adapter adapter in driver.Adapters().Where(found => found.Medium == 0))
            {
                lines.Add($"adapter {adapter.Name} mode {driver.GetMode(adapter.Handle)?.ToString() ?? "unknown"}");
            }
        }
        catch (Exception error)
        {
            lines.Add(error.Message);
            result = 1;
        }
        File.WriteAllLines(file, lines);
        return result;
    }

    /// <summary>
    /// Runs the engine with no window, for a set number of seconds, using the rules in the data folder
    /// (read again whenever the file changes). Used to measure that caps work. The time limit is
    /// required, so it always lets the network go.
    /// </summary>
    private static int Headless(string dataFolder, string? logFile, int seconds, int crashAfter)
    {
        if (logFile == null || seconds <= 0 || seconds > 3600)
        {
            MessageBox.Show(Usage, "Sluice");
            return 1;
        }
        using var log = new StreamWriter(logFile, false) { AutoFlush = true };
        try
        {
            string settingsFile = Path.Combine(dataFolder, "settings.json");
            Settings settings = Settings.Load(settingsFile);
            DateTime loadedAt = File.GetLastWriteTimeUtc(settingsFile);
            var usage = new UsageStore(Path.Combine(dataFolder, "usage.json"));
            using (var engine = new Engine(usage))
            {
                engine.SetRules(settings.Rules, settings.CapsOn);
                engine.Start();
                log.WriteLine($"started driver={engine.DriverVersion} rules={settings.Rules.Count} on={settings.CapsOn}");
                var clock = Stopwatch.StartNew();
                while (clock.Elapsed.TotalSeconds < seconds && engine.Fault == null)
                {
                    Thread.Sleep(1000);
                    if (crashAfter > 0 && clock.Elapsed.TotalSeconds >= crashAfter)
                    {
                        log.WriteLine("crash test: ending without releasing anything");
                        Process.GetCurrentProcess().Kill();
                    }
                    if (File.GetLastWriteTimeUtc(settingsFile) != loadedAt)
                    {
                        loadedAt = File.GetLastWriteTimeUtc(settingsFile);
                        settings = Settings.Load(settingsFile);
                        engine.SetRules(settings.Rules, settings.CapsOn);
                        log.WriteLine($"rules reloaded on={settings.CapsOn}");
                    }
                    var busy = engine.Snapshot()
                        .Where(app => app.Capped || app.Blocked || app.DownRate + app.UpRate > 20_000)
                        .Select(app => $"{Path.GetFileName(app.Path)}{(app.Capped ? "*" : "")} down={app.DownRate} up={app.UpRate}"
                            + (app.Capped ? $" acks-down={app.FreeDownRate} acks-up={app.FreeUpRate}" : "")
                            + (app.Blocked ? $" BLOCKED stopped={app.Stopped}" : ""));
                    log.WriteLine($"{clock.Elapsed.TotalSeconds,6:0.0} held={(engine.Intercepting ? "yes" : "no")} dropped={engine.Dropped} | {string.Join(" | ", busy)}");
                }
                if (engine.Fault != null)
                {
                    log.WriteLine("fault: " + engine.Fault);
                }
            }
            usage.Save();
            log.WriteLine("released");
            return 0;
        }
        catch (Exception error)
        {
            log.WriteLine("failed: " + error.Message);
            return 1;
        }
    }
}
