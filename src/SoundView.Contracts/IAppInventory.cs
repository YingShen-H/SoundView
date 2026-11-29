using SoundView.Core.Models;

namespace SoundView.Contracts;

public interface IAppInventory
{
    Task<IReadOnlyList<AppIdentity>> GetRunningAppsAsync(CancellationToken cancellationToken);
}
