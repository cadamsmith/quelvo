using System;
using Microsoft.Extensions.Configuration;

namespace Orchard.Core
{
    /// <summary>
    /// Was ConfigurationManager in static code (ADR 0165): the app's configuration, set once at startup with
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
