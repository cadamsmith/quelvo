using Quelvo.Core;

namespace Quelvo.Agent;

/// <summary>
/// Plans a migration per project and (later) drives the build → fix → test → replay loop.
/// Planning is done. Of the loop, only build → fix with deterministic fixers exists (<see cref="BuildFixLoop"/>, ADR 0146);
/// running the whole loop is not implemented.
/// </summary>
public sealed class Orchestrator(IRecipeLoader recipes, IDecisionModel decisions, IReadOnlyList<ITool> tools)
{
    public IRecipeLoader Recipes { get; } = recipes;

    public IDecisionModel Decisions { get; } = decisions;

    public IReadOnlyList<ITool> Tools { get; } = tools;

    /// <summary>
    /// One step per project, each after the projects it references (leaf libraries first), ties in inventory order
    /// (<see cref="ProjectOrder"/>, ADR 0073).
    /// </summary>
    public static MigrationPlan Plan(Inventory inventory) => new(
        ProjectOrder.Sort(inventory.Projects)
            .Select((project, index) => new MigrationStep(index + 1, project.Path, $"Migrate {project.Name} to net10.0"))
            .ToList());

    public Task<RunResult> RunAsync(MigrationPlan plan, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException("The whole agent loop is not implemented yet: only its build → fix part (BuildFixLoop, ADR 0146). See issue #3.");
}
