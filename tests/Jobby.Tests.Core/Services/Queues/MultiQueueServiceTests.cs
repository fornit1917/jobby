using Jobby.Core.Interfaces;
using Jobby.Core.Interfaces.Queues;
using Jobby.Core.Models;
using Jobby.Core.Services;
using Jobby.Core.Services.Queues;
using Jobby.Core.Services.ServerModules.JobsExecution;
using Jobby.TestsUtils.Mocks;
using Microsoft.Extensions.Logging;
using Moq;

namespace Jobby.Tests.Core.Services.Queues;

public class MultiQueueServiceTests
{
    private const string ServerId = "ServerId";
    
    private readonly Mock<IJobbyStorage> _storageMock = new();
    private readonly Mock<ITimerService> _timerMock = new();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TakeBatchToProcessing_FirstCall_TakesFromFirst(bool disableSerializableGroup)
    {
        var config = new QueueServiceConfig
        {
            WaitingIntervalStartMs = 1000,
            WaitingIntervalMaxMs = 1000,
            WaitingIntervalFactor = 1,
            Queues = [
                new()  { QueueName = "q1", MaxBatchSize = 10, DisableSerializableGroups = disableSerializableGroup },
                new()  { QueueName = "q2", MaxBatchSize = 10 },
            ]
        };
        var queueService = CreateQueueService(config);

        await queueService.ReadBatch(10, new List<JobExecutionModel>());

        var expectedRequest = new GetJobsRequest
        {
            QueueName = config.Queues[0].QueueName,
            BatchSize = 10,
            ServerId = ServerId,
            DisableSerializableGroups = disableSerializableGroup
        };
        _storageMock.VerifyTakeToProcessing(expectedRequest);
    }

    [Fact]
    public async Task TakeBatchToProcessing_SecondCall_FirstQueueNotExhausted_TakesFromFirst()
    {
        var maxBatchSize = 10;
        var config = GetConfig(maxBatchSize, maxBatchSize);
        var batchSize = 2;
        var expectedRequest = new GetJobsRequest
        {
            QueueName = config.Queues[0].QueueName,
            BatchSize = batchSize,
            ServerId = ServerId
        };
        var jobs = new List<JobExecutionModel>
        {
            new(), new()
        };
        _storageMock.SetupTakeToProcessing(expectedRequest, jobs);
        
        var queueService = CreateQueueService(config);

        await queueService.ReadBatch(batchSize, new List<JobExecutionModel>());
        await queueService.ReadBatch(batchSize, new List<JobExecutionModel>());
        
        _storageMock.VerifyTakeToProcessing(expectedRequest, Times.Exactly(2));
    }

    [Fact]
    public async Task TakeBatchToProcessing_SecondCall_FirstQueueCompleted_TakesFromSecond()
    {
        var maxBatchSize = 10;
        var config = GetConfig(maxBatchSize, maxBatchSize);
        var firstRequest = new GetJobsRequest
        {
            QueueName = config.Queues[0].QueueName,
            BatchSize = maxBatchSize,
            ServerId = ServerId
        };
        var jobs = new List<JobExecutionModel>
        {
            new(), new(), new(), new(), new()
        };
        _storageMock.SetupTakeToProcessing(firstRequest, jobs);

        var queueService = CreateQueueService(config);

        await queueService.ReadBatch(maxBatchSize, new List<JobExecutionModel>());
        await queueService.ReadBatch(maxBatchSize, new List<JobExecutionModel>());
        
        _storageMock.VerifyTakeToProcessing(firstRequest);
        var secondRequest = new GetJobsRequest
        {
            QueueName = config.Queues[1].QueueName,
            BatchSize = maxBatchSize,
            ServerId = ServerId
        };
        _storageMock.VerifyTakeToProcessing(secondRequest);
    }
    
    [Fact]
    public async Task TakeBatchToProcessing_SecondCall_FirstQueueReturnedLessThanRequested_TakesFromSecond()
    {
        var maxBatchSize = 10;
        var config = GetConfig(maxBatchSize, maxBatchSize);
        var firstRequest = new GetJobsRequest
        {
            QueueName = config.Queues[0].QueueName,
            BatchSize = maxBatchSize,
            ServerId = ServerId
        };
        var jobs = new List<JobExecutionModel>
        {
            new(), new()
        };
        _storageMock.SetupTakeToProcessing(firstRequest, jobs);

        var queueService = CreateQueueService(config);

        await queueService.ReadBatch(maxBatchSize, new List<JobExecutionModel>());
        await queueService.ReadBatch(maxBatchSize, new List<JobExecutionModel>());
        
        _storageMock.VerifyTakeToProcessing(firstRequest);
        var secondRequest = new GetJobsRequest
        {
            QueueName = config.Queues[1].QueueName,
            BatchSize = maxBatchSize,
            ServerId = ServerId
        };
        _storageMock.VerifyTakeToProcessing(secondRequest);
    }
    
    [Fact]
    public async Task TakeBatchToProcessing_SecondCall_FirstQueueEmpty_TakesFromSecond()
    {
        var maxBatchSize = 10;
        var config = GetConfig(maxBatchSize, maxBatchSize);
        var firstRequest = new GetJobsRequest
        {
            QueueName = config.Queues[0].QueueName,
            BatchSize = maxBatchSize,
            ServerId = ServerId
        };
        var jobs = new List<JobExecutionModel>();
        _storageMock.SetupTakeToProcessing(firstRequest, jobs);

        var queueService = CreateQueueService(config);

        await queueService.ReadBatch(maxBatchSize, new List<JobExecutionModel>());
        await queueService.ReadBatch(maxBatchSize, new List<JobExecutionModel>());
        
        _storageMock.VerifyTakeToProcessing(firstRequest);
        var secondRequest = new GetJobsRequest
        {
            QueueName = config.Queues[1].QueueName,
            BatchSize = maxBatchSize,
            ServerId = ServerId
        };
        _storageMock.VerifyTakeToProcessing(secondRequest);
    }

