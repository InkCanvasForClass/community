# RawInput 墨迹流畅度与浮动工具栏体验收尾交接文档

- 日期：2026-12-06
- 分支：**feat/raw-input-ink-smoothness**
- 交接基线：**d4aed6eb**（基于 `c11e35cb`，已合并 `net10` `895c6970`）
- 本文范围：浮动工具栏吸附边与居中吸附扩展、RawInput 脏区/墨迹延迟/多指手势同步/多鼠标工具栏点击修复、触屏菜单首下轻点可靠性改造、浮动工具栏选中状态指示栏实时追踪重构，以及本轮全量代码审查修复与自动化验证。

> 本文档写作时的 HEAD 是 `d4aed6eb`；提交本文档后哈希会前进，以 `git log` 为准。

---

## 1. 现状速览

- **浮动工具栏四向停靠与居中吸附**：横向模式（`Right`/`Left`）新增上/下停靠边选择，纵向模式（`Top`/`Bottom`）新增左/右停靠边选择并支持上下居中吸附；自动翻转后在不启用「空间充足时自动翻回」时，保持翻转方向仍可正常居中吸附；主浮动栏子菜单弹层自动按停靠边优先向屏内展开。
- **RawInput 触控/多鼠标与墨迹流畅度**：
  - 仅在 `Down` 阶段做工具栏/弹层/非穿透窗命中判定，画布起笔后可无中断穿行并书写在工具栏下方；工具栏起按则整笔抑制至抬笔，且不再误计入画布活跃触点或误切 `CommittedInkLayer`。
  - 实时笔迹新增曲率感知前向预测与独立预测层，`InkLiveRender` 拆分已确认笔身 / 预测层并在主线程 `Render` 完成后于 `Loaded` 优先级延后卸载副本，消除多线程墨迹抬笔闪烁与连续快写饿死问题；`RealtimeInkFrameScheduler` 在 RawInput 批次结束时立即 `Flush`。
  - 双指平移/缩放/旋转期间，通过 `SyncCommittedInkLayerForGesture` 在 `CommittedInkLayer` 上施加 GPU `MatrixTransform` 零重绘跟随，抬指时复位并在下次落笔时按新坐标重建，消除手势延迟与抬指回闪。
  - 多鼠标模式实现按指针归属的系统光标交还（`_rawHandBackPointerId`）、偏移同步（`_rawMouseOffsets`）与必要左键按下注入，修复软件光标移到工具栏上无法点击及被另一只画布鼠标抢占焦点的问题。
- **触屏菜单首下点击可靠性**：新增共享 `TapClickHelper`，对所有已注册/弹出 `Popup` 及独立 `PopupRoot` 与浮动栏宿主窗关闭 WPF `PressAndHold`/`Flicks`/触摸反馈，并为菜单按钮、页签栏、颜色/几何/工具栏按钮统一挂载 12 DIP 容差捕获与提升鼠标去重，消除触屏「UI 有反馈但要点两下才生效」问题。
- **浮动工具栏选中指示栏（Canvas 状态指示层）**：拆出独立协调器 `MW_FloatingBarSelectionMotion.cs`，取代原有固定 600ms Storyboard 与 `IsElementMoving` 提前 return 逻辑，通过 `CompositionTarget.Rendering` 逐帧同步 `SelectionBGFloatingBar` / `IndicatorBarFloatingBar` 几何、缩放、透明度与运动裁剪，解决四向（`Right`/`Left`/`Top`/`Bottom`）与动画过程中指示栏滞留、越界、锚点冲突与打断跳变。

---

## 2. 本轮已完成与关键不变量

### 2.1 浮动工具栏停靠边与居中吸附

