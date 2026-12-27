# 发版流程、更新通道与版本要求

本文档说明 InkCanvasForClass Community Edition 的发布架构、客户端如何选择更新、各仓库和分支的职责，以及日常发版步骤。本文以 2026-12-27 的迁移方案为准。

## 1. 核心结论

从 1.8.1.6 开始，客户端更新分成旧、新两套入口：

- **旧客户端入口**：`InkCanvasForClass/community` 和 `InkCanvasForClass/community-beta`。
- **新客户端入口**：`InkCanvasForClass/community-update`。
- **1.8.1.6** 是迁移闸门版本，只负责把旧客户端安全送入新入口。
- **1.8.1.7 及以后** 发布到 `community-update`，不再依赖旧仓库兼容逻辑。
- **net6 只发布正式版**，没有 Beta/Preview 分流。
- **net10 的 1.8.1.6 更新器**支持 `stable`、`beta`、`preview` 三个独立通道。
- **1.8.1.7 开始使用严格命名**：net6 包必须带 `-net6`，net10 包必须带 `-net10`，并严格限制资产数量。

## 2. 仓库与分支职责

### 2.1 仓库职责

| 仓库 | 用途 | 允许的版本 |
| --- | --- | --- |
| `InkCanvasForClass/community` | 源码主仓、Actions 构建、旧客户端正式更新源、1.8.1.6 桥接发布 | 旧客户端最高可见版本严格封顶在 1.8.1.6 |
| `InkCanvasForClass/community-beta` | 旧 Beta/Preview 客户端兼容源，镜像旧稳定版 Release | 最高只到 1.8.1.6 |
| `InkCanvasForClass/community-update` | 1.8.1.6+ 新更新器的更新源 | 承载 1.8.1.7+，并为两个运行时维护通道指针 |

### 2.2 `community-update` 分支

新仓库必须保持公开，并初始化 `main` 分支。通道通过独立分支的 `AutomaticUpdateVersionControl.txt` 指向当前版本：

| 分支 | 含义 | 发布标记 |
| --- | --- | --- |
| `stable` | 新 net10 稳定通道 | `<!-- icc-update-channel: stable -->`，GitHub `prerelease=false` |
| `beta` | 新 net10 测试通道 | `<!-- icc-update-channel: beta -->`，GitHub `prerelease=true` |
| `preview` | 新 net10 预览通道 | `<!-- icc-update-channel: preview -->`，GitHub `prerelease=true` |
| `net6` | net6 正式通道 | net6 只有正式版；不写预发布通道标记 |
| `main` | 仓库默认分支与建分支基线 | 放 README，不参与客户端检测 |

初始化与现状：

- `stable` 预置为 `1.8.1.6`，之后只由新的 net10 稳定版推进。
- `net6` 预置为 `1.8.1.6`，供 net6 1.8.1.6 桥接更新器读取未来 net6 正式版。
- `beta`、`preview` 在首次对应通道发布时从 `main` 创建。

### 2.3 旧仓库指针

下面四个旧指针只允许指向 1.8.1.6，任何时候都不能继续抬高：

- `community/net6/AutomaticUpdateVersionControl.txt`
- `community/net10/AutomaticUpdateVersionControl.txt`
- `community-beta/main/AutomaticUpdateVersionControl.txt`
- `community-beta/net6/AutomaticUpdateVersionControl.txt`

任何高于 1.8.1.6 的版本都禁止发布或镜像到 `community`、`community-beta`。所有旧版本无论选择什么通道，都只能先升级到 1.8.1.6；只有安装并运行 1.8.1.6 后，新更新器才会查询 `community-update`。

## 3. 客户端如何选择更新

### 3.1 旧客户端

已发布的 1.8.1.5 及更早版本不具备新通道能力：

- 正式版从 `community` 的 Releases API / 文本指针检查更新。
- Beta/Preview 从 `community-beta` 检查更新。
- 旧智慧更新若仍启用，会先访问 `dev-api.dy.ci`。

因此旧客户端不能直接看到只发布在 `community-update` 的版本。它们先升级到 1.8.1.6，安装完成后由 1.8.1.6 自带的新更新器接管后续检测。

旧智慧更新接口当前已失效（返回 `404 无效的更新检查令牌或软件不存在`）。即使以后恢复，也必须满足以下之一，否则会绕过仓库封顶：

