using System.Collections.Immutable;

namespace AFMedia.Models;

/// <summary>
/// 单块物理屏幕的位置记忆。悬浮坐标以目标屏工作区为原点，单位为 DIP。
/// Placement for a physical monitor, with floating offsets relative to its work area in DIP.
/// </summary>
public readonly record struct ScreenPlacementState(
    int ManualOffsetDip,
    int ManualVerticalOffsetDip,
    int TaskbarTopOffsetDip)
{
    public int? FloatingOffsetXDip { get; init; }
    public int? FloatingOffsetYDip { get; init; }

    public static ScreenPlacementState FromSettings(PlacementSettings settings) => new(
        settings.ManualOffsetDip,
        settings.ManualVerticalOffsetDip,
        settings.TaskbarTopOffsetDip);
}

public readonly record struct PlacementSettings(
    bool AutomaticPlacement,
    bool PositionLocked,
    bool VerticalPositionLocked,
    int ManualOffsetDip,
    int ManualVerticalOffsetDip,
    int TaskbarTopOffsetDip,
    int? CachedAutomaticOffsetDip,
    int? CachedTaskbarWidthDip,
    int? CachedPlayerWidthDip,
    TaskbarAlignment? CachedTaskbarAlignment,
    // 旧版按编号记录的位置，供用户重选显示器时迁移。
    // Legacy placements by display number are retained for explicit migration.
    ImmutableDictionary<int, ScreenPlacementState>? ScreenPlacements)
{
    public ImmutableDictionary<string, ScreenPlacementState>? MonitorPlacements { get; init; }
    public string? CachedAutomaticMonitorKey { get; init; }

    public int? GetCachedAutomaticOffsetDip(
        string? monitorKey,
        int taskbarWidthDip,
        int playerWidthDip,
        TaskbarAlignment alignment)
    {
        return !string.IsNullOrWhiteSpace(monitorKey) &&
            string.Equals(CachedAutomaticMonitorKey, monitorKey, StringComparison.Ordinal) &&
            CachedTaskbarWidthDip is { } cachedTaskbarWidth &&
            CachedPlayerWidthDip is { } cachedPlayerWidth &&
            CachedTaskbarAlignment == alignment &&
            Math.Abs((long)cachedTaskbarWidth - taskbarWidthDip) <= 2 &&
            Math.Abs((long)cachedPlayerWidth - playerWidthDip) <= 1
                ? CachedAutomaticOffsetDip
                : null;
    }

    public static PlacementSettings Default { get; } = new(
        false,
        false,
        false,
        8,
        8,
        0,
        null,
        null,
        null,
        null,
        null);

    /// <summary>
    /// 手动拖动期间暂停自动定位，不修改独立的位置锁；结束时由窗口恢复原自动定位状态。
    /// Pauses automatic positioning during a drag without changing independent locks; the window restores it afterward.
    /// </summary>
    public PlacementSettings BeginManualDrag() => this with { AutomaticPlacement = false };

    /// <summary>
    /// 读取指定屏幕的手动位置；没有按屏记录时回退到全局字段。
    /// Reads the manual placement for a screen, falling back to the global fields.
    /// </summary>
    public ScreenPlacementState GetScreenPlacement(int screenIndex)
    {
        if (screenIndex > 0 &&
            ScreenPlacements is { } placements &&
            placements.TryGetValue(screenIndex, out var perScreen))
        {
            return perScreen;
        }

        return ScreenPlacementState.FromSettings(this);
    }

    /// <summary>
    /// 返回带指定屏幕手动位置的新设置；screenIndex &lt;= 0 时写回全局字段。
    /// Returns settings with the placement applied for one screen; screenIndex &lt;= 0
    /// writes the global fields instead.
    /// </summary>
    public PlacementSettings WithScreenPlacement(
        int screenIndex,
        ScreenPlacementState placement)
    {
        if (screenIndex <= 0)
        {
            return WithGlobalPlacement(placement);
        }

        return this with
        {
            ScreenPlacements = (ScreenPlacements ?? ImmutableDictionary<int, ScreenPlacementState>.Empty)
                .SetItem(screenIndex, placement)
        };
    }

    public ScreenPlacementState GetMonitorPlacement(string? key)
    {
        return !string.IsNullOrWhiteSpace(key) &&
            MonitorPlacements is { } placements &&
            placements.TryGetValue(key, out var placement)
                ? placement
                : ScreenPlacementState.FromSettings(this);
    }

    public PlacementSettings WithMonitorPlacement(string? key, ScreenPlacementState placement)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return WithGlobalPlacement(placement);
        }

        return this with
        {
            MonitorPlacements = (MonitorPlacements ?? ImmutableDictionary<string, ScreenPlacementState>.Empty)
                .SetItem(key, placement)
        };
    }

    public PlacementSettings MigrateScreenPlacement(int legacyIndex, string stableKey)
    {
        if (legacyIndex <= 0 || string.IsNullOrWhiteSpace(stableKey) ||
            MonitorPlacements?.ContainsKey(stableKey) == true ||
            ScreenPlacements is not { } legacyPlacements ||
            !legacyPlacements.TryGetValue(legacyIndex, out var legacyPlacement))
        {
            return this;
        }

        return WithMonitorPlacement(stableKey, legacyPlacement);
    }

    public PlacementSettings MigrateMonitorPlacement(string? previousKey, string? nextKey)
    {
        if (previousKey is null || nextKey is null || previousKey == nextKey ||
            MonitorPlacements is not { } placements || !placements.TryGetValue(previousKey, out var placement) ||
            placements.ContainsKey(nextKey))
        {
            return this;
        }

        return WithMonitorPlacement(nextKey, placement);
    }

    private PlacementSettings WithGlobalPlacement(ScreenPlacementState placement) => this with
    {
        ManualOffsetDip = placement.ManualOffsetDip,
        ManualVerticalOffsetDip = placement.ManualVerticalOffsetDip,
        TaskbarTopOffsetDip = placement.TaskbarTopOffsetDip
    };
}
