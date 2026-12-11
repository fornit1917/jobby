using Jobby.Core.Interfaces;
using Jobby.Core.Interfaces.Queues;
using Jobby.Core.Interfaces.ServerModules.JobsExecution;
using Jobby.Core.Models;
using Microsoft.Extensions.Logging;

namespace Jobby.Core.Services.ServerModules.JobsExecution;

internal class JobsExecutionServerModule : IJobsExecutionServerModule
{
    private readonly IQueueService<JobExecutionModel> _queueService;
    private readonly IJobExecutionService _executionService;
    private readonly IJobPostProcessingService _postProcessingService;
    private readonly ITimerService _timer;
    private readonly ILogger<JobsExecutionServerModule> _logger;
    private readonly JobbyServerSettings _settings;
    
    private readonly SemaphoreSlim _semaphore;
    private CancellationTokenSource _cancellationTokenSource;

    public JobsExecutionServerModule(IJobbyStorage storage,
        IQueueServiceFactory queueServiceFactory, 
        IJobExecutionService executionService,
        IJobPostProcessingService postProcessingService,
        ITimerService timer,
        ILogger<JobsExecutionServerModule> logger,
        JobbyServerSettings settings,
        string serverId)
    {
        var queueServiceConfig = new QueueServiceConfig
        {
            WaitingIntervalStartMs = settings.PollingIntervalStartMs,
            WaitingIntervalFactor = settings.PollingIntervalFactor,
            WaitingIntervalMaxMs = settings.PollingIntervalMs,
            Queues = settings.Queues.Select(q => new QueueServiceConfig.QueueConfig
            {
                QueueName = q.QueueName,
                MaxBatchSize = q.MaxDegreeOfParallelism > 0 &&
                               q.MaxDegreeOfParallelism < settings.MaxDegreeOfParallelism
                    ? q.MaxDegreeOfParallelism
                    : settings.MaxDegreeOfParallelism,
                DisableSerializableGroups = q.DisableSerializableGroups ?? settings.DisableSerializableGroups ?? false
            }).ToList()
        };
        var queueReader = new TakeToProcessingJobsQueueReader(storage);
        _queueService = queueServiceFactory.Create<JobExecutionModel>(queueReader, queueServiceConfig, serverId, logger);
        
        _executionService = executionService;
        _postProcessingService = postProcessingService;
        _timer = timer;
        _logger = logger;
        _settings = settings;
        
        _semaphore = new SemaphoreSlim(settings.MaxDegreeOfParallelism);
        _cancellationTokenSource = new CancellationTokenSource();
    }

    public void Start()
    {
        if (_cancellationTokenSource.IsCancellationRequested)
        {
            _cancellationTokenSource = new CancellationTokenSource();
        }
        
        _ = Task.Run(() => Poll(_cancellationTokenSource.Token));
    }

    public void SendStopSignal()
    {
        _cancellationTokenSource.Cancel();
    }
    
    public bool HasInProgressJobs()
    {
        return _semaphore.CurrentCount < _settings.MaxDegreeOfParallelism;
    }
    
    private async Task Poll(CancellationToken cancellationToken)
    {
        var jobs = new List<JobExecutionModel>(capacity: _settings.TakeToProcessingBatchSize);

        while (!cancellationToken.IsCancellationRequested)
        {
            var semaphoreCaptured = false;
            try
            {
                await _semaphore.WaitAsync(cancellationToken);
                semaphoreCaptured = true;
            }
            catch (OperationCanceledException)
            {
            }

            if (cancellationToken.IsCancellationRequested)
            {
                if (semaphoreCaptured)
                {
                    _semaphore.Release();    
                }
                break;
            }
            
            try
            {
                if (!_postProcessingService.IsRetryQueueEmpty)
                {
                    await _timer.Delay(_settings.DbErrorPauseMs, cancellationToken);
                    if (cancellationToken.IsCancellationRequested)
                    {
                        _semaphore.Release();
                        break;
                    }
                    
                    await _postProcessingService.DoRetriesFromQueue(cancellationToken);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while retry post-processing for jobs");
                _semaphore.Release();
                continue;
            }

            try
            {
                await _queueService.WaitForNextReadAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
            }
            
            if (cancellationToken.IsCancellationRequested)
            {
                _semaphore.Release();
                break;
            }

            var batchSize = _semaphore.CurrentCount + 1;
            if (batchSize > _settings.TakeToProcessingBatchSize)
            {
                batchSize = _settings.TakeToProcessingBatchSize;
            }

            try
            {
                await _queueService.ReadBatch(batchSize, jobs);
            }
            catch (Exception ex)
            {
                _semaphore.Release();
                _logger.LogError(ex, "Error receiving next jobs from queue");
                await _timer.Delay(_settings.DbErrorPauseMs, cancellationToken);
                continue;
            }

            if (jobs.Count == 0)
            {
                _semaphore.Release();
            }
            else
            {
                var actualBatchSize = jobs.Count;
                for (int i = 1; i < actualBatchSize; i++)
                {
                    // In this case, the semaphore definitely has enough free slots.
                    // All calls to the wait method will complete immediately.
                    // Therefore, we do not need to pass the cancellation token. 
                    
                    // ReSharper disable once MethodSupportsCancellation
                    await _semaphore.WaitAsync();
                }
                Run(jobs, cancellationToken);
            }
        }
    }

    private void Run(IReadOnlyList<JobExecutionModel> jobs, CancellationToken cancellationToken)
    {
        foreach (var job in jobs)
        {
            Run(job, cancellationToken);
        }
    }
    
    private void Run(JobExecutionModel job, CancellationToken cancellationToken)
    {
        _ = Task.Run(() => Execute(job, cancellationToken), CancellationToken.None);
    }

    private async Task Execute(JobExecutionModel job, CancellationToken cancellationToken)
    {
        try
        {
            await _executionService.ExecuteJob(job, cancellationToken);
        }
        finally
        {
            // Free the queue parallelism slot before releasing the semaphore:
            // this way, when the polling loop wakes up, the queue service already
            // knows the job's queue can take more jobs.
            try
            {
                _queueService.OnJobCompleted(job.QueueName);
            }
            catch (Exception ex)
            {
                // must not skip the semaphore release below, otherwise
                // the server's parallelism slot is leaked permanently
                _logger.LogError(ex, "Error notifying queue service about completed job {JobId}", job.Id);
            }
            
            _semaphore.Release();
        }
    }
}