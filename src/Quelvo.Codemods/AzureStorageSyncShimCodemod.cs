using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// Gives a project on <c>WindowsAzure.Storage</c> the synchronous table calls, and the token-only
/// <c>SnapshotAsync</c>, that the package's .NET Standard build leaves out, as extension methods over its async calls
/// (ADR 0211). Call sites stay as they are.
/// </summary>
/// <remarks>
/// <para>On .NET Framework, <c>CloudTable</c> had <c>Execute</c>, <c>ExecuteBatch</c>, <c>ExecuteQuery</c>,
/// <c>CreateIfNotExists</c>, <c>DeleteIfExists</c>, <c>Exists</c>, <c>Create</c> and <c>Delete</c>, and
/// <c>CloudBlockBlob</c> had <c>SnapshotAsync(CancellationToken)</c>. On .NET 10 the same package version has only the
/// async calls with every argument. The project gets <c>AzureStorageSync.cs</c> in its root namespace, an
/// <c>internal</c> class of extension methods that block on those calls. <c>ExecuteQuery</c> reads the segments lazily
/// as the old call did, and stops at the query's <c>Take</c> count.</para>
/// <para>Accepted difference: each call blocks a thread pool thread while it waits, so a busy app needs more threads.
/// ASP.NET Core has no synchronization context, so it doesn't deadlock. Files outside the root namespace that make
/// one of the calls get a <c>using</c>. A project that already has a type named <c>AzureStorageSync</c> is left with a
/// note.</para>
/// </remarks>
public sealed partial class AzureStorageSyncShimCodemod : IProjectCodemod
{
    private const string Type = "AzureStorageSync";
    private const string TypeFile = Type + ".cs";
    private const string Marker = "(ADR 0211)";

    private static readonly HashSet<string> SyncCalls = new(StringComparer.Ordinal)
    {
        "Execute", "ExecuteBatch", "ExecuteQuery", "CreateIfNotExists", "DeleteIfExists",
    };

