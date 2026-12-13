using System.ComponentModel.DataAnnotations;
using System.Web.Mvc;

namespace Orchard.Web.Models;

public class BulletinModel
{
    [Required]
    public string Title { get; set; }

    [AllowHtml]
    public string Body { get; set; }

    [AllowHtml, Display(Name = "Footer")]
    public string Footer { get; set; }

    [Display(Name = "Signature"), System.Web.Mvc.AllowHtmlAttribute]
    public string Signature { get; set; }

    [AllowHtml] public string Notes { get; set; }

    // [AllowHtml] was removed from Summary in 2019.
    public string Summary { get; set; }
}
