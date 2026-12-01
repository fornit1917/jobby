using Jobby.Postgres;
using Npgsql;

namespace Jobby.Tests.Postgres;

public class StaticJobbyPostgresqlDataSourceProviderTests
{
    [Fact]
    public void GetDataSource_ReturnsSameConstructedDataSourceOnEveryCall()
    {
        var dataSource = NpgsqlDataSource.Create("Host=localhost");
        var provider = new StaticJobbyPostgresqlDataSourceProvider(dataSource);

        var first = provider.GetDataSource();
        var second = provider.GetDataSource();

        Assert.Same(dataSource, first);
        Assert.Same(dataSource, second);
    }
}
