using Jobby.Core.Models;
using Jobby.Postgres.Helpers;
using Npgsql;

namespace Jobby.Postgres.Commands;

internal class BulkDeleteNotStartedJobsCommand
{
    private readonly IJobbyPostgresqlDataSourceProvider _dataSourceProvider;
    private readonly string _deleteCommandText;

    public BulkDeleteNotStartedJobsCommand(IJobbyPostgresqlDataSourceProvider dataSourceProvider, PostgresqlStorageSettings settings)
    {
        _dataSourceProvider = dataSourceProvider;

        _deleteCommandText = @$"
            DELETE FROM {DbName.Jobs(settings)}
            WHERE
                id = ANY($1)
                AND (status={(int)JobStatus.Scheduled} OR status={(int)JobStatus.WaitingPrev})
        ";
    }

    public async Task ExecuteAsync(IReadOnlyList<Guid> jobIds)
    {
        await using var conn = await _dataSourceProvider.GetDataSource().OpenConnectionAsync();
        await using var deleteCmd = new NpgsqlCommand(_deleteCommandText, conn);
        deleteCmd.Parameters.Add(new() { Value = jobIds });
        await deleteCmd.ExecuteNonQueryAsync();
    }

    public void Execute(IReadOnlyList<Guid> jobIds)
    {
        using var conn = _dataSourceProvider.GetDataSource().OpenConnection();
        using var deleteCmd = new NpgsqlCommand(_deleteCommandText, conn);
        deleteCmd.Parameters.Add(new() { Value = jobIds });
        deleteCmd.ExecuteNonQuery();
    }
}
