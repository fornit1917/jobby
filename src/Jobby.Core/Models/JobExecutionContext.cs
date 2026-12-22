namespace Jobby.Core.Models;

public readonly record struct JobExecutionContext
{
    private readonly string? _queueName;
    
    public required string JobName { get; init; }
    public string QueueName
    {
        get => _queueName ?? QueueSettings.DefaultQueueName;
        // The default queue is stored as null so that the not-set and the explicitly-default values
        // are equal under the record struct equality, which compares the backing field
        init => _queueName = value == QueueSettings.DefaultQueueName ? null : value;
    }
    public required int StartedCount { get; init; }
    public required bool IsLastAttempt { get; init; }
    public required bool IsRecurrent { get; init; }
    public string? Traceparent { get; init; }
    public JobbyTracingMode TracingMode { get; init; }
    public required CancellationToken CancellationToken { get; init; }
}
