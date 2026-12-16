using AFMedia.Models;
using AFMedia.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using Loc = AFMedia.Services.Localization;

namespace AFMedia.Controls;

// Keep the same controls in the visual tree while the cooler telemetry changes.
internal sealed class CoolerCard : ObservableObject
{
    private WirelessCoolerInfo? _reading;
    private bool _busy;
    private bool _failed;
    private bool _modeReading;
    private bool _modeChanging;
    private bool _modeFailed;
    private bool _modeInitialized;
    private long _lastModeReadAttemptTick;

    public bool SmartOn => _reading?.FlydigiMode is >= 0 and <= 2 ||
        (_reading?.FlydigiModeKnown != true && _reading?.IsSmart == true);
    public bool ShowSmartModeSelector => _modeInitialized && SmartOn;
    public bool CanToggleSmart => !_busy && !_modeReading && !_modeChanging && _reading is { Running: true };
    public bool CanSelectSmartMode => _modeInitialized && SmartOn &&
        _reading?.FlydigiModeReadFailed != true && !_busy && !_modeReading && !_modeChanging;
    public int? SelectedSmartMode => SmartOn ? _reading?.FlydigiMode : null;
    public SmartModeOption[] SmartModes { get; }
    public string SmartState => _modeReading ? Loc.Get("Main.Cooler.Switching") :
        _modeChanging ? Loc.Get("Main.Cooler.Switching") :
        _reading?.FlydigiModeReadFailed == true ? Loc.Get("Main.Cooler.OfficialModeUnavailable") :
        _modeFailed || _failed ? Loc.Get("Main.Cooler.Failed") :
        SmartOn ? Loc.Get("Main.Cooler.SmartOn") : Loc.Get("Main.Cooler.SmartOff");
    public double SmartModeSelectorOpacity => _reading?.FlydigiModeReadFailed == true ? 0.55 : 1.0;

