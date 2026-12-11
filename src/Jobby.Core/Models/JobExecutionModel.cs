namespace Jobby.Core.Models;

public class JobExecutionModel
{
    public Guid Id { get; init; }
    public string JobName { get; init; } = string.Empty;
    public string? Schedule { get; init; }
    public string? SchedulerType { get; init; }
    public string? JobParam { get; init; }
    public DateTime ScheduledStartAt { get; init; }
    public int StartedCount { get; init; }
    public string ServerId { get; init; } = string.Empty;
    public Guid? NextJobId { get; init; }
    public string? Traceparent { get; init; }
    public JobbyTracingMode TracingMode { get; init; }

    public bool IsRecurrent => Schedule != null;
    
    /// <summary>
    /// Name of the queue the job was taken from.
    /// It is not stored in the database: the queue reader sets it from the request queue,
    /// because taking a batch always filters jobs by this exact queue name.
    /// Not a part of the public API: custom storage implementations do not need to fill it.
    /// </summary>
    internal string QueueName { get; set; } = string.Empty;
}
