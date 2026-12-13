using System;
using System.Runtime.Remoting;
using System.Runtime.Remoting.Channels;
using System.Runtime.Remoting.Channels.Tcp;

namespace Legacy.Services.Remoting;

// Synthetic fixture: a Remoting server. MarshalByRefObject itself still exists on modern .NET and is not counted.
public sealed class PriceCalculator : MarshalByRefObject
{
    public decimal Price(int sku) => sku * 1.5m;
}

public static class RemoteSetup
{
    public static void Start()
    {
        RemotingConfiguration.Configure("remoting.config", false);
        ChannelServices.RegisterChannel(new TcpChannel(8085), false);
        RemotingServices.Marshal(new PriceCalculator(), "prices");
    }
}
