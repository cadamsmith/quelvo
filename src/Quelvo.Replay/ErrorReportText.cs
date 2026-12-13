using System.Text.RegularExpressions;

namespace Quelvo.Replay;

/// <summary>
/// Whether two side effects report the same error, though one came from System.Web and the other from ASP.NET Core
/// (ADR 0192). An error report or mail carries the exception's stack trace, which names each platform's own methods,
/// and its message can name a framework type (an MVC action's return type). Neither is the app's behaviour.
/// </summary>
/// <remarks>
/// Both texts lose their stack frames (<c>   at …</c> lines and the <c>--- End of … ---</c> markers), the way each platform
/// words an argument's name (<c>Parameter name: x</c> on its own line, <c> (Parameter 'x')</c> after the message), and
/// the MVC namespaces (<c>System.Web.Mvc.</c>, <c>System.Web.Http.</c>, <c>Microsoft.AspNetCore.Mvc.</c>). What is left
/// (the exception type, the message's words, every other field) must be equal. Only texts that had a stack frame are
/// compared this way: anything else is not an error report.
/// </remarks>
internal static partial class ErrorReportText
{
    public static bool SameError(string legacy, string migrated) =>
        AnyStackFrame().IsMatch(legacy) && AnyStackFrame().IsMatch(migrated)
        && string.Equals(Normalize(legacy), Normalize(migrated), StringComparison.Ordinal);

    internal static string Normalize(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
            .Where(line => !StackFrame().IsMatch(line) && !StackMarker().IsMatch(line))
            .Select(line => ParameterName().IsMatch(line) ? "" : ParameterSuffix().Replace(line, ""))
            .Select(line => MvcNamespace().Replace(line, "Mvc."))
            .Select(line => line.TrimEnd())
            .Where(line => line.Length > 0);
        return string.Join('\n', lines);
    }

    [GeneratedRegex(@"^\s*at \S")]
    private static partial Regex StackFrame();

    [GeneratedRegex(@"^\s*at \S", RegexOptions.Multiline)]
    private static partial Regex AnyStackFrame();

    [GeneratedRegex(@"^\s*--- End of .* ---\s*$")]
    private static partial Regex StackMarker();

    [GeneratedRegex(@"^\s*Parameter name: \S+\s*$")]
    private static partial Regex ParameterName();

    [GeneratedRegex(@" \(Parameter '[^']*'\)")]
    private static partial Regex ParameterSuffix();

    [GeneratedRegex(@"\b(?:System\.Web\.Mvc|System\.Web\.Http|Microsoft\.AspNetCore\.Mvc)\.")]
    private static partial Regex MvcNamespace();
}
