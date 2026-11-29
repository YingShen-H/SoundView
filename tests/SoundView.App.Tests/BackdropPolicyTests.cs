using SoundView.Shared;
using SoundView.App.Services;

namespace SoundView.App.Tests;

public sealed class BackdropPolicyTests
{
    private static SystemBackdropPolicy Allowed => new(true, true, false, 0, false);

    [Fact]
    public void AllowedPolicyEnablesNativeAndCompatibilityFallback()
    {
        Assert.True(Allowed.NativeEffectsAllowed);
        Assert.True(Allowed.SnapshotFallbackAllowed);
        Assert.Equal("allowed", Allowed.Reason);
    }

    [Fact]
    public void DisabledTransparencyMustNotCountAsNativeSuccess()
    {
        var policy = Allowed with { TransparencyEnabled = false };
        Assert.False(policy.NativeEffectsAllowed);
        Assert.Equal("transparency-disabled", policy.Reason);
        Assert.True(WindowBackdropService.ShouldUseSnapshotFallback(true, false, policy));
    }

    [Fact]
    public void DisabledAdvancedEffectsUsesCompatibilityFallback()
    {
        var policy = Allowed with { AdvancedEffectsEnabled = false };
        Assert.False(policy.NativeEffectsAllowed);
        Assert.Equal("advanced-effects-disabled", policy.Reason);
        Assert.True(policy.SnapshotFallbackAllowed);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ModernEnergySaverBlocksNativeEvenWhenLegacyStatusWasDisabled(int status)
    {
        var policy = Allowed with { EnergySaverStatus = status };
        Assert.False(policy.NativeEffectsAllowed);
        Assert.Equal("energy-saver", policy.Reason);
        Assert.True(policy.SnapshotFallbackAllowed);
    }

    [Fact]
    public void HighContrastUsesReadableSolidSurface()
    {
        var policy = Allowed with { HighContrast = true };
        Assert.False(policy.NativeEffectsAllowed);
        Assert.False(policy.SnapshotFallbackAllowed);
        Assert.Equal("high-contrast", policy.Reason);
        Assert.False(WindowBackdropService.ShouldUseSnapshotFallback(true, false, policy));
    }

    [Fact]
    public void RemoteSessionDoesNotClaimNativeBackdrop()
    {
        var policy = Allowed with { RemoteSession = true };
        Assert.False(policy.NativeEffectsAllowed);
        Assert.Equal("remote-session", policy.Reason);
    }

    [Fact]
    public void PolicyRecoveryRestoresNativeWithoutChangingUserPreference()
    {
        var disabled = Allowed with { TransparencyEnabled = false };
        var recovered = disabled with { TransparencyEnabled = true };
        Assert.True(recovered.NativeEffectsAllowed);
        Assert.False(WindowBackdropService.ShouldUseSnapshotFallback(true, true, recovered));
        Assert.False(WindowBackdropService.ShouldUseSnapshotFallback(false, false, disabled));
    }

    [Theory]
    [InlineData(-1, -1, null)]
    [InlineData(-1, 0, 0)]
    [InlineData(-1, 1, 1)]
    [InlineData(0, 1, 0)]
    [InlineData(1, 0, 1)]
    [InlineData(2, 0, 2)]
    public void ModernEnergyPolicyTakesPrecedenceAndOlderWindowsUseLegacyNotifications(
        int modernStatus, int legacyStatus, int? expected)
    {
        Assert.Equal(expected, SystemBackdropPolicy.ResolveEnergySaverStatus(modernStatus, legacyStatus));
    }
}
