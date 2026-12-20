using AFMedia.Components.BuiltIn.Media;
using AFMedia.Components.BuiltIn.System;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Windows;

namespace AFMedia.Components.Wpf.BuiltIn.Lyrics;

public partial class LyricsViewModel : ComponentViewModelBase
{
    public LyricsViewModel(string instanceId, LyricsSettings settings) : base(instanceId) => Settings = settings;

    public LyricsSettings Settings { get; }

    [ObservableProperty] private string previousText = string.Empty;
    [ObservableProperty] private string primaryText = string.Empty;
    [ObservableProperty] private string secondaryText = string.Empty;
    [ObservableProperty] private bool hasLyrics;
    [ObservableProperty] private int contentRevision;
    [ObservableProperty] private int playbackRevision;

    private double _lineElapsedSeconds;
    private double _lineDurationSeconds = 8;
    private long _playbackReceivedTick;
    public bool ScrollEnabled { get; private set; }
    public bool IsPlaying { get; private set; }

    public double FontSizeDip => Math.Clamp(Settings.FontSizeDip, 6, 72);
    public double SecondaryFontSizeDip => Math.Max(6, FontSizeDip - 2);
    public FontWeight DisplayFontWeight => FontWeight.FromOpenTypeWeight(
        MetricDisplaySettings.NormalizeFontWeight(Settings.FontWeight));
    public FontWeight TextFontWeight => FontWeight.FromOpenTypeWeight(
        MetricDisplaySettings.NormalizeFontWeight(Settings.FontWeight - 200));
    public bool IsFloatingThreeLine => Settings.DisplayMode == LyricsDisplayMode.FloatingThreeLine;
    public bool ShowSecondary => !HasLyrics ||
        Settings.DisplayMode == LyricsDisplayMode.CurrentAndNext;

    public void SetContent(string primary, string secondary, bool lyricsAvailable)
        => SetContent(string.Empty, primary, secondary, lyricsAvailable);

    public void SetContent(string previous, string primary, string secondary, bool lyricsAvailable)
    {
        if (PreviousText == previous && PrimaryText == primary &&
            SecondaryText == secondary && HasLyrics == lyricsAvailable)
        {
            return;
        }

        HasLyrics = lyricsAvailable;
        PreviousText = previous;
        PrimaryText = primary;
        SecondaryText = secondary;
        ContentRevision++;
    }

    public void SetPlaybackProgress(double elapsedSeconds, double durationSeconds, bool isPlaying, bool scrollEnabled)
    {
        _lineElapsedSeconds = double.IsFinite(elapsedSeconds) ? Math.Max(0, elapsedSeconds) : 0;
        _lineDurationSeconds = double.IsFinite(durationSeconds) && durationSeconds > 0 ? durationSeconds : 8;
        _playbackReceivedTick = Environment.TickCount64;
        IsPlaying = isPlaying;
        ScrollEnabled = scrollEnabled && HasLyrics;
        PlaybackRevision++;
    }

    public double GetLineProgress(long nowTickCount)
    {
        if (!ScrollEnabled) return 1;
        var elapsed = _lineElapsedSeconds;
        if (IsPlaying)
        {
            elapsed += Math.Max(0, nowTickCount - _playbackReceivedTick) / 1000d;
        }
        return Math.Clamp(elapsed / _lineDurationSeconds, 0, 1);
    }

    public double GetHorizontalOffset(double viewportWidth, double textWidth, long nowTickCount)
    {
        if (viewportWidth <= 0 || textWidth <= 0)
        {
            return 0;
        }
        if (textWidth <= viewportWidth)
        {
            return (viewportWidth - textWidth) / 2;
        }
        if (!ScrollEnabled)
        {
            return 0;
        }

        // 高亮推进到视口中间后开始滚动，始终保留正在显示的位置，句首句尾自然停留。
        return -Math.Clamp(GetLineProgress(nowTickCount) * textWidth - viewportWidth / 2,
            0, textWidth - viewportWidth);
    }

    partial void OnHasLyricsChanged(bool value) => OnPropertyChanged(nameof(ShowSecondary));
}
