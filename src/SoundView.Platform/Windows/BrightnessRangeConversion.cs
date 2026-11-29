namespace SoundView.Platform.Windows;

public static class BrightnessRangeConversion
{
    public static double ToPercent(uint minimum, uint maximum, uint current)
    {
        ValidateRange(minimum, maximum, current);
        return (current - minimum) * 100d / (maximum - minimum);
    }

    public static uint FromPercent(double percent, uint minimum, uint maximum)
    {
        if (minimum >= maximum)
        {
            throw new ArgumentOutOfRangeException(nameof(maximum), "显示器亮度范围无效。");
        }

        if (!double.IsFinite(percent))
        {
            throw new ArgumentOutOfRangeException(nameof(percent), "亮度必须是有限数字。");
        }

        var clamped = Math.Clamp(percent, 0, 100);
        return (uint)Math.Round(minimum + (maximum - minimum) * clamped / 100d, MidpointRounding.AwayFromZero);
    }

    private static void ValidateRange(uint minimum, uint maximum, uint current)
    {
        if (minimum >= maximum)
        {
            throw new ArgumentOutOfRangeException(nameof(maximum), "显示器亮度范围无效。");
        }

        if (current < minimum || current > maximum)
        {
            throw new ArgumentOutOfRangeException(nameof(current), "当前亮度超出显示器原生范围。");
        }
    }
}
