using Jobby.Core.Interfaces;
using Jobby.Core.Interfaces.Queues;
using Jobby.Core.Interfaces.ServerModules.JobsExecution;
using Jobby.Core.Models;
using Jobby.Core.Services.ServerModules.JobsExecution;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jobby.Tests.Core.Services.ServerModules.JobsExecution;

public class JobsExecutionServerModuleTests
{
    private readonly Mock<IJobbyStorage> _storageMock;
    private readonly Mock<IQueueService<JobExecutionModel>> _queueServiceMock;
    private readonly Mock<IQueueServiceFactory> _queueServiceFactoryMock;
    private readonly Mock<IJobExecutionService> _executionServiceMock;
    private readonly Mock<IJobPostProcessingService> _postProcessingServiceMock;
    private readonly Mock<ITimerService>  _timerServiceMock;
    private readonly Mock<ILogger<JobsExecutionServerModule>> _loggerMock;
    
    private const string ServerId = "ServerId";

    public JobsExecutionServerModuleTests()
    {
        _storageMock = new Mock<IJobbyStorage>();
        
        _queueServiceMock = new Mock<IQueueService<JobExecutionModel>>();
        _queueServiceMock
            .Setup(x => x.WaitForNextReadAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _queueServiceFactoryMock = new Mock<IQueueServiceFactory>();
        _queueServiceFactoryMock
            .Setup(x => x.Create(It.IsAny<IQueueItemsReader<JobExecutionModel>>(), It.IsAny<QueueServiceConfig>(), ServerId, It.IsAny<ILogger>()))
            .Returns(_queueServiceMock.Object);

        _timerServiceMock = new Mock<ITimerService>();
        
        _executionServiceMock = new Mock<IJobExecutionService>();
        _postProcessingServiceMock = new Mock<IJobPostProcessingService>();
        _loggerMock = new Mock<ILogger<JobsExecutionServerModule>>();
    }

    [Fact]
    public void Constructor_CreatesQueueServiceWithCorrectConfig()
    {
        var settings = new JobbyServerSettings
        {
            PollingIntervalMs = 1000,
            PollingIntervalStartMs = 100,
            PollingIntervalFactor = 2,
            MaxDegreeOfParallelism = 10,
            Queues =
            [
                new()
                {
                    QueueName = "q1",
                },
                new()
                {
                    QueueName = "q2",
                    MaxDegreeOfParallelism = 5,
                    DisableSerializableGroups = true
                }
            ]
        };

        QueueServiceConfig? usedQueueServiceConfig = null;
        ILogger? passedLogger = null;
        _queueServiceFactoryMock
            .Setup(x => x.Create(It.IsAny<IQueueItemsReader<JobExecutionModel>>(), It.IsAny<QueueServiceConfig>(), ServerId, It.IsAny<ILogger>()))
            .Callback<IQueueItemsReader<JobExecutionModel>, QueueServiceConfig, string, ILogger>((_, c, _, l) =>
            {
                usedQueueServiceConfig = c;
                passedLogger = l;
            })
            .Returns(_queueServiceMock.Object);
        CreateJobsExecutionServerModule(settings);

        Assert.NotNull(usedQueueServiceConfig);
        Assert.Same(_loggerMock.Object, passedLogger);
        Assert.Equal(settings.PollingIntervalMs, usedQueueServiceConfig.WaitingIntervalMaxMs);
        Assert.Equal(settings.PollingIntervalStartMs, usedQueueServiceConfig.WaitingIntervalStartMs);
        Assert.Equal(settings.PollingIntervalFactor, usedQueueServiceConfig.WaitingIntervalFactor);
        Assert.Equal(2, usedQueueServiceConfig.Queues.Count);
        Assert.Equal("q1",  usedQueueServiceConfig.Queues[0].QueueName);
        Assert.Equal(10, usedQueueServiceConfig.Queues[0].MaxBatchSize);
        Assert.False(usedQueueServiceConfig.Queues[0].DisableSerializableGroups);
        Assert.Equal("q2",  usedQueueServiceConfig.Queues[1].QueueName);
        Assert.Equal(5, usedQueueServiceConfig.Queues[1].MaxBatchSize);
        Assert.True(usedQueueServiceConfig.Queues[1].DisableSerializableGroups);
    }
    
    [Fact]
    public async Task HappyPath_ExecutesJob()
    {
        var settings = new JobbyServerSettings
        {
            MaxDegreeOfParallelism = 1,
            TakeToProcessingBatchSize = 1,
        };
        var jobsExecutionServerModule = CreateJobsExecutionServerModule(settings);
        var job = new JobExecutionModel();
        var firstCall = true;
        _queueServiceMock
            .Setup(x => x.ReadBatch(settings.TakeToProcessingBatchSize, It.IsAny<List<JobExecutionModel>>()))
            .Callback<int, List<JobExecutionModel>>((_, jobs) =>
            {
                jobs.Clear();
                if (firstCall)
                {
                    jobs.Add(job);
                    firstCall = false;
                }
            });
        
        var executed = false;
        _executionServiceMock
            .Setup(x => x.ExecuteJob(job, It.IsAny<CancellationToken>()))
            .Callback<JobExecutionModel, CancellationToken>((_, _) => executed = true);

        _postProcessingServiceMock.SetupGet(x => x.IsRetryQueueEmpty).Returns(true);
        
        jobsExecutionServerModule.Start();

        for (var i = 0; i < 100; i++)
        {
            if (executed)
                break;
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        jobsExecutionServerModule.SendStopSignal();
        
        Assert.True(executed);
    }
    
    [Fact]
    public async Task PostProcessingRetryQueueNotEmpty_RetriesPostProcessing()
    {
        var settings = new JobbyServerSettings
        {
            MaxDegreeOfParallelism = 1,
            TakeToProcessingBatchSize = 1,
            DbErrorPauseMs = 1,
        };
        var jobsExecutionServerModule = CreateJobsExecutionServerModule(settings);
        var postprocessingRetried = false;
        _postProcessingServiceMock.SetupGet(x => x.IsRetryQueueEmpty).Returns(() => false);
        _postProcessingServiceMock
            .Setup(x => x.DoRetriesFromQueue(It.IsAny<CancellationToken>()))
            .Callback(() => postprocessingRetried = true);

        jobsExecutionServerModule.Start();

        for (var i = 0; i < 100; i++)
        {
            if (postprocessingRetried)
                break;
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        jobsExecutionServerModule.SendStopSignal();
        
        Assert.True(postprocessingRetried);
    }
    
    [Fact]
    public async Task ErrorDuringGetJobs_Retries()
    {
        var settings = new JobbyServerSettings
        {
            MaxDegreeOfParallelism = 1,
            TakeToProcessingBatchSize = 1,
            DbErrorPauseMs = 1,
        };
        var jobsExecutionServerModule = CreateJobsExecutionServerModule(settings);
        var firstCall = true;
        var calledTwoTimes = false;
        _queueServiceMock
            .Setup(x => x.ReadBatch(settings.TakeToProcessingBatchSize, It.IsAny<List<JobExecutionModel>>()))
            .Callback<int, List<JobExecutionModel>>((_, jobs) =>
            {
                jobs.Clear();
                if (firstCall)
                {
                    firstCall = false;
                    throw new Exception("test error");
                }

                calledTwoTimes = true;
            });

        _postProcessingServiceMock.SetupGet(x => x.IsRetryQueueEmpty).Returns(true);

        jobsExecutionServerModule.Start();

        for (var i = 0; i < 100; i++)
        {
            if (calledTwoTimes)
                break;
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        jobsExecutionServerModule.SendStopSignal();
        
        Assert.True(calledTwoTimes);
    }

    [Fact]
    public void OnJobCompleted_CalledWithJobQueue_WhenJobExecuted()
    {
        var settings = new JobbyServerSettings
        {
            MaxDegreeOfParallelism = 1,
            TakeToProcessingBatchSize = 1,
        };
        var jobsExecutionServerModule = CreateJobsExecutionServerModule(settings);
        var job = new JobExecutionModel { QueueName = "heavy" };
        var firstCall = true;
        _queueServiceMock
            .Setup(x => x.ReadBatch(settings.TakeToProcessingBatchSize, It.IsAny<List<JobExecutionModel>>()))
            .Callback<int, List<JobExecutionModel>>((_, jobs) =>
            {
                jobs.Clear();
                if (firstCall)
                {
                    jobs.Add(job);
                    firstCall = false;
                }
            });

        _executionServiceMock
            .Setup(x => x.ExecuteJob(job, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _postProcessingServiceMock.SetupGet(x => x.IsRetryQueueEmpty).Returns(true);

        var onJobCompletedInvoked = false;
        _queueServiceMock
            .Setup(x => x.OnJobCompleted("heavy"))
            .Callback(() => onJobCompletedInvoked = true);

        jobsExecutionServerModule.Start();
        try
        {
            var invoked = SpinWait.SpinUntil(() => onJobCompletedInvoked, TimeSpan.FromSeconds(10));

            Assert.True(invoked, "OnJobCompleted was not called after job execution");
            _queueServiceMock.Verify(x => x.OnJobCompleted("heavy"), Times.Once);
        }
        finally
        {
            jobsExecutionServerModule.SendStopSignal();
        }
    }

    [Fact]
    public async Task OnJobCompleted_NotCalled_WhenNoJobsRead()
    {
        var settings = new JobbyServerSettings
        {
            MaxDegreeOfParallelism = 1,
            TakeToProcessingBatchSize = 1,
        };
        var jobsExecutionServerModule = CreateJobsExecutionServerModule(settings);
        var readBatchCalled = false;
        _queueServiceMock
            .Setup(x => x.ReadBatch(settings.TakeToProcessingBatchSize, It.IsAny<List<JobExecutionModel>>()))
            .Callback<int, List<JobExecutionModel>>((_, jobs) =>
            {
                jobs.Clear();
                readBatchCalled = true;
            });

        _postProcessingServiceMock.SetupGet(x => x.IsRetryQueueEmpty).Returns(true);

        jobsExecutionServerModule.Start();
        try
        {
            SpinWait.SpinUntil(() => readBatchCalled, TimeSpan.FromSeconds(10));
            // give the loop time to run a few more iterations with empty batches
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        finally
        {
            jobsExecutionServerModule.SendStopSignal();
        }

        Assert.True(readBatchCalled, "ReadBatch was not called");
        _queueServiceMock.Verify(x => x.OnJobCompleted(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void OnJobCompleted_NotCalled_WhenReadBatchThrows()
    {
        var settings = new JobbyServerSettings
        {
            MaxDegreeOfParallelism = 1,
            TakeToProcessingBatchSize = 1,
            DbErrorPauseMs = 1,
        };
        var jobsExecutionServerModule = CreateJobsExecutionServerModule(settings);
        var firstCall = true;
        var calledTwoTimes = false;
        _queueServiceMock
            .Setup(x => x.ReadBatch(settings.TakeToProcessingBatchSize, It.IsAny<List<JobExecutionModel>>()))
            .Callback<int, List<JobExecutionModel>>((_, jobs) =>
            {
                jobs.Clear();
                if (firstCall)
                {
                    firstCall = false;
                    throw new Exception("test error");
                }

                calledTwoTimes = true;
            });

        _postProcessingServiceMock.SetupGet(x => x.IsRetryQueueEmpty).Returns(true);

        jobsExecutionServerModule.Start();
        try
        {
            var called = SpinWait.SpinUntil(() => calledTwoTimes, TimeSpan.FromSeconds(10));
            Assert.True(called, "ReadBatch was not retried after error");
        }
        finally
        {
            jobsExecutionServerModule.SendStopSignal();
        }

        _queueServiceMock.Verify(x => x.OnJobCompleted(It.IsAny<string>()), Times.Never);
    }

    private JobsExecutionServerModule CreateJobsExecutionServerModule(JobbyServerSettings settings)
    {
        return new JobsExecutionServerModule(_storageMock.Object,
            _queueServiceFactoryMock.Object,
            _executionServiceMock.Object,
            _postProcessingServiceMock.Object,
            _timerServiceMock.Object,
            _loggerMock.Object,
            settings,
            ServerId
        );
    }
}