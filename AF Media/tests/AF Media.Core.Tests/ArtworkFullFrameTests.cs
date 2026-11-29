using System.Text.Json;
using System.Text.Json.Serialization;
using AFMedia.Components.Abstractions;
using AFMedia.Components.BuiltIn.Media;
using AFMedia.Layout.Models;
using AFMedia.Layout.Widgets;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class ArtworkFullFrameTests
{
    [TestMethod]
    public void LegacyArtworkSettingsDefaultToFullFrame()
    {
        const string json = """
            {
              "type": "artwork",
              "cornerRadiusDip": 6,
              "useMediaPrimaryColor": false,
              "openSourceOnClick": true
            }
            """;

        var restored = JsonSerializer.Deserialize<WidgetSettings>(json, CreateOptions());

        var artwork = Assert.IsInstanceOfType<ArtworkWidgetSettings>(restored);
        Assert.IsTrue(artwork.FullFrame);
    }

    [TestMethod]
    public void ArtworkFullFrameSettingRoundTripsThroughSchemaMapper()
    {
        var mapper = new Schema5ComponentSettingsMapper();
        var source = new ArtworkSettings(FullFrame: false);

        Assert.IsTrue(mapper.TryMapToSchema5(source, out var typeId, out var schemaSettings));
        Assert.AreEqual(ComponentTypeIds.Artwork, typeId);
        var artworkSchema = Assert.IsInstanceOfType<ArtworkWidgetSettings>(schemaSettings);
        Assert.IsFalse(artworkSchema.FullFrame);

        var widget = new LayoutWidgetElement(
            "artwork",
            true,
            LayoutGeometry.Auto,
            ComponentTypeIds.Artwork,
            artworkSchema);
        Assert.IsTrue(mapper.TryMapSettings(widget, out var restored));
        var artwork = Assert.IsInstanceOfType<ArtworkSettings>(restored);
        Assert.IsFalse(artwork.FullFrame);
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}
