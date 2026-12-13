using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

public sealed partial class GlobalAsaxProgramCodemod
{
    private sealed partial class Translation
    {
        /// <summary>
        /// The HTTP modules Web.config registers from a package or a referenced project, as middleware types for
        /// <c>app.UseMiddleware</c> (ADR 0190). <c>ihttpmodule-to-middleware</c> converts a library's module and keeps
        /// its name (ADR 0100), so the entry's type is the middleware. Left out: modules of the framework, ASP.NET and
        /// ELMAH (ElmahCoreEx is set up on its own, ADR 0186), and the app's own modules, which are not converted.
        /// </summary>
        private List<string> ConfigModules()
        {
            if (Config("Web.config") is not { } root)
            {
                return [];
            }

            var own = sources.SelectMany(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>())
                .Select(c => c.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault() is { } ns
                    ? $"{ns.Name}.{c.Identifier.ValueText}"
                    : c.Identifier.ValueText)
                .ToHashSet(StringComparer.Ordinal);
            var referenced = project.References.SelectMany(r => r.Files)
                .Where(f => f.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                .SelectMany(f => CSharpSyntaxTree.ParseText(f.Value).GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
                .ToList();

            var modules = new List<string>();
            var entries = root.Descendants()
                .Where(e => e.Name.LocalName == "add"
                            && e.Parent?.Name.LocalName is "modules" or "httpModules"
                            && e.Parent.Parent?.Name.LocalName is "system.webServer" or "system.web");
            foreach (var entry in entries)
            {
                var type = ((string?)entry.Attribute("type"))?.Split(',')[0].Trim();
                if (string.IsNullOrEmpty(type) || modules.Contains(type, StringComparer.Ordinal) || IsFrameworkModule(type))
                {
                    continue;
                }

                if (own.Contains(type))
                {
                    _notes.Add($"Program.cs: Web.config registers the app's own module {type}, which is not middleware yet. Rewrite it as "
                               + "middleware and register it with app.UseMiddleware (ADR 0100, ADR 0190).");
                    continue;
                }

                var name = type[(type.LastIndexOf('.') + 1)..];
                if (referenced.FirstOrDefault(c => c.Identifier.ValueText == name) is { } inReference && !IsMiddleware(inReference))
                {
                    _notes.Add($"Program.cs: Web.config registers {type}, which its project has not converted to middleware, so it "
                               + "was left out of the pipeline (ADR 0100, ADR 0190).");
                    continue;
                }

                modules.Add(type);
            }

            if (modules.Count > 0)
            {
                _notes.Add($"Program.cs: the Web.config modules {string.Join(", ", modules)} are middleware now, registered after "
                           + "UseAuthentication (ADR 0190). One from a package is assumed converted, as ihttpmodule-to-middleware "
                           + "keeps its name: one that is still an IHttpModule fails when the app starts.");
            }

            return modules;
        }

        private static bool IsFrameworkModule(string type) =>
            type.StartsWith("System.", StringComparison.Ordinal)
            || type.StartsWith("Microsoft.", StringComparison.Ordinal)
            || type.StartsWith("Elmah.", StringComparison.Ordinal)
            || type.StartsWith("ElmahCore.", StringComparison.Ordinal);

        /// <summary>A constructor taking the next <c>RequestDelegate</c> and an <c>Invoke</c> or <c>InvokeAsync</c> method.</summary>
        private static bool IsMiddleware(ClassDeclarationSyntax type) =>
            type.Members.OfType<ConstructorDeclarationSyntax>().Any(c => c.ParameterList.Parameters.FirstOrDefault()?.Type?.ToString() == "RequestDelegate")
            && type.Members.OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText is "Invoke" or "InvokeAsync");
    }
}
