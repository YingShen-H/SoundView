using SoundView.App.Services;

namespace SoundView.App.Tests.Services;

public sealed class StartupArgumentsTests
{
    [Fact]
    public void SilentStartupIsRecognizedOnlyAsAStandaloneArgument()
    {
        Assert.True(AppLaunchArguments.IsSilentStartup([AppLaunchArguments.SilentStartupArgument]));
        Assert.True(AppLaunchArguments.IsSilentStartup(["--other", AppLaunchArguments.SilentStartupArgument]));
        Assert.False(AppLaunchArguments.IsSilentStartup(["--startup=true"]));
        Assert.False(AppLaunchArguments.IsSilentStartup(["prefix--startup"]));
    }

    [Fact]
    public void AutoStartCommandRequestsSilentStartup()
    {
        Assert.Equal(
            "\"C:\\Apps\\SoundView\\SoundView.exe\" --startup",
            AutoStartService.BuildStartupCommand(@"C:\Apps\SoundView\SoundView.exe"));
    }
}
