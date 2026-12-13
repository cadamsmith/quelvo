namespace Ledger.Admin.Scaffold
{
    public partial class List : System.Web.UI.Page
    {
        protected void Page_Load() { ViewState["table"] = "Accounts"; }
    }
}
