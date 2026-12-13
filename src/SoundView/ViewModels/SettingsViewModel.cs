using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using SoundView.Core.Configuration;
using SoundView.Core.Models;
using SoundView.Platform.Audio;
using SoundView.Platform.Windows;

namespace SoundView.App.ViewModels;

public sealed class SettingsViewModel : INotifyPropertyChanged
{
    internal const int MinimumDefaultDelayMilliseconds = 0;
    internal const int MaximumDefaultDelayMilliseconds = 5000;

    private readonly IAudioRouter _audioRouter;
    private int _defaultDelayMilliseconds = LiveRouteState.DefaultDelayMilliseconds;
    private bool _isAutoCollapseEnabled = LiveRouteState.IsAutoCollapseEnabled;
    private bool _isRouteHeaderHidden = LiveRouteState.IsRouteHeaderHidden;
    private bool _isWindowBackdropEnabled = LiveRouteState.IsWindowBackdropEnabled;
    private bool _isMediaPlayerFeatureEnabled = LiveRouteState.IsMediaPlayerFeatureEnabled;
    private bool _isAutoStartEnabled = Services.AutoStartService.IsEnabled;
    private int _panelBlurRadius = LiveRouteState.PanelBlurRadius;
    private BackdropMaterialMode _backdropMaterialMode = LiveRouteState.BackdropMaterialMode;

    public IReadOnlyList<BackdropMaterialOption> BackdropMaterialOptions { get; } =
    [
        new("亚克力模糊", BackdropMaterialMode.Acrylic),
        new("磨砂玻璃", BackdropMaterialMode.FrostedGlass),
    ];

    public IReadOnlyList<VolumeTrackStyleOption> VolumeTrackStyleOptions { get; } =
    [
        new("经典流光", VolumeTrackStyle.Classic),
        new("独立微电平", VolumeTrackStyle.MicroMeter),
        new("分段 LED 电平", VolumeTrackStyle.SegmentedLed),
    ];

    public VolumeTrackStyleOption SelectedVolumeTrackStyleOption
    {
        get => VolumeTrackStyleOptions.First(option => option.Style == LiveRouteState.VolumeTrackStyle);
        set
        {
            if (value is not null && value.Style != LiveRouteState.VolumeTrackStyle)
            {
                LiveRouteState.SetVolumeTrackStyle(value.Style);
                OnPropertyChanged();
            }
        }
    }

    public int DefaultDelayMilliseconds
    {
        get => _defaultDelayMilliseconds;
        set
        {
            var normalized = NormalizeDefaultDelayMilliseconds(value, _defaultDelayMilliseconds);
            if (_defaultDelayMilliseconds == normalized)
            {
                return;
            }

            _defaultDelayMilliseconds = normalized;
            LiveRouteState.SetDefaultDelayMilliseconds(normalized);
            OnPropertyChanged();
        }
    }

    public int PanelWidth
    {
        get => LiveRouteState.PanelWidth;
        set
        {
            if (LiveRouteState.SetPanelWidth(value))
            {
                OnPropertyChanged();
            }
        }
    }

    public int PanelBlurRadius
    {
        get => _panelBlurRadius;
        set
        {
            var normalized = Math.Clamp(
                value,
                LiveRouteState.MinimumPanelBlurRadius,
                LiveRouteState.MaximumPanelBlurRadius);
            if (_panelBlurRadius == normalized)
            {
                return;
            }

            _panelBlurRadius = normalized;
            LiveRouteState.SetPanelBlurRadius(normalized);
            OnPropertyChanged();
        }
    }

