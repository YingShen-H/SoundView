# 声映（SoundView）

声映（SoundView）是面向 Windows 11 的桌面音频管理工具，可根据应用所在的显示器自动切换音频输出，并提供独立音量、显示器亮度、AF Media 媒体小组件和 BatteryHub Taskbar 魔改无线外设电量监测。

## 功能

- 按应用调整音量、静音和输出设备，支持手动指定、跟随系统和按显示器自动路由。
- 将物理显示器与 Windows 音频输出设备绑定，适合多屏场景。
- 总亮度与单屏亮度调节，支持 WMI 和 DDC/CI；不支持硬件调节的屏幕会说明原因，不使用软件调暗。
- 托盘入口、无边框面板、玻璃与亚克力效果，以及音量条音频活动显示。
- AF Media 提供播放控制、来源切换、封面、歌词、频谱、监控与可编辑布局。
- 内置无线外设电量监测，支持蓝牙与 2.4G 无线 HID 外设的电量、充电状态、DPI 和历史记录；支持多设备卡片、设备轮播，以及飞智 BS2 Pro 散热器信息、官方挡位和智能模式切换。

## 下载与安装

从 [最新版本](https://github.com/YingShen-H/SoundView/releases/latest) 下载 **Windows x64** 安装包。当前版本为 **1.0.2**，文件为 `SoundView-1.0.2-win-x64-setup.exe`，单个 EXE 即可安装，无需另行下载 .NET 运行时。源码与安装包分别在仓库和 Releases 提供。

需要 Windows 11 build 22000 或更新版本。每个安装位置拥有独立配置和卸载入口，同目录升级保留配置，新目录安装使用全新配置；全局一次运行一套。卸载会删除该套安装的配置和日志，请先保留需要的数据。

## 开发与构建

需要 Windows x64、PowerShell 7、.NET 8 SDK 和 .NET 10 SDK。AF Media 的 `global.json` 允许使用兼容的 .NET 10 feature band。首次构建需要从 NuGet 获取依赖。

```powershell
dotnet build 'src/SoundView/SoundView.csproj' -p:Platform=x64
dotnet build 'AF Media/AF Media.slnx'
```

生成包含主程序、AF Media 和 BatteryHub Taskbar 电量插件的自包含发布目录。发布需要 Git、Rust MSVC（1.99 或更新）、Visual Studio C++ 构建工具和 Windows SDK。首次发布会自动获取[插件上游源码](https://github.com/ferloom/Wireless-Device-Battery-Monitor)，也可为下方任一脚本传入 `-BatteryHubRepository` 指定已有 Git 仓库：

```powershell
pwsh -NoProfile -File scripts/Build-Release.ps1 -OutputDirectory artifacts/publish
& './artifacts/publish/SoundView.exe'
```

生成离线安装 EXE：

```powershell
pwsh -NoProfile -File scripts/Build-Installer.ps1 -Version 1.0.2
```

安装器构建会获取固定版本的官方 Inno Setup 编译器，也可用 `-CompilerPath` 指定具有有效官方签名的编译器。输出在 `artifacts/installer`。详见 [安装与验证说明](installer/README.md)。

## 自动化测试

```powershell
dotnet test 'tests/SoundView.Core.Tests/SoundView.Core.Tests.csproj'
dotnet test 'tests/SoundView.Platform.Tests/SoundView.Platform.Tests.csproj'
dotnet test 'tests/SoundView.App.Tests/SoundView.App.Tests.csproj' -p:Platform=x64
dotnet test 'AF Media/tests/AF Media.Components.Tests/AF Media.Components.Tests.csproj'
dotnet test 'AF Media/tests/AF Media.Core.Tests/AF Media.Core.Tests.csproj' -p:RunAnalyzers=false
```

真实测试源码保留，生成的测试结果、截图、日志和个人配置不纳入版本管理。部分原生鼠标测试需要显式启用 `AF_MEDIA_NATIVE_RESIZE_TEST=1`，会操作桌面，应在专用测试环境运行。安装和真实音量交互脚本也应在隔离环境使用；音量弹窗与 DPI 诊断脚本要求明确传入 `-ExecutablePath`。

## 配置与诊断

安装版通过根目录的 `SoundView-install.ini` 定位自己的 `data`：

| 内容 | 安装目录内的位置 |
| --- | --- |
| 主程序设置与设备绑定 | `data/SoundView/settings.json` |
| AF Media 设置 | `data/AF Media/settings.json` |
| 当前布局 | `data/AF Media/profiles/layout.json` |
| 已保存布局 | `data/AF Media/profiles/preview-configurations.json` |
| 自动日志 | `data/logs/soundview.log`、`data/logs/af-media.log` |
| 手动诊断导出 | `data/logs/exports/soundview-diagnostics.log` |

在 SoundView 设置标题处按住超过 10 秒后松开可导出日志，界面会提示路径。导出只保留最新一份；分享前请检查其中的设备名称、程序路径等信息。

本仓库不包含个人配置。安装版和开发版均使用各自程序目录下的 `data` 文件夹；安装版由安装标记定位配置和日志。源码目录、项目、命名空间和构建入口均使用 SoundView；AF Media 的命名空间为 AFMedia。

## 目录

- `src/`：SoundView 主程序、核心模型、契约与 Windows 平台实现。
- `AF Media/src/`：小组件、布局编辑器与辅助进程。
- `tests/`、`AF Media/tests/`：自动化测试源码。
- `scripts/`、`installer/`：构建、发布、安装与诊断工具。
- `third_party/`：固定版本的歌词库源码与独立许可、来源记录。

## 平台限制

玻璃模糊由 Windows 合成器控制，节能模式、关闭系统透明效果、远程桌面或虚拟机图形能力不足时可能降级为纯色；源码不能保证绕过系统策略。亮度需要硬件和连接链路支持 WMI 或 DDC/CI。媒体信息、歌词与频谱取决于媒体应用及音频会话是否可用。

## 许可与致谢

### 开源许可

SoundView 新增代码及新增图标采用 **[MIT 许可证](LICENSE)**，版权署名为 **映身**。

上游代码与第三方依赖保留各自的版权声明及许可证。

### 特别致谢

感谢以下开源项目及其贡献者：

| 项目 | 对 SoundView 的帮助 |
| :--- | :--- |
| **[AF-Media-Bar](https://github.com/Fervent-Tempo/AF-Media-Bar)** | AF Media 媒体小组件的上游项目 |
| **[Twinkle Tray](https://github.com/xanderfrangos/twinkle-tray)** | 显示器 DDC/CI 亮度控制策略参考 |
| **[EarTrumpet](https://github.com/File-New-Project/EarTrumpet)** | 音量管理交互设计参考 |
| **[Lyricify Lyrics Helper](https://github.com/WXRIW/Lyricify-Lyrics-Helper)** | 歌词处理支持 |
| **[PresentMon](https://github.com/GameTechDev/PresentMon)** | FPS 数据采集 |
| **[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** | 硬件温度数据采集 |
| **[BatteryHub Taskbar（Wireless-Device-Battery-Monitor）](https://github.com/ferloom/Wireless-Device-Battery-Monitor)** | 蓝牙与 2.4G 无线 HID 外设的电量、充电状态、历史与设备状态监测；BatteryHub Taskbar 魔改插件的上游项目 |

完整信息请参阅 **[项目许可证](LICENSE) · [第三方声明](THIRD_PARTY_NOTICES.md) · [依赖清单](DEPENDENCIES.md)**。
