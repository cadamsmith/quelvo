using System.IO;

namespace Tidewater.Widgets.Rendering
{
    public class BadgeRenderer
    {
        // Renders <span class="badge">label</span>.
        public string Render(string label)
        {
            using (var text = new StringWriter())
            using (var writer = new global::Tidewater.Widgets.SystemWebUI.HtmlTextWriter(text))
            {
                writer.AddAttribute(global::Tidewater.Widgets.SystemWebUI.HtmlTextWriterAttribute.Class, "badge");
                writer.RenderBeginTag(global::Tidewater.Widgets.SystemWebUI.HtmlTextWriterTag.Span);
                writer.WriteEncodedText(label);
                writer.RenderEndTag();
                return text.ToString();
            }
        }
    }
}
