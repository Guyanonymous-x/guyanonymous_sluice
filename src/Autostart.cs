using Microsoft.Win32;

namespace Sluice;

/// <summary>"Start with Windows": one entry in the current user's Run list, nothing else.</summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string EntryName = "Guyanonymous Sluice";

    public static void Apply(bool on)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey);
        string mine = $"\"{Environment.ProcessPath}\"";
        if (on)
        {
            key.SetValue(EntryName, mine + " --minimized");
        }
        else if (key.GetValue(EntryName) is string entry && entry.StartsWith(mine, StringComparison.OrdinalIgnoreCase))
        {
            // Only remove our own entry, not one that belongs to another copy of Sluice.
            key.DeleteValue(EntryName, false);
        }
    }
}
