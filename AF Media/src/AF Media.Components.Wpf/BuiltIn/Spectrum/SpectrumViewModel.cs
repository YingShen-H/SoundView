using System.Collections;
using CommunityToolkit.Mvvm.ComponentModel;
using AFMedia.Components.BuiltIn.Audio;

namespace AFMedia.Components.Wpf.BuiltIn.Spectrum;

public partial class SpectrumViewModel : ComponentViewModelBase
{
    private readonly float[] _valueBuffer = new float[SpectrumSettings.MaximumBandCount];
    private readonly SpectrumValuesView _valuesView;
    private int _valueCount;
    private int _valuesRevision;

    public SpectrumViewModel(string instanceId, SpectrumSettings settings) : base(instanceId)
    {
        Settings = settings;
        _valuesView = new SpectrumValuesView(_valueBuffer);
    }

    public SpectrumSettings Settings { get; }
    public IReadOnlyList<float> Values => _valuesView;
    public int ValuesRevision => _valuesRevision;
    [ObservableProperty] private bool isAudioAvailable = true;

    partial void OnIsAudioAvailableChanged(bool value) => WarningCode = value ? null : "Spectrum.AudioUnavailable";

    public void SetValues(IReadOnlyList<float> source)
    {
        var count = Math.Min(source.Count, Math.Clamp(Settings.BandCount, 1, SpectrumDefinition.MaximumBandCount));
        var changed = count != _valueCount;
        for (var index = 0; index < count; index++)
        {
            var value = SpectrumDefinition.GetBandPeak(source, index, count);
            if (_valueBuffer[index].Equals(value))
            {
                continue;
            }

            changed = true;
            _valueBuffer[index] = value;
        }

        for (var index = count; index < _valueCount; index++)
        {
            if (_valueBuffer[index] == 0)
            {
                continue;
            }

            changed = true;
            _valueBuffer[index] = 0;
        }

        _valueCount = count;
        _valuesView.Count = count;
        if (!changed)
        {
            return;
        }

        _valuesRevision++;
        OnPropertyChanged(nameof(ValuesRevision));
    }

    private sealed class SpectrumValuesView(float[] buffer) : IReadOnlyList<float>
    {
        internal int Count { get; set; }

        int IReadOnlyCollection<float>.Count => Count;

        public float this[int index]
        {
            get
            {
                if ((uint)index >= (uint)Count)
                {
                    throw new ArgumentOutOfRangeException(nameof(index));
                }

                return buffer[index];
            }
        }

        public IEnumerator<float> GetEnumerator()
        {
            for (var index = 0; index < Count; index++)
            {
                yield return buffer[index];
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
