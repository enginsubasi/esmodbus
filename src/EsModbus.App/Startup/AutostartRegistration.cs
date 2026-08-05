using System.Diagnostics;
using Microsoft.Win32;

namespace EsModbus.App.Startup;

/// <summary>
/// Registers the application under HKCU's Run key, which needs no elevation —
/// the deciding factor on a locked-down panel PC.
/// </summary>
public static class AutostartRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "EsModbus";

    public static bool IsEnabled()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is not null;
    }

    public static void Enable(string? workspaceName)
    {
        string executable = Environment.ProcessPath
            ?? Process.GetCurrentProcess().MainModule?.FileName
            ?? throw new InvalidOperationException("Cannot determine the executable path.");

        string command = workspaceName is null
            ? $"\"{executable}\""
            : $"\"{executable}\" --workspace \"{workspaceName}\"";

        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(ValueName, command);
    }

    public static void Disable()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
