using Jobby.Core.Interfaces;
using Jobby.Core.Interfaces.Observability;
using Jobby.Core.Interfaces.Schedulers;
using Jobby.Core.Models;

namespace Jobby.Core.Services;

internal class JobbyClient : IJobbyClient
{
    private readonly IJobsFactory _jobFactory;
    private readonly IJobbyStorage _storage;
    private readonly IMetricsService? _metrics;

    public JobbyClient(IJobsFactory jobFactory, IJobbyStorage jobsStorage, IMetricsService? metrics = null)
    {
        _metrics = metrics;
        _jobFactory = jobFactory;
        _storage = jobsStorage;
    }

    public IJobsFactory Factory => _jobFactory;

    public void CancelJobsByIds(params Guid[] ids)
    {
        _storage.BulkDeleteNotStartedJobs(ids);
    }

    public Task CancelRecurrentByIdsAsync(params Guid[] ids)
    {
        return _storage.BulkDeleteRecurrentAsync(ids);
    }

    public void CancelRecurrentByIds(params Guid[] ids)
    {
        _storage.BulkDeleteRecurrent(ids);
    }

    public Task CancelJobsByIdsAsync(params Guid[] ids)
    {
        return _storage.BulkDeleteNotStartedJobsAsync(ids);
    }

    public void CancelRecurrent<TCommand>() where TCommand : IJobCommand
    {
        _storage.DeleteExclusiveByName(TCommand.GetJobName());
    }

    public Task CancelRecurrentAsync<TCommand>() where TCommand : IJobCommand
    {
        return _storage.DeleteExclusiveByNameAsync(TCommand.GetJobName());
    }

    public void EnqueueBatch(IReadOnlyList<JobCreationModel> jobs)
    {
        _storage.BulkInsertJobs(jobs);
        ReportCreated(jobs);
    }

    public Task EnqueueBatchAsync(IReadOnlyList<JobCreationModel> jobs)
    {
        return BulkInsertAndReportAsync(jobs);
    }

    public Guid EnqueueCommand<TCommand>(TCommand command, JobOpts opts = default)
        where TCommand : IJobCommand
    {
        var job = _jobFactory.Create(command, opts);
        var id = _storage.InsertJob(job);
        ReportCreated(job);
        return id;
    }

    public Guid EnqueueCommand<TCommand>(TCommand command, DateTime startTime) where TCommand : IJobCommand
    {
        var job = _jobFactory.Create(command, startTime);
        var id = _storage.InsertJob(job);
        ReportCreated(job);
        return id;
    }

    public Task<Guid> EnqueueCommandAsync<TCommand>(TCommand command, JobOpts opts = default)
        where TCommand : IJobCommand
    {
        var job = _jobFactory.Create(command, opts);
        return InsertAndReportAsync(job);
    }

    public Task<Guid> EnqueueCommandAsync<TCommand>(TCommand command, DateTime startTime) where TCommand : IJobCommand
    {
        var job = _jobFactory.Create(command, startTime);
        return InsertAndReportAsync(job);
    }
    
    public Task<Guid> ScheduleRecurrentAsync<TCommand>(TCommand command,
        string cron,
        RecurrentJobOpts opts = default) where TCommand : IJobCommand
    {
        var job = _jobFactory.CreateRecurrent(command, cron, opts);
        return InsertAndReportAsync(job);
    }

    public Task<Guid> ScheduleRecurrentAsync<TCommand, TSchedule>(TCommand command,
        TSchedule schedule,
        RecurrentJobOpts opts = default)
            where TCommand : IJobCommand
            where TSchedule : ISchedule
    {
        var job = _jobFactory.CreateRecurrent(command, schedule, opts);
        return InsertAndReportAsync(job);
    }

    public Guid ScheduleRecurrent<TCommand>(TCommand command,
        string cron,
        RecurrentJobOpts opts = default) where TCommand : IJobCommand
    {
        var job = _jobFactory.CreateRecurrent(command, cron, opts);
        var id = _storage.InsertJob(job);
        ReportCreated(job);
        return id;
    }
    
    public Guid ScheduleRecurrent<TCommand, TSchedule>(TCommand command, 
        TSchedule schedule,
        RecurrentJobOpts opts = default) 
            where TCommand : IJobCommand
            where TSchedule : ISchedule
    {
        var job = _jobFactory.CreateRecurrent(command, schedule, opts);
        var id = _storage.InsertJob(job);
        ReportCreated(job);
        return id;
    }

    private async Task<Guid> InsertAndReportAsync(JobCreationModel job)
    {
        var id = await _storage.InsertJobAsync(job);
        ReportCreated(job);
        return id;
    }

    private async Task BulkInsertAndReportAsync(IReadOnlyList<JobCreationModel> jobs)
    {
        await _storage.BulkInsertJobsAsync(jobs);
        ReportCreated(jobs);
    }

    private void ReportCreated(JobCreationModel job)
    {
        _metrics?.AddCreated(job.JobName, job.QueueName, job.Schedule != null);
    }

    private void ReportCreated(IReadOnlyList<JobCreationModel> jobs)
    {
        if (_metrics == null)
        {
            return;
        }

        foreach (var job in jobs)
        {
            ReportCreated(job);
        }
    }
}
