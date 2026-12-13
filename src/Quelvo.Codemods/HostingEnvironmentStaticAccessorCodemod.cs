using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// The <c>HostingEnvironment.MapPath</c> calls and <c>HttpRuntime</c> paths that <c>server-mappath</c> leaves in a library
/// or in static code go through a static <c>IWebHostEnvironment</c> holder the app sets at startup (ADR 0171), as
/// <c>configuration-static-accessor</c> does for configuration (ADR 0165).
/// </summary>
/// <remarks>
/// <para>In a library (not <c>Microsoft.NET.Sdk.Web</c>), anywhere; in a web project, only in static code (a static member,
/// or any member of a static class), because there <c>server-mappath</c> injects the environment into instances:</para>
/// <list type="bullet">
/// <item><c>HostingEnvironment.MapPath(x)</c> → <c>CurrentWebHostEnvironment.MapPath(x)</c>, which maps a <c>~/</c> path
/// at run time the way ADR 0091's <c>MapVirtualPath</c> does. <c>HostingEnvironment.MapPath</c> worked outside a request,
/// and so does this.</item>
/// <item><c>HttpRuntime.AppDomainAppPath</c> and <c>HostingEnvironment.ApplicationPhysicalPath</c> →
/// <c>CurrentWebHostEnvironment.ApplicationPhysicalPath</c>: the content root ending in one separator, as before (ADR 0172).</item>
/// <item><c>HostingEnvironment.IsHosted</c> → <c>CurrentWebHostEnvironment.IsConfigured</c>, and
/// <c>IsDevelopmentEnvironment</c> → the holder's <c>IsDevelopmentEnvironment</c> (ADR 0172).</item>
/// </list>
/// <para>Anywhere: <c>HttpRuntime.BinDirectory</c> → <c>AppContext.BaseDirectory</c>, the folder the app's assemblies load
/// from, ending in a separator as before. <c>HttpRuntime.AppDomainAppVirtualPath</c> is left with a note: in ASP.NET
/// Core the path base belongs to each request, not to the app (the owner's choice). So are <c>HostingEnvironment</c>'s
/// <c>VirtualPathProvider</c> and <c>ApplicationVirtualPath</c>, which have no direct equivalent. Registered objects and
/// background work go to <c>system-web-hosting-shim</c> (ADR 0211).</para>
/// <para>The project gets <c>CurrentWebHostEnvironment.cs</c> in its root namespace. Its <c>Value</c> throws until
/// <c>Configure</c> is called. A <c>Program.cs</c> written by <c>global-asax-program</c> gets
/// <c>Configure(app.Environment)</c> after <c>Build()</c>; other apps get a note with the line.</para>
/// </remarks>
public sealed class HostingEnvironmentStaticAccessorCodemod : IProjectCodemod
{
    private const string Holder = "CurrentWebHostEnvironment";

