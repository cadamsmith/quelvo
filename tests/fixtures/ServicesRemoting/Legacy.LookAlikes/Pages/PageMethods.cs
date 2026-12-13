using System.Web.Services;

namespace Legacy.LookAlikes.Pages;

// Synthetic fixture: a Web Forms page method ([WebMethod] on a static page method), not an ASMX service.
public static class PageMethods
{
    [WebMethod]
    public static int OpenCount() => 3;
}
