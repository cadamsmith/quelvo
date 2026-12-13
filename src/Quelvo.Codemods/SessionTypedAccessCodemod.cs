using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Moves controllers' and views' <c>Session</c> (System.Web's <c>HttpSessionState</c>, which held objects) to ASP.NET
/// Core's <c>ISession</c> (which holds strings and ints), one key at a time, where every write of the key in the project
/// has the same known type (ADR 0108).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>Session["K"] = v;</c> → <c>HttpContext.Session.SetInt32("K", v);</c> or <c>SetString</c>.</item>
/// <item><c>Session["K"]</c> read → <c>HttpContext.Session.GetInt32("K")</c> or <c>GetString</c>, null when missing as
/// before; in views, <c>SessionExtensions.GetInt32(Context.Session, "K")</c> written out in full.</item>
/// <item>In views, <c>Context.Session.GetString("K")</c> (a printed read, ADR 0044) → <c>GetInt32</c> for an int key.</item>
/// <item><c>Session.SessionID</c> → <c>Session.Id</c>; <c>Abandon()</c> → <c>Clear()</c>; <c>Remove</c> and
/// <c>Clear</c> stay.</item>
/// </list>
/// <para>A key's type comes from its writes: a string or int literal, an interpolated string, text joined to a string
/// literal, <c>ToString()</c>, or a parameter or local declared <c>int</c> or <c>string</c>; and from <c>SetString</c> and
/// <c>SetInt32</c> calls already in the project (the <c>Session_Start</c> stores of ADR 0080). A key with any other
/// write, two types, no write, or a read compared with something other than <c>null</c> (an object comparison was by
/// reference) is left whole, with a note. Only a controller's own <c>Session</c> (bare, or <c>HttpContext.Session</c>)
/// and a view's are touched.</para>
/// </remarks>
public sealed partial class SessionTypedAccessCodemod : IProjectCodemod
{
    private const string Int = "Int32";
    private const string Text = "String";
    private const string Extensions = "Microsoft.AspNetCore.Http.SessionExtensions";

    public string Name => "session-typed-access";

    public bool CanApply(ProjectSnapshot project) =>
        project.Files.Any(f => (IsSource(f.Key) || IsView(f.Key)) && f.Value.Contains("Session", StringComparison.Ordinal));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var sources = project.Files
            .Where(f => IsSource(f.Key) && f.Value.Contains("Session", StringComparison.Ordinal))
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => (Path: f.Key, Content: f.Value, Root: CSharpSyntaxTree.ParseText(f.Value).GetRoot()))
            .ToList();
        var views = project.Files
            .Where(f => IsView(f.Key) && f.Value.Contains("Session", StringComparison.Ordinal) && !OwnSession().IsMatch(f.Value))
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .ToList();

        // Every key's writes (a null type is one the codemod cannot tell) and its reads.
        var types = new Dictionary<string, List<string?>>(StringComparer.Ordinal);
        var readTypes = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var blocked = new Dictionary<string, string>(StringComparer.Ordinal);
        var notes = new List<string>();
        var codeUses = new List<(string Path, ElementAccessExpressionSyntax Access, string Key, string Receiver, bool Write)>();
        var storeBlocked = new Dictionary<string, string>(StringComparer.Ordinal);
        var viewWrites = new HashSet<string>(StringComparer.Ordinal);
        var memberUses = new List<(string Path, SyntaxNode Node, string Receiver, string Member)>();

        void Typed(string key, string? type)
        {
            if (!types.TryGetValue(key, out var list))
            {
                types[key] = list = [];
            }

            list.Add(type);
        }

        foreach (var (path, _, root) in sources)
        {
            // Stores already typed, wherever they are.
            foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "SetString" or "SetInt32" } set
                    && set.Expression.ToString().EndsWith("Session", StringComparison.Ordinal)
                    && call.ArgumentList.Arguments is [{ Expression: LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } key }, _])
                {
                    Typed(key.Token.ValueText, set.Name.Identifier.ValueText == "SetString" ? Text : Int);
                }
            }

            void Use(SyntaxNode node, string receiver, bool own)
            {
                switch (node.Parent)
                {
                    case ElementAccessExpressionSyntax access when access.Expression == node:
                        if (access.ArgumentList.Arguments is not [{ Expression: var argument }] || KeyOf(argument) is not { } key)
                        {
                            notes.Add($"{path}: line {Line(access)} `{access}` is left: its key is not a string literal.");
                            break;
                        }

                        var write = access.Parent is AssignmentExpressionSyntax assignment && assignment.Left == access;
                        if (write)
                        {
                            var store = (AssignmentExpressionSyntax)access.Parent!;
                            var statement = store.IsKind(SyntaxKind.SimpleAssignmentExpression) && store.Parent is ExpressionStatementSyntax;
                            Typed(key, statement ? TypeOf(store.Right) : null);
                            if (!statement)
                            {
                                storeBlocked.TryAdd(key, $"line {Line(access)} of {path} stores it other than as a statement of its own");
                            }
                        }
                        else if (Compared(access))
                        {
                            blocked.TryAdd(key, $"line {Line(access)} of {path} compares it with something other than null");
                        }
                        else if (ReadAs(access) is { } read)
                        {
                            // ADR 0122: a read's `as T` says what the key holds.
                            if (!readTypes.TryGetValue(key, out var set))
                            {
                                readTypes[key] = set = new HashSet<string>(StringComparer.Ordinal);
                            }

                            set.Add(read);
                        }

                        codeUses.Add((path, access, key, receiver, write));
                        break;
                    case MemberAccessExpressionSyntax { Name.Identifier.ValueText: var member } access when access.Expression == node
                        && (member is "SessionID" or "Abandon" || own && member is "Remove" or "Clear" && node is IdentifierNameSyntax):
                        memberUses.Add((path, access.Name, receiver, member == "SessionID" ? "Id" : member == "Abandon" ? "Clear" : member));
                        break;
                }
            }

            foreach (var controller in root.DescendantNodes().OfType<ClassDeclarationSyntax>().Where(IsController))
            {
                foreach (var node in controller.Members.Where(m => !m.Modifiers.Any(SyntaxKind.StaticKeyword)).SelectMany(m => m.DescendantNodes()))
                {
                    if (Receiver(node) is { } receiver && node.FirstAncestorOrSelf<ClassDeclarationSyntax>() == controller)
                    {
                        Use(node, receiver, own: true);
                    }
                }
            }

            // ADR 0122: the session static code reaches through CurrentHttpContext (ADRs 0096, 0113), or a local set to it.
            foreach (var node in root.DescendantNodes())
            {
                if (IsCurrentSession(node) || IsContextParameterSession(node))
                {
                    Use(node, node.ToString(), own: false);
                }
                else if (node is IdentifierNameSyntax local && SessionLocal(local))
                {
                    Use(node, local.Identifier.ValueText, own: false);
                }
            }
        }

        var viewUses = new List<(string Path, Match Match)>();
        foreach (var (path, content) in views)
        {
            foreach (Match match in ViewSession().Matches(content))
            {
                if (match.Index > 1 && content[match.Index - 1] == '@' && content[match.Index - 2] == '@')
                {
                    continue;
                }

                if (match.Groups["key"].Success)
                {
                    var key = match.Groups["key"].Value;
                    var after = content[(match.Index + match.Length)..];
                    if (Assigned().IsMatch(after))
                    {
                        Typed(key, null);
                        viewWrites.Add(key);
                    }
                    else if (ComparedAfter().IsMatch(after) || ComparedBefore().IsMatch(content[..match.Index]))
                    {
                        blocked.TryAdd(key, $"{path} compares it with something other than null");
                    }
                }

                viewUses.Add((path, match));
            }
        }

        // A key moves only when everything known about it agrees.
        var keyTypes = new Dictionary<string, string>(StringComparer.Ordinal);
        var objectKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in codeUses.Select(u => u.Key).Concat(viewUses.Where(u => u.Match.Groups["key"].Success).Select(u => u.Match.Groups["key"].Value)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var written = types.GetValueOrDefault(key) ?? [];
            var reads = readTypes.GetValueOrDefault(key) ?? [];
            var known = written.OfType<string>().Concat(reads).Distinct(StringComparer.Ordinal).ToList();
            var reason = blocked.TryGetValue(key, out var why) ? why
                : written.Count == 0 ? "nothing in the project stores it"
                : known.Count > 1 ? $"it is stored or read as {string.Join(" and ", known.Select(Describe))}"
                : written.Any(t => t is null) && reads.Count == 0 ? "a store's value is not a known int or string, and no read says what it holds (`as T`)"
                : null;
            if (reason is null)
            {
                keyTypes[key] = known[0];
            }
            else if (written.Count > 0 && !storeBlocked.ContainsKey(key) && !viewWrites.Contains(key)
                     && codeUses.Where(u => u.Key == key).All(u => ContextOf(u.Receiver) is not null))
            {
                // ADR 0232: what ISession cannot hold stays in this process, as InProc session kept it.
                objectKeys.Add(key);
                notes.Add($"{project.ProjectFile}: Session[\"{key}\"] holds objects ({reason}): its reads and writes go through "
                          + $"{SessionObjects}, which keeps them in this process for the session, as InProc session did (ADR 0232).");
            }
            else
            {
                notes.Add($"{project.ProjectFile}: Session[\"{key}\"] is left: {reason}"
                          + (storeBlocked.TryGetValue(key, out var unstored) ? $", and {unstored}" : "") + ".");
            }
        }

        var rootNamespace = ConfigurationStaticAccessorCodemod.RootNamespace(project);

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (path, content, root) in sources)
        {
            var edits = new List<(TextSpan Span, string Text)>();
            var usesJson = false;
            foreach (var use in codeUses.Where(u => u.Path == path && keyTypes.ContainsKey(u.Key)))
            {
                var key = use.Access.ArgumentList.Arguments[0].Expression.ToString();
                var type = keyTypes[use.Key];
                var json = JsonType(type);
                if (use.Write)
                {
                    var store = (AssignmentExpressionSyntax)use.Access.Parent!;
                    edits.Add((store.Span, json is null
                        ? $"{use.Receiver}.Set{type}({key}, {store.Right})"
                        : $"{use.Receiver}.SetString({key}, JsonSerializer.Serialize({store.Right}))"));
                }
                else
                {
                    // `Session["K"] as T` goes whole: the typed read is already a T.
                    var read = ReadAs(use.Access) is not null ? use.Access.Parent! : use.Access;
                    edits.Add((read.Span, json is null
                        ? $"{use.Receiver}.Get{type}({key})"
                        : $"JsonSerializer.Deserialize<{json}>({use.Receiver}.GetString({key}) ?? \"null\")"));
                }

                if (json is not null)
                {
                    usesJson = true;
                }
            }

            var objects = false;
            foreach (var use in codeUses.Where(u => u.Path == path && objectKeys.Contains(u.Key)))
            {
                var key = use.Access.ArgumentList.Arguments[0].Expression.ToString();
                var context = ContextOf(use.Receiver)!;
                edits.Add(use.Write
                    ? (use.Access.Parent!.Span, $"{SessionObjects}.Set({context}, {key}, {((AssignmentExpressionSyntax)use.Access.Parent!).Right})")
                    : (use.Access.Span, $"{SessionObjects}.Get({context}, {key})"));
                objects = true;
            }

            var typed = edits.Count > 0;
            foreach (var use in memberUses.Where(u => u.Path == path))
            {
                var access = (MemberAccessExpressionSyntax)use.Node.Parent!;
                edits.Add((access.Span, $"{use.Receiver}.{use.Member}"));
            }

            if (edits.Count == 0)
            {
                continue;
            }

            var namespaces = new List<string>();
            if (typed)
            {
                namespaces.Add("Microsoft.AspNetCore.Http");
            }

            if (usesJson)
            {
                namespaces.Add("System.Text.Json");
            }

            if (objects && (root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString() is not { } ns
                            || (ns != rootNamespace && !ns.StartsWith(rootNamespace + ".", StringComparison.Ordinal))))
            {
                namespaces.Add(rootNamespace);
            }

            if (namespaces.Count > 0 && ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), [.. namespaces]) is { } usings)
            {
                edits.Add(usings);
            }

            if (ConstructorInjection.ApplyEdits(content, edits) is var rewritten && rewritten != content)
            {
                files[path] = rewritten;
            }
        }

        foreach (var (path, content) in views)
        {
            var edits = new List<(TextSpan Span, string Text)>();
            foreach (var (_, match) in viewUses.Where(u => u.Path == path))
            {
                string replacement;
                if (match.Groups["key"].Success)
                {
                    if (objectKeys.Contains(match.Groups["key"].Value))
                    {
                        replacement = $"global::{rootNamespace}.{SessionObjects}.Get(Context, \"{match.Groups["key"].Value}\")";
                    }
                    else if (!keyTypes.TryGetValue(match.Groups["key"].Value, out var type) || JsonType(type) is not null)
                    {
                        continue;
                    }
                    else
                    {
                        replacement = $"{Extensions}.Get{type}(Context.Session, \"{match.Groups["key"].Value}\")";
                    }

                    if (match.Index > 0 && content[match.Index - 1] == '@')
                    {
                        replacement = $"({replacement})";
                    }
                }
                else
                {
                    replacement = "Context.Session.Id";
                }

                edits.Add((new TextSpan(match.Index, match.Length), replacement));
            }

            // views-webconfig-to-viewimports reads a printed value as text (ADR 0044): an int key's must read an int.
            foreach (Match match in PrintedText().Matches(content))
            {
                var key = match.Groups["key"].Value;
                if (objectKeys.Contains(key))
                {
                    edits.Add((new TextSpan(match.Index, match.Length), $"global::{rootNamespace}.{SessionObjects}.Get(Context, \"{key}\")"));
                }
                else if (!blocked.ContainsKey(key) && types.TryGetValue(key, out var written) && written.Count > 0 && written.All(t => t == Int))
                {
                    edits.Add((new TextSpan(match.Index, match.Length), $"Context.Session.GetInt32(\"{key}\")"));
                }
            }

            if (edits.Count > 0)
            {
                files[path] = ConstructorInjection.ApplyEdits(content, edits);
            }
        }

        if (objectKeys.Count > 0 && !project.Files.Any(f => IsSource(f.Key) && f.Value.Contains($"class {SessionObjects}", StringComparison.Ordinal)))
        {
            var newline = sources.Select(s => ConstructorInjection.NewlineOf(s.Content)).FirstOrDefault() ?? "\n";
            files[ConfigurationStaticAccessorCodemod.Folder(project) + SessionObjects + ".cs"] = ObjectsText(rootNamespace, newline);
        }

        if (files.Count > 0 && !sources.Any(s => s.Content.Contains("AddSession(", StringComparison.Ordinal)))
        {
            notes.Add($"{project.ProjectFile}: session is not set up: add builder.Services.AddSession() and app.UseSession(), "
                      + "or ISession throws when a request uses it.");
        }

        return files.Count == 0 && notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
    }

    private const string JsonPrefix = "Json:";

    /// <summary>The type a JSON-stored key holds (ADR 0122), or null for an int or string key.</summary>
    private static string? JsonType(string type) => type.StartsWith(JsonPrefix, StringComparison.Ordinal) ? type[JsonPrefix.Length..] : null;

    private static string Describe(string type) => JsonType(type) ?? (type == Int ? "int" : "string");

    /// <summary>
    /// What a read's <c>as T</c> says the key holds: <c>String</c> for <c>string</c>, <c>Int32</c> for <c>int?</c>, any
    /// other type to be stored as JSON (ADR 0122). Null when the read has no <c>as</c>.
    /// </summary>
    private static string? ReadAs(ElementAccessExpressionSyntax read) =>
        read.Parent is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AsExpression, Right: TypeSyntax type } cast && cast.Left == read
            ? type.ToString() switch
            {
                "string" or "String" or "System.String" => Text,
                "int?" or "Int32?" or "System.Int32?" => Int,
                var other => JsonPrefix + other,
            }
            : null;

    /// <summary>A string literal, or a <c>const string</c> field of the class the key is used in.</summary>
    private static string? KeyOf(ExpressionSyntax argument) => argument switch
    {
        LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal => literal.Token.ValueText,
        IdentifierNameSyntax name when argument.FirstAncestorOrSelf<ClassDeclarationSyntax>() is { } type
            => type.Members.OfType<FieldDeclarationSyntax>()
                .Where(f => f.Modifiers.Any(SyntaxKind.ConstKeyword))
                .SelectMany(f => f.Declaration.Variables)
                .Where(v => v.Identifier.ValueText == name.Identifier.ValueText)
                .Select(v => v.Initializer?.Value is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } value ? value.Token.ValueText : null)
                .FirstOrDefault(),
        _ => null,
    };

    /// <summary><c>CurrentHttpContext.Value.Session</c>, or <c>Ns.CurrentHttpContext.Value.Session</c>: already an <c>ISession</c>.</summary>
    private static bool IsCurrentSession(SyntaxNode node) =>
        node is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Session", Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Value" } value }
        && (value.Expression is IdentifierNameSyntax { Identifier.ValueText: "CurrentHttpContext" }
            || value.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "CurrentHttpContext" });

    /// <summary>
    /// A use of a local set once, from <c>CurrentHttpContext.Value.Session</c> or <c>cond ? that : null</c>, and never
    /// assigned again.
    /// </summary>
    private static bool SessionLocal(IdentifierNameSyntax name)
    {
        if (name.Parent is not ElementAccessExpressionSyntax and not MemberAccessExpressionSyntax
            || ((SyntaxNode?)name.FirstAncestorOrSelf<AccessorDeclarationSyntax>() ?? name.FirstAncestorOrSelf<BaseMethodDeclarationSyntax>()) is not { } scope)
        {
            return false;
        }

        var text = name.Identifier.ValueText;
        var locals = scope.DescendantNodes().OfType<VariableDeclaratorSyntax>().Where(v => v.Identifier.ValueText == text).ToList();
        return locals is [{ Initializer.Value: var value }]
               && (IsCurrentSession(value)
                   || value is ConditionalExpressionSyntax { WhenTrue: var whenTrue, WhenFalse: LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression } } && IsCurrentSession(whenTrue))
               && !scope.DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(a => a.Left is IdentifierNameSyntax target && target.Identifier.ValueText == text)
               && !scope.DescendantNodes().OfType<ParameterSyntax>().Any(p => p.Identifier.ValueText == text);
    }

    private static bool IsController(ClassDeclarationSyntax type) =>
        type.Identifier.ValueText.EndsWith("Controller", StringComparison.Ordinal)
        && type.BaseList is not null
        && !type.Members.Any(m => m switch
        {
            PropertyDeclarationSyntax p => p.Identifier.ValueText == "Session",
            FieldDeclarationSyntax f => f.Declaration.Variables.Any(v => v.Identifier.ValueText == "Session"),
            MethodDeclarationSyntax method => method.Identifier.ValueText == "Session",
            _ => false,
        });

    /// <summary>The ASP.NET Core text for a controller's own session, when <paramref name="node"/> is one.</summary>
    private static string? Receiver(SyntaxNode node) => node switch
    {
        IdentifierNameSyntax { Identifier.ValueText: "Session" } bare
            when !(bare.Parent is MemberAccessExpressionSyntax parent && parent.Name == bare)
                 && !(bare.Parent is NameEqualsSyntax or NameColonSyntax)
                 && !Declared(bare) => "HttpContext.Session",
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Session", Expression: IdentifierNameSyntax { Identifier.ValueText: "HttpContext" } or ThisExpressionSyntax } => "HttpContext.Session",
        _ => null,
    };

    /// <summary>Whether a local, parameter or lambda parameter named <c>Session</c> is in scope (roughly: in the method).</summary>
    private static bool Declared(SyntaxNode node) =>
        node.FirstAncestorOrSelf<MemberDeclarationSyntax>() is { } member
        && (member.DescendantNodes().OfType<VariableDeclaratorSyntax>().Any(v => v.Identifier.ValueText == "Session")
            || member.DescendantNodes().OfType<ParameterSyntax>().Any(p => p.Identifier.ValueText == "Session"));

    /// <summary>The ISession type of a stored value, or null when the syntax does not say.</summary>
    private static string? TypeOf(ExpressionSyntax value) => value switch
    {
        LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } or InterpolatedStringExpressionSyntax => Text,
        LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NumericLiteralExpression, Token.Value: int } => Int,
        BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } add
            when TypeOf(add.Left) == Text || TypeOf(add.Right) == Text => Text,
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ToString" }, ArgumentList.Arguments.Count: 0 } => Text,
        ParenthesizedExpressionSyntax inner => TypeOf(inner.Expression),
        IdentifierNameSyntax name => DeclaredType(name),
        _ => null,
    };

    /// <summary>The type of the parameter or local <paramref name="name"/> refers to, when declared as int or string.</summary>
    private static string? DeclaredType(IdentifierNameSyntax name)
    {
        var text = name.Identifier.ValueText;
        if (name.FirstAncestorOrSelf<BaseMethodDeclarationSyntax>() is not { } method)
        {
            return null;
        }

        var parameters = method.ParameterList.Parameters.Where(p => p.Identifier.ValueText == text).ToList();
        var locals = method.DescendantNodes().OfType<VariableDeclaratorSyntax>().Where(v => v.Identifier.ValueText == text).ToList();
        var lambdas = method.DescendantNodes().OfType<ParameterSyntax>().Count(p => p.Identifier.ValueText == text) - parameters.Count;
        if (parameters.Count + locals.Count != 1 || lambdas > 0)
        {
            return null;
        }

        if (parameters is [var parameter])
        {
            return parameter.Default is null && parameter.Modifiers.Count == 0 ? Named(parameter.Type) : null;
        }

        var local = locals[0];
        if (local.Parent is not VariableDeclarationSyntax declaration
            || local.Parent.Parent is not LocalDeclarationStatementSyntax { IsConst: false } statement
            || statement.Modifiers.Count > 0)
        {
            return null;
        }

        // Assigned again after it is declared: its value is no longer the declared one.
        if (method.DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(a => a.Left is IdentifierNameSyntax target && target.Identifier.ValueText == text))
        {
            return null;
        }

        return declaration.Type.IsVar ? local.Initializer?.Value is { } value && value is not IdentifierNameSyntax ? TypeOf(value) : null : Named(declaration.Type);
    }

    private static string? Named(TypeSyntax? type) => type?.ToString() switch
    {
        "int" or "Int32" or "System.Int32" => Int,
        "string" or "String" or "System.String" => Text,
        _ => null,
    };

    /// <summary>An operand of == or != whose other side is not null.</summary>
    private static bool Compared(ExpressionSyntax read) =>
        read.Parent is BinaryExpressionSyntax binary
        && (binary.IsKind(SyntaxKind.EqualsExpression) || binary.IsKind(SyntaxKind.NotEqualsExpression))
        && (binary.Left == read ? binary.Right : binary.Left) is not LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression };

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    private static bool IsView(string path) => path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase);

    /// <summary>A view's own <c>Session["K"]</c> or <c>Session.SessionID</c>.</summary>
    [GeneratedRegex(@"(?<![\w.])Session(\[""(?<key>[^""\\\r\n]+)""\]|\.SessionID(?!\w))")]
    private static partial Regex ViewSession();

    [GeneratedRegex(@"(?<![\w.])Context\.Session\.GetString\(""(?<key>[^""\\\r\n]+)""\)")]
    private static partial Regex PrintedText();

    [GeneratedRegex(@"\A\s*=(?!=)")]
    private static partial Regex Assigned();

    [GeneratedRegex(@"\A\s*[!=]=\s*(?!null(?![\w.]))")]
    private static partial Regex ComparedAfter();

    [GeneratedRegex(@"(?<!null\s*)[!=]=\s*\z")]
    private static partial Regex ComparedBefore();

    /// <summary>A view that declares a <c>Session</c> of its own.</summary>
    [GeneratedRegex(@"(@inject\s+\S+\s+Session\b)|(\b(var|string|object|dynamic|[A-Z]\w*)\s+Session\s*[=;{])")]
    private static partial Regex OwnSession();
}
