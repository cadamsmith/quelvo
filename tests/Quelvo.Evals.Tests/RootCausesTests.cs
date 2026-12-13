using Quelvo.Core;
using Shouldly;

namespace Quelvo.Evals.Tests;

public sealed class RootCausesTests
{
    [Theory]
    [InlineData("CS0246", "The type or namespace name 'RouteValueDictionary' could not be found (are you missing a using directive or an assembly reference?)", "RouteValueDictionary")]
    [InlineData("CS0246", "The type or namespace name 'IDbSet<>' could not be found (are you missing a using directive or an assembly reference?)", "IDbSet")]
    [InlineData("CS0234", "The type or namespace name 'UI' does not exist in the namespace 'System.Web' (are you missing an assembly reference?)", "System.Web.UI")]
    [InlineData("CS0103", "The name 'HttpContext' does not exist in the current context", "HttpContext")]
    [InlineData("CS7069", "Reference to type 'RouteValueDictionary' claims it is defined in 'System.Web', but it could not be found", "RouteValueDictionary (in a compiled reference)")]
    [InlineData("CS0012", "The type 'HtmlHelper<>' is defined in an assembly that is not referenced. You must add a reference to assembly 'System.Web.Mvc, Version=5.2.3.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35'.", "HtmlHelper (in a compiled reference)")]
    [InlineData("CS1503", "Argument 1: cannot convert from 'Microsoft.AspNetCore.Http.HttpContext' to 'HttpContextBase'", "HttpContextBase")]
    [InlineData("CS1929", "'IUrlHelper' does not contain a definition for 'Home' and the best extension method overload 'UrlHelperExtensions.Home(UrlHelper, bool)' requires a receiver of type 'System.Web.Mvc.UrlHelper'", "UrlHelper")]
    [InlineData("CS1061", "'RouteData' does not contain a definition for 'GetRequiredString' and no accessible extension method 'GetRequiredString' accepting a first argument of type 'RouteData' could be found (are you missing a using directive or an assembly reference?)", "RouteData.GetRequiredString")]
    [InlineData("CS7036", "There is no argument given that corresponds to the required parameter 'context' of 'Foo.Foo(Bar)'", "CS7036: There is no argument given that corresponds to the required parameter 'context' of 'Foo.Foo(Bar)'")]
    public void Keys_an_error_by_what_it_names(string code, string message, string cause) =>
        RootCauses.Of(code, message).ShouldBe(cause);

    [Fact]
    public void Counts_causes_by_the_entries_in_scope_and_weights_hidden_groups()
    {
        static RunResult Result(params HiddenErrorGroup[] hidden) => new("app", false, false, false, 0, 1)
        {
            BuildErrors = [new BuildError("CS0246", "A/A.csproj", "A/X.cs", 1, "The type or namespace name 'UrlHelper' could not be found")],
            Hidden = new HiddenCompile(1, hidden, 0, 0, 0),
        };
        var urlHelper = new HiddenErrorGroup("CS1929", "'IUrlHelper' does not contain a definition for 'Home' and the best extension method overload 'X.Home(UrlHelper)' requires a receiver of type 'UrlHelper'", 4, 1);
        var summary = new EvalRunSummary(3, 0, 0,
        [
            new EvalScore("one", false, Result(urlHelper)),
            new EvalScore("two", false, Result()),
            new EvalScore("out-of-scope", false, Result(urlHelper)),
        ]);

        var causes = RootCauses.Find(summary, new HashSet<string>(["one", "two"]));

        causes.ShouldBe([new RootCause("UrlHelper", ["one", "two"], 6, 1)], ignoreOrder: false, comparer: new CauseComparer());
    }

    private sealed class CauseComparer : IEqualityComparer<RootCause>
    {
        public bool Equals(RootCause? x, RootCause? y) =>
            x is not null && y is not null && x.Cause == y.Cause && x.Entries.SequenceEqual(y.Entries) && x.Errors == y.Errors && x.InTests == y.InTests;

        public int GetHashCode(RootCause obj) => obj.Cause.GetHashCode(StringComparison.Ordinal);
    }
}
