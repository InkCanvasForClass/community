# HandyControls 3.7.0 用法速查（源码核实）

> 适用版本：本仓库 `Ink Canvas/InkCanvasForClass.csproj` L133 引用 `HandyControls` **3.7.0**（ghost1372 维护的 HandyControl fork，MIT）。
> 核实依据：
> - `[3.7]` = `C:/Users/PrefacedCorg/AppData/Local/Temp/hc37/HandyControl.decompiled.cs`（从 NuGet 包 `handycontrols/3.7.0/lib/net10.0/HandyControl.dll` 反编译，82222 行）。**属性名、默认值、行为以此为准**。
> - `[src]` = `C:/Users/PrefacedCorg/AppData/Local/Temp/hcsrc/src/Shared/HandyControl_Shared/`（官方 HandyControl **3.6.0 源码**，用来核对样式 key 与模板结构；文中样式路径都相对 `[src]Themes/`）。
> - 3.7.0 的样式 key 已用程序集字符串逐一核对“存在/不存在”，凡标「3.7 实测」的即是二进制里查到的事实。
> - 3.7.0 官方包自带的 md 文档只有 readme；`doc/source/handycontrol/` 是 3.6 官方中文文档，凡引用会注明「3.6 文档」。

**版本差异先记住三条（后面反复用到）**

| 主题 | 3.6 文档/源码 | 3.7.0 实际 |
|---|---|---|
| App.xaml 合并 | `SkinDefault.xaml` + `Theme.xaml` | `hc:ThemeResources` + `hc:Theme`（[3.7] Theme/ThemeResources L34155-35010，readme 同） |
| 皮肤切换 | `SkinManager` / SkinDefault/SkinDark/SkinViolet | **没有 Skin 概念**；只有 `ApplicationTheme.Light/Dark` + `AccentColor`（[3.7] 全文无 SkinType/SkinViolet，仅注册表常量含 Skin） |
| `hc:Expander`/`hc:CheckBox`/`hc:RadioButton`/`hc:Slider` | 文档口吻像 HC 控件 | **HC 3.7 没有这些类**，全是原生 WPF 控件 + HC 隐式样式（[3.7] 类表实测） |

---

## 0. 接入与命名空间

### 0.1 App.xaml（3.7 唯一正确写法）

依据：`[3.7]` ThemeResources L34981 / Theme L34155；`handycontrols/3.7.0/docs/readme.md` Usage 段。

```xml
<Application x:Class="InkCanvasForClass.App"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:hc="https://handyorg.github.io/handycontrol">
    <Application.Resources>
        <ResourceDictionary>
            <ResourceDictionary.MergedDictionaries>
                <hc:ThemeResources/>
                <hc:Theme/>
            </ResourceDictionary.MergedDictionaries>
        </ResourceDictionary>
    </Application.Resources>
</Application>
```

顺序不能反：`ThemeResources` 负责把 `Themes/Basic/Colors/Light.xaml` 或 `Dark.xaml` 塞进合并字典的 index 0，`Theme` 的构造函数只做一件事——`MergedDictionaries.Add(ControlsResources)`（`ControlsResources.Source = Themes/Theme.xaml`）。先有颜色字典，`Theme.xaml` 里的 `{DynamicResource RegionBrush}` 才能解析。

### 0.2 xmlns

```xml
xmlns:hc="https://handyorg.github.io/handycontrol"
```

这是 `XmlnsDefinition` 映射，同时覆盖 `HandyControl.Controls`、`HandyControl.Data`、`HandyControl.Interactivity` 等命名空间；不要写 `clr-namespace:HandyControl.Controls`（虽然能编，但 `hc:Interaction.Triggers`、`hc:Lang` 这类会找不到）。

### 0.3 深浅色与强调色（运行时）

```csharp
using HandyControl.Themes;

// 跟随系统（默认 false，设为 true 才跟随；读取 HKCU\...\Themes\Personalize\AppsUseLightTheme）
ThemeManager.Current.UsingSystemTheme = true;

// 强制浅色 / 深色
ThemeManager.Current.ApplicationTheme = ApplicationTheme.Dark;   // 或 ApplicationTheme.Light

// 强调色（Brush 类型；实际会覆盖 Application.Resources 的 PrimaryBrush / DarkPrimaryBrush / TitleBrush）
ThemeManager.Current.AccentColor = new SolidColorBrush(Color.FromRgb(0x4C, 0xC2, 0xA8));
```

可以写在 `App.OnStartup` 里，也可以在设置页里随时改；换成 `ApplicationTheme` 后 `ThemeResources` 会 `ApplyApplicationTheme` 换掉颜色字典，所有 `DynamicResource` 画刷即时生效。

单窗口/单元素覆盖主题（附加属性，类型 `ElementTheme`，取值 Default/Light/Dark）：

```xml
<hc:Window ... hc:ThemeManager.RequestedTheme="Dark">
```

`Default` 表示跟随 `ApplicationTheme`（[3.7] ThemeManager L34195-35000，`SetRequestedTheme` 在 L34668）。

### 0.4 常见接入坑

- `ThemeResources.Current` 是静态单例，但**构造函数不报错**：`public ThemeResources() { if (Current == null) Current = this; }`（`[3.7]` L35131-35137），所以第二个实例会被静默忽略、不成为 `Current`（它的颜色字典也不会挂上去，换肤/局部主题就失效了）。只有**手动再次给 `Current` 赋值**才会 `throw new InvalidOperationException("Current cannot be changed after it is set.")`。**不要在 Window.Resources / 用户控件里再 new 一个 `hc:ThemeResources`**，要局部换主题用 0.3 的附加属性。
- 3.6 文档里的 `pack://application:,,,/HandyControl;component/Themes/SkinDefault.xaml` 在 3.7.0 **无效**（资源不存在）。
- `Theme.xaml` 是自动生成的聚合文件，不要手改；要覆盖样式请在 App 级资源里 `BasedOn` 后覆盖 key。

---

## 1. hc:Window —— 自绘标题栏窗口

依据：`[3.7]` L58860-59700（类、DP、WindowChrome、全屏、系统菜单、Win11 命中测试）；`[src]Themes/Styles/Window.xaml` L49-300（模板 `WindowWin10Template`、样式 `WindowWin10`）；3.6 文档 `extend_controls/window/index.md`。

```csharp
[TemplatePart(Name = "PART_NonClientArea", Type = typeof(UIElement))]
public class Window : System.Windows.Window
```

它仍是 `System.Windows.Window` 的子类，`Title`/`Icon`/`WindowStartupLocation`/`Owner` 全部照旧；只是用 `WindowChrome` 把原生标题栏藏掉、自己画一条。

### 1.1 属性（3.7 DP 默认值）

| 属性 | 类型 | 默认值 | 说明 |
|---|---|---|---|
| `ShowNonClientArea` | bool | `true` | 是否显示自绘标题栏；false 时标题栏高度归零，窗口不能拖（要自己处理 DragMove） |
| `ShowTitle` | bool | `true` | 标题栏左侧 `Title` 是否显示（要同时有 `Title` 才可见） |
| `ShowIcon` | bool | `true` | 标题栏左侧 `Icon` 是否显示（3.7 新增 DP，文档表里没有） |
| `NonClientAreaHeight` | double | `22` | 标题栏高度；内部 `CaptionHeight = NonClientAreaHeight - 7`，最大化时自动 +8 |
| `NonClientAreaContent` | object | `null` | 标题栏**中间**区域内容（图标与按钮之间） |
| `NonClientAreaBackground` | Brush | `null`（样式给 `RegionBrush`） | 标题栏背景 |
| `NonClientAreaForeground` | Brush | `null`（样式给 `PrimaryTextBrush`） | 标题栏前景 |
| `TitleAlignment` | HorizontalAlignment | `Left` | 标题对齐 |
| `TitleMargin` | Thickness | `0` | 标题外边距 |
| `ShowMinButton` / `ShowMaxButton` / `ShowCloseButton` | bool | `true` | 三个系统按钮是否显示 |
| `CloseButtonBackground` / `Foreground` | Brush | `Transparent` / `White` | 关闭按钮常态色（样式会覆盖前景为 `PrimaryTextBrush`） |
| `CloseButtonHoverBackground` / `HoverForeground` | Brush | `null`（样式 `#e81123` / `White`） | 关闭按钮悬停 |
| `OtherButtonBackground` / `Foreground` | Brush | `Transparent` / `White` | 最小化/最大化按钮 |
| `OtherButtonHoverBackground` / `HoverForeground` | Brush | `null`（样式 `DarkMaskBrush` / `PrimaryTextBrush`） | 其余按钮悬停 |
| `SystemBackdropType` | `BackdropType` | `Auto` | 云母/亚克力材质，见 1.4 |
| `IsFullScreen` | bool | `false` | 全屏（隐藏标题栏并保存/恢复 WindowState） |

继承属性里常用的还有 `Title`、`Icon`、`WindowState`、`ResizeMode`、`WindowStartupLocation`、`SizeToContent`。

### 1.2 最小可抄 XAML

```xml
<hc:Window x:Class="InkCanvasForClass.Views.MainWindow"
           xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
           xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
           xmlns:hc="https://handyorg.github.io/handycontrol"
           Title="Ink Canvas" Icon="/Resources/icon.ico"
           Width="1200" Height="800"
           WindowStartupLocation="CenterScreen"
           Background="{DynamicResource RegionBrush}">

    <!-- 标题栏中间的自定义内容：不写就用原生按钮区 -->
    <hc:Window.NonClientAreaContent>
        <TextBlock Text="未命名画布" VerticalAlignment="Center" Margin="12,0"
                   Foreground="{DynamicResource SecondaryTextBrush}"/>
    </hc:Window.NonClientAreaContent>

    <!-- 这一层才是窗口内容区（Window.Content） -->
    <Grid>
        <TextBlock Text="Hello HandyControls" HorizontalAlignment="Center" VerticalAlignment="Center"/>
    </Grid>
</hc:Window>
```

### 1.3 标题栏的“内容区”到底是谁

`WindowWin10Template` 的结构（`[src]Themes/Styles/Window.xaml` L49-107）：

| 位置 | 模板元素 | 对应属性/内容 |
|---|---|---|
| Row0 整行 | `Grid x:Name="PART_NonClientArea"` | `NonClientAreaBackground` / `NonClientAreaForeground` |
| Row0 左 | 图标 + `Title` | `ShowIcon` + `Icon`、`ShowTitle` + `Title` |
| Row0 中 | `ContentPresenter x:Name="ContentPresenterMain"` | **`NonClientAreaContent`** |
| Row0 右 | `StackPanel x:Name="ButtonPanel"` | 最小化/最大化/还原/关闭四个 Button（`ButtonMin`/`ButtonMax`/`ButtonRestore`/`ButtonClose`） |
| Row1 | `AdornerDecorator > ContentPresenter` | **窗口内容（`Window.Content`）**，即你写在 `<hc:Window>` 直接子级的东西 |

所以：**`NonClientAreaContent` 是标题栏里的装饰位，不是内容区**；窗口主体仍然写 `Window.Content`。

模板部件只有三个会被代码 `GetTemplateChild`：`PART_NonClientArea`（`UIElement`）、`ButtonMax`、`ButtonRestore`（`[3.7]` L59365-59371）。自定义 `ControlTemplate` 时至少要保留 `PART_NonClientArea`，否则 `ShowNonClientArea`/全屏逻辑失效。

### 1.4 内部机制（决定了很多坑）

- **WindowChrome**（`[3.7]` ApplyWindowChrome L59244-59266）：`CaptionHeight = NonClientAreaHeight - 7`、`CornerRadius = 8`、`GlassFrameThickness = -1`、`ResizeBorderThickness = 6`；`ResizeMode=NoResize` 或最大化时 `ResizeBorderThickness = 0`。`CaptionHeight` 用 Binding 绑在 `NonClientAreaHeight` 上，所以改标题栏高度会同步改拖拽区。
- **最大化补偿**：`OnStateChanged` 里最大化会 `BorderThickness = 0` 且 `NonClientAreaHeight += 8`，还原时恢复（L59379-59393）。所以别把 `NonClientAreaHeight` 写死成 22 去算像素。
- **命令绑定**（`[3.7]` OnLoaded L59400 起）：`SystemCommands.MinimizeWindowCommand`→最小化、`MaximizeWindowCommand`→最大化、`RestoreWindowCommand`→还原、`CloseWindowCommand`→`Close()`、`ShowSystemMenuCommand`→在标题栏底部弹系统菜单。自定义按钮直接绑这些命令即可。
- **默认样式**：静态构造函数里 `FrameworkElement.StyleProperty.OverrideMetadata(typeof(Window), new FrameworkPropertyMetadata(ResourceHelper.GetResourceInternal<Style>("WindowWin10")))`（L59352），所以只要合并了 `Theme`，`hc:Window` 不写 `Style` 就是 Win10 风格。
- **Win11 按钮 hover**：`WM_NCHITTEST` 里对 `ButtonMax`/`ButtonRestore` 做命中测试并设置 `OtherButtonHoverBackground`（L59450 之后）。

