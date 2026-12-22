# Jellyfin Plugin: SubtitleCat

## English

Jellyfin subtitle plugin that searches and downloads subtitles from [subtitlecat.com](https://www.subtitlecat.com/).

- Only searches/downloads SRT subtitles from subtitlecat.com
- No machine translation, no multi-source fallback
- Configuration: preferred language, max results, base URL override
- Download verification: SRT format, size limit, timeout, UA, rate limiting
- License: GPL-3.0-or-later

Implementation status (AGT-22):
- The checked-in first skeleton contains host-independent HTML/SRT parsing,
  request policy, configuration defaults, and offline fixtures. The plugin
  project and source files are at the repository root; the C# offline test
  project and its test source are under `Tests/`.
- Run the offline tests with
  `dotnet test Tests/Jellyfin.Plugin.SubtitleCat.OfflineTests.csproj`.
- Failed assertions are reported as failed xUnit tests, so `dotnet test`
  returns a non-zero exit code when any assertion or test fails.
- Jellyfin host service registration is implemented; loading inside a real
  Jellyfin host remains unverified. The 12.4.0 Controller/Model packages
  restore and compile locally; no release DLL or deployment is claimed.

Installation:
- Manual DLL deployment to `<jellyfin data>/plugins/SubtitleCat/`
- Or use manifest.json with GitHub Release URL

## 中文

Jellyfin 字幕插件，从 [subtitlecat.com](https://www.subtitlecat.com/) 搜索和下载字幕。

- 仅从 subtitlecat.com 搜索/下载 SRT 字幕
- 不机翻，不多源回落
- 配置：首选语言、最大结果数、base URL 覆盖
- 下载验证：SRT 格式、大小上限、超时、UA、限流退避
- 许可证：GPL-3.0-or-later

AGT-22 实现状态：
- 当前提交包含与宿主无关的 HTML/SRT 解析、请求策略、配置默认值和离线
  fixture。插件项目和源码文件位于仓库根目录；C# 离线测试项目与测试源码
  位于 `Tests/`。
- 本地定向离线测试：
  `dotnet test Tests/Jellyfin.Plugin.SubtitleCat.OfflineTests.csproj`。
- 断言或测试失败会报告为失败测试，`dotnet test` 返回非零退出码。
- Jellyfin 宿主服务注册已补齐；在真实 Jellyfin 宿主内加载仍待验证。
  12.4.0 Controller/Model 包可在本地 restore 与编译；不声称已产出可发布 DLL。

免责声明：字幕版权归上传者所有。本项目与 SubtitleCat、Jellyfin 无隶属关系。

安装：
- 手动 DLL 部署至 `<jellyfin data>/plugins/SubtitleCat/`
- 或者使用 manifest.json 配合 GitHub Release URL