    public string Key { get; }
    public GearButton[] Buttons { get; }
    public string Rpm => _reading is { } s ? $"{s.Rpm} RPM" : "— RPM";
    public string Target => _reading is { Running: true } s ? Loc.Get("Main.Cooler.Target", s.TargetRpm) : string.Empty;
    public string Mode => SmartOn
        ? Loc.Get(SelectedSmartMode switch
        {
            0 => "Main.Cooler.SmartModeQuiet",
            1 => "Main.Cooler.SmartModePerformance",
            _ => "Main.Cooler.SmartModeCustom"
        })
        : ModeText(_reading);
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
        SmartModes = Enumerable.Range(0, 3).Select(i => new SmartModeOption(this, i)).ToArray();
    }

    public void Update(WirelessCoolerInfo? reading)
    {
        var previous = _reading;
        _reading = reading;
        if (reading?.FlydigiModeKnown == true)
        {
            _modeInitialized = true;
            _modeFailed = reading.FlydigiModeReadFailed;
        }
        if (previous?.Rpm != reading?.Rpm) OnPropertyChanged(nameof(Rpm));
        if (previous?.TargetRpm != reading?.TargetRpm || previous?.Running != reading?.Running ||
            previous?.Gear != reading?.Gear || previous?.FlydigiMode != reading?.FlydigiMode)
            OnPropertyChanged(nameof(Target));
        if (reading?.Running != true)
        {
            _modeInitialized = false;
            _modeFailed = false;
            _lastModeReadAttemptTick = 0;
        }
        if (previous?.Gear == reading?.Gear && previous?.Running == reading?.Running &&
            previous?.SmartManaged == reading?.SmartManaged && previous?.SmartSupported == reading?.SmartSupported &&
            previous?.ReturnGear == reading?.ReturnGear &&
            previous?.FlydigiMode == reading?.FlydigiMode &&
            previous?.FlydigiModeKnown == reading?.FlydigiModeKnown &&
            previous?.FlydigiCustomAvailable == reading?.FlydigiCustomAvailable &&
            previous?.FlydigiModeReadFailed == reading?.FlydigiModeReadFailed &&
            (previous is null || (reading is not null && previous.Presets.SequenceEqual(reading.Presets) &&
             previous.Allowed.SequenceEqual(reading.Allowed)))) return;
        _failed = false;
        if (reading?.Running != true) _modeInitialized = false;
        OnPropertyChanged(nameof(Target));
        OnPropertyChanged(nameof(Mode));
        RefreshButtons();
    }

    private void RefreshButtons()
    {
        OnPropertyChanged(nameof(SmartOn));
        OnPropertyChanged(nameof(ShowSmartModeSelector));
        OnPropertyChanged(nameof(SmartState));
        OnPropertyChanged(nameof(CanToggleSmart));
        OnPropertyChanged(nameof(CanSelectSmartMode));
        OnPropertyChanged(nameof(SmartModeSelectorOpacity));
        OnPropertyChanged(nameof(SelectedSmartMode));
        foreach (var button in Buttons) button.Refresh();
        foreach (var mode in SmartModes) mode.Refresh();
    }

    internal async Task SelectAsync(int gear, Func<string, int, int, Task<bool>> select)
    {
        if (_busy || SmartOn || _reading?.CanSelect(gear) != true || gear == _reading.Gear) return;
        var rpm = _reading.Presets[gear - 1];
        await RunChangeAsync(() => select(Key, gear, rpm));
    }

    internal async Task RefreshOfficialModeAsync(Func<string, Task<FlydigiModeRead>> read)
    {
        if (_modeInitialized || _modeReading || _reading is not { Running: true } ||
            !Key.StartsWith("bt:", StringComparison.OrdinalIgnoreCase)) return;
        var now = Environment.TickCount64;
        if (now - _lastModeReadAttemptTick < 15_000) return;
        _lastModeReadAttemptTick = now;
        _modeReading = true;
        RefreshButtons();
        try
        {
            var result = await read(Key);
            _modeFailed = !result.Success;
            _modeInitialized = result.Success;
            if (result.Success && _reading is { } current)
                _reading = current with
                {
                    FlydigiMode = result.Mode,
                    FlydigiModeKnown = true,
                    FlydigiModeReadFailed = false,
                    FlydigiCustomAvailable = result.CustomAvailable
                };
            else if (!result.Success && _reading is { } lastReading)
                _reading = lastReading with { FlydigiModeKnown = false, FlydigiModeReadFailed = true };
            OnPropertyChanged(nameof(Mode));
        }
        catch (Exception exception)
        {
            _modeFailed = true;
            DiagnosticsLogService.Write("wireless-cooler-mode-initial-read", exception, Key);
        }
        finally
        {
            _modeReading = false;
            RefreshButtons();
        }
    }

    internal async Task ChangeOfficialModeAsync(int? mode, Func<string, int, Task<bool>>? selectSmart,
        Func<string, Task<bool>>? selectFixed = null)
    {
        if (_modeChanging || _reading is not { Running: true } ||
            !Key.StartsWith("bt:", StringComparison.OrdinalIgnoreCase)) return;
        if (mode is < 0 or > 2) return;
        _modeChanging = true;
        _modeFailed = false;
        RefreshButtons();
        try
        {
            var confirmed = mode is { } preset
                ? selectSmart is not null && await selectSmart(Key, preset)
                : selectFixed is not null && await selectFixed(Key);
            _modeFailed = !confirmed;
            if (confirmed)
            {
                _modeInitialized = true;
                if (_reading is { } reading)
                    _reading = reading with
                    {
                        FlydigiMode = mode,
                        FlydigiModeKnown = true,
                        FlydigiModeReadFailed = false,
                        FlydigiCustomAvailable = mode == 2 || reading.FlydigiCustomAvailable
                    };
                OnPropertyChanged(nameof(Mode));
            }
        }
        catch (Exception exception)
        {
            _modeFailed = true;
            DiagnosticsLogService.Write("wireless-cooler-mode-selection", exception, $"key={Key}; mode={mode?.ToString() ?? "fixed"}");
        }
        finally
        {
            _modeChanging = false;
            RefreshButtons();
        }
    }

    private async Task RunChangeAsync(Func<Task<bool>> change) => await RunChangeAsync(async () => (bool?)await change());

    private async Task RunChangeAsync(Func<Task<bool?>> change)
    {
        _busy = true;
        _failed = false;
        RefreshButtons();
        try
        {
            var result = await change();
            _failed = result == false;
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
        public bool Enabled => !card._busy && !card.SmartOn && card._reading?.CanSelect(gear) == true;
        internal void Refresh() => OnPropertyChanged(string.Empty);
    }

    internal sealed class SmartModeOption(CoolerCard card, int mode) : ObservableObject
    {
        public int Mode => mode;
        public string Label => Loc.Get(mode switch
        {
            0 => "Main.Cooler.SmartModeQuiet",
            1 => "Main.Cooler.SmartModePerformance",
            _ => "Main.Cooler.SmartModeCustom"
        });
        public bool Enabled => card._modeInitialized && card._reading?.FlydigiModeReadFailed != true &&
            !card._busy && !card._modeReading && !card._modeChanging &&
            (mode != 2 || card._reading?.FlydigiCustomAvailable == true);
        internal void Refresh() => OnPropertyChanged(string.Empty);
    }
}
