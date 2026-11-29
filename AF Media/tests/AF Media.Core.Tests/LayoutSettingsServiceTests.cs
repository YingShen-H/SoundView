using System.IO;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class LayoutSettingsServiceTests
{
    [TestMethod]
    public void WriteLayoutFile_WhenAtomicReplaceFails_PreservesBackupAndOverwritesDestination()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"AFMediaBar-{Guid.NewGuid():N}");
        var path = Path.Combine(directory, "layout.json");
        Directory.CreateDirectory(directory);
        File.WriteAllText(path, "old-layout");

        try
        {
            LayoutSettingsService.WriteLayoutFile(
                path,
                "new-layout",
                (_, _, _) => throw new IOException("Simulated replace failure."));

            Assert.AreEqual("new-layout", File.ReadAllText(path));
            Assert.AreEqual("old-layout", File.ReadAllText(Path.Combine(directory, "layout.json.bak")));
            Assert.IsEmpty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
