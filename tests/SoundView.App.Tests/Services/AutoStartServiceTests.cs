using SoundView.App.Services;
namespace SoundView.App.Tests.Services;
public sealed class AutoStartServiceTests
{
    [Fact]
    public void InstalledStartupNameContainsItsStableInstanceId()
    {
        Assert.Equal("SoundView 11111111-2222-4333-8444-555555555555", AutoStartService.GetValueName("11111111-2222-4333-8444-555555555555"));
        Assert.Equal("SoundView", AutoStartService.GetValueName(null));
    }
    [Fact]
    public void DisablingTouchesOnlyCurrentProductsOwnedEntry()
    {
        var entries = new Dictionary<string,string> {
            ["SoundView"] = "\"C:\\Apps\\Current\\SoundView.exe\" --profile \"Work\"",
            ["SoundView 11111111-2222-4333-8444-555555555555"] = "\"C:\\Apps\\Other\\SoundView.exe\"",
            ["AUTO FOLLOW"] = "\"C:\\Apps\\Current\\AUTO FOLLOW.exe\"",
            ["Unrelated"] = "\"C:\\Apps\\Current\\SoundView.exe\""
        };
        Assert.Equal(new[] { "SoundView" }, AutoStartService.GetValuesToRemove(entries, @"C:\Apps\Current\SoundView.exe", false));
    }
    [Fact]
    public void EnablingRemovesOnlyCurrentProductStartupNames()
    {
        var entries = new Dictionary<string,string> {
            ["SoundView"] = "other",
            ["SoundView 11111111-2222-4333-8444-555555555555"] = "other",
            ["AUTO FOLLOW"] = "old",
            ["Unrelated"] = "keep"
        };
        Assert.Equal(new[] { "SoundView", "SoundView 11111111-2222-4333-8444-555555555555" },
            AutoStartService.GetValuesToRemove(entries, @"C:\Apps\Current\SoundView.exe", true));
    }
    [Theory]
    [InlineData("\"C:\\Program Files\\SoundView\\SoundView.exe\" --minimized", true)]
    [InlineData(@"C:\Program Files\SoundView\SoundView.exe", true)]
    [InlineData("\"C:\\Program Files\\SoundView\\SoundView.exe.backup\"", false)]
    [InlineData("\"C:\\Program Files\\Other\\SoundView.exe\"", false)]
    [InlineData("\"C:\\Program Files\\SoundView\\SoundView.exe\"suffix", false)]
    [InlineData(null, false)]
    public void CommandOwnershipRequiresTheExactCurrentExecutable(string? command, bool expected) =>
        Assert.Equal(expected, AutoStartService.MatchesExecutableCommand(command, @"C:\Program Files\SoundView\SoundView.exe"));
}
