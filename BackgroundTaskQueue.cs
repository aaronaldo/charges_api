using System.Collections.Concurrent;

namespace ChargesApi;
public class BackgroundTaskQueue
{
    private readonly ConcurrentQueue<Func<CancellationToken, Task>> _workItems = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly int _capacity;

    public BackgroundTaskQueue(int capacity = 0)
    {
        _capacity = capacity;
    }

    public bool TryQueueBackgroundWorkItem(Func<CancellationToken, Task> workItem)
    {
        if (workItem == null) throw new ArgumentNullException(nameof(workItem));
        if (_capacity > 0 && _workItems.Count >= _capacity) return false;
        _workItems.Enqueue(workItem);
        _signal.Release();
        return true;
    }

    public void QueueBackgroundWorkItem(Func<CancellationToken, Task> workItem)
    {
        if (!TryQueueBackgroundWorkItem(workItem)) throw new InvalidOperationException("Background queue is full");
    }

    public async Task<Func<CancellationToken, Task>?> DequeueAsync(CancellationToken cancellationToken)
    {
        await _signal.WaitAsync(cancellationToken);
        _workItems.TryDequeue(out var workItem);
        return workItem;
    }
}
