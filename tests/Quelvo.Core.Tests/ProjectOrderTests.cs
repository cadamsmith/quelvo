using Quelvo.Core;

namespace Quelvo.Core.Tests;

public class ProjectOrderTests
{
    private static ProjectInfo Project(string name, params string[] references) =>
        new(name, $"{name}/{name}.csproj", "C#", ProjectFormat.OldStyle, [], [])
        {
            ProjectReferences = [.. references.Select(r => $"{r}/{r}.csproj")],
        };

    private static string[] Names(IEnumerable<ProjectInfo> projects) => [.. projects.Select(p => p.Name)];

    [Fact]
    public void Puts_each_project_after_the_projects_it_references()
    {
        // Inventory order is by path, which here is the reverse of the build order.
        var projects = new[] { Project("A.Web", "B.Services"), Project("B.Services", "C.Data"), Project("C.Data") };

        Names(ProjectOrder.Sort(projects)).ShouldBe(["C.Data", "B.Services", "A.Web"]);
    }

    [Fact]
    public void Keeps_inventory_order_between_projects_that_are_ready_together()
    {
        var projects = new[] { Project("Web", "Core"), Project("Admin", "Core"), Project("Tools"), Project("Core") };

        Names(ProjectOrder.Sort(projects)).ShouldBe(["Tools", "Core", "Web", "Admin"]);
    }

    [Fact]
    public void Leaves_projects_without_references_in_inventory_order()
    {
        var projects = new[] { Project("B"), Project("A"), Project("C") };

        Names(ProjectOrder.Sort(projects)).ShouldBe(["B", "A", "C"]);
    }

    [Fact]
    public void Ignores_references_to_projects_outside_the_inventory_and_matches_paths_ignoring_case()
    {
        var web = Project("Web") with { ProjectReferences = ["../Shared/Shared.csproj", "$(SolutionDir)X/X.csproj", "DATA/data.csproj"] };
        var projects = new[] { web, Project("Data") };

        Names(ProjectOrder.Sort(projects)).ShouldBe(["Data", "Web"]);
        ProjectOrder.Cycles(projects).ShouldBeEmpty();
    }

    [Fact]
    public void Breaks_a_cycle_with_its_earliest_project_and_places_what_depends_on_it_after_the_whole_cycle()
    {
        var projects = new[] { Project("App", "Left"), Project("Left", "Right"), Project("Right", "Left"), Project("Other") };

        Names(ProjectOrder.Sort(projects)).ShouldBe(["Left", "Right", "App", "Other"]);
    }

    [Fact]
    public void Starts_a_cycle_only_after_what_the_cycle_references_outside_itself()
    {
        var projects = new[] { Project("Left", "Right"), Project("Right", "Left", "Base"), Project("Base") };

        Names(ProjectOrder.Sort(projects)).ShouldBe(["Base", "Left", "Right"]);
    }

    [Fact]
    public void Reports_each_cycle_once_with_its_members_in_inventory_order()
    {
        var projects = new[]
        {
            Project("App", "Left"), Project("Left", "Right"), Project("Right", "Left"), Project("Loop", "Loop"), Project("Base"),
        };

        ProjectOrder.Cycles(projects).Select(Names).ShouldBe([["Left", "Right"], ["Loop"]]);
    }

    [Fact]
    public void Sorting_an_already_sorted_list_changes_nothing()
    {
        var projects = new[] { Project("A.Web", "B.Services"), Project("B.Services", "C.Data"), Project("C.Data"), Project("D", "D") };
        var once = ProjectOrder.Sort(projects);

        Names(ProjectOrder.Sort(once)).ShouldBe(Names(once));
    }
}
