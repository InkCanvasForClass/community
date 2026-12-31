# InkCanvas Release Manager

独立的 .NET 10 WPF 桌面管理器，用于维护 `InkCanvasForClass/community-release` 的发版记录、GitHub Actions 运行以及 `update-policy` 分支 JSON。

## 功能

- **发版管理**：浏览 Release、资产、发布说明、下载量、策略引用关系，校验 Manifest SHA-256，查看最近工作流运行。
- **受控发版**：按 `docs/release-runbook.md` 的路线创建 preview/beta 标签、Net10 正式版工作流、Net6 正式版工作流、联合正式版草稿与发布标签。不会手工创建 Release 或上传资产。
- **更新策略编辑器**：可视化编辑 `stable/net6.json`、`stable/net10.json`、`beta/net10.json`、`preview/net10.json` 及只读的 Net6 预发布占位文件，支持路由步骤、包元数据、撤销版本、设备覆盖、实时校验、客户端决策模拟和 JSON 预览。
- **GitHub 登录**：支持浏览器 OAuth 回调登录、Device Flow 和 Personal Access Token；令牌与客户端密钥存入 Windows Credential Manager。
- **公告**：直接读取 `dev-api.dy.ci` 的 ICC-CE 已发布公告并渲染 Markdown。
- **平台遥测**：连接 `developer.dy.ci` 后读取 software `7ee6a502` 的总上报量、独立设备、版本/环境/系统分布、异常聚类和最近上报。

## 构建与运行

```powershell
dotnet build "tools/InkCanvas.ReleaseManager/InkCanvas.ReleaseManager.csproj" -c Debug
dotnet run --project "tools/InkCanvas.ReleaseManager/InkCanvas.ReleaseManager.csproj" -- --demo
```

`--demo` 使用内置演示数据，不调用远端写接口。管理器也已加入 `Ink Canvas.sln` 的 `x64` 配置。

## GitHub 浏览器登录

浏览器登录需要 GitHub OAuth App 的 Client ID 与 Client Secret，Secret 不写入设置文件，只保存到 Windows Credential Manager。

1. 在 GitHub 创建一个 OAuth App。
2. 将 Authorization callback URL 设为：

   `http://127.0.0.1:53682/callback`

3. 在 OAuth App 设置中启用 Device Flow（便于无 Secret 的备用登录）。
4. 在管理器登录窗口填写 Client ID 和 Client Secret。配置保存后，点击“登录 GitHub”会直接打开系统默认浏览器并自动等待本地回调。

请求的权限范围：`repo workflow read:user`。首次成功后，管理器会在 Credential Manager 记住令牌与 Client Secret，后续可一键登录。

也可以通过环境变量提供：

- `INKCANVAS_GITHUB_CLIENT_ID`
- `INKCANVAS_GITHUB_CLIENT_SECRET`

如果暂时没有 OAuth App，可在登录窗口使用 Device Flow，或粘贴具有 `Contents`、`Actions` 读写权限的 Personal Access Token。

## 开发者平台公告与遥测

公告客户端接口与主程序共用 ICC-CE 软件公告 Token，可直接加载已发布公告。默认值来自现有客户端的公开配置，可用 `INKCANVAS_ANNOUNCEMENT_TOKEN` 覆盖。

遥测接口需要开发者平台账号令牌，不能使用 GitHub 令牌访问：

- 在“平台遥测”页点击“连接开发者平台”，管理器会打开 `dev-api.dy.ci` 的 OIDC 登录并监听本机回环回调。
- 如果站点回调未回到本机，可在登录窗口切换到“手动令牌”，粘贴平台页面中的 `access_token` / `refresh_token`。
- Access Token 过期时管理器会自动调用 `/accounts/token/refresh/`，并保存轮换后的 Refresh Token。
- 凭证以 JSON 形式保存在 Windows Credential Manager，不写入普通设置文件。

使用的公开/平台接口：

- `GET /announcement/client/announcements/?token=...`
- `GET /accounts/user/me/`
- `GET /distribute/softwares/`
- `GET /telemetry/data/stats/?software=7ee6a502`
- `GET /telemetry/issues/?software=7ee6a502`
- `GET /telemetry/data/?software=7ee6a502&page=1&page_size=20`

可用环境变量覆盖平台配置：

- `INKCANVAS_DEVELOPER_PLATFORM_API`（默认 `https://dev-api.dy.ci/api`）
- `INKCANVAS_DEVELOPER_SOFTWARE_ID`（默认 `7ee6a502`）
- `INKCANVAS_ANNOUNCEMENT_TOKEN`

## 发版门禁

- 发布走现有 `.github/workflows/prerelease.yml` 或受控源码标签；管理器不直接写 Release 资产。
- 策略只提交到 `community-release` 的 `update-policy` 分支。
- `beta/net6.json` 与 `preview/net6.json` 在客户端和策略边界明确支持前保持只读。
- 已存在标签、已发布 Release、重复版本或未完成的联合草稿会在执行前被预检拦截。

## 测试

```powershell
dotnet build "tests/InkCanvas.ReleaseManager.Tests/InkCanvas.ReleaseManager.Tests.csproj" -c Release
& "tests/InkCanvas.ReleaseManager.Tests/bin/Release/net10.0-windows10.0.19041.0/InkCanvas.ReleaseManager.Tests.exe"
```

测试覆盖策略 JSON 往返与校验、决策模拟、发版工作流参数、版本建议、回环 HTTP 回调、开发者平台令牌刷新与 JSON 解析、资源键一致性和 Credential Manager 往返。
