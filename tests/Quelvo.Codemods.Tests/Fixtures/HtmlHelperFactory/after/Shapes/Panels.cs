using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace Quay.Web.Tests.Shapes
{
    public static class Panels
    {
        public static IHtmlHelper For(ViewContext viewContext, ViewDataDictionary panelData)
        {
            return global::Quay.Web.Tests.HtmlHelpers.HtmlHelperFactory.Create(viewContext, (new PanelData(panelData)).ViewData);
        }
    }
}