- 对旧令牌/旧版本请求只返回不高于 1.8.1.6 的版本。
- 旧稳定通道只返回 1.8.1.6，强制客户端先升级。
- 1.8.1.6 迁移桥接只从受控的 GitHub Release / 通道指针读取更新。

### 3.2 1.8.1.6+ 的 net10 客户端

当更新目标选择 net10 时，三个通道全部查询 `InkCanvasForClass/community-update`：

| 通道 | 版本指针 | Release 要求 |
| --- | --- | --- |
| 稳定版 | `community-update/stable` | `prerelease=false`，正文标记 `stable` |
| 测试版 | `community-update/beta` | `prerelease=true`，正文标记 `beta` |
| 预览版 | `community-update/preview` | `prerelease=true`，正文标记 `preview` |

客户端先扫描 Release API，按通道标记筛选，再按版本号排序。通道标记与 GitHub prerelease 状态不一致时会拒绝该 Release。

`previewN`、`betaN` 使用同一基线版本下共享的递增序号：

- `1.8.1.7-preview1` 合法。
- 下一个同基线预发布必须是序号 2，例如 `1.8.1.7-beta2` 或 `1.8.1.7-preview2`。
- 不能复用序号，也不能跳过序号重新从 1 开始；换基线版本后可重新从 1 开始。
- 同基线正式版 `1.8.1.7` 排序高于所有预发布版。

### 3.3 1.8.1.6+ 的 net6 客户端

net6 仍只保留正式版更新，不做 Beta/Preview 分流。

1.8.1.6 的 net6 更新器会忽略界面里遗留的 Beta/Preview 选择，统一按正式版处理：

- 版本指针固定读取 `community-update/net6/AutomaticUpdateVersionControl.txt`。
- Release 只接受 `prerelease=false` 的正式版；`1.8.1.7-preview1` 这类预发布不会被 net6 接受。
- 从 1.8.1.7 起只选择带 `-net6` 的框架依赖包，例如 `...-x64-net6.zip`。
- 1.8.1.6 迁移桥接本身仍由旧的 `community` / `community-beta` 资产送上来，因此不要求旧包改名为 `-net6`。

用户在 1.8.1.6 net6 中把更新目标切到 net10 时，运行时修复逻辑会从旧 `community` 稳定 Release 取得 net10 的 1.8.1.6（x86 兼容名是 `...-net10.zip`），安装后由 net10 1.8.1.6 更新器进入 `community-update` 的 stable / beta / preview 三通道。

## 4. 1.8.1.6 迁移版的特殊规则

1.8.1.6 是唯一允许保留历史兼容资产和重复别名的版本。兼容文件名只用于让旧更新器升级到 1.8.1.6，不是后续版本的命名规范。

### 4.1 代码基线

#### net10

1.8.1.6 net10 必须严格保持以下提交链：

```text
tag 1.8.1.2 (1da25ee5)
  -> 原有维护桥接提交 e4f02cc9
  -> 迁移更新器提交 3898a528
```

不允许把当时 net10 主分支上的业务重构带入该版本。`3898a528` 只包含迁移所需的版本号、发布桥接和更新逻辑。

#### net6

1.8.1.6 net6 必须从实际的 net6 1.8.1.4 提交 `32c58261` 重建，只叠加更新、运行时恢复、严格命名、ARM64 构建和发布工作流所需的关键提交；不能直接用当时的 `net6` 最新分支，否则会把 1.8.1.4 之后的业务改动混进中间版本。当前发布链：

```text
32c58261 (net6 1.8.1.4)
  -> runtime recovery / strict -net6 naming / x86 legacy alias
  -> ARM64 RID + runtime pack + framework-dependent publish fixes
  -> CI draft handling / release ID upload / stop sigstore bundles
  -> 509e40c6 (tag 1.8.1.6)
```

这条链上不包含后来 `net6` 主线与更新和发版无关的业务提交。

### 4.2 1.8.1.6 资产

为了兼容旧更新器，1.8.1.6 允许以下历史资产：

- net6：x64 / x86 / arm64 的框架依赖包和自包含包。
- net6 x86 的旧式无架构后缀兼容副本（`InkCanvasForClass.CE.1.8.1.6.zip` 等）。
- net10：旧更新器可识别的 `-x64-net10`、`-x86-selfcontained-net10`、`-net10`（x86）等包。

注意：1.8.1.6 资产不强制增加 `-net6` 副本；`-net6` 是 1.8.1.7+ 的要求。

