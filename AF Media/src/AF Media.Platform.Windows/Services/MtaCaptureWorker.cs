using System.Collections.Concurrent;

namespace AFMedia.Services;

internal sealed class MtaCaptureWorker : IDisposable
{
    private readonly BlockingCollection<Action> _workItems = new(new ConcurrentQueue<Action>());
    private readonly Thread _thread;
    private int _disposed;

    internal MtaCaptureWorker(string threadName)
    {
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = threadName
        };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public void Invoke(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Invoke(() =>
        {
            action();
            return true;
        });
    }

    public TResult Invoke<TResult>(Func<TResult> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (ReferenceEquals(Thread.CurrentThread, _thread))
        {
            return action();
        }

        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var completion = new TaskCompletionSource<TResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _workItems.Add(() =>
            {
                try
                {
                    completion.TrySetResult(action());
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }
            });
        }
        catch (InvalidOperationException exception)
        {
            throw new ObjectDisposedException(nameof(MtaCaptureWorker), exception);
        }

        return completion.Task.GetAwaiter().GetResult();
    }

    private void Run()
    {
        foreach (var workItem in _workItems.GetConsumingEnumerable())
        {
            workItem();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _workItems.CompleteAdding();
        if (!ReferenceEquals(Thread.CurrentThread, _thread))
        {
            _thread.Join();
        }

        _workItems.Dispose();
    }
}
