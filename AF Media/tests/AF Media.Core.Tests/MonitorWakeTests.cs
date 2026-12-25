using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AFMedia.Interop;
using AFMedia.Services;
using SoundView.Core.Models;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class MonitorWakeTests
{
    [STATestMethod]
    public void PeripheralChangesDoNotInterruptSlowMonitorDiscoveryOrHideReadyScreen()
    {
        var previousRoot = ConfigurationDataPathService.RootDirectory;
        var root = Directory.CreateTempSubdirectory("af-monitor-wake-");
        var app = Application.Current ?? new Application();
        var resources = new ResourceDictionary
        {
            ["AppIconFontFamily"] = new FontFamily("Segoe Fluent Icons"),
            ["PlayerMenuHeaderItemStyle"] = new Style(typeof(MenuItem)),
            ["TransportButtonStyle"] = new Style(typeof(Button)),
            ["VolumeSliderStyle"] = new Style(typeof(Slider)),
            ["DevicePopupListBoxStyle"] = new Style(typeof(ListBox)),
            ["OutputDeviceListItemStyle"] = new Style(typeof(ListBoxItem))
        };
        app.Resources.MergedDictionaries.Add(resources);
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var timeout = TimeSpan.FromSeconds(10);
        var reads = 0;
        var catalog = new MonitorCatalogService(() =>
        {
            var number = Interlocked.Increment(ref reads);
            started.Set();
            if (!release.Wait(timeout)) throw new TimeoutException();
            return [new MonitorInfo($"DISPLAY{number}", "内屏", 0, 0, 1920, 1080, true)];
        });
        MainWindow? window = null;
        try
        {
            ConfigurationDataPathService.Configure(root.FullName);
            window = new MainWindow(monitorCatalog: catalog);
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var recovery = (DispatcherTimer)typeof(MainWindow).GetField("_environmentRecoveryTimer", flags)!.GetValue(window)!;
            var hook = typeof(MainWindow).GetMethod("WindowMessageHook", flags)!.CreateDelegate<System.Windows.Interop.HwndSourceHook>(window);
            var handled = false;
            var refresh = catalog.RefreshAsync();
            Assert.IsTrue(started.Wait(timeout));
            // DBT_DEVNODES_CHANGED 不包含显示器身份，外设连发时不能使正在读取的结果作废。
            for (var i = 0; i < 8; i++)
            {
                hook(0, NativeMethods.WmDeviceChange, 7, 0, ref handled);
            }
            release.Set();
            Assert.IsTrue(refresh.Wait(timeout));
            Assert.AreEqual("DISPLAY1", catalog.Current.Single().Id);
            hook(0, NativeMethods.WmDeviceChange, 7, 0, ref handled);
            Assert.IsTrue(catalog.IsReady);
            Assert.AreEqual(0L, catalog.Generation);
            Assert.IsFalse(recovery.IsEnabled);

            hook(0, NativeMethods.WmDisplayChange, 32, 0, ref handled);
            Assert.IsTrue(catalog.RefreshAsync().Wait(timeout));
            Assert.AreEqual("DISPLAY2", catalog.Current.Single().Id);
        }
        finally
        {
            release.Set();
            window?.Close();
            app.Resources.MergedDictionaries.Remove(resources);
            ConfigurationDataPathService.Configure(previousRoot);
            root.Delete(recursive: true);
        }
    }
}
