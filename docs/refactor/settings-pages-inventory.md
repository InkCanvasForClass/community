# 设置页 iNKORE → HandyControls 迁移盘点（41 页 / 43 个 XAML 文件）

> 统计时间：2026-11-28。统计对象：`Ink Canvas/Windows/SettingsViews/Pages/` 下全部 `.xaml` 与 `.xaml.cs`。
> 统计方法：对 `Pages/*.xaml` 用严格开标签正则（如 `<ui:SettingsCard[\s>]`）逐行计数，`<ui:SettingsCard.HeaderIcon>` 这类属性元素不计；行数为 `wc -l` 实测；代码后置依赖按 `iNKORE|ThemeManager|ElementTheme|FontIcon|MessageBox|ContentDialog|ToggleSwitch|NavigationView` 逐行定位。未修改任何源码。
> 关联文档：`docs/refactor/inkore-to-handycontrols.md`（六阶段计划）。本文是其输入清单；该文档 §1.2 的控件计数与本文实测差异很大，见 §6.3。

---

## 0. 口径与结论速览

### 0.1 为什么是 43 个文件而不是 41 页

- 页面注册表 `Ink Canvas/SettingsHost/SettingsPageRegistry.cs:13-56` 的 `_builtIn` 数组共 **41 条**（`:15` HomePage … `:55` TouchCalibrationPage），任务口径的 41 页即此。
- `Pages/` 实际有 **43 个 .xaml**：42 个以 `<ui:Page>` 为根（`PluginSettingsPage.xaml:1` 开标签跨行），外加 1 个 `Window`：`PluginMarketSourcesWindow.xaml:1`（111 行弹窗，`PluginMarketSourcesWindow.xaml.cs:14` 继承 `UserControl`）。
- `AnnouncementPage.xaml` **不在注册表**（注册表只有 `:35` AnnouncementCenterPage），是未注册遗留页，且与 AnnouncementCenterPage 功能重叠（`AnnouncementPage.xaml:31-41` 两张开关卡 vs `AnnouncementCenterPage.xaml:40-80` 顶部横幅）→ 建议合并后删除，不单独迁移。
- `ClockPage.xaml:1` 已是 `<handy:SettingsPage ...>`（唯一完成迁移的样板页，`ClockPage.xaml.cs:10` 继承 `SettingsPage`），表中该页计数为 0。
- 统计范围只含 `Pages/`，不含窗口壳 `SettingsWindow.xaml` / `HandySettingsWindow.xaml` 与 `Helpers/`；壳的依赖单列 §4.5。

### 0.2 结论速览

- 待迁移体量：**40 个注册页** + 1 个待删除页（AnnouncementPage）+ 1 个弹窗（PluginMarketSourcesWindow）；ClockPage 已完成。
- 控件总量：279 个 `ui:SettingsCard`、53 个 `ui:SettingsExpander`、75 个 `ui:ToggleSwitch`、252 个 `ui:FontIcon`、197 个 `ikw:SimpleStackPanel`、117 个 `controls:LabeledSettingsCard`（分布在 22 个页面）、33 个 `ui:ImageIcon`（只在 AutomationWorkflowPage）。
- **最常见模式 = 单行设置卡片**：图标 + Header + Description + 右侧控件（开关/下拉/按钮），由 `ui:SettingsCard` + `ui:ToggleSwitch` 组合，约 396 处（279 张卡 + 117 个复合卡），占全部 iNKORE 控件实例的一半以上。
- **最复杂 3 页**：AutomationWorkflowPage（907/1290 行）、ToolbarPage（475/1208 行）、PPTPageFlipPreviewPage（212/903 行）。
- 代码后置的 iNKORE 依赖高度集中：40 个页面只依赖 3 类东西——`Page` 基类（13 处全限定 + 26 处 using 别名 + 1 处 usings）、`MessageBox`/`ContentDialog` 弹窗（8 个别名 + 1 个 MessageBoxHelper 收敛点）、`IconKeys`/`FontIcon` 图标构造（4 个文件）。详见 §4。

---

## 1. 总表（43 个文件）

列说明：SettingsCard~ImageIcon 为严格开标签出现次数（0 = 该页零使用）；LabeledSettingsCard 为项目自有控件 `InkCanvas.Controls/LabeledSettingsCard` 的使用次数；难度依据见 §3。

| # | .xaml（页面） | .xaml 行数 | .xaml.cs 行数 | SettingsCard | SettingsExpander | ToggleSwitch | FontIcon | InfoBar | SimpleStackPanel | LabeledSettingsCard | ComboBox | Slider | ListView | TabControl | ItemsControl | ImageIcon | 难度 |
|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|
| 1 | AboutPage.xaml | 224 | 215 | 8 | 1 | 0 | 5 | 0 | 9 | 0 | 0 | 0 | 0 | 0 | 2 | 0 | 中 |
| 2 | AdvancedPage.xaml | 189 | 401 | 7 | 1 | 0 | 2 | 0 | 6 | 7 | 2 | 3 | 0 | 0 | 0 | 0 | 中 |
| 3 | AnnouncementCenterPage.xaml | 222 | 110 | 0 | 0 | 0 | 2 | 0 | 1 | 0 | 0 | 0 | 1 | 0 | 0 | 0 | 中 |
| 4 | AnnouncementPage.xaml | 56 | 85 | 1 | 0 | 0 | 1 | 0 | 1 | 2 | 0 | 0 | 0 | 0 | 0 | 0 | 低* |
| 5 | AppearancePage.xaml | 101 | 256 | 4 | 0 | 0 | 4 | 0 | 2 | 0 | 4 | 0 | 0 | 0 | 0 | 0 | 低 |
| 6 | AutomationWorkflowPage.xaml | 907 | 1290 | 43 | 8 | 36 | 25 | 0 | 3 | 18 | 12 | 2 | 1 | 0 | 4 | 33 | 高 |
| 7 | BackupPage.xaml | 80 | 178 | 3 | 2 | 1 | 2 | 0 | 1 | 1 | 1 | 0 | 0 | 0 | 0 | 0 | 低 |
| 8 | BoardAppearancePage.xaml | 168 | 204 | 8 | 2 | 0 | 4 | 0 | 8 | 2 | 0 | 7 | 0 | 0 | 0 | 0 | 中 |
| 9 | BoardMenuPage.xaml | 204 | 226 | 0 | 0 | 0 | 3 | 0 | 1 | 0 | 0 | 0 | 1 | 1 | 0 | 0 | 中 |
| 10 | BoardToolbarPage.xaml | 391 | 778 | 0 | 0 | 0 | 13 | 0 | 2 | 0 | 1 | 0 | 2 | 1 | 0 | 0 | 高 |
| 11 | CanvasPage.xaml | 503 | 525 | 21 | 8 | 9 | 11 | 0 | 11 | 3 | 7 | 8 | 0 | 0 | 0 | 0 | 中 |
| 12 | ClockPage.xaml | 61 | 92 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 已完成 |
| 13 | CloudStoragePage.xaml | 200 | 777 | 12 | 3 | 1 | 6 | 0 | 3 | 1 | 2 | 0 | 0 | 0 | 1 | 0 | 中 |
| 14 | DebugPage.xaml | 188 | 262 | 6 | 1 | 0 | 6 | 0 | 1 | 7 | 0 | 1 | 0 | 0 | 0 | 0 | 中 |
| 15 | ExperimentalPage.xaml | 73 | 135 | 0 | 0 | 0 | 0 | 0 | 1 | 5 | 0 | 0 | 0 | 0 | 0 | 0 | 低 |
| 16 | FloatingBarThemeMarketPage.xaml | 46 | 112 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 1 | 0 | 低 |
| 17 | FloatingBarThemePage.xaml | 56 | 83 | 2 | 0 | 0 | 0 | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 1 | 0 | 低 |
| 18 | FriendlyLinksPage.xaml | 75 | 10 | 4 | 0 | 0 | 4 | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 低 |
| 19 | HomePage.xaml | 306 | 37 | 34 | 0 | 0 | 34 | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 中 |
| 20 | HotkeyPage.xaml | 209 | 414 | 0 | 0 | 0 | 0 | 1 | 2 | 4 | 0 | 0 | 0 | 0 | 0 | 0 | 中 |
| 21 | InkRecognitionPage.xaml | 200 | 240 | 11 | 3 | 4 | 3 | 0 | 5 | 4 | 2 | 4 | 0 | 0 | 0 | 0 | 中 |
| 22 | NotificationPage.xaml | 251 | 269 | 13 | 1 | 1 | 12 | 0 | 6 | 4 | 2 | 5 | 0 | 0 | 1 | 0 | 中 |
| 23 | PPTPageFlipPreviewPage.xaml | 212 | 903 | 9 | 1 | 5 | 1 | 2 | 9 | 0 | 0 | 5 | 0 | 1 | 0 | 0 | 高 |
| 24 | PerformancePage.xaml | 338 | 297 | 7 | 0 | 0 | 7 | 0 | 38 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 中 |
| 25 | PluginMarketSourcesWindow.xaml | 111 | 167 | 0 | 0 | 0 | 4 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 中 |
| 26 | PluginMarketplacePage.xaml | 235 | 736 | 0 | 0 | 0 | 12 | 0 | 0 | 0 | 2 | 0 | 1 | 0 | 1 | 0 | 高 |
| 27 | PluginPage.xaml | 31 | 671 | 0 | 0 | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 高 |
| 28 | PluginSettingsPage.xaml | 20 | 80 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 低 |
| 29 | PowerPointPage.xaml | 265 | 382 | 8 | 1 | 1 | 7 | 0 | 3 | 20 | 2 | 2 | 0 | 0 | 0 | 0 | 中 |
| 30 | PrivacyPage.xaml | 64 | 282 | 2 | 1 | 0 | 1 | 0 | 1 | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 低 |
| 31 | RandomDrawPage.xaml | 273 | 578 | 15 | 1 | 2 | 0 | 0 | 13 | 10 | 4 | 8 | 0 | 0 | 0 | 0 | 中 |
| 32 | SecurityPage.xaml | 185 | 349 | 4 | 0 | 0 | 4 | 3 | 3 | 8 | 1 | 0 | 0 | 0 | 0 | 0 | 中 |
| 33 | SettingsPage.xaml | 19 | 11 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 低 |
| 34 | SidebarPage.xaml | 126 | 141 | 5 | 2 | 3 | 7 | 0 | 4 | 0 | 1 | 3 | 0 | 0 | 0 | 0 | 低 |
| 35 | StartupPage.xaml | 284 | 486 | 10 | 3 | 5 | 10 | 0 | 4 | 1 | 5 | 0 | 0 | 0 | 0 | 0 | 中 |
| 36 | StoragePage.xaml | 273 | 389 | 9 | 4 | 0 | 9 | 0 | 19 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 中 |
| 37 | ToolbarAppearancePage.xaml | 384 | 610 | 15 | 7 | 5 | 13 | 0 | 13 | 5 | 4 | 9 | 0 | 0 | 0 | 0 | 中 |
| 38 | ToolbarMenuPage.xaml | 205 | 226 | 0 | 0 | 0 | 3 | 0 | 1 | 0 | 0 | 0 | 1 | 1 | 0 | 0 | 中 |
| 39 | ToolbarPage.xaml | 475 | 1208 | 2 | 1 | 1 | 11 | 0 | 4 | 1 | 4 | 0 | 1 | 1 | 2 | 0 | 高 |
| 40 | TouchCalibrationPage.xaml | 85 | 627 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 1 | 3 | 0 | 0 | 0 | 0 | 高 |
| 41 | UpdatePage.xaml | 364 | 1088 | 9 | 1 | 0 | 14 | 0 | 16 | 3 | 7 | 0 | 0 | 1 | 0 | 0 | 高 |
| 42 | WhiteboardTipsPage.xaml | 243 | 539 | 3 | 0 | 0 | 7 | 0 | 2 | 4 | 3 | 0 | 1 | 0 | 0 | 0 | 中 |
| 43 | WindowPage.xaml | 151 | 413 | 3 | 1 | 1 | 4 | 0 | 1 | 6 | 1 | 0 | 0 | 0 | 0 | 0 | 中 |
|  | **合计** | **9053** | **16882** | **279** | **53** | **75** | **252** | **6** | **197** | **117** | **70** | **60** | **9** | **6** | **13** | **33** |  |

