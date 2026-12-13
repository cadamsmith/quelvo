using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// <c>CallContext.LogicalGetData</c> and <c>LogicalSetData</c> (System.Runtime.Remoting.Messaging, gone on .NET 10)
/// read and write a generated <c>LogicalCallData</c> over <c>AsyncLocal</c> (ADR 0182). EF6's documented way to suspend
/// an execution strategy uses them, and so does NuGet Gallery's <c>EntitiesConfiguration</c>.
/// </summary>
/// <remarks>
/// <para>The logical call context flowed into async continuations and child tasks, and a change made in a child did not
/// flow back to its parent. An <c>AsyncLocal</c> holding an immutable dictionary does the same: each write replaces the
/// dictionary in the current execution context only. Values are per name, as before; an unset name reads null.</para>
/// <para>The project gets <c>LogicalCallData.cs</c> in its root namespace. A file that uses another <c>CallContext</c>
/// member (<c>GetData</c>, <c>SetData</c>: the thread's data, which does not flow; <c>FreeNamedDataSlot</c>;
/// <c>HostContext</c>) is left, with a note. <c>using System.Runtime.Remoting.Messaging;</c> is left for
/// <c>gone-namespace-usings</c>.</para>
/// </remarks>
public sealed class LogicalCallDataCodemod : IProjectCodemod
{
    private const string Holder = "LogicalCallData";

    public string Name => "logical-call-data";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal)
        && project.Files.Any(f => IsSource(f.Key) && f.Value.Contains("CallContext.Logical", StringComparison.Ordinal));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var holderPath = ConfigurationStaticAccessorCodemod.Folder(project) + Holder + ".cs";
        if (project.Files.ContainsKey(holderPath) || project.Files.Any(f => IsSource(f.Key) && f.Value.Contains("class " + Holder, StringComparison.Ordinal)))
        {
            return ProjectChanges.None;
        }

        var rootNamespace = ConfigurationStaticAccessorCodemod.RootNamespace(project);
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notes = new List<string>();
        foreach (var (path, content) in project.Files.Where(f => IsSource(f.Key) && f.Value.Contains("CallContext", StringComparison.Ordinal)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var root = CSharpSyntaxTree.ParseText(content).GetRoot();
            var calls = root.DescendantNodes().OfType<MemberAccessExpressionSyntax>().Where(IsCallContext).ToList();
            if (calls.Count == 0)
            {
                continue;
            }

            if (calls.FirstOrDefault(c => c.Name.Identifier.ValueText is not ("LogicalGetData" or "LogicalSetData")) is { } other)
            {
                notes.Add($"{path}: CallContext.{other.Name.Identifier.ValueText} is left, and so is the file's logical data: only "
                          + "LogicalGetData and LogicalSetData have a LogicalCallData counterpart (ADR 0182).");
                continue;
            }

            var edits = calls.Select(c => (c.Span, $"{Holder}.{(c.Name.Identifier.ValueText == "LogicalGetData" ? "GetData" : "SetData")}")).ToList();
            if (root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString() is not { } ns
                || (ns != rootNamespace && !ns.StartsWith(rootNamespace + ".", StringComparison.Ordinal)))
            {
                if (ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), [rootNamespace]) is { } usings)
                {
                    edits.Add(usings);
                }
            }

            files[path] = ConstructorInjection.ApplyEdits(content, edits);
        }

        if (files.Count == 0)
        {
            return notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
        }

        files[holderPath] = HolderText(rootNamespace);
        notes.Add($"{project.ProjectFile}: CallContext.LogicalGetData/LogicalSetData now read and write {rootNamespace}.{Holder}, an "
                  + "AsyncLocal that flows to async continuations and child tasks as the logical call context did (ADR 0182).");
        return new ProjectChanges(files, notes);
    }

    /// <summary><c>CallContext.X</c>, simple or qualified with <c>System.Runtime.Remoting.Messaging</c>.</summary>
    private static bool IsCallContext(MemberAccessExpressionSyntax access) =>
        access.Expression.ToString().Replace("global::", "", StringComparison.Ordinal) is "CallContext" or "System.Runtime.Remoting.Messaging.CallContext"
        && access.Parent is InvocationExpressionSyntax or MemberAccessExpressionSyntax or AssignmentExpressionSyntax or EqualsValueClauseSyntax or ArgumentSyntax;

    private static string HolderText(string rootNamespace) => $$"""
        // Generated by quelvo (logical-call-data, ADR 0182).
        #nullable enable
        using System;
        using System.Collections.Immutable;
        using System.Threading;

        namespace {{rootNamespace}};

        /// <summary>
        /// CallContext.LogicalGetData and LogicalSetData on .NET 10: named values that flow to async continuations and child
        /// tasks, where a change made in a child does not flow back to its parent, as the logical call context did.
        /// </summary>
        internal static class {{Holder}}
        {
            private static readonly AsyncLocal<ImmutableDictionary<string, object?>> Data = new();

            public static object? GetData(string name) =>
                Data.Value is { } data && data.TryGetValue(name, out var value) ? value : null;

            public static void SetData(string name, object? data) =>
                Data.Value = (Data.Value ?? ImmutableDictionary.Create<string, object?>(StringComparer.Ordinal)).SetItem(name, data);
        }

        """;

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
}
