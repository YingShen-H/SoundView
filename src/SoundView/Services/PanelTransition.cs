using Windows.Graphics;

namespace SoundView.App.Services;

/// <summary>
/// 面板换页过渡的纯计算部分：时间曲线与矩形插值。这里不碰任何 UI 类型，
/// 所以“缓动是否单调、端点是否精确、窗口是否底边不动”都能直接单元测试。
/// Pure math behind the panel page transition: the time curve and the rectangle
/// interpolation, kept free of UI types so it stays unit testable.
/// </summary>
internal static class PanelTransition
{
    /// <summary>
    /// Fluent 2 的 gentle 时长，与 Windows 11 面板/浮出层展开同档。
    /// Fluent 2 "gentle" duration, the same tier Windows 11 uses for flyout growth.
    /// </summary>
    public static readonly TimeSpan MotionDuration = TimeSpan.FromMilliseconds(180);

    /// <summary>
    /// 设置页展开距离长于路由页，采用紧凑轻快的展开时长，避免向上增长拖沓。
    /// The settings page expands farther than the route page; keep the duration slightly
    /// above the base motion so the longer travel remains smooth without feeling sluggish.
    /// </summary>
    public static readonly TimeSpan SettingsExpansionDuration = TimeSpan.FromMilliseconds(220);

    /// <summary>
    /// 面板从托盘弹出或收起的时长。稍长于页签切换，让小幅垂直位移有足够的缓慢感，
    /// 同时不会拖慢频繁打开音量面板的操作。
    /// Duration for showing and dismissing the panel. It is slightly longer than the
    /// page-switch duration so the short vertical travel feels deliberate without making
    /// frequent volume-panel use feel slow.
    /// </summary>
    public static readonly TimeSpan VisibilityMotionDuration = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// 收回使用更短的时长，避免失焦关闭时拖沓；打开动画仍使用上面的时长。
    /// Closing uses a shorter duration so focus dismissal feels immediate while the
    /// opening motion keeps its deliberate Windows 11-style pace.
    /// </summary>
    public static readonly TimeSpan VisibilityClosingDuration = TimeSpan.FromMilliseconds(220);

    private const double VisibilityClosingReferenceDistancePixels = 480d;
    private const double VisibilityClosingMinimumMilliseconds = 80d;

    /// <summary>
    /// 根据实际收回距离调整时长。安全屏幕边界会让目标位置比旧的越屏目标更近，
    /// 继续使用固定时长会让短距离收回看起来变慢；长距离仍保留原来的上限。
    /// Adjusts the closing duration to the actual travel distance. Keeping the old fixed
    /// duration after constraining the target to the monitor makes short moves look slow;
    /// long moves retain the original upper bound.
    /// </summary>
    public static TimeSpan CalculateVisibilityClosingDuration(
        RectInt32 from,
        RectInt32 target)
    {
        var horizontalDistance = Math.Abs((long)target.X - from.X);
        var verticalDistance = Math.Abs((long)target.Y - from.Y);
        var travelDistance = Math.Max(horizontalDistance, verticalDistance);
        var scaledMilliseconds = VisibilityClosingDuration.TotalMilliseconds *
            (travelDistance / VisibilityClosingReferenceDistancePixels);
        var milliseconds = Math.Clamp(
            scaledMilliseconds,
            VisibilityClosingMinimumMilliseconds,
            VisibilityClosingDuration.TotalMilliseconds);
        return TimeSpan.FromMilliseconds(Math.Round(milliseconds, MidpointRounding.AwayFromZero));
    }

    // Fluent 2 "decelerate" 曲线 cubic-bezier(0.1, 0.9, 0.2, 1)：起步快、收尾长，
    // 是“出现类”运动的标准曲线，和系统自带浮出层观感一致。
    // Fluent 2 "decelerate" curve: quick start, long settle, the standard curve for
    // entrance-style motion, which keeps the panel consistent with system flyouts.
    private const double ControlX1 = 0.1;
    private const double ControlY1 = 0.9;
    private const double ControlX2 = 0.2;
    private const double ControlY2 = 1.0;

    /// <summary>
    /// 把线性进度（0-1）映射成曲线进度（0-1）。
    /// Maps a linear progress in 0-1 onto the eased progress in 0-1.
    /// </summary>
    public static double Ease(double progress)
    {
        if (double.IsNaN(progress))
        {
            return 0;
        }

        var linear = Math.Clamp(progress, 0d, 1d);
        if (linear <= 0)
        {
            return 0;
        }

        if (linear >= 1)
        {
            return 1;
        }

        // 曲线以 x 为自变量，需要先把 x 反解成参数 s，再求 y。
        // The curve is parameterised by s, so invert x back to s before reading y.
        var parameter = SolveParameter(linear);
        return Evaluate(ControlY1, ControlY2, parameter);
    }

