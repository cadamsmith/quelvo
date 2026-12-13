using System;
using System.Web.UI;

namespace LegacyWebForms.Web.Orders
{
    // Synthetic fixture: code-behind for a page that keeps the sort column in ViewState.
    public partial class List : Page
    {
        protected void Page_Load(object sender, EventArgs e)
        {
            if (!IsPostBack)
            {
                ViewState["SortColumn"] = "Placed";
            }
        }
    }
}