## 5. 1.8.1.7+ 严格规则

从 1.8.1.7 开始不再保留 1.8.1.6 的历史资产。

### 5.1 新 net10 版本

只允许发布到 `community-update`，且只允许发布以下 7 个资产：

| 资产 | 说明 |
| --- | --- |
| `InkCanvasForClass.CE.<version>-x64-net10.zip` | x64 框架依赖更新包 |
| `InkCanvasForClass.CE.<version>-x64-net10.Setup.exe` | x64 安装器 |
| `InkCanvasForClass.CE.<version>-x86-net10.zip` | x86 框架依赖更新包 |
| `InkCanvasForClass.CE.<version>-x86-net10.Setup.exe` | x86 安装器 |
| `InkCanvasForClass.CE.<version>-arm64-net10.zip` | ARM64 框架依赖更新包 |
| `InkCanvasForClass.CE.<version>-arm64-net10.Setup.exe` | ARM64 安装器 |
| `InkCanvasForClass.CE.<version>.manifest.json` | 统一增量发布清单 |

要求：

- 禁止 self-contained 包。
- 禁止无架构、无运行时后缀的兼容别名。
- 禁止把 1.8.1.6 的旧格式资产混入新版本。
- 预发布版本号保留在文件名中，例如 `1.8.1.7-preview1-x64-net10.zip`。

### 5.2 新 net6 正式版

net6 不发布 Beta/Preview。未来发布 1.8.1.7+ net6 正式版时必须：

- 使用 `-net6` 标识，例如 `InkCanvasForClass.CE.<version>-x64-net6.zip`。
- 只保留框架依赖包，禁止 self-contained。
- 三架构对应 6 个安装资产：x64 / x86 / arm64 各一份 ZIP 和 Setup。
- 不得再发布无后缀或仅 `-x64/-x86` 的 net6 包。

`community-update/net6` 已预置为 `1.8.1.6`。当前新发布工作流只发布 net10 到 `community-update`；未来要发布 1.8.1.7+ net6 正式版时，需要先扩展新工作流的 net6 构建、验证、严格资产清单与 `community-update/net6` 指针更新，不能直接沿用 1.8.1.6 的旧合并流程。

## 6. 发布 1.8.1.6 的操作步骤

### 6.1 前置检查

1. 确认 `community-update/main` 已初始化，`stable` 分支中的版本指针为 `1.8.1.6`。
2. 确认 `community`、`community-beta` 中没有同标签的其他草稿或发布记录。
3. 重发前确认旧指针已恢复到迁移前状态（若做过测试，必须从异常测试值恢复）：
   - `community/net6 = 1.8.1.5`
   - `community/net10 = 1.8.1.5`
   - `community-beta/main = 1.8.1.5`
   - `community-beta/net6 = 1.8.1.5`
4. 确认两个发布分支都已推送：
   - `release/net6-1.8.1.6`
   - `release/net10-1.8.1.6`
5. 在本地运行更新专项测试：

```powershell
$env:INKCANVAS_GPU_INK_PRESENT = 'd3dimage'
& "InkCanvas.Calibration.Tests\bin\Release\net10.0-windows10.0.19041.0\InkCanvas.Calibration.Tests.exe" --update-only
```

### 6.2 触发顺序

在 `Pre-release and Changelog` 工作流中按以下顺序触发。

#### 第一步：net6 暂存

- 分支：`release/net6-1.8.1.6`
- `version_type`：`build`
- `release_scope`：`both`
- `draft`：`false`
- `release_version`：`1.8.1.6`
- `mirror_version`：留空

该任务构建 net6 资产，创建 draft Release，发现缺少 net10 资产后返回 `published=false`，等待 net10 补齐。

#### 第二步：net10 追加

- 分支：`release/net10-1.8.1.6`
- `version_type`：`build`
- `prerelease`：`false`
- `draft`：`false`
- `release_version`：`1.8.1.6`

该任务只构建 net10 桥接资产并上传到现有草稿，不负责正式发布和版本指针更新。

#### 第三步：net6 最终确认并发布

再次使用第一步完全相同的参数和分支触发生成任务。

该任务会：

1. 重新构建并上传 net6 资产。
2. 校验 net6 和 net10 必需资产是否齐全。
3. 将 Release 标题改为 `ICC CE 1.8.1.6 (.NET 6 / .NET 10)`。
4. 设为正式版并公开。
5. 同步 `community-beta` Release。
6. 更新旧仓库版本指针。

