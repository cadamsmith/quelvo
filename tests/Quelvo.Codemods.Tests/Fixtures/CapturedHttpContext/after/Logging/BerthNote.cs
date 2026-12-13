using System.Web;

namespace Harbor.Berths.Logging
{
    public class BerthNote
    {
        public override string ToString() => HttpContext.Current.Request.Path;
    }
}
