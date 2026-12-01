using Npgsql;

namespace Jobby.Postgres;

/// <summary>
/// Supplies the <see cref="NpgsqlDataSource"/> used by Jobby.Postgres to open database connections.
/// Unlike a fixed <see cref="NpgsqlDataSource"/>, the implementation is consulted before every query,
/// so it may return a different data source over time.
/// </summary>
/// <remarks>
/// <para>
/// Implementations must be thread-safe and cheap to call: <see cref="GetDataSource"/> is invoked from
/// multiple threads before each database operation. It must not create a new data source (and therefore
/// a new connection pool) per call — return a cached instance and swap it atomically when needed.
/// </para>
/// <para>
/// Prefer configuring a fixed <see cref="NpgsqlDataSource"/> (see
/// <c>JobbyPostgresqlConfigurationExtensions.UsePostgresql(NpgsqlDataSource)</c>) unless you really need
/// to replace the data source while the service is running and fully understand the implications:
/// in-flight operations keep the connection they already opened, and the storage migrator runs against
/// whichever data source the provider returns at startup.
/// </para>
/// </remarks>
public interface IJobbyPostgresqlDataSourceProvider
{
    /// <summary>
    /// Returns the data source to use for the next database operation.
    /// </summary>
    NpgsqlDataSource GetDataSource();
}
