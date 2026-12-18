using System.Text.Json.Serialization;
using AFMedia.Components.Plugins;

namespace AFMedia.Models;

public sealed record PluginManifest
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; init; } = 1;

    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("displayName")]
    public string? DisplayName { get; init; }

    [JsonPropertyName("version")]
    public string Version { get; init; } = "1.0.0";

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("author")]
    public string? Author { get; init; }

    [JsonPropertyName("license")]
    public string? License { get; init; }

    [JsonPropertyName("licenseFile")]
    public string? LicenseFile { get; init; }

    [JsonPropertyName("sourceUrl")]
    public string? SourceUrl { get; init; }

    [JsonPropertyName("entryExecutable")]
    public string EntryExecutable { get; init; } = "SoundView.exe";

    [JsonPropertyName("protocol")]
    public string Protocol { get; init; } = "jsonl-stdio-v1";

    [JsonPropertyName("capabilities")]
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    [JsonPropertyName("pollIntervalMs")]
    public int PollIntervalMs { get; init; } = 15_000;

    [JsonPropertyName("args")]
    public IReadOnlyList<string> Args { get; init; } = [];
}

public sealed record PluginStateEntry(
    [property: JsonPropertyName("enabled")] bool Enabled = true,
    [property: JsonPropertyName("installedAtUtc")] DateTimeOffset? InstalledAtUtc = null);