### 1.5 SystemBackdropType（云母/亚克力）

`BackdropType` 枚举（`[3.7]` L20703）：`Auto`、`Mica`、`Acrylic`、`Tabbed`、`Disable`。

`MicaHelper.IsSupported` 判定规则（L20714 起）：

| 值 | 支持条件 |
|---|---|
| `Auto` / `Tabbed` | Windows build >= 10.0.22523 |
| `Mica` | Windows build >= 22000 |
| `Acrylic` | Win7~Win8.0，或 Win10 < 22000，或 >= 22523 |
| `Disable` | 恒支持（等于关掉） |

```xml
<hc:Window SystemBackdropType="Mica" Background="Transparent">
```

不支持的系统会自动退化为普通不透明白底（不会抛异常）。也可以代码调 `MicaHelper.Apply(window, BackdropType.Mica)` / `MicaHelper.ApplyDarkMode(window)`。

### 1.6 与 System.Windows.Window 的差异坑（重要）

1. **绝对不要设 `WindowStyle="None"`**。`WindowWin10` 模板里有一组 Trigger：`WindowStyle=None` → `ShowNonClientArea=False`（`[src]Themes/Styles/Window.xaml` L146 附近），结果是标题栏直接消失、窗口拖不动。要隐藏标题栏请用 `ShowNonClientArea="False"`。
2. 不要开 `AllowsTransparency="True"`：和 `WindowChrome` 冲突，最大化/还原会出黑边或点击穿透。要圆角/阴影用 `WindowChrome` 自带 `CornerRadius=8`。
3. `NonClientAreaHeight` 是“设计高度”，最大化会被内部 +8；用 `ActualHeight` 或绑定都不要假设恒等于 22。
4. `SizeToContent="WidthAndHeight"` 时 `OnLoaded` 会临时改 `Height` 再异步改回（L59420 附近），窗口会出现一次尺寸跳动；固定尺寸窗口不要开。
5. 标题栏中间放了可交互控件（搜索框、Tab）时，需要给控件所在元素加 `WindowChrome.IsHitTestVisibleInChrome="True"`（模板里 `ButtonPanel` 和 `ContentPresenterMain` 已经加了），否则点击会被当成拖窗口。
6. `ShowNonClientArea="False"` 后 `PART_NonClientArea` 高度为 0，`NonClientAreaContent` 也不会显示；此时窗口没有拖动区，需要自己 `MouseLeftButtonDown` 里 `DragMove()`。
7. `hc:Window` 的 `Content` 仍然是 `Window.Content`；别把主界面塞进 `NonClientAreaContent`（会被限制在 22px 高的标题栏里）。
8. 3.7 还有附加属性 `hc:WindowAttach.ExtendContentToNonClientArea`（`[3.7]` WindowAttach L53001）：为 true 时样式触发器把模板换成 `WindowWin10ExtendContentToNonClientTemplate`，内容会延伸到标题栏下面；此时标题栏按钮仍浮在上层，给内容顶部留出 `NonClientAreaHeight` 的 Padding。另有 `hc:WindowAttach.IgnoreAltF4`、`hc:WindowAttach.ShowInTaskManager`（Notification 样式里用到）。
9. `Icon`/`Title` 为空时对应区域自动隐藏（模板用 MultiBinding 同时判断 Show* 与值是否为空），不需要手动清空。
10. 窗口关闭命令：`Command="{x:Static SystemCommands.CloseWindowCommand}"`，`CommandParameter` 传窗口自身或留空（命令目标是当前窗口）。

---

## 2. hc:SideMenu / hc:SideMenuItem —— 左侧分组导航

依据：`[3.7]` SideMenu L73301-73560、SideMenuItem L73619-73850；`[src]Themes/Styles/Base/SideMenuBaseStyle.xaml`（全部样式与模板）、`[src]Themes/Styles/SideMenu.xaml`（隐式样式 + `SideMenuAccordion`）；3.6 文档 `extend_controls/sideMenu/index.md`。

```csharp
public class SideMenu : HeaderedSimpleItemsControl   // [DefaultProperty("Items")] [ContentProperty("Items")]
public class SideMenuItem : HeaderedSimpleItemsControl, ISelectable, ICommandSource
```

### 2.1 SideMenu 属性/事件

| 成员 | 类型 | 默认值 | 说明 |
|---|---|---|---|
| `AutoSelect` | bool | `true` | 点“分组”时自动选中组内第一项 |
| `ExpandMode` | `ExpandMode` | `ShowOne` | 子项展开模式，见下表 |
| `PanelAreaLength` | double | `double.NaN` | 子项容器长度；源码注释：只支持垂直布局，所以不叫 PanelAreaHeight |
| `SelectionChanged` | `EventHandler<FunctionEventArgs<object>>` | - | 选中项变化；`e.Info` 是 `SideMenuItem` |
| `SelectionChangedEvent` | RoutedEvent（Bubble） | - | 可用 `EventTrigger` 转发到命令 |

`ExpandMode`（`HandyControl.Data`，`[3.7]` L37082）：

| 值 | 行为 |
|---|---|
| `ShowOne` | 最多展开一项，点当前项不能折叠（默认） |
| `ShowAll` | 所有分组都展开，且不可折叠 |
| `Accordion` | 同 ShowOne，但容器尺寸不随项数变化（手风琴） |
| `Freedom` | 没有任何限制，可同时展开多项、也可全部折叠 |

### 2.2 SideMenuItem 属性

| 属性 | 类型 | 默认值 | 说明 |
|---|---|---|---|
| `Header` | object | null | 标题（继承自 HeaderedSimpleItemsControl） |
| `Icon` | object | null | 图标，可放任意 UIElement（`Image`/`Path`/`TextBlock`） |
| `IsSelected` | bool | `false` | 是否选中 |
| `Role` | `SideMenuItemRole` | **`Header`** | `Header`=分组、`Item`=叶子。DP 默认值是 `Header`，但 `SideMenu` 默认样式把顶层 `ItemContainerStyle` 设为 `SideMenuItemHeaderBaseStyle`（其中 `ItemContainerStyle=SideMenuItemBaseStyle`，后者 `<Setter Property="Role" Value="Item"/>`），所以正常嵌套时子项会自动是 `Item`，不用手写 |
| `Command` / `CommandParameter` / `CommandTarget` | ICommand / object / IInputElement | null | 点击执行；`OnSelected` 里会先 `RaiseEvent` 再 `Execute` |
| `Items` | ItemCollection | - | 嵌套子项（`ContentProperty("Items")`） |
| `Selected` | `RoutedEventHandler` | - | 叶子项被选中时冒泡 |

### 2.3 可直接抄的导航 XAML

```xml
<hc:SideMenu Width="220" BorderThickness="0,1,1,0"
             AutoSelect="True" ExpandMode="ShowOne"
             SelectionChanged="OnSideMenuSelectionChanged">
    <hc:SideMenuItem Header="绘图">
        <hc:SideMenuItem.Icon>
            <TextBlock Text="&#xE70F;" FontFamily="Segoe Fluent Icons" FontSize="18"/>
        </hc:SideMenuItem.Icon>
        <hc:SideMenuItem Header="画笔" IsSelected="True">
            <hc:SideMenuItem.Icon>
                <TextBlock Text="&#xE76D;" FontFamily="Segoe Fluent Icons"/>
            </hc:SideMenuItem.Icon>
        </hc:SideMenuItem>
        <hc:SideMenuItem Header="橡皮">
            <hc:SideMenuItem.Icon>
                <TextBlock Text="&#xE75A;" FontFamily="Segoe Fluent Icons"/>
            </hc:SideMenuItem.Icon>
        </hc:SideMenuItem>
    </hc:SideMenuItem>
    <hc:SideMenuItem Header="设置">
        <hc:SideMenuItem.Icon>
            <TextBlock Text="&#xE713;" FontFamily="Segoe Fluent Icons" FontSize="18"/>
        </hc:SideMenuItem.Icon>
        <hc:SideMenuItem Header="常规"/>
        <hc:SideMenuItem Header="关于"/>
    </hc:SideMenuItem>
</hc:SideMenu>
```

事件处理：

```csharp
private void OnSideMenuSelectionChanged(object sender, FunctionEventArgs<object> e)
{
    if (e.Info is SideMenuItem item && item.Role == SideMenuItemRole.Item)
    {
        // item.Header / item.CommandParameter 都可以拿
    }
}
```

注意 `FunctionEventArgs<object>` 来自 `HandyControl.Data`；`e.Info` 是 `object`，必须模式匹配成 `SideMenuItem`。

### 2.4 选中态样式与可改的 key

选中效果是三层叠加（`[src]Themes/Styles/Base/SideMenuBaseStyle.xaml`）：

| 层级 | 触发器 | 效果 |
|---|---|---|
| 叶子项 `SideMenuItemBaseStyle`（L5-46） | `IsSelected=True` | 左边 4px 竖条 `BorderBrush=PrimaryBrush`、背景 `SecondaryRegionBrush`、标题加粗 |
| 顶部组 `SideMenuItemHeaderBaseStyle`（L86-128） | `IsSelected=True` | 只给左边 4px 竖条 `BorderBrush=BorderBrush`，不加粗（组选中≠叶子选中） |
| 悬停 | `IsMouseOver` | 背景 `SecondaryRegionBrush` |
| 叶子祖先选中 | `DataTrigger` 祖先 `IsSelected=True` | 竖条先用 `BorderBrush` 占位（避免子项继承高亮） |

可直接引用的资源 key（3.7 实测存在）：`SideMenuBaseStyle`、`SideMenuAccordion`、`SideMenuItemBaseStyle`、`SideMenuItemAccordionBaseStyle`、`SideMenuItemHeaderBaseStyle`、`SideMenuItemHeaderAccordionBaseStyle`。另外程序集里存在 `SideMenuItemSelected`，但 3.6 源码中查不到定义，用途无法确认——自定义选中态请 `BasedOn="{StaticResource SideMenuItemBaseStyle}"` 后改 `IsSelected` 触发器，最稳。

```xml
<Style x:Key="MySideMenuItem" TargetType="hc:SideMenuItem"
       BasedOn="{StaticResource SideMenuItemBaseStyle}">
    <Style.Triggers>
        <Trigger Property="IsSelected" Value="True">
            <Setter Property="Background" Value="{DynamicResource PrimaryBrush}"/>
            <Setter Property="Foreground" Value="{DynamicResource TextIconBrush}"/>
        </Trigger>
    </Style.Triggers>
</Style>
```

### 2.5 使用坑

- 顶层项 vs 叶子项：`Role` 默认是 `Header`。HC 的样式通过 `ItemContainerStyle` 自动分级（`SideMenuBaseStyle` 设 `SideMenuItemHeaderBaseStyle`，Header 样式又把自己的子项容器设为 `SideMenuItemBaseStyle`，后者 `Role=Item`）。**正常按 2.3 那样嵌套就不用写 Role**；如果你绕过 `ItemContainerStyle` 自己塞容器，记得手动设。
- `AutoSelect=true` 时点分组会自动选中第一个子项（`SelectDefaultItem()`，L73472-73480），如果只是“展开”不想换页，设 `AutoSelect="False"`。
- 同一个 `SideMenu` 只有一个“当前项”：源码维护 `_selectedItem`，选中新项会把旧项 `IsSelected=false`。两个菜单之间不会联动。
- 叶子项点击会先触发 `Selected`（RoutedEvent），再执行 `Command`，最后 `SideMenu` 冒泡 `SelectionChanged`；命令与事件二选一即可，不要重复处理。
- 图标列固定 40px，没有 `Icon` 时该列 `Collapsed`（模板 `PresenterIcon` Trigger）。图标内容超宽会被裁。
- 目前只支持垂直布局（3.6 文档和 3.7 源码注释都明确写了）；不要尝试横过来当 TopMenu。
- `PanelAreaLength` 为 `NaN` 时高度自适应；`Accordion` 模式 `SideMenuAccordion` 样式里把它写死成 200（`[src]Themes/Styles/SideMenu.xaml` L9-10），想改就覆盖样式。
- 选中项背景 `SecondaryRegionBrush`、竖条 `PrimaryBrush`，深色模式自动跟随；不要写死颜色。

