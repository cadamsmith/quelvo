using Microsoft.AspNetCore.Mvc.Rendering;
using Quay.Web.Helpers;
using Xunit;

namespace Quay.Web.Tests.Unit
{
    public class BadgeHelperTests
    {
        private readonly IHtmlHelper html = new HtmlHelper(new ViewContext(), new ViewPage());

        [Fact]
        public void Formats_a_berth_badge()
        {
            Assert.Equal("[B7]", html.Badge("B7").ToString());
        }
    }
}
