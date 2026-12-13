using SoundView.App.ViewModels;
using SoundView.Core.Configuration;
using SoundView.Core.Models;
using SoundView.Platform.Audio;
using Microsoft.UI.Xaml;

namespace SoundView.App.Tests.ViewModels;

public sealed class RouteAppRowViewModelTests : IDisposable
{
    private readonly string _configurationPath = Path.Combine(
        Path.GetTempPath(),
        $"soundview-app-tests-{Guid.NewGuid():N}.json");

    public RouteAppRowViewModelTests()
    {
        LiveRouteState.ConfigureStoreForTests(new JsonRouteConfigurationStore(_configurationPath));
    }

    [Fact]
    public void LivePanelUsesCurrentCoreAudioDevicesAndSessions()
    {
        var app = new AppIdentity("exe:live-test", "Live Test", @"C:\Apps\LiveTest.exe", null);
        var router = new FakeAudioRouter
        {
            Devices =
            [
                new AudioDeviceInfo("endpoint:speakers", "Speakers", true, true),
                new AudioDeviceInfo("endpoint:headphones", "Headphones", false, true),
            ],
            Sessions = [new AudioSessionInfo(app, "endpoint:headphones", 0.75f, false)],
        };

        var viewModel = new RoutePanelViewModel(router, startRefreshTimer: false);

        var group = Assert.Single(viewModel.Groups);
        Assert.Equal("endpoint:speakers", group.DeviceId);
        var row = Assert.Single(group.Apps);
        Assert.Equal("exe:live-test", row.StableId);
        Assert.True(row.IsSystemMode);
        Assert.Equal(1, row.ManualDeviceIndex);
        Assert.Equal(75, row.VolumePercent);
        Assert.False(row.IsMuted);
        Assert.Equal(["Speakers", "Headphones"], row.ManualDeviceOptions.Select(device => device.DisplayName));
    }

    [Fact]
    public async Task LiveVolumeAndMuteControlsCallCoreAudioRouter()
    {
        var router = CreateLiveRouter("exe:live-volume");
        var viewModel = new RoutePanelViewModel(router, startRefreshTimer: false);
        var row = Assert.Single(Assert.Single(viewModel.Groups).Apps);

        row.VolumePercent = 35;
        row.IsMuted = true;

        await WaitForAsync(() => router.VolumeChanges.Count == 1);
        await WaitForAsync(() => router.MuteChanges.Count == 1);

        Assert.Equal([("exe:live-volume", 0.35f)], router.VolumeChanges);
        Assert.Equal([("exe:live-volume", true)], router.MuteChanges);
    }

    [Fact]
    public async Task LiveDeviceGroupMasterVolumeControlsItsOutputDevice()
    {
        var router = CreateLiveRouter("exe:live-master-volume");
        var viewModel = new RoutePanelViewModel(router, startRefreshTimer: false);
        var group = Assert.Single(viewModel.Groups);

        group.MasterVolumePercent = 35;

        await WaitForAsync(() => router.DeviceVolumeChanges.Count == 1);

        Assert.Equal([("endpoint:speakers", 0.35f)], router.DeviceVolumeChanges);
        Assert.Equal("35", group.MasterVolumeText);
    }

    [Fact]
    public async Task LivePanelWithoutSessionsShowsDefaultOutputMasterVolume()
    {
        var router = new FakeAudioRouter
        {
            Devices =
            [
                new AudioDeviceInfo("endpoint:speakers", "Speakers", true, true),
                new AudioDeviceInfo("endpoint:headphones", "Headphones", false, true),
            ],
            Sessions = [],
        };

        var viewModel = new RoutePanelViewModel(router, startRefreshTimer: false);

        var group = Assert.Single(viewModel.Groups);
        Assert.Equal("endpoint:speakers", group.DeviceId);
        Assert.Contains("Speakers", group.Header);
        Assert.Contains("系统默认", group.Header);
        Assert.Empty(group.Apps);
        Assert.False(group.HasApps);
        Assert.Equal(Visibility.Collapsed, group.ExpansionButtonVisibility);
        Assert.Equal(100, group.MasterVolumePercent);

        group.MasterVolumePercent = 35;
        await WaitForAsync(() => router.DeviceVolumeChanges.Count == 1);

        Assert.Equal([("endpoint:speakers", 0.35f)], router.DeviceVolumeChanges);
    }

    [Fact]
    public void LiveRefreshPreservesDisplayedMasterVolumeWhenEndpointReadTemporarilyFails()
    {
        var router = new FakeAudioRouter
        {
            Devices =
            [
                new AudioDeviceInfo("endpoint:speakers", "Speakers", true, true),
            ],
            Sessions = [],
            DeviceVolume = 0.42f,
        };
        var viewModel = new RoutePanelViewModel(router, startRefreshTimer: false);
        var group = Assert.Single(viewModel.Groups);
        Assert.Equal(42, group.MasterVolumePercent, 2);

        router.FailDeviceVolumeRead = true;
        viewModel.Refresh(DateTimeOffset.Now.AddMilliseconds(500));

        Assert.Same(group, Assert.Single(viewModel.Groups));
        Assert.Equal(42, group.MasterVolumePercent, 2);
        Assert.Empty(router.DeviceVolumeChanges);
    }

    [Fact]
    public void RoutingOnlySnapshotIsNeverAppliedAfterPanelBecomesVisible()
    {
        Assert.False(RoutePanelViewModel.ShouldApplyCapturedSnapshot(
            isPanelVisible: true,
            snapshotIncludesUiDetails: false));
        Assert.True(RoutePanelViewModel.ShouldApplyCapturedSnapshot(
            isPanelVisible: true,
            snapshotIncludesUiDetails: true));
        Assert.False(RoutePanelViewModel.ShouldApplyCapturedSnapshot(
            isPanelVisible: false,
            snapshotIncludesUiDetails: true));
    }

    [Fact]
    public async Task LiveDefaultOutputSelectionControlsSystemDefaultDevice()
    {
        var router = CreateLiveRouter("exe:live-default-output");
        var viewModel = new RoutePanelViewModel(router, startRefreshTimer: false);

        viewModel.SelectedDefaultOutputDeviceId = "endpoint:headphones";

        await WaitForAsync(() => router.DefaultDeviceChanges.Count == 1);

        Assert.Equal(["endpoint:headphones"], router.DefaultDeviceChanges);
    }

