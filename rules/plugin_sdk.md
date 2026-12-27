# 插件 SDK 开发规范

## 位置与命名空间

插件 SDK 位于 `InkCanvas.PluginSdk/`，命名空间 **`Ink_Canvas.Plugins`**，当前 net10 分支目标框架为 net10.0-windows10.0.19041.0；net6 维护分支保持 net6 目标。
SDK 已发布到 nuget.org（包名 `InkCanvas.PluginSdk`），用 Nerdbank.GitVersioning 生成版本号（自引用 NBGV，防 NU1504）。

> 给 SDK 加接口/改接口 = 对外契约变更，发布后旧插件可能不兼容。新增能力优先**加新接口**而非改旧接口；接口方法签名变更需同步更新插件市场内受影响插件。

## 插件入口

### IPlugin 接口

每个插件必须有一个实现 `IPlugin` 的类，并用 `[PluginEntrance]` 标记：

```csharp
[PluginEntrance]
public class MyPlugin : IPlugin
{
    public string Id => "com.example.myplugin";
    public string Name => "我的插件";
    public string Version => "1.0.0";
    public string Description => "示例";
    public string Author => "作者";
    public int Order => 0;

    public void Initialize(IPluginHost host) { /* 注册服务、注册 UI、注册 URI 处理器等 */ }
    public void Shutdown() { }
    public object GetMainView() => null;
    public object GetSettingsView() => null;
}
```

### manifest.json

插件包内必须有 `manifest.json`，字段见 `PluginManifest.cs`：

| 字段 | 说明 |
|------|------|
| `id` | 唯一标识（如 `com.example.myplugin`） |
| `name` / `version` / `description` / `author` | 基础元数据 |
| `entranceAssembly` | 入口程序集文件名（如 `MyPlugin.dll`） |
| `apiVersion` | 目标 SDK API 版本 |
| `minHostVersion` | 最低宿主版本，宿主实际编译版本（`HostApiRequirement.HostVersion`）低于此值拒绝加载 |
| `versionRange` | 宿主版本范围（如 `>=1.7.18,<2.0.0`），与 `minHostVersion` 同时填需同时满足 |
| `permissions` | 申请的权限列表（`Settings`/`Hotkeys`/`Network`/`FileSystem` 等），宿主加载时可提示用户 |
| `dependencies` | 插件依赖列表（`PluginDependency`） |
| `icon` / `license` / `tags` / `sourceUrl` | 元信息 |

### 加载时序

1. 宿主读取 manifest.json，校验 `minHostVersion` / `versionRange` / `apiVersion`
2. 加载入口程序集，实例化 `[PluginEntrance]` 标记的 `IPlugin`
3. 调用 `Initialize(IPluginHost)` —— **所有注册动作必须在 Initialize 阶段完成**（服务、工具栏项、URI 处理器、IPC 处理器）
4. 卸载时调用 `Shutdown()`

## IPluginHost（宿主 API）

插件在 `Initialize` 拿到的 `host` 是 `PluginHostProxy`，每插件一个独立实例，见 `Ink Canvas/Plugins/PluginHostProxy.cs`。

### 日志

```csharp
host.Log("普通日志");
host.LogError("出错了", ex);
```

**插件日志路由到 `Logs/Plugins/<plugin-id>/<yyyy-MM-dd>.log`，不混入宿主日志 `Logs/Plugins/host/`，也不进入主程序日志。** 插件禁止自行写文件，也禁止往宿主日志目录写。

### 服务注册 / 获取（DI）

```csharp
// Initialize 阶段
host.Services.AddSingleton<IMyService>(new MyService());
host.RegisterService<T>(service);            // 兼容旧接口，仅 Initialize 有效

// Initialize 之后
var svc = host.GetService<T>();              // 从 DI 容器取服务
var sdk = host.GetService<ISettingsService>(); // 取宿主提供的服务（见下）
```

### 工具栏注册

```csharp
host.RegisterToolbarItem(new PluginToolbarItemInfo
{
    Id = "btn1",
    Surface = PluginToolbarSurface.Floating,
    DisplayName = "按钮",
    IconGeometry = "M0,0 L24,0 ...",
    ViewFactory = () => new MyView(),
    PopupContentFactory = () => new MyPopup(),   // 点击自动弹 Popup
    CustomSettings = { ... },                     // 见 PluginToolbarSettingInfo
});
host.RegisterBoardToolbarItem(...);   // 白板工具栏，行为同浮动工具栏
```

### 替换内置工具栏项

