using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AFMedia.Adapters;
using AFMedia.Components.BuiltIn.Audio;
using AFMedia.Interop;
using AFMedia.Models;
using AFMedia.Services;
using Loc = AFMedia.Services.Localization;

namespace AFMedia;

/// <summary>
/// 协调输出设备、应用音量和频谱控件；系统调用与设备枚举由音频服务负责。
/// Coordinates output-device, application-volume, and spectrum controls while audio services own system access.
/// </summary>
public partial class MainWindow
{
    private const int VolumeWheelStepPercent = 2;
    private const int AudioMonitorIntervalMilliseconds = 50;
    private const int SpectrumSourceRetryMilliseconds = 1_500;
    private const int SpectrumProcessHealthCheckMilliseconds = 1_000;

    private readonly AudioDeviceService _audioDeviceService = new(WpfStringLocalizer.Instance);
    private readonly ApplicationVolumeService _applicationVolumeService = new(WpfStringLocalizer.Instance);
    private readonly DispatcherTimer _audioMonitorTimer;
    private readonly DispatcherTimer _outputDeviceApplyTimer;
    private readonly DispatcherTimer _inputDeviceApplyTimer;
    private readonly DispatcherTimer _inputDeviceStatusHideTimer;
    private readonly DispatcherTimer _volumeApplyTimer;
    private AudioPopupCoordinator _audioPopupCoordinator = null!;
    private IReadOnlyList<AudioDeviceOption> _outputDevices = [];
    private IReadOnlyList<AudioDeviceOption> _inputDevices = [];
    private AudioMonitorService? _audioMonitorService;
    private bool _audioMonitorReadyLogged;
    private bool _audioMonitorSignalLogged;
    // 输出设备滚轮先预览候选项，停止输入一秒后再真正切换。
    // Output-device wheel input previews a candidate, then applies it after one idle second.
    private string? _pendingOutputDeviceId;
    private int _pendingOutputDeviceWheelSteps;
    private string? _pendingInputDeviceId;
    private int _pendingInputDeviceWheelSteps;
    private ApplicationVolumeSnapshot? _currentApplicationVolume;
    // 组件图标气泡：当前输出设备名（惰性拉取，失败按 30s 退避重试）。
    // Component icon bubbles: current output device name (lazy fetch, 30s backoff on failure).
    private string? _componentOutputDeviceName;
    private bool _componentOutputDeviceNameRequested;
    private long _componentOutputDeviceNameRetryAfterTick;
    private string? _componentInputDeviceName;
    private bool _componentInputDeviceNameRequested;
    private long _componentInputDeviceNameRetryAfterTick;
    // 合并快速音量输入，持续写入最新目标，不等待整个拖动手势结束。
    // Coalesce rapid input and keep applying its latest target during the gesture.
    private int? _pendingVolumePercent;
    private int _pendingVolumeWheelSteps;
    // 来源切换时递增版本号，丢弃旧进程匹配查询的迟到结果。
    // Increment on source changes so stale process-matching results are ignored.
    private int _volumeRefreshVersion;
    private string? _lastVolumeSourceId;
    private string? _spectrumSourceId;
    private string? _spectrumSourceName;
    private int _spectrumSourceRequestVersion;
    private uint? _spectrumTargetProcessId;
    private long _nextSpectrumSourceResolutionTick;
    private Task? _spectrumSourceResolutionTask;
    private bool _isUpdatingVolumeSlider;
    private bool _isDraggingVolumeSlider;
    private bool _isApplyingVolume;
    private bool _isProcessingOutputDeviceWheel;
    private bool _isProcessingVolumeWheel;
    private bool _outputDeviceWheelUsesCompactStatus;
    private bool _isProcessingInputDeviceWheel;
    private bool _inputDeviceWheelUsesCompactStatus;
    private bool _showingInputDeviceHoverStatus;
    private bool _volumeWheelUsesCompactStatus;
    private bool _showingVolumeHoverStatus;
    private readonly float[] _audioSpectrum = new float[AudioMonitorService.BandCount];
    private readonly float[] _smoothedAudioSpectrum = new float[AudioMonitorService.BandCount];
    private Border[] _audioBars = null!;

    private void ApplyOutputDeviceSettings()
    {
        var enabled = _metricSettings.OutputDeviceSwitcherEnabled;
        OutputDeviceHost.Visibility = enabled
            ? Visibility.Visible
            : Visibility.Collapsed;
        VerticalOutputDeviceHost.Visibility = OutputDeviceHost.Visibility;
        UpdatePlayerWidth(_metricSettings.SelectedCount > 0);
        if (enabled)
        {
            return;
        }

        _audioPopupCoordinator.CloseOutputDevicePopups();
        _outputDeviceApplyTimer.Stop();
        _pendingOutputDeviceId = null;
        _pendingOutputDeviceWheelSteps = 0;
        _outputDeviceWheelUsesCompactStatus = false;
        _outputDevices = [];
        OutputDeviceList.ItemsSource = null;
    }

    private void ApplyVolumeControlSettings()
    {
        var enabled = _metricSettings.VolumeControlEnabled;
        VolumeControlHost.Visibility = enabled
            ? Visibility.Visible
            : Visibility.Collapsed;
        VerticalVolumeControlHost.Visibility = VolumeControlHost.Visibility;
        UpdatePlayerWidth(_metricSettings.SelectedCount > 0);
        if (enabled)
        {
            _ = RefreshCurrentMediaVolumeAsync(
                _mediaSessionService.SelectedSourceId,
                _mediaSessionService.SelectedSourceName);
            return;
        }

        _audioPopupCoordinator.CloseVolumePopups();
        _volumeApplyTimer.Stop();
        _audioPopupCoordinator.StopVolumeInteractionClose();
        _pendingVolumePercent = null;
        _pendingVolumeWheelSteps = 0;
        _volumeWheelUsesCompactStatus = false;
        _currentApplicationVolume = null;
    }

    private void ApplyAudioMonitorSettings()
    {
        DiagnosticsLogService.Write(
            "audio-spectrum-monitor",
            details: $"Enabled={_metricSettings.AudioMonitorEnabled};Expanded={_isExpanded};Vertical={_isVerticalLayout}");
        if (_metricSettings.AudioMonitorEnabled)
        {
            var monitorServiceRecreated = _audioMonitorService is null;
            _audioMonitorService ??= new AudioMonitorService();
            UpdateSpectrumCaptureSource(
                _mediaSessionService.SelectedSourceId,
                _mediaSessionService.SelectedSourceName,
                monitorServiceRecreated);
            // A new layout/environment session should emit fresh diagnostics and
            // must not inherit the previous capture session's one-shot state.
            _audioMonitorReadyLogged = false;
            _audioMonitorSignalLogged = false;
            if (!_audioMonitorTimer.IsEnabled)
            {
                _audioMonitorTimer.Start();
            }
        }
        else
        {
            Interlocked.Increment(ref _spectrumSourceRequestVersion);
            _spectrumSourceId = null;
            _spectrumSourceName = null;
            _spectrumTargetProcessId = null;
            _nextSpectrumSourceResolutionTick = 0;
            _audioMonitorTimer.Stop();
            _audioMonitorService?.Dispose();
            _audioMonitorService = null;
            _audioMonitorReadyLogged = false;
            _audioMonitorSignalLogged = false;
            Array.Clear(_audioSpectrum);
            Array.Clear(_smoothedAudioSpectrum);
            SetAudioBarHeights();
        }

        AudioVisualizerHost.Visibility = _metricSettings.AudioMonitorEnabled && !_isExpanded
            ? Visibility.Visible
            : Visibility.Collapsed;
        SetExpanded(_isExpanded, animate: false);
    }

