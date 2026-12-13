using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.Rendering;
using Quay.Web.Models;

namespace Quay.Web.Helpers
{
    public static class Fields
    {
        public static IHtmlContent Size(IHtmlHelper<BerthModel> html) => html.EnumDropDownListFor(m => m.Size);
    }
}
