using SoundView.Platform.Windows;

namespace SoundView.Platform.Tests.Windows;

public sealed class MonitorDeviceIdentityTests
{
    [Theory]
    [InlineData(@"\\?\DISPLAY#BOE0B87#5&2&UID4353#{4d36e96e-e325-11ce-bfc1-08002be10318}", @"DISPLAY\BOE0B87\5&2&UID4353")]
    [InlineData(@"DISPLAY\BOE0B87\5&2&UID4353_0", @"DISPLAY\BOE0B87\5&2&UID4353")]
    public void NormalizeDeviceInstancePath_MapsEquivalentWindowsPaths(string input, string expected)
    {
        Assert.Equal(expected, MonitorDeviceIdentity.NormalizeDeviceInstancePath(input));
    }

    [Fact]
    public void ResolveStableId_PrefersPhysicalDeviceInstanceOverSessionDisplayName()
    {
        var stableId = MonitorDeviceIdentity.ResolveStableId(
            edidDevicePath: null,
            wmiInstancePath: @"DISPLAY\BOE0B87\5&2&UID4353_0",
            displayConfigTargetPath: @"\\?\DISPLAY#OTHER#TARGET#{4d36e96e-e325-11ce-bfc1-08002be10318}",
            displayName: @"\.\DISPLAY1");

        Assert.Equal(@"DISPLAY\BOE0B87\5&2&UID4353", stableId);
    }

    [Theory]
    [InlineData(@"MONITOR\BOE0B87\{4d36e96e-e325-11ce-bfc1-08002be10318}\0004", true)]
    [InlineData(@"DISPLAY\SAC2767\5&1A675CE0&0&UID4355_0", true)]
    [InlineData(@"DISPLAY\RDPIDD_INDIRECTDISPLAY\1", false)]
    public void IsPhysicalDisplay_ExcludesVirtualAndIndirectDisplays(string path, bool expected)
    {
        Assert.Equal(expected, MonitorDeviceIdentity.IsPhysicalDisplay(path));
    }

    [Fact]
    public void Disambiguate_AppendsDevicePathHashOnlyForCollidingIdentities()
    {
        var unique = MonitorDeviceIdentity.DisambiguateStableIds(
        [
            ("DISPLAY\\SAME", "DISPLAY\\SAME\\UID1"),
            ("DISPLAY\\SAME", "DISPLAY\\SAME\\UID2"),
            ("DISPLAY\\OTHER", "DISPLAY\\OTHER\\UID3"),
        ]);

        Assert.Equal(3, unique.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain("UID3", unique[2]);
        Assert.Contains("-", unique[0]);
        Assert.Contains("-", unique[1]);
    }
}
