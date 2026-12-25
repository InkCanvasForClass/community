# XAML 控件使用规范

## 依赖边界

- 新代码和迁移代码不得引用 `iNKORE.UI.WPF.Modern`、`iNKORE.UI.WPF`，也不要写模仿其命名空间或控件 API 的兼容层。
- UI 由 `HandyControls` 和仓库内纯 WPF 控件组成。缺少对应控件时，按当前需求实现最小、明确的 WPF 控件，不要复制旧库的整套 API。
- 实际 `HandyControls` 控件使用 `xmlns:hc="https://handyorg.github.io/handycontrol"`。
- 设置窗口内的仓库自有组件使用 `xmlns:handy="clr-namespace:Ink_Canvas.Windows.SettingsViews.Handy"`。
- 通用控件使用 `xmlns:controls="clr-namespace:Ink_Canvas.Controls;assembly=InkCanvas.Controls"`。
- 工具栏字形统一从 `ToolbarOriginalIcons`、`ToolbarSvgIcons` 或 `FluentGlyphs` 获取，不再使用 `FontIconData`、`FontIcon` 兼容实现。

## 原生 WPF 控件与 HandyControls 样式

`App.xaml` 固定合并 `hc:ThemeResources` 与 `hc:Theme`，原生 `Button`、`TextBox`、`ComboBox`、`CheckBox`、`RadioButton`、`ToggleButton`、`Slider`、`ScrollViewer`、`TabControl`、`ListBox`、`ListView`、`Expander`、`Menu`、`ToolTip`、`ProgressBar` 等直接使用 HandyControls 的全局隐式样式，不需要逐页重复合并 `<hc:Theme />`。

- 优先使用标准 WPF 控件，由 `App.xaml` 的全局隐式样式统一外观。
- 需要 HandyControls 特有属性或模板时才改用对应 `hc:` 控件，例如 `hc:ComboBox`、`hc:TextBox`、`hc:ScrollViewer`、`hc:TabControl`。
- 局部显式 `Style`/`Template` 会覆盖全局隐式样式；除特殊工具栏、穿透层和自绘控件外，不要复制整套 HandyControls 模板。
- 普通标题、说明、数值和按钮文字统一用 `TextBlock`；只有确实需要 `Target`、访问键等 `Label` 语义时才使用 `Label`。HandyControls 默认把 `Label` 当作带边框的盒子控件，`Resources/HandyControlOverrides.xaml` 会在全局 `hc:Theme` 之后把它兜底覆盖为无边框文本。
- HandyControls 的原生 `Button`/`ToggleButton`/`RepeatButton` 默认写死 `Height=28` 并居中，`MenuItem` 默认写死 `MinWidth=240` 和 `16×16` 图标槽。`Resources/HandyControlOverrides.xaml` 会保留 HCS 模板和配色，但恢复自然高度、WPF 默认拉伸对齐以及自适应菜单列；不要再把这些固定尺寸加回来。
- 需要固定按钮尺寸时直接写在具体控件上（局部值优先于样式）；全局按钮兜底不会再添加 `MinHeight`，避免破坏倒计时箭头等明确指定小高度的控件。
- `BooleanToVisibilityConverter` 由 `App.xaml` 提供，设置页直接使用该资源即可，不再在各页重复声明。
- 不要再在各窗口或弹层里单独合并 `<hc:Theme />`，否则会绕开 App 级样式覆盖。

## 自定义窗口 chrome

所有基于 HandyControls 的独立窗口统一继承 `Ink_Canvas.Windows.HandyChromeWindow`，包括设置、OOBE、反馈、弹窗和工具窗口。

基类统一负责：

- `WindowWin10` 自定义标题栏样式
- 默认 48px 非客户区高度、10px 标题边距、DPI 对齐
- `WindowStyle.SingleBorderWindow` 与原生标题栏按钮屏蔽
- 深浅色 `ThemeManager` 同步
- Mica / 亚克力应用、状态切换后的重应用与 DWM 深色标志
- 窗口级 `HandyChromeSurfaceResources` 半透明表面字典；背景生效时 `RegionBrush`、`SecondaryRegionBrush` 等自动换成低透明度画刷，无背景时回退主题不透明画刷
- 最大化时钳制到工作区、Windows 11 Snap Layout 命中测试

XAML 根节点不要再重复声明 `ShowNonClientArea="True"`、`NonClientAreaHeight="48"`、`TitleMargin="10,0,0,0"`、`UseLayoutRounding="True"` 和 `SnapsToDevicePixels="True"`。只有确实需要不同尺寸的窗口才单独覆盖对应属性。

