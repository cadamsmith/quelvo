public partial class Default : System.Web.UI.Page
{
    protected void Page_Load()
    {
        Session["LastBerth"] = Request["berth"];
    }
}
