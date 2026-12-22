# Pending Notion update — AGT-22 page

Target: https://app.notion.com/p/4398c5dde44a813e9afbfb8dadc0803e

The Notion write connector rejected two insert_content attempts with a key/service response error. Do not change `状态` or `验收结论`; both remain `待验收`. Insert the following section at page end when the connector recovers:

## 小豆代行：云电脑本地 P2 续做记录（2026-12-22 Asia/Shanghai）

- 本地克隆已对齐分支 `dsbot/agt22-subtitlecat-v1-20261221` 的 commit `b9e1f42ee54ad10a296443efc776f534d3ea1105`；工作树位于云电脑 `/home/user/Doubao/chats/38457932687121666/agt22-review`。
- 本机安装免费用户级 .NET SDK 10.0.405 后独立复跑：主项目 restore exit 0；Release build exit 0，0 warnings／0 errors；离线测试 exit 0，1 passed／0 failed／0 skipped。日志在 `verification/restore-main.log`、`build-main.log`、`test.log`、`publish.log` 与 `verification/exit-codes.md`。
- 本地补齐的 P2 项：
  1. `Plugin` 实现 `IPluginServiceRegistrator`，在 `RegisterServices` 中以单例注册 `ISubtitleProvider`（`SubtitleCatProvider`）。
  2. 新增 `.github/workflows/build.yaml`：面向 `dsbot/**` 分支与 PR，依次 restore／build／test／publish，并打包 `SubtitleCat.zip` 与 SHA-256 checksum、上传 artifact；本地未触发 CI。
  3. 新增两张匿名 GET 获取的公开站点快照 `Fixtures/search.real.html`、`Fixtures/detail.real.html`；离线测试断言真实搜索快照至少解析出一个详情结果、真实详情快照至少解析出一个 SRT 链接。
  4. 离线测试用 `ServiceCollection` 注册并解析 `ISubtitleProvider`；发布目录只含插件 DLL、PDB、deps.json 与 manifest，未捆绑 Jellyfin 宿主程序集。本地包：`dist/SubtitleCat.zip`，SHA-256 `35b78a1263f0159d992240ed4ef5dbe736c37c61fe53b1eb2f4bb61f5ed25d5f`。
- 仍待证据：真实 Jellyfin 宿主启动后的插件发现／加载；GitHub Actions runner 上的实际构建；更广范围真实站点字段、分页与语言码实测。
- 边界：本次仅为云电脑本地工作树，未推送分支、未触发 CI、未合并 main、未部署或发布。`状态` 与 `验收结论` 字段继续保持「待验收」，正式通过由 Muse／号主落锤。
