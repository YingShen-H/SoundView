using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using SoundView.App.Services;
using SoundView.Contracts;
using SoundView.Core.Configuration;
using SoundView.Core.Models;
using SoundView.Core.Routing;
using SoundView.Platform.Audio;
using SoundView.Platform.Windows;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace SoundView.App.ViewModels;

public sealed class RoutePanelViewModel : INotifyPropertyChanged, IDisposable
{
    internal const int RouteRefreshMilliseconds = 500;
    private readonly MonitorEnumerator _monitorMapper = new();
    private readonly IAudioRouter _audioRouter;
    private readonly RouteOrchestrator _orchestrator;
    private readonly WindowMonitorResolver _monitorResolver;
    private readonly DispatcherQueue? _dispatcherQueue;
    private readonly DispatcherQueueTimer? _refreshTimer;
    private readonly DispatcherQueueTimer? _audioActivityTimer;
    private readonly DispatcherQueueTimer? _brightnessRefreshTimer;
    private readonly AudioActivityMonitor? _audioActivityMonitor;
    private readonly IBrightnessController? _brightnessController;
    private long _lastAudioActivityTick;
    private bool _audioUiSignalReported;
    private bool _disposed;
    private readonly bool _useLiveAudio;
    private readonly object _pendingVolumeWritesLock = new();
    private readonly SemaphoreSlim _audioWriteGate = new(1, 1);
    private readonly Dictionary<string, CancellationTokenSource> _pendingVolumeWrites = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PendingAudioState> _pendingAudioStates = new(StringComparer.Ordinal);
    private readonly object _brightnessWritesLock = new();
    private readonly Dictionary<string, BrightnessWriteQueue> _brightnessWriteQueues = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _brightnessWriteVersions = new(StringComparer.Ordinal);
    private Dictionary<string, double>? _masterBrightnessStartValues;
    private double? _masterBrightnessStartAverage;
    private double _masterBrightnessValue;
    private bool _isMasterBrightnessDragging;
    private bool _isApplyingBrightnessSnapshot;
    private bool _isBrightnessExpanded;
    private bool _brightnessRefreshAfterWrites;
    private int _brightnessRefreshInProgress;
    private long _audioStateVersion;
    private int _refreshInProgress;
    private static readonly IReadOnlyDictionary<string, float> EmptyDeviceVolumes = new Dictionary<string, float>();
    private static readonly IReadOnlyDictionary<string, bool> EmptyDeviceMutes = new Dictionary<string, bool>();

    private string _defaultDeviceText = "默认输出：未检测到设备";
    private IReadOnlyList<AudioDeviceInfo> _defaultOutputDevices = [];
    private string? _selectedDefaultOutputDeviceId;
    private AudioDeviceInfo? _selectedDefaultOutputDevice;
    private DateTimeOffset _defaultOutputTransitionUntil;
    private string? _defaultOutputTransitionDeviceId;
    private int _defaultOutputStableRefreshCount;

