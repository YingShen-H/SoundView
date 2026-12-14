# 无线外设电量 · AF Media 独立插件

本插件使用 [BatteryHub](https://github.com/ferloom/Wireless-Device-Battery-Monitor/tree/2137a340ff11eed3028332d1a55cd2fdfa0ade3e) 的设备驱动、历史、预测和手柄提醒。外部进程与 AF Media 通过标准输入输出交换 JSON 行，按 GPL-3.0-or-later 提供。上游及本目录的插件适配使用 [GPL 第 3 版](LICENSE-GPL-3.0.txt)。

在 AF Media 的“插件”页导入 ZIP 或解压后的文件夹并启用，在布局编辑器的插件库中添加组件。悬停预览当前设备，单击固定全部可见设备，右键调整显示和单设备选项。轮询、休眠、低电提醒、历史与设备管理位于 AF Media → 无线外设电量。

## 从源码构建

Windows x64 需要 PowerShell 7、Git、Rust MSVC（1.99 或更新版本）、Visual Studio C++ 构建工具和 Windows SDK。在 SoundView 仓库根目录运行：

```powershell
git clone https://github.com/ferloom/Wireless-Device-Battery-Monitor.git ../BatteryHub
pwsh -File ./plugins/wireless-device-battery/Build-Plugin.ps1 -BatteryHubRepository ../BatteryHub
```

脚本从指定提交导出临时源码，在导出的副本中加入 [SoundView 进程入口](soundview_plugin.rs)、图标和版本信息，为已配对但未响应的 Logitech 设备保留稳定的单元标识。只有同一设备的历史读数仍在保留时限内，才会标为休眠。脚本测试后输出独立 ZIP，路径在构建日志末尾。主程序的常规构建不需要 Rust。
