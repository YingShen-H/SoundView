using AFMedia.Settings;

namespace AFMedia.Tests;

[TestClass]
public sealed class SettingsWindowBackdropMessageTests
{
    [TestMethod]
    public void SystemMaterialChangesRequestBackdropRefresh()
    {
        Assert.IsTrue(SettingsWindowBackdropMessage.RequiresRefresh(0x031E));
        Assert.IsTrue(SettingsWindowBackdropMessage.RequiresRefresh(0x001A));
        Assert.IsTrue(SettingsWindowBackdropMessage.RequiresRefresh(0x031A));
    }

    [TestMethod]
    public void FocusChangesDoNotRequestBackdropRefresh()
    {
        Assert.IsFalse(SettingsWindowBackdropMessage.RequiresRefresh(0x0006));
        Assert.IsFalse(SettingsWindowBackdropMessage.RequiresRefresh(0x0086));
    }
}
