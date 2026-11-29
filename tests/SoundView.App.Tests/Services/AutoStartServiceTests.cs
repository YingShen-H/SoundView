using SoundView.App.Services;

namespace SoundView.App.Tests.Services;

public sealed class AutoStartServiceTests
{
    [Theory]
    [InlineData("AUTO FOLLOW.exe")]
    [InlineData("AudioRoute.App.exe")]
    public void StartupMigrationUpdatesOnlyThisInstallationsLegacyEntryAndPreservesArguments(string oldExecutable)
    {
        var entries = new Dictionary<string, string>
        {
            ["AUTO FOLLOW"] = $"\"C:\\Apps\\Current\\{oldExecutable}\" --profile \"Work\" --minimized",
            ["AUTO FOLLOW 11111111-2222-4333-8444-555555555555"] = "\"C:\\Apps\\Other\\AUTO FOLLOW.exe\"",
            ["Unrelated"] = "\"C:\\Apps\\Current\\AUTO FOLLOW.exe\""
        };

        var migration = AutoStartService.GetStartupMigration(entries, @"C:\Apps\Current\SoundView.exe", null);

        Assert.NotNull(migration);
        Assert.Equal("SoundView", migration.ValueName);
        Assert.Equal("\"C:\\Apps\\Current\\SoundView.exe\" --profile \"Work\" --minimized", migration.Command);
        Assert.Equal(new[] { "AUTO FOLLOW" }, migration.ValuesToRemove);
        entries.Remove("AUTO FOLLOW");
        entries[migration.ValueName] = migration.Command;
        Assert.Null(AutoStartService.GetStartupMigration(entries, @"C:\Apps\Current\SoundView.exe", null));
    }

    [Fact]
    public void StartupMigrationPreservesTheStableInstallationIdentityAndCurrentArguments()
    {
        const string instanceId = "ad3ed030-f795-42b3-bb0d-e8ea23da5b62";
        var entries = new Dictionary<string, string>
        {
            ["AUTO FOLLOW AD3ED030-F795-42B3-BB0D-E8EA23DA5B62"] = "\"C:\\Apps\\Current\\AUTO FOLLOW.exe\" --old",
            ["SoundView AD3ED030-F795-42B3-BB0D-E8EA23DA5B62"] = "\"C:\\Apps\\Current\\SoundView.exe\" --new"
        };

        var migration = AutoStartService.GetStartupMigration(entries, @"C:\Apps\Current\SoundView.exe", instanceId);

        Assert.NotNull(migration);
        Assert.Equal("SoundView AD3ED030-F795-42B3-BB0D-E8EA23DA5B62", migration.ValueName);
        Assert.Equal("\"C:\\Apps\\Current\\SoundView.exe\" --new", migration.Command);
        Assert.Equal(new[] { "AUTO FOLLOW AD3ED030-F795-42B3-BB0D-E8EA23DA5B62" }, migration.ValuesToRemove);
    }

    [Fact]
    public void StartupMigrationDoesNotTakeOverAnotherInstallationsCurrentStartupName()
    {
        var entries = new Dictionary<string, string>
        {
            ["AUTO FOLLOW"] = "\"C:\\Apps\\Current\\AUTO FOLLOW.exe\"",
            ["SoundView"] = "\"C:\\Apps\\Other\\SoundView.exe\""
        };

        Assert.Null(AutoStartService.GetStartupMigration(entries, @"C:\Apps\Current\SoundView.exe", null));
    }

    [Fact]
    public void StartupMigrationDoesNotCreateStartupWhenNoOwnedStartupExists()
    {
        var entries = new Dictionary<string, string> { ["AUTO FOLLOW"] = "\"C:\\Apps\\Other\\AUTO FOLLOW.exe\"" };

        Assert.Null(AutoStartService.GetStartupMigration(entries, @"C:\Apps\Current\SoundView.exe", null));
        Assert.Null(AutoStartService.GetStartupMigration(Array.Empty<KeyValuePair<string, string>>(), @"C:\Apps\Current\SoundView.exe", null));
    }

