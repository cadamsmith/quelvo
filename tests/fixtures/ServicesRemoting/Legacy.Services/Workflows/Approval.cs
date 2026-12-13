using System.Activities;

namespace Legacy.Services.Workflows;

// Synthetic fixture: an approval step as a Workflow activity, run inline and as a long-running instance.
public sealed class ApproveOrder : CodeActivity<bool>
{
    public InArgument<int> OrderId { get; set; } = new();

    protected override bool Execute(CodeActivityContext context) => OrderId.Get(context) > 0;
}

public static class Approval
{
    public static void Run()
    {
        WorkflowInvoker.Invoke(new ApproveOrder());
        new WorkflowApplication(new ApproveOrder()).Run();
    }
}
