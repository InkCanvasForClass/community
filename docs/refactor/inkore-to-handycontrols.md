# iNKORE.UI.WPF.Modern → HandyControls 重构计划

> 目标：彻底移除 `InkCanvasForClass.UI.WPF.Modern` / `iNKORE.UI.WPF`，UI 改用 [HandyControls](https://github.com/ghost1372/HandyControls)（MIT）。
> 原则：**不写兼容层**。不复制 iNKORE 的类型、不镜像其命名空间、不做 `ui:SettingsCard` 的 API 仿制品。缺失的能力用 HandyControls 原生控件 + 自家样式/基类重新实现。
> 策略：先把设置后端与设置窗口解耦 → 新建 HandyControls 设置窗口与旧窗口共存 → 逐页迁移 → 全量迁移后删除旧窗口与旧包。

---

## 0. 结论速览

| 项 | 结论 |
|---|---|
| 可行性 | 可行。HandyControls 的 TFM 已包含 `net10.0-windows`（源码 `TargetFrameworks` 实测存在），MIT 与本仓库 GPL-3.0 兼容 |
| 最大工作量 | 设置窗口（47 个 XAML / 41 个页面 / 61 个导航项 / 160 处 `LabeledSettingsCard`）+ OOBE（`OobeWindow.xaml` 单文件 65 处控件引用） |
| 最大风险 | HandyControls 的 `Themes/Theme.xaml` 是**全局隐式样式**（会给原生 Button/TextBox/ComboBox/Menu/ScrollBar 等套上手写模板），全应用外观会变 |
| 缺失控件 | HandyControls 没有 SettingsCard / SettingsExpander / NavigationView / InfoBar / FontIcon / ToggleSwitch / ContentDialog / TitleBar / ThemeManager / ElementTheme / ThemeKeys，需按第 3 节映射重新实现界面 |
| 对外契约 | `InkCanvas.Controls`（已发布 NuGet）的公共 API 泄漏了 iNKORE 类型（`LabeledSettingsCard.Icon : FontIconData?`、`LabeledSettingsCard.ToggleSwitchControl : iNKORE…ToggleSwitch`），必须带版本号变更 + 插件市场通知 |
| 建议工期 | 约 45～60 人日；3 人并行约 4～5 周（含验收） |

---

## 1. 现状测量（本仓库实测）

### 1.1 依赖位置（只有两处，改动点集中）

| 文件 | 行 | 引用 |
|---|---|---|
| `Ink Canvas/InkCanvasForClass.csproj` | 130 | `InkCanvasForClass.UI.WPF.Modern` 0.11.0-icc.7df536a（fork，程序集名仍是 `iNKORE.UI.WPF.Modern`） |
| `Ink Canvas/InkCanvasForClass.csproj` | 131 | `iNKORE.UI.WPF` 1.2.8（提供 `FontIconData`、`SimpleStackPanel`、`ColorPicker` 等基础包） |
| `InkCanvas.Controls/InkCanvas.Controls.csproj` | 40-48 | 同上两个包（该工程打包后会把这俩写进 nuspec 依赖） |

`InkCanvas.PluginSdk` 与 `InkCanvas.PPTAgent.Contracts` **不**引用 iNKORE —— 插件 SDK 契约是干净的，不受影响。

### 1.2 XAML 面

| 指标 | 数量 |
|---|---|
| `.xaml` 总数（两个工程） | 126（`Ink Canvas` 112 + `InkCanvas.Controls` 14） |
| 声明 `xmlns:ui`（iNKORE Modern） | 16 个文件 |
| 声明 `xmlns:ikw`（iNKORE 基础包） | 16 个文件 |
| `ui:SettingsCard` | 61 |
| `ui:SettingsExpander` | 30 |
| `ui:FontIcon` | 42 |
| `ui:ToggleSwitch` | 8 |
| `ui:Page`（页面根元素） | 7 |
| `ikw:SimpleStackPanel` | 45 |
| `ui:NavigationViewItem` / `.Icon` / `.MenuItems` / `.InfoBadge` | 61 / 62 / 8 / 4 |
| 带现代窗口外框的窗口 | 17（`ThemeManager.IsThemeAware` 12、`WindowHelper.UseModernWindowStyle` 13、`TitleBar.Height` 16、`TitleBar.SystemOverlayRightInset` 7、`WindowHelper.CornerStyle` 7、`WindowHelper.SystemBackdropType` 10） |

### 1.3 C# 面（按类型引用次数）

| 类型 | 次数 | 备注 |
|---|---|---|
| `Controls.ToggleSwitch` | 48 | 多为 `IsOn` / `Toggled` / `OffContent` |
| `Controls.Page` | 40 | 设置页根类型 |
| `Common.IconKeys`（`FluentSystemIcons` 9 / `SegoeFluentIcons` 1） | 33 | 字形枚举 |
| `Controls.MessageBox` | 25 | 已收敛到 `Ink Canvas/Helpers/MessageBoxHelper.cs` 一处 |
| `Controls.FontIcon` | 18 | |
| `Controls.ContentDialog` | 9 | `ShowAsync` |
| `ElementTheme` | 17 | 主题判断 |
| `ThemeManager`（`SetRequestedTheme` 3、`Current.ApplicationTheme`、`GetActualTheme`） | 主线在 `Helpers/ThemeHelper.cs` | 详见 §5 |
| `Controls.NavigationViewItem` / `NavigationView` / `NavigationViewPaneDisplayMode` | 5 / 2 / 2 | 设置窗口 |
| `iNKORE.UI.WPF.Controls.SimpleStackPanel` | 5 | |
| `Controls.ContentDialogButton`、`Controls.Helpers.WindowHelper`、`Controls.ListViewItem` 等 | 各 1～3 | |

### 1.4 设置窗口与 OOBE 是重灾区

- `Ink Canvas/Windows/SettingsViews/SettingsWindow.xaml`：`ui:NavigationView` 三层导航 + 自定义标题栏 + 覆盖 `NavigationViewContentMargin` 等模板资源；`SettingsWindow.xaml.cs` 内 `_pageTypes` 字典注册 40 个页面类型，另有 `_pages` 实例缓存、`_pluginPages`。
- `OobeWindow.xaml`：单文件 65 处 iNKORE 控件/属性引用（`LabeledSettingsCard` + `SettingsCard` + `FontIcon` + 外框属性）。
- 24 个 XAML 里共 160 处 `controls:LabeledSettingsCard`（`InkCanvas.Controls` 自有控件，内部包着 `ui:SettingsCard` + `ui:ToggleSwitch`）。

---

## 2. 目标架构（无兼容层）

```
Ink Canvas (WPF net10.0-windows)
 ├─ HandyControl（NuGet，MIT）            ← 唯一第三方 UI 依赖
 │    · Themes/Theme.xaml（Skin/样式/走全局隐式样式）
 │    · Card / Expander / ToggleBlock / SimpleStackPanel / MessageBox / Dialog
 │    · Growl / NotifyIcon / NumericUpDown / ColorPicker / SideMenu / Drawer
 ├─ InkCanvas.Controls（本仓库，GPL-3.0）  ← 自有控件，非兼容层
 │    · LabeledSettingsCard（内部改为 hc:Card + hc:ToggleBlock）
 │    · 工具栏/弹层按钮、ModernWindow 基类、DialogWindow
 └─ Ink Canvas/Styles/                   ← 本仓库样式与 token
      · SettingsRow.xaml / Tokens.xaml / Glyphs.xaml
```

**"不使用兼容层"的具体含义（验收红线）**

1. 不新增 `iNKORE.*` 命名的类型，不做 `ui:` 前缀重定向到自家命名空间。
2. 不为 iNKORE 的控件属性名/枚举名做 1:1 复刻（例如不再提供 `ElementTheme`、`FontIconData`、`ThemeKeys`）。
3. 每个使用点都要按 HandyControls 的控件模型改写一次，允许改 XAML 结构与 C# 调用签名。
4. 允许保留/改造**项目自有**控件（`LabeledSettingsCard`、`LabeledToggleSwitch`、工具栏按钮、弹层壳）；它们只改内部实现与必要属性类型。

---

## 3. 控件映射总表

| 现有（iNKORE） | 使用量 | HandyControls 目标 | 改写方式 |
|---|---|---|---|
| `ui:SettingsCard` | 61 | `hc:Card`（`Header`/`Content`/`Footer`）或 `Border` + 两列 `Grid` | 用 `Ink Canvas/Styles/SettingsRow.xaml` 中的 `DataTemplate`/`Style` 统一行布局（标题+描述左、操作右），页面内直接写 `hc:Card` |
| `ui:SettingsExpander` | 30 | `hc:Expander`（HandyControl 只提供样式，控件是原生 `Expander`） | `<Expander hc:Expander…>` + 内部 `hc:Card` 行 |
| `ui:ToggleSwitch` | 8 + 48 C# | `hc:ToggleBlock`（`IsChecked` / `Checked`/`Unchecked` / `CheckedContent`） | `IsOn`→`IsChecked`；`Toggled` 处理器改 `RoutedEventHandler(IsChecked)` 或 `Checked` 事件 |
| `ui:FontIcon` | 42 + 18 C# | `TextBlock`（`FontFamily="Segoe Fluent Icons"` + `Text="&#xE7B8;"`） | `Ink Canvas/Styles/Glyphs.xaml` 提供 `FluentIconStyle` + 字形常量类 `Glyphs`（约 15 个字形） |
| `ui:Page`（页面根） | 7 XAML + 40 C# | `UserControl` | 页面类改继承 `UserControl`，删 `Title` 依赖 |
| `ui:NavigationView` + `NavigationViewItem`/`InfoBadge`/分隔/分组 | 61 项 | `hc:SideMenu`（若分组/折叠能力不足则 `TreeView` + hc 项样式） | 新窗口重画导航；`MenuItems` 层级→SideMenu 分组；`InfoBadge`→项内 `hc:Badge` |
| `ui:ContentDialog` | 9 | `hc:Dialog`（`Dialog.Show(container,…)`）或新建 `InkCanvas.Controls/Dialogs/DialogWindow` | 简单确认用 `hc:MessageBox`；带自定义内容用新 `DialogWindow.ShowAsync` |
| `ui:MessageBox` | 25（全走 `MessageBoxHelper`） | `hc:MessageBox` | 只改 `Ink Canvas/Helpers/MessageBoxHelper.cs` 内部：按钮/图标枚举映射到 `MessageBoxButton`/`MessageBoxImage` |
| `ui:HyperlinkButton` | 2 | `TextBlock`+`Hyperlink` 或 hc 链接样式 | 手工替换 |
| `ikw:SimpleStackPanel` | 45 | `hc:SimpleStackPanel`（同名控件，`Spacing`/`Orientation` 一致） | 仅换前缀与 xmlns |
| `ui:ThemeManager.*` / `ElementTheme` / `ApplicationTheme` | 23+ 处 | `HandyControl.Themes.Theme`（`Skin`: Default/Dark/Violet、`SyncWithSystem`、`AccentColor`） | 重写 `Helpers/ThemeHelper.cs`；窗口级 `IsThemeAware`→订阅应用主题事件手动刷 `Theme.Skin`（见 §5） |
| `ui:WindowHelper.*` / `ui:TitleBar.*` | 17 窗口 | 新基类 `InkCanvas.Controls/Windows/ModernWindow.cs`（DWM P/Invoke：圆角、暗色边框、Mica/Acrylic、最大化留白） | 窗口 XAML 的 attached 属性全删，改 `<ctl:ModernWindow …>` + `TitleBarArea` |
| `ui:ThemeKeys.*`（20 个 brush key） | 20 | `Ink Canvas/Styles/Tokens.xaml` 自定 key（`DynamicResource`）或直接用 hc 资源键 | 逐处替换 key 名；深色/浅色两套值 |
| `ui:ThemeResources` / `ui:XamlControlsResources`（`App.xaml`） | 1 | `SkinDefault.xaml` + `Theme.xaml`（+ 可选 `SkinDark.xaml`） | 见 §5.1 |
| `FluentSystemIcons` / `SegoeFluentIcons` 枚举 | 33 | `Glyphs` 静态类（char 常量） | `{x:Static ui:SegoeFluentIcons.Info}` → `{x:Static loc:Glyphs.Info}` |

---

## 4. 阶段计划

### 阶段 0 —— 准备与验证（1～2 人日）

1. **验证包可用性**（当前机器 DNS 屏蔽 nuget.org，需在开发机上执行）：
   ```bash
   dotnet package search HandyControls --exact-match   # 确认实际包 ID
   # 或临时工程：dotnet add package <ID> -v 3.7.0 && dotnet build
   ```
   确认三件事：包 ID（源码 `PackageId` 是 `HandyControl`，ghost1372 发布 ID 可能是 `HandyControls`）、最新版本号、是否含 `net10.0-windows` 资产。
2. 新建分支 `refactor/handycontrols`（`main` 保持可发版）。
3. **外观基线**：截图 17 个窗口 + 47 个设置页 + 托盘菜单 + 4 个工具栏弹层，存 `docs/refactor/baseline/`，作为回归对照。
4. **构建门禁**：沿用 `rules/build.md` 的 `dotnet build "Ink Canvas.sln" -c Debug -p:Platform=x64`，每个 PR 必须绿。
5. 在 `App.xaml` 之外先做一个 `spike` 分支验证：合并 `SkinDefault.xaml`+`Theme.xaml` 后，主窗口/工具栏/设置页的外观差异有多大（这决定 §9 风险 R1 的工时）。

**出口标准**：包能装上、样例 `hc:Card`+`hc:ToggleBlock` 能渲染、spike 截图评审通过、分支与门禁就绪。

---

### 阶段 1 —— 设置后端与设置窗口解耦（3～4 人日，用户指定为第一步）

目标：`SettingsWindow` 从"页面类型的持有者"退化为"一个 UI 外壳"，页面集合与导航意图抽到无 UI 依赖的注册表。**此阶段不改任何视觉、不碰 iNKORE**。

新增目录 `Ink Canvas/Settings/`：

```csharp
// SettingsPageDescriptor.cs —— 一个设置页的静态描述
public sealed class SettingsPageDescriptor
{
    public string Tag { get; init; }            // "CanvasPage"
    public Type PageType { get; init; }         // typeof(CanvasPage)
    public string TitleKey { get; init; }       // i18n key
    public string GroupKey { get; init; }       // 导航分组
    public string Glyph { get; init; }          // 图标（阶段 5 前仍可放字形 char）
    public bool Hidden { get; init; }           // WhiteboardTipsPage / PPTPageFlipPreviewPage 这类无导航项
}

// SettingsPageRegistry.cs —— 唯一注册点（内容从 SettingsWindow 的 _pageTypes 搬过来，40 项）
public static class SettingsPageRegistry
{
    public static IReadOnlyList<SettingsPageDescriptor> All { get; }
    public static SettingsPageDescriptor Find(string tag);
    public static IReadOnlyList<SettingsPageDescriptor> Groups(...);
    public static void RegisterPluginPage(string tag, Type type, PluginInfo info); // 插件页动态注册
}

// ISettingsPageHost.cs —— 页面需要的宿主服务（避免页面直接摸 Window/App）
public interface ISettingsPageHost
{
    object Settings { get; }             // 现有 Settings 单例
    string DeepLinkKey { get; }          // icc://settings/<Tag>?key=…
    PluginInfo CurrentPlugin { get; }
    void RequestRestart();
    void ShowToast(string message);
}

// SettingsRoute.cs —— 打开设置窗口的唯一入口（托盘/菜单/深链接都用它）
public static class SettingsRoute
{
    public static bool Open(string pageTag = null, string deepLinkKey = null, PluginInfo plugin = null);
}
```

改造点：

1. `SettingsWindow.xaml.cs` 的 `_pageTypes` 改为从 `SettingsPageRegistry.All` 派生（行为不变，`_pages` 缓存逻辑保留）。
2. `MainWindow_cs/MW_UriHandler.cs` 的 `HandleUriSettingsNavigation` 改为只调 `SettingsRoute.Open(tag, key)`，不直接依赖窗口类型。
3. 页面构造签名统一为无参（`Activator.CreateInstance`），插件页通过 `ISettingsPageHost.CurrentPlugin` 取上下文（现在是构造函数塞 `CurrentPlugin` 的地方要改）。
4. `SettingsBinder` 不动（它是数据绑定辅助，与 UI 框架无关）。

**出口标准**
- `SettingsWindow.xaml.cs` 内不再出现任何具体页面类型名；`grep -r "typeof(.*Page)" SettingsWindow.xaml.cs` 为空。
- 47 个设置页全部可打开；`icc://settings/CanvasPage?key=inkFadeSpeedMultiplier` 深链接可用；插件设置页可打开。
- `dotnet build … -c Debug -p:Platform=x64` 通过，无视觉变化。

---

### 阶段 2 —— 新建 HandyControls 设置窗口，与旧窗口共存（3～4 人日）

新增（旧窗口一行不动）：

```
Ink Canvas/Windows/SettingsViewsNext/
  HandySettingsWindow.xaml(.cs)     ← 新外壳
  Controls/HandyNavItem.cs          ← 导航项模型（绑定用）
```

结构建议：

- 根：`hc:Window`（或阶段 5 才落地的 `ModernWindow`；本阶段先用普通 `Window` + `WindowChrome` 最小实现，避免阻塞）。
- 左侧导航：`hc:SideMenu`（若分组/折叠/选中同步不足，改 `TreeView` + `ItemContainerStyle`）；数据源直接绑 `SettingsPageRegistry`，不需要第二份页面清单。
- 右侧：`ContentControl` + 页面实例缓存（把旧窗口 `_pages` 的字典逻辑抽成 `SettingsPageCache` 共用）。
- 顶部：标题 + 搜索框（可选，后续）。
- 主题：接 `HandyControl.Themes.Theme`（见 §5），先在窗口级验证深浅色切换。

共存开关（这是特性开关，不是兼容层）：

```csharp
// SettingsRoute.Open 内部
var useNew = SettingsManager.Settings.Advanced.UseHandySettingsUi; // 默认 false
return useNew ? HandySettingsWindow.Open(tag, deepLinkKey, plugin)
              : SettingsWindow.Open(tag, deepLinkKey, plugin);
```

迁移期规则：**新窗口只挂已迁移页面**；未迁移页面在新窗口里显示占位（"此页面仍在旧界面"）并引导回旧窗口。旧窗口始终能打开全部页面 —— 保证任意时刻可发版。

本阶段先用 2 个页面打通链路：`HomePage`、`AboutPage`（内容简单、无 IO）。

**出口标准**：开关两态都能打开设置；深链接在两态下都定位到页面；两个窗口共用同一份 `SettingsPageRegistry`；构建通过。

---

### 阶段 3 —— 设置页逐页迁移（15～20 人日，可多人并行）

每页的固定动作（写进 PR 模板）：

1. 根元素 `ui:Page` → `UserControl`，删 `Title`。
2. `ui:SettingsCard` → `hc:Card`（套 `SettingsRow` 样式）；开关行 → `controls:LabeledSettingsCard`（其内部已在阶段 3 前置改造，见下）。
3. `ui:SettingsExpander` → `Expander` + hc 样式。
4. `ui:FontIcon` → `TextBlock` + `Glyphs`。
5. `ikw:SimpleStackPanel` → `hc:SimpleStackPanel`。
6. `ui:ThemeKeys.*` → `Ink Canvas/Styles/Tokens.xaml` 的新 key。
7. 页内 `MessageBox` / `ContentDialog` 调用按阶段 5 的规则改（可先在页内用 `hc:MessageBox`）。
8. 该页在两套窗口里都能打开（旧窗口仍加载同一 `UserControl`）。

**前置改造（阶段 3 第一批之前必须完成，1～2 人日）**
`InkCanvas.Controls/LabeledSettingsCard.xaml` 内部换实现：`ui:SettingsCard`+`ui:ToggleSwitch` → `hc:Card`+`hc:ToggleBlock`；公共 API 变更：

| 成员 | 现在 | 改为 |
|---|---|---|
| `Icon` | `FontIconData?`（iNKORE） | `string`（字形字符，如 `"\uE7B8"`）或 `Glyphs` 常量 |
| `ToggleSwitchControl` | `iNKORE…ToggleSwitch` | 删除，或返回 `ToggleBlock`（`public ToggleBlock Switch => Toggle;`） |
| 其余（`Header/Description/IconSource/HeaderIcon/IsOn/SwitchName/ShowWhen/Toggled`） | — | 保持不变（160 处调用不动） |

→ 这构成 `InkCanvas.Controls` NuGet 的破坏性变更：版本升到 `0.2.0`（或按 NBGV 自动升），并在插件市场/README 发迁移说明。

**批次划分（按风险递增，每批可独立发版）**

| 批 | 页面 | 说明 |
|---|---|---|
| A（样板） | About、FriendlyLinks、Announcement、Update、WhiteboardTips | 内容静态为主，先定样式模板 |
| B（表单） | Canvas、Appearance、Window、Startup、Advanced、Performance、Privacy、Security | 量大但结构统一，验证 ComboBox/Slider 与 hc 样式的兼容（注意规则：ComboBox 不设宽度） |
| C（列表/编辑） | Toolbar、ToolbarAppearance、ToolbarMenu、BoardToolbar、BoardAppearance、BoardMenu、Hotkey、Sidebar、Clock | 含 `ListView`/`ItemsControl`、拖拽（gong-wpf-dragdrop），风险中 |
| D（数据/IO/插件） | Storage、Backup、CloudStorage、Debug、Notification、AnnouncementCenter、RandomDraw、PowerPoint、AutomationWorkflow、InkRecognition、Experimental、Home、FloatingBarTheme、FloatingBarThemeMarket、Plugin、PluginMarketplace、PluginMarketSourcesWindow、PluginSettings、Settings、PPTPageFlipPreview、FloatingBarTheme… | 含进度/异步/列表，放最后 |

**出口标准**：所有设置页 XAML 内 `ui:`/`ikw:` 前缀为 0（`grep` 校验已写进 CI 脚本或 PR 检查）；新旧窗口都能打开全部页面；外观与基线截图评审通过。

---

### 阶段 4 —— OOBE 窗口迁移（3～4 人日）

`Ink Canvas/Windows/OobeWindow.xaml`（65 处）+ `OobeWindow.xaml.cs`（6 处）+ `OobePresetWindow.xaml`（7 处）+ OOBE 内嵌的 `LabeledSettingsCard` 全部改造；复用阶段 3 的 `SettingsRow` 样式与 `LabeledSettingsCard`。

要点：OOBE 是首次启动向导，**必须能离线跑通**；先确认它不依赖设置窗口实例（当前 `SettingsRoute` 重构后应已解耦）。

**出口标准**：全新配置（清 `%LOCALAPPDATA%InkCanvas`）下 OOBE 全流程可走完；深色/浅色两种系统主题下外观正常。

---

### 阶段 5 —— 全局剩余面（10～14 人日）

1. **窗口外框（17 窗口）**：新增 `InkCanvas.Controls/Windows/ModernWindow.cs`（`Window` 子类）+ `WindowChromeHelper`（DWM：`DwmSetWindowAttribute` 圆角/暗色、`Mica/Acrylic` backdrop、最大化留白、`SetTopmost`/`WS` 工具）。窗口 XAML 删除 `ui:ThemeManager.*`/`ui:WindowHelper.*`/`ui:TitleBar.*`，改根元素与自定义标题栏区域。
   不建议逐个改 `hc:Window`（它的 `NonClientAreaContent` 模板要求重排 17 个窗口的布局，风险高于新基类）。
2. **MessageBox（25 处）**：只改 `Ink Canvas/Helpers/MessageBoxHelper.cs` 内部 → `hc:MessageBox.Show(owner, msg, caption, button, image)`，返回值映射 `MessageBoxResult`；`GetDefaultOwner` 逻辑保留。
3. **ContentDialog（9 处）**：新建 `InkCanvas.Controls/Dialogs/DialogWindow.cs`（`Window` + 遮罩 + 主/次/关闭按钮，`Task<DialogResult> ShowAsync()`），替换 `ContentDialog` 调用；简单确认直接 `hc:MessageBox`。
4. **ToggleSwitch（8 XAML + 48 C#）**：`hc:ToggleBlock`；弹层内的开关（`GesturePopupContent`、`PenPalettePopupContent`、`BoardRoamingPopupContent`、`ShapeDrawPopupContent`）一并改。
5. **SimpleStackPanel（45）**：换 `hc:SimpleStackPanel`（只改 xmlns 与标签前缀）。
6. **FontIcon（42+18）**：`Glyphs` 常量 + `FluentIconStyle`；XAML 里 `<ui:FontIcon Icon="{x:Static ui:SegoeFluentIcons.Info}"/>` → `<TextBlock Style="{StaticResource FluentIconStyle}" Text="{x:Static loc:Glyphs.Info}"/>`。
7. **App.xaml 托盘菜单**：`SysTrayMenu` 的 `ikw:SimpleStackPanel` → `hc:SimpleStackPanel`；`ui:ThemeManager.RequestedTheme="Light"` 删除（托盘菜单跟随系统主题，用 hc 主题）。
8. **ThemeKeys（20 key）**：逐处替换为 `Tokens.xaml` 的新 key。

**出口标准**：全仓 `grep -r "iNKORE" --include=*.xaml --include=*.cs` 为 0（除本计划文档）；17 窗口外观/圆角/暗色/backdrop 与基线一致或按评审接受差异。

---

### 阶段 6 —— 拆除与文档（2 人日）

1. 删 `Ink Canvas/InkCanvasForClass.csproj` 第 130-131 行的两个 `PackageReference`。
2. 删 `InkCanvas.Controls/InkCanvas.Controls.csproj` 第 40-48 行的两个 `PackageReference`；确认 `dotnet pack` 后 nuspec 依赖只剩 `HandyControl`。
3. 删旧 `SettingsWindow.xaml(.cs)`（阶段 2 起已并行，确认无调用残留后删除）。
4. 重写 `rules/xaml_controls.md`、`rules/settings_pages.md`（`ui:SettingsCard` 等描述 → `hc:Card`/`LabeledSettingsCard`/`hc:SideMenu` 新规则）。
5. 更新 `Manual.md` / `UpdateLog.md`（对外披露 UI 框架变更）。
6. `dotnet restore` 后清理 `obj/bin` 与 lock 文件（`packages.lock.json` 会因依赖变动重写，注意 `RestorePackagesWithLockFile`）。

---

## 5. 主题与资源体系

### 5.1 App.xaml 引导

```xml
<ResourceDictionary.MergedDictionaries>
    <!-- HandyControls 3.7.0 真实结构（已用 ilspycmd 反编译核实）：
         ThemeResources = 浅色/深色色板（Themes/Basic/Colors/Light|Dark.xaml 由它按 RequestedTheme 合并）；
         Theme = 控件样式 Themes/Theme.xaml，含全局隐式样式，只在窗口级需要时合并。 -->
    <hc:ThemeResources/>
    <hc:Theme/>
    <!-- 自有 token/样式放在最后，便于覆盖 hc 默认值 -->
    <ResourceDictionary Source="Styles/Tokens.xaml"/>
    <ResourceDictionary Source="Styles/SettingsRow.xaml"/>
    <ResourceDictionary Source="Resources/IconImageDictionary.xaml"/>
    <ResourceDictionary Source="Resources/DrawShapeImageDictionary.xaml"/>
    <ResourceDictionary Source="Resources/SeewoImageDictionary.xaml"/>
    <ResourceDictionary Source="Resources/FloatingBarThemeFallback.xaml"/>
</ResourceDictionary.MergedDictionaries>
```

删除 `<ui:ThemeResources/>`、`<ui:XamlControlsResources/>`、`FontFamily` 中指向 iNKORE 的 `ContentControlThemeFontFamily`（改用自有 `GlobalUIFontFamily`）。

### 5.2 ThemeHelper 重写（唯一主题入口）

| 现在 | 改为 |
|---|---|
| `ThemeManager.Current.ApplicationTheme = ApplicationTheme.Dark` | `HandyControl.Themes.ThemeManager.Current.ApplicationTheme`（同名 API，3.7.0 已核实存在），仍收口到自有 `ThemeHelper` |
| `ThemeManager.SetRequestedTheme(window, ElementTheme.Dark)` | `HandyControl.Themes.ThemeManager.SetRequestedTheme(FrameworkElement, ElementTheme)`（**3.7.0 有**：内部 `ThemeResources.Current.ApplyElementTheme(element.Resources, theme)` 换色板）→ 设置窗可保留窗口级主题 |
| `ThemeManager.GetActualTheme(window)` | `ThemeManager.GetActualTheme(FrameworkElement)`（3.7.0 有）+ `AddActualThemeChangedHandler` |
| `ThemeManager.Current.AccentColor = accentColor` | `ThemeManager.Current.AccentColor = brush`（3.7.0 有）；跟随系统用 `UsingSystemTheme` / `UsingWindowsAppTheme` |
| `Settings.Appearance.Theme`（Light/Dark/System） | 保留；System → `ThemeManager.Current.UsingWindowsAppTheme = true` |
| 插件侧 `ThemeService`（已抽象成 `PluginTheme`） | 不变（这是插件契约，继续对外只暴露 `PluginTheme`） |

### 5.3 深浅色差异补偿

HandyControl 的 Dark 皮肤（`SkinDark.xaml`）覆盖其自身控件，但**不会**覆盖本项目里硬编码的颜色（`FloatBarForeground` 等 76 处自定义资源）。策略：`Tokens.xaml` 按 `Skin` 提供两套值，用一个 `ThemeDictionaries`（`ResourceDictionary.ThemeDictionaries` 是 UWP 概念，WPF 不支持）→ 实际做法：`ThemeHelper` 在切 Skin 时同时替换 `Tokens.light.xaml`/`Tokens.dark.xaml` 两个字典。这一项**必须在阶段 2 就验证**，否则阶段 5 会返工。

---

## 6. 窗口外框（阶段 5 详设）

`InkCanvas.Controls/Windows/ModernWindow.cs`：

- `TitleBarHeight`（默认 48）、`ExtendViewIntoTitleBar`、`TitleBarArea`（`ContentPresenter` 供 XAML 填标题内容）、`SystemOverlayRightInset`。
- DWM：`DwmSetWindowAttribute(DWMWA_WINDOW_CORNER_PREFERENCE)` 圆角、`DWMWA_USE_IMMERSIVE_DARK_MODE` 暗色、`DwmExtendFrameIntoClientArea` + `MicaController/AcrylicController`（Vortice/Windows.UI.Composition 已可用，项目已有 `LiquidGlassMagHost` 经验）实现 `SystemBackdropType`（None/Acrylic10/Mica…）。
- 最大化留白：`WM_GETMINMAXINFO` 或 `WindowChrome.ResizeBorderThickness`。
- 工具方法：`SetTopmost/SetNotTopmost/IsWindowReady/GetHwnd`（替换 `WindowHelper` 的成员调用点）。

迁移顺序：`SettingsWindow`/新设置窗口 → `CrashWindow`（最简单，先验证）→ `OobeWindow` → `MainWindow`（最复杂，最后）→ 其余 13 个。

---

## 7. 图标方案

- 新增 `Ink Canvas/Styles/Glyphs.xaml`：

```xml
<Style x:Key="FluentIconStyle" TargetType="TextBlock">
    <Setter Property="FontFamily" Value="Segoe Fluent Icons,Segoe MDL2 Assets"/>
    <Setter Property="FontSize" Value="16"/>
    <Setter Property="VerticalAlignment" Value="Center"/>
    <Setter Property="HorizontalAlignment" Value="Center"/>
</Style>
```

- 新增 `Ink Canvas/Helpers/Glyphs.cs`：`public static class Glyphs { public const string Info = "\uE946"; … }`（只收实际用到的 ~15 个：Camera、Crop、ChevronUp/Right/Left/Down、ImageMultiple、Options、ArrowClockwise、DocumentBulletList、Video、TouchPointer、Sync、FullScreen、Info…）。
- 现有 `Resources/IconImageDictionary.xaml`、`DrawShapeImageDictionary.xaml` 是图片资源，与本次无关，不动。

---

## 8. 规则与文档更新（随阶段交付，不后补）

| 文件 | 变更 |
|---|---|
| `rules/xaml_controls.md` | `ui:SettingsCard` 段落全部改 `hc:Card`/`Expander`/`LabeledSettingsCard` 新写法；补 "禁止使用 iNKORE 前缀"、"图标用 `Glyphs`" |
| `rules/settings_pages.md` | `_pageTypes` 描述改 `SettingsPageRegistry`；补新窗口与共存开关、页面 PR 清单 |
| `rules/plugin_sdk.md` | 补 `InkCanvas.Controls` 破坏性变更通告（`Icon` 类型、`ToggleSwitchControl` 移除） |
| `rules/build.md` | 补 "PR 必须 grep 校验无 `iNKORE`/`ui:` 残留" 的检查命令 |
| `UpdateLog.md` | 记录 UI 框架变更与外观差异说明 |

---

## 9. 风险与缓解

| # | 风险 | 影响 | 缓解 |
|---|---|---|---|
| R1 | `Theme.xaml` 全局隐式样式改掉全应用外观（按钮/滚动条/菜单/DataGrid） | 高 | 阶段 0 spike 先量化；`Styles/HandyOverrides.xaml` 最后合并以夺回控制权；控件级 `Style` 显式指定；基线截图逐窗口评审 |
| R2 | 包 ID / 版本不确定（源码 `HandyControl` vs 发布 `HandyControls`） | 中 | 阶段 0 第一条命令验证；不确定就锁 `HandyControl 3.6.x`（源码版本） |
| R3 | 深色模式不彻底（自绘颜色 76 处） | 高 | 阶段 2 完成 `Tokens` 双字典机制；阶段 3 每页在深浅两色下验收 |
| R4 | 41 个设置页 × 160 张卡片手工改，量大且易漏 | 高 | 批次化 + 页级冒烟脚本（遍历 Registry 实例化每页）；PR 模板清单 |
| R5 | `InkCanvas.Controls` 破坏性变更影响插件 | 中 | 版本号提升 + README/插件市场公告；尽量只改 `Icon`/`ToggleSwitchControl` 两处 |
| R6 | 导航控件缺失（无 NavigationView），`hc:SideMenu` 能力未知 | 中 | 阶段 2 先做 2 小时 `SideMenu` 能力验证；不行就 `TreeView`+样式（等价可控） |
| R7 | 启动性能（Theme.xaml 1MB，实测资源字典体量大） | 低-中 | 测量启动耗时基线；必要时按窗口懒加载 `hc` 字典（`ThemeResources` 局部合并） |
| R8 | 迁移期两套窗口/两套主题逻辑并存导致状态不同步 | 中 | 单一 `SettingsPageRegistry` + 单一 `ThemeHelper`；开关只决定外壳 |
| R9 | 长分支合并冲突（阶段 3 会碰 41 个页面） | 中 | 按批短分支 + 主干每日合并；阶段 1/2 完成后先合主干 |

---

## 10. 验收清单

**自动**
- [ ] `dotnet build "Ink Canvas.sln" -c Debug -p:Platform=x64` 通过（Debug + Release 各一次）
- [ ] `dotnet pack InkCanvas.Controls` 的 nuspec 依赖只含 `HandyControl`
- [ ] CI/grep 断言：`iNKORE`、`xmlns:ui`、`xmlns:ikw` 全仓为 0
- [ ] 页面冒烟：遍历 `SettingsPageRegistry.All` 逐页实例化，捕获异常（新增一个 `InkCanvas.PopupDiagnostics` 风格的小测试）
- [ ] `packages.lock.json` 已重新生成且 diff 合理

**手工**
- [ ] 17 个窗口：圆角、暗色边框、最大化留白、标题栏拖拽/双击/按钮
- [ ] 深浅色切换（含"跟随系统"）后所有设置页、OOBE、托盘菜单无残留浅色/深色块
- [ ] 47 个设置页 × 2 主题 打开无异常，卡片布局与基线一致
- [ ] `icc://settings/<Page>?key=<Key>` 深链接定位 + 高亮
- [ ] 插件设置页（含 `CurrentPlugin` 上下文）正常
- [ ] OOBE 全新配置全流程
- [ ] 托盘菜单、4 个工具栏弹层、浮动工具栏、PPT 相关窗口
- [ ] 启动耗时与内存对比基线（无明显退化）

---

## 11. 工作量与排期

| 阶段 | 人日 | 依赖 |
|---|---|---|
| 0 准备/验证 | 1～2 | — |
| 1 设置后端解耦 | 3～4 | 0 |
| 2 新设置窗口（共存） | 3～4 | 1 |
| 3 设置页迁移（41 页） | 15～20 | 2 |
| 4 OOBE | 3～4 | 3 |
| 5 全局剩余面（窗口/消息/开关/图标/主题键） | 10～14 | 3（可与 3 并行尾段） |
| 6 拆除与文档 | 2 | 5 |
| 7 验收/灰测/修复 | 3～5 | 6 |
| **合计** | **40～55 人日** | 单人 8～11 周；3 人并行 4～5 周 |

---

## 12. 待确认

1. ~~HandyControls 的实际 NuGet 包 ID 与最新版本~~ —— 已确认：包 ID `HandyControls`（ghost1372 fork，MIT），最新 3.7.0，含 `lib/net10.0`，无传递依赖；已加进 `Ink Canvas/InkCanvasForClass.csproj`。
2. 是否接受外观变化（HandyControls 的按钮/滚动条/菜单风格 ≠ WinUI）——新设置窗口已按 hc 风格落地，待用户最终目视确认；若要求更接近 WinUI，可再加一轮 "覆盖字典"（估 +5 人日）。
3. `InkCanvas.Controls` 破坏性变更的发布节奏：与新框架同版本发布，还是先发一个过渡版？
4. ~~`hc:SideMenu` 是否满足设置导航（分组/折叠/徽标/选中同步）~~ —— 结论：SideMenu 的折叠分组观感不佳，已改为自绘导航（文字分节 + 扁平 `SettingsNavItem`），见阶段 2/3 进展。
---

## 13. 实施进展（滚动更新）

### 2026-11-28

**阶段 0 完成**
- NuGet 恢复可达（api.nuget.org → nuget.azure.cn 镜像），`dotnet restore "Ink Canvas.sln" -p:Platform=x64` 通过。
- 包 ID/版本核实：`HandyControls` 3.7.0（MIT，`lib/net10.0/HandyControl.dll`，无依赖），已加 `<PackageReference Include="HandyControls" Version="3.7.0" />`（`Ink Canvas/InkCanvasForClass.csproj`，紧跟 `iNKORE.UI.WPF` 1.2.8 之后）。旧的 `InkCanvasForClass.UI.WPF.Modern` 0.11.0-icc.7df536a + `iNKORE.UI.WPF` 1.2.8 暂留。

**阶段 1 完成：设置后端与设置窗口解耦**
- 新增 `Ink Canvas/SettingsHost/`：`ISettingsPageHost`、`SettingsPageDescriptor`、`SettingsPageRegistry`（41 条内置页）、`SettingsPageCache`、`SettingsRoute`。
- `Ink Canvas/Windows/SettingsViews/SettingsWindow.xaml.cs` 实现 `ISettingsPageHost`；页面清单/缓存移出窗口；`NavigateToPage`、选择同步、徽标、主题刷新等收口到接口。
- 打开设置窗口的所有调用点改为 `SettingsRoute.Open/ActivateIfOpen`（`MW_UriHandler.cs`、`MW_FloatingBarIcons.cs`、`MainWindow.xaml.cs`）。
- 15 处设置页内 `Window.GetWindow(this) as SettingsWindow` 改为 `ISettingsPageHost`；`MemoryBreakdownHelper`、`MW_AutoTheme`、`MainWindowSettingsHelper`、`MessageBoxHelper` 的判定改接口/`SettingsPageCache`。
- 构建：`dotnet build "Ink Canvas.sln" -c Debug -p:Platform=x64 --no-restore` → 0 警告 0 错误。

**阶段 2 完成：HandyControls 设置窗口（后替换旧壳）**
- `Ink Canvas/Windows/SettingsViews/HandySettingsWindow.xaml(.cs)`：根为 `hc:Window`（自带非客户区/系统按钮），左侧为自绘导航（`SettingsNavItem` + 文字分节标题，`ScrollViewer` 支持滚轮/触摸平移），「关于」固定底部，右侧 `Frame` 复用 `SettingsPageCache`；实现完整 `ISettingsPageHost`，包括 `HighlightSetting`、`RefreshFloatingBarThemePage`、`ApplyWindowBackdrop`、`CompactNavigationEnabled` 与 `BuildSettingsUri`。
- `SettingsRoute` 的默认工厂已固定为 `() => new HandySettingsWindow()`；`UseHandyShell` 迁移开关与 `--classic-settings` 回退分支已删除。

**阶段 3 完成：41 个设置页全部迁移到 WPF + HandyControls**
- 新增自有控件（`Ink Canvas/Windows/SettingsViews/Handy/`）：`SettingsPage`、`SettingsCard`、`SettingsExpander`（`Header/Description/Icon/HeaderIcon/Click/IsExpanded/Items`）、`InfoBar`、`ContentDialog`（替代 iNKORE 版）、`Icon`、`SettingsIcons`（约 160 个 Segoe 字形）、`SimpleStackPanel`、`Switch`、`LinkButton`、`HighlightHelper`。
- XAML 批量转换：`ui:Page`→`handy:SettingsPage`、`ui:SettingsCard/Expander`→`handy:*`、`ui:ToggleSwitch`→`handy:Switch`、`ui:FontIcon`→`handy:Icon`、`ui:HyperlinkButton`→`handy:LinkButton`、`ikw:SimpleStackPanel`→`handy:SimpleStackPanel`；iNKORE `ThemeKeys` 画刷键映射到 hc 语义画刷（`RegionBrush`/`PrimaryTextBrush`/`BorderBrush` 等）。
- `InkCanvas.Controls` 的 `LabeledSettingsCard`/`LabeledToggleSwitch`/`CopyButton` 改写为纯 WPF，删除对 iNKORE 的包引用；`InkCanvas.Controls/SettingsSwitch.cs` + `Themes/SettingsSwitch.xaml` 提供独立开关样式。
- 主题：`<hc:ThemeResources />` 上提到 `Ink Canvas/App.xaml`（页面/卡片在 `Frame` 内也能解析 hc 画刷），`<hc:Theme />` 只留在新窗口；`ApplySkin()` 同时设置 `ThemeManager.Current.ApplicationTheme` 与 `SetRequestedTheme`，深/浅色与系统主题一致。
- `HandySettingsWindow` 支持插件设置页动态导航（`PluginManager.PluginLoaded/PluginUnloaded`）、`icc://settings` 深链接高亮、窗口背景材质（Mica/Acrylic/Tabbed）、搜索过滤导航（分节标题也参与匹配，过滤后滚回顶部，无结果显示空状态）。
- 验证：`dotnet build "Ink Canvas.sln" -c Debug -p:Platform=x64 --no-restore` → 0 警告 0 错误；临时冒烟脚本逐页导航 41/41 通过（0 异常），逐页截图目视确认（临时 `SettingsSmokeRunner` 已删除）。
- 导航返工（同日）：去掉 `hc:SideMenu` 折叠分组，改为文字分节 + 扁平项；`SettingsNavItem` 高 40px、18px 图标、3px 选中条；滚轮步进 60px、`PanningMode=VerticalOnly` 适配触摸；「关于」固定底部；插件项动态插入「插件」分节；`Nav_Other` 分节收纳 PowerPoint/更新/实验性/自动化/点名与计时器/Debug/赞助及友链。
**设置窗口收尾修复（标题栏 / 背景 / 选择器 / 页面标题）**
- **系统标题栏彻底去掉 + 48px 自定义标题栏**：hc:Window 的 WindowWin10 模板 Row0 由按钮 29px 撑开，且 `WindowStyle=SingleBorderWindow` 时系统 caption 仍存在。最终采用 `WindowStyle="None"`，在 `hc:Window.NonClientAreaContent` 放一个 `Width=0 Height=48 IsHitTestVisible=False` 的 Border 把 Row0 撑到 48px；最小化/最大化/关闭沿用 hc 模板自带按钮（`WindowChrome.IsHitTestVisibleInChrome`）。
- **WindowChrome 与系统 caption**：`EnsureWindowChromeCaption()` 清掉 `CaptionHeight` 绑定后设 `CaptionHeight=NonClientAreaHeight(48)`、`GlassFrameThickness=-1`（保留 Mica）、`ResizeBorderThickness=6`。去掉 `WS_CAPTION` 后 DWM 仍会在扩展框顶部画一层标题栏颜色，激活态就是系统强调色蓝带（实测 RGB(36,117,209)，与注册表 `ColorizationColor=0x2374d0` 一致），半透明画刷叠上去得到 #225FA4，而不透明画刷又会把标题栏的 Mica 盖成纯色。最终修法：`ApplyCaptionColor()` 调 `DwmSetWindowAttribute(hwnd, 35 /* DWMWA_CAPTION_COLOR */, DWMWA_COLOR_NONE 0xFFFFFFFE)` 让 DWM 不再画这层颜色；`_backdropActive` 时 `NonClientAreaBackground=Brushes.Transparent` 让标题栏和正文一起透出 Mica，关闭系统背景时才用不透明 `RegionBrush`。`ApplyHandyWindowStyle` / `ApplyWindowBackdrop` / `ReapplyWindowBackdrop` / `ApplySkin` 四处都会重新调用 Ensure（hc 的 `MicaHelper.Apply` 会把 `NonClientAreaBackground` 重置成 Transparent，必须在其后重设）。
- **"客户区透明、透出下层窗口、点不动"的真相**：不是 WPF 合成 bug。当全屏游戏等窗口持有前台（`GetForegroundWindow()` 不是设置窗口）时，DWM 不合成该窗口客户区，只剩标题栏与独立 popup；窗口成为前台后内容与 Mica 都正常。诊断必须以真实前台截图为准，RenderTargetBitmap（Capture）不受影响、不能作为证据。早期把 glass 改成 (0,0,0,1) 只是压住症状并顺带杀掉 Mica，已废弃。
- **Mica 生效条件**：构造期设置 `SystemBackdropType=Mica` 后，部分系统首帧会丢弃 DWM 背景，必须在窗口可见后重应用（`ReapplyWindowBackdrop` 在 Loaded 里调 `MicaHelper.Apply(this, _backdropType, force: true)`）。`DwmGetWindowAttribute(38)` 读到 2 只能核对"属性已写入"，不能证明观感（hc 的 TryApplyMica 无条件返回 true，没有回退）。
- **选择器**：`hc:ComboBox` 可用，但需要主题字典在页面作用域内——`SettingsPage.OnInitialized` 把 `new HandyControl.Themes.Theme()` 加入页面 `Resources.MergedDictionaries`，否则 hc:ComboBox 拿不到模板、退化成经典 WPF 外观（白底 21px）。ClockPage 已改用 `hc:ComboBox`（补 `xmlns:hc`），真实截图中可展开并显示「12小时制/24小时制」；其余设置页仍是原生 ComboBox，待批量迁移。
- **页面标题英文类型名**：ClockPage、PPTPageFlipPreviewPage、ToolbarAppearancePage、ToolbarPage 的 Title 改为对应 NavStrings/PPTStrings 资源。
- **缺失/错误配色**：PluginPage、PluginMarketplacePage、PerformancePage、PluginReadmeRenderer 中残留的 iNKORE 颜色键（TextFillColor*、CardBackgroundFillColorDefaultBrush、ControlFillColorDefaultBrush、SystemAccentColor、SystemFillColor* 等）已映射到 hc 语义画刷；SettingsComponents.xaml 补 TitleTextBlockStyle/BodyTextBlockStyle/DefaultProgressBarStyle。深浅两套主题截图核对通过。
- 验证：dotnet build "Ink Canvas.sln" -c Debug -p:Platform=x64 --no-restore → 0 警告 0 错误；临时探针 SettingsProbeRunner、--settings-probe 钩子、全部截图与脚本已删除（效果图保留在 %TEMP%/preview_handy.png）。

**设置窗口：低透明度控件 + 深浅色热重载（11-29）**
- **半透明表面**：新增 `Ink Canvas/Windows/SettingsViews/Handy/SettingsSurfaceResources.cs`，在窗口与每个设置页的 `Resources.MergedDictionaries` 末尾追加一份覆盖字典，重定义 hc 控件模板用到的 `RegionBrush`（深 0x1AFFFFFF / 浅 0x33FFFFFF）、`SecondaryRegionBrush`（0x12/0x26）、`ThirdlyRegionBrush`（0x1F/0x3D）、`BackgroundBrush`（0x0A/0x1A）、`BorderBrush`（0x26FFFFFF / 0x2E000000）、`SecondaryBorderBrush`（0x1C/0x24）、`DarkDefaultBrush`（0x12/0x1F）。hc 样式里这些键全是 `DynamicResource`、在控件实例处解析，所以不用改 hc 主题字典就能让输入框/下拉框/按钮/滚动条背景整体半透明，Mica 从控件背后透出来。`ReapplyAll(isDark)` 换肤时原地改刷子颜色：登记的是同一批 `ResourceDictionary` 的弱引用，页面不必重建。卡片画刷（`SettingsCardSurfaceBrush` 深 5% / 浅 18%、`SettingsCardHoverBrush`、`SettingsCardBorderBrush`）由 `UpdateSurfaceBrushes` 一并下调。
- **热重载**：`Ink Canvas/Windows/SettingsViews/Helpers/SettingsActionHub.cs` 的 `OnThemeChanged` 新增 `ThemeChangeRequested` 事件；设置窗口订阅后走 `RefreshThemeWithAnimation()` → `ApplySkin()`。另外订阅 `SystemEvents.UserPreferenceChanged`，仅在 `Appearance.Theme == 2`（跟随系统）且分类为 General/VisualStyle/Color 时刷新，`OnClosed` 反订阅。`ApplySkin` 顺序：重算窗口覆盖字典 → `SettingsSurfaceResources.ReapplyAll` → `ThemeManager` 主题 → 卡片画刷 → 导航背景 → `EnsureWindowChromeCaption` → `ApplyDwmDarkMode`。
- **换色动画**：`HandySettingsWindow.xaml` 增加 `ThemeTransitionLayer`（铺满窗口、`IsHitTestVisible=False`），换肤前用旧主题底色盖住（深 0xF21C1C1C / 浅 0xF2F3F3F3），260ms `CubicEase.EaseOut` 从 1→0 淡出，颜色随内容一起切换。
- **浅色 Mica 修复**：hc `MicaHelper.Apply(handle, type)` 只在 `ActualApplicationTheme == Dark` 时写 `DWMWA_USE_IMMERSIVE_DARK_MODE=1`，切回浅色不清标志，Mica 一直是深色，浅色文字压深底几乎看不见。窗口新增 `ApplyDwmDarkMode(bool)`，用 `DwmSetWindowAttribute(hwnd, 20, 1/0)` 显式同步，在 `ApplySkin` 与 `ReapplyWindowBackdrop` 中调用。
- **验证**：临时探针逐帧截图（深→中→浅→中→深，外加 `SettingsActionHub.OnThemeChanged` 端到端触发）实测浅色窗口底色 (241,243,249)、深色 (26,31,50)，动画中间帧可见，浅色下页标题/时间/卡片文字可读；探针与截图已删除，构建 0 警告 0 错误。

**设置页五项 UI 修复（11-29，用户反馈）**
- **导航偏灰**：`SettingsComponents.xaml` 的 `handy:SettingsNavItem` 隐式样式未选中态 `Foreground` 由 `SecondaryTextBrush` 改为 `PrimaryTextBrush`，选中态仍加粗 + PrimaryBrush 指示条。
- **下拉遮不住背景**：hc 的 ComboBox 模板用 `Popup AllowsTransparency="True"` 承载 `dropDownBorder`（`Background={DynamicResource RegionBrush}`），页面级半透明 `RegionBrush` 让下拉几乎透明。整页模糊、弹层背景截图模糊两版都被用户否决（m07246、m07470），最终只保留半透明：`SettingsSurfaceResources` 新增 `SettingsComboBoxDropDownBrush`（深 0xC81C1C1C / 浅 0xD4FAFAFA，比 RegionBrush 实但仍有约 20% 透光），`Ink Canvas/Windows/SettingsViews/Handy/SettingsComboBoxDropDown.cs` 在页面 Loaded 时遍历可视树给每个 ComboBox 挂 CLR 事件 `DropDownOpened/DropDownClosed`（`ConditionalWeakTable` 去重），打开后一帧把 `dropDownBorder.Background` 换成该刷子，关闭时 `ClearValue(Border.BackgroundProperty)` 恢复模板的 DynamicResource 绑定；不截屏、不模糊、不改页面 Effect。`SettingsPage.OnInitialized` 里 `Attach(this)`。
- **展开子项还带卡片边框**：`SettingsCard` 模板已有 `IsExpanderItem`（去边框、透明底）与 `ShowBottomSeparator`（只留底边）触发器，但 `SettingsExpander.UpdateItemSeparators` 只处理直接放在 `Items` 里的 `SettingsCard`。`WindowPage` 的「窗口置顶」用 `SettingsExpander.ItemTemplate`（`TopMostModeTemplateSelector`）从数据对象生成卡片，生成的 `SettingsCard` 从未被标记。修复：`SettingsExpander` 订阅 `PART_Items.ItemContainerGenerator.StatusChanged`，在 `ContainersGenerated` 时以 `DispatcherPriority.Loaded` 调 `DecorateGeneratedItemContainers()`，按索引取容器、`FindSettingsCard` 递归找到卡片后补 `IsExpanderItem=true` 与 `ShowBottomSeparator=i<Count-1`；`OnApplyTemplate` 与 `Items` 变更时也调度一次。
- **URL 快捷方式徽章下半被裁**：`StartupPage.xaml` 五个快捷方式 Button 命中了 hc `ButtonBaseBaseStyle` 的 `Height=DefaultControlHeight` 固定高度，40×40 徽章被切。五个按钮加 `Height="Auto" MinHeight="0" VerticalAlignment="Center"`。
- **组件库只有一横排**：`ToolbarPage`/`BoardToolbarPage`/`ToolbarMenuPage`/`BoardMenuPage` 的库 `ListView` 内 `WrapPanel` 以无限宽度测量，永不换行。给四个 `ListView` 加 `ScrollViewer.HorizontalScrollBarVisibility="Disabled"`、`ItemContainerStyle` 加 `HorizontalContentAlignment="Stretch"`，配合 `WrapPanelAutoResize` 得到按可用宽度自适应的多列网格。
- **验证**：真实屏幕逐页截图（导航亮度、下拉、启动页徽章、四个组件库多列、WindowPage 展开项横线）通过；下拉为半透明深色弹层、文字清晰，页面不再被模糊。临时 `SettingsProbeRunner`、`--settings-probe` 钩子、probe 脚本与截图已删除，构建 0 警告 0 错误。

**OOBE 窗口迁移（11-29，阶段 4）**
- **壳层**：`OobeWindow.xaml` 根由普通 `Window` 改为 `<hc:Window ... ShowNonClientArea=True NonClientAreaHeight=48 WindowStyle=None>`；新增 `Ink Canvas/Windows/OobeWindowChrome.cs`，统一 `WindowWin10` 样式、`WindowChrome`（CaptionHeight=48、GlassFrameThickness=-1、ResizeBorderThickness=6）、`DwmSetWindowAttribute(20)` 深色标志、`DwmSetWindowAttribute(35, 0xFFFFFFFE)` 去系统强调色，以及 mica/acrylic/transient/tabbed 到 hc `MicaHelper.Apply` 的映射；`ResolveIsDark()` 兼容设置 0/1/2（2 读系统 `AppsUseLightTheme`）。
- **布局与控件**：iNKORE `NavigationView` 改为左列 `handy:SettingsNavItem` 十项（欢迎/8 步/完成），`ikw:SimpleStackPanel` 改为本地 `OobeStackPanel`（Orientation+Spacing），`ui:FontIcon` 改为 Segoe Fluent Icons `TextBlock`（新增 `OobeIcons` 常量表），`ui:SettingsCard/Expander` 改用 `handy:SettingsCard/SettingsExpander`，`controls:LabeledSettingsCard` 保留并套用 `SettingsSurfaceResources` 画刷。
- **步骤条**：footer 的 `ui:ProgressBar` 换成 `hc:StepBar` + 8 个 `hc:StepBarItem`；`AnimateProgress` 改为动画 `StepBar.StepIndex`（欢迎 0、步骤 i、完成 7），每项只保留 ToolTip，不再显示被压缩的标题文字；`StepBar` 左对齐、`MaxWidth=400`，欢迎页隐藏上一步/下一步与计数时也不会被挤压。
- **预设窗口**：`OobePresetWindow` 同步改 `hc:Window` + 同一套 chrome/SettingsSurfaceResources；去掉自定义标题栏，卡片默认 `SettingsCardSurfaceBrush/SettingsCardBorderBrush`，选中态用 `PrimaryBrush`，保留 `PresetKind` 逻辑。
- **验证**：临时 `OobeProbeRunner` + `--oobe-probe` 强制深/浅色逐页截图（欢迎、8 步、完成、预设深/浅）确认导航选中、`StepBar` 索引、最终摘要 8 行、预设选中态；深色下 `CheckBox` 背景补 `RegionBrush`，不再出现白块。探针、`--oobe-probe`/`--settings-probe` 钩子、截图与脚本已删除，构建 0 警告 0 错误。

**阶段 6 部分完成：旧壳拆除**
- 删除 `Ink Canvas/Windows/SettingsViews/SettingsWindow.xaml(.cs)`（1592 行 iNKORE 壳）；`SettingsRoute`、`App.xaml.cs`、所有设置页与助手不再引用具体旧窗口类型。
- `AboutPage` 的第三方组件声明由 iNKORE.UI.WPF.Modern 改为 HandyControls（MIT）。
- 仍保留：`App.xaml` 的 `ui:ThemeResources`/`ui:XamlControlsResources`、主窗口/其余窗口的 iNKORE 控件（阶段 5 处理），以及 `iNKORE.UI.WPF.Modern`/`iNKORE.UI.WPF` 包引用；OOBE 与预设窗口已完成迁移。

**剩余**
- 阶段 4：OOBE 与 `OobePresetWindow` 迁移已完成（见上）。
- 阶段 5：主窗口、浮动工具栏、PPT 相关窗口等其余 iNKORE 面。
- 阶段 6 收尾：删除 `App.xaml` 的 iNKORE 资源与两个包引用，跑全量回归。

### HandyControls 3.7.0 API 事实（以 `ilspycmd` 反编译为准，master 源码不可信）

| 事实 | 说明 |
|---|---|
| `HandyControl.Themes.Theme : ResourceDictionary` | 只合并 `Themes/Theme.xaml`（控件样式）；**没有** `Skin` / `SyncWithSystem` / `SetSkin` / `SkinType`（那是未发布的 master 代码） |
| 深浅色 | `ThemeResources`（`Current` 单例，含 `_lightResources`/`_darkResources`，`RequestedTheme`）+ `ThemeManager`（`ApplicationTheme`、`UsingSystemTheme`、`UsingWindowsAppTheme`、`AccentColor`、`ActualApplicationTheme`） |
| 窗口级主题 | `ThemeManager.SetRequestedTheme(FrameworkElement, ElementTheme)`；`GetRequestedTheme`、`GetActualTheme`、`AddActualThemeChangedHandler`、`HasThemeResources` 均存在 |
| 主题字典 | `Themes/Basic/Colors/{Light|Dark}.xaml`，由 `ThemeResources.ApplyElementTheme(element.Resources, theme)` 替换 |
| `HandyControl.Controls.Window` | 存在（自带非客户区模板，阶段 5 自研 `ModernWindow` 可参考） |
| `SideMenu`/`SideMenuItem` | master 与 3.7.0 一致：`IsSelected`/`Role`/`SelectionChanged`/`AutoSelect`/`ExpandMode`/`PanelAreaLength` |

