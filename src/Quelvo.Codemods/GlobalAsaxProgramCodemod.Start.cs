using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// What <c>Application_Start</c> still does once routes, bundles, filters and the rest went to Program.cs: the method's new
/// text, a static method Program.cs calls once after <c>Build()</c> (ADR 0231).
/// </summary>
/// <param name="Text">The method as it replaces the old one, comments and indentation included.</param>
/// <param name="Unity">It takes the container Program.cs gave the host, for the Unity setup it calls (ADR 0229).</param>
/// <param name="MadeStatic">Private instance helpers it calls, now static: none uses the instance.</param>
/// <param name="Note">What the method still does, for the notes once the class becomes static.</param>
internal sealed record StartLift(string Text, bool Unity, HashSet<MethodDeclarationSyntax> MadeStatic, string Note);

public sealed partial class GlobalAsaxProgramCodemod
{
    private sealed partial class Translation
    {
        /// <summary>
        /// <c>Application_Start</c>'s statements that Program.cs does not carry, kept in one static method, in their order, with
        /// the startup calls ADR 0178 would have moved left among them (ADR 0231). Null when nothing is left, or when what is left
        /// needs the application instance: <c>this</c>, an <c>HttpApplication</c> member, an instance member other than a private
        /// helper that can be static too, <c>HttpContext.Current</c> (there is no request at startup), <c>sender</c> or
        /// <c>e</c>, an early <c>return</c>, or a local that a statement moved to Program.cs declared.
        /// </summary>
        private StartLift? Lift(MethodDeclarationSyntax? start, List<StatementSyntax> statements, List<StatementSyntax> removed, Translated program)
        {
            var kept = statements.Except(removed).ToList();
            if (start?.Body is null || kept.Count == 0 || start.Modifiers.Any(SyntaxKind.StaticKeyword) || start.ReturnType.ToString() != "void"
                || start.ParameterList.Parameters.Count is not (0 or 2) || start.TypeParameterList is not null)
            {
                return null;
            }

            var gone = removed.Where(s => !program.StartupStatements.Contains(s))
                .SelectMany(s => s.DescendantNodesAndSelf().OfType<VariableDeclaratorSyntax>().Select(v => v.Identifier.ValueText))
                .ToHashSet(StringComparer.Ordinal);
            var parameters = start.ParameterList.Parameters.Select(p => p.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
            var madeStatic = new HashSet<MethodDeclarationSyntax>();
            var problems = new List<string>();
            var dropped = kept.SelectMany(s => s.DescendantNodesAndSelf().OfType<ExpressionStatementSyntax>()).Where(IsNameIdentifierClaimUid).ToList();
            foreach (var statement in kept)
            {
                CheckStatic(statement, start.Identifier.ValueText, parameters, gone, madeStatic, problems, dropped);
            }

            if (problems.Count > 0)
            {
                _notes.Add($"{globalSource.Path}: what Application_Start still does stays in it, because the codemod cannot make it a "
                           + "static method Program.cs calls: " + string.Join("; ", problems.Distinct(StringComparer.Ordinal)) + " (ADR 0231).");
                return null;
            }

            var content = globalSource.Content;
            var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var unity = _unity is not null && statements.Contains(_unity.Call);
            var whole = MemberSpan(content, start);
            var edits = removed.Where(s => !program.StartupStatements.Contains(s)).Concat(dropped).Select(s => (Span: WholeLine(content, s), Text: "")).ToList();
            foreach (var statement in dropped)
            {
                _notes.Add(ClaimUidNote(statement));
            }

            if (unity)
            {
                edits.Add((_unity!.Call.Span, $"{_unity.Method.Identifier.ValueText}(unityContainer);"));
            }

            var header = TextSpan.FromBounds(start.Modifiers.Count > 0 ? start.Modifiers[0].SpanStart : start.ReturnType.SpanStart, start.ParameterList.Span.End);
            edits.Add((header, $"internal static void {start.Identifier.ValueText}({(unity ? "IUnityContainer unityContainer" : "")})"));
            var lineStart = content.LastIndexOf('\n', Math.Max(start.SpanStart - 1, 0)) + 1;
            var indent = content[lineStart..start.SpanStart];
            edits.Add((new TextSpan(lineStart, 0), $"{indent}// Was Application_Start: Program.cs calls it once the app is built, after what moved there (ADR 0231).{newline}"));

            var text = new StringBuilder(content[whole.Start..whole.End]);
            foreach (var (span, replacement) in edits.Where(e => whole.Contains(e.Span)).OrderByDescending(e => e.Span.Start).ThenByDescending(e => e.Span.Length))
            {
                text.Remove(span.Start - whole.Start, span.Length).Insert(span.Start - whole.Start, replacement);
            }

            var still = kept.Except(dropped).Select(s => $"`{s.ToString().Split('\n')[0].Trim()}`").ToList();
            var note = $"{globalSource.Path}: Application_Start still does {string.Join(", ", still)}: it is a static method now, which Program.cs "
                       + "calls once the app is built (ADR 0231). Check that each step works on ASP.NET Core.";
            return new StartLift(OneBlankLine(text.ToString(), newline), unity, madeStatic, note);
        }

        /// <summary><c>AntiForgeryConfig.UniqueClaimTypeIdentifier = ClaimTypes.NameIdentifier;</c></summary>
        private static bool IsNameIdentifierClaimUid(StatementSyntax statement) =>
            statement is ExpressionStatementSyntax
            {
                Expression: AssignmentExpressionSyntax
                {
                    RawKind: (int)SyntaxKind.SimpleAssignmentExpression,
                    Left: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "UniqueClaimTypeIdentifier", Expression: var config },
                    Right: var value,
                },
            }
            && SimpleName(config) == "AntiForgeryConfig"
            && (value is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "NameIdentifier", Expression: var types } && SimpleName(types) == "ClaimTypes"
                || value is LiteralExpressionSyntax { Token.ValueText: "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier" });

