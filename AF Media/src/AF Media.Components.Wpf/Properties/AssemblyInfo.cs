using System.Windows.Markup;

// XAML's clr-namespace mapping parser does not accept assembly names containing
// spaces. Export a stable XML namespace while preserving the product assembly name.
[assembly: XmlnsDefinition("urn:soundview:af-media:components", "AFMedia.Components.Wpf.BuiltIn.Artwork")]
[assembly: XmlnsDefinition("urn:soundview:af-media:components", "AFMedia.Components.Wpf.Controls")]
[assembly: XmlnsDefinition("urn:soundview:af-media:components", "AFMedia.Components.Wpf.Plugins.WirelessBattery")]
