using System.Text;
using System.Xml.Linq;

namespace Quelvo.Codemods;

/// <summary>
/// ELMAH, the error log behind <c>/elmah.axd</c>, as ElmahCoreEx in <c>Program.cs</c> (ADR 0186): the owner chose the
/// maintained fork of ElmahCore (Apache-2.0, a .NET 10 build, no vulnerable dependency).
/// </summary>
/// <param name="XmlLogPath">ELMAH's <c>XmlFileErrorLog</c> folder, or null for the in-memory log.</param>
/// <param name="Roles">Roles <c>&lt;location path="elmah.axd"&gt;</c> allowed, before <c>&lt;deny users="*"/&gt;</c>; null when none applied.</param>
/// <param name="ErrorMail">The attributes of ELMAH's <c>&lt;errorMail&gt;</c>, or null when it mailed no errors (ADR 0191).</param>
internal sealed record ElmahSetup(string? XmlLogPath, bool RemoteAccess, IReadOnlyList<string>? Roles, IReadOnlyList<string> Notes,
    IReadOnlySet<string>? ErrorMail = null);

public sealed partial class GlobalAsaxProgramCodemod
{
    private sealed partial class Translation
    {
        /// <summary>The project references ElmahCoreEx (<c>package-map</c> moved ELMAH there): what Web.config set up.</summary>
        private ElmahSetup? Elmah()
        {
            if (!project.ProjectText.Contains("\"ElmahCoreEx\"", StringComparison.Ordinal))
            {
                return null;
            }

            var notes = new List<string>();
            var root = Config("Web.config");
            var elmah = root?.Elements().FirstOrDefault(e => e.Name.LocalName == "elmah");

            string? logPath = null;
            if (elmah?.Elements().FirstOrDefault(e => e.Name.LocalName == "errorLog") is { } errorLog)
            {
                var type = errorLog.Attribute("type")?.Value ?? "";
                if (type.Contains("XmlFileErrorLog", StringComparison.Ordinal) && errorLog.Attribute("logPath")?.Value is { Length: > 0 } path)
                {
                    logPath = path;
                }
                else if (!type.Contains("MemoryErrorLog", StringComparison.Ordinal))
                {
                    notes.Add($"Program.cs: ELMAH logged to {type.Split(',')[0]}; ElmahCoreEx keeps errors in memory until you choose its store "
                              + "(XmlFileErrorLog, or ElmahCoreEx.Sql for SQL Server) (ADR 0186).");
                }
            }

            var remote = elmah?.Elements().FirstOrDefault(e => e.Name.LocalName == "security")?.Attribute("allowRemoteAccess")?.Value is { } allow
                         && allow.Trim().ToLowerInvariant() is "true" or "yes" or "1" or "on";

            // <location path="elmah.axd"><system.web><authorization><allow roles="..."/><deny users="*"/></authorization>.
            IReadOnlyList<string>? roles = null;
            var authorization = root?.Elements().Where(e => e.Name.LocalName == "location"
                    && string.Equals(e.Attribute("path")?.Value, "elmah.axd", StringComparison.OrdinalIgnoreCase))
                .SelectMany(l => l.Descendants().Where(d => d.Name.LocalName == "authorization"))
                .FirstOrDefault();
            if (authorization is not null)
            {
                var rules = authorization.Elements().ToList();
                if (rules is [{ Name.LocalName: "allow" } allowRule, { Name.LocalName: "deny" } denyRule]
                    && allowRule.Attributes().Select(a => a.Name.LocalName).SequenceEqual(["roles"])
                    && denyRule.Attributes().Select(a => a.Name.LocalName).SequenceEqual(["users"]) && denyRule.Attribute("users")!.Value.Trim() == "*")
                {
                    roles = [.. allowRule.Attribute("roles")!.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
                }
                else
                {
                    notes.Add("Program.cs: Web.config's authorization for elmah.axd is not one <allow roles> and <deny users=\"*\">; ElmahCoreEx's "
                              + "OnPermissionCheck allows " + (remote ? "every request" : "local requests") + " until you add the rule (ADR 0186).");
                }
            }

            HashSet<string>? errorMail = null;
            if (elmah?.Elements().FirstOrDefault(e => e.Name.LocalName == "errorMail") is { } mail)
            {
                errorMail = mail.Attributes().Select(a => a.Name.LocalName).ToHashSet(StringComparer.Ordinal);
                notes.Add("Program.cs: ELMAH's <errorMail> is ElmahCoreEx's ErrorMailNotifier, to the same people through the Elmah:ErrorMail and "
                          + "Smtp settings (ADR 0191). The mail's layout is ElmahCoreEx's, not ELMAH's.");
            }

            if (elmah?.Elements().Any(e => e.Name.LocalName == "errorFilter") == true)
            {
                notes.Add("Program.cs: ELMAH filtered errors (<errorFilter>); ElmahCoreEx logs them all until the filter is added to options.Filters "
                          + "(ADR 0186).");
            }

            if (remote && roles is null && authorization is null)
            {
                notes.Add("Program.cs: ELMAH allowed remote access to elmah.axd with no authorization rule for it; ElmahCoreEx does the same: "
                          + "anyone can read the error log. Restrict OnPermissionCheck (ADR 0186).");
            }

            return new ElmahSetup(logPath, remote, roles, notes, errorMail);
        }

        /// <summary>ELMAH's logPath as an absolute path: <c>~/a/b</c> or <c>a/b</c> under the content root, an absolute path as written.</summary>
        private static string LogPathExpression(string path)
        {
            var trimmed = path.Trim();
            if (Path.IsPathRooted(trimmed) && !trimmed.StartsWith('/') || trimmed.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return Quote(trimmed);
            }

            var segments = trimmed.TrimStart('~').Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            return $"Path.Combine(builder.Environment.ContentRootPath{string.Concat(segments.Select(s => ", " + Quote(s)))})";
        }

        private static string ElmahServices(ElmahSetup elmah)
        {
            var text = new StringBuilder();
            text.AppendLine("// Was ELMAH: ElmahCoreEx, at the same /elmah.axd (ADR 0186).");
            text.AppendLine($"builder.Services.AddElmah{(elmah.XmlLogPath is null ? "" : "<XmlFileErrorLog>")}(options =>");
            text.AppendLine("{");
            text.AppendLine("    options.Path = \"elmah.axd\";");
            if (elmah.XmlLogPath is { } path)
            {
                // ElmahCoreEx resolves "~/" against the web root, which static files serve: error files (stack traces, cookies,
                // server variables) would be public. ELMAH's App_Data never was; this keeps the log under the content root.
                text.AppendLine("    // Under the content root: ElmahCoreEx reads \"~/\" as wwwroot, which is served (ADR 0186).");
                text.AppendLine($"    options.LogPath = {LogPathExpression(path)};");
            }

            var checks = new List<string>();
            if (!elmah.RemoteAccess)
            {
                // System.Web's Request.IsLocal: from the loopback address or the server's own.
                checks.Add("context.Connection.RemoteIpAddress is { } remote && (IPAddress.IsLoopback(remote) || remote.Equals(context.Connection.LocalIpAddress))");
            }

            if (elmah.Roles is { Count: > 0 } roles)
            {
                checks.Add("(" + string.Join(" || ", roles.Select(r => $"context.User.IsInRole({Quote(r)})")) + ")");
            }

            var comment = (elmah.RemoteAccess ? "" : "ELMAH allowed local requests only (allowRemoteAccess)")
                          + (elmah.Roles is { Count: > 0 } ? (elmah.RemoteAccess ? "" : ", and ") + "Web.config's authorization for elmah.axd its roles" : "");
            if (comment.Length > 0)
            {
                text.AppendLine($"    // {comment}.");
            }

            text.AppendLine($"    options.OnPermissionCheck = context => {(checks.Count == 0 ? "true" : string.Join(" && ", checks))};");
            if (elmah.ErrorMail is { } mail)
            {
                // ELMAH took the sender, server, port, SSL and credentials it wasn't given from <mailSettings>, now Smtp:*.
                text.AppendLine("    // Was <errorMail> (ADR 0191): each error mailed to the same people, through the Elmah:ErrorMail and Smtp settings.");
                text.AppendLine("    options.Notifiers.Add(new ErrorMailNotifier(\"Email\", new EmailOptions");
                text.AppendLine("    {");
                text.AppendLine("        MailSender = builder.Configuration[\"Elmah:ErrorMail:From\"] ?? builder.Configuration[\"Smtp:From\"],");
                text.AppendLine("        MailRecipient = builder.Configuration[\"Elmah:ErrorMail:To\"],");
                if (mail.Contains("cc"))
                {
                    text.AppendLine("        MailCopyRecipient = builder.Configuration[\"Elmah:ErrorMail:Cc\"],");
                }

                if (mail.Contains("subject"))
                {
                    text.AppendLine("        MailSubjectFormat = builder.Configuration[\"Elmah:ErrorMail:Subject\"],");
                }

                text.AppendLine("        ReportAsynchronously = builder.Configuration.GetValue(\"Elmah:ErrorMail:Async\", false),");
                text.AppendLine("        SmtpServer = builder.Configuration[\"Elmah:ErrorMail:SmtpServer\"] ?? builder.Configuration[\"Smtp:Host\"],");
                text.AppendLine("        SmtpPort = builder.Configuration.GetValue(\"Elmah:ErrorMail:SmtpPort\", builder.Configuration.GetValue(\"Smtp:Port\", 25)),");
                text.AppendLine("        UseSsl = builder.Configuration.GetValue(\"Elmah:ErrorMail:UseSsl\", builder.Configuration.GetValue(\"Smtp:EnableSsl\", false)),");
                text.AppendLine("        AuthUserName = builder.Configuration[\"Elmah:ErrorMail:UserName\"] ?? builder.Configuration[\"Smtp:UserName\"],");
                text.AppendLine("        AuthPassword = builder.Configuration[\"Elmah:ErrorMail:Password\"] ?? builder.Configuration[\"Smtp:Password\"],");
                text.AppendLine("    }));");
            }

            text.AppendLine("});");
            return text.ToString();
        }
    }
}
