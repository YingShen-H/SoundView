using SoundView.Core.Models;

namespace SoundView.Contracts;

public interface IMonitorMapper
{
    IReadOnlyList<MonitorInfo> GetMonitors();
}
