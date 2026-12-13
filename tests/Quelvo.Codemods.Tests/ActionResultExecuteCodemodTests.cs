namespace Quelvo.Codemods.Tests;

public class ActionResultExecuteCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ActionResultExecute");

    private readonly ActionResultExecuteCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("Infrastructure/Results.cs", File.ReadAllText(Path.Combine(FixtureDir, name)));

    private static CodemodFile Result(string body, string baseType = "ActionResult") =>
        new("Infrastructure/R.cs", $$"""
            public class R : {{baseType}}
            {
                public override void ExecuteResult(ControllerContext context)
                {
                    {{body}}
                }
            }
            """);

    [Fact]
    public void Rewrites_before_fixture_into_after_fixture()
    {
        _codemod.Apply(Fixture("before.cs")).Content.ShouldBe(Fixture("after.cs").Content);
    }

    [Fact]
    public void Is_idempotent()
    {
        var once = _codemod.Apply(Fixture("before.cs"));
        _codemod.Apply(once).ShouldBeSameAs(once);
    }

    [Fact]
    public void Keeps_a_charset_the_content_type_already_names()
    {
        var rewritten = _codemod.Apply(Result("context.HttpContext.Response.ContentType = \"text/csv; charset=utf-16\"; context.HttpContext.Response.Write(\"a,b\");")).Content;

        rewritten.ShouldContain("public override async Task ExecuteResultAsync(ActionContext context)");
        rewritten.ShouldContain("context.HttpContext.Response.ContentType = \"text/csv; charset=utf-16\"; await context.HttpContext.Response.WriteAsync(\"a,b\");");
    }

    [Fact]
    public void Gives_text_written_with_no_content_type_the_one_System_Web_sent()
    {
        // Bonobo's file download: a header, then the text.
        var rewritten = _codemod.Apply(new CodemodFile("Infrastructure/R.cs", """
            public class R : ActionResult
            {
                public override void ExecuteResult(ControllerContext context)
                {
                    if (Name != null)
                    {
                        context.HttpContext.Response.AddHeader("content-disposition", "attachment; filename=" + Name);
                    }

                    context.HttpContext.Response.Write(Data);
                }
            }
            """)).Content;

        rewritten.ShouldContain("""
                    }

                    context.HttpContext.Response.ContentType ??= "text/html; charset=utf-8";
                    await context.HttpContext.Response.WriteAsync(Data);
            """);
        rewritten.ShouldContain("public override async Task ExecuteResultAsync(ActionContext context)");
    }

    [Fact]
    public void Sets_headers_before_the_first_write_and_drops_an_empty_charset()
    {
        // Bonobo's git result: System.Web sent the headers set after the write, at the first flush.
        var file = new CodemodFile("Infrastructure/R.cs", """
            public class R : ActionResult
            {
                public override void ExecuteResult(ControllerContext context)
                {
                    if (context == null)
                        throw new ArgumentNullException("context");

                    var response = context.HttpContext.Response;

                    if (Advertisement != null)
                    {
                        response.Write(Advertisement);
                    }

                    // No cache
                    response.AddHeader("Pragma", "no-cache");

                    response.BufferOutput = false;
                    response.Charset = "";
                    response.ContentType = Type;

                    Run(response.OutputStream);
                }
            }
            """);

        var rewritten = _codemod.Apply(file);

        rewritten.Content.ShouldBe("""
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Http;

            public class R : ActionResult
            {
                public override async Task ExecuteResultAsync(ActionContext context)
                {
                    if (context == null)
                        throw new ArgumentNullException("context");

                    var response = context.HttpContext.Response;

                    // No cache
                    response.AddHeader("Pragma", "no-cache");

                    response.BufferOutput = false;
                    response.ContentType = Type;

                    if (Advertisement != null)
                    {
                        await response.WriteAsync(Advertisement);
                    }

                    Run(response.OutputStream);
                }
            }
            """);
        _codemod.Apply(rewritten).ShouldBeSameAs(rewritten);
    }

    [Theory]
    // A header set after the write that cannot move up: in a block of its own, or reading a local declared after the write.
    [InlineData("context.HttpContext.Response.Write(\"ok\"); if (Late) { context.HttpContext.Response.AddHeader(\"X\", \"1\"); }")]
    [InlineData("context.HttpContext.Response.Write(\"ok\"); var v = Value(); context.HttpContext.Response.AddHeader(\"X\", v);")]
    // Response members it does not know, another result's ExecuteResult, base.
    [InlineData("var response = context.HttpContext.Response; response.ContentType = \"image/png\"; stream.CopyTo(response.OutputStream); response.End();")]
    [InlineData("new RedirectResult(Url).ExecuteResult(context);")]
    [InlineData("base.ExecuteResult(context); context.HttpContext.Response.Write(Body);")]
    [InlineData("Helper.Run(context);")]
    // Text written with a content type known only at run time, to add System.Web's charset to.
    [InlineData("context.HttpContext.Response.ContentType = Type; context.HttpContext.Response.Write(\"ok\");")]
    // A write in a lambda, which cannot await.
    [InlineData("context.HttpContext.Response.ContentType = \"text/plain\"; items.ForEach(i => context.HttpContext.Response.Write(i));")]
    public void Leaves_a_method_it_cannot_carry_over(string body)
    {
        var file = Result(body);

        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Leaves_a_result_that_derives_from_another_result()
    {
        var file = Result("context.HttpContext.Response.StatusCode = 200;", "HttpStatusCodeResult");

        _codemod.Apply(file).ShouldBeSameAs(file);
    }
}
