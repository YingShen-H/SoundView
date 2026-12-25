using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using AFMedia.Interop;
using AFMedia.Models;
using AFMedia.Services;
using SoundView.Core.Models;
using SoundView.Shared;
using Microsoft.Win32;

namespace AFMedia;

public partial class MainWindow
{
    private const int SwHide = 0;

    private readonly MonitorCatalogService _monitorCatalog;
    private MonitorInterfaceWatcher? _monitorWatcher;
    private MonitorInfo? _targetMonitor;
    private string? _monitorPlacementKey;
    private long _targetMonitorGeneration = -1;
    private long _nextOfflineMonitorProbe;

    private bool CanPositionOnTarget => !_isClosed && !IsEnvironmentSuspended &&
        _targetMonitor is not null && _targetMonitorGeneration == _monitorCatalog.Generation;

    private void InitializeMonitorBinding()
    {
        _monitorCatalog.Changed += MonitorCatalog_OnChanged;
        _monitorWatcher = new MonitorInterfaceWatcher(QueueMonitorRefresh, DiagnosticsLogService.Write);
        // The media HWND can become an Explorer child. Keep listening for display
        // broadcasts through the independent SystemEvents window in either host mode.
        SystemEvents.DisplaySettingsChanged += SystemEvents_OnDisplaySettingsChanged;
        RefreshMonitorTarget();
        _ = _monitorCatalog.RefreshAsync();
    }

    private void DisposeMonitorBinding()
    {
        _monitorWatcher?.Dispose();
        SystemEvents.DisplaySettingsChanged -= SystemEvents_OnDisplaySettingsChanged;
        _monitorCatalog.Changed -= MonitorCatalog_OnChanged;
    }

    private void SystemEvents_OnDisplaySettingsChanged(object? sender, EventArgs e) => QueueMonitorRefresh();

