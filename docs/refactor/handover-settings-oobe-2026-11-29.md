# 设置窗口与 OOBE 迁移交接文档

- 日期：2026-11-29
- 分支：**net10**
- 交接基线：**2b3f4074**（已合并最新上游 WinRT 墨迹改动）
- 相关文档：
  - [iNKORE 到 HandyControls 重构计划](inkore-to-handycontrols.md)
  - [HandyControls 使用记录](handycontrols-usage.md)
  - [设置页清单](settings-pages-inventory.md)
- 本文范围：设置窗口 HandyControls 收尾、设置页 UI 修复、OOBE 与预设窗口迁移。

> 本文档写作时的 HEAD 是 2b3f4074；提交本文档后哈希会前进，以 git log 为准。

## 1. 现状速览

- 设置窗口已完全改用 HandyControls，不再引用 iNKORE 的窗口/导航/设置卡控件。
- OOBE 与 OobePresetWindow 已完成迁移，不再引用 iNKORE 控件。
- 设置页共 41 页，入口仍走 **Ink Canvas/SettingsHost/** 下的 SettingsRoute、SettingsPageRegistry、SettingsPageCache，页面注册与缓存机制没有变。
- 设置页同时存在两套卡片：新页面的 handy:SettingsCard 与旧页面的 controls:LabeledSettingsCard。两者已通过 SettingsSurfaceResources 统一底色、边框、图标与开关颜色。
- 主窗口、浮动工具栏、PPT 相关窗口等仍然使用 iNKORE 控件，属于重构计划的阶段 5；App.xaml 里仍有 iNKORE 主题资源与包引用，阶段 6 才能删除。

## 2. 本轮已完成

### 2.1 设置窗口收尾

- 窗口壳：**Ink Canvas/Windows/SettingsViews/HandySettingsWindow.xaml(.cs)**。
  - hc:Window + WindowStyle=None、ShowNonClientArea=True、NonClientAreaHeight=48。
  - WindowChrome 的 CaptionHeight、GlassFrameThickness=-1、ResizeBorderThickness=6 由 EnsureWindowChromeCaption 维护。
  - 标题栏同时调用：
    - DwmSetWindowAttribute(hwnd, 20, ...)：DWMWA_USE_IMMERSIVE_DARK_MODE，浅色主题显式写 0。
    - DwmSetWindowAttribute(hwnd, 35, 0xFFFFFFFE)：DWMWA_CAPTION_COLOR + DWMWA_COLOR_NONE，避免标题栏被系统强调色染色。
  - 背景使用 hc MicaHelper，_backdropActive 时非客户区透明，否则回退 RegionBrush。
- 低透明度表面：**Ink Canvas/Windows/SettingsViews/Handy/SettingsSurfaceResources.cs**。
  - 覆盖 RegionBrush、SecondaryRegionBrush、ThirdlyRegionBrush、BackgroundBrush、BorderBrush 等键；窗口级与页面级各合并一份。
  - 页面合并顺序在 SettingsPage.OnInitialized：先 hc:Theme，再 SettingsSurfaceResources.Create(CurrentIsDark)，否则页面解析不到 hc 控件样式。
- 深浅色热重载：
  - SettingsActionHub.ThemeChangeRequested 在 OnThemeChanged 里触发。
  - 设置窗口订阅该事件与 SystemEvents.UserPreferenceChanged，调用 RefreshThemeWithAnimation()。
  - 过渡层 ThemeTransitionLayer 用 260ms 的 DoubleAnimation 做旧主题底色淡出，再 ApplySkin()。

### 2.2 设置页 UI 修复

- 导航未选中文字由 SecondaryTextBrush 改为 PrimaryTextBrush，选中态仍保留加粗 + 左侧指示条。
- ComboBox 下拉：
  - 最终方案是**半透明、不模糊**（用户明确否决整页模糊和弹层截图模糊两版）。
  - **Ink Canvas/Windows/SettingsViews/Handy/SettingsComboBoxDropDown.cs** 在页面加载后遍历可视树，给每个 ComboBox 挂 CLR 事件 DropDownOpened/DropDownClosed；打开后把 PART_Popup 内 dropDownBorder 的 Background 换成 SettingsComboBoxDropDownBrush，关闭时 ClearValue 恢复模板绑定。
  - 不要再给页面加 BlurEffect，也不要在 AllowsTransparency=True 的 Popup 上做 Win32 亚克力；该 Popup 是独立的 layered 窗口，DWM 合成不可靠。
- 可展开卡片：
  - SettingsCard 模板的 IsExpanderItem 去边框、ShowBottomSeparator 只留下分隔线。
  - SettingsExpander 订阅 PART_Items.ItemContainerGenerator.StatusChanged，在容器生成后递归查找 SettingsCard，支持 ItemTemplate/DataTemplateSelector 生成的卡片。
  - 分隔线按“实际卡片列表”计算，最后一张卡不再多一条底边。
  - 头部整行可点击展开/收起；头部里的开关、按钮、ComboBox 等交互控件会被 IsInteractiveSource 排除，不会误触折叠。
  - 头部开关与 IsExpanded 是单向绑定（开关 → 展开状态），手动展开不会反过来改开关；代码用 SetCurrentValue 保留绑定。
- 开关：
  - handy:Switch 与旧 SettingsSwitchStyle 统一为 44x22。
  - 选中轨道 SettingsSwitchTrackOnBrush 使用亮蓝色，圆点用主题色；ThumbTransform 做 160ms CubicEase 平移动画。
- 启动页快捷方式：五个 Button 加 Height=Auto、MinHeight=0、VerticalAlignment=Center，避免命中 hc ButtonBaseBaseStyle 的固定高度裁掉 40x40 徽章。
- 四个组件库页面（ToolbarPage、BoardToolbarPage、ToolbarMenuPage、BoardMenuPage）的 ListView 加 ScrollViewer.HorizontalScrollBarVisibility=Disabled 与 HorizontalContentAlignment=Stretch，让 WrapPanelAutoResize 能按宽度换行成多列。
- 其他修复：
  - **Ink Canvas/Windows/SettingsViews/ContentDialog.cs** 的 ShowAsync 在把 Content 加进 panel 前先 Content = null;，修复“指定的元素已经是另一个元素的逻辑子元素”崩溃。
  - FloatingBarThemeService.RefreshThemeResources() 在深浅色切换时重建浮动栏主题资源，解决背景/边框要重启才生效。

### 2.3 OOBE 与预设窗口

- **Ink Canvas/Windows/OobeWindow.xaml(.cs)**：
  - 根改为 hc:Window，ShowNonClientArea=True、NonClientAreaHeight=48、WindowStyle=None。
  - 左侧导航从 ui:NavigationView 换成 10 个 handy:SettingsNavItem（欢迎、8 步、完成），NavItem_Click 按 Tag 解析并 NavigateTo。
  - 内容区保留 8 个步骤面板；ui:SettingsCard/Expander 改为 handy:SettingsCard/Expander，旧 controls:LabeledSettingsCard 继续使用。
  - ikw:SimpleStackPanel 改为本地 OobeStackPanel（Orientation + Spacing），因为 hc SimpleStackPanel 没有 Spacing。
  - ui:FontIcon 改为 Segoe Fluent Icons 的 TextBlock，字形集中在 **Ink Canvas/Windows/OobeIcons.cs**。
  - 底部 ui:ProgressBar 换成 hc:StepBar + 8 个 hc:StepBarItem；AnimateProgress 动画 StepBar.StepIndex（欢迎 0、步骤 i、完成 7）。
  - StepBar 只显示序号圆点，步骤名放在 ToolTip，避免 8 个中文标题在 Uniform 面板里被压成截断文字；MaxWidth=400、HorizontalAlignment=Left，不再和右侧 “1 / 8” 计数挤在一起。
  - 深色下唯一的 CheckBoxPrivacyAccepted 补 Background={DynamicResource RegionBrush}，否则 hc 默认白底会在深色页面里变成白块。
- 新增 **Ink Canvas/Windows/OobeWindowChrome.cs**：
  - ApplyApplicationTheme、Apply、ApplyBackdrop、ResolveIsDark。
  - ResolveIsDark 兼容设置值 0 浅 / 1 深 / 2 跟随系统（读 HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme）。
  - ApplyBackdrop 把 mica/acrylic/acrylic10/acrylic11/transient/tabbed 映射到 hc BackdropType，再调用 MicaHelper.Apply。
- **Ink Canvas/Windows/OobePresetWindow.xaml(.cs)**：
  - 同步改 hc:Window + OobeWindowChrome.Apply，去掉自定义标题栏。
  - ikw:SimpleStackPanel → OobeStackPanel，ui:FontIcon → TextBlock，SystemControl* 画刷 → SettingsCardSurfaceBrush/SettingsCardBorderBrush/PrimaryBrush。
  - 保留 PresetKind 与 SelectPreset 的选中逻辑，卡片边框/单选圆点随选中态切换。

## 3. 关键文件索引

| 文件 | 作用 |
| --- | --- |
| Ink Canvas/Windows/SettingsViews/HandySettingsWindow.xaml(.cs) | 设置窗口壳、导航、标题栏、换肤动画 |
| Ink Canvas/Windows/SettingsViews/Handy/SettingsComponents.xaml(.cs) | SettingsNavItem、SettingsPage、SettingsCard、SettingsExpander、Switch 模板与逻辑 |
| Ink Canvas/Windows/SettingsViews/Handy/SettingsSurfaceResources.cs | 页面/窗口级低透明度画刷、开关配色 |
| Ink Canvas/Windows/SettingsViews/Handy/SettingsComboBoxDropDown.cs | ComboBox 弹层背景替换（不模糊） |
| Ink Canvas/Windows/SettingsViews/ContentDialog.cs | 设置内对话框，已修复重复挂父级 |
| Ink Canvas/SettingsHost/ | 页面注册、缓存、路由、标题 |
| InkCanvas.Controls/LabeledSettingsCard.xaml | 旧卡片，仍被部分设置页与 OOBE 使用 |
| InkCanvas.Controls/Themes/SettingsSwitch.xaml | 旧卡片使用的开关样式 |
| Ink Canvas/Windows/OobeWindow.xaml(.cs) | OOBE 主窗口与流程 |
| Ink Canvas/Windows/OobeWindowChrome.cs | OOBE/预设窗口的 chrome、DWM、Mica 映射 |
| Ink Canvas/Windows/OobeStackPanel.cs | 带 Spacing 的纵向/横向 Panel |
| Ink Canvas/Windows/OobeIcons.cs | Segoe Fluent Icons 字形常量 |
| Ink Canvas/Windows/OobePresetWindow.xaml(.cs) | 预设配置窗口 |
| Ink Canvas/MainWindow_cs/MW_AutoTheme.cs | 全局主题切换入口，触发浮动栏资源重建 |
| Ink Canvas/Helpers/FloatingBarThemeService.cs | 浮动栏主题资源快照与重建 |

## 4. 验证记录

- 构建命令：

~~~powershell
dotnet build "Ink Canvas.sln" -c Debug -p:Platform=x64 --no-restore -v m
~~~

- 在 2b3f4074 合并后的树上执行：**0 警告 0 错误**。
- 设置窗口曾用临时探针逐页截图验证：
  - 导航文字亮度、下拉半透明弹层、启动页 5 个快捷方式徽章、四个组件库多列网格；
  - WindowPage 展开项横线、开关平移动画、整卡点击；
  - 新旧卡片混用的 PowerPointPage 在深/浅色下图标、底色、边框、开关颜色一致。
- OOBE 曾用临时探针强制深/浅色逐页截图验证：
  - 欢迎页、8 个步骤、完成页摘要 8 行、预设窗口深/浅色；
  - StepBar 索引、导航选中、深色 CheckBox 均正常。
- 所有探针文件、--settings-probe / --oobe-probe 启动钩子、截图与脚本均已删除，仓库中没有探针残留。
- 验证边界：OOBE 的标题栏在 RenderTargetBitmap 里是透明的，深色标题栏实际由 DWM 合成；它复用设置窗口同一套 OobeWindowChrome，未单独对真实桌面标题栏截图。

## 5. 未完成 / 后续事项

1. **阶段 5：其余 iNKORE 面**
   - 主窗口、浮动工具栏、PPT 相关窗口仍有 iNKORE 控件。
   - App.xaml 仍有 ui:ThemeResources / ui:XamlControlsResources，两个 iNKORE NuGet 包仍在引用。
   - 在阶段 5 完成前不要删除这些资源或包，否则主窗口会直接缺少样式。
2. **nativeink 旧引擎去留**
   - net6 分支的旧原生墨迹引擎与 net10 的 WinRT 墨迹路线并存问题仍未做最终决策。
   - 上游 6f8f6d22 已加入 WinRT ink forwarding 与回归测试；本轮没有删除任何旧 nativeink 代码。接手时先确认目标分支的墨迹后端，再决定是否清理，避免误删仍被 net6 引用的类型。
3. **下拉真正模糊**
   - 当前产品决策是半透明不模糊，不要重新引入整页 BlurEffect。
   - 如果以后必须做“弹层背景真模糊”，需要把 hc ComboBox 的 AllowsTransparency=True Popup 换成非 layered 的自绘窗口/Popup，成本较高。
4. **文档与构建规范**
   - rules/build.md 中的分支说明仍是旧内容，使用当前 net10 分支时以本文和实际 sln 为准。
   - 新增的 WinRT 测试项目在 rules/build.md 中已有命令，改动墨迹/识别相关代码时需要单独跑。

## 6. 接手检查清单

1. git status 确认工作区干净，git log -5 确认在 net10 分支。
2. 跑第 4 节的构建命令，确认 0 警告 0 错误。
3. 启动主程序，打开设置：
   - 浅色/深色各切一次，检查标题栏、卡片、开关、展开项、下拉框；
   - 打开启动页检查 5 个快捷方式徽章；
   - 打开四个组件库页面检查多列换行；
   - 打开 WindowPage 的“窗口置顶”展开项检查横线与整卡点击。
4. 清空 Startup.HasShownOobe（或使用全新配置）触发 OOBE，走完欢迎、8 步、完成，检查深浅色与 StepBar。
5. 需要继续迁移时，从 docs/refactor/inkore-to-handycontrols.md 的阶段 5 清单开始，不要先删 App.xaml 的 iNKORE 资源。

## 7. 相关提交

| 提交 | 内容 |
| --- | --- |
| caa2950e | 深浅色切换后重建浮动栏主题资源 |
| 93015292 | 下拉改回半透明无模糊并提高不透明度 |
| 7a2ddd28 | 统一混用卡片图标与开关配色，修复 ContentDialog 重入崩溃 |
| e2b136b3 | 统一卡片开关配色并修复展开项分隔线 |
| abe1de59 | OOBE 与预设窗口迁移到 HandyControls |
| 2b3f4074 | 合并上游 WinRT ink forwarding 与测试 |
