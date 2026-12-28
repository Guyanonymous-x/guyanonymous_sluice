using System.Diagnostics;

namespace Sluice;

internal static class Program
{
    private const string Usage = "Sluice.exe [--data <folder>] [--headless --seconds <n> --log <file>]";

    [STAThread]
    private static int Main(string[] args)
    {
        string? Option(string name)
        {
            int at = Array.IndexOf(args, name);
            return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
        }

        // Two copies would fight over the network adapter.
        using var only = new Mutex(true, @"Local\Guyanonymous.Sluice", out bool first);
        bool headless = args.Contains("--headless");
        if (!first)
        {
            if (!headless)
            {
                MessageBox.Show("Sluice is already running. Look for its icon by the clock.", "Sluice");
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
        using var form = new MainForm(dataFolder);

        // Build aid: Sluice.exe --picture <file.png> [--page 1] saves a picture of the window and closes.
        string? picture = Option("--picture");
        if (picture != null)
        {
            var later = new System.Windows.Forms.Timer { Interval = int.TryParse(Option("--after"), out int wait) ? wait * 1000 : 4000 };
            later.Tick += (_, _) =>
            {
                later.Stop();
                form.SelectFirstLimited();
                Application.DoEvents();
                form.SavePicture(picture, Option("--page") == "1" ? 1 : 0);
                form.Close();
            };
            form.Shown += (_, _) => later.Start();
        }

        Application.Run(form);
        return 0;
    }

    /// <summary>
    /// Runs the engine with no window, for a set number of seconds, using the rules in the data folder.
    /// Used to measure that caps work. The time limit is required, so it always lets the network go.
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
            Settings settings = Settings.Load(Path.Combine(dataFolder, "settings.json"));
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
                    var busy = engine.Snapshot()
                        .Where(app => app.Capped || app.DownRate + app.UpRate > 20_000)
                        .Select(app => $"{Path.GetFileName(app.Path)}{(app.Capped ? "*" : "")} down={app.DownRate} up={app.UpRate}");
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
