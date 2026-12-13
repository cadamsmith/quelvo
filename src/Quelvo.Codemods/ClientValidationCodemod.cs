using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// MVC 5's client validation becomes ASP.NET Core's (ADR 0208). Two shapes:
/// <list type="bullet">
/// <item>An adapter, <c>: DataAnnotationsModelValidator&lt;TAttribute&gt;</c>, becomes <c>: AttributeAdapterBase&lt;TAttribute&gt;</c>.
/// Its <c>(ModelMetadata, ControllerContext, TAttribute)</c> constructor becomes <c>(TAttribute, IStringLocalizer)</c>,
/// <c>GetClientValidationRules()</c> becomes <c>AddValidation(ClientModelValidationContext)</c>, and it gains
/// <c>GetErrorMessage</c>, which formats the attribute's message with the display name as MVC 5's <c>ErrorMessage</c> did.</item>
/// <item>An attribute that implements <c>IClientValidatable</c> implements <c>IClientModelValidator</c> instead, with
/// <c>GetClientValidationRules(metadata, context)</c> rewritten into <c>AddValidation</c>.</item>
/// </list>
/// </summary>
/// <remarks>
/// <para>Each rule becomes the attributes MVC 5's unobtrusive validation wrote for it: <c>data-val="true"</c>,
/// <c>data-val-{type}</c> with the message (or <c>""</c>), and <c>data-val-{type}-{name}</c> for each parameter,
/// added with <c>TryAdd</c> so an attribute already there is kept, as <c>MergeAttribute</c> does. A parameter that isn't
/// a string is written with <c>Convert.ToString(value, CultureInfo.InvariantCulture)</c>, as MVC 5 did.</para>
/// <para>The rules it reads: <c>new ModelClientValidationRule { ValidationType, ErrorMessage, ValidationParameters = { { name, value } } }</c>
/// and the <c>Required</c>, <c>Regex</c> and <c>EqualTo</c> rules, returned by <c>yield return</c>, in an array or list, or
/// none (<c>return null</c>, <c>yield break</c>). A class with anything else, or whose code reads <c>Metadata</c>,
/// <c>ControllerContext</c> or overrides <c>Validate</c>, is left with a note.</para>
/// <para>MVC 5 registered adapters with <c>DataAnnotationsModelValidatorProvider.RegisterAdapter</c>; ASP.NET Core needs an
/// <c>IValidationAttributeAdapterProvider</c>. That call is left to fail to compile, and each adapter gets a note: an
/// adapter nobody registers compiles and silently drops client validation.</para>
/// <para>A library on <c>Microsoft.NET.Sdk</c> gets the <c>Microsoft.AspNetCore.App</c> framework reference when a class is
/// rewritten (the types are in the shared framework).</para>
/// </remarks>
public sealed class ClientValidationCodemod : IProjectCodemod
{
    private const string Adapter = "DataAnnotationsModelValidator";
    private const string Validatable = "IClientValidatable";
    private const string Rules = "GetClientValidationRules";
    private const string Param = "context";

    public string Name => "client-validation";

