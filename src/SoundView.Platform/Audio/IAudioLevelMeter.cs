using System.Collections.ObjectModel;

namespace SoundView.Platform.Audio;

/// <summary>Read-only activity levels, independent of the configured volume values.</summary>
public interface IAudioLevelMeter : IDisposable
{
    AudioLevelSnapshot Read();

    void Reset();
}

public sealed record AudioLevelSnapshot(
    IReadOnlyDictionary<string, float> DevicePeaks,
    IReadOnlyDictionary<string, float> AppPeaks)
{
    public static AudioLevelSnapshot Empty { get; } = new(
        ReadOnlyDictionary<string, float>.Empty,
        ReadOnlyDictionary<string, float>.Empty);
}
