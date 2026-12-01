using Jobby.Core.Models;
using Jobby.Postgres.Helpers;
using Npgsql;

namespace Jobby.Postgres.Commands;

internal class BulkDeleteProcessingJobsCommand
{
    private readonly IJobbyPostgresqlDataSourceProvider _dataSourceProvider;
    private readonly string _deleteCommandText;
    private readonly string _deleteAndUnlockNextCommandText;

    public BulkDeleteProcessingJobsCommand(IJobbyPostgresqlDataSourceProvider dataSourceProvider, PostgresqlStorageSettings settings)
    {
        _dataSourceProvider = dataSourceProvider;

        _deleteCommandText = @$"
            DELETE FROM {DbName.Jobs(settings)}
            WHERE
                id = ANY($1)
                AND status={(int)JobStatus.Processing}
                AND server_id = $2
        ";

        _deleteAndUnlockNextCommandText = $@"
            WITH complete_and_get_next_job_id AS (
	            DELETE FROM {DbName.Jobs(settings)} 
	            WHERE 
		            id = ANY($1)
		            AND status = {(int)JobStatus.Processing}
		            AND server_id = $2
	            RETURNING next_job_id
            )
            UPDATE {DbName.Jobs(settings)}
            SET
	            status = {(int)JobStatus.Scheduled}
            WHERE
                id IN (SELECT next_job_id FROM complete_and_get_next_job_id)
                AND id = ANY($3)
                AND status = {(int)JobStatus.WaitingPrev}
        ";
    }

    public async Task ExecuteAsync(CompleteJobsBatch jobs)
    {
        await using var conn = await _dataSourceProvider.GetDataSource().OpenConnectionAsync();

        if (jobs.NextJobIds is { Count : > 0})
        {
            await using var deleteAndUnlockNextCmd = new NpgsqlCommand(_deleteAndUnlockNextCommandText, conn);
            deleteAndUnlockNextCmd.Parameters.Add(new() { Value = jobs.JobIds });
            deleteAndUnlockNextCmd.Parameters.Add(new() { Value = jobs.ServerId });
            deleteAndUnlockNextCmd.Parameters.Add(new() { Value = jobs.NextJobIds });

            await deleteAndUnlockNextCmd.ExecuteNonQueryAsync();
        }
        else
        {
            await using var deleteCmd = new NpgsqlCommand(_deleteCommandText, conn);
            deleteCmd.Parameters.Add(new() { Value = jobs.JobIds });
            deleteCmd.Parameters.Add(new() { Value = jobs.ServerId });

            await deleteCmd.ExecuteNonQueryAsync();
        }
    }
}