    private void UpdateSpectrumCaptureSource(
        string? sourceId,
        string? sourceName,
        bool monitorServiceRecreated = false)
    {
        var sourceChanged =
            !string.Equals(_spectrumSourceId, sourceId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(_spectrumSourceName, sourceName, StringComparison.OrdinalIgnoreCase);
        if (!_metricSettings.AudioMonitorEnabled || _audioMonitorService is null ||
            !SpectrumSourceResolutionPolicy.ShouldResolveSource(sourceChanged, monitorServiceRecreated))
        {
            return;
        }

        _spectrumSourceId = sourceId;
        _spectrumSourceName = sourceName;
        _spectrumTargetProcessId = null;
        _nextSpectrumSourceResolutionTick = 0;
        var requestVersion = Interlocked.Increment(ref _spectrumSourceRequestVersion);
        _audioMonitorService.SetTargetProcessId(null);
        Array.Clear(_audioSpectrum);
        Array.Clear(_smoothedAudioSpectrum);
        SetAudioBarHeights();

        if (string.IsNullOrWhiteSpace(sourceId) && string.IsNullOrWhiteSpace(sourceName))
        {
            DiagnosticsLogService.Write("audio-spectrum-source-unavailable", details: "Reason=no-current-media-source");
            return;
        }

        StartSpectrumSourceResolution(sourceId, sourceName, requestVersion);
    }

    private void StartSpectrumSourceResolution(string? sourceId, string? sourceName, int requestVersion)
    {
        var nowTick = Environment.TickCount64;
        var resolutionInProgress = _spectrumSourceResolutionTask is { IsCompleted: false };
        if (!SpectrumSourceResolutionPolicy.ShouldStartResolution(
                resolutionInProgress,
                nowTick,
                _nextSpectrumSourceResolutionTick))
        {
            return;
        }

        _nextSpectrumSourceResolutionTick = nowTick + SpectrumSourceRetryMilliseconds;
        _spectrumSourceResolutionTask =
            ResolveSpectrumProcessAsync(sourceId, sourceName, requestVersion);
    }

    private async Task ResolveSpectrumProcessAsync(
        string? sourceId,
        string? sourceName,
        int requestVersion)
    {
        uint? processId;
        try
        {
            processId = await Task.Run(() =>
                _applicationVolumeService.GetCurrentMediaProcessId(sourceId, sourceName));
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("audio-spectrum-source-resolution", exception);
            return;
        }

        if (Dispatcher.HasShutdownStarted)
        {
            return;
        }

        await Dispatcher.InvokeAsync(() =>
        {
            if (requestVersion != Volatile.Read(ref _spectrumSourceRequestVersion) ||
                !_metricSettings.AudioMonitorEnabled ||
                _audioMonitorService is null)
            {
                return;
            }

            _audioMonitorService.SetTargetProcessId(processId);
            _spectrumTargetProcessId = processId;
            _nextSpectrumSourceResolutionTick = Environment.TickCount64 +
                (processId is null
                    ? SpectrumSourceRetryMilliseconds
                    : SpectrumProcessHealthCheckMilliseconds);
            DiagnosticsLogService.Write(
                processId is null
                    ? "audio-spectrum-source-unmatched"
                    : "audio-spectrum-source-matched",
                details: processId is null
                    ? $"Source={sourceName ?? sourceId}"
                    : $"Source={sourceName ?? sourceId};ProcessId={processId}");
        });
    }

    private void OnAudioMonitorTimerTick(object? sender, EventArgs e)
    {
        if (!_metricSettings.AudioMonitorEnabled || _audioMonitorService is null)
        {
            return;
        }

        RetrySpectrumSourceResolutionWhenNeeded();

        var captureReady = _audioMonitorService.GetSpectrum(_audioSpectrum);
        if (captureReady && !_audioMonitorReadyLogged)
        {
            _audioMonitorReadyLogged = true;
            DiagnosticsLogService.Write("audio-spectrum-ready");
        }

        if (!_audioMonitorSignalLogged)
        {
            var peak = _audioSpectrum.Max();
            if (peak > 0.02f)
            {
                _audioMonitorSignalLogged = true;
                DiagnosticsLogService.Write("audio-spectrum-signal", details: $"Peak={peak:F3}");
            }
        }

        if (!_isExpanded)
        {
            SetAudioBarHeights();
        }
        else
        {
            // The layout surface owns the expanded spectrum component, so keep
            // pushing samples even when the legacy compact visualizer is hidden.
            ComponentSurface_OnSpectrumChanged(_audioSpectrum);
        }
    }

    private void RetrySpectrumSourceResolutionWhenNeeded()
    {
        if (string.IsNullOrWhiteSpace(_spectrumSourceId) &&
            string.IsNullOrWhiteSpace(_spectrumSourceName))
        {
            return;
        }

        var now = Environment.TickCount64;
        if (now < _nextSpectrumSourceResolutionTick)
        {
            return;
        }

        var targetProcessIsAlive = IsSpectrumTargetProcessAlive(_spectrumTargetProcessId);
        if (_spectrumTargetProcessId is not null && targetProcessIsAlive)
        {
            _nextSpectrumSourceResolutionTick = now + SpectrumProcessHealthCheckMilliseconds;
            return;
        }

        if (!SpectrumSourceResolutionPolicy.ShouldRetry(
                _spectrumTargetProcessId,
                targetProcessIsAlive,
                now,
                _nextSpectrumSourceResolutionTick))
        {
            return;
        }

        if (_spectrumTargetProcessId is uint exitedProcessId)
        {
            DiagnosticsLogService.Write(
                "audio-spectrum-source-process-exited",
                details: $"ProcessId={exitedProcessId}");
            _spectrumTargetProcessId = null;
            _audioMonitorService?.SetTargetProcessId(null);
            Array.Clear(_audioSpectrum);
            Array.Clear(_smoothedAudioSpectrum);
            SetAudioBarHeights();
        }

        StartSpectrumSourceResolution(
            _spectrumSourceId,
            _spectrumSourceName,
            Volatile.Read(ref _spectrumSourceRequestVersion));
    }

    private static bool IsSpectrumTargetProcessAlive(uint? processId)
    {
        if (processId is not uint value || value > int.MaxValue)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById((int)value);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // An access failure does not prove the process has exited.
            return true;
        }
    }

    private void SetAudioBarHeights()
    {
        for (var index = 0; index < _audioBars.Length; index++)
        {
            var target = SpectrumDefinition.GetBandPeak(_audioSpectrum, index, _audioBars.Length);
            var current = _smoothedAudioSpectrum[index];
            var response = target > current ? 0.72f : 0.18f;
            current += (target - current) * response;
            if (current < 0.008f)
            {
                current = 0;
            }

            _smoothedAudioSpectrum[index] = current;
            _audioBars[index].Height = Math.Clamp(3 + Math.Sqrt(current) * 32, 3, 35);
        }

        ComponentSurface_OnSpectrumChanged(_audioSpectrum);
    }