    [Theory]
    [InlineData(@"C:\Apps\Current\AudioRoute.App.exe --minimized", " --minimized")]
    [InlineData(@"C:\Apps\Current\AudioRoute.App.exe", "")]
    [InlineData(@"C:\Apps\Current\AUTO FOLLOW.exe", "")]
    public void StartupMigrationQuotesLegacyBarePathsAndKeepsSupportedArguments(string command, string arguments)
    {
        var entries = new Dictionary<string, string> { ["AUTO FOLLOW"] = command };

        var migration = AutoStartService.GetStartupMigration(entries, @"C:\Apps\Current\SoundView.exe", null);

        Assert.NotNull(migration);
        Assert.Equal("\"C:\\Apps\\Current\\SoundView.exe\"" + arguments, migration.Command);
    }

    [Fact]
    public void InstalledStartupNameContainsItsStableInstanceId()
    {
        Assert.Equal("SoundView 11111111-2222-4333-8444-555555555555",
            AutoStartService.GetValueName("11111111-2222-4333-8444-555555555555"));
        Assert.Equal("SoundView", AutoStartService.GetValueName(null));
    }

    [Fact]
    public void DisablingAnotherInstallationDoesNotRemoveCurrentStartupOwner()
    {
        var entries = new Dictionary<string, string>
        {
            ["AUTO FOLLOW 11111111-2222-4333-8444-555555555555"] = "\"C:\\Apps\\A\\AudioRoute.App.exe\"",
            ["AUTO FOLLOW"] = "\"C:\\Apps\\B\\AudioRoute.App.exe\"",
            ["Unrelated"] = "\"C:\\Apps\\B\\AudioRoute.App.exe\""
        };
        Assert.Equal(new[] { "AUTO FOLLOW" },
            AutoStartService.GetValuesToRemove(entries, @"C:\Apps\B\AudioRoute.App.exe", enabling: false));
    }

    [Fact]
    public void DisablingNonOwnerLeavesEveryOtherInstallationEntryUntouched()
    {
        var entries = new Dictionary<string, string>
        {
            ["AUTO FOLLOW"] = "\"C:\\Apps\\A\\AudioRoute.App.exe\"",
            ["AUTO FOLLOW 11111111-2222-4333-8444-555555555555"] = "\"C:\\Apps\\A\\AudioRoute.App.exe\""
        };
        Assert.Empty(AutoStartService.GetValuesToRemove(entries, @"C:\Apps\B\AudioRoute.App.exe", enabling: false));
        Assert.Equal(entries.Keys, AutoStartService.GetValuesToRemove(entries, @"C:\Apps\A\AudioRoute.App.exe", enabling: false));
    }

    [Fact]
    public void EnablingOneInstallationReplacesOnlyRecognizedSoundViewStartupEntries()
    {
        var entries = new Dictionary<string, string>
        {
            ["SoundView 11111111-2222-4333-8444-555555555555"] = "\"C:\\Apps\\D\\SoundView.exe\"",
            ["SoundView"] = "\"C:\\Apps\\E\\SoundView.exe\"",
            ["AUTO FOLLOW 11111111-2222-4333-8444-555555555555"] = "\"C:\\Apps\\A\\AudioRoute.App.exe\"",
            ["AUTO FOLLOW"] = "\"C:\\Apps\\B\\AudioRoute.App.exe\"",
            ["SoundView unrelated"] = "keep",
            ["AUTO FOLLOW unrelated"] = "keep",
            ["Unrelated"] = "keep"
        };
        Assert.Equal(new[] { "SoundView 11111111-2222-4333-8444-555555555555", "SoundView", "AUTO FOLLOW 11111111-2222-4333-8444-555555555555", "AUTO FOLLOW" },
            AutoStartService.GetValuesToRemove(entries, @"C:\Apps\C\AudioRoute.App.exe", enabling: true));
    }

    [Theory]
    [InlineData("SoundView", "SoundView.exe", true)]
    [InlineData("SoundView 11111111-2222-4333-8444-555555555555", "SoundView.exe", true)]
    [InlineData("AUTO FOLLOW", "AUTO FOLLOW.exe", true)]
    [InlineData("AUTO FOLLOW 11111111-2222-4333-8444-555555555555", "AudioRoute.App.exe", true)]
    [InlineData("Unrelated", "SoundView.exe", false)]
    [InlineData("SoundView unrelated", "SoundView.exe", false)]
    public void DisablingSoundViewRecognizesCurrentAndBothLegacyStartupNames(string name, string executable, bool expected)
    {
        var entries = new Dictionary<string, string> { [name] = $"\"C:\\Apps\\Current\\{executable}\" --minimized" };

        var removed = AutoStartService.GetValuesToRemove(entries, @"C:\Apps\Current\SoundView.exe", enabling: false);

        Assert.Equal(expected ? new[] { name } : Array.Empty<string>(), removed);
    }

