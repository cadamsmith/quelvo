using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// One <c>BundleConfig</c> bundle as DragonBundles registers it: the files System.Web served, in its order, and the style
/// files whose <c>url()</c>s are served as written (all of them when <paramref name="KeepAllUrls"/>).
/// </summary>
internal sealed record BundleRegistration(bool Script, string Name, IReadOnlyList<string> Files, bool KeepAllUrls = false, IReadOnlyList<string>? KeepUrls = null)
{
    /// <summary>The CDN copy System.Web rendered instead of the bundle, with <c>UseCdn</c> on (ADR 0111).</summary>
    public string? Cdn { get; init; }

    /// <summary>The script expression that was falsy when the CDN copy did not load, so the bundle loaded instead.</summary>
    public string? CdnFallback { get; init; }
}

/// <summary>
/// <c>BundleConfig</c> to DragonBundles (ADR 0077). Each bundle keeps its URL and becomes an explicit file list: what
/// System.Web.Optimization 1.1.3 served with optimizations on (Release), worked out from the project's files with its
/// default ignore list, <c>.min</c> replacement and file-set ordering. When that cannot be worked out with certainty,
/// the method is left with a note.
/// </summary>
public sealed partial class GlobalAsaxProgramCodemod
{
    /// <summary>
    /// <c>BundleCollection.AddDefaultFileOrderings</c> (System.Web.Optimization 1.1.3): file sets moved to the front of
    /// a bundle, in this order. A pattern ending in <c>*</c> is a prefix.
    /// </summary>
    private static readonly string[][] FileSetOrder =
    [
        ["reset.css", "normalize.css"],
        ["jquery.js", "jquery-min.js", "jquery-*", "jquery-ui*", "jquery.ui*", "jquery.unobtrusive*", "jquery.validate*"],
        ["modernizr-*"],
        ["dojo.*"],
        ["mootools-core*", "mootools-*"],
        ["prototype.js", "prototype-*", "scriptaculous-*"],
        ["ext.js", "ext-*"],
    ];

    /// <summary><c>AddDefaultIgnorePatterns</c>: never served with optimizations on (<c>*.min.*</c> is only ignored with them off).</summary>
    private static readonly string[] IgnoredSuffixes = [".intellisense.js", "-vsdoc.js", ".debug.js", ".map"];

    [GeneratedRegex(@"url\(\s*['""]?(?!['""]|data:|[a-z][a-z0-9+.-]*://|/|#)", RegexOptions.IgnoreCase)]
    private static partial Regex RelativeUrl();

    // System.Web.Optimization's version expression, as DragonBundles' ADR 0009 pins it.
    private const string VersionExpression = @"(\d+(\s*\.\s*\d+){1,3})(-[a-z][0-9a-z-]*)?";

    [GeneratedRegex(@"@(?<kind>Scripts|Styles)\.Render\((?<args>[^()]*)\)")]
    private static partial Regex RenderCall();

    [GeneratedRegex(@"^\s*""(?<value>[^""\\]*)""\s*$")]
    private static partial Regex StringArgument();

    // DragonBundles' CssUrlRebaser expression, which decides what UseBundling serves from SourceRoot.
    [GeneratedRegex(@"url\(\s*(['""]?)(?<url>[^'""\)\s]+)\1\s*\)", RegexOptions.CultureInvariant)]
    private static partial Regex UrlTarget();

    [GeneratedRegex(@"@(?<kind>Scripts|Styles)\.Url\(\s*""(?<value>[^""\\]*)""\s*\)")]
    private static partial Regex UrlCall();

    [GeneratedRegex(@"\bBundles\b")]
    private static partial Regex BundlesName();

    private const string InjectBundleUrls = "@inject DragonBundles.IBundleUrls Bundles";

    [GeneratedRegex(@"(?<![\w.])(Scripts|Styles)\.(Render|RenderFormat|Url)\b")]
    private static partial Regex OptimizationCall();

    [GeneratedRegex(@"^[ \t]*@using[ \t]+System\.Web\.Optimization;?[ \t]*\r?\n", RegexOptions.Multiline)]
    private static partial Regex OptimizationUsing();

    private sealed partial class Translation
    {
        private Dictionary<string, string>? _paths;

        /// <summary>Every project file by its path in lower case, for System.Web's case-insensitive lookups.</summary>
        private Dictionary<string, string> Paths => _paths ??= project.Files.Keys
            .GroupBy(p => p.ToLowerInvariant())
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        /// <summary>The method's first statement was <c>FileSetOrderList.Clear()</c>: its bundles are served as listed (ADR 0179).</summary>
        private bool _fileSetsCleared;

