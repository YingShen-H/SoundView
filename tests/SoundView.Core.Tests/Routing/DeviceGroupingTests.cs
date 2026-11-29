using SoundView.Core.Models;
using SoundView.Core.Routing;

namespace SoundView.Core.Tests.Routing;

public sealed class DeviceGroupingTests
{
    [Fact]
    public void GroupByDevice_PutsFollowSystemAppsUnderDefaultDevice()
    {
        var defaultDevice = new AudioDeviceInfo("device:realtek", "扬声器 Realtek", true, true);
        var devices = new[]
        {
            defaultDevice,
            new AudioDeviceInfo("device:sony", "耳机 Sony", false, true)
        };
        var edge = new AppIdentity("exe:edge", "Edge", @"C:\Edge\msedge.exe", null);
        var settings = new[]
        {
            new AppRouteSettings(edge, AppRouteMode.FollowSystem, null, null, null)
        };
        var states = new[]
        {
            new RuntimeRouteState(edge, null, null, null, null, "跟随系统")
        };

        var groups = DeviceGrouping.GroupByDevice(devices, settings, states);

        var group = Assert.Single(groups);
        Assert.Equal("device:realtek", group.Device.Id);
        Assert.Equal(edge, group.Apps.Single().Identity);
    }

    [Fact]
    public void GroupByDevice_FallsBackToDefaultWhenCurrentDeviceMissing()
    {
        var defaultDevice = new AudioDeviceInfo("device:realtek", "扬声器 Realtek", true, true);
        var devices = new[]
        {
            defaultDevice,
            new AudioDeviceInfo("device:sony", "耳机 Sony", false, true)
        };
        var app = new AppIdentity("exe:paint", "Paint", @"C:\Paint.exe", null);
        var settings = new[]
        {
            new AppRouteSettings(app, AppRouteMode.Manual, "device:missing", null, null)
        };
        var states = new[]
        {
            new RuntimeRouteState(app, "device:missing", null, null, null, "手动")
        };

        var groups = DeviceGrouping.GroupByDevice(devices, settings, states);

        var group = Assert.Single(groups);
        Assert.Equal(defaultDevice.Id, group.Device.Id);
        Assert.Equal(app, group.Apps.Single().Identity);
    }

    [Fact]
    public void GroupByDevice_PutsManualAppsUnderSelectedManualDevice()
    {
        var defaultDevice = new AudioDeviceInfo("device:realtek", "扬声器 Realtek", true, true);
        var sonyDevice = new AudioDeviceInfo("device:sony", "耳机 Sony", false, true);
        var devices = new[]
        {
            defaultDevice,
            sonyDevice
        };
        var app = new AppIdentity("exe:spotify", "Spotify", @"C:\Spotify.exe", null);
        var settings = new[]
        {
            new AppRouteSettings(app, AppRouteMode.Manual, defaultDevice.Id, null, sonyDevice.Id)
        };
        var states = new[]
        {
            new RuntimeRouteState(app, sonyDevice.Id, null, null, null, "手动")
        };

        var groups = DeviceGrouping.GroupByDevice(devices, settings, states);

        var group = Assert.Single(groups);
        Assert.Equal(defaultDevice.Id, group.Device.Id);
        Assert.Equal(app, group.Apps.Single().Identity);
    }

    [Fact]
    public void GroupByDevice_PutsUnconfiguredAppsUnderDefaultDevice()
    {
        var defaultDevice = new AudioDeviceInfo("device:realtek", "扬声器 Realtek", true, true);
        var devices = new[]
        {
            defaultDevice,
            new AudioDeviceInfo("device:sony", "耳机 Sony", false, true)
        };
        var app = new AppIdentity("exe:notepad", "Notepad", @"C:\Windows\notepad.exe", null);
        var states = new[]
        {
            new RuntimeRouteState(app, "device:sony", null, null, null, "跟随系统")
        };

        var groups = DeviceGrouping.GroupByDevice(devices, [], states);

        var group = Assert.Single(groups);
        Assert.Equal(defaultDevice.Id, group.Device.Id);
        Assert.Equal(app, group.Apps.Single().Identity);
    }
}
