using System.Globalization;
using System.Xml.Linq;
using SoundView.App.ViewModels;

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
            "SliderStyles.xaml");
        var xaml = XDocument.Load(xamlPath);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var overlay = xaml
            .Descendants()
            .Single(element => (string?)element.Attribute(x + "Name") == overlayName);

        Assert.NotNull(overlay.Parent);
        Assert.Equal("Canvas", overlay.Parent!.Name.LocalName);
    }

    [Fact]
    public void DefaultDelayStepperUsesNeumorphicWellAndCommitsOnFocusTransitions()
    {
        var xamlPath = Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "SettingsView.xaml");
        var xaml = XDocument.Load(xamlPath);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var wellBorder = xaml
            .Descendants()
            .Single(element => (string?)element.Attribute(x + "Name") == "DefaultDelayWellBorder");
        Assert.Equal("{ThemeResource NeumorphicWellBackgroundBrush}", (string?)wellBorder.Attribute("Background"));
        Assert.Equal("{ThemeResource NeumorphicWellBorderBrush}", (string?)wellBorder.Attribute("BorderBrush"));

        var textBox = wellBorder
            .Descendants()
            .Single(element => (string?)element.Attribute(x + "Name") == "DefaultDelayTextBox");
        Assert.Equal("{StaticResource NeumorphicDelayTextBoxStyle}", (string?)textBox.Attribute("Style"));
        Assert.Equal("DefaultDelayTextBox_GotFocus", (string?)textBox.Attribute("GotFocus"));
        Assert.Equal("DefaultDelayTextBox_LosingFocus", (string?)textBox.Attribute("LosingFocus"));
        Assert.Equal("DefaultDelayTextBox_LostFocus", (string?)textBox.Attribute("LostFocus"));
        Assert.Equal("DefaultDelayTextBox_KeyDown", (string?)textBox.Attribute("KeyDown"));

        var decreaseButton = wellBorder
            .Descendants()
            .Single(element => (string?)element.Attribute(x + "Name") == "DecreaseDelayButton");
        var increaseButton = wellBorder
            .Descendants()
            .Single(element => (string?)element.Attribute(x + "Name") == "IncreaseDelayButton");
        Assert.Equal("{StaticResource NeumorphicStepperButtonStyle}", (string?)decreaseButton.Attribute("Style"));
        Assert.Equal("{StaticResource NeumorphicStepperButtonStyle}", (string?)increaseButton.Attribute("Style"));
        Assert.NotNull(decreaseButton.Descendants().SingleOrDefault(e => (string?)e.Attribute(x + "Name") == "DecreaseGlyphBar"));
        Assert.NotNull(increaseButton.Descendants().SingleOrDefault(e => (string?)e.Attribute(x + "Name") == "IncreaseGlyphHorizontalBar"));
        Assert.NotNull(increaseButton.Descendants().SingleOrDefault(e => (string?)e.Attribute(x + "Name") == "IncreaseGlyphVerticalBar"));

        Assert.Equal(350, SettingsViewModel.NormalizeDefaultDelayText("350", 200, CultureInfo.InvariantCulture));
        Assert.Equal(5000, SettingsViewModel.NormalizeDefaultDelayText("9999", 200, CultureInfo.InvariantCulture));
        Assert.Equal(200, SettingsViewModel.NormalizeDefaultDelayText("abc", 200, CultureInfo.InvariantCulture));
    }
}
