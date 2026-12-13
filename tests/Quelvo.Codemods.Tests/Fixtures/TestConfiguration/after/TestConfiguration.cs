#nullable disable

using System;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Configuration;

namespace Quay.Web.Tests
{
    /// <summary>
    /// Was the test project's App.config, which the code under test read (ADR 0237): its settings, from appsettings.json
    /// in the test output, given to the configuration holders that code reads through before any test runs.
    /// </summary>
    internal static class TestConfiguration
    {
        [ModuleInitializer]
        internal static void Configure()
        {
            var configuration = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: true)
                .Build();
            global::Quay.Web.CurrentConfiguration.Configure(configuration);
        }
    }
}
