using SoundView.Core.Models;

namespace SoundView.Core.Tests.Models;

public sealed class MonitorHardwareIdentityTests
{
    [Fact]
    public void Equals_EquivalentCollisionEvidenceUsesContentAcrossNewSnapshots()
    {
        var first = new MonitorHardwareIdentity(null, null, true, new[] { "serial:a", "serial:b" });
        var second = new MonitorHardwareIdentity(null, null, true, new[] { "serial:a", "serial:b" });

        Assert.True(first.Equals(second));
        Assert.Contains(second, new HashSet<MonitorHardwareIdentity> { first });
    }

    [Fact]
    public void Equals_AbsentAndEmptyCollisionEvidenceAreEquivalent()
    {
        var first = new MonitorHardwareIdentity("serial:a", "path:a");
        var second = new MonitorHardwareIdentity("serial:a", "path:a", CollidingHardwareIds: []);

        Assert.True(first.Equals(second));
        Assert.Contains(second, new HashSet<MonitorHardwareIdentity> { first });
    }

    [Theory]
    [InlineData("SERIAL:a", "path:a", "serial:a")]
    [InlineData("serial:a", "PATH:a", "serial:a")]
    [InlineData("serial:a", "path:a", "SERIAL:a")]
    public void Equals_IdentityAndEvidenceStringsRemainOrdinal(string hardware, string connection, string collision)
    {
        var first = new MonitorHardwareIdentity("serial:a", "path:a", true, ["serial:a"]);
        var second = new MonitorHardwareIdentity(hardware, connection, true, [collision]);

        Assert.False(first.Equals(second));
    }
}
