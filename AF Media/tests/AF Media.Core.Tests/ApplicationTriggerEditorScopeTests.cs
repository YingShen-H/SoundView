using AFMedia.Layout.Editing;
using AFMedia.Settings;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class ApplicationTriggerEditorScopeTests
{
    [TestMethod]
    public void ApplicationTriggerEditorIsExclusiveToTriggeredContentSlot()
    {
        Assert.IsTrue(SettingsWindow.ShouldShowApplicationTriggerProperties(LayoutSlotKind.Triggered));
        Assert.IsFalse(SettingsWindow.ShouldShowApplicationTriggerProperties(LayoutSlotKind.Primary));
        Assert.IsFalse(SettingsWindow.ShouldShowApplicationTriggerProperties(LayoutSlotKind.Secondary));
    }
}
