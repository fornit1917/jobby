using Jobby.Postgres.Helpers;
using Npgsql;

namespace Jobby.Postgres.Dashboard.Commands;

internal sealed class DeleteRecurrentJobsCommand
{
    private readonly IJobbyPostgresqlDataSourceProvider _dataSourceProvider;
    private readonly string _sql;

    public DeleteRecurrentJobsCommand(IJobbyPostgresqlDataSourceProvider dataSourceProvider, PostgresqlStorageSettings settings)
    {
        _dataSourceProvider = dataSourceProvider;

        // Never delete a recurrent row while it is the serializable-group locker.
        _sql = $@"DELETE FROM {DbName.Jobs(settings)} WHERE id = ANY($1) AND schedule IS NOT NULL AND is_group_locker = FALSE";
    }

    public async Task<int> ExecuteAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        await using var conn = await _dataSourceProvider.GetDataSource().OpenConnectionAsync(cancellationToken);
        await using var cmd = new NpgsqlCommand(_sql, conn);
        cmd.Parameters.Add(new NpgsqlParameter { Value = ids });
        return await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
