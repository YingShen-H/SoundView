# SoundView 安装包

目标为 Windows 11 build 22000+ x64，按当前用户安装。单个安装 EXE 内嵌主程序、AF Media、BatteryHub Taskbar 魔改无线外设电量监测插件和运行依赖。目标电脑无需安装开发工具或另行导入插件。

## 构建

在仓库根目录用 PowerShell 7，安装 .NET 8 和 .NET 10 SDK、Git、Rust MSVC（1.99 或更新）、Visual Studio C++ 构建工具与 Windows SDK：

```powershell
pwsh -NoProfile -File scripts/Build-Installer.ps1 -Version 1.0.3
```

脚本调用 `Build-Release.ps1` 从源码构建。用 `-CompilerPath` 可指定具有官方有效签名的 Inno Setup 编译器（最低 6.4.1），默认获取固定版本 7.1.1。构建工具和产物位于 `artifacts/`，不依赖开发者原有测试目录。

两个发布脚本均可用 `-BatteryHubRepository` 指定本地上游 Git 仓库。未指定时先找同级 `../BatteryHub`，否则自动将[上游仓库](https://github.com/ferloom/Wireless-Device-Battery-Monitor)缓存到 `artifacts/upstream/BatteryHub`。[插件构建脚本](../plugins/wireless-device-battery/Build-Plugin.ps1)从固定提交导出源码，合入项目适配并运行测试。依赖缺失或插件校验失败会中止打包。插件按 GPL-3.0-or-later 分发，见[许可证](../plugins/wireless-device-battery/LICENSE-GPL-3.0.txt)。

交付文件为 `artifacts/installer/SoundView-1.0.3-win-x64-setup.exe`。SHA256、manifest、源码差异和构建日志用于校验，应单独留存，不是安装依赖。安装后的 `app/` 是必需运行文件，不能删除。

## 安装与配置

- 默认目录 `%LOCALAPPDATA%\Programs\SoundView`，向导允许选择其他位置。
- 数据在 `<安装目录>/data/`，新位置使用全新配置，同目录升级保留该套身份和数据。
- 内置插件位于 `data/AF Media/plugins/wireless-device-battery/`。首次安装默认启用，可在 AF Media 的「插件」页关闭；升级只更新插件程序、清单、说明和许可证，保留启用状态、外设设置及电量历史。
- 不同位置独立安装和卸载，不会覆盖或删除旧位置；一次只运行一套。
- 每套有独立卸载项、开始菜单及可选桌面快捷方式。安装根目录始终留有 `SoundView.lnk`，可复制到桌面。
- 卸载删除该套配置、日志与登记，不删除其他独立安装或外部迁移源。需要数据时请先备份。
- 不允许独立安装目录相互包含；遇到无可信标记的旧程序目录、目录联接或文件占用会保护性停止。

安装标记为 `SoundView-install.ini`，schema 2 使用 `DataDirectory=data` 与独立 `InstanceId`。安装脚本入口为 `SoundView.iss`。

```powershell
& './SoundView-1.0.3-win-x64-setup.exe' /VERYSILENT /SUPPRESSMSGBOXES /NORESTART '/DIR=D:\Applications\SoundView' /TASKS=desktopicon /NORUN
```

`/TASKS=` 不创建桌面入口，省略则沿用该套选择或首次默认值。`/NORUN` 禁止完成后启动，静默安装默认不启动。

## 验证

不安装程序的定义检查：

```powershell
pwsh -NoProfile -File scripts/Test-IndependentInstallLifecycle.ps1 -DefinitionOnly
```

其余检查见 `Test-InstallerPayload.ps1`、`Test-PublishLayout.ps1`、`Test-IndependentInstallLifecycle.ps1`、`Test-ProductRenameUpgrade.ps1`、`Test-InstallerUninstallCleanup.ps1`。先读参数；完整生命周期检查会安装、启动、修改注册表或卸载 fixture，应在专用测试机/虚拟机运行。

隔离安装器必须采用不同于生产值 `61EB686D-EA2B-49A6-984A-56C915B0F282` 的 `-AppId`，并指定独立 `-OutputBaseName`。输入必须有构建脚本生成的有效 manifest，不能用旧产物代替源码构建。玻璃、实际音量和亮度仍需真实设备验证，虚拟机不能证明所有硬件效果。

## 分发许可

依赖许可与源代码获取说明见根目录 `THIRD_PARTY_NOTICES.md`、`DEPENDENCIES.md` 及源码许可文件。Inno Setup 是构建工具，不适用本项目 MIT；分发编译器前请检查其许可。安装 EXE 应上传至 GitHub Release，不纳入源码历史。
