using AFMedia.Abstractions;
using AFMedia.Models;
using Lyricify.Lyrics.Models;
using Lyricify.Lyrics.Providers.Web.QQMusic;
using Lyricify.Lyrics.Searchers;

namespace AFMedia.Services.Lyrics;

/// <summary>Searches QQ Music metadata and retrieves its synchronized LRC.</summary>
public sealed class QqMusicLyricsProvider : ILyricsProvider
{
    private readonly QQMusicSearcher _searcher = new();
    private readonly Api _api = new();

    public string SourceName => "QQ Music";

    public async Task<LyricsResult?> GetLyricsAsync(
        LyricsRequest request,
        CancellationToken cancellationToken)
    {
        if (!IsQqMusicSource(request.SourceId) || string.IsNullOrWhiteSpace(request.Title))
        {
            return null;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var metadata = new TrackMetadata
            {
                Title = request.Title,
                Artist = request.Artist,
                Album = request.Album,
                DurationMs = request.DurationSeconds is > 0
                    ? (int?)Math.Clamp(
                        (long)Math.Round(request.DurationSeconds.Value * 1000),
                        1,
                        int.MaxValue)
                    : null
            };
            var match = await _searcher.SearchForResult(metadata) as QQMusicSearchResult;
            cancellationToken.ThrowIfCancellationRequested();
            if (match is null || string.IsNullOrWhiteSpace(match.Mid))
            {
                return null;
            }

            var raw = await _api.GetLyric(match.Mid);
            cancellationToken.ThrowIfCancellationRequested();
            var lrc = raw?.Lyric;
            var translation = raw?.Trans;
            if (!LooksLikeLrc(lrc) && raw is not null)
            {
                try
                {
                    var decoded = raw.Decode();
                    lrc = decoded.Lyric;
                    translation = decoded.Trans;
                }
                catch
                {
                    return null;
                }
            }

            return string.IsNullOrWhiteSpace(lrc)
                ? null
                : new LyricsResult(
                    SourceName,
                    lrc.Trim(),
                    string.IsNullOrWhiteSpace(translation) ? null : translation.Trim());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsQqMusicSource(string? sourceId) =>
        !string.IsNullOrWhiteSpace(sourceId) &&
        (sourceId.Contains("qqmusic", StringComparison.OrdinalIgnoreCase) ||
            sourceId.Contains("qq music", StringComparison.OrdinalIgnoreCase) ||
            sourceId.Contains("QQ音乐", StringComparison.OrdinalIgnoreCase));

    private static bool LooksLikeLrc(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Contains('[', StringComparison.Ordinal);
}
