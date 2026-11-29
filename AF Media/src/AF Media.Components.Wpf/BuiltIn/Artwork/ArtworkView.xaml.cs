using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.ComponentModel;

namespace AFMedia.Components.Wpf.BuiltIn.Artwork;

public partial class ArtworkView : UserControl
{
    private ArtworkViewModel? _viewModel;
    private Grid? _contentHost;

    public ArtworkView()
    {
        InitializeComponent();
        ArtworkButton.SizeChanged += (_, _) => UpdateArtworkClip();
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => UpdateArtworkClip();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= ViewModelOnPropertyChanged;
        }

        _viewModel = args.NewValue as ArtworkViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += ViewModelOnPropertyChanged;
        }

        UpdateArtworkClip();
    }

    private void ViewModelOnPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ArtworkViewModel.ContentInsetDip) or nameof(ArtworkViewModel.ContentMargin))
        {
            UpdateArtworkClip();
        }
    }

    private void UpdateArtworkClip()
    {
        ArtworkButton.ApplyTemplate();
        if (ArtworkButton.Template.FindName("PART_ArtworkClipHost", ArtworkButton) is not Grid clipHost)
        {
            return;
        }

        if (DataContext is not ArtworkViewModel viewModel ||
            clipHost.ActualWidth <= 0 ||
            clipHost.ActualHeight <= 0)
        {
            clipHost.Clip = null;
            return;
        }

        var radius = Math.Min(
            viewModel.CornerRadiusDip,
            Math.Min(clipHost.ActualWidth, clipHost.ActualHeight) / 2);
        clipHost.Clip = new RectangleGeometry(
            new Rect(0, 0, clipHost.ActualWidth, clipHost.ActualHeight),
            radius,
            radius);

        if (ArtworkButton.Template.FindName("PART_ArtworkContentHost", ArtworkButton) is not Grid contentHost)
        {
            return;
        }

        if (!ReferenceEquals(_contentHost, contentHost))
        {
            if (_contentHost is not null)
            {
                _contentHost.SizeChanged -= ContentHostOnSizeChanged;
            }

            _contentHost = contentHost;
            _contentHost.SizeChanged += ContentHostOnSizeChanged;
        }

        if (contentHost.ActualWidth <= 0 || contentHost.ActualHeight <= 0)
        {
            contentHost.Clip = null;
            return;
        }

        // The inset is a real blank frame around the artwork. Keep the configured
        // radius unchanged on the smaller content rectangle so values such as 0-6
        // remain visibly adjustable when full-frame mode is disabled.
        var contentRadius = Math.Min(
            viewModel.CornerRadiusDip,
            Math.Min(contentHost.ActualWidth, contentHost.ActualHeight) / 2);
        contentHost.Clip = new RectangleGeometry(
            new Rect(0, 0, contentHost.ActualWidth, contentHost.ActualHeight),
            contentRadius,
            contentRadius);
    }

    private void ContentHostOnSizeChanged(object sender, SizeChangedEventArgs args) => UpdateArtworkClip();
}
