using System;

namespace Legacy.Services.Plugins;

// Synthetic fixture: plugins loaded into their own AppDomain. CurrentDomain is fine on modern .NET and is not counted.
public static class PluginHost
{
    public static AppDomain Load()
    {
        var folder = AppDomain.CurrentDomain.BaseDirectory;
        return AppDomain.CreateDomain("plugins", null, new AppDomainSetup { ApplicationBase = folder });
    }
}
