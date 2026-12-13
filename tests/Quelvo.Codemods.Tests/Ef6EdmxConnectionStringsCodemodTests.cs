namespace Quelvo.Codemods.Tests;

public class Ef6EdmxConnectionStringsCodemodTests
{
    private readonly Ef6EdmxConnectionStringsCodemod _codemod = new();

    private const string Moved = """<Schema Namespace="M.Store" Provider="Microsoft.Data.SqlClient" xmlns="http://schemas.microsoft.com/ado/2009/11/edm/ssdl">""";
    private const string NotMoved = """<Schema Namespace="M.Store" Provider="System.Data.SqlClient" xmlns="http://schemas.microsoft.com/ado/2009/11/edm/ssdl">""";

    private static string Settings(string connectionString) =>
        "{\n  \"ConnectionStrings\": {\n    \"TidesEntities\": \"" + connectionString + "\"\n  },\n  \"Other\": \"provider=System.Data.SqlClient;\"\n}\n";

    private const string Old =
        @"metadata=res://*/TidesModel.csdl|res://*/TidesModel.ssdl|res://*/TidesModel.msl;provider=System.Data.SqlClient;provider connection string=\""data source=.;initial catalog=Tides;integrated security=True;App=EntityFramework\""";

    private static ProjectSnapshot App(string settings, string model, string modelPath = "TidesModel.edmx", bool modelInLibrary = true)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Tides.Web.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["appsettings.json"] = settings,
        };
        if (!modelInLibrary)
        {
            files[modelPath] = model;
            return new ProjectSnapshot("Tides.Web.csproj", files);
        }

        var library = new ProjectSnapshot("Tides.Data.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Tides.Data.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\" />",
            [modelPath] = model,
        });
        return new ProjectSnapshot("Tides.Web.csproj", files) { References = [library] };
    }

    [Fact]
    public void Moves_the_provider_and_keeps_encryption_off_for_a_moved_model_in_a_referenced_project()
    {
        var project = App(Settings(Old), Moved);

        var changes = _codemod.Apply(project);

        changes.Files["appsettings.json"].ShouldBe(Settings(
            @"metadata=res://*/TidesModel.csdl|res://*/TidesModel.ssdl|res://*/TidesModel.msl;provider=Microsoft.Data.SqlClient;provider connection string=\""Encrypt=False;data source=.;initial catalog=Tides;integrated security=True;App=EntityFramework\"""));
        changes.Notes.ShouldHaveSingleItem().ShouldContain("Encrypt=False");
    }

    [Fact]
    public void Matches_a_model_in_a_subfolder_by_its_file_name()
    {
        var subfolder = Old.Replace("res://*/TidesModel.", "res://*/Data.TidesModel.", StringComparison.Ordinal);
        var changes = _codemod.Apply(App(Settings(subfolder), Moved, "Data/TidesModel.edmx", modelInLibrary: false));

        changes.Files["appsettings.json"]!.ShouldContain("provider=Microsoft.Data.SqlClient;");
    }

    [Fact]
    public void Keeps_an_Encrypt_setting_the_connection_string_already_has()
    {
        var encrypted = Old.Replace("App=EntityFramework", "Encrypt=True;App=EntityFramework", StringComparison.Ordinal);
        var changes = _codemod.Apply(App(Settings(encrypted), Moved));

        changes.Files["appsettings.json"]!.ShouldNotContain("Encrypt=False");
        changes.Files["appsettings.json"]!.ShouldContain("provider=Microsoft.Data.SqlClient;");
        changes.Notes.ShouldBeEmpty();
    }

    [Fact]
    public void Is_idempotent()
    {
        var project = App(Settings(Old), Moved);
        var once = project with { Files = new Dictionary<string, string>(project.Files) { ["appsettings.json"] = _codemod.Apply(project).Files["appsettings.json"]! } };

        _codemod.Apply(once).Files.ShouldBeEmpty();
    }

    [Theory]
    // The model is still on System.Data.SqlClient: the SSDL and the connection string must agree.
    [InlineData(NotMoved, "TidesModel.edmx")]
    // No model by that name anywhere.
    [InlineData(Moved, "OtherModel.edmx")]
    public void Leaves_connection_strings_for_models_it_did_not_move(string model, string modelPath)
    {
        _codemod.Apply(App(Settings(Old), model, modelPath)).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_plain_connection_strings_alone()
    {
        var plain = @"data source=.;initial catalog=Tides;provider=System.Data.SqlClient;";
        _codemod.Apply(App(Settings(plain), Moved)).Files.ShouldBeEmpty();
    }
}
