using Jobby.Core.Interfaces;
using Jobby.Core.Models;
using Jobby.Core.Services.ServerModules.JobsExecution;
using Jobby.TestsUtils.Mocks;
using Moq;

namespace Jobby.Tests.Core.Services.ServerModules.JobsExecution;

public class TakeToProcessingJobsQueueReaderTests
{
    [Fact]
    public async Task ReadBatch_SetsRequestQueueNameOnEveryTakenJob()
    {
        var storageMock = new Mock<IJobbyStorage>();
        var request = new GetJobsRequest
        {
            QueueName = "emails",
            BatchSize = 10,
            ServerId = "server",
        };
        // the storage does not know the queue it was asked about, so the model keeps the default value
        var taken = new List<JobExecutionModel>
        {
            new() { Id = Guid.NewGuid(), JobName = "a" },
            new() { Id = Guid.NewGuid(), JobName = "b" },
        };
        storageMock.SetupTakeToProcessing(request, taken);
        var reader = new TakeToProcessingJobsQueueReader(storageMock.Object);
        var result = new List<JobExecutionModel>();

        await reader.ReadBatch(request, result);

        Assert.Equal(2, result.Count);
        Assert.All(result, x => Assert.Equal("emails", x.QueueName));
    }
}
