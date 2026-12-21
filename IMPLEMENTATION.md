# AGT-22 SubtitleCat 后端实现说明

本目录是任务夹原型。W265 开始时沿用未核准身份的派单边界；执行中已读架构补存的正式卡核回记录，仓库为 `pq0000/jellyfin-plugin-subtitlecat`，有效目标为 net10 / targetAbi 12.x。该本地记录不等于本棒独立访问了 Notion 或远端仓库；12.4.0 包仍只是未验证候选，不当作正式卡核准的精确版本。W265 不连接远端、不改旧元数据或旧门禁。

## 代码布局

- `Jellyfin.Plugin.SubtitleCat.csproj`：net10.0 项目，Jellyfin.Controller/Model 版本固定为 `12.4.0`（版本选择按派单的 12.4.x 目标填写，尚未在本地 restore 验证）。
- `Plugin.cs`、`Configuration/PluginConfiguration.cs`：插件元数据和首选语言、结果上限、Base URL、字幕大小上限配置。
- `SubtitleCatProvider.cs`：实现 `ISubtitleProvider.Name`、`SupportedMediaTypes`、`Search`、`GetSubtitles`。
- `Infrastructure/SubtitleCatHttpClient.cs`：自管 `SocketsHttpHandler`，禁止自动重定向、Cookie、代理与自动凭据；UA `dsbot-subtitlecat/1.0`；连接和每次响应头等待各有 30 秒界限；响应体整体读取另有 60 秒 linked-token 界限。最多 3 次发送、仅两次 2/4 秒退避（通用上限 30 秒），不在末次失败后等待。仅网络异常和 408/429/500/502/503/504 可重试，404/3xx 不重试；调用方取消不重试；响应体失败不重试。
- `Infrastructure/RequestRateLimiter.cs`：由 HTTP 层静态共享的进程内限流器保证跨 Provider 实例、跨重试的请求起始间隔至少 2 秒。
- `Infrastructure/SubtitleCatUriPolicy.cs`：Base URL 只接受无用户信息/路径/查询/片段的 HTTP(S) origin；搜索结果、ID 详情、下载和所有 HTTP 请求都须协议/主机/有效端口同源；ID 必须为详情页路径。所有 3xx 均阻断，不跨源追跳。HTTP 层流式计数，HTML 上限 2 MiB、字幕配置上限不超过 10 MiB；未知 Content-Length 也不能绕过。
- `Parsing/SubtitleCatParser.cs`：搜索页详情链接、语言、SxxEyy、下载/评分弱排序；详情页原始与译制 SRT 直链解析；支持 `show=1000` 由 Provider 组装查询。
- `Parsing/SubtitleCatLanguage.cs`：`zh`、`zh-CN`、`zh-TW`、`chi/zho/zht` 及英/日/韩代码映射。
- `SubtitleCatDownloader.cs`、`Models/SubtitleCatDownloadSelection.cs`：ID 不作为可信授权；校验来源后回读详情页，译制字幕只能选择同语言，原始字幕仅在明确请求原始类型时选择，不存在则报错，不回退错误语言。
- `Parsing/SrtValidator.cs`：大小上限、允许的字幕 Content-Type、UTF-8/BOM 和时间轴/台词块结构检查。
- `Fixtures/`、`Tests/`：20 个 C# 定向断言，直接链接主实现的 Parser/Language/Models/Selection/URI/HTTP/RateLimiter/SRT 源码；HTTP 使用 fake handler/非寻址流，不访问真实站点。dotnet 缺失，断言尚未执行，不得称为通过。

## 约束与未验证项

- 未访问 `subtitlecat.com`，未运行真实站点请求，未触发 CI、部署、发布或推送。
- 未在本地 restore Jellyfin NuGet 包；因此 Jellyfin 12.4.0 的实际包可恢复性、最终 ABI 编译兼容性均标记为未验证，需由有依赖缓存或网络的验收环境执行 restore/build。
- `ISubtitleManager` 是 Jellyfin 宿主服务接口，不由字幕 Provider 实现；本原型按 12.x 证据完成 Provider 侧契约，下载入口由 `GetSubtitles` 提供。
- HTML 解析使用受限正则，针对任务拆单中给出的 SubtitleCat 链接形态；站点 HTML 变更时应增加 fixture 后再调整解析器。
- `application/octet-stream`、`application/x-subrip` 和 `text/plain` 被接受；空 Content-Type 也允许通过以兼容部分静态文件服务，但仍必须通过 SRT 结构校验。
- 本次 W265 修复相对/根相对/协议相对/绝对详情链接以及 `zh-cn`/`zh-tw`/`zht`；未知语言不再回落英语；UTF-8 校验改为严格解码。当前源码评分已使用 `FindDecimalMetric`（整改前即如此），补定向断言回归，不冒称本次才修掉 int 重载。
- 删除对未注册 named `IHttpClientFactory` 的依赖，Provider 使用参数为空的构造函数创建受控传输，但未推断或编造 Jellyfin 的 DI/Provider 发现 API。已存输入未包含 `PluginServiceRegistrator`/`RegisterServices`/`AddHttpClient` 证据，宿主发现/服务注册仍是阻断，不能称为可加载插件。
- 并行 `src/` 骨架不并入主项目；W265 整改前清单中该目录文件已不存在，本棒未删除或重建。旧 Python PASS 不作为本轮主实现行为证据。

## 版权与安全

字幕内容版权归上传者及相关权利人所有。本插件只读取用户主动请求的 SubtitleCat 字幕，不提供机翻或多源回落。Base URL 仅允许绝对 HTTP(S) 地址；下载内容必须通过大小和 SRT 结构检查，避免把错误页当字幕交给 Jellyfin。
