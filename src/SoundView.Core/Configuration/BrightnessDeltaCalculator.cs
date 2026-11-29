using SoundView.Core.Models;

namespace SoundView.Core.Configuration;

public static class BrightnessDeltaCalculator
{
    public static double? CalculateAverage(IEnumerable<MonitorBrightnessState> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);

        var values = monitors
            .Where(monitor => monitor.IsSupported && monitor.HasFreshValue && monitor.Percent.HasValue)
            .Select(monitor => Math.Clamp(monitor.Percent!.Value, 0, 100))
            .ToArray();

        return values.Length == 0 ? null : values.Average();
    }

    public static IReadOnlyDictionary<string, double> ApplyDelta(
        IReadOnlyDictionary<string, double> startValues,
        double delta,
        IReadOnlySet<string> currentlyConnectedIds)
    {
        ArgumentNullException.ThrowIfNull(startValues);
        ArgumentNullException.ThrowIfNull(currentlyConnectedIds);

        if (!double.IsFinite(delta))
        {
            throw new ArgumentOutOfRangeException(nameof(delta), "亮度差值必须是有限数字。");
        }

        return startValues
            .Where(entry => currentlyConnectedIds.Contains(entry.Key))
            .ToDictionary(
                entry => entry.Key,
                entry => Math.Clamp(entry.Value + delta, 0, 100),
                StringComparer.Ordinal);
    }
}
