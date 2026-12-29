> **Status: no installable release.** The previously published releases (v1.0.0–v1.0.2) had a search-produces-no-output issue and have been withdrawn. Fixes for search logging, query normalization, and fallback search are in progress. The source code in this repository is retained; do not install from the catalog until a new release is published.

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
- **Max results**: maximum enumerated search candidates.
- **Base URL**: the SubtitleCat origin. Default `https://www.subtitlecat.com`;
  must be an HTTP(S) origin without embedded credentials, path, query, or fragment.
- **Max subtitle bytes**: per-download SRT size cap.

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

### 校验与清单说明

Jellyfin 区分两类清单：插件目录内的 `manifest.json`（`PluginManifest`，宿主扫描读取，上游模型不含包校验字段）与仓库目录条目（`PackageInfo`，其 `checksum` 为下载 zip 的哈希；宿主 `InstallationManager` 使用 MD5 校验，不一致即拒绝）。zip 的哈希不可能写入自身包内的 `manifest.json`（自指哈希不可能）；最终 zip 的 SHA-256、MD5 与构建时间戳记录在包外的 `release-manifest.json`、`FILE-MANIFEST.json` 与发布报告中。

免责声明：字幕版权归上传者及相关权利人所有。本项目与 SubtitleCat、Jellyfin 无隶属关系。
