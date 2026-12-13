using System;
using System.Collections.Generic;
using System.Web.Hosting;
using Microsoft.AspNetCore.Mvc;

namespace Lantern.Web.Controllers;

[ApiController]
[Route("api/[controller]")]
public class LampsController : ControllerBase
{
    private static readonly List<string> Lamps = ["Brass", "Paper", "Tin"];

    // Still reads a gone type: its using stays so the build points at it.
    public string Root() => HostingEnvironment.SiteName;

    [HttpGet]
    public IEnumerable<string> Get() => Lamps;
}
