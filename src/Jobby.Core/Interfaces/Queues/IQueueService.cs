using Jobby.Core.Models;

namespace Jobby.Core.Interfaces.Queues;

internal interface IQueueService<T>
{
    /// <summary>
    /// Returns immediately if some queue can be read right now. Otherwise performs
    /// a single wait step: waits either for the polling interval to elapse, or for
    /// a job completion that returns a saturated queue to rotation - whichever comes
    /// first. After it returns, the caller re-evaluates (calls again / ReadBatch).
    /// </summary>
    public Task WaitForNextReadAsync(CancellationToken cancellationToken);

    public Task ReadBatch(int batchSize, List<T> result);

    /// <summary>
    /// Notifies the service that a previously taken job has finished executing
    /// (successfully or not), freeing one slot of its queue parallelism budget.
    /// </summary>
    /// <param name="queueName">Name of the queue the job was taken from</param>
    public void OnJobCompleted(string queueName);
}