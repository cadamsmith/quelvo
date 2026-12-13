#nullable disable

using System;
using System.Data.Common;
using System.Data.Entity;
using System.Data.Entity.Core.Common;
using System.Data.Entity.Infrastructure.DependencyResolution;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Quay.Data.Tests
{
    /// <summary>
    /// Was the database providers registered in app.config, which .NET 10 does not read (ADR 0237): the same
    /// providers, registered when this assembly loads.
    /// </summary>
    internal static class ProviderRegistrations
    {
        [ModuleInitializer]
        internal static void Register()
        {
            DbProviderFactories.RegisterFactory("System.Data.SQLite", "System.Data.SQLite.SQLiteFactory, System.Data.SQLite");

            // EF6 providers, added to the app's own DbConfiguration when EF6 loads it.
            DbConfiguration.Loaded += (sender, e) =>
            {
                AddProvider(e, "System.Data.SQLite", "System.Data.SQLite.EF6.SQLiteProviderServices, System.Data.SQLite.EF6");
                AddProvider(e, "System.Data.SqlClient", "System.Data.Entity.SqlServer.SqlProviderServices, EntityFramework.SqlServer");
            };
        }

        /// <summary>The provider's static Instance, which EF6 read from the config file's type name.</summary>
        private static void AddProvider(DbConfigurationLoadedEventArgs e, string invariantName, string typeName)
        {
            var type = Type.GetType(typeName, false);
            const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var instance = type?.GetProperty("Instance", Static)?.GetValue(null) ?? type?.GetField("Instance", Static)?.GetValue(null);
            if (instance is DbProviderServices services)
            {
                e.AddDependencyResolver(new SingletonDependencyResolver<DbProviderServices>(services, invariantName), false);
            }
        }
    }
}
