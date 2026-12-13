using System.Management;

namespace WindowsApis.Web.Diagnostics;

// Synthetic fixture: server facts from WMI.
public static class ServerInfo
{
    public static int Disks()
    {
        using var searcher = new ManagementObjectSearcher("SELECT DeviceID FROM Win32_LogicalDisk");
        return searcher.Get().Count;
    }

    public static string Os()
    {
        using var os = new System.Management.ManagementObject("Win32_OperatingSystem=@");
        return (string)os["Caption"];
    }
}