补充计数（同样 `Pages/*.xaml` 实测，未进上表以免过宽）：`<Button>` 152、`<CheckBox>` 22、`<TextBox>` 26、`IsClickEnabled="True"` 38、`ContentAlignment="Left"` 20、`<GridSplitter>` 5、`<ProgressBar>` 5。
拖拽库使用（`dd:DragDrop` + `touch:TouchAwareDragDropHelper` 行数）：AutomationWorkflowPage 13、BoardToolbarPage 14、ToolbarPage 8、BoardMenuPage 6、ToolbarMenuPage 6。

说明：

- `ui:ImageIcon` 33 处全部在 `AutomationWorkflowPage.xaml`（:170/:174/:178/…/:550），均为品牌 png（EasiNote、HiteBoard、畅言智慧课堂、天喻教育云等）——新 SettingsCard 只有 string 字形 `Icon`，无 `IconSource`。
- `controls:LabeledSettingsCard` 共 22 个页面在用；另一个项目自有控件 `InkCanvas.Controls/LabeledToggleSwitch` **全仓 0 处页面引用**（仅 `InkCanvas.Controls/LabeledToggleSwitch.xaml:1` 与 `.xaml.cs:7/12/…` 及 obj 生成文件）→ 迁移时可直接删除、不必移植。

---

## 2. 重复模式清单（M1–M14）

> 每条给出真实片段（file:line + 原文）、重复次数、HandyControls 版自定义控件需要的参数。次数来自 §1 的 grep 实测。

### M1 标准设置卡片行（图标 + Header + 右侧内容）—— 最普遍

- 次数：`ui:SettingsCard` **279** 处；卡头用 `ui:FontIcon` 约 219 处，用 `ui:ImageIcon` 33 处。
- 片段（`CanvasPage.xaml:48`）：`<ui:SettingsCard Header="{x:Static props:CanvasStrings.Canvas_PenCursorType}">`；带名字变体（`CanvasPage.xaml:58`）：`<ui:SettingsCard x:Name="CardCustomPenCursorPath"`；纯文本头（`AboutPage.xaml:59`）：`<ui:SettingsCard Header="{x:Static props:AboutStrings.VersionLabel}">`。
- Handy 版参数：`Header`、`Description`、`Icon`(Segoe Fluent 字形 string)、`IconSize`(20)、`Content`(右侧内容槽)、`IsClickEnabled`。**已有**：`Ink Canvas/Windows/SettingsViews/Handy/SettingsComponents.cs:42`（DP 齐全），模板 `SettingsComponents.xaml:57`。
- 缺口：① 无 `Click` 事件/Command（M5）；② 无 `ContentAlignment="Left"`（M6）；③ 无位图 `IconSource`（M13）。

### M2 开关行复合控件（LabeledSettingsCard）—— 第二大模式

- 次数：`controls:LabeledSettingsCard` **117** 处 / **22** 个页面（AutomationWorkflowPage 18、PowerPointPage 20、AdvancedPage 7、DebugPage 7、WindowPage 6、ExperimentalPage 5、ToolbarAppearancePage 5、HotkeyPage 4、InkRecognitionPage 4、NotificationPage 4、WhiteboardTipsPage 4、CanvasPage 3、UpdatePage 3 等）。
- 片段（`WindowPage.xaml:41`）：`<controls:LabeledSettingsCard x:Name="CardNoFocusMode"`；同页 `:48` CardWindowMode、`:55` CardWindowChromeRendering。
- 现有实现：`InkCanvas.Controls/LabeledSettingsCard.xaml`（13 行，内部 ui:SettingsCard + ui:ToggleSwitch）与 `.xaml.cs`（161 行），DP：`Header`/`Description`/`Icon`(FontIconData?)/`IconSource`/`HeaderIcon`/`IsOn`/`ShowWhen`/`SwitchName`，事件 `Toggled`，公开属性 `ToggleSwitchControl`。
- Handy 版参数：Header、Description、Icon、IconSource、HeaderIcon(slot)、IsOn(TwoWay)、ShowWhen(bool 可见性)、SwitchName、Toggled 事件。
- 迁移影响面（不只在 Pages/）：`WindowPage.xaml:41-74`、`MiniWhiteboardSettingsPanel.xaml:12/18`、`ScreenshotSettingsPanelBuilder.cs:108/121/134`，以及 `SettingsWindow.xaml.cs:766/1356/1363/1408` 依赖控件内部结构做右键/长按查找——移植时必须保持同样的 `x:Name` 与内部可查找元素，否则这几处会静默失效。

### M3 分组标题（SettingsSectionHeaderTextBlockStyle）

- 次数：引用 **84** 处；样式在 **31 个文件里各定义一份**（`AboutPage.xaml:18`、`AdvancedPage.xaml:18`、`AnnouncementCenterPage.xaml:22`、`AutomationWorkflowPage.xaml:154`、`BackupPage.xaml:18`、`OobeWindow.xaml:39` …）。
- 片段（`AboutPage.xaml:56`）：`<TextBlock Style="{StaticResource SettingsSectionHeaderTextBlockStyle}"`；同页 `:183` 第二处。
- Handy 版：已有 `SettingsSectionHeaderStyle`（`SettingsComponents.xaml:225`，另有 :233 SettingsSubHeaderStyle、:241 SettingsInlineLabelStyle、:247 SettingsHintStyle）。参数：Text、可选 Margin/FontSize。
- 迁移动作：保留一个全局 key，删掉 31 份页内重复定义，84 处引用改新 key——收益最高、风险最低的一次性清理。

