namespace Quelvo.Codemods.Tests;

public class ViewImportsCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ViewImports");

    private readonly ViewImportsCodemod _codemod = new();

    private static Dictionary<string, string> Folder(string name)
    {
        var root = Path.Combine(FixtureDir, name);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
    }

    private static Dictionary<string, string> Applied(IReadOnlyDictionary<string, string> files, ProjectChanges changes)
    {
        var result = new Dictionary<string, string>(files, StringComparer.Ordinal);
        foreach (var (path, text) in changes.Files)
        {
            if (text is null)
            {
                result.Remove(path);
            }
            else
            {
                result[path] = text;
            }
        }

        return result;
    }

    private static ProjectSnapshot Project(params (string Path, string Text)[] files) =>
        new("App.csproj", new Dictionary<string, string>(files.Select(f => KeyValuePair.Create(f.Path, f.Text)), StringComparer.Ordinal)
        {
            ["App.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
        });

    private static string Config(string namespaces, string pages = "<pages pageBaseType=\"System.Web.Mvc.WebViewPage\">", string extra = "") => $"""
        <?xml version="1.0"?>
        <configuration>
          <system.web.webPages.razor>
            {pages}
              <namespaces>
                {namespaces}
              </namespaces>
            </pages>
          </system.web.webPages.razor>
          {extra}
        </configuration>
        """;

    private const string Header = "@* Was the <namespaces> list in this folder's Web.config. *@\n";
    private const string Footer = "@using Microsoft.AspNetCore.Html\n@using Microsoft.AspNetCore.Http\n@addTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers\n";

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot("Garden.Web.csproj", before));

        var after = Applied(before, changes);
        var expected = Folder("after");
        after.Keys.Order().ShouldBe(expected.Keys.Order());
        foreach (var (path, text) in expected)
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        changes.Notes.Select(n => n[..n.IndexOf(':')]).ShouldBe(
        [
            "Areas/Admin/Views/web.config", // Microsoft.Web.Helpers
            "Areas/Admin/Views/web.config", // GardenViewBase
            "Areas/Admin/Views/web.config", // extra sections
            "Areas/Admin/Views/Home/Index.cshtml",
            "Branding/Views/Shared/_Footer.cshtml",
            "Views/Plants/Index.cshtml",
            "Views/Shared/_Layout.cshtml",
            "Views/Shared/_LoginPartial.cshtml",
        ]);
        changes.Notes[0].ShouldContain("dropped Microsoft.Web.Helpers");
        changes.Notes[1].ShouldContain("Garden.Web.Views.GardenViewBase");
        changes.Notes[2].ShouldContain("appSettings/add (Garden:AdminTheme), system.web/httpRuntime, system.webServer/modules");
        changes.Notes[5].ShouldContain("left session reads of \"LastPlantId\" alone");
        changes.Notes[6].ShouldContain("reads session \"GardenName\", \"VisitStart\" with GetString");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot("Garden.Web.csproj", before)));
        _codemod.Apply(new ProjectSnapshot("Garden.Web.csproj", once)).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Writes_the_template_namespaces_as_only_the_core_imports()
    {
        var project = Project(("Views/Web.config", Config("""
            <add namespace="System.Web.Mvc" />
            <add namespace="System.Web.Mvc.Ajax" />
            <add namespace="System.Web.Mvc.Html" />
            <add namespace="System.Web.Optimization" />
            <add namespace="System.Web.Routing" />
            """)));

        var changes = _codemod.Apply(project);

        changes.Files["Views/_ViewImports.cshtml"].ShouldBe(Header + Footer);
        changes.Files["Views/Web.config"].ShouldBeNull();
        changes.Notes.ShouldBeEmpty();
    }

    [Fact]
    public void Adds_the_bundle_tag_helpers_when_the_views_use_them()
    {
        var project = Project(
            ("Views/Web.config", Config("")),
            ("Views/Shared/_Layout.cshtml", "<style-bundle name=\"~/Content/css\" />\n"));

        _codemod.Apply(project).Files["Views/_ViewImports.cshtml"].ShouldBe(Header + Footer + "@addTagHelper *, DragonBundles\n");
    }

    [Fact]
    public void Appends_the_bundle_tag_helpers_to_an_existing_view_imports_once()
    {
        var project = Project(
            ("Views/_ViewImports.cshtml", "@using Garden.Web"),
            ("Views/Home/Index.cshtml", "<script-bundle name=\"~/bundles/app\" />\n"),
            ("Areas/Admin/Views/_ViewImports.cshtml", "@using Garden.Admin\n"));

        _codemod.CanApply(project).ShouldBeTrue();
        var changes = _codemod.Apply(project);

        changes.Files.Keys.ShouldBe(["Views/_ViewImports.cshtml"]);
        changes.Files["Views/_ViewImports.cshtml"].ShouldBe("@using Garden.Web\n@addTagHelper *, DragonBundles\n");
        var once = Applied(project.Files, changes);
        _codemod.CanApply(new ProjectSnapshot("App.csproj", once)).ShouldBeFalse();
    }

    [Fact]
    public void Handles_clear_and_does_not_repeat_the_added_namespaces()
    {
        var project = Project(("Views/Web.config", Config("""
            <add namespace="Garden.Old" />
            <clear />
            <add namespace="Microsoft.AspNetCore.Http" />
            <add namespace="Garden.Web" />
            """)));

        _codemod.Apply(project).Files["Views/_ViewImports.cshtml"].ShouldBe(
            Header + "@using Microsoft.AspNetCore.Http\n@using Garden.Web\n@using Microsoft.AspNetCore.Html\n@addTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers\n");
    }

    [Fact]
    public void Reads_a_config_that_starts_with_a_byte_order_mark()
    {
        var project = Project(("Views/Web.config", "﻿" + Config("<add namespace=\"Garden.Web\" />")));

        _codemod.Apply(project).Files["Views/_ViewImports.cshtml"].ShouldBe(Header + "@using Garden.Web\n" + Footer);
    }

    [Fact]
    public void Writes_crlf_when_the_config_has_crlf()
    {
        var project = Project(("Views/Web.config", Config("<add namespace=\"Garden.Web\" />").ReplaceLineEndings("\r\n")));

        _codemod.Apply(project).Files["Views/_ViewImports.cshtml"].ShouldBe((Header + "@using Garden.Web\n" + Footer).ReplaceLineEndings("\r\n"));
    }

    [Theory]
    [InlineData("System.Web.Mvc.WebViewPage, System.Web.Mvc, Version=5.2.3.0")]
    [InlineData("System.Web.Mvc.WebViewPage`1")]
    public void Says_nothing_about_the_template_base_type(string baseType)
    {
        var project = Project(("Views/Web.config", Config("", $"<pages pageBaseType=\"{baseType}\">")));
        _codemod.Apply(project).Notes.ShouldBeEmpty();
    }

    [Theory]
    // Not in a Views folder.
    [InlineData("Web.config")]
    [InlineData("Areas/Admin/DynamicData/web.config")]
    [InlineData("Views/Shared/Web.config")]
    [InlineData("MyViews/Web.config")]
    public void Leaves_other_configs_alone(string path)
    {
        var project = Project((path, Config("<add namespace=\"Garden.Web\" />")));
        _codemod.CanApply(project).ShouldBeFalse();
        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    // No Razor section, or not XML.
    [InlineData("<configuration><system.webServer><handlers><remove name=\"BlockViewHandler\" /></handlers></system.webServer></configuration>")]
    [InlineData("<configuration><system.web.webPages.razor>")]
    public void Leaves_a_views_config_without_a_razor_section_alone(string config)
    {
        _codemod.Apply(Project(("Views/Web.config", config))).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_a_views_folder_that_has_imports_already_alone()
    {
        var project = Project(
            ("Views/Web.config", Config("<add namespace=\"Garden.Web\" />")),
            ("Views/_viewimports.cshtml", "@using Garden.Web\n"));

        var changes = _codemod.Apply(project);
        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("<p>@Session[\"Name\"]</p>", "<p>@Context.Session.GetString(\"Name\")</p>")]
    [InlineData("<p>@HttpContext.Current.Session[\"Name\"]</p>", "<p>@Context.Session.GetString(\"Name\")</p>")]
    [InlineData("@($\"Hi {Session[\"Name\"]}\")", "@($\"Hi {Context.Session.GetString(\"Name\")}\")")]
    [InlineData("@Session[\"Name\"], @Session[\"Name\"]", "@Context.Session.GetString(\"Name\"), @Context.Session.GetString(\"Name\")")]
    public void Rewrites_printed_session_reads(string view, string expected)
    {
        var project = Project(
            ("Views/_ViewImports.cshtml", "@using Microsoft.AspNetCore.Http\n"),
            ("Views/Home/Index.cshtml", view));

        var changes = _codemod.Apply(project);
        changes.Files.Keys.ShouldBe(["Views/Home/Index.cshtml"]);
        changes.Files["Views/Home/Index.cshtml"].ShouldBe(expected);
        changes.Notes.ShouldHaveSingleItem().ShouldContain("must use Session.SetString");
    }

    [Fact]
    public void Drops_a_views_own_using_of_a_template_namespace()
    {
        var project = Project(("Views/Beds/Index.cshtml", "\uFEFF@using System.Web.Mvc.Html\n@using Quay.Web.Models\n@using System.Web.Optimization;\n<p>@Html.ActionLink(\"x\", \"y\")</p>\n"));

        var changes = _codemod.Apply(project);

        changes.Files["Views/Beds/Index.cshtml"].ShouldBe("\uFEFF@using Quay.Web.Models\n<p>@Html.ActionLink(\"x\", \"y\")</p>\n");
        changes.Notes.ShouldBeEmpty();
        _codemod.Apply(Project(("Views/Beds/Index.cshtml", changes.Files["Views/Beds/Index.cshtml"]!))).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Adds_the_http_using_when_no_imports_file_has_it()
    {
        var project = Project(("Views/Home/Index.cshtml", "<p>@Session[\"Name\"]</p>\r\n"));

        _codemod.Apply(project).Files["Views/Home/Index.cshtml"]
            .ShouldBe("@using Microsoft.AspNetCore.Http\r\n<p>@Context.Session.GetString(\"Name\")</p>\r\n");
    }

    [Fact]
    public void Adds_the_http_using_after_a_byte_order_mark()
    {
        var project = Project(("Views/Home/Index.cshtml", "\uFEFF<p>@Session[\"Name\"]</p>\n"));

        _codemod.Apply(project).Files["Views/Home/Index.cshtml"]
            .ShouldBe("\uFEFF@using Microsoft.AspNetCore.Http\n<p>@Context.Session.GetString(\"Name\")</p>\n");
    }

    [Theory]
    // Read but not printed: GetString would change the type and still compile.
    [InlineData("@{ var id = Session[\"Id\"]; }")]
    [InlineData("@{ var id = (int)HttpContext.Current.Session[\"Id\"]; }")]
    [InlineData("@if (Session[\"Id\"] != null) { <p>x</p> }")]
    [InlineData("@Session[\"Id\"].ToString()")]
    [InlineData("@{ Session[\"Id\"] = 1; }")]
    [InlineData("@($\"{Session[\"Id\"]:D4}\")")]
    public void Leaves_other_session_reads_alone_with_a_note(string view)
    {
        var changes = _codemod.Apply(Project(("Views/Home/Index.cshtml", view)));
        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("left session reads of \"Id\" alone");
    }

    [Theory]
    // Not the page's session, or a key that is not a plain literal.
    [InlineData("Views/Home/Index.cshtml", "<p>@Model.Session[\"Id\"]</p>")]
    [InlineData("Views/Home/Index.cshtml", "<p>@ViewBag.Session[\"Id\"]</p>")]
    [InlineData("Views/Home/Index.cshtml", "<p>@MySession[\"Id\"]</p>")]
    [InlineData("Views/Home/Index.cshtml", "<p>@Session[key]</p>")]
    // A helper in App_Code is not a RazorPage and has no Context.
    [InlineData("App_Code/Helpers.cshtml", "@helper M() { <p>@Session[\"Id\"]</p> }")]
    // Not a view.
    [InlineData("Controllers/HomeController.cs", "var x = Session[\"Id\"];")]
    public void Leaves_other_code_alone(string path, string text)
    {
        var project = Project((path, text));
        _codemod.CanApply(project).ShouldBeFalse();
        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Does_not_note_a_session_key_the_code_already_stores_as_text()
    {
        var project = Project(
            ("Views/Home/Index.cshtml", "<p>@Session[\"Picker\"] @Session[\"Basket\"]</p>"),
            ("Global.asax.cs", "class G { void S(Microsoft.AspNetCore.Http.HttpContext context) => context.Session.SetString(\"Picker\", \"guest\"); }"));

        var changes = _codemod.Apply(project);

        changes.Files["Views/Home/Index.cshtml"].ShouldNotBeNull().ShouldContain("Context.Session.GetString(\"Picker\")");
        var note = changes.Notes.ShouldHaveSingleItem();
        note.ShouldContain("reads session \"Basket\" with GetString");
        note.ShouldNotContain("Picker");
    }

    [Fact]
    public void Notes_nothing_when_the_code_stores_every_printed_key_as_text()
    {
        var project = Project(
            ("Views/Home/Index.cshtml", "<p>@Session[\"Picker\"]</p>"),
            ("Global.asax.cs", "class G { void S(Microsoft.AspNetCore.Http.HttpContext context) => context.Session.SetString(\"Picker\", \"guest\"); }"));

        _codemod.Apply(project).Notes.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("@model System.Web.Mvc.HandleErrorInfo\n\n<h1>Error.</h1>\n", "\n<h1>Error.</h1>\n")]
    [InlineData("@model HandleErrorInfo\n<h1>Error.</h1>\n", "<h1>Error.</h1>\n")]
    [InlineData("@model global::System.Web.Mvc.HandleErrorInfo  \r\n<h1>Error.</h1>\r\n", "<h1>Error.</h1>\r\n")]
    [InlineData("\uFEFF@model System.Web.Mvc.HandleErrorInfo\r\n@{ ViewBag.Title = \"Error\"; }\r\n", "\uFEFF@{ ViewBag.Title = \"Error\"; }\r\n")]
    [InlineData("@{ Layout = null; }\n@model System.Web.Mvc.HandleErrorInfo\n<h1>Error.</h1>", "@{ Layout = null; }\n<h1>Error.</h1>")]
    [InlineData("<h1>Error.</h1>\n@model System.Web.Mvc.HandleErrorInfo", "<h1>Error.</h1>\n")]
    public void Drops_a_handle_error_info_model_the_view_never_reads(string view, string expected)
    {
        // No Views/Web.config: the directive alone makes the codemod apply.
        var project = Project(("Views/Shared/Error.cshtml", view));

        _codemod.CanApply(project).ShouldBeTrue();
        var changes = _codemod.Apply(project);
        changes.Files.Keys.ShouldBe(["Views/Shared/Error.cshtml"]);
        changes.Files["Views/Shared/Error.cshtml"].ShouldBe(expected);
        changes.Notes.ShouldBeEmpty();

        _codemod.Apply(Project(("Views/Shared/Error.cshtml", expected))).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Drops_the_handle_error_info_model_and_rewrites_session_reads_in_one_view()
    {
        var project = Project(
            ("Views/_ViewImports.cshtml", "@using Microsoft.AspNetCore.Http\n"),
            ("Views/Shared/Error.cshtml", "@model System.Web.Mvc.HandleErrorInfo\n<p>Sorry, @Session[\"Name\"]</p>\n"));

        _codemod.Apply(project).Files["Views/Shared/Error.cshtml"].ShouldBe("<p>Sorry, @Context.Session.GetString(\"Name\")</p>\n");
    }
    [Theory]
    [InlineData("<p>@Model.Exception.Message</p>")]
    [InlineData("<p>@Model.ControllerName / @Model.ActionName</p>")]
    [InlineData("@{ var info = ViewData.Model; }")]
    public void Leaves_a_handle_error_info_model_the_view_reads_with_a_note(string body)
    {
        var view = "@model System.Web.Mvc.HandleErrorInfo\n" + body;
        var changes = _codemod.Apply(Project(("Views/Shared/Error.cshtml", view)));

        changes.Files.ShouldBeEmpty();
        var note = changes.Notes.ShouldHaveSingleItem();
        note.ShouldStartWith("Views/Shared/Error.cshtml: reads Model as HandleErrorInfo");
        note.ShouldContain("IExceptionHandlerPathFeature");
    }

    [Theory]
    // Another model, a type that only ends in HandleErrorInfo, or one in another namespace.
    [InlineData("Views/Shared/Error.cshtml", "@model ErrorViewModel\n<h1>Error.</h1>")]
    [InlineData("Views/Shared/Error.cshtml", "@model MyHandleErrorInfo\n<h1>Error.</h1>")]
    [InlineData("Views/Shared/Error.cshtml", "@model Garden.Web.Models.HandleErrorInfo\n<h1>Error.</h1>")]
    [InlineData("Views/Shared/Error.cshtml", "@model HandleErrorInfoView\n<h1>Error.</h1>")]
    // Not a directive at the start of a line.
    [InlineData("Views/Shared/Error.cshtml", "<p>Uses @@model HandleErrorInfo in MVC 5.</p>")]
    [InlineData("Views/Shared/Error.cshtml", "<p>@model System.Web.Mvc.HandleErrorInfo</p>")]
    // A view-level using of System.Web.Mvc is a separate error, not this one.
    [InlineData("Views/Shared/Error.cshtml", "@using Quay.Web.Models\n<h1>Error.</h1>")]
    // Not a view.
    [InlineData("App_Code/Errors.cshtml", "@model System.Web.Mvc.HandleErrorInfo\n<h1>Error.</h1>")]
    [InlineData("Controllers/ErrorController.cs", "@model System.Web.Mvc.HandleErrorInfo")]
    public void Leaves_other_model_directives_alone(string path, string text)
    {
        var project = Project((path, text));
        _codemod.CanApply(project).ShouldBeFalse();
        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }
}