public sealed record PluginsStateDocument
{
    [JsonPropertyName("plugins")]
    public Dictionary<string, PluginStateEntry> Plugins { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record InstalledPluginInfo(
    PluginManifest Manifest,
    string InstallDirectory,
    string ExecutablePath,
    bool IsEnabled,
    DateTimeOffset? InstalledAtUtc)
{
    public string EffectiveTitle =>
        !string.IsNullOrWhiteSpace(Manifest.DisplayName)
            ? Manifest.DisplayName!
            : !string.IsNullOrWhiteSpace(Manifest.Name)
                ? Manifest.Name
                : Manifest.Id;
}

public sealed record WirelessBudsBatteryInfo(
    [property: JsonPropertyName("left")] int? Left = null,
    [property: JsonPropertyName("right")] int? Right = null,
    [property: JsonPropertyName("leftCharging")] bool LeftCharging = false,
    [property: JsonPropertyName("rightCharging")] bool RightCharging = false,
    [property: JsonPropertyName("casePercent")] int? CasePercent = null,
    [property: JsonPropertyName("caseCharging")] bool CaseCharging = false);

public sealed record WirelessDeviceDpiInfo(
    [property: JsonPropertyName("active")] int Active,
    [property: JsonPropertyName("stages")] IReadOnlyList<int> Stages,
    [property: JsonPropertyName("editable")] bool Editable = false);

public sealed record WirelessDeviceStatsInfo(
    [property: JsonPropertyName("remainingHours")] double? RemainingHours = null,
    [property: JsonPropertyName("toFullHours")] double? ToFullHours = null,
    [property: JsonPropertyName("dischargeRatePerHour")] double? DischargeRatePerHour = null,
    [property: JsonPropertyName("chargeRatePerHour")] double? ChargeRatePerHour = null,
    [property: JsonPropertyName("earlyEstimate")] bool EarlyEstimate = false,
    [property: JsonPropertyName("readings")] int Readings = 0,
    [property: JsonPropertyName("monitoredSecs")] long MonitoredSecs = 0);

public sealed record WirelessDeviceHistoryPoint(
    [property: JsonPropertyName("t")] long Timestamp,
    [property: JsonPropertyName("level")] int Level,
    [property: JsonPropertyName("charging")] bool Charging = false,
    [property: JsonPropertyName("start")] bool IsSegmentStart = false);

public sealed record WirelessCoolerInfo(
    [property: JsonPropertyName("rpm")] int Rpm,
    [property: JsonPropertyName("targetRpm")] int TargetRpm,
    [property: JsonPropertyName("gear")] int Gear,
    [property: JsonPropertyName("running")] bool Running,
    [property: JsonPropertyName("presets")] IReadOnlyList<int> Presets,
    [property: JsonPropertyName("allowed")] IReadOnlyList<bool> Allowed)
{
    [JsonPropertyName("smartSupported")] public bool SmartSupported { get; init; }
    [JsonPropertyName("smartManaged")] public bool SmartManaged { get; init; }
    [JsonPropertyName("returnGear")] public int ReturnGear { get; init; }
    [JsonPropertyName("flydigiMode")] public int? FlydigiMode { get; init; }
    [JsonPropertyName("flydigiModeKnown")] public bool FlydigiModeKnown { get; init; }
    [JsonPropertyName("flydigiModeReadFailed")] public bool FlydigiModeReadFailed { get; init; }
    [JsonPropertyName("flydigiCustomAvailable")] public bool FlydigiCustomAvailable { get; init; }
    public bool IsSmart => Gear == 0 && Running;
    public bool CanToggleSmart => SmartSupported && CanSelect(ReturnGear);

    public bool Valid => Rpm is >= 0 and <= 5000 && TargetRpm is >= 0 and <= 4000 && Gear is >= 0 and <= 4
        && Presets is { Count: 4 } && Allowed is { Count: 4 };

    public bool CanSelect(int gear) => Valid && Running && gear is >= 1 and <= 4 && Allowed[gear - 1]
        && Presets[gear - 1] is >= 1300 and <= 4000;

    public bool Matches(int gear, int expectedRpm) => CanSelect(gear) && Gear == gear &&
        TargetRpm == expectedRpm && Presets[gear - 1] == expectedRpm;
}

public sealed record WirelessDeviceBatteryInfo(
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("via")] string Via,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("percent")] int? Percent,
    [property: JsonPropertyName("level")] string? Level,
    [property: JsonPropertyName("detail")] string? Detail,
    [property: JsonPropertyName("charging")] bool Charging,
    [property: JsonPropertyName("full")] bool Full,
    [property: JsonPropertyName("asleep")] bool Asleep,
    [property: JsonPropertyName("connected")] bool Connected,
    [property: JsonPropertyName("measuredAt")] long? MeasuredAt = null,
    [property: JsonPropertyName("buds")] WirelessBudsBatteryInfo? Buds = null,
    [property: JsonPropertyName("hwVid")] int? HwVid = null,
    [property: JsonPropertyName("hwPid")] int? HwPid = null,
    [property: JsonPropertyName("supportsVibration")] bool SupportsVibration = false,
    [property: JsonPropertyName("dpi")] WirelessDeviceDpiInfo? Dpi = null,
    [property: JsonPropertyName("stats")] WirelessDeviceStatsInfo? Stats = null,
    [property: JsonPropertyName("history12h")] IReadOnlyList<WirelessDeviceHistoryPoint>? History12h = null)
{
    public WirelessCoolerInfo? Cooler { get; init; }
    public bool IsCooler => string.Equals(Kind, "cooler", StringComparison.OrdinalIgnoreCase);
    public string LevelText => IsCooler ? Cooler is { } fan ? $"{fan.Rpm} RPM" : "— RPM"
        : Percent is { } pct ? $"{pct}%" : string.IsNullOrWhiteSpace(Level) ? "--%" : Level;

    public WirelessDeviceCategory ResolveCategory() => Kind?.Trim().ToLowerInvariant() switch
    {
        "mouse" => WirelessDeviceCategory.Mouse,
        "headset" => WirelessDeviceCategory.Headset,
        "earbuds" => WirelessDeviceCategory.Earbuds,
        "keyboard" => WirelessDeviceCategory.Keyboard,
        "gamepad" => WirelessDeviceCategory.Gamepad,
        "speaker" => WirelessDeviceCategory.Speaker,
        "microphone" => WirelessDeviceCategory.Microphone,
        "phone" => WirelessDeviceCategory.Phone,
        _ => WirelessDeviceCategory.Any
    };
}