    public bool CanApply(ProjectSnapshot project) =>
        project.Files.Any(f => IsSource(f.Key) && (f.Value.Contains(Adapter, StringComparison.Ordinal) || f.Value.Contains(Validatable, StringComparison.Ordinal)));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notes = new List<string>();
        foreach (var (path, content) in project.Files.Where(f => IsSource(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (!content.Contains(Adapter, StringComparison.Ordinal) && !content.Contains(Validatable, StringComparison.Ordinal))
            {
                continue;
            }

            var root = CSharpSyntaxTree.ParseText(content).GetRoot();
            var newline = ConstructorInjection.NewlineOf(content);
            var edits = new List<(TextSpan Span, string Text)>();
            var usings = new List<string>();
            foreach (var type in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                var name = type.Identifier.ValueText;
                if (type.BaseList?.Types.FirstOrDefault() is { Type: var first } && IsAdapterBase(first))
                {
                    var result = RewriteAdapter(type, content, newline);
                    if (result.Edits is { } adapterEdits)
                    {
                        edits.AddRange(adapterEdits);
                        usings.AddRange(["Microsoft.AspNetCore.Mvc.DataAnnotations", "Microsoft.AspNetCore.Mvc.ModelBinding.Validation", "Microsoft.Extensions.Localization"]);
                        if (adapterEdits.Any(e => e.Text.Contains("CultureInfo", StringComparison.Ordinal)))
                        {
                            usings.AddRange(["System", "System.Globalization"]);
                        }

                        notes.Add($"{path}: {name} is now an ASP.NET Core attribute adapter (ADR 0208). Register it through an "
                                  + "IValidationAttributeAdapterProvider: MVC 5's DataAnnotationsModelValidatorProvider.RegisterAdapter has no counterpart, "
                                  + "and an adapter nobody registers silently drops its client validation.");
                    }
                    else
                    {
                        notes.Add($"{path}: {name} is left as an MVC 5 DataAnnotationsModelValidator: {result.Why}. "
                                  + "Make it an AttributeAdapterBase by hand (ADR 0208).");
                    }
                }
                else if (type.BaseList?.Types.FirstOrDefault(t => IsValidatable(t.Type)) is { } validatable)
                {
                    var result = RewriteValidatable(type, validatable, content, newline);
                    if (result.Edits is { } validatableEdits)
                    {
                        edits.AddRange(validatableEdits);
                        usings.Add("Microsoft.AspNetCore.Mvc.ModelBinding.Validation");
                        if (validatableEdits.Any(e => e.Text.Contains("CultureInfo", StringComparison.Ordinal)))
                        {
                            usings.AddRange(["System", "System.Globalization"]);
                        }
                    }
                    else
                    {
                        notes.Add($"{path}: {name} is left implementing MVC 5's IClientValidatable: {result.Why}. "
                                  + "Make it an IClientModelValidator by hand (ADR 0208).");
                    }
                }
            }

            if (edits.Count == 0)
            {
                continue;
            }

            if (ConstructorInjection.AddUsings(root, content, newline, [.. usings.Distinct(StringComparer.Ordinal)]) is { } usingEdit)
            {
                edits.Add(usingEdit);
            }

            files[path] = ConstructorInjection.ApplyEdits(content, edits);
        }

        if (files.Count > 0 && AspNetCoreFrameworkReferenceCodemod.WithFrameworkReference(project.ProjectText) is { } projectText)
        {
            files[project.ProjectFile] = projectText;
        }

        return files.Count == 0 && notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
    }

    private static (List<(TextSpan Span, string Text)>? Edits, string Why) RewriteAdapter(ClassDeclarationSyntax type, string content, string newline)
    {
        var baseType = (GenericNameSyntax)Unqualified(type.BaseList!.Types[0].Type);
        if (baseType.TypeArgumentList.Arguments.Count != 1)
        {
            return (null, "it doesn't name one attribute type");
        }

        var attribute = baseType.TypeArgumentList.Arguments[0].ToString();
        if (type.Members.Any(m => m is MethodDeclarationSyntax { Identifier.ValueText: "Validate" }))
        {
            return (null, "it overrides Validate (server-side validation)");
        }

        if (type.DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => i.Identifier.ValueText is "Metadata" or "ControllerContext"
                && i.FirstAncestorOrSelf<ParameterSyntax>() is null && !IsMemberOfOther(i)))
        {
            return (null, "it reads Metadata or ControllerContext");
        }

        if (type.DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => i.Identifier.ValueText == Param && i.FirstAncestorOrSelf<ConstructorDeclarationSyntax>() is null))
        {
            return (null, $"it already uses the name '{Param}'");
        }

