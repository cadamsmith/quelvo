using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Gives a project that still uses <c>System.Web.Caching</c> after <c>httpruntime-cache-to-memorycache</c> its own
/// System.Web-shaped cache types over <c>MemoryCache.Default</c> (ADR 0172), as <c>httpexception-shim</c> does for
/// <c>HttpException</c> (ADR 0099). Code that carries the cache's types in its own API (BlogEngine's
/// <c>CacheBase</c>, SmartStore's cache extensions) keeps its shape.
/// </summary>
/// <remarks>
/// <para>The project gets <c>SystemWebCaching.cs</c> in <c>{RootNamespace}.SystemWebCaching</c> with <c>Cache</c>,
/// <c>CacheDependency</c>, <c>CacheItemPriority</c>, <c>CacheItemRemovedCallback</c> and <c>CacheItemRemovedReason</c>.
/// <c>using System.Web.Caching;</c> becomes a using of that namespace, and a qualified <c>System.Web.Caching</c> becomes
/// <c>global::{RootNamespace}.SystemWebCaching</c>. The application cache that is left (<c>HttpRuntime.Cache</c>,
/// <c>HttpContext.Current.Cache</c>, and <c>CurrentHttpContext.Value.Cache</c> that the accessor wrote) becomes
/// <c>Cache.Current</c>.</para>
/// <list type="bullet">
/// <item><c>MemoryCache</c> has two priorities: <c>NotRemovable</c> keeps its meaning, every other one is Default.</item>
/// <item>A removed callback runs through <c>CacheItemPolicy.RemovedCallback</c>; eviction is reported as
/// <c>Underused</c>, a changed monitor as <c>DependencyChanged</c>.</item>
/// <item><c>CacheDependency</c> on files is a <c>HostFileChangeMonitor</c>, and on cache keys a
/// <c>CacheEntryChangeMonitor</c>.</item>
/// </list>
/// <para>Each project gets its own types: a caller in another project that passes them to this one's API still fails to
/// compile, and says so. A project that already has the shim is left. The project gets a <c>PackageReference</c> to
/// <c>System.Runtime.Caching</c>.</para>
/// </remarks>
public sealed class SystemWebCachingShimCodemod : IProjectCodemod
{
    private const string OldNamespace = "System.Web.Caching";
    private const string Folder = "SystemWebCaching";
    private const string Package = "System.Runtime.Caching";

