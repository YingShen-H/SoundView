using SoundView.Core.Configuration;
using SoundView.Core.Models;
using SoundView.Core.Routing;
using SoundView.Platform.Audio;

namespace SoundView.App.ViewModels;

internal static class LiveRouteState
{
    internal const int MinimumPanelBlurRadius = 5;
    internal const int MaximumPanelBlurRadius = 60;

    private static readonly object SyncRoot = new();
    private static readonly Dictionary<string, AppRouteSettings> AppSettings = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, bool> DeviceGroupExpansionStates = new(StringComparer.Ordinal);
    private static readonly List<MonitorDeviceMapping> MonitorMappings = [];
    private static JsonRouteConfigurationStore _configurationStore = new(GetDefaultConfigurationPath());
    private static IReadOnlyList<AudioDeviceInfo> _devices = [];
    private static IReadOnlyList<MonitorInfo> _monitors = [];
    private static int _defaultDelayMilliseconds;
    private static long _routingStateVersion;
    private static bool _isAutoCollapseEnabled;
    private static bool _isWindowBackdropEnabled = true;
    private static int _panelBlurRadius = RouteConfiguration.DefaultPanelBlurRadius;
    private static int _panelWidth;
    private static BackdropMaterialMode _backdropMaterialMode = RouteConfiguration.DefaultBackdropMaterialMode;
    private static VolumeTrackStyle _volumeTrackStyle;
    private static bool _isLoaded;
    private static bool _isMediaPlayerFeatureEnabled;
    private static bool _isRouteHeaderHidden;

    public static event EventHandler? MediaFeatureChanged;

    public static event EventHandler? WindowBackdropChanged;

    public static event EventHandler? VolumeTrackStyleChanged;

    public static event EventHandler? RouteHeaderVisibilityChanged;

    public static int DefaultDelayMilliseconds
    {
        get
        {
            lock (SyncRoot)
            {
                EnsureLoadedCore();
                return _defaultDelayMilliseconds;
            }
        }
    }

    public static bool IsMediaPlayerFeatureEnabled
    {
        get
        {
            lock (SyncRoot)
            {
                EnsureLoadedCore();
                return _isMediaPlayerFeatureEnabled;
            }
        }
    }

    public static bool IsAutoCollapseEnabled
    {
        get
        {
            lock (SyncRoot)
            {
                EnsureLoadedCore();
                return _isAutoCollapseEnabled;
            }
        }
    }

    public static bool IsWindowBackdropEnabled
    {
        get
        {
            lock (SyncRoot)
            {
                EnsureLoadedCore();
                return _isWindowBackdropEnabled;
            }
        }
    }

    public static int PanelWidth
    {
        get
        {
            lock (SyncRoot)
            {
                EnsureLoadedCore();
                return _panelWidth;
            }
        }
    }

    public static int PanelBlurRadius
    {
        get
        {
            lock (SyncRoot)
            {
                EnsureLoadedCore();
                return _panelBlurRadius;
            }
        }
    }

    public static BackdropMaterialMode BackdropMaterialMode
    {
        get
        {
            lock (SyncRoot)
            {
                EnsureLoadedCore();
                return _backdropMaterialMode;
            }
        }
    }

    public static VolumeTrackStyle VolumeTrackStyle
    {
        get
        {
            lock (SyncRoot)
            {
                EnsureLoadedCore();
                return _volumeTrackStyle;
            }
        }
    }

    public static bool IsRouteHeaderHidden
    {
        get
        {
            lock (SyncRoot)
            {
                EnsureLoadedCore();
                return _isRouteHeaderHidden;
            }
        }
    }

    public static RouteConfiguration CreateConfiguration(
        IReadOnlyList<AudioDeviceInfo> devices,
        IReadOnlyList<AudioSessionInfo> sessions,
        IReadOnlyList<MonitorInfo> monitors)
        => CreateConfiguration(devices, sessions, monitors, out _);

