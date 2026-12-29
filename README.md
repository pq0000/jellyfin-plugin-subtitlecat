# Jellyfin Plugin: SubtitleCat

## English

SubtitleCat is a Jellyfin subtitle provider plugin that searches and downloads
SRT subtitles from **subtitlecat.com only**.

- Single source: `https://www.subtitlecat.com`. No other subtitle site is
  queried, and no multi-source fallback exists.
- Offline traditional-to-simplified Chinese conversion: the bundled OpenCC-derived
  character/phrase tables run inside the plugin process. No external machine
  translation API, translation service, or network conversion call is used at
  runtime.
- Download integrity checks: SRT block structure, UTF-8/BOM decoding, size cap,
  response timeout, fixed user agent, same-origin URL policy, and in-process
  rate limiting with bounded retries.
- Supported media: Movies and TV Episodes.
- License: GPL-3.0-or-later.

### Requirements

- Jellyfin server 12.0 or later (targetAbi `12.0.0.0`; validated through 12.4, covers 12.2).
- The plugin assembly and its embedded conversion table are loaded by the
  Jellyfin host; no separate SDK or runtime install is required on the Jellyfin
  server beyond the host itself.
- The plugin version reported by the host plugin metadata is read from the
  assembly `AssemblyVersion`/`FileVersion`, not from the `version` field in
  `manifest.json`; keep both pinned together in the `.csproj`.

### Installation

#### 1. Manual DLL installation (offline, direct folder deploy)

1. Stop the Jellyfin server.
2. Create the plugin folder under the Jellyfin data directory:
   `<jellyfin data dir>/plugins/SubtitleCat/`.
3. Copy these files into that folder:
   - `Jellyfin.Plugin.SubtitleCat.dll`
   - `manifest.json`
   - `TraditionalToSimplifiedData.NOTICE.txt`
   - `Jellyfin.Plugin.SubtitleCat.deps.json` (if shipped in the release zip)
4. Start Jellyfin. The provider registers as `SubtitleCat` and appears under
   the subtitle search providers.

The Jellyfin data directory differs by platform; on a typical Linux install it
is `/var/lib/jellyfin`, and in this local validation sandbox it is the isolated
workspace `data/` folder passed with `--datadir`.

#### 2. Manifest repository installation (catalog / manifest URL)

Jellyfin can install plugins from a plugin manifest repository: a hosted
`manifest.json` that lists package versions with a `sourceUrl` (the plugin zip),
a `targetAbi`, a `timestamp`, and the package checksum.

- The release publisher hosts this manifest repository and its zip artifacts;
  until a repository/URL is published, no install URL is registered here and no
  placeholder URL should be assumed.
- When a repository URL is available, add it in Jellyfin
  **Dashboard → Plugins → Catalog → Repositories**, then install `SubtitleCat`
  from the catalog entry.
- Host-side catalog install verifies the package checksum recorded in the
  repository manifest against the downloaded zip. This checksum belongs to the
  external repository manifest entry, not to the `manifest.json` placed inside
  the plugin folder (see "Checksum and manifest layout" below).

### Configuration

Plugin settings (Dashboard → Plugins → SubtitleCat):

- **Preferred language**: default `zh-CN`.
- **Title source**: `Auto` (Jellyfin metadata name first, then file name),
  `MetadataName`, `FileName`, `SeriesName`, or `CustomTemplate`.
- **Custom query template**: used when `TitleSource=CustomTemplate`. Supported
  placeholders are `{Name}`, `{Title}`, `{FileName}`, `{MediaPath}`,
  `{SeriesName}`, `{Year}`, `{ProductionYear}`, `{Season}`, `{Episode}`,
  `{SeasonEpisode}`, and `{Language}`. `{OriginalTitle}` is intentionally empty
  because Jellyfin 12.0–12.4 does not expose original title to subtitle providers.
- **Fuzzy title search**: normalizes case, spaces, dots, underscores, hyphens,
  full/half-width punctuation, year/episode noise, site prefixes such as
  `tg999.com-`, standalone language markers such as `ch`/`chs`/`zh`/`cn`, and
  release/technical tokens such as `1080p`, `BluRay`, `WEB-DL`, `x264`, and `HDR`.
  It also scores compact forms such as `super man` / `superman`.
