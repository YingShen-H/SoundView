using System.Text;
using SoundView.Core.Configuration;

namespace SoundView.Core.Tests.Configuration;

public sealed class DeploymentPathsTests : IDisposable
{
    private readonly string _temporaryDirectory = Path.Combine(
        Path.GetTempPath(), $"soundview-deployment-{Guid.NewGuid():N}");

    private string BaseDirectory => Path.Combine(_temporaryDirectory, "app");
    private string LocalApplicationDataDirectory => Path.Combine(_temporaryDirectory, "local");
    private string LegacyDirectory => Path.Combine(_temporaryDirectory, "legacy");

    [Theory]
    [InlineData("app", false)]
    [InlineData("app/AF Media", false)]
    [InlineData("app", true)]
    [InlineData("app/AF Media", true)]
    public void SoundViewApplicationAndMediaResolveTheExistingProductDataAndLogs(string entry, bool installed)
    {
        var root = Path.Combine(_temporaryDirectory, "SoundView");
        var programDirectory = Path.Combine(root, entry.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(programDirectory);
        File.WriteAllText(Path.Combine(root, "SoundView.exe"), "host");
        File.WriteAllText(Path.Combine(root, "app", "SoundView.dll"), "assembly");
        WriteJson(Path.Combine(LegacyDirectory, "AudioRoute", "settings.json"));
        if (installed)
        {
            WriteMarker(root, "[Installation]\nSchemaVersion=2\nInstanceId=ad3ed030-f795-42b3-bb0d-e8ea23da5b62\nDataDirectory=data\n");
        }

        var paths = DeploymentPaths.Resolve(programDirectory, LocalApplicationDataDirectory, LegacyDirectory);

        Assert.Equal(root, DeploymentPaths.GetProductDirectory(programDirectory));
        Assert.Equal(installed, paths.IsInstalled);
        Assert.Equal(installed ? Path.Combine(root, "data") : LegacyDirectory, paths.RootDirectory);
        Assert.Equal(installed ? Path.Combine(root, "data", "logs") : Path.Combine(root, "logs"), paths.LogDirectory);
    }

    [Theory]
    [InlineData("root")]
    [InlineData("app")]
    [InlineData("app/AF Media")]
    [InlineData("app/MediaBar")]
    public void SchemaTwoAlwaysUsesTheInstallationsOwnDataDirectory(string entry)
    {
        var root = CreateConsolidatedDeployment();
        WriteMarker(root, "[Installation]\nSchemaVersion=2\nInstanceId=ad3ed030-f795-42b3-bb0d-e8ea23da5b62\nDataDirectory=data\n",
            fileName: "SoundView-install.ini");
        WriteJson(Path.Combine(LegacyDirectory, "AudioRoute", "settings.json"));
        var programDirectory = entry == "root" ? root : Path.Combine(root, entry.Replace('/', Path.DirectorySeparatorChar));

        var paths = DeploymentPaths.Resolve(programDirectory, LocalApplicationDataDirectory, LegacyDirectory);

        Assert.True(paths.IsInstalled);
        Assert.Equal(Path.Combine(root, "data"), paths.RootDirectory);
        Assert.Equal(Path.Combine(root, "data", "logs"), paths.LogDirectory);
        Assert.False(Directory.Exists(paths.RootDirectory));
        Assert.Equal("AD3ED030-F795-42B3-BB0D-E8EA23DA5B62", paths.InstanceId);
        Assert.False(paths.AllowLegacyMigration);
    }

    [Theory]
    [InlineData(true, "AudioRoute", "AFMediaBar")]
    [InlineData(false, "SoundView", "AF Media")]
    public void LegacyMarkerUsesBrandedDataOnlyWhenLegacyDirectoriesDoNotExist(
        bool legacyDirectoriesExist, string expectedSoundViewDirectory, string expectedAfMediaDirectory)
    {
        WriteMarker(BaseDirectory, "[Installation]\nSchemaVersion=2\nInstanceId=ad3ed030-f795-42b3-bb0d-e8ea23da5b62\nDataDirectory=data\n");
        var dataDirectory = Path.Combine(BaseDirectory, "data");
        Directory.CreateDirectory(Path.Combine(dataDirectory, "SoundView"));
        Directory.CreateDirectory(Path.Combine(dataDirectory, "AF Media"));
        if (legacyDirectoriesExist)
        {
            Directory.CreateDirectory(Path.Combine(dataDirectory, "AudioRoute"));
            Directory.CreateDirectory(Path.Combine(dataDirectory, "AFMediaBar"));
        }

        var paths = Resolve();

        Assert.Equal(Path.Combine(dataDirectory, expectedSoundViewDirectory), paths.SoundViewDataDirectory);
        Assert.Equal(Path.Combine(dataDirectory, expectedAfMediaDirectory), paths.AfMediaDataDirectory);
    }

    [Fact]
    public void SoundViewMarkerTakesPriorityOverLegacyMarkerInTheSameDirectory()
    {
        WriteMarker(BaseDirectory, "[Installation]\nSchemaVersion=1\nDataDirectory=C:\\legacy-data\n");
        WriteMarker(BaseDirectory, "[Installation]\nSchemaVersion=2\nInstanceId=ad3ed030-f795-42b3-bb0d-e8ea23da5b62\nDataDirectory=data\n",
            fileName: "SoundView-install.ini");

        var paths = Resolve();

        Assert.Equal(Path.Combine(BaseDirectory, "data"), paths.RootDirectory);
        Assert.Equal("AD3ED030-F795-42B3-BB0D-E8EA23DA5B62", paths.InstanceId);
    }

    [Fact]
    public void InvalidSoundViewMarkerDoesNotFallBackToValidLegacyMarker()
    {
        WriteMarker(BaseDirectory, "[Installation]\nSchemaVersion=1\nDataDirectory=C:\\legacy-data\n");
        WriteMarker(BaseDirectory, "[Installation]\nSchemaVersion=2\nDataDirectory=data\n", fileName: "SoundView-install.ini");

        var exception = Assert.Throws<InvalidDataException>(() => Resolve());

        Assert.Contains(Path.Combine(BaseDirectory, "SoundView-install.ini"), exception.Message);
    }

    [Fact]
    public void SchemaTwoInstallationsHaveIndependentDirectoriesEvenWithLegacyDataPresent()
    {
        var first = Path.Combine(_temporaryDirectory, "新安装 A");
        var second = Path.Combine(_temporaryDirectory, "新安装 B");
        WriteMarker(first, "[Installation]\nSchemaVersion=2\nInstanceId=ad3ed030-f795-42b3-bb0d-e8ea23da5b62\nDataDirectory=data\n");
        WriteMarker(second, "[Installation]\nSchemaVersion=2\nInstanceId=3397b3bb-3004-4093-bfce-cbf5db41d471\nDataDirectory=data\n");
        WriteJson(Path.Combine(LegacyDirectory, "AudioRoute", "settings.json"));

        var firstPaths = DeploymentPaths.Resolve(first, LocalApplicationDataDirectory, LegacyDirectory);
        var secondPaths = DeploymentPaths.Resolve(second, LocalApplicationDataDirectory, LegacyDirectory);

        Assert.Equal(Path.Combine(first, "data"), firstPaths.RootDirectory);
        Assert.Equal(Path.Combine(second, "data"), secondPaths.RootDirectory);
        Assert.NotEqual(firstPaths.RootDirectory, secondPaths.RootDirectory);
        Assert.NotEqual(firstPaths.InstanceId, secondPaths.InstanceId);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("MigrateLegacySettings=0\n", false)]
    [InlineData("MigrateLegacySettings=1\n", true)]
    public void SchemaTwoLegacyImportRequiresAnExplicitUpgradeFlag(string migrationEntry, bool expected)
    {
        WriteMarker(BaseDirectory, "[Installation]\nSchemaVersion=2\nInstanceId=ad3ed030-f795-42b3-bb0d-e8ea23da5b62\nDataDirectory=data\n" + migrationEntry);

        Assert.Equal(expected, Resolve().AllowLegacyMigration);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-id")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("{ad3ed030-f795-42b3-bb0d-e8ea23da5b62}")]
    [InlineData("ad3ed030f79542b3bb0de8ea23da5b62")]
    public void SchemaTwoRejectsInvalidOrMissingIdentity(string identity)
    {
        var identityEntry = identity.Length == 0 ? "" : $"InstanceId={identity}\n";
        WriteMarker(BaseDirectory, "[Installation]\nSchemaVersion=2\nDataDirectory=data\n" + identityEntry);
        WriteJson(Path.Combine(LegacyDirectory, "AudioRoute", "settings.json"));

        var exception = Assert.Throws<InvalidDataException>(() => Resolve());

        Assert.Contains(Path.Combine(BaseDirectory, "autofollow-install.ini"), exception.Message);
    }

    [Theory]
    [InlineData("C:\\shared")]
    [InlineData("..\\data")]
    [InlineData("data\\..\\shared")]
    [InlineData(".\\data")]
    [InlineData("data\\")]
    [InlineData("")]
    public void SchemaTwoRejectsDataPathsOtherThanTheFixedLocalDirectory(string dataDirectory)
    {
        WriteMarker(BaseDirectory, $"[Installation]\nSchemaVersion=2\nInstanceId=ad3ed030-f795-42b3-bb0d-e8ea23da5b62\nDataDirectory={dataDirectory}\n");

        Assert.Throws<InvalidDataException>(() => Resolve());
    }

    [Theory]
    [InlineData("MigrateLegacySettings=yes\n")]
    [InlineData("MigrateLegacySettings=\n")]
    [InlineData("MigrateLegacySettings=0\nMigrateLegacySettings=1\n")]
    [InlineData("InstanceId=3397b3bb-3004-4093-bfce-cbf5db41d471\n")]
    [InlineData("SchemaVersion=2\n")]
    [InlineData("DataDirectory=data\n")]
    public void SchemaTwoRejectsAmbiguousOrMalformedConfiguration(string extraEntries)
    {
        WriteMarker(BaseDirectory, "[Installation]\nSchemaVersion=2\nInstanceId=ad3ed030-f795-42b3-bb0d-e8ea23da5b62\nDataDirectory=data\n" + extraEntries);

        Assert.Throws<InvalidDataException>(() => Resolve());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConsolidatedApplicationAndMediaUseRootInstallationMarker(bool media)
    {
        var productDirectory = CreateConsolidatedDeployment();
        var selectedDataDirectory = Path.Combine(_temporaryDirectory, "已选数据");
        WriteMarker(productDirectory, $"[Installation]\nSchemaVersion=1\nDataDirectory={selectedDataDirectory}\n");
        WriteJson(Path.Combine(LegacyDirectory, "AudioRoute", "settings.json"));
        var programDirectory = Path.Combine(productDirectory, "app");
        if (media) programDirectory = Path.Combine(programDirectory, "MediaBar");

        var paths = DeploymentPaths.Resolve(programDirectory, LocalApplicationDataDirectory, LegacyDirectory);

        Assert.True(paths.IsInstalled);
        Assert.Equal(selectedDataDirectory, paths.RootDirectory);
        Assert.Equal(Path.Combine(selectedDataDirectory, "logs"), paths.LogDirectory);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConsolidatedPortableLogsStayBesidePublicEntryWithoutChangingData(bool media)
    {
        var productDirectory = CreateConsolidatedDeployment();
        WriteJson(Path.Combine(LegacyDirectory, "AudioRoute", "settings.json"));
        var programDirectory = Path.Combine(productDirectory, "app");
        if (media) programDirectory = Path.Combine(programDirectory, "MediaBar");

        var paths = DeploymentPaths.Resolve(programDirectory, LocalApplicationDataDirectory, LegacyDirectory);

        Assert.False(paths.IsInstalled);
        Assert.Equal(LegacyDirectory, paths.RootDirectory);
        Assert.Equal(Path.Combine(productDirectory, "logs"), paths.LogDirectory);
    }

    [Fact]
    public void InvalidConsolidatedRootMarkerDoesNotSilentlyUseLegacyConfiguration()
    {
        var productDirectory = CreateConsolidatedDeployment();
        WriteMarker(productDirectory, "[Installation]\nSchemaVersion=1\nDataDirectory=relative\n");
        WriteJson(Path.Combine(LegacyDirectory, "AudioRoute", "settings.json"));

        var exception = Assert.Throws<InvalidDataException>(() => DeploymentPaths.Resolve(
            Path.Combine(productDirectory, "app", "MediaBar"), LocalApplicationDataDirectory, LegacyDirectory));

        Assert.Contains(Path.Combine(productDirectory, "autofollow-install.ini"), exception.Message);
    }

    [Fact]
    public void MerelyNamingADirectoryAppDoesNotAdoptAnUnrelatedParentMarker()
    {
        WriteMarker(_temporaryDirectory, "[Installation]\nSchemaVersion=1\nDataDirectory=C:\\unrelated\n");

        var paths = Resolve();

        Assert.False(paths.IsInstalled);
        Assert.Equal(Path.Combine(BaseDirectory, "logs"), paths.LogDirectory);
    }

    private string CreateConsolidatedDeployment()
    {
        var root = Path.Combine(_temporaryDirectory, "固定测试 目录");
        Directory.CreateDirectory(Path.Combine(root, "app", "MediaBar"));
        Directory.CreateDirectory(Path.Combine(root, "app", "AF Media"));
        File.WriteAllText(Path.Combine(root, "AUTO FOLLOW.exe"), "host");
        File.WriteAllText(Path.Combine(root, "app", "AUTO FOLLOW.dll"), "assembly");
        return root;
    }

    [Fact]
    public void LegacyConsolidatedDeploymentStillResolvesItsExistingMarker()
    {
        var root = Path.Combine(_temporaryDirectory, "旧版安装");
        Directory.CreateDirectory(Path.Combine(root, "app", "MediaBar"));
        File.WriteAllText(Path.Combine(root, "AudioRoute.App.exe"), "legacy host");
        File.WriteAllText(Path.Combine(root, "app", "AudioRoute.App.dll"), "legacy assembly");
        var oldData = Path.Combine(_temporaryDirectory, "旧数据");
        WriteMarker(root, $"[Installation]\nSchemaVersion=1\nDataDirectory={oldData}\n");

        var paths = DeploymentPaths.Resolve(Path.Combine(root, "app", "MediaBar"), LocalApplicationDataDirectory, LegacyDirectory);

        Assert.True(paths.IsInstalled);
        Assert.Equal(oldData, paths.RootDirectory);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InstallationMarkerOverridesLegacyDataAndUsesDataDirectoryForLogs(bool includeBom)
    {
        WriteJson(Path.Combine(LegacyDirectory, "AudioRoute", "settings.json"));
        var installedDataDirectory = Path.Combine(_temporaryDirectory, "用户数据");
        WriteMarker(BaseDirectory, $"[Installation]\nSchemaVersion=1\nDataDirectory={installedDataDirectory}\n", includeBom);

        var paths = Resolve();

        Assert.Equal(installedDataDirectory, paths.RootDirectory);
        Assert.Equal(Path.Combine(installedDataDirectory, "logs"), paths.LogDirectory);
        Assert.True(paths.IsInstalled);
        Assert.False(Directory.Exists(installedDataDirectory));
        Assert.Null(paths.InstanceId);
        Assert.True(paths.AllowLegacyMigration);
    }

    [Fact]
    public void MediaBarUsesInstallationMarkerFromParentDirectory()
    {
        var installedDataDirectory = Path.Combine(_temporaryDirectory, "shared");
        WriteMarker(BaseDirectory, $"[Installation]\nSchemaVersion=1\nDataDirectory={installedDataDirectory}\n");
        var mediaBarDirectory = Path.Combine(BaseDirectory, "MediaBar");

        var paths = DeploymentPaths.Resolve(mediaBarDirectory, LocalApplicationDataDirectory, LegacyDirectory);

        Assert.Equal(installedDataDirectory, paths.RootDirectory);
        Assert.Equal(Path.Combine(installedDataDirectory, "logs"), paths.LogDirectory);
        Assert.True(paths.IsInstalled);
    }

    [Fact]
    public void MarkerInProgramDirectoryTakesPriorityOverParentMarker()
    {
        var mediaBarDirectory = Path.Combine(BaseDirectory, "MediaBar");
        var parentDataDirectory = Path.Combine(_temporaryDirectory, "parent-data");
        var localDataDirectory = Path.Combine(_temporaryDirectory, "local-data");
        WriteMarker(BaseDirectory, $"[Installation]\nSchemaVersion=1\nDataDirectory={parentDataDirectory}\n", fileName: "SoundView-install.ini");
        WriteMarker(mediaBarDirectory, $"[Installation]\nSchemaVersion=1\nDataDirectory={localDataDirectory}\n");

        var paths = DeploymentPaths.Resolve(mediaBarDirectory, LocalApplicationDataDirectory, LegacyDirectory);

        Assert.Equal(localDataDirectory, paths.RootDirectory);
    }

    [Fact]
    public void FreshPortableRunUsesLocalAppDataWithoutCreatingDirectories()
    {
        var paths = Resolve();

        Assert.Equal(Path.Combine(LocalApplicationDataDirectory, "AUTO FOLLOW"), paths.RootDirectory);
        Assert.Equal(Path.Combine(BaseDirectory, "logs"), paths.LogDirectory);
        Assert.False(paths.IsInstalled);
        Assert.False(Directory.Exists(_temporaryDirectory));
        Assert.Null(paths.InstanceId);
        Assert.True(paths.AllowLegacyMigration);
    }

    [Theory]
    [InlineData("AudioRoute/settings.json")]
    [InlineData("AFMediaBar/profiles/layout.json")]
    [InlineData("AFMediaBar/profiles/preview-configurations.json")]
    [InlineData("AFMediaBar/profiles/custom.json")]
    public void ExistingLegacyConfigurationKeepsPortableDataInPlace(string relativeConfigurationPath)
    {
        WriteJson(Path.Combine(LegacyDirectory, relativeConfigurationPath.Replace('/', Path.DirectorySeparatorChar)));

        var paths = Resolve();

        Assert.Equal(LegacyDirectory, paths.RootDirectory);
        Assert.Equal(Path.Combine(BaseDirectory, "logs"), paths.LogDirectory);
        Assert.False(paths.IsInstalled);
        Assert.False(Directory.Exists(LocalApplicationDataDirectory));
    }

    [Fact]
    public void Utf8BomInLegacySettingsDoesNotRedirectExistingConfigurationToNewDirectory()
    {
        var settingsPath = Path.Combine(LegacyDirectory, "AudioRoute", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        File.WriteAllText(settingsPath, "{}", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var paths = Resolve();

        Assert.Equal(LegacyDirectory, paths.RootDirectory);
        Assert.False(Directory.Exists(LocalApplicationDataDirectory));
    }

    [Fact]
    public void EmptyLegacyDirectoryDoesNotOverrideFreshUserDataDirectory()
    {
        Directory.CreateDirectory(Path.Combine(LegacyDirectory, "AFMediaBar", "profiles"));

        var paths = Resolve();

        Assert.Equal(Path.Combine(LocalApplicationDataDirectory, "AUTO FOLLOW"), paths.RootDirectory);
    }

    [Theory]
    [InlineData("")]
    [InlineData("invalid json")]
    [InlineData("null")]
    public void UnusableLegacyConfigurationDoesNotSelectLegacyData(string contents)
    {
        var settingsPath = Path.Combine(LegacyDirectory, "AudioRoute", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        File.WriteAllText(settingsPath, contents);

        var paths = Resolve();

        Assert.Equal(Path.Combine(LocalApplicationDataDirectory, "AUTO FOLLOW"), paths.RootDirectory);
    }

    [Theory]
    [InlineData("[Installation]\nSchemaVersion=1\nDataDirectory=relative-data\n")]
    [InlineData("[Installation]\nSchemaVersion=1\nDataDirectory=C:relative-data\n")]
    [InlineData("[Installation]\nSchemaVersion=1\nDataDirectory=\\relative-data\n")]
    [InlineData("[Installation]\nSchemaVersion=1\nDataDirectory=C:\\bad?path\n")]
    [InlineData("[Installation]\nSchemaVersion=1\nDataDirectory=C:\\bad:path\n")]
    [InlineData("[Installation]\nSchemaVersion=1\nDataDirectory=\n")]
    [InlineData("[Installation]\nSchemaVersion=1\n")]
    [InlineData("[Installation]\nSchemaVersion=2\nDataDirectory=C:\\data\n")]
    [InlineData("[Installation]\nDataDirectory=C:\\data\n")]
    [InlineData("[Installation]\nSchemaVersion=1\nDataDirectory=C:\\one\nDataDirectory=C:\\two\n")]
    [InlineData("not an installation marker")]
    public void InvalidInstallationMarkerReportsItsPathInsteadOfFallingBack(string contents)
    {
        WriteMarker(BaseDirectory, contents);
        WriteJson(Path.Combine(LegacyDirectory, "AudioRoute", "settings.json"));

        var exception = Assert.Throws<InvalidDataException>(() => Resolve());

        Assert.Contains(Path.Combine(BaseDirectory, "autofollow-install.ini"), exception.Message);
        Assert.False(Directory.Exists(LocalApplicationDataDirectory));
    }

    [Fact]
    public void InvalidProgramMarkerDoesNotFallBackToValidParentMarker()
    {
        var mediaBarDirectory = Path.Combine(BaseDirectory, "MediaBar");
        WriteMarker(BaseDirectory, "[Installation]\nSchemaVersion=1\nDataDirectory=C:\\data\n");
        WriteMarker(mediaBarDirectory, "[Installation]\nSchemaVersion=1\nDataDirectory=relative\n");

        var exception = Assert.Throws<InvalidDataException>(() =>
            DeploymentPaths.Resolve(mediaBarDirectory, LocalApplicationDataDirectory, LegacyDirectory));

        Assert.Contains(Path.Combine(mediaBarDirectory, "autofollow-install.ini"), exception.Message);
    }

    private DeploymentPathSettings Resolve() =>
        DeploymentPaths.Resolve(BaseDirectory, LocalApplicationDataDirectory, LegacyDirectory);

    private static void WriteMarker(string directory, string contents, bool includeBom = false, string fileName = "autofollow-install.ini")
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, fileName), contents, new UTF8Encoding(includeBom));
    }

    private static void WriteJson(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{}");
    }

    public void Dispose()
    {
        if (Directory.Exists(_temporaryDirectory))
        {
            Directory.Delete(_temporaryDirectory, recursive: true);
        }
    }
}
