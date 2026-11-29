namespace SoundView.App.Views;

internal sealed class BrightnessInputSession
{
    private readonly HashSet<object> _activeMonitorInputs = [];
    private readonly HashSet<object> _forwardedMonitorInputs = [];
    private bool _masterValueForwarded;

    public bool IsMasterActive { get; private set; }

    public bool BeginMaster()
    {
        if (IsMasterActive)
        {
            return false;
        }

        IsMasterActive = true;
        _masterValueForwarded = false;
        return true;
    }

    public void EndMaster()
    {
        IsMasterActive = false;
        _masterValueForwarded = false;
    }

    public bool TryMarkMasterValueForwarded()
    {
        if (!IsMasterActive || _masterValueForwarded)
        {
            return false;
        }

        _masterValueForwarded = true;
        return true;
    }

    public bool BeginMonitor(object slider)
    {
        _forwardedMonitorInputs.Remove(slider);
        return _activeMonitorInputs.Add(slider);
    }

    public void EndMonitor(object slider)
    {
        _activeMonitorInputs.Remove(slider);
        _forwardedMonitorInputs.Remove(slider);
    }

    public bool IsMonitorActive(object slider) => _activeMonitorInputs.Contains(slider);

    public bool TryMarkMonitorValueForwarded(object slider)
    {
        if (!IsMonitorActive(slider))
        {
            return false;
        }

        return _forwardedMonitorInputs.Add(slider);
    }
}