- **Ordered single-query fallback**: `super man` and `superman` are never joined
  into one site query such as `super man superman`, because the site can treat
  that as a strict AND/phrase search and return zero results. The provider builds
  ordered variants (compact title, spaced title, and year/episode-suffixed forms
  when applicable), sends one variant per request, stops early once a variant
  returns at least three candidates, falls through when a query has zero or too
  few candidates, then merges and deduplicates rows by detail URL before
  relevance scoring.
- **Minimum title relevance**: default `0.35`. Set to `0` to disable title
  relevance filtering while retaining relevance ordering. Cross-script rows
  (for example an English query and a Chinese-only site title) that already pass
  language filtering are not removed solely because their scripts cannot overlap.
- **Append year/episode**, **compact title alias**, and **remove year noise**:
  toggles for query construction.
- **Diagnostic logging**: writes the selected title source, fallback reason,
  initial query and variant count, each query variant's index/query/candidate
  count/added count, final selected variant, merged candidate count, detail
  expansion result, and failure type to Jellyfin's plugin log. It does not write
  tokens, passwords, cookies, or full URLs containing credentials.
- **Max results**: maximum enumerated search candidates.
- **Base URL**: the SubtitleCat origin. Default `https://www.subtitlecat.com`;
  must be an HTTP(S) origin without embedded credentials, path, query, or fragment.
- **Max subtitle bytes**: per-download SRT size cap.

Jellyfin's standard subtitle provider contract does not provide a per-search
free-text input box or a runtime custom query field. Therefore, an ad-hoc title
typed during subtitle search is not possible through this contract; use the
configured title source/template and fuzzy normalization instead.

### Conversion behavior and known limitations

- **Direction**: conversion is traditional Chinese → simplified Chinese only.
  There is no simplified → traditional reverse conversion.
- **Granularity**: the offline table contains single characters and phrase
  entries. Conversion operates on cue text; SRT indices, timestamps, markup
  tags, and line endings are preserved. Rare multi-character idioms, slang,
  names, or characters absent from the bundled OpenCC-derived table are kept
  unchanged rather than machine-translated.
- **Episode search with no results**: when SubtitleCat returns no detail links
  for an episode query, the provider returns an empty candidate list. It does
  not crash the subtitle request and does not install any partial subtitle.
- **Detail page abnormal**: HTTP 404 / other terminal status, malformed or
  truncated HTML, or a detail page without a usable subtitle link causes detail
  expansion to degrade to an empty candidate list. The provider does not throw
  an unhandled exception into the Jellyfin host.
- **Download failure**: terminal HTTP errors, body/headline timeouts, oversized
  responses, non-SRT payloads (for example an HTML error page), invalid UTF-8,
  or a missing requested variant reject the download as an `InvalidDataException`.
  No usable subtitle stream is returned on these paths, so no half-installed
  subtitle is written to the media item.
- **Site structure changes**: search and detail parsing use targeted regular
  expressions for SubtitleCat's current link shapes. If the site changes its
  HTML layout, parser fixtures should be updated before adjusting the parser.
- **Single site and no machine translation**: the plugin intentionally does not
  connect to any other subtitle provider and does not call an external machine
  translation service.
- **Fuzzy matching is filename/title based**: it cannot infer a missing title,
  resolve aliases, or understand a release group's real name. Very short or
  ambiguous cleaned titles fall back to Jellyfin metadata or the original file
  name. Language markers are removed only when they are standalone tokens at the
  end or before release/year noise; a `ch` inside `CHicago` is preserved.
- **Site query semantics are conservative**: compact and spaced title forms are
  sent as separate ordered queries rather than concatenated. A variant with fewer
  than three parsed candidates triggers the next variant; rows from multiple
  variants are merged by detail URL and scored locally. This avoids zero-result
  strict AND/phrase queries, but a site-side search regression may still require
  updating the parser fixtures or query order.
- **No runtime custom search input**: Jellyfin 12.0–12.4's `SubtitleSearchRequest`
  exposes metadata fields but no free-text query override. Customization is
  available through the plugin's title source/template settings.
