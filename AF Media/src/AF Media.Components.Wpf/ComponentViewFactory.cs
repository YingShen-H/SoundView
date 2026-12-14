using AFMedia.Components.Abstractions;
using AFMedia.Components.BuiltIn.Audio;
using AFMedia.Components.BuiltIn.Layout;
using AFMedia.Components.BuiltIn.Media;
using AFMedia.Components.BuiltIn.Playback;
using AFMedia.Components.BuiltIn.System;
using AFMedia.Components.Plugins;
using AFMedia.Components.Wpf.BuiltIn.Artwork;
using AFMedia.Components.Wpf.BuiltIn.MediaSource;
using AFMedia.Components.Wpf.BuiltIn.MediaText;
using AFMedia.Components.Wpf.BuiltIn.Lyrics;
using AFMedia.Components.Wpf.BuiltIn.Metrics;
using AFMedia.Components.Wpf.BuiltIn.InputDevice;
using AFMedia.Components.Wpf.BuiltIn.OutputDevice;
using AFMedia.Components.Wpf.BuiltIn.PlaybackCommand;
using AFMedia.Components.Wpf.BuiltIn.Separator;
using AFMedia.Components.Wpf.BuiltIn.Spectrum;
using AFMedia.Components.Wpf.BuiltIn.Volume;
using AFMedia.Components.Wpf.Plugins.WirelessBattery;

namespace AFMedia.Components.Wpf;

/// <summary>Creates presentation state for migrated component settings.</summary>
public interface IComponentViewFactory
{
    ComponentViewModelBase? Create(
        string instanceId,
        IComponentSettings settings,
        Action<object?>? sourceRequested = null,
        Action<PlaybackCommandKind, object?>? commandRequested = null,
        Action<object?>? deviceRequested = null,
        Action<object?>? volumeRequested = null,
        Action<int, object?>? outputDeviceWheelRequested = null,
        Action<int, object?>? volumeWheelRequested = null,
        Action<bool, object?>? volumeHoverRequested = null,
        Action? metricsRequested = null,
        Action<object?>? inputDeviceRequested = null,
        Action<int, object?>? inputDeviceWheelRequested = null,
        Action<bool, object?>? inputDeviceHoverRequested = null,
        Action<object?>? wirelessBatteryRequested = null,
        Action<bool, object?>? wirelessBatteryHoverRequested = null,
        Action<string, object?>? wirelessBatteryContextMenuRequested = null);
}

public sealed class DefaultComponentViewFactory : IComponentViewFactory
{
    public ComponentViewModelBase? Create(
        string instanceId,
        IComponentSettings settings,
        Action<object?>? sourceRequested = null,
        Action<PlaybackCommandKind, object?>? commandRequested = null,
        Action<object?>? deviceRequested = null,
        Action<object?>? volumeRequested = null,
        Action<int, object?>? outputDeviceWheelRequested = null,
        Action<int, object?>? volumeWheelRequested = null,
        Action<bool, object?>? volumeHoverRequested = null,
        Action? metricsRequested = null,
        Action<object?>? inputDeviceRequested = null,
        Action<int, object?>? inputDeviceWheelRequested = null,
        Action<bool, object?>? inputDeviceHoverRequested = null,
        Action<object?>? wirelessBatteryRequested = null,
        Action<bool, object?>? wirelessBatteryHoverRequested = null,
        Action<string, object?>? wirelessBatteryContextMenuRequested = null)
    {
        return settings switch
        {
            ArtworkSettings artwork => new ArtworkViewModel(instanceId, artwork, sourceRequested),
            MediaTextSettings text => new MediaTextViewModel(instanceId, text),
            LyricsSettings lyrics => new LyricsViewModel(instanceId, lyrics),
            MediaSourceSettings source => new MediaSourceViewModel(instanceId, source, sourceRequested),
            PlaybackCommandSettings command => new PlaybackCommandViewModel(instanceId, command, commandRequested),
            OutputDeviceSettings device => new OutputDeviceViewModel(instanceId, device, deviceRequested, outputDeviceWheelRequested),
            InputDeviceSettings device => new InputDeviceViewModel(instanceId, device, inputDeviceRequested, inputDeviceWheelRequested, inputDeviceHoverRequested),
            VolumeSettings volume => new VolumeViewModel(instanceId, volume, volumeRequested, volumeWheelRequested, volumeHoverRequested),
            SpectrumSettings spectrum => new SpectrumViewModel(instanceId, spectrum),
            MetricsSettings metrics => new MetricsViewModel(instanceId, metrics, metricsRequested),
            DedicatedMetricSettings metrics => new MetricsViewModel(instanceId, metrics, metricsRequested),
            WirelessBatterySettings battery => new WirelessBatteryViewModel(instanceId, battery, wirelessBatteryRequested, wirelessBatteryHoverRequested, wirelessBatteryContextMenuRequested),
            SeparatorSettings separator => new SeparatorViewModel(instanceId, separator),
            _ => null
        };
    }
}

/// <summary>
/// Compatibility facade for callers that have not yet adopted dependency injection.
/// </summary>
public static class ComponentViewFactory
{
    private static readonly IComponentViewFactory Default = new DefaultComponentViewFactory();

    public static ComponentViewModelBase? Create(
        string instanceId,
        IComponentSettings settings,
        Action<object?>? sourceRequested = null,
        Action<PlaybackCommandKind, object?>? commandRequested = null,
        Action<object?>? deviceRequested = null,
        Action<object?>? volumeRequested = null,
        Action<int, object?>? outputDeviceWheelRequested = null,
        Action<int, object?>? volumeWheelRequested = null,
        Action<bool, object?>? volumeHoverRequested = null,
        Action? metricsRequested = null,
        Action<object?>? inputDeviceRequested = null,
        Action<int, object?>? inputDeviceWheelRequested = null,
        Action<bool, object?>? inputDeviceHoverRequested = null,
        Action<object?>? wirelessBatteryRequested = null,
        Action<bool, object?>? wirelessBatteryHoverRequested = null,
        Action<string, object?>? wirelessBatteryContextMenuRequested = null) =>
        Default.Create(
            instanceId,
            settings,
            sourceRequested,
            commandRequested,
            deviceRequested,
            volumeRequested,
            outputDeviceWheelRequested,
            volumeWheelRequested,
            volumeHoverRequested,
            metricsRequested,
            inputDeviceRequested,
            inputDeviceWheelRequested,
            inputDeviceHoverRequested,
            wirelessBatteryRequested,
            wirelessBatteryHoverRequested,
            wirelessBatteryContextMenuRequested);
}