    [Fact]
    public void DeviceGroupExpansionStatePersistsAcrossStateReload()
    {
        const string deviceId = "endpoint:headphones";

        Assert.True(LiveRouteState.IsDeviceGroupExpanded(deviceId));
        LiveRouteState.SetDeviceGroupExpanded(deviceId, false);
        Assert.False(LiveRouteState.IsDeviceGroupExpanded(deviceId));

        LiveRouteState.ConfigureStoreForTests(new JsonRouteConfigurationStore(_configurationPath));

        Assert.False(LiveRouteState.IsDeviceGroupExpanded(deviceId));
        Assert.True(LiveRouteState.IsDeviceGroupExpanded("endpoint:unknown"));
    }

    [Fact]
    public void LiveRefreshKeepsRowsDuringDefaultOutputTransition()
    {
        var router = CreateLiveRouter("exe:live-default-transition");
        var viewModel = new RoutePanelViewModel(router, startRefreshTimer: false);
        var originalRow = Assert.Single(Assert.Single(viewModel.Groups).Apps);

        viewModel.SelectedDefaultOutputDeviceId = "endpoint:headphones";
        router.Sessions = [];
        viewModel.Refresh(DateTimeOffset.Now.AddMilliseconds(100));

        var currentRow = Assert.Single(Assert.Single(viewModel.Groups).Apps);
        Assert.Same(originalRow, currentRow);
    }

    [Fact]
    public void LiveDefaultOutputSelectionSurvivesDeviceListRefresh()
    {
        var router = CreateLiveRouter("exe:live-default-selection-refresh");
        var viewModel = new RoutePanelViewModel(router, startRefreshTimer: false);

        viewModel.SelectedDefaultOutputDeviceId = "endpoint:headphones";
        router.Devices =
        [
            new AudioDeviceInfo("endpoint:speakers", "Speakers", false, true),
            new AudioDeviceInfo("endpoint:headphones", "Headphones", true, true),
        ];
        viewModel.Refresh(DateTimeOffset.Now.AddMilliseconds(500));

        Assert.Equal("endpoint:headphones", viewModel.SelectedDefaultOutputDeviceId);
        Assert.Equal(
            "endpoint:headphones",
            viewModel.SelectedDefaultOutputDevice?.Id);
        Assert.Equal(
            "endpoint:headphones",
            viewModel.DefaultOutputDevices.Single(device => device.IsSystemDefault).Id);
    }

    [Fact]
    public void MasterAndChildVolumeControlsSupportBothDirections()
    {
        var router = CreateLiveRouter("exe:live-volume-directions");
        var viewModel = new RoutePanelViewModel(router, startRefreshTimer: false);
        var group = Assert.Single(viewModel.Groups);
        var row = Assert.Single(group.Apps);

        group.MasterVolumePercent = 80;
        group.MasterVolumePercent = 20;
        row.VolumePercent = 90;
        row.VolumePercent = 15;

        Assert.Equal(20, group.MasterVolumePercent);
        Assert.Equal(15, row.VolumePercent);
    }

    [Fact]
    public async Task LiveVolumeDragCoalescesWritesAndAppliesTheLatestValue()
    {
        var router = CreateLiveRouter("exe:live-volume-drag");
        var viewModel = new RoutePanelViewModel(router, startRefreshTimer: false);
        var group = Assert.Single(viewModel.Groups);

        group.MasterVolumePercent = 20;
        group.MasterVolumePercent = 40;
        group.MasterVolumePercent = 65;

        await WaitForAsync(() => router.DeviceVolumeChanges.Count == 1);

        Assert.Equal([("endpoint:speakers", 0.65f)], router.DeviceVolumeChanges);
    }

    [Fact]
    public void LiveRefreshDoesNotOverwriteRecentMasterAndChildChanges()
    {
        var router = CreateLiveRouter("exe:live-refresh-race");
        var viewModel = new RoutePanelViewModel(router, startRefreshTimer: false);
        var group = Assert.Single(viewModel.Groups);
        var row = Assert.Single(group.Apps);

        group.MasterVolumePercent = 35;
        row.VolumePercent = 60;
        group.IsMuted = true;

        viewModel.Refresh(DateTimeOffset.Now.AddMilliseconds(500));

        Assert.Equal(35, group.MasterVolumePercent);
        Assert.Equal(60, row.VolumePercent);
        Assert.True(group.IsMuted);
        Assert.True(row.IsMuted);
    }

    [Fact]
    public async Task LiveDeviceGroupMuteSynchronizesAllChildApplications()
    {
        var firstApp = new AppIdentity("exe:live-master-mute-1", "Live Test 1", @"C:\Apps\LiveTest1.exe", null);
        var secondApp = new AppIdentity("exe:live-master-mute-2", "Live Test 2", @"C:\Apps\LiveTest2.exe", null);
        var router = new FakeAudioRouter
        {
            Devices =
            [
                new AudioDeviceInfo("endpoint:speakers", "Speakers", true, true),
                new AudioDeviceInfo("endpoint:headphones", "Headphones", false, true),
            ],
            Sessions =
            [
                new AudioSessionInfo(firstApp, "endpoint:headphones", 0.75f, false),
                new AudioSessionInfo(secondApp, "endpoint:headphones", 0.5f, false),
            ],
        };
        var viewModel = new RoutePanelViewModel(router, startRefreshTimer: false);
        var group = Assert.Single(viewModel.Groups);

        group.IsMuted = true;

        await WaitForAsync(() =>
            router.DeviceMuteChanges.Count == 1
            && router.MuteChanges.Count == 2);

        Assert.True(group.IsMuted);
        Assert.Equal(2, group.Apps.Count);
        Assert.All(group.Apps, app => Assert.True(app.IsMuted));
        Assert.Equal([("endpoint:speakers", true)], router.DeviceMuteChanges);
        Assert.Equal(
            new[] { ("exe:live-master-mute-1", true), ("exe:live-master-mute-2", true) }
                .OrderBy(change => change.Item1),
            router.MuteChanges.OrderBy(change => change.StableId));
    }