- **Diagnostic logs are minimal**: logs contain title/query text and counts or
  error types for troubleshooting, but never authentication secrets. The query
  itself is a title and may contain the media file name; do not enable diagnostic
  logging on a shared or publicly exposed server if file names are sensitive.

### Checksum and manifest layout

Jellyfin separates two manifest concepts:

1. **In-folder `manifest.json`** (`PluginManifest`): the metadata Jellyfin
   reads when it scans the plugin folder. Upstream `PluginManifest` does not
   define a package checksum property.
2. **Repository manifest entry** (`PackageInfo`): the catalog record for one
   package version. Its `checksum` field is the hash of the downloaded plugin
   zip; the Jellyfin `InstallationManager` verifies this with MD5
   (`MD5.HashDataAsync`) and rejects the package on mismatch.

The hash of a zip cannot be embedded inside that same zip's `manifest.json`:
updating the manifest to include the zip hash changes the zip bytes, which
changes the hash (self-referential hash impossibility). Therefore:

- The final release zip's SHA-256, MD5, and build timestamp are recorded in the
  out-of-package `release-manifest.json` and `FILE-MANIFEST.json`, and in the
  release report.
- The in-package `manifest.json` records only Jellyfin-standard metadata fields;
  any supplementary payload (assembly) digest it carries is labeled as an
  optional non-host-verified field and is documented in `FILE-MANIFEST.json`.

### Offline tests

Run the directed offline suite (local fixtures and a fake HTTP handler; no live
network):

```
dotnet test Tests/Jellyfin.Plugin.SubtitleCat.OfflineTests.csproj -c Release
```

A failing assertion fails the xUnit test and `dotnet test` returns a non-zero
exit code.

## 中文

SubtitleCat 是 Jellyfin 字幕提供插件，仅从 **subtitlecat.com** 搜索并下载 SRT 字幕。

- 单一来源：`https://www.subtitlecat.com`；不访问其他字幕站点，也没有多源回落。
- 离线繁转简：内置 OpenCC 衍生的字符/词组字典在插件进程内本地转换；运行时不调用任何外部机翻 API 或翻译服务。
- 下载完整性校验：SRT 块结构、UTF-8/BOM 解码、大小上限、响应超时、固定 UA、同源 URL 策略、进程内限流与有界重试。
- 支持影片与剧集（Movie / Episode）。
- 许可证：GPL-3.0-or-later。

### 搜索设置

插件设置位于 **Dashboard → Plugins → SubtitleCat**：

- **标题来源**：`Auto`（优先 Jellyfin 元数据片名，失败后回退文件名）、`MetadataName`、`FileName`、`SeriesName` 或 `CustomTemplate`。
- **自定义查询模板**：仅在 `CustomTemplate` 时使用。支持 `{Name}`、`{Title}`、`{FileName}`、`{MediaPath}`、`{SeriesName}`、`{Year}`、`{ProductionYear}`、`{Season}`、`{Episode}`、`{SeasonEpisode}`、`{Language}`。Jellyfin 12.0–12.4 不向字幕提供程序暴露原始片名，因此 `{OriginalTitle}` 会渲染为空。
- **模糊搜索**：归一化大小写、空格、点号、下划线、连字符、全/半角标点、年份和剧集噪声；剥离 `tg999.com-` 一类站点前缀，以及结尾或分隔符后的 `ch`、`chs`、`zh`、`cn`、`sub`、`字幕`、`国语` 等独立语言标记；移除或降权 `1080p`、`2160p`、`BluRay`、`WEB-DL`、`x264`、`HDR` 等发布噪声，并保留 `super man` 与 `superman` 的紧凑形式评分。
- **单 query 有序回退**：`super man` 与 `superman` 不会拼成 `super man superman` 同一个站点 query，避免站点将其当作严格 AND/短语查询而返回 0 条。插件按紧凑片名、空格片名、带年份/季集后缀形式等顺序生成候选；每次只发一个 query，首个 query 候选为 0 或少于 3 条时继续下一个，多 query 结果按详情 URL 合并去重后再做相关度评分。
- **最低相关度**：默认 `0.35`；设为 `0` 可关闭相关度过滤，但仍按相关度排序。英文查询遇到仅含中文片名的候选时，若语言过滤已通过，不会仅因跨文字无法重合而被删除。
- **诊断日志**：记录标题来源、是否回退及原因、初始查询词和变体数、每个 query 变体的序号/查询词/候选数/新增数、最终选中变体、合并候选数、详情展开结果和失败类型；不记录 token、密码、Cookie 或带凭据的完整 URL。

