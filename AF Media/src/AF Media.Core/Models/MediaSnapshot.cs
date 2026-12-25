using AFMedia.Abstractions;

namespace AFMedia.Models;

public sealed record MediaSnapshot(
    bool IsConnected,
    bool IsPlaying,
    bool CanPlayPause,
    bool CanSkipPrevious,
    bool CanSkipNext,
    string Title,
    string Artist,
    string SourceId,
    string SourceName,
    IArtworkImage? Artwork,
    LyricsResult? Lyrics,
    double Position)
{
    // 区分系统上报的零秒（如拖回开头）与播放器未提供 Windows 时间轴。
    public bool HasTimelinePosition { get; init; }

    // 断开快照不携带固定语言文本；窗口根据当前语言资源呈现占位符或错误信息。
    // Disconnected snapshots carry no fixed-language text; windows resolve placeholders or errors from current resources.
    public static MediaSnapshot Disconnected { get; } = new(
        false,
        false,
        false,
        false,
        false,
        string.Empty,
        string.Empty,
        string.Empty,
        string.Empty,
        null,
        null,
        0);
}
