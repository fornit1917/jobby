using Jobby.Postgres;
using Npgsql;

namespace Jobby.Samples.AspNet.Db;

/// <summary>
/// Demo <see cref="IJobbyPostgresqlDataSourceProvider"/> used when <c>Jobby:UseDataSourceProvider</c>
/// is enabled in appsettings.json. A real implementation would swap data sources at runtime
/// (returning the current one atomically); the sample keeps it simplest — always the same instance,
/// exactly like the library's internal static provider.
/// </summary>
public class SampleDataSourceProvider : IJobbyPostgresqlDataSourceProvider
{
    private readonly NpgsqlDataSource _dataSource;

    public SampleDataSourceProvider(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public NpgsqlDataSource GetDataSource() => _dataSource;
}
