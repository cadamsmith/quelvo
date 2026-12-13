namespace Quelvo.Replay.Tests;

public class ErrorReportTextTests
{
    // In the shape of an error report the platform module sent, from System.Web and from ASP.NET Core (invented app).
    private const string Legacy = """
        http POST /errorlog/errors
        application=FLEET machine=build-01 note=Unhandled error type=System.ArgumentException message=The parameters dictionary contains a null entry for parameter 'id' of non-nullable type 'System.Int32' for method 'System.Web.Mvc.JsonResult Get(Int32)' in 'Tides.Web.Controllers.GaugesController'.
        Parameter name: parameters
        detail=System.ArgumentException: The parameters dictionary contains a null entry for parameter 'id' of non-nullable type 'System.Int32' for method 'System.Web.Mvc.JsonResult Get(Int32)' in 'Tides.Web.Controllers.GaugesController'.
        Parameter name: parameters
           at System.Web.Mvc.ActionDescriptor.ExtractParameterFromDictionary(ParameterInfo parameterInfo, IDictionary`2 parameters, MethodInfo methodInfo)
           at System.Web.Mvc.ControllerActionInvoker.InvokeActionMethod(ControllerContext controllerContext, ActionDescriptor actionDescriptor, IDictionary`2 parameters)
        """;

    private const string Migrated = """
        http POST /errorlog/errors
        application=FLEET machine=build-01 note=Unhandled error type=System.ArgumentException message=The parameters dictionary contains a null entry for parameter 'id' of non-nullable type 'System.Int32' for method 'Microsoft.AspNetCore.Mvc.JsonResult Get(Int32)' in 'Tides.Web.Controllers.GaugesController'. (Parameter 'parameters')
        detail=System.ArgumentException: The parameters dictionary contains a null entry for parameter 'id' of non-nullable type 'System.Int32' for method 'Microsoft.AspNetCore.Mvc.JsonResult Get(Int32)' in 'Tides.Web.Controllers.GaugesController'. (Parameter 'parameters')
           at MvcRequiredParameters.OnActionExecuting(ActionExecutingContext context) in D:\work\Tides.Web\Program.cs:line 164
        --- End of stack trace from previous location ---
           at Microsoft.AspNetCore.Mvc.Infrastructure.ControllerActionInvoker.Rethrow(ActionExecutedContextSealed context)
        """;

    [Fact]
    public void The_same_error_from_each_platform_is_the_same_error()
    {
        ErrorReportText.SameError(Legacy, Migrated).ShouldBeTrue();
    }

    [Fact]
    public void A_different_message_is_a_different_error()
    {
        ErrorReportText.SameError(Legacy, Migrated.Replace("parameter 'id'", "parameter 'gaugeId'", StringComparison.Ordinal)).ShouldBeFalse();
    }

    [Fact]
    public void A_different_exception_type_is_a_different_error()
    {
        ErrorReportText.SameError(Legacy, Migrated.Replace("type=System.ArgumentException", "type=System.InvalidOperationException", StringComparison.Ordinal))
            .ShouldBeFalse();
    }

    [Fact]
    public void Text_without_a_stack_trace_is_not_an_error_report()
    {
        ErrorReportText.SameError("smtp mail to a@b.example: Digest\nSent 1", "smtp mail to a@b.example: Digest\nSent 2").ShouldBeFalse();
        ErrorReportText.SameError("http POST /x\nname=System.Web.Mvc.Thing", "http POST /x\nname=Microsoft.AspNetCore.Mvc.Thing").ShouldBeFalse();
    }
}
