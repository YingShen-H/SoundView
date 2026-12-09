using SoundView.Core.Configuration;
using SoundView.Core.Models;

namespace SoundView.App.ViewModels;

public static class RoutePrototypeState
{
    private static readonly object SyncRoot = new();
    private static readonly AudioDeviceInfo DefaultDevice = new("device:realtek", "扬声器 Realtek", true, true);
    private static readonly AudioDeviceInfo SonyDevice = new("device:sony", "耳机 Sony WH-1000XM5", false, true);
    private static readonly AudioDeviceInfo HdmiDevice = new("device:hdmi", "HDMI 显示器音频", false, true);
    private static readonly AppIdentity Edge = new("exe:edge", "Edge", @"C:\Edge\msedge.exe", null);
    private static readonly AppIdentity Davinci = new("exe:davinci", "DaVinci Resolve", @"C:\Resolve.exe", null);
    private static readonly AppIdentity Spotify = new("exe:spotify", "Spotify", @"C:\Spotify.exe", null);
    private static readonly AppIdentity Game = new("exe:game", "Game.exe", @"C:\Game.exe", null);
    private static readonly List<AppRouteSettings> Apps =
    [
        new AppRouteSettings(Edge, AppRouteMode.FollowSystem, null, null, null),
        new AppRouteSettings(Davinci, AppRouteMode.Auto, null, null, DefaultDevice.Id),
        new AppRouteSettings(Spotify, AppRouteMode.Manual, SonyDevice.Id, null, SonyDevice.Id),
        new AppRouteSettings(Game, AppRouteMode.Auto, null, null, SonyDevice.Id)
    ];
    private static readonly List<MonitorDeviceMapping> MonitorMappings = [];

    public static int DefaultDelayMilliseconds { get; private set; } = RouteConfiguration.DefaultSwitchDelayMilliseconds;

    public static IReadOnlyList<AudioDeviceInfo> GetDevices()
    {
        return [DefaultDevice, SonyDevice, HdmiDevice];
    }

    public static RouteConfiguration CreateConfiguration()
    {
        return CreateConfiguration([]);
    }

    public static RouteConfiguration CreateConfiguration(IReadOnlyList<MonitorInfo> monitors)
    {
        lock (SyncRoot)
        {
            SyncMonitorMappings(monitors);

            return new RouteConfiguration(
                TimeSpan.FromMilliseconds(DefaultDelayMilliseconds),
                Apps.Select(NormalizeManualDevice).ToArray(),
                MonitorMappings.ToArray());
        }
    }

    public static IReadOnlyList<MonitorDeviceMapping> GetMonitorMappings()
    {
        return GetMonitorMappings([]);
    }

    public static IReadOnlyList<MonitorDeviceMapping> GetMonitorMappings(IReadOnlyList<MonitorInfo> monitors)
    {
        lock (SyncRoot)
        {
            SyncMonitorMappings(monitors);
            return MonitorMappings.ToArray();
        }
    }

    public static void SetDefaultDelayMilliseconds(int milliseconds)
    {
        lock (SyncRoot)
        {
            DefaultDelayMilliseconds = Math.Clamp(milliseconds, 0, 5000);
        }
    }

    public static void SetAppMode(string stableId, AppRouteMode mode)
    {
        lock (SyncRoot)
        {
            var index = Apps.FindIndex(app => string.Equals(app.Identity.StableId, stableId, StringComparison.Ordinal));
            if (index < 0)
            {
                return;
            }

            Apps[index] = Apps[index] with { Mode = mode };
        }
    }

    public static void SetManualDevice(string stableId, int selectedDeviceIndex)
    {
        SetManualDevice(stableId, ManualDeviceIndexToId(selectedDeviceIndex));
    }

    public static void SetManualDevice(string stableId, string? deviceId)
    {
        lock (SyncRoot)
        {
            var index = Apps.FindIndex(app => string.Equals(app.Identity.StableId, stableId, StringComparison.Ordinal));
            if (index < 0)
            {
                return;
            }

            Apps[index] = Apps[index] with { ManualDeviceId = deviceId };
        }
    }

    public static void SetMonitorMapping(string monitorId, int selectedDeviceIndex)
    {
        lock (SyncRoot)
        {
            var index = MonitorMappings.FindIndex(mapping =>
                string.Equals(mapping.MonitorId, monitorId, StringComparison.Ordinal));
            if (index < 0 || index >= MonitorMappings.Count)
            {
                return;
            }

            MonitorMappings[index] = MonitorMappings[index] with { OutputDeviceId = DeviceIndexToId(selectedDeviceIndex) };
        }
    }

    public static int DeviceIdToIndex(string? deviceId)
    {
        return deviceId switch
        {
            "device:realtek" => 1,
            "device:sony" => 2,
            "device:hdmi" => 3,
            _ => 0
        };
    }

    public static int ManualDeviceIdToIndex(string? deviceId)
    {
        return deviceId switch
        {
            "device:sony" => 1,
            "device:hdmi" => 2,
            _ => 0
        };
    }

    private static string ManualDeviceIndexToId(int selectedDeviceIndex)
    {
        return selectedDeviceIndex switch
        {
            1 => SonyDevice.Id,
            2 => HdmiDevice.Id,
            _ => DefaultDevice.Id
        };
    }

    private static string? DeviceIndexToId(int selectedDeviceIndex)
    {
        return selectedDeviceIndex switch
        {
            1 => DefaultDevice.Id,
            2 => SonyDevice.Id,
            3 => HdmiDevice.Id,
            _ => null
        };
    }

    private static AppRouteSettings NormalizeManualDevice(AppRouteSettings settings)
    {
        if (settings.Mode != AppRouteMode.Manual || IsKnownDevice(settings.ManualDeviceId))
        {
            return settings;
        }

        return settings with { ManualDeviceId = DefaultDevice.Id };
    }

    private static bool IsKnownDevice(string? deviceId)
    {
        return string.Equals(deviceId, DefaultDevice.Id, StringComparison.Ordinal)
            || string.Equals(deviceId, SonyDevice.Id, StringComparison.Ordinal)
            || string.Equals(deviceId, HdmiDevice.Id, StringComparison.Ordinal);
    }

    private static void SyncMonitorMappings(IReadOnlyList<MonitorInfo> monitors)
    {
        if (monitors.Count == 0)
        {
            if (MonitorMappings.Count == 0)
            {
                MonitorMappings.Add(new MonitorDeviceMapping("prototype:monitor:1", "显示器 1", DefaultDevice.Id, false));
                MonitorMappings.Add(new MonitorDeviceMapping("prototype:monitor:2", "显示器 2", SonyDevice.Id, false));
                MonitorMappings.Add(new MonitorDeviceMapping("prototype:monitor:3", "显示器 3", HdmiDevice.Id, false));
            }

            return;
        }

        var existingById = MonitorMappings.ToDictionary(mapping => mapping.MonitorId, StringComparer.Ordinal);
        MonitorMappings.Clear();

        for (var index = 0; index < monitors.Count; index++)
        {
            var monitor = monitors[index];
            var outputDeviceId = existingById.TryGetValue(monitor.Id, out var existing)
                ? existing.OutputDeviceId
                : DefaultDeviceForMonitorIndex(index);
            MonitorMappings.Add(new MonitorDeviceMapping(monitor.Id, monitor.DisplayName, outputDeviceId, true));
        }
    }

    private static string? DefaultDeviceForMonitorIndex(int index)
    {
        return index switch
        {
            0 => DefaultDevice.Id,
            1 => SonyDevice.Id,
            2 => HdmiDevice.Id,
            _ => null
        };
    }
}