Jellyfin 标准字幕提供程序契约不提供每次搜索时的临时输入框或运行时自定义查询字段，因此不能在搜索弹窗里临时输入标题；自定义标题需通过插件配置中的来源/模板实现。

### 安装方式

**方式一：手动 DLL 部署（离线直拷目录）**

1. 停止 Jellyfin；
2. 在 Jellyfin 数据目录下创建 `plugins/SubtitleCat/`；
3. 复制 `Jellyfin.Plugin.SubtitleCat.dll`、`manifest.json`、
   `TraditionalToSimplifiedData.NOTICE.txt`（以及发布包内附带的
   `Jellyfin.Plugin.SubtitleCat.deps.json`）；
4. 启动 Jellyfin，提供方以 `SubtitleCat` 注册。

**方式二：清单仓库安装（目录 / manifest URL）**

Jellyfin 可从插件清单仓库安装：托管的 `manifest.json` 列出各版本包的
`sourceUrl`（插件 zip）、`targetAbi`、`timestamp` 与包校验值。在仓库 URL
正式发布前，此处不登记任何占位地址；发布后可在
**Dashboard → Plugins → Catalog → Repositories** 添加仓库并安装。

### 已知限制

- 转换方向仅为繁 → 简；不支持简 → 繁反向转换。
- 离线字典含单字与词条；仅转换字幕台词文本，序号、时间轴、标签与换行保持不变；罕见习语、俚语、人名或表外字符保持原样，不做机翻。
- 剧集无结果：站点详情链接为空时，提供方返回空候选列表，不会崩溃，也不会写入半成品字幕。
- 详情页异常：404 / 终止状态码、畸形或截断 HTML、无可用字幕链接时，详情扩展退化为空候选列表，不向宿主抛出未处理异常。
- 下载失败：终止 HTTP 错误、超时、超尺寸、非 SRT 载荷（如 HTML 错误页）、非法 UTF-8，或详情页缺少请求变体时，以 `InvalidDataException` 拒绝下载；这些路径不返回可用字幕流，不会产生半安装字幕。
- 站点结构变化：解析器针对当前 SubtitleCat 链接形态使用定向正则；站点 HTML 改版后应先补 fixture 再调整解析器。
- 插件只对接单站，不调用外部机器翻译。
- 模糊搜索只基于片名/文件名，不能推断缺失片名、别名或发布组真实名称；清洗后过短、为空或只剩站点/语言/发布噪声时，会回退到 Jellyfin 元数据片名或原始文件名，并记录标题来源。
- 语言标记只在独立 token 且位于结尾或发布噪声前时剥离；`CHicago` 内部的 `ch` 不会被误删。
- 站点 query 语义偏保守：紧凑形式和空格形式会作为独立有序 query 发送，不会拼接；某变体解析候选少于 3 条时回退下一变体，多个变体按详情 URL 合并并在本地评分。若站点搜索结构变化，仍需更新解析 fixture 或 query 顺序。
- Jellyfin 12.0–12.4 的字幕请求不支持运行时自由文本查询；自定义搜索只能通过插件标题来源和模板配置。
- 诊断日志只包含片名/查询词、计数和错误类型，不记录认证秘密；若文件名本身属于敏感信息，在共享或公网暴露的服务器上应谨慎开启。

### 校验与清单说明

Jellyfin 区分两类清单：插件目录内的 `manifest.json`（`PluginManifest`，宿主扫描读取，上游模型不含包校验字段）与仓库目录条目（`PackageInfo`，其 `checksum` 为下载 zip 的哈希；宿主 `InstallationManager` 使用 MD5 校验，不一致即拒绝）。zip 的哈希不可能写入自身包内的 `manifest.json`（自指哈希不可能）；最终 zip 的 SHA-256、MD5 与构建时间戳记录在包外的 `release-manifest.json`、`FILE-MANIFEST.json` 与发布报告中。

免责声明：字幕版权归上传者及相关权利人所有。本项目与 SubtitleCat、Jellyfin 无隶属关系。