    public string Name => "hosting-environment-static-accessor";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal)
        && project.Files.Any(f => IsSource(f.Key) && Mentions(f.Value));

    private static bool Mentions(string content) =>
        content.Contains("HostingEnvironment", StringComparison.Ordinal) || content.Contains("HttpRuntime", StringComparison.Ordinal)
        || content.Contains(Holder + ".Value", StringComparison.Ordinal);

    /// <summary><c>CurrentWebHostEnvironment.Value</c>, which <c>server-mappath</c> writes for static code (ADR 0231).</summary>
    private static bool IsHolderValue(MemberAccessExpressionSyntax access) =>
        access is { Name.Identifier.ValueText: "Value", Expression: IdentifierNameSyntax { Identifier.ValueText: Holder } };

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var web = project.ProjectText.Contains("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase);
        var implicitUsings = project.ProjectText.Contains("<ImplicitUsings>enable", StringComparison.OrdinalIgnoreCase);
        var existing = project.Files.Any(f => IsSource(f.Key) && f.Value.Contains("class " + Holder, StringComparison.Ordinal));
        var rootNamespace = ConfigurationStaticAccessorCodemod.RootNamespace(project);
        var folder = ConfigurationStaticAccessorCodemod.Folder(project);

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notes = new List<string>();
        var usesHolder = false;
        var blocked = false;
        string? newline = null;
        foreach (var (path, content) in project.Files.Where(f => IsSource(f.Key) && Mentions(f.Value)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var root = CSharpSyntaxTree.ParseText(content).GetRoot();
            var edits = new List<(TextSpan Span, string Text)>();
            var fileUsesHolder = false;
            var system = false;
            foreach (var access in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
            {
                var holderScope = !web || ConfigurationStaticAccessorCodemod.InStaticCode(access);
                if (IsHolderValue(access) && !existing && !path.EndsWith(Holder + ".cs", StringComparison.Ordinal))
                {
                    fileUsesHolder = true;
                    continue;
                }

                switch (access.Name.Identifier.ValueText)
                {
                    case "MapPath" when IsType(access.Expression, "HostingEnvironment", "System.Web.Hosting") && holderScope
                                        && access.Parent is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 1 } call && call.Expression == access:
                        blocked |= existing;
                        if (!existing)
                        {
                            edits.Add((access.Span, $"{Holder}.MapPath"));
                            fileUsesHolder = true;
                        }

                        break;
                    // ADR 0172: the holder's ApplicationPhysicalPath ends in one separator, as the old values did, so
                    // every use maps, not only Path.Combine's root.
                    case "AppDomainAppPath" when IsType(access.Expression, "HttpRuntime", "System.Web") && holderScope:
                    case "ApplicationPhysicalPath" when IsType(access.Expression, "HostingEnvironment", "System.Web.Hosting") && holderScope:
                    case "IsDevelopmentEnvironment" when IsType(access.Expression, "HostingEnvironment", "System.Web.Hosting") && holderScope:
                    case "IsHosted" when IsType(access.Expression, "HostingEnvironment", "System.Web.Hosting") && holderScope:
                        blocked |= existing;
                        if (!existing)
                        {
                            var member = access.Name.Identifier.ValueText switch
                            {
                                "AppDomainAppPath" => "ApplicationPhysicalPath",
                                "IsHosted" => "IsConfigured",
                                var same => same,
                            };
                            edits.Add((access.Span, $"{Holder}.{member}"));
                            fileUsesHolder = true;
                        }

                        break;
                    // RegisterObject, UnregisterObject and QueueBackgroundWorkItem go to system-web-hosting-shim (ADR 0211).
                    case "VirtualPathProvider" or "ApplicationVirtualPath" when IsType(access.Expression, "HostingEnvironment", "System.Web.Hosting"):
                        notes.Add($"{path}: line {Line(access)}: HostingEnvironment.{access.Name} is left: ASP.NET Core has no direct equivalent "
                                  + (access.Name.Identifier.ValueText == "VirtualPathProvider"
                                      ? "(IWebHostEnvironment's file providers and IFileProvider.Watch come closest)"
                                      : "(the path base belongs to each request)")
                                  + " (ADR 0172).");
                        break;
                    case "BinDirectory" when IsType(access.Expression, "HttpRuntime", "System.Web"):
                        edits.Add((access.Span, "AppContext.BaseDirectory"));
                        system = true;
                        break;
                    case "AppDomainAppVirtualPath" when IsType(access.Expression, "HttpRuntime", "System.Web"):
                        notes.Add($"{path}: line {Line(access)}: HttpRuntime.AppDomainAppVirtualPath is left: in ASP.NET Core the path base "
                                  + "belongs to each request (HttpRequest.PathBase), not to the app. Use the request's, or a setting (ADR 0171).");
                        break;
                }
            }

            if (edits.Count == 0 && !fileUsesHolder)
            {
                continue;
            }

            newline ??= ConstructorInjection.NewlineOf(content);
            var namespaces = new List<string>();
            if (system && !implicitUsings)
            {
                namespaces.Add("System");
            }

            if (fileUsesHolder
                && (root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString() is not { } ns
                    || (ns != rootNamespace && !ns.StartsWith(rootNamespace + ".", StringComparison.Ordinal))))
            {
                namespaces.Add(rootNamespace);
            }

            if (namespaces.Count > 0 && ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), [.. namespaces]) is { } usings)
            {
                edits.Add(usings);
            }

            if (edits.Count > 0)
            {
                files[path] = ConstructorInjection.ApplyEdits(content, edits);
            }

            usesHolder |= fileUsesHolder;
        }

        if (blocked)
        {
            notes.Add($"{project.ProjectFile}: HostingEnvironment.MapPath and HttpRuntime.AppDomainAppPath are left: the project already has a {Holder}.");
        }

        if (usesHolder)
        {
            files[folder + Holder + ".cs"] = HolderText(rootNamespace, newline!);
            var setup = $"global::{rootNamespace}.{Holder}.Configure(app.Environment);";
            var programPath = folder + "Program.cs";
            if (project.Files.TryGetValue(programPath, out var program) && program.StartsWith(GlobalAsaxProgramCodemod.Header, StringComparison.Ordinal)
                && ConfigurationStaticAccessorCodemod.BuildLine().Match(files.GetValueOrDefault(programPath) ?? program) is { Success: true } build)
            {
                var text = files.GetValueOrDefault(programPath) ?? program;
                var programNewline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                files[programPath] = text[..(build.Index + build.Length)] + programNewline + "// Library and static code map paths through it (ADR 0171)."
                                     + programNewline + setup + text[(build.Index + build.Length)..];
            }
            else
            {
                notes.Add($"{project.ProjectFile}: HostingEnvironment.MapPath and HttpRuntime.AppDomainAppPath go through {rootNamespace}.{Holder} now "
                          + $"(ADR 0171). Each app that runs this code adds, right after builder.Build(): {setup}");
            }

            if (!web && !project.ProjectText.Contains("\"Microsoft.AspNetCore.App\"", StringComparison.OrdinalIgnoreCase))
            {
                notes.Add($"{project.ProjectFile}: IWebHostEnvironment needs <FrameworkReference Include=\"Microsoft.AspNetCore.App\" /> "
                          + "in a project that is not Microsoft.NET.Sdk.Web.");
            }
        }

        return files.Count == 0 && notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
    }

    /// <summary><c>Type</c>, or <c>Type</c> qualified with <paramref name="ns"/> (or <c>global::</c> it).</summary>
    private static bool IsType(ExpressionSyntax expression, string type, string ns) => expression switch
    {
        IdentifierNameSyntax name => name.Identifier.ValueText == type,
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText == type
                                               && member.Expression.ToString().Replace("global::", "", StringComparison.Ordinal) == ns,
        _ => false,
    };

    private static string HolderText(string rootNamespace, string newline)
    {
        string[] lines =
        [
            "using System;",
            "using System.IO;",
            "using Microsoft.AspNetCore.Hosting;",
            "",
            $"namespace {rootNamespace}",
            "{",
            "    /// <summary>",
            "    /// Was HostingEnvironment and HttpRuntime in library and static code (ADR 0171): the app's environment, set once at",
            "    /// startup with Configure(app.Environment).",
            "    /// </summary>",
            $"    public static class {Holder}",
            "    {",
            "        private static IWebHostEnvironment environment;",
            "",
            "        public static void Configure(IWebHostEnvironment value)",
            "        {",
            "            environment = value ?? throw new ArgumentNullException(nameof(value));",
            "        }",
            "",
            "        public static IWebHostEnvironment Value =>",
            $"            environment ?? throw new InvalidOperationException(\"Call {Holder}.Configure(app.Environment) once at startup, in Program.cs.\");",
            "",
            "        /// <summary>Was HostingEnvironment.IsHosted (ADR 0172): whether the web app has set the environment.</summary>",
            "        public static bool IsConfigured => environment != null;",
            "",
            "        /// <summary>",
            "        /// Was HostingEnvironment.ApplicationPhysicalPath and HttpRuntime.AppDomainAppPath (ADR 0172): the content root,",
            "        /// ending in one directory separator as they did.",
            "        /// </summary>",
            "        public static string ApplicationPhysicalPath => Path.TrimEndingDirectorySeparator(Value.ContentRootPath) + Path.DirectorySeparatorChar;",
            "",
            "        /// <summary>Was HostingEnvironment.IsDevelopmentEnvironment (ADR 0172): the Development environment.</summary>",
            "        public static bool IsDevelopmentEnvironment => Value.EnvironmentName == \"Development\";",
            "",
            "        /// <summary>",
            "        /// Was HostingEnvironment.MapPath (ADR 0091): a \"~\" path under the content root, or under the web root when its",
            "        /// first folder is there and not in the content root. Paths that don't start with \"~/\" throw.",
            "        /// </summary>",
            "        public static string MapPath(string virtualPath)",
            "        {",
            "            var path = (virtualPath ?? throw new ArgumentNullException(nameof(virtualPath))).Replace('\\\\', '/');",
            "            if (path is \"~\" or \"~/\")",
            "            {",
            "                return Value.ContentRootPath;",
            "            }",
            "",
            "            if (!path.StartsWith(\"~/\", StringComparison.Ordinal))",
            "            {",
            "                throw new ArgumentException($\"Not an app-relative (~/) path: {virtualPath}\", nameof(virtualPath));",
            "            }",
            "",
            "            var relative = path[2..];",
            "            var folder = relative.Split('/')[0];",
            "            var underWebRoot = !folder.Equals(\"App_Data\", StringComparison.OrdinalIgnoreCase)",
            "                && Value.WebRootPath is { } webRoot && Directory.Exists(Path.Combine(webRoot, folder))",
            "                && !Directory.Exists(Path.Combine(Value.ContentRootPath, folder));",
            "            return Path.Combine(underWebRoot ? Value.WebRootPath : Value.ContentRootPath, relative);",
            "        }",
            "    }",
            "}",
        ];
        return string.Join(newline, lines) + newline;
    }

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
}
