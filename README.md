# 声映（SoundView）

声映（SoundView）是面向 Windows 11 的桌面音频管理工具，可根据应用所在的显示器自动切换音频输出，并提供独立音量、显示器亮度和 AF Media 媒体小组件。程序内名称为 SoundView。

## 功能

- 按应用调整音量、静音和输出设备，支持手动指定、跟随系统和按显示器自动路由。
- 将物理显示器与 Windows 音频输出设备绑定，适合多屏场景。
- 总亮度与单屏亮度调节，支持 WMI 和 DDC/CI；不支持硬件调节的屏幕会说明原因，不使用软件调暗。
- 托盘入口、无边框面板、玻璃与亚克力效果，以及音量条音频活动显示。
- AF Media 提供播放控制、来源切换、封面、歌词、频谱、监控与可编辑布局。

## 下载与安装

从 [最新版本](https://github.com/chtxz2002/SoundView/releases/latest) 下载 **Windows x64** 安装包。当前版本为 **1.0.0**，文件为 `SoundView-1.0.0-win-x64-setup.exe`，单个 EXE 即可安装，无需另行下载 .NET 运行时。源码与安装包分别在仓库和 Releases 提供。

需要 Windows 11 build 22000 或更新版本。每个安装位置拥有独立配置和卸载入口，同目录升级保留配置，新目录安装使用全新配置；全局一次运行一套。卸载会删除该套安装的配置和日志，请先保留需要的数据。

## 开发与构建

需要 Windows x64、PowerShell 7、.NET 8 SDK 和 .NET 10 SDK。AF Media 的 `global.json` 允许使用兼容的 .NET 10 feature band。首次构建需要从 NuGet 获取依赖。

```powershell
dotnet build 'src/SoundView/SoundView.csproj' -p:Platform=x64
dotnet build 'AF Media/AF Media.slnx'
```

生成包含主程序与 AF Media 的自包含发布目录：

```powershell
pwsh -NoProfile -File scripts/Build-Release.ps1 -OutputDirectory artifacts/publish
& './artifacts/publish/SoundView.exe'
```

生成离线安装 EXE：

```powershell
pwsh -NoProfile -File scripts/Build-Installer.ps1 -Version 1.0.0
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

本仓库不包含个人配置。未安装的开发发布件保留旧便携兼容规则：可能读取 `F:\音频自动切换\AUTO-FOLLOW-data` 下旧数据，再回退至本地应用数据目录。需要全新且独立的数据时请使用安装版。源码目录、项目、命名空间和构建入口均已统一为 SoundView；AF Media 的命名空间为 AFMedia。仅旧配置、注册表、跨版本通信及卸载识别保留历史标识，详见 [命名与兼容说明](NAMING.md)。

## 目录

- `src/`：SoundView 主程序、核心模型、契约与 Windows 平台实现。
- `AF Media/src/`：小组件、布局编辑器与辅助进程。
- `tests/`、`AF Media/tests/`：自动化测试源码。
- `scripts/`、`installer/`：构建、发布、安装与诊断工具。
- `third_party/`：固定版本的歌词库源码与独立许可、来源记录。

## 平台限制

玻璃模糊由 Windows 合成器控制，节能模式、关闭系统透明效果、远程桌面或虚拟机图形能力不足时可能降级为纯色；源码不能保证绕过系统策略。亮度需要硬件和连接链路支持 WMI 或 DDC/CI。媒体信息、歌词与频谱取决于媒体应用及音频会话是否可用。

## 许可与致谢

新增代码及新增图标采用 [MIT](LICENSE)，版权署名映身。AF Media 基于 [Fervent-Tempo/AF-Media-Bar](https://github.com/Fervent-Tempo/AF-Media-Bar)，保留 [上游 MIT](AF%20Media/LICENSE) 与原署名。DDC/CI 参考 Twinkle Tray，交互参考 EarTrumpet。

1.0.0 使用歌词库 v0.2.0 的本地源码副本，简繁转换改用 Windows 原生接口，不再捆绑 CHTCHSConv。转换不承诺区域词语/语境的智能改写。

第三方依赖保留各自许可，根 MIT 不替代依赖许可。详见 [第三方声明](THIRD_PARTY_NOTICES.md) 与 [NuGet 依赖清单](DEPENDENCIES.md)。
