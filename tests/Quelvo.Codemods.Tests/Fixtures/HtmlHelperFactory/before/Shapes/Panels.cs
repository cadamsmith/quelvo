using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace Quay.Web.Tests.Shapes
{
    public static class Panels
    {
        public static IHtmlHelper For(ViewContext viewContext, ViewDataDictionary panelData)
        {
            return new HtmlHelper(viewContext, new PanelData(panelData));
        }
    }
}
