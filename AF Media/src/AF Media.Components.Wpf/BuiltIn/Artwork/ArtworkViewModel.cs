using System.Windows.Media;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AFMedia.Components.BuiltIn.Media;

namespace AFMedia.Components.Wpf.BuiltIn.Artwork;

public partial class ArtworkViewModel : ComponentViewModelBase
{
    private readonly Action<object?>? _sourceRequested;

    public ArtworkViewModel(string instanceId, ArtworkSettings settings, Action<object?>? sourceRequested = null)
        : base(instanceId)
    {
        Settings = settings;
        _sourceRequested = sourceRequested;
    }

    public ArtworkSettings Settings { get; }

    [ObservableProperty]
    private ImageSource? artwork;

    [ObservableProperty]
    private Brush? background;

    // 组件宿主按当前逻辑网格注入留白量；关闭“全框铺满”时只在图片四周保留半个网格间距。
    // The host supplies the current grid-based padding; disabled full-frame mode keeps a half-cell blank space around the artwork.
    [ObservableProperty]
    private double contentInsetDip;

    public double CornerRadiusDip => Math.Clamp(Settings.CornerRadiusDip, 0, 32);
    public bool HasArtwork => Artwork is not null;
    public bool ShowStarTrailPlaceholder =>
        !HasArtwork && Settings.NoMediaIconStyle == ArtworkPlaceholderIconStyle.StarTrail;
    public bool ShowMusicNotePlaceholder =>
        !HasArtwork && Settings.NoMediaIconStyle == ArtworkPlaceholderIconStyle.MusicNote;
    public Thickness ContentMargin => new(ContentInsetDip);

    partial void OnArtworkChanged(ImageSource? value)
    {
        OnPropertyChanged(nameof(HasArtwork));
        OnPropertyChanged(nameof(ShowStarTrailPlaceholder));
        OnPropertyChanged(nameof(ShowMusicNotePlaceholder));
    }
    partial void OnContentInsetDipChanged(double value) => OnPropertyChanged(nameof(ContentMargin));

    [RelayCommand]
    private void OpenSource(object? anchor)
    {
        if (Settings.OpenSourceOnClick) _sourceRequested?.Invoke(anchor);
    }
}