    public BackdropMaterialMode BackdropMaterialMode
    {
        get => _backdropMaterialMode;
        set
        {
            var normalized = Enum.IsDefined(value)
                ? value
                : RouteConfiguration.DefaultBackdropMaterialMode;
            if (_backdropMaterialMode == normalized)
            {
                return;
            }

            _backdropMaterialMode = normalized;
            LiveRouteState.SetBackdropMaterialMode(normalized);
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedBackdropMaterialOption));
        }
    }

    /// <summary>
    /// The settings ComboBox binds to the option object itself so its closed state can
    /// always render the selected label. Binding only SelectedValue to an enum can leave
    /// WinUI's display presenter empty after the custom flyout changes the value.
    /// </summary>
    public BackdropMaterialOption SelectedBackdropMaterialOption
    {
        get => BackdropMaterialOptions.First(option => option.Mode == _backdropMaterialMode);
        set
        {
            if (value is null)
            {
                return;
            }

            BackdropMaterialMode = value.Mode;
        }
    }

    /// <summary>
    /// NumberBox reports NaN when its edit text is empty or invalid. Preserve the
    /// last committed delay in that case; valid input is rounded and constrained
    /// to the same range used by routing persistence.
    /// </summary>
    internal static int NormalizeDefaultDelayMilliseconds(double value, int fallback)
    {
        var normalizedFallback = Math.Clamp(
            fallback,
            MinimumDefaultDelayMilliseconds,
            MaximumDefaultDelayMilliseconds);
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return normalizedFallback;
        }

        return Math.Clamp(
            (int)Math.Round(value, MidpointRounding.AwayFromZero),
            MinimumDefaultDelayMilliseconds,
            MaximumDefaultDelayMilliseconds);
    }

    internal static int NormalizeDefaultDelayText(
        string? text,
        int fallback,
        IFormatProvider? formatProvider = null)
    {
        if (string.IsNullOrWhiteSpace(text)
            || !double.TryParse(
                text,
                NumberStyles.Float | NumberStyles.AllowThousands,
                formatProvider ?? CultureInfo.CurrentCulture,
                out var value))
        {
            return NormalizeDefaultDelayMilliseconds(double.NaN, fallback);
        }

        return NormalizeDefaultDelayMilliseconds(value, fallback);
    }

    /// <summary>
    /// 开机自启动（HKCU Run，值名 SoundView）；媒体组件开启时随主程序由
    /// 进程宿主自动拉起，无需独立开关。
    /// Auto-start on boot (HKCU Run, value SoundView). When the media bar feature is
    /// enabled it is launched by the process host alongside the main app, so no
    /// separate toggle is needed for it.
    /// </summary>
    public bool IsAutoStartEnabled
    {
        get => _isAutoStartEnabled;
        set
        {
            if (_isAutoStartEnabled == value)
            {
                return;
            }

            _isAutoStartEnabled = value;
            Services.AutoStartService.SetEnabled(value);
            OnPropertyChanged();
        }
    }

    public SettingsViewModel()
        : this(new CoreAudioRouter())
    {
    }

    public SettingsViewModel(IAudioRouter audioRouter)
        : this(audioRouter, new MonitorEnumerator().GetMonitors())
    {
    }

    internal SettingsViewModel(
        IAudioRouter audioRouter,
        IReadOnlyList<MonitorInfo> monitors)
    {
        _audioRouter = audioRouter;
        RefreshMonitorMappings(monitors);
    }

    public void RefreshMonitorMappings()
    {
        var cachedMonitors = LiveRouteState.GetMonitors();
        var cachedDevices = LiveRouteState.GetDevices();
        if (cachedMonitors.Count > 0 && cachedDevices.Count > 0)
        {
            RefreshMonitorMappingsCore(cachedMonitors, cachedDevices, updateEnvironment: false);
            return;
        }

        RefreshMonitorMappings(new MonitorEnumerator().GetMonitors());
    }

    internal void RefreshMonitorMappings(IReadOnlyList<MonitorInfo> monitors)
    {
        var devices = _audioRouter.GetOutputDevicesAsync(CancellationToken.None).GetAwaiter().GetResult();
        RefreshMonitorMappingsCore(monitors, devices, updateEnvironment: true);
    }

    private void RefreshMonitorMappingsCore(
        IReadOnlyList<MonitorInfo> monitors,
        IReadOnlyList<AudioDeviceInfo> devices,
        bool updateEnvironment)
    {
        if (updateEnvironment)
        {
            LiveRouteState.UpdateEnvironment(devices, monitors);
        }

        var deviceOptions = new[]
        {
            new AudioDeviceInfo(string.Empty, "默认", true, true),
        }.Concat(devices).ToArray();

        var mappings = LiveRouteState.GetMonitorMappings();
        foreach (var mapping in mappings.Where(item =>
                     item.IsPresent && !string.IsNullOrWhiteSpace(item.OutputDeviceId)))
        {
            var liveDevice = devices.FirstOrDefault(device =>
                string.Equals(device.Id, mapping.OutputDeviceId, StringComparison.OrdinalIgnoreCase));
            var savedDeviceName = liveDevice?.DisplayName ?? mapping.SavedOutputDeviceName;
            if (string.IsNullOrWhiteSpace(savedDeviceName))
            {
                try
                {
                    savedDeviceName = _audioRouter
                        .GetOutputDeviceDisplayNameAsync(mapping.OutputDeviceId!, CancellationToken.None)
                        .GetAwaiter()
                        .GetResult();
                }
                catch (Exception)
                {
                    // A removed endpoint may no longer expose a property store. Keep
                    // the ID fallback and let routing preserve the saved binding.
                }
            }

            if (!string.IsNullOrWhiteSpace(savedDeviceName)
                && !string.Equals(
                    mapping.SavedOutputDeviceName,
                    savedDeviceName,
                    StringComparison.Ordinal))
            {
                LiveRouteState.UpdateMonitorDeviceName(
                    mapping.MonitorId,
                    mapping.OutputDeviceId!,
                    savedDeviceName,
                    mapping.HardwareIdentity);
            }
        }

        var rows = LiveRouteState.GetMonitorMappings()
            .Where(mapping => mapping.IsPresent)
            .Select((mapping, index) => new MonitorMappingRowViewModel(
                FormatMonitorName(mapping.MonitorId, index + 1),
                index,
                mapping.OutputDeviceId ?? string.Empty,
                deviceOptions,
                selectedDeviceId =>
                {
                    LiveRouteState.SetMonitorMapping(mapping.MonitorId, selectedDeviceId, expectedIdentity: mapping.HardwareIdentity);
                    OnPropertyChanged(nameof(MonitorBindingNoticeVisibility));
                },
                mapping.SavedOutputDeviceName,
                monitors.FirstOrDefault(monitor => monitor.Id == mapping.MonitorId)?.IsPrimary ?? false,
                mapping.HardwareIdentity,
                string.Equals(mapping.MonitorName, mapping.MonitorId, StringComparison.OrdinalIgnoreCase)
                    || mapping.MonitorName.StartsWith(@"\\.\DISPLAY", StringComparison.OrdinalIgnoreCase)
                        ? null
                        : mapping.MonitorName,
                mapping.MonitorId))
            .ToArray();

        var changed = MonitorMappings.Count != rows.Length;
        var commonCount = Math.Min(MonitorMappings.Count, rows.Length);
        for (var i = 0; i < commonCount; i++)
        {
            if (!MonitorMappings[i].HasSameStateAs(rows[i]))
            {
                MonitorMappings[i] = rows[i];
                changed = true;
            }
        }

        for (var i = MonitorMappings.Count - 1; i >= rows.Length; i--)
        {
            MonitorMappings.RemoveAt(i);
            changed = true;
        }

        for (var i = commonCount; i < rows.Length; i++)
        {
            MonitorMappings.Add(rows[i]);
            changed = true;
        }

        if (changed)
        {
            OnPropertyChanged(nameof(MonitorMappings));
        }

        OnPropertyChanged(nameof(MonitorBindingNoticeVisibility));
    }

    public Microsoft.UI.Xaml.Visibility MonitorBindingNoticeVisibility => LiveRouteState.GetMonitorMappings()
        .Any(mapping => mapping.IsPresent && mapping.RequiresConfirmation)
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    internal static string FormatMonitorName(string monitorName, int fallbackNumber)
    {
        var number = GetTrailingDigits(monitorName) ?? fallbackNumber.ToString();
        return $"显示器{number}";
    }

    public static string FormatSavedDeviceDisplayName(string? savedDeviceName, string deviceId)
    {
        return string.IsNullOrWhiteSpace(savedDeviceName)
            ? $"已保存设备 ({deviceId})"
            : $"{savedDeviceName}（已保存设备）";
    }

    private static string? GetTrailingDigits(string value)
    {
        var end = value.Length;
        var start = end;
        while (start > 0 && char.IsDigit(value[start - 1]))
        {
            start--;
        }

        return start == end ? null : value[start..end];

    }

    public ObservableCollection<MonitorMappingRowViewModel> MonitorMappings { get; } = [];

    public bool IsMediaPlayerFeatureEnabled
    {
        get => _isMediaPlayerFeatureEnabled;
        set
        {
            if (_isMediaPlayerFeatureEnabled == value)
            {
                return;
            }

            _isMediaPlayerFeatureEnabled = value;
            LiveRouteState.SetMediaPlayerFeatureEnabled(value);
            OnPropertyChanged();
        }
    }

    public bool IsAutoCollapseEnabled
    {
        get => _isAutoCollapseEnabled;
        set
        {
            if (_isAutoCollapseEnabled == value)
            {
                return;
            }

            _isAutoCollapseEnabled = value;
            LiveRouteState.SetAutoCollapseEnabled(value);
            OnPropertyChanged();
        }
    }

    public bool IsRouteHeaderHidden
    {
        get => _isRouteHeaderHidden;
        set
        {
            if (_isRouteHeaderHidden == value)
            {
                return;
            }

            _isRouteHeaderHidden = value;
            LiveRouteState.SetRouteHeaderHidden(value);
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 面板背板模糊（Windows 11 亚克力）。系统不支持或开启高对比度时由主窗口
    /// 自动回退为不透明表面，开关状态仍然保留。
    /// Panel backdrop blur (Windows 11 acrylic). The main window falls back to an opaque
    /// surface when the system cannot provide it, while the toggle state is preserved.
    /// </summary>
    public bool IsWindowBackdropEnabled
    {
        get => _isWindowBackdropEnabled;
        set
        {
            if (_isWindowBackdropEnabled == value)
            {
                return;
            }

            _isWindowBackdropEnabled = value;
            LiveRouteState.SetWindowBackdropEnabled(value);
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

}

public sealed record VolumeTrackStyleOption(string DisplayName, VolumeTrackStyle Style);

public sealed record BackdropMaterialOption(
    string DisplayName,
    BackdropMaterialMode Mode);

public sealed class MonitorMappingRowViewModel : INotifyPropertyChanged
{
    private readonly Action<string?> _selectedDeviceChanged;
    private readonly MonitorHardwareIdentity? _hardwareIdentity;
    private string _selectedDeviceId;
    private AudioDeviceInfo? _selectedDevice;

    public MonitorMappingRowViewModel(
        string monitorName,
        int displayIndex,
        string selectedDeviceId,
        IReadOnlyList<AudioDeviceInfo> outputDeviceOptions,
        Action<string?> selectedDeviceChanged,
        string? savedOutputDeviceName = null,
        bool? isPrimary = null,
        MonitorHardwareIdentity? hardwareIdentity = null,
        string? hardwareDisplayName = null,
        string? monitorId = null)
    {
        MonitorId = monitorId ?? monitorName;
        MonitorName = monitorName;
        _hardwareIdentity = hardwareIdentity;
        DisplayLabel = $"{monitorName} ({((isPrimary ?? displayIndex == 0) ? "主屏" : "副屏")}):";
        HardwareDisplayName = hardwareDisplayName ?? string.Empty;
        IsBindingEnabled = SoundView.Core.Routing.MonitorBindingResolver.CanBind(hardwareIdentity);
        IdentityDescription = !IsBindingEnabled
            ? "无法唯一识别此显示器；复制显示时请改为扩展显示后设置绑定。"
            : hardwareIdentity!.IsAmbiguous || string.IsNullOrWhiteSpace(hardwareIdentity.HardwareId)
                ? "按当前连接接口绑定；显示器缺少唯一序列号或序列号重复，换接口后可能需要重新选择。"
                : "按显示器硬件身份绑定；屏幕编号变化后仍保留对应输出。";
        var options = outputDeviceOptions.ToList();
        if (!string.IsNullOrWhiteSpace(selectedDeviceId)
            && options.All(device => !string.Equals(device.Id, selectedDeviceId, StringComparison.OrdinalIgnoreCase)))
        {
            options.Add(new AudioDeviceInfo(
                selectedDeviceId,
                SettingsViewModel.FormatSavedDeviceDisplayName(
                    savedOutputDeviceName,
                    selectedDeviceId),
                false,
                false));
        }

        OutputDeviceOptions = options;
        _selectedDeviceId = selectedDeviceId;
        _selectedDevice = FindDevice(selectedDeviceId);
        _selectedDeviceChanged = selectedDeviceChanged;
    }

    public string MonitorId { get; }

    public string MonitorName { get; }

    public string DisplayLabel { get; }

    public string HardwareDisplayName { get; }

    public Microsoft.UI.Xaml.Visibility HardwareDisplayNameVisibility => string.IsNullOrWhiteSpace(HardwareDisplayName)
        ? Microsoft.UI.Xaml.Visibility.Collapsed
        : Microsoft.UI.Xaml.Visibility.Visible;

    public bool IsBindingEnabled { get; }

    public string IdentityDescription { get; }

    public IReadOnlyList<AudioDeviceInfo> OutputDeviceOptions { get; }

    public string SelectedDeviceDisplayName => _selectedDevice?.DisplayName ?? string.Empty;

    public AudioDeviceInfo? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            // ComboBox can briefly publish null while its item container is
            // being rebuilt. The explicit "默认" item is the supported way
            // to clear a binding, so ignore that transient notification.
            if (value is null)
            {
                return;
            }

            var selectedDeviceId = value.Id;
            if (string.Equals(_selectedDeviceId, selectedDeviceId, StringComparison.OrdinalIgnoreCase)
                && ReferenceEquals(_selectedDevice, value))
            {
                return;
            }

            _selectedDevice = value;
            _selectedDeviceId = selectedDeviceId;
            _selectedDeviceChanged(string.IsNullOrEmpty(selectedDeviceId) ? null : selectedDeviceId);
            OnPropertyChanged(nameof(SelectedDevice));
            OnPropertyChanged(nameof(SelectedDeviceId));
            OnPropertyChanged(nameof(SelectedDeviceDisplayName));
        }
    }

    public string SelectedDeviceId
    {
        get => _selectedDeviceId;
        set
        {
            value ??= string.Empty;
            if (string.Equals(_selectedDeviceId, value, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _selectedDeviceId = value;
            _selectedDevice = FindDevice(value);
            _selectedDeviceChanged(string.IsNullOrEmpty(value) ? null : value);
            OnPropertyChanged(nameof(SelectedDevice));
            OnPropertyChanged(nameof(SelectedDeviceDisplayName));
            OnPropertyChanged();
        }
    }

    internal bool HasSameStateAs(MonitorMappingRowViewModel other) =>
        string.Equals(MonitorId, other.MonitorId, StringComparison.OrdinalIgnoreCase)
        && string.Equals(DisplayLabel, other.DisplayLabel, StringComparison.Ordinal)
        && string.Equals(HardwareDisplayName, other.HardwareDisplayName, StringComparison.Ordinal)
        && IsBindingEnabled == other.IsBindingEnabled
        && string.Equals(IdentityDescription, other.IdentityDescription, StringComparison.Ordinal)
        && string.Equals(_selectedDeviceId, other._selectedDeviceId, StringComparison.OrdinalIgnoreCase)
        && Equals(_hardwareIdentity, other._hardwareIdentity)
        && OutputDeviceOptions.Count == other.OutputDeviceOptions.Count
        && OutputDeviceOptions.SequenceEqual(other.OutputDeviceOptions);

    private AudioDeviceInfo? FindDevice(string deviceId)
    {
        return OutputDeviceOptions.FirstOrDefault(device =>
            string.Equals(device.Id, deviceId, StringComparison.OrdinalIgnoreCase));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