- **设置模型与 UI**：
  - `Ink Canvas/Resources/Settings.cs`：新增 `HorizontalToolbarDockEdge`（`Bottom`/`Top`）与 `VerticalToolbarDockEdge`（`Right`/`Left`），序列化键分别为 `horizontalToolbarDockEdge`、`verticalToolbarDockEdge`。
  - `Ink Canvas/Windows/SettingsViews/Pages/ToolbarAppearancePage.xaml(.cs)`：将「工具栏位置」改为 `SettingsExpander`，根据当前是横向（左/右侧）还是纵向（上/下方）动态展示对应停靠边下拉框，并联动 `SettingsActionHub.OnToolbarDockEdgeChanged()` -> `MainWindow.UpdateToolbarDockEdge()`。
  - `Ink Canvas/Properties/ThemeStrings.{resx,en-US.resx,zh-ME.resx,Designer.cs}`：补齐中/英/趣味文案资源键 `Theme_ToolbarDockEdge*`。
- **落位、折叠与子菜单**：
  - `Ink Canvas/MainWindow_cs/MW_FloatingBarIcons.cs`：提取 `ComputeDefaultDockedFloatingBarPosition`，同时处理桌面/PPT 场景的 `topInset`/`leftInset`、四向折叠退出屏幕方向（上停靠向上收起、左停靠向左收起）。
  - `Ink Canvas/MainWindow_cs/MW_FloatingBarCenterFollow.cs` & `MW_FloatingBarMotion.cs`：居中吸附推广到纵向工具栏（`_floatingBarCenterLeftTarget` + 沿轴/垂轴容差 `120 / 90 DIP`），并支持翻转后保持翻转方向重新吸附；`savedHeadAnchored` 去掉 `!IsVerticalToolbar` 限制。
  - `Ink Canvas/MainWindow.xaml.cs`：`CreateFloatingBarSubPopupPlacements` 按 `HorizontalToolbarDockEdge` / `VerticalToolbarDockEdge` 返回主/备选 `CustomPopupPlacement[]`，供 `BorderTools`、`BorderDrawShape`、`PenPalette`、`EraserSizePanel`、`TwoFingerGestureBorder` 共用。

### 2.2 RawInput 脏区、墨迹低延迟、双指手势同步与多鼠标交互

- **Down-only 脏区不变量**：
  - `Ink Canvas/Windows/FloatingToolbarWindow.xaml.cs`：抽离 `HitTestScreenPoint(int screenX, int screenY)`，供 `WM_NCHITTEST` 与 RawInput 共用，确保仅实际命中工具栏非透明控件时才拦截起笔。
  - `Ink Canvas/MainWindow_cs/MW_RawInputStack.cs` & `MW_RawInputMouse.cs`：仅在 `Down` 阶段调用 `CanBeginRawInputAtScreenPoint`；命中工具栏/弹层/非穿透顶层窗时给触点或鼠标置 `SuppressedByUi = true` 并抑制到 `Up`；画布起笔后 `Move`/`Up` 全程只做纯坐标转换。
  - **关键不变量**：凡处于 `SuppressedByUi == true` 的触点/鼠标，均**不计入** `CountActiveCanvasRawContacts()`、`HasActiveCanvasRawMouse()` 与 `HasActiveRawInput`，从而不会误触发 `UpdateCommittedInkRendering()` 隐藏 `InkPresenter`，也不会阻断手势复位、手掌擦判定或 `RestoreRawEditingModeIfIdle()`。
- **低延迟与防闪烁墨迹管线**：
  - `Ink Canvas/Helpers/RealtimeStrokeModeler.cs`：对齐 `TouchSuite.Ink.Core` 新增基于运动学滑动窗口（加权二阶多项式拟合速度与角速度）的 `BuildPrediction`，只画在视觉预测层、绝不写入提交 `Stroke.StylusPoints`。
  - `Ink Canvas/Helpers/MultiTouchInput.cs` & `Ink Canvas/Helpers/InkLiveRender.cs`：`InkLiveRender` 线程提升至 `ThreadPriority.Highest`，为每笔建立 `StrokeLayerSlot`（`Confirmed` + `Prediction` 双层）和 `RetiringKeys` 防晚到重绘残留；抬笔时立即清预测层，已确认笔身经 `CompositionTarget.Rendering` 等待主线程提交帧（半透明荧光笔 1 帧、不透明笔 2 帧）后再通过 `DispatcherPriority.Loaded`（紧随 `Render` 且高于 `Input`，避免连续快写被输入事件饿死）从墨水线程卸载。
  - `Ink Canvas/Helpers/RealtimeInkFrameScheduler.cs`：多线程墨迹就绪时 `Request()` 直投不排队；新增无参 `Flush()` 供 `MW_RawInputStack.DrainRawInput()` 批次尾同步落画；主线程兜底泵间隔由 10ms 收紧到 4ms。
  - `Ink Canvas/MainWindow_cs/MW_TouchEvents.cs` & `MW_PalmEraser.cs`：取消预览、提交笔画与切换笔迹时同步调用 `ClearPrediction()` / `ClearStroke()` / `ClearStrokeDeferred(strokeVisual, isTranslucent)`。
