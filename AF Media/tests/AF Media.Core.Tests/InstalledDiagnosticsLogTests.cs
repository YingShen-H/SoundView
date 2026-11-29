using System.Reflection;
using System.IO;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class InstalledDiagnosticsLogTests
{
    [TestMethod]
    public void InvalidInstallationMarkerKeepsDiagnosticLoggingAvailable()
    {
        var marker = Path.Combine(AppContext.BaseDirectory, "autofollow-install.ini");
        Assert.IsFalse(File.Exists(marker), "A test must not overwrite an existing installation marker.");
        try
        {
            File.WriteAllText(marker, "[Installation]\nSchemaVersion=1\nDataDirectory=relative-data\n");
            var resolveLogDirectory = typeof(DiagnosticsLogService).GetMethod(
                "GetDefaultLogDirectory", BindingFlags.NonPublic | BindingFlags.Static)!;

            var result = (string)resolveLogDirectory.Invoke(null, null)!;

            Assert.AreEqual(Path.Combine(AppContext.BaseDirectory, "logs"), result);
        }
        finally
        {
            File.Delete(marker);
        }
    }
}
