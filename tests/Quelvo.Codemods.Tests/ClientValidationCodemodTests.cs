namespace Quelvo.Codemods.Tests;

public class ClientValidationCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ClientValidation");
    private const string ProjectFile = "Harbour.Validation.csproj";
    private const string Library = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n  </ItemGroup>\n</Project>\n";
    private readonly ClientValidationCodemod _codemod = new();

    private static Dictionary<string, string> Folder(string name)
    {
        var root = Path.Combine(FixtureDir, name);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
    }

    private static Dictionary<string, string> Applied(Dictionary<string, string> files, ProjectChanges changes)
    {
        var result = new Dictionary<string, string>(files, StringComparer.Ordinal);
        foreach (var (path, text) in changes.Files)
        {
            result[path] = text!;
        }

        return result;
    }

    private static ProjectSnapshot Project(string source, string project = Library) =>
        new(ProjectFile, new Dictionary<string, string>(StringComparer.Ordinal) { [ProjectFile] = project, ["A.cs"] = source });

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var after = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        foreach (var (path, text) in Folder("after"))
        {
            after[path].ShouldBe(text, $"File: {path}");
        }
    }

    [Fact]
    public void Is_idempotent()
    {
        var once = Applied(Folder("before"), _codemod.Apply(new ProjectSnapshot(ProjectFile, Folder("before"))));

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Notes_that_each_adapter_needs_registering()
    {
        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, Folder("before")));

        changes.Notes.Count(n => n.Contains("IValidationAttributeAdapterProvider", StringComparison.Ordinal)).ShouldBe(2);
    }

    [Fact]
    public void Leaves_a_project_without_client_validation()
    {
        var project = Project("public class A : System.ComponentModel.DataAnnotations.ValidationAttribute { }\n");

        _codemod.CanApply(project).ShouldBeFalse();
        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    [InlineData("public override IEnumerable<ModelValidationResult> Validate(object container) { yield break; }", "Validate")]
    [InlineData("public override IEnumerable<ModelClientValidationRule> GetClientValidationRules() { return new[] { new ModelClientValidationRule { ValidationType = Metadata.PropertyName } }; }", "Metadata")]
    [InlineData("public override IEnumerable<ModelClientValidationRule> GetClientValidationRules() { var rule = new ModelClientValidationRule(); return new[] { rule }; }", "more than return rules")]
    [InlineData("public override IEnumerable<ModelClientValidationRule> GetClientValidationRules() { return new[] { new ModelClientValidationRangeRule(ErrorMessage, 1, 9) }; }", "can't read")]
    public void Leaves_an_adapter_it_cannot_read_with_a_note(string member, string why)
    {
        var project = Project($"public class A : DataAnnotationsModelValidator<B> {{ public A(ModelMetadata m, ControllerContext c, B b) : base(m, c, b) {{ }} {member} }}\n");

        var changes = _codemod.Apply(project);

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain(why);
    }

    [Fact]
    public void Leaves_a_validatable_attribute_that_reads_the_controller_context()
    {
        var project = Project("public class A : ValidationAttribute, IClientValidatable { public IEnumerable<ModelClientValidationRule> GetClientValidationRules(ModelMetadata m, ControllerContext c) { yield return new ModelClientValidationRule { ValidationType = c.HttpContext.Request.Path }; } }\n");

        var changes = _codemod.Apply(project);

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("controller context");
    }

    [Fact]
    public void An_adapter_without_rules_passes_on_the_attributes_own()
    {
        var changes = _codemod.Apply(Project("class A : DataAnnotationsModelValidator<B>\n{\n    public A(ModelMetadata m, ControllerContext c, B b) : base(m, c, b) { }\n}\n"));

        var text = changes.Files["A.cs"]!;
        text.ShouldContain("(Attribute as IClientModelValidator)?.AddValidation(context);");
        text.ShouldContain("public override string GetErrorMessage(ModelValidationContextBase validationContext)");
    }

    [Theory]
    [InlineData("ValidationType = Kind", "$\"data-val-{(Kind)}\"")]
    [InlineData("ValidationType = \"code\", ValidationParameters = { { Name, \"x\" } }", "$\"data-val-code-{(Name)}\"")]
    public void Builds_keys_from_expressions(string initializer, string key)
    {
        var changes = _codemod.Apply(Project($"class A : ValidationAttribute, IClientValidatable {{ public IEnumerable<ModelClientValidationRule> GetClientValidationRules(ModelMetadata metadata, ControllerContext context) {{ yield return new ModelClientValidationRule {{ {initializer} }}; }} }}\n"));

        changes.Files["A.cs"]!.ShouldContain(key);
    }

    [Fact]
    public void Leaves_a_web_project_file_alone()
    {
        var changes = _codemod.Apply(Project(
            "class A : ValidationAttribute, IClientValidatable { public IEnumerable<ModelClientValidationRule> GetClientValidationRules(ModelMetadata metadata, ControllerContext context) { yield break; } }\n",
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));

        changes.Files.Keys.ShouldBe(["A.cs"]);
    }
}
