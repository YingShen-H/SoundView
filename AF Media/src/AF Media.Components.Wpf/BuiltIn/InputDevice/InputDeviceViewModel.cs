using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AFMedia.Components.BuiltIn.Audio;

namespace AFMedia.Components.Wpf.BuiltIn.InputDevice;

public partial class InputDeviceViewModel : ComponentViewModelBase
{
    private readonly Action<object?>? _selectionRequested;
    private readonly Action<int, object?>? _wheelRequested;
    private readonly Action<bool, object?>? _hoverRequested;

    public InputDeviceViewModel(
        string instanceId,
        InputDeviceSettings settings,
        Action<object?>? selectionRequested = null,
        Action<int, object?>? wheelRequested = null,
        Action<bool, object?>? hoverRequested = null) : base(instanceId)
    {
        Settings = settings;
        _selectionRequested = selectionRequested;
        _wheelRequested = wheelRequested;
        _hoverRequested = hoverRequested;
    }

    public InputDeviceSettings Settings { get; }
    public double ButtonSizeDip => Math.Clamp(Settings.ButtonSizeDip, 20, 96);
    public double IconBoxSizeDip => Math.Round(ButtonSizeDip * (16.0 / 24.0), 2);
    public double IconFontSizeDip => Math.Round(ButtonSizeDip * (14.0 / 24.0), 2);
    [ObservableProperty] private string? deviceName;

    [RelayCommand]
    private void Select(object? anchor) => _selectionRequested?.Invoke(anchor);

    public void RequestWheel(int delta, object? anchor) => _wheelRequested?.Invoke(delta, anchor);

    public void RequestHover(bool isHovered, object? anchor) => _hoverRequested?.Invoke(isHovered, anchor);
}
