# Lyricify Lyrics Helper：SoundView 使用说明

来源：[WXRIW/Lyricify-Lyrics-Helper v0.2.0](https://github.com/WXRIW/Lyricify-Lyrics-Helper/tree/v0.2.0)。

保留上游库源码、资源、README、作者元数据和 [Apache License 2.0](LICENSE)，未导入 Demo 项目。
本目录不适用仓库根 MIT 的重新授权；上游源码中的其他原署名同样保留。

2026-11-29，映身为 SoundView 作以下修改：

- 将 `ChineseHelper.S2T/T2S` 的两处 CHTCHSConv 调用改为 Windows `LCMapStringEx`，保留公开 API、null/empty 处理、引用重载及其他歌词逻辑。
- 移除 CHTCHSConv 1.0.0 包引用；不捆绑 Microsoft International Pack 的原始或重编译 DLL。
- 项目使用单一 `netstandard2.1` 目标，避免宿主 `Directory.Build.props` 默认框架造成冲突；第三方已有警告不提升为错误。

这是本项目维护的源码副本，不代表上游已采纳上述修改。保留固定版本旨在避免依赖升级影响歌词搜索、解密和解析。
NLS 接口见 [Microsoft 文档](https://learn.microsoft.com/en-us/windows/win32/api/winnls/nf-winnls-lcmapstringex)。此修改限 Windows，其他平台调用强制转换时会明确报错。
