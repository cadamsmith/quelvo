using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// ELMAH's "log this handled exception" call becomes ElmahCoreEx's (ADR 0186):
/// <c>ErrorSignal.FromCurrentContext().Raise(ex)</c> and <c>ErrorSignal.FromContext(c).Raise(ex)</c>, simple or qualified
/// with <c>Elmah</c>, in a controller → <c>HttpContext.RaiseError(ex)</c>, awaited in an async method and waited for
/// otherwise. Checked on .NET 10 with ElmahCoreEx 3.0.0: it logs the error to the configured log.
/// In a file where a call moved, <c>using Elmah;</c> → <c>using ElmahCore;</c>, whose types keep ELMAH's names.
/// </summary>
/// <remarks>
/// Left to fail to compile: a call outside a controller (no request in reach), <c>Raise</c> with a second argument, and
/// other <c>ErrorSignal</c> uses (its <c>Raised</c> event).
/// </remarks>
public sealed class ElmahRaiseErrorCodemod : ICodemod
{
    public string Name => "elmah-raise-error";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && file.Content.Contains("ErrorSignal", StringComparison.Ordinal);

    /// <summary>Inside a class whose base is a controller (<c>Controller</c> or the app's <c>XController</c>), where <c>HttpContext</c> is the request.</summary>
    private static bool InController(SyntaxNode node) =>
        node.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault()?.BaseList?.Types.FirstOrDefault() is { } first
        && ConstructorInjection.SimpleName(first.Type).EndsWith("Controller", StringComparison.Ordinal);

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var root = CSharpSyntaxTree.ParseText(file.Content).GetRoot();
        var edits = new List<(TextSpan Span, string Text)>();
        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (call is
                {
                    Expression: MemberAccessExpressionSyntax
                    {
                        Name.Identifier.ValueText: "Raise",
                        Expression: InvocationExpressionSyntax
                        {
                            Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "FromCurrentContext" or "FromContext", Expression: var signal },
                        },
                    },
                    ArgumentList.Arguments: [var exception],
                }
                && signal.ToString().Replace("global::", "", StringComparison.Ordinal) is "ErrorSignal" or "Elmah.ErrorSignal"
                && InController(call))
            {
                // ElmahCoreEx 3.0 marks the static RaiseError(ex) obsolete (CS0618); the request's own overload is not. It
                // returns a Task where ELMAH's Raise was synchronous: awaited in an async method, waited for otherwise.
                var inAsync = call.Ancestors().FirstOrDefault(a => a is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax) switch
                {
                    MethodDeclarationSyntax m => m.Modifiers.Any(SyntaxKind.AsyncKeyword),
                    LocalFunctionStatementSyntax l => l.Modifiers.Any(SyntaxKind.AsyncKeyword),
                    AnonymousFunctionExpressionSyntax f => f.AsyncKeyword.IsKind(SyntaxKind.AsyncKeyword),
                    _ => false,
                };
                edits.Add((call.Span, inAsync
                    ? $"await HttpContext.RaiseError({exception})"
                    : $"HttpContext.RaiseError({exception}).GetAwaiter().GetResult()"));
            }
        }

        // Only where a call moved: a file that only implements ELMAH's types (NuGet Gallery's TableErrorLog : ErrorLog) may
        // sit in a project whose ELMAH package was not moved (a strong-named repack), and keeps compiling against it.
        if (edits.Count == 0)
        {
            return file;
        }

        // ElmahCore keeps ELMAH's type names.
        if (root.DescendantNodes().OfType<UsingDirectiveSyntax>().FirstOrDefault(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None) && u.Name?.ToString() == "Elmah") is { Name: { } elmah })
        {
            edits.Add((elmah.Span, "ElmahCore"));
        }
        else if (edits.Count > 0 && ConstructorInjection.AddUsings(root, file.Content, ConstructorInjection.NewlineOf(file.Content), ["ElmahCore"]) is { } usings)
        {
            edits.Add(usings);
        }

        return edits.Count == 0 ? file : file with { Content = ConstructorInjection.ApplyEdits(file.Content, edits) };
    }
}