    private async Task RefreshOutputDevicesAsync(string? preferredId = null)
    {
        try
        {
            var devices = await _audioDeviceService.GetRenderDevicesAsync()
                .WaitAsync(TimeSpan.FromSeconds(2));
            _outputDevices = devices;
            OutputDeviceList.ItemsSource = devices;

            var selected = devices.FirstOrDefault(device =>
                    !string.IsNullOrWhiteSpace(preferredId) &&
                    string.Equals(device.Id, preferredId, StringComparison.OrdinalIgnoreCase)) ??
                devices.FirstOrDefault(device => device.IsDefault) ??
                devices.FirstOrDefault();
            OutputDeviceList.SelectedItem = selected;

        var current = devices.FirstOrDefault(device => device.IsDefault) ?? selected;
        OutputDeviceCurrentText.Text = current?.DisplayName ?? Loc.Get("Main.Device.NotFound");
        // 顺带刷新组件气泡用的设备名（此处已拿到设备列表，无需额外枚举）。
        // Also refresh the component-bubble device name (the device list is already at hand).
        _componentOutputDeviceName = current?.DisplayName;
        _componentOutputDeviceNameRequested = true;
        PushComponentAudioTooltips();
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("output-device-refresh", exception);
            _outputDevices = [];
            OutputDeviceList.ItemsSource = null;
            OutputDeviceCurrentText.Text = Loc.Get("Main.Device.ReadFailed");
        }
    }

