using SoundView.Core.Models;

namespace SoundView.Core.Routing;

public sealed record DeviceAppGroup(AudioDeviceInfo Device, IReadOnlyList<RuntimeRouteState> Apps);

public static class DeviceGrouping
{
    public static IReadOnlyList<DeviceAppGroup> GroupByDevice(
        IReadOnlyList<AudioDeviceInfo> devices,
        IReadOnlyList<AppRouteSettings> settings,
        IReadOnlyList<RuntimeRouteState> states)
    {
        if (devices.Count == 0)
        {
            return [];
        }

        var deviceById = devices.ToDictionary(device => device.Id, StringComparer.Ordinal);
        var defaultDevice = devices.FirstOrDefault(device => device.IsSystemDefault) ?? devices[0];
        var settingsById = settings.ToDictionary(item => item.Identity.StableId, StringComparer.Ordinal);

        var groupedStates = states
            .Select(state =>
            {
                var mode = settingsById.TryGetValue(state.Identity.StableId, out var setting)
                    ? setting.Mode
                    : AppRouteMode.FollowSystem;
                var groupDeviceId = mode switch
                {
                    AppRouteMode.FollowSystem => defaultDevice.Id,
                    AppRouteMode.Manual when !string.IsNullOrWhiteSpace(setting?.ManualDeviceId) => setting.ManualDeviceId,
                    _ => state.CurrentOutputDeviceId
                };

                if (string.IsNullOrWhiteSpace(groupDeviceId) || !deviceById.ContainsKey(groupDeviceId))
                {
                    groupDeviceId = defaultDevice.Id;
                }

                return (GroupDeviceId: groupDeviceId, State: state);
            })
            .GroupBy(item => item.GroupDeviceId, StringComparer.Ordinal)
            .Select(group =>
            {
                var device = deviceById[group.Key];
                var apps = group
                    .Select(item => item.State)
                    .OrderBy(app => app.Identity.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                    .ToArray();

                return new DeviceAppGroup(device, apps);
            })
            .OrderByDescending(group => group.Device.IsSystemDefault)
            .ThenBy(group => group.Device.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

        return groupedStates;
    }
}
