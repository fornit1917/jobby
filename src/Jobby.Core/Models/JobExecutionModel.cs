namespace Jobby.Core.Models;

public class JobExecutionModel
{
    public Guid Id { get; init; }
    public string JobName { get; init; } = string.Empty;
    public string QueueName { get; set; } = QueueSettings.DefaultQueueName;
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
}
