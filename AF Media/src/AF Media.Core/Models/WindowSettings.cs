using AFMedia.Layout.Models;

namespace AFMedia.Models;

public enum WindowHostMode
{
    Taskbar = 0,
    Floating = 1
}

public enum NoMediaPresentationMode
{
    CustomContent = 0,
    TriggeredContainer = 1
}

public readonly record struct WindowSettings(
    bool AlwaysOnTop,
    WindowHostMode HostMode,
    PlayerLayoutMode LayoutMode,
    int LengthScalePercent,
    int ThicknessScalePercent,
    bool AutoCollapse,
    bool EdgeAutoCollapse,
    int? FloatingLeft,
    int? FloatingTop,
    bool ShowArtwork,
    int ArtworkCornerRadius,
    bool ShowMediaInfo,
    // 屏幕编号仅供显示和旧配置显式迁移，固定屏幕通过 PreferredMonitor 解析。
    // The display number supports presentation and explicit legacy migration.
    int PreferredScreenIndex)
{
    public MonitorSelection? PreferredMonitor { get; init; }

    public string NoMediaTitle { get; init; } = string.Empty;
    public string NoMediaSubtitle { get; init; } = string.Empty;
    public bool NoMediaStateEnabled { get; init; } = true;
    public NoMediaPresentationMode NoMediaMode { get; init; } = NoMediaPresentationMode.CustomContent;
    public bool HideArtworkWhenNoMedia { get; init; }
    public bool HideMiddleContainerWhenNoMedia { get; init; }
    public bool HideTrailingContainerWhenNoMedia { get; init; }

    public static WindowSettings Default { get; } = new(
        false,
        WindowHostMode.Taskbar,
        PlayerLayoutMode.Automatic,
        100,
        100,
        true,
        false,
        null,
        null,
        true,
        6,
        true,
        0);
}