---

## 3. hc:Card —— 带页眉/页脚的内容卡片

依据：`[3.7]` Card L44796；`[src]Themes/Styles/Base/CardBaseStyle.xaml`（模板）；3.6 文档 `extend_controls/card/index.md`。

```csharp
public class Card : ContentControl
{
    public object Header; public DataTemplate HeaderTemplate;
    public DataTemplateSelector HeaderTemplateSelector; public string HeaderStringFormat;
    public object Footer; public DataTemplate FooterTemplate;
    public DataTemplateSelector FooterTemplateSelector; public string FooterStringFormat;
}
```

### 3.1 属性

| 属性 | 说明 |
|---|---|
| `Content` | 卡片主体（`ContentControl.Content`） |
| `Header` + `HeaderTemplate` / `HeaderTemplateSelector` / `HeaderStringFormat` | 页眉；`Header` 为空时整条页眉隐藏（`Object2VisibilityConverter`） |
| `Footer` + `FooterTemplate` / `FooterTemplateSelector` / `FooterStringFormat` | 页脚；同上，为空隐藏 |

**没有** `Icon`、`Description`、`CornerRadius` 依赖属性（3.7 类表实测）。圆角是通过附加属性 `hc:BorderElement.CornerRadius` 在样式里设的：

```xml
<hc:Card Margin="8" Padding="16"
         Header="常规"
         hc:BorderElement.CornerRadius="8"
         Effect="{DynamicResource EffectShadow2}">
    <StackPanel>
        <TextBlock Text="Ink Canvas" Style="{StaticResource TextBlockLargeBold}"/>
        <TextBlock Text="手写笔迹识别与画板" Foreground="{DynamicResource SecondaryTextBrush}" Margin="0,4,0,0"/>
    </StackPanel>
    <hc:Card.Footer>
        <StackPanel Orientation="Horizontal" HorizontalAlignment="Right">
            <Button Content="取消" Margin="0,0,8,0"/>
            <Button Content="确定" Style="{StaticResource ButtonPrimary}"/>
        </StackPanel>
    </hc:Card.Footer>
</hc:Card>
```

### 3.2 样式与布局

`CardBaseStyle`（`[src]Themes/Styles/Base/CardBaseStyle.xaml` L5-33）：`Background=RegionBrush`、`BorderThickness=1`、`BorderBrush=BorderBrush`、`Focusable=False`、`hc:BorderElement.CornerRadius=DefaultCornerRadius`；模板是 `Border > Grid` 三行 `Auto/*/Auto`：页眉 `Border` 下边框 1px、主体 `ContentPresenter`、页脚 `Border` 上边框 1px。

- 要图标/描述：直接放进 `Header`（`<StackPanel Orientation="Horizontal">` 图标 + 标题）或 `Content` 顶部，控件本身没有这两个属性。
- 阴影：`Effect="{DynamicResource EffectShadow2}"`，key 还有 `EffectShadow1`、`EffectShadow3`~`EffectShadow5`。
- 卡片默认带 1px 边框，想要无边框设 `BorderThickness="0"`；此时圆角仍在（附加属性生效于模板 Border）。

## 4. Expander —— 可折叠分组（原生控件 + HC 样式）

依据：`[src]Themes/Styles/Expander.xaml`（隐式样式、`Expander.Small`）、`[src]Themes/Styles/Base/ExpanderBaseStyle.xaml` L135-157（默认值与模板）；3.6 文档 `native_controls/expander/index.md`。

**3.7 没有 `hc:Expander` 类**（`[3.7]` 类表实测）。用的是原生 `System.Windows.Controls.Expander`，HC 只提供隐式样式和模板变体。

| 属性 | 默认值（HC 样式） | 说明 |
|---|---|---|
| `IsExpanded` | `false` | 是否展开（TwoWay） |
| `ExpandDirection` | `Down` | `Down`/`Up`/`Left`/`Right`，对应四套模板 |
| `Header` | null | 标题，任意 object（可放图标 + 文本的 StackPanel） |
| `Content` | null | 折叠区内容 |
| `Background` | `SecondaryRegionBrush` | 底色 |
| `Foreground` | `PrimaryTextBrush` | 前景 |
| `BorderBrush` / `BorderThickness` | `BorderBrush` / `1` | 边框 |
| `MinHeight` / `MinWidth` | `28`（`DefaultControlHeight`） | - |
| `hc:BorderElement.CornerRadius` | `4`（`DefaultCornerRadius`） | 圆角（附加属性，不是 Expander 自己的） |

```xml
<Expander Header="高级选项" IsExpanded="True" Margin="0,0,0,-1">
    <StackPanel Margin="12">
        <CheckBox Content="启动时检查更新" Margin="0,4"/>
        <CheckBox Content="收集诊断日志" Margin="0,4"/>
    </StackPanel>
</Expander>
<Expander Header="第二组" BorderThickness="0,0,0,0">
    <TextBlock Text="内容" Margin="12"/>
</Expander>
```

模板结构（`ExpanderDownTemplate`）：`ToggleButton`（内含 `ContentPresenter ContentSource="Header"` + 箭头 `Path Data={StaticResource UpGeometry}`）+ `ContentPresenter x:Name="ExpandSite"`。`IsExpanded=True` 时展开并旋转箭头，`IsEnabled=False` 时整体 `Opacity=0.4`。

坑与技巧：

- 紧挨着堆叠多个 Expander 时，把每个的 `BorderThickness` 设成 `1,1,1,0`、最后一个设 `1`，否则相邻边框叠成 2px。
- `ExpandDirection="Left"/"Right"` 会换模板，内容区宽度由内容决定，不要同时写死 `Width`，会挤压标题。
- 只有 `Expander.Small` 这一个公开 key（`MinHeight/MinWidth=20`）；其余 `ExpanderDownTemplate` 等是模板 key，正常不要直接引用。
- Header 想加图标：`<Expander.Header><StackPanel Orientation="Horizontal"><TextBlock Text="&#xE713;" FontFamily="Segoe Fluent Icons"/><TextBlock Text="设置" Margin="8,0,0,0"/></StackPanel></Expander.Header>`。

---

## 5. hc:ToggleBlock —— 开关块

依据：`[3.7]` ToggleBlock L49268-49430（类、DP、`OnMouseDown`、`OnToggled`）；`[src]Themes/Styles/Base/ToggleBlockBaseStyle.xaml`（模板）、`[src]Themes/Styles/ToggleBlock.xaml`（隐式样式、`ToggleBlockIcon`）。

```csharp
public class ToggleBlock : Control
```

| 属性 | 类型 | 默认值 | 说明 |
|---|---|---|---|
| `IsChecked` | `bool?` | `false` | 三态；`null` 显示 `IndeterminateContent` |
| `CheckedContent` | object | null | 选中时显示 |
| `UnCheckedContent` | object | null | 未选中时显示 |
| `IndeterminateContent` | object | null | `IsChecked=null` 时显示 |
| `ToggleGesture` | `MouseGesture` | `new MouseGesture(MouseAction.None)` | **必须显式设成 `LeftClick` 等才有鼠标切换** |

模板（`ToggleBlockBaseStyle`）是一个 `Border > hc:SimplePanel`，里面并列三个 `ContentPresenter`，`ContentSource` 分别是 `CheckedContent` / `UnCheckedContent` / `IndeterminateContent`，靠 `IsChecked` 的三个 Trigger 切 `Visibility`。

```xml
<hc:ToggleBlock IsChecked="{Binding IsMuted, Mode=TwoWay}"
                ToggleGesture="LeftClick"
                HorizontalAlignment="Left">
    <hc:ToggleBlock.CheckedContent>
        <TextBlock Text="已静音" Foreground="{DynamicResource DangerBrush}"/>
    </hc:ToggleBlock.CheckedContent>
    <hc:ToggleBlock.UnCheckedContent>
        <TextBlock Text="有声"/>
    </hc:ToggleBlock.UnCheckedContent>
</hc:ToggleBlock>
```

内部逻辑（`[3.7]` L49370 起）：构造函数注册 `CommandBinding(ControlCommands.Toggle, OnToggled)`；`OnMouseDown` 比较 `e.ChangedButton`/`ClickCount` 是否匹配 `ToggleGesture.MouseAction`，匹配才 `ControlCommands.Toggle.Execute(null, this)`，`OnToggled` 里 `IsChecked = IsChecked == true ? false : true`（所以 `null` 会变 `true`）。也可以直接 `Command="{x:Static hc:ControlCommands.Toggle}"` 绑到按钮上触发。

**注意：3.6/3.7 的 ToggleBlock 都没有 `Header`、`Content`、`ShowContent` 属性**（任务清单里这三个名称来自更早版本或记忆，源码里不存在）。要“标签 + 开关”请用一个横向 StackPanel 包 TextBlock 和 ToggleBlock。

3.6 还提供一个图标切换样式 `ToggleBlockIcon`：把 `hc:IconSwitchElement.Geometry` 和 `hc:IconSwitchElement.GeometrySelected` 设成两个 Path 数据，选中时模板自动换 `Data`（见 `[src]Themes/Styles/ToggleBlock.xaml` L8-28）。该 key 在 3.7 二进制中未能确认仍在，引用前先用 `TryFindResource` 验证。

```xml
<hc:ToggleBlock Style="{StaticResource ToggleBlockIcon}" ToggleGesture="LeftClick"
                hc:IconSwitchElement.Geometry="{StaticResource PlayGeometry}"
                hc:IconSwitchElement.GeometrySelected="{StaticResource PauseGeometry}"/>
```

(`PlayGeometry`/`PauseGeometry` 并非内置 key，需自备 Geometry 资源；内置几何见 11 节。)

---

## 6. 输入类控件（hc:TextBox / ComboBox / NumericUpDown / PasswordBox / SearchBar / CheckComboBox / Slider / CheckBox / RadioButton / Tag / Badge）

依据：`[3.7]` 各类定义（行号见每小节）；`[src]Themes/Styles/*.xaml` 与 `[src]Themes/Styles/Base/*BaseStyle.xaml`；3.6 文档 `native_controls/`、`extend_controls/`。

### 6.0 先掌握两个公共附加属性类

所有输入控件共享：`hc:InfoElement`（占位符/清除按钮等）和 `hc:TitleElement`（标题外壳）。**这两个类的属性都是附加属性，写在任意控件上，不需要该控件有对应 CLR 属性。**

| 附加属性（`hc:InfoElement.*`） | 类型 | 默认 | 说明 |
|---|---|---|---|
| `Placeholder` | string | null | 占位文本（默认样式模板里就有 TextBlock 绑它） |
| `ShowClearButton` | bool | `false`（附加属性本身默认；设为 `True` 才出现清除按钮） | 有文本时显示清除按钮 |
| `Necessary` | bool | `false` | 必填标记 |
| `Symbol` | string | 附加属性默认 `null`，但各输入控件 `*BaseStyle` 的 `Setter` 里都设了 `●` | 必填符号 |
| `ContentHeight` / `MinContentHeight` / `MaxContentHeight` | double | 28 / 28 / `+∞` | 内容区高度约束 |
| `RegexPattern` | string | null | 校验正则（供 `VerifyData` 使用） |
| `IsReadOnly` | bool | `false` | 只读 |

| 附加属性（`hc:TitleElement.*`） | 类型 | 说明 |
|---|---|---|
| `Title` | string | 标题文本 |
| `TitlePlacement` | `TitlePlacementType`（Top/Left） | 标题在上还是左 |
| `TitleWidth` | `GridLength` | 左置标题的宽度（多个控件要统一才对齐） |
| `Background` / `Foreground` / `BorderBrush` | Brush | 标题区配色 |
| `HorizontalAlignment` / `VerticalAlignment` / `Padding` / `MinHeight` / `MinWidth` / `MarginOnTheLeft` / `MarginOnTheTop` | - | 标题区布局微调 |

**`InfoElement` 没有 `Watermark` 属性**；`Watermark` 是 `hc:WatermarkTextBox`（`[3.7]` L66967 : TextBox）自己的属性。要用占位符就写 `hc:InfoElement.Placeholder`。

