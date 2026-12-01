using Jobby.Postgres.Helpers;
using Npgsql;

namespace Jobby.Postgres.Commands;

internal class SendHeartbeatCommand
{
    private readonly IJobbyPostgresqlDataSourceProvider _dataSourceProvider;
    private readonly string _commandText;

    public SendHeartbeatCommand(IJobbyPostgresqlDataSourceProvider dataSourceProvider, PostgresqlStorageSettings settings)
    {
        _dataSourceProvider = dataSourceProvider;
        _commandText = $@"
            INSERT INTO {DbName.Servers(settings)}
                (id, heartbeat_ts)
                VALUES ($1, now())
            ON CONFLICT (id) DO
            UPDATE
                SET heartbeat_ts = now()
        ";
    }

    public async Task ExecuteAsync(string serverId)
    {
        await using var conn = await _dataSourceProvider.GetDataSource().OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(_commandText, conn)
        {
            Parameters =
            {
                new() { Value = serverId },
            }
        };
        await cmd.ExecuteNonQueryAsync();
    }
}
