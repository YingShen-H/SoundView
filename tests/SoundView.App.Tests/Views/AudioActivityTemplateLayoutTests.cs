using System.Xml.Linq;

namespace SoundView.App.Tests.Views;

public sealed class AudioActivityTemplateLayoutTests
{
    [Theory]
    [InlineData("AudioActivityHalo")]
    [InlineData("AudioActivityTrack")]
    public void AudioActivityOverlayIsHostedByCanvas(string overlayName)
    {
        var xamlPath = Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "RoutePanelView.xaml");
        var xaml = XDocument.Load(xamlPath);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var overlay = xaml
            .Descendants()
            .Single(element => (string?)element.Attribute(x + "Name") == overlayName);

        Assert.NotNull(overlay.Parent);
        Assert.Equal("Canvas", overlay.Parent!.Name.LocalName);
    }
}
