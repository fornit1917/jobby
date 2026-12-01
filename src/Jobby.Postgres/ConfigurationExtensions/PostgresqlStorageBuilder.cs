using Jobby.Core.Exceptions;
using Jobby.Core.Interfaces.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Jobby.Postgres.ConfigurationExtensions;

internal class PostgresqlStorageBuilder : IPostgresqlStorageConfigurable
{
    private IJobbyPostgresqlDataSourceProvider? _dataSourceProvider;
    private PostgresqlStorageSettings _settings = new PostgresqlStorageSettings();

    public IPostgresqlStorageConfigurable UseDataSource(NpgsqlDataSource dataSource)
    {
        _dataSourceProvider = new StaticJobbyPostgresqlDataSourceProvider(dataSource);
        return this;
    }

    public IPostgresqlStorageConfigurable UseDataSourceProvider(IJobbyPostgresqlDataSourceProvider dataSourceProvider)
    {
        _dataSourceProvider = dataSourceProvider;
        return this;
    }

    public IPostgresqlStorageConfigurable UseSchemaName(string schemaName)
    {
        _settings = new PostgresqlStorageSettings
        {
            SchemaName = schemaName,
            TablesPrefix = _settings.TablesPrefix
        };
        return this;
    }

    public IPostgresqlStorageConfigurable UseTablesPrefix(string tablesPrefix)
    {
        _settings = new PostgresqlStorageSettings
        {
            SchemaName = _settings.SchemaName,
            TablesPrefix = tablesPrefix
        };
        return this;
    }

    internal PostgresqlJobbyStorage BuildStorage()
    {
        return new PostgresqlJobbyStorage(GetConfiguredDataSourceProvider(), _settings);
    }

    internal PostgresqlPermanentLocksStorage BuildPermanentLocksStorage()
    {
        return new PostgresqlPermanentLocksStorage(GetConfiguredDataSourceProvider(), _settings);
    }

    internal PostgresqlJobbyStorageMigrator BuildMigrator(ICommonInfrastructure commonInfra)
    {
        return new PostgresqlJobbyStorageMigrator(GetConfiguredDataSourceProvider(), _settings,
            commonInfra.LoggerFactory.CreateLogger<PostgresqlJobbyStorageMigrator>());
    }

    private IJobbyPostgresqlDataSourceProvider GetConfiguredDataSourceProvider()
    {
        if (_dataSourceProvider == null)
        {
            throw new InvalidBuilderConfigException(
                "DataSource is not configured for PostgresStorage. UseDataSource or UseDataSourceProvider method should be called");
        }
        return _dataSourceProvider;
    }
}