    private void QueueMonitorRefresh()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Send, InvalidateMonitorTopology);
    }

    private void InvalidateMonitorTopology()
    {
        if (_isClosed)
        {
            return;
        }

        // The catalog coalesces in-flight reads and rejects stale generations.
        // A second notification can arrive after the reader has captured the first topology.
        _ = _monitorCatalog.RefreshAsync(invalidate: true);
    }

    private void MonitorCatalog_OnChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Send, () => MonitorCatalog_OnChanged(sender, e));
            return;
        }

        if (_isClosed)
        {
            return;
        }

        RefreshMonitorTarget();
        if (_isMenuOpen)
        {
            UpdateScreenSelectionMenu();
        }
        if (!_environmentRecoveryTimer.IsEnabled)
        {
            PositionOverTaskbar(force: true);
        }
    }

    private void RetryMonitorCatalogIfNeeded()
    {
        if (!_monitorCatalog.IsReady)
        {
            _ = _monitorCatalog.RefreshAsync();
        }
        else if (_targetMonitor is null && _windowSettings.PreferredMonitor is not null &&
                 !MonitorSelectionService.RequiresMonitorConfirmation(_windowSettings) &&
                 Environment.TickCount64 >= _nextOfflineMonitorProbe)
        {
            // The first snapshot may lack EDID data after a transient WMI failure.
            // Revisit an unresolved binding without blocking the UI thread.
            InvalidateMonitorTopology();
        }
    }

    private void RefreshMonitorTarget(bool preferenceChanged = false)
    {
        var generation = _monitorCatalog.Generation;
        var snapshot = _monitorCatalog.Current;
        var target = MonitorSelectionService.Resolve(_windowSettings, snapshot);
        if (_monitorCatalog.IsReady)
        {
            SynchronizeMonitorIdentity(snapshot);
        }

        var key = MonitorSelectionService.GetPlacementKey(target?.HardwareIdentity);
        var changed = preferenceChanged || generation != _targetMonitorGeneration ||
            key != _monitorPlacementKey || target?.Id != _targetMonitor?.Id ||
            target?.Left != _targetMonitor?.Left || target?.Top != _targetMonitor?.Top ||
            target?.Right != _targetMonitor?.Right || target?.Bottom != _targetMonitor?.Bottom;
        if (!changed)
        {
            return;
        }

        _nextOfflineMonitorProbe = Environment.TickCount64 + 30_000;
        _targetMonitorGeneration = generation;
        _targetMonitor = target;
        _monitorPlacementKey = key;
        ConcealMonitorWindow();
        if (_isDragging)
        {
            _isDragging = false;
            _dragMoved = false;
            _dragPreviousPlacementSettings = null;
            _placementSettings = _settingsCoordinator.Current.Placement;
            ApplyPlacementSettings();
            Mouse.Capture(null);
        }

        MigrateLegacyPrimaryPlacement(target, key);

        _placementDragVersion++;
        _lastTaskbarRect = null;
        _lastPositionLeft = null;
        _lastPositionTop = null;
        _automaticLeft = null;
        _floatingNormalLeft = null;
        _floatingNormalTop = null;
        _lastFloatingWidth = 0;
        _lastFloatingHeight = 0;
        _floatingEdge = 0;
        _expandedEdge = 0;
        UpdateEdgeCollapseIndicator(visible: false);
        SetPlayerContentVisibility(visible: true);
        ResetLayoutBodyCorrection();
        _taskbarHostService?.SetTargetMonitor(target?.Id);
        DiagnosticsLogService.Write(
            "monitor-target-changed",
            details: $"Device={target?.Id};Generation={generation};Fixed={_windowSettings.PreferredMonitor is not null};RequiresConfirmation={MonitorSelectionService.RequiresMonitorConfirmation(_windowSettings)}");
    }

    private void MigrateLegacyPrimaryPlacement(MonitorInfo? target, string? key)
    {
        // Automatic mode previously read the primary screen's numbered offsets.
        // Carry them into the first physical record on upgrade.
        var saved = _settingsCoordinator.Current.Placement;
        if (target is null || key is null || saved.MonitorPlacements is not null ||
            _windowSettings.PreferredMonitor is not null || _windowSettings.PreferredScreenIndex != 0)
        {
            return;
        }

        var migrated = saved.MigrateScreenPlacement(TaskbarLocator.GetDisplayNumber(target.Id), key);
        if (migrated != saved)
        {
            _placementSettings = migrated;
            SavePlacementSettings(showError: false);
        }
    }

    private void SynchronizeMonitorIdentity(IReadOnlyList<MonitorInfo> snapshot)
    {
        var previous = _windowSettings.PreferredMonitor;
        var current = MonitorSelectionService.NormalizeSelection(previous, snapshot);
        if (previous is null || current is null ||
            (previous.DisplayName == current.DisplayName &&
             previous.Identity with { CollidingHardwareIds = null } == current.Identity with { CollidingHardwareIds = null } &&
             (previous.Identity.CollidingHardwareIds ?? []).SequenceEqual(current.Identity.CollidingHardwareIds ?? [])))
        {
            return;
        }

        // A serial can be discovered later or turn out to be duplicated. Keep the
        // position when a saved identity changes keys, including while it is offline.
        var previousKey = MonitorSelectionService.GetPlacementKey(previous.Identity);
        var nextKey = MonitorSelectionService.GetPlacementKey(current.Identity);
        var savedPlacements = _settingsCoordinator.Current.Placement;
        var migratedPlacements = savedPlacements.MigrateMonitorPlacement(previousKey, nextKey);
        if (migratedPlacements != savedPlacements)
        {
            _placementSettings = migratedPlacements;
            SavePlacementSettings(showError: false);
        }

        _windowSettings = _windowSettings with { PreferredMonitor = current };
        SaveWindowSettings(showError: false);
    }

    private void ConcealMonitorWindow()
    {
        _edgeAnimationTimer.Stop();
        _edgeAnimationHasTarget = false;
        StopMarquees();
        Opacity = 0;
        if (IsLoaded)
        {
            Visibility = Visibility.Collapsed;
        }

        if (_windowHandle != nint.Zero)
        {
            NativeMethods.ShowWindow(_windowHandle, SwHide);
        }

        _audioPopupCoordinator.CloseAll();
    }

    private bool TryGetTargetWorkArea(out NativeMethods.Rect workArea, out double scale)
    {
        workArea = default;
        scale = 1;
        if (!CanPositionOnTarget)
        {
            return false;
        }

        if (TaskbarLocator.GetMonitorWorkArea(_targetMonitor?.Id) is not { } target)
        {
            InvalidateMonitorTopology();
            return false;
        }

        (workArea, scale) = target;

        return true;
    }

    private void SaveFloatingPlacement(bool showError = true)
    {
        if (_floatingNormalLeft is not { } left || _floatingNormalTop is not { } top ||
            !TryGetTargetWorkArea(out var workArea, out var scale))
        {
            return;
        }

        if (_monitorPlacementKey is null)
        {
            _windowSettings = _windowSettings with { FloatingLeft = left, FloatingTop = top };
            SaveWindowSettings(showError);
            return;
        }

        _placementSettings = _placementSettings.WithMonitorPlacement(
            _monitorPlacementKey,
            _placementSettings.GetMonitorPlacement(_monitorPlacementKey) with
            {
                FloatingOffsetXDip = (int)Math.Round((left - workArea.Left) / scale),
                FloatingOffsetYDip = (int)Math.Round((top - workArea.Top) / scale)
            });
        SavePlacementSettings(showError);
    }
}
