namespace AFMedia.Components.Wpf.Plugins.WirelessBattery;

// Drawing and pointer readout must stop at the same gaps and forecast limits.
internal readonly record struct BatteryChartTimeline(
    IReadOnlyList<BatteryHistoryChartPoint>? History, long Now, int? LivePercent, double RatePerHour)
{
    internal const long HalfWindow = 12 * 3600;

    internal double ForecastHours => LivePercent is { } pct && double.IsFinite(RatePerHour) && RatePerHour != 0
        ? Math.Min(12, RatePerHour > 0 ? (100 - pct) / RatePerHour : -pct / RatePerHour)
        : 0;

    internal long TimeAt(double fraction)
    {
        var seconds = Now + (2 * Math.Clamp(fraction, 0, 1) - 1) * HalfWindow;
        var minute = (long)Math.Round(seconds / 60, MidpointRounding.AwayFromZero) * 60;
        return Math.Abs(minute - Now) < 90 ? Now : Math.Clamp(minute, Now - HalfWindow, Now + HalfWindow);
    }

    // Report the last actual sample, but place the marker on the line between samples.
    internal (double Level, double Marker)? Read(long time)
    {
        if (time == Now && LivePercent is { } current) return (current, current);
        if (time > Now)
        {
            var hours = (time - Now) / 3600.0;
            if (LivePercent is not { } pct || hours > ForecastHours) return null;
            var estimate = pct + RatePerHour * hours;
            return (estimate, estimate);
        }

        if (History is not { Count: > 0 } points) return null;
        var lo = 0;
        var hi = points.Count;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (points[mid].Timestamp <= time) lo = mid + 1;
            else hi = mid;
        }

        if (lo == 0) return null;
        var previous = points[lo - 1];
        if (previous.Timestamp == time) return (previous.Level, previous.Level);
        var next = lo < points.Count ? points[lo] : null;
        if (next is { IsSegmentStart: true } || (next is null && LivePercent is null)) return null;
        var end = next?.Timestamp ?? Now;
        var endLevel = next?.Level ?? LivePercent!.Value;
        var fraction = (double)(time - previous.Timestamp) / (end - previous.Timestamp);
        return (previous.Level, previous.Level + (endLevel - previous.Level) * fraction);
    }

    internal string Readout(long time, string nowLabel, string noReadingLabel, string forecastLabel)
    {
        var clock = time == Now ? nowLabel : DateTimeOffset.FromUnixTimeSeconds(time).ToLocalTime().ToString("HH:mm");
        if (Read(time) is not { } value) return $"{clock}   {noReadingLabel}";
        var change = Read(time - 3600) is { } prior ? $"   {FormatChange(value.Level - prior.Level)} / 1 h" : "";
        var level = Math.Round(value.Level, MidpointRounding.AwayFromZero);
        return time > Now ? $"{clock}   ≈ {level}%{change}   ({forecastLabel})" : $"{clock}   {level}%{change}";
    }

    private static string FormatChange(double delta)
    {
        var magnitude = Math.Abs(delta);
        if (magnitude < 0.05) return "±0%";
        var number = magnitude.ToString(magnitude < 0.95 ? "0.0" : "0");
        return (delta > 0 ? "+" : "−") + number + "%";
    }
}