窗口构造函数完成 `InitializeComponent()` 并加载自身资源后，调用基类的 `ApplyChromeAppearance(settings)`；主题变化调用 `ApplyChromeTheme`，背景切换调用 `ApplyChromeBackdrop`。不要在每个窗口里重复实现 `WindowWin10` 查找、DWM 背景应用、状态恢复或 chrome hook。

窗口需要额外处理表面画刷时，只重写 `OnChromeThemeChanged`、`OnChromeBackdropChanged` 或 `OnChromeStateChanged`，不要复制整个主题/背景流程。

窗口内容最外层不要再铺整页不透明底色；需要内容承载面时统一使用 `RegionBrush` 或 `SecondaryRegionBrush`，需要完全透出窗口背景时用 `Transparent`。不要在窗口 XAML 或代码后置里另建 `...WindowBackground` 一类硬编码纯色画刷，它会盖住系统背景效果。

独立 `UserControl` 页面如果自己合并了 `<hc:Theme />`，必须在加载完成后调用 `HandyChromeSurfaceResources.Attach(Resources)`，让页面级半透明画刷排在 `hc:Theme` 之后；只依赖窗口资源会被页面自己的主题字典遮住。

## ComboBox 不设置宽度

设置页中的 `<ComboBox>` 不得设置 `Width`、`MinWidth` 或 `MaxWidth`，应由布局和内容决定宽度。

独立弹窗或特殊工具栏面板如果因布局约束确实需要宽度，优先限制父容器，不要给 ComboBox 本身写死宽度。

## ComboBox 与弹出控件的触摸点击

**症状**：触摸屏上点 ComboBox 第一下没反应、需要点两下；或者下拉刚展开就收起；拖完 Slider 后点其他控件第一下也没反应。

**已确认的根因和修法：**

1. **不要在 TouchUp / StylusUp 上设 `e.Handled = true`**
   - WPF 触摸栈要靠这次抬起完成触摸设备与“触控转鼠标”状态复位；隧道阶段吞掉抬起，下一次触摸会沿用本次抬起点，表现为首击不中。
   - 相关：`Ink Canvas/Helpers/SliderTouchHelper.cs`。

2. **拖动结束要释放 Thumb / 子树残留捕获**
   - 触摸拖 Slider 时捕获通常落在 `Thumb` 上，只释放 Slider 自身不够。
   - 相关：`SliderTouchHelper.ReleaseResidualPointerCaptures`、`GlobalTouchInput` 的新接触清理。

3. **弹层内要禁用 WPF PressAndHold / Flicks 等触摸反馈**
   - 否则弹层内首下点击会被系统手势拖延或吞掉。
   - 相关：`InkCanvas.Controls/Helpers/TapClickHelper.cs` 的 `DisableStylusGestures` / `TapClickHelper`。

4. **菜单和弹层在外部按下时就收起，不要等抬起**
   - 相关：`MainWindow.DismissSubPanelsOnOutsidePress`，主窗口、浮动工具栏和 chrome 窗的 `PreviewMouseDown / PreviewTouchDown / PreviewStylusDown` 都要挂。

5. **独立调试窗里的二选一优先用 RadioButton**
   - 这类窗口不受设置页“互斥项必须用 ComboBox”的约束；两个 `RadioButton` 不进 Popup，能避开 ComboBox 弹出层的触摸问题。
   - 相关：`Ink Canvas/Windows/RawSizeOverrideWindow.xaml`。

## 设置页基础结构

设置页根元素使用：

```xml
<handy:SettingsPage
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:handy="clr-namespace:Ink_Canvas.Windows.SettingsViews.Handy"
    Title="页面标题">
    <handy:SimpleStackPanel MaxWidth="1000"
                            HorizontalAlignment="Stretch"
                            Spacing="4">
        <!-- 设置卡片 -->
    </handy:SimpleStackPanel>
</handy:SettingsPage>
```

- 不再继承或引用旧 `ui:Page`。
- 页面标题、描述和滚动容器由 `handy:SettingsPage` 统一处理，不要在页面内重复套 `ScrollViewer`。
- 普通设置项按纵向使用 `handy:SimpleStackPanel Spacing="4"` 排布。
- 非设置页的通用间距容器使用 `controls:SpacingStackPanel`。

## controls:LabeledSettingsCard

单个独立开关设置项统一使用 `controls:LabeledSettingsCard`。它由仓库内纯 WPF 控件组成，标题、说明和右侧开关一次完成。

