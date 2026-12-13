using Microsoft.AspNetCore.Mvc.Rendering;
using Quay.Web.Helpers;
using Xunit;

namespace Quay.Web.Tests.Unit
{
    public class BadgeHelperTests
    {
        private readonly IHtmlHelper html = global::Quay.Web.Tests.HtmlHelpers.HtmlHelperFactory.Create(new ViewContext());

        [Fact]
        public void Formats_a_berth_badge()
        {
            Assert.Equal("[B7]", html.Badge("B7").ToString());
        }
    }
}
