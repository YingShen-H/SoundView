using SoundView.Core.Models;
using SoundView.Platform.Audio;

namespace SoundView.Platform.Tests.Audio;

public sealed class CoreAudioRouterTests
{
    [Fact]
    public void AudioRouterContractDoesNotExposeSystemDefaultDeviceMutation()
    {
        var publicMethods = typeof(IAudioRouter).GetMethods();

        Assert.DoesNotContain(
            publicMethods,
            method => method.Name.Contains("SystemDefault", StringComparison.OrdinalIgnoreCase));
    }
}
