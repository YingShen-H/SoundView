using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AFMedia.Components.BuiltIn.System;
using AFMedia.Components.Plugins;
using AFMedia.Components.Wpf.Controls;

namespace AFMedia.Components.Wpf.Plugins.WirelessBattery;

public partial class WirelessBatteryViewModel : ComponentViewModelBase
{
    private readonly Action<object?>? _popupRequested;
    private readonly Action<bool, object?>? _hoverRequested;
    private readonly Action<string, object?>? _contextMenuRequested;

    public WirelessBatteryViewModel(
        string instanceId,
        WirelessBatterySettings settings,
        Action<object?>? popupRequested = null,
        Action<bool, object?>? hoverRequested = null,
        Action<string, object?>? contextMenuRequested = null) : base(instanceId)
    {
        Settings = settings;
        _popupRequested = popupRequested;
        _hoverRequested = hoverRequested;
        _contextMenuRequested = contextMenuRequested;
        UpdateDeviceIcon(null);
    }

    public WirelessBatterySettings Settings { get; }
    public bool IsHoverCardOpen { get; set; }

    [ObservableProperty] private string displayText = "--%";
    [ObservableProperty] private string iconGlyph = "\uE83F";
    [ObservableProperty] private bool isEarbuds;
    [ObservableProperty] private bool isCharging;
    [ObservableProperty] private bool isConnected;
    [ObservableProperty] private bool isAsleep;
    [ObservableProperty] private string? deviceKey;
    [ObservableProperty] private string? deviceName;
    [ObservableProperty] private string? batteryStatusToolTip;
    [ObservableProperty] private int? batteryPercent;
    [ObservableProperty] private int lowBatteryThreshold = 15;
    [ObservableProperty] private bool colorByBatteryLevel = true;
    [ObservableProperty] private bool showChargingIndicator = true;

    public bool IsAutomatic => Settings is
        { MatchMode: WirelessBatteryMatchMode.ByCategory, DeviceCategory: WirelessDeviceCategory.Any };
    public bool ShowIcon => Settings.DisplayMode != WirelessBatteryDisplayMode.PercentOnly;
    public bool ShowText => Settings.DisplayMode != WirelessBatteryDisplayMode.IconOnly;
    public double FontSizeDip => MetricDisplaySettings.NormalizeFontSizeDip(Settings.FontSizeDip);
    public System.Windows.FontWeight FontWeight => System.Windows.FontWeight.FromOpenTypeWeight(
        MetricDisplaySettings.NormalizeFontWeight(Settings.FontWeight));
    public bool IsCompact => Settings.DisplayMode != WirelessBatteryDisplayMode.IconAndPercent;
    public double IconBoxSizeDip => WirelessBatteryDefinition.IconSizeDip(Settings.IconStyle, Settings.FontSizeDip);
    public double IconFontSizeDip => Math.Clamp(Math.Round(FontSizeDip * 1.15, 1), 12, 26);
    public Thickness TextMargin => ShowIcon ? new Thickness(4, 0, 0, 0) : new Thickness(0);
    public double DisplayOpacity => IsAsleep ? 0.65 : IsConnected ? 1.0 : 0.42;
    public bool ShowChargingBolt => !IsCompact && IsCharging && ShowChargingIndicator;
    public int BatteryTone
    {
        get
        {
            if (!ColorByBatteryLevel || !IsConnected || IsAsleep || BatteryPercent is not (>= 0 and <= 100))
            {
                return 0;
            }

            if (IsCharging)
            {
                return 1;
            }

            var pct = BatteryPercent.Value;

            var threshold = Math.Clamp(LowBatteryThreshold, 5, 50);
            if (pct <= threshold)
            {
                return 3;
            }

            if (pct <= Math.Min(100, threshold + 12))
            {
                return 2;
            }

            return 1;
        }
    }

    partial void OnIsConnectedChanged(bool value)
    {
        OnPropertyChanged(nameof(DisplayOpacity));
        OnPropertyChanged(nameof(BatteryTone));
    }
    partial void OnIsAsleepChanged(bool value)
    {
        OnPropertyChanged(nameof(DisplayOpacity));
        OnPropertyChanged(nameof(BatteryTone));
    }
    partial void OnIsChargingChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowChargingBolt));
        OnPropertyChanged(nameof(BatteryTone));
    }
    partial void OnBatteryPercentChanged(int? value) => OnPropertyChanged(nameof(BatteryTone));
    partial void OnLowBatteryThresholdChanged(int value) => OnPropertyChanged(nameof(BatteryTone));
    partial void OnColorByBatteryLevelChanged(bool value) => OnPropertyChanged(nameof(BatteryTone));
    partial void OnShowChargingIndicatorChanged(bool value) => OnPropertyChanged(nameof(ShowChargingBolt));

    [RelayCommand]
    private void OpenPopup(object? anchor) => _popupRequested?.Invoke(anchor);

    public void RequestHover(bool isHovered, object? anchor) => _hoverRequested?.Invoke(isHovered, anchor);
    public void RequestContextMenu(object? anchor) => _contextMenuRequested?.Invoke(InstanceId, anchor);

    public void UpdateDeviceIcon(string? kind)
    {
        if (IsAutomatic && string.IsNullOrWhiteSpace(kind))
        {
            IconGlyph = "\uE895";
            IsEarbuds = false;
            return;
        }

        var category = Settings.MatchMode == WirelessBatteryMatchMode.ByCategory
            ? Settings.DeviceCategory : WirelessDeviceCategory.Any;
        IconGlyph = kind is null ? ResolveDefaultGlyph(category) : ResolveGlyphForKind(kind);
        IsEarbuds = kind is null ? category == WirelessDeviceCategory.Earbuds
            : string.Equals(kind, "earbuds", StringComparison.OrdinalIgnoreCase);
    }

    public static string ResolveGlyphForKind(string? kind) => kind?.Trim().ToLowerInvariant() switch
    {
        "cooler" => WirelessDeviceIcon.CoolerGlyph,
        "mouse" => "\uE962",
        "headset" => "\uE7F6",
        "earbuds" => "\uE7F6",
        "keyboard" => "\uE765",
        "gamepad" => "\uE7FC",
        "speaker" => "\uE7F5",
        "microphone" => "\uE720",
        "phone" => "\uE8EA",
        _ => "\uE83F"
    };

    public static string ResolveDefaultGlyph(WirelessDeviceCategory category) => category switch
    {
        WirelessDeviceCategory.Mouse => "\uE962",
        WirelessDeviceCategory.Headset => "\uE7F6",
        WirelessDeviceCategory.Earbuds => "\uE7F6",
        WirelessDeviceCategory.Keyboard => "\uE765",
        WirelessDeviceCategory.Gamepad => "\uE7FC",
        WirelessDeviceCategory.Speaker => "\uE7F5",
        WirelessDeviceCategory.Microphone => "\uE720",
        WirelessDeviceCategory.Phone => "\uE8EA",
        _ => "\uE83F"
    };
}