        private string ClaimUidNote(StatementSyntax statement) =>
            $"{globalSource.Path}: line {Line(statement)}: `{statement.ToString().Trim()}` is dropped: ASP.NET Core's antiforgery ties "
            + "a token to the user's NameIdentifier claim already, after a \"sub\" claim when the user has one (ADR 0231).";

        /// <summary>
        /// Checks that <paramref name="node"/> needs no application instance, making each private instance helper it calls
        /// static (into <paramref name="madeStatic"/>) when that helper needs none either.
        /// </summary>
        private void CheckStatic(SyntaxNode node, string where, HashSet<string> parameters, HashSet<string> gone, HashSet<MethodDeclarationSyntax> madeStatic,
                                 List<string> problems, List<ExpressionStatementSyntax> dropped)
        {
            var instance = global.Members.Where(m => !IsStatic(m)).SelectMany(MemberNames).ToHashSet(StringComparer.Ordinal);
            foreach (var inner in node.DescendantNodesAndSelf())
            {
                if (dropped.Any(d => d.Span.Contains(inner.Span)))
                {
                    continue;
                }

                var line = $"{where}: line {Line(inner)}";
                switch (inner)
                {
                    // Setup of MVC itself that did not translate stays in sight, with its own note.
                    case IdentifierNameSyntax registry when PipelineRegistries.Contains(registry.Identifier.ValueText):
                        problems.Add($"{line} sets up MVC through {registry.Identifier.ValueText}");
                        return;
                    case ThisExpressionSyntax or BaseExpressionSyntax:
                        problems.Add($"{line} uses this");
                        return;
                    case ReturnStatementSyntax when !inner.Ancestors().TakeWhile(a => a != node).Any(a => a is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
                                                    && where == "Application_Start":
                        problems.Add($"{line} returns early");
                        return;
                    case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Current", Expression: var on } when SimpleName(on) == "HttpContext":
                        problems.Add($"{line} reads HttpContext.Current, which has no request at startup");
                        return;
                    case IdentifierNameSyntax id when !IsMemberName(id):
                        var name = id.Identifier.ValueText;
                        if (parameters.Contains(name))
                        {
                            problems.Add($"{line} reads {name}");
                            return;
                        }

                        if (gone.Contains(name))
                        {
                            problems.Add($"{line} reads {name}, declared by a statement that moved to Program.cs");
                            return;
                        }

                        if (ApplicationMembers.Contains(name) && !instance.Contains(name)
                            && !global.Members.Any(m => IsStatic(m) && MemberNames(m).Contains(name)))
                        {
                            problems.Add($"{line} uses {name}, an HttpApplication member");
                            return;
                        }

                        if (instance.Contains(name))
                        {
                            if (Helper(name) is not { } helper)
                            {
                                problems.Add($"{line} uses {name}, an instance member");
                                return;
                            }

                            if (madeStatic.Add(helper))
                            {
                                CheckStatic(helper, name, [], [], madeStatic, problems, dropped);
                            }
                        }

                        break;
                }
            }
        }

        /// <summary>The one private, non-virtual instance method of the global class named <paramref name="name"/>, not a handler.</summary>
        private MethodDeclarationSyntax? Helper(string name)
        {
            var members = global.Members.Where(m => MemberNames(m).Contains(name)).ToList();
            return members is [MethodDeclarationSyntax { ExplicitInterfaceSpecifier: null, TypeParameterList: null } method]
                   && (method.Body is not null || method.ExpressionBody is not null)
                   && method.Modifiers.All(m => m.IsKind(SyntaxKind.PrivateKeyword) || m.IsKind(SyntaxKind.AsyncKeyword))
                   && !name.StartsWith("Application_", StringComparison.Ordinal) && !name.StartsWith("Session_", StringComparison.Ordinal)
                ? method
                : null;
        }

        /// <summary><paramref name="method"/>'s header with <c>static</c> added after its access modifier.</summary>
        private static (TextSpan Span, string Text) MakeStatic(MethodDeclarationSyntax method) =>
            method.Modifiers.FirstOrDefault(m => m.IsKind(SyntaxKind.PrivateKeyword)) is { RawKind: not 0 } access
                ? (new TextSpan(access.Span.End, 0), " static")
                : (new TextSpan(method.ReturnType.SpanStart, 0), "static ");

        /// <summary>No two blank lines in a row, and none just inside a brace.</summary>
        private static string OneBlankLine(string text, string newline)
        {
            var lines = text.Split('\n');
            var result = new List<string>();
            foreach (var line in lines[..^1])
            {
                var blank = string.IsNullOrWhiteSpace(line);
                if (blank && result.Count > 0 && (string.IsNullOrWhiteSpace(result[^1]) || result[^1].TrimEnd().EndsWith('{')))
                {
                    continue;
                }

                if (line.Trim() == "}" && result.Count > 0 && string.IsNullOrWhiteSpace(result[^1]))
                {
                    result.RemoveAt(result.Count - 1);
                }

                result.Add(line);
            }

            result.Add(lines[^1]);
            return string.Join('\n', result);
        }
    }
}
