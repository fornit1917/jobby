using System.Transactions;
using EvolveDb;
using EvolveDb.Configuration;
using Jobby.Core.Interfaces;
using Jobby.Postgres.Helpers;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Jobby.Postgres;

internal class PostgresqlJobbyStorageMigrator : IJobbyStorageMigrator
{
    private readonly IJobbyPostgresqlDataSourceProvider _dataSourceProvider;
    private readonly PostgresqlStorageSettings _settings;
    private readonly ILogger<PostgresqlJobbyStorageMigrator> _logger;

    public PostgresqlJobbyStorageMigrator(IJobbyPostgresqlDataSourceProvider dataSourceProvider,
        PostgresqlStorageSettings settings,
        ILogger<PostgresqlJobbyStorageMigrator> logger)
    {
        _dataSourceProvider = dataSourceProvider;
        _settings = settings;
        _logger = logger;
    }

    public void Migrate()
    {
        using var conn = _dataSourceProvider.GetDataSource().OpenConnection();
        var evolve = new Evolve(conn, msg => _logger.LogInformation(msg))
        {
            MetadataTableSchema = _settings.SchemaName,
            MetadataTableName = "jobby_evolve_migrations",
            Schemas = string.IsNullOrEmpty(_settings.SchemaName) ? [] : [_settings.SchemaName],
            TransactionMode = TransactionKind.CommitAll,
            IsEraseDisabled = true,
            OutOfOrder = true,
            EmbeddedResourceAssemblies = [typeof(PostgresqlJobbyStorageMigrator).Assembly],
            EmbeddedResourceFilters = ["Jobby.Postgres.Migrations"],
            Placeholders = new Dictionary<string, string>()
            {
                ["${tables_prefix}"] = _settings.TablesPrefix,
                
                ["${jobs_table_fullname}"] = DbName.Jobs(_settings),
                ["${servers_table_fullname}"] = DbName.Servers(_settings),
                ["${unlocking_groups_table_fullname}"] = DbName.UnlockingGroups(_settings),
                
                ["${take_to_processing_function_fullname}"] = DbName.TakeToProcessing(_settings)
            },
        };

        var trOpts = new TransactionOptions
        {
            IsolationLevel = IsolationLevel.ReadCommitted
        };
        using var transactionScope = new TransactionScope(
            TransactionScopeOption.Required, 
            trOpts, 
            TransactionScopeAsyncFlowOption.Enabled);

        evolve.Migrate();

        transactionScope.Complete();
    }   
}