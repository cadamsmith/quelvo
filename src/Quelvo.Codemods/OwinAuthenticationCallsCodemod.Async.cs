using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

public sealed partial class OwinAuthenticationCallsCodemod
{
    /// <summary>
    /// Which methods become async so a call in them can be awaited, and the awaits their callers get (ADR 0228). Each
    /// <see cref="TryAdd"/> is all or nothing.
    /// </summary>
    internal sealed class AsyncPlan(IReadOnlyList<Source> sources)
    {
        private readonly List<(Source Source, MethodDeclarationSyntax Method)> _methods =
            sources.SelectMany(s => s.Root.DescendantNodes().OfType<MethodDeclarationSyntax>().Select(m => (s, m))).ToList();

        private readonly List<(Source Source, InvocationExpressionSyntax Call)> _calls =
            sources.SelectMany(s => s.Root.DescendantNodes().OfType<InvocationExpressionSyntax>().Select(c => (s, c))).ToList();

        /// <summary>Method → its new return type text ("async Task", "Task", "async Task&lt;T&gt;"); null when it stays.</summary>
        private readonly Dictionary<MethodDeclarationSyntax, string?> _changed = [];

        private readonly HashSet<InvocationExpressionSyntax> _awaits = [];

        public bool TryAdd(MethodDeclarationSyntax method, out string why)
        {
            var changed = new Dictionary<MethodDeclarationSyntax, string?>(_changed);
            var awaits = new HashSet<InvocationExpressionSyntax>(_awaits);
            if (!Try(method, changed, awaits, [], out why))
            {
                return false;
            }

            foreach (var (m, type) in changed)
            {
                _changed[m] = type;
            }

            _awaits.UnionWith(awaits);
            return true;
        }

        private bool Try(MethodDeclarationSyntax method, Dictionary<MethodDeclarationSyntax, string?> changed,
            HashSet<InvocationExpressionSyntax> awaits, HashSet<MethodDeclarationSyntax> visiting, out string why)
        {
            why = "";
            var name = method.Identifier.ValueText;
            if (changed.ContainsKey(method) || method.Modifiers.Any(SyntaxKind.AsyncKeyword))
            {
                changed.TryAdd(method, null);
                return true;
            }

            if (!visiting.Add(method))
            {
                why = $"{name} calls itself";
                return false;
            }

            var calls = Calls(method).ToList();
            var named = Named(method).ToList();

            // An action MVC finds by name (ADR 0124), that no code of the project calls on its controller.
            if (AspNetCoreReceivers.InController(method) && method.Modifiers.Any(SyntaxKind.PublicKeyword)
                && !method.Modifiers.Any(SyntaxKind.StaticKeyword) && !calls.Any(c => CallsAction(c, method)) && named.Count == 0
                && method.ReturnType is not GenericNameSyntax { Identifier.ValueText: "Task" } and not IdentifierNameSyntax { Identifier.ValueText: "Task" })
            {
                changed[method] = method.ReturnType is PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword }
                    ? "async Task"
                    : $"async Task<{method.ReturnType}>";
                return true;
            }

            if (method.ReturnType is not PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword })
            {
                why = $"{name} returns a value, so it cannot simply become async";
                return false;
            }

            if (named.Count > 0)
            {
                why = $"{name} is used other than as a call";
                return false;
            }

            var family = Family(method).ToList();
            if (method.Modifiers.Any(SyntaxKind.OverrideKeyword)
                && !family.Any(m => m.Modifiers.Any(SyntaxKind.AbstractKeyword) || m.Modifiers.Any(SyntaxKind.VirtualKeyword) || m.Parent is InterfaceDeclarationSyntax))
            {
                why = $"{name} overrides a member from outside the project";
                return false;
            }