    [Fact]
    public void LiveManualSelectionRoutesAppAndMovesItToSelectedDeviceGroup()
    {
        var router = CreateLiveRouter("exe:live-manual");
        var viewModel = new RoutePanelViewModel(router, startRefreshTimer: false);
        var row = Assert.Single(Assert.Single(viewModel.Groups).Apps);
        router.OutputRoutes.Clear();

        row.IsManualMode = true;
        row.ManualDeviceIndex = 0;
        viewModel.RefreshAfterUserChange();

        Assert.Equal([("exe:live-manual", "endpoint:speakers")], router.OutputRoutes);
        Assert.Equal("endpoint:speakers", Assert.Single(viewModel.Groups).DeviceId);
    }

    [Fact]
    public void LiveDefaultModeClearsAppOverrideAndUsesDefaultDeviceGroup()
    {
        var router = CreateLiveRouter("exe:live-default");
        var viewModel = new RoutePanelViewModel(router, startRefreshTimer: false);
        var row = Assert.Single(Assert.Single(viewModel.Groups).Apps);

        row.IsSystemMode = true;
        viewModel.Refresh(DateTimeOffset.Now.AddSeconds(1));

        Assert.Equal([("exe:live-default", (string?)null)], router.OutputRoutes);
        Assert.Equal("endpoint:speakers", Assert.Single(viewModel.Groups).DeviceId);
    }

    [Fact]
    public void MediaPlayerFeatureSwitchDefaultsOffAndPersistsForTheRunningApp()
    {
        var router = CreateLiveRouter("exe:settings-media");
        var initialViewModel = new SettingsViewModel(router)
        {
            IsMediaPlayerFeatureEnabled = false,
        };

        try
        {
            Assert.False(initialViewModel.IsMediaPlayerFeatureEnabled);

            initialViewModel.IsMediaPlayerFeatureEnabled = true;

            Assert.True(new SettingsViewModel(router).IsMediaPlayerFeatureEnabled);
        }
        finally
        {
            initialViewModel.IsMediaPlayerFeatureEnabled = false;
        }
    }

    [Fact]
    public void BackdropMaterialSelectionKeepsSelectedOptionAndModeInSync()
    {
        var settings = new SettingsViewModel(CreateLiveRouter("exe:settings-material"));
        Assert.Equal(BackdropMaterialMode.FrostedGlass, settings.BackdropMaterialMode);
        Assert.Equal(20, settings.PanelBlurRadius);
        Assert.Equal("磨砂玻璃", settings.SelectedBackdropMaterialOption.DisplayName);

        var acrylic = settings.BackdropMaterialOptions.Single(
            option => option.Mode == BackdropMaterialMode.Acrylic);
        settings.SelectedBackdropMaterialOption = acrylic;
        Assert.Equal(BackdropMaterialMode.Acrylic, settings.BackdropMaterialMode);
        Assert.Same(acrylic, settings.SelectedBackdropMaterialOption);
        Assert.Equal("亚克力模糊", settings.SelectedBackdropMaterialOption.DisplayName);

        var frostedGlass = settings.BackdropMaterialOptions.Single(
            option => option.Mode == BackdropMaterialMode.FrostedGlass);

        settings.SelectedBackdropMaterialOption = frostedGlass;

        Assert.Equal(BackdropMaterialMode.FrostedGlass, settings.BackdropMaterialMode);
        Assert.Same(frostedGlass, settings.SelectedBackdropMaterialOption);
        Assert.Equal("磨砂玻璃", settings.SelectedBackdropMaterialOption.DisplayName);
    }

    [Fact]
    public void LiveSettingsAreRestoredAfterStateReload()
    {
        var router = CreateLiveRouter("exe:persisted-app");
        var panel = new RoutePanelViewModel(router, startRefreshTimer: false);
        var row = Assert.Single(Assert.Single(panel.Groups).Apps);
        var settings = new SettingsViewModel(router);

        row.IsAutoMode = true;
        settings.DefaultDelayMilliseconds = 1250;
        settings.PanelWidth = 620;
        settings.IsMediaPlayerFeatureEnabled = false;
        settings.IsAutoCollapseEnabled = false;

        LiveRouteState.ConfigureStoreForTests(new JsonRouteConfigurationStore(_configurationPath));

        var restoredPanel = new RoutePanelViewModel(router, startRefreshTimer: false);
        var restoredRow = restoredPanel.Groups.SelectMany(group => group.Apps).Single();
        var restoredSettings = new SettingsViewModel(router);
        Assert.True(restoredRow.IsAutoMode);
        Assert.Equal(1250, restoredSettings.DefaultDelayMilliseconds);
        Assert.Equal(620, restoredSettings.PanelWidth);
        Assert.False(restoredSettings.IsMediaPlayerFeatureEnabled);
        Assert.False(restoredSettings.IsAutoCollapseEnabled);
    }

    [Theory]
    [InlineData(double.NaN, 1250, 1250)]
    [InlineData(double.PositiveInfinity, 1250, 1250)]
    [InlineData(-50, 1250, 0)]
    [InlineData(1250.6, 650, 1251)]
    [InlineData(6000, 1250, 5000)]
    public void DefaultDelayInputFallsBackOrNormalizesOnLostFocus(
        double input,
        int fallback,
        int expected)
    {
        Assert.Equal(
            expected,
            SettingsViewModel.NormalizeDefaultDelayMilliseconds(input, fallback));
    }

