using System;
using System.Web;

namespace Orchard.Web.Localization
{
    public class LocalizedText : IHtmlString
    {
        private readonly string _value;

        public LocalizedText(string value) => _value = value;

        /// <summary>The text, HTML-encoded once.</summary>
        public string ToHtmlString()
        {
            return HttpUtility.HtmlEncode(_value);
        }

        public override string ToString() => _value;
    }

    public class Badge : System.Web.IHtmlString, IDisposable
    {
        public string ToHtmlString() => "<span class=\"badge\"></span>";

        public void Dispose() { }
    }

    // Already writes itself: left alone.
    public class Raw : IHtmlString
    {
        public string ToHtmlString() => "<b>raw</b>";

        public void WriteTo(System.IO.TextWriter writer, object encoder) => writer.Write(ToHtmlString());
    }
}
