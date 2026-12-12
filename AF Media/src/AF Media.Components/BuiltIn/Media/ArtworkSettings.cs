using AFMedia.Components.Abstractions;

namespace AFMedia.Components.BuiltIn.Media;

public enum ArtworkPlaceholderIconStyle
{
    StarTrail = 0,
    MusicNote = 1
}

public sealed record ArtworkSettings(
    int CornerRadiusDip = 6,
    bool UseMediaPrimaryColor = false,
    bool OpenSourceOnClick = true,
    bool FullFrame = true,
    ArtworkPlaceholderIconStyle NoMediaIconStyle = ArtworkPlaceholderIconStyle.StarTrail) : IComponentSettings
{
    public string TypeId => ComponentTypeIds.Artwork;
}