        var edits = new List<(TextSpan Span, string Text)> { (baseType.Span, $"AttributeAdapterBase<{attribute}>") };
        foreach (var constructor in type.Members.OfType<ConstructorDeclarationSyntax>())
        {
            var parameters = constructor.ParameterList.Parameters;
            if (parameters.Count != 3
                || constructor.Initializer is not { ThisOrBaseKeyword.ValueText: "base", ArgumentList.Arguments: { Count: 3 } arguments }
                || !arguments.Select(a => a.Expression.ToString()).SequenceEqual(parameters.Select(p => p.Identifier.ValueText))
                || UsesAny(constructor.Body ?? (SyntaxNode?)constructor.ExpressionBody, parameters[0].Identifier.ValueText, parameters[1].Identifier.ValueText))
            {
                return (null, "a constructor isn't (metadata, context, attribute) : base(metadata, context, attribute)");
            }

            var attributeName = parameters[2].Identifier.ValueText;
            edits.Add((constructor.ParameterList.Span, $"({parameters[2].Type} {attributeName}, IStringLocalizer stringLocalizer)"));
            edits.Add((constructor.Initializer.ArgumentList.Span, $"({attributeName}, stringLocalizer)"));
        }

        var rules = type.Members.OfType<MethodDeclarationSyntax>().Where(m => m.Identifier.ValueText == Rules).ToList();
        var indent = MemberIndent(type, content);
        if (rules.Count > 1 || rules is [{ ParameterList.Parameters.Count: > 0 }])
        {
            return (null, $"it has a {Rules} overload");
        }

        var added = new List<string>();
        if (rules is [var method])
        {
            var statements = Translate(method, message => ReplaceIdentifiers(message, new() { ["ErrorMessage"] = $"GetErrorMessage({Param})" }), null);
            if (statements.Lines is not { } lines)
            {
                return (null, statements.Why);
            }

            edits.Add((method.Span, Method(method, $"{Modifiers(method)} void AddValidation(ClientModelValidationContext {Param})", lines, content, newline)));
        }
        else
        {
            // MVC 5's DataAnnotationsModelValidator returned an IClientValidatable attribute's own rules.
            added.Add($"{indent}public override void AddValidation(ClientModelValidationContext {Param}){newline}{indent}{{{newline}"
                      + $"{indent}    (Attribute as IClientModelValidator)?.AddValidation({Param});{newline}{indent}}}{newline}");
        }

        if (!type.Members.Any(m => m is MethodDeclarationSyntax { Identifier.ValueText: "GetErrorMessage" }))
        {
            added.Add($"{indent}/// <summary>The attribute's message with the display name, as MVC 5's ErrorMessage (ADR 0208).</summary>{newline}"
                      + $"{indent}public override string GetErrorMessage(ModelValidationContextBase validationContext) =>{newline}"
                      + $"{indent}    GetErrorMessage(validationContext.ModelMetadata, validationContext.ModelMetadata.GetDisplayName());{newline}");
        }

        if (added.Count > 0)
        {
            // A blank line, then each member, at the start of the closing brace's line.
            var brace = type.CloseBraceToken.SpanStart;
            var lineStart = content.LastIndexOf('\n', brace - 1) + 1;
            var own = string.IsNullOrWhiteSpace(content[lineStart..brace]);
            edits.Add((new TextSpan(own ? lineStart : brace, 0),
                string.Concat(added.Select(a => newline + a)) + (own ? "" : ClassIndent(type, content))));
        }