### M4 可展开分组（SettingsExpander）

- 次数：`ui:SettingsExpander` **53** 处（CanvasPage 8、ToolbarAppearancePage 7、AutomationWorkflowPage 8、StoragePage 4、CloudStoragePage 3、StartupPage 3、InkRecognitionPage 3、BoardAppearancePage 2、ToolbarPage 2…）。
- 片段（`ToolbarAppearancePage.xaml:52`）：`<ui:SettingsExpander x:Name="ExpanderCompactFloatingBar"`；带绑定头（`AutomationWorkflowPage.xaml:168`）：`<ui:SettingsExpander Header="{x:Static props:AutomationStrings.AutoFold_Group_Seewo}" IsExpanded="True">`。
- Handy 版参数：Header、Description、Icon、IsExpanded(TwoWay)、Items(嵌套 SettingsCard)。**已有**：`SettingsComponents.cs:114`、模板 `SettingsComponents.xaml:122`（Items 为 `ObservableCollection<object>`，:168）。
- 注意：旧 Expander 内大量嵌套 SettingsCard/ToggleSwitch（`ToolbarAppearancePage.xaml:52-69` 内含 ToggleSwitch + SettingsCard + CheckBox），需验证新 Expander 的 ItemsPanel 对 SettingsCardSpacing 的处理。

### M5 可点击卡片（导航/动作卡）

- 次数：`IsClickEnabled="True"` **38** 处，几乎全部带旧 `Click=` 处理器。
- 片段（`BackupPage.xaml:60`）：`IsClickEnabled="True" Click="BtnManualBackup_Click">`；`:66` BtnRestoreBackup_Click；`HomePage.xaml:40-60` 三列 Grid 内 3 张导航卡；`BoardAppearancePage.xaml:50`。
- Handy 版参数：在 SettingsCard 上补 `Click` 事件（或 Command/CommandParameter），让 IsClickEnabled 同时驱动鼠标手型与键盘焦点。现状：`SettingsComponents.xaml:100/:106` 只有视觉触发器，`SettingsComponents.cs` 内无任何 Click/Command/Mouse 成员（grep 证实）→ 38 处旧处理器**无对应物**，硬缺口。

### M6 内容左对齐的多行卡片（ContentAlignment="Left"）

- 次数：`ContentAlignment="Left"` **20** 处（内容是 Slider/多行说明/组合面板时用）。
- 片段（`ToolbarAppearancePage.xaml:71-89` 的 Expander 内卡、`CanvasPage` 的笔光标卡等）：`ContentAlignment="Left"` 与卡内 SimpleStackPanel/ComboBox 组合。
- Handy 版参数：`ContentAlignment`(Right/Left) 或 `IsStacked`(bool)。现状：`SettingsComponents.xaml:52` 只有 `HorizontalContentAlignment="Right"` 默认值、`:75` 模板绑定该属性；没有把内容换到标题下方的模板变体 → 需新增（触发器同时改 Grid 行列与对齐）。

### M7 滑杆行（Slider + 数值/单位）

- 次数：`<Slider>` **60** 处（ToolbarAppearancePage 9、CanvasPage、StartupPage、PPTPageFlipPreviewPage、PerformancePage、TouchCalibrationPage…）。
- 片段（`ToolbarAppearancePage.xaml:85`）：`<Slider x:Name="IdleMiniBarOpacitySlider" Minimum="0.1"`；`:96` IdleMiniBarAutoRestoreSlider Minimum="0"；`:120` LiquidGlassBarOpacitySlider Minimum="0.2"。
- Handy 版参数：Header、Description、Minimum、Maximum、TickFrequency、IsSnapToTickEnabled、Value(TwoWay)、ValueSuffix(单位)、ShowValueText(bool)。现状：无现成控件，页面都是 SettingsCard 里裸放 Slider（如 `ToolbarAppearancePage.xaml:71-89`）。

### M8 提示条（InfoBar）

- 次数：`ui:InfoBar` **6** 处：`SecurityPage.xaml:36/:117/:166`、`PPTPageFlipPreviewPage.xaml:33/:37`、HotkeyPage 1 处。
- 片段（`SecurityPage.xaml:36`）：`<ui:InfoBar IsClosable="False"`；`PPTPageFlipPreviewPage.xaml:33`：`<ui:InfoBar Title="注意"`；`:37`：`<ui:InfoBar Message="点击预览中对应的翻页按钮可切换到对应位置的设置"`。
- Handy 版参数：Title、Message、Severity、IsClosable、IsOpen(TwoWay)。现状：`Handy/` 侧无 InfoBar 等价控件（SettingsComponents.xaml 里没有）→ 新建 `SettingsInfoBar`；它用的 `InfoAcrylicFillColorDefaultBrush`/`InfoTextFillColorPrimaryBrush` 均为 iNKORE 主题 key（§5.1）。

### M9 卡片容器（SimpleStackPanel + 统一 Spacing）

- 次数：`ikw:SimpleStackPanel` **197** 处；`SettingsCardSpacing` 引用 33 处、定义 31 份（`AboutPage.xaml:17`：`<sys:Double x:Key="SettingsCardSpacing">4</sys:Double>`）。
- 片段（`AboutPage.xaml:52-54`）：`<ikw:SimpleStackPanel MaxWidth="1000" HorizontalAlignment="Stretch" Spacing="{StaticResource SettingsCardSpacing}">`。
- Handy 版参数：Spacing、MaxWidth(1000)、HorizontalAlignment。现状：`ClockPage.xaml` 用普通 StackPanel，间距靠卡片外边距；是否需要 `hc:SimpleStackPanel`（计划文档的同名映射假设）**尚未在新侧验证**，建议封装 `SettingsCardList` 容器，避免依赖未验证 API。

### M10 页面外壳（ScrollViewer + 59px 边距 + 1000 宽）

- 次数：40 个页面用 `<ScrollViewer PanningMode="VerticalFirst">`。
- 片段（`AboutPage.xaml:14-15`）：`<ScrollViewer PanningMode="VerticalFirst">` 后接 `<Grid Margin="59,0,59,0">`；内容容器再套 M9。例外：`TouchCalibrationPage.xaml:13` 与 `PluginPage.xaml:14` 用 Margin="24"，`FloatingBarThemePage.xaml:12` 用 Margin="32,0,32,32"。
- Handy 版参数：Content(slot)、MaxContentWidth(1000)、Padding/Margin、PanningMode。现状：新 `SettingsPage`（`SettingsComponents.cs:12`、样式 `SettingsComponents.xaml:13`）有 Title/Description，但没有该滚动外壳模板 → 建议加 `SettingsPageContent` 模板或让 SettingsPage 自带 ScrollViewer。

### M11 下拉框行（ComboBox）

- 次数：`<ComboBox>` **70** 处（`AppearancePage.xaml:33-44/46-60/62-74`、`AutomationWorkflowPage.xaml:640-678`、PPTPageFlipPreviewPage、CloudStoragePage…）。
- 片段（`AppearancePage.xaml:33-44` 主题三选一、`:46-60` 窗口背景 7 项 Tag=None/Mica/Acrylic/Tabbed/Transient/Acrylic10/Acrylic11）；已迁移样板 `ClockPage.xaml:28-38` 把 ComboBox 直接嵌进 `handy:SettingsCard`。
- Handy 版参数：Header、Description、ItemsSource、DisplayMemberPath、SelectedValue/SelectedValuePath(TwoWay)、SelectionChanged。现状：SettingsCard + ComboBox 模板即可，不必单独造控件（ClockPage 已证明可行）。

### M12 拖拽可排序列表项模板（4 套模板）

- 次数：`ToolbarItemTemplate`（`ToolbarPage.xaml:38`）、`AddedItemTemplate`（`BoardMenuPage.xaml:25`、`ToolbarMenuPage.xaml:26`）、`LibraryItemTemplate`（`BoardMenuPage.xaml:54`、`BoardToolbarPage.xaml:64`、`ToolbarMenuPage.xaml:55`、`ToolbarPage.xaml:79`）、`GroupChildItemTemplate`（`BoardToolbarPage.xaml:32`，`DataType="{x:Type board:BoardToolbarComponentEntry}"`）；`<GridSplitter>` 5 处。
- 片段（`ToolbarPage.xaml:38`）：`<DataTemplate x:Key="ToolbarItemTemplate">`，内部是拖动柄 `ui:FontIcon`（ReOrder_16_Regular + RotateTransform 90）+ Path(IdToPathDataConverter) + FontIcon(IdToIconKeyConverter) 双图标 + TextBlock(IdToNameConverter) + 选中才显示的删除按钮。
- Handy 版参数：这是**列表控件**不是设置卡片——ItemsSource、ItemTemplate、CanDrag/CanReorder、拖动柄 slot、RemoveCommand。现状：依赖 `dd:DragDrop`（gong-wpf-dragdrop）+ `touch:TouchAwareDragDropHelper`，两库与 iNKORE 无关可保留，只需去掉模板里的 ui:FontIcon/转换器。

