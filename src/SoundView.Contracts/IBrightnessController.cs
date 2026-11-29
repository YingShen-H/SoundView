using SoundView.Core.Models;

namespace SoundView.Contracts;

public interface IBrightnessController
{
    Task<IReadOnlyList<MonitorBrightnessState>> GetStatesAsync(CancellationToken cancellationToken);

    Task SetBrightnessAsync(string monitorId, double percent, CancellationToken cancellationToken);
}
