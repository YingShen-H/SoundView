using SoundView.App.Services;

namespace SoundView.App.Tests.Services;

public sealed class AudioLevelEnvelopeTests
{
    [Fact]
    public void RealSoundAttacksQuicklyAndSilenceReleasesToZero()
    {
        var envelope = new AudioLevelEnvelope();
        var attack = envelope.Update(0.25f, TimeSpan.FromMilliseconds(33));
        Assert.InRange(attack, 0.35d, 0.5d);
        var release = envelope.Update(0f, TimeSpan.FromMilliseconds(33));
        Assert.InRange(release, attack * 0.8d, attack);
        Assert.Equal(0d, envelope.Update(0f, TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void SilenceMuteAndInvalidReadNeverCreateAnArtificialPulse()
    {
        var envelope = new AudioLevelEnvelope();
        Assert.Equal(0d, envelope.Update(0.00001f, TimeSpan.FromMilliseconds(33)));
        Assert.Equal(0d, envelope.Update(float.NaN, TimeSpan.FromMilliseconds(33)));
        Assert.True(envelope.Update(1f, TimeSpan.FromMilliseconds(33)) > 0d);
        Assert.Equal(0d, envelope.Update(1f, TimeSpan.FromMilliseconds(33), silenced: true));
    }

    [Fact]
    public void ReleaseSpeedDependsOnElapsedTimeRatherThanFrameCount()
    {
        var smallSteps = new AudioLevelEnvelope();
        var largeStep = new AudioLevelEnvelope();
        smallSteps.Update(1f, TimeSpan.FromMilliseconds(50));
        largeStep.Update(1f, TimeSpan.FromMilliseconds(50));
        for (var index = 0; index < 5; index++)
        {
            smallSteps.Update(0f, TimeSpan.FromMilliseconds(20));
        }

        largeStep.Update(0f, TimeSpan.FromMilliseconds(100));
        Assert.Equal(largeStep.Value, smallSteps.Value, precision: 9);
    }
}