### 6.3 发布后检查

确认以下状态后再结束：

- `community` 的 `1.8.1.6` Release 只有一条，`draft=false`，`prerelease=false`。
- Release 正文包含 `<!-- icc-update-channel: stable -->` 与 `<!-- icc-release-scope: both -->`。
- 资产数量与所选兼容方案一致，且所有必需 ZIP / Setup 均存在。
- `community/net6 = 1.8.1.6`
- `community/net10 = 1.8.1.6`
- `community-beta/main = 1.8.1.6`
- `community-beta/net6 = 1.8.1.6`
- `community-beta` 的 `1.8.1.6` Release 存在且资产已同步。
- `community-update/stable = 1.8.1.6`
- `community-update/net6 = 1.8.1.6`
- `community` 的 tag 与 Release 都指向正确的 net6 重建提交，且主仓和 beta 各有 30 个资产。
- 旧 1.8.1.5 客户端选 net6 能发现 net6 1.8.1.6。
- 旧 1.8.1.5 客户端选 net10 能发现 net10 1.8.1.6。

## 7. 发布 1.8.1.7+ 的操作步骤

### 7.1 发布前准备

1. 使用 `release/net10-1.8.1.7` 或后续新版本发布分支，禁止用旧 1.8.1.6 分支发新版本。
2. 确保工作流所用 `repo-sync` 身份对 `InkCanvasForClass/community-update` 有 `contents: write` 权限。
3. 确认 `community-update/main` 存在，`stable` 指针已初始化。
4. 确认 `community` 中存在至少一个带 `<!-- icc-update-channel: stable -->` 的稳定版，满足新通道 bootstrap 校验。
5. 运行 YAML 校验及更新测试。

### 7.2 触发参数

工作流：`Pre-release and Changelog`

稳定版示例：

```text
version_type:    build
release_channel: stable
release_scope:   net10-only
draft:           false
release_version: 1.8.1.7
```

预览版示例：

```text
version_type:    build
release_channel: preview
release_scope:   net10-only
draft:           false
release_version: 1.8.1.7-preview1
```

测试版使用 `release_channel=beta`，版本号必须带 `-betaN`。

### 7.3 新工作流行为

1. 从 `community` 检出指定发布分支的源码并构建。
2. 生成 7 个严格 net10 资产。
3. 将 Release 发布到 `InkCanvasForClass/community-update`。
4. 根据通道更新新仓库指针：
   - stable -> `stable`
   - beta -> `beta`
   - preview -> `preview`
5. 不再向 `community` 或 `community-beta` 同步新版本。

## 8. 已验证的发布陷阱

### 8.1 第一条空 Release 事故

GitHub 的 `/releases/tags/<tag>` 查询不能可靠找到 draft。旧合并发布流程在没有按列表查找草稿的情况下，曾经：

1. 对已有草稿查不到，创建了第二条同名 draft。
2. 资产被 `gh release upload <tag>` 传进旧 draft。
3. 最终 PATCH 却公开了新建的空 Release。

发布前必须检查同标签的 Release 列表。发现多条同名记录时禁止继续发布：

- 将错误公开的空 Release 转回 draft 或删除。
- 恢复所有版本指针。
- 只保留一条带完整资产的 draft 再继续。

1.8.1.6 最终修复已在 `509e40c6` 落地：

- 草稿通过列表中的标题版本匹配，不依赖 GitHub 返回的 `untagged-...` 临时 tag。
- 资产删除与上传全部使用数字 release ID，上传接口是 `uploads.github.com`。
- 公开后再把 Release 的 `tag_name` 绑定到正式 tag；公开前先确认远端 tag 指向预期提交。

### 8.2 `octo-sts` 令牌失败

1.8.1.6 重试时，`Get beta token` 连续失败，导致：

- 正式 Release 已发布；
- 后处理任务失败；
- 版本指针和 beta 镜像未自动更新。

处理原则：

- 不要反复重跑整条构建来掩盖授权问题。
- 先确认主 Release 的 ID、`draft`、资产数量是否正确。
- 修复 `repo-sync` 权限后再重跑失败的后处理任务。
- 必要时使用已认证的管理员凭据补写指针和同步 beta，动作必须与工作流逻辑一致。

