namespace SoundView.App.Services;

/// <summary>Time-based attack/release and a modest amplitude lift for quiet audio.</summary>
internal sealed class AudioLevelEnvelope
{
    public double Value { get; private set; }

    public double Update(float peak, TimeSpan elapsed, bool silenced = false)
    {
        if (silenced)
        {
            return Reset();
        }

        var normalized = float.IsFinite(peak) ? Math.Clamp(peak, 0f, 1f) : 0f;
        var target = normalized <= 0.0001f ? 0d : Math.Sqrt(normalized);
        var seconds = Math.Clamp(elapsed.TotalSeconds, 0d, 1d);
        var timeConstant = target > Value ? 0.025d : 0.180d;
        Value += (target - Value) * (1d - Math.Exp(-seconds / timeConstant));
        if (target == 0d && Value < 0.002d)
        {
            Value = 0d;
        }

        return Value;
    }

    public double Reset()
    {
        Value = 0d;
        return Value;
    }
}
