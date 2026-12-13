using System;
using System.Web.UI;

namespace LegacyWebForms.Web.Orders
{
    // Synthetic fixture: code-behind that reads and writes ViewState two ways.
    public partial class Edit : Page
    {
        protected void Page_Load(object sender, EventArgs e)
        {
            if (!IsPostBack)
            {
                this.ViewState["OrderId"] = 7;
            }
        }

        protected void Save_Click(object sender, EventArgs e)
        {
            var orderId = (int)ViewState["OrderId"];
            Notes.Text = orderId.ToString();
        }
    }
}
