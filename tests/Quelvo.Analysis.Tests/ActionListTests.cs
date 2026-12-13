using Quelvo.Analysis;

namespace Quelvo.Analysis.Tests;

public sealed class ActionListTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "quelvo-actions-" + Guid.NewGuid().ToString("N"));

    public ActionListTests()
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(
            Path.Combine(folder, "Shop.csproj"),
            "<Project ToolsVersion=\"15.0\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\"><ItemGroup><Compile Include=\"C.cs\" /></ItemGroup></Project>");
        File.WriteAllText(Path.Combine(folder, "C.cs"), """
            using System.Web.Mvc;
            using System.Web.Http;
            [Authorize(Roles = "Admin, Staff")]
            public class AdminController : Controller
            {
                public ActionResult Index() => View();
                [AllowAnonymous] public ActionResult Login() => View();
                [HttpPost] public ActionResult Save() => View();
                [NonAction] public void Helper() { }
                private void Hidden() { }
            }
            [RoutePrefix("api/items")]
            public class ItemsController : ApiController
            {
                [Route("{id}")] public string Get(int id) => "";
                [Route("")] [HttpPost] public void Create() { }
            }
            public class PostsController : ApiController
            {
                public int GetAll() => 0;
                public void Delete(int id) { }
            }
            """);
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Fact]
    public void Lists_actions_with_verbs_routes_and_roles()
    {
        var actions = ScanPipeline.CreateDefault().Run(folder).Actions;

        actions.Select(a => a.Controller + "." + a.Action).ShouldBe(
            ["Admin.Index", "Admin.Login", "Admin.Save", "Items.Get", "Items.Create", "Posts.GetAll", "Posts.Delete"]);
        actions.Single(a => a.Action == "Index").Roles.ShouldBe(["Admin", "Staff"]);
        actions.Single(a => a.Action == "Index").RequiresSignIn.ShouldBeTrue();
        actions.Single(a => a.Action == "Login").RequiresSignIn.ShouldBeFalse();
        actions.Single(a => a.Action == "Login").Roles.ShouldBeEmpty();
        actions.Single(a => a.Action == "Save").Verbs.ShouldBe(["POST"]);
        actions.Single(a => a.Action == "Get").Route.ShouldBe("api/items/{id}");
        actions.Single(a => a.Action == "Create").Route.ShouldBe("api/items");
        actions.Single(a => a.Action == "GetAll").Verbs.ShouldBe(["GET"]);
        actions.Single(a => a.Action == "Delete").Verbs.ShouldBe(["DELETE"]);
    }
}
