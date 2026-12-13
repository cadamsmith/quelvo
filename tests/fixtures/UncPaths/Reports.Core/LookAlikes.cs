using System.Text.RegularExpressions;

namespace Reports.Core;

// Synthetic fixture: none of these is a file share.
public static class LookAlikes
{
    // JSON escaping, as in the corpus's read-only API.
    public static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"");

    // Device paths: a named pipe and a long-path prefix.
    public const string Pipe = @"\\.\pipe\reports";
    public const string LongPath = @"\\?\C:\data\reports";

    // A local folder, a URL, a regex and a single backslash prefix.
    public const string Local = @"C:\inetpub\reports";
    public const string Url = "https://fileserver/reports";
    public static readonly Regex Digits = new(@"^\\d+$");
    public const string Relative = @"\reports\daily.csv";
}
