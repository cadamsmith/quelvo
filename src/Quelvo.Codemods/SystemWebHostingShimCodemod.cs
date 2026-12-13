using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Gives a project that registers objects with <c>HostingEnvironment</c>, or queues background work on it, a
/// System.Web-shaped <c>HostingEnvironment</c> and <c>IRegisteredObject</c> that stop at shutdown as IIS stopped them
/// (ADR 0211).
/// </summary>
/// <remarks>
/// <para>The project gets <c>SystemWebHosting.cs</c> in <c>{RootNamespace}.SystemWebHosting</c>, with
/// <c>IRegisteredObject</c> and a <c>HostingEnvironment</c> that has <c>RegisterObject</c>, <c>UnregisterObject</c>,
/// both <c>QueueBackgroundWorkItem</c> overloads and <c>InitiateShutdown</c>. In a file that uses them,
/// <c>using System.Web.Hosting;</c> becomes a using of that namespace, and <c>System.Web.Hosting.</c> before
/// either type becomes <c>global::{RootNamespace}.SystemWebHosting.</c>. Other <c>HostingEnvironment</c> members
/// (<c>MapPath</c> and the paths) are <c>hosting-environment-static-accessor</c>'s, which runs first.</para>
/// <para>At shutdown, IIS called every registered object's <c>Stop(false)</c>, waited while any stayed registered,
/// then called <c>Stop(true)</c> on the rest; background work saw its token cancelled and was waited for. The shim
/// does the same from <c>ApplicationStopping</c>. Each project gets its own copy, but every copy keeps its objects in
/// one registry in the app domain's data, so one <c>Configure</c> call stops them all. A <c>Program.cs</c> written by
/// <c>global-asax-program</c> gets the call after <c>Build()</c>; other projects get a note with the line.</para>
/// <para>Accepted differences: the wait is 30 seconds by default, ASP.NET Core's shutdown timeout, not IIS's 90
/// (<c>ShutdownTimeout</c> can be set); an app that never calls <c>Configure</c> runs background work but never stops
/// its objects. Test projects are left, as <c>httpexception-shim</c> leaves them: a copy of their own would compile a
/// cast to the library's <c>IRegisteredObject</c> that fails at run time. A project that already has the namespace is
/// left.</para>
/// </remarks>
public sealed partial class SystemWebHostingShimCodemod : IProjectCodemod
{
    private const string OldNamespace = "System.Web.Hosting";
    private const string Folder = "SystemWebHosting";
    private const string Marker = "(ADR 0211)";

    private static readonly HashSet<string> Members = new(StringComparer.Ordinal)
    {
        "RegisterObject", "UnregisterObject", "QueueBackgroundWorkItem", "InitiateShutdown",
    };

