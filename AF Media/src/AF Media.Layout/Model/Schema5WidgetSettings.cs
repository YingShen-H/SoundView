using System.Text.Json.Serialization;
using AFMedia.Components.BuiltIn.Audio;
using AFMedia.Components.BuiltIn.System;
using AFMedia.Components.Plugins;
using ArtworkPlaceholderIconStyle = AFMedia.Components.BuiltIn.Media.ArtworkPlaceholderIconStyle;

namespace AFMedia.Layout.Models;

/// <summary>
/// Schema-5 polymorphic widget settings retained as the persistence DTO boundary.
/// Runtime composition uses the corresponding AFMedia.Components settings.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ArtworkWidgetSettings), "artwork")]
[JsonDerivedType(typeof(MediaTextWidgetSettings), "media-text")]
[JsonDerivedType(typeof(LyricsWidgetSettings), "lyrics")]
[JsonDerivedType(typeof(CommandWidgetSettings), "command")]
[JsonDerivedType(typeof(MetricsWidgetSettings), "metrics")]
[JsonDerivedType(typeof(DedicatedMetricWidgetSettings), "dedicated-metric")]
[JsonDerivedType(typeof(SpectrumWidgetSettings), "spectrum")]
[JsonDerivedType(typeof(SeparatorWidgetSettings), "separator")]
[JsonDerivedType(typeof(WirelessBatteryWidgetSettings), "wireless-battery")]
public abstract record WidgetSettings;

public sealed record ArtworkWidgetSettings(
    int CornerRadiusDip,
    bool UseMediaPrimaryColor,
    bool OpenSourceOnClick,
    bool FullFrame = true,
    ArtworkPlaceholderIconStyle NoMediaIconStyle = ArtworkPlaceholderIconStyle.StarTrail) : WidgetSettings;

public sealed record MediaTextWidgetSettings(
    MediaTextKind TextKind,
    bool EnableMarquee,
    int FontSizeDip,
    int MaxLines,
    int FontWeight = 600) : WidgetSettings;

public enum LyricsDisplayMode
{
    CurrentLine = 0,
    CurrentAndNext = 1,
    FloatingThreeLine = 2
}

public enum LyricsTransitionKind
{
    Fade = 0,
    SlideUp = 1
}

public sealed record LyricsWidgetSettings(
    LyricsDisplayMode DisplayMode,
    LyricsTransitionKind Transition,
    int FontSizeDip,
    int OffsetMilliseconds,
    bool EnableArcScroll = false,
    int FontWeight = 600) : WidgetSettings;

public sealed record CommandWidgetSettings(
    MediaCommandKind Command,
    int ButtonSizeDip) : WidgetSettings
{
    public const int DefaultButtonSizeDip = 24;
}

public sealed record MetricsWidgetSettings(
    MetricKind Metric,
    bool OpenTaskManagerOnClick,
    int RefreshIntervalMilliseconds,
    IReadOnlyList<MetricKind> CycleMetrics,
    int FontSizeDip = MetricDisplaySettings.DefaultFontSizeDip,
    int FontWeight = MetricDisplaySettings.DefaultFontWeight) : WidgetSettings;

public sealed record DedicatedMetricWidgetSettings(
    bool OpenTaskManagerOnClick,
    int RefreshIntervalMilliseconds,
    int FontSizeDip = MetricDisplaySettings.DefaultFontSizeDip,
    int FontWeight = MetricDisplaySettings.DefaultFontWeight) : WidgetSettings;

public sealed record SpectrumWidgetSettings(
    int BandCount,
    int RefreshRateHz,
    int SensitivityPercent) : WidgetSettings
{
    public const int MaximumBandCount = SpectrumSettings.MaximumBandCount;
}

public sealed record SeparatorWidgetSettings(
    int ThicknessDip,
    int LengthDip) : WidgetSettings;

public sealed record WirelessBatteryWidgetSettings(
    WirelessBatteryMatchMode MatchMode = WirelessBatteryMatchMode.ByCategory,
    WirelessDeviceCategory DeviceCategory = WirelessDeviceCategory.Any,
    string? TargetDeviceKey = null,
    string? TargetDeviceName = null,
    WirelessBatteryDisplayMode DisplayMode = WirelessBatteryDisplayMode.IconAndPercent,
    int FontSizeDip = MetricDisplaySettings.DefaultFontSizeDip,
    int FontWeight = 600,
    WirelessBatteryIconStyle IconStyle = WirelessBatteryIconStyle.Plain,
    bool AutoRotate = false,
    int RotationSeconds = WirelessBatterySettings.DefaultRotationSeconds,
    string[]? ExcludedDeviceKeys = null) : WidgetSettings
{
    public int RotationSeconds
    {
        get;
        init => field = WirelessBatterySettings.NormalizeRotationSeconds(value);
    } = WirelessBatterySettings.NormalizeRotationSeconds(RotationSeconds);

    // A compact widget can outlive the editor or move to a different slot. Restore size, never position.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BatteryGridSize? CombinedSize { get; init; }
}

public sealed record BatteryGridSize(int Width, int Height);
