using System.Collections.Generic;
using System.Web.UI;

namespace Tidewater.Widgets.Extensions
{
    public static class WriterExtensions
    {
        public static void AddAttributes(this HtmlTextWriter writer, IDictionary<string, string> attributes)
        {
            foreach (var pair in attributes)
            {
                writer.AddAttribute(pair.Key, pair.Value, true);
            }
        }
    }
}
