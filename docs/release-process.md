# 发版流程、更新通道与迁移版本

日期：2026-12-28。本文档描述当前实际生效的仓库边界、更新策略与发布门禁。

具体发版操作见 [`release-runbook.md`](release-runbook.md)。

## 1. 仓库职责

| 仓库 | 职责 |
| --- | --- |
| `InkCanvasForClass/community` | 源码主仓；只承载最终迁移桥 `1.8.1.8`（net6）和 `1.8.1.9`（net10） |
| `InkCanvasForClass/community-release` | `1.8.1.10+` 的资产、manifest、`update-policy` 分支和通道指针 |
| `InkCanvasForClass/community-beta` | 旧客户端兼容镜像；只同步主仓 stable 发布 |
| `InkCanvasForClass/community-update` | 已删除并返回 404，禁止重建、改名或向该名称发布任何内容 |

不能在 `.8` 或 `.9` 中混入另一运行时的资产，也不能把 `.10+` 发回
`community`。旧客户端仍硬编码 `community-update`，重建该仓库会让旧版本绕过
迁移边界。

开发者平台 `ICC-CE` 继续保留旧 `stable` / `beta` / `preview` 渠道给已发布
客户端；新增公开渠道 `community`（社区更新版）只用于 `1.8.1.10+` 版本，
禁止把策略版本写入旧渠道，避免旧客户端从平台记录中直接发现它。

## 2. 当前发布边界

### 2.1 最终迁移桥

- `1.8.1.8`：net6，主仓 `community`，基线为 `1.8.1.6` 加策略更新补丁。
- `1.8.1.9`：net10，主仓 `community`，基线为 `1.8.1.7` 加策略更新补丁。
- 两者是稳定版，安装后由 `UsesPolicyControlledUpdates` 启用策略更新引擎。
- `.8/.9` 已发布给用户，禁止移动标签或重新上传资产。

旧的 `1.8.1.6/.7` 不包含 `community-release` 名称，只能看到主仓
`community` 和旧 `community-beta`。它们不能直接发现 `.10+`。

### 2.2 策略版本

- 首个策略版本为 `1.8.1.10-preview2`，位于 `community-release`。
- 原 `1.8.1.10-preview1` 因预发布版本误跳过策略引擎已撤下，没有可用
  Release；其源标签只保留用于 prerelease 序号历史，不能再次使用该名称。
- `community-release` 已开启 Release immutability。删除过的 immutable tag
  名称不能重用，撤回后必须递增 `-previewN` 或版本号。
- `prerelease` 与 `beta` 发布必须是 `prerelease=true`，稳定版为
  `prerelease=false`，正文必须包含对应 `icc-update-channel` 标记。

## 3. 客户端路由

### 3.1 策略客户端（`.8/.9/.10+`）

- stable：读取 `update-policy/stable/net6.json` 或 `stable/net10.json`。
- beta：读取 `update-policy/beta/net10.json`。
- preview：读取 `update-policy/preview/net10.json`。
- 策略文件同时从 GitHub、raw、gh-proxy 与 CNB 拉取，选择有效的最高
  `revision`；镜像滞后不能覆盖较新的缓存。
- 策略目标必须命中一个非重叠 `steps` 区间，禁止从当前版本直接跳向
  `latest`。
- 预发布版本只有在基础版本大于等于 `1.8.1.10` 时才启用策略引擎；
  `1.8.1.8-preview*` 与 `1.8.1.9-preview*` 不属于策略版本。

当前稳定边界：

| 当前版本 | 通道 | 结果 |
| --- | --- | --- |
| `1.8.1.8` | stable/net6 | `UpToDate` |
| `1.8.1.9` | stable/net10 | `UpToDate` |
| `1.8.1.9` | beta/net10 | `UpToDate` |
| `1.8.1.8` | preview/net10 | 单跳到 `1.8.1.10-preview2` |
| `1.8.1.9` | preview/net10 | 单跳到 `1.8.1.10-preview2` |
| `1.8.1.10-preview2` | preview/net10 | `UpToDate` |

### 3.2 旧客户端

`1.8.0.x`、`1.8.1.0-.5` 与 `.6/.7` 的差异、运行时过滤和智慧更新限制见
`docs/update-control-plan.md`。不要把任何 `.10+` 发布到 `community`、
`community-beta` 或 `community-update`。

## 4. 发布流程

1. 在审阅过的 `net10` 提交上创建版本标签，预发布使用
   `x.y.z-previewN` 或 `x.y.z-betaN`。
2. 推送标签触发 `.github/workflows/prerelease.yml`，所有资产发布到
   `community-release`。
3. 工作流只接受三架构 `-net10` ZIP / Setup 与统一
   `InkCanvasForClass.CE.<version>.manifest.json`；缺任何必需资产不得发布。
4. `release` 阶段生成正文并将超长 changelog 截断到 GitHub 125000 字符
   限制以内，避免已经上传资产后发布失败。
5. `post_release` 先从远端下载 manifest 与构建产物逐字节比对，再运行
   `build/update-release-policy.mjs` 写入包 SHA 和单跳区间。
6. 自动策略默认只新增“上一 `latest` 到新版本”的 `optional` 单跳。
   `workflow_dispatch` 可显式选择 `recommended/required/critical`。复杂
   中转链或多运行时首跳仍由人工审阅策略后再发布。
7. 下载镜像同步是可选的 `continue-on-error` 步骤，不能阻断正式发布。
8. CNB 同步允许延迟。策略层使用 GitHub 兜底并在 CNB 更新后取较高有效
   `revision`，不得因为 CNB 暂时 404 而阻塞 GitHub 发布。

## 5. 下载与增量更新

- 策略客户端从 `community-release` 的版本标签下载完整包或增量包。
- 每个来源都必须校验 manifest SHA-256，下载后继续按 manifest 校验文件。
- 只有声明 `SupportsIncrementalDownload` 且实测支持 HTTP Range 的来源才
  参与差分，失败时回退完整 ZIP。
- GitHub、`gh-proxy.org`、`hk.gh-proxy.org` 继续作为主要来源；CNB 新仓
  同步完成后作为大陆网络兜底。
- 旧 `community-update`、失效的 InkEyes 下载源与智慧更新旧记录不可用于
  `.10+`。

## 6. 发布后检查

1. Release `draft=false`，`prerelease` 与通道一致，资产数为 7（net10）。
2. 远端 manifest SHA-256 与 `update-policy` 中对应包条目一致。
3. ZIP 内 `InkCanvasForClass.runtimeconfig.json` 的 TFM 为 `net10.0`。
4. 用真实构建产物的 `UpdatePolicyEngine` 重新计算 `.8/.9`、当前版本与
   越界版本的选择结果。
5. 确认 `update-policy` revision 单调递增，preview 指针与 Release 标签一致。
