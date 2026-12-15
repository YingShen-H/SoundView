using AFMedia.Models;
using AFMedia.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using Loc = AFMedia.Services.Localization;

namespace AFMedia.Controls;

// Keep the same four buttons in the visual tree while the tachometer changes.
internal sealed class CoolerCard : ObservableObject
{
    private WirelessCoolerInfo? _reading;
    private bool _busy;
    private bool _failed;
    private bool _noTemperature;

    public bool SmartOn => _reading?.IsSmart == true;
    public bool CanToggleSmart => !_busy && _reading?.CanToggleSmart == true;
    public string SmartState => Loc.Get(SmartOn ? "Main.Cooler.SmartOn" : "Main.Cooler.SmartOff");

    public string Key { get; }
    public GearButton[] Buttons { get; }
    public string Rpm => _reading is { } s ? $"{s.Rpm} RPM" : "— RPM";
    public string Target => _reading is { Running: true } s ? Loc.Get("Main.Cooler.Target", s.TargetRpm) : string.Empty;
    public string Mode => ModeText(_reading);
    public string Hint => Loc.Get(_reading is null ? "Main.Cooler.NoData" : _busy ? "Main.Cooler.Switching" :
        _noTemperature ? "Main.Cooler.NoTemperature" : _failed ? "Main.Cooler.Failed" : !_reading.Running ? "Main.Cooler.Standby" :
        !_reading.Allowed.Any(a => a) ? "Main.Cooler.ReadOnly" :
        _reading.SmartManaged ? "Main.Cooler.SmartManagedHint" : _reading.IsSmart ? "Main.Cooler.SmartExternalHint" :
        _reading.SmartSupported ? "Main.Cooler.SmartReadyHint" : "Main.Cooler.SmartHint");

    public static string ModeText(WirelessCoolerInfo? s) => s switch
    {
        null => Loc.Get("Main.Plugin.WirelessBatteryOffline"),
        { Running: false } => Loc.Get("Main.Cooler.Standby"),
        _ => Loc.Get($"Main.Cooler.Gear{s.Gear}")
    };

    public CoolerCard(string key, WirelessCoolerInfo? reading)
    {
        Key = key;
        _reading = reading;
        Buttons = Enumerable.Range(1, 4).Select(i => new GearButton(this, i)).ToArray();
    }

    public void Update(WirelessCoolerInfo? reading)
    {
        var previous = _reading;
        _reading = reading;
        if (previous?.Rpm != reading?.Rpm) OnPropertyChanged(nameof(Rpm));
        if (previous?.TargetRpm != reading?.TargetRpm || previous?.Running != reading?.Running)
            OnPropertyChanged(nameof(Target));
        if (previous?.Gear == reading?.Gear && previous?.Running == reading?.Running &&
            previous?.SmartManaged == reading?.SmartManaged && previous?.SmartSupported == reading?.SmartSupported &&
            previous?.ReturnGear == reading?.ReturnGear &&
            (previous is null || (reading is not null && previous.Presets.SequenceEqual(reading.Presets) &&
             previous.Allowed.SequenceEqual(reading.Allowed)))) return;
        _failed = false;
        _noTemperature = false;
        OnPropertyChanged(nameof(Mode));
        RefreshButtons();
    }

    private void RefreshButtons()
    {
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(SmartOn));
        OnPropertyChanged(nameof(SmartState));
        OnPropertyChanged(nameof(CanToggleSmart));
        foreach (var button in Buttons) button.Refresh();
    }

    internal async Task SelectAsync(int gear, Func<string, int, int, Task<bool>> select)
    {
        if (_busy || _reading?.CanSelect(gear) != true || gear == _reading.Gear) return;
        var rpm = _reading.Presets[gear - 1];
        await RunChangeAsync(() => select(Key, gear, rpm));
    }

    internal async Task ToggleSmartAsync(Func<string, Task<bool?>> enable,
        Func<string, int, Task<bool>> disable,
        Func<string, int, int, Task<bool>> select)
    {
        if (!CanToggleSmart || _reading is not { } reading) return;
        if (reading.IsSmart) await RunChangeAsync(() => disable(Key, reading.ReturnGear));
        else await RunChangeAsync(() => enable(Key));
    }

    private async Task RunChangeAsync(Func<Task<bool>> change) => await RunChangeAsync(async () => (bool?)await change());

    private async Task RunChangeAsync(Func<Task<bool?>> change)
    {
        _busy = true;
        _failed = false;
        _noTemperature = false;
        RefreshButtons();
        try
        {
            var result = await change();
            _failed = result == false;
            _noTemperature = result is null;
        }
        catch (Exception exception)
        {
            _failed = true;
            DiagnosticsLogService.Write("wireless-cooler-selection", exception);
        }
        finally
        {
            _busy = false;
            RefreshButtons();
        }
    }

    internal sealed class GearButton(CoolerCard card, int gear) : ObservableObject
    {
        public CoolerCard Card => card;
        public int Gear => gear;
        public string Label => Loc.Get($"Main.Cooler.Gear{gear}");
        public string Speed => card._reading?.Presets[gear - 1] is > 0 and var rpm ? $"{rpm}" : "—";
        public bool Active => card._reading is { Running: true } s && s.Gear == gear;
        public bool Enabled => !card._busy && card._reading?.CanSelect(gear) == true;
        internal void Refresh() => OnPropertyChanged(string.Empty);
    }
}