    public static RouteConfiguration CreateConfiguration(
        IReadOnlyList<AudioDeviceInfo> devices,
        IReadOnlyList<AudioSessionInfo> sessions,
        IReadOnlyList<MonitorInfo> monitors,
        out long routingStateVersion)
    {
        lock (SyncRoot)
        {
            EnsureLoadedCore();
            UpdateEnvironmentCore(devices, monitors);

            var addedApplication = false;
            var activeSettings = new List<AppRouteSettings>();
            foreach (var session in sessions
                         .GroupBy(item => item.App.StableId, StringComparer.Ordinal)
                         .Select(group => group.First()))
            {
                var currentDeviceId = ResolveAvailableDeviceId(session.OutputDeviceId);
                if (!AppSettings.TryGetValue(session.App.StableId, out var settings))
                {
                    settings = new AppRouteSettings(
                        session.App,
                        AppRouteMode.FollowSystem,
                        currentDeviceId,
                        null,
                        currentDeviceId);
                    addedApplication = true;
                }
                else
                {
                    settings = settings with
                    {
                        Identity = session.App,
                        LastOutputDeviceId = currentDeviceId,
                    };
                }

                AppSettings[session.App.StableId] = settings;
                activeSettings.Add(settings.Mode == AppRouteMode.Manual
                    ? settings with { ManualDeviceId = ResolveAvailableDeviceId(settings.ManualDeviceId) }
                    : settings);
            }

            if (addedApplication)
            {
                TrySaveCore();
            }

            var runtimeMappings = MonitorMappings
                .Select(mapping => mapping.IsPresent
                    ? mapping with { OutputDeviceId = ResolveOptionalAvailableDeviceId(mapping.OutputDeviceId) }
                    : mapping)
                .Select(mapping => mapping.RequiresConfirmation || !MonitorBindingResolver.CanBind(mapping.HardwareIdentity)
                    ? mapping with { OutputDeviceId = null }
                    : mapping)
                .ToArray();

            routingStateVersion = _routingStateVersion;
            return new RouteConfiguration(
                TimeSpan.FromMilliseconds(_defaultDelayMilliseconds),
                activeSettings,
                runtimeMappings,
                _isMediaPlayerFeatureEnabled,
                _isAutoCollapseEnabled,
                DeviceGroupExpansionStates.ToDictionary(
                    pair => pair.Key,
                    pair => pair.Value,
                    StringComparer.Ordinal),
                _isWindowBackdropEnabled,
                _panelBlurRadius,
                _backdropMaterialMode,
                _volumeTrackStyle,
                _panelWidth,
                _isRouteHeaderHidden);
        }
    }

    public static bool IsDeviceGroupExpanded(string deviceId)
    {
        lock (SyncRoot)
        {
            EnsureLoadedCore();
            return !DeviceGroupExpansionStates.TryGetValue(deviceId, out var isExpanded)
                || isExpanded;
        }
    }

    public static void SetDeviceGroupExpanded(string deviceId, bool isExpanded)
    {
        lock (SyncRoot)
        {
            EnsureLoadedCore();
            if (DeviceGroupExpansionStates.TryGetValue(deviceId, out var current)
                && current == isExpanded)
            {
                return;
            }

            DeviceGroupExpansionStates[deviceId] = isExpanded;
            TrySaveCore();
        }
    }

    public static void SetAppMode(string stableId, AppRouteMode mode)
    {
        lock (SyncRoot)
        {
            EnsureLoadedCore();
            if (!AppSettings.TryGetValue(stableId, out var settings))
            {
                return;
            }

            var manualDeviceId = mode == AppRouteMode.Manual
                ? ResolveAvailableDeviceId(settings.ManualDeviceId ?? settings.LastOutputDeviceId)
                : settings.ManualDeviceId;
            AppSettings[stableId] = settings with { Mode = mode, ManualDeviceId = manualDeviceId };
            _routingStateVersion++;
            TrySaveCore();
        }
    }

    public static void SetManualDevice(string stableId, string? deviceId)
    {
        lock (SyncRoot)
        {
            EnsureLoadedCore();
            if (AppSettings.TryGetValue(stableId, out var settings))
            {
                AppSettings[stableId] = settings with { ManualDeviceId = ResolveAvailableDeviceId(deviceId) };
                _routingStateVersion++;
                TrySaveCore();
            }
        }
    }