    public string Name => "system-web-caching-shim";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal)
        && project.Files.Any(f => IsSource(f.Key) && Mentions(f.Value));

    private static bool Mentions(string content) =>
        content.Contains(OldNamespace, StringComparison.Ordinal) || content.Contains(".Cache", StringComparison.Ordinal);

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var rootNamespace = ConfigurationStaticAccessorCodemod.RootNamespace(project);
        var shimNamespace = $"{rootNamespace}.{Folder}";
        if (project.Files.Any(f => IsSource(f.Key) && f.Value.Contains($"namespace {shimNamespace}", StringComparison.Ordinal)))
        {
            return ProjectChanges.None;
        }

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        string? newline = null;
        foreach (var (path, content) in project.Files.Where(f => IsSource(f.Key) && Mentions(f.Value)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var root = CSharpSyntaxTree.ParseText(content).GetRoot();
            var edits = new List<(TextSpan Span, string Text)>();
            foreach (var node in root.DescendantNodes())
            {
                switch (node)
                {
                    case NameSyntax or MemberAccessExpressionSyntax when IsOldNamespace(node):
                        edits.Add((node.Span, node.Parent is UsingDirectiveSyntax ? shimNamespace : $"global::{shimNamespace}"));
                        break;
                    case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Cache" } access when IsApplicationCache(access.Expression):
                        edits.Add((access.Span, $"global::{shimNamespace}.Cache.Current"));
                        break;
                }
            }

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

        var folder = ConfigurationStaticAccessorCodemod.Folder(project);
        files[folder + Folder + ".cs"] = ShimText(shimNamespace, newline!);
        files[project.ProjectFile] = ProjectFilePackages.WithPackage(project.ProjectText, Package, HttpRuntimeCacheCodemod.CachingVersion);
        return new ProjectChanges(files,
        [
            $"{project.ProjectFile}: System.Web.Caching is now {shimNamespace}, over MemoryCache.Default (ADR 0172). Only NotRemovable "
            + "keeps its meaning among the priorities; the others are Default. Callers in other projects that pass these types still need changing.",
        ]);
    }

    /// <summary><c>System.Web.Caching</c> itself (with or without <c>global::</c>): its parts and longer names differ in text.</summary>
    private static bool IsOldNamespace(SyntaxNode node) =>
        node.ToString().Replace("global::", "", StringComparison.Ordinal) == OldNamespace;

    /// <summary><c>HttpRuntime</c>, <c>HttpContext.Current</c> or <c>CurrentHttpContext.Value</c>, simple or qualified.</summary>
    private static bool IsApplicationCache(ExpressionSyntax expression) =>
        expression.ToString().Replace("global::", "", StringComparison.Ordinal)
            is "HttpRuntime" or "System.Web.HttpRuntime" or "HttpContext.Current" or "System.Web.HttpContext.Current" or "CurrentHttpContext.Value";

    private static string ShimText(string ns, string newline)
    {
        string[] lines =
        [
            "#nullable disable",
            "",
            "using System;",
            "using System.Collections;",
            "using System.Collections.Generic;",
            "using System.Linq;",
            "using System.Runtime.Caching;",
            "",
            $"namespace {ns}",
            "{",
            "    /// <summary>",
            "    /// Was System.Web.Caching.Cache (ADR 0172): the application cache, over MemoryCache.Default. Every instance is the",
            "    /// same cache, as HttpRuntime.Cache was.",
            "    /// </summary>",
            "    public sealed class Cache : IEnumerable",
            "    {",
            "        public static readonly DateTime NoAbsoluteExpiration = DateTime.MaxValue;",
            "",
            "        public static readonly TimeSpan NoSlidingExpiration = TimeSpan.Zero;",
            "",
            "        /// <summary>Was HttpRuntime.Cache.</summary>",
            "        public static Cache Current { get; } = new Cache();",
            "",
            "        private static MemoryCache Store => MemoryCache.Default;",
            "",
            "        public int Count => (int)Store.GetCount();",
            "",
            "        public long EffectivePrivateBytesLimit => Store.CacheMemoryLimit;",
            "",
            "        public long EffectivePercentagePhysicalMemoryLimit => Store.PhysicalMemoryLimit;",
            "",
            "        public object this[string key]",
            "        {",
            "            get => Get(key);",
            "            set => Insert(key, value);",
            "        }",
            "",
            "        public object Get(string key) => Store.Get(key);",
            "",
            "        public object Remove(string key) => Store.Remove(key);",
            "",
            "        public void Insert(string key, object value) => Insert(key, value, null);",
            "",
            "        public void Insert(string key, object value, CacheDependency dependencies) =>",
            "            Insert(key, value, dependencies, NoAbsoluteExpiration, NoSlidingExpiration);",
            "",
            "        public void Insert(string key, object value, CacheDependency dependencies, DateTime absoluteExpiration, TimeSpan slidingExpiration) =>",
            "            Insert(key, value, dependencies, absoluteExpiration, slidingExpiration, CacheItemPriority.Default, null);",
            "",
            "        public void Insert(string key, object value, CacheDependency dependencies, DateTime absoluteExpiration, TimeSpan slidingExpiration,",
            "            CacheItemPriority priority, CacheItemRemovedCallback onRemoveCallback) =>",
            "            Store.Set(key, value, Policy(dependencies, absoluteExpiration, slidingExpiration, priority, onRemoveCallback));",
            "",
            "        /// <summary>Adds the item unless the key is there, and returns the item that was there (null when added), as before.</summary>",
            "        public object Add(string key, object value, CacheDependency dependencies, DateTime absoluteExpiration, TimeSpan slidingExpiration,",
            "            CacheItemPriority priority, CacheItemRemovedCallback onRemoveCallback) =>",
            "            Store.AddOrGetExisting(key, value, Policy(dependencies, absoluteExpiration, slidingExpiration, priority, onRemoveCallback));",
            "",
            "        /// <summary>A snapshot of the entries, as DictionaryEntry items.</summary>",
            "        public IDictionaryEnumerator GetEnumerator()",
            "        {",
            "            var entries = new Hashtable();",
            "            foreach (var entry in Store)",
            "            {",
            "                entries[entry.Key] = entry.Value;",
            "            }",
            "",
            "            return entries.GetEnumerator();",
            "        }",
            "",
            "        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();",
            "",
            "        private static CacheItemPolicy Policy(CacheDependency dependencies, DateTime absoluteExpiration, TimeSpan slidingExpiration,",
            "            CacheItemPriority priority, CacheItemRemovedCallback onRemoveCallback)",
            "        {",
            "            var policy = new CacheItemPolicy",
            "            {",
            "                Priority = priority == CacheItemPriority.NotRemovable",
            "                    ? System.Runtime.Caching.CacheItemPriority.NotRemovable",
            "                    : System.Runtime.Caching.CacheItemPriority.Default,",
            "            };",
            "            if (absoluteExpiration != NoAbsoluteExpiration)",
            "            {",
            "                policy.AbsoluteExpiration = absoluteExpiration;",
            "            }",
            "",
            "            if (slidingExpiration != NoSlidingExpiration)",
            "            {",
            "                policy.SlidingExpiration = slidingExpiration;",
            "            }",
            "",
            "            foreach (var monitor in dependencies?.Monitors ?? [])",
            "            {",
            "                policy.ChangeMonitors.Add(monitor);",
            "            }",
            "",
            "            if (onRemoveCallback != null)",
            "            {",
            "                policy.RemovedCallback = arguments => onRemoveCallback(arguments.CacheItem.Key, arguments.CacheItem.Value, arguments.RemovedReason switch",
            "                {",
            "                    CacheEntryRemovedReason.Removed => CacheItemRemovedReason.Removed,",
            "                    CacheEntryRemovedReason.Expired => CacheItemRemovedReason.Expired,",
            "                    CacheEntryRemovedReason.ChangeMonitorChanged => CacheItemRemovedReason.DependencyChanged,",
            "                    _ => CacheItemRemovedReason.Underused,",
            "                });",
            "            }",
            "",
            "            return policy;",
            "        }",
            "    }",
            "",
            "    /// <summary>Was System.Web.Caching.CacheDependency (ADR 0172): files (HostFileChangeMonitor) or cache keys. One item each, as before.</summary>",
            "    public class CacheDependency : IDisposable",
            "    {",
            "        public CacheDependency(string filename)",
            "            : this(new[] { filename })",
            "        {",
            "        }",
            "",
            "        public CacheDependency(string[] filenames)",
            "            : this(filenames, null)",
            "        {",
            "        }",
            "",
            "        public CacheDependency(string[] filenames, string[] cachekeys)",
            "        {",
            "            var monitors = new List<ChangeMonitor>();",
            "            if (filenames?.Length > 0)",
            "            {",
            "                monitors.Add(new HostFileChangeMonitor(filenames.ToList()));",
            "            }",
            "",
            "            if (cachekeys?.Length > 0)",
            "            {",
            "                monitors.Add(MemoryCache.Default.CreateCacheEntryChangeMonitor(cachekeys));",
            "            }",
            "",
            "            Monitors = monitors;",
            "        }",
            "",
            "        public IReadOnlyList<ChangeMonitor> Monitors { get; }",
            "",
            "        public bool HasChanged => Monitors.Any(m => m.HasChanged);",
            "",
            "        public void Dispose()",
            "        {",
            "            foreach (var monitor in Monitors)",
            "            {",
            "                monitor.Dispose();",
            "            }",
            "        }",
            "    }",
            "",
            "    /// <summary>Was System.Web.Caching.CacheItemPriority (ADR 0172). MemoryCache keeps only NotRemovable apart.</summary>",
            "    public enum CacheItemPriority",
            "    {",
            "        Low = 1,",
            "        BelowNormal = 2,",
            "        Normal = 3,",
            "        Default = 3,",
            "        AboveNormal = 4,",
            "        High = 5,",
            "        NotRemovable = 6,",
            "    }",
            "",
            "    /// <summary>Was System.Web.Caching.CacheItemRemovedReason (ADR 0172).</summary>",
            "    public enum CacheItemRemovedReason",
            "    {",
            "        Removed = 1,",
            "        Expired = 2,",
            "        Underused = 3,",
            "        DependencyChanged = 4,",
            "    }",
            "",
            "    /// <summary>Was System.Web.Caching.CacheItemRemovedCallback (ADR 0172).</summary>",
            "    public delegate void CacheItemRemovedCallback(string key, object value, CacheItemRemovedReason reason);",
            "}",
        ];
        return string.Join(newline, lines) + newline;
    }

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
}
