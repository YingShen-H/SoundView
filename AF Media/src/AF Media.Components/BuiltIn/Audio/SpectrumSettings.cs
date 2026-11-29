using AFMedia.Components.Abstractions;

namespace AFMedia.Components.BuiltIn.Audio;

public sealed record SpectrumSettings(int BandCount = SpectrumSettings.DefaultBandCount, int RefreshRateHz = 20, int SensitivityPercent = 100) : IComponentSettings
{
    public const int DefaultBandCount = 9;
    public const int MaximumBandCount = 20;

    public string TypeId => ComponentTypeIds.Spectrum;
}
