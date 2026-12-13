using System.Messaging;

namespace Legacy.Services.Queues;

// Synthetic fixture: orders sent through a private MSMQ queue.
public static class OrderQueue
{
    private const string Path = @".\private$\orders";

    public static void Send(int orderId)
    {
        if (!MessageQueue.Exists(Path))
        {
            MessageQueue.Create(Path);
        }

        using var queue = new MessageQueue(Path);
        queue.Send(orderId);
    }
}
