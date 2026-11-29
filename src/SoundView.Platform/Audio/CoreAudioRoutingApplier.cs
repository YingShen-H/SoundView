using SoundView.Core.Models;
using SoundView.Core.Routing;

namespace SoundView.Platform.Audio;

public sealed class CoreAudioRouteApplier : IRouteApplier
{
    private readonly IAudioRouter _audioRouter;

    public CoreAudioRouteApplier(IAudioRouter audioRouter)
    {
        _audioRouter = audioRouter;
    }

    public async Task<RouteApplyResult> ApplyAsync(
        AppIdentity app,
        string? deviceId,
        CancellationToken cancellationToken)
    {
        try
        {
            await _audioRouter.SetAppOutputDeviceAsync(app, deviceId, cancellationToken);
            return RouteApplyResult.Success();
        }
        catch (NotSupportedException exception)
        {
            return RouteApplyResult.Failure(exception.Message);
        }
    }
}
