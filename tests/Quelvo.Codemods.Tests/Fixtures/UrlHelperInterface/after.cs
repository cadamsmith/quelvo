using System;
using Microsoft.AspNetCore.Mvc;

namespace Fenwick.Web
{
    public static class PermitUrls
    {
        public static string Permit(this IUrlHelper url, int id) => url.Action("Show", "Permits", new { id });

        public static string Absolute(this Microsoft.AspNetCore.Mvc.IUrlHelper url, string path) => url.Content(path);

        public static string Build(RequestContextHolder holder)
        {
            IUrlHelper url = new UrlHelper(holder.Context);
            return UrlHelper.GenerateContentUrl("~/", null) + url.Permit(1);
        }
    }
}
