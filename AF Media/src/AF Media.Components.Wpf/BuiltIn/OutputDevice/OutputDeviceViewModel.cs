using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AFMedia.Components.BuiltIn.Audio;

namespace AFMedia.Components.Wpf.BuiltIn.OutputDevice;

public partial class OutputDeviceViewModel : ComponentViewModelBase
{
    private readonly Action<object?>? _selectionRequested;
    private readonly Action<int, object?>? _wheelRequested;

    public OutputDeviceViewModel(
        string instanceId,
        OutputDeviceSettings settings,
        Action<object?>? selectionRequested = null,
        Action<int, object?>? wheelRequested = null) : base(instanceId)
    {
        Settings = settings;
        _selectionRequested = selectionRequested;
        _wheelRequested = wheelRequested;
    }

    public OutputDeviceSettings Settings { get; }
    public double ButtonSizeDip => Math.Clamp(Settings.ButtonSizeDip, 20, 96);
    public double IconBoxSizeDip => Math.Round(ButtonSizeDip * (16.0 / 24.0), 2);
    public double IconFontSizeDip => Math.Round(ButtonSizeDip * (14.0 / 24.0), 2);

    // 悬停/聚焦气泡内容 = 当前输出设备名；未知时为 null，让 WPF 直接不显示气泡。
    // Hover/focus bubble content = current output device name; null hides the bubble entirely.
    [ObservableProperty] private string? deviceName;

    [RelayCommand]
    private void Select(object? anchor) => _selectionRequested?.Invoke(anchor);

    public void RequestWheel(int delta, object? anchor) => _wheelRequested?.Invoke(delta, anchor);
}
