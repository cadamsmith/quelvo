using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// MVC 5's <c>new HtmlHelper(viewContext, viewDataContainer)</c> becomes a call to a factory written into the project
/// (ADR 0236). ASP.NET Core's <c>HtmlHelper</c> takes six framework services and is then attached to a view context; it
/// is not built with <c>new</c>.
/// </summary>
/// <remarks>
/// <para><c>HtmlHelperFactory.Create(viewContext)</c> takes the helper from the request's services and contextualizes it.
/// A context with no request behind it, as a test's <c>new ViewContext()</c>, gets ASP.NET Core's MVC services built
/// once on their own, and an empty view context of them, so the test runs as written.</para>
/// <para>The second argument gave the helper its view data. <c>new ViewPage()</c> and an argument-less
/// <c>new ViewDataContainer()</c> had none of their own, so they are dropped and the helper uses the context's; any other
/// becomes <c>Create(viewContext, (container).ViewData)</c>, a copy of the context with that view data.</para>
/// <para>In an SDK-style project whose file already uses ASP.NET Core, a test project included. The factory is
/// <c>HtmlHelpers/HtmlHelperFactory.cs</c> in <c>{RootNamespace}.HtmlHelpers</c>, called with <c>global::</c>. Left: a
/// project with its own file at that path, with a note, and the generic <c>new HtmlHelper&lt;T&gt;</c>.</para>
/// </remarks>
public sealed class HtmlHelperFactoryCodemod : IProjectCodemod
{
    private const string Folder = "HtmlHelpers";
    private const string Marker = "Was MVC 5's new HtmlHelper(viewContext, viewDataContainer)";