插件可以在内置组件原来的位置显示自己的按钮。`ReplacesBuiltinItemIds` 只接受当前工具栏的内置项。浮动工具栏还支持独立快抽悬浮按钮 `builtin.quickDrawFloatingButton`。浮动栏的组合容器 `builtin.group` 需要保留，组内的按钮可以单独替换。

宿主在注册时一次检查全部目标，ID 不区分大小写。如果目标不存在、属于另一个面板、是插件项或已被占用，宿主会拒绝整项注册并记录原因。注册后修改原列表不会改变替换关系。要更换目标，请在下次加载插件时用新的列表注册。

浮动工具栏的抽签组件 ID 是 `builtin.randomDraw` 和 `builtin.singleDraw`，白板工具栏对应 `board.randomDraw` 和 `board.singleDraw`。

```csharp
host.RegisterToolbarItem(new PluginToolbarItemInfo
{
    Id = "com.example.draw.random",
    Surface = PluginToolbarSurface.Floating,
    DisplayName = "随机抽取",
    ViewFactory = () => new RandomDrawButton(),
    ReplacesBuiltinItemIds = { "builtin.randomDraw" }
});

host.RegisterToolbarItem(new PluginToolbarItemInfo
{
    Id = "com.example.draw.board-random",
    Surface = PluginToolbarSurface.Whiteboard,
    DisplayName = "随机抽取",
    ViewFactory = () => new BoardRandomDrawButton(),
    ReplacesBuiltinItemIds = { "board.randomDraw" }
});
```

替换项必须提供 `ViewFactory`。插件视图沿用原来的布局位置和显隐规则。替换不会改写工具栏配置文件，也不会把插件 ID 额外追加到配置。插件卸载、停用或初始化回滚后，内置组件按原布局重新显示。

两个“更多功能”菜单的所有内置入口都支持替换。菜单和工具栏各自按自己的布局显示按钮。例如，计时器只放在菜单里时，替换 `builtin.timer` 仍会作用于浮动栏菜单。几何图形在浮动栏和白板上分别用 `builtin.shapeDraw` 和 `board.shape`。可用 `ReplacementViewFactory` 为不同入口创建专用控件。未提供时菜单沿用 `ViewFactory`，收纳面板与独立悬浮按钮保留原生控件。

`ToolsMenu` 对应“更多功能”菜单，`CollapsedQuickPanel` 对应侧边栏收纳面板，`FloatingQuickDrawButton` 对应 ICC-CE 界面中的独立快抽按钮。宿主管理独立快抽按钮的显示开关和拖动。
一个插件项声明多个内置 ID 时，工具栏布局仍沿用各内置项的位置；同一个“更多功能”菜单中若多个内置项都映射到同一插件项，只显示一份插件视图。随机抽取和单人抽取需要不同操作时，分别注册两个插件项。

`PluginToolbarSettingInfo` 支持三类型（`ComboBox` / `Slider` / `Toggle`）：

```csharp
new PluginToolbarSettingInfo
{
    Key = "size",
    DisplayName = "大小",
    Type = PluginToolbarSettingType.Slider,
    MinValue = 1,        // Slider 最小值，默认 0
    MaxValue = 100,      // Slider 最大值，默认 100
    StepSize = 1,        // 步长，设置后吸附，默认 1
    DefaultValue = "10",
}
```

ComboBox 可用 `Options`（显示文本）+ `OptionValues`（保存值）分离：两者数量一致时 Options 当显示文本、OptionValues 当保存值；否则 Options 兼当两者。

### IPC（IPluginIpcBus）

宿主与插件（或插件间）通过 IPC 总线通信，JSON 透明传输，`IpcMessage` 结构见 `IPluginHost.cs`：

```csharp
host.RegisterIpcHandler("myMethod", args => { /* 返回 object，null 亦可 */ });
await host.Ipc.InvokeAsync("otherMethod", args, TimeSpan.FromSeconds(5));
host.Ipc.MessageReceived += (s, msg) => { ... };
```

`RegisterIpcHandler` 返回前确保未注册相同 `method`（重复注册会抛错）。IPC 只在 Initialize 之后可用。

### 安装前安全评估

```csharp
SecurityVerdict verdict = host.EvaluateTrust(packagePath, expectedSha256, declaredPluginId);
// TrustLevel: Unknown / Known / Trusted；Permissions / Reasons 用于安装前提示
```

插件包安装校验 SHA256，从非官方镜像下载的包安全等级低，宿主安装前会向用户提示。

## 宿主提供的服务（经 DI 获取）

