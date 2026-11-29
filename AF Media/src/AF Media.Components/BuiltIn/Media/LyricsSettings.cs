using AFMedia.Components.Abstractions;

namespace AFMedia.Components.BuiltIn.Media;

public enum LyricsDisplayMode
{
    CurrentLine = 0,
    CurrentAndNext = 1,
    FloatingThreeLine = 2
}

public enum LyricsTransitionKind
{
    Fade = 0,
    SlideUp = 1
}

public sealed record LyricsSettings(
    LyricsDisplayMode DisplayMode = LyricsDisplayMode.CurrentAndNext,
    LyricsTransitionKind Transition = LyricsTransitionKind.Fade,
    int FontSizeDip = 14,
    int OffsetMilliseconds = 0,
    bool EnableArcScroll = false) : IComponentSettings
{
    public string TypeId => ComponentTypeIds.Lyrics;
}
