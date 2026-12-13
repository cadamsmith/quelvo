using System;
using System.Web;

namespace Quay.Portal
{
    /// <summary>Closes the portal outside opening hours and stamps every response.</summary>
    public class GateModule : IHttpModule
    {
        public void Init(HttpApplication app)
        {
            app.PreSendRequestHeaders += OnHeaders;
            app.BeginRequest += OnBegin;
            app.Error += OnError;
        }

        public void Dispose()
        {
        }

        private void OnBegin(object sender, EventArgs e)
        {
            var http = ((HttpApplication)sender).Context;
            if (Hours.Closed)
            {
                http.Response.StatusCode = 503;
                http.ApplicationInstance.CompleteRequest();
            }
        }

        private void OnHeaders(object sender, EventArgs e)
        {
            var http = ((HttpApplication)sender).Context;
            http.Response.Headers["X-Quay"] = "1";
        }

        private static void OnError(object sender, EventArgs e)
        {
            var http = ((HttpApplication)sender).Context;
            Hours.Log(http.Server.GetLastError());
        }
    }
}
