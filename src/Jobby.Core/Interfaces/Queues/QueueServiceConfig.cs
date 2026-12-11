using Jobby.Core.Models;

namespace Jobby.Core.Interfaces.Queues;

internal class QueueServiceConfig
{
    public IReadOnlyList<QueueConfig> Queues { get; init; } = Array.Empty<QueueConfig>();
    
    public int WaitingIntervalMaxMs { get; init; }
    public int WaitingIntervalStartMs { get; init; }
    public int WaitingIntervalFactor { get; init; }

    /// <summary>
    /// Disables in-flight parallelism tracking for all queues of the service.
    /// Use for queue services whose taken jobs are never executed through
    /// <see cref="IQueueService{T}"/> consumers calling <c>OnJobCompleted</c>
    /// (e.g. the permanent-locked groups freezing reader): with tracking on,
    /// such a queue would use up its budget and be taken out of rotation forever.
    /// </summary>
    public bool DisableInFlightTracking { get; init; }

    public class QueueConfig
    {
        public string QueueName { get; init; } = QueueSettings.DefaultQueueName;
        public int MaxBatchSize { get; init; }
        public bool DisableSerializableGroups { get; init; }
    }
}