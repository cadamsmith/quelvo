using System.Collections.Generic;
using Tidewater.Widgets.SystemWebUI;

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
