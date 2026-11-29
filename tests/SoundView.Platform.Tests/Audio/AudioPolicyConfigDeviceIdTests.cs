using SoundView.Platform.Audio;

namespace SoundView.Platform.Tests.Audio;

public sealed class AudioPolicyConfigDeviceIdTests
{
    [Fact]
    public void CreateFormatsRenderEndpointForAudioPolicyConfig()
    {
        var result = AudioPolicyConfigDeviceId.Create("{0.0.0.00000000}.{endpoint-id}");

        Assert.Equal(
            @"\\?\SWD#MMDEVAPI#{0.0.0.00000000}.{endpoint-id}#{e6327cad-dcec-4949-ae8a-991e976a79d2}",
            result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void CreateReturnsNullWhenClearingAppOverride(string? endpointId)
    {
        Assert.Null(AudioPolicyConfigDeviceId.Create(endpointId));
    }
}
