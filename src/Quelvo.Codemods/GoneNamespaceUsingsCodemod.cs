using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Drops each <c>using</c> of a namespace that does not exist on .NET 10 once nothing in the file needs it (ADR 0081): such
/// a directive can only fail to compile. A file that still uses one of the namespace's types keeps the directive, so the
/// error points at what is missing.
/// </summary>
/// <remarks>
/// Each namespace comes with the identifiers that need it; a file with none of them (outside <c>using</c> directives) loses
/// the directive. Only namespaces that are gone entirely are listed: <c>System.Runtime.Remoting</c> itself still exists
/// (<c>ObjectHandle</c>), its <c>Messaging</c> child does not.
/// </remarks>
public sealed class GoneNamespaceUsingsCodemod : ICodemod
{
    internal static readonly Dictionary<string, HashSet<string>> Namespaces = new(StringComparer.Ordinal)
    {
        ["System.Web.Optimization"] =
        [
            "BundleTable", "BundleCollection", "Bundle", "ScriptBundle", "StyleBundle", "Scripts", "Styles", "BundleResolver",
            "IBundleTransform", "CssRewriteUrlTransform", "BundleContext", "BundleResponse", "IItemTransform",
        ],
        ["System.Web.Routing"] =
        [
            "RouteTable", "RouteCollection", "RouteValueDictionary", "Route", "RouteData", "RequestContext", "RouteBase",
            "IRouteConstraint", "IRouteHandler", "VirtualPathData", "HttpMethodConstraint", "StopRoutingHandler", "RouteDirection",
        ],
        ["Autofac.Integration.Mvc"] =
        [
            "AutofacDependencyResolver", "AutofacFilterProvider", "AutofacWebTypesModule", "AutofacModelBinderProvider",
            "ViewRegistrationSource", "ExtensibleActionInvoker", "RegisterControllers", "RegisterFilterProvider",
            "RegisterModelBinders", "RegisterModelBinderProvider", "InstancePerRequest", "AutofacControllerConfigurationAttribute",
        ],
        ["Autofac.Integration.WebApi"] =
        [
            "AutofacWebApiDependencyResolver", "AutofacWebApiFilterProvider", "RegisterApiControllers", "RegisterWebApiFilterProvider",
            "RegisterWebApiModelBinders", "RegisterWebApiModelBinderProvider", "InstancePerApiRequest", "AutofacControllerConfigurationAttribute",
        ],
        // ASP.NET Web Pages' helpers: a file whose AntiForgeryConfig setting was dropped (ADR 0231) no longer needs it.
        ["System.Web.Helpers"] =
        [
            "AntiForgery", "AntiForgeryConfig", "IAntiForgeryAdditionalDataProvider", "Chart", "ChartTheme", "Crypto", "Json",
            "DynamicJsonArray", "DynamicJsonObject", "ObjectInfo", "ServerInfo", "SortDirection", "Validation", "WebCache",
            "WebGrid", "WebGridColumn", "WebGridPagerModes", "WebGridRow", "WebImage", "WebMail", "UnvalidatedRequestValues",
        ],
        ["System.Web.Hosting"] =
        [
            "HostingEnvironment", "VirtualPathProvider", "VirtualFile", "VirtualDirectory", "VirtualFileBase", "IRegisteredObject",
            "ApplicationManager", "HostingEnvironmentException", "IProcessHostPreloadClient", "ApplicationHost",
        ],
        // Bonobo Git Server imports it where nothing uses it (ADR 0159). ConfigurationManager is not listed: it is
        // System.Configuration's, and a file that names it still needs no System.Web.Configuration.
        ["System.Web.Configuration"] =
        [
            "WebConfigurationManager", "CompilationSection", "HttpRuntimeSection", "CustomErrorsSection", "CustomErrorsMode",
            "AuthenticationSection", "AuthenticationMode", "AuthorizationSection", "MachineKeySection", "MachineKeyValidation",
            "SessionStateSection", "PagesSection", "GlobalizationSection", "HttpCookiesSection", "FormsAuthenticationConfiguration",
            "SystemWebSectionGroup", "HttpModulesSection", "HttpHandlersSection", "TrustSection", "ProcessModelSection",
            "IdentitySection", "OutputCacheSection", "HostingEnvironmentSection", "BrowserCapabilitiesFactory",
        ],
        // Not Roles: as a member name (info.Roles) it would keep the using alive. Its uses still report at the call.
        ["System.Web.Security"] =
        [
            "FormsAuthentication", "FormsAuthenticationTicket", "FormsIdentity", "FormsAuthenticationModule", "Membership",
            "MembershipUser", "MembershipProvider", "MembershipCreateStatus", "MembershipCreateUserException", "RoleProvider",
            "RolePrincipal", "MachineKey", "AntiXssEncoder", "UrlAuthorizationModule", "FileAuthorizationModule",
        ],
        ["System.Runtime.Remoting.Messaging"] =
        [
            "CallContext", "LogicalCallContext", "IMessage", "IMethodMessage", "IMethodCallMessage", "IMethodReturnMessage",
            "IMessageSink", "Header", "HeaderHandler", "AsyncResult", "OneWayAttribute", "ReturnMessage", "MethodCall",
            "MethodResponse", "ILogicalThreadAffinative", "RemotingSurrogateSelector", "MessageSurrogateFilter",
        ],
        // What [SessionState] needed, which session-state-attribute drops (ADR 0180). Session is middleware on ASP.NET Core.
        ["System.Web.SessionState"] =
        [
            "SessionStateBehavior", "SessionStateAttribute", "SessionState", "HttpSessionState", "IRequiresSessionState",
            "IReadOnlySessionState", "SessionStateUtility", "SessionIDManager", "ISessionIDManager", "SessionStateStoreProviderBase",
            "SessionStateItemCollection", "ISessionStateItemCollection", "HttpSessionStateContainer", "IHttpSessionState",
            "SessionStateMode", "SessionStateModule", "SessionStateStoreData",
        ],
        // UC Davis Purchasing imports it where nothing uses it (ADR 0176). .NET 10 has no remoting channels: CS0234.
        ["System.Runtime.Remoting.Channels"] =
        [
            "ChannelServices", "IChannel", "IChannelSender", "IChannelReceiver", "IChannelReceiverHook", "IChannelDataStore",
            "ChannelDataStore", "IServerChannelSink", "IClientChannelSink", "IChannelSinkBase", "IServerChannelSinkProvider",
            "IClientChannelSinkProvider", "IServerFormatterSink", "IClientFormatterSink", "BinaryServerFormatterSinkProvider",
            "BinaryClientFormatterSinkProvider", "SoapServerFormatterSinkProvider", "SoapClientFormatterSinkProvider",
            "ServerChannelSinkStack", "ClientChannelSinkStack", "IServerChannelSinkStack", "IClientChannelSinkStack",
            "ITransportHeaders", "TransportHeaders", "BaseChannelWithProperties", "BaseChannelObjectWithProperties",
            "BaseChannelSinkWithProperties", "SinkProviderData", "ServerProcessing",
        ],
    };

