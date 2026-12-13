using System;
using System.Web;
using Quay.Portal;

namespace Quay.Diagnostics
{
    public static class Errors
    {
        public static int StatusOf(Exception error) => error is HttpException http ? http.GetHttpCode() : 500;
    }
}
