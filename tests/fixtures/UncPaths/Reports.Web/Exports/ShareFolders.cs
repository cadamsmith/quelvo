using System;
using System.IO;

namespace Reports.Web.Exports;

// Synthetic fixture: UNC paths written four ways. The servers and shares are invented.
public static class ShareFolders
{
    private const string Reports = @"\\fileserver\reports";

    public static string Daily() => "\\\\fileserver\\exports\\daily.csv";

    public static string Scans(int year) => $@"\\archive01\scans\{year}";

    public static string Backup(string name) => Path.Combine(@"\\nas-02\backups", name);

    public static string Latest() => Path.Combine(Reports, "latest.csv");
}