        private static bool IsFileSetsClear(StatementSyntax statement, string parameter) =>
            statement is ExpressionStatementSyntax
            {
                Expression: InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax
                    {
                        Name.Identifier.ValueText: "Clear",
                        Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "FileSetOrderList", Expression: IdentifierNameSyntax target },
                    },
                    ArgumentList.Arguments.Count: 0,
                },
            } && target.Identifier.ValueText == parameter;

        /// <summary>
        /// The statements of a <c>BundleCollection</c> method, following a call to a helper in the same class that takes
        /// the collection (<c>RegisterIndividualAssets(bundles);</c>) into its statements (ADR 0179).
        /// </summary>
        private void BundleStatements(List<StatementSyntax> statements, string parameter, MethodDeclarationSyntax method, Translated result)
        {
            foreach (var statement in statements)
            {
                if (Helper(statement, parameter, method) is { } helper)
                {
                    result.ConsumedMethods.Add(helper);
                    BundleMethodChecks(helper, result);
                    BundleStatements(helper.Body!.Statements.ToList(), helper.ParameterList.Parameters[0].Identifier.ValueText, helper, result);
                    continue;
                }

                if (Bundle(statement, parameter, result) is { } problem)
                {
                    result.Problems.Add($"line {Line(statement)} `{statement.ToString().Split('\n')[0].Trim()}`" + (problem.Length > 0 ? $" ({problem})" : ""));
                }
            }
        }

        /// <summary>
        /// <c>Helper(bundles);</c>: a static method of the same class, with a block body and one <c>BundleCollection</c>
        /// parameter, that nothing else in the project calls; otherwise null.
        /// </summary>
        private MethodDeclarationSyntax? Helper(StatementSyntax statement, string parameter, MethodDeclarationSyntax caller)
        {
            if (statement is not ExpressionStatementSyntax
                {
                    Expression: InvocationExpressionSyntax
                    {
                        Expression: IdentifierNameSyntax name,
                        ArgumentList.Arguments: [{ Expression: IdentifierNameSyntax argument, RefKindKeyword.RawKind: 0 }],
                    },
                } || argument.Identifier.ValueText != parameter || caller.Parent is not ClassDeclarationSyntax type)
            {
                return null;
            }

            var helpers = type.Members.OfType<MethodDeclarationSyntax>().Where(m => m.Identifier.ValueText == name.Identifier.ValueText).ToList();
            if (helpers is not [var helper] || helper == caller || helper.Body is null || !helper.Modifiers.Any(SyntaxKind.StaticKeyword)
                || helper.ParameterList.Parameters is not [{ Type: { } parameterType }] || SimpleName(parameterType) != "BundleCollection")
            {
                return null;
            }

            var calls = sources.Sum(s => s.Root.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Count(i => i.Identifier.ValueText == helper.Identifier.ValueText && i.Parent is InvocationExpressionSyntax or MemberAccessExpressionSyntax));
            return calls == 1 ? helper : null;
        }

        /// <summary>One statement of a <c>BundleCollection</c> method: null when it translated, else why not ("" for no reason beyond the statement).</summary>
        private string? Bundle(StatementSyntax statement, string parameter, Translated result)
        {
            // Optimizations on is what Release did anyway; any other value is not.
            if (statement is ExpressionStatementSyntax
                {
                    Expression: AssignmentExpressionSyntax
                    {
                        Left: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "EnableOptimizations", Expression: var owner },
                        Right: var value,
                    },
                } && SimpleName(owner) == "BundleTable")
            {
                return value.IsKind(SyntaxKind.TrueLiteralExpression) ? null : "optimizations are switched by code";
            }

            // bundles.UseCdn = true: bundles with a CDN path render it, as System.Web did (ADR 0111).
            if (statement is ExpressionStatementSyntax
                {
                    Expression: AssignmentExpressionSyntax
                    {
                        Left: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "UseCdn", Expression: IdentifierNameSyntax cdnOwner },
                        Right: var useCdn,
                    },
                } && cdnOwner.Identifier.ValueText == parameter)
            {
                if (!useCdn.IsKind(SyntaxKind.TrueLiteralExpression) && !useCdn.IsKind(SyntaxKind.FalseLiteralExpression))
                {
                    return "the CDN is switched by code";
                }

                result.UseCdn = useCdn.IsKind(SyntaxKind.TrueLiteralExpression);
                return null;
            }

            // var x = new ScriptBundle(...).Include(...); then x.Orderer = new T(); then bundles.Add(x); (ADR 0087).
            if (statement is LocalDeclarationStatementSyntax { Declaration.Variables: [{ Identifier.ValueText: var variable, Initializer.Value: var built }] })
            {
                return BundleVariable(statement, variable, built, parameter, result);
            }

            if (statement is ExpressionStatementSyntax
                {
                    Expression: AssignmentExpressionSyntax
                    {
                        Left: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Orderer", Expression: IdentifierNameSyntax orderedVariable },
                    },
                } && _bundleVariables.TryGetValue(orderedVariable.Identifier.ValueText, out var pending) && pending.Orderer == statement)
            {
                return null;
            }

            if (statement is ExpressionStatementSyntax
                {
                    Expression: AssignmentExpressionSyntax
                    {
                        Left: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "CdnFallbackExpression", Expression: IdentifierNameSyntax fallbackVariable },
                    },
                } && _bundleVariables.TryGetValue(fallbackVariable.Identifier.ValueText, out var withFallback) && withFallback.FallbackStatement == statement)
            {
                return null;
            }

            if (statement is not ExpressionStatementSyntax
                {
                    Expression: InvocationExpressionSyntax
                    {
                        Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Add", Expression: IdentifierNameSyntax target },
                        ArgumentList.Arguments: [{ Expression: var added }],
                    },
                } || target.Identifier.ValueText != parameter)
            {
                return "";
            }

            if (added is IdentifierNameSyntax addedVariable && _bundleVariables.TryGetValue(addedVariable.Identifier.ValueText, out var variableBundle))
            {
                return AddBundle(variableBundle.Built, result, variableBundle.Orderer is not null || _fileSetsCleared, variableBundle.Fallback);
            }

            return AddBundle(added, result, asListed: _fileSetsCleared);
        }

        /// <summary>
        /// A bundle built in a variable, waiting for its <c>bundles.Add</c>: the identity orderer set on it, and the CDN
        /// fallback expression (ADR 0111).
        /// </summary>
        private sealed record BundleVariableUse(ExpressionSyntax Built, StatementSyntax? Orderer, StatementSyntax? FallbackStatement = null, string? Fallback = null);

        private readonly Dictionary<string, BundleVariableUse> _bundleVariables = new(StringComparer.Ordinal);

        /// <summary>
        /// <c>var x = new ScriptBundle(...).Include(...);</c>: translated when the rest of the method uses <c>x</c> only in
        /// <c>x.Orderer = new T();</c> (an orderer that returns the files as they come) and then <c>bundles.Add(x);</c>.
        /// </summary>
        private string? BundleVariable(StatementSyntax declaration, string variable, ExpressionSyntax built, string parameter, Translated result)
        {
            var body = (BlockSyntax)declaration.Parent!;
            var uses = body.Statements.SkipWhile(s => s != declaration).Skip(1)
                .Where(s => s.DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => i.Identifier.ValueText == variable))
                .ToList();
            var add = uses.LastOrDefault();
            var middle = uses.Count > 1 ? uses.Take(uses.Count - 1).ToList() : [];
            var orderers = middle.Where(s => IsAssignmentTo(s, variable, "Orderer")).ToList();
            var fallbacks = middle.Where(s => IsAssignmentTo(s, variable, "CdnFallbackExpression")).ToList();
            var orderer = orderers.FirstOrDefault();
            string? fallback = null;
            if (fallbacks is [ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Right: var fallbackValue } }])
            {
                fallback = Literal(fallbackValue);
                if (fallback is null)
                {
                    return "a CDN fallback expression that is not a string literal";
                }
            }

            if (uses.Count == 0 || orderers.Count > 1 || fallbacks.Count > 1 || orderers.Count + fallbacks.Count != middle.Count
                || add is not ExpressionStatementSyntax
                {
                    Expression: InvocationExpressionSyntax
                    {
                        Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Add", Expression: IdentifierNameSyntax target },
                        ArgumentList.Arguments: [{ Expression: IdentifierNameSyntax addedVariable }],
                    },
                }
                || target.Identifier.ValueText != parameter || addedVariable.Identifier.ValueText != variable)
            {
                return "a bundle built in a variable that is used for more than an orderer and bundles.Add";
            }

            if (orderer is not null)
            {
                if (orderer is not ExpressionStatementSyntax
                    {
                        Expression: AssignmentExpressionSyntax
                        {
                            Left: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Orderer", Expression: IdentifierNameSyntax ordered },
                            Right: ObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 0, Initializer: null } creation,
                        },
                    } || ordered.Identifier.ValueText != variable)
                {
                    return "a bundle built in a variable that is used for more than an orderer and bundles.Add";
                }

                if (IdentityOrderer(SimpleName(creation.Type), body) is not { } type)
                {
                    return $"{creation.Type} is not an orderer used only here that returns the files as they come";
                }

                result.ConsumedTypes.Add(type);
            }

            _bundleVariables[variable] = new BundleVariableUse(built, orderer, fallbacks.FirstOrDefault(), fallback);
            return null;
        }

        private static bool IsAssignmentTo(StatementSyntax statement, string variable, string property) =>
            statement is ExpressionStatementSyntax
            {
                Expression: AssignmentExpressionSyntax
                {
                    RawKind: (int)SyntaxKind.SimpleAssignmentExpression,
                    Left: MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name, Expression: IdentifierNameSyntax target },
                },
            } && name == property && target.Identifier.ValueText == variable;

        /// <summary>
        /// The project's <c>IBundleOrderer</c> named <paramref name="name"/> when its <c>OrderFiles</c> returns its files
        /// parameter as it is and nothing outside <paramref name="method"/> uses it; otherwise null.
        /// </summary>
        private ClassDeclarationSyntax? IdentityOrderer(string name, BlockSyntax method)
        {
            var types = sources.SelectMany(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>()).Where(c => c.Identifier.ValueText == name).ToList();
            if (types is not [var type]
                || type.BaseList?.Types.Any(b => SimpleName(b.Type) == "IBundleOrderer") != true
                || type.Members is not [MethodDeclarationSyntax { Identifier.ValueText: "OrderFiles", ParameterList.Parameters: [_, var files] } orderFiles])
            {
                return null;
            }

            var returned = orderFiles switch
            {
                { ExpressionBody.Expression: var e } => e,
                { Body.Statements: [ReturnStatementSyntax { Expression: var e }] } => e,
                _ => null,
            };
            if (returned is not IdentifierNameSyntax identifier || identifier.Identifier.ValueText != files.Identifier.ValueText)
            {
                return null;
            }

            var usedElsewhere = sources.Any(s => s.Root.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Any(i => i.Identifier.ValueText == name && (i.SyntaxTree != method.SyntaxTree || !method.Span.Contains(i.Span))));
            return usedElsewhere ? null : type;
        }

        /// <summary>
        /// The project's <c>IItemTransform</c> named <paramref name="name"/> when its one method returns
        /// <c>new CssRewriteUrlTransform().Process(path, input)</c> with the same input, and nothing outside the bundle
        /// method uses it; else null.
        /// </summary>
        private ClassDeclarationSyntax? CssRewriteWrapper(string name, SyntaxNode use)
        {
            var types = sources.SelectMany(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>()).Where(c => c.Identifier.ValueText == name).ToList();
            if (types is not [var type]
                || type.BaseList?.Types.Any(b => SimpleName(b.Type) == "IItemTransform") != true
                || type.Members is not [MethodDeclarationSyntax { Identifier.ValueText: "Process", ParameterList.Parameters: [_, var input] } process])
            {
                return null;
            }

            var returned = process switch
            {
                { ExpressionBody.Expression: var e } => e,
                { Body.Statements: [ReturnStatementSyntax { Expression: var e }] } => e,
                _ => null,
            };
            if (returned is not InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Process", Expression: ObjectCreationExpressionSyntax inner },
                    ArgumentList.Arguments: [_, { Expression: IdentifierNameSyntax passed }],
                }
                || SimpleName(inner.Type) != "CssRewriteUrlTransform" || inner.ArgumentList is { Arguments.Count: > 0 }
                || passed.Identifier.ValueText != input.Identifier.ValueText)
            {
                return null;
            }

            var method = use.FirstAncestorOrSelf<BaseMethodDeclarationSyntax>();
            var usedElsewhere = sources.Any(s => s.Root.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Any(i => i.Identifier.ValueText == name && (method is null || i.SyntaxTree != method.SyntaxTree || !method.Span.Contains(i.Span))));
            return usedElsewhere ? null : type;
        }

        /// <summary>
        /// Registers one bundle expression (<c>new ScriptBundle(path).Include(...)</c>); with <paramref name="asListed"/>,
        /// its orderer returned the files as they came, so <c>DefaultBundleOrderer</c>'s re-sort is skipped.
        /// </summary>
        private string? AddBundle(ExpressionSyntax added, Translated result, bool asListed, string? fallback = null)
        {
            var includes = new List<IReadOnlyList<ArgumentSyntax>>();
            var expression = added;
            while (expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: var method, Expression: var inner } } include
                   && method is "Include" or "IncludeDirectory")
            {
                if (method == "IncludeDirectory")
                {
                    // ADR 0179: IncludeDirectory(dir, "*.js") serves what Include("dir/*.js") does (DragonBundles ADR 0018).
                    // With subdirectories, only one level was measured: left.
                    if (include.ArgumentList.Arguments is not [var directory, var search, ..] arguments
                        || (arguments.Count == 3 && !arguments[2].Expression.IsKind(SyntaxKind.FalseLiteralExpression)) || arguments.Count > 3
                        || Literal(directory.Expression) is not { } folder || Literal(search.Expression) is not { } searchPattern)
                    {
                        return "an IncludeDirectory with subdirectories, a transform or arguments that are not string literals";
                    }

                    var pattern = folder.TrimEnd('/') + "/" + searchPattern;
                    includes.Insert(0, [SyntaxFactory.Argument(SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(pattern)))]);
                }
                else
                {
                    includes.Insert(0, [.. include.ArgumentList.Arguments]);
                }

                expression = inner;
            }

            if (expression is not ObjectCreationExpressionSyntax { ArgumentList.Arguments: [var pathArgument, ..] constructorArguments, Initializer: null } creation
                || constructorArguments.Count > 2
                || Literal(pathArgument.Expression) is not { } name)
            {
                return "";
            }

            // new ScriptBundle(path, cdnPath): the CDN copy, rendered when UseCdn is on (ADR 0111).
            string? cdn = null;
            if (constructorArguments.Count == 2 && (constructorArguments[1].NameColon is not null || Literal(constructorArguments[1].Expression) is not { } cdnPath || !Uri.IsWellFormedUriString(cdnPath, UriKind.Absolute)))
            {
                return "a CDN path that is not an absolute URL literal";
            }
            else if (constructorArguments.Count == 2)
            {
                cdn = Literal(constructorArguments[1].Expression);
            }

            var kind = SimpleName(creation.Type);
            if (kind is not ("ScriptBundle" or "StyleBundle"))
            {
                return $"a {kind}: DragonBundles registers script and style bundles only";
            }

            var script = kind == "ScriptBundle";
            if (cdn is not null && !script)
            {
                return "a style bundle with a CDN path";
            }

            if (!name.StartsWith("~/", StringComparison.Ordinal))
            {
                return "a bundle path that does not start with ~/";
            }

            if (result.Bundles.Any(b => b.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                return $"{name} is registered twice";
            }

            var patterns = new List<string>();
            var unrewritten = new List<string>();
            var rewritten = new List<string>();
            foreach (var arguments in includes)
            {
                // StyleBundle.Include(path, new CssRewriteUrlTransform()): DragonBundles' default, url()s rebased to the file's folder.
                // A project class that only hands the file to CssRewriteUrlTransform with its path made absolute (the usual
                // fix for an app in a virtual directory) rebases the same way at the root: read as CssRewriteUrlTransform.
                if (!script && arguments is [var only, { Expression: ObjectCreationExpressionSyntax transform }]
                    && transform.ArgumentList is null or { Arguments.Count: 0 }
                    && Literal(only.Expression) is { } path
                    && (SimpleName(transform.Type) == "CssRewriteUrlTransform"
                        || CssRewriteWrapper(SimpleName(transform.Type), added) is not null))
                {
                    if (CssRewriteWrapper(SimpleName(transform.Type), added) is { } wrapper)
                    {
                        result.ConsumedTypes.Add(wrapper);
                    }

                    patterns.Add(path);
                    rewritten.Add(path);
                    continue;
                }

                if (arguments.Any(a => Literal(a.Expression) is null))
                {
                    return "an Include argument that is not a string literal";
                }

                patterns.AddRange(arguments.Select(a => Literal(a.Expression)!));
                unrewritten.AddRange(arguments.Select(a => Literal(a.Expression)!));
            }

            if (patterns.Count == 0)
            {
                return "an empty bundle";
            }

            if (Served(patterns, script, asListed) is not { } served)
            {
                return _problem;
            }

            if (_skipped.Count > 0)
            {
                result.Notes.Add($"{name}: System.Web skipped {string.Join(", ", _skipped)}, which match no file, and so does the "
                                 + "translation (DragonBundles ADR 0018, ADR 0179).");
            }

            // Every file missing: System.Web served an empty bundle. Left out when nothing names it; DragonBundles' answer
            // for a bundle of no files is not pinned (ADR 0179).
            if (served.Count == 0)
            {
                var here = sources.FirstOrDefault(s => s.Root.SyntaxTree == added.SyntaxTree)?.Path;
                if (project.Files.Any(f => f.Key != here && f.Value.Contains('"' + name + '"', StringComparison.Ordinal)))
                {
                    return $"every file in {name} is missing, so System.Web served it empty, and a page uses it";
                }

                result.Notes.Add($"{name} is not registered: every file it lists is missing, so System.Web served it empty, and no "
                                 + "page or code names it (ADR 0179).");
                return null;
            }

            if (script)
            {
                result.Bundles.Add(new BundleRegistration(script, name, served) { Cdn = cdn, CdnFallback = cdn is null ? null : fallback });
                return null;
            }

            if (KeptUrls(name, unrewritten, rewritten, served) is not { } kept)
            {
                return _problem;
            }

            // No CssRewriteUrlTransform anywhere: the whole bundle as written. Otherwise only the files where it matters.
            var all = kept.Count > 0 && rewritten.Count == 0;
            result.Bundles.Add(new BundleRegistration(script, name, served, all, all ? null : kept));
            return null;
        }

        /// <summary>
        /// Legacy served a CSS file without <c>CssRewriteUrlTransform</c> unchanged at the bundle URL, so its relative
        /// <c>url()</c>s resolved against the bundle's folder; DragonBundles rebases them to the file's own folder unless told
        /// to keep them (<c>RebaseUrls</c>, <c>KeepUrlsIn</c>). The served files where the two differ, or null (with
        /// <see cref="_problem"/> set) when legacy's choice for one of them is not known.
        /// </summary>
        private List<string>? KeptUrls(string name, List<string> unrewritten, List<string> rewritten, List<string> served)
        {
            HashSet<string> AsServed(List<string> patterns)
            {
                var listed = patterns.SelectMany(p => Expand(p) ?? []).ToList();
                return new HashSet<string>(listed.Concat(Replace(listed)).Select(Url), StringComparer.OrdinalIgnoreCase);
            }

            var asIs = AsServed(unrewritten);
            var rebased = AsServed(rewritten);
            var bundleFolder = name[..(name.LastIndexOf('/') + 1)];
            var kept = new List<string>();
            foreach (var url in served.Where(asIs.Contains))
            {
                if (url[..(url.LastIndexOf('/') + 1)].Equals(bundleFolder, StringComparison.OrdinalIgnoreCase)
                    || Find(url[2..]) is not { } path || !RelativeUrl().IsMatch(project.Files[path]))
                {
                    continue;
                }

                if (rebased.Contains(url))
                {
                    _problem = $"{url} is included both with and without CssRewriteUrlTransform";
                    return null;
                }

                kept.Add(url);
            }

            return kept;
        }

        /// <summary>
        /// The one directive shape that changes nothing the codemod models: <c>#if !DEBUG</c>, then only
        /// <c>BundleTable.EnableOptimizations = true;</c>, then <c>#endif</c>. It switched on in Release what Release did
        /// anyway, and the codemod translates Release (ADR 0111).
        /// </summary>
        private static bool ReleaseOnlyOptimizations(BlockSyntax body)
        {
            var directives = body.DescendantTrivia(descendIntoTrivia: true).Where(t => t.IsDirective).Select(t => t.GetStructure()).ToList();
            if (directives is not [IfDirectiveTriviaSyntax { Condition: PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression, Operand: IdentifierNameSyntax { Identifier.ValueText: "DEBUG" } } } start, EndIfDirectiveTriviaSyntax end])
            {
                return false;
            }

            var inside = body.Statements.Where(s => s.SpanStart > start!.Span.End && s.Span.End < end!.SpanStart).ToList();
            return inside is [ExpressionStatementSyntax
            {
                Expression: AssignmentExpressionSyntax
                {
                    Left: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "EnableOptimizations", Expression: var owner },
                    Right: LiteralExpressionSyntax { RawKind: (int)SyntaxKind.TrueLiteralExpression },
                },
            }] && SimpleName(owner) == "BundleTable";
        }

        /// <summary>What outside the statements decides whether a <c>BundleCollection</c> method can be trusted.</summary>
        private void BundleMethodChecks(MethodDeclarationSyntax method, Translated result)
        {
            // Parsed with no symbols defined, an #if picks a branch silently, and the file is deleted with the other one.
            if (method.Body?.DescendantTrivia(descendIntoTrivia: true).Any(t => t.IsDirective) == true && !ReleaseOnlyOptimizations(method.Body))
            {
                result.Problems.Add("preprocessor directives, whose inactive branches it cannot see");
            }

            // UseCdn set anywhere else decides what pages render, as EnableOptimizations does.
            foreach (var source in sources)
            {
                foreach (var assignment in source.Root.DescendantNodes().OfType<AssignmentExpressionSyntax>()
                             .Where(a => a.Left is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "UseCdn" }
                                         && (a.SyntaxTree != method.SyntaxTree || !method.Span.Contains(a.Span))))
                {
                    result.Problems.Add($"{source.Path} line {Line(assignment)} `{assignment}`, so whether pages used the CDN is not known");
                }
            }

            // Optimizations switched off (or by code) elsewhere means production served the separate files, not these lists.
            foreach (var source in sources)
            {
                foreach (var assignment in source.Root.DescendantNodes().OfType<AssignmentExpressionSyntax>()
                             .Where(a => a.Left is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "EnableOptimizations" }
                                         && !a.Right.IsKind(SyntaxKind.TrueLiteralExpression)
                                         && (a.SyntaxTree != method.SyntaxTree || !method.Span.Contains(a.Span))))
                {
                    result.Problems.Add($"{source.Path} line {Line(assignment)} `{assignment}`, so what Release served is not known");
                }
            }
        }

        private string _problem = "";

        /// <summary>The patterns of the last <see cref="Served"/> call that matched no file, which System.Web skipped.</summary>
        private List<string> _skipped = [];

        /// <summary>
        /// The files System.Web served for <paramref name="patterns"/> with optimizations on, as <c>~/</c> paths, or null
        /// (with <see cref="_problem"/> set) when that is not certain from the project's files.
        /// </summary>
        private List<string>? Served(List<string> patterns, bool script, bool asListed = false)
        {
            _problem = "";
            _skipped = [];
            var files = new List<string>();
            foreach (var pattern in patterns)
            {
                if (Expand(pattern) is not { } matched)
                {
                    return null;
                }

                // System.Web skipped an Include that matched no file (DragonBundles ADR 0018).
                if (matched.Count == 0)
                {
                    _skipped.Add(pattern);
                }

                // A pattern's files come in the folder listing's order, ordinal and case-insensitive (DragonBundles ADR 0018),
                // so a bundle served as listed keeps them in it (ADR 0179).
                files.AddRange(matched);
            }

            // Not pinned by the source: whether ordering runs before or after the .min replacement. Both must agree.
            List<string>? Sort(List<string> list) => asListed ? list : Order(list);
            var served = Sort(Replace(files));
            var other = Sort(files) is { } ordered ? Replace(ordered) : null;
            if (served is null || other is null || !served.SequenceEqual(other, StringComparer.Ordinal))
            {
                _problem = Uncertain;
                return null;
            }

            var extension = script ? ".js" : ".css";
            if (served.FirstOrDefault(f => !f.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) is { } wrong)
            {
                _problem = $"{Url(wrong)} is not a {extension} file";
                return null;
            }

            return [.. served.Select(Url)];
        }

        /// <summary>The project files one <c>Include</c> path matched, System.Web's way: <c>{version}</c>, a prefix or suffix <c>*</c>, or a file.</summary>
        private List<string>? Expand(string pattern)
        {
            if (!pattern.StartsWith("~/", StringComparison.Ordinal))
            {
                _problem = $"{pattern} does not start with ~/";
                return null;
            }

            var slash = pattern.LastIndexOf('/');
            var folder = pattern[2..(slash + 1)];
            var fileName = pattern[(slash + 1)..];
            var version = fileName.IndexOf("{version}", StringComparison.Ordinal);
            var star = fileName.IndexOf('*', StringComparison.Ordinal);
            if (folder.Contains('*', StringComparison.Ordinal) || folder.Contains('{', StringComparison.Ordinal))
            {
                _problem = $"{pattern} has a wildcard in its folder";
                return null;
            }

            if (version < 0 && star < 0)
            {
                if (Find(folder + fileName) is not { } file)
                {
                    return [];
                }

                if (IsIgnored(file))
                {
                    _problem = $"{pattern} is a file System.Web ignores";
                    return null;
                }

                return [file];
            }

            Regex match;
            if (version >= 0 && star < 0 && fileName.IndexOf("{version}", version + 1, StringComparison.Ordinal) < 0)
            {
                match = new Regex("^" + Regex.Escape(fileName[..version]) + VersionExpression + Regex.Escape(fileName[(version + "{version}".Length)..]) + "$",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            else if (version < 0 && fileName.Count(c => c == '*') == 1 && (star == 0 || star == fileName.Length - 1))
            {
                match = new Regex(star == 0 ? Regex.Escape(fileName[1..]) + "$" : "^" + Regex.Escape(fileName[..^1]),
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            else
            {
                _problem = $"{pattern} is a pattern System.Web does not take";
                return null;
            }

            // The folder listing's order, as System.Web served it: by name, ordinal and case-insensitive
            // (DragonBundles ADR 0018). A pattern that matches nothing is skipped.
            return [.. Folder(folder).Where(f => match.IsMatch(FileName(f)) && !IsIgnored(f)).OrderBy(FileName, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>A file by its <c>~/</c>-relative path, in <c>wwwroot</c> if it has moved there; with its real casing.</summary>
        private string? Find(string relative) =>
            Paths.GetValueOrDefault(("wwwroot/" + relative).ToLowerInvariant()) ?? Paths.GetValueOrDefault(relative.ToLowerInvariant());

        /// <summary>The files directly in a <c>~/</c>-relative folder, from <c>wwwroot</c> when it has that folder.</summary>
        private List<string> Folder(string relative)
        {
            var moved = ("wwwroot/" + relative).ToLowerInvariant();
            var root = Paths.Keys.Any(p => p.StartsWith(moved, StringComparison.Ordinal) && p.LastIndexOf('/') == moved.Length - 1)
                ? moved
                : relative.ToLowerInvariant();
            return [.. Paths.Where(p => p.Key.StartsWith(root, StringComparison.Ordinal) && p.Key.LastIndexOf('/') == root.Length - 1).Select(p => p.Value)];
        }

        private static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];

        private static bool IsIgnored(string path) => IgnoredSuffixes.Any(s => path.EndsWith(s, StringComparison.OrdinalIgnoreCase));

        private static string Url(string path) => "~/" + (path.StartsWith("wwwroot/", StringComparison.Ordinal) ? path["wwwroot/".Length..] : path);

        /// <summary><c>FileExtensionReplacementList</c> with optimizations on: <c>x.js</c> is served from <c>x.min.js</c> when that exists.</summary>
        private List<string> Replace(List<string> files)
        {
            var result = new List<string>();
            foreach (var file in files)
            {
                var dot = file.LastIndexOf('.');
                var replaced = dot > file.LastIndexOf('/') && Paths.GetValueOrDefault((file[..dot] + ".min" + file[dot..]).ToLowerInvariant()) is { } min ? min : file;
                if (!result.Contains(replaced, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(replaced);
                }
            }

            return result;
        }

        private const string Uncertain = "System.Web's order for these files cannot be told from the source; list them by hand";

        /// <summary>
        /// <paramref name="paths"/> in file name order, or null when that order depends on the sort. .NET Framework sorted
        /// with Windows' culture rules, which weigh punctuation differently from an ordinal sort; ASCII letters and digits
        /// compare the same in both, ignoring case. So two neighbours are certain only when the first character that
        /// tells them apart is one of those on both sides.
        /// </summary>
        private static List<string>? Sorted(IEnumerable<string> paths)
        {
            var sorted = paths.OrderBy(FileName, StringComparer.OrdinalIgnoreCase).ThenBy(p => p, StringComparer.Ordinal).ToList();
            for (var i = 1; i < sorted.Count; i++)
            {
                var (a, b) = (FileName(sorted[i - 1]), FileName(sorted[i]));
                var at = 0;
                while (at < a.Length && at < b.Length && char.ToUpperInvariant(a[at]) == char.ToUpperInvariant(b[at]))
                {
                    at++;
                }

                if (at == a.Length || at == b.Length || !char.IsAsciiLetterOrDigit(a[at]) || !char.IsAsciiLetterOrDigit(b[at]))
                {
                    return null;
                }
            }

            return sorted;
        }

        /// <summary><c>DefaultBundleOrderer</c>: the file sets first, prefix matches sorted, then everything else as listed; null when a sort is uncertain.</summary>
        private static List<string>? Order(List<string> files)
        {
            var byName = files.GroupBy(FileName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var result = new List<string>();
            foreach (var pattern in FileSetOrder.SelectMany(s => s))
            {
                List<string> names;
                if (!pattern.EndsWith('*'))
                {
                    names = byName.ContainsKey(pattern) ? [pattern] : [];
                }
                else if (Sorted(byName.Keys.Where(n => n.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase))) is { } sorted)
                {
                    names = sorted;
                }
                else
                {
                    return null;
                }

                foreach (var file in names.SelectMany(n => byName[n]))
                {
                    if (!result.Contains(file, StringComparer.OrdinalIgnoreCase))
                    {
                        result.Add(file);
                    }
                }
            }

            result.AddRange(files.Where(f => !result.Contains(f, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase));
            return result;
        }

        private static string UseBundling(List<BundleRegistration> bundles)
        {
            var text = new StringBuilder();
            text.AppendLine("// BundleConfig's bundles at the same URLs: the files System.Web served in Release, in its order (ADR 0077).");
            text.Append("app.UseBundling(bundles => bundles");
            foreach (var bundle in bundles)
            {
                text.AppendLine();
                text.Append($"    .{(bundle.Script ? "AddScriptBundle" : "AddStyleBundle")}({Quote(bundle.Name)},");
                if (bundle.KeepAllUrls)
                {
                    text.Append(" o => o.RebaseUrls = false,");
                }
                else if (bundle.KeepUrls is [var kept])
                {
                    text.Append($" o => o.KeepUrlsIn.Add({Quote(kept)}),");
                }
                else if (bundle.KeepUrls is { Count: > 1 } keep)
                {
                    text.Append($" o =>\n        {{\n{string.Concat(keep.Select(k => $"            o.KeepUrlsIn.Add({Quote(k)});\n"))}        }},");
                }

                if (bundle.Files is [var one])
                {
                    text.Append($" {Quote(one)})");
                    continue;
                }

                text.Append(string.Concat(bundle.Files.Select((f, i) => $"\n        {Quote(f)}{(i == bundle.Files.Count - 1 ? ")" : ",")}")));
            }

            text.AppendLine(");");
            return text.ToString();
        }

        /// <summary>
        /// The top-level folders of the bundle files when none has moved to <c>wwwroot</c>, so DragonBundles reads (and
        /// serves) them from the project folder (<c>SourceRoot</c>); null when they are all in <c>wwwroot</c> or split.
        /// </summary>
        private List<string>? SourceFolders(List<BundleRegistration> bundles)
        {
            var paths = bundles.SelectMany(b => b.Files).Select(f => Find(f[2..])).OfType<string>().ToList();
            if (paths.Count == 0 || paths.Any(p => p.StartsWith("wwwroot/", StringComparison.Ordinal)))
            {
                return null;
            }

            // What UseBundling serves from there (DragonBundles' NeededPaths): the files' top-level folders, and those the
            // style files' relative url()s point into, resolved from each file's folder. Ordinal, as it matches them.
            // A kept file's url()s also resolve from the bundle's folder, where the browser resolves them in production (0.7.1).
            var targets = bundles.Where(b => !b.Script).SelectMany(b => b.Files.Select(f => (Url: f, Path: Find(f[2..]))).Where(f => f.Path is not null)
                    .SelectMany(f => Targets(f.Path!, f.Path![..(f.Path!.LastIndexOf('/') + 1)])
                        .Concat(b.KeepAllUrls || b.KeepUrls?.Contains(f.Url, StringComparer.OrdinalIgnoreCase) == true
                            ? Targets(f.Path!, b.Name[2..(b.Name.LastIndexOf('/') + 1)])
                            : [])))
                .OfType<string>();
            return [.. paths.Concat(targets).Select(p => p.Contains('/', StringComparison.Ordinal) ? p[..p.IndexOf('/')] : p).Distinct(StringComparer.Ordinal)];
        }

        /// <summary>Whether the project has the top-level folder or file <paramref name="name"/>, as cased.</summary>
        private bool Exists(string name) => Paths.Values.Any(p => p == name || p.StartsWith(name + "/", StringComparison.Ordinal));

        /// <summary>A top-level folder or file as the project has it on disk, when only its casing differs.</summary>
        private string RealCasing(string name) =>
            Paths.Values.FirstOrDefault(p => p.StartsWith(name + "/", StringComparison.Ordinal) || p == name) is not null
                ? name
                : Paths.FirstOrDefault(p => p.Key.StartsWith(name.ToLowerInvariant() + "/", StringComparison.Ordinal) || p.Key == name.ToLowerInvariant()).Value is { } path
                    ? path[..(path.Contains('/', StringComparison.Ordinal) ? path.IndexOf('/') : path.Length)]
                    : name;

        /// <summary>The relative <c>url()</c>s of the style file at <paramref name="path"/>, resolved from <paramref name="folder"/>.</summary>
        private IEnumerable<string?> Targets(string path, string folder) =>
            UrlTarget().Matches(project.Files[path]).Select(m => m.Groups["url"].Value)
                .Where(u => u.Length > 0 && !u.StartsWith('/') && !u.StartsWith('#') && !u.Contains(':', StringComparison.Ordinal))
                .Select(u => Resolve(folder + (u.IndexOfAny(['?', '#']) is >= 0 and var end ? u[..end] : u)));

        /// <summary><paramref name="path"/> with <c>.</c> and <c>..</c> segments resolved, or null when it leaves the project.</summary>
        private static string? Resolve(string path)
        {
            var segments = new List<string>();
            foreach (var segment in path.Split('/'))
            {
                if (segment == "..")
                {
                    if (segments.Count == 0)
                    {
                        return null;
                    }

                    segments.RemoveAt(segments.Count - 1);
                }
                else if (segment is not ("." or ""))
                {
                    segments.Add(segment);
                }
            }

            return segments.Count == 0 ? null : string.Join('/', segments);
        }

        /// <summary>Top-level folders as a note lists them: <c>Scripts/</c>, and a root-level file as itself.</summary>
        internal static string Folders(IEnumerable<string> folders) =>
            string.Join(", ", folders.Select(f => f.Contains('.', StringComparison.Ordinal) ? f : f + "/"));

        private void BundleNotes(List<BundleRegistration> bundles)
        {
            if (!project.ProjectText.Contains("\"DragonBundles\"", StringComparison.OrdinalIgnoreCase))
            {
                _notes.Add($"Program.cs: the bundles use DragonBundles, which {project.ProjectFile} does not reference: add "
                           + $"<PackageReference Include=\"DragonBundles\" Version=\"{PackageMapCodemod.DragonBundlesVersion}\" />.");
            }

            _notes.Add("Program.cs: bundles keep their URLs and files, but their bodies differ: NUglify minifies them, not WebGrease. In "
                       + "Development each file gets its own tag, the .min file where System.Web served one (see the bundling-replacement recipe).");

            var files = bundles.SelectMany(b => b.Files).Select(f => Find(f[2..])).OfType<string>().ToList();
            if (SourceFolders(bundles) is { } folders)
            {
                // A url() can name a folder in other casing than the disk's: publish the real folder, and say where they differ.
                var real = folders.ToDictionary(f => f, RealCasing, StringComparer.Ordinal);
                var include = string.Join(";", real.Values.Distinct(StringComparer.Ordinal).Where(Exists).Select(f => f.Contains('.', StringComparison.Ordinal) ? f : f + "\\**"));
                foreach (var (name, disk) in real.Where(r => r.Key != r.Value))
                {
                    _notes.Add($"Program.cs: the bundles' CSS url()s point into {name}/, but the folder is {disk}/. That works on a file system "
                               + $"that ignores case; on Linux they 404. Make the url()s or the folder name match.");
                }


                _notes.Add("Program.cs: DragonBundles reads the bundle files from the project folder (SourceRoot), where they still are, and "
                           + $"serves {Folders(folders)} from there: the bundle files' folders and those their CSS url()s point into. dotnet publish "
                           + $"copies none of them: add <Content Include=\"{include}\" CopyToPublishDirectory=\"PreserveNewest\" />, "
                           + "or move them under wwwroot and remove SourceRoot (see the static-files-wwwroot recipe).");
            }
            else if (files.Any(p => !p.StartsWith("wwwroot/", StringComparison.Ordinal)))
            {
                _notes.Add("Program.cs: some bundle files are under wwwroot and some still at the project root, and DragonBundles reads them "
                           + "from one place: move the rest under wwwroot with the same folder names (see the static-files-wwwroot recipe). "
                           + "Until then the app throws FileNotFoundException at startup outside Development.");
            }
        }

        /// <summary>
        /// <c>@Scripts.Render</c> and <c>@Styles.Render</c> as DragonBundles tags for a registered bundle, or a plain tag for
        /// a file, as System.Web rendered a path that is not a bundle. Anything else is left with a note.
        /// </summary>
        private void Views(List<BundleRegistration> bundles, bool bundlesLeft)
        {
            foreach (var (path, text) in project.Files.Where(f => IsView(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal))
            {
                if (!text.Contains("Scripts.", StringComparison.Ordinal) && !text.Contains("Styles.", StringComparison.Ordinal))
                {
                    continue;
                }

                var ownBundles = BundlesName().IsMatch(text);
                var fallbacks = false;
                var rewritten = RenderCall().Replace(text, match => Tags(match, text, bundles, ownBundles, ref fallbacks) ?? match.Value);

                // Scripts.Url / Styles.Url of a registered bundle: its URL from IBundleUrls, which throws for an unknown name.
                // Skipped where the view already uses the name Bundles for something else.
                if (!ownBundles)
                {
                    var urls = UrlCall().Replace(rewritten, match =>
                    {
                        var script = match.Groups["kind"].Value == "Scripts";
                        return bundles.FirstOrDefault(b => b.Script == script && b.Name.Equals(match.Groups["value"].Value, StringComparison.OrdinalIgnoreCase)) is { } bundle
                            ? $"@Bundles.{(script ? "Script" : "Style")}({Quote(bundle.Name)})"
                            : match.Value;
                    });
                    if (urls != rewritten || fallbacks)
                    {
                        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                        rewritten = InjectBundleUrls + newline + urls;
                    }
                }

                var left = OptimizationCall().Matches(rewritten)
                    .Select(m => rewritten[..m.Index].Count(c => c == '\n') + 1)
                    .Distinct()
                    .ToList();
                if (left.Count == 0)
                {
                    rewritten = OptimizationUsing().Replace(rewritten, "");
                }
                else if (!bundlesLeft)
                {
                    _notes.Add($"{path}: line{(left.Count > 1 ? "s" : "")} {string.Join(", ", left)}: a Scripts or Styles call is left. "
                               + "Render a bundle with <script-bundle name=\"...\" /> or <style-bundle name=\"...\" />, or write its URL with "
                               + $"{InjectBundleUrls} and @Bundles.Script(\"...\") or @Bundles.Style(\"...\") (see the bundling-replacement recipe).");
                }

                if (!ReferenceEquals(rewritten, text) && rewritten != text)
                {
                    _files[path] = rewritten;
                }
            }
        }

        private string? Tags(Match match, string text, List<BundleRegistration> bundles, bool ownBundles, ref bool fallbacks)
        {
            var script = match.Groups["kind"].Value == "Scripts";
            var tags = new List<string>();
            foreach (var argument in match.Groups["args"].Value.Split(','))
            {
                if (StringArgument().Match(argument) is not { Success: true } literal)
                {
                    return null;
                }

                var value = literal.Groups["value"].Value;
                if (bundles.FirstOrDefault(b => b.Script == script && b.Name.Equals(value, StringComparison.OrdinalIgnoreCase)) is { } bundle)
                {
                    if (bundle.Cdn is null)
                    {
                        tags.Add($"<{(script ? "script" : "style")}-bundle name=\"{bundle.Name}\" />");
                        continue;
                    }

                    // System.Web.Optimization 1.1.3's Release markup for a CDN bundle, the fallback loading the local bundle (ADR 0111).
                    tags.Add($"<script src=\"{Razor(bundle.Cdn)}\"></script>");
                    if (bundle.CdnFallback is not null)
                    {
                        if (ownBundles)
                        {
                            return null;
                        }

                        fallbacks = true;
                        tags.Add($"<script>({Razor(bundle.CdnFallback)})||document.write('<script src=\"@Bundles.Script({Quote(bundle.Name)})\"><\\/script>');</script>");
                    }
                }
                else if (value.StartsWith("~/", StringComparison.Ordinal) && Find(value[2..]) is not null
                         && value.EndsWith(script ? ".js" : ".css", StringComparison.OrdinalIgnoreCase))
                {
                    tags.Add(script ? $"<script src=\"{value}\"></script>" : $"<link href=\"{value}\" rel=\"stylesheet\"/>");
                }
                else
                {
                    return null;
                }
            }

            var lineStart = text.LastIndexOf('\n', Math.Max(match.Index - 1, 0)) + 1;
            var indent = text[lineStart..match.Index];
            var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            return string.Join(string.IsNullOrWhiteSpace(indent) ? newline + indent : " ", tags);
        }

        /// <summary>Text written into a view as it is: an <c>@</c> is <c>@@</c> there.</summary>
        private static string Razor(string text) => text.Replace("@", "@@", StringComparison.Ordinal);

        private static bool IsView(string path) =>
            path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase)
            && !path.Split('/').Any(p => p.Equals("App_Code", StringComparison.OrdinalIgnoreCase));
    }
}
