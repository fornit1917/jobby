using System.Collections.Frozen;
using Jobby.Core.Helpers;
using Jobby.Core.Interfaces;
using Jobby.Core.Interfaces.Queues;
using Jobby.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jobby.Core.Services.Queues;

internal class MultiQueueService<T> : IQueueService<T>
{
    private readonly IQueueItemsReader<T> _queueItemsReader;
    private readonly ITimerService _timer;
    private readonly string _serverId;
    private readonly ILogger _logger;

    private sealed record QueueInfo(string QueueName, int MaxBatchSize, bool DisableSerializableGroups)
    {
        public long LastRequestTs { get; set; }

        /// <summary>Number of jobs taken from this queue that are still executing</summary>
        public int InFlight { get; set; }

        /// <summary>Remaining parallelism budget: jobs we can still take without exceeding MaxBatchSize</summary>
        public int FreeSlots => MaxBatchSize - InFlight;
    };

    /// <summary>
    /// Guards all mutable state: ReadBatch and WaitForNextReadAsync are called from the single
    /// polling loop, but OnJobCompleted is called from job completion threads. The storage read
    /// inside ReadBatch is performed outside the lock: _current is only mutated by the polling
    /// loop, so no other thread touches it while the lock is released.
    /// </summary>
    private readonly object _sync = new();

    // Partition invariant: at any moment every queue is in exactly one of the four states -
    // in _hotWaitingList, in _coldWaitingList, being _current, or taken out of rotation
    // (in no collection) because it has used up its parallelism budget.
    // A queue in a list or current always has FreeSlots > 0: InFlight changes only for the
    // current queue, so queues waiting in lists keep their budget. Hence, "FreeSlots == 0"
    // is the exact sign of a queue taken out of rotation, and OnJobCompleted restores it
    // to the hot list simply by checking FreeSlots before the decrement.

    private readonly FrozenDictionary<string, QueueInfo> _queuesByName;
    private readonly Queue<QueueInfo> _hotWaitingList;
    private readonly Queue<QueueInfo> _coldWaitingList;
    private QueueInfo? _current;
    private int _totalReceivedFromCurrent;

    private readonly GeometryProgression _pollingInterval;
    private readonly bool _disableInFlightTracking;

    /// <summary>
    /// The open pulse of the active WaitForNextReadAsync wait; null when nobody waits
    /// or no queue is out of rotation (the pulse is created only while some queue is
    /// saturated, see WaitForNextReadAsync). A completion that returns a saturated queue
    /// to rotation fires and consumes the pulse (if present), ending the wait immediately
    /// instead of waiting out the whole polling interval. A completion with no waiter
    /// allocates nothing: its effect is already visible through the queue state (hot list),
    /// and the next wait starts with a fresh, guaranteed-open pulse - so a wait can never
    /// end instantly on a stale fire (and spin). This relies on a single concurrent waiter
    /// per service: both consumers run one sequential polling loop, and the loop always
    /// calls ReadBatch after each wait, consuming every fired pulse before the next wait.
    /// All accesses happen under _sync, atomically with the queue state snapshot.
    /// </summary>
    private TaskCompletionSource? _currentPulse;

    private static TaskCompletionSource CreatePulse()
    {
        // RunContinuationsAsynchronously: the polling loop continuation must not run
        // inline on the job completion thread while _sync is held
        return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public MultiQueueService(IQueueItemsReader<T> queueItemsReader,
        ITimerService timer,
        QueueServiceConfig config,
        string serverId,
        ILogger? logger = null)
    {
        if (config.Queues.Count == 0)
            throw new ArgumentException("Queues cannot be empty");

        _queueItemsReader = queueItemsReader;
        _timer = timer;
        _serverId = serverId;
        _logger = logger ?? NullLogger.Instance;
        _disableInFlightTracking = config.DisableInFlightTracking;

        _hotWaitingList = new Queue<QueueInfo>(capacity: config.Queues.Count);
        _coldWaitingList = new Queue<QueueInfo>(capacity: config.Queues.Count);
        var queuesByName = new Dictionary<string, QueueInfo>(capacity: config.Queues.Count);
        foreach (var q in config.Queues)
        {
            if (queuesByName.ContainsKey(q.QueueName))
            {
                throw new ArgumentException(
                    $"Queue service configuration contains duplicated queue name '{q.QueueName}': queue names must be unique",
                    nameof(config));
            }

            if (q.MaxBatchSize <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(config), q.MaxBatchSize,
                    $"Queue service configuration contains a queue '{q.QueueName}' with non-positive MaxBatchSize. Given: {q.MaxBatchSize}.");
            }

            var queueInfo = new QueueInfo(q.QueueName, q.MaxBatchSize, q.DisableSerializableGroups);
            queuesByName.Add(queueInfo.QueueName, queueInfo);
            _hotWaitingList.Enqueue(queueInfo);
        }
        _queuesByName = queuesByName.ToFrozenDictionary();

        SetCurrent(_hotWaitingList.Dequeue());

        _pollingInterval = new GeometryProgression(
            start: config.WaitingIntervalStartMs,
            factor: config.WaitingIntervalFactor,
            max: config.WaitingIntervalMaxMs
        );
    }

