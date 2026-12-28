using System.Diagnostics;
using System.Text.Json;

namespace Sluice;

internal sealed class AppRule
{
    public string Path { get; set; } = "";
    /// <summary>Bytes per second. Zero means no limit.</summary>
    public long DownLimit { get; set; }
    public long UpLimit { get; set; }
    public bool Enabled { get; set; } = true;
    /// <summary>No network at all, whatever the limits say.</summary>
    public bool Blocked { get; set; }

    public AppRule Copy() => (AppRule)MemberwiseClone();

    public bool HasLimit() => DownLimit > 0 || UpLimit > 0;

    /// <summary>The rule for a program file, or null.</summary>
    public static AppRule? Find(IReadOnlyList<AppRule> rules, string path)
    {
        if (path.Length == 0)
        {
            return null;
        }
        AppRule? exact = rules.FirstOrDefault(rule => string.Equals(rule.Path, path, StringComparison.OrdinalIgnoreCase));
        if (exact != null)
        {
            return exact;
        }
        // Apps that update themselves into a new folder keep their file name.
        string name = System.IO.Path.GetFileName(path);
        return rules.FirstOrDefault(rule => string.Equals(System.IO.Path.GetFileName(rule.Path), name, StringComparison.OrdinalIgnoreCase)
            && !File.Exists(rule.Path));
    }
}

internal sealed class Settings
{
    public bool CapsOn { get; set; } = true;
    public bool StartWithWindows { get; set; }
    /// <summary>The note explaining that the X only hides the window is shown once.</summary>
    public bool TrayHintShown { get; set; }
    public string Unit { get; set; } = "MB/s";
    public List<AppRule> Rules { get; set; } = new();

    public static Settings Load(string file)
    {
        if (File.Exists(file))
        {
            try
            {
                Settings? loaded = JsonSerializer.Deserialize<Settings>(File.ReadAllText(file));
                if (loaded != null)
                {
                    loaded.Rules.RemoveAll(rule => string.IsNullOrWhiteSpace(rule.Path));
                    return loaded;
                }
            }
            catch (JsonException)
            {
                File.Copy(file, file + ".unreadable", true); // keep the damaged file
            }
        }
        return new Settings();
    }

    public void Save(string file) => Storage.WriteJson(file, this);
}

internal static class Storage
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static void WriteJson<T>(string file, T value)
    {
        string temporary = file + ".new";
        File.WriteAllText(temporary, JsonSerializer.Serialize(value, Indented));
        File.Move(temporary, file, true);
    }

    /// <summary>Beside the program if that folder can be written to, otherwise in the user's local data.</summary>
    public static string DataFolder()
    {
        string beside = AppContext.BaseDirectory;
        try
        {
            string probe = Path.Combine(beside, ".write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return beside;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException)
        {
            string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Guyanonymous", "Sluice");
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }
}

internal static class AppNames
{
    public static string For(string path)
    {
        if (path == "System")
        {
            return "Windows (System)";
        }
        string file = Path.GetFileName(path);
        if (file.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase))
        {
            return "Windows services (svchost.exe)";
        }
        try
        {
            if (File.Exists(path))
            {
                string? description = FileVersionInfo.GetVersionInfo(path).FileDescription;
                if (!string.IsNullOrWhiteSpace(description))
                {
                    return $"{description.Trim()} ({file})";
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        return file;
    }
}

internal sealed class UsageEntry
{
    public string Name { get; set; } = "";
    public long Down { get; set; }
    public long Up { get; set; }
    public DateTime LastActive { get; set; }
}

internal sealed record UsageRow(string Path, string Name, long Down, long Up, DateTime LastActive);

/// <summary>Bytes per program per day, counted only while Sluice is running.</summary>
internal sealed class UsageStore
{
    private const int DaysKept = 400;
    private readonly object gate = new();
    private readonly string file;
    private Dictionary<string, Dictionary<string, UsageEntry>> days = new();
    private bool changed;

    public UsageStore(string file)
    {
        this.file = file;
        if (!File.Exists(file))
        {
            return;
        }
        try
        {
            days = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, UsageEntry>>>(File.ReadAllText(file)) ?? new();
        }
        catch (JsonException)
        {
            File.Copy(file, file + ".unreadable", true);
        }
    }

    private static string Day(DateTime when) => when.ToString("yyyy-MM-dd");

    public void Add(string path, string name, long down, long up)
    {
        lock (gate)
        {
            string today = Day(DateTime.Now);
            if (!days.TryGetValue(today, out var apps))
            {
                days[today] = apps = new();
            }
            string key = path.ToLowerInvariant();
            if (!apps.TryGetValue(key, out UsageEntry? entry))
            {
                apps[key] = entry = new UsageEntry();
            }
            entry.Name = name;
            entry.Down += down;
            entry.Up += up;
            entry.LastActive = DateTime.Now;
            changed = true;
        }
    }

    /// <summary>Totals over the last so many days, today included. Zero means everything kept.</summary>
    public List<UsageRow> Report(int lastDays)
    {
        string earliest = lastDays > 0 ? Day(DateTime.Now.AddDays(1 - lastDays)) : "";
        lock (gate)
        {
            return days
                .Where(day => string.CompareOrdinal(day.Key, earliest) >= 0)
                .SelectMany(day => day.Value)
                .GroupBy(pair => pair.Key)
                .Select(group => new UsageRow(group.Key, group.Last().Value.Name,
                    group.Sum(pair => pair.Value.Down), group.Sum(pair => pair.Value.Up), group.Max(pair => pair.Value.LastActive)))
                .OrderByDescending(row => row.Down + row.Up)
                .ToList();
        }
    }

    public void Save()
    {
        lock (gate)
        {
            if (!changed)
            {
                return;
            }
            string earliest = Day(DateTime.Now.AddDays(-DaysKept));
            foreach (string old in days.Keys.Where(day => string.CompareOrdinal(day, earliest) < 0).ToList())
            {
                days.Remove(old);
            }
            Storage.WriteJson(file, days);
            changed = false;
        }
    }
}