| 属性 | 类型 | 说明 |
| --- | --- | --- |
| `Header` | `string` | 设置项标题 |
| `Description` | `string` | 设置项描述，可选 |
| `Icon` | `object` | 字形字符串或图标元素，推荐传 `handy:SettingsIcons` 常量 |
| `IconSource` | `ImageSource` | 图片图标，优先级高于 `Icon` |
| `HeaderIcon` | `object` | 自定义图标元素，优先级最高 |
| `IsOn` | `bool` | 开关状态，默认 `false` |
| `SwitchName` | `string` | 内部 `SettingsSwitch` 的 Name |
| `ShowWhen` | `bool` | 为 `false` 时折叠卡片 |
| `ShowSwitchState` | `bool` | 在开关旁显示状态文字 |
| `Toggled` | `RoutedEventHandler` | 开关变化事件 |

最简单且推荐的声明式写法：

```xml
<controls:LabeledSettingsCard
    Header="{x:Static props:CanvasStrings.Canvas_HideInkOnExit}"
    Description="{x:Static props:CanvasStrings.Canvas_HideStrokeWhenSelectingHint}"
    Icon="{x:Static handy:SettingsIcons.Hide}"
    SwitchName="ToggleSwitchHideStrokeWhenSelecting"
    helpers:SettingsBinder.PropertyPath="Canvas.HideStrokeWhenSelecting" />
```

需要联动其他控件或立即执行副作用时，再使用事件：

```xml
<controls:LabeledSettingsCard x:Name="CardEnableUpdate"
    Header="{x:Static props:UpdateStrings.Update_AutoCheck}"
    Icon="{x:Static handy:SettingsIcons.Sync}"
    SwitchName="ToggleSwitchAutoUpdate"
    Toggled="CardEnableUpdate_Toggled" />
```

## handy:SettingsCard

非独立开关类设置项使用 `handy:SettingsCard`。右侧内容可以放 `ComboBox`、`Slider`、`Button` 或一个水平布局容器。

```xml
<handy:SettingsCard
    Header="{x:Static props:CanvasStrings.Canvas_EraserSize}"
    Description="{x:Static props:CanvasStrings.Canvas_EraserSizeHint}">
    <handy:SettingsCard.HeaderIcon>
        <handy:Icon Glyph="{x:Static handy:SettingsIcons.EraseTool}" />
    </handy:SettingsCard.HeaderIcon>
    <ComboBox x:Name="ComboBoxEraserSize">
        <ComboBoxItem Content="{x:Static props:CanvasStrings.Canvas_EraserSize_Small}" />
        <ComboBoxItem Content="{x:Static props:CanvasStrings.Canvas_EraserSize_Medium}" />
    </ComboBox>
</handy:SettingsCard>
```

右侧放多个控件时使用 `handy:SimpleStackPanel`：

```xml
<handy:SettingsCard Header="{x:Static props:AdvancedStrings.NibModeBoundsWidthHeader}">
    <handy:SimpleStackPanel Orientation="Horizontal" Spacing="8">
        <TextBlock x:Name="SomeSliderText"
                   VerticalAlignment="Center"
                   FontFamily="Consolas" />
        <Slider x:Name="SomeSlider"
                MinWidth="180"
                Minimum="1"
                Maximum="50"
                IsSnapToTickEnabled="True"
                TickFrequency="1"
                TickPlacement="None" />
    </handy:SimpleStackPanel>
</handy:SettingsCard>
```

需要整张卡片响应点击时使用：

```xml
<handy:SettingsCard Header="工具栏按钮管理"
                    Description="前往工具栏设置页面管理组件显示与排序。"
                    IsClickEnabled="True"
                    Click="CardFloatingBarButtons_Click">
    <handy:SettingsCard.HeaderIcon>
        <handy:Icon Glyph="{x:Static handy:SettingsIcons.ViewAll}" />
    </handy:SettingsCard.HeaderIcon>
</handy:SettingsCard>
```

## handy:SettingsExpander

相关设置折叠为一组时使用 `handy:SettingsExpander`。

- 组总开关直接放在 `SettingsExpander` 的内容区，使用 `handy:Switch`。
- 带总开关的分组把 `IsExpanded` 单向绑定到总开关的 `IsOn`。
- 子项放到 `handy:SettingsExpander.Items`，并统一使用 `handy:SettingsCard`。
- `SettingsExpander.Items` 内不得放 `controls:LabeledSettingsCard`。
- 没有总开关、需要默认展开的分组直接设置 `IsExpanded="True"`。

