# 发版流程、更新通道与迁移版本

本文档是迁移期间的发布拓扑说明。日期：2026-12-27。

## 1. 仓库职责

| 仓库 | 职责 |
| --- | --- |
| `InkCanvasForClass/community` | 源码主仓；发布独立的 `1.8.1.6`（仅 net6）和 `1.8.1.7`（仅 net10） |
| `InkCanvasForClass/community-beta` | 旧客户端测试通道；镜像主仓的独立迁移 Release |
| `InkCanvasForClass/community-update` | `.NET 10` 后续版本更新源；承载 `.8+` 的 stable、beta、preview 通道 |

不能把 `.6` 和 `.7` 合成一个 Release，也不能在 `.6` Release 中保留任何 `-net10` 包。

## 2. 当前发布结果

### 2.1 `1.8.1.6`

- 分支：`release/net6-1.8.1.6`
- 基线：net6 `1.8.1.4` 加最小更新与发版补丁
- 提交必须带 `[net6 only]` 标记
- 发布位置：`community` 和 `community-beta`
- 资产：只允许 net6，共 14 个 ZIP / Setup
- 指针：`community/net6 = 1.8.1.6`，`community-beta/net6 = 1.8.1.6`
- `Auto` 的 stable 更新目标为 `community/net10` 中的 `1.8.1.7`
- 只有 `Preview` / `Beta` 才查询 `community-update`，用于接收 `1.8.1.8-previewN`

### 2.2 `1.8.1.7`

- 分支：`release/net10-1.8.1.7`
- 基线：net10 `1.8.1.2` 加最小更新与发版补丁，禁止使用 net10 主线业务代码
- 发布位置：`community` 和 `community-beta`
- 资产：只允许 net10，共 8 个资产：
  - 6 个严格命名包：x64 / x86 / arm64 各一份 ZIP 和 Setup
  - `...-x64.zip`：`...-x64-net10.zip` 的字节级副本，供旧 x64 更新器兼容
  - `...zip`：`...-x86-net10.zip` 的字节级副本，供旧 x86 更新器兼容
- 指针：`community/net10 = 1.8.1.7`，`community-beta/main = 1.8.1.7`
- stable 读取 `community/net10`
- Preview / Beta 读取 `community-update/preview` / `beta`

### 2.3 `1.8.1.8-preview1` 及以后

- 使用当前 `net10` 代码直接编译和发布
- 目标仓库固定为 `community-update`
- 发布参数：
  - `release_channel = preview`
  - `release_scope = net10-only`
  - `release_version = 1.8.1.8-preview1`
- Release 必须是 `prerelease=true`，正文含 `<!-- icc-update-channel: preview -->`
- 必须包含三架构严格 `-net10` ZIP / Setup 和统一 `.manifest.json`
- 发布完成后更新 `community-update/preview`

## 3. 客户端路由

### 3.1 `1.8.1.6`

| 设置 | 检查位置 | 结果 |
| --- | --- | --- |
| `Auto` + stable | `community/releases` 与 `community/net10` | 获取 `1.8.1.7` net10 |
| Preview | `community-update/releases` 与 `preview` | 获取标记为 preview 的 `.8-previewN` |
| Beta | `community-update/releases` 与 `beta` | 获取 beta Release |
| 显式 net6 | `community/net6` | 只接受 net6 正式版 |

### 3.2 `1.8.1.7`

| 设置 | 检查位置 | 结果 |
| --- | --- | --- |
| stable | `community/releases` 与 `community/net10` | 已等于当前版本，不降级 |
| Preview | `community-update/releases` 与 `preview` | 获取 `.8-previewN` |
| Beta | `community-update/releases` 与 `beta` | 获取 beta Release |

### 3.3 旧客户端限制

`1.8.1.0` 到 `1.8.1.4` 会直接读取 GitHub `/releases/latest`，没有运行时过滤，也没有先读分支指针。
因此同一仓库同时存在两个正式 Release 时，它们都只能看到最新创建的那个，不能按运行时自动分流：

- `1.8.1.1` / `1.8.1.2` 是 net10；禁用失效的“智慧更新”后，它们现在正确选择主仓 `.7`。
- `1.8.1.0` / `1.8.1.3` / `1.8.1.4` 是 net6；它们也会命中 `.7`，无法仅靠 GitHub Release 命名自动改选 `.6`。
- `1.8.1.5` 虽有运行时命名过滤，但 `.7` 的旧更新器兼容别名也会让它选择 `.7`。

旧“智慧更新”接口数据库缺失，当前会对所有旧版本返回无更新，导致默认打开智慧更新的旧客户端不会回退 GitHub。
要让旧 net6 客户端与旧 net10 客户端同时自动分流，只能恢复该接口按客户端版本返回正确目标，
或者接受分阶段发布策略。不能通过把 net6 和 net10 混进同一个 Release 来绕过。

## 4. 下载源状态

`1.8.1.6` / `1.8.1.7` 只使用 GitHub Release 和 gh-proxy 系线路：

- GitHub
- `gh-proxy.org`
- `hk.gh-proxy.org`
- `cdn.gh-proxy.org`
- `edgeone.gh-proxy.org`

2026-12-27 实测这些线路全部支持 ZIP Range（HTTP 206）。

失效或不可依赖的旧源：

- `iccce.inkeys.top`：根路径与旧资产均返回 404
- `get.smart-teach.cn`：返回 HTTP 200 的 JSON `object not found`
- `cnb.cool/.../downloads`：旧资产路径 404
- `cnb.cool/InkCanvasForClass/community`：分支镜像存在，但 `net10` 指针同步明显滞后

旧客户端实测在跳过这些坏线路后可由 gh-proxy 完整下载并校验 ZIP。

## 5. 增量更新

- 仅 `community-update` 的现代 net10 版本支持 Range 差分下载
- 清单为 `InkCanvasForClass.CE.<version>.manifest.json`
- 清单按版本、分支、架构、运行时和安装包 SHA-256 校验
- 只请求变化 ZIP 条目的字节区间，未变文件复用当前运行时
- 2026-12-27 的 `VersionedUpdateTests` 全部通过，覆盖清单校验、差异计划、Range 解压、失败重试、事务切换

## 6. 发布门禁

1. 标签必须指向正在构建的提交，且构建目标必须匹配 Release 的 .NET 标识。
2. `.6` 工作流硬性只允许 `net6-only`；上传后删除 Release 与 beta 镜像中的所有非 net6 资产。
3. `.7` 工作流只发布到 `community`，并只发布 net10 资产及两份同字节的旧命名 ZIP 别名。
4. `.8+` 工作流只发布到 `community-update`，不再写回 `community` 或 `community-beta`。
5. 每次发布后检查 Release 资产数、运行时 TFM、标签 SHA、四个旧指针和三个新通道指针。
