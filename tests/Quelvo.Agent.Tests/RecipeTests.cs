namespace Quelvo.Agent.Tests;

/// <summary>Keeps the repo's recipes/ folder honest: every real recipe has the four sections.</summary>
public class RecipeTests
{
    private static readonly IReadOnlyList<Recipe> Recipes = new FileSystemRecipeLoader(RepoPaths.Recipes).LoadAll();

    [Fact]
    public void Seeded_recipes_are_all_present()
    {
        Recipes.Select(r => r.Name).ShouldBe(
        [
            "antiforgery-failure-status", "binaryformatter-payloads", "bundling-replacement", "case-sensitivity-linux",
            "child-actions-to-view-components", "controller-discovery", "custom-view-engines", "di-container-to-builtin", "ef6-on-net10",
            "exception-message-changes", "fake-http-context-subclasses", "forms-auth-to-cookie-auth", "global-asax-to-program", "html-helper-overloads",
            "http-handlers-to-endpoints", "httpcontext-current", "httpmodules-to-middleware", "icu-culture-formats",
            "json-casing-and-dates", "membership-to-identity", "owin-auth-to-aspnetcore-auth", "package-and-build-fixes", "sdk-style-conversion",
            "static-files-wwwroot", "system-web-cache", "wcf-clients", "wcf-to-corewcf", "webapi2-to-controllers",
            "webconfig-to-appsettings", "webforms-to-razor-pages",
        ], ignoreOrder: true);
    }

    [Fact]
    public void Every_recipe_has_the_four_sections_unless_it_is_a_placeholder()
    {
        Recipes.Where(r => r.IsPlaceholder).Select(r => r.Name)
            .ShouldBe(["wcf-to-corewcf"], ignoreOrder: true);

        foreach (var recipe in Recipes.Where(r => !r.IsPlaceholder))
        {
            foreach (var section in Recipe.RequiredSections)
            {
                recipe.HasSection(section).ShouldBeTrue($"{recipe.Name} is missing '## {section}'");
            }
        }
    }
}
