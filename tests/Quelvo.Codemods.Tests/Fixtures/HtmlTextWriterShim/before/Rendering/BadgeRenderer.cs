using System.IO;

namespace Tidewater.Widgets.Rendering
{
    public class BadgeRenderer
    {
        // Renders <span class="badge">label</span>.
        public string Render(string label)
        {
            using (var text = new StringWriter())
            using (var writer = new System.Web.UI.HtmlTextWriter(text))
            {
                writer.AddAttribute(System.Web.UI.HtmlTextWriterAttribute.Class, "badge");
                writer.RenderBeginTag(System.Web.UI.HtmlTextWriterTag.Span);
                writer.WriteEncodedText(label);
                writer.RenderEndTag();
                return text.ToString();
            }
        }
    }
}