public sealed record WirelessDeviceBatterySnapshot(
    long Timestamp,
    IReadOnlyList<WirelessDeviceBatteryInfo> Devices,
    bool IsPluginInstalled,
    bool IsPluginEnabled,
    bool IsRunning,
    string? LastError = null)
{
    public bool CoolerUpdate { get; init; }

    // Fan telemetry is a delta. Keep the regular poll timestamp and all other devices intact.
    public WirelessDeviceBatterySnapshot WithCooler(string key, WirelessCoolerInfo? value)
    {
        if (!IsRunning || !IsPluginEnabled || !IsPluginInstalled) return this;
        var device = Devices.FirstOrDefault(d => d.IsCooler && string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase));
        if (device is null) return this;
        var reading = value is { Valid: true } && device.Cooler is { } previous
            ? value with
            {
                FlydigiMode = previous.FlydigiMode,
                FlydigiModeKnown = previous.FlydigiModeKnown,
                FlydigiCustomAvailable = previous.FlydigiCustomAvailable,
                FlydigiModeReadFailed = previous.FlydigiModeReadFailed
            }
            : value is { Valid: true } ? value : null;
        var updated = device with { Cooler = reading, Connected = reading is not null };
        return this with { Devices = Devices.Select(d => d == device ? updated : d).ToArray() };
    }

    public WirelessDeviceBatterySnapshot WithFlydigiMode(string key, int? mode, bool customAvailable, bool readFailed = false)
    {
        if (!IsRunning || !IsPluginEnabled || !IsPluginInstalled) return this;
        var device = Devices.FirstOrDefault(d => d.IsCooler && string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase));
        if (device?.Cooler is not { } cooler) return this;
        var updated = device with
        {
            Cooler = cooler with
            {
                FlydigiMode = readFailed ? cooler.FlydigiMode : mode,
                FlydigiModeKnown = !readFailed,
                FlydigiModeReadFailed = readFailed,
                FlydigiCustomAvailable = readFailed ? cooler.FlydigiCustomAvailable : customAvailable
            }
        };
        return this with { Devices = Devices.Select(d => d == device ? updated : d).ToArray(), CoolerUpdate = true };
    }

    public static readonly WirelessDeviceBatterySnapshot Empty = new(
        0,
        [],
        false,
        false,
        false,
        null);
}

public sealed record KnownWirelessDeviceItem(
    string Key,
    string Name,
    string Via,
    string Kind,
    bool IsCurrentlyPresent);

public sealed record IgnoredWirelessDevice(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("via")] string Via,
    [property: JsonPropertyName("kind")] string Kind);

public sealed record WirelessDeviceUserPreferences(
    [property: JsonPropertyName("customName")] string? CustomName = null,
    [property: JsonPropertyName("lowBatteryThreshold")] int? LowBatteryThreshold = null,
    [property: JsonPropertyName("hiddenInList")] bool HiddenInList = false,
    [property: JsonPropertyName("hideDpi")] bool HideDpi = false,
    [property: JsonPropertyName("iconKind")] string? IconKind = null,
    [property: JsonPropertyName("showInPalette")] bool ShowInPalette = false)
{
    public bool IsDefault =>
        string.IsNullOrWhiteSpace(CustomName) &&
        LowBatteryThreshold is null &&
        !HiddenInList &&
        !HideDpi &&
        !ShowInPalette &&
        string.IsNullOrWhiteSpace(IconKind);
}

