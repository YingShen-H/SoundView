using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AFMedia.Components.Abstractions;
using AFMedia.Components.BuiltIn;
using AFMedia.Components.Plugins;
using AFMedia.Controls;
using AFMedia.Layout.Editing;
using AFMedia.Layout.Defaults;
using AFMedia.Layout.Models;
using AFMedia.Layout.Widgets;
using AFMedia.LayoutEditor.Wpf.ViewModels;
using AFMedia.LayoutEditor.Wpf.Views;
using AFMedia.Services;
using AFMedia.Settings;

namespace AFMedia.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class LayoutEditorContentFramesTests
{
    [STATestMethod]
    public async Task CancellingIgnoredDevicePermanentRemovalLeavesAllPersistedDataUntouched()
    {
        var originalRoot = ConfigurationDataPathService.RootDirectory;
        var root = Directory.CreateTempSubdirectory("af-media-ignore-delete-cancel-");
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var language = new ResourceDictionary
        {
            Source = new Uri("/AF Media;component/Resources/Languages/zh-CN.xaml", UriKind.Relative)
        };
        app.Resources.MergedDictionaries.Add(language);
        try
        {
            ConfigurationDataPathService.Configure(root.FullName);
            var device = new AFMedia.Models.WirelessDeviceBatteryInfo("mouse:cancel", "Mouse To Keep", "USB", "mouse", 40,
                null, null, false, false, false, true);
            var other = device with { Key = "mouse:other", Name = "Other Mouse" };
            var preferences = new AFMedia.Models.WirelessDeviceUserPreferences("Keep me", 22, IconKind: "keyboard", ShowInPalette: true);
            var settingsPath = ConfigurationDataPathService.WirelessBatterySettingsFilePath;
            var pluginRoot = ConfigurationDataPathService.PluginsDirectory;
            Directory.CreateDirectory(pluginRoot);
            File.WriteAllText(settingsPath, JsonSerializer.Serialize(new AFMedia.Models.WirelessBatteryPluginSettings(
                DevicePreferences: new Dictionary<string, AFMedia.Models.WirelessDeviceUserPreferences> { [device.Key] = preferences },
                IgnoredDevices: new Dictionary<string, AFMedia.Models.IgnoredWirelessDevice>
                { [device.Key] = new(device.Name, device.Via, device.Kind) })));
            var bytesBefore = File.ReadAllBytes(settingsPath);
            var catalog = new PluginCatalogService(() => Path.Combine(root.FullName, "plugins"), () => Path.Combine(root.FullName, "plugins-state.json"));
            using var service = new WirelessBatteryPluginService(catalog, () => settingsPath, _ => Task.FromResult(true));
            typeof(WirelessBatteryPluginService).GetField("_snapshot", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .SetValue(service, new AFMedia.Models.WirelessDeviceBatterySnapshot(1, [device, other], true, true, true));
            var registry = AFMedia.Components.CompositeComponentRegistry.CreateDefault();
            var coordinator = new SettingsCoordinator();
            var activeTarget = new LayoutWidgetElement("active-target", true, LayoutGeometry.Auto, ComponentTypeIds.WirelessBattery,
                new WirelessBatteryWidgetSettings(WirelessBatteryMatchMode.SpecificDevice, WirelessDeviceCategory.Mouse, device.Key, device.Name));
            var activeNeighbor = new LayoutWidgetElement("active-neighbor", true, LayoutGeometry.Auto, ComponentTypeIds.WirelessBattery,
                new WirelessBatteryWidgetSettings(WirelessBatteryMatchMode.SpecificDevice, WirelessDeviceCategory.Mouse, other.Key, other.Name));
            var activeContainer = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.Static) with
            { PrimarySlot = new LayoutSlot("active", [activeTarget, activeNeighbor]) };
            var backupContainer = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.Static) with
            { PrimarySlot = new LayoutSlot("backup", [activeTarget]) };
            coordinator.UpdateLayout(LayoutDefaultTemplates.LoadDocument() with
            { Horizontal = LayoutDefaultTemplates.LoadDocument().Horizontal with { Containers = [activeContainer] } });
            var layoutPath = ConfigurationDataPathService.LayoutFilePath;
            var backupPath = layoutPath + ".bak";
            var previousBackup = "<previous-user-backup>";
            File.WriteAllText(backupPath, previousBackup);
            var activeBefore = File.ReadAllBytes(layoutPath);
            var savedLayouts = new[]
            {
                new LayoutPreviewConfiguration("Daily", DateTimeOffset.UnixEpoch,
                    LayoutDefaultTemplates.LoadDocument() with { Horizontal = LayoutDefaultTemplates.LoadDocument().Horizontal with { Containers = [backupContainer] } }),
                new LayoutPreviewConfiguration("Other", DateTimeOffset.UnixEpoch, LayoutDefaultTemplates.LoadDocument())
            };
            LayoutPreviewConfigurationService.SaveFile(ConfigurationDataPathService.PreviewConfigurationFilePath, savedLayouts, "Daily");
            var namedPath = ConfigurationDataPathService.PreviewConfigurationFilePath;
            var namedBefore = File.ReadAllBytes(namedPath);
            var window = new SettingsWindow(coordinator, new SettingsWindowViewModel(), registry,
                new Schema5ComponentSettingsMapper(registry), pluginCatalog: catalog, wirelessBatteryPlugin: service);
            try
            {
                window.Width = 900;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = -10000;
                window.Top = -10000;
                window.ShowInTaskbar = false;
                window.Show();
                var deviceItem = service.GetIgnoredDevices().Single();
                var cancelButton = new System.Windows.Controls.Button();
                await window.ConfirmPermanentDeviceRemovalAsync(deviceItem, cancelButton,
                    () => Task.FromResult(false));
                Assert.IsTrue(cancelButton.IsEnabled, "Cancelling must re-enable the permanent-removal button.");
                CollectionAssert.AreEqual(bytesBefore, File.ReadAllBytes(settingsPath));
                CollectionAssert.AreEqual(activeBefore, File.ReadAllBytes(layoutPath));
                CollectionAssert.AreEqual(namedBefore, File.ReadAllBytes(namedPath));
                Assert.AreEqual(previousBackup, File.ReadAllText(backupPath));
                Assert.IsTrue(service.CurrentSettings.IsIgnored(device.Key));
                Assert.AreEqual(preferences, service.CurrentSettings.GetDevicePreferences(device.Key));
                Assert.AreEqual("active-target", coordinator.Current.Layout.Horizontal.Containers[0].PrimarySlot.Children[0].InstanceId);
                Assert.AreEqual("Daily", LayoutPreviewConfigurationService.LoadStateFile(namedPath).ActiveConfigurationName);
            }
            finally { window.Close(); }
        }
        finally
        {
            app.Resources.MergedDictionaries.Remove(language);
            ConfigurationDataPathService.Configure(originalRoot);
            root.Delete(recursive: true);
        }
    }

    [STATestMethod]
    public void SelectingContentEntriesSwitchesTheRealEditorPreviewAndInspector()
    {
        var originalRoot = ConfigurationDataPathService.RootDirectory;
        var root = Directory.CreateTempSubdirectory("af-media-content-frames-");
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var language = new ResourceDictionary
        {
            Source = new Uri("/AF Media;component/Resources/Languages/zh-CN.xaml", UriKind.Relative)
        };
        app.Resources.MergedDictionaries.Add(language);
        try
        {
            ConfigurationDataPathService.Configure(root.FullName);
            var registry = new BuiltInComponentRegistry();
            var coordinator = new SettingsCoordinator();
            var initialLayout = coordinator.Current.Layout;
            var window = new SettingsWindow(coordinator, new SettingsWindowViewModel(), registry,
                new Schema5ComponentSettingsMapper(registry));
            try
            {
                window.Width = 1100;
                window.Height = 820;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = -10000;
                window.Top = -10000;
                window.ShowInTaskbar = false;
                window.Show();
                var navigation = (ListBox)window.FindName("NavigationList");
                navigation.SelectedItem = navigation.Items.OfType<ListBoxItem>()
                    .Single(item => Equals(item.Tag, "LayoutEditor"));
                Layout();
                var treeView = Descendants(window).OfType<LayoutTreeView>().Single();
                var tree = (TreeView)treeView.Content;
                var model = (LayoutEditorViewModel)treeView.DataContext;
                var selectionChanges = 0;
                model.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(model.SelectedInstanceId) && ++selectionChanges > 20)
                        throw new InvalidOperationException("选择组件造成了组件与内容入口之间的重复选中。");
                };
                var stateCases = new[]
                {
                    (Id: "media-interaction::slot::triggered", Title: "触发时内容 - 应用触发条件", Index: 2),
                    (Id: "media-interaction::slot::secondary", Title: "靠近时内容", Index: 1),
                    (Id: "media-interaction", Title: "离开时内容", Index: 0)
                };
                foreach (var state in stateCases)
                {
                    selectionChanges = 0;
                    var entry = model.Roots.Single(item => item.InstanceId == state.Id);
                    tree.UpdateLayout();
                    var item = (TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(entry);
                    Assert.IsNotNull(item);
                    item.IsSelected = true;
                    Layout();
                    Assert.AreEqual(state.Id, model.SelectedInstanceId);
                    Assert.AreEqual(state.Title, ((TextBlock)window.FindName("LayoutEditorSelectionText")).Text);
                    var surface = Descendants(window).OfType<ComponentLayoutSurface>().First();
                    var host = Descendants(surface).OfType<Grid>()
                        .First(grid => grid.Children.Count == 3 && grid.Children.OfType<Grid>().Count() == 3);
                    for (var index = 0; index < 3; index++)
                    {
                        Assert.AreEqual(index == state.Index ? Visibility.Visible : Visibility.Hidden,
                            host.Children[index].Visibility, state.Title);
                    }
                    Assert.IsFalse(Descendants(tree).OfType<TextBlock>().Any(text => text.Text == "悬停切换容器"));
                    SaveCapture(window, $"content-state-{state.Index}.png");
                    if (entry.Children.FirstOrDefault(child => child.Kind == LayoutEditorNodeKind.Widget) is { } widget)
                    {
                        selectionChanges = 0;
                        var childItem = (TreeViewItem)item.ItemContainerGenerator.ContainerFromItem(widget);
                        Assert.IsNotNull(childItem);
                        childItem.IsSelected = true;
                        Layout();
                        Assert.AreEqual(widget.InstanceId, model.SelectedInstanceId, "点击子组件后不应跳回其内容框。");
                    }
                }
                Assert.AreEqual(initialLayout, coordinator.Current.Layout, "切换编辑入口不应改写布局配置。");
                selectionChanges = 0;
                var leaveEntry = model.Roots.Single(item => item.InstanceId == "media-interaction");
                ((TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(leaveEntry)).IsSelected = true;
                Layout();
                ((Button)window.FindName("LayoutRemoveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Layout();
                var before = initialLayout.Horizontal.Containers.Single(item => item.InstanceId == "media-interaction");
                var after = coordinator.Current.Layout.Horizontal.Containers.SingleOrDefault(item => item.InstanceId == "media-interaction");
                Assert.IsNotNull(after, "删除离开内容不应删除靠近/触发内容所属的内部容器。");
                Assert.HasCount(0, after.PrimarySlot.Children);
                Assert.AreEqual(JsonSerializer.Serialize(before.SecondarySlot), JsonSerializer.Serialize(after.SecondarySlot));
                Assert.AreEqual(JsonSerializer.Serialize(before.TriggeredSlot), JsonSerializer.Serialize(after.TriggeredSlot));
                CollectionAssert.AreEqual(before.ApplicationTriggers.ToArray(), after.ApplicationTriggers.ToArray());
                Assert.AreEqual(before.GridBounds, after.GridBounds);

                void Layout()
                {
                    var size = new Size(window.Width, window.Height);
                    window.Measure(size);
                    window.Arrange(new Rect(size));
                    window.UpdateLayout();
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                }
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            app.Resources.MergedDictionaries.Remove(language);
            ConfigurationDataPathService.Configure(originalRoot);
            root.Delete(recursive: true);
        }
    }

    [STATestMethod]
    public void PlacingOrEditingInLayoutEditorPreservesPaletteTabAndSupportsUndoRedo()
    {
        var originalRoot = ConfigurationDataPathService.RootDirectory;
        var root = Directory.CreateTempSubdirectory("af-media-editor-optimizations-");
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var language = new ResourceDictionary
        {
            Source = new Uri("/AF Media;component/Resources/Languages/zh-CN.xaml", UriKind.Relative)
        };
        app.Resources.MergedDictionaries.Add(language);
        try
        {
            ConfigurationDataPathService.Configure(root.FullName);
            var registry = new BuiltInComponentRegistry();
            var coordinator = new SettingsCoordinator();
            using var themeService = new SystemThemeService(app);
            LayoutPreviewConfigurationService.Save(
                [new LayoutPreviewConfiguration("日常", DateTimeOffset.UtcNow, coordinator.Current.Layout)],
                "日常");
            var window = new SettingsWindow(coordinator, new SettingsWindowViewModel(), registry,
                new Schema5ComponentSettingsMapper(registry));
            try
            {
                window.Width = 1280;
                window.Height = 860;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = -10000;
                window.Top = -10000;
                window.ShowInTaskbar = false;
                window.Show();

                var navigation = (ListBox)window.FindName("NavigationList");
                navigation.SelectedItem = navigation.Items.OfType<ListBoxItem>()
                    .Single(item => Equals(item.Tag, "LayoutEditor"));
                Layout();

                var contentHost = (FrameworkElement)window.FindName("SettingsPageContentHost");
                Assert.IsTrue(double.IsPositiveInfinity(contentHost.MaxWidth), "布局编辑器页面应解除 1000px 最大宽度限制。");

                var configCombo = (ComboBox)window.FindName("LayoutPreviewConfigurationComboBox");
                Assert.AreEqual("日常", configCombo.ToolTip, "初始加载已保存配置时不应标记为已修改。");

                var paletteView = Descendants(window).OfType<ComponentPaletteView>().Single();
                var model = (LayoutEditorViewModel)paletteView.DataContext;
                var separatorItem = model.Palette.Single(item => item.TypeId == AFMedia.Components.Abstractions.ComponentTypeIds.Separator);
                Assert.IsFalse(separatorItem.IsLong, "分隔线组件默认仅占 1 格宽度，不应作为跨行长卡片展示。");

                var originalLayout = coordinator.Current.Layout;
                var horizontal = originalLayout.Horizontal;
                var hoverContainer = horizontal.Containers.Single(item => item.InstanceId == "media-interaction");
                var demoHover = hoverContainer with
                {
                    GridBounds = new AFMedia.Layout.Models.LayoutGridRect(5, 0, 39, 5),
                    PrimarySlot = new AFMedia.Layout.Models.LayoutSlot("idle",
                    [
                        new AFMedia.Layout.Models.LayoutWidgetElement(
                            "demo-spectrum",
                            true,
                            AFMedia.Layout.Models.LayoutGeometry.Auto,
                            AFMedia.Layout.Models.BuiltInWidgetTypeIds.Spectrum,
                            new AFMedia.Layout.Models.SpectrumWidgetSettings(12, 20, 100),
                            GridBounds: new AFMedia.Layout.Models.LayoutGridRect(1, 0, 11, 5)),
                        new AFMedia.Layout.Models.LayoutWidgetElement(
                            "demo-separator",
                            true,
                            AFMedia.Layout.Models.LayoutGeometry.Auto,
                            AFMedia.Layout.Models.BuiltInWidgetTypeIds.Separator,
                            new AFMedia.Layout.Models.SeparatorWidgetSettings(1, 22),
                            GridBounds: new AFMedia.Layout.Models.LayoutGridRect(12, 0, 1, 5)),
                        new AFMedia.Layout.Models.LayoutWidgetElement(
                            "demo-lyrics",
                            true,
                            AFMedia.Layout.Models.LayoutGeometry.Auto,
                            AFMedia.Layout.Models.BuiltInWidgetTypeIds.Lyrics,
                            new AFMedia.Layout.Models.LyricsWidgetSettings(
                                AFMedia.Layout.Models.LyricsDisplayMode.FloatingThreeLine,
                                AFMedia.Layout.Models.LyricsTransitionKind.Fade,
                                15,
                                0),
                            GridBounds: new AFMedia.Layout.Models.LayoutGridRect(14, 0, 24, 5))
                    ])
                };
                var trailingContainer = horizontal.Containers.Single(item => item.InstanceId == "always-trailing") with
                {
                    GridBounds = new AFMedia.Layout.Models.LayoutGridRect(44, 0, 18, 5)
                };
                var demoLayout = originalLayout with
                {
                    Horizontal = horizontal with
                    {
                        Grid = horizontal.Grid with { Columns = 62 },
                        Containers =
                        [
                            horizontal.Containers.Single(item => item.InstanceId == "always-leading"),
                            demoHover,
                            trailingContainer
                        ]
                    }
                };
                coordinator.UpdateLayout(demoLayout);
                model = (LayoutEditorViewModel)Descendants(window).OfType<ComponentPaletteView>().Single().DataContext;
                model.SelectedCategoryIndex = 1;
                Layout();
                SaveCapture(window, "palette-audio.png");

                model.SelectedCategoryIndex = 3;
                Layout();
                SaveCapture(window, "palette-layout-helpers.png");

                coordinator.UpdateLayout(originalLayout);
                model = (LayoutEditorViewModel)Descendants(window).OfType<ComponentPaletteView>().Single().DataContext;
                model.SelectedCategoryIndex = 1;
                Layout();

                var tabControl = Descendants(paletteView).OfType<TabControl>().Single();
                Assert.AreEqual(1, tabControl.SelectedIndex);

                var targetItem = model.PaletteGroups[1].Items.First();
                model.ArmedPaletteToken = targetItem.Token;
                Assert.IsTrue(targetItem.IsArmed, "选中待放置卡片后应进入高亮态。");
                model.ArmedPaletteToken = null;
                Assert.IsFalse(targetItem.IsArmed, "取消待放置后应恢复普通态。");

                var undoButton = (Button)window.FindName("LayoutUndoButton");
                var redoButton = (Button)window.FindName("LayoutRedoButton");
                Assert.IsTrue(Descendants(undoButton).OfType<System.Windows.Shapes.Path>().Any(), "撤销按钮应包含箭头图标。");
                Assert.IsTrue(Descendants(redoButton).OfType<System.Windows.Shapes.Path>().Any(), "重做按钮应包含箭头图标。");
                foreach (var stateField in new[] { "_previewLeaveButton", "_previewNearButton", "_previewTriggeredButton" })
                {
                    var stateBtn = (Button)typeof(SettingsWindow).GetField(stateField, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;
                    var segmentBorder = Descendants(stateBtn).OfType<Border>().First();
                    Assert.AreEqual(new CornerRadius(6), segmentBorder.CornerRadius, "离开/靠近/触发状态切换框应使用方框圆角风格。");
                }
                Assert.IsFalse(undoButton.IsEnabled);

                var trailingRoot = model.Roots.Single(item => item.InstanceId == "always-trailing");
                var trailingTreeItem = (TreeViewItem)((TreeView)Descendants(window).OfType<LayoutTreeView>().Single().Content)
                    .ItemContainerGenerator.ContainerFromItem(trailingRoot);
                trailingTreeItem.IsSelected = true;
                Layout();

                ((Button)window.FindName("LayoutRemoveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Layout();

                var currentPaletteView = Descendants(window).OfType<ComponentPaletteView>().Single();
                Assert.AreSame(model, currentPaletteView.DataContext, "布局变更后不应销毁重建 LayoutEditorViewModel。");
                Assert.AreEqual(1, model.SelectedCategoryIndex, "布局变更后组件库不应退回空白页或重置分类。");
                Assert.AreEqual(1, Descendants(currentPaletteView).OfType<TabControl>().Single().SelectedIndex);
                Assert.IsTrue(undoButton.IsEnabled, "修改布局后撤销按钮应可用。");
                Assert.AreEqual("日常（已修改）", configCombo.ToolTip, "修改布局后配置下拉框应提示已修改且不覆盖当前改动。");

                undoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Layout();
                Assert.IsTrue(redoButton.IsEnabled, "执行撤销后重做按钮应可用。");
                Assert.AreEqual("日常", configCombo.ToolTip, "撤销回原布局后已修改标记应恢复。");

                var initialContainerCount = coordinator.Current.Layout.Horizontal.Containers.Count;
                var editorHostField = typeof(SettingsWindow).GetField("_layoutEditorHostControl", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var editorHost = (AFMedia.LayoutEditor.Wpf.Controls.LayoutEditorControl)editorHostField.GetValue(window)!;
                var addLeadingBtn = (Button)typeof(SettingsWindow).GetField("_previewAddLeadingContainerButton", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;
                addLeadingBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var previewAfterLeadingAdd = editorHost.PreviewContent;
                Layout();
                Assert.AreSame(previewAfterLeadingAdd, editorHost.PreviewContent);
                Assert.HasCount(initialContainerCount + 1, coordinator.Current.Layout.Horizontal.Containers, "点击左侧添加预览框应新增一个左侧固定容器。");
                Assert.AreEqual(LayoutContainerKind.Static, coordinator.Current.Layout.Horizontal.Containers[0].ContainerKind);
                Assert.AreEqual(0, coordinator.Current.Layout.Horizontal.Containers[0].GridBounds!.X);

                var addTrailingBtn = (Button)typeof(SettingsWindow).GetField("_previewAddTrailingContainerButton", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;
                addTrailingBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var previewAfterTrailingAdd = editorHost.PreviewContent;
                Layout();
                Assert.AreSame(previewAfterTrailingAdd, editorHost.PreviewContent);
                Assert.HasCount(initialContainerCount + 2, coordinator.Current.Layout.Horizontal.Containers, "点击右侧添加预览框应新增一个右侧固定容器。");
                Assert.AreEqual(LayoutContainerKind.Static, coordinator.Current.Layout.Horizontal.Containers[^1].ContainerKind);

                var propertyHost = (Border)window.FindName("LayoutPropertyHost");
                var propertyScrollViewer = Descendants(window).OfType<ScrollViewer>()
                    .Last(sv => Descendants(sv).Contains(propertyHost));
                Assert.AreEqual(ScrollBarVisibility.Disabled, propertyScrollViewer.HorizontalScrollBarVisibility);
                foreach (var testWidth in new[] { 1080d, 900d })
                {
                    window.Width = testWidth;
                    Layout();
                    var treeView = Descendants(window).OfType<LayoutTreeView>().Single();
                    var tree = (TreeView)treeView.Content;
                    foreach (var rootNode in model.Roots.ToArray())
                    {
                        tree.UpdateLayout();
                        if (tree.ItemContainerGenerator.ContainerFromItem(rootNode) is TreeViewItem rootItem)
                        {
                            rootItem.IsSelected = true;
                            Layout();
                            Assert.IsLessThanOrEqualTo(
                                propertyScrollViewer.ViewportWidth + 1,
                                propertyHost.ActualWidth,
                                $"width={testWidth}, node={rootNode.InstanceId}");
                            foreach (var childNode in rootNode.Children.ToArray())
                            {
                                rootItem.UpdateLayout();
                                if (rootItem.ItemContainerGenerator.ContainerFromItem(childNode) is TreeViewItem childItem)
                                {
                                    childItem.IsSelected = true;
                                    Layout();
                                    Assert.IsLessThanOrEqualTo(
                                        propertyScrollViewer.ViewportWidth + 1,
                                        propertyHost.ActualWidth,
                                        $"width={testWidth}, child={childNode.InstanceId}");
                                }
                            }
                        }
                    }
                }

                void Layout()
                {
                    var size = new Size(window.Width, window.Height);
                    window.Measure(size);
                    window.Arrange(new Rect(size));
                    window.UpdateLayout();
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                }
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            app.Resources.MergedDictionaries.Remove(language);
            ConfigurationDataPathService.Configure(originalRoot);
            root.Delete(recursive: true);
        }
    }

    private static void SaveCapture(Window window, string name)
    {
        var directory = Environment.GetEnvironmentVariable("AF_MEDIA_EDITOR_CAPTURE_DIRECTORY");
        if (string.IsNullOrWhiteSpace(directory)) return;
        var content = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth),
            (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        using (var file = File.Create(path)) encoder.Save(file);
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

    [STATestMethod]
    public void BatteryPickerUsesRealPaletteSelectionPlacementAndUndo()
    {
        var originalRoot = ConfigurationDataPathService.RootDirectory;
        var root = Directory.CreateTempSubdirectory("af-media-battery-editor-");
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var language = new ResourceDictionary
        {
            Source = new Uri("/AF Media;component/Resources/Languages/zh-CN.xaml", UriKind.Relative)
        };
        language["AppIconFontFamily"] = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        app.Resources.MergedDictionaries.Add(language);
        try
        {
            ConfigurationDataPathService.Configure(root.FullName);
            using var theme = new SystemThemeService(app);
            var plugin = root.CreateSubdirectory("plugins/preview-only");
            File.WriteAllText(Path.Combine(plugin.FullName, "plugin.json"), """
                { "schemaVersion": 1, "id": "preview-only", "name": "Preview", "version": "1.0.0",
                  "entryExecutable": "SoundView.exe", "capabilities": ["widget:plugin.wireless-battery"] }
                """);
            File.WriteAllBytes(Path.Combine(plugin.FullName, "SoundView.exe"), []);
            // Expose the real settings route without starting a hardware process in the test.
            var battery = root.CreateSubdirectory("plugins/wireless-device-battery");
            File.WriteAllText(Path.Combine(battery.FullName, "plugin.json"), """
                { "schemaVersion": 1, "id": "wireless-device-battery", "name": "Battery", "version": "1.0.0",
                  "entryExecutable": "SoundView.exe" }
                """);
            var catalog = new PluginCatalogService(() => plugin.Parent!.FullName, () => Path.Combine(root.FullName, "plugins-state.json"));
            var registry = AFMedia.Components.CompositeComponentRegistry.CreateDefault();
            var coordinator = new SettingsCoordinator();
            var doc = coordinator.Current.Layout;
            var container = doc.Horizontal.Containers.Single(c => c.InstanceId == "always-trailing") with
            {
                GridBounds = new LayoutGridRect(0, 0, 36, 5),
                PrimarySlot = new LayoutSlot("primary", [
                    MouseWidget("mouse-one", 0, WirelessBatteryIconStyle.Ring),
                    MouseWidget("mouse-two", 10, WirelessBatteryIconStyle.Bar)
                ])
            };
            static LayoutWidgetElement MouseWidget(string id, int column, WirelessBatteryIconStyle style) =>
                new(id, true, LayoutGeometry.Auto, ComponentTypeIds.WirelessBattery,
                    new WirelessBatteryWidgetSettings(WirelessBatteryMatchMode.SpecificDevice,
                        WirelessDeviceCategory.Mouse, id, "G903", IconStyle: style),
                    GridBounds: new LayoutGridRect(column, 0, 9, 5));
            coordinator.UpdateLayout(doc with { Horizontal = doc.Horizontal with { Containers = [container], CollapseContainers = [] } });
            using var service = new WirelessBatteryPluginService(catalog);
            var window = new SettingsWindow(coordinator, new SettingsWindowViewModel(), registry,
                new Schema5ComponentSettingsMapper(registry), pluginCatalog: catalog, wirelessBatteryPlugin: service);
            try
            {
                window.Width = 900;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = -10000;
                window.Top = -10000;
                window.ShowInTaskbar = false;
                window.Show();
                var navigation = (ListBox)window.FindName("NavigationList");
                navigation.SelectedItem = navigation.Items.OfType<ListBoxItem>().Single(i => Equals(i.Tag, "LayoutEditor"));
                var palette = (ComponentPaletteView)window.FindName("LayoutPaletteView");
                var model = (LayoutEditorViewModel)palette.DataContext;
                model.SelectedCategoryIndex = model.PaletteGroups.ToList().FindIndex(g => g.Items.Any(i => i.BatteryCategory.HasValue));
                Layout();
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var first = new AFMedia.Models.WirelessDeviceBatteryInfo("mouse-one", "G903", "USB", "mouse", 65, null, null,
                    false, false, false, true);
                var second = first with { Key = "mouse-two", Percent = 32, Connected = false, Asleep = true };
                var group = model.PaletteGroups.Single(g => g.IsBatteryGroup);
                var original = coordinator.Current.Layout;
                var drop = typeof(SettingsWindow).GetMethod("AddWidgetToTarget", flags)!;
                var dropType = drop.GetParameters()[1].ParameterType;
                var target = Activator.CreateInstance(dropType, container.InstanceId, LayoutSlotKind.Primary)!;
                var detached = first with { Key = "detached", Connected = false };
                SetDevices([first, second, detached]);
                Assert.IsEmpty(group.ConnectedDevices);
                Assert.AreSame(group.Carousel, group.Items.Single());
                var hint = (string)language["Settings.Layout.BatteryPaletteOptInHint"];
                Assert.IsTrue(Descendants(palette).OfType<TextBlock>().Any(text => text.IsVisible && text.Text == hint));
                var editor = (FrameworkElement)window.FindName("LayoutVisualEditorHost");
                var fixedPreview = Descendants(editor).OfType<ContentControl>().Select(control => control.Content)
                    .OfType<AFMedia.Components.Wpf.Plugins.WirelessBattery.WirelessBatteryViewModel>()
                    .Single(widget => widget.InstanceId == first.Key);
                Assert.AreEqual("65%", fixedPreview.DisplayText);
                service.UpdateDevicePreferences(detached.Key, current => current with { ShowInPalette = true });
                service.UpdateDevicePreferences(first.Key, current => current with { ShowInPalette = true });
                RefreshPalette();
                var firstToken = group.ConnectedDevices.Single().Token;
                service.UpdateDevicePreferences(first.Key, current => current with { ShowInPalette = false });
                // The shell can deliver a drop before the queued SettingsChanged callback removes the card.
                Assert.IsFalse((bool)drop.Invoke(window, [firstToken, target])!);
                RefreshPalette();
                Assert.IsEmpty(group.ConnectedDevices);
                Assert.AreSame(group.Carousel, group.Items.Single());
                Assert.AreEqual(original, coordinator.Current.Layout);
                service.UpdateDevicePreferences(first.Key, current => current with { ShowInPalette = true });
                service.UpdateDevicePreferences(second.Key, current => current with { ShowInPalette = true });
                RefreshPalette();
                Assert.AreEqual("已加入的设备（2）", group.ConnectedDevicesHeading);
                Assert.AreEqual(original, coordinator.Current.Layout);
                var mouse = model.Palette.Single(i => i.BatteryDeviceKey == first.Key);
                var sleeping = model.Palette.Single(i => i.BatteryDeviceKey == second.Key);
                Assert.AreEqual(WirelessBatteryIconStyle.Bar, sleeping.BatteryIconStyle);
                var picker = Descendants(palette).OfType<ComboBox>().Single(c => c.DataContext == mouse);
                var card = Descendants(palette).OfType<Button>().Single(b => b.DataContext == mouse);
                var preview = LivePreview();
                Assert.AreEqual("65%", preview.DisplayText);
                Assert.IsNotNull(palette.BatteryIconFinder?.Invoke(card));
                SetDevices([second, first with { Percent = 63 }], telemetry: true);
                Assert.AreSame(preview, LivePreview());
                Assert.AreEqual("63%", preview.DisplayText);
                SaveCapture(window, "battery-picker-narrow.png");
                // The icon picker changes only this physical device, without arming a placement.
                SelectIcon("真无线耳机");
                Assert.IsTrue(LivePreview().IsEarbuds);
                Assert.IsNull(service.CurrentSettings.GetDevicePreferences(second.Key).IconKind);
                Assert.AreEqual(original, coordinator.Current.Layout);
                Assert.IsNull(model.ArmedPaletteToken);
                SelectIcon("使用推荐图标");
                Assert.IsFalse(LivePreview().IsEarbuds);
                Assert.IsNull(service.CurrentSettings.GetDevicePreferences(first.Key).IconKind);
                Assert.AreEqual(WirelessBatteryIconStyle.Ring, picker.SelectedValue);
                Assert.AreEqual(WirelessBatteryIconStyle.Ring, PreviewStyle());
                var initial = coordinator.Current.Layout;
                card.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                picker.SelectedValue = WirelessBatteryIconStyle.Bar;
                Layout();
                Assert.IsTrue(mouse.IsArmed);
                Assert.AreEqual(WirelessBatteryIconStyle.Bar, PreviewStyle());
                Assert.AreEqual(initial, coordinator.Current.Layout);
                var pending = (WirelessBatteryWidgetSettings)typeof(SettingsWindow).GetField("_layoutWidgetSettings", flags)!.GetValue(window)!;
                Assert.AreEqual(WirelessBatteryMatchMode.SpecificDevice, pending.MatchMode);
                Assert.AreEqual("mouse-one", pending.TargetDeviceKey);
                Assert.AreEqual("G903", pending.TargetDeviceName);
                Assert.AreEqual(WirelessBatteryIconStyle.Bar, pending.IconStyle);
                var dragged = (LayoutWidgetElement)typeof(SettingsWindow).GetMethod("CreatePaletteWidget", flags)!.Invoke(window, [mouse.Token])!;
                Assert.AreEqual(pending, dragged.Settings);
                typeof(SettingsWindow).GetMethod("ClearLayoutPlacementTool", flags)!.Invoke(window, null);
                var create = typeof(SettingsWindow).GetMethod("CreatePaletteWidget", flags)!;
                var sleepingWidget = (LayoutWidgetElement)create.Invoke(window, [sleeping.Token])!;
                Assert.AreEqual(second.Key, ((WirelessBatteryWidgetSettings)sleepingWidget.Settings).TargetDeviceKey);
                var automatic = group.Items.Single(item => item.BatteryDeviceKey is null);
                automatic.SetBatteryPreview(new WirelessBatteryWidgetSettings(AutoRotate: true, RotationSeconds: 45,
                    ExcludedDeviceKeys: [first.Key]));
                var automaticWidget = (LayoutWidgetElement)create.Invoke(window, [automatic.Token])!;
                var carousel = (WirelessBatteryWidgetSettings)automaticWidget.Settings;
                Assert.IsFalse(carousel.AutoRotate);
                Assert.AreEqual(10, carousel.RotationSeconds);
                Assert.IsNull(carousel.ExcludedDeviceKeys);
                var tree = (TreeView)Descendants(window).OfType<LayoutTreeView>().Single().Content;
                var parent = model.Roots.Single(r => r.InstanceId == container.InstanceId);
                var parentItem = (TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(parent);
                parentItem.IsExpanded = true;
                Layout();
                var slot = parent.Children.Single();
                var slotItem = (TreeViewItem)parentItem.ItemContainerGenerator.ContainerFromItem(slot);
                slotItem.IsExpanded = true;
                Layout();
                var child = slot.Children.Single(c => c.InstanceId == "mouse-one");
                ((TreeViewItem)slotItem.ItemContainerGenerator.ContainerFromItem(child)).IsSelected = true;
                Layout();
                var properties = (Border)window.FindName("LayoutPropertyHost");
                Assert.IsFalse(Descendants(properties).OfType<TextBlock>().Any(text => text.IsVisible && text.Text == "匹配方式"));
                Assert.IsTrue(Descendants(properties).OfType<TextBlock>().Any(text => text.IsVisible && text.Text == "设备图标"),
                    "固定设备的属性栏应显示本地化标签，不能显示资源键。");
                SelectIcon("键盘", properties);
                Assert.AreEqual("keyboard", service.CurrentSettings.GetDevicePreferences(first.Key).IconKind);
                Assert.IsNull(service.CurrentSettings.GetDevicePreferences(second.Key).IconKind);
                Assert.AreEqual(original, coordinator.Current.Layout, "属性栏换图标不应更改固定组件的设备绑定。");
                SelectIcon("使用推荐图标", properties);
                Assert.IsNull(service.CurrentSettings.GetDevicePreferences(first.Key).IconKind);
                Assert.AreEqual(original, coordinator.Current.Layout);
                Assert.AreEqual(WirelessBatteryIconStyle.Ring, picker.SelectedValue);
                picker.SelectedValue = WirelessBatteryIconStyle.Plain;
                Layout();
                Assert.AreEqual(WirelessBatteryIconStyle.Plain, CurrentStyle());
                Assert.AreEqual(WirelessBatteryIconStyle.Bar, CurrentStyle("mouse-two"));
                Assert.AreEqual(WirelessBatteryIconStyle.Plain, PreviewStyle());
                ((Button)window.FindName("LayoutUndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Layout();
                Assert.AreEqual(WirelessBatteryIconStyle.Ring, CurrentStyle());
                Assert.AreEqual(WirelessBatteryIconStyle.Bar, CurrentStyle("mouse-two"));
                Assert.AreEqual(WirelessBatteryIconStyle.Ring, PreviewStyle());
                Assert.AreEqual(WirelessBatteryIconStyle.Ring, picker.SelectedValue);

                var invalid = Activator.CreateInstance(dropType, "missing", LayoutSlotKind.Primary)!;
                var beforeDrop = coordinator.Current.Layout;
                Assert.IsFalse((bool)drop.Invoke(window, [mouse.Token, invalid])!);
                Assert.AreEqual(beforeDrop, coordinator.Current.Layout);
                Assert.IsTrue((bool)drop.Invoke(window, [mouse.Token, target])!);
                Layout();
                var placed = coordinator.Current.Layout.Horizontal.Containers.Single().PrimarySlot.Children
                    .OfType<LayoutWidgetElement>().Single(widget => widget.InstanceId != first.Key && widget.InstanceId != second.Key);
                Assert.AreEqual(first.Key, ((WirelessBatteryWidgetSettings)placed.Settings).TargetDeviceKey);
                ((Button)window.FindName("LayoutUndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Layout();
                Assert.IsNull(LayoutElementQueryService.Find(coordinator.Current.Layout.Horizontal, placed.InstanceId));
                card.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var interaction = (AFMedia.LayoutEditor.Wpf.Input.LayoutEditorInteractionState)
                    typeof(SettingsWindow).GetField("_layoutInteraction", flags)!.GetValue(window)!;
                var canvas = (Canvas)typeof(SettingsWindow).GetField("_layoutEditorCanvas", flags)!.GetValue(window)!;
                interaction.BeginDrawing(new Point(1, 1));
                Assert.IsTrue(canvas.CaptureMouse());
                SetDevices([second]);
                Assert.IsFalse(interaction.IsDrawing);
                Assert.IsFalse(canvas.IsMouseCaptured);
                Assert.IsNull(model.ArmedPaletteToken);
                var beforeStaleDrop = coordinator.Current.Layout;
                Assert.IsFalse((bool)drop.Invoke(window, [mouse.Token, target])!);
                Assert.AreEqual(beforeStaleDrop, coordinator.Current.Layout);
                Assert.IsNotNull(LayoutElementQueryService.Find(coordinator.Current.Layout.Horizontal, "mouse-one"));
                SetDevices([first, second]);
                var restored = ((LayoutEditorViewModel)palette.DataContext).Palette.Single(item => item.BatteryDeviceKey == first.Key);
                Assert.AreEqual(firstToken, restored.Token);
                Assert.AreEqual(beforeStaleDrop, coordinator.Current.Layout);

                Assert.IsTrue(model.CanRedo);
                Click(palette, "ManageBatteryDevices");
                Layout();
                var devicePage = (FrameworkElement)window.FindName("WirelessBatteryPage");
                Assert.IsTrue(devicePage.IsVisible);
                var rows = Visible<FrameworkElement>(devicePage, "BatteryDeviceRow").ToArray();
                Assert.HasCount(2, rows);
                foreach (var row in rows)
                    Assert.IsTrue(row.ActualHeight is > 0 and <= 70, $"900 宽窗口中设备行高度为 {row.ActualHeight}。");
                Assert.IsEmpty(Visible<TextBox>(devicePage, "BatteryRenameInput"));
                var beforeIgnore = service.CurrentSettings.GetDevicePreferences(first.Key);
                Assert.IsNull(service.CurrentSettings.GetDevicePreferences(second.Key).CustomName);

                Click(Visible<FrameworkElement>(devicePage, "BatteryDeviceRow").First(), "BatteryIgnore");
                Layout();
                Assert.AreEqual(first.Key, service.GetIgnoredDevices().Single().Key);
                Assert.AreEqual(beforeIgnore, service.CurrentSettings.GetDevicePreferences(first.Key));
                Assert.AreEqual(beforeStaleDrop, coordinator.Current.Layout);
                var ignored = Visible<Expander>(devicePage, "BatteryIgnoredDevices").Single();
                ignored.IsExpanded = true;
                Layout();
                Click(ignored, "BatteryRestore");
                Layout();
                Assert.IsEmpty(service.GetIgnoredDevices());
                Assert.AreEqual(beforeIgnore, service.CurrentSettings.GetDevicePreferences(first.Key));
                Assert.AreEqual(beforeStaleDrop, coordinator.Current.Layout);
                var optIn = Descendants(devicePage).OfType<CheckBox>().Single(box =>
                    AutomationProperties.GetName(box) == "G903 · 1 · 加入组件库");
                Assert.IsTrue(optIn.IsChecked);
                optIn.IsChecked = false;
                Layout();
                Assert.IsFalse(service.CurrentSettings.GetDevicePreferences(first.Key).ShowInPalette);
                Assert.IsTrue(service.CurrentSettings.GetDevicePreferences(second.Key).ShowInPalette);
                navigation.SelectedItem = navigation.Items.OfType<ListBoxItem>().Single(i => Equals(i.Tag, "LayoutEditor"));
                Layout();
                var returned = (LayoutEditorViewModel)palette.DataContext;
                Assert.IsTrue(returned.CanRedo);
                var active = returned.PaletteGroups[returned.SelectedCategoryIndex];
                Assert.IsTrue(active.IsBatteryGroup);
                Assert.AreEqual(second.Key, active.ConnectedDevices.Single().BatteryDeviceKey);
                var remainingCard = Descendants(palette).OfType<Button>().Single(b => b.DataContext == active.ConnectedDevices.Single());
                Assert.IsNotNull(palette.BatteryIconFinder?.Invoke(remainingCard));
                Assert.AreEqual(beforeStaleDrop, coordinator.Current.Layout);

                static IEnumerable<T> Visible<T>(DependencyObject scope, string id) where T : FrameworkElement =>
                    Descendants(scope).OfType<T>().Where(control => control.IsVisible && AutomationProperties.GetAutomationId(control) == id);
                static void Click(DependencyObject scope, string id)
                {
                    var button = Visible<Button>(scope, id).Single();
                    Assert.IsTrue(button.IsEnabled, id);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                void SelectIcon(string name, FrameworkElement? propertyHost = null)
                {
                    if (propertyHost is null) window.OpenBatteryIconPicker(palette.BatteryIconFinder!(card)!, first.Key);
                    else Click(propertyHost, "BatteryDeviceIcon");
                    var menu = (ContextMenu)typeof(SettingsWindow).GetField("_batteryIconPicker", flags)!.GetValue(window)!;
                    var option = menu.Items.OfType<MenuItem>().Single(item =>
                        AutomationProperties.GetName(item) == name);
                    option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    menu.IsOpen = false;
                    RefreshPalette();
                }
                void SetDevices(AFMedia.Models.WirelessDeviceBatteryInfo[] devices, bool telemetry = false)
                {
                    var snapshot = new AFMedia.Models.WirelessDeviceBatterySnapshot(1, devices, true, true, true);
                    typeof(WirelessBatteryPluginService).GetField("_snapshot", flags)!.SetValue(service, snapshot);
                    RefreshPalette(telemetry);
                }
                void RefreshPalette(bool telemetry = false)
                {
                    typeof(SettingsWindow).GetMethod("RefreshBatteryPreviews", flags)!.Invoke(window, [telemetry]);
                    Layout();
                }
                WirelessBatteryIconStyle CurrentStyle(string id = "mouse-one") => ((WirelessBatteryWidgetSettings)((LayoutWidgetElement)
                    LayoutElementQueryService.Find(coordinator.Current.Layout.Horizontal, id)!).Settings).IconStyle;
                WirelessBatteryIconStyle PreviewStyle() => LivePreview().Settings.IconStyle;
                AFMedia.Components.Wpf.Plugins.WirelessBattery.WirelessBatteryViewModel LivePreview() =>
                    Descendants(card).OfType<ContentControl>().Select(c => c.Content)
                        .OfType<AFMedia.Components.Wpf.Plugins.WirelessBattery.WirelessBatteryViewModel>().Single();
                void Layout()
                {
                    window.UpdateLayout();
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                }
            }
            finally { window.Close(); }
        }
        finally
        {
            app.Resources.MergedDictionaries.Remove(language);
            ConfigurationDataPathService.Configure(originalRoot);
            root.Delete(recursive: true);
        }
    }

    [STATestMethod]
    public void IgnoredWirelessDeviceCanBeFoundAndRestoredFromPluginSettings()
    {
        var originalRoot = ConfigurationDataPathService.RootDirectory;
        var root = Directory.CreateTempSubdirectory("af-media-ignored-device-settings-");
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var language = new ResourceDictionary
        {
            Source = new Uri("/AF Media;component/Resources/Languages/zh-CN.xaml", UriKind.Relative)
        };
        app.Resources.MergedDictionaries.Add(language);
        try
        {
            ConfigurationDataPathService.Configure(root.FullName);
            var pluginRoot = root.CreateSubdirectory("plugins");
            var plugin = pluginRoot.CreateSubdirectory("wireless-device-battery");
            File.WriteAllText(Path.Combine(plugin.FullName, "plugin.json"), """
                { "schemaVersion": 1, "id": "wireless-device-battery", "name": "Battery", "version": "1.0.0",
                  "entryExecutable": "SoundView.exe" }
                """);
            File.WriteAllBytes(Path.Combine(plugin.FullName, "SoundView.exe"), []);
            var catalog = new PluginCatalogService(() => pluginRoot.FullName,
                () => Path.Combine(root.FullName, "plugins-state.json"));
            var registry = AFMedia.Components.CompositeComponentRegistry.CreateDefault();
            var coordinator = new SettingsCoordinator();
            using var service = new WirelessBatteryPluginService(catalog);
            var device = new AFMedia.Models.WirelessDeviceBatteryInfo("mouse:recover", "Wireless Mouse", "USB Receiver",
                "mouse", 44, null, null, false, false, false, true);
            var preferences = new AFMedia.Models.WirelessDeviceUserPreferences("Desk Mouse", 18,
                IconKind: "keyboard", ShowInPalette: true);
            service.UpdateDevicePreferences(device.Key, _ => preferences);
            typeof(WirelessBatteryPluginService).GetField("_snapshot",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .SetValue(service, new AFMedia.Models.WirelessDeviceBatterySnapshot(1, [device], true, true, true));
            service.ForgetDeviceAsync(device.Key).GetAwaiter().GetResult();

            var window = new SettingsWindow(coordinator, new SettingsWindowViewModel(), registry,
                new Schema5ComponentSettingsMapper(registry), pluginCatalog: catalog, wirelessBatteryPlugin: service);
            try
            {
                window.Width = 900;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = -10000;
                window.Top = -10000;
                window.ShowInTaskbar = false;
                window.Show();
                var navigation = (ListBox)window.FindName("NavigationList");
                navigation.SelectedItem = navigation.Items.OfType<ListBoxItem>()
                    .Single(item => Equals(item.Tag, "WirelessBattery"));
                window.UpdateLayout();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

                var page = (FrameworkElement)window.FindName("WirelessBatteryPage");
                var expander = Descendants(page).OfType<Expander>().Single(item =>
                    AutomationProperties.GetAutomationId(item) == "BatteryIgnoredDevices");
                Assert.AreEqual("已忽略设备（1）", expander.Header?.ToString());
                expander.IsExpanded = true;
                window.UpdateLayout();
                var restore = Descendants(expander).OfType<Button>().Single(button =>
                    AutomationProperties.GetAutomationId(button) == "BatteryRestore");
                restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.IsEmpty(service.GetIgnoredDevices());
                Assert.AreEqual(preferences, service.CurrentSettings.GetDevicePreferences(device.Key));
                Assert.AreEqual(device.Key, service.GetKnownDevices().Single().Key,
                    "恢复后设备应回到已知设备管理中，即使当前没有在线电量快照。");
                Assert.IsTrue(service.GetKnownDevices().Single().IsCurrentlyPresent == false ||
                    service.CurrentSnapshot.Devices.Any(current => current.Key == device.Key));
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            app.Resources.MergedDictionaries.Remove(language);
            ConfigurationDataPathService.Configure(originalRoot);
            root.Delete(recursive: true);
        }
    }

    [STATestMethod]
    public void AllWidgetAndContainerSliderRowsDisplayUnitsAndNeverClipText()
    {
        var originalRoot = ConfigurationDataPathService.RootDirectory;
        var root = Directory.CreateTempSubdirectory("af-media-slider-units-");
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var languages = new[]
        {
            "/AF Media;component/Resources/Languages/zh-CN.xaml",
            "/AF Media;component/Resources/Languages/zh-TW.xaml",
            "/AF Media;component/Resources/Languages/en-US.xaml"
        };

        try
        {
            ConfigurationDataPathService.Configure(root.FullName);
            var registry = new BuiltInComponentRegistry();
            var mapper = new Schema5ComponentSettingsMapper(registry);
            var widgetTypes = new[]
            {
                ComponentTypeIds.Artwork,
                ComponentTypeIds.MediaText,
                ComponentTypeIds.MediaSource,
                ComponentTypeIds.Lyrics,
                ComponentTypeIds.PlaybackCommand,
                ComponentTypeIds.Metrics,
                ComponentTypeIds.SystemCpu,
                ComponentTypeIds.Spectrum,
                ComponentTypeIds.Separator
            };

            var widgets = new List<LayoutWidgetElement>();
            var gridX = 0;
            foreach (var typeId in widgetTypes)
            {
                Assert.IsTrue(mapper.TryCreateDefaultSettings(typeId, out var settings), $"Should create default settings for {typeId}");
                widgets.Add(new LayoutWidgetElement(
                    $"widget-{typeId}",
                    true,
                    LayoutGeometry.Auto,
                    typeId,
                    settings,
                    GridBounds: new LayoutGridRect(gridX, 0, 2, 2)));
                gridX += 2;
            }

            var containerWidth = Math.Max(20, gridX);
            var staticContainer = LayoutGridConstraintService.CreateContainer(LayoutContainerKind.Static) with
            {
                InstanceId = "container-static",
                GridBounds = new LayoutGridRect(0, 0, containerWidth, 4),
                PrimarySlot = new LayoutSlot("slot-primary", widgets)
            };

            var testProfile = new LayoutProfile(
                LayoutProfileKey.Horizontal,
                PlayerLayoutMode.Horizontal,
                LayoutSurfaceSettings.Default,
                LayoutGridSettings.Default,
                [staticContainer],
                [
                    new LayoutCollapseContainer(
                        "edge-left",
                        true,
                        new LayoutGridRect(0, 0, 2, 4),
                        new LayoutAttachment("container-static", LayoutEdge.Left),
                        24,
                        16,
                        new LayoutAnimationSettings(true, 180, 0, LayoutEasingKind.EaseOut),
                        LayoutSlot.Empty("edge-slot"))
                ]);

            foreach (var languageUri in languages)
            {
                var language = new ResourceDictionary { Source = new Uri(languageUri, UriKind.Relative) };
                app.Resources.MergedDictionaries.Add(language);
                try
                {
                    var coordinator = new SettingsCoordinator();
                    coordinator.UpdateLayout(coordinator.Current.Layout with { Horizontal = testProfile });
                    var window = new SettingsWindow(coordinator, new SettingsWindowViewModel(), registry, mapper);
                    try
                    {
                        window.Width = 1080;
                        window.Height = 820;
                        window.WindowStartupLocation = WindowStartupLocation.Manual;
                        window.Left = -10000;
                        window.Top = -10000;
                        window.ShowInTaskbar = false;
                        window.Show();

                        var navigation = (ListBox)window.FindName("NavigationList");
                        navigation.SelectedIndex = 2;
                        Layout();

                        var propertyHost = (Border)window.FindName("LayoutPropertyHost");
                        var propertyScrollViewer = Descendants(window).OfType<ScrollViewer>()
                            .Last(sv => Descendants(sv).Contains(propertyHost));
                        var treeView = Descendants(window).OfType<LayoutTreeView>().Single();
                        var tree = (TreeView)treeView.Content;
                        var treeModel = (LayoutEditorViewModel)treeView.DataContext;
                        var totalSliderRowsChecked = 0;

                        foreach (var testWidth in new[] { 1080d, 900d })
                        {
                            window.Width = testWidth;
                            Layout();

                            var allItems = new List<TreeViewItem>();
                            foreach (var rootNode in treeModel.Roots.ToArray())
                            {
                                tree.UpdateLayout();
                                if (tree.ItemContainerGenerator.ContainerFromItem(rootNode) is TreeViewItem rootItem)
                                {
                                    rootItem.IsExpanded = true;
                                    Layout();
                                    allItems.Add(rootItem);
                                    foreach (var childNode in rootNode.Children.ToArray())
                                    {
                                        rootItem.UpdateLayout();
                                        if (rootItem.ItemContainerGenerator.ContainerFromItem(childNode) is TreeViewItem childItem)
                                        {
                                            childItem.IsExpanded = true;
                                            Layout();
                                            allItems.Add(childItem);
                                            foreach (var nestedNode in childNode.Children.ToArray())
                                            {
                                                childItem.UpdateLayout();
                                                if (childItem.ItemContainerGenerator.ContainerFromItem(nestedNode) is TreeViewItem nestedItem)
                                                {
                                                    allItems.Add(nestedItem);
                                                }
                                            }
                                        }
                                    }
                                }
                            }

                            foreach (var item in allItems)
                            {
                                item.IsSelected = true;
                                Layout();

                                foreach (var expander in Descendants(propertyHost).OfType<Expander>())
                                {
                                    expander.IsExpanded = true;
                                }
                                Layout();

                                Assert.IsLessThanOrEqualTo(
                                    propertyScrollViewer.ViewportWidth + 1,
                                    propertyHost.ActualWidth,
                                    $"lang={languageUri}, width={testWidth}, item={item.Header}");

                                var sliders = Descendants(propertyHost).OfType<Slider>().ToArray();
                                foreach (var slider in sliders)
                                {
                                    var controlGroup = (Grid)VisualTreeHelper.GetParent(slider);
                                    var badge = controlGroup.Children.OfType<Border>().Single();
                                    var valueContent = (Grid)badge.Child;
                                    var numberInput = valueContent.Children.OfType<TextBox>().Single();
                                    var unitText = valueContent.Children.OfType<TextBlock>().Single();
                                    Assert.IsFalse(numberInput.AllowDrop);
                                    Assert.IsFalse(unitText.Focusable);
                                    Assert.IsFalse(unitText.IsHitTestVisible);
                                    totalSliderRowsChecked++;

                                    var samples = new List<double> { slider.Minimum, slider.Maximum };
                                    if (slider.Minimum <= 700 && slider.Maximum >= 700)
                                    {
                                        samples.Add(700);
                                    }

                                    foreach (var sample in samples)
                                    {
                                        slider.Value = sample;
                                        Layout();

                                        Assert.IsTrue(
                                            int.TryParse(numberInput.Text.Trim(), out _),
                                            $"Editable part '{numberInput.Text}' should be numeric only (lang={languageUri}, item={item.Header}).");
                                        Assert.IsFalse(
                                            string.IsNullOrWhiteSpace(unitText.Text),
                                            $"Slider value '{numberInput.Text}' is missing a non-editable unit suffix (lang={languageUri}, item={item.Header}).");

                                        var typeface = new Typeface(
                                            unitText.FontFamily,
                                            unitText.FontStyle,
                                            unitText.FontWeight,
                                            unitText.FontStretch);
                                        var dpi = VisualTreeHelper.GetDpi(window).PixelsPerDip;
                                        var formatted = new FormattedText(
                                            numberInput.Text + unitText.Text,
                                            System.Globalization.CultureInfo.CurrentUICulture,
                                            unitText.FlowDirection,
                                            typeface,
                                            unitText.FontSize,
                                            Brushes.Black,
                                            dpi);

                                        var innerAvailableWidth = badge.ActualWidth
                                            - badge.Padding.Left - badge.Padding.Right
                                            - badge.BorderThickness.Left - badge.BorderThickness.Right;
                                        Assert.IsLessThanOrEqualTo(
                                            innerAvailableWidth + 0.5,
                                            formatted.WidthIncludingTrailingWhitespace,
                                            $"Text '{numberInput.Text}{unitText.Text}' clipped in badge (text={formatted.WidthIncludingTrailingWhitespace:F1}, inner={innerAvailableWidth:F1}, badgeWidth={badge.Width:F1}, lang={languageUri}, width={testWidth}).");
                                        Assert.IsLessThanOrEqualTo(
                                            innerAvailableWidth + 0.5,
                                            valueContent.ActualWidth,
                                            $"Content width exceeded badge inner width for '{numberInput.Text}{unitText.Text}' (content={valueContent.ActualWidth:F1}, inner={innerAvailableWidth:F1}, lang={languageUri}, width={testWidth}).");
                                    }

                                    var editedTarget = (int)Math.Round(slider.Maximum);
                                    numberInput.Text = editedTarget.ToString(System.Globalization.CultureInfo.InvariantCulture);
                                    numberInput.RaiseEvent(new System.Windows.Input.KeyEventArgs(
                                        System.Windows.Input.Keyboard.PrimaryDevice,
                                        PresentationSource.FromVisual(window)!,
                                        0,
                                        System.Windows.Input.Key.Enter)
                                    {
                                        RoutedEvent = UIElement.KeyDownEvent
                                    });
                                    Layout();
                                    Assert.AreEqual(editedTarget, (int)Math.Round(slider.Value));
                                }
                            }
                        }

                        Assert.IsGreaterThan(0, totalSliderRowsChecked);

                        void Layout()
                        {
                            var size = new Size(window.Width, window.Height);
                            window.Measure(size);
                            window.Arrange(new Rect(size));
                            window.UpdateLayout();
                            window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                        }
                    }
                    finally
                    {
                        window.Close();
                    }
                }
                finally
                {
                    app.Resources.MergedDictionaries.Remove(language);
                }
            }
        }
        finally
        {
            ConfigurationDataPathService.Configure(originalRoot);
            root.Delete(recursive: true);
        }
    }
}
