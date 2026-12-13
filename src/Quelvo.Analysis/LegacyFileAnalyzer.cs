using Quelvo.Codemods;
using Quelvo.Core;

namespace Quelvo.Analysis;

/// <summary>
/// Flags legacy file types found next to a project: EDMX models, <c>.aspx</c> pages, Web Forms user controls and
/// master pages, WCF <c>.svc</c> files and ASMX services. A Web Forms file is one with a code-behind file next to it.
/// File names only; contents are not read. An ASP.NET Dynamic Data folder is reported once, as not migrated (QV3008,
/// ADR 0224), and its pages and controls are left out of the Web Forms counts.
/// </summary>
public sealed class LegacyFileAnalyzer : IAnalyzer
{
    public string Name => "legacy-files";

    public void Analyze(AnalysisContext context)
    {
        foreach (var project in context.Projects)
        {
            var projectDir = Path.GetDirectoryName(context.Absolute(project.Path))!;
            var webForms = Files(context, projectDir, "*.aspx").Concat(Files(context, projectDir, "*.ascx")).ToList();
            var dynamicData = DynamicDataFolders.Find(webForms.Select(f => Path.GetRelativePath(projectDir, f)));
            bool Migrated(string file) => !DynamicDataFolders.Contains(dynamicData, Path.GetRelativePath(projectDir, file));
            foreach (var folder in dynamicData)
            {
                var inside = webForms.Where(f => !Migrated(f) && DynamicDataFolders.Contains([folder], Path.GetRelativePath(projectDir, f))).ToList();
                context.Findings.Add(new Finding(
                    "QV3008", Severity.High, "ASP.NET Dynamic Data → not migrated",
                    $"An ASP.NET Dynamic Data admin ({inside.Count} .aspx/.ascx template(s)). ASP.NET Core has no Dynamic Data, so Quelvo "
                    + "does not migrate it: the folder is kept out of the build and its routes no longer exist. Rebuild "
                    + "what it did with scaffolded Razor Pages (one set per table it exposed) or an admin library (ADR 0224).",
                    project.Path, context.Relative(Path.Combine(projectDir, folder)), inside.Count)); // the folder, not one template
            }

            var edmx = Files(context, projectDir, "*.edmx");
            if (edmx.Count > 0)
            {
                context.Findings.Add(new Finding(
                    "QV3001", Severity.Medium, "EF6 database-first (EDMX) → needs a build workaround or a code-based model",
                    $"{edmx.Count} EDMX model(s). EF6 runs on modern .NET, but the EDMX designer and the build step that embeds the model "
                    + "are not available in SDK-style projects. Keep the generated code and embed the model files by hand, or move to a code-based model.",
                    project.Path, context.Relative(edmx[0]), edmx.Count));
            }

            // A user control or master page with code-behind is Web Forms. Without one, it is an MVC partial or layout on
            // the Web Forms view engine, which QV3002 already covers.
            var userControls = Files(context, projectDir, "*.ascx").Where(Migrated).Where(HasCodeBehind).ToList();
            if (userControls.Count > 0)
            {
                context.Findings.Add(new Finding(
                    "QV3004", Severity.Medium, "Web Forms user controls → partials or view components",
                    $"{userControls.Count} .ascx user control(s) with code-behind. One that only renders becomes a partial; "
                    + "one with its own logic or events becomes a view component. See recipes/webforms-to-razor-pages.md.",
                    project.Path, context.Relative(userControls[0]), userControls.Count));
            }

            var masterPages = Files(context, projectDir, "*.master").Where(Migrated).Where(HasCodeBehind).ToList();
            if (masterPages.Count > 0)
            {
                context.Findings.Add(new Finding(
                    "QV3005", Severity.Low, "Web Forms master pages → Razor layouts",
                    $"{masterPages.Count} master page(s) with code-behind. Each becomes a layout, ContentPlaceHolder becomes "
                    + "RenderBody() or a section, and its code-behind's work moves to the pages or a view component. "
                    + "See recipes/webforms-to-razor-pages.md.",
                    project.Path, context.Relative(masterPages[0]), masterPages.Count));
            }

            // Every .svc and .asmx counts: the service class may be in App_Code or another project, not in code-behind.
            var svc = Files(context, projectDir, "*.svc");
            if (svc.Count > 0)
            {
                context.Findings.Add(new Finding(
                    "QV3006", Severity.High, "WCF services hosted in IIS (.svc) → CoreWCF, or gRPC/REST",
                    $"{svc.Count} .svc file(s). ASP.NET Core does not activate .svc files and has no server-side WCF. CoreWCF, "
                    + "\"a port of the service side of WCF\", can host the same contracts; callers that depend on the SOAP "
                    + "contract need it kept. No recipe covers this yet.",
                    project.Path, context.Relative(svc[0]), svc.Count));
            }

            var asmx = Files(context, projectDir, "*.asmx");
            if (asmx.Count > 0)
            {
                context.Findings.Add(new Finding(
                    "QV3007", Severity.High, "ASMX web services → keep the SOAP contract, or a JSON API",
                    $"{asmx.Count} .asmx file(s). ASP.NET Core has no ASMX. Callers that depend on the SOAP contract need it "
                    + "kept; callers that can change can move to a JSON API. No recipe covers this yet.",
                    project.Path, context.Relative(asmx[0]), asmx.Count));
            }

            var aspx = Files(context, projectDir, "*.aspx").Where(Migrated).ToList();
            if (aspx.Count == 0)
            {
                continue;
            }

            // A page with a code-behind file is Web Forms. Without one, inside an MVC project, it is a view
            // rendered by the Web Forms view engine.
            var withCodeBehind = aspx.Where(HasCodeBehind).ToList();
            var viewsOnly = aspx.Except(withCodeBehind).ToList();

            if (withCodeBehind.Count > 0)
            {
                context.Findings.Add(new Finding(
                    "QV3003", Severity.High, "Web Forms pages → rewrite as Razor Pages",
                    $"{withCodeBehind.Count} .aspx page(s) with code-behind. Web Forms has no ASP.NET Core equivalent.",
                    project.Path, context.Relative(withCodeBehind[0]), withCodeBehind.Count));
            }

            if (viewsOnly.Count > 0)
            {
                context.Findings.Add(new Finding(
                    "QV3002", Severity.High, "Web Forms view engine (.aspx views) → rewrite views in Razor",
                    $"{viewsOnly.Count} .aspx file(s) without code-behind. ASP.NET Core has no Web Forms view engine, "
                    + "so every .aspx, .ascx and .master view must be converted to Razor.",
                    project.Path, context.Relative(viewsOnly[0]), viewsOnly.Count));
            }
        }
    }

    private static bool HasCodeBehind(string file) => File.Exists(file + ".cs") || File.Exists(file + ".vb");

    private static List<string> Files(AnalysisContext context, string directory, string pattern) =>
        [.. context.EnumerateFiles(directory, pattern).Order(StringComparer.Ordinal)];
}
