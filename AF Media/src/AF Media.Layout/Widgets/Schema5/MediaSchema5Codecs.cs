using AFMedia.Components.Abstractions;
using AFMedia.Components.BuiltIn.Media;
using AFMedia.Components.BuiltIn.System;
using AFMedia.Layout.Models;

namespace AFMedia.Layout.Widgets.Schema5;

internal sealed class ArtworkSchema5Codec : Schema5ComponentCodec<ArtworkSettings, ArtworkWidgetSettings>
{
    public override string TypeId => ComponentTypeIds.Artwork;
    protected override ArtworkWidgetSettings ToSchema5(ArtworkSettings settings) =>
        new(settings.CornerRadiusDip, settings.UseMediaPrimaryColor, settings.OpenSourceOnClick, settings.FullFrame, settings.NoMediaIconStyle);
    protected override ArtworkSettings FromSchema5(ArtworkWidgetSettings settings) =>
        new(settings.CornerRadiusDip, settings.UseMediaPrimaryColor, settings.OpenSourceOnClick, settings.FullFrame, settings.NoMediaIconStyle);
}

internal sealed class MediaTextSchema5Codec : Schema5ComponentCodec<MediaTextSettings, MediaTextWidgetSettings>
{
    public override string TypeId => ComponentTypeIds.MediaText;
    protected override MediaTextWidgetSettings ToSchema5(MediaTextSettings settings) =>
        new(ToLayout(settings.TextKind), settings.EnableMarquee, settings.FontSizeDip, settings.MaxLines, settings.FontWeight);
    protected override MediaTextSettings FromSchema5(MediaTextWidgetSettings settings) =>
        new(ToComponent(settings.TextKind), settings.EnableMarquee, settings.FontSizeDip, settings.MaxLines,
            Math.Clamp(settings.FontWeight, 300, 900));

    private static MediaTextKind ToLayout(MediaTextContentKind kind) => kind switch
    {
        MediaTextContentKind.Artist => MediaTextKind.Artist,
        MediaTextContentKind.TitleAndArtist => MediaTextKind.TitleAndArtist,
        _ => MediaTextKind.Title
    };

    private static MediaTextContentKind ToComponent(MediaTextKind kind) => kind switch
    {
        MediaTextKind.Artist => MediaTextContentKind.Artist,
        MediaTextKind.TitleAndArtist => MediaTextContentKind.TitleAndArtist,
        _ => MediaTextContentKind.Title
    };
}

internal sealed class MediaSourceSchema5Codec : Schema5ComponentCodec<MediaSourceSettings, MediaTextWidgetSettings>
{
    public override string TypeId => ComponentTypeIds.MediaSource;
    protected override MediaTextWidgetSettings ToSchema5(MediaSourceSettings settings) =>
        new(MediaTextKind.Source, false, settings.FontSizeDip, settings.MaxLines, settings.FontWeight);
    protected override MediaSourceSettings FromSchema5(MediaTextWidgetSettings settings) =>
        new(settings.FontSizeDip, settings.MaxLines, Math.Clamp(settings.FontWeight, 300, 900));
}

internal sealed class LyricsSchema5Codec : Schema5ComponentCodec<LyricsSettings, LyricsWidgetSettings>
{
    public override string TypeId => ComponentTypeIds.Lyrics;

    protected override LyricsWidgetSettings ToSchema5(LyricsSettings settings) => new(
        (AFMedia.Layout.Models.LyricsDisplayMode)settings.DisplayMode,
        (AFMedia.Layout.Models.LyricsTransitionKind)settings.Transition,
        settings.FontSizeDip,
        settings.OffsetMilliseconds,
        settings.EnableArcScroll,
        settings.FontWeight);

    protected override LyricsSettings FromSchema5(LyricsWidgetSettings settings) => new(
        (AFMedia.Components.BuiltIn.Media.LyricsDisplayMode)settings.DisplayMode,
        (AFMedia.Components.BuiltIn.Media.LyricsTransitionKind)settings.Transition,
        settings.FontSizeDip,
        settings.OffsetMilliseconds,
        settings.EnableArcScroll,
        Math.Clamp(settings.FontWeight, 300, 900));
}
