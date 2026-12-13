using System;

namespace WindowsApis.Core;

// Synthetic fixture: none of this touches the registry, the event log, WMI or COM.

// A container registry in the style of StructureMap and Lamar: deriving from `Registry` is container setup.
public abstract class Registry
{
    protected void For<TService, TImplementation>() where TImplementation : TService { }
}

public sealed class CoreRegistry : Registry
{
    public CoreRegistry() => For<IClock, SystemClock>();
}

public interface IClock
{
    DateTime Now { get; }
}

public sealed class SystemClock : IClock
{
    public DateTime Now => DateTime.Now;
}

// A domain type whose name starts like a WMI class, and an ordinary Type lookup.
public sealed class ManagementReport
{
    public static ManagementReport Create() => new ManagementReport();

    public static Type? Find(string name) => Type.GetType(name);
}

// A domain audit trail with its own Write method.
public sealed class EventLogEntry
{
    public string Message { get; set; } = "";
}
