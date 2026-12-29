# InkCanvasForClass 发版操作手册

本文面向实际发版操作。更新系统设计与历史兼容矩阵见
[`release-process.md`](release-process.md) 和
[`update-control-plan.md`](update-control-plan.md)。

## 1. 先确认要发的类型

| 要发布的版本 | 构建分支 | 发布方式 | 更新策略文件 |
| --- | --- | --- | --- |
| Net10 预览版 | `net10` | 推送 `x.y.z.w-previewN` 标签 | `preview/net10.json` |
| Net10 测试版 | `net10` | 推送 `x.y.z.w-betaN` 标签 | `beta/net10.json` |
| Net10 正式版（仅 Net10） | `net10` | Actions 手动运行，`net10-only` | `stable/net10.json` |
| Net6 正式版（仅 Net6） | `net6` | Actions 手动运行，`net6-only` | `stable/net6.json` |
| Net6 + Net10 同号正式版 | 先 `net6`，后 `net10` | Net6 先暂存草稿，再推 Net10 正式标签 | 两份 `stable/*.json` |
| Net6 预览版 / 测试版 | 当前不支持 | 禁止直接发版 | 无 |

新版本统一发布到 `InkCanvasForClass/community-release`。不要手工在
`InkCanvasForClass/community` 创建正式 Release，也不要重建或向
`community-update` 发布内容。

## 2. 版本号与通道规则

- 正式版本格式：`x.y.z.w`，四段均为数字，例如 `1.8.1.15`。
- 预览版格式：`x.y.z.w-previewN`，例如 `1.8.1.15-preview1`。
- 测试版格式：`x.y.z.w-betaN`，例如 `1.8.1.15-beta1`。
- 同一基础版本的 `preview` 和 `beta` 共用递增序号。例如已经存在
  `1.8.1.15-preview1`，下一次必须是 `-preview2` 或 `-beta2`，不能再用
  `-beta1`。需要从 1 重新开始时，换一个基础版本。
- 已发布的 tag、Release 和资产都是不可变历史。发坏了不要删除重发，也不要
  移动 tag；递增 `previewN`/`betaN` 或发布更高版本。
- 发布内容由 `.github/workflows/prerelease.yml` 生成。不要手工上传资产。
- 正式发布成功后，workflow 会在源码仓 `community` 创建同版本 tag，并让
  tag 指向本次构建的源码提交。若标签已存在但指向别的提交，发布会失败，
  不能绕过该检查。
- 每次只发布一个正式 Release。兼容旧更新器所需的文件名必须放进同一个
  Release，不要另建标题带 `legacy alias` 的第二个 Release。
- 当前已有的 `1.8.1.10-preview3-net10`、`1.8.1.10-preview4-net10` 和
  `1.8.1.12-net6` 是迁移期历史兼容别名；旧 policy 仍在引用它们，暂不要
  手工删除，也不要拿它们当后续发版模板。

## 3. 发布 Net10 预览版或测试版

推荐在 `net10` 分支的已审阅提交上打标签。标签所在提交中的 workflow 会在
`community-release` 创建资产并写入对应 policy。

```powershell
git switch net10
git pull --ff-only
git tag 1.8.1.15-preview1
git push origin refs/tags/1.8.1.15-preview1
```

测试版只需把标签改成：

```powershell
git tag 1.8.1.15-beta1
git push origin refs/tags/1.8.1.15-beta1
```

标签推送后 workflow 会自动：

- 构建 Net10 x64、x86、arm64 的框架依赖 ZIP 和 Setup；
- 生成统一 manifest；
- 发布 `prerelease=true` 的 Release；
- 更新 `update-policy` 的 `preview/net10.json` 或 `beta/net10.json`。

如果要从指定提交发布，把 `git tag` 换成
`git tag <版本> <提交哈希>`。

## 4. 单独发布 Net10 正式版

四段正式标签默认走 Net6 + Net10 联合发布；只发 Net10 时，不要推送裸正式
标签，否则 Release 会停在等待 Net6 资产的草稿状态。

1. 打开 GitHub 仓库 `InkCanvasForClass/community` 的
   **Actions → Pre-release and Changelog → Run workflow**。
2. 选择分支 `net10`。
3. 按下表填写：

| 输入项 | 填写值 |
| --- | --- |
| `version_type` | `build` |
| `release_channel` | `stable` |
| `release_scope` | `net10-only` |
| `draft` | `false` |
| `release_version` | 完整正式版本，例如 `1.8.1.15` |
| `policy_severity` | 普通发版选 `optional` |

完成后只更新 `stable/net10.json`，不会等待或修改 Net6 资产。

## 5. 单独发布 Net6 正式版

