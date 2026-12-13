using System.ServiceModel;

namespace Legacy.Services;

// Synthetic fixture: a WCF service activated by IIS through Orders.svc.
[ServiceContract]
public interface IOrderService
{
    [OperationContract]
    string Status(int orderId);
}

public sealed class OrderService : IOrderService
{
    public string Status(int orderId) => orderId > 0 ? "Open" : "Unknown";
}
