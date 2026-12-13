using System;

namespace Legacy.LookAlikes.Infrastructure;

// Synthetic fixture: the app's own in-memory MessageQueue, not MSMQ.
public sealed class MessageQueue
{
    public static void Enable(int maxPerQueue) { }

    public void Post(string message) { }
}

// The app's own ServiceHost and CodeActivity, not WCF's or Workflow's.
public sealed class ServiceHost
{
    public void Start() { }
}

public abstract class CodeActivity
{
    public abstract void Run();
}

public sealed class Startup : CodeActivity
{
    public override void Run()
    {
        MessageQueue.Enable(maxPerQueue: 1000);
        new MessageQueue().Post("started");
        new ServiceHost().Start();
        AppDomain.CurrentDomain.UnhandledException += (_, _) => { };
    }
}
