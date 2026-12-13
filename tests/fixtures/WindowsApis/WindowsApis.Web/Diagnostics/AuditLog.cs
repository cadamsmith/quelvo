using System.Diagnostics;

namespace WindowsApis.Web.Diagnostics;

// Synthetic fixture: an audit trail in the Windows event log. The instance call on `log` is not counted again.
public sealed class AuditLog
{
    private readonly EventLog log;

    public AuditLog()
    {
        if (!EventLog.SourceExists("ContosoShop"))
        {
            EventLog.CreateEventSource("ContosoShop", "Application");
        }

        log = new EventLog("Application") { Source = "ContosoShop" };
    }

    public void Write(string message) => log.WriteEntry(message, EventLogEntryType.Information);
}