    public string Name => "html-helper-factory";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal)
        && project.Files.Any(f => IsCandidate(f.Key, f.Value));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var shimPath = $"{ConfigurationStaticAccessorCodemod.Folder(project)}{Folder}/HtmlHelperFactory.cs";
        var shimNamespace = $"{ConfigurationStaticAccessorCodemod.RootNamespace(project)}.{Folder}";
        var exists = project.Files.TryGetValue(shimPath, out var existing);
        if (exists && !existing!.Contains(Marker, StringComparison.Ordinal))
        {
            return new ProjectChanges(new Dictionary<string, string?>(),
                [$"{project.ProjectFile}: new HtmlHelper(...) is left: the project has its own file {shimPath}."]);
        }

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        string? newline = null;
        foreach (var (path, content) in project.Files.Where(f => f.Key != shimPath && IsCandidate(f.Key, f.Value)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var root = CSharpSyntaxTree.ParseText(content).GetRoot();
            var edits = root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Where(IsCreation)
                .Select(c => (c.Span, Replacement(c, shimNamespace)))
                .ToList();
            if (edits.Count > 0)
            {
                newline ??= ConstructorInjection.NewlineOf(content);
                files[path] = ConstructorInjection.ApplyEdits(content, edits);
            }
        }

        if (files.Count == 0)
        {
            return ProjectChanges.None;
        }

        if (!exists)
        {
            files[shimPath] = ShimText(shimNamespace, newline ?? "\n");
        }

        return new ProjectChanges(files, []);
    }

    private static bool IsCandidate(string path, string content) =>
        path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && content.Contains("new HtmlHelper(", StringComparison.Ordinal)
        && content.Contains("Microsoft.AspNetCore", StringComparison.Ordinal)
        && !content.Contains(Marker, StringComparison.Ordinal);

    private static bool IsCreation(ObjectCreationExpressionSyntax creation) =>
        creation is { Type: IdentifierNameSyntax { Identifier.ValueText: "HtmlHelper" }, ArgumentList.Arguments.Count: 2, Initializer: null };

    private static string Replacement(ObjectCreationExpressionSyntax creation, string shimNamespace)
    {
        var (context, container) = (creation.ArgumentList!.Arguments[0].Expression, creation.ArgumentList.Arguments[1].Expression);
        var call = $"global::{shimNamespace}.HtmlHelperFactory.Create({context}";
        return container is ObjectCreationExpressionSyntax
        {
            Type: IdentifierNameSyntax { Identifier.ValueText: "ViewPage" or "ViewDataContainer" },
            ArgumentList.Arguments.Count: 0,
            Initializer: null,
        }
            ? call + ")"
            : $"{call}, ({container}).ViewData)";
    }

    private static string ShimText(string ns, string newline) => string.Join(newline,
    [
        "#nullable disable",
        "",
        "using System;",
        "using System.Diagnostics;",
        "using System.IO;",
        "using System.Threading.Tasks;",
        "using Microsoft.AspNetCore.Hosting;",
        "using Microsoft.AspNetCore.Http;",
        "using Microsoft.AspNetCore.Mvc;",
        "using Microsoft.AspNetCore.Mvc.Abstractions;",
        "using Microsoft.AspNetCore.Mvc.ApplicationParts;",
        "using Microsoft.AspNetCore.Mvc.ModelBinding;",
        "using Microsoft.AspNetCore.Mvc.Rendering;",
        "using Microsoft.AspNetCore.Mvc.ViewEngines;",
        "using Microsoft.AspNetCore.Mvc.ViewFeatures;",
        "using Microsoft.AspNetCore.Routing;",
        "using Microsoft.Extensions.DependencyInjection;",
        "using Microsoft.Extensions.FileProviders;",
        "",
        $"namespace {ns}",
        "{",
        "    /// <summary>",
        $"    /// {Marker}: ASP.NET Core's HtmlHelper comes from the app's services and is attached to a view",
        "    /// context (ADR 0236). A context with no request behind it, as a test's new ViewContext(), gets MVC's services built",
        "    /// on their own.",
        "    /// </summary>",
        "    internal static class HtmlHelperFactory",
        "    {",
        "        private static readonly Lazy<IServiceProvider> Standalone = new Lazy<IServiceProvider>(() =>",
        "        {",
        "            var services = new ServiceCollection();",
        "            var diagnostics = new DiagnosticListener(\"HtmlHelperFactory\");",
        "            services.AddSingleton(diagnostics);",
        "            services.AddSingleton<DiagnosticSource>(diagnostics);",
        "            services.AddSingleton<IWebHostEnvironment>(new Environment());",
        "            services.AddLogging();",
        "            // An empty part manager: MVC uses it as it is, instead of loading the app's assembly to find controllers.",
        "            services.AddSingleton(new ApplicationPartManager());",
        "            services.AddControllersWithViews();",
        "            return services.BuildServiceProvider();",
        "        });",
        "",
        "        public static HtmlHelper Create(ViewContext viewContext) => Create(viewContext, null);",
        "",
        "        public static HtmlHelper Create(ViewContext viewContext, ViewDataDictionary viewData)",
        "        {",
        "            var services = viewContext?.HttpContext?.RequestServices ?? Standalone.Value;",
        "            var context = viewContext?.HttpContext == null ? Empty(services) : viewContext;",
        "            if (viewData != null)",
        "            {",
        "                context = new ViewContext(context, context.View, viewData, context.Writer);",
        "            }",
        "",
        "            var html = (HtmlHelper)services.GetRequiredService<IHtmlHelper>();",
        "            html.Contextualize(context);",
        "            return html;",
        "        }",
        "",
        "        private static ViewContext Empty(IServiceProvider services)",
        "        {",
        "            var http = new DefaultHttpContext { RequestServices = services };",
        "            return new ViewContext(",
        "                new ActionContext(http, new RouteData(), new ActionDescriptor()),",
        "                new NoView(),",
        "                new ViewDataDictionary(services.GetRequiredService<IModelMetadataProvider>(), new ModelStateDictionary()),",
        "                new TempDataDictionary(http, services.GetRequiredService<ITempDataProvider>()),",
        "                TextWriter.Null,",
        "                new HtmlHelperOptions());",
        "        }",
        "",
        "        private sealed class NoView : IView",
        "        {",
        "            public string Path => string.Empty;",
        "",
        "            public Task RenderAsync(ViewContext context) => Task.CompletedTask;",
        "        }",
        "",
        "        private sealed class Environment : IWebHostEnvironment",
        "        {",
        "            public string ApplicationName { get; set; } = \"HtmlHelperFactory\";",
        "            public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();",
        "            public string ContentRootPath { get; set; } = AppContext.BaseDirectory;",
        "            public string EnvironmentName { get; set; } = \"Production\";",
        "            public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();",
        "            public string WebRootPath { get; set; } = AppContext.BaseDirectory;",
        "        }",
        "    }",
        "}",
        "",
    ]);
}
