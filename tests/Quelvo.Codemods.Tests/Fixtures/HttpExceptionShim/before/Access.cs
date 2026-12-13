using System.Web;

namespace Quay.Portal
{
    public static class Access
    {
        public static void Require(bool allowed, string what)
        {
            if (!allowed)
            {
                throw new HttpException(403, "Not allowed: " + what);
            }
        }
    }
}
