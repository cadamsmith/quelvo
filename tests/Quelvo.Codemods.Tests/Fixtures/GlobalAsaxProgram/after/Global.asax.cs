using System;
using System.Configuration;
using System.Reflection;
using System.Threading;
using System.Web;
using System.Web.Http;
using System.Web.Mvc;
using Autofac;
using Orchard.Web.Modules;
using Orchard.Web.Services;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using System.Globalization;
using System.Linq;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace Orchard.Web
{
    public static class MvcApplication
    {
        // Was Session_Start: runs for MVC controller requests whose session is new (ADR 0080).
        public static async Task Session_Start(HttpContext context, RequestDelegate next)
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>() is { } action
                && typeof(Controller).IsAssignableFrom(action.ControllerTypeInfo))
            {
                await context.Session.LoadAsync();
                if (!context.Session.Keys.Any())
                {
                    context.Session.SetString("VisitStarted", Convert.ToString(DateTime.UtcNow, CultureInfo.CurrentCulture));
                    context.Session.SetString("Picker", Convert.ToString(context.User.Identity.Name, CultureInfo.CurrentCulture));
                }
            }

            await next(context);
        }

        // Every page, image and script counts as a visit to the orchard.
        // Was Application_BeginRequest: runs first, for every request, static files included (ADR 0080).
        public static Task Application_BeginRequest(HttpContext context, RequestDelegate next)
        {
            Interlocked.Increment(ref Visits);

            return next(context);
        }

        public static long Visits;
    }
}