约 45 个 `I*Service` 接口，按能力分组。插件通过 `host.GetService<T>()` 获取。

### 画布 / 墨迹

| 接口 | 能力 |
|------|------|
| `ICanvasInkService` | 画布墨迹与工具状态：读取 `CurrentTool`/`CanvasSize`，切换工具、读写墨迹 |
| `ICanvasElementService` | 画布元素：插入/移除/查询/选中任意 WPF 控件；可请求宿主旋转/删除工具栏与缩放控制点 |
| `IRecognitionService` | 墨迹识别（`PluginRecognitionEngine`，中文/英文/数学 等） |
| `IInkEffectService` | 墨迹特效（笔迹发光等） |
| `ICanvasCompositionService` | 画布合成：导出 PNG / 插入图片 / 粘贴剪贴板图 |

示例：插件无需访问 `MainWindow`/`InkCanvas` 私有成员，即可读取当前工具、画布尺寸，并插入后选中交互控件：

```csharp
var ink = host.GetService<ICanvasInkService>();
var elements = host.GetService<ICanvasElementService>();

PluginInkTool currentTool = ink?.CurrentTool ?? PluginInkTool.Pen;
Size canvasSize = ink?.CanvasSize ?? Size.Empty;

if (elements?.InsertElement(myControl) == true)
    elements.TrySelectElement(myControl, showTransformControls: true);
```

`TrySelectElement(..., showTransformControls: true)` 由宿主绑定选择/拖动/触摸事件，并管理旋转/删除工具栏与缩放控制点；插件不应自行反射获取 `inkCanvas`、`MainWindow` 或私有事件处理器。

### 通知 / 消息

| 接口 | 能力 |
|------|------|
| `INotificationService` | 应用内通知（`NotificationLevel`：Info/Warning/Error，可带点击回调 `Action`） |
| `IAnnouncementService` | 公告中心（映射 `AnnouncementCenterItem`） |
| `IQuoteService` | 名言（白板一言）轮换 |

### 系统 / 环境

| 接口 | 能力 |
|------|------|
| `IAppInfoService` | 应用信息（版本、路径） |
| `ISystemInfoService` | 系统信息（OS、CPU、内存） |
| `IScreenInfoService` | 屏幕信息（分辨率、DPI、工作区） |
| `IThemeService` | 主题检测（`PluginTheme`：Light/Dark） |
| `ITrayService` | 托盘图标控制 |
| `IWindowService` | 窗口控制（全屏切换，`FullScreenHelper`） |
| `IWindowOverviewService` | 窗口总览 |
| `IHotkeyService` | 全局热键注册 |
| `IAppRestartService` | 重启应用（带重启模式） |

### PPT / 演示

| 接口 | 能力 |
|------|------|
| `IPowerPointService` | PPT 控制（`IPPTLinkManager`，含 `GetPresentationPath`） |
| `IPresentationSourceService` | 演示源（`PresentationSourceDescriptor`，`PresentationNavigation`：上一页/下一页/跳转） |

### 数据 / 文件 / 其它

| 接口 | 能力 |
|------|------|
| `ISettingsService` | 读取/写入设置（Settings.json 的 JsonKey 结构） |
| `IConfigProfileService` | 配置方案（列表/切换） |
| `IBackupService` | 自动备份 |
| `IFileAssociationService` | 文件关联（HKCU 泛化注册，受保护扩展名黑名单；归属插件可打开派发） |
| `IFileDialogService` | 文件对话框（**无 Owner 属性**，对话框默认以主窗口为宿主） |
| `IOpenFileFormatService` | 向工具栏「打开」对话框注册可打开格式（多组，Initialize 阶段注册，卸载自动注销） |
| `IClipboardService` | 剪贴板读写（`PasteClipboardImageAsync` 返回 `Task`） |
| `IScreenshotService` | 截图 |
| `IScreenElementService` | UI Automation 只读快照：按屏幕点/窗口读取名称、AutomationId、控件类型和屏幕物理像素边界；不返回可操作的 AutomationElement |
| `ICanvasCoordinateService` | 屏幕物理像素与画布 DIP 坐标互转，处理当前 DPI、多屏和负坐标 |
| `IInkTextService` | 将文字渲染为 `StrokeCollection` 或直接作为可撤销真实墨迹插入画布 |
| `ICameraService` | 摄像头 |
| `ICameraProviderService` | 插件摄像头提供者：把插件采集的画面注册进视频展台摄像头下拉框，宿主负责预览/拍照/分辨率（见下文） |
| `INameRosterService` | 花名册 |
| `IUpdateService` | 应用更新（`PluginUpdateChannel`） |
| `IEventService` | 宿主事件订阅（`TopMostChanged`/`AppExiting`/`CanvasInkChanged` 等） |
| `IPluginCanvasGestureHandler` | 画布手势处理（作为接口由宿主识别并回调） |