- **双指手势实时同步**：
  - `MW_TouchEvents.cs:ApplyCanvasGestureTransformation` 在应用变换后调用 `SyncCommittedInkLayerForGesture(matrix, selection.Count == 0)`。
  - 全画布手势期间累积 `_committedGestureMatrix` 并冻结 `MatrixTransform` 赋给 `CommittedInkLayer.RenderTransform`，同时置 `_committedRebuildNeeded = true`；抬指后立即 `UpdateCommittedInkRendering()` 切回 `InkPresenter` 并重置 `RenderTransform` 为 `Identity`；下次落笔切回 `CommittedInkLayer` 时按新坐标重建，杜绝延迟与回闪。
- **多鼠标工具栏点击**：
  - `MW_RawInputMouse.cs` 引入 `_rawHandBackPointerId` 与 `_rawMouseOffsets`：当某只鼠标进入工具栏/弹层交互区时，仅隐藏该鼠标的软件箭头并交还 OS 指针，必要时通过 `mouse_event`（带 `RawMouseInput.InjectedMarker`）补发左键按下；另一只鼠标在画布上抖动不会抢走交还权；若交还权转移至另一只鼠标，立刻恢复前一只鼠标的软件箭头可见性；仅当原指针回到画布、无弹层且左键松开时才收回系统指针并保持偏移连续。

### 2.3 触屏菜单首下点击可靠性

- 新增 `InkCanvas.Controls/Helpers/TapClickHelper.cs`（注意 `InkCanvas.Controls` 使用 C# 10，无 iNKORE 依赖）：
  - `DisableStylusGestures` 关闭 `IsPressAndHoldEnabled`、`IsFlicksEnabled`、`IsTapFeedbackEnabled`、`IsTouchFeedbackEnabled`。
  - `ConfigurePopupForTouch` 同时作用于 `Popup`、`Popup.Child` 与 `Opened` 后的独立 `HwndSource.RootVisual`（`PopupRoot`）。
  - `AttachTap` 在 `StylusDown`/`TouchDown`/`MouseDown` 立即建立会话并捕获指针，对触摸/笔使用 12 DIP 边界扩展容差（不因 `MouseLeave` 抖动中断），800ms 窗口抑制重复提升鼠标事件；同时兼容宽按钮内部鼠标移动、自动化直派 `MouseUpEvent`，并在 `IsVisibleChanged` 隐藏或捕获失效时自动清理状态，避免弹窗中途关闭锁死按钮。
- 接入点：
  - `InkCanvas.Controls`：`ToolMenuButton`、`ToolbarImageButton`、`BoardToolbarButton`、`PenColorButton`、`GeometryButton`、`QuickPanelButton`、`PopupTabTitleBar`、`PopupTitleBar`。
  - `Ink Canvas`：`WhiteboardModeSelectionPopupContent`、`MainWindow.xaml.cs`（`BackgroundPalette` 模式按钮、`ColorThemeSwitch`/`LaserPenColorThemeSwitch`、`BoardImageOptions` 选项）、`PopupManagerHelper`、`PopupOverflowRoom`（同步挂接 `SliderTouchHelper.AddTouchSupportToAllSliders`）、`MW_FloatingBarIcons`（`BoothPopup`/`WhiteboardModeSelectionPopup`/`InsertToWhiteboardPopup`）、`MW_FloatingBarWindowBridge`（`_floatingToolbarWindow`）。

