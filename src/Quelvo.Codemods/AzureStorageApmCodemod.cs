using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// The old Azure Storage SDK's (<c>WindowsAzure.Storage</c>) <c>Begin*</c>/<c>End*</c> pairs, wrapped in
/// <c>Task.Factory.FromAsync</c>, become the SDK's <c>*Async</c> methods (ADR 0209): its .NET Standard build has no
/// <c>Begin</c>/<c>End</c> methods, and the <c>*Async</c> ones take the same arguments.
/// </summary>
/// <remarks>
/// <para>The three shapes, on one receiver <c>x</c> (the same text in both halves) and a state of <c>null</c>:</para>
/// <list type="bullet">
/// <item><c>FromAsync((cb, s) =&gt; x.BeginY(a, cb, s), ar =&gt; x.EndY(ar), null)</c>,</item>
/// <item><c>FromAsync(x.BeginY(a, null, null), x.EndY)</c>,</item>
/// <item><c>FromAsync(x.BeginY, x.EndY, a, null)</c>,</item>
/// </list>
/// <para>each → <c>x.YAsync(a)</c>. Only in a file that imports <c>Microsoft.WindowsAzure.Storage</c> or a namespace
/// under it, and only for the SDK's operations, since other APIs' <c>Begin</c>/<c>End</c> pairs (an
/// <c>IHttpAsyncHandler</c>'s) have no <c>*Async</c> twin. The SDK's synchronous calls (<c>CloudTable.Execute</c>) are
/// left for the agent: making a caller async is a design choice.</para>
/// </remarks>
public sealed class AzureStorageApmCodemod : ICodemod
{
    private const string Namespace = "Microsoft.WindowsAzure.Storage";

    /// <summary>The SDK's operations that have a <c>Begin</c>/<c>End</c> pair and an <c>*Async</c> twin.</summary>
    private static readonly HashSet<string> Operations = new(StringComparer.Ordinal)
    {
        "CreateIfNotExists", "Create", "DeleteIfExists", "Delete", "Exists", "FetchAttributes", "SetPermissions", "GetPermissions",
        "SetMetadata", "SetProperties", "OpenRead", "OpenWrite", "UploadFromStream", "UploadFromByteArray", "UploadText",
        "DownloadToStream", "DownloadToByteArray", "DownloadText", "StartCopy", "AbortCopy", "Snapshot", "AcquireLease",
        "ReleaseLease", "RenewLease", "BreakLease", "ChangeLease", "ListBlobsSegmented", "ListContainersSegmented",
        "Execute", "ExecuteBatch", "ExecuteQuerySegmented", "AddMessage", "GetMessage", "GetMessages", "PeekMessage",
        "PeekMessages", "DeleteMessage", "UpdateMessage", "Clear",
    };

    public string Name => "azure-storage-apm";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && file.Content.Contains(Namespace, StringComparison.Ordinal)
        && file.Content.Contains("FromAsync", StringComparison.Ordinal);

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var root = CSharpSyntaxTree.ParseText(file.Content).GetRoot();
        if (!root.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u => u.Name?.ToString() is { } name
                && (name == Namespace || name.StartsWith(Namespace + ".", StringComparison.Ordinal))))
        {
            return file;
        }

        var edits = new List<(TextSpan Span, string Text)>();
        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "FromAsync", Expression: var factory }
                && factory.ToString() is "Task.Factory" or "System.Threading.Tasks.Task.Factory"
                && Rewrite(call.ArgumentList.Arguments.Select(a => a.Expression).ToList()) is { } text)
            {
                edits.Add((call.Span, text));
            }
        }

        return edits.Count == 0 ? file : file with { Content = ConstructorInjection.ApplyEdits(file.Content, edits) };
    }

    private static string? Rewrite(List<ExpressionSyntax> arguments)
    {
        if (arguments.Count < 2)
        {
            return null;
        }

        var end = EndOf(arguments[1]);
        switch (arguments[0])
        {
            // FromAsync((cb, s) => x.BeginY(a, cb, s), ar => x.EndY(ar), null)
            case ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters: [var cb, var s], Body: InvocationExpressionSyntax begin }
                when arguments.Count == 3 && IsNull(arguments[2])
                     && Begin(begin.Expression) is { } b
                     && begin.ArgumentList.Arguments.Count >= 2
                     && begin.ArgumentList.Arguments[^2].Expression.ToString() == cb.Identifier.ValueText
                     && begin.ArgumentList.Arguments[^1].Expression.ToString() == s.Identifier.ValueText:
                return Async(b, end, begin.ArgumentList.Arguments.SkipLast(2).Select(a => a.ToString()));

            // FromAsync(x.BeginY(a, null, null), x.EndY)
            case InvocationExpressionSyntax begin
                when arguments.Count == 2 && Begin(begin.Expression) is { } b
                     && begin.ArgumentList.Arguments.Count >= 2
                     && IsNull(begin.ArgumentList.Arguments[^2].Expression) && IsNull(begin.ArgumentList.Arguments[^1].Expression):
                return Async(b, end, begin.ArgumentList.Arguments.SkipLast(2).Select(a => a.ToString()));

            // FromAsync(x.BeginY, x.EndY, a, null)
            case MemberAccessExpressionSyntax group when Begin(group) is { } b && arguments.Count >= 3 && IsNull(arguments[^1]):
                return Async(b, end, arguments.Skip(2).SkipLast(1).Select(a => a.ToString()));

            default:
                return null;
        }
    }

    private static string? Async((string Receiver, string Operation) begin, (string Receiver, string Operation)? end, IEnumerable<string> arguments) =>
        end is { } e && e.Receiver == begin.Receiver && e.Operation == begin.Operation
            ? $"{begin.Receiver}.{begin.Operation}Async({string.Join(", ", arguments)})"
            : null;

    /// <summary><c>x.BeginY</c> for one of the SDK's operations: (<c>x</c>, <c>Y</c>).</summary>
    private static (string Receiver, string Operation)? Begin(ExpressionSyntax expression) =>
        expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name } access
        && name.StartsWith("Begin", StringComparison.Ordinal) && Operations.Contains(name[5..])
            ? (access.Expression.ToString(), name[5..])
            : null;

    /// <summary><c>x.EndY</c>, or <c>ar =&gt; x.EndY(ar)</c>: (<c>x</c>, <c>Y</c>).</summary>
    private static (string Receiver, string Operation)? EndOf(ExpressionSyntax expression)
    {
        var target = expression switch
        {
            SimpleLambdaExpressionSyntax { Parameter.Identifier.ValueText: var ar, Body: InvocationExpressionSyntax { ArgumentList.Arguments: [var only] } call }
                when only.Expression.ToString() == ar => call.Expression,
            ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters: [var p], Body: InvocationExpressionSyntax { ArgumentList.Arguments: [var only] } call }
                when only.Expression.ToString() == p.Identifier.ValueText => call.Expression,
            MemberAccessExpressionSyntax access => access,
            _ => null,
        };
        return target is MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name } member && name.StartsWith("End", StringComparison.Ordinal)
            ? (member.Expression.ToString(), name[3..])
            : null;
    }

    private static bool IsNull(ExpressionSyntax expression) => expression.IsKind(SyntaxKind.NullLiteralExpression);
}
