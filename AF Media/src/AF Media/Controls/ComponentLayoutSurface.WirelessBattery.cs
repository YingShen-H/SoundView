using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AFMedia.Components.Plugins;
using AFMedia.Components.Wpf.Plugins.WirelessBattery;
using AFMedia.Models;
using AFMedia.Services;
using Loc = AFMedia.Services.Localization;

namespace AFMedia.Controls;

internal sealed partial class ComponentLayoutSurface
{
    internal bool IsPreview { get; init; }

    private bool _hasBatterySnapshot;
    private readonly List<WirelessBatteryViewModel> _batteryWidgets = [];
    private readonly Dictionary<string, DispatcherTimer> _batteryTimers = new(StringComparer.Ordinal);
    private readonly List<BatterySlot> _batterySlots = [];
    private IReadOnlyList<WirelessDeviceBatteryInfo> _carouselDevices = [];

    internal static IReadOnlyList<WirelessDeviceBatteryInfo> GetCarouselDevices(
        WirelessBatteryPluginSettings settings, IReadOnlyList<WirelessDeviceBatteryInfo> devices) =>
        devices.Where(device => (device.Connected || device.Asleep) &&
                !string.IsNullOrWhiteSpace(device.Key) && !settings.GetDevicePreferences(device.Key).HiddenInList)
            .DistinctBy(device => device.Key, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    internal static IReadOnlyList<WirelessDeviceBatteryInfo> GetAvailableCarouselDevices(
        WirelessBatteryPluginSettings settings, IReadOnlyList<WirelessDeviceBatteryInfo> devices) =>
        GetCarouselDevices(settings, devices).Where(IsCarouselDeviceAvailable).ToArray();

    private static bool IsCarouselDeviceAvailable(WirelessDeviceBatteryInfo device) =>
        device.Connected && !device.Asleep &&
        (device.IsCooler || !WirelessBatteryLevelText.IsUnreadable(device));

    private void AutomaticBattery_OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_designMode || _disposed || e.Delta == 0 ||
            sender is not ContentControl { Content: WirelessBatteryViewModel { IsEnabled: true } battery }) return;

