using Jobby.Core.Interfaces.Queues;
using Microsoft.Extensions.Logging;

namespace Jobby.Core.Services.Queues;

internal class QueueServiceFactory : IQueueServiceFactory
{
    public static readonly IQueueServiceFactory Instance = new QueueServiceFactory();

    public IQueueService<T> Create<T>(IQueueItemsReader<T> queueItemsReader, QueueServiceConfig config, string serverId, ILogger? logger = null)
    {
        return new MultiQueueService<T>(queueItemsReader, TimerService.Instance, config, serverId, logger);
    }
}