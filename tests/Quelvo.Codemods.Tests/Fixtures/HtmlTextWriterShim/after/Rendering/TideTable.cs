using System.Web.UI;
using Tidewater.Widgets.SystemWebUI;

namespace Tidewater.Widgets.Rendering
{
    // Still a Web Forms control: the using stays for Control, and the shim's using joins it.
    public class TideTable : Control
    {
        protected override void Render(HtmlTextWriter writer)
        {
            writer.RenderBeginTag(HtmlTextWriterTag.Table);
            writer.RenderEndTag();
        }
    }
}
