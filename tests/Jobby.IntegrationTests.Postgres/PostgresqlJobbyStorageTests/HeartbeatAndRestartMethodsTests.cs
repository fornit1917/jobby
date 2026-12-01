using Jobby.Core.Models;
using Jobby.IntegrationTests.Postgres.Helpers;
using Microsoft.EntityFrameworkCore;

namespace Jobby.IntegrationTests.Postgres.PostgresqlJobbyStorageTests;

[Collection(PostgresqlTestsCollection.Name)]
public class HeartbeatAndRestartMethodsTests
{
    [Fact]
    public async Task SendHeartbeatAsync_FirstTime_Inserts()
    {
        var serverId = Guid.NewGuid().ToString();
        var storage = DbHelper.CreateJobbyStorage();

        await storage.SendHeartbeatAsync(serverId);

        var dbNow = await GetDbNowAsync();
        await using var dbContext = DbHelper.CreateContext();
        var actualServer = await dbContext.Servers.AsNoTracking()
            .Where(x => x.Id == serverId)
            .FirstOrDefaultAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(actualServer);
        // heartbeat_ts must be written with the database clock, not the application clock
        Assert.Equal(dbNow, actualServer.HeartbeatTs, TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task SendHeartbeatAsync_NotFirstTime_Updates()
    {
        var server = new ServerDbModel
        {
            Id = Guid.NewGuid().ToString(),
            HeartbeatTs = DateTime.UtcNow.AddDays(10)
        };
        await using var dbContext = DbHelper.CreateContext();
        await dbContext.AddAsync(server, TestContext.Current.CancellationToken);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        var storage = DbHelper.CreateJobbyStorage();
        await storage.SendHeartbeatAsync(server.Id);

        var dbNow = await GetDbNowAsync();
        var actualServer = await dbContext.Servers.AsNoTracking()
            .Where(x => x.Id == server.Id)
            .FirstOrDefaultAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(actualServer);
        // heartbeat_ts must be written with the database clock, not the application clock
        Assert.Equal(dbNow, actualServer.HeartbeatTs, TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task DeleteLostServersAndRestartTheirJobsAsync_ByInterval_DeletesServersAndRestartRestartableJobs()
    {
        await using var dbContext = await DbHelper.CreateContextAndClearDbAsync();

        var aliveServer = new ServerDbModel
        {
            Id = Guid.NewGuid().ToString(),
            HeartbeatTs = DateTime.UtcNow.AddDays(1)
        };
        var lostServer = new ServerDbModel
        {
            Id = Guid.NewGuid().ToString(),
            HeartbeatTs = DateTime.UtcNow
        };
        var restartableJob = new JobDbModel
        {
            Id = Guid.NewGuid(),
            ServerId = lostServer.Id,
            JobName = Guid.NewGuid().ToString(),
            JobParam = "param",
            Status = JobStatus.Processing,
            ScheduledStartAt = DateTime.UtcNow,
            CanBeRestarted = true,
        };
        var notRestartableJob = new JobDbModel
        {
            Id = Guid.NewGuid(),
            ServerId = lostServer.Id,
            JobName = Guid.NewGuid().ToString(),
            JobParam = "param",
            Status = JobStatus.Processing,
            ScheduledStartAt = DateTime.UtcNow,
            CanBeRestarted = false,
        };
        await dbContext.Servers.AddRangeAsync([lostServer, aliveServer]);
        await dbContext.Jobs.AddRangeAsync([restartableJob, notRestartableJob]);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Backdate the heartbeat relative to the database clock, so the test
        // does not depend on the app/DB clock sync
        await dbContext.Database.ExecuteSqlAsync(
            $"UPDATE jobby_servers SET heartbeat_ts = now() - interval '1 hour' WHERE id = {lostServer.Id}",
            TestContext.Current.CancellationToken);

        var storage = DbHelper.CreateJobbyStorage();
        var deletedServerIds = new List<string>();
        var stuckJobs = new List<StuckJobModel>();
        await storage.DeleteLostServersAndRestartTheirJobsAsync(TimeSpan.FromMinutes(1), deletedServerIds, stuckJobs);

        Assert.Single(deletedServerIds);
        Assert.Equal(lostServer.Id, deletedServerIds[0]);
        Assert.Equal(2, stuckJobs.Count);
        Assert.Contains(stuckJobs, x => x.Id == restartableJob.Id
                                        && x.CanBeRestarted == true
                                        && x.JobName == restartableJob.JobName
                                        && x.ServerId == lostServer.Id);
        Assert.Contains(stuckJobs, x => x.Id == notRestartableJob.Id
                                        && x.CanBeRestarted == false
                                        && x.JobName == notRestartableJob.JobName
                                        && x.ServerId == notRestartableJob.ServerId);

        var lostServerExists = await dbContext.Servers.AsNoTracking()
            .AnyAsync(x => x.Id == lostServer.Id,
                cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(lostServerExists);

        var aliveServerExists = await dbContext.Servers.AsNoTracking()
            .AnyAsync(x => x.Id == aliveServer.Id,
                cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(aliveServerExists);

        var restartableActualJob = await dbContext.Jobs.AsNoTracking()
            .FirstAsync(x => x.Id == restartableJob.Id,
                cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(JobStatus.Scheduled, restartableActualJob.Status);
        var notRestartableActualJob = await dbContext.Jobs.AsNoTracking()
            .FirstAsync(x => x.Id == notRestartableJob.Id,
                cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(JobStatus.Processing, notRestartableActualJob.Status);
    }

    [Fact]
    public async Task DeleteLostServersAndRestartTheirJobsAsync_LostServerHasProcessingGroupLocker_ClearsLockerServerId()
    {
        await using var dbContext = await DbHelper.CreateContextAndClearDbAsync();

        var groupId = Guid.NewGuid().ToString();
        var lostServer = new ServerDbModel
        {
            Id = Guid.NewGuid().ToString(),
            HeartbeatTs = DateTime.UtcNow
        };
        var groupLockerJob = new JobDbModel
        {
            Id = Guid.NewGuid(),
            ServerId = lostServer.Id,
            JobName = Guid.NewGuid().ToString(),
            JobParam = "param",
            Status = JobStatus.Processing,
            ScheduledStartAt = DateTime.UtcNow,
            CanBeRestarted = false,
            SerializableGroupId = groupId
        };
        var scheduledGroupJob = new JobDbModel
        {
            // Scheduled job of the same group on the lost server:
            // not Processing, so it must keep its server_id
            Id = Guid.NewGuid(),
            ServerId = lostServer.Id,
            JobName = Guid.NewGuid().ToString(),
            JobParam = "param",
            Status = JobStatus.Scheduled,
            ScheduledStartAt = DateTime.UtcNow,
            CanBeRestarted = false,
            SerializableGroupId = groupId
        };
        var noGroupJob = new JobDbModel
        {
            Id = Guid.NewGuid(),
            ServerId = lostServer.Id,
            JobName = Guid.NewGuid().ToString(),
            JobParam = "param",
            Status = JobStatus.Processing,
            ScheduledStartAt = DateTime.UtcNow,
            CanBeRestarted = false,
        };
        await dbContext.Servers.AddAsync(lostServer, TestContext.Current.CancellationToken);
        await dbContext.Jobs.AddRangeAsync([groupLockerJob, scheduledGroupJob, noGroupJob]);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Backdate the heartbeat relative to the database clock, so the test
        // does not depend on the app/DB clock sync
        await dbContext.Database.ExecuteSqlAsync(
            $"UPDATE jobby_servers SET heartbeat_ts = now() - interval '1 hour' WHERE id = {lostServer.Id}",
            TestContext.Current.CancellationToken);

        var storage = DbHelper.CreateJobbyStorage();
        var deletedServerIds = new List<string>();
        var stuckJobs = new List<StuckJobModel>();
        await storage.DeleteLostServersAndRestartTheirJobsAsync(TimeSpan.FromMinutes(1), deletedServerIds, stuckJobs);

        Assert.Single(deletedServerIds);
        Assert.Equal(lostServer.Id, deletedServerIds[0]);

        Assert.Equal(2, stuckJobs.Count);
        Assert.Contains(stuckJobs, x => x.Id == groupLockerJob.Id
                                        && x.CanBeRestarted == false
                                        && x.SerializableGroupId == groupId
                                        && x.ServerId == lostServer.Id);
        Assert.Contains(stuckJobs, x => x.Id == noGroupJob.Id
                                        && x.CanBeRestarted == false
                                        && x.SerializableGroupId == null);

        var actualGroupLocker = await dbContext.Jobs.AsNoTracking()
            .FirstAsync(x => x.Id == groupLockerJob.Id,
                cancellationToken: TestContext.Current.CancellationToken);
        // server_id must be cleared so the locker stays permanently stuck
        // (and manually unlockable) even if the lost server comes back
        Assert.Null(actualGroupLocker.ServerId);
        Assert.Equal(JobStatus.Processing, actualGroupLocker.Status);

        var actualScheduledGroupJob = await dbContext.Jobs.AsNoTracking()
            .FirstAsync(x => x.Id == scheduledGroupJob.Id,
                cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(lostServer.Id, actualScheduledGroupJob.ServerId);

        var actualNoGroupJob = await dbContext.Jobs.AsNoTracking()
            .FirstAsync(x => x.Id == noGroupJob.Id,
                cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(lostServer.Id, actualNoGroupJob.ServerId);
        Assert.Equal(JobStatus.Processing, actualNoGroupJob.Status);
    }

    // End-to-end scenario of the permanently locked group fix: the lost server's
    // can_be_restarted=false group job keeps blocking its group (server_id cleared),
    // the queued group jobs are frozen even if the server comes back, and the group
    // can still be fully unlocked manually via an unlocking request
    [Fact]
    public async Task DeleteLostServersAndRestartTheirJobsAsync_StuckGroupLocker_FrozenJobsRemainUnlockableWhenServerReturns()
    {
        await using var dbContext = await DbHelper.CreateContextAndClearDbAsync();

        var groupId = Guid.NewGuid().ToString();
        var lostServerId = Guid.NewGuid().ToString();
        var lostServer = new ServerDbModel
        {
            Id = lostServerId,
            HeartbeatTs = DateTime.UtcNow
        };
        var lockerJob = new JobDbModel
        {
            Id = Guid.NewGuid(),
            ServerId = lostServerId,
            JobName = Guid.NewGuid().ToString(),
            JobParam = "param",
            Status = JobStatus.Processing,
            ScheduledStartAt = DateTime.UtcNow.AddMinutes(-5),
            CanBeRestarted = false,
            SerializableGroupId = groupId
        };
        var queuedGroupJob = new JobDbModel
        {
            Id = Guid.NewGuid(),
            ServerId = lostServerId,
            JobName = Guid.NewGuid().ToString(),
            JobParam = "param",
            Status = JobStatus.Scheduled,
            ScheduledStartAt = DateTime.UtcNow.AddMinutes(-4),
            CanBeRestarted = true,
            SerializableGroupId = groupId
        };
        await dbContext.Servers.AddAsync(lostServer, TestContext.Current.CancellationToken);
        await dbContext.Jobs.AddRangeAsync([lockerJob, queuedGroupJob]);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Backdate the heartbeat relative to the database clock, so the test
        // does not depend on the app/DB clock sync
        await dbContext.Database.ExecuteSqlAsync(
            $"UPDATE jobby_servers SET heartbeat_ts = now() - interval '1 hour' WHERE id = {lostServerId}",
            TestContext.Current.CancellationToken);

        var storage = DbHelper.CreateJobbyStorage();
        var deletedServerIds = new List<string>();
        var stuckJobs = new List<StuckJobModel>();
        await storage.DeleteLostServersAndRestartTheirJobsAsync(TimeSpan.FromMinutes(1), deletedServerIds, stuckJobs);

        Assert.Single(deletedServerIds);
        var actualLocker = await dbContext.Jobs.AsNoTracking()
            .FirstAsync(x => x.Id == lockerJob.Id, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Null(actualLocker.ServerId);

        // the lost server comes back and re-registers with the same id
        await storage.SendHeartbeatAsync(lostServerId);

        // the queued group job still gets frozen: the locker is permanently stuck
        // because its server_id is NULL, the returned server can not complete it
        var permanentLocksStorage = DbHelper.CreatePermanentLockedGroupsStorage();
        var frozenJobs = new List<JobWithGroupModel>();
        await permanentLocksStorage.FreezePermanentLockedJobsFromTopOfQueue(QueueSettings.DefaultQueueName, 10, frozenJobs);
        Assert.Single(frozenJobs);
        Assert.Equal(queuedGroupJob.Id, frozenJobs[0].Id);
        Assert.Equal(groupId, frozenJobs[0].GroupId);

        // manual unlocking request: deletes the stuck locker and unfreezes the job
        // even though the returned server's row exists again
        dbContext.UnlockingGroups.Add(new UnlockingGroupDbModel
        {
            GroupId = groupId,
            CreatedAt = DateTime.UtcNow,
        });
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // unfreezing and locker deletion take separate batches: the first call
        // unfreezes the frozen jobs and keeps the request, the next one deletes
        // the stuck locker and the request (the same way the server module polls)
        GroupUnlockingStatusModel? unlockingStatus = null;
        for (var i = 0; i < 5 && unlockingStatus?.IsUnlocked != true; i++)
        {
            unlockingStatus = await permanentLocksStorage.UnfreezeBatchAndUnlockIfAllUnfrozen();
            Assert.NotNull(unlockingStatus);
            Assert.Equal(groupId, unlockingStatus.GroupId);
        }
        Assert.True(unlockingStatus!.IsUnlocked);

        var lockerLeft = await dbContext.Jobs.AsNoTracking()
            .AnyAsync(x => x.Id == lockerJob.Id, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(lockerLeft, "Stuck locker job was not deleted by the unlocking request");

        var actualQueuedJob = await dbContext.Jobs.AsNoTracking()
            .FirstAsync(x => x.Id == queuedGroupJob.Id, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(JobStatus.Scheduled, actualQueuedJob.Status);

        var requestLeft = await dbContext.UnlockingGroups.AsNoTracking()
            .AnyAsync(x => x.GroupId == groupId, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(requestLeft, "Unlocking request was not deleted");
    }

    // Pins the legacy overload: it compares against an absolute timestamp computed on the
    // application clock (separate SQL path with a timestamptz parameter). A future removal
    // of the obsolete overload deletes this test along with the implementation.
#pragma warning disable CS0618
    [Fact]
    public async Task DeleteLostServersAndRestartTheirJobsAsync_ByMinLastHeartbeat_DeletesServersAndRestartRestartableJobs()
    {
        await using var dbContext = await DbHelper.CreateContextAndClearDbAsync();

        var aliveServer = new ServerDbModel
        {
            Id = Guid.NewGuid().ToString(),
            HeartbeatTs = DateTime.UtcNow.AddDays(1)
        };
        var lostServer = new ServerDbModel
        {
            Id = Guid.NewGuid().ToString(),
            HeartbeatTs = DateTime.UtcNow.AddDays(-1)
        };
        await dbContext.Servers.AddRangeAsync([lostServer, aliveServer]);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        var storage = DbHelper.CreateJobbyStorage();
        var deletedServerIds = new List<string>();
        var stuckJobs = new List<StuckJobModel>();
        await storage.DeleteLostServersAndRestartTheirJobsAsync(DateTime.UtcNow.AddMinutes(-1), deletedServerIds, stuckJobs);

        Assert.Single(deletedServerIds);
        Assert.Equal(lostServer.Id, deletedServerIds[0]);
        Assert.Empty(stuckJobs);

        var lostServerExists = await dbContext.Servers.AsNoTracking()
            .AnyAsync(x => x.Id == lostServer.Id,
                cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(lostServerExists);
        var aliveServerExists = await dbContext.Servers.AsNoTracking()
            .AnyAsync(x => x.Id == aliveServer.Id,
                cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(aliveServerExists);
    }
#pragma warning restore CS0618

    private static async Task<DateTime> GetDbNowAsync()
    {
        await using var dbContext = DbHelper.CreateContext();
        return await dbContext.Database
            .SqlQueryRaw<DateTime>("SELECT now() AS \"Value\"")
            .SingleAsync(TestContext.Current.CancellationToken);
    }
}
