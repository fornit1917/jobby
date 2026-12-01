using Jobby.Core.Interfaces;
using Jobby.Core.Services;
using Jobby.IntegrationTests.Postgres.Helpers;
using Jobby.Postgres;
using Jobby.Postgres.ConfigurationExtensions;
using Jobby.TestsUtils.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Jobby.IntegrationTests.Postgres;

// Verifies that storages consult the IJobbyPostgresqlDataSourceProvider before every query:
// after the provider switches to another database, new queries must land there, not in the original one
[Collection(PostgresqlTestsCollection.Name)]
public class DataSourceProviderIntegrationTests
{
    private const string SwapDatabaseName = "jobby_ds_provider_tests_db";

    [Fact]
    public async Task Client_AfterProviderSwitchesDataSource_EnqueuesIntoNewDataSource()
    {
        var mainDataSource = NpgsqlDataSource.Create(
            "Host=localhost;Username=jobby;Password=jobby;Database=jobby_tests_db;GSS Encryption Mode=Disable");
        await using var mainDataSourceScope = mainDataSource;

        CreateSwapDatabase(mainDataSource);
        try
        {
            var swapDataSource = NpgsqlDataSource.Create(
                $"Host=localhost;Username=jobby;Password=jobby;Database={SwapDatabaseName};GSS Encryption Mode=Disable");
            await using var swapDataSourceScope = swapDataSource;
            new PostgresqlJobbyStorageMigrator(new StaticJobbyPostgresqlDataSourceProvider(swapDataSource),
                new PostgresqlStorageSettings(), NullLogger<PostgresqlJobbyStorageMigrator>.Instance).Migrate();

            var provider = new SwitchableDataSourceProvider(mainDataSource);
            var jobbyBuilder = new JobbyBuilder();
            jobbyBuilder.UsePostgresql(provider);
            IJobbyClient client = jobbyBuilder.CreateJobbyClient();

            // scheduled far in the future: no server is started, so the job only tests the enqueue path
            var firstJobId = await client.EnqueueCommandAsync(new TestJobCommand(), DateTime.UtcNow.AddDays(1));

            provider.Switch(swapDataSource);
            var secondJobId = await client.EnqueueCommandAsync(new TestJobCommand(), DateTime.UtcNow.AddDays(1));

            Assert.NotEqual(firstJobId, secondJobId);

            // first job went to the original database, second one to the switched database
            var (firstInMain, secondInMain) = await CountJobsByIdsAsync(mainDataSource, firstJobId, secondJobId);
            Assert.True(firstInMain, "First job was not found in the original database");
            Assert.False(secondInMain, "Second job was enqueued into the original database although the provider had switched");

            var (firstInSwap, secondInSwap) = await CountJobsByIdsAsync(swapDataSource, firstJobId, secondJobId);
            Assert.False(firstInSwap, "First job was found in the switched database");
            Assert.True(secondInSwap, "Second job was not found in the switched database");

            // the provider is consulted before each query: at least once per enqueue
            Assert.True(provider.CallCount >= 2,
                $"Provider was asked for a data source only {provider.CallCount} times, expected at least 2");
        }
        finally
        {
            DropSwapDatabase(mainDataSource);
        }
    }

    private static void CreateSwapDatabase(NpgsqlDataSource dataSource)
    {
        using var conn = dataSource.OpenConnection();
        using var cmd = new NpgsqlCommand($"CREATE DATABASE {SwapDatabaseName}", conn);
        cmd.ExecuteNonQuery();
    }

    private static void DropSwapDatabase(NpgsqlDataSource dataSource)
    {
        using var conn = dataSource.OpenConnection();
        using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS {SwapDatabaseName} WITH (FORCE)", conn);
        cmd.ExecuteNonQuery();
    }

    private static async Task<(bool FirstExists, bool SecondExists)> CountJobsByIdsAsync(
        NpgsqlDataSource dataSource, Guid firstJobId, Guid secondJobId)
    {
        var options = new DbContextOptionsBuilder().UseNpgsql(dataSource).Options;
        await using var dbContext = new JobbyTestingDbContext(options);
        var foundIds = await dbContext.Jobs.AsNoTracking()
            .Where(x => x.Id == firstJobId || x.Id == secondJobId)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken: TestContext.Current.CancellationToken);
        return (foundIds.Contains(firstJobId), foundIds.Contains(secondJobId));
    }
}
