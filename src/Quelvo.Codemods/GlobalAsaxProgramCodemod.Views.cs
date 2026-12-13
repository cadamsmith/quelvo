using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Quelvo.Codemods;

public sealed partial class GlobalAsaxProgramCodemod
{
    private sealed partial class Translation
    {
        /// <summary>
        /// True when MVC 5's client validation was off: unless the root <c>Web.config</c>'s last <c>ClientValidationEnabled</c>
        /// app setting is <c>true</c>, or code sets <c>HtmlHelper.ClientValidationEnabled = true</c>. MVC 5 read the setting
        /// with a default of false (<c>ViewContext.ScopeCache</c>), which is why its templates add it as true (ADR 0133).
        /// </summary>
        private bool ClientValidationOff()
        {
            if (sources.Any(s => Regex.IsMatch(s.Content, @"HtmlHelper\s*\.\s*ClientValidationEnabled\s*=\s*true")))
            {
                return false;
            }

            var setting = Config("Web.config") is { } root
                ? root.Elements().Where(e => e.Name.LocalName == "appSettings").Elements().Where(e => e.Name.LocalName == "add")
                    .LastOrDefault(e => string.Equals(e.Attribute("key")?.Value, "ClientValidationEnabled", StringComparison.OrdinalIgnoreCase))
                : null;
            return !bool.TryParse(setting?.Attribute("value")?.Value.Trim(), out var enabled) || !enabled;
        }

        /// <summary>
        /// The <c>AddViewOptions</c> call that makes ASP.NET Core's HTML helpers render forms as MVC 5's did (ADR 0133).
        /// </summary>
        private static string ViewOptions(bool clientValidationOff)
        {
            var text = new StringBuilder();
            text.AppendLine();
            text.AppendLine("    .AddViewOptions(options =>");
            text.AppendLine("    {");
            text.AppendLine("        // MVC 5 put a check box's hidden \"false\" input right after it; ASP.NET Core puts it at the end of the form (ADR 0133).");
            text.AppendLine("        options.HtmlHelperOptions.CheckBoxHiddenInputRenderMode = CheckBoxHiddenInputRenderMode.Inline;");
            if (clientValidationOff)
            {
                text.AppendLine("        // MVC 5's client validation was off (Web.config's ClientValidationEnabled was not true): no data-val attributes");
                text.AppendLine("        // or empty validation messages (ADR 0133).");
                text.AppendLine("        options.HtmlHelperOptions.ClientValidationEnabled = false;");
            }

            text.Append("    })");
            return text.ToString();
        }
    }
}
