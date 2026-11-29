using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class ApplicationCatalogServiceTests
{
    [TestMethod]
    public void NormalizeProcessNameStripsDirectoryAndExtension()
    {
        Assert.AreEqual(
            "DeltaForceClient-Win64-Shipping",
            ApplicationCatalogService.NormalizeProcessName(
                @"E:\WeGameApps\rail_apps\DeltaForce(2001918)\DeltaForce\Binaries\Win64\DeltaForceClient-Win64-Shipping.exe"));
        Assert.AreEqual("chrome", ApplicationCatalogService.NormalizeProcessName(" chrome.exe "));
        Assert.AreEqual("chrome", ApplicationCatalogService.NormalizeProcessName("\"C:\\Tools\\chrome.exe\""));
        Assert.AreEqual(string.Empty, ApplicationCatalogService.NormalizeProcessName("   "));
    }

    [TestMethod]
    public void MuiCacheValuesBecomeRecentlyRunEntriesWithFriendlyNames()
    {
        var entries = ApplicationCatalogService.ParseMuiCacheValues(
        [
            new KeyValuePair<string, string>(
                @"E:\WeGameApps\rail_apps\DeltaForce(2001918)\DeltaForce\Binaries\Win64\DeltaForceClient-Win64-Shipping.exe.FriendlyAppName",
                "DeltaForce"),
            new KeyValuePair<string, string>(
                @"D:\APP\NeteaseCloudMusic\CloudMusic\cloudmusic.exe.FriendlyAppName",
                "网易云音乐")
        ]);

        Assert.HasCount(2, entries);
        var delta = entries.Single(entry => entry.ProcessName == "DeltaForceClient-Win64-Shipping");
        Assert.AreEqual("DeltaForce", delta.DisplayName);
        Assert.AreEqual(ApplicationCatalogSource.RecentlyRun, delta.Source);
        Assert.IsFalse(delta.IsLauncher);
    }

    [TestMethod]
    public void MuiCacheIgnoresNonExecutablesAndInstallerLikeNames()
    {
        var entries = ApplicationCatalogService.ParseMuiCacheValues(
        [
            new KeyValuePair<string, string>(@"C:\Windows\System32\shell32.dll.FriendlyAppName", "Shell"),
            new KeyValuePair<string, string>(@"C:\Temp\3dmark-setup.exe.FriendlyAppName", "3DMark"),
            new KeyValuePair<string, string>(@"C:\Temp\TencentVideoUpgrade11.169_x64.exe.FriendlyAppName", "Updater"),
            new KeyValuePair<string, string>(@"C:\Games\Game.exe.FriendlyAppName", "Game")
        ]);

        Assert.HasCount(1, entries);
        Assert.AreEqual("Game", entries[0].ProcessName);
    }

    [TestMethod]
    public void MuiCacheFallsBackToProcessNameWhenFriendlyNameIsMissing()
    {
        var entries = ApplicationCatalogService.ParseMuiCacheValues(
        [
            new KeyValuePair<string, string>(@"C:\Tools\notepad.exe.FriendlyAppName", "   ")
        ]);

        Assert.HasCount(1, entries);
        Assert.AreEqual("notepad", entries[0].DisplayName);
    }

    [TestMethod]
    public void ShortcutEntryUsesTargetFileNameAndFlagsLaunchers()
    {
        var game = ApplicationCatalogService.CreateShortcutEntry(
            "三角洲行动",
            @"E:\WeGameApps\rail_apps\DeltaForce(2001918)\DeltaForce\Binaries\Win64\DeltaForceClient-Win64-Shipping.exe");
        Assert.IsNotNull(game);
        Assert.AreEqual("DeltaForceClient-Win64-Shipping", game.ProcessName);
        Assert.AreEqual("三角洲行动", game.DisplayName);
        Assert.AreEqual(ApplicationCatalogSource.StartMenu, game.Source);
        Assert.IsFalse(game.IsLauncher);

        var launcher = ApplicationCatalogService.CreateShortcutEntry("WeGame", @"E:\WeGame\wegame.exe");
        Assert.IsNotNull(launcher);
        Assert.AreEqual("wegame", launcher.ProcessName);
        Assert.IsTrue(launcher.IsLauncher);
    }

    [TestMethod]
    public void ShortcutEntryRejectsMissingOrNonExecutableTargets()
    {
        Assert.IsNull(ApplicationCatalogService.CreateShortcutEntry("Store App", null));
        Assert.IsNull(ApplicationCatalogService.CreateShortcutEntry("Store App", string.Empty));
        Assert.IsNull(ApplicationCatalogService.CreateShortcutEntry("Web", "https://example.com"));
        Assert.IsNull(ApplicationCatalogService.CreateShortcutEntry("Uninstaller", @"C:\App\uninstall.exe"));
    }

    [TestMethod]
    public void AppPathEntryUsesKeyNameAsProcessName()
    {
        var entry = ApplicationCatalogService.CreateAppPathEntry("chrome.exe", @"C:\Program Files\Google\Chrome\Application\chrome.exe");

        Assert.IsNotNull(entry);
        Assert.AreEqual("chrome", entry.ProcessName);
        Assert.AreEqual("chrome", entry.DisplayName);
        Assert.AreEqual(ApplicationCatalogSource.AppPaths, entry.Source);
    }

    [TestMethod]
    public void MergeDeduplicatesAndPrefersExistingNonLauncherRecentlyRunEntry()
    {
        var startMenu = new ApplicationCatalogEntry(
            "三角洲行动",
            "game",
            @"D:\Game\game.exe",
            ApplicationCatalogSource.StartMenu,
            IsLauncher: false,
            ExecutableExists: false);
        var recentlyRun = new ApplicationCatalogEntry(
            "DeltaForce",
            "game",
            @"D:\Game\game.exe",
            ApplicationCatalogSource.RecentlyRun,
            IsLauncher: false,
            ExecutableExists: true);
        var launcherEntry = new ApplicationCatalogEntry(
            "WeGame",
            "wegame",
            @"D:\WeGame\wegame.exe",
            ApplicationCatalogSource.StartMenu,
            IsLauncher: true,
            ExecutableExists: true);

        var merged = ApplicationCatalogService.Merge([startMenu, recentlyRun, launcherEntry]);

        Assert.HasCount(2, merged);
        var game = merged.Single(entry => entry.ProcessName == "game");
        Assert.AreEqual("DeltaForce", game.DisplayName);
        Assert.AreEqual(ApplicationCatalogSource.RecentlyRun, game.Source);
        // 非启动器排在启动器前面，方便用户先看到真正要选的应用。
        // Non-launchers sort before launchers so the useful entries come first.
        Assert.AreEqual("game", merged[0].ProcessName);
    }

    [TestMethod]
    public void LauncherAndInstallerDetectionCoverKnownTokens()
    {
        Assert.IsTrue(ApplicationCatalogService.IsLauncherExecutable("Steam"));
        Assert.IsTrue(ApplicationCatalogService.IsLauncherExecutable("wegame"));
        Assert.IsTrue(ApplicationCatalogService.IsLauncherExecutable("uu_launcher"));
        Assert.IsFalse(ApplicationCatalogService.IsLauncherExecutable("DeltaForceClient-Win64-Shipping"));

        Assert.IsTrue(ApplicationCatalogService.IsInstallerLikeProcessName("unins000"));
        Assert.IsTrue(ApplicationCatalogService.IsInstallerLikeProcessName("ACE-Setup64"));
        Assert.IsTrue(ApplicationCatalogService.IsInstallerLikeProcessName("orpheus_install"));
        Assert.IsFalse(ApplicationCatalogService.IsInstallerLikeProcessName("cloudmusic"));
    }

    [TestMethod]
    public void GenericProcessNameDetectionOnlyMatchesWholeGenericWords()
    {
        // 整个名字就是通用词时才需要二次确认；“Launcher”会命中任何同名进程。
        Assert.IsTrue(ApplicationCatalogService.IsGenericProcessName("Launcher"));
        Assert.IsTrue(ApplicationCatalogService.IsGenericProcessName("  client "));
        Assert.IsTrue(ApplicationCatalogService.IsGenericProcessName("Game"));

        // 带前缀的真实名字足够具体，不再额外打扰用户。
        Assert.IsFalse(ApplicationCatalogService.IsGenericProcessName("DeltaForceClient-Win64-Shipping"));
        Assert.IsFalse(ApplicationCatalogService.IsGenericProcessName("GameCenter"));
        Assert.IsFalse(ApplicationCatalogService.IsGenericProcessName("steam"));
    }
}