1.8.1.6 最终发布时 beta token 已成功，主仓与 beta 都完成 30 个资产镜像。新的 `community-update` 仓库若 `repo-sync` 尚无写权限，工作流不能假装成功；必须修复授权或使用受控管理员凭据完成同一组 API 操作，提交的源码中不得写入明文 token。

### 8.3 不要把 dry-run 指向生产

`workflow_dispatch` 会直接操作真实 Release 和版本指针。验证草稿状态时优先使用 `draft=true`，并确认文件名和分支没有选错。

### 8.4 Release 正文只保留当前版本日志

`git-cliff --unreleased --tag <version>` 可能把之前版本的累计日志一起输出。若不裁剪，旧版本 changelog 会被重复拼进当前 Release 正文。

发布工作流读取 `CHANGELOG.md` 后必须只截取第一个 `## [<version>]` 段落：从第一个版本标题开始，到下一个 `## [<older-version>]` 之前结束。安装说明、文件表和签名策略由后续步骤追加，不参与 `git-cliff` 历史截取。

每次发布前应检查 Release 正文中只出现一个 `## [...]` 版本标题，并且提交数、关联议题和贡献者统计属于当前版本。

对于迁移版或需要人工精炼说明的版本，可在发布分支放置 `docs/release-notes/<version>.md`。工作流检测到该文件后会优先使用人工正文，并跳过自动生成的安装包清单、文件大小表和签名策略追加；通道标记与运行时提示仍由工作流自动添加。1.8.1.6 使用 `docs/release-notes/1.8.1.6.md`。

旧主仓的 README、全部后续 Release，以及仍保留在主仓的 1.8.1.6 Release，都必须在正文可见区域最上方固定放置新发版页入口：`[前往新版发版页面](https://github.com/InkCanvasForClass/community-update/releases)`。隐藏的通道和范围标记仍放在该入口之前，避免影响自动更新器识别。

### 8.5 arm64 重建不能只挑更新器提交

net6 1.8.1.6 的第一次重建只带了更新逻辑，结果 ARM64 发布报 `NETSDK1032`，同时缺少 ARM64 运行时包恢复。重建 net6 中间版时必须至少保留以下构建修复：

- 所有矩阵显式指定 `win-x64` / `win-x86` / `win-arm64` RID。
- 每个架构 publish 前先按 `Platform` 恢复主项目运行时包。
- 主项目向 `InkCanvas.LiquidGlassMagHost` 传递 `SelfContained` 与 `Platform`。
- 发布工作流移除 sigstore 附件任务，避免把额外 `.sigstore.json` 当成资产发布。

## 9. 当前迁移状态（2026-12-27）

截至 2026-12-27 晚完成迁移发布后：

- `community` 的 `1.8.1.6` Release `499359854` 已公开，`draft=false`、`prerelease=false`，共 30 个资产；tag `1.8.1.6` 与 Release 均指向重建后的 net6 提交 `509e40c6`。
- `community-beta` 的 `1.8.1.6` Release `499480396` 已公开并同步 30 个资产；不完整旧草稿已删除。
- `community/net6`、`community/net10`、`community-beta/main`、`community-beta/net6` 全部为 `1.8.1.6`，旧客户端任何通道最高只能看到 `.6`。
- `community-update/stable` 与 `community-update/net6` 都为 `1.8.1.6`。
- `community-update` 的 `1.8.1.7-preview1` Release `499506088` 已公开，`draft=false`、`prerelease=true`，正文标记 `preview`，只有 7 个严格 net10 资产和一个统一清单。
- `community-update/preview/AutomaticUpdateVersionControl.txt` 已指向 `1.8.1.7-preview1`；`community` 与 `community-beta` 未出现 `.7`。
- `1.8.1.6` net10 更新器在 stable / beta / preview 三个通道都读取 `community-update`；net6 桥接只读取 `community-update/net6` 的正式版。
- `release/net6-1.8.1.6`、`release/net10-1.8.1.6`、`release/net10-1.8.1.7` 为有效发布分支。`release/net10-1.8.1.7` 最新提交 `7e903e64` 将可选的 downloads 镜像令牌步骤改为失败不阻断核心发布。
- 本次 `.7-preview1` 的核心发布与 `preview` 指针更新成功；可选 `downloads` 镜像未同步，不影响 `community-update` 客户端更新。
- 旧智慧更新接口仍返回 404；恢复前必须把旧令牌可返回的最高版本严格封顶在 `1.8.1.6`。