    private void OutputDeviceHost_OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (_pendingOutputDeviceId is null)
        {
            OutputDeviceStatusPopup.IsOpen = false;
        }
    }

    internal NativeMethods.Rect? GetSoundViewOpenBounds()
    {
        if (_windowHandle == nint.Zero ||
            Visibility != Visibility.Visible ||
            !_hasPresented ||
            Opacity <= 0.01 ||
            !NativeMethods.GetWindowRect(_windowHandle, out var bounds) ||
            bounds.Width <= 0 ||
            bounds.Height <= 0)
        {
            return null;
        }

        return bounds;
    }

    private async void OutputDeviceButton_OnClick(object sender, RoutedEventArgs e)
    {
        if ((Application.Current as App) is { IsSoundViewManaged: true } app)
        {
            OutputDeviceStatusPopup.IsOpen = false;
            OutputDevicePopup.IsOpen = false;
            app.RequestSoundViewOpen();
            return;
        }

        if (!_metricSettings.OutputDeviceSwitcherEnabled &&
            sender is not FrameworkElement { Tag: MediaCommandKind.SelectOutputDevice })
        {
            return;
        }

        OutputDeviceStatusPopup.IsOpen = false;
        if (_audioPopupCoordinator.IsOutputDeviceOpen)
        {
            OutputDevicePopup.IsOpen = false;
            return;
        }

        await RefreshOutputDevicesAsync(_pendingOutputDeviceId);
        if (_outputDevices.Count > 0)
        {
            OutputDevicePopup.IsOpen = true;
        }
    }

    private async void OutputDeviceList_OnPreviewMouseLeftButtonUp(
        object sender,
        MouseButtonEventArgs e)
    {
        var container = ItemsControl.ContainerFromElement(
            OutputDeviceList,
            e.OriginalSource as DependencyObject) as ListBoxItem;
        if (container?.DataContext is not AudioDeviceOption device)
        {
            return;
        }

        e.Handled = true;
        _outputDeviceApplyTimer.Stop();
        OutputDeviceStatusPopup.IsOpen = false;
        _pendingOutputDeviceId = null;
        _pendingOutputDeviceWheelSteps = 0;
        _outputDeviceWheelUsesCompactStatus = false;
        OutputDeviceList.SelectedItem = device;
        if (await SwitchOutputDeviceAsync(device))
        {
            OutputDevicePopup.IsOpen = false;
        }
    }

    private void OutputDevicePopup_OnPreviewMouseWheel(
        object sender,
        MouseWheelEventArgs e)
    {
        e.Handled = true;
        QueueOutputDeviceFromWheel(e.Delta, useCompactStatus: false);
    }

    private static T? FindVisualDescendant<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
            {
                return match;
            }

            if (FindVisualDescendant<T>(child) is { } descendant)
            {
                return descendant;
            }
        }

        return null;
    }

    private static T? FindVisualAncestor<T>(DependencyObject? child)
        where T : DependencyObject
    {
        while (child is not null)
        {
            if (child is T match)
            {
                return match;
            }

            child = VisualTreeHelper.GetParent(child);
        }

        return null;
    }

    private void OutputDeviceHost_OnPreviewMouseWheel(
        object sender,
        MouseWheelEventArgs e)
    {
        e.Handled = true;
        QueueOutputDeviceFromWheel(e.Delta, useCompactStatus: true);
    }

    private void QueueOutputDeviceFromWheel(int delta, bool useCompactStatus)
    {
        if (!_metricSettings.OutputDeviceSwitcherEnabled || delta == 0)
        {
            return;
        }

        _outputDeviceWheelUsesCompactStatus = useCompactStatus;
        var stepCount = WheelInput.GetStepCount(delta);
        _pendingOutputDeviceWheelSteps += delta > 0 ? -stepCount : stepCount;
        _ = ProcessOutputDeviceWheelAsync();
    }

    private async Task ProcessOutputDeviceWheelAsync()
    {
        if (_isProcessingOutputDeviceWheel)
        {
            return;
        }

        _isProcessingOutputDeviceWheel = true;
        try
        {
            if (_outputDevices.Count == 0)
            {
                await RefreshOutputDevicesAsync();
            }

            if (!_metricSettings.OutputDeviceSwitcherEnabled ||
                _outputDevices.Count == 0)
            {
                _pendingOutputDeviceWheelSteps = 0;
                if (_outputDeviceWheelUsesCompactStatus)
                {
                    OutputDeviceStatusText.Text = Loc.Get("Main.Device.NoDevices");
                    OutputDeviceStatusPopup.IsOpen = true;
                    _outputDeviceApplyTimer.Stop();
                    _outputDeviceApplyTimer.Start();
                }

                return;
            }

            while (_pendingOutputDeviceWheelSteps != 0)
            {
                var wheelSteps = _pendingOutputDeviceWheelSteps;
                _pendingOutputDeviceWheelSteps = 0;
                var currentIndex = -1;
                if (!string.IsNullOrWhiteSpace(_pendingOutputDeviceId))
                {
                    currentIndex = FindOutputDeviceIndex(_pendingOutputDeviceId);
                }

                if (currentIndex < 0)
                {
                    currentIndex = _outputDevices
                        .Select((device, index) => (device, index))
                        .Where(pair => pair.device.IsDefault)
                        .Select(pair => pair.index)
                        .DefaultIfEmpty(0)
                        .First();
                }

                var nextIndex = WheelInput.MoveCircular(
                    currentIndex,
                    wheelSteps,
                    _outputDevices.Count);

                var nextDevice = _outputDevices[nextIndex];
                _pendingOutputDeviceId = nextDevice.Id;
                OutputDeviceList.SelectedItem = nextDevice;
                OutputDeviceCurrentText.Text = nextDevice.DisplayName;
                if (_outputDeviceWheelUsesCompactStatus)
                {
                    OutputDeviceStatusText.Text = Loc.Get("Main.Device.OutputFormat", nextDevice.DisplayName);
                    OutputDeviceStatusPopup.IsOpen = true;
                    OutputDevicePopup.IsOpen = false;
                }
                else
                {
                    OutputDeviceStatusPopup.IsOpen = false;
                    OutputDevicePopup.IsOpen = true;
                    OutputDeviceList.ScrollIntoView(nextDevice);
                }

                _outputDeviceApplyTimer.Stop();
                _outputDeviceApplyTimer.Start();
            }
        }
        finally
        {
            _isProcessingOutputDeviceWheel = false;
            if (_pendingOutputDeviceWheelSteps != 0 &&
                _metricSettings.OutputDeviceSwitcherEnabled)
            {
                _ = ProcessOutputDeviceWheelAsync();
            }
        }
    }

    private int FindOutputDeviceIndex(string deviceId)
    {
        for (var index = 0; index < _outputDevices.Count; index++)
        {
            if (string.Equals(
                    _outputDevices[index].Id,
                    deviceId,
                    StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }

    private async void OnOutputDeviceApplyTimerTick(object? sender, EventArgs e)
    {
        _outputDeviceApplyTimer.Stop();
        OutputDevicePopup.IsOpen = false;
        OutputDeviceStatusPopup.IsOpen = false;
        _outputDeviceWheelUsesCompactStatus = false;
        var deviceId = _pendingOutputDeviceId;
        _pendingOutputDeviceId = null;
        var device = _outputDevices.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, deviceId, StringComparison.OrdinalIgnoreCase));
        if (device is not null)
        {
            await SwitchOutputDeviceAsync(device);
        }
    }

    private async Task<bool> SwitchOutputDeviceAsync(AudioDeviceOption device)
    {
        try
        {
            await Task.Run(() => _audioDeviceService.SetDefaultRenderDevice(device.PolicyId))
                .WaitAsync(TimeSpan.FromSeconds(3));
            await Task.Delay(180);
            if (_metricSettings.AudioMonitorEnabled)
            {
                _audioMonitorService?.Dispose();
                _audioMonitorService = null;
                ApplyAudioMonitorSettings();
            }

            await RefreshOutputDevicesAsync(device.Id);
            return true;
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write(
                "output-device-switch",
                exception,
                $"Device={device.DisplayName};Id={device.Id}");
            OutputDeviceCurrentText.Text = Loc.Get("Main.Device.SwitchFailed");
            OutputDeviceStatusText.Text = Loc.Get("Main.Device.SwitchFailedFormat", exception.Message);
            OutputDeviceStatusPopup.IsOpen = true;
            _outputDeviceApplyTimer.Stop();
            _outputDeviceApplyTimer.Start();
            return false;
        }
    }

    private void AudioControlPopup_OnOpened(object? sender, EventArgs e)
    {
        UpdateMouseHookState();
    }

    private void OutputDevicePopup_OnClosed(object? sender, EventArgs e)
    {
        UpdateMouseHookState();
        ScheduleCollapse();
    }
    private void ApplyInputDeviceSettings()
    {
        if (_metricSettings.InputDeviceSwitcherEnabled)
        {
            _ = RefreshInputDevicesAsync(_pendingInputDeviceId);
            return;
        }

        _audioPopupCoordinator.CloseInputDevicePopups();
        _inputDeviceApplyTimer.Stop();
        _inputDeviceStatusHideTimer.Stop();
        _pendingInputDeviceId = null;
        _pendingInputDeviceWheelSteps = 0;
        _inputDeviceWheelUsesCompactStatus = false;
        _showingInputDeviceHoverStatus = false;
        _componentInputDeviceName = null;
        _componentInputDeviceNameRequested = false;
        _componentInputDeviceNameRetryAfterTick = 0;
        _inputDevices = [];
        InputDeviceList.ItemsSource = null;
    }

    private async Task RefreshInputDevicesAsync(string? preferredId = null)
    {
        try
        {
            var devices = await _audioDeviceService.GetCaptureDevicesAsync()
                .WaitAsync(TimeSpan.FromSeconds(2));
            _inputDevices = devices;
            InputDeviceList.ItemsSource = devices;

            var selected = devices.FirstOrDefault(device =>
                    !string.IsNullOrWhiteSpace(preferredId) &&
                    string.Equals(device.Id, preferredId, StringComparison.OrdinalIgnoreCase)) ??
                devices.FirstOrDefault(device => device.IsDefault) ??
                devices.FirstOrDefault();
            InputDeviceList.SelectedItem = selected;

            var current = devices.FirstOrDefault(device => device.IsDefault) ?? selected;
            InputDeviceCurrentText.Text = current?.DisplayName ?? Loc.Get("Main.Device.NotFound");
            _componentInputDeviceName = current?.DisplayName;
            _componentInputDeviceNameRequested = true;
            PushComponentAudioTooltips();
            if (_showingInputDeviceHoverStatus && !_audioPopupCoordinator.IsInputDeviceOpen)
            {
                UpdateInputDeviceStatusText();
                InputDeviceStatusPopup.IsOpen = true;
            }
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("input-device-refresh", exception);
            _inputDevices = [];
            InputDeviceList.ItemsSource = null;
            InputDeviceCurrentText.Text = Loc.Get("Main.Device.ReadFailed");
            if (_showingInputDeviceHoverStatus && !_audioPopupCoordinator.IsInputDeviceOpen)
            {
                InputDeviceStatusText.Text = Loc.Get("Main.Device.InputReadFailedFormat", exception.Message);
                InputDeviceStatusPopup.IsOpen = true;
            }
        }
    }

    private async void InputDeviceButton_OnClick(object sender, RoutedEventArgs e)
    {
        _audioPopupCoordinator.CloseOutputDevicePopups();
        _audioPopupCoordinator.CloseVolumePopups();
        _showingInputDeviceHoverStatus = false;
        _inputDeviceStatusHideTimer.Stop();
        InputDeviceStatusPopup.IsOpen = false;
        if (_audioPopupCoordinator.IsInputDeviceOpen)
        {
            InputDevicePopup.IsOpen = false;
            return;
        }

        await RefreshInputDevicesAsync(_pendingInputDeviceId);
        if (_inputDevices.Count > 0)
        {
            InputDevicePopup.IsOpen = true;
        }
        else
        {
            InputDeviceStatusText.Text = Loc.Get("Main.Device.NoInputDevices");
            InputDeviceStatusPopup.IsOpen = true;
            _inputDeviceStatusHideTimer.Stop();
            _inputDeviceStatusHideTimer.Start();
        }
    }

    private void ShowInputDeviceHoverStatus()
    {
        if (_audioPopupCoordinator.IsInputDeviceOpen)
        {
            return;
        }

        OutputDeviceStatusPopup.IsOpen = false;
        _showingVolumeHoverStatus = false;
        _audioPopupCoordinator.CloseVolumeStatus();
        _showingInputDeviceHoverStatus = true;
        _inputDeviceStatusHideTimer.Stop();
        if (_inputDevices.Count > 0 || !string.IsNullOrWhiteSpace(_componentInputDeviceName))
        {
            UpdateInputDeviceStatusText();
            InputDeviceStatusPopup.IsOpen = true;
        }

        if (!_isProcessingInputDeviceWheel && _pendingInputDeviceId is null)
        {
            _ = RefreshInputDevicesAsync();
        }
    }

    private void HideInputDeviceHoverStatus()
    {
        _showingInputDeviceHoverStatus = false;
        if (_pendingInputDeviceId is null && !_inputDeviceStatusHideTimer.IsEnabled)
        {
            InputDeviceStatusPopup.IsOpen = false;
        }
    }

    private void UpdateInputDeviceStatusText()
    {
        var current = (!string.IsNullOrWhiteSpace(_pendingInputDeviceId)
                ? _inputDevices.FirstOrDefault(device =>
                    string.Equals(device.Id, _pendingInputDeviceId, StringComparison.OrdinalIgnoreCase))
                : null) ??
            _inputDevices.FirstOrDefault(device => device.IsDefault) ??
            _inputDevices.FirstOrDefault();
        var displayName = current?.DisplayName ?? _componentInputDeviceName;
        InputDeviceStatusText.Text = !string.IsNullOrWhiteSpace(displayName)
            ? Loc.Get("Main.Device.InputFormat", displayName)
            : Loc.Get("Main.Device.NoInputDevices");
    }

    private async void InputDeviceList_OnPreviewMouseLeftButtonUp(
        object sender,
        MouseButtonEventArgs e)
    {
        var container = ItemsControl.ContainerFromElement(
            InputDeviceList,
            e.OriginalSource as DependencyObject) as ListBoxItem;
        if (container?.DataContext is not AudioDeviceOption device)
        {
            return;
        }

        e.Handled = true;
        _inputDeviceApplyTimer.Stop();
        _inputDeviceStatusHideTimer.Stop();
        _showingInputDeviceHoverStatus = false;
        InputDeviceStatusPopup.IsOpen = false;
        _pendingInputDeviceId = null;
        _pendingInputDeviceWheelSteps = 0;
        _inputDeviceWheelUsesCompactStatus = false;
        InputDeviceList.SelectedItem = device;
        if (await SwitchInputDeviceAsync(device))
        {
            InputDevicePopup.IsOpen = false;
        }
    }

    private void InputDevicePopup_OnPreviewMouseWheel(
        object sender,
        MouseWheelEventArgs e)
    {
        e.Handled = true;
        QueueInputDeviceFromWheel(e.Delta, useCompactStatus: false);
    }

    private void InputDevicePopup_OnClosed(object? sender, EventArgs e)
    {
        UpdateMouseHookState();
        ScheduleCollapse();
    }

    private void QueueInputDeviceFromWheel(int delta, bool useCompactStatus)
    {
        if (delta == 0)
        {
            return;
        }

        _inputDeviceWheelUsesCompactStatus = useCompactStatus;
        var stepCount = WheelInput.GetStepCount(delta);
        _pendingInputDeviceWheelSteps += delta > 0 ? -stepCount : stepCount;
        _ = ProcessInputDeviceWheelAsync();
    }

    private async Task ProcessInputDeviceWheelAsync()
    {
        if (_isProcessingInputDeviceWheel)
        {
            return;
        }

        _isProcessingInputDeviceWheel = true;
        try
        {
            if (_inputDevices.Count == 0 ||
                (_pendingInputDeviceId is null &&
                 !_audioPopupCoordinator.IsInputDeviceOpen &&
                 !_audioPopupCoordinator.IsInputDeviceStatusOpen))
            {
                await RefreshInputDevicesAsync(_pendingInputDeviceId);
            }

            if (_inputDevices.Count == 0)
            {
                _pendingInputDeviceWheelSteps = 0;
                if (_inputDeviceWheelUsesCompactStatus)
                {
                    InputDeviceStatusText.Text = Loc.Get("Main.Device.NoInputDevices");
                    InputDeviceStatusPopup.IsOpen = true;
                    _inputDeviceApplyTimer.Stop();
                    _inputDeviceStatusHideTimer.Stop();
                    _inputDeviceStatusHideTimer.Start();
                }

                return;
            }

            while (_pendingInputDeviceWheelSteps != 0)
            {
                var wheelSteps = _pendingInputDeviceWheelSteps;
                _pendingInputDeviceWheelSteps = 0;
                var currentIndex = -1;
                if (!string.IsNullOrWhiteSpace(_pendingInputDeviceId))
                {
                    currentIndex = FindInputDeviceIndex(_pendingInputDeviceId);
                }

                if (currentIndex < 0)
                {
                    currentIndex = _inputDevices
                        .Select((device, index) => (device, index))
                        .Where(pair => pair.device.IsDefault)
                        .Select(pair => pair.index)
                        .DefaultIfEmpty(0)
                        .First();
                }

                var nextIndex = WheelInput.MoveCircular(
                    currentIndex,
                    wheelSteps,
                    _inputDevices.Count);

                var nextDevice = _inputDevices[nextIndex];
                _pendingInputDeviceId = nextDevice.Id;
                InputDeviceList.SelectedItem = nextDevice;
                InputDeviceCurrentText.Text = nextDevice.DisplayName;
                if (_inputDeviceWheelUsesCompactStatus)
                {
                    _audioPopupCoordinator.CloseOutputDevicePopups();
                    _audioPopupCoordinator.CloseVolumePopups();
                    _inputDeviceStatusHideTimer.Stop();
                    InputDeviceStatusText.Text = Loc.Get("Main.Device.InputFormat", nextDevice.DisplayName);
                    InputDeviceStatusPopup.IsOpen = true;
                    InputDevicePopup.IsOpen = false;
                }
                else
                {
                    _inputDeviceStatusHideTimer.Stop();
                    InputDeviceStatusPopup.IsOpen = false;
                    InputDevicePopup.IsOpen = true;
                    InputDeviceList.ScrollIntoView(nextDevice);
                }

                _inputDeviceApplyTimer.Stop();
                _inputDeviceApplyTimer.Start();
            }
        }
        finally
        {
            _isProcessingInputDeviceWheel = false;
            if (_pendingInputDeviceWheelSteps != 0)
            {
                _ = ProcessInputDeviceWheelAsync();
            }
        }
    }

    private int FindInputDeviceIndex(string deviceId)
    {
        for (var index = 0; index < _inputDevices.Count; index++)
        {
            if (string.Equals(
                    _inputDevices[index].Id,
                    deviceId,
                    StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }

    private async void OnInputDeviceApplyTimerTick(object? sender, EventArgs e)
    {
        _inputDeviceApplyTimer.Stop();
        var compactStatus = _inputDeviceWheelUsesCompactStatus;
        _inputDeviceWheelUsesCompactStatus = false;
        InputDevicePopup.IsOpen = false;
        var deviceId = _pendingInputDeviceId;
        _pendingInputDeviceId = null;
        var device = _inputDevices.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, deviceId, StringComparison.OrdinalIgnoreCase));
        if (device is not null)
        {
            var switched = device.IsDefault || await SwitchInputDeviceAsync(device);
            if (switched && compactStatus)
            {
                InputDeviceStatusText.Text = Loc.Get("Main.Device.InputFormat", device.DisplayName);
                InputDeviceStatusPopup.IsOpen = true;
                _inputDeviceStatusHideTimer.Stop();
                _inputDeviceStatusHideTimer.Start();
                return;
            }
        }

        if (_showingInputDeviceHoverStatus && !_audioPopupCoordinator.IsInputDeviceOpen)
        {
            UpdateInputDeviceStatusText();
            InputDeviceStatusPopup.IsOpen = true;
        }
        else if (!InputDeviceStatusPopup.IsOpen || !_inputDeviceStatusHideTimer.IsEnabled)
        {
            InputDeviceStatusPopup.IsOpen = false;
        }
    }

    private void OnInputDeviceStatusHideTimerTick(object? sender, EventArgs e)
    {
        _inputDeviceStatusHideTimer.Stop();
        if (_showingInputDeviceHoverStatus && !_audioPopupCoordinator.IsInputDeviceOpen)
        {
            UpdateInputDeviceStatusText();
            InputDeviceStatusPopup.IsOpen = true;
        }
        else if (_pendingInputDeviceId is null)
        {
            InputDeviceStatusPopup.IsOpen = false;
        }
    }

    private async Task<bool> SwitchInputDeviceAsync(AudioDeviceOption device)
    {
        try
        {
            await Task.Run(() => _audioDeviceService.SetDefaultCaptureDevice(device.PolicyId))
                .WaitAsync(TimeSpan.FromSeconds(3));
            await Task.Delay(120);
            await RefreshInputDevicesAsync(device.Id);
            return true;
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write(
                "input-device-switch",
                exception,
                $"Device={device.DisplayName};Id={device.Id}");
            InputDeviceCurrentText.Text = Loc.Get("Main.Device.SwitchFailed");
            InputDeviceStatusText.Text = Loc.Get("Main.Device.InputSwitchFailedFormat", exception.Message);
            InputDeviceStatusPopup.IsOpen = true;
            _inputDeviceStatusHideTimer.Stop();
            _inputDeviceStatusHideTimer.Start();
            return false;
        }
    }

    private async Task RefreshCurrentMediaVolumeAsync(
        string? sourceId,
        string? sourceName)
    {
        if (!_metricSettings.VolumeControlEnabled || IsVolumeAdjustmentInProgress)
        {
            return;
        }

        var version = Interlocked.Increment(ref _volumeRefreshVersion);
        try
        {
            var snapshot = await Task.Run(() =>
                    _applicationVolumeService.GetCurrentMediaVolume(sourceId, sourceName))
                .WaitAsync(TimeSpan.FromSeconds(2));
            if (version != _volumeRefreshVersion ||
                !_metricSettings.VolumeControlEnabled || IsVolumeAdjustmentInProgress)
            {
                return;
            }

            SetCurrentApplicationVolume(snapshot);
        }
        catch (Exception exception)
        {
            if (version != _volumeRefreshVersion || IsVolumeAdjustmentInProgress)
            {
                return;
            }

            DiagnosticsLogService.Write(
                "application-volume-refresh",
                exception,
                $"SourceId={sourceId};SourceName={sourceName}");
            SetCurrentApplicationVolume(null);
            if (_showingVolumeHoverStatus || _audioPopupCoordinator.IsVolumeStatusOpen)
            {
                VolumeStatusText.Text = Loc.Get("Main.Volume.ReadFailedFormat", exception.Message);
            }
        }
    }

    private void SetCurrentApplicationVolume(ApplicationVolumeSnapshot? snapshot)
    {
        _currentApplicationVolume = snapshot;
        _isUpdatingVolumeSlider = true;
        try
        {
            CurrentMediaVolumeSlider.IsEnabled = snapshot is not null;
            CurrentMediaVolumeSlider.Value = snapshot?.VolumePercent ?? 0;
            var selectedSourceName = _mediaSessionService.SelectedSourceName;
            VolumeMediaNameText.Text = snapshot?.DisplayName ??
                (string.IsNullOrWhiteSpace(selectedSourceName)
                    ? Loc.Get("Main.Volume.CurrentMedia")
                    : selectedSourceName);
            VolumePercentText.Text = snapshot is null
                ? Loc.Get("Main.Volume.None")
                : $"{snapshot.VolumePercent}%";
            if (_audioPopupCoordinator.IsVolumeStatusOpen || _showingVolumeHoverStatus)
            {
                UpdateVolumeStatusText();
            }
        }
        finally
        {
            _isUpdatingVolumeSlider = false;
        }

        // 音量变化即同步组件图标气泡（输出设备名未知时在此惰性补拉一次）。
        // Mirror volume changes into the component icon bubbles (lazily fetching the
        // output device name once when it is still unknown).
        PushComponentAudioTooltips();
    }

    /// <summary>
    /// 把音频侧状态推到媒体条与边缘条的所有组件表面：输出设备名与“音量 N%”提示文本。
    /// Pushes audio-side state to every component surface: the output device name and the
    /// localized "Volume N%" tooltip text.
    /// </summary>
    private void PushComponentAudioTooltips()
    {
        EnsureComponentOutputDeviceName();
        EnsureComponentInputDeviceName();
        var volumeTooltip = _currentApplicationVolume is { } volume
            ? Loc.Get("Main.Volume.TooltipFormat", volume.VolumePercent)
            : null;
        _componentSurface?.SetAudioState(_componentOutputDeviceName, volumeTooltip, _componentInputDeviceName);
        foreach (var state in _edgeSurfaces)
        {
            state.Surface.SetAudioState(_componentOutputDeviceName, volumeTooltip, _componentInputDeviceName);
        }
    }

    private void EnsureComponentOutputDeviceName()
    {
        if (_componentOutputDeviceName is not null ||
            _componentOutputDeviceNameRequested ||
            Environment.TickCount64 < _componentOutputDeviceNameRetryAfterTick)
        {
            return;
        }

        _componentOutputDeviceNameRequested = true;
        _ = RefreshComponentOutputDeviceNameAsync();
    }

    private async Task RefreshComponentOutputDeviceNameAsync()
    {
        try
        {
            var devices = await _audioDeviceService.GetRenderDevicesAsync()
                .WaitAsync(TimeSpan.FromSeconds(2));
            _componentOutputDeviceName =
                (devices.FirstOrDefault(device => device.IsDefault) ?? devices.FirstOrDefault())?.DisplayName;
            PushComponentAudioTooltips();
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("component-output-device-name", exception);
            _componentOutputDeviceNameRequested = false;
            _componentOutputDeviceNameRetryAfterTick = Environment.TickCount64 + 30_000;
        }
    }

    private void EnsureComponentInputDeviceName()
    {
        if (!_metricSettings.InputDeviceSwitcherEnabled ||
            _componentInputDeviceName is not null ||
            _componentInputDeviceNameRequested ||
            Environment.TickCount64 < _componentInputDeviceNameRetryAfterTick)
        {
            return;
        }

        _componentInputDeviceNameRequested = true;
        _ = RefreshComponentInputDeviceNameAsync();
    }

    private async Task RefreshComponentInputDeviceNameAsync()
    {
        try
        {
            var devices = await _audioDeviceService.GetCaptureDevicesAsync()
                .WaitAsync(TimeSpan.FromSeconds(2));
            _componentInputDeviceName =
                (devices.FirstOrDefault(device => device.IsDefault) ?? devices.FirstOrDefault())?.DisplayName;
            PushComponentAudioTooltips();
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("component-input-device-name", exception);
            _componentInputDeviceNameRequested = false;
            _componentInputDeviceNameRetryAfterTick = Environment.TickCount64 + 30_000;
        }
    }

    private async void VolumeControlButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (!_metricSettings.VolumeControlEnabled &&
            sender is not FrameworkElement { Tag: MediaCommandKind.AdjustVolume })
        {
            return;
        }

        _audioPopupCoordinator.CloseVolumeStatus();
        _audioPopupCoordinator.StopVolumeInteractionClose();
        if (_audioPopupCoordinator.IsVolumeControlOpen)
        {
            VolumeControlPopup.IsOpen = false;
            return;
        }

        await RefreshCurrentMediaVolumeAsync(
            _mediaSessionService.SelectedSourceId,
            _mediaSessionService.SelectedSourceName);
        VolumeControlPopup.IsOpen = true;
    }

    private void VolumeControlHost_OnMouseEnter(object sender, MouseEventArgs e)
    {
        ShowVolumeHoverStatus();
    }

    private void VolumeControlHost_OnMouseLeave(object sender, MouseEventArgs e)
    {
        HideVolumeHoverStatus();
    }

    private void ShowVolumeHoverStatus()
    {
        if (!_metricSettings.VolumeControlEnabled || _audioPopupCoordinator.IsVolumeControlOpen)
        {
            return;
        }

        _showingInputDeviceHoverStatus = false;
        if (_pendingInputDeviceId is null && !_inputDeviceStatusHideTimer.IsEnabled)
        {
            InputDeviceStatusPopup.IsOpen = false;
        }
        _showingVolumeHoverStatus = true;
        UpdateVolumeStatusText();
        VolumeStatusPopup.IsOpen = true;
        if (_currentApplicationVolume is null)
        {
            _ = RefreshCurrentMediaVolumeAsync(
                _mediaSessionService.SelectedSourceId,
                _mediaSessionService.SelectedSourceName);
        }
    }

    private void HideVolumeHoverStatus()
    {
        _showingVolumeHoverStatus = false;
        if (!_audioPopupCoordinator.IsVolumeClosePending)
        {
            _audioPopupCoordinator.CloseVolumeStatus();
        }
    }

    private void VolumeControlHost_OnPreviewMouseWheel(
        object sender,
        MouseWheelEventArgs e)
    {
        e.Handled = true;
        QueueVolumeWheel(e.Delta, useCompactStatus: true);
    }

    private void VolumeControlPopup_OnPreviewMouseWheel(
        object sender,
        MouseWheelEventArgs e)
    {
        e.Handled = true;
        QueueVolumeWheel(e.Delta, useCompactStatus: false);
    }

    private void QueueVolumeWheel(int delta, bool useCompactStatus)
    {
        if (!_metricSettings.VolumeControlEnabled || delta == 0)
        {
            return;
        }

        // A wheel gesture supersedes an in-flight media-volume refresh so a stale
        // read cannot overwrite the optimistic value shown during the gesture.
        if (_currentApplicationVolume is not null)
        {
            InvalidatePendingVolumeRefresh();
        }
        _volumeWheelUsesCompactStatus = useCompactStatus;
        var stepCount = WheelInput.GetStepCount(delta);
        _pendingVolumeWheelSteps += delta > 0 ? stepCount : -stepCount;
        _ = ProcessVolumeWheelAsync();
    }

    private async Task ProcessVolumeWheelAsync()
    {
        if (_isProcessingVolumeWheel)
        {
            return;
        }

        _isProcessingVolumeWheel = true;
        try
        {
            if (_currentApplicationVolume is null)
            {
                await RefreshCurrentMediaVolumeAsync(
                    _mediaSessionService.SelectedSourceId,
                    _mediaSessionService.SelectedSourceName);
            }

            if (!_metricSettings.VolumeControlEnabled)
            {
                _pendingVolumeWheelSteps = 0;
                return;
            }

            var wheelSteps = _pendingVolumeWheelSteps;
            _pendingVolumeWheelSteps = 0;
            if (_currentApplicationVolume is null)
            {
                ShowVolumeWheelFeedback(_volumeWheelUsesCompactStatus);
                return;
            }

            var nextVolume = Math.Clamp(
                _currentApplicationVolume.VolumePercent +
                    wheelSteps * VolumeWheelStepPercent,
                0,
                100);
            _currentApplicationVolume = _currentApplicationVolume with
            {
                VolumePercent = nextVolume,
                IsMuted = false
            };
            SetVolumeSliderValue(nextVolume);
            QueueVolumeApply(nextVolume);
            ShowVolumeWheelFeedback(_volumeWheelUsesCompactStatus);
        }
        finally
        {
            _isProcessingVolumeWheel = false;
            if (_pendingVolumeWheelSteps != 0 &&
                _metricSettings.VolumeControlEnabled)
            {
                _ = ProcessVolumeWheelAsync();
            }
        }
    }

    private void SetVolumeSliderValue(int volumePercent)
    {
        _isUpdatingVolumeSlider = true;
        try
        {
            CurrentMediaVolumeSlider.Value = volumePercent;
            VolumePercentText.Text = $"{volumePercent}%";
            UpdateVolumeStatusText();
        }
        finally
        {
            _isUpdatingVolumeSlider = false;
        }

        // 滚轮/滑块改音量后立即刷新气泡，不必等下一轮周期刷新。
        // Refresh the bubble immediately after wheel/slider volume changes.
        PushComponentAudioTooltips();
    }

    private void ShowVolumeWheelFeedback(bool useCompactStatus)
    {
        if (useCompactStatus)
        {
            UpdateVolumeStatusText();
            VolumeStatusPopup.IsOpen = true;
            VolumeControlPopup.IsOpen = false;
        }
        else
        {
            _audioPopupCoordinator.CloseVolumeStatus();
            VolumeControlPopup.IsOpen = true;
        }

        ScheduleVolumeInteractionClose();
    }

    private void UpdateVolumeStatusText()
    {
        var sourceName = _currentApplicationVolume?.DisplayName;
        if (string.IsNullOrWhiteSpace(sourceName))
        {
            sourceName = _mediaSessionService.SelectedSourceName;
        }

        if (string.IsNullOrWhiteSpace(sourceName))
        {
            sourceName = Loc.Get("Main.Volume.CurrentMedia");
        }

        var volume = _currentApplicationVolume is null
            ? Loc.Get("Main.Volume.None")
            : $"{_currentApplicationVolume.VolumePercent}%";
        VolumeStatusText.Text = $"{sourceName}：{volume}";
    }

    private void ScheduleVolumeInteractionClose()
    {
        _audioPopupCoordinator.StartVolumeInteractionClose();
    }

    private void VolumeSliderHost_OnPreviewMouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        // Let the Slider/Thumb receive its native drag gesture. The host remains
        // a fallback for transparent padding around the visual track.
        if (FindVisualAncestor<Slider>(e.OriginalSource as DependencyObject) is not null)
        {
            InvalidatePendingVolumeRefresh();
            return;
        }

        if (sender is not Grid host ||
            host != VolumeSliderHost ||
            !CurrentMediaVolumeSlider.IsEnabled ||
            e.LeftButton != MouseButtonState.Pressed ||
            _currentApplicationVolume is null)
        {
            return;
        }

        InvalidatePendingVolumeRefresh();
        var slider = CurrentMediaVolumeSlider;
        if (!TrySetVolumeSliderFromPointer(slider, e.GetPosition(slider)))
        {
            return;
        }

        _isDraggingVolumeSlider = true;
        host.CaptureMouse();
        e.Handled = true;
    }

    private void VolumeSliderHost_OnPreviewMouseMove(
        object sender,
        MouseEventArgs e)
    {
        if (!_isDraggingVolumeSlider ||
            sender is not Grid host ||
            host != VolumeSliderHost ||
            e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        TrySetVolumeSliderFromPointer(CurrentMediaVolumeSlider, e.GetPosition(CurrentMediaVolumeSlider));
        e.Handled = true;
    }

    private void VolumeSliderHost_OnPreviewMouseLeftButtonUp(
        object sender,
        MouseButtonEventArgs e)
    {
        if (sender is not Grid host ||
            host != VolumeSliderHost)
        {
            return;
        }

        // Run after the native Thumb has released capture, too. If a write
        // missed its audio session while held, reconcile even a paused source
        // that will not publish another media-progress snapshot.
        Dispatcher.InvokeAsync(() => _ = RefreshCurrentMediaVolumeAsync(
            _mediaSessionService.SelectedSourceId,
            _mediaSessionService.SelectedSourceName), DispatcherPriority.Input);
        if (!_isDraggingVolumeSlider)
        {
            return;
        }

        TrySetVolumeSliderFromPointer(CurrentMediaVolumeSlider, e.GetPosition(CurrentMediaVolumeSlider));
        _isDraggingVolumeSlider = false;
        host.ReleaseMouseCapture();
        e.Handled = true;
    }

    private static bool TrySetVolumeSliderFromPointer(Slider slider, Point sliderPoint)
    {
        if (slider.ActualHeight <= 0)
        {
            return false;
        }

        var track = slider.Template?.FindName("PART_Track", slider) as Track ??
            FindVisualDescendant<Track>(slider);
        var trackTop = 7d;
        var trackHeight = Math.Max(1, slider.ActualHeight - trackTop * 2);
        var thumbHeight = 15d;
        var isDirectionReversed = false;
        if (track is not null && track.ActualHeight > 0)
        {
            var trackPoint = slider.TranslatePoint(sliderPoint, track);
            trackTop = 0;
            trackHeight = track.ActualHeight;
            thumbHeight = track.Thumb?.ActualHeight ?? thumbHeight;
            isDirectionReversed = track.IsDirectionReversed;
            sliderPoint = trackPoint;
        }

        var usableHeight = Math.Max(1, trackHeight - thumbHeight);
        var position = Math.Clamp(
            sliderPoint.Y - trackTop - thumbHeight / 2,
            0,
            usableHeight);
        var fraction = 1 - position / usableHeight;
        if (isDirectionReversed)
        {
            fraction = 1 - fraction;
        }

        slider.Value = slider.Minimum + fraction * (slider.Maximum - slider.Minimum);
        return true;
    }

    private void CurrentMediaVolumeSlider_OnValueChanged(
        object sender,
        RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isUpdatingVolumeSlider || _currentApplicationVolume is null)
        {
            return;
        }

        var volumePercent = Math.Clamp((int)Math.Round(e.NewValue), 0, 100);
        _currentApplicationVolume = _currentApplicationVolume with
        {
            VolumePercent = volumePercent,
            IsMuted = false
        };
        VolumePercentText.Text = $"{volumePercent}%";
        QueueVolumeApply(volumePercent);
        _audioPopupCoordinator.CloseVolumeStatus();
        ScheduleVolumeInteractionClose();
    }

    private void QueueVolumeApply(int volumePercent)
    {
        // A read started before this edit must not restore the previous volume,
        // even if it completes after the write and mouse capture have finished.
        InvalidatePendingVolumeRefresh();
        _pendingVolumePercent = volumePercent;
        if (!_isApplyingVolume && !_volumeApplyTimer.IsEnabled)
        {
            _volumeApplyTimer.Start();
        }
    }

    private async void OnVolumeApplyTimerTick(object? sender, EventArgs e)
    {
        _volumeApplyTimer.Stop();
        if (_isApplyingVolume)
        {
            return;
        }

        _isApplyingVolume = true;
        var refreshAfterApply = false;
        ApplicationVolumeSnapshot? failedApplication = null;
        int? failedVolumePercent = null;
        try
        {
            while (_pendingVolumePercent is { } volumePercent &&
                   _metricSettings.VolumeControlEnabled)
            {
                _pendingVolumePercent = null;
                var application = _currentApplicationVolume;
                if (application is null)
                {
                    break;
                }

                failedApplication = application;
                failedVolumePercent = volumePercent;
                var changed = await Task.Run(() =>
                        _applicationVolumeService.SetApplicationVolume(
                            application.ProcessName,
                            volumePercent))
                    .WaitAsync(TimeSpan.FromSeconds(2));
                if (!changed && _pendingVolumePercent is null)
                {
                    refreshAfterApply = true;
                }
            }
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write(
                "application-volume-set",
                exception,
                $"Process={failedApplication?.ProcessName};Volume={failedVolumePercent}");
            VolumeStatusText.Text = Loc.Get("Main.Volume.AdjustFailedFormat", exception.Message);
            VolumeStatusPopup.IsOpen = true;
        }
        finally
        {
            _isApplyingVolume = false;
            if (_pendingVolumePercent.HasValue && _metricSettings.VolumeControlEnabled)
            {
                _volumeApplyTimer.Stop();
                _volumeApplyTimer.Start();
            }
        }

        // A source change can clear the snapshot while the previous source's
        // write is in flight. Retry that read even if the old write succeeded.
        if ((refreshAfterApply || _currentApplicationVolume is null) &&
            !_pendingVolumePercent.HasValue)
        {
            await RefreshCurrentMediaVolumeAsync(
                _mediaSessionService.SelectedSourceId,
                _mediaSessionService.SelectedSourceName);
        }
    }

    private void InvalidatePendingVolumeRefresh() =>
        Interlocked.Increment(ref _volumeRefreshVersion);

    // Native Thumb capture and the transparent host's fallback drag are both
    // authoritative until the latest queued Core Audio write has completed.
    private bool IsVolumeAdjustmentInProgress =>
        _isDraggingVolumeSlider || CurrentMediaVolumeSlider.IsMouseCaptureWithin ||
        _pendingVolumePercent.HasValue || _isApplyingVolume;

    private void VolumeControlPopup_OnClosed(object? sender, EventArgs e)
    {
        _isDraggingVolumeSlider = false;
        if (VolumeSliderHost.IsMouseCaptured)
        {
            VolumeSliderHost.ReleaseMouseCapture();
        }

        if (!_audioPopupCoordinator.IsVolumeStatusOpen)
        {
            _audioPopupCoordinator.StopVolumeInteractionClose();
        }

        UpdateMouseHookState();
        ScheduleCollapse();
    }

}