### M13 品牌位图卡头（ImageIcon）

- 次数：`ui:ImageIcon` **33** 处，全部在 `AutomationWorkflowPage.xaml`（:170、:174…:550）。
- 片段（`:170`）：`<ui:ImageIcon Source="/Resources/Icons-png/EasiNote.png"/>`；作卡头（`:174`）：`<ui:SettingsCard.HeaderIcon><ui:ImageIcon Source="/Resources/Icons-png/EasiNote.png"/></ui:SettingsCard.HeaderIcon>`。
- Handy 版参数：`IconSource`(string/ImageSource，可选) 与 `Icon`(string 字形) 二选一。现状：新 SettingsCard 无 IconSource → 需补，否则 33 张品牌卡只能退化成文字。

### M14 二级说明文字与分隔线

- 次数：`TextFillColorSecondaryBrush` 42、`BodyStrongTextBlockStyle` 32、`TextFillColorTertiaryBrush` 11、`BodyTextBlockStyle` 2、`CaptionTextBlockStyle` 1；分隔线用 `<Rectangle Fill="ControlStrokeColorDefaultBrush">`。
- 片段（`PerformancePage.xaml:53-85` 指标卡：标签 TextBlock 用 `Foreground="{StaticResource TextFillColorSecondaryBrush}"` + 数值用 `Style="{StaticResource MetricValueStyle}"`，中间两条 Rectangle 竖分隔线）。
- Handy 版参数：Text、Foreground(=SecondaryTextBrush)、Style(BodyStrong/Caption)。现状：新侧已有 `SecondaryTextBrush`/`ThirdlyTextBrush`，只需批量替换旧 key。

---

## 3. 每页特殊点与迁移难度

### 3.1 难度分布

- 高（8 页）：AutomationWorkflowPage、ToolbarPage、BoardToolbarPage、PPTPageFlipPreviewPage、UpdatePage、PluginMarketplacePage、PluginPage、TouchCalibrationPage。
- 中（23 页）：AboutPage、WindowPage、BoardAppearancePage、DebugPage、AnnouncementCenterPage、StoragePage、PerformancePage、WhiteboardTipsPage、InkRecognitionPage、SecurityPage、CanvasPage、NotificationPage、PowerPointPage、StartupPage、HotkeyPage、CloudStoragePage、RandomDrawPage、ToolbarAppearancePage、BoardMenuPage、ToolbarMenuPage、AdvancedPage、HomePage、PluginMarketSourcesWindow。
- 低（11 页 + 1 已迁移）：SettingsPage、ExperimentalPage、PrivacyPage、FriendlyLinksPage、BackupPage、AppearancePage、SidebarPage、FloatingBarThemePage、FloatingBarThemeMarketPage、PluginSettingsPage；AnnouncementPage 建议删除；ClockPage 已完成。

### 3.2 高难度页（最后做，且依赖新基础设施）

**1）AutomationWorkflowPage.xaml（907 行 / .cs 1290 行）— 全仓最复杂**

- 结构：`:162-164` 标准外壳，`:168-198` 用 8 个 `ui:SettingsExpander` 按厂商分组，每组内 6 张 `ui:SettingsCard`，33 个品牌 `ui:ImageIcon` 卡头；全页 43 张 SettingsCard、36 个 ToggleSwitch。
- 真正难的不是卡片：`:640-678` 是触发器编辑 `ItemsControl`（`dd:DragDrop.IsDragSource/IsDragTarget` + `touch:TouchAwareDragDropHelper.IsGripHandle` 拖动柄 + 删除按钮 Content="✕" + `ComboBox ItemsSource="{x:Static local:AutomationWorkflowPage.RegisteredTriggersList}"`），`:687-710` 是条件编辑 Border + ToggleSwitch + FontIcon；另有 GridSplitter、DataTemplate.DataTrigger、`RulesetLogicalModeToIntConverter`（:155 附近）。
- 难度原因：① 品牌图标需要 IconSource；② 动态触发器/条件列表是数据驱动自绘 UI，与 iNKORE 无关但必须一起回归；③ 18 个 LabeledSettingsCard + 8 个 Expander 嵌套。

**2）ToolbarPage.xaml（475 行 / .cs 1208 行）**

- 结构：`:38-77` ToolbarItemTemplate、`:79+` LibraryItemTemplate；TabControl + 7 个 ListView + WrapPanel + 5 个 CheckBox；`:23-32` 注册 7 个以上转换器（IdToDisplayNameConverter/IdToIconGeometryConverter/IdToIconKeyConverter/IdToIconVisibilityConverter/ConditionIdToNameConverter/StateToBrushConverter/LogicalModeToIntConverter/NullToVisibilityConverter/IdToPathDataConverter），:31 StringToGeometryConverter。
- 难点：模板里同时有 `ui:FontIcon`（拖动柄 + 双图标）和 Path 数据绑定；`BorderlessIconButtonStyle`（`ToolbarPage.xaml:64`，定义在 `Helpers/SharedSettingsResources.xaml:11`，`BasedOn {StaticResource {x:Static ui:ThemeKeys.DefaultButtonStyleKey}}`）→ 这个 BasedOn 直接引用 iNKORE ThemeKeys，模板级硬依赖。

**3）PPTPageFlipPreviewPage.xaml（212 行 / .cs 903 行）**

- 结构：`:43-84` 左侧预览区（`x:Name="PreviewPanel"`，Border + `ppt:FixedAspectRatioPanel`(:48) + `Image Source="/Resources/PresentationExample/page.jpg"` + 4 个 `ppt:PPTNavBar`（:57/:64/:71/:78，Direction=LeftSide/RightSide/LeftBottom/RightBottom，CurrentSlide=3 TotalSlides=10，各自包在可点击 Border 里绑 MouseLeftButtonDown）），`:86-102` 右侧卡片区，`:108-116` TabControl（`x:Name="TabControlPositionSelect"`，Style=TabControlPivotStyle，5 个 TabItem），`:121-162` 每位置 4-5 张 SettingsCard（ToggleSwitch + Slider + 重置按钮），:33/:37 两个 InfoBar。
- 难点：① `TabControlPivotStyle` 仓库内无定义（来自 iNKORE 主题字典，§5.1）；② 预览区是自绘 PPT 导航控件；③ InfoBar。

**4）UpdatePage.xaml（364 行 / .cs 1088 行）**

- 结构：`:63-70` 状态标题/副标题，`:72-83` ProgressPanel（`ProgressBar Style="DefaultProgressBarStyle"` Height=6），`:85-124` 五个操作按钮（每个内部 SimpleStackPanel(Horizontal,Spacing=6) + ui:FontIcon 14px + TextBlock），另 TabControl 2 个 + **MarkdownScrollViewer 2 个**（更新日志渲染）+ ComboBox 7 个。
- 难点：DefaultProgressBarStyle 与 Markdown 控件都在卡片外，页面 = 卡片列表 + 富文本渲染混合；代码后置用 IconKeys 构造状态图标（§4.2）。

**5）PluginMarketplacePage.xaml（235 行 / .cs 736 行）**

- 结构：`:60-73` 顶部两个 ComboBox（SourceCombo/MirrorCombo），`:76-107` `ui:ListView PluginListBox`（自定义模板 + ItemContainerStyle + VirtualizingPanel.ScrollUnit=Pixel），卡片由**代码生成**（.cs 大量 `new FontIcon`/`new ListViewItem`），`:111-112` Rectangle 分隔线，`:115+` 右侧详情 ScrollViewer，`:118-125` 空状态（FontIcon Puzzle 48 + TextFillColorTertiaryBrush），`:128+` DetailPanel。
- 难点：列表 UI 不在 XAML 里，grep 统计会低估；迁移必须同时改 .cs 里的图标构造。

**6）PluginPage.xaml（31 行 / .cs 671 行）**

- 结构：`:16-19` FontIcon Puzzle + 标题，`:22-24` Border `Background="InfoAcrylicFillColorDefaultBrush"`（插件数状态条），`:26` `<StackPanel x:Name="PluginContainer" />` 由代码动态填卡片——671 行代码后置全在造 UI，10 处 `new FontIcon`（§4.2）。
- 难点：XAML 只有 31 行但实际工作全在 C#；新控件字段/属性与旧 ui: 控件不兼容就会编译失败。

**7）TouchCalibrationPage.xaml（85 行 / .cs 627 行）**

