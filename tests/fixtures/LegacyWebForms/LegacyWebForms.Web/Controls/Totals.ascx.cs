using System;
using System.Web.UI;

namespace LegacyWebForms.Web.Controls
{
    // Synthetic fixture: code-behind for a user control.
    public partial class Totals : UserControl
    {
        protected void Page_Load(object sender, EventArgs e)
        {
            TotalLabel.Text = "0";
        }
    }
}