要用“左标题 + 输入框”的外观，必须套扩展样式（`TextBoxExtend`、`ComboBoxExtend`、`NumericUpDownExtend`、`PasswordBoxExtend`、`SearchBarExtend`），因为 `Title` 的布局只在这些模板里：

```xml
<hc:TextBox Style="{StaticResource TextBoxExtend}"
            hc:TitleElement.Title="用户名"
            hc:TitleElement.TitlePlacement="Left"
            hc:TitleElement.TitleWidth="80"
            hc:InfoElement.Placeholder="请输入用户名"/>
```

### 6.1 hc:TextBox

`[3.7]` L66222 `public class TextBox : System.Windows.Controls.TextBox`；构造函数里注册 `ControlCommands.Clear`（Cmd 的清除按钮和快捷键都走它）。

```xml
<hc:TextBox hc:InfoElement.Placeholder="请输入内容"
            hc:InfoElement.ShowClearButton="True"
            MaxLength="100"/>
<TextBox Text="原生 TextBox 也会自动获得 HC 样式"/>
```

- 直接写 `<TextBox>` 也会被隐式样式接管（`[src]Themes/Styles/TextBox.xaml` L7）；`<hc:TextBox>` 多出 `Clear()` 命令绑定，纯文本场景两者可互换。
- `Style="{StaticResource TextBoxExtend}"` 是带标题外壳的扩展版；`TextBox.Small` 是 20px 高的小号。
- 密码/多行等仍用原生属性：`AcceptsReturn`、`TextWrapping`、`VerticalScrollBarVisibility`。

### 6.2 hc:ComboBox

`[3.7]` L64111 `public class ComboBox : System.Windows.Controls.ComboBox`。

| 属性 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `AutoComplete` | bool | `false` | 输入时按前缀过滤条目 |
| `SearchFunc` | `Func<ItemCollection, object, IEnumerable<object>>` | null | 自定义过滤函数（`AutoComplete` 时用） |

```xml
<hc:ComboBox Width="220" IsEditable="True" AutoComplete="True"
             hc:InfoElement.Placeholder="选择或输入"
             hc:InfoElement.ShowClearButton="True"
             ItemsSource="{Binding DataList}" SelectedIndex="0"/>
```

- `ItemsSource` 绑定数据时 `AutoComplete` 会按 `DisplayMemberPath` 过滤；过滤结果由 `SearchFunc` 决定。
- 扩展样式：`ComboBoxExtend`（带 Title），小号 `ComboBox.Small`。

### 6.3 hc:NumericUpDown

`[3.7]` L65222 `public class NumericUpDown : Control`（直接继承 `Control`，不是 `TextBox` 子类；模板里真正输入的是部件 `PART_TextBox`，类型 `hc:WatermarkTextBox`）。

| 属性 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `Value` | double | 0 | 当前值 |
| `Minimum` / `Maximum` | double | `double.MinValue` / `double.MaxValue` | 范围（默认不限） |
| `Increment` | double | 1 | 步进 |
| `DecimalPlaces` | `int?` | null | 小数位，null 表示不限制 |
| `ValueFormat` | string | null | 显示格式，如 `{0:F2}` |
| `ShowUpDownButton` | bool | true | 是否显示上下按钮 |
| `IsReadOnly` | bool | false | 只读 |

```xml
<hc:NumericUpDown Value="100" Increment="10" Maximum="500" Minimum="10"
                  DecimalPlaces="2" Width="160"/>
<hc:NumericUpDown Style="{StaticResource NumericUpDownExtend}"
                  hc:TitleElement.Title="笔宽" hc:TitleElement.TitlePlacement="Left"
                  Value="{Binding PenWidth}" Minimum="1" Maximum="50"/>
```

- 值永远是 `double`，不要绑 int 属性（WPF 会做转换，但 `ValueFormat` 才能控制显示）。
- 要标题/占位符必须用 `NumericUpDownExtend`；默认模板只支持 Placeholder，不支持 Title。

### 6.4 hc:PasswordBox

`[3.7]` L65695 `public class PasswordBox : Control`（模板内部包含 `PART_PasswordBox` 与 `PART_TextBox`，所以标题/占位符行为与 TextBox 一致）。

| 属性 | 类型 | 说明 |
|---|---|---|
| `PasswordChar` | char | 掩码字符 |
| `ShowEyeButton` | bool | 默认 `false`；显示“小眼睛”切换明文 |
| `ShowPassword` | bool | 默认 `false`；当前是否明文（TwoWay 可用） |
| `IsSafeEnabled` | bool | 默认 `true`；开启“安全密码”模式（显示 `UnsafePassword`） |
| `UnsafePassword` | string | 安全模式下显示的内容 |
| `MaxLength` | int | 最大长度 |
| `SelectionBrush` / `SelectionTextBrush` / `SelectionOpacity` / `CaretBrush` / `IsSelectionActive` | - | 从 TextBox 抄来的视觉属性 |

```xml
<hc:PasswordBox Password="123456" ShowEyeButton="True" hc:InfoElement.ShowClearButton="True"
                hc:InfoElement.Placeholder="请输入密码" Width="220"/>
<hc:PasswordBox Style="{StaticResource PasswordBoxExtend}"
                hc:TitleElement.Title="密码" hc:TitleElement.TitlePlacement="Left"/>
```

- `Password` 属性是明文（内部保留），取密码时优先看 `Password`；`ShowPassword` 绑定时注意安全。
- 扩展样式 `PasswordBoxExtend`，小号 `PasswordBox.Small`。

### 6.5 hc:SearchBar

`[3.7]` L66061 `public class SearchBar : TextBox, ICommandSource`。

| 属性/事件 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `IsRealTime` | bool | `false` | 输入时实时触发搜索 |
| `Command` / `CommandParameter` / `CommandTarget` | ICommand / object / IInputElement | null | 搜索时执行 |
| `SearchStarted` | `EventHandler<FunctionEventArgs<string>>` | - | 触发搜索（`e.Info` 是文本） |

```xml
<hc:SearchBar hc:InfoElement.Placeholder="搜索画布…"
              IsRealTime="True"
              Command="{Binding SearchCommand}"
              CommandParameter="{Binding Text, RelativeSource={RelativeSource Self}}"/>
```

```csharp
private void OnSearchStarted(object sender, FunctionEventArgs<string> e)
{
    var keyword = e.Info;   // 关键字
}
```

- 样式：`SearchBarExtend`（带标题/边框外壳）、`SearchBarPlus`（更大更圆）。
- `IsRealTime=True` 时每次文本变化都走一次命令，注意在 ViewModel 里做防抖。

### 6.6 hc:CheckComboBox

`[3.7]` L42134 `public class CheckComboBox : ListBox`（多选下拉；`hc:CheckComboBoxItem : ListBoxItem`）。

| 属性 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `ShowSelectAllButton` | bool | false | 是否显示“全选” |
| `IsDropDownOpen` | bool | false | 下拉是否展开 |
| `IsReadOnly` | bool | false | 只读 |
| `TagStyle` | Style | null | 已选条目 Tag 的样式 |
| `TagSpacing` | double | 0 | Tag 间距 |
| `MaxDropDownHeight` | double | 继承自 ComboBox 的默认 | 下拉最大高度 |

```xml
<hc:CheckComboBox Width="260" ShowSelectAllButton="True" hc:InfoElement.ShowClearButton="True"
                  Style="{StaticResource CheckComboBoxExtend}"
                  hc:InfoElement.Placeholder="选择多个"
                  ItemsSource="{Binding TagList}" DisplayMemberPath="Name"/>
```

- `SelectedItems` 就是 `ListBox.SelectedItems`（非绑定属性，MVVM 下用 `SelectionChanged` 转命令）。
- 内联写法：`<hc:CheckComboBox><hc:CheckComboBoxItem Content="选项1"/></hc:CheckComboBox>`。
- 样式 key：`CheckComboBoxExtend`、`CheckComboBoxPlus`（基样式 `CheckComboBoxBaseStyle`）。

### 6.7 Slider（原生）与 hc:RangeSlider / hc:CompareSlider

`[src]Themes/Styles/Slider.xaml` 只给原生 `Slider` 套隐式样式（`SliderBaseStyle`），另外三个是 HC 扩展控件：

| 控件 | 基类 | 关键属性 |
|---|---|---|
| `hc:RangeSlider` | `TwoWayRangeBase : Control` | `Minimum`(0)、`Maximum`(10)、`ValueStart`(0)、`ValueEnd`(0)、`LargeChange`(1)、`SmallChange`(0.1)（均 double；只有 `ValueStart`/`ValueEnd` 默认 TwoWay） |
| `hc:CompareSlider` | `Slider` | `SourceContent`、`TargetContent`（左右对比内容） |
| `hc:PreviewSlider` | `Slider` | 带预览轨道的 Slider |

```xml
<Slider Minimum="0" Maximum="100" Value="30" Width="240"/>
<hc:RangeSlider Minimum="0" Maximum="100" ValueStart="20" ValueEnd="60" Width="240"/>
```

- 注意 `RangeSlider` 不继承 `Slider`，属性名是 `ValueStart`/`ValueEnd`，不是 `SelectionStart`/`SelectionEnd`。
- 原生 `Slider` 的 HC 样式会换轨道外观；要保留系统样式就别合并 `Theme` 到那个作用域。

### 6.8 CheckBox（原生 + HC 隐式样式）

`[3.7]` 没有 `hc:CheckBox` 类。`[src]Themes/Styles/CheckBox.xaml` L3 只有一条隐式样式（BasedOn `CheckBoxBaseStyle`），没有额外公开 key。

```xml
<CheckBox Content="记住我" IsChecked="True"/>
<CheckBox Content="不确定" IsThreeState="True" IsChecked="{x:Null}"/>
```

- 勾选标记的 Geometry 通过 `CheckedGeometry` 资源提供；要改颜色用模板触发器覆盖 `Background`/`BorderBrush`，别去改全局 `CheckBoxBaseStyle`。

### 6.9 RadioButton（原生 + 分段按钮样式）

同样没有 `hc:RadioButton` 类。`[3.7]` 里 `RadioGroupItem*` 只是 `Style` 资源，被内部 `StyleSelector` 用于“分段选择器”外观，**没有公开的 `hc:RadioGroup` 控件**。

| key（`[src]Themes/Styles/RadioButton.xaml` L81-109） | 效果 |
|---|---|
| `RadioButtonSameAsButtonDefault` / `.Small` | 按钮外观（默认灰） |
| `RadioButtonSameAsButtonPrimary` / `Success` / `Info` / `Warning` / `Danger` | 对应主题色按钮 |
| `RadioButtonIcon` / `RadioButtonIcon.Small` | 无文字，只有图标 |
| `RadioGroupItemDefault` / `HorizontalFirst` / `HorizontalLast` / `Single` / `VerticalFirst` / `VerticalLast` | 分段控件（首/中/尾/单独） |

```xml
<RadioButton Content="粗" Style="{StaticResource RadioButtonSameAsButtonPrimary}" IsChecked="True"/>

<!-- 分段选择器：首尾用 First/Last，中间用 Default -->
<StackPanel Orientation="Horizontal">
    <RadioButton Content="左" GroupName="Align" Style="{StaticResource RadioGroupItemHorizontalFirst}"/>
    <RadioButton Content="中" GroupName="Align" Style="{StaticResource RadioGroupItemDefault}"/>
    <RadioButton Content="右" GroupName="Align" Style="{StaticResource RadioGroupItemHorizontalLast}"/>
</StackPanel>
```

- 分段样式依赖 `GroupName` 分组；没有 `GroupName` 时整个可视树内所有 RadioButton 互斥。

### 6.10 hc:Tag 与 hc:TagContainer

`[3.7]` Tag L77081 `public class Tag : ContentControl`；TagContainer L52350 `public class TagContainer : ItemsControl`。

| Tag 成员 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `Content` | object | null | 标签文字 |
| `ShowCloseButton` | bool | `true` | 显示关闭 × |
| `Selectable` | bool | `false` | 可选中（配合 `IsSelected`） |
| `IsSelected` | bool | `false` | 选中态 |
| `Header` + `HeaderTemplate` / `HeaderStringFormat` | object 等 | null | 标签前面的小前缀（3.7 新增，3.6 文档没有） |
| `Selected` / `Closing` / `Closed` | RoutedEvent | - | 选中、关闭中（可取消）、已关闭 |