public sealed record WirelessBatteryPluginSettings(
    [property: JsonPropertyName("pollIntervalSeconds")] int PollIntervalSeconds = 15,
    [property: JsonPropertyName("keepAsleepHours")] int KeepAsleepHours = 24,
    [property: JsonPropertyName("defaultLowThreshold")] int DefaultLowThreshold = 15,
    [property: JsonPropertyName("enableHistoryAndForecast")] bool EnableHistoryAndForecast = true,
    [property: JsonPropertyName("showTimeRemainingOnCard")] bool ShowTimeRemainingOnCard = true,
    [property: JsonPropertyName("showChartOnCard")] bool ShowChartOnCard = true,
    [property: JsonPropertyName("showMouseDpiOnCard")] bool ShowMouseDpiOnCard = true,
    [property: JsonPropertyName("openCardOnHover")] bool OpenCardOnHover = true,
    [property: JsonPropertyName("colorByBatteryLevel")] bool ColorByBatteryLevel = true,
    [property: JsonPropertyName("showChargingIndicator")] bool ShowChargingIndicator = true,
    [property: JsonPropertyName("lowBatteryNotification")] bool LowBatteryNotification = true,
    [property: JsonPropertyName("vibrateOnLowBattery")] bool VibrateOnLowBattery = false,
    [property: JsonPropertyName("devicePreferences")] Dictionary<string, WirelessDeviceUserPreferences>? DevicePreferences = null,
    [property: JsonPropertyName("ignoredDevices")] Dictionary<string, IgnoredWirelessDevice>? IgnoredDevices = null,
    [property: JsonPropertyName("cardDeviceOrder")] string[]? CardDeviceOrder = null,
    [property: JsonPropertyName("unpinnedCardDeviceKeys")] string[]? UnpinnedCardDeviceKeys = null)
{
    [JsonPropertyName("flydigiCustomCoolingConfigs")]
    public Dictionary<string, string> FlydigiCustomCoolingConfigs { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public static WirelessBatteryPluginSettings Default { get; } = new();

    public WirelessBatteryPluginSettings Normalize()
    {
        var prefs = new Dictionary<string, WirelessDeviceUserPreferences>(StringComparer.OrdinalIgnoreCase);
        if (DevicePreferences is not null)
        {
            foreach (var (key, value) in DevicePreferences)
            {
                if (string.IsNullOrWhiteSpace(key) || value is null)
                {
                    continue;
                }

                var normalizedPref = value with
                {
                    CustomName = string.IsNullOrWhiteSpace(value.CustomName) ? null : value.CustomName.Trim(),
                    IconKind = WirelessDeviceIconCatalog.NormalizeOverride(value.IconKind),
                    LowBatteryThreshold = value.LowBatteryThreshold is { } th
                        ? Math.Clamp(th, 5, 50)
                        : null
                };
                if (!normalizedPref.IsDefault)
                {
                    prefs[key.Trim()] = normalizedPref;
                }
            }
        }

        var ignored = new Dictionary<string, IgnoredWirelessDevice>(StringComparer.OrdinalIgnoreCase);
        if (IgnoredDevices is not null)
        {
            foreach (var (key, device) in IgnoredDevices)
            {
                if (string.IsNullOrWhiteSpace(key) || device is null) continue;
                var id = key.Trim();
                ignored[id] = new IgnoredWirelessDevice(
                    string.IsNullOrWhiteSpace(device.Name) ? id : device.Name,
                    device.Via ?? string.Empty,
                    string.IsNullOrWhiteSpace(device.Kind) ? "other" : device.Kind);
            }
        }

        var deviceOrder = NormalizeDeviceKeys(CardDeviceOrder);
        var unpinnedKeys = NormalizeDeviceKeys(UnpinnedCardDeviceKeys);
        var coolingConfigs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (FlydigiCustomCoolingConfigs is not null)
        {
            foreach (var (key, value) in FlydigiCustomCoolingConfigs
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                .Take(32))
                coolingConfigs[key.Trim()] = value;
        }

        return this with
        {
            PollIntervalSeconds = Math.Clamp(PollIntervalSeconds, 5, 300),
            CardDeviceOrder = deviceOrder,
            UnpinnedCardDeviceKeys = unpinnedKeys,
            KeepAsleepHours = Math.Clamp(KeepAsleepHours, 0, 168),
            DefaultLowThreshold = Math.Clamp(DefaultLowThreshold, 5, 50),
            DevicePreferences = prefs,
            IgnoredDevices = ignored,
            FlydigiCustomCoolingConfigs = coolingConfigs
        };
    }

    private static string[] NormalizeDeviceKeys(IEnumerable<string>? keys) =>
        (keys ?? []).Where(key => !string.IsNullOrWhiteSpace(key))
            .Select(key => key.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public bool IsDevicePinned(string key) => string.IsNullOrWhiteSpace(key) ||
        !(UnpinnedCardDeviceKeys ?? []).Contains(key.Trim(), StringComparer.OrdinalIgnoreCase);

    public WirelessBatteryPluginSettings SetDevicePinned(string key, bool pinned)
    {
        if (string.IsNullOrWhiteSpace(key) || IsDevicePinned(key) == pinned) return this;
        var unlocked = new HashSet<string>(UnpinnedCardDeviceKeys ?? [], StringComparer.OrdinalIgnoreCase);
        if (pinned) unlocked.Remove(key.Trim());
        else unlocked.Add(key.Trim());
        return this with { UnpinnedCardDeviceKeys = unlocked.ToArray() };
    }

    public WirelessBatteryPluginSettings SwapUnpinnedDevices(string source, string target, IReadOnlyList<string> visibleKeys)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        if (IsDevicePinned(source) || IsDevicePinned(target) || comparer.Equals(source, target) ||
            !visibleKeys.Contains(source, comparer) || !visibleKeys.Contains(target, comparer)) return this;

        // Exchange only the two slots. Devices that are hidden or away keep their place on return.
        var order = NormalizeDeviceKeys((CardDeviceOrder ?? []).Concat(visibleKeys));
        var from = Array.FindIndex(order, key => comparer.Equals(key, source));
        var to = Array.FindIndex(order, key => comparer.Equals(key, target));
        if (from < 0 || to < 0) return this;
        (order[from], order[to]) = (order[to], order[from]);
        return this with { CardDeviceOrder = order };
    }

    public bool IsIgnored(string deviceKey) =>
        !string.IsNullOrWhiteSpace(deviceKey) && IgnoredDevices is not null &&
        IgnoredDevices.Keys.Any(key => string.Equals(key, deviceKey.Trim(), StringComparison.OrdinalIgnoreCase));

    public WirelessDeviceUserPreferences GetDevicePreferences(string deviceKey)
    {
        if (string.IsNullOrWhiteSpace(deviceKey) || DevicePreferences is null)
        {
            return new WirelessDeviceUserPreferences();
        }

        return DevicePreferences.TryGetValue(deviceKey.Trim(), out var value) && value is not null
            ? value
            : DevicePreferences.FirstOrDefault(pair => string.Equals(pair.Key, deviceKey.Trim(), StringComparison.OrdinalIgnoreCase)).Value
                ?? new WirelessDeviceUserPreferences();
    }

    public IReadOnlyList<WirelessDeviceBatteryInfo> GetCardDevices(
        IReadOnlyList<WirelessDeviceBatteryInfo> devices, bool fromHover, string? deviceKey)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var visible = devices.Where(device => !string.IsNullOrWhiteSpace(device.Key) &&
            (!fromHover || comparer.Equals(device.Key, deviceKey)) &&
            !IsIgnored(device.Key) && !GetDevicePreferences(device.Key).HiddenInList)
            .DistinctBy(device => device.Key, comparer);
        if (fromHover || CardDeviceOrder is not { Length: > 0 }) return visible.ToArray();

        var slots = new Dictionary<string, int>(comparer);
        foreach (var key in CardDeviceOrder)
            if (!string.IsNullOrWhiteSpace(key)) slots.TryAdd(key, slots.Count);
        return visible.OrderBy(device => slots.GetValueOrDefault(device.Key, int.MaxValue)).ToArray();
    }

    public string ResolveDisplayName(WirelessDeviceBatteryInfo device)
    {
        var custom = GetDevicePreferences(device.Key).CustomName;
        return string.IsNullOrWhiteSpace(custom) ? device.Name : custom!;
    }

    public string ResolveIconKind(string deviceKey, string? recommendedKind)
    {
        var custom = GetDevicePreferences(deviceKey).IconKind;
        return WirelessDeviceIconCatalog.NormalizeOverride(custom) ?? WirelessDeviceIconCatalog.NormalizeRecommended(recommendedKind);
    }

    public int ResolveLowThreshold(string deviceKey) =>
        GetDevicePreferences(deviceKey).LowBatteryThreshold ?? DefaultLowThreshold;
}

/// <summary>Built-in visual choices for wireless-device icons. An unset override uses the detected kind.</summary>
public static class WirelessDeviceIconCatalog
{
    private static readonly string[] Kinds = ["mouse", "headset", "earbuds", "keyboard", "gamepad", "speaker", "microphone", "phone", "cooler", "other"];

    public static IReadOnlyList<string> BuiltInKinds { get; } = Array.AsReadOnly(Kinds);

    public static string? NormalizeOverride(string? kind)
    {
        var normalized = kind?.Trim().ToLowerInvariant();
        return normalized is not null && Kinds.Contains(normalized, StringComparer.Ordinal) ? normalized : null;
    }

    public static string NormalizeRecommended(string? kind) => NormalizeOverride(kind) ?? "other";
}

public sealed record WirelessBatteryLowAlertEventArgs(
    WirelessDeviceBatteryInfo Device,
    string EffectiveName,
    int ThresholdPercent);
