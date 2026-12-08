using Jobby.Core.Interfaces.Queues;

namespace Jobby.Core.Services.Queues;

internal class QueueServiceFactory : IQueueServiceFactory
{
    public static readonly IQueueServiceFactory Instance = new QueueServiceFactory();
    
    public IQueueService<T> Create<T>(IQueueItemsReader<T> queueItemsReader, QueueServiceConfig config, string serverId)
    {
        return new MultiQueueService<T>(queueItemsReader, TimerService.Instance, config, serverId);
    }
}