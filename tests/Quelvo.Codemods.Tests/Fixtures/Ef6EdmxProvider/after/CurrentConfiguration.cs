using System;
using Microsoft.Extensions.Configuration;

namespace Tides.Data
{
    /// <summary>
    /// Database-first EF6 contexts read their connection strings through it (ADR 0188): the app's configuration, set once at startup with
    /// Configure(app.Configuration).
    /// </summary>
    public static class CurrentConfiguration
    {
        private static IConfiguration configuration;

        public static void Configure(IConfiguration value)
        {
            configuration = value ?? throw new ArgumentNullException(nameof(value));
        }

        public static IConfiguration Value =>
            configuration ?? throw new InvalidOperationException("Call CurrentConfiguration.Configure(app.Configuration) once at startup, in Program.cs.");
    }
}
