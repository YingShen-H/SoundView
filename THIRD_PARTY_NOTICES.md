# 第三方声明

根目录 MIT 适用于本项目新增代码及新增图标，不替代上游代码、依赖库、Windows 运行时或构建工具的许可。原署名与许可保留；本仓库没有将依赖统一改为 MIT。

| 项目 | 用途与许可 | 保留文件/来源 |
| --- | --- | --- |
| AF Media | 媒体小组件上游，MIT，Copyright (c) 2026 Fervent-Tempo；项目元数据原署名保留 | [LICENSE](AF%20Media/LICENSE)、[上游](https://github.com/Fervent-Tempo/AF-Media-Bar) |
| Twinkle Tray | DDC/CI 瞬态错误和有限重试策略参考，MIT，Copyright (c) 2019 Xander Frangos | [原声明及 MIT](src/AUTO%20FOLLOW.Platform/ThirdParty/NOTICE-Twinkle-Tray-DDC.txt) |
| Intel PresentMon 2.5.1 | FPS 采集工具，原版权与 MIT 许可保留 | [许可](AF%20Media/src/AF%20Media/ThirdParty/PresentMon/LICENSE-PresentMon.txt)、[上游](https://github.com/GameTechDev/PresentMon/tree/v2.5.1) |
| LibreHardwareMonitorLib 0.9.6 | 温度采集辅助程序使用未修改的库，MPL-2.0 | [原声明](AF%20Media/src/AF%20Media/ThirdParty/NOTICE-LibreHardwareMonitorLib.txt)、[完整许可](licenses/MPL-2.0.txt)、[对应源码](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/3d331e3370efb858411f19511373eff65a218701) |
| Lyricify Lyrics Helper v0.2.0 | 本地维护的源码副本，Apache-2.0，保留 XY Wang/WXRIW 署名；仅将 CHTCHSConv 转换调用替换为 Windows NLS | [修改说明](third_party/Lyricify.Lyrics.Helper/SOUNDVIEW-NOTICE.md)、[原许可](third_party/Lyricify.Lyrics.Helper/LICENSE) |
| BatteryHub Taskbar（Wireless-Device-Battery-Monitor） | 无线外设电量监测插件上游，GPL-3.0-or-later；SoundView 通过插件适配并打包，不将其代码重新声明为 MIT | [上游](https://github.com/ferloom/Wireless-Device-Battery-Monitor)、[插件适配](plugins/wireless-device-battery/)、[GPL 文本](plugins/wireless-device-battery/LICENSE-GPL-3.0.txt) |
| NuGet 运行/测试依赖 | 各自许可，包含 MIT、Apache-2.0、MPL-2.0 及 Microsoft 条款 | [版本与许可清单](DEPENDENCIES.md)、`licenses/nuget/` |
| Inno Setup 简体中文语言文件 | 安装器翻译资源，保留 Kira 等原译者署名 | `installer/Languages/ChineseSimplified.isl` |

自包含发布还包含 Microsoft .NET、Windows App SDK 和其他框架运行文件，原运行时许可和第三方声明随框架分发，不适用本项目 MIT。Inno Setup 是外部构建工具，编译器及其许可不属于本项目新增代码。

交互设计参考 [EarTrumpet](https://github.com/File-New-Project/EarTrumpet)。参考不表示 EarTrumpet 为本项目背书或提供维护支持。

SoundView 1.0.3 的源码和安装包不使用或携带 CHTCHSConv/ChineseConverter.dll。简繁转换使用 Windows 自带 LCMapStringEx，原歌词库其他逻辑保留。
