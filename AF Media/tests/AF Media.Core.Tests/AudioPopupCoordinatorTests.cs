using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using AFMedia.Models;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class AudioPopupCoordinatorTests
{
    [STATestMethod]
    public void VolumeTimeoutKeepsCapturedSliderOpenAndRetriesAfterRelease()
    {
        _ = Application.Current ?? new Application();
        var sliderHost = new Border { Width = 40, Height = 120 };
        var volume = CreateVolumePopup(sliderHost);
        using var coordinator = CreateCoordinator(volume);
        try
        {
            volume.IsOpen = true;
            Assert.IsTrue(sliderHost.CaptureMouse(), "The test requires real WPF mouse capture.");
            Assert.IsTrue(sliderHost.IsMouseCaptureWithin);
            coordinator.StartVolumeInteractionClose();

            Tick(coordinator);

            Assert.IsTrue(volume.IsOpen, "A held slider must survive the idle timeout.");
            Assert.IsTrue(coordinator.IsVolumeClosePending, "Retry closing after interaction finishes.");
            sliderHost.ReleaseMouseCapture();
            Assert.IsFalse(sliderHost.IsMouseOver);

            Tick(coordinator);

            Assert.IsFalse(volume.IsOpen);
            Assert.IsFalse(coordinator.IsVolumeClosePending);
        }
        finally
        {
            sliderHost.ReleaseMouseCapture();
            volume.IsOpen = false;
        }
    }

    [STATestMethod]
    public void VolumeTimeoutStillClosesIdleControlAndCompactStatus()
    {
        _ = Application.Current ?? new Application();
        var volume = CreateVolumePopup(new Border { Width = 40, Height = 120 });
        var status = CreateVolumePopup(new Border { Width = 40, Height = 30 });
        var closeCount = 0;
        using var coordinator = new AudioPopupCoordinator(new Popup(), new Popup(),
            volume, status, Dispatcher.CurrentDispatcher, () => closeCount++);
        try
        {
            volume.IsOpen = true;
            status.IsOpen = true;
            Assert.IsFalse(volume.Child.IsMouseOver);
            coordinator.StartVolumeInteractionClose();

            Tick(coordinator);

            Assert.IsFalse(volume.IsOpen);
            Assert.IsFalse(status.IsOpen);
            Assert.IsFalse(coordinator.IsVolumeClosePending);
            Assert.AreEqual(1, closeCount);
        }
        finally
        {
            volume.IsOpen = false;
            status.IsOpen = false;
        }
    }


    [STATestMethod]
    public void CoordinatorTracksAndTargetsInputDevicePopups()
    {
        _ = Application.Current ?? new Application();
        var input = CreateVolumePopup(new Border { Width = 40, Height = 80 });
        var inputStatus = CreateVolumePopup(new Border { Width = 40, Height = 30 });
        var target = new Border();
        using var coordinator = new AudioPopupCoordinator(
            new Popup(),
            new Popup(),
            new Popup(),
            new Popup(),
            Dispatcher.CurrentDispatcher,
            () => { },
            input,
            inputStatus);
        try
        {
            coordinator.SetPlacementTarget(MediaCommandKind.SelectInputDevice, target);
            coordinator.SetPlacement(PlacementMode.Top, 0, -7);
            input.IsOpen = true;
            inputStatus.IsOpen = true;

            Assert.AreSame(target, input.PlacementTarget);
            Assert.AreSame(target, inputStatus.PlacementTarget);
            Assert.AreEqual(PlacementMode.Top, input.Placement);
            Assert.AreEqual(-7d, inputStatus.VerticalOffset);
            Assert.IsTrue(coordinator.IsInputDeviceOpen);
            Assert.IsTrue(coordinator.IsInputDeviceStatusOpen);
            Assert.IsTrue(coordinator.IsAnyPrimaryOpen);

            coordinator.CloseInputDevicePopups();

            Assert.IsFalse(input.IsOpen);
            Assert.IsFalse(inputStatus.IsOpen);
            Assert.IsFalse(coordinator.IsAnyPrimaryOpen);
        }
        finally
        {
            input.IsOpen = false;
            inputStatus.IsOpen = false;
        }
    }

    private static Popup CreateVolumePopup(UIElement child) => new()
    {
        Child = child,
        StaysOpen = true,
        Placement = PlacementMode.AbsolutePoint,
        HorizontalOffset = 200,
        VerticalOffset = 200
    };

    private static AudioPopupCoordinator CreateCoordinator(Popup volume) =>
        new(new Popup(), new Popup(), volume, new Popup(), Dispatcher.CurrentDispatcher, () => { });

    // Invoke the timer boundary directly so the assertion is independent of
    // elapsed wall time, while capture and popup state remain real WPF objects.
    private static void Tick(AudioPopupCoordinator coordinator) =>
        typeof(AudioPopupCoordinator).GetMethod("OnVolumeCloseTimerTick",
            BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(coordinator, [null, EventArgs.Empty]);
}
