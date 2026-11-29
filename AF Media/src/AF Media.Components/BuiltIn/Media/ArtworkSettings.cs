using AFMedia.Components.Abstractions;

namespace AFMedia.Components.BuiltIn.Media;

public sealed record ArtworkSettings(
    int CornerRadiusDip = 6,
    bool UseMediaPrimaryColor = false,
    bool OpenSourceOnClick = true,
    bool FullFrame = true) : IComponentSettings
{
    public string TypeId => ComponentTypeIds.Artwork;
}