            if (family.Any(m => m.ReturnType is not PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword } && !changed.ContainsKey(m)))
            {
                why = $"another {name} of the same shape returns a value";
                return false;
            }

            foreach (var member in family)
            {
                changed[member] = member.Body is null && member.ExpressionBody is null ? "Task" : "async Task";
            }

            foreach (var call in family.SelectMany(Calls).Distinct())
            {
                if (call.Parent is not ExpressionStatementSyntax || call.FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { } caller)
                {
                    why = $"{name} is called where it cannot be awaited (line {Line(call)})";
                    return false;
                }

                if (!Try(caller, changed, awaits, visiting, out why))
                {
                    return false;
                }

                awaits.Add(call);
            }

            return true;
        }

        /// <summary>Methods of the project with the same name and parameter count: the interface, abstract and override members.</summary>
        private IEnumerable<MethodDeclarationSyntax> Family(MethodDeclarationSyntax method) =>
            _methods.Select(m => m.Method).Where(m => m.Identifier.ValueText == method.Identifier.ValueText
                                                      && m.ParameterList.Parameters.Count == method.ParameterList.Parameters.Count
                                                      && !m.Modifiers.Any(SyntaxKind.StaticKeyword) && !m.Modifiers.Any(SyntaxKind.PrivateKeyword));

        /// <summary>Invocations in the project that may call <paramref name="method"/>: same name, no more arguments than it has parameters.</summary>
        private IEnumerable<InvocationExpressionSyntax> Calls(MethodDeclarationSyntax method)
        {
            var name = method.Identifier.ValueText;
            var parameters = method.ParameterList.Parameters.Count;
            return _calls.Select(c => c.Call).Where(c => c.ArgumentList.Arguments.Count <= parameters && c.Expression switch
            {
                IdentifierNameSyntax id => id.Identifier.ValueText == name,
                // Not a call on an OWIN authentication manager itself (Context.Authentication.SignIn in a handler).
                MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText == name && Manager(access.Expression) is null
                                                       && access.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Authentication" },
                MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText == name,
                _ => false,
            });
        }

        /// <summary>
        /// A call that can reach the action: bare or through <c>this</c>/<c>base</c> in its class, or on an instance of its
        /// controller (<c>new HomeController().Index()</c>, or a name declared as one). <c>repository.Create(x)</c> is not.
        /// </summary>
        private static bool CallsAction(InvocationExpressionSyntax call, MethodDeclarationSyntax action)
        {
            var controller = action.FirstAncestorOrSelf<ClassDeclarationSyntax>()!.Identifier.ValueText;
            return call.Expression switch
            {
                IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax or BaseExpressionSyntax } =>
                    call.FirstAncestorOrSelf<ClassDeclarationSyntax>() is { } caller
                    && (caller.Identifier.ValueText == controller || caller.BaseList?.Types.Any(t => t.Type.ToString().EndsWith(controller, StringComparison.Ordinal)) == true),
                MemberAccessExpressionSyntax { Expression: ObjectCreationExpressionSyntax created } => created.Type.ToString().EndsWith(controller, StringComparison.Ordinal),
                MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax receiver } =>
                    call.FirstAncestorOrSelf<MemberDeclarationSyntax>()?.DescendantNodes().Any(n => n switch
                    {
                        VariableDeclarationSyntax v => v.Variables.Any(d => d.Identifier.ValueText == receiver.Identifier.ValueText)
                                                       && (v.Type.ToString().EndsWith(controller, StringComparison.Ordinal)
                                                           || v.Variables.Any(d => d.Initializer?.Value is ObjectCreationExpressionSyntax o && o.Type.ToString().EndsWith(controller, StringComparison.Ordinal))),
                        ParameterSyntax p => p.Identifier.ValueText == receiver.Identifier.ValueText && p.Type?.ToString().EndsWith(controller, StringComparison.Ordinal) == true,
                        _ => false,
                    }) == true,
                _ => true,
            };
        }

        /// <summary>The method's name used other than as a call target or a declaration (a method group); <c>nameof</c> does not count.</summary>
        private IEnumerable<SimpleNameSyntax> Named(MethodDeclarationSyntax method) =>
            sources.SelectMany(s => s.Root.DescendantNodes().OfType<IdentifierNameSyntax>())
                .Where(i => i.Identifier.ValueText == method.Identifier.ValueText
                            && !(i.Parent is InvocationExpressionSyntax inv && inv.Expression == i)
                            && !(i.Parent is MemberAccessExpressionSyntax ma && ma.Name == i
                                 && (ma.Parent is InvocationExpressionSyntax inv2 && inv2.Expression == ma || ma.Expression is not (ThisExpressionSyntax or BaseExpressionSyntax)))
                            && i.Parent is not MemberBindingExpressionSyntax
                            && !(i.Parent is MemberAccessExpressionSyntax owner && owner.Expression == i)
                            && !i.Ancestors().OfType<InvocationExpressionSyntax>().Any(n => n.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" }));

        public bool UsesTask(Source source) => _changed.Any(c => c.Value is not null && c.Key.SyntaxTree == source.Root.SyntaxTree);

        public void AddEdits(Dictionary<string, List<(TextSpan Span, string Text)>> edits)
        {
            foreach (var source in sources)
            {
                foreach (var (method, type) in _changed.Where(c => c.Value is not null && c.Key.SyntaxTree == source.Root.SyntaxTree))
                {
                    edits[source.Path].Add((method.ReturnType.Span, type!));
                }

                foreach (var call in _awaits.Where(c => c.SyntaxTree == source.Root.SyntaxTree))
                {
                    edits[source.Path].Add((new TextSpan(call.SpanStart, 0), "await "));
                }
            }
        }
    }
}
