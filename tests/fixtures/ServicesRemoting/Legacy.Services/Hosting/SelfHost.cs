using System;
using System.ServiceModel;

namespace Legacy.Services.Hosting;

// Synthetic fixture: WCF self-hosting, with and without the namespace written out.
public static class SelfHost
{
    public static ServiceHost Orders() => new ServiceHost(typeof(OrderService), new Uri("http://localhost:8731/orders"));

    public static object Feed() => new System.ServiceModel.Web.WebServiceHost(typeof(OrderService), new Uri("http://localhost:8731/feed"));
}
