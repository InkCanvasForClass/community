# 视频展台原生合成层重构计划

> 基线：`14b72792 fix(booth): share camera frames and keep wet ink on WPF`
>
> 目标：用原生 Win32/D3D11 合成窗口承载背景、视频展台摄像头、干墨迹和 WinRT 湿墨迹；WPF 窗口只承载 InkCanvas、RawInput 湿墨迹、选择反馈和工具栏。Windows 7 也使用原生窗口，不整体回退 WPF。

## 1. 背景

当前视频展台摄像头通过 DirectShow/VMR9 采集，再以 D3D9Ex 共享纹理交给 WPFMediaKit。基线提交 `14b72792` 已经具备：

- VMR9 allocator 输出共享纹理；
- D3D11 打开共享纹理并完成缩放/上屏；
- DirectShow/KS 低延迟采集链路不变；
- 展台实时湿墨迹固定使用 WPF/WinRT，不进入 D3D11 湿墨迹；
- 摄像头后端抽象、WPF 桌面摄像头回退和实时抓帧回退；
- 展台进入/退出、照片页和插件摄像头生命周期接入。

该提交仍是过渡方案：摄像头画面和干墨迹挂在主窗口的 DirectComposition 树上，主窗口 WPF 内容位于 DComp 下方。因此 WPF 湿墨迹无法直接盖在展台摄像头和干墨迹上方，只能临时搬到已有的 `ScreenChromeWindow`。这不是最终结构。

## 2. 对 Inkeys 的对照结论

参考项目 `C:\Users\Admin\Documents\GitHub\Inkeys` 的主程序是 C++/Win32/D3D11，不使用 WPF。

其透明呈现路径位于 `Inkeys/Inkeys/Drawing/Draw3/Draw3.TransparentPresentation.cpp`：

1. Windows 8+ 优先使用 DirectComposition，配合 `WS_EX_NOREDIRECTIONBITMAP` 和 `CreateSwapChainForComposition`。
2. Windows 7 优先进入 `Win7Dwm`：`DwmEnableBlurBehindWindow` + HWND `DXGI_SWAP_EFFECT_SEQUENTIAL` 单缓冲交换链。
3. DWM 路径不可用或运行期失败时进入 `UlwDirtyRect`：D3D11 双 staging 纹理异步读回，逐行写入 DIB，再调用 `UpdateLayeredWindowIndirect`，只提交脏区。
4. 不透明白板另有独立路线：Windows 10+ 使用 HWND flip swap chain，Windows 7 使用 Sequential swap chain。
5. 创建窗口前先动态探测 DComp API 是否存在；不存在时不设置 `WS_EX_NOREDIRECTIONBITMAP`。

结论：

- Windows 7 不需要因为缺少 DComp 和 WinRT InkPresenter 就整体回退 WPF。
- 需要区分“透明批注呈现”和“不透明白板呈现”。
- Windows 7 的原生窗口应先走 DWM 透明合成，失败再走 ULW 脏区回读。
- WPF 只应作为所有原生路径都失败后的最后保险。

Inkeys 没有视频展台和 WinRT InkPresenter，因此摄像头与 WinRT 湿墨迹仍需本项目管理。

## 3. 当前代码问题分析

### 3.1 可以保留的基础

- `vendor/WPFMediaKit` 的 VMR9 共享纹理输出能力。
- `Helpers/BoothCameraPresentation.cs` 中 WPF/Direct3D11 后端抽象和失败回退思路。
- `MainWindow_cs/MW_BoothCameraPresentation.cs` 中摄像头生命周期、实时抓帧 fallback 和照片页可见性切换。
- `MW_GpuInk.cs` 中“视频展台实时湿墨迹固定走 WPF/WinRT”的策略。

### 3.2 必须重构或移除的过渡实现

- 摄像头视觉不能再挂在 `GpuInkDCompPresenter` 的主窗口 DComp 根上。
- 删除 `ScreenChromeWindow` 的 `BoothInkWetOverlayLayer`。
- 删除为 D3D11 摄像头临时搬迁 `RealtimeInkLayer` 和 `MultithreadedInkLayer` 的逻辑。
- 删除验证“WPF 湿墨迹搬入 ScreenChromeWindow”的测试，替换为统一合成宿主测试。
- 摄像头共享处理应改用双缓冲或帧序号保护，避免 VMR9 写入下一帧时覆盖仍在被 D3D11 读取的纹理。
- 优先复用仓库已有预编译 CSO 着色器流程，避免仅为摄像头缩放长期保留运行时 `Vortice.D3DCompiler` 依赖。

### 3.3 已有修复不得回退

- `FinalizeBoothPreviewBeforeToolChange()` 及其在 `UpdateCurrentToolMode()` 中的调用必须保留；切换展台漫游/手势工具前仍需提交预览并清理 DComp 预览矩阵。
- `6970c2bb` 中的 RawInput Per-Monitor-V2 DPI 修复、展台手势稳定性和高 DPI 坐标修复不得回退。
- `1b83c4f5` 中的展台湿墨迹、白板工具栏高光和选择交互修复不得回退。

