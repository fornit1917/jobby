using Jobby.Postgres;
using Npgsql;

namespace Jobby.Postgres.ConfigurationExtensions;

public interface IPostgresqlStorageConfigurable
{
    IPostgresqlStorageConfigurable UseDataSource(NpgsqlDataSource dataSource);

    /// <summary>
    /// Configures Jobby.Postgres to obtain the data source from the given provider before every query,
    /// so the data source may be replaced while the service is running.
    /// </summary>
    /// <remarks>
    /// Use this only when you really need to swap the data source at runtime and understand the
    /// implications — see <see cref="IJobbyPostgresqlDataSourceProvider"/> for the requirements
    /// (thread safety, cheap calls, no per-call pool creation). Otherwise use <see cref="UseDataSource"/>.
    /// </remarks>
    IPostgresqlStorageConfigurable UseDataSourceProvider(IJobbyPostgresqlDataSourceProvider dataSourceProvider);
    
    IPostgresqlStorageConfigurable UseSchemaName(string schemaName);
    IPostgresqlStorageConfigurable UseTablesPrefix(string tablesPrefix);
}