| TagContainer 成员 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `ShowCloseButton` | 附加属性（Inherits） | `true` | 统一控制所有子 Tag 的关闭按钮 |
| `Items` / `ItemsSource` | ItemCollection / IEnumerable | - | 直接写子元素，或绑定集合 |

3.7 的 `TagContainer` 就是裸的 `ItemsControl`：**没有** `ShowAddButton`、`TagMargin`、`AddTagButtonClick`；3.6 文档里的 `TagPanel` 也已不存在（3.6、3.7 源码都 grep 不到）。要“+ 添加”按钮只能自己放一个 `Button` 并处理 `Click`，资源里仅保留了样式 key `AddTagButtonStyle`。

```xml
<hc:TagContainer ShowCloseButton="True">
    <hc:Tag Content="WPF"/>
    <hc:Tag Content="Ink" Selectable="True" IsSelected="True"/>
</hc:TagContainer>
```

- 3.6 文档里的 `TagPanel`（`ShowAddButton`/`TagMargin`/`AddTagButtonClick`）在 3.7 已整体移除，照抄老教程会编译不过；`TagContainer` 只负责容器 + 关闭联动。
- 关闭链路：点 ×（或 `ControlCommands.Close`）先 Raise `Tag.Closing`（`CancelRoutedEventArgs`，取消要设 **`e.Cancel = true`**，不是 `e.Handled`），再 Raise `Tag.Closed`；`TagContainer` 监听 `ClosedEvent` 做 `tag.Hide()` 并从 `Items`/`ItemsSource` 移除（L52350-52383）。所以想拦截关闭只在 `Closing` 里设 `e.Cancel = true`。
- Tag 默认样式 `TagBaseStyle`，3.7 里 `ShowCloseButton` 还会跟随 `TagContainer.ShowCloseButton` 附加属性。

### 6.11 hc:Badge

`[3.7]` L67670 `public class Badge : ContentControl`（`Content` 是被装饰的控件）。

| 属性 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `Text` | string | null | 显示文本；与 `Value` 同时存在时优先 `Text` |
| `Value` | int | 0 | 数字徽标 |
| `Maximum` | int | 99 | 超过显示为 `Maximum+` |
| `Status` | `BadgeStatus` | `Text` | `Text` / `Dot` / `Processing` |
| `BadgeMargin` | Thickness | 0 | 徽标相对内容的位置，常用 `0,-14,-20,0` |
| `ShowBadge` | bool | `true` | 是否显示 |
| `ValueChanged` | `EventHandler<FunctionEventArgs<int>>` | - | 值变化 |

```xml
<hc:Badge Value="12" Maximum="99" Status="Text" BadgeMargin="0,-10,-16,0">
    <Button Content="消息" Style="{StaticResource ButtonPrimary}"/>
</hc:Badge>
<hc:Badge Status="Dot" BadgeMargin="0,-4,-4,0">
    <TextBlock Text="未读"/>
</hc:Badge>
```

- 颜色用样式 key：`BadgePrimary`、`BadgeSuccess`、`BadgeInfo`、`BadgeWarning`、`BadgeDanger`（都 BasedOn `BadgeBaseStyle`）。
- `Status=Processing` 是一个带旋转动画的点，适合“进行中”。

---

## 7. hc:TabControl / hc:TabItem

依据：`[3.7]` TabControl L75353、TabItem L75931（属性默认值逐条实测）；`[src]Themes/Styles/TabControl.xaml`、`[src]Themes/Styles/Base/TabControlBaseStyle.xaml`；3.6 文档 `extend_controls/tabControl/index.md`。

```csharp
public class TabControl : System.Windows.Controls.TabControl
public class TabItem : System.Windows.Controls.TabItem
```

关系：**直接继承原生控件**，`SelectedIndex`/`ItemsSource`/`TabStripPlacement`/`ContentTemplate` 全部照旧；HC 只是换了模板、加了关闭/拖拽/溢出。

### 7.1 hc:TabControl 属性（3.7 实测默认值）

| 属性 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `IsAnimationEnabled` | bool | `false` | 切换页动画 |
| `IsDraggable` | bool | `false` | 标签可拖动排序（仅视觉顺序） |
| `ShowCloseButton` | 附加属性 bool（Inherits） | `false` | 标签关闭按钮；设在 TabControl 上会继承给所有 TabItem |
| `ShowContextMenu` | 附加属性 bool（Inherits） | `true` | 右键菜单 |
| `CanBeClosedByMiddleButton` | bool | `true` | 中键关闭 |
| `IsTabFillEnabled` | bool | `false` | 标签等宽填满 |
| `TabItemWidth` / `TabItemHeight` | double | `200` / `30` | 单个标签尺寸（fill 关闭时生效） |
| `IsScrollable` | bool | `false` | 可滚动 |
| `ShowOverflowButton` | bool | `true` | 溢出下拉按钮 |
| `ShowScrollButton` | bool | `false` | 左右滚动按钮 |
| `OverflowMenuDisplayMemberPath` | string | null | 溢出菜单显示字段 |

`hc:TabItem` 额外成员：`Menu`（右键菜单，`ContextMenu` 类型）、`Closing`/`Closed`（RoutedEvent，Bubble，可取消关闭）、`ShowCloseButton`/`ShowContextMenu`（`AddOwner` 自 TabControl，可单独覆盖）。

### 7.2 可直接抄的用法

```xml
<hc:TabControl IsAnimationEnabled="True" ShowCloseButton="True"
               IsDraggable="True" IsTabFillEnabled="True"
               TabItemHeight="36" CanBeClosedByMiddleButton="True">
    <hc:TabItem Header="画布" hc:IconElement.Geometry="{StaticResource WindowsGeometry}">
        <Grid/>
    </hc:TabItem>
    <hc:TabItem Header="设置" hc:IconElement.Geometry="{StaticResource ConfigGeometry}">
        <Grid/>
    </hc:TabItem>
</hc:TabControl>
```

`hc:TabItem` **没有 `Icon` 属性**（3.7 的 DP 只有 `Menu`、`ShowCloseButton`、`ShowContextMenu`，事件只有 `Closing`/`Closed`）；图标一律用附加属性 `hc:IconElement.Geometry`（模板里的 `PathMain` 绑 `hc:IconElement.Geometry/Width/Height`，为 null 时图标列隐藏）。要放字体图标，直接把 `TextBlock` 塞进 `Header`（`Header` 是 object）：`<hc:TabItem.Header><StackPanel Orientation="Horizontal"><TextBlock Text="&#xE713;" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets"/><TextBlock Text="设置" Margin="6,0,0,0"/></StackPanel></hc:TabItem.Header>`

### 7.3 样式 key

| key | 目标 | 说明 |
|---|---|---|
| `TabControlBaseStyle` | 原生 `TabControl` | HC 默认（不直接用，供 BasedOn） |
| `TabControlPlusBaseStyle` | `hc:TabControl` | `hc:TabControl` 的隐式样式基（带关闭/溢出） |
| `TabControlInLine` | `TabControl` | 单行下划线式 |
| `TabControlCapsule` / `TabControlCapsuleSolid` | `TabControl` | 胶囊式 / 胶囊实心 |
| `TabControlSliding` | `TabControl` | 滑动容器式 |
| `TabItemStyle` / `TabItemInLine` / `TabItemSliding` / `TabItemCapsuleDefault` | `TabItem` | 对应标签外观（Capsule 另有 HorizontalFirst/Last/Single/VerticalFirst/Last） |

```xml
<TabControl Style="{StaticResource TabControlCapsuleSolid}">
    <TabItem Header="一"/><TabItem Header="二"/>
</TabControl>
```

### 7.4 坑

- `hc:TabControl` 的隐式样式是 `TabControlPlusBaseStyle`，**不是**原生 `TabControlBaseStyle`；只写 `<TabControl>` 得到的是原生外观 + HC 基础样式。要 Plus 外观必须用 `hc:TabControl` 或手动套 `TabControlPlusBaseStyle`。
- `ShowCloseButton`/`ShowContextMenu` 是“附加 + Inherits”属性，写在 `hc:TabControl` 上即对全部子项生效；写在单个 `hc:TabItem` 上只影响该标签。
- 关闭链路（`TabItem.Close()` L76258-76274）：`Closing`（`CancelRoutedEventArgs`，取消设 **`e.Cancel = true`**，不是 `e.Handled`）→ `Closed` → `TabControl.GetActualList()?.Remove(item)` 直接改集合（实现是 `ItemsSource as IList`；若 `ItemsSource` 不是 `IList` 则返回 null、不会移除）。绑 `ObservableCollection` 会自动同步删除，别在 `Closed` 里再删一次。
- `IsDraggable` 只改变标签顺序，不会重排 `ItemsSource`；要持久化顺序请自行处理 `CollectionChanged`。
- `IsTabFillEnabled=True` 时 `TabItemWidth` 被忽略（等分宽度）。
- 3.6 文档里的 `OverflowButtonKey`/`HeaderPanelKey` 等模板部件名在 3.7 中由内部 `TabPanel`/`TabControl` 自行查找；自定义模板时保留 `PART_` 前缀部件（3.7 的 `OnApplyTemplate` 只认自己的命名），最稳妥是 `BasedOn` 现有样式后改内部元素。

---

## 8. 弹提示：MessageBox / Growl / Notification

依据：`[3.7]` MessageBox L79635、Growl L69098、Notification L44942、MessageBoxInfo L37783、GrowlInfo L37738；`[src]Themes/Styles/MessageBox.xaml`、`Notification.xaml`、`Growl.xaml`；3.6 文档 `extend_controls/{messageBox,growl,notification}/index.md`。

### 8.1 hc:MessageBox（模态对话框）

`[3.7]` L79635 `public sealed class MessageBox : Window`（构造私有，只能走静态方法）。**与 `System.Windows.MessageBox` 同名**：`using HandyControl.Controls;` 后要用 `HandyControl.Controls.MessageBox` 或给 `System.Windows.MessageBox` 起别名，否则编译报歧义。

| 静态方法（全部返回 `MessageBoxResult`） | 说明 |
|---|---|
| `Success(string text, string caption = null)` / `Success(Window owner, string, string)` | 成功提示（自动带 `SuccessGeometry` + `SuccessBrush`） |
| `Info` / `Warning` / `Error` / `Fatal` | 同上四种图标/配色，各有 owner 重载 |
| `Ask(string text, string caption = null)` / `Ask(Window owner, ...)` | 确认框，默认“确认/取消” |
| `Show(MessageBoxInfo info)` | 完全自定义（图片、按钮、样式、默认结果） |
| `Show(string text, string caption = null, MessageBoxButton button = OK, MessageBoxImage icon = None, MessageBoxResult defaultResult = None)` | 原生 MessageBox 风格 |

```csharp
using HandyControl.Controls;

MessageBox.Show("确定要清空画布吗？", "提示", MessageBoxButton.YesNo, MessageBoxImage.Question);
MessageBox.Success("已保存");
MessageBox.Error("文件被占用", "保存失败");

var result = MessageBox.Show(new MessageBoxInfo
{
    Message = "覆盖同名文件？",
    Caption = "确认",
    Button = MessageBoxButton.YesNoCancel,
    Icon = (Geometry)Application.Current.Resources["WarningGeometry"],
    IconBrush = (Brush)Application.Current.Resources["WarningBrush"],
    DefaultResult = MessageBoxResult.No,
    ConfirmContent = "覆盖",
    CancelContent = "取消",
});
```

`MessageBoxInfo`（`[3.7]` L37783）可设：`Message`、`Caption`、`Button`、`Icon`(Geometry)、`IconKey`、`IconBrush`、`IconBrushKey`、`DefaultResult`、`Style`、`StyleKey`、`CancelContent`/`ConfirmContent`/`YesContent`/`NoContent`、`Owner`。控件本身 DP：`Message`、`Image`、`ImageBrush`、`ShowImage`、上述四个按钮文案（默认取 `Lang.Cancel/Confirm/Yes/No`）。

- 支持 Ctrl+C 复制消息文本（3.6 文档行为）。
- 按钮样式 key：`MessageBoxButtonStyle`（次要）、`MessageBoxPrimaryButtonStyle`（主要）；要改外观就覆盖这两个。
- 模态：内部 `ShowDialog()`；在非 UI 线程调用要先 `Dispatcher.Invoke`。

### 8.2 hc:Growl（窗口内右上角通知条）

