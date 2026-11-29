using System.Diagnostics;
using Windows.Graphics;

namespace SoundView.App.Services;

/// <summary>
/// 面板换页时逐帧推进窗口矩形与内容透明度的状态机：把起始矩形按
/// <see cref="PanelTransition"/> 的曲线插值到目标矩形；中途被新目标打断时从“当前帧”
/// 无缝续接，而不是排队等待或跳回起点。
/// Frame-by-frame state machine behind the panel page transition: it interpolates the
/// window rectangle towards the target with the <see cref="PanelTransition"/> curve, and
/// when a new target interrupts it mid-flight it continues from the current frame instead
/// of queueing up or snapping back to the start.
/// </summary>
internal sealed class PanelWindowAnimator
{
    private readonly Action<RectInt32, double> _applyFrame;
    private readonly Func<TimeSpan> _clock;
    private readonly TimeSpan _duration;

    private RectInt32 _from;
    private RectInt32 _target;
    private TimeSpan _startedAt;
    private TimeSpan _activeDuration;
    private Func<double, double> _activeEase;

    public PanelWindowAnimator(
        Action<RectInt32, double> applyFrame,
        TimeSpan duration,
        Func<TimeSpan>? clock = null)
    {
        _applyFrame = applyFrame;
        _duration = duration;
        _activeDuration = duration;
        _activeEase = PanelTransition.EaseElastic;
        _clock = clock ?? DefaultClock;
    }

    public bool IsRunning { get; private set; }

    /// <summary>当前这一帧的窗口矩形，也就是下一次重定向的起点。</summary>
    public RectInt32 Current { get; private set; }

    /// <summary>本次运动的目标矩形，供需要立刻收尾的路径直接落位。</summary>
    public RectInt32 Target => _target;

    /// <summary>
    /// 从 from 出发开始（或重定向）一次运动。回调会立刻以进度 0 收到起始帧，
    /// 这样调用方不会先闪一帧目标状态。
    /// Starts (or retargets) the motion. The callback immediately receives progress 0, so
    /// the caller never flashes the target state before the first frame lands.
    /// </summary>
    public void Start(
        RectInt32 from,
        RectInt32 target,
        TimeSpan? duration = null,
        Func<double, double>? easing = null)
    {
        _from = from;
        _target = target;
        _activeDuration = duration ?? _duration;
        _activeEase = easing ?? PanelTransition.EaseElastic;
        _startedAt = _clock();
        Current = from;
        IsRunning = true;
        _applyFrame(from, 0);
    }

    /// <summary>
    /// 推进一帧；返回 false 表示已经运动到位（此时目标帧已写出）。
    /// Advances one frame; false means the motion is finished and the target frame has
    /// already been applied.
    /// </summary>
    public bool Tick()
    {
        if (!IsRunning)
        {
            return false;
        }

        var elapsed = _clock() - _startedAt;
        var progress = _activeDuration <= TimeSpan.Zero
            ? 1d
            : elapsed.TotalMilliseconds / _activeDuration.TotalMilliseconds;

        if (progress >= 1d)
        {
            IsRunning = false;
            Current = _target;
            _applyFrame(_target, 1);
            return false;
        }

        var eased = _activeEase(progress);
        Current = PanelTransition.Interpolate(_from, _target, progress, _activeEase);
        // Opacity must stay within the platform's valid range even while the rectangle
        // uses a small elastic overshoot near its target.
        _applyFrame(Current, Math.Clamp(eased, 0d, 1d));
        return true;
    }

    /// <summary>放弃本次运动，不写回任何一帧。</summary>
    public void Cancel() => IsRunning = false;

    private static TimeSpan DefaultClock() =>
        TimeSpan.FromSeconds(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
}
