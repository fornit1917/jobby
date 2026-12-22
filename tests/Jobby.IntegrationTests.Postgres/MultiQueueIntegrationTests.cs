using Jobby.Core.Models;
using Jobby.Core.Interfaces;
using Jobby.Core.Services;
using Jobby.IntegrationTests.Postgres.Helpers;
using Jobby.Postgres.ConfigurationExtensions;
using Jobby.TestsUtils;
using Jobby.TestsUtils.Jobs;
using Microsoft.EntityFrameworkCore;
using System.Diagnostics;

namespace Jobby.IntegrationTests.Postgres;

[Collection(PostgresqlTestsCollection.Name)]
public class MultiQueueIntegrationTests
{
    [Fact]
    public async Task JobInQueueNotSpecifiedToServer_IsNotExecuted()
    {
        await using var dbContext = await DbHelper.CreateContextAndClearDbAsync();
        var executed = new ExecutedCommandsList();

        var jobbyBuilder = new JobbyBuilder();
        jobbyBuilder.UsePostgresql(DbHelper.DataSource);
        jobbyBuilder.UseExecutionScopeFactory(new TestJobbyExecutionScopeFactory(executed));
        jobbyBuilder.UseServerSettings(new JobbyServerSettings
        {
            PollingIntervalMs = 100,
            HeartbeatIntervalSeconds = 1,
            Queues =
            [
                new QueueSettings { QueueName = "q1" }
            ]
        });
        jobbyBuilder.AddOrReplaceJob<TestJobCommand, TestJobCommandHandler>();

        var client = jobbyBuilder.CreateJobbyClient();
        var server = jobbyBuilder.CreateJobbyServer();

        var command = new TestJobCommand();
        var jobId = await client.EnqueueCommandAsync(command, new JobOpts { QueueName = "q2" });

        await server.StartBackgroundServiceAsync();
        try
        {
            // documented guarantee: jobs from queues not listed in server settings are not executed
            await Task.Delay(3000, TestContext.Current.CancellationToken);

            Assert.Equal(0, executed.CountExecutions(command.UniqueId));
            var job = await dbContext.Jobs.AsNoTracking()
                .FirstAsync(x => x.Id == jobId, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(JobStatus.Scheduled, job.Status);
            Assert.Equal("q2", job.QueueName);
        }
        finally
        {
            server.SendStopSignal();
        }
    }

    [Fact]
    public async Task PerQueueMaxDegreeOfParallelism_LimitsConcurrencyWithinQueue()
    {
        await using var dbContext = await DbHelper.CreateContextAndClearDbAsync();
        var executed = new ExecutedCommandsList();
        SlowJobTracker.Reset();

        var jobbyBuilder = new JobbyBuilder();
        jobbyBuilder.UsePostgresql(DbHelper.DataSource);
        jobbyBuilder.UseExecutionScopeFactory(new TestJobbyExecutionScopeFactory(executed));
        jobbyBuilder.UseServerSettings(new JobbyServerSettings
        {
            PollingIntervalMs = 50,
            HeartbeatIntervalSeconds = 1,
            Queues =
            [
                new QueueSettings { QueueName = "heavy", MaxDegreeOfParallelism = 1 }
            ]
        });
        jobbyBuilder.AddOrReplaceJob<TestJobCommand, TestJobCommandHandler>();

        var client = jobbyBuilder.CreateJobbyClient();
        var server = jobbyBuilder.CreateJobbyServer();

        var commands = Enumerable.Range(0, 4)
            .Select(_ => new TestJobCommand { DelayMs = 500 })
            .ToList();

        await server.StartBackgroundServiceAsync();
        try
        {
            foreach (var command in commands)
            {
                await client.EnqueueCommandAsync(command, new JobOpts { QueueName = "heavy" });
            }

            var allExecuted = await WaitUntilAsync(
                () => Task.FromResult(commands.All(c => executed.CountExecutions(c.UniqueId) == 1)),
                TimeSpan.FromSeconds(15));

            Assert.True(allExecuted, "Not all jobs were executed");
            Assert.Equal(1, SlowJobTracker.MaxConcurrent);
        }
        finally
        {
            server.SendStopSignal();
        }
    }

    [Fact]
    public async Task PerQueueMaxDegreeOfParallelism_DoesNotBlockOtherQueues()
    {
        await using var dbContext = await DbHelper.CreateContextAndClearDbAsync();
        var executed = new ExecutedCommandsList();
        SlowJobTracker.Reset();

        var jobbyBuilder = new JobbyBuilder();
        jobbyBuilder.UsePostgresql(DbHelper.DataSource);
        jobbyBuilder.UseExecutionScopeFactory(new TestJobbyExecutionScopeFactory(executed));
        jobbyBuilder.UseServerSettings(new JobbyServerSettings
        {
            PollingIntervalMs = 50,
            HeartbeatIntervalSeconds = 1,
            Queues =
            [
                new QueueSettings { QueueName = QueueSettings.DefaultQueueName },
                new QueueSettings { QueueName = "heavy", MaxDegreeOfParallelism = 1 }
            ]
        });
        jobbyBuilder.AddOrReplaceJob<TestJobCommand, TestJobCommandHandler>();

        var client = jobbyBuilder.CreateJobbyClient();
        var server = jobbyBuilder.CreateJobbyServer();

        var heavyCommands = Enumerable.Range(0, 3)
            .Select(_ => new TestJobCommand { DelayMs = 500 })
            .ToList();
        var fastCommands = Enumerable.Range(0, 5)
            .Select(_ => new TestJobCommand { DelayMs = 0 })
            .ToList();

        await server.StartBackgroundServiceAsync();
        try
        {
            foreach (var command in heavyCommands)
            {
                await client.EnqueueCommandAsync(command, new JobOpts { QueueName = "heavy" });
            }
            foreach (var command in fastCommands)
            {
                await client.EnqueueCommandAsync(command);
            }

            var allExecuted = await WaitUntilAsync(
                () => Task.FromResult(
                    heavyCommands.Concat(fastCommands).All(c => executed.CountExecutions(c.UniqueId) == 1)),
                TimeSpan.FromSeconds(15));

            Assert.True(allExecuted, "Not all jobs were executed");
            Assert.Equal(1, SlowJobTracker.MaxConcurrent);
        }
        finally
        {
            server.SendStopSignal();
        }
    }

    [Fact]
    public async Task PerQueueMaxDegreeOfParallelism_QueueSaturated_NextJobsStartImmediatelyAfterCompletion()
    {
        // Regression test for the saturated backoff: when a queue uses up its
        // MaxDegreeOfParallelism, the polling loop must not sleep out the polling
        // interval - a job completion wakes it and the next jobs start back-to-back.
        // Timing margins: 6 jobs with queue budget 2 form 3 batches of 2 x ~100 ms.
        // With the fix, batches run back-to-back and everything finishes in ~0.6 s
        // even on a slow machine. Without it, the loop sleeps a full PollingIntervalMs
        // (1000 ms) before every batch after the first, giving ~2.1 s in total.
        // The 1.5 s cutoff leaves ~0.9 s of margin in both directions.
        await using var dbContext = await DbHelper.CreateContextAndClearDbAsync();
        var executed = new ExecutedCommandsList();

        var jobbyBuilder = new JobbyBuilder();
        jobbyBuilder.UsePostgresql(DbHelper.DataSource);
        jobbyBuilder.UseExecutionScopeFactory(new TestJobbyExecutionScopeFactory(executed));
        jobbyBuilder.UseServerSettings(new JobbyServerSettings
        {
            PollingIntervalMs = 1000,
            PollingIntervalStartMs = 1000,
            MaxDegreeOfParallelism = 10,
            HeartbeatIntervalSeconds = 1,
            Queues =
            [
                new QueueSettings { QueueName = "heavy", MaxDegreeOfParallelism = 2 }
            ]
        });
        jobbyBuilder.AddOrReplaceJob<TestJobCommand, TestJobCommandHandler>();

        var client = jobbyBuilder.CreateJobbyClient();
        var server = jobbyBuilder.CreateJobbyServer();

        var commands = Enumerable.Range(0, 6)
            .Select(_ => new TestJobCommand { DelayMs = 100 })
            .ToList();

        // enqueue before starting the server: this measures the execution throughput,
        // not the server start-up and its initial cold polling interval
        foreach (var command in commands)
        {
            await client.EnqueueCommandAsync(command, new JobOpts { QueueName = "heavy" });
        }

        await server.StartBackgroundServiceAsync();
        try
        {
            var stopwatch = Stopwatch.StartNew();
            var allExecuted = await WaitUntilAsync(
                () => Task.FromResult(commands.All(c => executed.CountExecutions(c.UniqueId) == 1)),
                TimeSpan.FromSeconds(3));

            Assert.True(allExecuted, "Not all jobs were executed");
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1.5),
                $"Jobs took {stopwatch.Elapsed.TotalMilliseconds:F0} ms: the saturated queue is waiting out the polling backoff");
        }
        finally
        {
            server.SendStopSignal();
        }
    }

    private static async Task<bool> WaitUntilAsync(Func<Task<bool>> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
            {
                return true;
            }
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        return await condition();
    }
}
