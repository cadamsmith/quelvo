using System;
using System.Web.UI;

namespace LegacyPortal.Web.Reports
{
    // Synthetic fixture: code-behind for a Web Forms page.
    public partial class Summary : Page
    {
        protected void Page_Load(object sender, EventArgs e)
        {
            if (!IsPostBack)
            {
                TotalLabel.Text = "0";
            }
        }
    }
}
