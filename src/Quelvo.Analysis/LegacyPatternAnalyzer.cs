using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Quelvo.Codemods;
using Quelvo.Core;

namespace Quelvo.Analysis;

/// <summary>
/// Counts legacy code patterns in C# files (Roslyn, syntax only, no compilation needed) and in view files (text).
/// More patterns come from docs/migration-knowledge.md. Files in an ASP.NET Dynamic Data folder are skipped: it is not
/// migrated (QV3008, ADR 0224).
/// </summary>
/// <remarks>
/// Web Forms server-side comments (<c>&lt;%-- --%&gt;</c>) are blanked before view patterns run: what they hold never runs.
/// HTML comments are not: a server control inside one still runs.
/// Three things real code does that a naive count misses, all handled here:
/// uses inside views (.cshtml, .aspx), a <c>using</c> alias for <c>System.Web.HttpContext</c>,
/// and code inside <c>#if</c> blocks, which the parser skips unless the symbol is defined.
/// </remarks>
public sealed partial class LegacyPatternAnalyzer : IAnalyzer
{
    private static readonly string[] ViewPatterns = ["*.cshtml", "*.aspx", "*.ascx", "*.master"];

    /// <summary>
    /// Per-file facts a matcher needs. <see cref="HttpContextNames"/> includes any aliases declared in the file;
    /// <see cref="BinaryFormatterNames"/> holds the variables, fields and parameters that hold a <c>BinaryFormatter</c>;
    /// <see cref="Usings"/> holds the namespaces the file imports (not aliases or <c>using static</c>).
    /// </summary>
    private sealed record FileContext(HashSet<string> HttpContextNames, HashSet<string> BinaryFormatterNames, HashSet<string> Usings);

    /// <summary>
    /// A legacy pattern. <see cref="InCode"/> matches syntax nodes in C# files; <see cref="InViews"/> returns match positions
    /// in view files. When <see cref="Escalates"/> matches anywhere in a project, the finding gets
    /// <see cref="EscalatedSeverity"/> and <see cref="EscalatedAdvice"/> instead. A view match may name a kind
    /// (a server control's tag name); the finding then counts each kind by name.
    /// </summary>
    private sealed record Pattern(
        string RuleId, Severity Severity, string Title, string Noun, string Advice,
        Func<SyntaxNode, FileContext, bool>? InCode = null, Func<string, IEnumerable<(int Position, string? Kind)>>? InViews = null,
        Func<SyntaxNode, FileContext, bool>? Escalates = null, Severity? EscalatedSeverity = null, string? EscalatedAdvice = null);

