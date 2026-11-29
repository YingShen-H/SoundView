using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using AFMedia.Layout.Defaults;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class LayoutPreviewConfigurationServiceTests
{
    [TestMethod]
    public void LoadFile_NormalizesNamesAndKeepsLatestCaseInsensitiveEntry()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"AFMediaBar-{Guid.NewGuid():N}");
        var path = Path.Combine(directory, "preview-configurations.json");
        Directory.CreateDirectory(directory);

        var layout = LayoutDefaultTemplates.LoadDocument();
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        var json = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            configurations = new[]
            {
                new LayoutPreviewConfiguration("  Desktop  ", DateTimeOffset.UnixEpoch, layout),
                new LayoutPreviewConfiguration("desktop", DateTimeOffset.UnixEpoch.AddHours(1), layout)
            }
        }, options);

        try
        {
            File.WriteAllText(path, json);

            var configurations = LayoutPreviewConfigurationService.LoadFile(path);

            Assert.HasCount(1, configurations);
            Assert.AreEqual("desktop", configurations[0].Name);
            Assert.AreEqual(DateTimeOffset.UnixEpoch.AddHours(1), configurations[0].UpdatedAt);
            Assert.AreEqual(LayoutDocument.CurrentSchemaVersion, configurations[0].Layout.SchemaVersion);
            Assert.IsNull(LayoutPreviewConfigurationService.LoadStateFile(path).ActiveConfigurationName);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void SaveFile_RestoresActiveNameAndExplicitlyClearsIt()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"AFMediaBar-{Guid.NewGuid():N}");
        var path = Path.Combine(directory, "preview-configurations.json");
        var configuration = new LayoutPreviewConfiguration(
            "日常",
            DateTimeOffset.UnixEpoch,
            LayoutDefaultTemplates.LoadDocument());

        try
        {
            LayoutPreviewConfigurationService.SaveFile(path, [configuration], " 日常 ");

            var selected = LayoutPreviewConfigurationService.LoadStateFile(path);
            Assert.HasCount(1, selected.Configurations);
            Assert.AreEqual("日常", selected.ActiveConfigurationName);

            LayoutPreviewConfigurationService.SaveFile(path, [configuration], string.Empty);

            var cleared = LayoutPreviewConfigurationService.LoadStateFile(path);
            Assert.AreEqual(string.Empty, cleared.ActiveConfigurationName);
            Assert.HasCount(1, cleared.Configurations);

            LayoutPreviewConfigurationService.SaveFile(path, [configuration], "已删除");
            Assert.AreEqual(
                string.Empty,
                LayoutPreviewConfigurationService.LoadStateFile(path).ActiveConfigurationName);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [TestMethod]
    public void ResolveInitialActiveName_UsesSavedNameThenLegacyFallback()
    {
        var original = LayoutDefaultTemplates.LoadDocument();
        var edited = original with
        {
            Horizontal = original.Horizontal with
            {
                Surface = original.Horizontal.Surface with
                {
                    GapDip = original.Horizontal.Surface.GapDip + 1
                }
            }
        };
        var daily = new LayoutPreviewConfiguration("日常", DateTimeOffset.UnixEpoch, original);
        var gaming = new LayoutPreviewConfiguration("游戏", DateTimeOffset.UnixEpoch, edited);

        Assert.AreEqual(
            "日常",
            LayoutPreviewConfigurationService.ResolveInitialActiveName(
                new LayoutPreviewConfigurationState([daily], null),
                edited));
        Assert.AreEqual(
            "游戏",
            LayoutPreviewConfigurationService.ResolveInitialActiveName(
                new LayoutPreviewConfigurationState([daily, gaming], null),
                edited));
        Assert.AreEqual(
            "日常",
            LayoutPreviewConfigurationService.ResolveInitialActiveName(
                new LayoutPreviewConfigurationState([daily, gaming], "日常"),
                edited));
        Assert.AreEqual("日常", LayoutPreviewConfigurationService.ResolveInitialActiveName(
            new LayoutPreviewConfigurationState([daily, gaming], string.Empty),
            original));
    }

}