    /// <inheritdoc cref="IQueueService{T}.WaitForNextReadAsync"/>
    public async Task WaitForNextReadAsync(CancellationToken cancellationToken)
    {
        int? waitMs;
        Task? pulseTask = null;
        lock (_sync)
        {
            waitMs = GetNextWaitMsOrNull();
            if (waitMs is not null)
            {
                // A completion fires the pulse only to return an out-of-rotation (saturated)
                // queue to the hot list, so the pulse is useful only while such a queue
                // exists; by the partition invariant, "queues in lists + current < total"
                // is exactly "some queue is out of rotation". While the polling loop waits,
                // ReadBatch does not run and InFlight changes only in ReadBatch - so no
                // queue can become saturated during the wait and the saturated count can
                // only decrease. Hence, if none is saturated now, no fire is possible
                // during this wait and the pulse allocation is skipped.
                var queuesInRotation = _hotWaitingList.Count + _coldWaitingList.Count + (_current is null ? 0 : 1);
                if (queuesInRotation < _queuesByName.Count)
                {
                    // take the pulse atomically with the state snapshot: any completion that
                    // happens after this point fires exactly this pulse, so the wait cannot
                    // miss it; a fresh pulse is always open - only a completion can close it,
                    // and it is consumed together with the wake-up
                    _currentPulse ??= CreatePulse();
                    pulseTask = _currentPulse.Task;
                }
            }
        }

        if (waitMs is null)
        {
            return;
        }

        if (pulseTask is null)
        {
            // no queue can return to rotation during this wait: wait out the interval plainly
            await _timer.Delay(waitMs.Value, cancellationToken);
            return;
        }

        // race the interval against the completion pulse: a job completion that
        // returns a saturated queue to rotation ends the wait immediately, without
        // waiting out the rest of the interval
        var delayTask = _timer.Delay(waitMs.Value, cancellationToken);
        var completed = await Task.WhenAny(delayTask, pulseTask);
        await completed; // observe the winner's result or exception
    }

    /// <summary>
    /// Computes the duration of the next wait step; null means a queue can be read right now.
    /// </summary>
    private int? GetNextWaitMsOrNull()
    {
        if (_current != null)
        {
            return null;
        }

        if (_hotWaitingList.Count > 0)
        {
            return null;
        }

        if (_coldWaitingList.Count > 0)
        {
            var coldHead = _coldWaitingList.Peek();
            if (coldHead.LastRequestTs == 0)
            {
                return null;
            }

            var passedFromLastRequestMs = _timer.GetElapsedTime(coldHead.LastRequestTs).TotalMilliseconds;
            if (passedFromLastRequestMs >= _pollingInterval.CurrentValue)
            {
                return null;
            }

            var delayMs = (int)(_pollingInterval.GetCurrentValueAndSetToNext() - passedFromLastRequestMs);
            return delayMs > 0 ? delayMs : null;
        }

        // all queues are out of rotation (saturated): back off so the polling loop
        // does not spin; OnJobCompleted resets the progression and releases the
        // completion signal, so the wait ends as soon as one of the running jobs completes
        var saturatedDelayMs = _pollingInterval.GetCurrentValueAndSetToNext();
        return saturatedDelayMs > 0 ? saturatedDelayMs : null;
    }

