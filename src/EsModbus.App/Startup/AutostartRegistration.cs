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

    /// <summary>
    /// Registers the bare executable, with no <c>--workspace</c> argument.
    /// Baking in the workspace that happened to be open at the moment autostart
    /// was enabled would pin the Run key to that workspace forever: open a
    /// different one afterwards and, on the next unattended reboot, App.OnStartup
    /// still launches into the stale one (its <c>--workspace</c> argument takes
    /// precedence over <see cref="Core.Storage.AppSettings.LastWorkspaceName"/> by
    /// design, so there would be no way for LastWorkspaceName to win short of
    /// re-opening Settings and re-enabling autostart). AppServices.OpenWorkspace
    /// already updates LastWorkspaceName every time a workspace opens
    /// successfully, so leaving the argument out lets autostart always follow
    /// whatever the technician last opened - which is the actual intent - while
    /// <c>--workspace</c> keeps working as an explicit override for anyone who
    /// launches the app manually wanting to pin one deliberately.
    /// </summary>
    public static void Enable()
    {
        string executable = Environment.ProcessPath
            ?? Process.GetCurrentProcess().MainModule?.FileName
            ?? throw new InvalidOperationException("Cannot determine the executable path.");

        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(ValueName, $"\"{executable}\"");
    }

    public static void Disable()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