    /// <summary>
    /// 面板尺寸专用的轻微回弹曲线：接近目标时略微越过，再回到终点，避免尺寸变化
    /// 看起来像机械的线性停住。最大越界约为 1.25%，不会造成明显跳动。
    /// A restrained ease-out-back curve for panel sizing: it passes the target slightly
    /// before settling, adding elasticity without a visible bounce or large overshoot.
    /// </summary>
    public static double EaseElastic(double progress)
    {
        if (double.IsNaN(progress))
        {
            return 0;
        }

        var linear = Math.Clamp(progress, 0d, 1d);
        if (linear <= 0)
        {
            return 0;
        }

        if (linear >= 1)
        {
            return 1;
        }

        const double overshoot = 0.6;
        var inverse = linear - 1;
        return 1
            + ((overshoot + 1) * inverse * inverse * inverse)
            + (overshoot * inverse * inverse);
    }

    /// <summary>
    /// 设置页展开专用曲线：起步迅速响应，中后段平滑减速落位，消除慢启动延迟与尾部回缩。
    /// Fast-starting decelerate curve for settings expansion: responds immediately on click
    /// and settles smoothly onto the target height without sluggish ease-in or tail bounce.
    /// </summary>
    public static double EaseElasticGrow(double progress)
    {
        if (double.IsNaN(progress))
        {
            return 0;
        }

        var linear = Math.Clamp(progress, 0d, 1d);
        if (linear <= 0)
        {
            return 0;
        }

        if (linear >= 1)
        {
            return 1;
        }

        var inverse = 1d - linear;
        return 1d - (inverse * inverse * inverse);
    }

    /// <summary>
    /// 收回现在移动的是完整窗口高度，因此采用平滑缓入缓出，让窗口逐渐加速、
    /// 平滑减速进入任务栏，避免整块面板快速冲入任务栏。
    /// Closing now travels the full window height, so a smooth ease-in-out lets the panel
    /// accelerate and decelerate naturally as it enters the taskbar.
    /// </summary>
    public static double EaseVisibilityClosing(double progress)
    {
        if (double.IsNaN(progress))
        {
            return 0;
        }

        var linear = Math.Clamp(progress, 0d, 1d);
        return linear * linear * (3d - (2d * linear));
    }

    /// <summary>
    /// 按缓动曲线在 from 与 to 之间插值，progress 为 0-1 的线性时间。
    /// Interpolates between two rectangles; progress is linear time in 0-1.
    /// </summary>
    public static RectInt32 Interpolate(
        RectInt32 from,
        RectInt32 to,
        double progress,
        Func<double, double>? easing = null)
    {
        var eased = (easing ?? Ease)(progress);
        var left = Lerp(from.X, to.X, eased);
        var top = Lerp(from.Y, to.Y, eased);
        var right = Lerp(from.X + from.Width, to.X + to.Width, eased);
        var bottom = Lerp(from.Y + from.Height, to.Y + to.Height, eased);
        return new RectInt32(
            left,
            top,
            Math.Max(0, right - left),
            Math.Max(0, bottom - top));
    }

    private static int Lerp(int from, int to, double amount) =>
        (int)Math.Round(from + ((to - from) * amount), MidpointRounding.AwayFromZero);

    private static double SolveParameter(double x)
    {
        var parameter = x;

        // 先用牛顿迭代快速收敛，再退化为二分保证单调、绝不越界。
        // Newton-Raphson converges quickly, with a bisection fallback that keeps the
        // result monotone and inside 0-1 even when the derivative is flat.
        for (var iteration = 0; iteration < 8; iteration++)
        {
            var error = Evaluate(ControlX1, ControlX2, parameter) - x;
            if (Math.Abs(error) < 1e-7)
            {
                return parameter;
            }

            var slope = EvaluateSlope(ControlX1, ControlX2, parameter);
            if (Math.Abs(slope) < 1e-9)
            {
                break;
            }

            parameter = Math.Clamp(parameter - (error / slope), 0d, 1d);
        }

        double low = 0;
        double high = 1;
        parameter = x;
        for (var iteration = 0; iteration < 40; iteration++)
        {
            var value = Evaluate(ControlX1, ControlX2, parameter);
            if (Math.Abs(value - x) < 1e-9)
            {
                break;
            }

            if (value < x)
            {
                low = parameter;
            }
            else
            {
                high = parameter;
            }

            parameter = (low + high) / 2;
        }

        return parameter;
    }

    /// <summary>
    /// 三次贝塞尔在参数 s 处的值，起点固定为 0、终点固定为 1。
    /// Cubic bezier sampled at s, with the endpoints pinned to 0 and 1.
    /// </summary>
    private static double Evaluate(double first, double second, double s)
    {
        var inverse = 1 - s;
        return (3 * inverse * inverse * s * first)
            + (3 * inverse * s * s * second)
            + (s * s * s);
    }

    private static double EvaluateSlope(double first, double second, double s)
    {
        var inverse = 1 - s;
        return (3 * inverse * inverse * first)
            + (6 * inverse * s * (second - first))
            + (3 * s * s * (1 - second));
    }
}
