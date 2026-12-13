using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AFMedia.Components.BuiltIn.Audio;

namespace AFMedia.Components.Wpf.BuiltIn.Volume;

public partial class VolumeViewModel : ComponentViewModelBase
{
    private readonly Action<object?>? _popupRequested;
    private readonly Action<int, object?>? _wheelRequested;
    private readonly Action<bool, object?>? _hoverRequested;

    public VolumeViewModel(
        string instanceId,
        VolumeSettings settings,
        Action<object?>? popupRequested = null,
        Action<int, object?>? wheelRequested = null,
        Action<bool, object?>? hoverRequested = null) : base(instanceId)
    {
        Settings = settings;
        _popupRequested = popupRequested;
        _wheelRequested = wheelRequested;
        _hoverRequested = hoverRequested;
    }

    public VolumeSettings Settings { get; }
    public double ButtonSizeDip => Math.Clamp(Settings.ButtonSizeDip, 20, 96);
    public double IconBoxSizeDip => Math.Round(ButtonSizeDip * (16.0 / 24.0), 2);
    public double IconFontSizeDip => Math.Round(ButtonSizeDip * (14.0 / 24.0), 2);
    [ObservableProperty] private int volumePercent;
    [ObservableProperty] private bool isAvailable = true;

    // 悬停/聚焦气泡内容 = 当前媒体应用音量（本地化格式，如“音量 50%”）；未知时为 null。
    // Hover/focus bubble content = current media volume (localized, e.g. "Volume 50%"); null hides it.
    [ObservableProperty] private string? toolTipText;

    [RelayCommand]
    private void OpenPopup(object? anchor) => _popupRequested?.Invoke(anchor);

    public void RequestWheel(int delta, object? anchor) => _wheelRequested?.Invoke(delta, anchor);

    public void RequestHover(bool isHovered, object? anchor) => _hoverRequested?.Invoke(isHovered, anchor);
}
