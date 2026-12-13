using System;
using System.Web;

namespace Quay.Diagnostics
{
    public static class Errors
    {
        public static int StatusOf(Exception error) => error is HttpException http ? http.GetHttpCode() : 500;
    }
}