- 结构：`:13` 页根 Grid 4 行，`:20-26` DockPanel（返回 Button + StepTitle/Hint），`:27-74` 两列 Grid（SurfaceColumn * / OptionsColumn 320），`:36-45` Border 内 **`InkCanvas x:Name="Surface"`**（PreviewTouchDown/Move/Up、LostTouchCapture、StrokeCollected）+ 只读 Canvas 内 **Rectangle ContactBox**（Stroke=AccentFillColorDefaultBrush），`:46-73` 选项区（TextBox 宽/高、Slider SizeAdjustment 0.5-2、CheckBox、ComboBox GroupCount、Slider GroupWindow 0-1000、Slider GroupTolerance），`:76-83` WrapPanel 6 个 Button（应用 Button Style=AccentButtonStyle）。
- 难点：页面无 SettingsCard，全部自绘触控标定；页根 `:7` 用 `Foreground="DynamicResource ThemeKeys.TextFillColorPrimaryBrushKey"`（iNKORE ThemeKeys 动态资源）→ 换主题 API 时必须改；`:9-11` 覆盖 TextBlock 隐式样式，易与 Handy 全局样式冲突。

**8）BoardToolbarPage.xaml（391 行 / .cs 778 行）**

- 结构：`:32-62` GroupChildItemTemplate、`:64-96` LibraryItemTemplate（20px 图标、`Button Content="&#xE710;" FontFamily="Segoe MDL2 Assets"`），15 个 StackPanel / 15 组 ColumnDefinition / 10 个 TextBox，TabControl + 2 个 ListView；14 处 dd:DragDrop。
- 难度与 ToolbarPage 同类（模板 + 拖拽 + 转换器），但少了 7 个 ListView 的规模。

### 3.3 中难度页要点（按风险归类）

- **卡片量大的常规页**（迁移机械但回归面广）：CanvasPage（21 卡 / 8 Expander / 9 开关 / 8 Slider，含自定义笔光标路径 `x:Name="CardCustomPenCursorPath"` :58），StartupPage（10 卡 3 Expander 5 Toggle / 284 行），NotificationPage（13 卡 12 FontIcon），PowerPointPage（8 卡 + 7 FontIcon），RandomDrawPage（15 卡 13 SSP），CloudStoragePage（12 卡 10 MessageBox 调用 + ToggleSwitch 强转 §4.4）。
- **有自绘区域的页**：StoragePage（`:61-96` 横向占比柱状图：`Border.OpacityMask` 内 VisualBrush + 10 个 ColumnDefinition + 9 个硬编码 Fill 的 Rectangle（如 #3B82F6）；`:40-58` 占用总量 Grid；12 个 Expander），PerformancePage（`:53-85` 指标卡 + MetricValueStyle :25 定义 + 24 处引用 + 38 个 SimpleStackPanel），AnnouncementCenterPage（`:40-80` 顶部横幅 Border，`:82-109` 两列 Grid，`:92-108` ListView 重写 ControlTemplate，`:27` AnnouncementMetaTextBlockStyle）。
- **颜色/主题类**：AppearancePage（三个 ComboBox：主题/窗口背景 7 项/语言 + `:77-94` 字体卡片），BoardAppearancePage（`:50` 可点击卡 Theme_Tips_Title + 8 卡 2 Expander），FloatingBarThemePage（`:22-52` ItemsControl，ItemTemplate 直接用 `ui:SettingsCard Header="{Binding DisplayName}"` 当列表行，DataTrigger IsApplied/IsBuiltIn），FloatingBarThemeMarketPage（`:20-44` 同样把 SettingsCard 当列表行 + `:12-19` 刷新/ProgressBar）——**这两页是 SettingsCard 当数据模板的特例，迁移时 Header 绑定必须保留为可绑定属性**。
- **菜单/工具栏类**：BoardMenuPage/ToolbarMenuPage（结构几乎一样：3 个转换器、AddedItemTemplate、LibraryItemTemplate、TabControl + 2 个 ListView + GridSplitter），ToolbarAppearancePage（21 SettingsCard / 21 Expander / 9 Slider，`:52-69` 与 `:71-89` 嵌套最深）。
- **对话框/交互类**：AdvancedPage（`:318` `new iNKORE...SimpleStackPanel`、`:321` `new ContentDialog` 动态造 UI，7 个 MessageBox），DebugPage，HotkeyPage（1 个 InfoBar + 7 MessageBox），SecurityPage（3 个 InfoBar + 5 MessageBox），WindowPage（6 个 LabeledSettingsCard + 4 MessageBox + 特效设置）。
- **代码生成 UI**：PluginMarketSourcesWindow（111 行弹窗，UserControl 基类，4 个 FontIcon）。
- **HomePage 特例**：306 行里 34 张卡**全部** IsClickEnabled 导航卡（三列 Grid :40-60 + 分组标题 + QuickNavCard），零 ToggleSwitch——它是 M5 的最大用户，Click 缺口不补就无法迁移。

### 3.4 低难度页（批次 1-2 先行）

- SettingsPage.xaml（19 行，只有两个 TextBlock + Rectangle 占位，`:13-17`）——纯壳，删掉重写即可。
- PluginSettingsPage.xaml（20 行，`:16` 只有一个 `<ContentControl x:Name="PluginSettingsContent" Margin="24"/>`，UI 全代码生成于 .cs 80 行）——迁移成本极低，但要保留 ContentControl 名字。
- ExperimentalPage.xaml（73 行）、PrivacyPage.xaml（64 行）、FriendlyLinksPage.xaml（75 行，.cs 仅 10 行）。
- BackupPage.xaml（80 行，2 张可点击卡 :60/:66）——低难度但含 M5 缺口，放在 Click 基础设施就绪后。
- AppearancePage.xaml（101 行，3 个 ComboBox + 字体卡片）。
- SidebarPage.xaml（126 行，5 卡 3 开关）。
- FloatingBarThemePage/MarketPage（56/46 行，SettingsCard 当模板）。
- AnnouncementPage（56 行）建议先合并到 AnnouncementCenterPage（`AnnouncementPage.xaml:31-41` 两张开关卡 + `:43-50` 查看历史卡），再删文件。


---

## 4. 代码后置的 iNKORE 依赖清单（逐文件行号）

### 4.1 基类与直接引用

旧页面全部继承 `iNKORE.UI.WPF.Modern.Controls.Page`，写法只有两种：13 个直接全限定、26 个用 `using Page = ...` 别名；`HomePage.xaml.cs` 不写基类；`ClockPage` 已换 Handy 基类。迁移动作：删别名/改基类为 `SettingsPage`（`SettingsComponents.cs:12`），弹窗保持 `UserControl`。

