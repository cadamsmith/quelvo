using Quelvo.Core;

namespace Quelvo.Core.Tests;

public class ModelTests
{
    [Fact]
    public void Severity_orders_from_info_to_high()
    {
        new[] { Severity.High, Severity.Info, Severity.Medium, Severity.Low }.Order()
            .ShouldBe([Severity.Info, Severity.Low, Severity.Medium, Severity.High]);
    }

    [Fact]
    public void RunResult_succeeds_only_when_build_tests_and_replay_all_pass()
    {
        new RunResult("app", Built: true, TestsPassed: true, ReplayClean: true, CostUsd: 0, Steps: 1).Succeeded.ShouldBeTrue();
        new RunResult("app", Built: true, TestsPassed: true, ReplayClean: false, CostUsd: 0, Steps: 1).Succeeded.ShouldBeFalse();
    }
}