## 4. 目标窗口结构

```text
NativeCompositionWindow（纯 Win32/D3D11，下层）
├─ 背景 / 透明背景
├─ 视频展台实时摄像头
├─ D3D11 干墨迹
└─ WinRT InkPresenter 湿墨迹（Windows 8+）

WPF OverlayWindow（透明，上层）
├─ InkCanvas（数据与输入）
├─ RawInput WPF 湿墨迹
├─ 选择框、橡皮预览等交互反馈
└─ 白板与视频展台工具栏
```

层叠顺序：

1. 原生窗口背景；
2. 视频展台摄像头；
3. D3D11 干墨迹；
4. WinRT 湿墨迹；
5. WPF RawInput 湿墨迹；
6. WPF 工具栏与交互控件。

RawInput 湿墨迹与 WinRT 湿墨迹互斥，不会同时处于绘制态。

## 5. 原生呈现后端

统一接口建议拆成“窗口生命周期”“呈现后端”“视觉层”三部分，避免把窗口、设备和墨迹逻辑耦合。

### 5.1 DirectComposition（Windows 8+）

- 使用共享 D3D11 设备创建 DComp 设备和根视觉。
- 窗口使用 `WS_EX_NOREDIRECTIONBITMAP`。
- 子视觉顺序固定为：背景、摄像头、干墨迹、WinRT 湿墨迹。
- 摄像头和干墨迹使用同一设备/根视觉，避免跨窗口 Z 序同步。
- WinRT `IInkPresenterDesktop.SetRootVisual` 使用同一 DComp 设备和一个独立子视觉。

### 5.2 Win7 DWM 透明（Windows 7）

- 创建普通原生 HWND，不设置 `WS_EX_NOREDIRECTIONBITMAP`。
- 使用 `DwmEnableBlurBehindWindow` 启用透明合成。
- 使用 HWND `DXGI_SWAP_EFFECT_SEQUENTIAL` 单缓冲交换链。
- 不透明白板使用同一原生窗口的不透明输出；透明批注使用透明输出。
- 该路径不需要 DirectComposition，也不需要 WinRT InkPresenter。

### 5.3 ULW 脏区回退（Windows 7 / DWM 失败）

- 窗口改为 `WS_EX_LAYERED`。
- D3D11 输出到 staging 纹理，逐脏区读回并写入 DIB。
- 调用 `UpdateLayeredWindowIndirect`，支持脏区更新、全帧恢复和双 staging 背压。
- 不能逐帧整屏回读；仅处理脏区，并在空闲前完成最后一批提交。
- 若 DWM、ULW 和交换链全部失败，才允许回退当前 WPF 呈现路径。

## 6. 输入与命中测试

- RawInput 模式：上层 WPF 窗口接收画布输入，RawInput 栈继续处理笔、鼠标和触摸。
- WinRT 模式：WPF 画布区域返回 `HTTRANSPARENT`，指针落到下层原生窗口，由 WinRT InkPresenter 接收；工具栏区域仍返回 `HTCLIENT`。
- 桌面/PPT 透明批注模式：原生呈现层和 WPF 工具栏之外区域必须穿透到桌面或 PPT。
- 光标模式下的动态穿透仍走现有光标感知策略，禁止重新引入整窗长期 `WS_EX_TRANSPARENT` 导致的第一次点击丢失。
- 坐标转换只允许在输入边界做一次；高 DPI 下不得同时按 DIP 和物理像素缩放。

## 7. 摄像头与采集

- 继续使用 DirectShow/KS 采集，不切换到 Media Foundation。
- VMR9 allocator 输出的共享纹理使用双缓冲或帧序号交接，避免读写竞态。
- 原生 D3D11 着色器负责摄像头画面的缩放、镜像、旋转和展台漫游变换。
- 照片拍摄、纸张检测、亮度检测从统一合成宿主读取最新源帧。
- 插件摄像头如果仍通过托管帧回调推流，可继续使用 WPF 摄像头后端；先保持开关和回退路径独立。
- 摄像头后端与呈现后端分离：后续设置只切换“WPF 显示 / D3D11 显示”，不更换采集实现。

## 8. 背景与工具栏归属

- 正常白板背景由原生窗口绘制：纯色、点阵/网格、图片背景和锁定页面。
- 外部批注/PPT 模式使用透明背景，由原生透明呈现路径透出下层窗口。
- 复杂 WPF 背景可先离屏栅格化为位图并上传为纹理；背景变化频率低，可缓存。
- 工具栏保留在 WPF 侧，暂时保留现有浮动工具栏和侧边栏窗口，避免一次重构同时改动触摸首击命中机制。
- `ScreenChromeWindow` 继续负责 PPT 翻页条、通知、选择浮动控件等 WPF 覆盖内容，但不再承载湿墨迹图层。