### 2.4 浮动工具栏选中状态指示栏重构

- 新增 `Ink Canvas/MainWindow_cs/MW_FloatingBarSelectionMotion.cs`，并清理 `MW_FloatingBarIcons.cs` 中的旧 600ms `AnimateFloatingBarIndicator` Storyboard、`_activeIndicatorStoryboard` 与 `AnimateFloatingBarHighlightTo` 中的冗余几何死代码。
- 关键设计不变量：
  1. **全向缩放实景几何**：`TryComputeSelectionTargetGeometry` 通过 `targetButton.TransformToAncestor(container).TransformBounds(new Rect(renderSize))` 推算实际视觉包围盒与 `scaleX`/`scaleY`，统一清除 `Canvas.Bottom` / `Canvas.Right` 冲突附加属性，避免 XAML 默认底边锚点把纵向/上方指示条拽歪。
  2. **逐帧跟随不掉拍**：在 `ToolbarRegistry.IsMotionActive || ToolbarRegistry.IsExtentAnimating` 期间，除 `ExtentFrame` 回调外挂载 `EnsureSelectionFollowRendering()`（`CompositionTarget.Rendering`），在布局提交后同步读坐标，避免胶囊宽度刚改写时的 1 帧滞后。
  3. **连续首尾拉伸与倒向不提前判停**：`RenderSelectionIndicatorStretchFrame` 以 0.26s 首尾异速缓动驱动指示条，打断/反向时直接从当前可见 `TransformToAncestor` 端点续滑零跳变；倒向收缩当头端已先到达 `targetStart` 但 `t < 1.0` 时，保持 `1e-3` DIP 偏移量直到整段收完再恢复 `Transform.Identity`，避免外部将仍在收缩的指示条误判为静止。
  4. **透明度与裁剪保护**：独立胶囊透明度与按钮相乘（对齐 `√p` 拆分），运动中按所属胶囊 `ClipToBounds` 与拖动把手区域做 `Exclude` 裁剪，防止高亮浮出胶囊或压过把手；动画落定后 `ClearFloatingBarSelectionClipIfSettled()` 清理 `Clip` 并卸载帧监听。
  5. **生命周期零泄漏**：`HideAllSelectionHighlights()`、`UnhookFloatingBarHighlightRefresh()` 与 `StopFloatingBarIndicatorMotion()` 均调用 `ResetFloatingBarSelectionTrackingState()` / `StopFloatingBarSelectionTracker()`，彻底解除静态 `CompositionTarget.Rendering` 订阅并清空跟踪状态。

### 2.5 全量审查阶段发现并顺手修复的问题

本轮提交前执行了全量 diff 审查，额外定位并修复以下 4 处边界隐患：
1. `TapClickHelper.HandleMouseUp` 原仅用 6 DIP 位移判定鼠标点击，会在桌面鼠标于宽按钮内部移动超过 6 DIP 时误取消；已改为 `IsWithinTapBounds(...) || (upPoint - downPoint).Length <= MouseReleaseToleranceDip`，并补充 `!element.IsEnabled` 守卫、隐藏重置（`IsVisibleChanged`）及无捕获残留状态自愈。
2. `HideAllSelectionHighlights()` / `UnhookFloatingBarHighlightRefresh()` / `StopFloatingBarIndicatorMotion()` 原未清理 `CompositionTarget.Rendering` 订阅、`Canvas.Clip` 与 `_selectionTrackedButton`，且 `AnimateFloatingBarHighlightTo` 留有未使用的旧几何局部变量与永假 `nextWidth < 8` 判据；已全部收敛修复。
3. `MW_RawInputStack.cs` 中 7 处（`HasActiveRawInput`、`UpdateCommittedInkRendering`、`DrainRawInput`、看门狗、`HandleRawContactUp`、`RestoreRawEditingModeIfIdle`、`TryUpdateRawPalm`）原直接判断 `_rawContacts.Count` / `_rawMice.Count`，导致工具栏抑制触点误触 `CommittedInkLayer` 或阻碍闲置恢复；已统一改为 `CountActiveCanvasRawContacts()` 与 `HasActiveCanvasRawMouse()`。同时 `MW_RawInputMouse.HandBackRawMouseCursor` 在交还权换指针时即时恢复旧指针软件箭头。
4. `InkLiveRender.ClearStrokeDeferred` 原使用 `DispatcherPriority.ContextIdle`（低于 `Input`），连续快写可能饿死导致荧光笔双层叠暗；已调整为 `DispatcherPriority.Loaded`（紧随 `Render`、高于 `Input`）并增加关闭态保护。