    [Fact]
    public async Task TakeBatchToProcessing_ThirdCall_FirstQueueCompletedByTwoRequests_TakesFromSecond()
    {
        int maxBatchSize = 5;
        var config = GetConfig(maxBatchSize, maxBatchSize);

        var queueService = CreateQueueService(config);

        var firstRequest = new GetJobsRequest
        {
            QueueName = config.Queues[0].QueueName,
            BatchSize = 2,
            ServerId = ServerId
        };
        var firstResult = new List<JobExecutionModel> { new(), new() };
        _storageMock.SetupTakeToProcessing(firstRequest, firstResult);
        await queueService.ReadBatch(2, new List<JobExecutionModel>());
        _storageMock.VerifyTakeToProcessing(firstRequest);

        var secondRequest = new GetJobsRequest
        {
            QueueName = config.Queues[0].QueueName,
            BatchSize = 3,
            ServerId = ServerId
        };
        var secondResult = new List<JobExecutionModel> { new(), new(), new() };
        _storageMock.SetupTakeToProcessing(secondRequest, secondResult);
        await queueService.ReadBatch(3, new List<JobExecutionModel>());
        _storageMock.VerifyTakeToProcessing(secondRequest);

        await queueService.ReadBatch(maxBatchSize, new List<JobExecutionModel>());
        var thirdRequest = new GetJobsRequest
        {
            QueueName = config.Queues[1].QueueName,
            BatchSize = maxBatchSize,
            ServerId = ServerId
        };
        _storageMock.VerifyTakeToProcessing(thirdRequest);
    }

    [Fact]
    public async Task TakeBatchToProcessing_ThirdCall_FirstEmptySecondNotEmpty_WaitingIntervalForFirstNotExpired_TakesFromSecond()
    {
        int maxBatchSize = 5;
        var config = GetConfig(maxBatchSize, maxBatchSize);

        var queueService = CreateQueueService(config);

        var firstRequest = new GetJobsRequest
        {
            QueueName = config.Queues[0].QueueName,
            BatchSize = maxBatchSize,
            ServerId = ServerId
        };
        var firstResult = new List<JobExecutionModel>();
        _storageMock.SetupTakeToProcessing(firstRequest, firstResult);
        _timerMock.Setup(x => x.GetCurrentTicks()).Returns(1);
        await queueService.ReadBatch(maxBatchSize, new List<JobExecutionModel>());
        _storageMock.VerifyTakeToProcessing(firstRequest);

        var secondRequest = new GetJobsRequest
        {
            QueueName = config.Queues[1].QueueName,
            BatchSize = 5,
            ServerId = ServerId
        };
        var secondResult = new List<JobExecutionModel> { new(), new(), new(), new(), new() };
        _storageMock.SetupTakeToProcessing(secondRequest, secondResult);
        _timerMock.Setup(x => x.GetCurrentTicks()).Returns(2);
        await queueService.ReadBatch(5, new List<JobExecutionModel>());
        _storageMock.VerifyTakeToProcessing(secondRequest);

        // full batch of 5 saturates q2 (5 in-flight jobs): free three slots,
        // so q2 still has work and its budget allows 3 more jobs
        queueService.OnJobCompleted("q2");
        queueService.OnJobCompleted("q2");
        queueService.OnJobCompleted("q2");

        // less than polling interval
        _timerMock.Setup(x => x.GetElapsedTime(1)).Returns(TimeSpan.FromMilliseconds(5));
        _timerMock.Setup(x => x.GetElapsedTime(2)).Returns(TimeSpan.FromMilliseconds(2));
        await queueService.ReadBatch(3, new List<JobExecutionModel>());
        var thirdRequest = new GetJobsRequest
        {
            QueueName = config.Queues[1].QueueName,
            BatchSize = 3,
            ServerId = ServerId
        };
        _storageMock.VerifyTakeToProcessing(thirdRequest);
    }
    
    [Fact]
    public async Task TakeBatchToProcessing_ThirdCall_FirstEmptySecondNotEmpty_WaitingIntervalForFirstExpired_TakesFromFirst()
    {
        var maxBatchSize = 5;
        var config = GetConfig(maxBatchSize, maxBatchSize);

        var queueService = CreateQueueService(config);

        var firstRequest = new GetJobsRequest
        {
            QueueName = config.Queues[0].QueueName,
            BatchSize = maxBatchSize,
            ServerId = ServerId
        };
        var firstResult = new List<JobExecutionModel>();
        _storageMock.SetupTakeToProcessing(firstRequest, firstResult);
        _timerMock.Setup(x => x.GetCurrentTicks()).Returns(1);
        await queueService.ReadBatch(maxBatchSize, new List<JobExecutionModel>());
        _storageMock.VerifyTakeToProcessing(firstRequest);
        
        var secondRequest = new GetJobsRequest
        {
            QueueName = config.Queues[1].QueueName,
            BatchSize = 5,
            ServerId = ServerId
        };
        var secondResult = new List<JobExecutionModel> { new(), new(), new(), new(), new() };
        _storageMock.SetupTakeToProcessing(secondRequest, secondResult);
        _timerMock.Setup(x => x.GetCurrentTicks()).Returns(2);
        await queueService.ReadBatch(5, new List<JobExecutionModel>());
        _storageMock.VerifyTakeToProcessing(secondRequest);
        
        // more than polling interval
        _timerMock.Setup(x => x.GetElapsedTime(1)).Returns(TimeSpan.FromMilliseconds(5000)); 
        _timerMock.Setup(x => x.GetElapsedTime(2)).Returns(TimeSpan.FromMilliseconds(2));
        await queueService.ReadBatch(3, new List<JobExecutionModel>());
        var thirdRequest = new GetJobsRequest
        {
            QueueName = config.Queues[0].QueueName,
            BatchSize = 3,
            ServerId = ServerId
        };
        _storageMock.VerifyTakeToProcessing(thirdRequest);
    }    
    