```xml
<handy:SettingsExpander
    Header="{x:Static props:CanvasStrings.Canvas_LongPressUndoClear}"
    Description="{x:Static props:CanvasStrings.Canvas_LongPressUndoClearHint}"
    IsExpanded="{Binding IsOn, ElementName=ToggleSwitchLongPressUndoClear, Mode=OneWay}">
    <handy:SettingsExpander.HeaderIcon>
        <handy:Icon Glyph="{x:Static handy:SettingsIcons.Undo}" />
    </handy:SettingsExpander.HeaderIcon>
    <handy:Switch x:Name="ToggleSwitchLongPressUndoClear"
                  helpers:SettingsBinder.PropertyPath="Canvas.EnableLongPressUndoClear" />
    <handy:SettingsExpander.Items>
        <handy:SettingsCard
            Header="{x:Static props:CanvasStrings.Canvas_LongPressUndoClearNotify}"
            Description="{x:Static props:CanvasStrings.Canvas_LongPressUndoClearNotifyHint}"
            IsEnabled="{Binding IsOn, ElementName=ToggleSwitchLongPressUndoClear}">
            <handy:Switch
                helpers:SettingsBinder.PropertyPath="Canvas.NotifyAfterLongPressUndoClear" />
        </handy:SettingsCard>
    </handy:SettingsExpander.Items>
</handy:SettingsExpander>
```

## 开关控件

- 设置页中的开关使用 `handy:Switch`，它继承自 WPF `ToggleButton`。
- `controls:LabeledSettingsCard` 内部使用仓库自有的 `SettingsSwitch`。
- 弹出面板或非设置页中的独立开关可继续使用现有 WPF `ToggleButton` 或带 `SettingsSwitchStyle` 的控件，不要为了统一外观引入新的第三方开关。
- 不再使用 `ui:ToggleSwitch` 或任何 iNKORE 开关。

## 互斥选项

同一设置项存在多个互斥选项时，使用 `handy:SettingsCard` + `ComboBox`。

```xml
<handy:SettingsCard Header="{x:Static props:ThemeStrings.Theme_Label}">
    <handy:SettingsCard.HeaderIcon>
        <handy:Icon Glyph="{x:Static handy:SettingsIcons.Personalize}" />
    </handy:SettingsCard.HeaderIcon>
    <ComboBox x:Name="ComboBoxTheme"
              SelectionChanged="ComboBoxTheme_SelectionChanged">
        <ComboBoxItem Content="{x:Static props:ThemeStrings.Theme_Light}" />
        <ComboBoxItem Content="{x:Static props:ThemeStrings.Theme_Dark}" />
        <ComboBoxItem Content="{x:Static props:ThemeStrings.Theme_System}" />
    </ComboBox>
</handy:SettingsCard>
```

不要用两个或多个独立 `LabeledSettingsCard`、`CheckBox` 表示互斥选项。

## Slider 数值显示

Slider 旁显示实时数值时，在 `LoadSettings()` 设置初始值后显式刷新一次文本；在 `_isLoaded` 守卫之前更新文本，避免加载阶段漏刷。

```csharp
private void UpdateSliderText(Slider slider, TextBlock textBlock, string format)
{
    if (slider == null || textBlock == null) return;
    textBlock.Text = string.Format(format, slider.Value);
}

private void SomeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
{
    UpdateSliderText(SomeSlider, SomeSliderText, "{0:0}");
    if (!_isLoaded) return;

    SettingsManager.Settings.SomeSection.SomeValue = (int)e.NewValue;
    SettingsManager.SaveSettingsToFile();
}
```

需要限制小数精度时，在保存前对值执行 `Math.Round`，再写回设置模型。

## 控件选择速查

| 场景 | 使用控件 |
| --- | --- |
| 独立开关设置项 | `controls:LabeledSettingsCard` |
| 右侧放 ComboBox、Slider、Button | `handy:SettingsCard` |
| 整张卡片可点击跳转 | `handy:SettingsCard IsClickEnabled="True"` |
| 多个相关设置折叠 | `handy:SettingsExpander` |
| 分组总开关 | `handy:Switch` |
| 分组子项 | `handy:SettingsCard` + 对应内容控件 |
| 互斥选项 | `handy:SettingsCard` + `ComboBox` |
| 通用设置页根容器 | `handy:SettingsPage` |
| 设置页纵向排布 | `handy:SimpleStackPanel` |
| 通用弹层纵向排布 | `controls:SpacingStackPanel` |