---

## 3. 关键文件索引

| 文件 | 作用 |
| --- | --- |
| `Ink Canvas/Resources/Settings.cs` | `HorizontalToolbarDockEdge` / `VerticalToolbarDockEdge` 设置项 |
| `Ink Canvas/Windows/SettingsViews/Pages/ToolbarAppearancePage.xaml(.cs)` | 停靠边设置 UI 与联动 |
| `Ink Canvas/Windows/SettingsViews/Helpers/SettingsActionHub.cs` | `OnToolbarDockEdgeChanged()` 桥接 |
| `Ink Canvas/Properties/ThemeStrings.*` | 停靠边多语言资源 |
| `Ink Canvas/MainWindow_cs/MW_FloatingBarIcons.cs` | 停靠默认位置、折叠方向、高光触发与生命周期清理 |
| `Ink Canvas/MainWindow_cs/MW_FloatingBarCenterFollow.cs` | 纵/横向居中吸附、帧同步与落定裁剪清理 |
| `Ink Canvas/MainWindow_cs/MW_FloatingBarMotion.cs` | 纵向 savedHeadAnchored 放行 |
| `Ink Canvas/MainWindow_cs/MW_FloatingBarSelectionMotion.cs` | 浮动栏选中框/指示条实时几何、拉伸动画与裁剪协调器（新增） |
| `Ink Canvas/MainWindow_cs/MW_FloatingBarWindowBridge.cs` | 浮动栏独立窗禁用手写手势 |
| `Ink Canvas/Windows/FloatingToolbarWindow.xaml.cs` | 屏幕像素精确命中测试 `HitTestScreenPoint` 与多鼠标回收通知 |
| `Ink Canvas/MainWindow_cs/MW_RawInputStack.cs` | Down-only 抑制、活跃画布触点统计、`CommittedInkLayer` 手势同步、批次尾 `Flush` |
| `Ink Canvas/MainWindow_cs/MW_RawInputMouse.cs` | 多鼠标单指针系统光标交还、偏移同步与左键注入 |
| `Ink Canvas/MainWindow_cs/MW_TouchEvents.cs` & `MW_PalmEraser.cs` | 双指手势同步 `CommittedInkLayer`、预测层与半透明延后清理接入 |
| `Ink Canvas/Helpers/RealtimeStrokeModeler.cs` | 曲率感知前向预测 `BuildPrediction` |
| `Ink Canvas/Helpers/RealtimeInkFrameScheduler.cs` | 多线程直投、批次 `Flush()` 与 4ms 泵间隔 |
| `Ink Canvas/Helpers/InkLiveRender.cs` | `Confirmed` + `Prediction` 双层、`RetiringKeys`、`Loaded` 延后清理 |
| `Ink Canvas/Helpers/MultiTouchInput.cs` | `StrokeVisual` 预测视觉层与增量更新 |
| `InkCanvas.Controls/Helpers/TapClickHelper.cs` | 统一触控/笔/鼠标轻点与 `PopupRoot` 手势关闭工具（新增） |
| `InkCanvas.Controls/*Button.xaml.cs`, `Popups/Popup*TitleBar.xaml.cs` | 控件层全面接入 `TapClickHelper` |
| `Ink Canvas/Helpers/PopupManagerHelper.cs`, `PopupOverflowRoom.cs`, `MainWindow.xaml.cs` | 弹窗触摸配置、滑块触摸支持、停靠边子菜单定位与边框按钮 `AttachTap` |
| `tests/InkCanvas.Calibration.Tests/CanvasGestureTests.cs` | RawInput 脏区/非误切自绘层、预测/Flush、多鼠标交还权、手势自绘层回归测试 |
| `tests/InkCanvas.FloatingBar.Tests/{DockingCases,MenuCases,SelectionDisplayCases,Scenarios}.cs` | 四向停靠/居中吸附、弹层触屏首下轻点、四向指示栏实时跟随回归测试 |

