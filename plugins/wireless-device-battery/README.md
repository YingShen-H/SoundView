# BatteryHub Taskbar 魔改 · AF Media 独立插件

本插件监测蓝牙与无线 HID 外设的电量、充电状态、DPI 和历史记录，并提供飞智 BS2 Pro 散热器信息与官方模式切换。启用后，在“设置 → 无线外设电量 → 已识别外设管理”勾选“加入组件库”，再到“布局编辑器 → 插件”拖入设备或设备轮播组件；轮播支持滚轮切换，悬停查看当前设备，单击查看全部设备。

原版项目：[BatteryHub Taskbar（Wireless-Device-Battery-Monitor）](https://github.com/ferloom/Wireless-Device-Battery-Monitor)

本插件使用上游 BatteryHub 的设备驱动、历史、预测和手柄提醒。外部进程与 AF Media 通过标准输入输出交换 JSON 行，按 GPL-3.0-or-later 提供。上游及本目录的插件适配使用 [GPL 第 3 版](LICENSE-GPL-3.0.txt)。

在 AF Media 的“插件”页导入 ZIP 或解压后的文件夹并启用，在布局编辑器的插件库中添加组件。悬停预览当前设备，单击固定全部可见设备，右键调整显示和单设备选项。轮询、休眠、低电提醒、历史与设备管理位于 AF Media → 无线外设电量。

## 飞智 BS2 Pro 压风散热器

从插件 1.3.0 起，配合支持散热器卡片的 AF Media 使用。蓝牙连接后，在自动轮换组件中滚动到散热器，或按设备绑定。组件数字表示实测转速（RPM）。卡片显示实测转速、目标转速和当前模式，忽略 Windows 上报的电量，不记录电池历史或触发低电提醒。

- 点击静音、标准、强劲或超频切换到设备已有的固定挡位。按钮下的转速来自设备预设，当前供电不支持的挡位会禁用。切换以设备回报为准，不改写预设转速和温控曲线。
- 从 1.4.0 起，卡片上的「智能变频」开关可按 CPU/GPU 实测温度中的较高值自动调速。使用 SoundView 的温控规则（50–85 °C 内从 1700 RPM 逐步升至当前供电允许的上限），不覆盖飞智空间站的曲线和预设。需要后台运行 AF Media 并能读取有效温度。
- 关闭智能变频恢复原固定挡；点击任一固定挡也会退出智能变频。失去温度读数时，插件会尝试切到当前供电允许的最高预设，正常退出时尝试恢复原挡。连接中断、待机或无法读取预设时不能调挡。

## 洛斐 2.4 GHz 键盘

插件 1.2.0 按接收器协议读取键盘电量。多台接收器的绑定和读数分别保存。首次扫描遇到休眠键盘时，电量未知，唤醒后下次轮询会刷新。开启历史记录时，可在设定的休眠保留期内恢复同一接收器的上次读数。

- Flow Lite（含 OE021）支持 05AC:024F 和 3554:FA0A 两种接收器。由于多个品牌共用硬件编号，还会检查产品名、HID 接口、报文长度和响应校验。接收器没有提供具体型号时显示系列名，可在设备管理中自定义名称。
- Hyzen（388D:0025）使用独立电量协议，不上报充电状态。同时接上对应的 388D:0024 有线设备时跳过接收器查询。
- Flow 2（388D:0003）沿用 BatteryHub 自带的 SONiX 读取方式。蓝牙设备继续使用 Windows 和上游提供的电量信息。

协议参考 [HaloBattery 的洛斐适配](https://github.com/HeyOkay/HaloBattery/blob/3c325277767f73c5fe8ed639d0428bb901940454/src/HaloBattery.Core/Providers/Vendors/LofreeProvider.cs) 和 [myfinder-device-battery 的 Flow 描述](https://github.com/wushuai0802/myfinder-device-battery/blob/HEAD/engine/families/builtin/lofree_flow.json)。

## 从源码构建

Windows x64 需要 PowerShell 7、Git、Rust MSVC（1.99 或更新版本）、Visual Studio C++ 构建工具和 Windows SDK。在 SoundView 仓库根目录运行：

```powershell
git clone https://github.com/ferloom/Wireless-Device-Battery-Monitor.git ../BatteryHub
pwsh -File ./plugins/wireless-device-battery/Build-Plugin.ps1 -BatteryHubRepository ../BatteryHub
```

脚本从指定提交导出临时源码，在导出的副本中加入 [SoundView 进程入口](soundview_plugin.rs)、图标和版本信息，为已配对但未响应的 Logitech 设备保留稳定的单元标识。只有同一设备的历史读数仍在保留时限内，才会标为休眠。脚本测试后输出独立 ZIP，路径在构建日志末尾。主程序的常规构建不需要 Rust。