`[3.7]` L69098 `public class Growl : Control`。它不是弹窗，需要先在 XAML 里放一个容器并打上 `GrowlParent`：

```xml
<ScrollViewer VerticalScrollBarVisibility="Hidden" HorizontalAlignment="Right">
    <StackPanel hc:Growl.GrowlParent="True" VerticalAlignment="Top" Margin="0,10,10,10"/>
</ScrollViewer>
```

```csharp
Growl.Success("文件保存成功！");
Growl.Info("已复制到剪贴板", "Clipboard");   // 第二个参数是 token，用于分组/定向清除
Growl.Warning("笔迹过多，可能影响性能");
Growl.Error("导出失败");                     // 不会自动关闭
Growl.Fatal("未处理的异常");                 // 不会自动关闭
// 回调参数 = 是否点了“确定”；返回 true 才真正关闭通知
Growl.Ask("确定退出？", isConfirm =>
{
    if (!isConfirm) return true;   // 点取消：直接关掉通知
    RequestShutdown();
    return true;
});
Growl.Clear("Clipboard");                    // 按 token 清除；Clear() 清全部
```

| 成员（3.7 实测） | 说明 |
|---|---|
| `GrowlParent` 附加 bool | 设在 `Panel` 上即注册为显示容器（回调里 `SetGrowlPanel`） |
| `Token` 附加 string | 分组标记；`Growl.Success(msg, "token")` 定向到该 token 的容器 |
| `ShowMode` 附加 `GrowlShowMode` | `Prepend`（默认，新消息在上）/ `Append` |
| `TransitionMode` / `TransitionStoryboard` 附加（Inherits） | 进出场动画，默认 `Right2Left` |
| `ShowDateTime` / `ShowPersianDateTime` / `Time` | 时间显示 |
| `Message` / `Icon`(Geometry) / `IconBrush` / `Type`(`InfoType`) | 单条消息内容；`InfoType` = Success/Info/Warning/Error/Fatal/Ask |
| `GrowlPanel` 静态属性 | 当前容器 |

静态方法五连（每个都有 3 个重载：`(string)`、`(string, string token)`、`(GrowlInfo)`，外加 `...Global` 版）：`Success`、`Info`、`Warning`、`Error`、`Fatal`；`Ask(string, Func<bool,bool>, string token="")`、`Ask(GrowlInfo)`；`Clear(string token="")`。

- `GrowlInfo`（L37738）关键字段：`Message`、`Type`、`Icon`、`IconKey`、`IconBrush`、`IconBrushKey`、`WaitTime=6`、`StaysOpen`、`ShowCloseButton=true`、`CancelStr`、`ConfirmStr`、`ActionBeforeClose`、`Token`。
- **只在有 `GrowlParent` 的窗口里显示**。多窗口场景要在 `OnActivated` 里 `Growl.SetGrowlParent(panel, true)`、`OnDeactivated` 里 `false`（3.6 文档做法）；此时 XAML 里不要写 `GrowlParent`。
- `Error`/`Fatal` 与 `StaysOpen=true` 不自动关闭；`Ask` 的回调返回 `true` 才关闭。
- 每条 Growl 的模板里已经包含关闭按钮与时间；要自定义外观覆盖隐式样式 `hc:Growl`。

### 8.3 hc:Notification（独立小窗口）

`[3.7]` L44942 `public sealed class Notification : System.Windows.Window`，唯一入口：

```csharp
public static Notification Show(object content, ShowAnimation showAnimation = ShowAnimation.None, bool staysOpen = false)
```

```csharp
Notification.Show(new AppNotification(), ShowAnimation.Fade, true);
```

```xml
<hc:Notification x:Class="InkCanvasForClass.Views.AppNotification">
    <Border Width="320" Padding="16" Background="{DynamicResource RegionBrush}">
        <hc:SimplePanel>
            <TextBlock Text="新版本可用" FontSize="16"/>
            <Button Content="关闭" HorizontalAlignment="Right"
                    Command="hc:ControlCommands.CloseWindow"
                    CommandParameter="{Binding RelativeSource={RelativeSource Self}}"/>
        </hc:SimplePanel>
    </Border>
</hc:Notification>
```

- `ShowAnimation`（`[3.7]` L35848）= `None` / `HorizontalMove` / `VerticalMove` / `Fade`。
- 隐式样式（`[src]Themes/Styles/Notification.xaml`）：`Topmost=True`、`ShowInTaskbar=False`、`ShowActivated=False`、`SizeToContent=WidthAndHeight`、`ResizeMode=NoResize`、`Background=Transparent`、模板只有一个 `ContentPresenter`——所以**内容的外框/圆角/阴影要自己画**。
- 关闭窗口用 `Command="hc:ControlCommands.CloseWindow"`（`CommandParameter` 传自己），别去调 `Close()` 代码。
- `staysOpen=false` 时窗口在失焦后自动关；`true` 时由内容里的关闭按钮控制。

## 9. 布局：hc:SimpleStackPanel / hc:UniformSpacingPanel / hc:Divider

### 9.1 hc:SimpleStackPanel

`[3.7]` L46899 `public class SimpleStackPanel : Panel`。轻量级 StackPanel 替代品，HC 内部大量使用。

| 属性 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `Orientation` | Orientation | `Vertical` | 排列方向，`AffectsMeasure` |

```xml
<hc:SimpleStackPanel Orientation="Horizontal">
    <Button Content="保存"/>
    <Button Content="取消"/>
</hc:SimpleStackPanel>
```

> **注意：`hc:SimpleStackPanel` 没有 `Spacing`。** 3.6 与 3.7 都只有 `Orientation` 一个 DP（`[src] Controls/Panel/SimpleStackPanel.cs`、`[3.7] L46899` 双向确认）。要间距用 `hc:UniformSpacingPanel`。

### 9.2 hc:UniformSpacingPanel

`[3.7]` L47018 `public class UniformSpacingPanel : Panel`，HC 里做工具条/卡片网格的主力。

| 属性 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `Orientation` | Orientation | `Horizontal` | 主排列方向 |
| `Spacing` | double | `NaN` | 统一间距；`NaN` = 不生效，必须显式设 |
| `HorizontalSpacing` / `VerticalSpacing` | double | `NaN` | 按轴覆盖 `Spacing` |
| `ChildWrapping` | VisualWrapping | `NoWrap` | `Wrap` 时自动换行 |
| `ItemWidth` / `ItemHeight` | double | `NaN` | 强制子项尺寸 |
| `ItemHorizontalAlignment` | HorizontalAlignment? | `Stretch` | 子项水平对齐 |
| `ItemVerticalAlignment` | VerticalAlignment? | `Stretch` | 子项垂直对齐 |

```xml
<!-- 工具栏：统一 8px 间距 -->
<hc:UniformSpacingPanel Orientation="Horizontal" Spacing="8">
    <Button Content="A"/>
    <Button Content="B"/>
</hc:UniformSpacingPanel>

<!-- 卡片网格：固定格子 + 自动换行（外层套 ScrollViewer 才能滚动） -->
<hc:UniformSpacingPanel Orientation="Horizontal" Spacing="12"
                        ChildWrapping="Wrap" ItemWidth="220" ItemHeight="120"
                        ItemVerticalAlignment="Top">
    <hc:Card Header="一"/>
    <hc:Card Header="二"/>
</hc:UniformSpacingPanel>
```

- `Spacing` 默认是 `NaN`，不写等于没间距，这是最常见的“为什么没生效”。
- 换行必须 `ChildWrapping="Wrap"`；`ItemWidth` 定了宽度后子项再设 `Width` 会打架。
- 作为 `ItemsPanel` 时直接 `<ItemsPanelTemplate><hc:UniformSpacingPanel Spacing="8" ItemWidth="200"/></ItemsPanelTemplate>` 即可（这些都是普通 DP，不是附加属性）。
- 面板本身不加外边距，`Padding`/`Margin` 自己补。

### 9.3 hc:Divider

`[3.7]` L43896 `public class Divider : Control`，带文字的分隔线。

| 属性 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `Content` | object | null | 线中间的内容（文字/控件） |
| `Orientation` | Orientation | `Horizontal` | 横线 / 竖线 |
| `ContentTemplate` / `ContentStringFormat` / `ContentTemplateSelector` | - | null | 内容呈现方式 |
| `LineStroke` | Brush | null | 线颜色，不设跟随 `BorderBrush` |
| `LineStrokeThickness` | double | `1` | 线宽 |
| `LineStrokeDashArray` | DoubleCollection | null | 虚线 |

```xml
<hc:Divider Content="高级设置"/>

<hc:Divider Margin="0,8" LineStrokeDashArray="4 2"/>

<!-- 工具条里的竖分隔：必须给高度，否则看不到 -->
<StackPanel Orientation="Horizontal">
    <Button Content="A"/>
    <hc:Divider Orientation="Vertical" Height="16" Margin="8,0"/>
    <Button Content="B"/>
</StackPanel>
```

- 默认样式来自 `[src] Themes/Styles/Base/DividerBaseStyle.xaml`：`Margin="0,24"`、`Padding="24,0"`、`LineStroke` 绑 `BorderBrush`、`Foreground` 绑 `PrimaryTextBrush`、内容居中。**放在紧凑列表里必须改 `Margin`**，否则会撑出上下各 24 的大空白。
- 竖分隔要显式 `Height`（或让父容器拉伸它），线才会画出来。
- `Divider` 不是 `Separator`；`Separator` 走的是另一套原生样式。
- 线中间放按钮等交互元素时可能因为模板里 `ContentPresenter` 与 `Line` 同行而不居中，需要用 `Padding` 手动调。

## 10. 主题与皮肤（3.7 体系）

### 10.1 接入：ThemeResources + Theme

3.7 的官方写法与 3.6 教程不同，依据 3.7 包 `docs/readme.md` 与 `[3.7]`：`Theme` L34155、`ThemeDictionary` L34182、`ThemeResources` L34981。

```xml
<Application.Resources>
    <ResourceDictionary>
        <ResourceDictionary.MergedDictionaries>
            <!-- 1) 主题颜色字典 + ThemeManager：必须最先加 -->
            <hc:ThemeResources/>
            <!-- 2) 控件样式（Themes/Theme.xaml，自动生成，不要手改） -->
            <hc:Theme/>
            <!-- 3) 自己的资源放最后，才能覆盖同名 key -->
            <ResourceDictionary Source="pack://application:,,,/YourApp;component/Themes/MyStyles.xaml"/>
        </ResourceDictionary.MergedDictionaries>
    </ResourceDictionary>
</Application.Resources>
```

| 类 | 作用 | 关键成员 |
|---|---|---|
| `hc:ThemeResources` | 管理 `Themes/Basic/Colors/Light.xaml` / `Dark.xaml` 两套颜色字典，并暴露 `Current` | `Current`、`RequestedTheme`、`AccentColor`、`UsingSystemTheme`、`ThemeDictionaries` |
| `hc:Theme` | 把 `Themes/Theme.xaml` 合并进来（所有控件样式/模板） | 构造时 `MergedDictionaries.Add(ControlsResources)` |
| `ThemeManager` | 应用级主题状态机 | `Current`、`ApplicationTheme`、`ActualApplicationTheme`、`UsingSystemTheme`、`AccentColor`、`SetRequestedTheme` |

- `ThemeResources.Current` 是静态单例，构造函数只在 `Current == null` 时把自己赋进去（L35131-35137）：**第二个实例不会抛异常，只会被静默忽略**，看起来“合并了却不生效”。一个应用只保留一个 `hc:ThemeResources`。
- `ThemeResources` 必须在 `Theme` 之前，否则样式里引用的画刷在解析时还不存在。
- `hc:ThemeManager.RequestedTheme="Dark"` 是**附加属性**，写在元素上做局部主题（见 10.2）。

### 10.2 切换深浅色与强调色

```csharp
using HandyControl.Themes;   // ThemeManager / ApplicationTheme / ElementTheme

// 手动指定
ThemeManager.Current.ApplicationTheme = ApplicationTheme.Dark;

// 跟随 Windows 设置（读注册表 AppsUseLightTheme）
ThemeManager.Current.UsingSystemTheme = true;

// 品牌强调色：会覆盖 Application.Resources 的 PrimaryBrush / DarkPrimaryBrush / TitleBrush（源码 L34445-34447、34639-34647；不是改 AccentBrush）
ThemeManager.Current.AccentColor = new SolidColorBrush(Color.FromRgb(0x00, 0x78, 0xD4));
```

