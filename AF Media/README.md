# AF Media

此目录是 SoundView 集成的 AF Media 媒体小组件源码，基于
[Fervent-Tempo/AF-Media-Bar](https://github.com/Fervent-Tempo/AF-Media-Bar) 修改。
上游代码保留 [MIT 许可](LICENSE)，Copyright (c) 2026 Fervent-Tempo；项目原作者信息保留。

源码与测试分别在 `src/`、`tests/`，构建需要 .NET 10 SDK 和 Windows。在本目录运行：

```powershell
dotnet build 'AF Media.slnx'
dotnet test 'tests/AF Media.Core.Tests/AF Media.Core.Tests.csproj' -p:RunAnalyzers=false
dotnet test 'tests/AF Media.Components.Tests/AF Media.Components.Tests.csproj'
```

整合发布与数据规则见根目录 [README](../README.md)。依赖见 [第三方声明](../THIRD_PARTY_NOTICES.md)。
`src/AF Media/ThirdParty/PresentMon/PresentMon.exe` 是项目必需的上游工具，不是测试产物。
