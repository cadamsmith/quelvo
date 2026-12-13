namespace Quelvo.Codemods.Tests;

public class MiddlewareHolderSetupCodemodTests
{
    private readonly MiddlewareHolderSetupCodemod _codemod = new();

    private const string Middleware = """
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Http;

        namespace Harbour.Platform
        {
            public class HarbourModule
            {
                private readonly RequestDelegate next;

                public HarbourModule(RequestDelegate next)
                {
                    this.next = next;
                }

                public async Task InvokeAsync(HttpContext context)
                {
                    await next(context);
                }
            }
        }
        """;

    private static string Holder(string name, string parameterType) => $$"""
        namespace Harbour.Platform
        {
            public static class {{name}}
            {
                public static void Configure({{parameterType}} value) { }
            }
        }
        """;

    private static ProjectSnapshot Library(bool configuration = true, bool httpContext = true, string middleware = Middleware, bool program = false)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Harbour.Platform.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\" />",
            ["HarbourModule.cs"] = middleware,
        };
        if (configuration)
        {
            files["CurrentConfiguration.cs"] = Holder("CurrentConfiguration", "Microsoft.Extensions.Configuration.IConfiguration");
        }

        if (httpContext)
        {
            files["CurrentHttpContext.cs"] = Holder("CurrentHttpContext", "Microsoft.AspNetCore.Http.IHttpContextAccessor");
        }

        if (program)
        {
            files["Program.cs"] = "var app = WebApplication.CreateBuilder(args).Build();";
        }

        return new ProjectSnapshot("Harbour.Platform.csproj", files);
    }

    [Fact]
    public void The_middleware_sets_up_both_holders_from_its_constructor()
    {
        var changes = _codemod.Apply(Library());

        changes.Files["HarbourModule.cs"].ShouldBe("""
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Http;
            using Microsoft.Extensions.Configuration;

            namespace Harbour.Platform
            {
                public class HarbourModule
                {
                    private readonly RequestDelegate next;

                    public HarbourModule(RequestDelegate next, IConfiguration configuration, IHttpContextAccessor httpContextAccessor)
                    {
                        // Sets up the library's own holders: the app can't see them (ADR 0190).
                        global::Harbour.Platform.CurrentConfiguration.Configure(configuration);
                        global::Harbour.Platform.CurrentHttpContext.Configure(httpContextAccessor);
                        this.next = next;
                    }

                    public async Task InvokeAsync(HttpContext context)
                    {
                        await next(context);
                    }
                }
            }
            """);
        changes.Notes.ShouldHaveSingleItem().ShouldContain("sets up CurrentConfiguration and CurrentHttpContext");
    }

    [Fact]
    public void Sets_up_only_the_holders_the_project_has()
    {
        var text = _codemod.Apply(Library(httpContext: false)).Files["HarbourModule.cs"].ShouldNotBeNull();

        text.ShouldContain("public HarbourModule(RequestDelegate next, IConfiguration configuration)");
        text.ShouldNotContain("CurrentHttpContext");
    }

    [Fact]
    public void Is_idempotent()
    {
        var project = Library();
        var once = project with { Files = new Dictionary<string, string>(project.Files) { ["HarbourModule.cs"] = _codemod.Apply(project).Files["HarbourModule.cs"]! } };

        _codemod.Apply(once).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_a_library_without_holders_alone()
    {
        _codemod.Apply(Library(configuration: false, httpContext: false)).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_an_app_alone()
    {
        _codemod.CanApply(Library(program: true)).ShouldBeFalse();
    }

    [Theory]
    // Not middleware: no Invoke, or the delegate is not the first parameter.
    [InlineData("public class C { public C(RequestDelegate next) { } public void Run() { } }")]
    [InlineData("public class C { public C(string name, RequestDelegate next) { } public Task InvokeAsync(HttpContext c) => Task.CompletedTask; }")]
    // Two constructors: which one ASP.NET Core picks depends on the services.
    [InlineData("public class C { public C(RequestDelegate next) { } public C(RequestDelegate next, int x) { } public Task InvokeAsync(HttpContext c) => Task.CompletedTask; }")]
    public void Leaves_other_classes_alone(string code)
    {
        _codemod.Apply(Library(middleware: "using System.Threading.Tasks;\nusing Microsoft.AspNetCore.Http;\n" + code)).Files.ShouldBeEmpty();
    }
}