    public static void SetDefaultDelayMilliseconds(int milliseconds)
    {
        lock (SyncRoot)
        {
            EnsureLoadedCore();
            _defaultDelayMilliseconds = Math.Clamp(milliseconds, 0, 5000);
            TrySaveCore();
        }
    }

    public static void SetMediaPlayerFeatureEnabled(bool isEnabled)
    {
        lock (SyncRoot)
        {
            EnsureLoadedCore();
            _isMediaPlayerFeatureEnabled = isEnabled;
            TrySaveCore();
        }

        MediaFeatureChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void SetAutoCollapseEnabled(bool isEnabled)
    {
        lock (SyncRoot)
        {
            EnsureLoadedCore();
            _isAutoCollapseEnabled = isEnabled;
            TrySaveCore();
        }
    }

    public static void SetWindowBackdropEnabled(bool isEnabled)
    {
        lock (SyncRoot)
        {
            EnsureLoadedCore();
            _isWindowBackdropEnabled = isEnabled;
            TrySaveCore();
        }

        WindowBackdropChanged?.Invoke(null, EventArgs.Empty);
    }

    public static bool SetPanelWidth(int width)
    {
        lock (SyncRoot)
        {
            EnsureLoadedCore();
            var normalized = Math.Clamp(width, RouteConfiguration.MinimumPanelWidth, RouteConfiguration.MaximumPanelWidth);
            if (_panelWidth == normalized)
            {
                return false;
            }

            _panelWidth = normalized;
            TrySaveCore();
            return true;
        }
    }

    public static void SetPanelBlurRadius(int radius)
    {
        lock (SyncRoot)
        {
            EnsureLoadedCore();
            var normalized = Math.Clamp(
                radius,
                MinimumPanelBlurRadius,
                MaximumPanelBlurRadius);
            if (_panelBlurRadius == normalized)
            {
                return;
            }

            _panelBlurRadius = normalized;
            TrySaveCore();
        }

        WindowBackdropChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void SetBackdropMaterialMode(BackdropMaterialMode mode)
    {
        lock (SyncRoot)
        {
            EnsureLoadedCore();
            if (!Enum.IsDefined(mode))
            {
                mode = RouteConfiguration.DefaultBackdropMaterialMode;
            }

            if (_backdropMaterialMode == mode)
            {
                return;
            }

            _backdropMaterialMode = mode;
            TrySaveCore();
        }

        WindowBackdropChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void SetVolumeTrackStyle(VolumeTrackStyle style)
    {
        if (!Enum.IsDefined(style))
        {
            style = RouteConfiguration.DefaultVolumeTrackStyle;
        }

        lock (SyncRoot)
        {
            EnsureLoadedCore();
            if (_volumeTrackStyle == style)
            {
                return;
            }

            _volumeTrackStyle = style;
            TrySaveCore();
        }

        VolumeTrackStyleChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void SetRouteHeaderHidden(bool isHidden)
    {
        lock (SyncRoot)
        {
            EnsureLoadedCore();
            if (_isRouteHeaderHidden == isHidden)
            {
                return;
            }

            _isRouteHeaderHidden = isHidden;
            TrySaveCore();
        }

        RouteHeaderVisibilityChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void UpdateEnvironment(
        IReadOnlyList<AudioDeviceInfo> devices,
        IReadOnlyList<MonitorInfo> monitors)
    {
        lock (SyncRoot)
        {
            EnsureLoadedCore();
            UpdateEnvironmentCore(devices, monitors);
        }
    }

    public static IReadOnlyList<AudioDeviceInfo> GetDevices()
    {
        lock (SyncRoot)
        {
            EnsureLoadedCore();
            return _devices.ToArray();
        }
    }

    public static IReadOnlyList<MonitorInfo> GetMonitors()
    {
        lock (SyncRoot)
        {
            EnsureLoadedCore();
            return _monitors.ToArray();
        }
    }

    internal static long GetRoutingStateVersion()
    {
        lock (SyncRoot)
        {
            EnsureLoadedCore();
            return _routingStateVersion;
        }
    }

    public static IReadOnlyList<MonitorDeviceMapping> GetMonitorMappings()
    {
        lock (SyncRoot)
        {
            EnsureLoadedCore();
            return MonitorMappings.ToArray();
        }
    }

    public static void SetMonitorMapping(
        string monitorId,
        string? deviceId,
        string? savedOutputDeviceName = null,
        MonitorHardwareIdentity? expectedIdentity = null)
    {
        lock (SyncRoot)
        {
            EnsureLoadedCore();
            var index = MonitorMappings.FindIndex(mapping =>
                mapping.IsPresent &&
                MonitorBindingResolver.CanBind(mapping.HardwareIdentity) &&
                string.Equals(mapping.MonitorId, monitorId, StringComparison.Ordinal) &&
                (expectedIdentity is null || mapping.HardwareIdentity == expectedIdentity));
            if (index >= 0)
            {
                var normalizedDeviceId = PreserveConfiguredDeviceId(deviceId);
                var resolvedOutputDeviceName = string.IsNullOrWhiteSpace(normalizedDeviceId)
                    ? null
                    : savedOutputDeviceName
                        ?? _devices.FirstOrDefault(device =>
                            string.Equals(device.Id, normalizedDeviceId, StringComparison.OrdinalIgnoreCase))?.DisplayName
                        ?? MonitorMappings[index].SavedOutputDeviceName;

                MonitorMappings[index] = MonitorMappings[index] with
                {
                    // Keep the user's binding even when Core Audio is temporarily
                    // rebuilding its endpoint list. Runtime routing still filters
                    // unavailable devices in CreateConfiguration.
                    OutputDeviceId = normalizedDeviceId,
                    SavedOutputDeviceName = resolvedOutputDeviceName,
                    RequiresConfirmation = false,
                };
                _routingStateVersion++;
                TrySaveCore();
            }
        }
    }

    public static void UpdateMonitorDeviceName(
        string monitorId,
        string deviceId,
        string savedOutputDeviceName,
        MonitorHardwareIdentity? expectedIdentity)
    {
        lock (SyncRoot)
        {
            EnsureLoadedCore();
            var index = MonitorMappings.FindIndex(mapping =>
                mapping.IsPresent && mapping.HardwareIdentity == expectedIdentity &&
                string.Equals(mapping.MonitorId, monitorId, StringComparison.Ordinal) &&
                string.Equals(mapping.OutputDeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
            if (index >= 0 && MonitorMappings[index].SavedOutputDeviceName != savedOutputDeviceName)
            {
                MonitorMappings[index] = MonitorMappings[index] with { SavedOutputDeviceName = savedOutputDeviceName };
                TrySaveCore();
            }
        }
    }

    internal static void ConfigureStoreForTests(JsonRouteConfigurationStore configurationStore)
    {
        lock (SyncRoot)
        {
            _configurationStore = configurationStore;
            _isLoaded = false;
            _devices = [];
            _monitors = [];
            _routingStateVersion = 0;
            _isWindowBackdropEnabled = true;
            _panelBlurRadius = RouteConfiguration.DefaultPanelBlurRadius;
            _backdropMaterialMode = RouteConfiguration.DefaultBackdropMaterialMode;
            _isRouteHeaderHidden = false;
            AppSettings.Clear();
            DeviceGroupExpansionStates.Clear();
            MonitorMappings.Clear();
        }
    }

    private static void EnsureLoadedCore()
    {
        if (_isLoaded)
        {
            return;
        }

        RouteConfiguration configuration;
        try
        {
            configuration = _configurationStore.LoadAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (IOException)
        {
            configuration = RouteConfiguration.CreateDefault();
        }
        catch (UnauthorizedAccessException)
        {
            configuration = RouteConfiguration.CreateDefault();
        }

        _defaultDelayMilliseconds = Math.Clamp(
            (int)configuration.DefaultSwitchDelay.TotalMilliseconds,
            0,
            5000);
        _isMediaPlayerFeatureEnabled = configuration.IsMediaPlayerFeatureEnabled;
        _isAutoCollapseEnabled = configuration.IsAutoCollapseEnabled;
        _isWindowBackdropEnabled = configuration.IsWindowBackdropEnabled;
        _panelWidth = Math.Clamp(configuration.PanelWidth, RouteConfiguration.MinimumPanelWidth, RouteConfiguration.MaximumPanelWidth);
        _panelBlurRadius = Math.Clamp(
            configuration.PanelBlurRadius,
            MinimumPanelBlurRadius,
            MaximumPanelBlurRadius);
        _backdropMaterialMode = Enum.IsDefined(configuration.BackdropMaterialMode)
            ? configuration.BackdropMaterialMode
            : RouteConfiguration.DefaultBackdropMaterialMode;
        _volumeTrackStyle = Enum.IsDefined(configuration.VolumeTrackStyle)
            ? configuration.VolumeTrackStyle
            : RouteConfiguration.DefaultVolumeTrackStyle;
        _isRouteHeaderHidden = configuration.IsRouteHeaderHidden;

        AppSettings.Clear();
        foreach (var settings in configuration.Apps)
        {
            AppSettings[settings.Identity.StableId] = settings;
        }

        DeviceGroupExpansionStates.Clear();
        if (configuration.DeviceGroupExpansionStates is not null)
        {
            foreach (var pair in configuration.DeviceGroupExpansionStates)
            {
                DeviceGroupExpansionStates[pair.Key] = pair.Value;
            }
        }

        MonitorMappings.Clear();
        MonitorMappings.AddRange(configuration.MonitorMappings.Select(mapping => mapping with { IsPresent = false }));
        _isLoaded = true;
    }

    private static void TrySaveCore()
    {
        var configuration = new RouteConfiguration(
            TimeSpan.FromMilliseconds(_defaultDelayMilliseconds),
            AppSettings.Values.ToArray(),
            MonitorMappings.ToArray(),
            _isMediaPlayerFeatureEnabled,
            _isAutoCollapseEnabled,
            DeviceGroupExpansionStates.ToDictionary(
                pair => pair.Key,
                pair => pair.Value,
                StringComparer.Ordinal),
            _isWindowBackdropEnabled,
            _panelBlurRadius,
            _backdropMaterialMode,
            _volumeTrackStyle,
            _panelWidth,
            _isRouteHeaderHidden);

        try
        {
            _configurationStore.SaveAsync(configuration, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string? ResolveAvailableDeviceId(string? deviceId)
    {
        return ResolveOptionalAvailableDeviceId(deviceId)
            ?? _devices.FirstOrDefault(device => device.IsSystemDefault)?.Id
            ?? _devices.FirstOrDefault()?.Id;
    }

    private static string? ResolveOptionalAvailableDeviceId(string? deviceId)
    {
        return string.IsNullOrWhiteSpace(deviceId)
            ? null
            : _devices.FirstOrDefault(device =>
                string.Equals(device.Id, deviceId, StringComparison.OrdinalIgnoreCase))?.Id;
    }

    private static string? PreserveConfiguredDeviceId(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return null;
        }

        return _devices.FirstOrDefault(device =>
            string.Equals(device.Id, deviceId, StringComparison.OrdinalIgnoreCase))?.Id
            ?? deviceId;
    }

    private static void UpdateEnvironmentCore(
        IReadOnlyList<AudioDeviceInfo> devices,
        IReadOnlyList<MonitorInfo> monitors)
    {
        _devices = devices.Where(device => device.IsAvailable).ToArray();
        _monitors = monitors.ToArray();
        SyncMonitorMappings(monitors);
    }

    private static void SyncMonitorMappings(IReadOnlyList<MonitorInfo> monitors)
    {
        var synchronized = MonitorBindingResolver.Synchronize(MonitorMappings, monitors);
        if (MonitorMappings.SequenceEqual(synchronized))
        {
            return;
        }

        MonitorMappings.Clear();
        MonitorMappings.AddRange(synchronized);
        _routingStateVersion++;
        TrySaveCore();
    }

    private static string GetDefaultConfigurationPath()
    {
        var path = SharedConfigurationPaths.GetSoundViewSettingsPath();
        return path;
    }

}