        e.Handled = true;
        var steps = WheelInput.GetStepCount(e.Delta);
        AdvanceBattery(battery, e.Delta > 0 ? -steps : steps);
    }

    private void OnBatteryTimerTick(object? sender, EventArgs e)
    {
        if (_disposed || _designMode || sender is not DispatcherTimer
            { Tag: WirelessBatteryViewModel { IsEnabled: true } battery } ||
            battery.IsHoverCardOpen || _widgetViews[battery.InstanceId].IsMouseOver) return;

        AdvanceBattery(battery, 1);
    }

    private void AdvanceBattery(WirelessBatteryViewModel battery, int steps)
    {
        var devices = IncludedDevices(battery, _carouselDevices);
        if (devices.Count < 2) return;
        var current = FindDeviceIndex(devices, battery.DeviceKey);
        if (current < 0) return;

        var next = devices[WheelInput.MoveCircular(current, steps, devices.Count)];
        _wirelessBatterySelections[battery.InstanceId] = next.Key;
        UpdateBatteryWidget(battery, next);
        WirelessBatterySelectionChanged?.Invoke(battery);
    }

    private static int FindDeviceIndex(IReadOnlyList<WirelessDeviceBatteryInfo> devices, string? key)
    {
        for (var index = 0; index < devices.Count; index++)
        {
            if (string.Equals(devices[index].Key, key, StringComparison.OrdinalIgnoreCase)) return index;
        }
        return -1;
    }

    private static IReadOnlyList<WirelessDeviceBatteryInfo> IncludedDevices(WirelessBatteryViewModel battery,
        IReadOnlyList<WirelessDeviceBatteryInfo> devices) =>
        devices.Where(device => IsCarouselDeviceAvailable(device) &&
            (battery.Settings.ExcludedDeviceKeys is not { Length: > 0 } excluded ||
             !excluded.Contains(device.Key, StringComparer.OrdinalIgnoreCase))).ToArray();

    private IReadOnlyList<WirelessDeviceBatteryInfo> OrderedCarouselDevices()
    {
        var visible = GetAvailableCarouselDevices(_wirelessBatterySettings, _wirelessBatterySnapshot.Devices);
        if (_carouselDevices.Count == 0 || visible.Count < 2) return visible;

        // Keep the previous wheel order when the plugin reorders a poll. Newly
        // connected devices follow the existing ones in their first snapshot order.
        var remaining = visible.ToDictionary(device => device.Key, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<WirelessDeviceBatteryInfo>(visible.Count);
        foreach (var previous in _carouselDevices)
        {
            if (remaining.Remove(previous.Key, out var current)) ordered.Add(current);
        }
        ordered.AddRange(remaining.Values);
        return ordered;
    }

    private WirelessDeviceBatteryInfo? ResolveAutomaticBattery(WirelessBatteryViewModel battery,
        IReadOnlyList<WirelessDeviceBatteryInfo> visible)
    {
        var devices = IncludedDevices(battery, visible);
        if (devices.Count == 0)
        {
            if (_hasBatterySnapshot) _wirelessBatterySelections.Remove(battery.InstanceId);
            return null;
        }

        var hasSelection = _wirelessBatterySelections.TryGetValue(battery.InstanceId, out var selectedKey);
        var key = hasSelection ? selectedKey : battery.DeviceKey;
        var index = FindDeviceIndex(devices, key);
        if (hasSelection && index >= 0) return devices[index];

        // If the displayed device disappeared, walk forward through the last known
        // order, skipping other removals and this widget's exclusions.
        if (key is not null && index < 0)
        {
            var previous = FindDeviceIndex(_carouselDevices, key);
            for (var step = 1; previous >= 0 && step < _carouselDevices.Count; step++)
            {
                var candidate = _carouselDevices[WheelInput.MoveCircular(previous, step, _carouselDevices.Count)];
                var next = FindDeviceIndex(devices, candidate.Key);
                if (next < 0) continue;
                _wirelessBatterySelections[battery.InstanceId] = devices[next].Key;
                return devices[next];
            }
            _wirelessBatterySelections.Remove(battery.InstanceId);
        }

        // Unselected legacy automatic widgets still prefer an awake device.
        return MatchWirelessDevice(battery.Settings, devices);
    }

    private void RefreshWirelessBatteryViews()
    {
        IReadOnlyList<WirelessDeviceBatteryInfo>? visible = null;
        foreach (var battery in _batteryWidgets)
        {
            battery.ColorByBatteryLevel = _wirelessBatterySettings.ColorByBatteryLevel;
            battery.ShowChargingIndicator = _wirelessBatterySettings.ShowChargingIndicator;
            var matched = battery.IsAutomatic
                ? ResolveAutomaticBattery(battery, visible ??= OrderedCarouselDevices())
                : MatchWirelessDevice(battery.Settings, _wirelessBatterySnapshot.Devices);
            UpdateBatteryWidget(battery, matched);
        }
        if (visible is not null) _carouselDevices = visible;
        if (_hasBatterySnapshot)
        {
            foreach (var slot in _batterySlots) slot.Refresh(CellSize);
        }
    }

    private void UpdateBatteryWidget(WirelessBatteryViewModel battery, WirelessDeviceBatteryInfo? matched)
    {
        var fixedDevice = battery.Settings.MatchMode == WirelessBatteryMatchMode.SpecificDevice;
        var offline = fixedDevice && matched is not ({ Connected: true } or { Asleep: true });
        var key = matched?.Key ?? (fixedDevice ? battery.Settings.TargetDeviceKey : null);
        var recommended = matched?.Kind ?? battery.Settings.DeviceCategory.ToString();
        battery.UpdateDeviceIcon(key is null ? null : _wirelessBatterySettings.ResolveIconKind(key, recommended));
        battery.DeviceKey = key;
        battery.DeviceName = matched is null
            ? fixedDevice ? battery.Settings.TargetDeviceName : null
            : _wirelessBatterySettings.ResolveDisplayName(matched);
        battery.LowBatteryThreshold = key is null
            ? _wirelessBatterySettings.DefaultLowThreshold : _wirelessBatterySettings.ResolveLowThreshold(key);
        battery.IsConnected = matched?.Connected == true;
        battery.IsAsleep = matched?.Asleep == true;
        battery.BatteryPercent = offline || matched?.IsCooler == true ? null : matched?.Percent;
        battery.IsCharging = !offline && matched is { IsCooler: false, Charging: true };
        var unreadable = !offline && matched?.Connected == true && WirelessBatteryLevelText.IsUnreadable(matched);
        battery.BatteryStatusToolTip = unreadable ? Loc.Get("Main.Plugin.WirelessBatteryUnreadable") : null;
        if (offline && (_designMode || IsPreview))
        {
            battery.DisplayText = Loc.Get("Main.Plugin.WirelessBatteryOffline");
            _designElements[battery.InstanceId].ToolTip = $"{battery.DeviceName ?? key} ({battery.DisplayText})";
            return;
        }
        if (fixedDevice && (_designMode || IsPreview)) _designElements[battery.InstanceId].ToolTip = null;
        battery.DisplayText = matched?.IsCooler == true ? matched.Cooler?.Rpm.ToString() ?? "—"
            : unreadable ? WirelessBatteryLevelText.Format(matched, compact: true)
            : matched?.LevelText ?? "--%";
    }

    private void RegisterBatteryWidget(WirelessBatteryViewModel battery, FrameworkElement view)
    {
        _batteryWidgets.Add(battery);
        if (_designMode || IsPreview || !battery.IsAutomatic) return;

        view.PreviewMouseWheel += AutomaticBattery_OnPreviewMouseWheel;
        if (!battery.Settings.AutoRotate) return;

        var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(battery.Settings.RotationSeconds),
            Tag = battery
        };
        timer.Tick += OnBatteryTimerTick;
        _batteryTimers.Add(battery.InstanceId, timer);
        timer.Start();
    }

    private void ClearBatteryWidgets()
    {
        foreach (var timer in _batteryTimers.Values)
        {
            timer.Stop();
            timer.Tick -= OnBatteryTimerTick;
        }
        foreach (var battery in _batteryWidgets)
        {
            _widgetViews[battery.InstanceId].PreviewMouseWheel -= AutomaticBattery_OnPreviewMouseWheel;
        }
        _batteryTimers.Clear();
        _batterySlots.Clear();
        _batteryWidgets.Clear();
    }

    private void TrackBatterySlot(LayoutSlot slot, Orientation orientation)
    {
        if (!slot.Children.Any(child => child.Enabled &&
            child is LayoutWidgetElement { Settings: WirelessBatteryWidgetSettings
                { MatchMode: WirelessBatteryMatchMode.SpecificDevice } })) return;

        var vertical = orientation == Orientation.Vertical;
        var frames = new List<BatterySlotFrame>();
        foreach (var widget in slot.Children.OfType<LayoutWidgetElement>())
        {
            if (!widget.Enabled || widget.GridBounds is not { } bounds) continue;
            var battery = _componentViewModels.GetValueOrDefault(widget.InstanceId) as WirelessBatteryViewModel;
            if (battery?.Settings.MatchMode != WirelessBatteryMatchMode.SpecificDevice) battery = null;
            frames.Add(new BatterySlotFrame(_designElements[widget.InstanceId], battery,
                vertical ? bounds.Y : bounds.X, vertical ? bounds.Height : bounds.Width,
                vertical ? bounds.X : bounds.Y, vertical ? bounds.Right : bounds.Bottom));
        }
        _batterySlots.Add(new BatterySlot(vertical, frames.OrderBy(frame => frame.Start).ToArray()));
    }

    private sealed record BatterySlotFrame(FrameworkElement Host, WirelessBatteryViewModel? FixedBattery,
        int Start, int Length, int LaneStart, int LaneEnd);

    private sealed class BatterySlot(bool vertical, BatterySlotFrame[] frames)
    {
        internal void Refresh(int cellSize)
        {
            var changed = false;
            foreach (var frame in frames)
            {
                if (frame.FixedBattery is not { } battery) continue;
                var visibility = battery.IsConnected || battery.IsAsleep ? Visibility.Visible : Visibility.Collapsed;
                if (frame.Host.Visibility == visibility) continue;
                frame.Host.Visibility = visibility;
                changed = true;
            }
            if (!changed) return;

            // Preserve intentional gaps. A spanning widget may only move by the distance
            // freed in every lane it covers, and constrains all following widgets there.
            var shifts = new Dictionary<int, int>();
            foreach (var frame in frames)
            {
                if (frame.Host.Visibility == Visibility.Collapsed)
                {
                    for (var lane = frame.LaneStart; lane < frame.LaneEnd; lane++)
                        shifts[lane] = shifts.GetValueOrDefault(lane) + frame.Length;
                    continue;
                }
                var shift = frame.Start;
                for (var lane = frame.LaneStart; lane < frame.LaneEnd; lane++)
                    shift = Math.Min(shift, shifts.GetValueOrDefault(lane));
                for (var lane = frame.LaneStart; lane < frame.LaneEnd; lane++)
                    shifts[lane] = shift;
                var offset = (frame.Start - shift) * cellSize;
                if (vertical) Canvas.SetTop(frame.Host, offset);
                else Canvas.SetLeft(frame.Host, offset);
            }
        }
    }
}
