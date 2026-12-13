namespace Quelvo.Codemods.Tests;

public class MvcApiMovesCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "MvcApiMoves");

    private readonly MvcApiMovesCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("Controllers/PlantsController.cs", File.ReadAllText(Path.Combine(FixtureDir, name)));

    private static CodemodFile Code(string code) => new("Controllers/SeedsController.cs", code);

    private static string InController(string body) =>
        $$"""
        public class SeedsController : Controller
        {
            public ActionResult Run()
            {
                {{body}}
            }
        }
        """;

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

    [Theory]
    [InlineData("return new HttpStatusCodeResult(HttpStatusCode.NotFound);", "return NotFound();")]
    [InlineData("return new HttpStatusCodeResult(HttpStatusCode.Unauthorized);", "return Unauthorized();")]
    [InlineData("return new HttpStatusCodeResult(HttpStatusCode.NoContent);", "return NoContent();")]
    [InlineData("return new HttpStatusCodeResult(HttpStatusCode.OK);", "return Ok();")]
    [InlineData("return new HttpStatusCodeResult(System.Net.HttpStatusCode.BadRequest);", "return BadRequest();")]
    [InlineData("return new System.Web.Mvc.HttpStatusCodeResult(418);", "return StatusCode(418);")]
    // Forbid() is an authentication challenge, not a plain 403.
    [InlineData("return new HttpStatusCodeResult(HttpStatusCode.Forbidden);", "return StatusCode((int)HttpStatusCode.Forbidden);")]
    // MVC 5's service locator: the request's services (ADR 0112).
    [InlineData("return Content(DependencyResolver.Current.GetService(typeof(Clock)).ToString());", "return Content(HttpContext.RequestServices.GetService(typeof(Clock)).ToString());")]
    [InlineData("return Content(System.Web.Mvc.DependencyResolver.Current.GetService(typeof(Clock)).ToString());", "return Content(HttpContext.RequestServices.GetService(typeof(Clock)).ToString());")]
    // The machine's name (ADR 0105).
    [InlineData("return Content(HttpContext.Server.MachineName);", "return Content(System.Environment.MachineName);")]
    [InlineData("return Content(Server.MachineName);", "return Content(System.Environment.MachineName);")]
    [InlineData("return Content(System.Web.HttpContext.Current.Server.MachineName);", "return Content(System.Environment.MachineName);")]
    // A status description was the reason phrase, not the body: it goes.
    [InlineData("return new HttpStatusCodeResult(HttpStatusCode.BadRequest, \"Missing id\");", "return BadRequest();")]
    [InlineData("return new HttpStatusCodeResult(403, $\"No access to {id}\");", "return StatusCode(403);")]
    [InlineData("return new HttpStatusCodeResult(403, string.Format(Strings.Denied, id));", "return StatusCode(403);")]
    [InlineData("var scheme = Request.Url.Scheme; return null;", "var scheme = Request.Scheme; return null;")]
    [InlineData("return Json(rows, JsonRequestBehavior.AllowGet);", "return Json(rows);")]
    [InlineData("return this.Json(new { ok = true }, System.Web.Mvc.JsonRequestBehavior.AllowGet);", "return this.Json(new { ok = true });")]
    public void Rewrites_controller_code(string before, string after)
    {
        _codemod.Apply(Code(InController(before))).Content.ShouldBe(InController(after));
    }

    [Theory]
    [InlineData("""[Bind(Include = "Id,Name")]""", """[Bind("Id,Name")]""")]
    [InlineData("""[Bind(Prefix = "seed", Include = "Id")]""", """[Bind("Id", Prefix = "seed")]""")]
    [InlineData("""[BindAttribute(Include = "Id")]""", """[BindAttribute("Id")]""")]
    // Exclude has no ASP.NET Core equivalent.
    [InlineData("""[Bind(Include = "Id", Exclude = "Price")]""", """[Bind(Include = "Id", Exclude = "Price")]""")]
    public void Rewrites_Bind_Include(string before, string after)
    {
        static string Action(string attribute) =>
            $"public class SeedsController : Controller\n{{\n    public ActionResult Edit({attribute} Seed seed) => null;\n}}\n";

        _codemod.Apply(Code(Action(before))).Content.ShouldBe(Action(after));
    }

    [Fact]
    public void Uses_StatusCodeResult_outside_controller_instance_members()
    {
        var file = Code("""
            public class SeedsController : Controller
            {
                public static ActionResult Gone() => new HttpStatusCodeResult(HttpStatusCode.BadRequest);
            }
            """);

        _codemod.Apply(file).Content.ShouldContain(
            "public static ActionResult Gone() => new StatusCodeResult((int)HttpStatusCode.BadRequest);");
    }

    [Fact]
    public void Merges_usings_that_are_already_there()
    {
        var file = Code("""
            using Microsoft.AspNetCore.Mvc;
            using System.Web.Mvc;
            using System.Web.Mvc.Html;

            namespace Garden;
            """);

        _codemod.Apply(file).Content.ShouldBe("""
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Mvc.Rendering;

            namespace Garden;
            """);
    }

    [Fact]
    public void Adds_Rendering_only_when_a_select_list_type_is_used()
    {
        _codemod.Apply(Code("using System.Web.Mvc;\nclass A { }\n")).Content.ShouldBe("using Microsoft.AspNetCore.Mvc;\nclass A { }\n");
        _codemod.Apply(Code("using System.Web.Mvc;\nclass A { List<SelectListItem> Items; }\n")).Content
            .ShouldBe("using Microsoft.AspNetCore.Mvc;\nusing Microsoft.AspNetCore.Mvc.Rendering;\nclass A { List<SelectListItem> Items; }\n");
    }

    [Theory]
    // ADR 0117: the action, result and exception filter types moved to Microsoft.AspNetCore.Mvc.Filters.
    [InlineData("public class Log : ActionFilterAttribute { public override void OnActionExecuted(ActionExecutedContext c) { } }")]
    [InlineData("public class Errors : IExceptionFilter { public void OnException(ExceptionContext c) { } }")]
    public void Adds_Filters_when_a_filter_type_is_named(string code)
    {
        var rewritten = _codemod.Apply(Code("using System.Web.Mvc;\n" + code + "\n")).Content;

        rewritten.ShouldBe("using Microsoft.AspNetCore.Mvc;\nusing Microsoft.AspNetCore.Mvc.Filters;\n" + code + "\n");
        _codemod.Apply(Code(rewritten)).Content.ShouldBe(rewritten);
    }

    [Fact]
    public void Adds_no_Filters_for_a_member_of_the_same_name()
    {
        _codemod.Apply(Code("using System.Web.Mvc;\nclass A { object B(dynamic x) => x.ExceptionContext; }\n")).Content
            .ShouldBe("using Microsoft.AspNetCore.Mvc;\nclass A { object B(dynamic x) => x.ExceptionContext; }\n");
    }

    [Theory]
    [InlineData("[Authorize]\nclass A : Controller { }")]
    [InlineData("class A : Controller { [AllowAnonymous] public ActionResult B() => null; }")]
    [InlineData("[Authorize(Roles = \"Staff\")]\nclass A : Controller { }")]
    [InlineData("[AuthorizeAttribute, AllowAnonymousAttribute]\nclass A : Controller { }")]
    public void Adds_Authorization_when_the_file_uses_Authorize_or_AllowAnonymous(string code)
    {
        _codemod.Apply(Code("using System.Web.Mvc;\n" + code)).Content
            .ShouldBe("using Microsoft.AspNetCore.Mvc;\nusing Microsoft.AspNetCore.Authorization;\n" + code);
    }

    [Theory]
    // No ASP.NET Core property for Users.
    [InlineData("[Authorize(Users = \"kim\")]\nclass A : Controller { }")]
    // A subclass of MVC 5's AuthorizeAttribute: its overrides have nothing to override on ASP.NET Core.
    [InlineData("class StaffOnly : AuthorizeAttribute { }\n[Authorize]\nclass A : Controller { }")]
    // Not an authorization attribute.
    [InlineData("[Authorized]\nclass A : Controller { }")]
    public void Does_not_add_Authorization_where_it_would_not_resolve_the_attributes(string code)
    {
        _codemod.Apply(Code("using System.Web.Mvc;\n" + code)).Content.ShouldBe("using Microsoft.AspNetCore.Mvc;\n" + code);
    }

    [Fact]
    public void Does_not_add_Authorization_twice()
    {
        var code = "using System.Web.Mvc;\nusing Microsoft.AspNetCore.Authorization;\n[Authorize]\nclass A : Controller { }";
        var once = _codemod.Apply(Code(code));
        once.Content.ShouldBe("using Microsoft.AspNetCore.Mvc;\nusing Microsoft.AspNetCore.Authorization;\n[Authorize]\nclass A : Controller { }");
        _codemod.Apply(once).ShouldBeSameAs(once);
    }

    [Theory]
    // A description that working out could do something; HttpNotFound with one (its overloads would write a body).
    [InlineData("return new HttpStatusCodeResult(HttpStatusCode.BadRequest, Describe(id));")]
    [InlineData("return HttpNotFound(\"No such seed\");")]
    // A resolver that is not MVC 5's static one.
    [InlineData("return Content(resolver.Current.GetService(typeof(Clock)).ToString());")]
    // Another object's Server.
    [InlineData("return Content(settings.Server.MachineName);")]
    // Not the request's URL.
    [InlineData("var scheme = link.Url.Scheme; return null;")]
    // DenyGet: MVC 5 refused a GET, ASP.NET Core would answer it.
    [InlineData("return Json(rows, JsonRequestBehavior.DenyGet);")]
    // Not the controller's own two-argument Json, or a behavior that is not the MVC 5 enum.
    [InlineData("return Json(HttpStatusCode.OK, rows, JsonRequestBehavior.AllowGet);")]
    [InlineData("return Json(rows, behavior: JsonRequestBehavior.AllowGet);")]
    [InlineData("return Json(rows, \"text/plain\", JsonRequestBehavior.AllowGet);")]
    [InlineData("return helper.Json(rows, JsonRequestBehavior.AllowGet);")]
    [InlineData("return Json(rows, Other.JsonRequestBehavior.AllowGet);")]
    public void Leaves_calls_whose_meaning_would_change(string body)
    {
        var file = Code(InController(body));
        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Leaves_Json_AllowGet_outside_controllers_and_beside_a_Json_of_the_files_own()
    {
        var helper = Code("public class Rows { public object Get() => Json(rows, JsonRequestBehavior.AllowGet); }\n");
        _codemod.Apply(helper).ShouldBeSameAs(helper);

        var own = Code(InController("return Json(rows, JsonRequestBehavior.AllowGet);")
                       + "\npublic class AppController : Controller { protected JsonResult Json(object o, JsonRequestBehavior b) => null; }\n");
        _codemod.Apply(own).ShouldBeSameAs(own);
    }

    [Theory]
    [InlineData("var rd = filterContext.RouteData; var action = rd.GetRequiredString(\"action\");", "var rd = filterContext.RouteData; var action = ((string)rd.Values[\"action\"]);")]
    [InlineData("var c = context.RouteData.GetRequiredString(\"controller\");", "var c = ((string)context.RouteData.Values[\"controller\"]);")]
    [InlineData("var t = tagsRouteData.GetRequiredString(\"tagName\").Trim();", "var t = ((string)tagsRouteData.Values[\"tagName\"]).Trim();")]
    // Not route data: Web API's form collection had its own.
    [InlineData("var k = form.GetRequiredString(\"key\");", "var k = form.GetRequiredString(\"key\");")]
    public void Reads_a_required_route_value(string before, string after)
    {
        var file = new CodemodFile("Filters/F.cs", $"public class F\n{{\n    void Run(object filterContext, object context, object tagsRouteData, object form)\n    {{\n        {before}\n    }}\n}}\n");

        _codemod.Apply(file).Content.ShouldBe(file.Content.Replace(before, after, StringComparison.Ordinal));
    }

    [Fact]
    public void Leaves_other_files_alone()
    {
        var view = new CodemodFile("Views/Seeds/Index.cshtml", "@using System.Web.Mvc");
        _codemod.CanApply(view).ShouldBeFalse();
        _codemod.Apply(view).ShouldBeSameAs(view);

        var plain = Code("using System.Linq;\nclass A { }\n");
        _codemod.Apply(plain).ShouldBeSameAs(plain);
    }

    [Fact]
    public void Moves_the_generic_service_locator_and_adds_the_extensions_using()
    {
        var code = "using System.Web.Mvc;\n\npublic class SeedsController : Controller\n{\n    public ActionResult Run()\n    {\n"
                   + "        var clock = DependencyResolver.Current.GetService<IClock>();\n        var all = DependencyResolver.Current.GetServices<IClock>();\n"
                   + "        return View();\n    }\n}\n";

        var rewritten = _codemod.Apply(Code(code)).Content;

        rewritten.ShouldBe("using Microsoft.AspNetCore.Mvc;\nusing Microsoft.Extensions.DependencyInjection;\n\npublic class SeedsController : Controller\n{\n    public ActionResult Run()\n    {\n"
                           + "        var clock = HttpContext.RequestServices.GetService<IClock>();\n        var all = HttpContext.RequestServices.GetServices<IClock>();\n"
                           + "        return View();\n    }\n}\n");
        _codemod.Apply(Code(rewritten)).Content.ShouldBe(rewritten);
    }

    [Theory]
    // Outside a controller, or in a static member: no request in reach.
    [InlineData("public class Seeds { public object P() => DependencyResolver.Current.GetService<IClock>(); }\n")]
    [InlineData("public class SeedsController : Controller { public static object P() => DependencyResolver.Current.GetService<IClock>(); }\n")]
    public void Leaves_the_service_locator_where_no_request_is_in_reach(string code)
    {
        var file = Code(code);
        _codemod.Apply(file).Content.ShouldBe(code);
    }
}