## 插件摄像头提供者（camera provider，API ≥ 1.14.0）

插件把自己采集的画面（RTSP、视频展台、采集卡、屏幕采集等非 DirectShow 来源）注册成
宿主「视频展台」摄像头下拉框里的一个摄像头条目，由宿主负责全屏预览、拍照、分辨率切换、
缩放/旋转/镜像/批注与生命周期。**不需要写原生 COM、不需要注册系统级虚拟摄像头、无需管理员权限。**
完整说明见 [`docs/camera-provider.md`](../docs/camera-provider.md)。

```csharp
// Initialize 阶段注册
var cameraProvider = host.GetService<ICameraProviderService>();
cameraProvider?.RegisterProvider(new MyCameraProvider());   // 实现 IPluginCameraProvider
```

要点：

- `IPluginCameraProvider.ProviderId` 必须与插件 `manifest.Id` 一致：宿主卸载插件时按它兜底清理。
- `GetCameras()` 返回 `PluginCameraDescriptor[]`（Id / DisplayName / Capabilities），
  宿主据此填下拉框与分辨率下拉框；`DisplayName` 建议带「（插件）」后缀以便与 USB 摄像头区分。
- `StartCamera(cameraId, sink)` 启动采集并保存 `sink`；采集线程调用
  `sink.Submit(byte[] bgr24, width, height, stride, timestampMs)` 推帧。
  像素格式固定 **BGR24 / top-down**，`stride = (w*3+3)&~3`。
- `StopCamera` 应尽快返回；返回后不得再 `Submit`（`Submit` 返回 false 也意味着应停采集）。
- 分辨率下拉框由 `Capabilities` 填充；`SetCameraFormat` 返回 false 时表示不支持所请求格式，宿主保留当前采集会话，并按实际推送的帧尺寸渲染。
- 属性调节（亮度/对比度等）当前对插件摄像头不生效，展台属性滑块自动置灰。
- 与 DirectShow 虚拟摄像头路线互不冲突，可长期共存：本接口只对宿主可见，随插件安装/卸载。



插件可注册 URI 处理器，宿主把 `icc://plugin/<pluginId>/<subPath>?<query>` 派发给对应插件。

### 注册（`IPluginUriService`）

```csharp
// 必须在 Initialize 阶段注册（与 RegisterService<T> 约束一致）
var uri = host.GetService<IPluginUriService>();

// 最长前缀匹配，忽略大小写；空字符串 = 接收该插件全部子路径
uri.RegisterHandler("open", req => {
    // req.PluginId / req.Path / req.Query（键忽略大小写，值已 URL 解码）/ req.RawUri
    return true;   // true=已处理；false=宿主记「未处理」日志
});

// 主动打开深链接（受宿主设置「启用 URI 协议」控制，关闭时不生效）
uri.OpenUri("icc://settings/CanvasPage?key=inkFadeSpeedMultiplier");
```

### 宿主路由（`MainWindow_cs/MW_UriHandler.cs`）

- 开关：`Settings.Advanced.IsEnableUriScheme`（默认关闭），关闭时直接拒绝并写 Warning
- `icc://plugin/<pluginId>/<subPath>` → `HandlePluginUriNavigation` → `PluginManager.Instance.TryDispatchUri(pluginId, subPath, uri)`
- 未处理（插件未注册/未加载/处理器返回 false）仅写日志，不弹通知
- 处理器与 `OpenUri` 均在 **UI 线程**执行，可安全操作画布/窗口

## 文件关联（自定义扩展名）

插件可注册任意扩展名的 Windows 文件关联（写 `HKCU\Software\Classes`，仅当前用户，无需管理员权限）。双击该扩展名文件时系统拉起宿主 exe 并传入文件路径，宿主据此把路径派发回注册该扩展名的插件。

### 注册（`IFileAssociationService`）

```csharp
var assoc = host.GetService<IFileAssociationService>();

// extension：扩展名（可带/不带点，忽略大小写）；progId：程序标识符
// iconPath 可选；pluginId：归属插件 ID（见下）
var ok = assoc.Register(".abc", "MyPlugin.Abc", "ABC 文档", pluginId: Id);
assoc.Unregister(".abc");
assoc.IsRegistered(".abc");   // 是否已注册且命令指向宿主 exe
```