    public string Name => "gone-namespace-usings";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && Namespaces.Keys.Any(ns => file.Content.Contains(ns, StringComparison.Ordinal));

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var rewritten = WithoutDeadUsings(file.Content);
        return string.Equals(rewritten, file.Content, StringComparison.Ordinal) ? file : file with { Content = rewritten };
    }

    internal static string WithoutDeadUsings(string content)
    {
        var root = CSharpSyntaxTree.ParseText(content).GetRoot();
        var identifiers = root.DescendantTokens()
            .Where(t => t.IsKind(SyntaxKind.IdentifierToken) && t.Parent?.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null)
            .Select(t => t.ValueText)
            .ToHashSet(StringComparer.Ordinal);
        var dead = root.DescendantNodes().OfType<UsingDirectiveSyntax>()
            .Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None) && u.GlobalKeyword.IsKind(SyntaxKind.None)
                        && Namespaces.TryGetValue(u.Name?.ToString() ?? "", out var needs) && !needs.Overlaps(identifiers))
            .OrderByDescending(u => u.SpanStart)
            .ToList();
        var text = new StringBuilder(content);
        foreach (var directive in dead)
        {
            var span = WholeLine(content, directive);
            text.Remove(span.Start, span.Length);
        }

        return text.ToString();
    }

    /// <summary>The directive's whole line, line break included, when nothing else is on it; otherwise just the directive.</summary>
    private static TextSpan WholeLine(string content, SyntaxNode node)
    {
        var lineStart = content.LastIndexOf('\n', Math.Max(node.SpanStart - 1, 0)) + 1;
        if (!string.IsNullOrWhiteSpace(content[lineStart..node.SpanStart]))
        {
            return node.Span;
        }

        var end = node.Span.End;
        while (end < content.Length && content[end] is ' ' or '\t' or '\r')
        {
            end++;
        }

        return end < content.Length && content[end] == '\n' ? TextSpan.FromBounds(lineStart, end + 1) : node.Span;
    }
}