    public string Name => "system-web-hosting-shim";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal)
        && !TestPackage().IsMatch(project.ProjectText)
        && project.Files.Any(f => IsSource(f.Key) && Mentions(f.Value));

    private static bool Mentions(string content) =>
        content.Contains("IRegisteredObject", StringComparison.Ordinal) || content.Contains("HostingEnvironment", StringComparison.Ordinal);

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var rootNamespace = ConfigurationStaticAccessorCodemod.RootNamespace(project);
        var shimNamespace = $"{rootNamespace}.{Folder}";
        var shimPath = ConfigurationStaticAccessorCodemod.Folder(project) + Folder + ".cs";
        if (project.Files.Any(f => IsSource(f.Key) && f.Key != shimPath && f.Value.Contains($"namespace {shimNamespace}", StringComparison.Ordinal))
            || (project.Files.TryGetValue(shimPath, out var existing) && !existing.Contains(Marker, StringComparison.Ordinal)))
        {
            return ProjectChanges.None;
        }

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        string? newline = null;
        foreach (var (path, content) in project.Files.Where(f => IsSource(f.Key) && f.Key != shimPath && Mentions(f.Value))
                     .OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var root = CSharpSyntaxTree.ParseText(content).GetRoot();
            if (!UsesShim(root))
            {
                continue;
            }

            var edits = new List<(TextSpan Span, string Text)>();
            foreach (var directive in root.DescendantNodes().OfType<UsingDirectiveSyntax>()
                         .Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None) && u.Name?.ToString() == OldNamespace))
            {
                edits.Add((directive.Name!.Span, shimNamespace));
            }

            foreach (var qualified in root.DescendantNodes().OfType<QualifiedNameSyntax>().Cast<SyntaxNode>()
                         .Concat(root.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
                         .Where(n => IsOldNamespace(n) && n.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null
                                     && n.Parent switch
                                     {
                                         QualifiedNameSyntax q => q.Right.Identifier.ValueText is "HostingEnvironment" or "IRegisteredObject",
                                         MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText is "HostingEnvironment" or "IRegisteredObject",
                                         _ => false,
                                     }))
            {
                edits.Add((qualified.Span, $"global::{shimNamespace}"));
            }

            if (edits.Count == 0)
            {
                continue;
            }

            newline ??= ConstructorInjection.NewlineOf(content);
            files[path] = ConstructorInjection.ApplyEdits(content, edits);
        }

        if (files.Count == 0)
        {
            return ProjectChanges.None;
        }

        var notes = new List<string>();
        if (existing is null)
        {
            files[shimPath] = ShimText(shimNamespace, newline!);
            var setup = $"global::{shimNamespace}.HostingEnvironment.Configure(app.Lifetime.ApplicationStopping, app.Lifetime.StopApplication);";
            var programPath = ConfigurationStaticAccessorCodemod.Folder(project) + "Program.cs";
            if (project.Files.TryGetValue(programPath, out var program) && program.StartsWith(GlobalAsaxProgramCodemod.Header, StringComparison.Ordinal)
                && ConfigurationStaticAccessorCodemod.BuildLine().Match(program) is { Success: true } build)
            {
                var programNewline = ConstructorInjection.NewlineOf(program);
                files[programPath] = program[..(build.Index + build.Length)] + programNewline
                                     + "// Registered objects and background work stop with the app, as under IIS (ADR 0211)."
                                     + programNewline + setup + program[(build.Index + build.Length)..];
            }
            else
            {
                notes.Add($"{project.ProjectFile}: HostingEnvironment's registered objects and background work go through {shimNamespace} now "
                          + $"(ADR 0211). The app that runs this code adds, right after builder.Build(), once for every project: {setup}");
            }
        }

        return new ProjectChanges(files, notes);
    }

    /// <summary>The file names <c>IRegisteredObject</c>, or calls one of the shim's members on <c>HostingEnvironment</c>.</summary>
    private static bool UsesShim(SyntaxNode root) =>
        root.DescendantNodes().OfType<IdentifierNameSyntax>().Any(n => n.Identifier.ValueText == "IRegisteredObject")
        || root.DescendantNodes().OfType<MemberAccessExpressionSyntax>().Any(a => Members.Contains(a.Name.Identifier.ValueText) && a.Expression switch
        {
            IdentifierNameSyntax name => name.Identifier.ValueText == "HostingEnvironment",
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText == "HostingEnvironment" && IsOldNamespace(member.Expression),
            _ => false,
        });

    /// <summary><c>System.Web.Hosting</c>, with or without <c>global::</c>.</summary>
    private static bool IsOldNamespace(SyntaxNode node) =>
        node is NameSyntax or MemberAccessExpressionSyntax && node.ToString().Replace("global::", "", StringComparison.Ordinal) == OldNamespace;

    private static string ShimText(string shimNamespace, string newline)
    {
        string[] lines =
        [
            "#nullable disable",
            "",
            "using System;",
            "using System.Collections.Concurrent;",
            "using System.Collections.Generic;",
            "using System.Diagnostics;",
            "using System.Threading;",
            "using System.Threading.Tasks;",
            "",
            $"namespace {shimNamespace}",
            "{",
            $"    /// <summary>Was System.Web.Hosting.IRegisteredObject {Marker}: an object HostingEnvironment stops at shutdown.</summary>",
            "    public interface IRegisteredObject",
            "    {",
            "        void Stop(bool immediate);",
            "    }",
            "",
            "    /// <summary>",
            $"    /// Was System.Web.Hosting.HostingEnvironment's registered objects and background work {Marker}. At shutdown,",
            "    /// as under IIS: Stop(false) on every registered object, a wait of up to ShutdownTimeout while any stay registered,",
            "    /// then Stop(true) on the rest. Background work sees its token cancelled and is waited for. Every project's",
            "    /// copy keeps its objects in one registry, so call Configure once, in Program.cs:",
            $"    /// global::{shimNamespace}.HostingEnvironment.Configure(app.Lifetime.ApplicationStopping, app.Lifetime.StopApplication);",
            "    /// </summary>",
            "    public static class HostingEnvironment",
            "    {",
            "        private const string ObjectsKey = \"SystemWebHosting.Objects\";",
            "        private const string StoppingKey = \"SystemWebHosting.Stopping\";",
            "        private const string StopApplicationKey = \"SystemWebHosting.StopApplication\";",
            "",
            "        /// <summary>How long shutdown waits for objects to unregister: ASP.NET Core's 30 seconds by default (IIS waited 90).</summary>",
            "        public static TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(30);",
            "",
            "        private static ConcurrentDictionary<object, Action<bool>> Objects =>",
            "            Shared(ObjectsKey, () => new ConcurrentDictionary<object, Action<bool>>(ReferenceEqualityComparer.Instance));",
            "",
            "        private static CancellationTokenSource Stopping => Shared(StoppingKey, () => new CancellationTokenSource());",
            "",
            "        /// <summary>Stops registered objects and background work when the app stops. Later calls do nothing.</summary>",
            "        public static void Configure(CancellationToken applicationStopping, Action stopApplication)",
            "        {",
            "            if (stopApplication == null)",
            "            {",
            "                throw new ArgumentNullException(nameof(stopApplication));",
            "            }",
            "",
            "            lock (AppDomain.CurrentDomain)",
            "            {",
            "                if (AppDomain.CurrentDomain.GetData(StopApplicationKey) != null)",
            "                {",
            "                    return;",
            "                }",
            "",
            "                AppDomain.CurrentDomain.SetData(StopApplicationKey, stopApplication);",
            "            }",
            "",
            "            applicationStopping.Register(StopAll);",
            "        }",
            "",
            "        public static void RegisterObject(IRegisteredObject obj)",
            "        {",
            "            if (obj == null)",
            "            {",
            "                throw new ArgumentNullException(nameof(obj));",
            "            }",
            "",
            "            Objects[obj] = obj.Stop;",
            "        }",
            "",
            "        public static void UnregisterObject(IRegisteredObject obj)",
            "        {",
            "            if (obj == null)",
            "            {",
            "                throw new ArgumentNullException(nameof(obj));",
            "            }",
            "",
            "            Objects.TryRemove(obj, out _);",
            "        }",
            "",
            "        public static void QueueBackgroundWorkItem(Action<CancellationToken> workItem)",
            "        {",
            "            if (workItem == null)",
            "            {",
            "                throw new ArgumentNullException(nameof(workItem));",
            "            }",
            "",
            "            QueueBackgroundWorkItem(token =>",
            "            {",
            "                workItem(token);",
            "                return Task.CompletedTask;",
            "            });",
            "        }",
            "",
            "        /// <summary>Runs the work on the thread pool. As under IIS, work queued once shutdown has begun is dropped.</summary>",
            "        public static void QueueBackgroundWorkItem(Func<CancellationToken, Task> workItem)",
            "        {",
            "            if (workItem == null)",
            "            {",
            "                throw new ArgumentNullException(nameof(workItem));",
            "            }",
            "",
            "            var stopping = Stopping;",
            "            if (stopping.IsCancellationRequested)",
            "            {",
            "                return;",
            "            }",
            "",
            "            var key = new object();",
            "            var objects = Objects;",
            "            objects[key] = immediate =>",
            "            {",
            "                if (immediate)",
            "                {",
            "                    objects.TryRemove(key, out _);",
            "                }",
            "            };",
            "            Task.Run(async () =>",
            "            {",
            "                try",
            "                {",
            "                    await workItem(stopping.Token).ConfigureAwait(false);",
            "                }",
            "                catch (Exception ex)",
            "                {",
            "                    // IIS reported what a work item threw and kept the app running.",
            "                    Trace.TraceError(ex.ToString());",
            "                }",
            "                finally",
            "                {",
            "                    objects.TryRemove(key, out _);",
            "                }",
            "            });",
            "        }",
            "",
            "        /// <summary>Was a recycle: asks the app to stop. Does nothing before Configure.</summary>",
            "        public static void InitiateShutdown()",
            "        {",
            "            (AppDomain.CurrentDomain.GetData(StopApplicationKey) as Action)?.Invoke();",
            "        }",
            "",
            "        private static void StopAll()",
            "        {",
            "            Stopping.Cancel();",
            "            var objects = Objects;",
            "            foreach (var stop in objects.ToArray())",
            "            {",
            "                Stop(stop.Value, false);",
            "            }",
            "",
            "            var deadline = DateTime.UtcNow + ShutdownTimeout;",
            "            while (!objects.IsEmpty && DateTime.UtcNow < deadline)",
            "            {",
            "                Thread.Sleep(100);",
            "            }",
            "",
            "            foreach (var stop in objects.ToArray())",
            "            {",
            "                Stop(stop.Value, true);",
            "                objects.TryRemove(stop.Key, out _);",
            "            }",
            "        }",
            "",
            "        private static void Stop(Action<bool> stop, bool immediate)",
            "        {",
            "            try",
            "            {",
            "                stop(immediate);",
            "            }",
            "            catch (Exception ex)",
            "            {",
            "                Trace.TraceError(ex.ToString());",
            "            }",
            "        }",
            "",
            "        private static T Shared<T>(string key, Func<T> create)",
            "            where T : class",
            "        {",
            "            if (AppDomain.CurrentDomain.GetData(key) is T value)",
            "            {",
            "                return value;",
            "            }",
            "",
            "            lock (AppDomain.CurrentDomain)",
            "            {",
            "                value = AppDomain.CurrentDomain.GetData(key) as T;",
            "                if (value == null)",
            "                {",
            "                    value = create();",
            "                    AppDomain.CurrentDomain.SetData(key, value);",
            "                }",
            "",
            "                return value;",
            "            }",
            "        }",
            "    }",
            "}",
        ];
        return string.Join(newline, lines) + newline;
    }

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"<PackageReference\s+Include\s*=\s*""(Microsoft\.NET\.Test\.Sdk|xunit[^""]*|NUnit[^""]*|MSTest[^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex TestPackage();
}