- **`pluginId` 必须传**：注册发生在 `Initialize` 之外（如设置页）时，宿主无法自动识别调用方，不传则 Windows 关联仍生效、但宿主不知道把打开的文件派发给谁（只写日志，不打开）。推荐传插件自身 `Id`（`Manifest.Id`）。`Initialize` 内调用可不传，宿主按当前加载插件识别。
- 宿主把归属插件 ID 写在扩展名注册表键的 `InkCanvasPluginId` 命名值里；注销时随键一并删除。

### 派发（宿主侧 `FileAssociationManager`）

- 冷启动或已运行实例收到该扩展名文件参数 → 宿主解析归属插件 → 构造 `icc://plugin/<pluginId>/open?path=<urlencoded>` → `PluginManager.TryDispatchUri(pluginId, "open", uri)`。
- 因此插件要接收文件打开，只需在 `Initialize` 注册子路径 `open` 的 URI 处理器，并从 `request.Query["path"]` 取文件路径：

```csharp
var uri = host.GetService<IPluginUriService>();
uri.RegisterHandler("open", req => {
    string path = req.Query.TryGetValue("path", out var p) ? p : "";
    OpenFile(path);
    return true;
});
```

- 文件打开派发**不走** `HandleUriCommand`，不受「启用 URI 协议」（`IsEnableUriScheme`）开关门禁。
- **受保护扩展名不可覆盖**：`.exe/.dll/.bat/.cmd/.com/.msi/.msp/.ps1/.vbs/.js/.scr/.lnk/.url/.htt/.hta/...` 及宿主自有 `.icstk` 等，注册返回 false。

## 打开格式（工具栏「打开」对话框）

插件可向宿主工具栏「打开」按钮的文件对话框注册额外格式，无需写注册表。

```csharp
// 必须在 Initialize 阶段注册；可多次调用注册多组
var formats = host.GetService<IOpenFileFormatService>();
formats.RegisterFormat("希沃白板课件", new[] { ".enb", ".enbx" }, path => OpenEnb(path));
formats.RegisterFormat("文档", new[] { "docx", "pdf" }, path => OpenDocument(path));
```

- 对话框第一项「所有支持的文件」= 宿主格式 + 全部插件扩展名，为默认筛选项；其后依次为宿主各格式、插件各组。
- 用户选中插件扩展名的文件时，宿主在 **UI 线程** 调用 handler；返回 `false` 或抛异常时宿主提示「墨迹打开失败」。插件格式打开后宿主不切换画布模式，界面状态由插件自行处理。
- 宿主内置扩展名（`.icstk/.xml/.zip/.uink`）不能覆盖；多个插件注册同一扩展名时先注册者生效，后注册者的该扩展名被忽略并写警告日志。
- 扩展名只允许单段（字母、数字、`_`、`-`），带不带点均可、忽略大小写。
- 插件卸载/热重载时宿主自动注销其全部格式。

## 插件目录结构（宿主侧）

| 目录 | 用途 |
|------|------|
| `Plugins/Installed/` | 已安装插件 |
| `Plugins/Packages/` | 插件安装包缓存 |
| `Plugins/Configs/` | 插件配置 |
| `Plugins/Cache/` | 插件市场缓存 |
| `Logs/Plugins/` | 日志：`<plugin-id>/` 每插件独立，`host/` 宿主 |

以上目录全部走 `App.RootPath` 解析（单文件发布下不改用 BaseDirectory/ApplicationBase）。

## 规范要点

1. **命名空间固定 `Ink_Canvas.Plugins`**，不得另起
2. 所有注册动作在 `Initialize` 内完成；`Shutdown` 释放资源
3. 插件日志只走 `host.Log/LogError`，禁止自行写文件
4. 新增服务接口 = 对外契约变更，走 NuGet 发版，同步更新插件市场
5. UI 文案做 i18n（默认/en-US/zh-ME），插件内同理
6. 修改 `InkCanvas.PluginSdk` 后构建校验：主解决方案 Debug x64 + PowerPointAddIn 双构建
7. `1.14.0` 提供打开格式服务，`1.15.0` 增加画布工具状态与元素选中 API，`1.16.0` 增加内置工具栏替换和专用视图工厂。使用替换功能的插件 manifest 应声明 `ApiVersion: 1.16.0`。
8. 屏幕截图/UIA 数据属于敏感上下文：插件默认只在用户主动触发时读取，发送到模型前应在 UI 中明确提示并提供关闭选项。