---

## 4. 验证记录

### 4.1 编译结果

```powershell
dotnet build "Ink Canvas/InkCanvasForClass.csproj" -c Debug --no-restore
dotnet build "tests/InkCanvas.FloatingBar.Tests/InkCanvas.FloatingBar.Tests.csproj" -c Debug --no-restore
dotnet build "tests/InkCanvas.Calibration.Tests/InkCanvas.Calibration.Tests.csproj" -c Debug --no-restore
```

- `InkCanvasForClass.csproj`：**0 错误**（仅存在既有警告 `AnnouncementService.cs` `CS0414`）。
- `InkCanvas.FloatingBar.Tests.csproj`：**0 警告，0 错误**。
- `InkCanvas.Calibration.Tests.csproj`：**0 错误**（仅存在既有 `SYSLIB0050` `FormatterServices` 过时警告）。

### 4.2 自动化测试结果（均在最终审查修复后于 `d4aed6eb` 重跑通过）

| 测试项目与命令 | 结果 |
| --- | --- |
| `InkCanvas.Calibration.Tests.exe --gesture-only` | **28 passed, 0 failures**（含 4 项新增 RawInput/预测/手势/多鼠标用例） |
| `InkCanvas.Calibration.Tests.exe --motion-only` | **0 failures**（全部 4 组曲线/弹簧/弹层/自动翻转测试） |
| `InkCanvas.Calibration.Tests.exe --palm-only` | **2 passed, 0 failures** |
| `InkCanvas.FloatingBar.Tests.exe --filter "indicator display"` | **30 passed, 0 failed**（含四向动态追踪用例） |
| `InkCanvas.FloatingBar.Tests.exe --filter "selection"` | **10 passed, 0 failed** |
| `InkCanvas.FloatingBar.Tests.exe --filter "menu"` | **5 passed, 0 failed**（含独立 `PopupTabTitleBar` 轻点与隐藏恢复用例） |
| `InkCanvas.FloatingBar.Tests.exe --filter "popup touch configuration"` | **1 passed, 0 failed** |
| `InkCanvas.FloatingBar.Tests.exe --filter "dock"` | **16 passed, 0 failed**（含四向停靠/纵向居中/翻转居中/子菜单方向用例） |
| `InkCanvas.FloatingBar.Tests.exe --filter "flicker"` | **15 passed, 0 failed** |

### 4.3 已知测试边界（既有问题，非本轮引入）

- `InkCanvas.FloatingBar.Tests` 中未修改的旧套件（`WindowCases` 的 `fold and unfold`、`ComponentCases` 的 `starting center`、`InteractionCases` 的 `PPT entry` / `placement retarget`）在浮动栏拆分为紧凑独立小窗（`FloatingToolbarWindow`）后，仍直接按小窗局部 `Bar` 坐标而非主窗口 `FloatingBarTargetMargin` 断言，属于拆窗遗留的既有失败；本轮已在 `MenuCases.cs` 中适配对应夹具逻辑，其余旧测试未越界修改。
- 自动化测试基于合成 `TouchDevice` / `RawMouseInput.Event` / `ContactTracker.ContactEvent` 验证状态机与几何不变量；真实电容屏驱动、高刷高 DPI 屏幕延迟观感及物理双鼠标需真机复核（见第 6 节）。

