# 产品命名与兼容说明

当前产品名称为 **SoundView**；媒体小组件名称为 **AF Media**。源码解决方案为 `SoundView.sln`，主程序目录和项目文件为 `src/SoundView/SoundView.csproj`。主程序命名空间使用 `SoundView.*`，AF Media 使用 `AFMedia.*`。安装脚本入口为 `installer/SoundView.iss`，构建元数据使用 `.soundview-publish.json` 和 `.soundview-source.patch`。

运行 `pwsh -NoProfile -File scripts/Test-ProductNaming.ps1` 可检查文件路径、项目身份、源码引用和 WinUI 发布规则。构建和测试命令见 README。

以下历史字符串经核对保留，不能当作界面或项目名称直接替换：

| 保留项 | 原因 |
| --- | --- |
| `Software\AUTO FOLLOW`、旧启动项名称、安装 GUID | 定位既有安装，保留独立升级和卸载能力；当前显示名称及新启动项使用 SoundView。 |
| `AudioRoute`、`AFMediaBar`、旧便携数据根目录、旧安装标记 | 识别旧配置和迁移来源。新版安装仍写入 `data/SoundView` 与 `data/AF Media`。未安装的开发发布保留原便携存储规则，避免已有布局丢失。 |
| 旧 EXE/DLL 文件名和日志名 | 精准清理历史安装、识别本产品音频会话、收集旧日志。不会作为新版输出名。 |
| 旧全局互斥体、退出事件、AF Media 通信事件和共享内存名 | 维持旧版与新版的一次运行一套约束及跨进程协议，避免同机重复启动或更新过程中失去托管关系。 |
| `--auto-follow-*` 参数 | AF Media 仅作为旧启动参数的读取兼容；主程序新启动参数使用 `--soundview-*`，两者同时出现时优先新参数。 |
| `AutoFollow/dotnet` | 读取已存在的开发 SDK。优先查找 `SoundView/dotnet`，不会创建旧 SDK 目录。 |
| 旧名称测试数据、冻结安装清单、排除和拒绝规则 | 验证旧版升级、卸载、数据隔离与排除个人数据，防止历史名称文件混入新安装包。历史生命周期脚本用于旧版本回归，当前安装应使用独立安装验证脚本。 |
| `Fervent-Tempo/AF-Media-Bar` 等上游地址及署名 | 真实上游项目和第三方许可来源，不属于本产品更名范围。 |
| 英文说明中的 “Auto follows” | 普通英语“自动跟随”，不是产品名。 |

公开源码从完整更名后的 v1.0.0 首版开始，安装包与同名标签对应。更名前的本地审核记录不随仓库发布。
