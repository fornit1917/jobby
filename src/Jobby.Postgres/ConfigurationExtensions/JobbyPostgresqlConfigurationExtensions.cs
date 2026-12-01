using Jobby.Core.Interfaces;
using Jobby.Core.Interfaces.Configuration;
using Npgsql;

namespace Jobby.Postgres.ConfigurationExtensions;

public static class JobbyPostgresqlConfigurationExtensions
{
    public static IJobbyComponentsConfigurable UsePostgresql(this IJobbyComponentsConfigurable opts, Action<IPostgresqlStorageConfigurable> configure)
    {
        var builder = new PostgresqlStorageBuilder();
        configure(builder);
        opts.UseStorage(builder.BuildStorage());
        opts.UsePermanentLocksStorage(_ => builder.BuildPermanentLocksStorage());
        opts.UseStorageMigrator(commonInfra => builder.BuildMigrator(commonInfra));
        return opts;
    }

    public static IJobbyComponentsConfigurable UsePostgresql(this IJobbyComponentsConfigurable opts, NpgsqlDataSource dataSource)
    {
        var builder = new PostgresqlStorageBuilder();
        builder.UseDataSource(dataSource);
        return Configure(opts, builder);
    }

    /// <summary>
    /// Configures Jobby to use PostgreSQL storage with the data source taken from the given provider
    /// before every query, so the data source may be replaced while the service is running.
    /// </summary>
    /// <remarks>
    /// Prefer the <c>UsePostgresql(NpgsqlDataSource)</c> overload unless you really need to swap the
    /// data source at runtime and understand the implications — see
    /// <see cref="IJobbyPostgresqlDataSourceProvider"/> for the provider requirements.
    /// </remarks>
    public static IJobbyComponentsConfigurable UsePostgresql(this IJobbyComponentsConfigurable opts, IJobbyPostgresqlDataSourceProvider dataSourceProvider)
    {
        var builder = new PostgresqlStorageBuilder();
        builder.UseDataSourceProvider(dataSourceProvider);
        return Configure(opts, builder);
    }

    private static IJobbyComponentsConfigurable Configure(IJobbyComponentsConfigurable opts, PostgresqlStorageBuilder builder)
    {
        opts.UseStorage(builder.BuildStorage());
        opts.UsePermanentLocksStorage(_ => builder.BuildPermanentLocksStorage());
        opts.UseStorageMigrator(commonInfra => builder.BuildMigrator(commonInfra));
        return opts;
    }
}