| 文件 | 基类行号 | 写法 | 其他 iNKORE 引用（行号） |
|---|---:|---|---|
| AboutPage.xaml.cs | 20 | `: iNKORE.UI.WPF.Modern.Controls.Page`（全限定，:20） | — |
| AdvancedPage.xaml.cs | 13 | `using Page = iNKORE...Controls.Page`（别名，:13） | 11 ContentDialog、12 MessageBox、318 new SimpleStackPanel、321 new ContentDialog、330 ContentDialogResult |
| AnnouncementCenterPage.xaml.cs | 9 | `using Page = iNKORE...Controls.Page`（别名，:9） | — |
| AnnouncementPage.xaml.cs | 6 | `using Page = iNKORE...Controls.Page`（别名，:6） | — |
| AppearancePage.xaml.cs | 11 | `using Page = iNKORE...Controls.Page`（别名，:11） | — |
| AutomationWorkflowPage.xaml.cs | 21 | `using Page = iNKORE...Controls.Page`（别名，:21） | — |
| BackupPage.xaml.cs | 9 | `using Page = iNKORE...Controls.Page`（别名，:9） | 8 MessageBox |
| BoardAppearancePage.xaml.cs | 7 | `using Page = iNKORE...Controls.Page`（别名，:7） | — |
| BoardMenuPage.xaml.cs | 14 | `using Page = iNKORE...Controls.Page`（别名，:14） | — |
| BoardToolbarPage.xaml.cs | 15 | `using Page = iNKORE...Controls.Page`（别名，:15） | 14 MessageBox |
| CanvasPage.xaml.cs | 17 | `: iNKORE.UI.WPF.Modern.Controls.Page`（全限定，:17） | — |
| ClockPage.xaml.cs | 10 | 已迁移：`: SettingsPage`（Handy 版） | 无 |
| CloudStoragePage.xaml.cs | 16 | `using Page = iNKORE...Controls.Page`（别名，:16） | 15 MessageBox、387 sender is ToggleSwitch、396 IsOn |
| DebugPage.xaml.cs | 7 | `using Page = iNKORE...Controls.Page`（别名，:7） | 6 MessageBox |
| ExperimentalPage.xaml.cs | 10 | `: iNKORE.UI.WPF.Modern.Controls.Page`（全限定，:10） | — |
| FloatingBarThemeMarketPage.xaml.cs | 8 | `using Page = iNKORE...Controls.Page`（别名，:8） | — |
| FloatingBarThemePage.xaml.cs | 8 | `using Page = iNKORE...Controls.Page`（别名，:8） | 7 MessageBox |
| FriendlyLinksPage.xaml.cs | 3 | `: iNKORE.UI.WPF.Modern.Controls.Page`（全限定，:3） | — |
| HomePage.xaml.cs | — | 无基类声明（`partial class`，靠全局 using） | 无 |
| HotkeyPage.xaml.cs | 11 | `using Page = iNKORE...Controls.Page`（别名，:11） | 10 MessageBox |
| InkRecognitionPage.xaml.cs | 10 | `: iNKORE.UI.WPF.Modern.Controls.Page`（全限定，:10） | — |
| NotificationPage.xaml.cs | 9 | `using Page = iNKORE...Controls.Page`（别名，:9） | — |
| PPTPageFlipPreviewPage.xaml.cs | 12 | `using Page = iNKORE...Controls.Page`（别名，:12） | 11 NavigationViewPaneDisplayMode 别名 |
| PerformancePage.xaml.cs | 9 | `using Page = iNKORE...Controls.Page`（别名，:9） | 8 MessageBox |
| PluginMarketSourcesWindow.xaml.cs | 14 | `: UserControl`（弹窗，非 Page） | 无（4 个 FontIcon 在 XAML） |
| PluginMarketplacePage.xaml.cs | 19 | `: iNKORE.UI.WPF.Modern.Controls.Page`（全限定，:19） | 289/346/357/366 new FontIcon、291/348/359/368 IconKeys 值 |
| PluginPage.xaml.cs | 16 | `: iNKORE.UI.WPF.Modern.Controls.Page`（全限定，:16） | 4 IconKeys using、53/113/205/222/241/260/277/293/309/328 new FontIcon、55/115/207/224/243/262/279/295/311/330 IconKeys 值 |
| PluginSettingsPage.xaml.cs | 9 | `: iNKORE.UI.WPF.Modern.Controls.Page`（全限定，:9） | — |
| PowerPointPage.xaml.cs | 7 | `using Page = iNKORE...Controls.Page`（别名，:7） | — |
| PrivacyPage.xaml.cs | 13 | `: iNKORE.UI.WPF.Modern.Controls.Page`（全限定，:13） | — |
| RandomDrawPage.xaml.cs | 9 | `using Page = iNKORE...Controls.Page`（别名，:9） | — |
| SecurityPage.xaml.cs | 7 | `using Page = iNKORE...Controls.Page`（别名，:7） | — |
| SettingsPage.xaml.cs | 0 | `using Page = iNKORE...Controls.Page`（别名，:0） | 1 using Controls |
| SidebarPage.xaml.cs | 6 | `using Page = iNKORE...Controls.Page`（别名，:6） | — |
| StartupPage.xaml.cs | 14 | `: iNKORE.UI.WPF.Modern.Controls.Page`（全限定，:14） | — |
| StoragePage.xaml.cs | 8 | `using Page = iNKORE...Controls.Page`（别名，:8） | — |
| ToolbarAppearancePage.xaml.cs | 8 | `using Page = iNKORE...Controls.Page`（别名，:8） | — |
| ToolbarMenuPage.xaml.cs | 14 | `using Page = iNKORE...Controls.Page`（别名，:14） | — |
| ToolbarPage.xaml.cs | 16 | `using Page = iNKORE...Controls.Page`（别名，:16） | — |
| TouchCalibrationPage.xaml.cs | 22 | `: iNKORE.UI.WPF.Modern.Controls.Page`（全限定，:22） | — |
| UpdatePage.xaml.cs | 18 | `: iNKORE.UI.WPF.Modern.Controls.Page`（全限定，:18） | 4 IconKeys、5 Controls、507/514/525/534/542/549 IconKeys 值 |
| WhiteboardTipsPage.xaml.cs | 14 | `using Page = iNKORE...Controls.Page`（别名，:14） | — |
| WindowPage.xaml.cs | 13 | `: iNKORE.UI.WPF.Modern.Controls.Page`（全限定，:13） | — |

### 4.2 代码里直接构造/强转 iNKORE 类型

| 文件:行号 | 类型 | 用途 |
|---|---|---|
| `AdvancedPage.xaml.cs:318` | `iNKORE.UI.WPF.Controls.SimpleStackPanel` | `new ... { Spacing = 6 }` 动态拼对话框内容 |
| `AdvancedPage.xaml.cs:321` / `:330` | `ContentDialog` / `ContentDialogResult` | `new ContentDialog` 动态 UI 与返回值 |
| `CloudStoragePage.xaml.cs:387` / `:396` | `ToggleSwitch` | `sender is ... toggleSwitch` 强转，:396 回写 `IsOn` |
| `PluginPage.xaml.cs:53/113/205/222/241/260/277/293/309/328` | `FontIcon` | `new FontIcon` 造列表/按钮图标 |
| `PluginMarketplacePage.xaml.cs:289/346/357/366` | `FontIcon` | 同上（插件市场卡片） |
| `UpdatePage.xaml.cs:507/514/525/534/542/549` | `IconKeys` 字形 | 更新状态图标（`StatusIcon.Icon`） |
| `PPTPageFlipPreviewPage.xaml.cs:11` | `NavigationViewPaneDisplayMode` | using 别名（预览页导航模式） |

### 4.3 `using iNKORE...Common.IconKeys` 与图标字形

- 显式 using IconKeys 只有 4 个文件：`PluginPage.xaml.cs:4`、`UpdatePage.xaml.cs:4`、`WhiteboardTipsPage`（`using iNKORE.UI.WPF.Modern.Controls` 见图标）、`SettingsPage.xaml.cs:1`（Controls）。
- XAML 侧字形统计（全 Pages/）：`Icon="{x:Static ui:...}"` 共 233 处，其中 `SegoeFluentIcons` 214 处 / **92 个不同字形**，`FluentSystemIcons` 19 处 / 7 个字形；另有 4 处数据绑定图标（`ToolbarPage.xaml:54/100`、`BoardToolbarPage.xaml:47/83` 的 IdToIconKeyConverter）。
- 新侧 `Handy/SettingsIcons.cs` 只有 **35 个字形常量** → 缺口约 60 个，必须在批次 1 前补齐。

### 4.4 弹窗依赖：已收敛到 `MessageBoxHelper`

- `Ink Canvas/Helpers/MessageBoxHelper.cs:20` 是 static class，`:3/:4` 引 `Common`/`IconKeys`，`:12` `using MessageBox = iNKORE...MessageBox`；页面通过它弹窗，所以 iNKORE MessageBox 的替换面只有**一个文件**。
- 各页调用 `MessageBoxHelper` 次数：PluginPage 18、CloudStoragePage 10、PluginMarketplacePage 9、AdvancedPage 7、BackupPage 7、HotkeyPage 7、UpdatePage 6、SecurityPage 5、ToolbarPage 4、PrivacyPage 4、WindowPage 4、FloatingBarThemePage 3、StoragePage 3、BoardToolbarPage 2、DebugPage 2、RandomDrawPage 2、BoardMenuPage 1、PerformancePage 1、ToolbarMenuPage 1、WhiteboardTipsPage 1、PluginMarketSourcesWindow 1。
- 但仍有 8 个页面自己 `using MessageBox = iNKORE...MessageBox`（AdvancedPage:12、BackupPage:8、BoardToolbarPage:14、CloudStoragePage:15、DebugPage:6、FloatingBarThemePage:7、HotkeyPage:10、PerformancePage:8）→ 迁移时删别名、统一走 helper 或 Handy MessageBox。

### 4.5 壳与共享代码

- `SettingsWindow.xaml.cs:19` 引 MessageBox；`:183-195` 用 `NavigationViewPaneDisplayMode`（旧壳）。旧壳只服务旧页面，阶段 3 后随页面一起下线，不必迁移。
- `HandySettingsWindow.xaml.cs:461` 已用 `ThemeManager.SetRequestedTheme(this, ... ElementTheme.Dark/Light)`（HandyControl.Themes）→ ElementTheme/ThemeManager 在新侧有同名 API，页面里的主题逻辑可平移。
- `TouchCalibrationPage.xaml:7` 的 `Foreground="DynamicResource ThemeKeys.TextFillColorPrimaryBrushKey"` 属 XAML 里的 ThemeKeys 静态引用，迁移时改用新画刷 key。

---

## 5. 资源 key 依赖

### 5.1 iNKORE / WinUI 主题提供（仓库内无本地定义）

验证方法：全仓 `**/*.xaml` grep `x:Key="<key>"` 无结果 → 来自 iNKORE 主题字典。下表“Handy 侧建议”中标**待验证**的，需在 HandyControl 主题字典里确认同名 key。