    [Fact]
    public async Task TakeBatchToProcessing_ThirdCall_FirstAndSecondCompleted_TakesFromFirst()
    {
        var config = GetConfig(firstMaxBatchSize: 2, secondMaxBatchSize: 3);

        var queueService = CreateQueueService(config);

        var firstRequest = new GetJobsRequest
        {
            QueueName = config.Queues[0].QueueName,
            BatchSize = 2,
            ServerId = ServerId
        };
        var firstResult = new List<JobExecutionModel> { new(), new() };
        _storageMock.SetupTakeToProcessing(firstRequest, firstResult);
        await queueService.ReadBatch(2, new List<JobExecutionModel>());
        _storageMock.VerifyTakeToProcessing(firstRequest);

        var secondRequest = new GetJobsRequest
        {
            QueueName = config.Queues[1].QueueName,
            BatchSize = 3,
            ServerId = ServerId
        };
        var secondResult = new List<JobExecutionModel> { new(), new(), new() };
        _storageMock.SetupTakeToProcessing(secondRequest, secondResult);
        await queueService.ReadBatch(3, new List<JobExecutionModel>());
        _storageMock.VerifyTakeToProcessing(secondRequest);

        // both queues took full batches and got saturated;
        // one q1 job completes -> q1 has a free slot and returns to the hot list
        queueService.OnJobCompleted("q1");

        await queueService.ReadBatch(1, new List<JobExecutionModel>());
        var thirdRequest = new GetJobsRequest
        {
            QueueName = config.Queues[0].QueueName,
            BatchSize = 1,
            ServerId = ServerId
        };
        _storageMock.VerifyTakeToProcessing(thirdRequest);
    }

    [Fact]
    public async Task TakeBatchToProcessing_ThirdCall_FirstAndSecondEmpty_TakesFromFirst()
    {
        var config = GetConfig();

        var queueService = CreateQueueService(config);

        var firstRequest = new GetJobsRequest
        {
            QueueName = config.Queues[0].QueueName,
            BatchSize = 2,
            ServerId = ServerId
        };
        var firstResult = new List<JobExecutionModel>();
        _storageMock.SetupTakeToProcessing(firstRequest, firstResult);
        await queueService.ReadBatch(2, new List<JobExecutionModel>());
        _storageMock.VerifyTakeToProcessing(firstRequest);

        var secondRequest = new GetJobsRequest
        {
            QueueName = config.Queues[1].QueueName,
            BatchSize = 3,
            ServerId = ServerId
        };
        var secondResult = new List<JobExecutionModel>();
        _storageMock.SetupTakeToProcessing(secondRequest, secondResult);
        await queueService.ReadBatch(3, new List<JobExecutionModel>());
        _storageMock.VerifyTakeToProcessing(secondRequest);

        await queueService.ReadBatch(1, new List<JobExecutionModel>());
        var thirdRequest = new GetJobsRequest
        {
            QueueName = config.Queues[0].QueueName,
            BatchSize = 1,
            ServerId = ServerId
        };
        _storageMock.VerifyTakeToProcessing(thirdRequest);
    }

    [Fact]
    public async Task
        TakeBatchToProcessing_RequestedMoreThanMaxForQueue_TakesWithQueueMaxBatchSizeInsteadOfRequested()
    {
        var config = GetConfig(firstMaxBatchSize: 1);
        var queueService = CreateQueueService(config);

        await queueService.ReadBatch(5, new List<JobExecutionModel>());

        var expectedRequest = new GetJobsRequest
        {
            QueueName = config.Queues[0].QueueName,
            BatchSize = 1,
            ServerId = ServerId
        };
        _storageMock.VerifyTakeToProcessing(expectedRequest);
    }

    [Fact]
    public async Task WaitForNextReadAsync_QueuesNotReadYet_ReturnsWithoutWaiting()
    {
        var config = GetConfig();
        var queueService = CreateQueueService(config);

        await queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);

