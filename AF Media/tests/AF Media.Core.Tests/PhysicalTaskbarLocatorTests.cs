using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class PhysicalTaskbarLocatorTests
{
    [TestMethod]
    public void ExactMonitorHandleWinsOverPrimaryTaskbarEnumerationOrder()
    {
        nint primaryTaskbar = 41;
        nint secondaryTaskbar = 63;
        nint primaryMonitor = 100;
        nint targetMonitor = 304;

        var taskbar = TaskbarLocator.FindTaskbarForMonitor(targetMonitor, [primaryTaskbar, secondaryTaskbar],
            hwnd => hwnd == primaryTaskbar ? primaryMonitor : targetMonitor);

        Assert.AreEqual(secondaryTaskbar, taskbar);
    }

    [TestMethod]
    public void TargetWithoutTaskbarReturnsNoHandleEvenWhenPrimaryTaskbarExists()
    {
        nint primaryTaskbar = 41;
        nint primaryMonitor = 100;
        nint targetMonitor = 304;

        Assert.AreEqual(nint.Zero, TaskbarLocator.FindTaskbarForMonitor(targetMonitor, [primaryTaskbar], _ => primaryMonitor));
    }

    [TestMethod]
    public void MissingDisplayDeviceNameCannotSelectAPrimaryTaskbar()
    {
        Assert.AreEqual(nint.Zero, TaskbarLocator.FindTaskbarHwnd((string?)null));
        Assert.AreEqual(nint.Zero, TaskbarLocator.FindTaskbarHwnd(""));
        Assert.IsFalse(TaskbarLocator.TryGetMonitor(" ", out var monitor, out _));
        Assert.AreEqual(nint.Zero, monitor);
    }

    [TestMethod]
    public void UnknownDeviceNameReturnsNoTaskbarOrEdge()
    {
        const string unknownDeviceName = @"\\.\DISPLAY-AFMEDIA-UNKNOWN";

        Assert.AreEqual(nint.Zero, TaskbarLocator.FindMonitorHandle(unknownDeviceName));
        Assert.AreEqual(nint.Zero, TaskbarLocator.FindTaskbarHwnd(unknownDeviceName));
        Assert.IsNull(TaskbarEdgeService.TryResolveCurrent(unknownDeviceName));
        Assert.IsNull(TaskbarEdgeService.TryResolveCurrentVerticalLayout(unknownDeviceName));
    }
}