| 资源 key | 引用次数 | 用途/典型位置 | Handy 侧建议 |
|---|---:|---|---|
| `TextFillColorSecondaryBrush` | 42 | 说明文字（PerformancePage:53-85） | `SecondaryTextBrush`（新侧已验证在用） |
| `ControlStrokeColorDefaultBrush` | 18 | 分隔线/边框 | `BorderBrush`（已验证） |
| `TextFillColorTertiaryBrush` | 11 | 弱化提示 | `ThirdlyTextBrush`（已验证） |
| `CardBackgroundFillColorDefaultBrush` | 8 | 卡内嵌面板背景（AutomationWorkflowPage:687-710） | `RegionBrush`（已验证） |
| `ControlFillColorDefaultBrush` | 5 | 控件底色 | `SecondaryRegionBrush`（待验证） |
| `CardBackgroundFillColorSecondaryBrush` | 4 | 次级卡片底 | `SecondaryRegionBrush`（待验证） |
| `SystemControlForegroundBaseHighBrush` | 3 | 文本前景 | `PrimaryTextBrush` |
| `SystemControlBackgroundChromeMediumLowBrush` | 3 | 横幅背景（AnnouncementCenterPage:40-80） | `SecondaryRegionBrush`（待验证） |
| `LayerFillColorDefaultBrush` | 3 | 遮罩层 | `RegionBrush`（待验证） |
| `SystemFillColorCriticalBrush` | 1 | 错误提示 | `DangerBrush`（待验证） |
| `SystemControlHighlightAccentBrush` / `SystemAccentColorBrush` | 1 / 1 | 强调色 | `AccentBrush`（待验证） |
| `DividerStrokeColorDefaultBrush` / `CardStrokeColorDefaultBrush` | 1 / 1 | 分隔线/卡边框 | `BorderBrush` |
| `AccentFillColorDefaultBrush` / `AccentTextFillColorPrimaryBrush` | 1 / 1 | 强调填充/文字 | `AccentBrush` |
| `TextFillColorPrimaryBrush` | 1 | 正文 | `PrimaryTextBrush` |
| `InfoTextFillColorPrimaryBrush` / `InfoAcrylicFillColorDefaultBrush` | 1 / 1 | InfoBar 文本/背景（SecurityPage:36） | 需自建 `SettingsInfoBar` 画刷 |
| `AccentButtonStyle` | 9 | 主按钮（TouchCalibrationPage:76-83） | hc 主按钮样式（待映射） |
| `BodyStrongTextBlockStyle` / `BodyTextBlockStyle` / `TitleTextBlockStyle` / `CaptionTextBlockStyle` | 32 / 2 / 2 / 1 | 文本层级 | hc 文本样式（待映射） |
| `TabControlPivotStyle` | 2 | PPTPageFlipPreviewPage:108 | 需自建 Tab 样式 |
| `DefaultProgressBarStyle` | 2 | UpdatePage:72-83 | hc 进度条样式（待映射） |

### 5.2 项目自有 key（含定义位置）

| 资源 key | 引用次数 | 定义位置 | 迁移动作 |
|---|---:|---|---|
| `SettingsSectionHeaderTextBlockStyle` | 84 | **31 份页内定义**（`AboutPage.xaml:18`、`AdvancedPage.xaml:18`、`OobeWindow.xaml:39` …） | 删 31 份，统一改 `SettingsSectionHeaderStyle`（`SettingsComponents.xaml:225`） |
| `SettingsCardSpacing` | 33 | **31 份定义**（`AboutPage.xaml:17`，`sys:Double` 值 4） | 提到全局资源一次 |
| `MonoUIFontFamily` | 50 | `Ink Canvas/App.xaml:266-268` | 保留（与 iNKORE 无关） |
| `MetricValueStyle` | 24 | `PerformancePage.xaml:25`（仅此页） | 挪到页面资源即可 |
| `BorderlessIconButtonStyle` | 15 | `Helpers/SharedSettingsResources.xaml:11`（BasedOn `ui:ThemeKeys.DefaultButtonStyleKey`） | **必须改**：BasedOn 换成 Handy 按钮样式，否则删 iNKORE 后编译失败 |
| `DragDropListViewStyle` | 4 | `Helpers/SharedSettingsResources.xaml:18` | 保留（内含 dd:DragDrop 附加属性） |
| `ListViewItemCompactSelectedBorderThemeThickness` / `ListViewItemMinWidth` / `ListViewItemMinHeight` | 各 1 | `Helpers/SharedSettingsResources.xaml:7/:8/:9` | 保留 |
| `LibraryItemTemplate` | 4 | `BoardMenuPage.xaml:54`、`BoardToolbarPage.xaml:64`、`ToolbarMenuPage.xaml:55`、`ToolbarPage.xaml:79` | 去 ui:FontIcon，保留结构 |
| `AnnouncementMetaTextBlockStyle` | 4 | `AnnouncementCenterPage.xaml:27` | 保留 |
| `ToolbarItemTemplate` | 2 | `ToolbarPage.xaml:38` | 同上 |
| `AddedItemTemplate` | 2 | `BoardMenuPage.xaml:25`、`ToolbarMenuPage.xaml:26` | 同上 |
| `GroupChildItemTemplate` / `GroupEntryTemplate` | 1 / 1 | `BoardToolbarPage.xaml:32` / `:101` | 同上 |
| `DeveloperAvatarTemplate` / `ContributorAvatarTemplate` | 1 / 1 | `AboutPage.xaml:25` / `:38` | 保留 |
| `IconButtonStyle` | 3 | `WhiteboardTipsPage.xaml:21` | 保留/上提 |
| `CompactTabItemPivotStyle` | 2 | `ToolbarPage.xaml:34` | 保留 |
| `StateIndicatorStyle` | 2 | `AutomationWorkflowPage.xaml:26` | 保留 |
| `SettingsPageBorderBrush` | 1 | `Ink Canvas/Resources/Styles/Dark.xaml:21` / `Light.xaml:21`（Dark 为 White 1.0，Light 为 Black 0.8） | 保留 |
| `BooleanToVisibilityConverter` / `NullToVisibilityConverter` / `IdToIconVisibilityConverter` / `IdToPathDataConverter` / `IdToNameConverter` / `IdToIconKeyConverter` / `StringToGeometryConverter` / `StateToBrushConverter` / `LogicalModeToIntConverter` | 8/6/6/5/4/3/3/3/2 | 每页 `<Page.Resources>` 各自 `new`（`ToolbarPage.xaml:23-32`、`BoardMenuPage.xaml:21-25`、`CanvasPage.xaml:19`） | 转换器与 iNKORE 无关，保留；建议上提到共享资源减少重复 |

### 5.3 共享资源文件现状

- 全仓只有 6 个资源字典：`Ink Canvas/Resources/{FloatingBarThemeFallback,NewRollCallWindowResources,SeewoImageDictionary,GeometryIcons,IconImageDictionary}.xaml` + `Ink Canvas/Resources/Styles/{Dark,Light}.xaml`。
- `App.xaml:269-276` 的 `MergedDictionaries` 只合并 4 个（FloatingBarThemeFallback、SeewoImageDictionary、DrawShapeImageDictionary、IconImageDictionary）；Dark/Light 由代码加载：`Ink Canvas/MainWindow_cs/MW_AutoTheme.cs:22-23` 的 `LightThemePath`/`DarkThemePath`。
- 新增的 `Helpers/SharedSettingsResources.xaml`（30 行）是新老共用桥，但 `BorderlessIconButtonStyle` 的 BasedOn 仍指向 iNKORE ThemeKeys（见 5.2）。

### 5.4 新侧（Handy）已使用、可复用的画刷 key

`PrimaryTextBrush`、`SecondaryTextBrush`、`ThirdlyTextBrush`、`RegionBrush`、`SecondaryRegionBrush`、`BorderBrush`、`TextIconBrush`（证据：`HandySettingsWindow.xaml:10-11` 用 RegionBrush/PrimaryTextBrush；`SettingsComponents.xaml:52/75`；`ClockPage.xaml:21` 用 ThirdlyTextBrush）。
`HandySettingsWindow.xaml.cs:461` 已能 `ThemeManager.SetRequestedTheme(this, ElementTheme.Dark/Light)` → 深浅色切换能力已具备，页面无需再引 `ui:ThemeManager`。

---

## 6. 结论：基础设施与迁移批次

### 6.1 必须先做的基础设施（按优先级）