        _timerMock.Verify(x => x.Delay(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task WaitForNextReadAsync_FirstQueueCompletedSecondNotRequestedYet_ReturnsWithoutWaiting()
    {
        int maxBatchSize = 5;
        var config = GetConfig(maxBatchSize, maxBatchSize);
        var request = new GetJobsRequest
        {
            QueueName = config.Queues[0].QueueName,
            BatchSize = maxBatchSize,
            ServerId = ServerId
        };
        var jobs = new List<JobExecutionModel>
        {
            new(), new(), new(), new(), new()
        };
        _storageMock.SetupTakeToProcessing(request, jobs);

        var queueService = CreateQueueService(config);

        await queueService.ReadBatch(maxBatchSize, new List<JobExecutionModel>());

        await queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);

        _timerMock.Verify(x => x.Delay(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task WaitForNextReadAsync_QueuesEmpty_PollingIntervalExpired_ReturnsWithoutWaiting()
    {
        int maxBatchSize = 5;
        var config = GetConfig(maxBatchSize, maxBatchSize);
        var jobs = new List<JobExecutionModel>();
        var firstRequest = new GetJobsRequest
        {
            QueueName = config.Queues[0].QueueName,
            BatchSize = maxBatchSize,
            ServerId = ServerId
        };
        var secondRequest = new GetJobsRequest
        {
            QueueName = config.Queues[1].QueueName,
            BatchSize = maxBatchSize,
            ServerId = ServerId
        };
        _storageMock.SetupTakeToProcessing(firstRequest, jobs);
        _storageMock.SetupTakeToProcessing(secondRequest, jobs);

        var queueService = CreateQueueService(config);

        _timerMock.Setup(x => x.GetCurrentTicks()).Returns(1);
        await queueService.ReadBatch(maxBatchSize, new List<JobExecutionModel>());
        _timerMock.Setup(x => x.GetCurrentTicks()).Returns(2);
        await queueService.ReadBatch(maxBatchSize, new List<JobExecutionModel>());

        _timerMock.Setup(x => x.GetElapsedTime(1)).Returns(TimeSpan.FromMilliseconds(5000));
        _timerMock.Setup(x => x.GetElapsedTime(2)).Returns(TimeSpan.FromMilliseconds(5000));
        await queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);

        _timerMock.Verify(x => x.Delay(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task WaitForNextReadAsync_QueuesEmpty_PollingIntervalNotExpired_WaitsRemainingInterval()
    {
        int maxBatchSize = 5;
        var config = GetConfig(maxBatchSize, maxBatchSize);
        var jobs = new List<JobExecutionModel>();
        var firstRequest = new GetJobsRequest
        {
            QueueName = config.Queues[0].QueueName,
            BatchSize = maxBatchSize,
            ServerId = ServerId
        };
        var secondRequest = new GetJobsRequest
        {
            QueueName = config.Queues[1].QueueName,
            BatchSize = maxBatchSize,
            ServerId = ServerId
        };
        _storageMock.SetupTakeToProcessing(firstRequest, jobs);
        _storageMock.SetupTakeToProcessing(secondRequest, jobs);

        var queueService = CreateQueueService(config);

        _timerMock.Setup(x => x.GetCurrentTicks()).Returns(1);
        await queueService.ReadBatch(maxBatchSize, new List<JobExecutionModel>());
        _timerMock.Setup(x => x.GetCurrentTicks()).Returns(2);
        await queueService.ReadBatch(maxBatchSize, new List<JobExecutionModel>());

        _timerMock.Setup(x => x.GetElapsedTime(1)).Returns(TimeSpan.FromMilliseconds(100));
        await queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);

        _timerMock.Verify(x => x.Delay(config.WaitingIntervalMaxMs - 100, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task TakeBatchToProcessing_ColdQueueShortRead_MovesBackToHotList()
    {
        var config = GetConfig();
        var q1Request = new GetJobsRequest { QueueName = "q1", BatchSize = 5, ServerId = ServerId };
        var q2Request = new GetJobsRequest { QueueName = "q2", BatchSize = 5, ServerId = ServerId };
        var requestCount = 0;
        _storageMock
            .Setup(x => x.TakeBatchToProcessingAsync(It.IsAny<GetJobsRequest>(), It.IsAny<List<JobExecutionModel>>()))
            .Callback<GetJobsRequest, List<JobExecutionModel>>((req, output) =>
            {
                output.Clear();
                if (req.QueueName == "q1")
                {
                    // first read - empty (goes to cold list), second read - short read
                    if (requestCount == 0)
                    {
                        output.AddRange([]);
                    }
                    else
                    {
                        output.AddRange([new(), new()]);
                    }
                }
                else
                {
                    // full read
                    output.AddRange(Enumerable.Range(0, 5).Select(_ => new JobExecutionModel()));
                }
                requestCount++;
            })
            .Returns(Task.CompletedTask);

        var queueService = CreateQueueService(config);

        // q1 empty -> cold list
        _timerMock.Setup(x => x.GetCurrentTicks()).Returns(1);
        await queueService.ReadBatch(5, new List<JobExecutionModel>());

        // q2 full batch -> saturated (5 in-flight jobs)
        _timerMock.Setup(x => x.GetCurrentTicks()).Returns(2);
        await queueService.ReadBatch(5, new List<JobExecutionModel>());

        // all q2 jobs completed -> q2 back to the hot list
        for (var i = 0; i < 5; i++)
        {
            queueService.OnJobCompleted("q2");
        }

        // q1 chosen from cold list (waiting interval expired)
        _timerMock.Setup(x => x.GetElapsedTime(1)).Returns(TimeSpan.FromMilliseconds(5000));
        await queueService.ReadBatch(5, new List<JobExecutionModel>());

        // short read must return q1 back to the hot list, so q2 (hot head) is next
        await queueService.ReadBatch(5, new List<JobExecutionModel>());

        _storageMock.VerifyTakeToProcessing(q1Request, Times.Exactly(2));
        _storageMock.VerifyTakeToProcessing(q2Request, Times.Exactly(2));
    }

    [Fact]
    public async Task TakeBatchToProcessing_ThreeQueues_RotatesThroughAllQueues()
    {
        var config = new QueueServiceConfig
        {
            WaitingIntervalStartMs = 1000,
            WaitingIntervalFactor = 1,
            WaitingIntervalMaxMs = 1000,
            Queues =
            [
                new() { QueueName = "q1", MaxBatchSize = 1 },
                new() { QueueName = "q2", MaxBatchSize = 1 },
                new() { QueueName = "q3", MaxBatchSize = 1 }
            ]
        };
        _storageMock
            .Setup(x => x.TakeBatchToProcessingAsync(It.IsAny<GetJobsRequest>(), It.IsAny<List<JobExecutionModel>>()))
            .Callback<GetJobsRequest, List<JobExecutionModel>>((req, output) =>
            {
                output.Clear();
                // q2 is empty, the rest return full batch of 1
                if (req.QueueName != "q2")
                {
                    output.Add(new JobExecutionModel());
                }
            })
            .Returns(Task.CompletedTask);

        var queueService = CreateQueueService(config);

        await queueService.ReadBatch(1, new List<JobExecutionModel>());
        await queueService.ReadBatch(1, new List<JobExecutionModel>());
        await queueService.ReadBatch(1, new List<JobExecutionModel>());

        // q1's single in-flight job completes -> q1 becomes available again
        queueService.OnJobCompleted("q1");

        await queueService.ReadBatch(1, new List<JobExecutionModel>());

        var q1Request = new GetJobsRequest { QueueName = "q1", BatchSize = 1, ServerId = ServerId };
        var q2Request = new GetJobsRequest { QueueName = "q2", BatchSize = 1, ServerId = ServerId };
        var q3Request = new GetJobsRequest { QueueName = "q3", BatchSize = 1, ServerId = ServerId };
        _storageMock.VerifyTakeToProcessing(q1Request, Times.Exactly(2));
        _storageMock.VerifyTakeToProcessing(q2Request, Times.Exactly(1));
        _storageMock.VerifyTakeToProcessing(q3Request, Times.Exactly(1));
    }

    [Fact]
    public async Task WaitForNextReadAsync_EachCallConsumesNextPollingIntervalValue()
    {
        // Pins current behaviour: both WaitForNextReadAsync and ChooseCurrentQueueFromWaitingList
        // call _pollingInterval.GetCurrentValueAndSetToNext(), so every wait step
        // consumes one value of the geometric progression
        var config = new QueueServiceConfig
        {
            WaitingIntervalStartMs = 1000,
            WaitingIntervalFactor = 2,
            WaitingIntervalMaxMs = 8000,
            Queues =
            [
                new() { QueueName = "q1", MaxBatchSize = 5 },
                new() { QueueName = "q2", MaxBatchSize = 5 }
            ]
        };
        var firstRequest = new GetJobsRequest { QueueName = "q1", BatchSize = 5, ServerId = ServerId };
        var secondRequest = new GetJobsRequest { QueueName = "q2", BatchSize = 5, ServerId = ServerId };
        _storageMock.SetupTakeToProcessing(firstRequest, []);
        _storageMock.SetupTakeToProcessing(secondRequest, []);

        var queueService = CreateQueueService(config);

        _timerMock.Setup(x => x.GetCurrentTicks()).Returns(1);
        await queueService.ReadBatch(5, new List<JobExecutionModel>());
        _timerMock.Setup(x => x.GetCurrentTicks()).Returns(2);
        await queueService.ReadBatch(5, new List<JobExecutionModel>());

        _timerMock.Setup(x => x.GetElapsedTime(1)).Returns(TimeSpan.FromMilliseconds(100));

        // first call: current progression value 1000 -> delay = 1000 - 100
        await queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);
        // second call: progression already advanced to 2000 -> delay = 2000 - 100
        await queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);

        _timerMock.Verify(x => x.Delay(900, It.IsAny<CancellationToken>()), Times.Once);
        _timerMock.Verify(x => x.Delay(1900, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TakeBatchToProcessing_SingleQueue_TakesJobsBySpecifiedQueueConfig(bool disableSerializableGroups)
    {
        var config = new QueueServiceConfig
        {
            WaitingIntervalStartMs = 50,
            WaitingIntervalFactor = 2,
            WaitingIntervalMaxMs = 1000,
            Queues =
            [
                new()
                {
                    QueueName = "q1",
                    MaxBatchSize = 3,
                    DisableSerializableGroups = disableSerializableGroups
                }
            ]
        };
        var queueService = CreateQueueService(config);

        await queueService.ReadBatch(5, new List<JobExecutionModel>());

        var expectedRequest = new GetJobsRequest
        {
            QueueName = "q1",
            BatchSize = 3,
            ServerId = ServerId,
            DisableSerializableGroups = disableSerializableGroups
        };
        _storageMock.VerifyTakeToProcessing(expectedRequest);
    }

    [Fact]
    public async Task TakeBatchToProcessing_SingleQueue_FullBatchReads_AfterJobsCompleted_QueueReadableAgain()
    {
        var config = GetSingleQueueConfig();
        var request = new GetJobsRequest
        {
            QueueName = "q1",
            BatchSize = 5,
            ServerId = ServerId
        };
        var jobs = new List<JobExecutionModel> { new(), new(), new(), new(), new() };
        _storageMock.SetupTakeToProcessing(request, jobs);

        var queueService = CreateQueueService(config);

        await queueService.ReadBatch(5, new List<JobExecutionModel>());

        // full batch saturates the single queue: free all slots, so it can be read again
        for (var i = 0; i < 5; i++)
        {
            queueService.OnJobCompleted("q1");
        }

        await queueService.ReadBatch(5, new List<JobExecutionModel>());

        _storageMock.VerifyTakeToProcessing(request, Times.Exactly(2));
    }

    [Fact]
    public async Task WaitForNextReadAsync_SingleQueueNotEmpty_ReturnsWithoutWaiting()
    {
        var config = GetSingleQueueConfig();
        var request = new GetJobsRequest
        {
            QueueName = "q1",
            BatchSize = 5,
            ServerId = ServerId
        };
        _storageMock.SetupTakeToProcessing(request, [new()]);

        var queueService = CreateQueueService(config);

        await queueService.ReadBatch(5, new List<JobExecutionModel>());
        await queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);

        _timerMock.Verify(x => x.Delay(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task WaitForNextReadAsync_SingleQueueEmpty_WaitsWaitingIntervalStart()
    {
        var config = GetSingleQueueConfig();
        var request = new GetJobsRequest
        {
            QueueName = "q1",
            BatchSize = 5,
            ServerId = ServerId
        };
        _storageMock.SetupTakeToProcessing(request, []);
        _timerMock.Setup(x => x.GetCurrentTicks()).Returns(1);
        _timerMock.Setup(x => x.GetElapsedTime(It.IsAny<long>())).Returns(TimeSpan.Zero);

        var queueService = CreateQueueService(config);

        await queueService.ReadBatch(5, new List<JobExecutionModel>());
        await queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);

        _timerMock.Verify(x => x.Delay(config.WaitingIntervalStartMs, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task WaitForNextReadAsync_SingleQueueEmpty_GrowsByFactorUpToMax()
    {
        // Pins current behaviour: while the single queue stays empty, every
        // WaitForNextReadAsync call performs a wait step and advances
        // the geometric progression (factor 2) capped at WaitingIntervalMaxMs
        var config = GetSingleQueueConfig();
        var request = new GetJobsRequest
        {
            QueueName = "q1",
            BatchSize = 5,
            ServerId = ServerId
        };
        _storageMock.SetupTakeToProcessing(request, []);
        _timerMock.Setup(x => x.GetCurrentTicks()).Returns(1);
        _timerMock.Setup(x => x.GetElapsedTime(It.IsAny<long>())).Returns(TimeSpan.Zero);
        var delays = new List<int>();
        _timerMock
            .Setup(x => x.Delay(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback<int, CancellationToken>((ms, _) => delays.Add(ms))
            .Returns(Task.CompletedTask);

        var queueService = CreateQueueService(config);

        await queueService.ReadBatch(5, new List<JobExecutionModel>());

        for (var i = 0; i < 7; i++)
        {
            await queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(new[] { 50, 100, 200, 400, 800, 1000, 1000 }, delays);
    }

    [Fact]
    public async Task TakeBatchToProcessing_SaturatedQueueNotSelected_TakesFromOtherQueue()
    {
        var config = GetConfig(firstMaxBatchSize: 2, secondMaxBatchSize: 2);
        var queueService = CreateQueueService(config);

        var firstRequest = new GetJobsRequest { QueueName = "q1", BatchSize = 2, ServerId = ServerId };
        _storageMock.SetupTakeToProcessing(firstRequest, [new(), new()]);
        await queueService.ReadBatch(2, new List<JobExecutionModel>());
        _storageMock.VerifyTakeToProcessing(firstRequest);

        // q1 reached its parallelism limit, so the next read goes to q2
        await queueService.ReadBatch(2, new List<JobExecutionModel>());
        var secondRequest = new GetJobsRequest { QueueName = "q2", BatchSize = 2, ServerId = ServerId };
        _storageMock.VerifyTakeToProcessing(secondRequest);
    }

    [Fact]
    public async Task TakeBatchToProcessing_BatchSizeClampedByRemainingBudget()
    {
        var config = GetConfig();
        var firstRequest = new GetJobsRequest { QueueName = "q1", BatchSize = 2, ServerId = ServerId };
        _storageMock.SetupTakeToProcessing(firstRequest, [new(), new()]);

        var queueService = CreateQueueService(config);
        await queueService.ReadBatch(2, new List<JobExecutionModel>());

        // q1 has 2 in-flight jobs out of MaxBatchSize 5, so only 3 more can be taken now
        await queueService.ReadBatch(5, new List<JobExecutionModel>());
        var secondRequest = new GetJobsRequest { QueueName = "q1", BatchSize = 3, ServerId = ServerId };
        _storageMock.VerifyTakeToProcessing(secondRequest);
    }

    [Fact]
    public async Task TakeBatchToProcessing_AllQueuesSaturated_DoesNotReadFromStorage()
    {
        var config = GetConfig(firstMaxBatchSize: 2, secondMaxBatchSize: 2);
        var firstRequest = new GetJobsRequest { QueueName = "q1", BatchSize = 2, ServerId = ServerId };
        var secondRequest = new GetJobsRequest { QueueName = "q2", BatchSize = 2, ServerId = ServerId };
        _storageMock.SetupTakeToProcessing(firstRequest, [new(), new()]);
        _storageMock.SetupTakeToProcessing(secondRequest, [new(), new()]);

        var queueService = CreateQueueService(config);
        await queueService.ReadBatch(2, new List<JobExecutionModel>());
        await queueService.ReadBatch(2, new List<JobExecutionModel>());

        var result = new List<JobExecutionModel>();
        await queueService.ReadBatch(2, result);

        Assert.Empty(result);
        _storageMock.VerifyTakeToProcessing(firstRequest, Times.Once());
        _storageMock.VerifyTakeToProcessing(secondRequest, Times.Once());
    }

    [Fact]
    public async Task WaitForNextReadAsync_AllQueuesSaturated_WaitsWaitingInterval()
    {
        var config = GetConfig(firstMaxBatchSize: 2, secondMaxBatchSize: 2);
        var firstRequest = new GetJobsRequest { QueueName = "q1", BatchSize = 2, ServerId = ServerId };
        var secondRequest = new GetJobsRequest { QueueName = "q2", BatchSize = 2, ServerId = ServerId };
        _storageMock.SetupTakeToProcessing(firstRequest, [new(), new()]);
        _storageMock.SetupTakeToProcessing(secondRequest, [new(), new()]);

        var queueService = CreateQueueService(config);
        await queueService.ReadBatch(2, new List<JobExecutionModel>());
        await queueService.ReadBatch(2, new List<JobExecutionModel>());

        await queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);

        _timerMock.Verify(x => x.Delay(config.WaitingIntervalStartMs, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task WaitForNextReadAsync_AllQueuesSaturated_AfterJobCompleted_ReturnsWithoutWaiting()
    {
        var config = GetConfig(firstMaxBatchSize: 2, secondMaxBatchSize: 2);
        var firstRequest = new GetJobsRequest { QueueName = "q1", BatchSize = 2, ServerId = ServerId };
        var secondRequest = new GetJobsRequest { QueueName = "q2", BatchSize = 2, ServerId = ServerId };
        _storageMock.SetupTakeToProcessing(firstRequest, [new(), new()]);
        _storageMock.SetupTakeToProcessing(secondRequest, [new(), new()]);

        var queueService = CreateQueueService(config);
        await queueService.ReadBatch(2, new List<JobExecutionModel>());
        await queueService.ReadBatch(2, new List<JobExecutionModel>());

        queueService.OnJobCompleted("q1");

        await queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);

        _timerMock.Verify(x => x.Delay(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task WaitForNextReadAsync_AllQueuesSaturated_JobCompletedDuringWait_EndsWaitImmediately()
    {
        var config = GetConfig(firstMaxBatchSize: 2, secondMaxBatchSize: 2);
        var firstRequest = new GetJobsRequest { QueueName = "q1", BatchSize = 2, ServerId = ServerId };
        var secondRequest = new GetJobsRequest { QueueName = "q2", BatchSize = 2, ServerId = ServerId };
        _storageMock.SetupTakeToProcessing(firstRequest, [new(), new()]);
        _storageMock.SetupTakeToProcessing(secondRequest, [new(), new()]);

        var queueService = CreateQueueService(config);
        await queueService.ReadBatch(2, new List<JobExecutionModel>());
        await queueService.ReadBatch(2, new List<JobExecutionModel>());

        // the interval never elapses: only a job completion can end the wait
        var intervalNeverElapses = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _timerMock
            .Setup(x => x.Delay(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(intervalNeverElapses.Task);

        var waitTask = queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);

        queueService.OnJobCompleted("q1");

        Assert.True(SpinWait.SpinUntil(() => waitTask.IsCompleted, TimeSpan.FromSeconds(5)),
            "The wait was not woken by the job completion");
        await waitTask;

        // after the wake the queue is in the hot list: the next call returns without waiting
        await queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);
        _timerMock.Verify(x => x.Delay(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task WaitForNextReadAsync_AfterTwoConsumedWakes_NextWaitStillWaitsForCompletion()
    {
        // Regression: after two wakes consumed their pulses, the pulse used by the next
        // wait must be open - if a wait could start on an already-completed pulse, it
        // would end instantly and the polling loop would spin reading the storage forever
        var config = GetConfig(firstMaxBatchSize: 2, secondMaxBatchSize: 2);
        var q1Request2 = new GetJobsRequest { QueueName = "q1", BatchSize = 2, ServerId = ServerId };
        var q2Request2 = new GetJobsRequest { QueueName = "q2", BatchSize = 2, ServerId = ServerId };
        _storageMock.SetupTakeToProcessing(q1Request2, [new(), new()]);
        _storageMock.SetupTakeToProcessing(q2Request2, [new(), new()]);

        var queueService = CreateQueueService(config);

        // saturate both queues with full batches
        await queueService.ReadBatch(2, new List<JobExecutionModel>());
        await queueService.ReadBatch(2, new List<JobExecutionModel>());

        // wake #1: the wait ends by the instantly-elapsing interval (allocating a pulse),
        // then the completion consumes it
        await queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);
        queueService.OnJobCompleted("q1");

        // re-saturate q1: one of its jobs is still in flight, so one more job suffices;
        // otherwise the next wait would return immediately because q1 is hot (readable)
        var q1Request1 = new GetJobsRequest { QueueName = "q1", BatchSize = 1, ServerId = ServerId };
        _storageMock.SetupTakeToProcessing(q1Request1, [new()]);
        await queueService.ReadBatch(2, new List<JobExecutionModel>());

        // wake #2: the same cycle for the other queue
        await queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);
        queueService.OnJobCompleted("q2");

        // re-saturate q2 the same way
        var q2Request1 = new GetJobsRequest { QueueName = "q2", BatchSize = 1, ServerId = ServerId };
        _storageMock.SetupTakeToProcessing(q2Request1, [new()]);
        await queueService.ReadBatch(2, new List<JobExecutionModel>());

        // the third wait must genuinely wait for the next completion
        var intervalNeverElapses = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _timerMock
            .Setup(x => x.Delay(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(intervalNeverElapses.Task);

        var waitTask = queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);

        // three waits happened in this test, each entered the wait path with the full interval
        _timerMock.Verify(x => x.Delay(config.WaitingIntervalStartMs, It.IsAny<CancellationToken>()), Times.Exactly(3));

        // pin: the wait must not end instantly on a stale pulse (the spin bug completes it
        // within microseconds); 200 ms is a generous margin against a slow machine
        Assert.False(SpinWait.SpinUntil(() => waitTask.IsCompleted, TimeSpan.FromMilliseconds(200)),
            "The wait ended instantly on a stale pulse: the polling loop would spin forever");

        queueService.OnJobCompleted("q1");

        Assert.True(SpinWait.SpinUntil(() => waitTask.IsCompleted, TimeSpan.FromSeconds(5)),
            "The wait was not woken by the job completion");
        await waitTask;
    }

    [Fact]
    public async Task WaitForNextReadAsync_PreviousWaitEndedByTimer_WakeGoesToNextWaitNotAbandonedOne()
    {
        // Regression: a wait step that ended by the interval (not by a completion) must not
        // let its abandoned signal waiter consume the next completion's wake-up - otherwise
        // the next wait sleeps the full interval despite the queue having become readable
        var config = GetConfig(firstMaxBatchSize: 2, secondMaxBatchSize: 2);
        var q1Request = new GetJobsRequest { QueueName = "q1", BatchSize = 2, ServerId = ServerId };
        var q2Request = new GetJobsRequest { QueueName = "q2", BatchSize = 2, ServerId = ServerId };
        _storageMock.SetupTakeToProcessing(q1Request, [new(), new()]);
        _storageMock.SetupTakeToProcessing(q2Request, [new(), new()]);

        var queueService = CreateQueueService(config);

        // step 1: wait while q1 is current - returns immediately, no waiter left
        await queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);

        // step 2: saturate both queues with full batches
        await queueService.ReadBatch(2, new List<JobExecutionModel>());
        await queueService.ReadBatch(2, new List<JobExecutionModel>());

        // step 3: wait ends by the interval (mocked Delay completes instantly), leaving
        // an abandoned signal waiter
        await queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);

        // step 4: queues still saturated; this wait must be woken by the completion itself
        var intervalNeverElapses = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _timerMock
            .Setup(x => x.Delay(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(intervalNeverElapses.Task);

        var waitTask = queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);
        queueService.OnJobCompleted("q1");

        Assert.True(SpinWait.SpinUntil(() => waitTask.IsCompleted, TimeSpan.FromSeconds(5)),
            "The completion wake-up was stolen by the abandoned waiter of the previous step");
        await waitTask;
    }

    [Fact]
    public async Task WaitForNextReadAsync_ColdQueueWaiting_JobCompletedDuringWait_EndsWaitImmediately()
    {
        // q1 saturates (out of rotation, in-flight jobs), q2 goes cold; the wait step
        // runs for the cold interval, but a q1 job completion returns q1 to the hot
        // list and must end the wait immediately
        var config = GetConfig(firstMaxBatchSize: 2, secondMaxBatchSize: 2);
        var firstRequest = new GetJobsRequest { QueueName = "q1", BatchSize = 2, ServerId = ServerId };
        var secondRequest = new GetJobsRequest { QueueName = "q2", BatchSize = 2, ServerId = ServerId };
        _storageMock.SetupTakeToProcessing(firstRequest, [new(), new()]);
        _storageMock.SetupTakeToProcessing(secondRequest, []);

        var queueService = CreateQueueService(config);

        _timerMock.Setup(x => x.GetCurrentTicks()).Returns(1);
        await queueService.ReadBatch(2, new List<JobExecutionModel>());
        await queueService.ReadBatch(2, new List<JobExecutionModel>());

        var intervalNeverElapses = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _timerMock
            .Setup(x => x.Delay(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(intervalNeverElapses.Task);

        var waitTask = queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);

        queueService.OnJobCompleted("q1");

        Assert.True(SpinWait.SpinUntil(() => waitTask.IsCompleted, TimeSpan.FromSeconds(5)),
            "The wait was not woken by the job completion");
        await waitTask;
    }

    [Fact]
    public async Task WaitForNextReadAsync_ColdQueueWaiting_NoSaturatedQueues_CompletionWithFreeSlots_DoesNotEndWait()
    {
        // A completion fires the pulse only to return a saturated queue to rotation.
        // q1 still has free slots (budget 5, 2 jobs in flight), so it waits in the cold
        // list: no queue is out of rotation here, no pulse is created, and the wait must
        // run out the full cold interval despite the completion (the old full-interval
        // behaviour, now via the plain-delay path without pulse allocation)
        var config = GetSingleQueueConfig();
        var q1Request = new GetJobsRequest { QueueName = "q1", BatchSize = 5, ServerId = ServerId };
        _storageMock.SetupTakeToProcessing(q1Request, [new(), new()]);

        var queueService = CreateQueueService(config);

        _timerMock.Setup(x => x.GetCurrentTicks()).Returns(1);
        // partial read -> hot list with 2 in-flight jobs; empty read -> cold list,
        // in-flight jobs still executing
        await queueService.ReadBatch(5, new List<JobExecutionModel>());
        _storageMock.SetupTakeToProcessing(q1Request, []);
        await queueService.ReadBatch(5, new List<JobExecutionModel>());

        var intervalNeverElapses = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _timerMock
            .Setup(x => x.Delay(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(intervalNeverElapses.Task);

        var waitTask = queueService.WaitForNextReadAsync(TestContext.Current.CancellationToken);

        // completes an in-flight job: FreeSlots > 0, the queue must not leave the cold list
        queueService.OnJobCompleted("q1");

        // pin: the wait must not end on this completion; 200 ms is a generous margin
        // against a slow machine
        Assert.False(SpinWait.SpinUntil(() => waitTask.IsCompleted, TimeSpan.FromMilliseconds(200)),
            "A completion with free slots ended the cold wait early: the polling loop would read the cold queue before its interval elapsed");

        intervalNeverElapses.SetResult();
        await waitTask;
        _timerMock.Verify(x => x.Delay(config.WaitingIntervalStartMs, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task TakeBatchToProcessing_QueueRestoredAfterCompletion_TakesWithClampedBatch()
    {
        var config = GetConfig(firstMaxBatchSize: 2, secondMaxBatchSize: 2);
        var firstRequest = new GetJobsRequest { QueueName = "q1", BatchSize = 2, ServerId = ServerId };
        var secondRequest = new GetJobsRequest { QueueName = "q2", BatchSize = 2, ServerId = ServerId };
        _storageMock.SetupTakeToProcessing(firstRequest, [new(), new()]);
        _storageMock.SetupTakeToProcessing(secondRequest, [new(), new()]);

        var queueService = CreateQueueService(config);

        // q1 takes a full batch and gets saturated; q2 is read next (round-robin)
        await queueService.ReadBatch(2, new List<JobExecutionModel>());
        await queueService.ReadBatch(2, new List<JobExecutionModel>());

        // one q1 job completes: q1 leaves the saturated list with a single free slot
        // and re-enters the hot list after q2
        queueService.OnJobCompleted("q1");
        await queueService.ReadBatch(2, new List<JobExecutionModel>());
        var q1ClampedRequest = new GetJobsRequest { QueueName = "q1", BatchSize = 1, ServerId = ServerId };
        _storageMock.VerifyTakeToProcessing(q1ClampedRequest);
    }

    [Fact]
    public void OnJobCompleted_UnknownQueueName_DoesNotThrow()
    {
        var queueService = CreateQueueService(GetConfig());

        queueService.OnJobCompleted("unknown-queue");
    }

    [Fact]
    public void OnJobCompleted_UnknownOrEmptyQueueName_LogsWarning()
    {
        // a warning must be logged: with in-flight tracking enabled an unknown queue name
        // leaks the in-flight slot and leaves the queue out of rotation forever
        var loggerMock = new Mock<ILogger>();
        var reader = new TakeToProcessingJobsQueueReader(_storageMock.Object);
        var queueService = new MultiQueueService<JobExecutionModel>(
            reader, _timerMock.Object, GetConfig(), ServerId, loggerMock.Object);

        queueService.OnJobCompleted("unknown-queue");
        queueService.OnJobCompleted("");

        loggerMock.Verify(
            x => x.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => state.ToString()!.Contains("got unknown or empty queue name")),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Exactly(2));
    }

    [Fact]
    public void Constructor_DuplicatedQueueNames_ThrowsArgumentExceptionWithClearMessage()
    {
        var config = new QueueServiceConfig
        {
            WaitingIntervalStartMs = 1000,
            WaitingIntervalFactor = 1,
            WaitingIntervalMaxMs = 1000,
            Queues =
            [
                new() { QueueName = "q1", MaxBatchSize = 5 },
                new() { QueueName = "q2", MaxBatchSize = 5 },
                new() { QueueName = "q1", MaxBatchSize = 5 },
            ]
        };

        var ex = Assert.Throws<ArgumentException>(() => CreateQueueService(config));

        Assert.Contains("'q1'", ex.Message);
        Assert.Contains("duplicated", ex.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_NonPositiveMaxBatchSize_ThrowsArgumentOutOfRangeException(int maxBatchSize)
    {
        var config = new QueueServiceConfig
        {
            WaitingIntervalStartMs = 1000,
            WaitingIntervalFactor = 1,
            WaitingIntervalMaxMs = 1000,
            Queues =
            [
                new() { QueueName = "q1", MaxBatchSize = maxBatchSize },
            ]
        };

        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => CreateQueueService(config));

        Assert.Contains("'q1'", ex.Message);
        Assert.Contains("MaxBatchSize", ex.Message);
        Assert.Equal(maxBatchSize, ex.ActualValue);
    }

    [Fact]
    public async Task TakeBatchToProcessing_InFlightTrackingDisabled_FullBatchReads_KeepReadingSameQueue()
    {
        // freezing reader scenario: nobody calls OnJobCompleted for taken jobs,
        // so a full batch must not take the queue out of rotation
        var config = new QueueServiceConfig
        {
            WaitingIntervalStartMs = 50,
            WaitingIntervalFactor = 2,
            WaitingIntervalMaxMs = 1000,
            DisableInFlightTracking = true,
            Queues =
            [
                new() { QueueName = "q1", MaxBatchSize = 5 }
            ]
        };
        var request = new GetJobsRequest
        {
            QueueName = "q1",
            BatchSize = 5,
            ServerId = ServerId
        };
        var jobs = new List<JobExecutionModel> { new(), new(), new(), new(), new() };
        _storageMock.SetupTakeToProcessing(request, jobs);

        var queueService = CreateQueueService(config);

        await queueService.ReadBatch(5, new List<JobExecutionModel>());
        await queueService.ReadBatch(5, new List<JobExecutionModel>());

        _storageMock.VerifyTakeToProcessing(request, Times.Exactly(2));
    }

    private QueueServiceConfig GetSingleQueueConfig()
    {
        return new QueueServiceConfig
        {
            WaitingIntervalStartMs = 50,
            WaitingIntervalFactor = 2,
            WaitingIntervalMaxMs = 1000,
            Queues =
            [
                new()
                {
                    QueueName = "q1",
                    MaxBatchSize = 5,
                    DisableSerializableGroups = false
                }
            ]
        };
    }

    private QueueServiceConfig GetConfig(int firstMaxBatchSize = 5, int secondMaxBatchSize = 5)
    {
        return new QueueServiceConfig
        {
            WaitingIntervalStartMs = 1000,
            WaitingIntervalFactor = 1,
            WaitingIntervalMaxMs = 1000,
            Queues =
            [
                new() { QueueName = "q1", MaxBatchSize = firstMaxBatchSize },
                new() { QueueName = "q2", MaxBatchSize = secondMaxBatchSize }
            ]
        };
    }

    private MultiQueueService<JobExecutionModel> CreateQueueService(QueueServiceConfig config)
    {
        var reader = new TakeToProcessingJobsQueueReader(_storageMock.Object);
        return new MultiQueueService<JobExecutionModel>(reader, _timerMock.Object, config, ServerId);
    }
}