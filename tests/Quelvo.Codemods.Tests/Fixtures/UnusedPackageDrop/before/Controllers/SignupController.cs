using Microsoft.AspNetCore.Mvc;
//using Recaptcha;

namespace Lantern.Web.Controllers;

public class SignupController : Controller
{
    private const string CaptchaName = "Recaptcha";

    public IActionResult Index() => View();

    //public bool CheckCaptcha(string challenge, string response)
    //{
    //    var validator = new Recaptcha.RecaptchaValidator { Challenge = challenge, Response = response };
    //    return validator.Validate().IsValid;
    //}

#if RECAPTCHA
    public IActionResult Verify() => Content(Recaptcha.RecaptchaControl.Version);
#endif

    /* The captcha moved to the sign-in provider; Recaptcha.RecaptchaValidator is no longer called. */
}
