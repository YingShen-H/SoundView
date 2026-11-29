using SoundView.Core.Models;

namespace SoundView.Core.Routing;

public interface IRouteApplier
{
    Task<RouteApplyResult> ApplyAsync(AppIdentity app, string? deviceId, CancellationToken cancellationToken);
}

public sealed record RouteApplyResult(bool Succeeded, string? ErrorMessage)
{
    public static RouteApplyResult Success()
    {
        return new RouteApplyResult(true, null);
    }

    public static RouteApplyResult Failure(string errorMessage)
    {
        return new RouteApplyResult(false, errorMessage);
    }
}
