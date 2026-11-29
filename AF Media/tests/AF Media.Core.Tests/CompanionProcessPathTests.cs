using System.IO;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class CompanionProcessPathTests
{
    [TestMethod]
    [DataRow("Temperature", "AF Media.TemperatureHelper.exe", false)]
    [DataRow("Permission", "AF Media.PermissionHelper.exe", false)]
    [DataRow("PresentMon", "PresentMon.exe", true)]
    public void PublishedCompanionsPreferSoundViewHostAndKeepStandaloneFallback(
        string role, string legacyFileName, bool optional)
    {
        var directory = Path.Combine(Path.GetTempPath(), "AFMediaProcessPathTests", Guid.NewGuid().ToString("N"));
        var publishedHost = Path.Combine(directory, "Helpers", role, "SoundView.exe");
        var standaloneHost = Path.Combine(directory, legacyFileName);
        Directory.CreateDirectory(Path.GetDirectoryName(publishedHost)!);
        try
        {
            File.WriteAllText(publishedHost, "published host");
            File.WriteAllText(standaloneHost, "standalone host");

            Assert.AreEqual(publishedHost, ResolvePath(role, directory));
            File.Delete(publishedHost);
            Assert.AreEqual(standaloneHost, ResolvePath(role, directory));
            File.Delete(standaloneHost);
            Assert.AreEqual(optional ? null : standaloneHost, ResolvePath(role, directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    [DataRow("SoundView")]
    [DataRow("soundview")]
    [DataRow("AF Media")]
    [DataRow("AUTO FOLLOW")]
    public void FrameRateCollectionSkipsEveryProductHostName(string processName)
    {
        Assert.IsTrue(PresentMonFpsService.IsIgnoredProcessName(processName));
    }

    [TestMethod]
    public void FrameRateCollectionStillAcceptsOtherApplicationNames()
    {
        Assert.IsFalse(PresentMonFpsService.IsIgnoredProcessName("game"));
    }

    private static string? ResolvePath(string role, string directory) => role switch
    {
        "Temperature" => HardwareTemperatureService.ResolveHelperPath(directory),
        "Permission" => PresentMonPermissionService.ResolveHelperPath(directory),
        "PresentMon" => PresentMonFpsService.ResolvePresentMonPath(directory),
        _ => throw new ArgumentException("Unknown companion role.", nameof(role))
    };
}