    public string DefaultDeviceText
    {
        get => _defaultDeviceText;
        private set
        {
            if (string.Equals(_defaultDeviceText, value, StringComparison.Ordinal))
            {
                return;
            }

            _defaultDeviceText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DefaultDeviceText)));
        }
    }

    public IReadOnlyList<AudioDeviceInfo> DefaultOutputDevices
    {
        get => _defaultOutputDevices;
        private set
        {
            if (_defaultOutputDevices.SequenceEqual(value))
            {
                return;
            }

            _defaultOutputDevices = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DefaultOutputDevices)));
        }
    }

    public string? SelectedDefaultOutputDeviceId
    {
        get => _selectedDefaultOutputDeviceId;
        set
        {
            if (string.Equals(_selectedDefaultOutputDeviceId, value, StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            _selectedDefaultOutputDeviceId = value;
            _defaultOutputTransitionUntil = DateTimeOffset.UtcNow.AddSeconds(5);
            _defaultOutputTransitionDeviceId = value;
            _defaultOutputStableRefreshCount = 0;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedDefaultOutputDeviceId)));

            if (_useLiveAudio)
            {
                QueueDefaultOutputWrite(value);
            }
        }
    }

    public AudioDeviceInfo? SelectedDefaultOutputDevice
    {
        get => _selectedDefaultOutputDevice;
        set
        {
            if (value is null
                || !DefaultOutputDevices.Any(device =>
                    string.Equals(device.Id, value.Id, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            SelectedDefaultOutputDeviceId = value.Id;
        }
    }

    public ObservableCollection<MonitorBrightnessViewModel> MonitorBrightness { get; }

    public double MasterBrightnessValue
    {
        get => _masterBrightnessValue;
        set
        {
            var normalized = Math.Clamp(double.IsFinite(value) ? value : 0d, 0d, 100d);
            if (Math.Abs(_masterBrightnessValue - normalized) < 0.01d)
            {
                return;
            }

            _masterBrightnessValue = normalized;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MasterBrightnessValue)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MasterBrightnessPercentText)));

            if (!_isApplyingBrightnessSnapshot && _isMasterBrightnessDragging
                && _masterBrightnessStartValues is { Count: > 0 } startValues
                && _masterBrightnessStartAverage is { } startAverage)
            {
                ApplyMasterBrightnessDelta(startValues, normalized - startAverage);
            }
        }
    }

    public string MasterBrightnessPercentText => MonitorBrightness.Count == 0
        || BrightnessDeltaCalculator.CalculateAverage(GetBrightnessStates()) is null
            ? "不可用"
            : $"{Math.Round(MasterBrightnessValue):0}%";

    public bool HasControllableMonitors => MonitorBrightness.Any(monitor =>
        monitor.IsSupported && monitor.HasFreshValue && monitor.Percent.HasValue);

    public bool IsBrightnessExpanded
    {
        get => _isBrightnessExpanded;
        set
        {
            if (_isBrightnessExpanded == value)
            {
                return;
            }

            _isBrightnessExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsBrightnessExpanded)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BrightnessExpandedVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BrightnessExpansionGlyph)));
        }
    }

    public string BrightnessExpansionGlyph => IsBrightnessExpanded ? "\uE70E" : "\uE70D";

    public Visibility BrightnessExpandedVisibility => IsBrightnessExpanded
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility BrightnessEmptyStateVisibility => MonitorBrightness.Count == 0
        ? Visibility.Visible
        : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler? SettingsRequested;

    public void OpenSettings()
    {
        SettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    public RoutePanelViewModel()
        : this(new CoreAudioRouter(), startRefreshTimer: true, useLiveAudio: true)
    {
    }

    public RoutePanelViewModel(bool startRefreshTimer)
        : this(new CoreAudioRouter(), startRefreshTimer, useLiveAudio: false)
    {
    }

    public RoutePanelViewModel(IAudioRouter audioRouter, bool startRefreshTimer)
        : this(audioRouter, startRefreshTimer, useLiveAudio: true)
    {
    }

    public RoutePanelViewModel(IBrightnessController brightnessController, bool startRefreshTimer)
        : this(new CoreAudioRouter(), startRefreshTimer, useLiveAudio: false, brightnessController)
    {
    }

    public RoutePanelViewModel(
        IAudioRouter audioRouter,
        IBrightnessController brightnessController,
        bool startRefreshTimer)
        : this(audioRouter, startRefreshTimer, useLiveAudio: true, brightnessController)
    {
    }

    private RoutePanelViewModel(
        IAudioRouter audioRouter,
        bool startRefreshTimer,
        bool useLiveAudio,
        IBrightnessController? brightnessController = null)
    {
        _audioRouter = audioRouter;
        _orchestrator = useLiveAudio
            ? new RouteOrchestrator(new CoreAudioRouteApplier(audioRouter))
            : new RouteOrchestrator();
        _useLiveAudio = useLiveAudio;
        _brightnessController = brightnessController ?? (useLiveAudio
            ? new WindowsBrightnessController((category, details) =>
                DiagnosticsLogService.Write(category, details: details))
            : null);
        _monitorResolver = new WindowMonitorResolver(new WindowTracker(), _monitorMapper);
        _dispatcherQueue = startRefreshTimer
            ? DispatcherQueue.GetForCurrentThread()
            : null;
        Groups = [];
        MonitorBrightness = [];

        Refresh(DateTimeOffset.Now);
        if (startRefreshTimer && _brightnessController is not null)
        {
            _ = RefreshBrightnessAsync();
        }

        if (startRefreshTimer)
        {
            if (_dispatcherQueue is not null)
            {
                var dispatcherQueue = _dispatcherQueue;
                _refreshTimer = dispatcherQueue.CreateTimer();
                _refreshTimer.Interval = TimeSpan.FromMilliseconds(RouteRefreshMilliseconds);
                _refreshTimer.Tick += (_, _) => BeginBackgroundRefresh(DateTimeOffset.Now);
                _refreshTimer.Start();

                if (_brightnessController is not null)
                {
                    _brightnessRefreshTimer = dispatcherQueue.CreateTimer();
                    _brightnessRefreshTimer.Interval = TimeSpan.FromSeconds(2);
                    _brightnessRefreshTimer.Tick += (_, _) => _ = RefreshBrightnessAsync();
                    _brightnessRefreshTimer.Start();
                }

                if (_useLiveAudio)
                {
                    _audioActivityMonitor = new AudioActivityMonitor(
                        diagnostics: (category, details) => DiagnosticsLogService.Write(category, details: details));
                    _audioActivityTimer = dispatcherQueue.CreateTimer();
                    _audioActivityTimer.Interval = TimeSpan.FromMilliseconds(33);
                    _audioActivityTimer.Tick += (_, _) => RefreshAudioActivity();
                    StartAudioActivity();
                }
            }
        }
    }

    public ObservableCollection<RouteDeviceGroupViewModel> Groups { get; }

    internal async Task RefreshBrightnessAsync()
    {
        if (_disposed
            || !_isPanelVisible
            || _brightnessController is null
            || Interlocked.Exchange(ref _brightnessRefreshInProgress, 1) != 0)
        {
            return;
        }

        CancellationTokenSource? cancellation = null;
        Task<IReadOnlyList<MonitorBrightnessState>>? refreshTask = null;
        var releaseWhenComplete = false;
        try
        {
            cancellation = new CancellationTokenSource();
            refreshTask = _brightnessController.GetStatesAsync(cancellation.Token);
            var states = await refreshTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            PostBrightnessAction(() => ApplyBrightnessStates(states));
        }
        catch (TimeoutException)
        {
            cancellation?.Cancel();
            if (refreshTask is { IsCompleted: false } && cancellation is not null)
            {
                releaseWhenComplete = true;
                _ = ReleaseBrightnessRefreshWhenCompleteAsync(refreshTask, cancellation);
            }

            PostBrightnessAction(() => ApplyBrightnessReadFailure("读取显示器亮度超时"));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            PostBrightnessAction(() => ApplyBrightnessReadFailure(exception.Message));
        }
        catch (OperationCanceledException)
        {
            PostBrightnessAction(() => ApplyBrightnessReadFailure("读取显示器亮度超时"));
        }
        finally
        {
            if (!releaseWhenComplete)
            {
                cancellation?.Dispose();
                Volatile.Write(ref _brightnessRefreshInProgress, 0);
            }
        }
    }

    private async Task ReleaseBrightnessRefreshWhenCompleteAsync(
        Task refreshTask,
        CancellationTokenSource cancellation)
    {
        try
        {
            await refreshTask.ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
        finally
        {
            cancellation.Dispose();
            Volatile.Write(ref _brightnessRefreshInProgress, 0);
        }
    }

    public void BeginMasterBrightnessDrag()
    {
        if (_masterBrightnessStartValues is not null)
        {
            return;
        }

        var snapshot = MonitorBrightness
            .Where(monitor => monitor.IsSupported
                && monitor.HasFreshValue
                && monitor.Percent.HasValue
                && !monitor.IsWritePending)
            .ToDictionary(monitor => monitor.Id, monitor => monitor.Percent!.Value, StringComparer.Ordinal);
        if (snapshot.Count == 0)
        {
            return;
        }

        _masterBrightnessStartValues = snapshot;
        _masterBrightnessStartAverage = snapshot.Values.Average();
        _isMasterBrightnessDragging = true;
        SetMasterBrightnessDisplay(_masterBrightnessStartAverage);
    }

    public void EndMasterBrightnessDrag()
    {
        if (_masterBrightnessStartValues is null)
        {
            return;
        }

        _masterBrightnessStartValues = null;
        _masterBrightnessStartAverage = null;
        _isMasterBrightnessDragging = false;
        if (!_disposed && _isPanelVisible && _brightnessController is not null)
        {
            var refreshNow = false;
            lock (_brightnessWritesLock)
            {
                _brightnessRefreshAfterWrites = true;
                if (_brightnessWriteQueues.Count == 0)
                {
                    _brightnessRefreshAfterWrites = false;
                    refreshNow = true;
                }
            }

            if (refreshNow)
            {
                _ = RefreshBrightnessAfterWritesAsync();
            }
        }
    }

    public void ToggleBrightnessExpanded() => IsBrightnessExpanded = !IsBrightnessExpanded;

    private async Task RefreshBrightnessAfterWritesAsync()
    {
        await Task.Delay(180).ConfigureAwait(false);
        await RefreshBrightnessAsync().ConfigureAwait(false);
    }

    private void ApplyMasterBrightnessDelta(IReadOnlyDictionary<string, double> startValues, double delta)
    {
        var connectedIds = MonitorBrightness.Select(monitor => monitor.Id).ToHashSet(StringComparer.Ordinal);
        var targets = BrightnessDeltaCalculator.ApplyDelta(startValues, delta, connectedIds);
        foreach (var (monitorId, target) in targets)
        {
            var monitor = MonitorBrightness.FirstOrDefault(candidate => candidate.Id == monitorId);
            if (monitor is not null)
            {
                monitor.SetUserValue(target);
            }
        }
    }

    private void ApplyBrightnessStates(IReadOnlyList<MonitorBrightnessState> states)
    {
        var existing = MonitorBrightness.ToDictionary(monitor => monitor.Id, StringComparer.Ordinal);
        var nextIds = states.Select(state => state.Id).ToHashSet(StringComparer.Ordinal);

        foreach (var state in states)
        {
            if (existing.TryGetValue(state.Id, out var monitor))
            {
                var preserveStaleValue = !state.HasFreshValue && monitor.IsSupported;
                var effectiveState = preserveStaleValue
                    ? state with { IsSupported = true, Percent = monitor.Percent }
                    : state;
                monitor.UpdateFromState(
                    effectiveState,
                    preserveValue: _isMasterBrightnessDragging || monitor.IsWritePending);
            }
            else
            {
                MonitorBrightness.Add(new MonitorBrightnessViewModel(state, QueueBrightnessWrite));
            }
        }

        for (var index = MonitorBrightness.Count - 1; index >= 0; index--)
        {
            if (!nextIds.Contains(MonitorBrightness[index].Id))
            {
                MonitorBrightness.RemoveAt(index);
            }
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasControllableMonitors)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BrightnessEmptyStateVisibility)));
        RetryFailedBrightnessWrites(states);
        if (!_isMasterBrightnessDragging)
        {
            SetMasterBrightnessDisplay(BrightnessDeltaCalculator.CalculateAverage(GetBrightnessStates()));
        }
    }

    private void RetryFailedBrightnessWrites(IReadOnlyList<MonitorBrightnessState> states)
    {
        if (_isMasterBrightnessDragging)
        {
            return;
        }

        var freshSupportedIds = states
            .Where(state => state.IsSupported && state.HasFreshValue)
            .Select(state => state.Id)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var monitor in MonitorBrightness
            .Where(monitor => !monitor.IsWritePending
                && monitor.RetryTarget.HasValue
                && freshSupportedIds.Contains(monitor.Id))
            .ToArray())
        {
            QueueBrightnessWrite(monitor, monitor.RetryTarget!.Value, isRetry: true);
        }
    }

    private void ApplyBrightnessReadFailure(string message)
    {
        foreach (var monitor in MonitorBrightness)
        {
            if (monitor.IsSupported)
            {
                monitor.MarkReadFailure($"读取亮度失败：{message}");
            }
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasControllableMonitors)));
        if (!_isMasterBrightnessDragging)
        {
            SetMasterBrightnessDisplay(BrightnessDeltaCalculator.CalculateAverage(GetBrightnessStates()));
        }
    }

    private IReadOnlyList<MonitorBrightnessState> GetBrightnessStates() => MonitorBrightness
        .Select(monitor => new MonitorBrightnessState(
            monitor.Id,
            monitor.DisplayName,
            monitor.Percent,
            monitor.IsSupported,
            monitor.HasFreshValue,
            monitor.StatusMessage))
        .ToArray();

    private void SetMasterBrightnessDisplay(double? value)
    {
        _isApplyingBrightnessSnapshot = true;
        try
        {
            var normalized = value is { } percent ? Math.Clamp(percent, 0d, 100d) : 0d;
            if (Math.Abs(_masterBrightnessValue - normalized) >= 0.01d)
            {
                _masterBrightnessValue = normalized;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MasterBrightnessValue)));
            }

            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MasterBrightnessPercentText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasControllableMonitors)));
        }
        finally
        {
            _isApplyingBrightnessSnapshot = false;
        }
    }

    private void QueueBrightnessWrite(MonitorBrightnessViewModel monitor, double percent) =>
        QueueBrightnessWrite(monitor, percent, isRetry: false);

    private void QueueBrightnessWrite(MonitorBrightnessViewModel monitor, double percent, bool isRetry)
    {
        if (_brightnessController is null || _disposed)
        {
            return;
        }

        if (!isRetry)
        {
            monitor.RetryTarget = null;
        }

        monitor.IsWritePending = true;
        monitor.SetStatus("正在应用");
        BrightnessWriteQueue queue;
        long version;
        var startWorker = false;
        lock (_brightnessWritesLock)
        {
            version = _brightnessWriteVersions.GetValueOrDefault(monitor.Id) + 1;
            _brightnessWriteVersions[monitor.Id] = version;
            if (_brightnessWriteQueues.TryGetValue(monitor.Id, out var existing))
            {
                queue = existing;
                queue.LatestValue = percent;
                queue.Version = version;
            }
            else
            {
                queue = new BrightnessWriteQueue(percent, version);
                _brightnessWriteQueues.Add(monitor.Id, queue);
                startWorker = true;
            }
        }

        if (startWorker)
        {
            _ = ProcessBrightnessWritesAsync(monitor.Id, queue);
        }
    }

    private async Task ProcessBrightnessWritesAsync(string monitorId, BrightnessWriteQueue queue)
    {
        await Task.Delay(55).ConfigureAwait(false);
        while (!_disposed)
        {
            double target;
            long version;
            lock (_brightnessWritesLock)
            {
                if (!_brightnessWriteQueues.TryGetValue(monitorId, out var current)
                    || !ReferenceEquals(queue, current))
                {
                    return;
                }

                target = queue.LatestValue;
                version = queue.Version;
            }

            Exception? failure = null;
            try
            {
                await SetBrightnessWithRetryAsync(monitorId, target, version).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                failure = exception;
            }

            var hasNewerTarget = false;
            var refreshAfterWrites = false;
            lock (_brightnessWritesLock)
            {
                if (queue.Version != version)
                {
                    hasNewerTarget = true;
                }
                else if (_brightnessWriteQueues.TryGetValue(monitorId, out var current)
                    && ReferenceEquals(queue, current))
                {
                    _brightnessWriteQueues.Remove(monitorId);
                    if (_brightnessWriteQueues.Count == 0 && _brightnessRefreshAfterWrites)
                    {
                        _brightnessRefreshAfterWrites = false;
                        refreshAfterWrites = true;
                    }
                }
            }

            PostBrightnessAction(() => ApplyBrightnessWriteResult(
                monitorId,
                version,
                target,
                failure,
                hasNewerTarget));

            if (!hasNewerTarget)
            {
                if (refreshAfterWrites)
                {
                    _ = RefreshBrightnessAfterWritesAsync();
                }

                return;
            }
        }
    }

    private async Task SetBrightnessWithRetryAsync(string monitorId, double percent, long version)
    {
        Exception? lastFailure = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var cancellation = new CancellationTokenSource();
            try
            {
                var write = _brightnessController!.SetBrightnessAsync(monitorId, percent, cancellation.Token);
                try
                {
                    await write.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                }
                catch (TimeoutException) when (!write.IsCompleted)
                {
                    cancellation.Cancel();
                    PostBrightnessAction(() => ReportSlowBrightnessWrite(monitorId));
                    await write.ConfigureAwait(false);
                }

                return;
            }
            catch (Exception exception) when (cancellation.IsCancellationRequested)
            {
                throw new TimeoutException("显示器亮度写入超时", exception);
            }
            catch (Exception exception)
            {
                lastFailure = exception;
            }

            if (attempt == 0)
            {
                await Task.Delay(100).ConfigureAwait(false);
                lock (_brightnessWritesLock)
                {
                    if (_disposed || _brightnessWriteVersions.GetValueOrDefault(monitorId) != version)
                    {
                        break;
                    }
                }
            }
        }

        throw lastFailure ?? new InvalidOperationException("显示器亮度写入失败");
    }

    private void ReportSlowBrightnessWrite(string monitorId)
    {
        var monitor = FindBrightnessMonitor(monitorId);
        if (monitor is null || _disposed)
        {
            return;
        }

        monitor.RetryTarget = null;
        monitor.Percent = monitor.LastConfirmedValue;
        monitor.SetStatus("亮度写入失败：响应超时，等待屏幕恢复");
        monitor.IsWritePending = false;
    }

    private void ApplyBrightnessWriteResult(
        string monitorId,
        long version,
        double target,
        Exception? failure,
        bool hasNewerTarget)
    {
        var monitor = FindBrightnessMonitor(monitorId);
        if (monitor is null)
        {
            return;
        }

        long currentVersion;
        lock (_brightnessWritesLock)
        {
            currentVersion = _brightnessWriteVersions.GetValueOrDefault(monitorId);
        }

        if (failure is null)
        {
            monitor.SetLastConfirmed(target);
            monitor.RetryTarget = null;
        }

        if (version != currentVersion || hasNewerTarget)
        {
            return;
        }

        if (failure is null)
        {
            monitor.Percent = target;
            monitor.SetStatus(null);
        }
        else
        {
            monitor.Percent = monitor.LastConfirmedValue;
            monitor.RetryTarget = target;
            monitor.SetStatus($"亮度写入失败：{failure.Message}");
        }

        monitor.IsWritePending = false;
        SetMasterBrightnessDisplay(BrightnessDeltaCalculator.CalculateAverage(GetBrightnessStates()));
    }

    private MonitorBrightnessViewModel? FindBrightnessMonitor(string monitorId) =>
        MonitorBrightness.FirstOrDefault(monitor => string.Equals(monitor.Id, monitorId, StringComparison.Ordinal));

    private void PostBrightnessAction(Action action)
    {
        if (_dispatcherQueue is null)
        {
            action();
        }
        else
        {
            _dispatcherQueue.TryEnqueue(() =>
            {
                if (!_disposed)
                {
                    action();
                }
            });
        }
    }

    private sealed class BrightnessWriteQueue(double latestValue, long version)
    {
        public double LatestValue { get; set; } = latestValue;
        public long Version { get; set; } = version;
    }

    public bool IsAutoRefreshEnabled => _refreshTimer?.IsRunning == true;

    private bool _isPanelVisible = true;

    /// <summary>
    /// 面板可见性门控：隐藏（托盘态）时刷新只跑自动跟随路由，跳过仅 UI 需要的
    /// 设备音量/静音轮询与整轮行重建，重新显示时立即做一次完整刷新。
    /// Panel visibility gate: while hidden (tray state) the refresh only runs the
    /// SoundView routing and skips UI-only work (device volume/mute polling and
    /// the full row rebuild); showing the panel triggers an immediate full refresh.
    /// </summary>
    public void SetPanelVisible(bool isVisible)
    {
        if (_isPanelVisible == isVisible)
        {
            return;
        }

        _isPanelVisible = isVisible;
        if (isVisible)
        {
            StartAudioActivity();
            _brightnessRefreshTimer?.Start();
            _ = RefreshBrightnessAsync();
        }
        else
        {
            EndMasterBrightnessDrag();
            _audioActivityTimer?.Stop();
            _audioActivityMonitor?.Stop();
            _brightnessRefreshTimer?.Stop();
            ResetAudioLevels();
        }

        if (isVisible && _useLiveAudio)
        {
            BeginBackgroundRefresh(DateTimeOffset.Now);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _refreshTimer?.Stop();
        _audioActivityTimer?.Stop();
        _brightnessRefreshTimer?.Stop();
        _audioActivityMonitor?.Dispose();
        ResetAudioLevels();
    }

    private void StartAudioActivity()
    {
        if (_disposed || _audioActivityMonitor is null)
        {
            return;
        }

        _lastAudioActivityTick = Stopwatch.GetTimestamp();
        _audioUiSignalReported = false;
        _audioActivityMonitor.Start();
        _audioActivityTimer?.Start();
        DiagnosticsLogService.Write("audio-activity-ui-started");
    }

    private void RefreshAudioActivity()
    {
        if (_disposed || !_isPanelVisible || _audioActivityMonitor is null)
        {
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var elapsed = Stopwatch.GetElapsedTime(_lastAudioActivityTick, now);
        _lastAudioActivityTick = now;
        var snapshot = _audioActivityMonitor.Latest;
        ApplyAudioLevels(snapshot, elapsed);
        if (!_audioUiSignalReported && HasAudioSignal(snapshot))
        {
            _audioUiSignalReported = true;
            var groupLevels = string.Join(
                ",",
                Groups.Select(group => $"{group.DeviceId}={group.AudioLevel:F3}/{snapshot.DevicePeaks.GetValueOrDefault(group.DeviceId):F3}"));
            DiagnosticsLogService.Write(
                "audio-activity-ui-signal",
                details: $"Groups={Groups.Count};Devices={snapshot.DevicePeaks.Count};Apps={snapshot.AppPeaks.Count};Peak={GetAudioPeak(snapshot):F3};GroupLevels={groupLevels}");
        }
    }

    private static bool HasAudioSignal(AudioLevelSnapshot snapshot) =>
        snapshot.DevicePeaks.Values.Any(value => value > 0.02f)
        || snapshot.AppPeaks.Values.Any(value => value > 0.02f);

    private static float GetAudioPeak(AudioLevelSnapshot snapshot) =>
        snapshot.DevicePeaks.Values
            .Concat(snapshot.AppPeaks.Values)
            .DefaultIfEmpty()
            .Max();

    internal void ApplyAudioLevels(AudioLevelSnapshot snapshot, TimeSpan elapsed)
    {
        foreach (var group in Groups)
        {
            group.ApplyAudioLevel(snapshot.DevicePeaks.GetValueOrDefault(group.DeviceId), elapsed);
            var deviceSilenced = group.IsMuted || group.MasterVolumePercent <= 0d;
            foreach (var app in group.Apps)
            {
                app.ApplyAudioLevel(snapshot.AppPeaks.GetValueOrDefault(app.StableId), elapsed, deviceSilenced);
            }
        }
    }

    private void ResetAudioLevels()
    {
        foreach (var group in Groups)
        {
            group.ResetAudioLevel();
            foreach (var app in group.Apps)
            {
                app.ResetAudioLevel();
            }
        }
    }

    public void Refresh(DateTimeOffset now)
    {
        if (_useLiveAudio)
        {
            ApplyLiveRefresh(CaptureLiveRefresh(now, includeUiDetails: _isPanelVisible));
            return;
        }

        var monitors = _monitorMapper.GetMonitors();
        IReadOnlyList<AudioDeviceInfo> devices;
        IReadOnlyList<AudioSessionInfo> sessions;
        RouteConfiguration configuration;
        Action<string, AppRouteMode> setMode;
        Action<string, string?> setManualDevice;
        Action<AppIdentity, float> setVolume;
        Action<AppIdentity, bool> setMuted;
        Action<string, float> setDeviceVolume;
        Action<string, bool> setDeviceMuted;
        Action<string, bool> setDeviceGroupExpanded;
        IReadOnlyDictionary<string, float> deviceVolumes;
        IReadOnlyDictionary<string, bool> deviceMutes;

        devices = RoutePrototypeState.GetDevices();
        sessions = [];
        configuration = RoutePrototypeState.CreateConfiguration(monitors);
        setMode = RoutePrototypeState.SetAppMode;
        setManualDevice = RoutePrototypeState.SetManualDevice;
        setVolume = (_, _) => { };
        setMuted = (_, _) => { };
        deviceVolumes = devices.ToDictionary(device => device.Id, _ => 1f, StringComparer.Ordinal);
        deviceMutes = devices.ToDictionary(device => device.Id, _ => false, StringComparer.Ordinal);
        setDeviceVolume = (_, _) => { };
        setDeviceMuted = (_, _) => { };
        setDeviceGroupExpanded = (_, _) => { };

        var defaultDevice = devices.FirstOrDefault(device => device.IsSystemDefault);
        ApplyDefaultOutputSnapshot(devices, defaultDevice?.Id, capturedAudioStateVersion: null);
        var windowStates = _monitorResolver.ResolveWindows(CreateWindowCandidates(configuration), monitors);
        var dominantMonitors = windowStates.ToDictionary(
            item => item.Key,
            item => item.Value.DominantMonitor,
            StringComparer.Ordinal);
        var states = _orchestrator
            .RefreshAsync(configuration, dominantMonitors, now, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        var groups = CreateGroups(
            configuration,
            states,
            devices,
            sessions,
            GetExistingRowsById(),
            deviceVolumes,
            deviceMutes,
            windowStates,
            setDeviceVolume,
            setDeviceMuted,
            setDeviceGroupExpanded,
            setMode,
            setManualDevice,
            setVolume,
            setMuted);

        ReconcileGroups(groups);
    }

    public void RefreshAfterUserChange()
    {
        if (_useLiveAudio && _dispatcherQueue is not null)
        {
            BeginBackgroundRefresh(DateTimeOffset.Now);
            return;
        }

        Refresh(DateTimeOffset.Now);
    }

    private void BeginBackgroundRefresh(DateTimeOffset now)
    {
        if (_disposed || Interlocked.Exchange(ref _refreshInProgress, 1) != 0)
        {
            return;
        }

        _ = CaptureAndApplyLiveRefreshAsync(now);
    }

    private async Task CaptureAndApplyLiveRefreshAsync(DateTimeOffset now)
    {
        // Capture the visibility decision once. Reading _isPanelVisible again from
        // the worker could turn a routing-only refresh into an apparent UI refresh
        // when the tray/media widget opens the panel halfway through the capture.
        var snapshotIncludesUiDetails = _isPanelVisible;
        try
        {
            var snapshot = await Task.Run(() => CaptureLiveRefresh(now, snapshotIncludesUiDetails)).ConfigureAwait(false);
            if (!ShouldApplyCapturedSnapshot(_isPanelVisible, snapshotIncludesUiDetails))
            {
                // A show request can race a routing-only capture. The show request
                // cannot start its own capture while _refreshInProgress is held, so
                // discard the incomplete snapshot and explicitly queue a full one.
                Volatile.Write(ref _refreshInProgress, 0);
                if (_isPanelVisible && !snapshotIncludesUiDetails)
                {
                    BeginBackgroundRefresh(DateTimeOffset.Now);
                }

                return;
            }

            if (_dispatcherQueue is null || !_dispatcherQueue.TryEnqueue(() =>
                {
                    try
                    {
                        if (!_disposed)
                        {
                            ApplyLiveRefresh(snapshot);
                        }
                    }
                    finally
                    {
                        Volatile.Write(ref _refreshInProgress, 0);
                    }
                }))
            {
                Volatile.Write(ref _refreshInProgress, 0);
            }
        }
        catch (Exception exception) when (
            exception is OperationCanceledException or NotSupportedException or COMException or InvalidOperationException)
        {
            Volatile.Write(ref _refreshInProgress, 0);
        }
        catch (Exception)
        {
            Volatile.Write(ref _refreshInProgress, 0);
        }
    }

    internal static bool ShouldApplyCapturedSnapshot(
        bool isPanelVisible,
        bool snapshotIncludesUiDetails) =>
        isPanelVisible && snapshotIncludesUiDetails;

    private LiveRefreshSnapshot CaptureLiveRefresh(DateTimeOffset now, bool includeUiDetails)
    {
        var monitors = _monitorMapper.GetMonitors();
        var devices = _audioRouter.GetOutputDevicesAsync(CancellationToken.None).GetAwaiter().GetResult();
        var sessions = ProductAudioSessionFilter.RemoveOwnedSessions(_audioRouter
            .GetSessionsAsync(CancellationToken.None, includeVolumeDetails: includeUiDetails)
            .GetAwaiter()
            .GetResult());
        var configuration = LiveRouteState.CreateConfiguration(devices, sessions, monitors, out var capturedRoutingStateVersion);
        var deviceVolumes = includeUiDetails
            ? CaptureDeviceVolumes(devices)
            : EmptyDeviceVolumes;
        var deviceMutes = includeUiDetails
            ? CaptureDeviceMutes(devices)
            : EmptyDeviceMutes;
        var candidates = CreateWindowCandidates(configuration, includeUiDetails);
        var windowStates = candidates.Count == 0
            ? new Dictionary<string, WindowMonitorResult>(StringComparer.Ordinal)
            : _monitorResolver.ResolveWindows(candidates, monitors);
        var dominantMonitors = windowStates.ToDictionary(
            item => item.Key,
            item => item.Value.DominantMonitor,
            StringComparer.Ordinal);
        var states = _orchestrator
            .RefreshAsync(configuration, dominantMonitors, now, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        var capturedAudioStateVersion = Volatile.Read(ref _audioStateVersion);

        return new LiveRefreshSnapshot(
            devices,
            sessions,
            configuration,
            states,
            deviceVolumes,
            deviceMutes,
            windowStates,
            capturedAudioStateVersion,
            capturedRoutingStateVersion);
    }

    private void ApplyLiveRefresh(LiveRefreshSnapshot snapshot)
    {
        if (!_isPanelVisible)
        {
            return;
        }

        if (snapshot.CapturedRoutingStateVersion < 0
            || snapshot.CapturedRoutingStateVersion != LiveRouteState.GetRoutingStateVersion())
        {
            return;
        }

        // Switching the Windows default endpoint can briefly expose no sessions.
        // Keep the current list until the endpoint transition has settled.
        var defaultDevice = snapshot.Devices.FirstOrDefault(device => device.IsSystemDefault);

        var deviceVolumes = snapshot.DeviceVolumes.ToDictionary(
            pair => pair.Key,
            pair => ResolvePendingVolume($"device:{pair.Key}", pair.Value, snapshot.CapturedAudioStateVersion),
            StringComparer.Ordinal);
        var deviceMutes = snapshot.DeviceMutes.ToDictionary(
            pair => pair.Key,
            pair => ResolvePendingMute($"device-mute:{pair.Key}", pair.Value, snapshot.CapturedAudioStateVersion),
            StringComparer.Ordinal);
        // A transient Core Audio read failure must not synthesize 100% / unmuted.
        // Keep the last value already displayed until a later capture succeeds.
        foreach (var currentGroup in Groups)
        {
            deviceVolumes.TryAdd(
                currentGroup.DeviceId,
                (float)(currentGroup.MasterVolumePercent / 100d));
            deviceMutes.TryAdd(currentGroup.DeviceId, currentGroup.IsMuted);
        }

        var sessions = snapshot.Sessions
            .Select(session => session with
            {
                Volume = ResolvePendingVolume(
                    $"app:{session.App.StableId}",
                    session.Volume,
                    snapshot.CapturedAudioStateVersion),
                IsMuted = ResolvePendingMute(
                    $"app-mute:{session.App.StableId}",
                    session.IsMuted,
                    snapshot.CapturedAudioStateVersion)
            })
            .ToArray();

        var groups = CreateGroups(
            snapshot.Configuration,
            snapshot.States,
            snapshot.Devices,
            sessions,
            GetExistingRowsById(),
            deviceVolumes,
            deviceMutes,
            snapshot.WindowStates,
            (deviceId, volume) => QueueAudioWrite(
                $"device:{deviceId}",
                volume,
                () => _audioRouter.SetOutputDeviceVolumeAsync(deviceId, volume, CancellationToken.None)),
            (deviceId, muted) => QueueAudioWrite(
                $"device-mute:{deviceId}",
                muted,
                () => _audioRouter.SetOutputDeviceMutedAsync(deviceId, muted, CancellationToken.None),
                delayMilliseconds: 0),
            LiveRouteState.SetDeviceGroupExpanded,
            LiveRouteState.SetAppMode,
            LiveRouteState.SetManualDevice,
            (app, volume) => QueueAudioWrite(
                $"app:{app.StableId}",
                volume,
                () => _audioRouter.SetAppVolumeAsync(app, volume, CancellationToken.None)),
            (app, muted) => QueueAudioWrite(
                $"app-mute:{app.StableId}",
                muted,
                () => _audioRouter.SetAppMutedAsync(app, muted, CancellationToken.None),
                delayMilliseconds: 0));

        var currentHasApps = Groups.SelectMany(group => group.Apps).Any();
        var nextHasApps = groups.SelectMany(group => group.Apps).Any();
        if (IsDefaultOutputTransitionActive()
            && currentHasApps
            && (!nextHasApps || snapshot.Sessions.Count == 0 || snapshot.Devices.Count == 0))
        {
            return;
        }

        ApplyDefaultOutputSnapshot(
            snapshot.Devices,
            defaultDevice?.Id,
            snapshot.CapturedAudioStateVersion);
        ReconcileGroups(groups);
        UpdateDefaultOutputTransition(defaultDevice?.Id, nextHasApps);
    }

    private sealed record LiveRefreshSnapshot(
        IReadOnlyList<AudioDeviceInfo> Devices,
        IReadOnlyList<AudioSessionInfo> Sessions,
        RouteConfiguration Configuration,
        IReadOnlyList<RuntimeRouteState> States,
        IReadOnlyDictionary<string, float> DeviceVolumes,
        IReadOnlyDictionary<string, bool> DeviceMutes,
        IReadOnlyDictionary<string, WindowMonitorResult> WindowStates,
        long CapturedAudioStateVersion,
        long CapturedRoutingStateVersion);

    private void ApplyDefaultOutputSnapshot(
        IReadOnlyList<AudioDeviceInfo> devices,
        string? actualDeviceId,
        long? capturedAudioStateVersion)
    {
        DefaultOutputDevices = devices.Where(device => device.IsAvailable).ToArray();

        var actualDevice = DefaultOutputDevices.FirstOrDefault(device =>
            string.Equals(device.Id, actualDeviceId, StringComparison.OrdinalIgnoreCase));
        DefaultDeviceText = actualDevice is null
            ? "默认输出：未检测到设备"
            : $"默认输出：{actualDevice.DisplayName}";

        var selectedDeviceId = capturedAudioStateVersion is { } version
            ? ResolvePendingDefaultOutput(actualDevice?.Id, version)
            : actualDevice?.Id;
        SetSelectedDefaultOutputDeviceId(selectedDeviceId);
        // ComboBox may clear SelectedValue while its ItemsSource is replaced.
        // Re-apply the value after the new device list is in place.
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedDefaultOutputDeviceId)));

    }

    private bool IsDefaultOutputTransitionActive()
    {
        return DateTimeOffset.UtcNow < _defaultOutputTransitionUntil
            && !string.IsNullOrWhiteSpace(_defaultOutputTransitionDeviceId);
    }

    private void UpdateDefaultOutputTransition(string? actualDeviceId, bool hasApps)
    {
        if (!IsDefaultOutputTransitionActive())
        {
            return;
        }

        if (hasApps
            && string.Equals(
                _defaultOutputTransitionDeviceId,
                actualDeviceId,
                StringComparison.OrdinalIgnoreCase))
        {
            _defaultOutputStableRefreshCount++;
            if (_defaultOutputStableRefreshCount >= 2)
            {
                _defaultOutputTransitionUntil = default;
                _defaultOutputTransitionDeviceId = null;
                _defaultOutputStableRefreshCount = 0;
            }
        }
        else
        {
            _defaultOutputStableRefreshCount = 0;
        }
    }

    private void SetSelectedDefaultOutputDeviceId(string? value)
    {
        var selectedDevice = DefaultOutputDevices.FirstOrDefault(device =>
            string.Equals(device.Id, value, StringComparison.OrdinalIgnoreCase));
        if (string.Equals(_selectedDefaultOutputDeviceId, value, StringComparison.OrdinalIgnoreCase)
            && ReferenceEquals(_selectedDefaultOutputDevice, selectedDevice))
        {
            return;
        }

        var idChanged = !string.Equals(
            _selectedDefaultOutputDeviceId,
            value,
            StringComparison.OrdinalIgnoreCase);
        _selectedDefaultOutputDeviceId = value;
        _selectedDefaultOutputDevice = selectedDevice;
        if (idChanged)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedDefaultOutputDeviceId)));
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedDefaultOutputDevice)));
    }

    private void QueueDefaultOutputWrite(string deviceId)
    {
        QueueAudioWrite(
            "default-output",
            deviceId,
            () => _audioRouter.SetDefaultOutputDeviceAsync(deviceId, CancellationToken.None));
    }

    private static IReadOnlyList<RouteDeviceGroupViewModel> CreateGroups(
        RouteConfiguration configuration,
        IReadOnlyList<RuntimeRouteState> states,
        IReadOnlyList<AudioDeviceInfo> devices,
        IReadOnlyList<AudioSessionInfo> sessions,
        IReadOnlyDictionary<string, RouteAppRowViewModel> existingRowsById,
        IReadOnlyDictionary<string, float> deviceVolumes,
        IReadOnlyDictionary<string, bool> deviceMutes,
        IReadOnlyDictionary<string, WindowMonitorResult> windowStates,
        Action<string, float> setDeviceVolume,
        Action<string, bool> setDeviceMuted,
        Action<string, bool> setDeviceGroupExpanded,
        Action<string, AppRouteMode> setMode,
        Action<string, string?> setManualDevice,
        Action<AppIdentity, float> setVolume,
        Action<AppIdentity, bool> setMuted)
    {
        var settingsById = configuration.Apps.ToDictionary(app => app.Identity.StableId, StringComparer.Ordinal);
        var sessionsById = sessions
            .GroupBy(session => session.App.StableId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var manualDeviceOptions = devices;
        var deviceGroups = DeviceGrouping.GroupByDevice(
            manualDeviceOptions,
            configuration.Apps,
            states);
        if (deviceGroups.Count == 0)
        {
            var defaultDevice = manualDeviceOptions.FirstOrDefault(device => device.IsSystemDefault)
                ?? manualDeviceOptions.FirstOrDefault();
            if (defaultDevice is not null)
            {
                deviceGroups = [new DeviceAppGroup(defaultDevice, [])];
            }
        }

        return deviceGroups
            .Select(group =>
            {
                var header = group.Device.IsSystemDefault
                    ? $"{group.Device.DisplayName}  系统默认"
                    : group.Device.DisplayName;
                var apps = group.Apps.Select(state =>
                {
                    var appIdentity = state.Identity;
                    var mode = settingsById.TryGetValue(state.Identity.StableId, out var settings)
                        ? settings.Mode
                        : AppRouteMode.FollowSystem;
                    var manualDeviceIndex = DeviceIdToIndex(manualDeviceOptions, settings?.ManualDeviceId);
                    var modeIndex = ModeToIndex(mode);
                    var session = sessionsById.GetValueOrDefault(state.Identity.StableId);
                    var volumePercent = (session?.Volume ?? 1f) * 100d;
                    var isMuted = session?.IsMuted ?? false;
                    var statusText = state.StatusText;
                    if (mode == AppRouteMode.Auto
                        && windowStates.TryGetValue(state.Identity.StableId, out var windowState)
                        && windowState.Status == MainWindowStatus.Minimized
                        && windowState.DominantMonitor is null)
                    {
                        statusText = "窗口已最小化";
                    }

                    if (existingRowsById.TryGetValue(state.Identity.StableId, out var existingRow))
                    {
                        existingRow.ApplySnapshot(
                            state.Identity.DisplayName,
                            state.Identity.ExecutablePath,
                            statusText,
                            manualDeviceIndex,
                            modeIndex,
                            manualDeviceOptions,
                            volumePercent,
                            isMuted);
                        return existingRow;
                    }

                    return new RouteAppRowViewModel(
                        state.Identity.StableId,
                        state.Identity.DisplayName,
                        statusText,
                        manualDeviceIndex,
                        modeIndex,
                        manualDeviceOptions,
                        index => setMode(appIdentity.StableId, IndexToMode(index)),
                        index => setManualDevice(
                            appIdentity.StableId,
                            IndexToDeviceId(manualDeviceOptions, index)),
                        volume => setVolume(appIdentity, (float)(volume / 100d)),
                        muted => setMuted(appIdentity, muted),
                        volumePercent,
                        isMuted,
                        appIdentity.ExecutablePath);
                });

                var masterVolumePercent = deviceVolumes.GetValueOrDefault(group.Device.Id, 1f) * 100d;
                var masterMuted = deviceMutes.GetValueOrDefault(group.Device.Id);
                var isExpanded = configuration.DeviceGroupExpansionStates is null
                    || !configuration.DeviceGroupExpansionStates.TryGetValue(
                        group.Device.Id,
                        out var savedExpansionState)
                    || savedExpansionState;
                return new RouteDeviceGroupViewModel(
                    group.Device.Id,
                    header,
                    apps,
                    masterVolumePercent,
                    masterMuted,
                    isExpanded,
                    volume => setDeviceVolume(group.Device.Id, (float)(volume / 100d)),
                    muted => setDeviceMuted(group.Device.Id, muted),
                    expanded => setDeviceGroupExpanded(group.Device.Id, expanded));
            })
            .ToArray();
    }

    private Dictionary<string, RouteAppRowViewModel> GetExistingRowsById()
    {
        return Groups
            .SelectMany(group => group.Apps)
            .ToDictionary(row => row.StableId, StringComparer.Ordinal);
    }

    private void ReconcileGroups(IReadOnlyList<RouteDeviceGroupViewModel> nextGroups)
    {
        for (var targetIndex = 0; targetIndex < nextGroups.Count; targetIndex++)
        {
            var nextGroup = nextGroups[targetIndex];
            var existingIndex = IndexOfGroup(nextGroup.DeviceId);

            if (existingIndex < 0)
            {
                Groups.Insert(targetIndex, nextGroup);
                continue;
            }

            var existingGroup = Groups[existingIndex];
            existingGroup.Header = nextGroup.Header;
            existingGroup.ApplySnapshot(nextGroup.MasterVolumePercent, nextGroup.IsMuted);
            existingGroup.ReplaceApps(nextGroup.Apps);

            if (existingIndex != targetIndex)
            {
                Groups.Move(existingIndex, targetIndex);
            }
        }

        while (Groups.Count > nextGroups.Count)
        {
            Groups.RemoveAt(Groups.Count - 1);
        }
    }

    private int IndexOfGroup(string deviceId)
    {
        for (var index = 0; index < Groups.Count; index++)
        {
            if (string.Equals(Groups[index].DeviceId, deviceId, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    internal static IReadOnlyList<WindowCandidate> CreateWindowCandidates(
        RouteConfiguration configuration, bool includeUiDetails = true)
    {
        var candidates = new List<WindowCandidate>();

        foreach (var settings in configuration.Apps)
        {
            // 隐藏时只有自动跟随需要窗口位置，手动和跟随系统仍由完整配置执行路由。
            if (!includeUiDetails && settings.Mode != AppRouteMode.Auto) continue;

            foreach (var process in FindProcesses(settings.Identity))
            {
                candidates.Add(new WindowCandidate(settings.Identity, process.Id));
                process.Dispose();
            }
        }

        return candidates;
    }

    private static IEnumerable<Process> FindProcesses(AppIdentity identity)
    {
        if (string.IsNullOrWhiteSpace(identity.ExecutablePath))
        {
            return [];
        }

        var processName = Path.GetFileNameWithoutExtension(identity.ExecutablePath);
        return string.IsNullOrWhiteSpace(processName)
            ? []
            : Process.GetProcessesByName(processName);
    }

    private static int ModeToIndex(AppRouteMode mode)
    {
        return mode switch
        {
            AppRouteMode.Manual => 1,
            AppRouteMode.Auto => 2,
            _ => 0
        };
    }

    private static AppRouteMode IndexToMode(int index)
    {
        return index switch
        {
            1 => AppRouteMode.Manual,
            2 => AppRouteMode.Auto,
            _ => AppRouteMode.FollowSystem
        };
    }

    private static int DeviceIdToIndex(IReadOnlyList<AudioDeviceInfo> devices, string? deviceId)
    {
        for (var index = 0; index < devices.Count; index++)
        {
            if (string.Equals(devices[index].Id, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return 0;
    }

    private static string? IndexToDeviceId(IReadOnlyList<AudioDeviceInfo> devices, int index)
    {
        return index >= 0 && index < devices.Count ? devices[index].Id : null;
    }

    private void QueueAudioWrite(
        string key,
        object desiredValue,
        Func<Task> operation,
        int delayMilliseconds = 16)
    {
        CancellationTokenSource cancellation;
        lock (_pendingVolumeWritesLock)
        {
            _pendingAudioStates[key] = new PendingAudioState(desiredValue, ++_audioStateVersion);
            if (_pendingVolumeWrites.Remove(key, out var previous))
            {
                previous.Cancel();
                previous.Dispose();
            }

            cancellation = new CancellationTokenSource();
            _pendingVolumeWrites[key] = cancellation;
        }

        _ = RunQueuedVolumeWriteAsync(key, operation, cancellation, delayMilliseconds);
    }

    private async Task RunQueuedVolumeWriteAsync(
        string key,
        Func<Task> operation,
        CancellationTokenSource cancellation,
        int delayMilliseconds)
    {
        var enteredGate = false;
        try
        {
            if (delayMilliseconds > 0)
            {
                await Task.Delay(delayMilliseconds, cancellation.Token).ConfigureAwait(false);
            }
            await _audioWriteGate.WaitAsync(cancellation.Token).ConfigureAwait(false);
            enteredGate = true;
            await operation().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (
            exception is NotSupportedException or COMException or InvalidOperationException)
        {
            ClearPendingAudioState(key, cancellation);
        }
        finally
        {
            if (enteredGate)
            {
                _audioWriteGate.Release();
            }

            lock (_pendingVolumeWritesLock)
            {
                if (_pendingVolumeWrites.TryGetValue(key, out var current)
                    && ReferenceEquals(current, cancellation))
                {
                    _pendingVolumeWrites.Remove(key);
                    cancellation.Dispose();
                }
            }
        }
    }

    private float ResolvePendingVolume(string key, float actualValue, long capturedVersion)
    {
        lock (_pendingVolumeWritesLock)
        {
            if (!_pendingAudioStates.TryGetValue(key, out var pending)
                || pending.DesiredValue is not float desiredValue)
            {
                return actualValue;
            }

            if (pending.Version <= capturedVersion
                && Math.Abs(actualValue - desiredValue) < 0.01f)
            {
                _pendingAudioStates.Remove(key);
                return actualValue;
            }

            return desiredValue;
        }
    }

    private bool ResolvePendingMute(string key, bool actualValue, long capturedVersion)
    {
        lock (_pendingVolumeWritesLock)
        {
            if (!_pendingAudioStates.TryGetValue(key, out var pending)
                || pending.DesiredValue is not bool desiredValue)
            {
                return actualValue;
            }

            if (pending.Version <= capturedVersion && actualValue == desiredValue)
            {
                _pendingAudioStates.Remove(key);
                return actualValue;
            }

            return desiredValue;
        }
    }

    private string? ResolvePendingDefaultOutput(string? actualValue, long capturedVersion)
    {
        lock (_pendingVolumeWritesLock)
        {
            if (!_pendingAudioStates.TryGetValue("default-output", out var pending)
                || pending.DesiredValue is not string desiredValue)
            {
                return actualValue;
            }

            if (pending.Version <= capturedVersion
                && string.Equals(actualValue, desiredValue, StringComparison.OrdinalIgnoreCase))
            {
                _pendingAudioStates.Remove("default-output");
                return actualValue;
            }

            return desiredValue;
        }
    }

    private void ClearPendingAudioState(string key, CancellationTokenSource cancellation)
    {
        lock (_pendingVolumeWritesLock)
        {
            if (_pendingVolumeWrites.TryGetValue(key, out var current)
                && ReferenceEquals(current, cancellation))
            {
                _pendingAudioStates.Remove(key);
            }
        }
    }

    private sealed record PendingAudioState(object DesiredValue, long Version);

    private IReadOnlyDictionary<string, float> CaptureDeviceVolumes(
        IReadOnlyList<AudioDeviceInfo> devices)
    {
        var volumes = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var device in devices)
        {
            var volume = TryGetDeviceVolume(() =>
                _audioRouter.GetOutputDeviceVolumeAsync(device.Id, CancellationToken.None));
            if (volume is { } value)
            {
                volumes[device.Id] = value;
            }
        }

        return volumes;
    }

    private IReadOnlyDictionary<string, bool> CaptureDeviceMutes(
        IReadOnlyList<AudioDeviceInfo> devices)
    {
        var mutes = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var device in devices)
        {
            var muted = TryGetDeviceMute(() =>
                _audioRouter.GetOutputDeviceMutedAsync(device.Id, CancellationToken.None));
            if (muted is { } value)
            {
                mutes[device.Id] = value;
            }
        }

        return mutes;
    }

    private static float? TryGetDeviceVolume(Func<Task<float>> operation)
    {
        try
        {
            return Math.Clamp(operation().GetAwaiter().GetResult(), 0f, 1f);
        }
        catch (Exception exception) when (
            exception is NotSupportedException or COMException or InvalidOperationException)
        {
            return null;
        }
    }

    private static bool? TryGetDeviceMute(Func<Task<bool>> operation)
    {
        try
        {
            return operation().GetAwaiter().GetResult();
        }
        catch (Exception exception) when (
            exception is NotSupportedException or COMException or InvalidOperationException)
        {
            return null;
        }
    }
}

public sealed class RouteDeviceGroupViewModel : INotifyPropertyChanged
{
    private const string SystemDefaultHeaderSuffix = "  系统默认";
    private string _header;
    private readonly Action<double> _masterVolumeChanged;
    private readonly Action<bool> _masterMuteChanged;
    private readonly Action<bool> _expansionStateChanged;
    private double _masterVolumePercent;
    private bool _isMuted;
    private bool _isExpanded;
    private readonly AudioLevelEnvelope _audioEnvelope = new();
    private double _audioLevel;

    public RouteDeviceGroupViewModel(
        string deviceId,
        string header,
        IEnumerable<RouteAppRowViewModel> apps,
        double masterVolumePercent,
        bool isMuted,
        bool isExpanded,
        Action<double> masterVolumeChanged,
        Action<bool> masterMuteChanged,
        Action<bool> expansionStateChanged)
    {
        DeviceId = deviceId;
        _header = header;
        Apps = new ObservableCollection<RouteAppRowViewModel>(apps);
        _masterVolumeChanged = masterVolumeChanged;
        _masterMuteChanged = masterMuteChanged;
        _expansionStateChanged = expansionStateChanged;
        _masterVolumePercent = NormalizeMasterVolumePercent(masterVolumePercent);
        _isMuted = isMuted;
        _isExpanded = isExpanded;
    }

    public string DeviceId { get; }

    public double AudioLevel => _audioLevel;

    internal void ApplyAudioLevel(float peak, TimeSpan elapsed)
    {
        SetAudioLevel(_audioEnvelope.Update(peak, elapsed, IsMuted || MasterVolumePercent <= 0d));
    }

    internal void ResetAudioLevel()
    {
        SetAudioLevel(_audioEnvelope.Reset());
    }

    private void SetAudioLevel(double value)
    {
        if (Math.Abs(_audioLevel - value) < 0.0001d && value != 0d)
        {
            return;
        }

        if (_audioLevel == value)
        {
            return;
        }

        _audioLevel = value;
        OnPropertyChanged(nameof(AudioLevel));
    }

    public string Header
    {
        get => _header;
        set
        {
            if (string.Equals(_header, value, StringComparison.Ordinal))
            {
                return;
            }

            _header = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DisplayHeader));
        }
    }

    public string DisplayHeader => Header.EndsWith(SystemDefaultHeaderSuffix, StringComparison.Ordinal)
        ? Header[..^SystemDefaultHeaderSuffix.Length]
        : Header;

    public ObservableCollection<RouteAppRowViewModel> Apps { get; set; }

    public bool HasApps => Apps.Count > 0;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
            {
                return;
            }

            _isExpanded = value;
            _expansionStateChanged(value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(AppsVisibility));
            OnPropertyChanged(nameof(ExpansionGlyph));
            OnPropertyChanged(nameof(ExpansionToolTip));
        }
    }

    public Visibility AppsVisibility => HasApps && IsExpanded
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility ExpansionButtonVisibility => HasApps
        ? Visibility.Visible
        : Visibility.Collapsed;

    public string ExpansionGlyph => IsExpanded ? "\uE70E" : "\uE70D";

    public string ExpansionToolTip => IsExpanded ? "收起分类" : "展开分类";

    public double MasterVolumePercent
    {
        get => _masterVolumePercent;
        set
        {
            var normalized = NormalizeMasterVolumePercent(value);
            if (Math.Abs(_masterVolumePercent - normalized) < 0.01d)
            {
                return;
            }

            _masterVolumePercent = normalized;
            if (normalized <= 0d)
            {
                ResetAudioLevel();
                foreach (var app in Apps)
                {
                    app.ResetAudioLevel();
                }
            }

            _masterVolumeChanged(normalized);
            OnPropertyChanged();
            OnPropertyChanged(nameof(MasterVolumeText));
            OnPropertyChanged(nameof(MasterVolumePercentText));
        }
    }

    public string MasterVolumeText => $"{Math.Round(MasterVolumePercent):0}";

    public string MasterVolumePercentText => $"{Math.Round(MasterVolumePercent):0}%";

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (_isMuted == value)
            {
                return;
            }

            _isMuted = value;
            if (value)
            {
                ResetAudioLevel();
            }

            _masterMuteChanged(value);
            foreach (var app in Apps)
            {
                app.IsMuted = value;
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(VolumeIconOpacity));
            OnPropertyChanged(nameof(MuteIconOpacity));
        }
    }

    public double VolumeIconOpacity => IsMuted ? 0d : 1d;

    public double MuteIconOpacity => IsMuted ? 1d : 0d;

    public void ApplySnapshot(double masterVolumePercent, bool isMuted)
    {
        if (isMuted || masterVolumePercent <= 0d)
        {
            ResetAudioLevel();
            foreach (var app in Apps)
            {
                app.ResetAudioLevel();
            }
        }

        var normalized = NormalizeMasterVolumePercent(masterVolumePercent);
        if (Math.Abs(_masterVolumePercent - normalized) >= 0.01d)
        {
            _masterVolumePercent = normalized;
            OnPropertyChanged(nameof(MasterVolumePercent));
            OnPropertyChanged(nameof(MasterVolumeText));
            OnPropertyChanged(nameof(MasterVolumePercentText));
        }

        if (_isMuted != isMuted)
        {
            _isMuted = isMuted;
            OnPropertyChanged(nameof(IsMuted));
            OnPropertyChanged(nameof(VolumeIconOpacity));
            OnPropertyChanged(nameof(MuteIconOpacity));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void ReplaceApps(IEnumerable<RouteAppRowViewModel> nextApps)
    {
        var nextArray = nextApps.ToArray();
        var previouslyHadApps = HasApps;

        for (var targetIndex = 0; targetIndex < nextArray.Length; targetIndex++)
        {
            var nextApp = nextArray[targetIndex];
            var existingIndex = IndexOfApp(nextApp.StableId);

            if (existingIndex < 0)
            {
                Apps.Insert(targetIndex, nextApp);
                continue;
            }

            if (existingIndex != targetIndex)
            {
                Apps.Move(existingIndex, targetIndex);
            }

            if (!ReferenceEquals(Apps[targetIndex], nextApp))
            {
                Apps[targetIndex] = nextApp;
            }
        }

        while (Apps.Count > nextArray.Length)
        {
            Apps.RemoveAt(Apps.Count - 1);
        }

        if (previouslyHadApps != HasApps)
        {
            OnPropertyChanged(nameof(HasApps));
            OnPropertyChanged(nameof(AppsVisibility));
            OnPropertyChanged(nameof(ExpansionButtonVisibility));
        }
    }

    private int IndexOfApp(string stableId)
    {
        for (var index = 0; index < Apps.Count; index++)
        {
            if (string.Equals(Apps[index].StableId, stableId, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private static double NormalizeMasterVolumePercent(double value)
    {
        return double.IsNaN(value) ? 100d : Math.Clamp(value, 0d, 100d);
    }
}

public sealed class RouteAppRowViewModel : INotifyPropertyChanged
{
    private static readonly IReadOnlyList<RouteModeOptionViewModel> CompactModeOptions =
    [
        new(1, "手动"),
        new(0, "默认"),
        new(2, "自动")
    ];

    private readonly Action<int> _modeChanged;
    private readonly Action<int> _manualDeviceChanged;
    private readonly Action<double> _volumeChanged;
    private readonly Action<bool> _mutedChanged;
    private string _displayName;
    private string? _executablePath;
    private ImageSource? _iconSource;
    private int _manualDeviceIndex;
    private int _modeIndex;
    private double _volumePercent;
    private bool _isMuted;
    private readonly AudioLevelEnvelope _audioEnvelope = new();
    private double _audioLevel;

    public RouteAppRowViewModel(
        string stableId,
        string displayName,
        string statusText,
        int manualDeviceIndex,
        int modeIndex,
        IReadOnlyList<AudioDeviceInfo> manualDeviceOptions,
        Action<int> modeChanged,
        Action<int> manualDeviceChanged)
        : this(
            stableId,
            displayName,
            statusText,
            manualDeviceIndex,
            modeIndex,
            manualDeviceOptions,
            modeChanged,
            manualDeviceChanged,
            _ => { },
            _ => { },
            100d,
            false)
    {
    }

    public RouteAppRowViewModel(
        string stableId,
        string displayName,
        string statusText,
        int manualDeviceIndex,
        int modeIndex,
        IReadOnlyList<AudioDeviceInfo> manualDeviceOptions,
        Action<int> modeChanged,
        Action<int> manualDeviceChanged,
        Action<double> volumeChanged,
        Action<bool> mutedChanged,
        double volumePercent,
        bool isMuted,
        string? executablePath = null)
    {
        StableId = stableId;
        _displayName = displayName;
        _executablePath = executablePath;
        StatusText = statusText;
        _manualDeviceIndex = manualDeviceIndex;
        _modeIndex = modeIndex;
        _volumePercent = NormalizeVolumePercent(volumePercent);
        _isMuted = isMuted;
        ManualDeviceOptions = manualDeviceOptions;
        _modeChanged = modeChanged;
        _manualDeviceChanged = manualDeviceChanged;
        _volumeChanged = volumeChanged;
        _mutedChanged = mutedChanged;
        BeginIconLoad();
    }

    public string StableId { get; }

    public double AudioLevel => _audioLevel;

    internal void ApplyAudioLevel(float peak, TimeSpan elapsed, bool deviceSilenced = false)
    {
        SetAudioLevel(_audioEnvelope.Update(peak, elapsed, deviceSilenced || IsMuted || VolumePercent <= 0d));
    }

    internal void ResetAudioLevel()
    {
        SetAudioLevel(_audioEnvelope.Reset());
    }

    private void SetAudioLevel(double value)
    {
        if (Math.Abs(_audioLevel - value) < 0.0001d && value != 0d)
        {
            return;
        }

        if (_audioLevel == value)
        {
            return;
        }

        _audioLevel = value;
        OnPropertyChanged(nameof(AudioLevel));
    }

    public string DisplayName => _displayName;

    public ImageSource? IconSource => _iconSource;

    public double IconOpacity => IconSource is null ? 0d : 1d;

    public double FallbackIconOpacity => IconSource is null ? 1d : 0d;

    public string StatusText { get; private set; }

    public IReadOnlyList<AudioDeviceInfo> ManualDeviceOptions { get; private set; }

    public IReadOnlyList<RouteModeOptionViewModel> ModeOptions => CompactModeOptions;

    public string ManualModeLabel => CompactModeOptions[0].Label;

    public string SystemModeLabel => CompactModeOptions[1].Label;

    public string AutoModeLabel => CompactModeOptions[2].Label;

    public double VolumePercent
    {
        get => _volumePercent;
        set
        {
            var normalized = NormalizeVolumePercent(value);
            if (Math.Abs(_volumePercent - normalized) < 0.01d)
            {
                return;
            }

            _volumePercent = normalized;
            if (normalized <= 0d)
            {
                ResetAudioLevel();
            }

            _volumeChanged(normalized);
            OnPropertyChanged();
            OnPropertyChanged(nameof(VolumePercentText));
        }
    }

    public string VolumePercentText => $"{Math.Round(VolumePercent):0}%";

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (_isMuted == value)
            {
                return;
            }

            _isMuted = value;
            if (value)
            {
                ResetAudioLevel();
            }

            _mutedChanged(value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(VolumeIconOpacity));
            OnPropertyChanged(nameof(MuteIconOpacity));
        }
    }

    public double VolumeIconOpacity => IsMuted ? 0d : 1d;

    public double MuteIconOpacity => IsMuted ? 1d : 0d;

    public int ManualDeviceIndex
    {
        get => _manualDeviceIndex;
        set
        {
            if (_manualDeviceIndex == value)
            {
                return;
            }

            _manualDeviceIndex = value;
            _manualDeviceChanged(value);
            OnPropertyChanged();
        }
    }

    public bool IsManualDeviceSelectorEnabled => _modeIndex == 1;

    public bool IsManualMode
    {
        get => _modeIndex == 1;
        set
        {
            if (value)
            {
                ModeIndex = 1;
            }
        }
    }

    public bool IsSystemMode
    {
        get => _modeIndex == 0;
        set
        {
            if (value)
            {
                ModeIndex = 0;
            }
        }
    }

    public bool IsAutoMode
    {
        get => _modeIndex == 2;
        set
        {
            if (value)
            {
                ModeIndex = 2;
            }
        }
    }

    public int ModeIndex
    {
        get => _modeIndex;
        set
        {
            if (_modeIndex == value)
            {
                return;
            }

            _modeIndex = value;
            _modeChanged(value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsManualDeviceSelectorEnabled));
            OnPropertyChanged(nameof(IsManualMode));
            OnPropertyChanged(nameof(IsSystemMode));
            OnPropertyChanged(nameof(IsAutoMode));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void ApplySnapshot(
        string displayName,
        string? executablePath,
        string statusText,
        int manualDeviceIndex,
        int modeIndex,
        IReadOnlyList<AudioDeviceInfo> manualDeviceOptions,
        double volumePercent,
        bool isMuted)
    {
        if (!string.Equals(_displayName, displayName, StringComparison.Ordinal))
        {
            _displayName = displayName;
            OnPropertyChanged(nameof(DisplayName));
        }

        if (!string.Equals(_executablePath, executablePath, StringComparison.OrdinalIgnoreCase))
        {
            _executablePath = executablePath;
            _iconSource = null;
            OnPropertyChanged(nameof(IconSource));
            OnPropertyChanged(nameof(IconOpacity));
            OnPropertyChanged(nameof(FallbackIconOpacity));
            BeginIconLoad();
        }

        if (!string.Equals(StatusText, statusText, StringComparison.Ordinal))
        {
            StatusText = statusText;
            OnPropertyChanged(nameof(StatusText));
        }

        if (_manualDeviceIndex != manualDeviceIndex)
        {
            _manualDeviceIndex = manualDeviceIndex;
            OnPropertyChanged(nameof(ManualDeviceIndex));
        }

        if (_modeIndex != modeIndex)
        {
            _modeIndex = modeIndex;
            OnPropertyChanged(nameof(ModeIndex));
            OnPropertyChanged(nameof(IsManualDeviceSelectorEnabled));
            OnPropertyChanged(nameof(IsManualMode));
            OnPropertyChanged(nameof(IsSystemMode));
            OnPropertyChanged(nameof(IsAutoMode));
        }

        if (!ManualDeviceOptions.Select(device => device.Id).SequenceEqual(
                manualDeviceOptions.Select(device => device.Id),
                StringComparer.OrdinalIgnoreCase))
        {
            ManualDeviceOptions = manualDeviceOptions;
            OnPropertyChanged(nameof(ManualDeviceOptions));
        }

        if (isMuted || volumePercent <= 0d)
        {
            ResetAudioLevel();
        }

        var normalizedVolume = NormalizeVolumePercent(volumePercent);
        if (Math.Abs(_volumePercent - normalizedVolume) >= 0.01d)
        {
            _volumePercent = normalizedVolume;
            OnPropertyChanged(nameof(VolumePercent));
            OnPropertyChanged(nameof(VolumePercentText));
        }

        if (_isMuted != isMuted)
        {
            _isMuted = isMuted;
            OnPropertyChanged(nameof(IsMuted));
            OnPropertyChanged(nameof(VolumeIconOpacity));
            OnPropertyChanged(nameof(MuteIconOpacity));
        }
    }

    private static double NormalizeVolumePercent(double value)
    {
        return double.IsNaN(value) ? 0d : Math.Clamp(value, 0d, 100d);
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private void BeginIconLoad()
    {
        if (string.IsNullOrWhiteSpace(_executablePath))
        {
            return;
        }

        _ = LoadIconAsync(_executablePath);
    }

    private async Task LoadIconAsync(string executablePath)
    {
        var icon = await ApplicationIconService.LoadAsync(executablePath);
        if (!string.Equals(_executablePath, executablePath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _iconSource = icon;
        OnPropertyChanged(nameof(IconSource));
        OnPropertyChanged(nameof(IconOpacity));
        OnPropertyChanged(nameof(FallbackIconOpacity));
    }
}

public sealed record RouteModeOptionViewModel(int Index, string Label);
