using SoundView.Core.Models;

namespace SoundView.Core.Geometry;

public static class OverlapCalculator
{
    public static long GetArea(ScreenRect rect)
    {
        return rect.IsEmpty ? 0 : (long)rect.Width * rect.Height;
    }

    public static ScreenRect? Intersect(ScreenRect first, ScreenRect second)
    {
        var left = Math.Max(first.Left, second.Left);
        var top = Math.Max(first.Top, second.Top);
        var right = Math.Min(first.Right, second.Right);
        var bottom = Math.Min(first.Bottom, second.Bottom);
        var result = new ScreenRect(left, top, right, bottom);
        return result.IsEmpty ? null : result;
    }

    public static MonitorInfo? FindDominantMonitor(ScreenRect windowRect, IReadOnlyList<MonitorInfo> monitors)
    {
        MonitorInfo? dominant = null;
        long largestArea = 0;

        foreach (var monitor in monitors)
        {
            var monitorRect = new ScreenRect(monitor.Left, monitor.Top, monitor.Right, monitor.Bottom);
            var intersection = Intersect(windowRect, monitorRect);
            var area = intersection is null ? 0 : GetArea(intersection.Value);

            if (area > largestArea)
            {
                largestArea = area;
                dominant = monitor;
            }
        }

        return largestArea == 0 ? null : dominant;
    }
}
