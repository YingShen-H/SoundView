using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AFMedia.Components.BuiltIn;
using AFMedia.Controls;
using AFMedia.Layout.Editing;
using AFMedia.Layout.Models;
using AFMedia.Layout.Widgets;
using AFMedia.LayoutEditor.Wpf.Preview;
using AFMedia.LayoutEditor.Wpf.ViewModels;
using AFMedia.LayoutEditor.Wpf.Views;
using AFMedia.Services;
using AFMedia.Settings;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class LayoutEditorResizeInteractionTests
{
    [STATestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public void TrailingContainerKeepsResizedGeometryWhenSwitchingPreviewGroups(int initialState)
    {
        var oldRoot = ConfigurationDataPathService.RootDirectory;
        var oldMigration = ConfigurationDataPathService.AllowLegacyMigration;
        var oldLocal = ConfigurationDataPathService.UseLocalSettings;
        var directory = Directory.CreateTempSubdirectory("af-media-switch-resize-");
        _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        try
        {
            ConfigurationDataPathService.Configure(directory.FullName, false, true);
            var registry = new BuiltInComponentRegistry();
            var coordinator = new SettingsCoordinator();
            var window = new SettingsWindow(coordinator, new SettingsWindowViewModel(), registry,
                new Schema5ComponentSettingsMapper(registry))
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000,
                ShowInTaskbar = false
            };
            try
            {
                window.Show();
                var navigation = (ListBox)window.FindName("NavigationList");
                navigation.SelectedItem = navigation.Items.OfType<ListBoxItem>().Single(item => Equals(item.Tag, "LayoutEditor"));
                Pump();
                Switch(initialState);
                var treeView = Descendants(window).OfType<LayoutTreeView>().Single();
                var tree = (TreeView)treeView.Content;
                var model = (LayoutEditorViewModel)treeView.DataContext;
                var entry = model.Roots.Single(item => item.InstanceId == "always-trailing");
                ((TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(entry)).IsSelected = true;
                Pump();
                var before = coordinator.Current.Layout.Horizontal.Containers.Single(item => item.InstanceId == "always-trailing").GridBounds!;
                var surface = Descendants(window).OfType<ComponentLayoutSurface>().First();
                var cell = coordinator.Current.Layout.Horizontal.Grid.CellSizeDip;
                typeof(SettingsWindow).GetMethod("LayoutPreviewSurface_OnResizeRequested", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window, [surface, new LayoutDesignResizeEventArgs("always-trailing", LayoutDesignResizeHandle.BottomRight, 4 * cell, 3 * cell)]);
                Pump();
                typeof(SettingsWindow).GetMethod("LayoutPreviewSurface_OnResizeCompleted", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window, [surface, EventArgs.Empty]);
                Pump();
                var expected = before with { Width = before.Width + 4, Height = before.Height + 3 };
                Assert.AreEqual(expected, coordinator.Current.Layout.Horizontal.Containers.Single(item => item.InstanceId == "always-trailing").GridBounds);
                CheckVisibleFrame();
                surface = Descendants(window).OfType<ComponentLayoutSurface>().First();
                typeof(SettingsWindow).GetMethod("LayoutPreviewSurface_OnResizeRequested", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window, [surface, new LayoutDesignResizeEventArgs("always-trailing", LayoutDesignResizeHandle.BottomRight, 2 * cell, cell)]);
                Pump();
                typeof(SettingsWindow).GetMethod("LayoutPreviewSurface_OnResizeCompleted", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window, [surface, EventArgs.Empty]);
                Pump();
                expected = expected with { Width = expected.Width + 2, Height = expected.Height + 1 };
                CheckVisibleFrame();
                foreach (var state in new[] { (initialState + 1) % 3, (initialState + 2) % 3, initialState })
                {
                    Switch(state);
                    CheckVisibleFrame();
                }

                void CheckVisibleFrame()
                {
                    var current = Descendants(window).OfType<ComponentLayoutSurface>().First();
                    var canvas = (Canvas)current.Children[0];
                    var index = coordinator.Current.Layout.Horizontal.Containers.ToList().FindIndex(item => item.InstanceId == "always-trailing");
                    var frame = (FrameworkElement)canvas.Children[index];
                    Assert.AreEqual((double)(expected.Width * cell), frame.ActualWidth, 0.01);
                    Assert.AreEqual((double)(expected.Height * cell), frame.ActualHeight, 0.01);
                    for (DependencyObject? parent = VisualTreeHelper.GetParent(frame); parent is not null; parent = VisualTreeHelper.GetParent(parent))
                    {
                        if (parent is not FrameworkElement { ClipToBounds: true } clip) continue;
                        var bounds = frame.TransformToAncestor(clip).TransformBounds(new Rect(1, 1, frame.ActualWidth - 2, frame.ActualHeight - 2));
                        Assert.IsTrue(bounds.Right <= clip.ActualWidth + 1 && bounds.Bottom <= clip.ActualHeight + 1,
                            $"切换状态后右侧容器应完整可见；{clip.GetType().Name}: frame={bounds}, clip={clip.ActualWidth}x{clip.ActualHeight}");
                    }
                }
                void Switch(int state)
                {
                    var field = new[] { "_previewLeaveButton", "_previewNearButton", "_previewTriggeredButton" }[state];
                    ((Button)typeof(SettingsWindow).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!
                        .GetValue(window)!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump();
                }
                void Pump()
                {
                    window.UpdateLayout();
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    window.UpdateLayout();
                }
            }
            finally { window.Close(); }
        }
        finally
        {
            ConfigurationDataPathService.Configure(oldRoot, oldMigration, oldLocal);
            directory.Delete(true);
        }
    }

    [STATestMethod]
    public void RepeatedContainerResizesKeepSelectionAndHitTestableHandlesAfterCommit()
    {
        var oldRoot = ConfigurationDataPathService.RootDirectory;
        var oldMigration = ConfigurationDataPathService.AllowLegacyMigration;
        var oldLocal = ConfigurationDataPathService.UseLocalSettings;
        var directory = Directory.CreateTempSubdirectory("af-media-resize-");
        var nativeInput = Environment.GetEnvironmentVariable("AF_MEDIA_NATIVE_RESIZE_TEST") == "1";
        Native.GetCursorPos(out var originalCursor);
        _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        try
        {
            ConfigurationDataPathService.Configure(directory.FullName, false, true);
            var registry = new BuiltInComponentRegistry();
            var coordinator = new SettingsCoordinator();
            var window = new SettingsWindow(coordinator, new SettingsWindowViewModel(), registry,
                new Schema5ComponentSettingsMapper(registry))
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000,
                ShowInTaskbar = false
            };
            try
            {
                if (nativeInput)
                {
                    window.Left = SystemParameters.WorkArea.Left + 20;
                    window.Top = SystemParameters.WorkArea.Top + 20;
                    window.Topmost = true;
                }
                window.Show();
                if (nativeInput) window.Activate();
                var navigation = (ListBox)window.FindName("NavigationList");
                navigation.SelectedItem = navigation.Items.OfType<ListBoxItem>()
                    .Single(item => Equals(item.Tag, "LayoutEditor"));
                Pump();
                var request = typeof(SettingsWindow).GetMethod("LayoutPreviewSurface_OnResizeRequested",
                    BindingFlags.Instance | BindingFlags.NonPublic)!;
                var complete = typeof(SettingsWindow).GetMethod("LayoutPreviewSurface_OnResizeCompleted",
                    BindingFlags.Instance | BindingFlags.NonPublic)!;
                foreach (var id in new[] { "always-leading", "media-interaction",
                             "media-interaction::slot::secondary", "media-interaction::slot::triggered", "always-trailing" })
                {
                    var treeView = Descendants(window).OfType<LayoutTreeView>().Single();
                    var model = (LayoutEditorViewModel)treeView.DataContext;
                    var tree = (TreeView)treeView.Content;
                    var node = model.Roots.Single(item => item.InstanceId == id);
                    ((TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(node)).IsSelected = true;
                    Pump();
                    foreach (var delta in new[] { 2, -2, 3, -3 })
                    {
                        var before = Bounds(id);
                        var surface = Descendants(window).OfType<ComponentLayoutSurface>().First();
                        var observed = new List<string>();
                        surface.DesignResizeRequested += (_, args) =>
                        {
                            Native.GetCursorPos(out var cursor);
                            observed.Add($"{args.HorizontalDeltaDip:F2}@{cursor.X}");
                        };
                        if (nativeInput)
                        {
                            var thumb = Descendants(window).OfType<Thumb>().Single(thumb => thumb.IsVisible &&
                                thumb.Width == 4 && thumb.HorizontalAlignment == HorizontalAlignment.Right &&
                                thumb.VerticalAlignment == VerticalAlignment.Center);
                            var previous = thumb.PointToScreen(new Point(2, 2));
                            var stable = 0;
                            for (var wait = 0; wait < 24 && stable < 4; wait++)
                            {
                                WaitForInput();
                                var current = thumb.PointToScreen(new Point(2, 2));
                                stable = current == previous ? stable + 1 : 0;
                                previous = current;
                            }
                            var start = thumb.PointToScreen(new Point(2, 2));
                            var scale = ComponentLayoutSurface.GetDesignScreenScale(thumb).X;
                            Native.SetCursorPos((int)Math.Round(start.X), (int)Math.Round(start.Y));
                            WaitForInput();
                            Native.mouse_event(2, 0, 0, 0, UIntPtr.Zero);
                            try
                            {
                                WaitForInput();
                                Assert.AreSame(thumb, Mouse.Captured, $"{id} 鼠标按下必须捕获到缩放手柄。" +
                                    $" Active={window.IsActive}; Over={Mouse.DirectlyOver}; Captured={Mouse.Captured}; Start={start}");
                                var distance = delta * coordinator.Current.Layout.Horizontal.Grid.CellSizeDip * scale;
                                for (var step = 1; step <= 5; step++)
                                {
                                    Native.SetCursorPos((int)Math.Round(start.X + distance * step / 5), (int)Math.Round(start.Y));
                                    WaitForInput();
                                }
                            }
                            finally { Native.mouse_event(4, 0, 0, 0, UIntPtr.Zero); }
                            WaitForInput();
                        }
                        else
                        {
                            request.Invoke(window, [surface, new LayoutDesignResizeEventArgs(id, LayoutDesignResizeHandle.Right,
                                delta * coordinator.Current.Layout.Horizontal.Grid.CellSizeDip, 0)]);
                            Pump();
                            complete.Invoke(window, [surface, EventArgs.Empty]);
                        }
                        Pump();
                        Assert.AreEqual(before.Width + delta, Bounds(id).Width, $"{id} 连续缩放 {delta} 格应生效。Deltas={string.Join(",", observed)}");
                        var reloaded = LayoutSettingsService.Load(coordinator.Current.Window, coordinator.Current.Metrics);
                        Assert.AreEqual(JsonSerializer.Serialize(coordinator.Current.Layout.Horizontal),
                            JsonSerializer.Serialize(reloaded.Horizontal), "保存再读取不能丢失容器或独立内容的尺寸。");
                        coordinator.UpdateLayout(reloaded);
                        Pump();
                        var handles = Descendants(window).OfType<Thumb>()
                            .Where(thumb => thumb.IsVisible && thumb.Width == 4 && thumb.Height == 4).ToArray();
                        Assert.HasCount(8, handles, $"{id} 提交缩放后必须保留手柄供下一次拖动。");
                        foreach (var handle in handles)
                        {
                            var position = handle.TranslatePoint(new Point(2, 2), window);
                            var hit = window.InputHitTest(position) as DependencyObject;
                            while (hit is not null && hit != handle) hit = VisualTreeHelper.GetParent(hit);
                            Assert.AreSame(handle, hit, $"{id} 的 {handle.Cursor} 手柄不能被内容或相邻容器挡住。");
                        }
                    }
                }

                LayoutGridRect Bounds(string id)
                {
                    var profile = coordinator.Current.Layout.Horizontal;
                    if (LayoutSlotGeometry.TryParseSelectionId(id, out var ownerId, out var kind))
                    {
                        var owner = profile.Containers.Single(item => item.InstanceId == ownerId);
                        return owner.GetSlot(kind).ResolveBounds(owner.GridBounds!);
                    }
                    return profile.Containers.Single(item => item.InstanceId == id).GridBounds!;
                }
                void Pump()
                {
                    window.UpdateLayout();
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    window.UpdateLayout();
                }
                void WaitForInput()
                {
                    Thread.Sleep(25);
                    Pump();
                }
            }
            finally { window.Close(); }
        }
        finally
        {
            ConfigurationDataPathService.Configure(oldRoot, oldMigration, oldLocal);
            directory.Delete(true);
            if (nativeInput) Native.SetCursorPos(originalCursor.X, originalCursor.Y);
        }
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct POINT { public int X; public int Y; }
        [DllImport("user32.dll")] internal static extern bool GetCursorPos(out POINT point);
        [DllImport("user32.dll")] internal static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] internal static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
}
