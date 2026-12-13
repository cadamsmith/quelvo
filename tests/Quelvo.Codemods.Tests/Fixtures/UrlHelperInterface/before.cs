using System;
using Microsoft.AspNetCore.Mvc;

namespace Fenwick.Web
{
    public static class PermitUrls
    {
        public static string Permit(this UrlHelper url, int id) => url.Action("Show", "Permits", new { id });

        public static string Absolute(this System.Web.Mvc.UrlHelper url, string path) => url.Content(path);

        public static string Build(RequestContextHolder holder)
        {
            UrlHelper url = new UrlHelper(holder.Context);
            return UrlHelper.GenerateContentUrl("~/", null) + url.Permit(1);
        }
    }
}