## 9. 实施阶段

### 阶段 0：冻结边界与清理

- 删除 `BoothInkWetOverlayLayer` 和湿墨迹跨窗口搬迁。
- 从 `GpuInkDCompPresenter` 拆出摄像头层。
- 保留现有 WPF 摄像头路径作为临时基线，保证每一步可运行。
- 明确 DComp、Win7DWM、ULW、WPF 四级回退策略和诊断日志。

### 阶段 1：原生窗口与呈现后端

- 新建不依赖 WPF 的 `NativeCompositionWindow`。
- 实现 DComp、Win7DWM、ULW 三个 presenter。
- 完成窗口边界、DPI、显示器变化、最小化、关闭和 Z 序同步。
- 先用纯色背景与测试纹理验证透明/不透明输出。

### 阶段 2：干墨迹接入

- 将 `GpuInkD3D11Engine` 的最终输出接到统一呈现宿主。
- DComp 下使用共享根视觉；Win7DWM 下绘制到 HWND swap chain；ULW 下绘制后按脏区提交。
- 保持 D3DImage/WriteableBitmap 为故障回退，不作为 Win7 默认路径。

### 阶段 3：摄像头接入

- 双缓冲共享纹理接入 VMR9 allocator。
- 原生 D3D11 完成摄像头缩放、镜像、旋转与展台漫游。
- 接入实时抓帧、拍照、纸张检测和亮度检测。
- WPF 摄像头后端与新 D3D11 后端可通过单一设置点切换。

### 阶段 4：WinRT 湿墨迹与 WPF 输入

- Windows 8+ 把 WinRT InkPresenter 根视觉挂到统一 DComp 根视觉的湿墨迹层。
- 调整命中测试：WinRT 模式画布穿透到原生窗口，工具栏仍由 WPF 命中。
- RawInput 湿墨迹继续留在 WPF 上层，不迁移到 D3D11。
- 删除旧独立 `WetInkOverlayWindow` 顶层窗口路径或将其降为兼容封装。

### 阶段 5：背景和展台交互

- 背景 provider 接入原生合成窗口。
- 展台旋转、镜像、缩放、平移、照片预览、返回白板恢复全部走统一层。
- 保持展台漫游强制移动和缩放、禁用旋转；保留概览图和手势菜单行为。
- 工具栏保持在 WPF；确认 250% DPI 下湿墨迹与干墨迹位置一致。

## 10. 验证矩阵

### 呈现路径

- Windows 8/10/11：DComp 正常路径。
- Windows 8/10/11：强制关闭 DComp，验证 WPF 回退。
- Windows 7 SP1 + KB2670838：Win7DWM 透明路径。
- Windows 7：禁用 DWM，验证 ULW 脏区路径。
- Windows 7：交换链和 ULW 均失败，验证 WPF 最终回退。
- 运行期设备丢失、DWM 重启、全屏切换、Alt+Tab、最小化恢复。

### 输入与布局

- RawInput、WPF 原生输入、WinRT InkPresenter 三种路径。
- 鼠标、触摸、屏幕笔、数位板、绝对坐标鼠标。
- 100%、150%、250% DPI；多显示器不同 DPI；跨屏移动。
- WinRT 模式画布穿透、工具栏首击命中、弹出菜单不被遮挡。
- 桌面批注与 PPT 批注透明穿透。

### 视频展台回归

- 摄像头正常显示位于干墨迹下方；湿墨迹位于所有墨迹最上方。
- 实拍、旋转、镜像、缩放、平移、漫游惯性和双指手势。
- 湿墨迹、干墨迹、照片页切换、退出白板、桌面模式恢复。
- 拍照、纸张检测、亮度检测、插件摄像头回退。
- 工具栏拖动、右侧吸附、隐藏/显示与阴影状态。

### 自动化与性能

- 单元测试覆盖四级呈现决策、共享纹理双缓冲、命中测试和坐标换算。
- 运行 `--gpu-ink-only`、`--gesture-only`、`--roaming-only`。
- DComp 路径不出现摄像头 CPU 回读。
- 测量摄像头采集到上屏延迟、展台湿墨迹延迟和 GPU 占用。
- ULW 仅提交脏区，不在每帧整屏 `Map`。

## 11. 提交策略

- 不把 `ScreenChromeWindow` 湿墨迹搬迁作为最终方案提交。
- 每个阶段保证可构建、可回退，测试失败不进入提交。
- 先完成原生呈现与摄像头接入，再删除临时的 WPF 摄像头过渡层。
- 最终提交只包含视频展台合成、摄像头、湿墨迹分层和对应测试；不混入无关 UI 修改。
- 本地提交，不推送；提交信息使用英文作用域前缀，例如：
  - `refactor(booth): add native composition presentation host`
  - `feat(booth): render camera below dry ink in native host`
  - `fix(booth): keep wet ink on WPF and WinRT layers`
