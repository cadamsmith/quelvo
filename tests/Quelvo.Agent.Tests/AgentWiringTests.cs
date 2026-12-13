using Quelvo.Core;

namespace Quelvo.Agent.Tests;

public class AgentWiringTests
{
    private sealed class FakeLlm(string reply) : ILlmClient
    {
        public Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken = default) =>
            Task.FromResult(reply);
    }

    private sealed class IncompleteLlm : ILlmClient
    {
        public Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken = default) =>
            Task.FromException<string>(new LlmIncompleteException("declined") { StopReason = "refusal" });
    }

    private static readonly DecisionQuestion Question =
        new(DecisionKind.DiffMeaningful, "Legacy: 12.50, migrated: 12.5", ["meaningful", "harmless"]);

    [Fact]
    public async Task Decision_model_returns_a_typed_answer_from_the_options()
    {
        var decision = await new LlmDecisionModel(new FakeLlm(" Meaningful\n"))
            .DecideAsync(Question, TestContext.Current.CancellationToken);

        decision.Answer.ShouldBe("meaningful");
        decision.NeedsHumanReview().ShouldBeTrue("confidence is not calibrated yet");
    }

    [Fact]
    public async Task Decision_model_refuses_to_guess_on_an_off_menu_reply()
    {
        var decision = await new LlmDecisionModel(new FakeLlm("probably fine?"))
            .DecideAsync(Question, TestContext.Current.CancellationToken);

        decision.Answer.ShouldBeNull();
        decision.NeedsHumanReview().ShouldBeTrue();
    }

    [Fact]
    public async Task Decision_model_gives_no_answer_when_the_reply_is_not_whole()
    {
        var decision = await new LlmDecisionModel(new IncompleteLlm())
            .DecideAsync(Question, TestContext.Current.CancellationToken);

        decision.Answer.ShouldBeNull();
        decision.NeedsHumanReview().ShouldBeTrue();
    }

    [Fact]
    public void Orchestrator_plans_referenced_projects_first()
    {
        // Inventory order is by path: Web sorts before Domain here, but Web references Domain.
        var inventory = new Inventory("/app", [],
        [
            new ProjectInfo("Web", "App.A/Web.csproj", "C#", ProjectFormat.OldStyle, ["v4.7.2"], [])
            {
                ProjectReferences = ["App.B/Domain.csproj"],
            },
            new ProjectInfo("Domain", "App.B/Domain.csproj", "C#", ProjectFormat.SdkStyle, ["netstandard2.0"], []),
        ]);

        var plan = Orchestrator.Plan(inventory);

        plan.Steps.Select(s => (s.Order, s.ProjectPath)).ShouldBe([(1, "App.B/Domain.csproj"), (2, "App.A/Web.csproj")]);
        plan.Steps[0].Description.ShouldBe("Migrate Domain to net10.0");
    }

    [Fact]
    public void Orchestrator_plans_one_step_per_project()
    {
        var inventory = new Inventory("/app", [],
        [
            new ProjectInfo("Domain", "Domain/Domain.csproj", "C#", ProjectFormat.SdkStyle, ["netstandard2.0"], []),
            new ProjectInfo("Web", "Web/Web.csproj", "C#", ProjectFormat.OldStyle, ["v4.7.2"], []),
        ]);

        var orchestrator = new Orchestrator(
            new FileSystemRecipeLoader(RepoPaths.Recipes), new LlmDecisionModel(new FakeLlm("harmless")), []);

        Orchestrator.Plan(inventory).Steps.Select(s => s.ProjectPath).ShouldBe(["Domain/Domain.csproj", "Web/Web.csproj"]);
        orchestrator.Tools.ShouldBeEmpty();
    }
}