---

## 5. 未完成 / 后续事项与注意事项

1. **未跟踪本地文件（已刻意排除在提交之外）**：
   - `.agent-notes/`：本地开发笔记目录。
   - `Ink Canvas/toolbar_motion_trace.flag`：本地工具栏运动日志开关文件。
   - 后续提交或打包时请注意不要误提交这两个本地文件。
2. **远端推送**：本轮按要求仅完成本地 commit，未执行 `git push`；合入主线前建议先完成第 6 节真机验证。
3. **既有旧 FloatingBar 测试夹具迁移**：若后续需要让 `InkCanvas.FloatingBar.Tests` 无过滤全量跑绿，需将 `WindowCases` / `ComponentCases` / `InteractionCases` 中的 `Bar`/`Viewport` 局部坐标断言统一改为基于主窗口 `FloatingBarTargetMargin` / `ActualWidth` / `ActualHeight`（可参照本轮 `MenuCases.cs` 与 `DockingCases.cs` 的写法）。
4. **多余 git worktree**：本机 `git worktree list` 中可能仍有一个已失效的临时路径（如 `AppData/Local/Temp/icc-sync-sim`），与当前仓库提交无关，需要时可自行 `git worktree prune`。

---

## 6. 接手与真机验证检查清单

1. `git status` 确认工作区干净（仅剩 `.agent-notes/` 与 `Ink Canvas/toolbar_motion_trace.flag` 未跟踪），`git log -5` 确认位于 `feat/raw-input-ink-smoothness`。
2. **工具栏停靠与指示栏真机验收**：
   - 在「设置 → 工具栏外观」依次切换 `右侧 / 左侧` 的 `上方 / 下方` 吸附，以及 `上方 / 下方` 的 `左侧 / 右侧` 吸附，验证默认落位、拖动近距吸附回居中、翻转后保持翻转方向居中吸附，以及子菜单均向屏内展开。
   - 在 `左侧 / 上方 / 下方 / 右侧` 四个位置下反复切换 `鼠标 ↔ 批注`、点击不同工具、折叠/展开把手、进入/退出 PPT 放映，观察选中背景框与指示条全程紧贴目标按钮、无滞留/错位/越出胶囊/压过把手。
3. **触屏菜单首下点击真机验收**：
   - 使用真实电容触摸屏打开笔色板、工具菜单、形状菜单、背景色板、白板模式菜单，手指轻微抖动轻点页签、颜色圆点、工具项与滑块，确认首下即生效、不触发系统右键圈、无双击重复触发。
4. **RawInput 墨迹、双指手势与多鼠标真机验收**：
   - 开启 RawInput（以及分别测试开/关「多线程墨迹渲染」）：
     - 在工具栏按钮上落指/拖入画布：不能起笔，工具栏点击正常；
     - 在画布落笔并直接划过/穿过工具栏下方：墨迹连续不断；
     - 快速书写普通笔与半透明荧光笔：观察跟手度与抬笔瞬间无闪断/叠暗；
     - 双指平移/缩放/旋转整页墨迹：实时跟随、抬指不回闪原位；
     - 接入两只物理鼠标同时画画，其中一只移至工具栏点击按钮/展开菜单：系统指针顺利交还并可正常点击，另一只鼠标在画布上轻微移动不会抢走系统指针，菜单关闭且移回画布后自动收回并恢复双软件光标。

---

## 7. 相关提交

| 提交 | 内容 |
| --- | --- |
| `5807e555` | `fix(toolbar): eliminate floating bar animation flicker and refine auto-flip` |
| `55eb7726` | `fix(toolbar): allow center snap while keeping flipped direction` |
| `c11e35cb` | `Merge commit '895c6970197d718ae5bbdd7ca2c0dca84fd765ea' into feat/raw-input-ink-smoothness` |
| `d4aed6eb` | `feat(raw-input,toolbar): polish RawInput ink smoothness, multi-mouse, dock edges, menu touch, and selection indicator` |