| 优先级 | 事项 | 现状证据 | 要补的参数/内容 | 影响面 |
|---|---|---|---|---|
| P0 | 新页基类与外壳 | `SettingsComponents.cs:12` 有 `SettingsPage`，样式 `SettingsComponents.xaml:13`，但无滚动外壳 | Content + MaxContentWidth=1000 + Padding(59,0) + ScrollViewer PanningMode=VerticalFirst（M10） | 40 页，一次收益 |
| P0 | `SettingsCard` 补 3 个缺口 | `SettingsComponents.cs:42`（DP 齐全），但无 Click/IconSource/ContentAlignment | `Click` 事件或 Command；`IconSource`(ImageSource)；`ContentAlignment=Left` 堆叠模板（M5/M6/M13） | 38 处 Click、20 处 Left、33 处 png |
| P0 | 分组标题统一 key | 84 引用 / 31 份重复定义（M3） | 全局 `SettingsSectionHeaderStyle` + 删页内 31 份 | 31 个文件 |
| P0 | LabeledSettingsCard 的 Handy 版 | 旧控件 `InkCanvas.Controls/LabeledSettingsCard.xaml.cs`（161 行） | DP 对齐：Header/Description/Icon/IconSource/HeaderIcon/IsOn/ShowWhen/SwitchName + `Toggled` 事件（M2） | 117 处 / 22 页，另 3 处页外使用 |
| P1 | SettingsExpander 嵌套验证 | `SettingsComponents.cs:114` 已有 | 验证 Items 内 SettingsCard 的间距、IsExpanded 双向绑定（M4） | 53 处 |
| P1 | 滑杆行 / 下拉框行封装 | 无现成控件；ClockPage 已用裸 ComboBox 示范 | `SettingsSliderRow`（Value/单位/Min/Max/Tick）、`SettingsComboBoxRow`（SelectedValue 双向）（M7/M11） | 60 / 70 处 |
| P1 | InfoBar 替代 | Handy 侧无等价控件（SettingsComponents.xaml 无 InfoBar） | `SettingsInfoBar`：Title/Message/Severity/IsClosable/IsOpen（M8） | 6 处 |
| P1 | 图标字形表补齐 | `Handy/SettingsIcons.cs` 仅 35 个常量，旧页 92 个 SegoeFluentIcons 字形 | 补约 60 个字形常量（§4.3） | 233 处 FontIcon |
| P2 | 拖拽列表控件 | 4 套模板 + dd:DragDrop（M12） | 保留 gong-wpf-dragdrop，仅去 ui:FontIcon/转换器；可后置 | 5 页 |
| P2 | 画刷映射资源 | §5.1 的 19 个 iNKORE key | 建一份 `HandySettingsBrushes.xaml` 或在页内替换 | 全部页面 |
| P2 | 共享转换器上提 | 9 个转换器在 10+ 页各自 new | 合并到 `SharedSettingsResources.xaml` | 维护性 |

### 6.2 建议迁移批次（每批 5 页，低 → 高，Clock 已完成）

| 批次 | 页面 | 前置条件 | 风险点 |
|---|---|---|---|
| B1 骨架批 | SettingsPage、PluginSettingsPage、ExperimentalPage、PrivacyPage、FriendlyLinksPage | P0 基类/外壳 | 都是空壳或纯卡片，验证外壳与编译链即可 |
| B2 低难度批 | BackupPage、AppearancePage、SidebarPage、FloatingBarThemePage、FloatingBarThemeMarketPage | P0 全部 + M5 Click（Backup） | 两个主题页把 SettingsCard 当 ItemTemplate，Header 必须可绑定 |
| B3 中低批 | AboutPage、WindowPage、BoardAppearancePage、DebugPage、AnnouncementCenterPage | LabeledSettingsCard + Click | WindowPage 6 个 LabeledSettingsCard、AboutPage 头像模板、AnnouncementCenter 重写 ListView 模板 |
| B4 中批一 | StoragePage、PerformancePage、WhiteboardTipsPage、InkRecognitionPage、SecurityPage | 画刷映射 + InfoBar | Storage 柱状图（自绘）、Performance 指标块、Security 3 个 InfoBar |
| B5 中批二 | CanvasPage、NotificationPage、PowerPointPage、StartupPage、HotkeyPage | 滑杆行/开关行 | CanvasPage 21 卡 8 Expander 9 开关，回归面最大 |
| B6 中批三 | CloudStoragePage、RandomDrawPage、ToolbarAppearancePage、BoardMenuPage、ToolbarMenuPage | 拖拽列表控件 | ToolbarAppearance 21 卡/21 Expander/9 Slider 嵌套最深；BoardMenu/ToolbarMenu 模板 |
| B7 中高批 | AdvancedPage、HomePage、UpdatePage、TouchCalibrationPage、PluginMarketplacePage | ContentDialog 替代 + Click + Markdown 控件 | HomePage 34 张可点击卡；UpdatePage MarkdownScrollViewer；TouchCalibration 自绘 InkCanvas |
| B8 高难度批 | PPTPageFlipPreviewPage、AutomationWorkflowPage、ToolbarPage、BoardToolbarPage、PluginPage（+ PluginMarketSourcesWindow 弹窗） | IconSource + TabControlPivotStyle + 全部 P0/P1 | 品牌 png 33、PPT 预览自绘、7 个 ListView、代码生成 UI |

- 排序理由：先做没有/少 iNKORE 控件的页（B1）验证新外壳与编译链；B2-B5 用纯卡片页摊薄控件缺口；B6 才碰拖拽模板；B7-B8 集中处理自绘 UI 与代码生成 UI。每批结束应能整体编译并跑通设置页导航。
- 批次内页面互不共享文件，可并行改写；但 `SettingsComponents.cs/.xaml`、`SharedSettingsResources.xaml`、`SettingsIcons.cs` 是共享写区，必须由基础设施工单串行完成后再开页面批次。
- 工作量参考（各批 .xaml.cs 行数合计）：B1 518、B2 770、B3 1204、B4 1814、B5 2076、B6 2417、B7 2889、B8 4850；加上 ClockPage 92、AnnouncementPage 85、PluginMarketSourcesWindow 167，合计 16882，与 43 个 .cs 文件总行数一致——难度曲线与批次顺序一致。

### 6.3 遗留项与文档修正

- `AnnouncementPage.xaml`：合并进 `AnnouncementCenterPage` 后删除（§3.4），不单独排批次。
- `PluginMarketSourcesWindow.xaml`：弹窗不是页，跟随 B8 一起改，基类保持 `UserControl`，只去掉 4 个 FontIcon。
- `InkCanvas.Controls/LabeledToggleSwitch`：0 处引用，可直接删除，不进入迁移清单。
- `docs/refactor/inkore-to-handycontrols.md` §1.2 的计数（SettingsCard 61 / Expander 30 / FontIcon 42 / ToggleSwitch 8 / SimpleStackPanel 45 / LabeledSettingsCard 160）与本文实测（279 / 53 / 252 / 75 / 197 / 117）差异巨大，建议以本文为准并修正该节；该节很可能只统计了部分页面，或漏掉了 `HeaderIcon`/属性元素写法。
- 迁移完成的定义（建议）：Pages/ 下不再出现 `iNKORE`、`ui:`、`ikw:` 前缀；`InkCanvas.Controls` 不再引用 iNKORE；`BorderlessIconButtonStyle` 的 BasedOn 已换；旧壳 `SettingsWindow.xaml` 下线。

---

## 附录 A：统计口径与复现命令

- 控件计数：`ops_grep(pattern="<ui:SettingsCard[\\s>]", path="Ink Canvas/Windows/SettingsViews/Pages", glob=["*.xaml"], outputMode="content")`，一行一个实例；`<ui:SettingsCard.HeaderIcon>`、`</ui:SettingsCard>` 不计入。
- 行数：对 43 个 `.xaml` 与 43 个 `.xaml.cs` 执行 `wc -l`（.xaml 合计约 9,000 行，.xaml.cs 合计 16,882 行）。
- 资源 key：全仓 `**/*.xaml` grep `x:Key="<key>"`；无结果判定为 iNKORE/WinUI 主题提供。
- 代码后置：`ops_grep(pattern="iNKORE|ThemeManager|ElementTheme|FontIcon|MessageBox|ContentDialog|ToggleSwitch|NavigationView", glob=["Pages/*.xaml.cs"])` 后逐条读行确认。

## 附录 B：与任务口径的对应关系

- 任务说 41 个设置页 → 注册表 41 条（`SettingsPageRegistry.cs:13-56`），其中 ClockPage 已完成，实际待迁 40 页。
- 任务说 43 个 xaml 文件 → 41 注册页 + AnnouncementPage（未注册）+ PluginMarketSourcesWindow（弹窗）。
- 任务点名的特殊页落点：市场页 = PluginMarketplacePage / FloatingBarThemeMarketPage（§3.2-5、§3.3）；公告页 = AnnouncementCenterPage + AnnouncementPage（§3.3、§3.4）；颜色主题页 = AppearancePage / BoardAppearancePage / FloatingBarThemePage（§3.3）；预览页 = PPTPageFlipPreviewPage（§3.2-3）；标定页 = TouchCalibrationPage（§3.2-7）；插件页 = PluginPage / PluginSettingsPage / PluginMarketSourcesWindow（§3.2-6、§3.4）。
- 全部结论的行号均来自 2026-11-28 对工作副本的 grep/read 实测，未修改任何源码文件。
