using System;

namespace Quay.Portal
{
    /// <summary>
    /// Was System.Web.HttpException (ADR 0099): an error that carries an HTTP status code. ASP.NET Core does not set the
    /// response status from it; the app maps it, for example in ExceptionHandlerOptions.StatusCodeSelector.
    /// </summary>
    public class HttpException : Exception
    {
        private readonly int httpCode;

        public HttpException()
        {
        }

        public HttpException(string message)
            : base(message)
        {
        }

        public HttpException(string message, Exception innerException)
            : base(message, innerException)
        {
        }

        public HttpException(int httpCode, string message)
            : base(message)
        {
            this.httpCode = httpCode;
        }

        public HttpException(int httpCode, string message, Exception innerException)
            : base(message, innerException)
        {
            this.httpCode = httpCode;
        }

        /// <summary>The status code, or 500 when none was given.</summary>
        public int GetHttpCode() => httpCode != 0 ? httpCode : 500;
    }
}
