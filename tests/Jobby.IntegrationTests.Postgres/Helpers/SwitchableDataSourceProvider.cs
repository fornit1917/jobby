using Jobby.Postgres;
using Npgsql;

namespace Jobby.IntegrationTests.Postgres.Helpers;

/// <summary>
/// Test <see cref="IJobbyPostgresqlDataSourceProvider"/> whose current data source can be swapped
/// at runtime; counts how many times Jobby asked for a data source.
/// </summary>
internal sealed class SwitchableDataSourceProvider : IJobbyPostgresqlDataSourceProvider
{
    private volatile NpgsqlDataSource _current;

    public SwitchableDataSourceProvider(NpgsqlDataSource initial)
    {
        _current = initial;
    }

    public NpgsqlDataSource Current => _current;

    public int CallCount;

    public void Switch(NpgsqlDataSource dataSource)
    {
        _current = dataSource;
    }

    public NpgsqlDataSource GetDataSource()
    {
        Interlocked.Increment(ref CallCount);
        return _current;
    }
}