    public async Task ReadBatch(int batchSize, List<T> result)
    {
        result.Clear();

        QueueInfo current;
        int effectiveBatchSize;
        lock (_sync)
        {
            if (_current == null)
            {
                ChooseCurrentQueueFromWaitingList();
            }

            if (_current == null)
            {
                // all queues are saturated - nothing can be taken from any of them now
                return;
            }

            current = _current;
            
            // FreeSlots never exceeds MaxBatchSize because InFlight is never negative,
            // so clamping by FreeSlots also clamps by MaxBatchSize
            effectiveBatchSize = Math.Min(batchSize, current.FreeSlots);
        }

        var request = new GetJobsRequest
        {
            QueueName = current.QueueName,
            BatchSize = effectiveBatchSize,
            ServerId = _serverId,
            DisableSerializableGroups = current.DisableSerializableGroups
        };
        await _queueItemsReader.ReadBatch(request, result);

        lock (_sync)
        {
            current.LastRequestTs = _timer.GetCurrentTicks();

            if (result.Count == 0)
            {
                _coldWaitingList.Enqueue(current);
                SetCurrent(null);
            }
            else
            {
                _pollingInterval.Reset();
                _totalReceivedFromCurrent += result.Count;
                if (!_disableInFlightTracking)
                {
                    current.InFlight += result.Count;
                }

                if (current.FreeSlots <= 0)
                {
                    // the queue has used up its parallelism budget: take it out of rotation
                    // by leaving it in no collection; OnJobCompleted returns it to the hot list
                    // when one of its jobs completes (see the partition invariant above)
                    SetCurrent(null);
                }
                else if (result.Count < effectiveBatchSize || _totalReceivedFromCurrent >= current.MaxBatchSize)
                {
                    _hotWaitingList.Enqueue(current);
                    SetCurrent(null);
                }
            }
        }
    }

    public void OnJobCompleted(string queueName)
    {
        if (!_queuesByName.TryGetValue(queueName, out var queue))
        {
            // with in-flight tracking enabled this means the parallelism slot is leaked and
            // the queue is out of rotation forever - both callers must stamp QueueName at
            // take time, so this is always a bug in the calling code, not a transient state
            _logger.LogWarning(
                "OnJobCompleted for server {ServerId} got unknown or empty queue name '{QueueName}': " +
                "the in-flight slot is not released and the queue may never be polled again",
                _serverId, queueName);
            return;
        }

        lock (_sync)
        {
            // by the partition invariant, FreeSlots == 0 before the decrement means the queue
            // is currently out of rotation; after the decrement it has a free slot again
            var wasOutOfRotation = queue.FreeSlots <= 0;

            if (queue.InFlight > 0)
            {
                queue.InFlight--;
            }

            if (wasOutOfRotation)
            {
                _hotWaitingList.Enqueue(queue);
                // restart the backoff progression, so the polling loop is not delayed
                // by an accumulated interval while waiting for the freed queue
                _pollingInterval.Reset();
                // wake up a WaitForNextReadAsync call waiting out the interval; the pulse
                // is consumed, so the next wait starts with a fresh, open one
                if (_currentPulse is not null)
                {
                    _currentPulse.TrySetResult();
                    _currentPulse = null;
                }
            }
        }
    }

    private void SetCurrent(QueueInfo? queueInfo)
    {
        _current = queueInfo;
        _totalReceivedFromCurrent = 0;
    }

    private void ChooseCurrentQueueFromWaitingList()
    {
        if (_hotWaitingList.Count == 0 && _coldWaitingList.Count == 0)
        {
            // by the partition invariant this means all queues are out of rotation
            SetCurrent(null);
            return;
        }

        QueueInfo candidate;
        if (_hotWaitingList.Count > 0 && _coldWaitingList.Count == 0)
        {
            candidate = _hotWaitingList.Dequeue();
        }
        else if (_hotWaitingList.Count > 0 && _coldWaitingList.Count > 0)
        {
            var coldHead = _coldWaitingList.Peek();
            var hotHead = _hotWaitingList.Peek();
            if (coldHead.LastRequestTs < hotHead.LastRequestTs
                && _timer.GetElapsedTime(coldHead.LastRequestTs).TotalMilliseconds >= _pollingInterval.CurrentValue)
            {
                candidate = _coldWaitingList.Dequeue();
            }
            else
            {
                candidate = _hotWaitingList.Dequeue();
            }
        }
        else
        {
            candidate = _coldWaitingList.Dequeue();
        }

        SetCurrent(candidate);
    }
}
