using Jobby.Core.Interfaces;
using Jobby.Core.Interfaces.Queues;
using Jobby.Core.Models;

namespace Jobby.Core.Services.ServerModules.JobsExecution;

internal class TakeToProcessingJobsQueueReader : IQueueItemsReader<JobExecutionModel>
{
    private readonly IJobbyStorage _storage;

    public TakeToProcessingJobsQueueReader(IJobbyStorage storage)
    {
        _storage = storage;
    }

    public async Task ReadBatch(GetJobsRequest request, List<JobExecutionModel> result)
    {
        await _storage.TakeBatchToProcessingAsync(request, result);
        foreach (var job in result)
        {
            job.QueueName = request.QueueName;
        }
    }
}