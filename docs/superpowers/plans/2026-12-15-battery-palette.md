# AF Media 设备组件库实施与验证

**目标：** 按已连接设备提供可拖放预览和轮播组件，保持已保存布局稳定。

**实现：** 组件库订阅现有快照，图案按设备记忆，轮播按布局实例记忆，临时收拢仅发生在运行时画布。

**技术：** .NET 10、WPF、MSTest，沿用现有 Rust 插件。

**设计：** [功能设计](../specs/2026-12-15-battery-palette-design.md)

## 约束

只用内置图标；默认手动，定时 3～60 秒，默认间隔 10 秒；悬停暂停；旧配置能继续使用；不增加依赖。

## 验收重点

同名设备不能串绑；连接变化不能导致拖放错位；高频转速更新不能重建组件库；排除设备后新设备仍可加入；多行、竖排和不同槽不得互相覆盖。

## 1. 设备图案与真实能力

- [x] 在 PluginModels.cs 的 WirelessDeviceUserPreferences 增加可选 IconKind；WirelessBatteryPluginSettings.ResolveIconKind(string key, string kind) 优先内置覆盖，空值恢复推荐。
- [x] MainWindow.Plugins.cs 与设置页只替换图案和耳塞绘图标志，保持风扇控制、读数和原类别。用 WirelessBatteryPluginTests 验证偏好持久化、恢复推荐和无效输入。

## 2. 轮播属性

- [x] WirelessBatterySettings、WirelessBatteryWidgetSettings 与 UtilitySchema5Codecs.cs 同步 AutoRotate、RotationSeconds 和 ExcludedDeviceKeys。验证缺省值、3 和 60 边界及重新打开布局后的排除名单。
- [x] SettingsWindow.BatteryCarousel.cs 的属性区增加定时开关、秒数、逐设备勾选，沿用编辑器撤销链和三种界面语言。

## 3. 运行时显示

- [x] ComponentLayoutSurface.WirelessBattery.cs 维护各实例独立选择和定时器，过滤离线及排除项，悬停暂停；验证同类型、滚轮循环、掉线顺延和图案一致。
- [x] 保存槽内原始网格，运行时脱机收拢，重连复原，设计模式仅灰显；用 ComponentLayoutSurfaceTests 验证横竖与跨行、跨槽隔离。

## 4. 组件库与放置

- [x] LayoutEditorViewModel、ComponentPaletteView 以通用和动态设备分区替代固定类别；按设备标识生成预览和拖放令牌，在 SettingsWindow.BatteryPalette.cs 接入真实快照与内置图标弹层。
- [x] SettingsWindow.Layout.cs 的工具、预览和拖放路径共享同一绑定；验证设备断开、重复名称、空列表、撤销和样式更新。高频遥测仅更新读数。

## 5. 交付验证

- [x] 在 AF Media 下运行 dotnet test 'tests/AF Media.Core.Tests/AF Media.Core.Tests.csproj' -c Release，核对回归；用 dotnet publish 'src/AF Media/AF Media.csproj' -c Release -r win-x64 --self-contained true 发布到临时目录。
- [x] 备份固定测试目录的 AF Media 程序，更新该程序后验证启动、设备显示和编辑器交互，检查错误日志，最后提交 Git。

## 验证结果

- AF Media Release：580 项测试通过，包括画布放置中掉线、同名设备绑定、跨行与跨槽收拢、轮播悬停暂停、撤销及配置重新载入。掉线与重连通过模拟设备快照验证。
- Windows x64 单文件依赖检查通过。固定测试环境使用原布局启动，验证滚轮循环、悬停单张卡片、左键双排总览、右键当前设备、全局设置、图标切换及恢复推荐。原布局仅补充默认轮播参数。
