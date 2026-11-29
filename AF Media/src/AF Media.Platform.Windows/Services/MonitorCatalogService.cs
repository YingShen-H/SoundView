using SoundView.Core.Models;
using SoundView.Platform.Windows;

namespace AFMedia.Services;

/// <summary>
/// Publishes cached monitor snapshots without running hardware enumeration on the caller's thread.
/// </summary>
public sealed class MonitorCatalogService
{
    private readonly object _gate = new();
    private readonly Func<IReadOnlyList<MonitorInfo>> _readMonitors;
    private readonly Action _invalidateHardwareIdentityCache;
    private IReadOnlyList<MonitorInfo> _current = [];
    private TaskCompletionSource? _refreshCompletion;
    private bool _isReady;
    private long _generation;

    public static MonitorCatalogService Shared { get; } = new();

    public MonitorCatalogService()
        : this(new MonitorEnumerator().GetMonitors, MonitorEnumerator.InvalidateHardwareIdentityCache)
    {
    }

    internal MonitorCatalogService(
        Func<IReadOnlyList<MonitorInfo>> readMonitors,
        Action? invalidateHardwareIdentityCache = null)
    {
        ArgumentNullException.ThrowIfNull(readMonitors);
        _readMonitors = readMonitors;
        _invalidateHardwareIdentityCache = invalidateHardwareIdentityCache ?? (() => { });
    }

    public IReadOnlyList<MonitorInfo> Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public bool IsReady
    {
        get
        {
            lock (_gate)
            {
                return _isReady;
            }
        }
    }

    /// <summary>Whether the current generation has a successful snapshot.</summary>
    public bool IsInitialized => IsReady;

    public bool IsRefreshing
    {
        get
        {
            lock (_gate)
            {
                return _refreshCompletion is not null;
            }
        }
    }

    public long Version => Generation;

    public long Generation
    {
        get
        {
            lock (_gate)
            {
                return _generation;
            }
        }
    }

    /// <summary>
    /// Raised after invalidation and successful publication, including an empty snapshot.
    /// Handlers may run on a background thread and should dispatch UI work.
    /// Return promptly because notifications can precede enumeration and task completion.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Reuses the current snapshot or pending refresh. An invalidation immediately clears
    /// the snapshot and causes any pending reader to repeat for the latest generation.
    /// Failed reads remain unready until another refresh is requested.
    /// </summary>
    public Task RefreshAsync(bool invalidate = false)
    {
        TaskCompletionSource? refreshToStart = null;
        Task refreshTask;
        lock (_gate)
        {
            if (invalidate)
            {
                _current = [];
                _isReady = false;
                _generation++;
                try
                {
                    _invalidateHardwareIdentityCache();
                }
                catch (Exception exception)
                {
                    DiagnosticsLogService.Write("monitor-catalog-invalidation", exception);
                }
            }

            if (!_isReady && _refreshCompletion is null)
            {
                refreshToStart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _refreshCompletion = refreshToStart;
            }

            refreshTask = _refreshCompletion?.Task ?? Task.CompletedTask;
        }

        if (invalidate)
        {
            NotifyChanged();
        }

        if (refreshToStart is not null)
        {
            _ = Task.Run(() => RefreshWorker(refreshToStart));
        }

        return refreshTask;
    }

    private void RefreshWorker(TaskCompletionSource completion)
    {
        while (true)
        {
            long generation;
            lock (_gate)
            {
                generation = _generation;
            }

            IReadOnlyList<MonitorInfo>? snapshot = null;
            try
            {
                snapshot = Array.AsReadOnly(_readMonitors().ToArray());
            }
            catch (Exception exception)
            {
                DiagnosticsLogService.Write("monitor-catalog-refresh", exception);
            }

            lock (_gate)
            {
                // A topology change during a hardware read invalidates the whole result.
                // Complete every coalesced request only after the newest generation is read.
                if (generation != _generation)
                {
                    continue;
                }

                if (snapshot is not null)
                {
                    _current = snapshot;
                    _isReady = true;
                }

                _refreshCompletion = null;
            }

            if (snapshot is not null)
            {
                NotifyChanged();
            }

            completion.TrySetResult();
            return;
        }
    }

    private void NotifyChanged()
    {
        var handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        foreach (EventHandler handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch (Exception exception)
            {
                DiagnosticsLogService.Write("monitor-catalog-change-handler", exception);
            }
        }
    }
}
