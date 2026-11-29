using SoundView.Platform.Audio;

namespace SoundView.Platform.Tests.Audio;

public sealed class CoreAudioEnumerationSmokeTests
{
    [Fact]
    public async Task GetOutputDevicesReturnsARecoverableResultOnThisWindowsDesktop()
    {
        var router = new CoreAudioRouter();

        var exception = await Record.ExceptionAsync(
            () => router.GetOutputDevicesAsync(CancellationToken.None));

        Assert.Null(exception);
    }

    [Fact]
    public async Task GetSessionsReturnsARecoverableResultOnThisWindowsDesktop()
    {
        var router = new CoreAudioRouter();

        var exception = await Record.ExceptionAsync(
            () => router.GetSessionsAsync(CancellationToken.None));

        Assert.Null(exception);
    }
}
