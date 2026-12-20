using System.Globalization;
using System.Xml.Linq;
using SoundView.App.ViewModels;
using SoundView.Core.Models;

namespace SoundView.App.Tests.Views;

public sealed class AudioActivityTemplateLayoutTests
{
    [Fact]
    public void SettingsDescriptionsKeepReadableSizeAndRegularWeight()
    {
        var xamlPath = Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "SettingsView.xaml");
        var xaml = XDocument.Load(xamlPath);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var descriptionStyle = xaml
            .Descendants()
            .Single(element => (string?)element.Attribute(x + "Key") == "DescriptionStyle");
        var fontSize = descriptionStyle
            .Elements()
            .Single(element => element.Name.LocalName == "Setter" &&
                (string?)element.Attribute("Property") == "FontSize")
            .Attribute("Value")?.Value;
        var fontWeight = descriptionStyle
            .Elements()
            .Single(element => element.Name.LocalName == "Setter" &&
                (string?)element.Attribute("Property") == "FontWeight")
            .Attribute("Value")?.Value;

        Assert.Equal("11", fontSize);
        Assert.Equal("Normal", fontWeight);
    }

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

    [Fact]
    public void SettingsControlsUseGlassCompatibleNeumorphicTemplatesWithoutWhiteHighlights()
    {
        var xamlPath = Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "SettingsView.xaml");
        var xamlText = File.ReadAllText(xamlPath);
        var xaml = XDocument.Parse(xamlText);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var comboStyle = xaml
            .Descendants()
            .Single(element => (string?)element.Attribute(x + "Key") == "MonitorComboStyle");
        Assert.Contains(comboStyle.Descendants(), e => (string?)e.Attribute(x + "Name") == "DropDownWell");
        Assert.Contains(comboStyle.Descendants(), e => (string?)e.Attribute(x + "Name") == "ShadowLayer");
        var settingsPopup = comboStyle.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "Popup");
        var settingsPopupBorder = settingsPopup.Elements().Single();
        Assert.Equal("Border", settingsPopupBorder.Name.LocalName);
        Assert.Equal("PopupBorder", (string?)settingsPopupBorder.Attribute(x + "Name"));

        var routeXamlPath = Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "RoutePanelView.xaml");
        var routeXaml = XDocument.Load(routeXamlPath);
        var routeComboStyle = routeXaml
            .Descendants()
            .Single(element => (string?)element.Attribute(x + "Key") == "DefaultOutputComboStyle");
        var routePopup = routeComboStyle.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "Popup");
        var routePopupBorder = routePopup.Elements().Single();
        Assert.Equal("Border", routePopupBorder.Name.LocalName);
        Assert.Equal("PopupBorder", (string?)routePopupBorder.Attribute(x + "Name"));

        var toggleStyle = xaml
            .Descendants()
            .Single(element => (string?)element.Attribute(x + "Key") == "MiniToggleStyle");
        Assert.Contains(toggleStyle.Descendants(), e => (string?)e.Attribute(x + "Name") == "KnobShadow");
        Assert.Contains(toggleStyle.Descendants(), e => (string?)e.Attribute(x + "Name") == "KnobCoreDot");
        Assert.Contains(toggleStyle.Descendants(), e => (string?)e.Attribute(x + "Name") == "OnLabel");
        Assert.Contains(toggleStyle.Descendants(), e => (string?)e.Attribute(x + "Name") == "OffLabel");

        var backIcon = xaml
            .Descendants()
            .Single(element => (string?)element.Attribute(x + "Name") == "SettingsHeaderBackIcon");
        Assert.Equal("\uE72B", (string?)backIcon.Attribute("Glyph"));

        var stepButtonStyle = xaml
            .Descendants()
            .Single(element => (string?)element.Attribute(x + "Key") == "StepButtonStyle");
        Assert.Contains(stepButtonStyle.Descendants(), e => (string?)e.Attribute(x + "Name") == "FaceBorder");

        Assert.DoesNotContain("#E6FFFFFF", xamlText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("#FFF9FBFF", xamlText, StringComparison.OrdinalIgnoreCase);

        var gradientColors = xaml
            .Descendants()
            .Where(element =>
                (string?)element.Attribute(x + "Key") is "NeumorphicWellBackgroundBrush" or "NeumorphicStepButtonFaceBrush")
            .SelectMany(element => element.Descendants())
            .Select(stop => (string?)stop.Attribute("Color"))
            .Where(color => !string.IsNullOrEmpty(color))
            .ToList();
        Assert.NotEmpty(gradientColors);
        Assert.All(gradientColors, color => Assert.False(color!.StartsWith("#FF", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void MonitorMappingComboBoxBindsSelectedDeviceFullNameToolTip()
    {
        var xamlPath = Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "SettingsView.xaml");
        var xaml = XDocument.Load(xamlPath);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var template = xaml
            .Descendants()
            .Single(element =>
                element.Name.LocalName == "DataTemplate"
                && (string?)element.Attribute(x + "DataType") == "vm:MonitorMappingRowViewModel");
        var comboBox = template
            .Descendants()
            .Single(element => element.Name.LocalName == "ComboBox");
        Assert.Equal(
            "{x:Bind SelectedDeviceDisplayName, Mode=OneWay}",
            (string?)comboBox.Attribute("ToolTipService.ToolTip"));

        var defaultOption = new AudioDeviceInfo(string.Empty, "默认", true, true);
        var longDevice = new AudioDeviceInfo(
            "dev-hdmi-long",
            "S27R75x (NVIDIA High Definition Audio - 4K DisplayPort Output)",
            false,
            true);
        var row = new MonitorMappingRowViewModel(
            "显示器1",
            0,
            longDevice.Id,
            [defaultOption, longDevice],
            _ => { },
            hardwareIdentity: new MonitorHardwareIdentity("SAM0F9C#H4ZN123456", @"\\?\DISPLAY#SAM0F9C#1"));

        Assert.Equal(longDevice.DisplayName, row.SelectedDeviceDisplayName);

        var changedProperties = new List<string?>();
        row.PropertyChanged += (_, args) => changedProperties.Add(args.PropertyName);
        row.SelectedDevice = defaultOption;

        Assert.Equal("默认", row.SelectedDeviceDisplayName);
        Assert.Contains(nameof(MonitorMappingRowViewModel.SelectedDeviceDisplayName), changedProperties);
    }
}