    [Theory]
    [InlineData(null, 600, 600)]
    [InlineData("", 600, 600)]
    [InlineData("not-a-number", 600, 600)]
    [InlineData("1250", 600, 1250)]
    [InlineData("1250.6", 600, 1251)]
    [InlineData("6000", 600, 5000)]
    public void DefaultDelayTextFallsBackOrNormalizesOnCommit(
        string? input,
        int fallback,
        int expected)
    {
        Assert.Equal(
            expected,
            SettingsViewModel.NormalizeDefaultDelayText(
                input,
                fallback,
                System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void HardwareBindingFollowsPhysicalScreenWhenWindowsRenumbersDisplays()
    {
        var devices = CreateLiveRouter("exe:hardware-renumber").Devices;
        var first = CreateMonitor(@"\\.\DISPLAY1", "First", 0, 0, 1920, 1080, true);
        var removed = CreateMonitor(@"\\.\DISPLAY2", "Removed", 1920, 0, 3840, 1080, false);
        var third = CreateMonitor(@"\\.\DISPLAY3", "Third", 3840, 0, 5760, 1080, false);
        LiveRouteState.UpdateEnvironment(devices, [first, removed, third]);
        LiveRouteState.SetMonitorMapping(removed.Id, "endpoint:speakers");
        LiveRouteState.SetMonitorMapping(third.Id, "endpoint:headphones");

        LiveRouteState.UpdateEnvironment(devices, [first, third with { Id = removed.Id }]);

        var mappings = LiveRouteState.GetMonitorMappings();
        Assert.Equal("endpoint:headphones", mappings.Single(item => item.IsPresent && item.MonitorId == removed.Id).OutputDeviceId);
        Assert.Equal("endpoint:speakers", mappings.Single(item => !item.IsPresent && item.HardwareIdentity == removed.HardwareIdentity).OutputDeviceId);
    }

    [Fact]
    public void NewPhysicalScreenDoesNotInheritBindingFromReusedDisplayNumber()
    {
        var devices = CreateLiveRouter("exe:hardware-replacement").Devices;
        var original = CreateMonitor(@"\\.\DISPLAY2", "Original", 0, 0, 1920, 1080, true);
        LiveRouteState.UpdateEnvironment(devices, [original]);
        LiveRouteState.SetMonitorMapping(original.Id, "endpoint:headphones");

        var replacement = original with
        {
            HardwareIdentity = new MonitorHardwareIdentity("edid:replacement", "port:replacement"),
        };
        LiveRouteState.UpdateEnvironment(devices, [replacement]);

        Assert.Null(LiveRouteState.GetMonitorMappings().Single(item => item.IsPresent).OutputDeviceId);
        Assert.Equal("endpoint:headphones", LiveRouteState.GetMonitorMappings().Single(item => !item.IsPresent).OutputDeviceId);
    }

    [Fact]
    public async Task LegacyDisplayNumberBindingWaitsForUserConfirmation()
    {
        var configuration = RouteConfiguration.CreateDefault() with
        {
            MonitorMappings = [new MonitorDeviceMapping(@"\\.\DISPLAY2", "显示器2", "endpoint:headphones", true, "Headphones")],
        };
        await new JsonRouteConfigurationStore(_configurationPath).SaveAsync(configuration, CancellationToken.None);
        LiveRouteState.ConfigureStoreForTests(new JsonRouteConfigurationStore(_configurationPath));
        var monitor = CreateMonitor(@"\\.\DISPLAY2", "S72M", 0, 0, 1920, 1080, true);

        var settings = new SettingsViewModel(CreateLiveRouter("exe:legacy-migration"), [monitor]);

        var row = Assert.Single(settings.MonitorMappings);
        Assert.Equal(string.Empty, row.SelectedDeviceId);
        Assert.True(LiveRouteState.GetMonitorMappings().Single(item => item.IsPresent).RequiresConfirmation);
        Assert.Equal("endpoint:headphones", LiveRouteState.GetMonitorMappings().Single(item => !item.IsPresent).OutputDeviceId);
        Assert.Equal(Visibility.Visible, settings.MonitorBindingNoticeVisibility);

        row.SelectedDeviceId = "endpoint:headphones";

        Assert.False(LiveRouteState.GetMonitorMappings().Single(item => item.IsPresent).RequiresConfirmation);
        Assert.Equal(Visibility.Collapsed, settings.MonitorBindingNoticeVisibility);
    }

    [Fact]
    public async Task RefreshingEndpointNameDoesNotConfirmPendingHardwareBinding()
    {
        var monitor = CreateMonitor(@"\\.\DISPLAY2", "S72M", 0, 0, 1920, 1080, true);
        var configuration = RouteConfiguration.CreateDefault() with
        {
            MonitorMappings = [new MonitorDeviceMapping(monitor.Id, monitor.DisplayName,
                "endpoint:headphones", true, HardwareIdentity: monitor.HardwareIdentity, RequiresConfirmation: true)],
        };
        await new JsonRouteConfigurationStore(_configurationPath).SaveAsync(configuration, CancellationToken.None);
        LiveRouteState.ConfigureStoreForTests(new JsonRouteConfigurationStore(_configurationPath));

        var settings = new SettingsViewModel(CreateLiveRouter("exe:pending-name"), [monitor]);

        var mapping = Assert.Single(LiveRouteState.GetMonitorMappings());
        Assert.Equal("Headphones", mapping.SavedOutputDeviceName);
        Assert.True(mapping.RequiresConfirmation);
        Assert.Equal(Visibility.Visible, settings.MonitorBindingNoticeVisibility);
    }

    [Fact]
    public void OldSettingsRowCannotBindReplacementScreenWithTheSameDisplayNumber()
    {
        var router = CreateLiveRouter("exe:stale-settings");
        var monitor = CreateMonitor(@"\\.\DISPLAY2", "S72M", 0, 0, 1920, 1080, true);
        var settings = new SettingsViewModel(router, [monitor]);
        var oldRow = Assert.Single(settings.MonitorMappings);
        LiveRouteState.UpdateEnvironment(router.Devices, [monitor with
        {
            HardwareIdentity = new MonitorHardwareIdentity("replacement", "replacement-port"),
        }]);

        oldRow.SelectedDeviceId = "endpoint:headphones";

        Assert.Null(LiveRouteState.GetMonitorMappings().Single(item => item.IsPresent).OutputDeviceId);
    }

    [Fact]
    public void SettingsUsePhysicalNameAndActualPrimaryScreenFlag()
    {
        var router = CreateLiveRouter("exe:screen-name");
        var monitor = CreateMonitor(@"\\.\DISPLAY2", "S72M", 0, 0, 1920, 1080, false);

        var settings = new SettingsViewModel(router, [monitor]);

        Assert.Equal("显示器2", Assert.Single(settings.MonitorMappings).MonitorName);
        Assert.Equal("显示器2 (副屏):", Assert.Single(settings.MonitorMappings).DisplayLabel);
        Assert.Equal("S72M", Assert.Single(settings.MonitorMappings).HardwareDisplayName);
    }

    [Fact]
    public void ConfirmedHardwareBindingSurvivesRestartAndConnectionChange()
    {
        var devices = CreateLiveRouter("exe:hardware-restart").Devices;
        var monitor = CreateMonitor(@"\\.\DISPLAY3", "S72M", 0, 0, 1920, 1080, true);
        LiveRouteState.UpdateEnvironment(devices, [monitor]);
        LiveRouteState.SetMonitorMapping(monitor.Id, "endpoint:headphones");
        LiveRouteState.ConfigureStoreForTests(new JsonRouteConfigurationStore(_configurationPath));
        var reconnected = monitor with
        {
            Id = @"\\.\DISPLAY1",
            HardwareIdentity = monitor.HardwareIdentity! with { ConnectionId = "new-port" },
        };
        LiveRouteState.UpdateEnvironment(devices, [reconnected]);

        var mapping = Assert.Single(LiveRouteState.GetMonitorMappings().Where(item => item.IsPresent));
        Assert.Equal("endpoint:headphones", mapping.OutputDeviceId);
        Assert.False(mapping.RequiresConfirmation);
        Assert.Equal(reconnected.HardwareIdentity, mapping.HardwareIdentity);
    }

    [Fact]
    public void MonitorMappingSurvivesTemporaryDeviceAndMonitorDisconnection()
    {
        var devices = CreateLiveRouter("exe:mapping-test").Devices;
        var monitor = CreateMonitor("monitor:external", "External display", 0, 0, 1920, 1080, true);

        LiveRouteState.UpdateEnvironment(devices, [monitor]);
        LiveRouteState.SetMonitorMapping(monitor.Id, "endpoint:headphones");
        LiveRouteState.UpdateEnvironment([devices[0]], []);

        Assert.Equal(
            "endpoint:headphones",
            Assert.Single(LiveRouteState.GetMonitorMappings()).OutputDeviceId);

        LiveRouteState.ConfigureStoreForTests(new JsonRouteConfigurationStore(_configurationPath));
        LiveRouteState.UpdateEnvironment(devices, [monitor]);

        var restoredMapping = Assert.Single(LiveRouteState.GetMonitorMappings());
        Assert.True(restoredMapping.IsPresent);
        Assert.Equal("endpoint:headphones", restoredMapping.OutputDeviceId);
    }

    [Fact]
    public void MonitorMappingsKeepIndependentSelectedDeviceValues()
    {
        var router = CreateLiveRouter("exe:mapping-independent");
        var monitors = new[]
        {
            CreateMonitor("monitor:one", "Display 1", 0, 0, 1920, 1080, true),
            CreateMonitor("monitor:two", "Display 2", 1920, 0, 3840, 1080, false),
        };
        var settings = new SettingsViewModel(router, monitors);

        var first = settings.MonitorMappings[0];
        var second = settings.MonitorMappings[1];
        first.SelectedDeviceId = "endpoint:headphones";
        second.SelectedDeviceId = "endpoint:speakers";

        Assert.Equal("endpoint:headphones", first.SelectedDeviceId);
        Assert.Equal("endpoint:speakers", second.SelectedDeviceId);
        Assert.Equal("endpoint:headphones", LiveRouteState.GetMonitorMappings()[0].OutputDeviceId);
        Assert.Equal("endpoint:speakers", LiveRouteState.GetMonitorMappings()[1].OutputDeviceId);
    }

    [Fact]
    public void BindingThirdMonitorDoesNotClearTheFirstTwoSelections()
    {
        var router = CreateLiveRouter("exe:mapping-three-monitors");
        router.Devices =
        [
            new AudioDeviceInfo("endpoint:display-one", "Display one audio", true, true),
            new AudioDeviceInfo("endpoint:display-two", "Display two audio", false, true),
            new AudioDeviceInfo("endpoint:display-three", "Display three audio", false, true),
        ];
        var monitors = new[]
        {
            CreateMonitor("monitor:one", "Display 1", 0, 0, 1920, 1080, true),
            CreateMonitor("monitor:two", "Display 2", 1920, 0, 3840, 1080, false),
            CreateMonitor("monitor:three", "Display 3", 3840, 0, 5760, 1080, false),
        };
        var settings = new SettingsViewModel(router, monitors);

        settings.MonitorMappings[0].SelectedDeviceId = "endpoint:display-one";
        settings.MonitorMappings[1].SelectedDeviceId = "endpoint:display-two";
        settings.MonitorMappings[2].SelectedDeviceId = "endpoint:display-three";

        Assert.Equal(
            ["endpoint:display-one", "endpoint:display-two", "endpoint:display-three"],
            settings.MonitorMappings.Select(row => row.SelectedDeviceId));
        Assert.Equal(
            ["endpoint:display-one", "endpoint:display-two", "endpoint:display-three"],
            LiveRouteState.GetMonitorMappings().Select(mapping => mapping.OutputDeviceId));
        Assert.All(settings.MonitorMappings, row => Assert.NotNull(row.SelectedDevice));
    }

    [Fact]
    public void AddingAndBindingThirdMonitorPreservesExistingMonitorSelections()
    {
        var router = CreateLiveRouter("exe:mapping-add-third-monitor");
        router.Devices =
        [
            new AudioDeviceInfo("endpoint:display-one", "Display one audio", true, true),
            new AudioDeviceInfo("endpoint:display-two", "Display two audio", false, true),
        ];
        var first = CreateMonitor("monitor:one", "Display 1", 0, 0, 1920, 1080, true);
        var second = CreateMonitor("monitor:two", "Display 2", 1920, 0, 3840, 1080, false);
        var third = CreateMonitor("monitor:three", "Display 3", 3840, 0, 5760, 1080, false);
        var settingsBeforeThirdMonitor = new SettingsViewModel(router, [first, second]);

        settingsBeforeThirdMonitor.MonitorMappings[0].SelectedDeviceId = "endpoint:display-one";
        settingsBeforeThirdMonitor.MonitorMappings[1].SelectedDeviceId = "endpoint:display-two";

        router.Devices =
        [
            ..router.Devices,
            new AudioDeviceInfo("endpoint:display-three", "Display three audio", false, true),
        ];
        var settingsAfterThirdMonitor = new SettingsViewModel(router, [first, second, third]);
        settingsAfterThirdMonitor.MonitorMappings[2].SelectedDeviceId = "endpoint:display-three";

        Assert.Equal(
            ["endpoint:display-one", "endpoint:display-two", "endpoint:display-three"],
            settingsAfterThirdMonitor.MonitorMappings.Select(row => row.SelectedDeviceId));
        Assert.Equal(
            ["endpoint:display-one", "endpoint:display-two", "endpoint:display-three"],
            LiveRouteState.GetMonitorMappings().Select(mapping => mapping.OutputDeviceId));
    }

    [Fact]
    public void MonitorMappingKeepsSelectedDeviceWhenEndpointIsTemporarilyMissing()
    {
        var router = CreateLiveRouter("exe:mapping-missing-device");
        var monitor = CreateMonitor("monitor:one", "Display 1", 0, 0, 1920, 1080, true);
        LiveRouteState.UpdateEnvironment(router.Devices, [monitor]);
        LiveRouteState.SetMonitorMapping(monitor.Id, "endpoint:disconnected");

        var settings = new SettingsViewModel(router, [monitor]);
        var row = Assert.Single(settings.MonitorMappings);

        Assert.Equal("endpoint:disconnected", row.SelectedDeviceId);
        Assert.Equal("endpoint:disconnected", row.SelectedDevice?.Id);
        Assert.Contains(row.SelectedDevice, row.OutputDeviceOptions);
    }

    [Fact]
    public void SelectedMonitorDeviceStoresItsFriendlyNameForDisconnectedFallback()
    {
        var router = CreateLiveRouter("exe:mapping-friendly-name");
        var monitor = CreateMonitor("monitor:one", "Display 1", 0, 0, 1920, 1080, true);
        var settings = new SettingsViewModel(router, [monitor]);

        settings.MonitorMappings[0].SelectedDeviceId = "endpoint:headphones";

        var mapping = Assert.Single(LiveRouteState.GetMonitorMappings());
        Assert.Equal("Headphones", mapping.SavedOutputDeviceName);
    }

    [Fact]
    public void DisconnectedMonitorDeviceUsesSavedFriendlyNameInComboBox()
    {
        var router = CreateLiveRouter("exe:mapping-friendly-fallback");
        var monitor = CreateMonitor("monitor:one", "Display 1", 0, 0, 1920, 1080, true);
        LiveRouteState.UpdateEnvironment(router.Devices, [monitor]);
        LiveRouteState.SetMonitorMapping(monitor.Id, "endpoint:headphones");

        router.Devices = [router.Devices[0]];
        var settings = new SettingsViewModel(router, [monitor]);

        var row = Assert.Single(settings.MonitorMappings);
        Assert.Equal("Headphones（已保存设备）", row.SelectedDevice?.DisplayName);
    }

    [Fact]
    public void SettingsResolveFriendlyNameForLegacySavedDeviceId()
    {
        var router = CreateLiveRouter("exe:mapping-legacy-friendly-name");
        router.Devices = [router.Devices[0]];
        router.SavedDeviceNames["endpoint:legacy"] = "显示器音箱 (NVIDIA High Definition Audio)";
        var monitor = CreateMonitor("monitor:one", "Display 1", 0, 0, 1920, 1080, true);
        LiveRouteState.UpdateEnvironment(router.Devices, [monitor]);
        LiveRouteState.SetMonitorMapping(monitor.Id, "endpoint:legacy");

        var settings = new SettingsViewModel(router, [monitor]);

        var row = Assert.Single(settings.MonitorMappings);
        Assert.Equal(
            "显示器音箱 (NVIDIA High Definition Audio)（已保存设备）",
            row.SelectedDevice?.DisplayName);
        Assert.Equal(
            "显示器音箱 (NVIDIA High Definition Audio)",
            Assert.Single(LiveRouteState.GetMonitorMappings()).SavedOutputDeviceName);
    }

    [Fact]
    public void SettingsKeepSavedWindowsEndpointWhenOnlyFriendlyNameMatches()
    {
        var router = CreateLiveRouter("exe:mapping-recreated-endpoint");
        router.Devices =
        [
            new AudioDeviceInfo(
                "endpoint:current",
                "S72M (NVIDIA High Definition Audio)",
                true,
                true),
        ];
        var monitor = CreateMonitor("monitor:one", "Display 1", 0, 0, 1920, 1080, true);
        LiveRouteState.UpdateEnvironment(router.Devices, [monitor]);
        LiveRouteState.SetMonitorMapping(
            monitor.Id,
            "endpoint:legacy",
            "S72M (NVIDIA High Definition Audio)");

        var settings = new SettingsViewModel(router, [monitor]);

        var row = Assert.Single(settings.MonitorMappings);
        Assert.Equal("endpoint:legacy", row.SelectedDeviceId);
        Assert.Equal("S72M (NVIDIA High Definition Audio)（已保存设备）", row.SelectedDevice?.DisplayName);
        Assert.Contains(
            row.OutputDeviceOptions,
            device => device.DisplayName.Contains("已保存设备", StringComparison.Ordinal));
        Assert.Equal(
            "endpoint:legacy",
            Assert.Single(LiveRouteState.GetMonitorMappings()).OutputDeviceId);
    }

    [Fact]
    public void SettingsUseChineseDisplayNumbersForMonitorNames()
    {
        Assert.Equal("显示器1", SettingsViewModel.FormatMonitorName(@"\\.\DISPLAY1", 7));
        Assert.Equal("显示器2", SettingsViewModel.FormatMonitorName("Display 2", 7));
        Assert.Equal("显示器7", SettingsViewModel.FormatMonitorName("External display", 7));
    }

    [Fact]
    public void SettingsOnlyShowCurrentlyPresentMonitors()
    {
        var router = CreateLiveRouter("exe:monitor-presence");
        var first = CreateMonitor("monitor:one", "Display 1", 0, 0, 1920, 1080, true);
        var second = CreateMonitor("monitor:two", "Display 2", 1920, 0, 3840, 1080, false);
        var third = CreateMonitor("monitor:three", "Display 3", 3840, 0, 5760, 1080, false);

        LiveRouteState.UpdateEnvironment(router.Devices, [first, second, third]);
        var settings = new SettingsViewModel(router, [first, second]);

        Assert.Equal(["显示器1", "显示器2"], settings.MonitorMappings.Select(row => row.MonitorName));
    }

    [Fact]
    public void RefreshMonitorMappingsPreservesExistingRowInstancesWhenStateIsUnchanged()
    {
        var router = CreateLiveRouter("exe:monitor-preserve");
        var first = CreateMonitor("monitor:one", "Display 1", 0, 0, 1920, 1080, true);
        var second = CreateMonitor("monitor:two", "Display 2", 1920, 0, 3840, 1080, false);
        LiveRouteState.UpdateEnvironment(router.Devices, [first, second]);

        var settings = new SettingsViewModel(router, [first, second]);
        var initialRows = settings.MonitorMappings.ToArray();
        var collectionChanges = 0;
        settings.MonitorMappings.CollectionChanged += (_, _) => collectionChanges++;

        settings.RefreshMonitorMappings([first, second]);

        Assert.Equal(0, collectionChanges);
        Assert.Same(initialRows[0], settings.MonitorMappings[0]);
        Assert.Same(initialRows[1], settings.MonitorMappings[1]);
    }

    public void Dispose()
    {
        File.Delete(_configurationPath);
    }

    private static MonitorInfo CreateMonitor(string id, string name, int left, int top, int right, int bottom, bool primary)
    {
        return new MonitorInfo(id, name, left, top, right, bottom, primary,
            new MonitorHardwareIdentity($"edid:{id}", $"connection:{id}"));
    }

    private static FakeAudioRouter CreateLiveRouter(string stableId)
    {
        var app = new AppIdentity(stableId, "Live Test", @"C:\Apps\LiveTest.exe", null);
        return new FakeAudioRouter
        {
            Devices =
            [
                new AudioDeviceInfo("endpoint:speakers", "Speakers", true, true),
                new AudioDeviceInfo("endpoint:headphones", "Headphones", false, true),
            ],
            Sessions = [new AudioSessionInfo(app, "endpoint:headphones", 0.75f, false)],
        };
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var timeout = DateTime.UtcNow.AddSeconds(2);
        while (!condition() && DateTime.UtcNow < timeout)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "The queued audio operation did not complete in time.");
    }

    [Fact]
    public void RefreshPreservesExistingAppRowsSoOpenControlsAreNotDestroyed()
    {
        var viewModel = new RoutePanelViewModel(startRefreshTimer: false);
        var originalSpotifyRow = viewModel.Groups
            .SelectMany(group => group.Apps)
            .Single(row => row.StableId == "exe:spotify");

        viewModel.Refresh(DateTimeOffset.Now.AddMilliseconds(500));

        var refreshedSpotifyRow = viewModel.Groups
            .SelectMany(group => group.Apps)
            .Single(row => row.StableId == "exe:spotify");

        Assert.Same(originalSpotifyRow, refreshedSpotifyRow);
    }

    [Fact]
    public void ManualDeviceSelectionStaysSelectedAfterRefresh()
    {
        var viewModel = new RoutePanelViewModel(startRefreshTimer: false);
        var spotifyRow = viewModel.Groups
            .SelectMany(group => group.Apps)
            .Single(row => row.StableId == "exe:spotify");

        try
        {
            spotifyRow.ManualDeviceIndex = 2;
            viewModel.Refresh(DateTimeOffset.Now.AddMilliseconds(500));

            var refreshedSpotifyRow = viewModel.Groups
                .SelectMany(group => group.Apps)
                .Single(row => row.StableId == "exe:spotify");

            Assert.Same(spotifyRow, refreshedSpotifyRow);
            Assert.True(refreshedSpotifyRow.IsManualDeviceSelectorEnabled);
            Assert.Equal(2, refreshedSpotifyRow.ManualDeviceIndex);
        }
        finally
        {
            RoutePrototypeState.SetManualDevice("exe:spotify", 1);
        }
    }

    [Fact]
    public void ManualDeviceSelectionMovesRowToSelectedDeviceGroupAfterRefresh()
    {
        var viewModel = new RoutePanelViewModel(startRefreshTimer: false);
        var spotifyRow = viewModel.Groups
            .SelectMany(group => group.Apps)
            .Single(row => row.StableId == "exe:spotify");

        try
        {
            spotifyRow.ManualDeviceIndex = 0;
            viewModel.Refresh(DateTimeOffset.Now.AddMilliseconds(500));

            var spotifyGroup = viewModel.Groups
                .Single(group => group.Apps.Any(row => row.StableId == "exe:spotify"));

            Assert.Equal("device:realtek", spotifyGroup.DeviceId);
            Assert.Contains("扬声器 Realtek", spotifyGroup.Header);
        }
        finally
        {
            RoutePrototypeState.SetManualDevice("exe:spotify", 1);
        }
    }

    [Fact]
    public void ManualDeviceOptionsExposeOnlyRealOutputDevices()
    {
        var viewModel = new RoutePanelViewModel(startRefreshTimer: false);
        var spotifyRow = viewModel.Groups
            .SelectMany(group => group.Apps)
            .Single(row => row.StableId == "exe:spotify");

        Assert.Equal(
            ["扬声器 Realtek", "耳机 Sony WH-1000XM5", "HDMI 显示器音频"],
            spotifyRow.ManualDeviceOptions.Select(option => option.DisplayName).ToArray());
    }

    [Fact]
    public void EnteringManualModeWithoutSavedDeviceUsesSystemDefaultDevice()
    {
        try
        {
            RoutePrototypeState.SetAppMode("exe:edge", SoundView.Core.Models.AppRouteMode.Manual);

            var edgeSettings = RoutePrototypeState.CreateConfiguration().Apps
                .Single(app => app.Identity.StableId == "exe:edge");

            Assert.Equal("device:realtek", edgeSettings.ManualDeviceId);
        }
        finally
        {
            RoutePrototypeState.SetAppMode("exe:edge", SoundView.Core.Models.AppRouteMode.FollowSystem);
        }
    }

    [Fact]
    public void ModeOptionsExposeCompactLabelsInPillOrder()
    {
        var row = new RouteAppRowViewModel(
            "edge",
            "Microsoft Edge",
            "系统默认",
            0,
            0,
            RoutePrototypeState.GetDevices(),
            _ => { },
            _ => { });

        var labels = row.ModeOptions
            .Select(option => option.Label)
            .ToArray();

        Assert.Equal(["手动", "默认", "自动"], labels);
        Assert.Equal("手动", row.ManualModeLabel);
        Assert.Equal("默认", row.SystemModeLabel);
        Assert.Equal("自动", row.AutoModeLabel);
    }

    [Fact]
    public void ManualDeviceSelectorIsEnabledOnlyInManualMode()
    {
        var row = new RouteAppRowViewModel(
            "edge",
            "Microsoft Edge",
            "系统默认",
            0,
            0,
            RoutePrototypeState.GetDevices(),
            _ => { },
            _ => { });

        Assert.False(row.IsManualDeviceSelectorEnabled);

        row.IsManualMode = true;
        Assert.True(row.IsManualDeviceSelectorEnabled);

        row.IsAutoMode = true;
        Assert.False(row.IsManualDeviceSelectorEnabled);
    }

    [Fact]
    public void ModePropertiesSwitchDirectlyWithoutIntermediateMode()
    {
        var changes = new List<int>();
        var row = new RouteAppRowViewModel(
            "edge",
            "Microsoft Edge",
            "系统默认",
            0,
            0,
            RoutePrototypeState.GetDevices(),
            changes.Add,
            _ => { });

        row.IsManualMode = true;
        row.IsSystemMode = true;
        row.IsAutoMode = true;

        Assert.Equal([1, 0, 2], changes);
        Assert.True(row.IsAutoMode);
    }

    [Fact]
    public void MuteIconIsVisibleOnlyWhenTheAppIsMuted()
    {
        var row = new RouteAppRowViewModel(
            "edge",
            "Microsoft Edge",
            "系统默认",
            0,
            0,
            RoutePrototypeState.GetDevices(),
            _ => { },
            _ => { });

        Assert.Equal(1d, row.VolumeIconOpacity);
        Assert.Equal(0d, row.MuteIconOpacity);

        row.IsMuted = true;
        Assert.Equal(0d, row.VolumeIconOpacity);
        Assert.Equal(1d, row.MuteIconOpacity);

        row.IsMuted = false;
        Assert.Equal(1d, row.VolumeIconOpacity);
        Assert.Equal(0d, row.MuteIconOpacity);
    }

    private sealed class FakeAudioRouter : IAudioRouter
    {
        public List<(string StableId, string? DeviceId)> OutputRoutes { get; } = [];

        public List<(string StableId, float Volume)> VolumeChanges { get; } = [];

        public List<(string StableId, bool IsMuted)> MuteChanges { get; } = [];

        public List<(string DeviceId, float Volume)> DeviceVolumeChanges { get; } = [];

        public List<(string DeviceId, bool Muted)> DeviceMuteChanges { get; } = [];

        public List<string> DefaultDeviceChanges { get; } = [];

        public IReadOnlyList<AudioDeviceInfo> Devices { get; set; } = [];

        public Dictionary<string, string> SavedDeviceNames { get; } = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<AudioSessionInfo> Sessions { get; set; } = [];

        public float DeviceVolume { get; set; } = 1f;

        public bool FailDeviceVolumeRead { get; set; }

        public Task<IReadOnlyList<AudioDeviceInfo>> GetOutputDevicesAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(Devices);
        }

        public Task<string?> GetOutputDeviceDisplayNameAsync(
            string deviceId,
            CancellationToken cancellationToken)
        {
            var displayName = SavedDeviceNames.TryGetValue(deviceId, out var savedName)
                ? savedName
                : Devices.FirstOrDefault(device =>
                    string.Equals(device.Id, deviceId, StringComparison.OrdinalIgnoreCase))?.DisplayName;
            return Task.FromResult(displayName);
        }

        public Task<float> GetOutputDeviceVolumeAsync(string deviceId, CancellationToken cancellationToken)
        {
            if (FailDeviceVolumeRead)
            {
                throw new InvalidOperationException("Simulated transient endpoint read failure.");
            }

            return Task.FromResult(DeviceVolume);
        }

        public Task<bool> GetOutputDeviceMutedAsync(string deviceId, CancellationToken cancellationToken)
        {
            return Task.FromResult(false);
        }

        public Task<IReadOnlyList<AudioSessionInfo>> GetSessionsAsync(
            CancellationToken cancellationToken,
            bool includeVolumeDetails = true)
        {
            return Task.FromResult(Sessions);
        }

        public Task<AudioSessionInfo?> GetSessionAsync(AppIdentity app, CancellationToken cancellationToken)
        {
            return Task.FromResult(Sessions.FirstOrDefault(session => session.App.StableId == app.StableId));
        }

        public Task SetAppVolumeAsync(AppIdentity app, float volume, CancellationToken cancellationToken)
        {
            VolumeChanges.Add((app.StableId, volume));
            return Task.CompletedTask;
        }

        public Task SetAppMutedAsync(AppIdentity app, bool muted, CancellationToken cancellationToken)
        {
            MuteChanges.Add((app.StableId, muted));
            return Task.CompletedTask;
        }

        public Task SetOutputDeviceVolumeAsync(string deviceId, float volume, CancellationToken cancellationToken)
        {
            DeviceVolumeChanges.Add((deviceId, volume));
            return Task.CompletedTask;
        }

        public Task SetOutputDeviceMutedAsync(string deviceId, bool muted, CancellationToken cancellationToken)
        {
            DeviceMuteChanges.Add((deviceId, muted));
            return Task.CompletedTask;
        }

        public Task SetDefaultOutputDeviceAsync(string deviceId, CancellationToken cancellationToken)
        {
            DefaultDeviceChanges.Add(deviceId);
            return Task.CompletedTask;
        }

        public Task SetAppOutputDeviceAsync(AppIdentity app, string? deviceId, CancellationToken cancellationToken)
        {
            OutputRoutes.Add((app.StableId, deviceId));
            return Task.CompletedTask;
        }
    }
}
