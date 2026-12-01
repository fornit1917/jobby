using System.Diagnostics.CodeAnalysis;
using Jobby.Core.Interfaces.Dashboard;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Jobby.Postgres.Dashboard;

public static class JobbyPostgresDashboardServiceCollectionExtensions
{
    [SuppressMessage("ReSharper", "UnusedMethodReturnValue.Global")]
    public static IServiceCollection AddJobbyPostgresDashboardStorage(
        this IServiceCollection services,
        NpgsqlDataSource dataSource,
        Action<PostgresqlDashboardStorageOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        return services.AddJobbyPostgresDashboardStorage(new StaticJobbyPostgresqlDataSourceProvider(dataSource), configure);
    }

    /// <summary>
    /// Configures the dashboard storage to obtain the data source from the given provider before every query,
    /// so the data source may be replaced while the application is running.
    /// </summary>
    /// <remarks>
    /// Prefer the <c>NpgsqlDataSource</c> overloads unless you really need to swap the data source at
    /// runtime and understand the implications — see <see cref="IJobbyPostgresqlDataSourceProvider"/>
    /// for the provider requirements (thread safety, cheap calls, no per-call pool creation).
    /// </remarks>
    [SuppressMessage("ReSharper", "UnusedMethodReturnValue.Global")]
    public static IServiceCollection AddJobbyPostgresDashboardStorage(
        this IServiceCollection services,
        IJobbyPostgresqlDataSourceProvider dataSourceProvider,
        Action<PostgresqlDashboardStorageOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(dataSourceProvider);

        var options = new PostgresqlDashboardStorageOptions();
        configure?.Invoke(options);

        var settings = new PostgresqlStorageSettings
        {
            SchemaName = options.SchemaName,
            TablesPrefix = options.TablesPrefix,
        };

        // One instance for both storages: management actions drop the counts they have just changed.
        var countsCache = new QueueStatusCountsCache(dataSourceProvider, settings, options.CountsCacheDuration);
        var storages = new Storages(
            new PostgresqlJobbyDashboardReadStorage(dataSourceProvider, settings, countsCache),
            new PostgresqlJobbyDashboardCommandStorage(dataSourceProvider, settings, countsCache));

        return RegisterStorages(services, storages);
    }

    /// <summary>
    /// Takes the data source from the application's services, for example
    /// <c>sp => sp.GetRequiredService&lt;NpgsqlDataSource&gt;()</c> for a data source registered in the container.
    /// </summary>
    public static IServiceCollection AddJobbyPostgresDashboardStorage(
        this IServiceCollection services,
        Func<IServiceProvider, NpgsqlDataSource> dataSourceFactory,
        Action<PostgresqlDashboardStorageOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(dataSourceFactory);

        var options = new PostgresqlDashboardStorageOptions();
        configure?.Invoke(options);

        var settings = new PostgresqlStorageSettings
        {
            SchemaName = options.SchemaName,
            TablesPrefix = options.TablesPrefix,
        };

        // The factory runs once: a factory that creates the data source must not open a connection pool per storage.
        services.AddSingleton(sp =>
        {
            var dataSourceProvider = new StaticJobbyPostgresqlDataSourceProvider(dataSourceFactory(sp));
            var countsCache = new QueueStatusCountsCache(dataSourceProvider, settings, options.CountsCacheDuration);

            return new Storages(
                new PostgresqlJobbyDashboardReadStorage(dataSourceProvider, settings, countsCache),
                new PostgresqlJobbyDashboardCommandStorage(dataSourceProvider, settings, countsCache));
        });

        return RegisterStoragesInterfaces(services);
    }

    private static IServiceCollection RegisterStorages(IServiceCollection services, Storages storages)
    {
        services.AddSingleton(storages);
        return RegisterStoragesInterfaces(services);
    }

    private static IServiceCollection RegisterStoragesInterfaces(IServiceCollection services)
    {
        services.AddSingleton<IJobbyDashboardReadStorage>(sp => sp.GetRequiredService<Storages>().Read);
        services.AddSingleton<IJobbyDashboardCommandStorage>(sp => sp.GetRequiredService<Storages>().Command);
        return services;
    }

    private sealed record Storages(
        PostgresqlJobbyDashboardReadStorage Read,
        PostgresqlJobbyDashboardCommandStorage Command);
}
