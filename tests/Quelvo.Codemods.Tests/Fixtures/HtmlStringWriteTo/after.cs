using System;
using System.Web;
using System.IO;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;

namespace Orchard.Web.Localization
{
    public class LocalizedText : IHtmlContent
    {
        private readonly string _value;

        public LocalizedText(string value) => _value = value;

        /// <summary>The text, HTML-encoded once.</summary>
        public string ToHtmlString()
        {
            return HttpUtility.HtmlEncode(_value);
        }

        public void WriteTo(TextWriter writer, HtmlEncoder encoder)
        {
            writer.Write(ToHtmlString());
        }

        public override string ToString() => _value;
    }

    public class Badge : IHtmlContent, IDisposable
    {
        public string ToHtmlString() => "<span class=\"badge\"></span>";

        public void WriteTo(TextWriter writer, HtmlEncoder encoder)
        {
            writer.Write(ToHtmlString());
        }

        public void Dispose() { }
    }

    // Already writes itself: left alone.
    public class Raw : IHtmlString
    {
        public string ToHtmlString() => "<b>raw</b>";

        public void WriteTo(System.IO.TextWriter writer, object encoder) => writer.Write(ToHtmlString());
    }
}