    [Theory]
    [InlineData("SoundView.exe")]
    [InlineData("AUTO FOLLOW.exe")]
    [InlineData("AudioRoute.App.exe")]
    public void DisablingSoundViewLeavesOtherInstallationsStartupEntriesUntouched(string executable)
    {
        var entries = new Dictionary<string, string> { ["AUTO FOLLOW"] = $"\"C:\\Apps\\Other\\{executable}\"" };

        Assert.Empty(AutoStartService.GetValuesToRemove(entries, @"C:\Apps\Current\SoundView.exe", enabling: false));
    }

    [Theory]
    [InlineData("\"C:\\Apps\\AUTO FOLLOW\\AudioRoute.App.exe\"", true)]
    [InlineData("\"C:\\Apps\\AUTO FOLLOW\\AudioRoute.App.exe\" --minimized", true)]
    [InlineData(@"C:\Apps\AUTO FOLLOW\AudioRoute.App.exe", true)]
    [InlineData("\"C:\\Apps\\AUTO FOLLOW\\AUTO FOLLOW.exe\"", true)]
    [InlineData("\"C:\\Apps\\AUTO FOLLOW-test\\AudioRoute.App.exe\"", false)]
    [InlineData("\"C:\\Other\\AudioRoute.App.exe\"", false)]
    [InlineData("\"C:\\Apps\\AUTO FOLLOW\\AudioRoute.App.exe.backup\"", false)]
    public void DisablingRenamedInstallationRecognizesOnlyItsOwnLegacyCommand(string command, bool expected)
    {
        var entries = new Dictionary<string, string> { ["AUTO FOLLOW"] = command };
        var names = AutoStartService.GetValuesToRemove(entries,
            @"C:\Apps\AUTO FOLLOW\AUTO FOLLOW.exe", enabling: false);

        Assert.Equal(expected ? new[] { "AUTO FOLLOW" } : Array.Empty<string>(), names);
    }

    [Theory]
    [InlineData("\"C:\\Apps\\AUTO FOLLOW\\AudioRoute.App.exe\"")]
    [InlineData("  \"C:\\Apps\\AUTO FOLLOW\\AudioRoute.App.exe\" --minimized ")]
    [InlineData("\"c:\\apps\\auto follow\\audioroute.app.EXE\" --profile \"Work\"")]
    [InlineData(@"C:\Apps\AUTO FOLLOW\AudioRoute.App.exe")]
    public void QuotedAndLegacyBareCommandsMatchTheSameExecutable(string command)
    {
        Assert.True(AutoStartService.MatchesExecutableCommand(
            command, @"C:\Apps\AUTO FOLLOW\AudioRoute.App.exe"));
    }

    [Theory]
    [InlineData(@"C:\Apps\AutoFollow\AudioRoute.App.exe --minimized")]
    [InlineData("\"C:\\Apps\\AutoFollow\\AudioRoute.App.exe\" --minimized")]
    public void CommandsWithoutSpacesInTheExecutableCanCarryArguments(string command)
    {
        Assert.True(AutoStartService.MatchesExecutableCommand(
            command, @"C:\Apps\AutoFollow\AudioRoute.App.exe"));
    }

    [Theory]
    [InlineData("\"C:\\Apps\\AUTO FOLLOW-test\\AudioRoute.App.exe\" --minimized")]
    [InlineData("\"C:\\Apps\\AUTO FOLLOW\\AudioRoute.App.exe.backup\"")]
    [InlineData("\"C:\\Apps\\AUTO FOLLOW\\AudioRoute.App.exe\"suffix")]
    [InlineData("\"C:\\Apps\\AUTO FOLLOW\\AudioRoute.App.exe")]
    [InlineData(@"C:\Apps\AUTO FOLLOW\AudioRoute.App.exe --minimized")]
    [InlineData("")]
    [InlineData(null)]
    public void OtherExecutablesAndMalformedCommandsDoNotMatch(string? command)
    {
        Assert.False(AutoStartService.MatchesExecutableCommand(
            command, @"C:\Apps\AUTO FOLLOW\AudioRoute.App.exe"));
    }
}