    public string Name => "azure-storage-sync-shim";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal)
        && StoragePackage().IsMatch(project.ProjectText)
        && project.Files.Any(f => IsSource(f.Key) && f.Value.Contains("Microsoft.WindowsAzure.Storage", StringComparison.Ordinal));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var typePath = ConfigurationStaticAccessorCodemod.Folder(project) + TypeFile;
        var ours = project.Files.TryGetValue(typePath, out var existing) && existing.Contains(Marker, StringComparison.Ordinal);
        if (!ours && existing is not null)
        {
            return new ProjectChanges(new Dictionary<string, string?>(),
                [$"{project.ProjectFile}: the sync Azure Storage calls are left: the project already has a file named {TypeFile}."]);
        }

        var rootNamespace = ConfigurationStaticAccessorCodemod.RootNamespace(project);
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var used = false;
        foreach (var (path, content) in project.Files.Where(f => IsSource(f.Key) && f.Key != typePath
                                                                  && f.Value.Contains("Microsoft.WindowsAzure.Storage", StringComparison.Ordinal))
                     .OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var root = CSharpSyntaxTree.ParseText(content).GetRoot();
            if (root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Any(t => t.Identifier.ValueText == Type))
            {
                return new ProjectChanges(new Dictionary<string, string?>(),
                    [$"{project.ProjectFile}: the sync Azure Storage calls are left: the project already has a type named {Type}."]);
            }

            if (!root.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(IsLegacyCall))
            {
                continue;
            }

            used = true;
            if ((root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString() is not { } ns
                 || (ns != rootNamespace && !ns.StartsWith(rootNamespace + ".", StringComparison.Ordinal)))
                && ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), rootNamespace) is { } usings)
            {
                files[path] = ConstructorInjection.ApplyEdits(content, [usings]);
            }
        }

        if (!used || ours)
        {
            return files.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, []);
        }

        files[typePath] = TypeText(rootNamespace, ConstructorInjection.NewlineOf(project.ProjectText));
        return new ProjectChanges(files, []);
    }

    /// <summary>A call the .NET Standard build lacks: one of the sync table calls, or <c>SnapshotAsync</c> with one argument.</summary>
    private static bool IsLegacyCall(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "SnapshotAsync" } => call.ArgumentList.Arguments.Count == 1,
        MemberAccessExpressionSyntax access => SyncCalls.Contains(access.Name.Identifier.ValueText),
        _ => false,
    };

    private static string TypeText(string rootNamespace, string newline)
    {
        string[] lines =
        [
            "#nullable disable",
            "",
            "using System.Collections.Generic;",
            "using System.Threading;",
            "using System.Threading.Tasks;",
            "using Microsoft.WindowsAzure.Storage;",
            "using Microsoft.WindowsAzure.Storage.Blob;",
            "using Microsoft.WindowsAzure.Storage.Table;",
            "",
            $"namespace {rootNamespace}",
            "{",
            "    /// <summary>",
            $"    /// The WindowsAzure.Storage calls that only its .NET Framework build had {Marker}, over the async calls that",
            "    /// .NET 10 has. Each sync call blocks a thread while it waits.",
            "    /// </summary>",
            $"    internal static class {Type}",
            "    {",
            "        public static TableResult Execute(this CloudTable table, TableOperation operation, TableRequestOptions requestOptions = null, OperationContext operationContext = null) =>",
            "            table.ExecuteAsync(operation, requestOptions, operationContext).GetAwaiter().GetResult();",
            "",
            "        public static IList<TableResult> ExecuteBatch(this CloudTable table, TableBatchOperation batch, TableRequestOptions requestOptions = null, OperationContext operationContext = null) =>",
            "            table.ExecuteBatchAsync(batch, requestOptions, operationContext).GetAwaiter().GetResult();",
            "",
            "        /// <summary>Reads segment after segment as they are enumerated, and stops at the query's Take count.</summary>",
            "        public static IEnumerable<T> ExecuteQuery<T>(this CloudTable table, TableQuery<T> query, TableRequestOptions requestOptions = null, OperationContext operationContext = null)",
            "            where T : ITableEntity, new()",
            "        {",
            "            var returned = 0;",
            "            TableContinuationToken token = null;",
            "            do",
            "            {",
            "                var segment = table.ExecuteQuerySegmentedAsync(query, token, requestOptions, operationContext).GetAwaiter().GetResult();",
            "                foreach (var entity in segment.Results)",
            "                {",
            "                    if (query.TakeCount is { } take && returned >= take)",
            "                    {",
            "                        yield break;",
            "                    }",
            "",
            "                    returned++;",
            "                    yield return entity;",
            "                }",
            "",
            "                token = segment.ContinuationToken;",
            "            }",
            "            while (token != null);",
            "        }",
            "",
            "        /// <summary>Reads segment after segment as they are enumerated, and stops at the query's Take count.</summary>",
            "        public static IEnumerable<DynamicTableEntity> ExecuteQuery(this CloudTable table, TableQuery query, TableRequestOptions requestOptions = null, OperationContext operationContext = null)",
            "        {",
            "            var returned = 0;",
            "            TableContinuationToken token = null;",
            "            do",
            "            {",
            "                var segment = table.ExecuteQuerySegmentedAsync(query, token, requestOptions, operationContext).GetAwaiter().GetResult();",
            "                foreach (var entity in segment.Results)",
            "                {",
            "                    if (query.TakeCount is { } take && returned >= take)",
            "                    {",
            "                        yield break;",
            "                    }",
            "",
            "                    returned++;",
            "                    yield return entity;",
            "                }",
            "",
            "                token = segment.ContinuationToken;",
            "            }",
            "            while (token != null);",
            "        }",
            "",
            "        public static bool CreateIfNotExists(this CloudTable table, TableRequestOptions requestOptions = null, OperationContext operationContext = null) =>",
            "            table.CreateIfNotExistsAsync(requestOptions, operationContext).GetAwaiter().GetResult();",
            "",
            "        public static bool DeleteIfExists(this CloudTable table, TableRequestOptions requestOptions = null, OperationContext operationContext = null) =>",
            "            table.DeleteIfExistsAsync(requestOptions, operationContext).GetAwaiter().GetResult();",
            "",
            "        public static bool Exists(this CloudTable table, TableRequestOptions requestOptions = null, OperationContext operationContext = null) =>",
            "            table.ExistsAsync(requestOptions, operationContext).GetAwaiter().GetResult();",
            "",
            "        public static void Create(this CloudTable table, TableRequestOptions requestOptions = null, OperationContext operationContext = null) =>",
            "            table.CreateAsync(requestOptions, operationContext).GetAwaiter().GetResult();",
            "",
            "        public static void Delete(this CloudTable table, TableRequestOptions requestOptions = null, OperationContext operationContext = null) =>",
            "            table.DeleteAsync(requestOptions, operationContext).GetAwaiter().GetResult();",
            "",
            "        /// <summary>Was SnapshotAsync(CancellationToken), which the .NET Standard build has only with every argument.</summary>",
            "        public static Task<CloudBlob> SnapshotAsync(this CloudBlob blob, CancellationToken cancellationToken) =>",
            "            blob.SnapshotAsync(null, null, null, null, cancellationToken);",
            "    }",
            "}",
        ];
        return string.Join(newline, lines) + newline;
    }

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"Include\s*=\s*""WindowsAzure\.Storage""", RegexOptions.IgnoreCase)]
    private static partial Regex StoragePackage();
}
