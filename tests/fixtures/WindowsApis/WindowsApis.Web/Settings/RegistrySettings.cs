using Microsoft.Win32;

namespace WindowsApis.Web.Settings;

// Synthetic fixture: settings read from the registry three ways.
public static class RegistrySettings
{
    public static string? InstallFolder()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Contoso\Shop");
        return key?.GetValue("InstallFolder") as string;
    }

    public static object? Theme() =>
        Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Contoso\Shop", "Theme", "light");

    public static RegistryKey Wide() =>
        RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
}
