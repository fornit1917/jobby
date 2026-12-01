using Npgsql;

namespace Jobby.Postgres;

/// <summary>
/// An <see cref="IJobbyPostgresqlDataSourceProvider"/> that always returns the data source
/// it was constructed with. Used when the user configures a fixed <see cref="NpgsqlDataSource"/>.
/// </summary>
internal class StaticJobbyPostgresqlDataSourceProvider : IJobbyPostgresqlDataSourceProvider
{
    private readonly NpgsqlDataSource _dataSource;

    public StaticJobbyPostgresqlDataSourceProvider(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public NpgsqlDataSource GetDataSource() => _dataSource;
}
