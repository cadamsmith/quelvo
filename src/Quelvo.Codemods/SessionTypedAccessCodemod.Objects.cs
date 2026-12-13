using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// Session keys that hold objects (ADR 0232): every read and write goes through a generated <c>SessionObjects</c>, which
/// keeps the objects in this process under the session's id, as System.Web's InProc session did.
/// </summary>
public sealed partial class SessionTypedAccessCodemod
{
    private const string SessionObjects = "SessionObjects";

    /// <summary>The <c>HttpContext</c> of a session receiver (<c>HttpContext.Session</c> → <c>HttpContext</c>), or null for an <c>ISession</c> local.</summary>
    private static string? ContextOf(string receiver) =>
        receiver.EndsWith(".Session", StringComparison.Ordinal) ? receiver[..^".Session".Length] : null;

    /// <summary>
    /// <c>context.Session</c> where <c>context</c> is a parameter of the method declared <c>HttpContext</c> and never assigned:
    /// the request middleware <c>global-asax-program</c> writes (ADR 0231).
    /// </summary>
    private static bool IsContextParameterSession(SyntaxNode node)
    {
        if (node is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Session", Expression: IdentifierNameSyntax context }
            || node.FirstAncestorOrSelf<BaseMethodDeclarationSyntax>() is not { } method)
        {
            return false;
        }

        var name = context.Identifier.ValueText;
        return method.ParameterList.Parameters.Any(p => p.Identifier.ValueText == name
                                                        && p.Type?.ToString() is "HttpContext" or "Microsoft.AspNetCore.Http.HttpContext")
               && !method.DescendantNodes().OfType<VariableDeclaratorSyntax>().Any(v => v.Identifier.ValueText == name)
               && !method.DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(a => a.Left is IdentifierNameSyntax target && target.Identifier.ValueText == name);
    }

    private static string ObjectsText(string rootNamespace, string newline)
    {
        string[] lines =
        [
            "#nullable enable",
            "using System;",
            "using System.Collections.Concurrent;",
            "using Microsoft.AspNetCore.Builder;",
            "using Microsoft.AspNetCore.Http;",
            "using Microsoft.Extensions.Caching.Memory;",
            "using Microsoft.Extensions.DependencyInjection;",
            "using Microsoft.Extensions.Options;",
            "",
            $"namespace {rootNamespace}",
            "{",
            "    /// <summary>",
            "    /// Was Session[key] holding objects (ADR 0232). ASP.NET Core's ISession holds bytes, so the objects stay in this",
            "    /// process under the session's id, as System.Web's InProc session kept them. The session holds an empty entry for each",
            "    /// key, so its cookie goes out and its Keys, Remove and Clear see the key as before. An object expires once the",
            "    /// session's idle timeout passes without a read or write of the session's objects.",
            "    /// </summary>",
            $"    public static class {SessionObjects}",
            "    {",
            "        private static readonly MemoryCache Store = new(new MemoryCacheOptions());",
            "",
            "        public static object? Get(HttpContext context, string key)",
            "        {",
            "            var session = context.Session;",
            "            return session.TryGetValue(key, out _) && Store.TryGetValue(session.Id, out ConcurrentDictionary<string, object?>? values)",
            "                   && values!.TryGetValue(key, out var value)",
            "                ? value",
            "                : null;",
            "        }",
            "",
            "        public static void Set(HttpContext context, string key, object? value)",
            "        {",
            "            var session = context.Session;",
            "            session.Set(key, Array.Empty<byte>());",
            "            var timeout = context.RequestServices.GetService<IOptions<SessionOptions>>()?.Value.IdleTimeout ?? TimeSpan.FromMinutes(20);",
            "            var values = Store.GetOrCreate(session.Id, entry =>",
            "            {",
            "                entry.SlidingExpiration = timeout;",
            "                return new ConcurrentDictionary<string, object?>(StringComparer.Ordinal);",
            "            })!;",
            "            values[key] = value;",
            "        }",
            "    }",
            "}",
        ];
        return string.Join(newline, lines) + newline;
    }
}