| API | 说明 |
|---|---|
| `ThemeManager.Current.ApplicationTheme` | `ApplicationTheme.Light` / `Dark`，`null` 表示未指定 |
| `ThemeManager.Current.ActualApplicationTheme` | 只读，实际生效值（含跟随系统结果） |
| `ThemeManager.Current.UsingSystemTheme` | 是否跟随系统 |
| `ThemeManager.Current.AccentColor` | 强调色画刷 |
| `ThemeManager.SetRequestedTheme(element, ElementTheme)` | 元素级局部主题：`Default`（跟随应用）/ `Light` / `Dark` |
| `ThemeManager.SetHasThemeResources(element, true)` | 让使用独立 `ResourceDictionary` 的元素也注入主题字典 |
| `ThemeManager.Current.ActualThemeChangedEvent` / `SystemThemeChanged` | 主题变化通知 |

```xml
<!-- 局部固定深色，不影响其他区域 -->
<Grid hc:ThemeManager.RequestedTheme="Dark">
    <TextBlock Text="这块始终深色"/>
</Grid>
```

- 元素级主题只对**该元素子树**生效；`ElementTheme.Default` 表示跟随 `ApplicationTheme`。
- 如果该子树用了自己的 `ResourceDictionary`，要同时 `hc:ThemeManager.HasThemeResources="True"`，否则主题字典不会注入，局部主题看不见效果。
- 切换主题后 `StaticResource` 不会重新求值，所有主题相关引用必须用 `DynamicResource`。

### 10.3 没有 Skin 了（3.6 → 3.7 最大变化）

| 3.6 教程写法 | 3.7 实际 |
|---|---|
| `SkinDefault.xaml` / `SkinDark.xaml` / `SkinViolet.xaml` | **不存在**。深浅色字典在 `Themes/Basic/Colors/Light.xaml`、`Dark.xaml`，由 `hc:ThemeResources` 挂载 |
| `SkinType.Violet` / `Skin="Violet"` | **不存在**。只剩 `VioletBrush` / `DarkVioletBrush` / `VioletColor` 资源可用 |
| `Themes/Theme.xaml` 手动合并切皮肤 | `Theme.xaml` 仍在（`hc:Theme` 加载），但皮肤不再通过它切 |

依据：`[3.7]` 全文 grep `SkinType|SkinDefault|SkinDark|SkinViolet` 只命中注册表常量 `SkinTypeRegistryKeyName` / `SkinTypeRegistryValueName`（`AppsUseLightTheme`），没有任何 Skin 枚举或类。`ThemeManager.GetDefaultThemeDictionary` 拼的是 `"Themes/Basic/Colors/" + theme + ".xaml"`（L34920-34923）。

### 10.4 画刷资源 key 全表

来源：`[3.7]` `ResourceToken`（L37866 起）中的常量；值成对定义在 `Themes/Basic/Colors/Light.xaml` 与 `Dark.xaml`（BAML，不在源码里）。

**主题色（每组都有 Light/Dark 变体）**

| key | 用途 |
|---|---|
| `PrimaryBrush` / `LightPrimaryBrush` / `DarkPrimaryBrush` | 主色（默认蓝）及其浅/深变体 |
| `SuccessBrush` / `LightSuccessBrush` / `DarkSuccessBrush` | 成功 |
| `InfoBrush` / `LightInfoBrush` / `DarkInfoBrush` | 信息 |
| `WarningBrush` / `LightWarningBrush` / `DarkWarningBrush` | 警告 |
| `DangerBrush` / `LightDangerBrush` / `DarkDangerBrush` | 危险/错误 |
| `VioletBrush` / `DarkVioletBrush` | 紫色（3.6 的 Violet 皮肤唯一残留） |
| `AccentBrush` / `DarkAccentBrush` | 强调色资源；注意 `ThemeManager.AccentColor` 实际覆盖的是 `PrimaryBrush`/`DarkPrimaryBrush`/`TitleBrush`（L34639-34647），它并不直接写 `AccentBrush` |

**文本 / 图标**

| key | 用途 |
|---|---|
| `PrimaryTextBrush` | 主文本 |
| `SecondaryTextBrush` | 次级文本 |
| `ThirdlyTextBrush` | 末级文本 |
| `ReverseTextBrush` | 反色文本 |
| `TextIconBrush` | 深色背景上的文字/图标 |

**背景 / 边框 / 遮罩**

| key | 用途 |
|---|---|
| `BackgroundBrush` | 主背景 |
| `RegionBrush` / `SecondaryRegionBrush` / `ThirdlyRegionBrush` | 区域块背景（一层比一层深） |
| `TitleBrush` | 标题栏背景 |
| `BorderBrush` / `SecondaryBorderBrush` | 边框 |
| `DefaultBrush` / `DarkDefaultBrush` | 默认灰 |
| `DarkMaskBrush` / `DarkOpacityBrush` | 遮罩 / 半透明层 |
| `MainContentBackgroundBrush` / `MainContentForegroundBrush` / `MainContentForegroundDrawingBrush` | 主内容区背景/前景（窗口示例常用） |

**颜色 key（Brush 去掉 Brush 后缀就是 Color）**

`PrimaryColor`、`LightPrimaryColor`、`DarkPrimaryColor`、`SuccessColor`、`LightSuccessColor`、`DarkSuccessColor`、`InfoColor`、`LightInfoColor`、`DarkInfoColor`、`WarningColor`、`LightWarningColor`、`DarkWarningColor`、`DangerColor`、`LightDangerColor`、`DarkDangerColor`、`VioletColor`、`DarkVioletColor`、`AccentColor`、`DarkAccentColor`、`PrimaryTextColor`、`SecondaryTextColor`、`ThirdlyTextColor`、`ReverseTextColor`、`TextIconColor`、`BorderColor`、`SecondaryBorderColor`、`BackgroundColor`、`RegionColor`、`SecondaryRegionColor`、`ThirdlyRegionColor`、`ForthlyRegionColor`、`TitleColor`、`SecondaryTitleColor`、`DefaultColor`、`DarkDefaultColor`、`DarkMaskColor`、`DarkOpacityColor`、`MainContentForegroundColor`、`MainContentBackgroundColor`。

**阴影 / 动效**

`EffectShadowColor`、`EffectShadow1` ~ `EffectShadow5`（卡片阴影，写法 `Effect="{DynamicResource EffectShadow2}"`）、`BehaviorX200` / `BehaviorY200` / `BehaviorXY200` / `BehaviorX400` / `BehaviorY400` / `BehaviorXY400`（动效参数 key）。

**哪些会跟随深浅色？**

- 上表所有 Brush / Color / 阴影 key 都在 Light 与 Dark 两个字典里成对定义，切换 `ApplicationTheme` 时由 `ThemeResources.ApplyApplicationTheme` 整字典替换，**全部自动跟随**。
- `Behavior*` 与 Geometry key 不随主题变化。
- `Dark*` 系列不是“只有深色才能用”，而是深色倾向的辅助色：浅色主题下也有值，常用于深色按钮/悬停层。

```xml
<Border Background="{DynamicResource RegionBrush}"
        BorderBrush="{DynamicResource BorderBrush}"
        BorderThickness="1">
    <TextBlock Foreground="{DynamicResource SecondaryTextBrush}" Text="说明文字"/>
</Border>
```

- **必须 `DynamicResource`**：`StaticResource` 在加载时取值，切深色后不会更新。
- 覆盖某个 key：在 `Theme` 之后定义同名资源即可，但只对用 `DynamicResource` 的引用生效（HC 主题内部不少样式用的是字典内 `StaticResource`，覆盖不一定透传）。想改主色优先用 `AccentColor`，或 `BasedOn` 重写隐式样式。
- `PrimaryBrush` 默认是蓝色，不会被 `AccentColor` 改掉；两者是不同 key。

### 10.5 内置 Geometry 资源 key

`ResourceToken` 里还内置了一批 `Geometry`（图标路径），直接 `{StaticResource XxxGeometry}` 取：

```text
AddGeometry        SubGeometry        AllGeometry         CloseGeometry
CheckedGeometry    UpGeometry         DownGeometry        LeftGeometry
RightGeometry      UpDownGeometry     WindowMinGeometry   WindowMaxGeometry
WindowRestoreGeometry                 WindowsGeometry     FullScreenGeometry
FullScreenReturnGeometry              SearchGeometry      EyeOpenGeometry
EyeCloseGeometry   CalendarGeometry   ClockGeometry       DeleteGeometry
DeleteFillCircleGeometry              SaveGeometry        DownloadGeometry
EnlargeGeometry    ReduceGeometry     RotateLeftGeometry  InfoGeometry
SuccessGeometry    ErrorGeometry      WarningGeometry     AskGeometry
FatalGeometry      AudioGeometry      StarGeometry        BubbleTailGeometry
DragGeometry       DropperGeometry    CodeGeometry        WikiGeometry
DocGeometry        VisualStudioGeometry                   ConfigGeometry
NewGeometry
```

用法见第 11 节。注意它是 `Geometry`（给 `Path.Data` / `IconElement.Geometry` 用），不是 `ImageSource`。

## 11. 图标

### 11.1 IconElement：HC 的图标附加属性

`[3.7]` L39425 `public class IconElement : DependencyObject`，纯附加属性：

| 附加属性 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `hc:IconElement.Geometry` | Geometry | null | 图标形状 |
| `hc:IconElement.Width` / `hc:IconElement.Height` | double | `NaN` | 图标尺寸 |
| `hc:IconSwitchElement.Geometry` / `.GeometrySelected` | Geometry | null | `IconSwitchElement` 专有：选中/未选中两套图标（开关类模板用） |

HC **没有** `Icon` 控件或图标字体；它提供的是“把 Geometry 塞进模板”的机制。用法分三档：

| 场景 | 写法 | 依据 |
|---|---|---|
| `hc:TabItem` | `hc:IconElement.Geometry="{StaticResource ConfigGeometry}"` | `[src] Themes/Styles/Base/TabControlBaseStyle.xaml` L200 的 `PathMain` 绑 `hc:IconElement.Geometry/Width/Height`，L220 在 null 时隐藏 |
| 开关类 | `Style="{StaticResource ToggleBlockIcon}"`，配合 `hc:IconSwitchElement.Geometry` / `GeometrySelected` | `[src] Themes/Styles/ToggleBlock.xaml` |
| `hc:SideMenuItem` | `<hc:SideMenuItem.Icon><TextBlock .../></hc:SideMenuItem.Icon>` | `SideMenuItem.Icon` 是 `object`，任意内容 |
| 任意地方手写 | `<Path Width="16" Height="16" Stretch="Uniform" Fill="{DynamicResource PrimaryTextBrush}" Data="{StaticResource SearchGeometry}"/>` | `ResourceToken` Geometry key |
| 原生 `Button` 等 | 把 `Path` 放进 `Content` 或用 `ContentTemplate`；不要指望模板读 `IconElement` | 3.7 原生控件模板未绑该附加属性 |

```xml
<!-- TabItem 图标 -->
<hc:TabItem Header="设置" hc:IconElement.Geometry="{StaticResource ConfigGeometry}">
    <Grid/>
</hc:TabItem>

<!-- 纯 Path -->
<Path Width="16" Height="16" Stretch="Uniform"
      Fill="{DynamicResource PrimaryTextBrush}"
      Data="{StaticResource SearchGeometry}"/>
```

### 11.2 Segoe Fluent Icons 建议

```xml
<TextBlock Text="&#xE713;"
           FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets"
           FontSize="16" VerticalAlignment="Center"/>
```

- Win11 自带 `Segoe Fluent Icons`；Win10 只有 `Segoe MDL2 Assets`，所以 `FontFamily` 写回退链（逗号分隔）。
- 图标字体按 em 对齐，`FontSize="16"` 配 `VerticalAlignment="Center"` 最省事；需要精确可用 `LineHeight`/`TextBlock.Padding`。
- 颜色跟随 `Foreground`；深色背景用 `{DynamicResource TextIconBrush}`。
- 同一码位在 Fluent 与 MDL2 里语义可能不同，跨 Win10/Win11 要实测；要绝对稳定就用内置 Geometry 或自己的 Path。
- **不要**引用 HC demo 的 `TextBlockFabricIcons` 样式：它定义在 demo 工程的 `Style.xaml`，不在 `HandyControl.dll` 的资源里，直接 `{StaticResource TextBlockFabricIcons}` 运行时找不到。要用就自己复制 `FontFamily` 定义。
- `IconElement` 只画 `Geometry`，不能直接塞字体 glyph；字体图标要么用 `TextBlock`，要么把 glyph 转成 Path。