    private static readonly Pattern[] Patterns =
    [
        new("QV2001", Severity.Medium, "HttpContext.Current → IHttpContextAccessor/DI", "HttpContext.Current",
            "See recipes/httpcontext-current.md.",
            (node, file) => node is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Current" } access
                            && file.HttpContextNames.Contains(access.Expression.ToString()),
            Positions(HttpContextCurrentInView())),
        new("QV2002", Severity.Medium, "JavaScriptSerializer → System.Text.Json or Newtonsoft.Json", "JavaScriptSerializer",
            "It does not exist on modern .NET, and its date and number formats differ from the replacements. See recipes/json-casing-and-dates.md.",
            (node, _) => node is ObjectCreationExpressionSyntax creation
                         && creation.Type.ToString() is "JavaScriptSerializer" or "System.Web.Script.Serialization.JavaScriptSerializer"),
        new("QV2003", Severity.Medium, "Web API action returns string → response format changes", "a Web API action returning string",
            "Web API 2 serializes a returned string through content negotiation (a quoted JSON string, or XML). "
            + "ASP.NET Core writes it as text/plain unless the client asks for JSON. Return a typed result or set the content type explicitly.",
            (node, _) => IsWebApiStringAction(node)),
        new("QV2005", Severity.Medium, "Child actions → view components", "Html.Action/Html.RenderAction",
            "Child actions do not exist on ASP.NET Core, and view components do not run action filters. See recipes/child-actions-to-view-components.md.",
            InViews: Positions(ChildActionInView())),
        new("QV2006", Severity.Low, "Scripts.Render/Styles.Render → script and link tags", "Scripts.Render/Styles.Render",
            "Keep the script order each bundle defined. See recipes/bundling-replacement.md.",
            InViews: Positions(BundleRenderInView())),
        new("QV2007", Severity.Low, "ConfigurationManager → IConfiguration/options", "ConfigurationManager",
            "See recipes/webconfig-to-appsettings.md.",
            (node, _) => node is MemberAccessExpressionSyntax access
                         && access.Expression.ToString() is "ConfigurationManager" or "System.Configuration.ConfigurationManager"
                             or "WebConfigurationManager" or "System.Web.Configuration.WebConfigurationManager"),
        new("QV2008", Severity.Medium, "Controller class without the \"Controller\" suffix → routable on ASP.NET Core",
            "a controller class without the \"Controller\" suffix",
            "MVC 5 and Web API 2 never route to it; ASP.NET Core does, with no error or warning. "
            + "The non-controller codemod marks it [NonController] to keep it unrouted; rename it instead if it should be live. "
            + "See recipes/controller-discovery.md.",
            (node, _) => node is ClassDeclarationSyntax type && ControllerDiscovery.IsUnsuffixedController(type)),
        new("QV2009", Severity.Medium, "BinaryFormatter → removed from the runtime in .NET 9", "BinaryFormatter",
            "It compiles only with SYSLIB0011 suppressed and throws at run time unless the System.Runtime.Serialization.Formatters "
            + "compat package and the EnableUnsafeBinaryFormatterSerialization switch are added. Keep the payload, serialize-only "
            + "(ADR 0014). See recipes/binaryformatter-payloads.md.",
            (node, _) => node is ObjectCreationExpressionSyntax creation && IsBinaryFormatterType(creation.Type),
            Escalates: IsBinaryFormatterDeserialize,
            EscalatedSeverity: Severity.High,
            EscalatedAdvice: "It also deserializes, which can run code chosen by whoever wrote the payload. Remove the "
            + "deserializing code if nothing calls it; if something does, on data that can come from outside, stop and let the "
            + "owner decide (ADR 0014). See recipes/binaryformatter-payloads.md."),
        new("QV2010", Severity.Medium, "Html.ActionLink(text, action, null, attributes) → binds to a different overload",
            "Html.ActionLink with a null third argument",
            "ASP.NET Core binds the call to ActionLink(text, action, controllerName, routeValues): the HTML attributes "
            + "become a query string, with no error or warning. The actionlink-named-arguments codemod names the arguments. "
            + "See recipes/html-helper-overloads.md.",
            (node, _) => node is InvocationExpressionSyntax invocation && ActionLinkNamedArgumentsCodemod.IsAffected(invocation),
            Unnamed(ActionLinkNamedArgumentsCodemod.FindAffectedCalls)),
        new("QV2011", Severity.Medium, "Html.ActionLink(text, action, \"Controller\", x) → a different link on ASP.NET Core",
            "Html.ActionLink with a string third argument and four arguments",
            "MVC 5 has no four-argument overload with a controller name, so it used the string as route values (the "
            + "\"?Length=4\" bug) and the fourth argument as HTML attributes. ASP.NET Core binds the string to controllerName and "
            + "the fourth argument to route values, so the URL and the attributes both change, with no error or warning. "
            + "If a controller was meant, write ActionLink(text, action, \"Controller\", routeValues: null, htmlAttributes: x) and "
            + "expect replay to show the new URL; to keep the legacy URL, name the arguments routeValues:/htmlAttributes:. "
            + "Not rewritten automatically: which one was meant is the owner's call. See recipes/html-helper-overloads.md.",
            (node, _) => node is InvocationExpressionSyntax invocation && ActionLinkNamedArgumentsCodemod.IsControllerNameCall(invocation),
            Unnamed(ActionLinkNamedArgumentsCodemod.FindControllerNameCalls)),
        new("QV2012", Severity.Low, "Web Forms server controls → HTML, tag helpers or partials", "asp: server controls (runat=\"server\")",
            "Each one is rewritten by hand: Label → span, TextBox → input, GridView/Repeater → a loop. "
            + "Content and ContentPlaceHolder are not counted (see master pages). See recipes/webforms-to-razor-pages.md.",
            InViews: Kinds(ServerControlInView())),
        new("QV2013", Severity.Medium, "ViewState in code → state carried across postbacks is lost", "ViewState[...]",
            "Razor Pages has no ViewState: a value the page stored there and read back on postback must be reloaded or "
            + "posted. Read-only fields restored from ViewState become client-editable if it is not. "
            + "See recipes/webforms-to-razor-pages.md.",
            (node, _) => node is ElementAccessExpressionSyntax access && IsViewState(access.Expression),
            Positions(ViewStateInView())),
        new("QV2014", Severity.High, "UpdatePanel partial postbacks → no ASP.NET Core equivalent", "asp:UpdatePanel",
            "Each panel re-ran the whole page on the server and swapped part of its HTML through ScriptManager's client "
            + "script. The rewrite needs a handler that returns a partial and script that fetches it. "
            + "No recipe covers this yet.",
            InViews: Positions(UpdatePanelInView())),
        new("QV2015", Severity.High, "Data-source controls → queries move into code", "data-source controls",
            "SqlDataSource, ObjectDataSource, EntityDataSource and the others bind data, run queries and save edits "
            + "from markup. Each becomes page-model code; paging, sorting and updates through them must be rebuilt. "
            + "No recipe covers this yet.",
            InViews: Positions(DataSourceInView())),
        new("QV2016", Severity.Medium, "Registry access → Windows only on modern .NET", "the Windows registry",
            "Microsoft.Win32.Registry is in the .NET 10 framework but works only on Windows: elsewhere Registry.LocalMachine "
            + "and the other root keys are null (a NullReferenceException later) and Registry.GetValue throws "
            + "PlatformNotSupportedException. Settings read from the registry move to configuration (appsettings.json or "
            + "environment variables) for Linux hosting; to stay on Windows, target net10.0-windows so CA1416 does not warn.",
            (node, _) => IsRegistryAccess(node)),
        new("QV2017", Severity.Low, "Event log → ILogger", "the Windows event log",
            "EventLog needs the System.Diagnostics.EventLog package on modern .NET and throws PlatformNotSupportedException "
            + "off Windows. Write through ILogger instead; on Windows, the Microsoft.Extensions.Logging.EventLog provider "
            + "keeps the entries in the event log. Event sources an installer created must still exist on the new server.",
            (node, _) => IsEventLogUse(node)),
        new("QV2018", Severity.Medium, "WMI (System.Management) → Windows only", "WMI (System.Management)",
            "System.Management needs its package on modern .NET and throws PlatformNotSupportedException off Windows. "
            + "Replace each query with the API that answers it (Process, DriveInfo, Environment, NetworkInterface) for "
            + "Linux hosting; to stay on Windows, add the package and target net10.0-windows.",
            (node, _) => node is ObjectCreationExpressionSyntax creation && IsWmiType(creation.Type)),
        new("QV2019", Severity.Medium, "COM interop in code → Windows only", "COM interop",
            "COM works on modern .NET on Windows only, and the COM component must be installed on the new server with the "
            + "same bitness as the app. Off Windows, Type.GetTypeFromProgID returns null and Marshal's COM calls throw "
            + "PlatformNotSupportedException. Replace the component, or keep the app on Windows.",
            (node, _) => IsComInteropUse(node)),
        new("QV2020", Severity.High, "WCF service hosting in code → CoreWCF, or gRPC/REST", "ServiceHost/WebServiceHost",
            "ServiceHost does not exist on modern .NET (CS0234). CoreWCF, \"a port of the service side of WCF\", can host the "
            + "same contracts on ASP.NET Core; gRPC or an HTTP API is the alternative when every caller can change. "
            + "No recipe covers this yet.",
            (node, file) => node is ObjectCreationExpressionSyntax creation
                            && (IsImported(creation.Type, file, "System.ServiceModel", "ServiceHost")
                                || IsImported(creation.Type, file, "System.ServiceModel.Web", "WebServiceHost"))),
        new("QV2021", Severity.High, ".NET Remoting → gRPC, an HTTP API or named pipes", ".NET Remoting",
            "Remoting does not exist on modern .NET (CS0234). Cross-process calls move to gRPC, an HTTP API or named pipes, "
            + "and both ends change. No recipe covers this yet.",
            (node, _) => node is MemberAccessExpressionSyntax access
                         && access.Expression.ToString() is "RemotingConfiguration" or "RemotingServices" or "ChannelServices"
                             or "System.Runtime.Remoting.RemotingConfiguration" or "System.Runtime.Remoting.RemotingServices"
                             or "System.Runtime.Remoting.Channels.ChannelServices"),
        new("QV2022", Severity.High, "AppDomain.CreateDomain → AssemblyLoadContext or a separate process", "AppDomain.CreateDomain",
            "Secondary AppDomains throw PlatformNotSupportedException on modern .NET. A collectible AssemblyLoadContext can "
            + "load and unload plugins but isolates nothing else; a separate process isolates crashes and permissions.",
            (node, _) => node is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "CreateDomain" } access
                         && access.Expression.ToString() is "AppDomain" or "System.AppDomain"),
        new("QV2023", Severity.Medium, "MSMQ (System.Messaging) → MSMQ.Messaging on Windows, or another queue", "MSMQ (System.Messaging)",
            "System.Messaging does not exist on modern .NET (CS0234). The MSMQ.Messaging package (netstandard2.0) describes "
            + "itself as \"a drop in replacement for System.Messaging\"; it still needs MSMQ, which only Windows has. "
            + "For Linux hosting, move to another queue.",
            (node, file) => node switch
            {
                ObjectCreationExpressionSyntax creation => IsImported(creation.Type, file, "System.Messaging", "MessageQueue"),
                MemberAccessExpressionSyntax access => IsImported(access.Expression, file, "System.Messaging", "MessageQueue"),
                _ => false,
            }),
        new("QV2024", Severity.High, "Windows Workflow Foundation → rewrite, or the unofficial CoreWF port", "Windows Workflow Foundation",
            "System.Activities does not exist on modern .NET (CS0234). UiPath.Workflow describes itself as an \"unofficial port "
            + "of the Windows Workflow Foundation (WF) to .NET 6\"; otherwise each workflow is rewritten as code. "
            + "No recipe covers this yet.",
            (node, file) => IsWorkflowUse(node, file)),
        new("QV2025", Severity.Medium, "UNC paths (\\\\server\\share) → Windows file shares", "UNC path literals",
            "Off Windows a UNC path is not a share: it is a relative file name with backslashes in it, so writing to "
            + "\\\\server\\share\\file.csv silently creates a local file of that name (checked on macOS, .NET 10). On Linux, "
            + "mount the share and use a configured path; on Windows the path still works, but the new app's identity needs "
            + "access to the share. Findings name no server or share.",
            (node, _) => IsUncPathLiteral(node)),
    ];

    public string Name => "legacy-patterns";

    public void Analyze(AnalysisContext context)
    {
        foreach (var project in context.Projects.Where(p => p.Language == "C#"))
        {
            var projectDir = Path.GetDirectoryName(context.Absolute(project.Path))!;
            var counts = new int[Patterns.Length];
            var escalated = new bool[Patterns.Length];
            var firstLocations = new string?[Patterns.Length];

            // An ASP.NET Dynamic Data folder is not migrated (QV3008, ADR 0224): its code and templates aren't counted here.
            var dynamicData = DynamicDataFolders.Find(context.EnumerateFiles(projectDir, "*.aspx").Concat(context.EnumerateFiles(projectDir, "*.ascx"))
                .Select(f => Path.GetRelativePath(projectDir, f)));
            bool Migrated(string file) => !DynamicDataFolders.Contains(dynamicData, Path.GetRelativePath(projectDir, file));

            foreach (var file in context.EnumerateFiles(projectDir, "*.cs").Where(Migrated).Order(StringComparer.Ordinal))
            {
                var text = File.ReadAllText(file);
                var (matches, escalations) = MatchCode(text, file);
                foreach (var (index, position) in matches)
                {
                    counts[index]++;
                    firstLocations[index] ??= $"{context.Relative(file)}:{LineOf(text, position)}";
                }

                foreach (var index in escalations)
                {
                    escalated[index] = true;
                }
            }

            var kinds = new Dictionary<string, int>?[Patterns.Length];
            var views = ViewPatterns.SelectMany(p => context.EnumerateFiles(projectDir, p)).Where(Migrated).Order(StringComparer.Ordinal);
            foreach (var file in views)
            {
                var text = BlankServerComments(File.ReadAllText(file));
                for (var i = 0; i < Patterns.Length; i++)
                {
                    foreach (var (position, kind) in Patterns[i].InViews?.Invoke(text) ?? [])
                    {
                        counts[i]++;
                        firstLocations[i] ??= $"{context.Relative(file)}:{LineOf(text, position)}";
                        if (kind is not null)
                        {
                            kinds[i] ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // asp:textbox is asp:TextBox; the first spelling seen names it
                            kinds[i]![kind] = kinds[i]!.GetValueOrDefault(kind) + 1;
                        }
                    }
                }
            }

            for (var i = 0; i < Patterns.Length; i++)
            {
                if (counts[i] > 0)
                {
                    var pattern = Patterns[i];
                    var escalate = escalated[i] && pattern.EscalatedSeverity is not null;
                    context.Findings.Add(new Finding(
                        pattern.RuleId, escalate ? pattern.EscalatedSeverity!.Value : pattern.Severity, pattern.Title,
                        $"{counts[i]} use(s) of {pattern.Noun}.{KindList(kinds[i])} {(escalate ? pattern.EscalatedAdvice : pattern.Advice)}",
                        project.Path, firstLocations[i], counts[i]));
                }
            }
        }
    }

    /// <summary>
    /// Distinct matches in one C# file as (pattern index, position), in source order.
    /// The file is parsed once per <c>#if</c> symbol so that code in conditional blocks is seen;
    /// a match found in several parses is counted once, by position. Also returns the patterns that escalate in this file.
    /// </summary>
    private static (IEnumerable<(int Pattern, int Position)> Matches, IEnumerable<int> Escalations) MatchCode(string text, string path)
    {
        var found = new SortedSet<(int Position, int Pattern)>();
        var escalations = new HashSet<int>();
        foreach (var symbols in SymbolSets(text))
        {
            var options = CSharpParseOptions.Default.WithPreprocessorSymbols(symbols);
            var root = CSharpSyntaxTree.ParseText(text, options, path).GetRoot();

            var names = new HashSet<string>(StringComparer.Ordinal) { "HttpContext", "System.Web.HttpContext" };
            foreach (var alias in root.DescendantNodes().OfType<UsingDirectiveSyntax>())
            {
                if (alias.Alias is not null && alias.Name?.ToString() is "System.Web.HttpContext" or "HttpContext")
                {
                    names.Add(alias.Alias.Name.Identifier.ValueText);
                }
            }

            var usings = root.DescendantNodes().OfType<UsingDirectiveSyntax>()
                .Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None) && u.Name is not null)
                .Select(u => u.Name!.ToString())
                .ToHashSet(StringComparer.Ordinal);
            var file = new FileContext(names, BinaryFormatterNames(root), usings);
            foreach (var node in root.DescendantNodes())
            {
                for (var i = 0; i < Patterns.Length; i++)
                {
                    if (Patterns[i].InCode?.Invoke(node, file) == true)
                    {
                        found.Add((node.SpanStart, i));
                    }

                    if (Patterns[i].Escalates?.Invoke(node, file) == true)
                    {
                        escalations.Add(i);
                    }
                }
            }
        }

        return (found.Select(f => (f.Pattern, f.Position)), escalations);
    }

    /// <summary>No symbols, each <c>#if</c>/<c>#elif</c> symbol on its own, and all of them together.</summary>
    private static List<string[]> SymbolSets(string text)
    {
        var sets = new List<string[]> { Array.Empty<string>() };
        if (!text.Contains("#if", StringComparison.Ordinal))
        {
            return sets;
        }

        var symbols = DirectiveLine().Matches(text)
            .SelectMany(line => Identifier().Matches(line.Groups["condition"].Value))
            .Select(m => m.Value)
            .Where(s => s is not ("true" or "false"))
            .Distinct(StringComparer.Ordinal)
            .Take(8)
            .ToArray();

        sets.AddRange(symbols.Select(s => new[] { s }));
        if (symbols.Length > 1)
        {
            sets.Add(symbols);
        }

        return sets;
    }

    /// <summary>A public method returning <c>string</c> or <c>Task&lt;string&gt;</c> in a class that derives from <c>ApiController</c>.</summary>
    private static bool IsWebApiStringAction(SyntaxNode node) =>
        node is MethodDeclarationSyntax method
        && method.Modifiers.Any(SyntaxKind.PublicKeyword)
        && !method.Modifiers.Any(SyntaxKind.StaticKeyword)
        && method.ReturnType.ToString().Replace(" ", "", StringComparison.Ordinal) is "string" or "String" or "Task<string>" or "Task<String>"
        && method.Parent is ClassDeclarationSyntax { BaseList: { } bases }
        && bases.Types.Any(t => t.Type.ToString() is "ApiController" or "System.Web.Http.ApiController");

    private static bool IsBinaryFormatterType(TypeSyntax type) =>
        type.ToString() is "BinaryFormatter" or "System.Runtime.Serialization.Formatters.Binary.BinaryFormatter";

    /// <summary>
    /// Names that hold a <c>BinaryFormatter</c> in this file: variables, fields and parameters declared with that type,
    /// and any variable or field initialized with <c>new BinaryFormatter()</c> (so <c>var</c> and <c>IFormatter</c> count).
    /// </summary>
    private static HashSet<string> BinaryFormatterNames(SyntaxNode root)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (!root.ToFullString().Contains("BinaryFormatter", StringComparison.Ordinal))
        {
            return names;
        }

        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case VariableDeclarationSyntax declaration:
                    foreach (var variable in declaration.Variables)
                    {
                        if (IsBinaryFormatterType(declaration.Type)
                            || variable.Initializer?.Value is ObjectCreationExpressionSyntax creation && IsBinaryFormatterType(creation.Type))
                        {
                            names.Add(variable.Identifier.ValueText);
                        }
                    }

                    break;
                case ParameterSyntax { Type: { } type } parameter when IsBinaryFormatterType(type):
                    names.Add(parameter.Identifier.ValueText);
                    break;
                case PropertyDeclarationSyntax property when IsBinaryFormatterType(property.Type):
                    names.Add(property.Identifier.ValueText);
                    break;
            }
        }

        return names;
    }

    /// <summary><c>formatter.Deserialize(...)</c> (or <c>UnsafeDeserialize</c>) on a known formatter, or on <c>new BinaryFormatter()</c>.</summary>
    private static bool IsBinaryFormatterDeserialize(SyntaxNode node, FileContext file) =>
        node is InvocationExpressionSyntax
        {
            Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Deserialize" or "UnsafeDeserialize" } access,
        }
        && access.Expression switch
        {
            IdentifierNameSyntax name => file.BinaryFormatterNames.Contains(name.Identifier.ValueText),
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } member => file.BinaryFormatterNames.Contains(member.Name.Identifier.ValueText),
            ObjectCreationExpressionSyntax creation => IsBinaryFormatterType(creation.Type),
            ParenthesizedExpressionSyntax { Expression: ObjectCreationExpressionSyntax creation } => IsBinaryFormatterType(creation.Type),
            _ => false,
        };

    /// <summary>
    /// <c>Registry.LocalMachine</c> and the other root keys, <c>Registry.GetValue/SetValue</c>, and
    /// <c>RegistryKey.OpenBaseKey/OpenRemoteBaseKey/FromHandle</c>. Specific members only: StructureMap and Lamar have a
    /// <c>Registry</c> base class for container setup, and deriving from it is not registry access.
    /// </summary>
    private static bool IsRegistryAccess(SyntaxNode node) =>
        node is MemberAccessExpressionSyntax access
        && ((access.Expression.ToString() is "Registry" or "Microsoft.Win32.Registry"
                && access.Name.Identifier.ValueText is "LocalMachine" or "CurrentUser" or "ClassesRoot" or "Users"
                    or "CurrentConfig" or "PerformanceData" or "GetValue" or "SetValue")
            || (access.Expression.ToString() is "RegistryKey" or "Microsoft.Win32.RegistryKey"
                && access.Name.Identifier.ValueText is "OpenBaseKey" or "OpenRemoteBaseKey" or "FromHandle"));

    /// <summary><c>new EventLog(...)</c> and <c>EventLog.WriteEntry</c>, <c>SourceExists</c>, <c>CreateEventSource</c> and the other statics.</summary>
    private static bool IsEventLogUse(SyntaxNode node) => node switch
    {
        ObjectCreationExpressionSyntax creation => creation.Type.ToString() is "EventLog" or "System.Diagnostics.EventLog",
        MemberAccessExpressionSyntax access =>
            access.Expression.ToString() is "EventLog" or "System.Diagnostics.EventLog"
            && access.Name.Identifier.ValueText is "WriteEntry" or "WriteEvent" or "SourceExists" or "CreateEventSource"
                or "DeleteEventSource" or "Exists" or "Delete" or "GetEventLogs" or "LogNameFromSourceName",
        _ => false,
    };

    private static bool IsWmiType(TypeSyntax type)
    {
        var name = type.ToString();
        if (name.StartsWith("System.Management.", StringComparison.Ordinal))
        {
            name = name["System.Management.".Length..];
        }

        return name is "ManagementObjectSearcher" or "ManagementObject" or "ManagementClass" or "ManagementScope"
            or "ManagementEventWatcher";
    }

    /// <summary>
    /// <c>[ComImport]</c>, <c>Type.GetTypeFromProgID/GetTypeFromCLSID</c> and <c>Marshal.ReleaseComObject/FinalReleaseComObject</c>.
    /// </summary>
    private static bool IsComInteropUse(SyntaxNode node) => node switch
    {
        AttributeSyntax attribute => attribute.Name.ToString() is "ComImport" or "ComImportAttribute"
            or "System.Runtime.InteropServices.ComImport" or "System.Runtime.InteropServices.ComImportAttribute",
        MemberAccessExpressionSyntax access =>
            (access.Expression.ToString() is "Type" or "System.Type"
                && access.Name.Identifier.ValueText is "GetTypeFromProgID" or "GetTypeFromCLSID")
            || (access.Expression.ToString() is "Marshal" or "System.Runtime.InteropServices.Marshal"
                && access.Name.Identifier.ValueText is "ReleaseComObject" or "FinalReleaseComObject"),
        _ => false,
    };

    /// <summary>
    /// <paramref name="name"/> written in full (<c>System.Messaging.MessageQueue</c>), or bare in a file that imports
    /// <paramref name="ns"/>. Gates names that apps also use for their own types, such as NuGet Gallery's
    /// <c>MessageQueue</c>. Global usings declared in another file are not seen.
    /// </summary>
    private static bool IsImported(SyntaxNode type, FileContext file, string ns, string name)
    {
        var text = type.ToString();
        var typeArguments = text.IndexOf('<', StringComparison.Ordinal);
        text = typeArguments < 0 ? text : text[..typeArguments].TrimEnd(); // CodeActivity<T> is CodeActivity
        return text == $"{ns}.{name}" || (text == name && file.Usings.Contains(ns));
    }

    /// <summary>
    /// <c>WorkflowInvoker</c>, <c>WorkflowApplication</c> and <c>WorkflowServiceHost</c> created or called, and classes
    /// deriving from <c>CodeActivity</c>, <c>AsyncCodeActivity</c> or <c>NativeActivity</c>, from <c>System.Activities</c>
    /// (or <c>System.ServiceModel.Activities</c> for the service host).
    /// </summary>
    private static bool IsWorkflowUse(SyntaxNode node, FileContext file)
    {
        static bool IsRunner(SyntaxNode type, FileContext file) =>
            IsImported(type, file, "System.Activities", "WorkflowInvoker")
            || IsImported(type, file, "System.Activities", "WorkflowApplication")
            || IsImported(type, file, "System.ServiceModel.Activities", "WorkflowServiceHost");

        return node switch
        {
            ObjectCreationExpressionSyntax creation => IsRunner(creation.Type, file),
            MemberAccessExpressionSyntax access => IsRunner(access.Expression, file),
            ClassDeclarationSyntax { BaseList: { } bases } => bases.Types.Any(t =>
                IsImported(t.Type, file, "System.Activities", "CodeActivity")
                || IsImported(t.Type, file, "System.Activities", "AsyncCodeActivity")
                || IsImported(t.Type, file, "System.Activities", "NativeActivity")),
            _ => false,
        };
    }

    /// <summary>
    /// A string literal whose value starts with <c>\\server\share</c>: regular, verbatim, or the first text of an
    /// interpolated string. Device paths (<c>\\.\</c>, <c>\\?\</c>) are not shares and are left alone, and so is a
    /// literal that is only backslashes (an escape such as <c>Replace("\\", "\\\\")</c>).
    /// </summary>
    private static bool IsUncPathLiteral(SyntaxNode node) => node switch
    {
        LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression) =>
            UncPathStart().IsMatch(literal.Token.ValueText),
        InterpolatedStringExpressionSyntax { Contents: [InterpolatedStringTextSyntax first, ..] } =>
            UncPathStart().IsMatch(first.TextToken.ValueText),
        _ => false,
    };

    /// <summary><c>ViewState</c>, <c>this.ViewState</c> or <c>Page.ViewState</c>.</summary>
    private static bool IsViewState(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax name => name.Identifier.ValueText == "ViewState",
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText == "ViewState",
        _ => false,
    };

    private static Func<string, IEnumerable<(int, string?)>> Positions(Regex regex) =>
        text => regex.Matches(text).Select(m => (m.Index, (string?)null));

    private static Func<string, IEnumerable<(int, string?)>> Unnamed(Func<string, IEnumerable<int>> positions) =>
        text => positions(text).Select(p => (p, (string?)null));

    /// <summary>Matches whose <c>kind</c> group names what was matched, such as a server control's tag name.</summary>
    private static Func<string, IEnumerable<(int, string?)>> Kinds(Regex regex) =>
        text => regex.Matches(text).Select(m => (m.Index, (string?)m.Groups["kind"].Value));

    /// <summary>" By kind: GridView 2, Label 5." with the most used first, or nothing.</summary>
    private static string KindList(Dictionary<string, int>? kinds) =>
        kinds is null
            ? ""
            : " By kind: " + string.Join(", ", kinds.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.Ordinal)
                .Select(k => $"{k.Key} {k.Value}")) + ".";

    /// <summary>Replaces each <c>&lt;%-- --%&gt;</c> comment with spaces, keeping line breaks so line numbers stay right.</summary>
    private static string BlankServerComments(string text) =>
        !text.Contains("<%--", StringComparison.Ordinal)
            ? text
            : ServerComment().Replace(text, m => new string([.. m.Value.Select(c => c is '\r' or '\n' ? c : ' ')]));

    private static int LineOf(string text, int position) =>
        text.AsSpan(0, position).Count('\n') + 1;

    [GeneratedRegex(@"\bHttpContext\.Current\b")]
    private static partial Regex HttpContextCurrentInView();

    [GeneratedRegex(@"\bHtml\.(Render)?Action\(")]
    private static partial Regex ChildActionInView();

    [GeneratedRegex(@"\b(Scripts|Styles)\.Render\(")]
    private static partial Regex BundleRenderInView();

    // A server control is an asp: tag with runat="server". Child elements without it (BoundField, ListItem, Parameter,
    // ScriptReference) are its settings, not controls. Quoted attribute values may hold '>' (Text='<%# Eval("X") %>').
    // Content and ContentPlaceHolder are master-page plumbing, not controls to rewrite (QV3005 counts master pages).
    [GeneratedRegex(
        @"<asp:(?<kind>(?!(Content|ContentPlaceHolder)\b)[A-Za-z]\w*)\b(?:[^>""']|""[^""]*""|'[^']*')*?\brunat\s*=\s*[""']?server\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex ServerControlInView();

    [GeneratedRegex(@"\bViewState\s*\[")]
    private static partial Regex ViewStateInView();

    [GeneratedRegex(@"<asp:UpdatePanel\b", RegexOptions.IgnoreCase)]
    private static partial Regex UpdatePanelInView();

    [GeneratedRegex(@"<asp:(Sql|Object|Entity|Linq|Xml|Access|SiteMap)DataSource\b", RegexOptions.IgnoreCase)]
    private static partial Regex DataSourceInView();

    // \\server\share: a server name (not '.' or '?', which are device paths), then a share name.
    [GeneratedRegex(@"^\\\\[A-Za-z0-9_-][A-Za-z0-9_.-]*\\[^\\\s]")]
    private static partial Regex UncPathStart();

    [GeneratedRegex(@"<%--.*?--%>", RegexOptions.Singleline)]
    private static partial Regex ServerComment();

    [GeneratedRegex(@"^[ \t]*#[ \t]*(if|elif)\b(?<condition>.*)$", RegexOptions.Multiline)]
    private static partial Regex DirectiveLine();

    [GeneratedRegex(@"[A-Za-z_]\w*")]
    private static partial Regex Identifier();
}
