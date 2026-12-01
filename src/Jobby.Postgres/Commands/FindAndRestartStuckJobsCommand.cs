using Jobby.Core.Models;
using Jobby.Postgres.Helpers;
using Npgsql;

namespace Jobby.Postgres.Commands;

internal class FindAndRestartStuckJobsCommand
{
    private readonly string _commandText;

    public FindAndRestartStuckJobsCommand(PostgresqlStorageSettings settings)
    {
        // Stuck jobs with can_be_restarted = false and a populated serializable_group_id
        // are permanent group lockers: their server_id is cleared here, so the owning
        // server will never be able to complete or delete them, and the group can only
        // be unlocked manually. This is intentional: it keeps the locker "stuck" even
        // if the server comes back, so jobs frozen due to this locker are never orphaned.
        //
        // All rows are reported with their pre-update server_id: every CTE of the
        // statement sees the same snapshot, so the not_restarted SELECT returns the
        // lost server's id even for the rows whose server_id the cleared CTE sets
        // to NULL.
        _commandText = $@"
            WITH restarted AS (
                UPDATE {DbName.Jobs(settings)}
                SET
                    status = {(int)JobStatus.Scheduled},
                    started_count = started_count - 1
                WHERE
                    status = {(int)JobStatus.Processing}
                    AND can_be_restarted = TRUE
                    AND server_id = ANY($1)
                RETURNING
                    id, job_name, server_id, can_be_restarted, serializable_group_id
            ),
            not_restarted AS (
                SELECT id, job_name, server_id, can_be_restarted, serializable_group_id
                FROM {DbName.Jobs(settings)}
                WHERE
                    status = {(int)JobStatus.Processing}
                    AND can_be_restarted = FALSE
                    AND server_id = ANY($1)
            ),
            cleared AS (
                UPDATE {DbName.Jobs(settings)}
                SET server_id = NULL
                WHERE
                    id IN (SELECT id FROM not_restarted WHERE serializable_group_id IS NOT NULL)
            )

            SELECT * FROM restarted

            UNION

            SELECT * FROM not_restarted;
		";
    }

	public async Task ExecuteInTransactionAsync(NpgsqlConnection conn, NpgsqlTransaction? tr, IReadOnlyList<string> lostServerIds, List<StuckJobModel> stuckJobs)
	{
		stuckJobs.Clear();

        await using var cmd = new NpgsqlCommand(_commandText, conn, tr)
        {
            Parameters =
            {
                new() { Value = lostServerIds }
            }
        };

		await using var reader = await cmd.ExecuteReaderAsync();
        while (true)
        {
            var job = await reader.GetStuckJobAsync();
            if (job == null)
            {
                break;
            }

            stuckJobs.Add(job);
        }
    }
}
