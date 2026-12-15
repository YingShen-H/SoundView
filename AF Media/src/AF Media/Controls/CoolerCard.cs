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

    public string Key { get; }
    public GearButton[] Buttons { get; }
    public string Rpm => _reading is { } s ? $"{s.Rpm} RPM" : "— RPM";
    public string Target => _reading is { Running: true } s ? Loc.Get("Main.Cooler.Target", s.TargetRpm) : string.Empty;
    public string Mode => ModeText(_reading);
    public string Hint => Loc.Get(_reading is null ? "Main.Cooler.NoData" : _busy ? "Main.Cooler.Switching" :
        _failed ? "Main.Cooler.Failed" : !_reading.Running ? "Main.Cooler.Standby" :
        !_reading.Allowed.Any(a => a) ? "Main.Cooler.ReadOnly" : "Main.Cooler.SmartHint");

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
            (previous is null || (reading is not null && previous.Presets.SequenceEqual(reading.Presets) &&
             previous.Allowed.SequenceEqual(reading.Allowed)))) return;
        _failed = false;
        OnPropertyChanged(nameof(Mode));
        RefreshButtons();
    }

    private void RefreshButtons()
    {
        OnPropertyChanged(nameof(Hint));
        foreach (var button in Buttons) button.Refresh();
    }

    internal async Task SelectAsync(int gear, Func<string, int, int, Task<bool>> select)
    {
        if (_busy || _reading?.CanSelect(gear) != true || gear == _reading.Gear) return;
        _busy = true;
        _failed = false;
        RefreshButtons();
        try { _failed = !await select(Key, gear, _reading.Presets[gear - 1]); }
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
