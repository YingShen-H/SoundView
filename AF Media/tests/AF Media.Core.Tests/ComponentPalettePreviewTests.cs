using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AFMedia.Layout.Defaults;
using AFMedia.LayoutEditor.Wpf.ViewModels;
using AFMedia.LayoutEditor.Wpf.Views;
using AFMedia.Settings;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize] // WPF template loading shares application resources across STA threads.
public sealed class ComponentPalettePreviewTests
{
    [STATestMethod]
    public void PreviewAppearsWhenFactoryIsAssignedAfterHostLoads()
    {
        using var model = new LayoutEditorViewModel(LayoutDefaultTemplates.LoadDocument());
        var palette = new ComponentPaletteView();
        var host = CreateHost(palette);
        host.DataContext = model.Palette[0];
        host.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        var preview = new Border { Width = 32, Height = 32 };

        palette.PreviewFactory = _ => preview;

        Assert.AreSame(preview, host.Content);
    }

    [STATestMethod]
    public void LoadedHostRebuildsPreviewWhenItsItemArrivesOrChanges()
    {
        using var model = new LayoutEditorViewModel(LayoutDefaultTemplates.LoadDocument());
        var palette = new ComponentPaletteView
        {
            PreviewFactory = item => new TextBlock { Text = item.Token }
        };
        var host = CreateHost(palette);
        host.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));

        host.DataContext = model.Palette[0];
        Assert.AreEqual(model.Palette[0].Token, (host.Content as TextBlock)?.Text);
        host.DataContext = model.Palette[1];
        Assert.AreEqual(model.Palette[1].Token, (host.Content as TextBlock)?.Text);
        host.DataContext = null;
        Assert.IsNull(host.Content);
    }

    [STATestMethod]
    public void ClearedPreviewIsRebuiltWithoutRequiringAnotherLoadedEvent()
    {
        using var model = new LayoutEditorViewModel(LayoutDefaultTemplates.LoadDocument());
        var calls = 0;
        var palette = new ComponentPaletteView
        {
            PreviewFactory = _ => { calls++; return new Border(); }
        };
        var host = CreateHost(palette);
        host.DataContext = model.Palette[0];
        host.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        host.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Assert.AreEqual(1, calls, "Repeated Loaded events must not duplicate live surfaces.");

        palette.ClearPreviews();
        Assert.IsNull(host.Content);
        host.DataContext = model.Palette[1];
        Assert.IsNotNull(host.Content);
        Assert.AreEqual(2, calls);
    }

    [STATestMethod]
    public void DragSnapshotContainsTheRenderedPaletteVisual()
    {
        var source = new Border
        {
            Width = 48,
            Height = 24,
            Background = Brushes.Red
        };
        source.Measure(new Size(48, 24));
        source.Arrange(new Rect(0, 0, 48, 24));
        source.UpdateLayout();

        var snapshot = SettingsWindow.CaptureDragVisual(source);

        Assert.IsNotNull(snapshot);
        Assert.IsTrue(snapshot.IsFrozen);
        var pixels = new byte[snapshot.PixelWidth * snapshot.PixelHeight * 4];
        snapshot.CopyPixels(pixels, snapshot.PixelWidth * 4, 0);
        Assert.IsTrue(
            Enumerable.Range(0, pixels.Length / 4).Any(index => pixels[index * 4 + 3] > 0),
            "The drag image must contain visible pixels rather than only the mouse cursor.");
    }

    [STATestMethod]
    public void EveryCategoryCreatesPreviewsAfterItsHostsHaveLoaded()
    {
        using var model = new LayoutEditorViewModel(LayoutDefaultTemplates.LoadDocument());
        var palette = new ComponentPaletteView();
        foreach (var group in model.PaletteGroups)
        {
            var hosts = group.Items.Select(item =>
            {
                var host = CreateHost(palette);
                host.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                host.DataContext = item;
                return host;
            }).ToArray();
            palette.PreviewFactory = item => new TextBlock { Text = item.Token };
            Assert.IsNotEmpty(hosts);
            foreach (var host in hosts)
            {
                var item = (ComponentPaletteItemViewModel)host.DataContext;
                Assert.AreEqual(item.Token, (host.Content as TextBlock)?.Text);
                host.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            }
        }
    }

    private static ContentControl CreateHost(ComponentPaletteView palette)
    {
        var template = (DataTemplate)palette.Resources["PaletteItemTemplate"];
        var button = (Button)template.LoadContent();
        // Loading the real card template retains its XAML event handlers.
        return Descendants((DependencyObject)button.Content).OfType<ContentControl>().Single();
    }

    [STATestMethod]
    public void PaletteCardsStayWithinViewportAfterUnconstrainedMeasurement()
    {
        using var model = new LayoutEditorViewModel(LayoutDefaultTemplates.LoadDocument());
        var palette = new ComponentPaletteView
        {
            DataContext = model,
            PreviewFactory = _ => new Border { Width = 48, Height = 40 }
        };
        var template = (DataTemplate)palette.Resources["PaletteContentTemplate"];
        var viewport = (ScrollViewer)template.LoadContent();
        viewport.DataContext = model.PaletteGroups.First(group => group.Items.Any(
            item => item.TypeId == AFMedia.Components.Abstractions.ComponentTypeIds.PlaybackCommand));
        // A scroll host can first measure with an unlimited horizontal extent.
        viewport.Measure(new Size(double.PositiveInfinity, 350));
        viewport.Arrange(new Rect(0, 0, 1200, 350));
        viewport.UpdateLayout();
        viewport.Measure(new Size(250, 350));
        viewport.Arrange(new Rect(0, 0, 250, 350));
        viewport.UpdateLayout();
        var cards = Descendants(viewport).OfType<Button>()
            .Where(button => button.DataContext is ComponentPaletteItemViewModel).ToArray();
        Assert.IsNotEmpty(cards);
        Assert.IsLessThanOrEqualTo(250d, viewport.ExtentWidth,
            $"Viewport={viewport.ViewportWidth}, extent={viewport.ExtentWidth}");
        foreach (var card in cards)
        {
            var content = (FrameworkElement)card.Content;
            Assert.IsLessThanOrEqualTo(250d / 3, card.ActualWidth,
                $"{((ComponentPaletteItemViewModel)card.DataContext).Token}: card={card.ActualWidth}, content={content.Width}");
        }
    }

    [STATestMethod]
    public void EveryCategoryKeepsLabelsInsideCardsAtFractionalViewportWidths()
    {
        using var model = new LayoutEditorViewModel(LayoutDefaultTemplates.LoadDocument());
        var palette = new ComponentPaletteView();
        var template = (DataTemplate)palette.Resources["PaletteContentTemplate"];
        foreach (var group in model.PaletteGroups)
        {
            var viewport = (ScrollViewer)template.LoadContent();
            viewport.DataContext = group;
            viewport.UseLayoutRounding = true;
            foreach (var width in new[] { 1200d, 250d, 198.6666666667, 333.3333333333, 250d })
            {
                viewport.Measure(new Size(width, 180));
                viewport.Arrange(new Rect(0, 0, width, 180));
                viewport.UpdateLayout();
                Assert.IsLessThanOrEqualTo(width + 1, viewport.ExtentWidth, group.DisplayName);
                var cards = Descendants(viewport).OfType<Button>()
                    .Where(button => button.DataContext is ComponentPaletteItemViewModel).ToArray();
                Assert.HasCount(group.Items.Count, cards);
                foreach (var card in cards)
                {
                    var label = Descendants(card).OfType<TextBlock>()
                        .Single(text => text.DataContext is ComponentPaletteItemViewModel);
                    var origin = label.TranslatePoint(new Point(), card);
                    Assert.IsGreaterThanOrEqualTo(-1d, origin.X);
                    Assert.IsLessThanOrEqualTo(card.ActualWidth + 1, origin.X + label.ActualWidth);
                    Assert.AreEqual(card.ActualWidth / 2, origin.X + label.ActualWidth / 2, 1d);
                }
            }
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
