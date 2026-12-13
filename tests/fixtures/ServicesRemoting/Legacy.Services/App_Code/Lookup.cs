using System.Web.Services;

namespace Legacy.Services;

// Synthetic fixture: an ASMX service whose class lives in App_Code, not in code-behind.
[WebService(Namespace = "http://legacy.example/lookup/")]
public class Lookup : WebService
{
    [WebMethod]
    public string Region(string code) => code == "N" ? "North" : "Other";
}