1. 打开 **Actions → Pre-release and Changelog → Run workflow**。
2. 选择分支 `net6`。
3. 按下面填写：

| 输入项 | 填写值 |
| --- | --- |
| `version_type` | `build` |
| `release_scope` | `net6-only` |
| `draft` | `false` |
| `release_version` | 完整正式版本，例如 `1.8.1.16` |
| `policy_severity` | 普通发版选 `optional` |
| `release_tag` | 留空 |
| `mirror_version` | 留空 |

工作流会同时发布：

- 新命名：`*-x64-net6.zip`、`*-x86-net6.zip`、`*-arm64-net6.zip` 以及对应的
  self-contained 和 Setup 文件；
- 旧更新器兼容命名：`*-x64.zip`、`*-x86.zip`、`*-arm64.zip` 以及对应的
  self-contained 和 Setup 文件；
- `InkCanvasForClass.CE.<版本>.manifest.json`。

不要删除这些兼容命名，旧版 Net6 更新器会直接请求它们。

## 6. Net6 与 Net10 使用同一个正式版本号

必须严格按“先 Net6、后 Net10”的顺序：

1. 先在 `net6` 分支手动运行工作流：
   - `release_scope=both`
   - `release_version=<同一个正式版本>`
   - `draft=true`

   运行结束后只会生成未发布的草稿，并上传 Net6 资产；此时不会写 policy。

2. 在 `net10` 分支的审阅提交上创建并推送同号正式标签：

```powershell
git switch net10
git pull --ff-only
git tag 1.8.1.17
git push origin refs/tags/1.8.1.17
```

Net10 workflow 会发现已有草稿，补齐 Net10 资产，正式发布，并同时更新
`stable/net6.json` 和 `stable/net10.json`。

顺序反了会导致 workflow 提前结束，policy 不会在后续步骤补写。

## 7. 草稿验收

需要先检查构建结果时，把 workflow 的 `draft` 设为 `true`。确认资产、版本号、
TFM 和通道都正确后，用相同版本和相同发布范围再运行一次，把
`draft` 改为 `false`。草稿阶段不会更新 `update-policy`。

推送预发布标签会直接发布，因此要验收后再打标签。

## 8. `policy_severity` 怎么选

| 严重等级 | 行为 |
| --- | --- |
| `optional` | 普通发版默认值；可关闭自动更新或跳过 |
| `recommended` | 强提示；仍允许关闭自动更新或跳过 |
| `required` | 即使用户关闭自动更新也会下载并安装，但不阻止使用 |
| `critical` | 弹出不可跳过的更新窗口，只能立即更新或退出应用 |

普通发版使用 `optional`。确有必要强制迁移或修复严重问题时先用
`required`。只有确实需要阻止继续使用旧版本时才使用 `critical`。

策略步骤或设备定向里的 `deadline` 到期后，会自动把实际严重等级提升为
`critical`，无需再次改 policy。

## 9. 发布后必须检查

1. workflow 全部成功，Release 的 `draft=false`。
2. `prerelease` 与通道一致：`preview`、`beta` 为 `true`，正式版为
   `false`。
3. 资产数量：
   - Net10：7 个资产（三架构 ZIP/Setup 加 manifest）；
   - Net6：25 个资产（新版与兼容命名各 12 个，加 manifest）；
   - Net6 + Net10 同号正式版：Net6 24 个加 Net10 7 个，共 31 个。
4. `community-release` 的 `update-policy` 分支中，对应 policy 的
   `latest`、`revision`、`packages.<版本>.manifestSha256` 已更新。
5. Net6 至少抽查 `-x64.zip` 和 `-x64-net6.zip`；Net10 至少要能通过 manifest
   映射到 x64、x86、arm64 三个 ZIP。
6. 下载源使用 HTTP Range 请求时，已完成同步的来源应返回 `206`。
7. 源码仓 `community` 中存在同版本 tag，且指向本次构建的提交。手工
   `workflow_dispatch` 发版也必须有该源码 tag，不能只存在资产仓 tag。
8. 资产仓中没有为同一版本新建第二个 `legacy alias` Release。

CNB 同步允许延迟，不作为发布完成的前置条件。`downloads` 镜像和 INKEYS
也不作为 policy 发布成功的前置条件。

## 10. 当前不能发布 Net6 预览版或测试版

当前代码和 workflow 尚不支持 Net6 的 `preview` / `beta`：

- Net6 workflow 只接受四段正式版本标签；
- policy 分支没有 `preview/net6.json` 和 `beta/net6.json`；
- Net6 客户端的 `GetEffectiveUpdateChannel` 会强制回到稳定通道。

在补齐这三处之前，不要手工创建 Net6 预览或测试 Release；即使创建了，Net6
客户端也看不到。