        return (edits, "");
    }

    private static (List<(TextSpan Span, string Text)>? Edits, string Why) RewriteValidatable(ClassDeclarationSyntax type, BaseTypeSyntax validatable, string content, string newline)
    {
        var rules = type.Members.OfType<MethodDeclarationSyntax>().Where(m => m.Identifier.ValueText == Rules).ToList();
        if (rules is not [{ ParameterList.Parameters: { Count: 2 } parameters } method])
        {
            return (null, $"it doesn't have one {Rules}(metadata, context)");
        }

        var metadata = parameters[0].Identifier.ValueText;
        var controllerContext = parameters[1].Identifier.ValueText;
        if (metadata == Param || UsesAny(method.Body ?? (SyntaxNode?)method.ExpressionBody, controllerContext)
            || (controllerContext != Param && UsesAny(method.Body ?? (SyntaxNode?)method.ExpressionBody, Param)))
        {
            return (null, "its rules read the controller context");
        }

        var statements = Translate(method, message => ReplaceIdentifiers(message, new() { [metadata] = $"{Param}.ModelMetadata" }),
            value => ReplaceIdentifiers(value, new() { [metadata] = $"{Param}.ModelMetadata" }));
        if (statements.Lines is not { } lines)
        {
            return (null, statements.Why);
        }

        var signature = method.ExplicitInterfaceSpecifier is null
            ? $"{Modifiers(method)} void AddValidation(ClientModelValidationContext {Param})"
            : $"void IClientModelValidator.AddValidation(ClientModelValidationContext {Param})";
        return ([(validatable.Type.Span, "IClientModelValidator"), (method.Span, Method(method, signature, lines, content, newline))], "");
    }

    /// <summary>The statements that write a method's rules as attributes, or why it can't be read.</summary>
    private static (List<string>? Lines, string Why) Translate(MethodDeclarationSyntax method, Func<ExpressionSyntax, string> message, Func<ExpressionSyntax, string>? value)
    {
        value ??= e => e.ToString();
        var rules = new List<ExpressionSyntax>();
        IEnumerable<StatementSyntax> statements = method.Body?.Statements ?? [];
        if (method.ExpressionBody is { Expression: var body })
        {
            statements = [SyntaxFactory.ReturnStatement(body)];
        }

        foreach (var statement in statements)
        {
            switch (statement)
            {
                case ReturnStatementSyntax { Expression: null or LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression } }:
                case YieldStatementSyntax { RawKind: (int)SyntaxKind.YieldBreakStatement }:
                    break;
                case YieldStatementSyntax { RawKind: (int)SyntaxKind.YieldReturnStatement, Expression: { } rule }:
                    rules.Add(rule);
                    break;
                case ReturnStatementSyntax { Expression: { } returned } when Elements(returned) is { } elements:
                    rules.AddRange(elements);
                    break;
                default:
                    return (null, $"{Rules} does more than return rules");
            }
        }

        var lines = method.Body is { } block
            ? block.DescendantTrivia().Where(t => t.IsKind(SyntaxKind.SingleLineCommentTrivia) || t.IsKind(SyntaxKind.MultiLineCommentTrivia)).Select(t => t.ToString()).ToList()
            : [];
        if (rules.Count > 0)
        {
            lines.Add($"{Param}.Attributes.TryAdd(\"data-val\", \"true\");");
        }

        foreach (var rule in rules)
        {
            if (Rule(rule) is not { } read)
            {
                return (null, $"it builds a rule it can't read ({Truncate(rule.ToString())})");
            }

            lines.Add($"{Param}.Attributes.TryAdd({Key(read.Type, null)}, {Message(read.Message, message)});");
            foreach (var (name, parameter) in read.Parameters)
            {
                var text = value(parameter);
                lines.Add($"{Param}.Attributes.TryAdd({Key(read.Type, name)}, {(IsString(parameter) ? text : $"Convert.ToString({text}, CultureInfo.InvariantCulture)")});");
            }
        }

        return (lines, "");
    }

    /// <summary>MVC 5 wrote <c>rule.ErrorMessage ?? ""</c>: a message that could be null keeps that.</summary>
    private static string Message(ExpressionSyntax? expression, Func<ExpressionSyntax, string> message)
    {
        if (expression is null)
        {
            return "\"\"";
        }

        var text = message(expression);
        if (IsString(expression) || text.StartsWith($"GetErrorMessage({Param})", StringComparison.Ordinal) && text.Length == $"GetErrorMessage({Param})".Length)
        {
            return text;
        }

        return expression is IdentifierNameSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax or ElementAccessExpressionSyntax
            ? $"{text} ?? \"\""
            : $"({text}) ?? \"\"";
    }

    private static IEnumerable<ExpressionSyntax>? Elements(ExpressionSyntax returned) => returned switch
    {
        ImplicitArrayCreationExpressionSyntax array => array.Initializer.Expressions,
        ArrayCreationExpressionSyntax { Initializer: { } initializer } => initializer.Expressions,
        ArrayCreationExpressionSyntax { Type.RankSpecifiers: [{ Sizes: [LiteralExpressionSyntax { Token.ValueText: "0" }] }] } => [],
        ObjectCreationExpressionSyntax { Initializer: { RawKind: (int)SyntaxKind.CollectionInitializerExpression } initializer } creation
            when ConstructorInjection.SimpleName(creation.Type) is "List" or "Collection" => initializer.Expressions,
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name: GenericNameSyntax { Identifier.ValueText: "Empty" }, Expression: var owner } }
            when owner.ToString() is "Enumerable" or "System.Linq.Enumerable" => [],
        _ => null,
    };

    private sealed record ReadRule(ExpressionSyntax Type, ExpressionSyntax? Message, List<(ExpressionSyntax Name, ExpressionSyntax Value)> Parameters);

    private static ReadRule? Rule(ExpressionSyntax rule)
    {
        if (rule is not ObjectCreationExpressionSyntax creation)
        {
            return null;
        }

        var arguments = creation.ArgumentList?.Arguments.Select(a => a.Expression).ToList() ?? [];
        if (arguments.Any(a => a.Parent is ArgumentSyntax { NameColon: not null }))
        {
            return null;
        }

        static ExpressionSyntax Literal(string text) => SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(text));
        switch (ConstructorInjection.SimpleName(creation.Type))
        {
            case "ModelClientValidationRequiredRule" when arguments.Count == 1 && creation.Initializer is null:
                return new ReadRule(Literal("required"), arguments[0], []);
            case "ModelClientValidationRegexRule" when arguments.Count == 2 && creation.Initializer is null:
                return new ReadRule(Literal("regex"), arguments[0], [(Literal("pattern"), arguments[1])]);
            case "ModelClientValidationEqualToRule" when arguments.Count == 2 && creation.Initializer is null:
                return new ReadRule(Literal("equalto"), arguments[0], [(Literal("other"), arguments[1])]);
            case "ModelClientValidationRule" when arguments.Count == 0:
                break;
            default:
                return null;
        }

        ExpressionSyntax? type = null, message = null;
        var parameters = new List<(ExpressionSyntax, ExpressionSyntax)>();
        foreach (var expression in creation.Initializer?.Expressions ?? [])
        {
            if (expression is not AssignmentExpressionSyntax { Left: IdentifierNameSyntax { Identifier.ValueText: var property }, Right: var right })
            {
                return null;
            }

            switch (property)
            {
                case "ValidationType":
                    type = right;
                    break;
                case "ErrorMessage":
                    message = right;
                    break;
                case "ValidationParameters" when right is InitializerExpressionSyntax { RawKind: (int)SyntaxKind.CollectionInitializerExpression } pairs:
                    foreach (var pair in pairs.Expressions)
                    {
                        if (pair is not InitializerExpressionSyntax { RawKind: (int)SyntaxKind.ComplexElementInitializerExpression, Expressions: [var name, var parameter] })
                        {
                            return null;
                        }

                        parameters.Add((name, parameter));
                    }

                    break;
                default:
                    return null;
            }
        }

        return type is null ? null : new ReadRule(type, message, parameters);
    }

    /// <summary><c>"data-val-required"</c> for literals; an interpolated string otherwise.</summary>
    private static string Key(ExpressionSyntax type, ExpressionSyntax? name)
    {
        static string? Text(ExpressionSyntax? e) => e is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal ? literal.Token.ValueText : null;
        if (Text(type) is { } t && (name is null || Text(name) is not null))
        {
            return SyntaxFactory.Literal(name is null ? $"data-val-{t}" : $"data-val-{t}-{Text(name)}").Text;
        }

        static string Hole(ExpressionSyntax e) => Text(e) is { } literal ? literal.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal) : $"{{({e})}}";
        return name is null ? $"$\"data-val-{Hole(type)}\"" : $"$\"data-val-{Hole(type)}-{Hole(name)}\"";
    }

    /// <summary>A string literal, interpolated string, or <c>x.ToString()</c>: no conversion needed.</summary>
    private static bool IsString(ExpressionSyntax e) => e is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } or InterpolatedStringExpressionSyntax
        or InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ToString" }, ArgumentList.Arguments.Count: 0 };

    private static string ReplaceIdentifiers(ExpressionSyntax expression, Dictionary<string, string> replacements)
    {
        var text = expression.ToString();
        var edits = expression.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
            .Where(i => replacements.ContainsKey(i.Identifier.ValueText) && !IsMemberOfOther(i))
            .Select(i => i.Parent is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } access && access.Name == i
                ? (new TextSpan(access.Span.Start - expression.Span.Start, access.Span.Length), replacements[i.Identifier.ValueText])
                : (new TextSpan(i.Span.Start - expression.Span.Start, i.Span.Length), replacements[i.Identifier.ValueText]));
        return ConstructorInjection.ApplyEdits(text, edits);
    }

    /// <summary><c>x.Name</c> where <c>x</c> isn't <c>this</c>: another object's member, not this class's.</summary>
    private static bool IsMemberOfOther(IdentifierNameSyntax identifier) =>
        identifier.Parent is MemberAccessExpressionSyntax access && access.Name == identifier && access.Expression is not ThisExpressionSyntax
        || identifier.Parent is NameEqualsSyntax or NameColonSyntax
        || identifier.Parent is AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax { RawKind: (int)SyntaxKind.ObjectInitializerExpression } } assignment && assignment.Left == identifier;

    private static bool UsesAny(SyntaxNode? node, params string[] names) =>
        node?.DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => names.Contains(i.Identifier.ValueText) && !IsMemberOfOther(i)) == true;

    private static string Method(MethodDeclarationSyntax method, string signature, List<string> lines, string content, string newline)
    {
        var indent = ConstructorInjection.Indent(content, method);
        var ownLine = method.Body is null || method.ParameterList.GetTrailingTrivia().Any(t => t.IsKind(SyntaxKind.EndOfLineTrivia));
        var open = ownLine ? $"{newline}{indent}{{" : " {";
        var inner = indent + "    ";
        return signature + open + string.Concat(lines.Select(l => $"{newline}{inner}{l}")) + $"{newline}{indent}}}";
    }

    private static string Modifiers(MethodDeclarationSyntax method) => method.Modifiers.ToString();

    private static string MemberIndent(ClassDeclarationSyntax type, string content) =>
        type.Members.FirstOrDefault() is { } member ? ConstructorInjection.Indent(content, member) : ClassIndent(type, content) + "    ";

    private static string ClassIndent(ClassDeclarationSyntax type, string content) => ConstructorInjection.Indent(content, type);

    private static bool IsAdapterBase(TypeSyntax type) =>
        Unqualified(type) is GenericNameSyntax { Identifier.ValueText: Adapter }
        && (type is not QualifiedNameSyntax qualified || qualified.Left.ToString().Replace("global::", "", StringComparison.Ordinal) == "System.Web.Mvc");

    private static bool IsValidatable(TypeSyntax type) =>
        type.ToString().Replace("global::", "", StringComparison.Ordinal) is Validatable or "System.Web.Mvc." + Validatable;

    private static SimpleNameSyntax Unqualified(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax qualified => qualified.Right,
        AliasQualifiedNameSyntax alias => alias.Name,
        SimpleNameSyntax simple => simple,
        _ => SyntaxFactory.IdentifierName(type.ToString()),
    };

    private static string Truncate(string text) => text.Length <= 60 ? text : text[..57] + "...";

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
}
