using System.IO;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class LayoutPreviewConfigurationDialogStyleTests
{
    [TestMethod]
    public void SaveConfigurationDialogUsesThemeSurfaceAndRoundedControls()
    {
        var repositoryDirectory = FindRepositoryDirectory();
        var source = File.ReadAllText(Path.Combine(
            repositoryDirectory,
            "src",
            "AF Media",
            "Settings",
            "SettingsWindow.Layout.cs"));

        StringAssert.Contains(source, "MenuBackgroundBrush");
        StringAssert.Contains(source, "SettingsActionButtonStyle");
        StringAssert.Contains(source, "inputFrame");
        StringAssert.Contains(source, "BorderThickness = new Thickness(0)");
        StringAssert.Contains(source, "CornerRadius = new CornerRadius(12)");
    }

    private static string FindRepositoryDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AF Media.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException(
            "Could not locate AF Media.slnx from the test output directory.");
    }
}
