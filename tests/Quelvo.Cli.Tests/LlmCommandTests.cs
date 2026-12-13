using Quelvo.Agent;
using Quelvo.Cli;

namespace Quelvo.Cli.Tests;

/// <summary>Which LLM the environment selects, and <c>quelvo llm</c> (ADR 0134). Nothing here sends a request.</summary>
public class LlmCommandTests
{
    private static Func<string, string?> Env(params (string Name, string Value)[] values)
    {
        var map = values.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal);
        return name => map.GetValueOrDefault(name);
    }

    [Fact]
    public void No_setting_means_no_LLM_and_every_judgment_goes_to_a_person()
    {
        var (setup, error) = LlmSetup.Read(Env());

        error.ShouldBeNull();
        setup!.Mode.ShouldBe("none");
        setup.UsesLlm.ShouldBeFalse();
        setup.CreateClient(Env()).ShouldBeNull();
        setup.CreateDecisionModel(Env()).ShouldBeOfType<PersonDecisionModel>();
    }

    [Fact]
    public async Task The_person_decision_model_never_answers()
    {
        var decision = await new PersonDecisionModel().DecideAsync(
            new DecisionQuestion(DecisionKind.DiffMeaningful, "12.50 vs 12.5", ["harmless", "meaningful"]), TestContext.Current.CancellationToken);

        decision.Answer.ShouldBeNull();
        decision.NeedsHumanReview().ShouldBeTrue();
    }

    [Theory]
    [InlineData("gpt")]
    [InlineData("openai")]
    public void An_unknown_mode_is_an_error(string mode)
    {
        var (setup, error) = LlmSetup.Read(Env(("QUELVO_LLM", mode)));

        setup.ShouldBeNull();
        error.ShouldNotBeNull().ShouldContain("Use one of: none, claude, bedrock, vertex, foundry, openai-compatible");
    }

    [Fact]
    public void Vertex_needs_its_project_and_region()
    {
        LlmSetup.Read(Env(("QUELVO_LLM", "vertex"), ("CLOUD_ML_REGION", "global"))).Error.ShouldBe("QUELVO_LLM=vertex needs ANTHROPIC_VERTEX_PROJECT_ID.");
    }

    [Theory]
    [InlineData(null, "stub-model", "needs QUELVO_LLM_ENDPOINT.")]
    [InlineData("http://localhost:11434/v1/", null, "needs QUELVO_LLM_MODEL.")]
    [InlineData("localhost:11434", "stub-model", "is not an http(s) URL.")]
    public void An_OpenAI_compatible_endpoint_needs_a_URL_and_a_model(string? endpoint, string? model, string expected)
    {
        var values = new List<(string, string)> { ("QUELVO_LLM", "openai-compatible") };
        if (endpoint is not null) values.Add(("QUELVO_LLM_ENDPOINT", endpoint));
        if (model is not null) values.Add(("QUELVO_LLM_MODEL", model));

        LlmSetup.Read(Env([.. values])).Error.ShouldNotBeNull().ShouldEndWith(expected);
    }

    [Fact]
    public void An_OpenAI_compatible_endpoint_builds_a_client_without_sending_anything()
    {
        var env = Env(("QUELVO_LLM", "OpenAI-Compatible"), ("QUELVO_LLM_ENDPOINT", "http://localhost:11434/v1/"), ("QUELVO_LLM_MODEL", "stub-model"));
        var (setup, _) = LlmSetup.Read(env);

        setup!.Destination.ShouldBe("http://localhost:11434/v1/, the OpenAI-compatible server you named");
        setup.CreateDecisionModel(env).ShouldBeOfType<LlmDecisionModel>();
    }

    [Fact]
    public async Task Llm_command_says_nothing_leaves_the_machine_by_default()
    {
        var output = new StringWriter();

        var code = await LlmCommand.RunAsync(check: true, Env(), output, new StringWriter(), TestContext.Current.CancellationToken);

        code.ShouldBe(0);
        output.ToString().ShouldContain("LLM mode: none");
        output.ToString().ShouldContain("Requests go to: nowhere: no LLM is used, and every judgment goes to a person");
        output.ToString().ShouldContain("Check: nothing to check; no LLM is used.");
    }

    [Fact]
    public async Task Llm_command_names_the_destination_and_what_is_sent()
    {
        var output = new StringWriter();

        var code = await LlmCommand.RunAsync(check: false, Env(("QUELVO_LLM", "bedrock"), ("QUELVO_LLM_MODEL", "anthropic.claude-opus-5-5")),
            output, new StringWriter(), TestContext.Current.CancellationToken);

        code.ShouldBe(0);
        output.ToString().ShouldContain("Requests go to: Amazon Bedrock, in your AWS account and region");
        output.ToString().ShouldContain("Model: anthropic.claude-opus-5-5");
        output.ToString().ShouldContain("docs/llm-data.md");
    }

    [Fact]
    public async Task Llm_command_reports_a_bad_mode_and_exits_1()
    {
        var error = new StringWriter();

        var code = await LlmCommand.RunAsync(false, Env(("QUELVO_LLM", "nope")), new StringWriter(), error, TestContext.Current.CancellationToken);

        code.ShouldBe(1);
        error.ToString().ShouldContain("QUELVO_LLM=nope is not a mode.");
    }
}
