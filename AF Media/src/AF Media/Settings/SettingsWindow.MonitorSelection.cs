using System.Windows;
using System.Windows.Controls;
using AFMedia.Interop;
using AFMedia.Models;
using AFMedia.Services;
using SoundView.Core.Models;
using Loc = AFMedia.Services.Localization;

namespace AFMedia.Settings;

public partial class SettingsWindow
{
    private sealed record ScreenChoice(MonitorSelection? Selection);

    internal Func<string?, (NativeMethods.Rect Bounds, double Scale)?> MonitorWorkAreaProvider { private get; init; }
        = TaskbarLocator.GetMonitorWorkArea;

    private void MonitorCatalog_OnChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isInitialized)
            {
                return;
            }

            PopulateScreenComboBox(_coordinator.Current.Window);
            if (LayoutEditorPage.IsVisible && !_layoutEditorResizeInProgress && !_layoutEditorMoveInProgress)
            {
                if (ResolveCurrentLayoutProfile() != _layoutEditorProfileKey)
                {
                    SyncLayoutEditor();
                }
                else
                {
                    RefreshLayoutProperties();
                }
            }
        });
    }

    private void PopulateScreenComboBox(WindowSettings settings)
    {
        var wasSyncing = _isSyncing;
        _isSyncing = true;
        try
        {
            ScreenComboBox.Items.Clear();
            var automatic = AddScreenOption(Loc.Get("Settings.Layout.ScreenAuto"), new ScreenChoice(null));
            var monitors = _monitorCatalog.Current;
            var selectedMonitor = MonitorSelectionService.Resolve(settings, monitors);
            ComboBoxItem? fixedOption = null;
            foreach (var monitor in monitors.OrderBy(monitor => TaskbarLocator.GetDisplayNumber(monitor.Id)))
            {
                var selection = MonitorSelectionService.CreateSelection(monitor);
                var selectable = selection is not null && string.Equals(monitor.Id,
                    MonitorSelectionService.Resolve(settings with { PreferredMonitor = selection }, monitors)?.Id,
                    StringComparison.OrdinalIgnoreCase);
                var label = FormatMonitorLabel(monitor);
                var item = selectable
                    ? AddScreenOption(label, new ScreenChoice(selection))
                    : AddScreenOption(label + Loc.Get("Settings.Layout.ScreenCannotBind"));
                if (settings.PreferredMonitor is not null && selectable &&
                    string.Equals(monitor.Id, selectedMonitor?.Id, StringComparison.OrdinalIgnoreCase))
                {
                    fixedOption = item;
                }
            }

            if (MonitorSelectionService.RequiresMonitorConfirmation(settings))
            {
                var oldScreen = settings.PreferredMonitor?.DisplayName;
                if (string.IsNullOrWhiteSpace(oldScreen))
                {
                    oldScreen = settings.PreferredScreenIndex > 0
                        ? Loc.Get("Settings.Layout.ScreenItem", settings.PreferredScreenIndex)
                        : Loc.Get("Settings.Layout.Screen");
                }
                fixedOption = AddScreenOption(Loc.Get("Settings.Layout.ScreenSelectAgain", oldScreen));
            }
            else if (settings.PreferredMonitor is { } preferred && fixedOption is null)
            {
                var suffix = _monitorCatalog.IsInitialized
                    ? "Settings.Layout.ScreenMissing"
                    : "Settings.Layout.ScreenChecking";
                fixedOption = AddScreenOption(preferred.DisplayName + Loc.Get(suffix));
            }

            ScreenComboBox.SelectedItem = fixedOption ?? automatic;
            ScreenComboBox.ToolTip = (ScreenComboBox.SelectedItem as ComboBoxItem)?.Content;
        }
        finally
        {
            _isSyncing = wasSyncing;
        }
    }

    private ComboBoxItem AddScreenOption(string text, ScreenChoice? choice = null)
    {
        var item = new ComboBoxItem
        {
            Content = text,
            IsEnabled = choice is not null,
            Tag = choice,
            ToolTip = text
        };
        ToolTipService.SetShowOnDisabled(item, true);
        ScreenComboBox.Items.Add(item);
        return item;
    }

    private static string FormatMonitorLabel(MonitorInfo monitor)
    {
        var screenNumber = TaskbarLocator.GetDisplayNumber(monitor.Id);
        var screen = screenNumber > 0 ? Loc.Get("Settings.Layout.ScreenItem", screenNumber) : monitor.Id;
        var resolution = $"{monitor.Right - monitor.Left} × {monitor.Bottom - monitor.Top}";
        return monitor.DisplayName == monitor.Id || string.IsNullOrWhiteSpace(monitor.DisplayName)
            ? Loc.Get("Settings.Layout.ScreenItemFormat", screen, resolution)
            : Loc.Get("Settings.Layout.ScreenNamedItemFormat", screen, monitor.DisplayName, resolution);
    }

    private void ScreenComboBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncing || !_isInitialized ||
            ScreenComboBox.SelectedItem is not ComboBoxItem { Tag: ScreenChoice choice })
        {
            return;
        }

        var current = _coordinator.Current.Window;
        var next = current with { PreferredScreenIndex = 0, PreferredMonitor = null };
        MonitorInfo? monitor = null;
        if (choice.Selection is { } selection)
        {
            monitor = MonitorSelectionService.Resolve(current with { PreferredMonitor = selection }, _monitorCatalog.Current);
            if (monitor is null || MonitorSelectionService.CreateSelection(monitor) is not { } resolved)
            {
                PopulateScreenComboBox(current);
                return;
            }

            next = next with { PreferredScreenIndex = TaskbarLocator.GetDisplayNumber(monitor.Id), PreferredMonitor = resolved };
        }

        TryUpdate(() =>
        {
            if (monitor is not null && current.PreferredMonitor is null && current.PreferredScreenIndex > 0 &&
                MonitorSelectionService.GetPlacementKey(next.PreferredMonitor?.Identity) is { } key)
            {
                _coordinator.UpdatePlacement(MigrateLegacyMonitorPlacement(current, monitor.Id, key));
            }
            _coordinator.UpdateWindow(next);
        });
    }

    private PlacementSettings MigrateLegacyMonitorPlacement(WindowSettings settings, string deviceName, string key)
    {
        var placements = _coordinator.Current.Placement.MigrateScreenPlacement(settings.PreferredScreenIndex, key);
        var placement = placements.GetMonitorPlacement(key);
        if (placement.FloatingOffsetXDip.HasValue || placement.FloatingOffsetYDip.HasValue ||
            settings.FloatingLeft is not { } left || settings.FloatingTop is not { } top ||
            MonitorWorkAreaProvider(deviceName) is not { } target ||
            left < target.Bounds.Left || left >= target.Bounds.Right ||
            top < target.Bounds.Top || top >= target.Bounds.Bottom)
        {
            return placements;
        }

        return placements.WithMonitorPlacement(key, placement with
        {
            FloatingOffsetXDip = (int)Math.Round((left - target.Bounds.Left) / target.Scale),
            FloatingOffsetYDip = (int)Math.Round((top - target.Bounds.Top) / target.Scale)
        });
    }

    private string? ResolveSettingsTaskbarDevice()
    {
        return MonitorSelectionService.Resolve(_coordinator.Current.Window, _monitorCatalog.Current)?.Id;
    }
}