## 12. 已知坑

### 12.1 隐式全局样式：合并 Theme 的副作用

`hc:Theme` 加载的 `Themes/Theme.xaml` 汇总了 `Themes/Styles/*.xaml`（94 个文件）。其中大量 `<Style TargetType="Xxx">` **不带 `x:Key`**，属于隐式样式，一旦合并就对整个应用生效。

| 被重绘的原生控件 | 具体影响 | 证据 |
|---|---|---|
| `Window` | `Background` 改 `SecondaryRegionBrush`、`Foreground` 改 `PrimaryTextBrush`、`UseLayoutRounding=True` | `[src] Themes/Styles/Window.xaml` L43 |
| `TextBox` / `PasswordBox` / `ComboBox` | 圆角、内边距、默认高度、水印/占位符全部换皮 | `[src] Themes/Styles/TextBox.xaml` L7 等 |
| `Button` / `ToggleButton` / `RepeatButton` | `Padding=10,5`、`MinHeight=28`、悬停/按下色 | `[src] Themes/Styles/Base/ButtonBaseStyle.xaml` |
| `CheckBox` / `RadioButton` | 自绘勾选框/圆点，尺寸变化 | `[src] Themes/Styles/CheckBox.xaml`、`RadioButton.xaml` |
| `Expander` / `Slider` / `TabControl` / `ListBox` / `ScrollBar` | 模板整体替换 | 各 `Themes/Styles/*.xaml` |

后果与对策：

- 原生控件的“默认外观”不再是系统样式，尺寸普遍变大（`DefaultControlHeight=28`，系统约 23），紧凑布局要重新量。
- 只按**精确类型**匹配：自定义 `class MyTextBox : TextBox` 不受隐式样式影响；但你自己写 `<Style TargetType="TextBox">` 会覆盖 HC 的全局样式。
- 设计器预览同样受影响，Blend 里可能显示异常。
- 单个控件退出 HC 样式：`Style="{x:Null}"`（回到系统默认模板）。
- 只想改某一类：在 App 资源里、`Theme` 之后写 `<Style TargetType="TextBox" BasedOn="{StaticResource TextBoxBaseStyle}"/>` 覆盖隐式样式。
- 完全隔离：不合并 `hc:Theme`，只手动合并需要的单个字典——但 `hc:Window`、`MessageBox` 等依赖 Theme 里的隐式样式，会直接失去外观，不推荐。

### 12.2 资源合并顺序

- `ThemeResources` 必须在 `Theme` 之前；`ThemeResources.Current` 只有第一个实例生效，后续实例不报错但也不生效。
- 自定义字典放最后：WPF 合并字典中同名 key 后加入者优先（仅对合并后的直接查找生效；字典内部已解析的 `StaticResource` 不受影响）。
- 窗口级 `Window.Resources` 优先于 App 级；但不要在窗口里重复合并 `hc:Theme`（样式重复定义）或再放一个 `hc:ThemeResources`（第二个会被忽略，换肤失效）。
- 主题相关引用一律 `DynamicResource`；`StaticResource` 切主题不更新。
- `pack://application:,,,/HandyControl;component/Themes/Theme.xaml` 只用于手动合并；3.7 推荐 `<hc:Theme/>`。

### 12.3 hc:Window 专属坑（补充第 1 节）

| 症状 | 原因 | 解法 |
|---|---|---|
| 标题栏整个消失 | 设了 `WindowStyle="None"`，模板触发器把 `ShowNonClientArea` 置 false | 删掉，改用 `IsFullScreen` |
| 透明/圆角失效 | 设了 `AllowsTransparency="True"` | 删掉，用 `SystemBackdropType` + 内置 WindowChrome |
| 内容被标题栏盖住 | 把页面内容写进了 `NonClientAreaContent` | 页面直接作为 Window 子元素（走 Row1 的 ContentPresenter） |
| 标题栏不能拖 | 自定义模板删了 `PART_NonClientArea`，或改了 `CaptionHeight` | 自定义模板必须保留 `PART_NonClientArea`、`ButtonMax`、`ButtonRestore` |
| 最大化留白/遮挡 | 最大化时 `BorderThickness=0`、`NonClientAreaHeight += 8`（L59379 起） | 不要硬编码标题栏高度，绑 `NonClientAreaHeight` |
| 标题栏里的按钮点不到 | 未设 `WindowChrome.IsHitTestVisibleInChrome="True"` | 自定义 `NonClientAreaContent` 内所有可点元素都要设 |
| `MessageBox` 二义性 | `HandyControl.Controls.MessageBox` 与 `System.Windows.MessageBox` 同名 | `using MessageBox = HandyControl.Controls.MessageBox;` |

### 12.4 属性/类核对表（任务预设与网上教程 vs 3.7 实际）

| 常见写法 | 3.7 实际 | 正确写法 |
|---|---|---|
| `hc:InfoElement.Watermark` | 不存在 | `hc:InfoElement.Placeholder`；`Watermark` 只在 `hc:WatermarkTextBox` 上 |
| `hc:ToggleBlock Header/Content/ShowContent` | 不存在 | `CheckedContent` / `UnCheckedContent` / `IndeterminateContent` |
| `hc:Card Icon/Description/CornerRadius` | 不存在（只有 Header/Footer 系列） | 图标写进 Header；圆角用 `hc:BorderElement.CornerRadius` |
| `hc:Expander` / `hc:CheckBox` / `hc:RadioButton` | 没有这些 HC 类 | 用原生控件 + HC 隐式样式（第 4/6 节） |
| `<hc:TabItem.Icon>` | 无 `Icon` 属性 | `hc:IconElement.Geometry`，或把内容塞进 `Header` |
| `hc:TagPanel` / `ShowAddButton` / `TagMargin` / `AddTagButtonClick` | 全部移除 | `hc:TagContainer` + 自己放 Button |
| `hc:SimpleStackPanel Spacing` | 只有 `Orientation` | `hc:UniformSpacingPanel Spacing="8"` |
| `Skin="Violet"` / `SkinViolet.xaml` | 无 Skin 机制 | `ThemeManager.ApplicationTheme` + `AccentColor`；紫色用 `VioletBrush` |
| `hc:SideMenuItem.SelectedEvent` 处理选中 | 存在（RoutedEvent + `Selected` 事件），SideMenu 已 `AddHandler` 转发 | 监听 `SideMenu.SelectionChanged` 拿 `FunctionEventArgs<object>` |
| 直接 `new hc:MessageBox()` | 构造函数 private | 只走静态 `Success/Info/Warning/Error/Fatal/Ask/Show` |
| `hc:Window` 的 `SystemBackdropType` | 存在 | 枚举 `BackdropType.Auto/Mica/Acrylic/Tabbed/Disable`，Win11 才生效 |
| `hc:Window.NonClientAreaHeight` | 存在，默认 22，最大化 +8 | 绑定时用 `{Binding NonClientAreaHeight, RelativeSource={RelativeSource AncestorType=hc:Window}}` |
| `hc:SideMenu.PanelAreaLength` | 存在，默认 `NaN`（垂直布局，故不叫 Height） | 收缩面板宽度用 `PanelAreaLength="200"` |

### 12.5 xmlns 与命名空间写法

```xml
<Window x:Class="YourApp.MainWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:hc="https://handyorg.github.io/handycontrol"
        xmlns:langs="clr-namespace:HandyControl.Properties.Langs;assembly=HandyControl">
```

- 官方 URI 是 `https://handyorg.github.io/handycontrol`，映射了 `HandyControl.Controls`、`HandyControl.Themes` 等多个 CLR 命名空间，`hc:` 前缀直接覆盖窗口、控件、附加属性、`ControlCommands`。
- 不要写 `clr-namespace:HandyControl.Controls;assembly=HandyControl` 代替它：能编译，但设计器支持与 `x:Static hc:ControlCommands.CloseWindow` 的解析不如官方映射稳。
- 合并字典文件里也要在 `ResourceDictionary` 根上声明同一 xmlns。
- C# 侧：`using HandyControl.Controls;`（控件）、`using HandyControl.Interactivity;`（**`ControlCommands` 在 3.7 已移到 `HandyControl.Interactivity`**，3.6 源码同样在 `Interactivity/Commands/ControlCommands.cs`）、`using HandyControl.Themes;`（`ThemeManager`、`ApplicationTheme`、`ElementTheme`）、`using HandyControl.Tools;`（转换器、扩展方法）。
- Notification 关闭按钮的标准写法：`Command="hc:ControlCommands.CloseWindow" CommandParameter="{Binding RelativeSource={RelativeSource Self}}"`。

## 附录 A 文件索引（3.7 行号 = 反编译文件，3.6 XAML 仅作模板参考）

| 主题 | 3.7 源码位置 | 3.6 XAML 依据（`[src]` 相对路径） |
|---|---|---|
| 接入/主题 | `Theme` L34155、`ThemeResources` L34981、`ThemeManager` L34195 | `Themes/SkinDefault.xaml`（已废弃） |
| hc:Window | L58860 | `Themes/Styles/Window.xaml` L43、L266-286 |
| hc:SideMenu | L73301 / L73619 | `Themes/Styles/SideMenu.xaml`、`Base/SideMenuBaseStyle.xaml` |
| hc:Card | L44796 | `Themes/Styles/Card.xaml`、`Base/CardBaseStyle.xaml` |
| Expander | 原生 | `Themes/Styles/Expander.xaml`、`Base/ExpanderBaseStyle.xaml` |
| hc:ToggleBlock | L49268 | `Themes/Styles/ToggleBlock.xaml`、`Base/ToggleBlockBaseStyle.xaml` |
| TextBox / ComboBox / NumericUpDown / PasswordBox | 原生 + L65222 / L65695 / L64111 | `Themes/Styles/{TextBox,ComboBox,NumericUpDown,PasswordBox}.xaml` |
| hc:SearchBar | L66061 | `Themes/Styles/SearchBar.xaml` |
| hc:CheckComboBox | L42134 | `Themes/Styles/CheckComboBox.xaml` |
| Slider / RangeSlider | L73885 / L74327 | `Themes/Styles/Slider.xaml` |
| CheckBox / RadioButton | 原生 | `Themes/Styles/{CheckBox,RadioButton}.xaml` |
| hc:Tag / hc:TagContainer | L77081 / L52350 | `Themes/Styles/Tag.xaml`、`Base/TagBaseStyle.xaml` |
| hc:Badge | L67670 | `Themes/Styles/Badge.xaml` |
| hc:TabControl / hc:TabItem | L75353 / L75931 | `Themes/Styles/TabControl.xaml`、`Base/TabControlBaseStyle.xaml` |
| hc:MessageBox | L79635 | `Themes/Styles/MessageBox.xaml` |
| hc:Growl | L69098 | `Themes/Styles/Growl.xaml` |
| hc:Notification | L44942 | `Themes/Styles/Notification.xaml` |
| hc:SimpleStackPanel / hc:UniformSpacingPanel | L46899 / L47018 | `Themes/Styles/Panel.xaml` |
| hc:Divider | L43896 | `Themes/Styles/Base/DividerBaseStyle.xaml` |
| InfoElement / IconElement | L39537 / L39425 | `Themes/Styles/Base/*`（占位符、图标绑定） |

## 附录 B 常用默认尺寸/常量

| 常量 | 默认值 | 作用 |
|---|---|---|
| `DefaultControlHeight` | 28 | 控件标准高度 |
| `SmallControlHeight` | 20 | `.Small` 样式高度 |
| `DefaultControlPadding` | `10,5` | 按钮/标签内边距 |
| `DefaultInputPadding` | `8,0` | 输入框内边距 |
| `DefaultCornerRadius` | 4 | 默认圆角 |
| `hc:Window.NonClientAreaHeight` | 22（最大化 +8） | 自绘标题栏高度 |
| `hc:TabControl.TabItemHeight` | 30 | 标签高度 |

来源：`[src] Themes/Basic/Sizes.xaml`；`[3.7]` 对应 DP 默认值（L59330-59351 等）。

> 本速查中的 3.7 行号来自 `HandyControl.dll`（lib/net10.0）的反编译结果，只用于定位；换版本行号会漂移，按类名 grep 即可。
