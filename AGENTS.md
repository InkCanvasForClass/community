# AGENTS.md

本文件是 Codex 和其他代码代理在本仓库工作的默认入口。

开始任务时先完整读取本文件。若用户指定了 `docs/handover-*.md` 或其他交接文档，也先完整读取该文档，再只打开与本次问题直接相关的源码和测试，不要默认扫描整个仓库，也不要顺手做无关重构。

发版、打标签、修改 `update-policy`、补充 Release 资产或排查更新通道时，先完整读取 `rules/skills/inkcanvas-release/SKILL.md`；面向人的操作步骤见 `docs/release-runbook.md`。

## 项目定位

- InkCanvasForClass Community Edition，Windows 桌面批注、白板和 PPT 联动应用。
- 主技术栈：.NET 10、WPF、C# 12、Vortice Direct3D 11、D3D9Ex/D3DImage 互操作、CsWin32、RawInput。
- 主项目目标框架：`net10.0-windows10.0.19041.0`。
- 当前开发分支和提交基线以 `git branch --show-current`、`git status`、`git log -5 --oneline` 为准，不要在本文档里依赖过期分支名。

## 主要项目

| 路径 | 作用 |
| --- | --- |
| `Ink Canvas/InkCanvasForClass.csproj` | 主 WPF 应用，输出 `InkCanvasForClass` |
| `Ink Canvas/MainWindow.xaml(.cs)` | 主窗口和主要可视化树 |
| `Ink Canvas/MainWindow_cs/MW_*.cs` | 主窗口按功能拆分的 partial 类 |
| `Ink Canvas/Ink/Gpu/` | D3D11 GPU 墨迹渲染、预览合成、D3DImage 呈现和诊断 |
| `Ink Canvas/UInk/` | UInk 1.0 读写、历史回放、媒体与背景数据 |
| `Ink Canvas/Resources/Settings.cs` | 配置模型 |
| `Ink Canvas/Windows/SettingsViews/` | 设置页面 |
| `InkCanvas.Controls/` | 通用 WPF 控件、工具栏按钮和弹窗 |
| `tests/InkCanvas.Calibration.Tests/` | 主要离线回归、GPU、手势、漫游、UInk、设置测试 |
| `docs/` | 专题交接和重构说明 |
| `rules/` | 既有工程规范；修改构建、工具栏、设置页前先读相关文件 |

`*_wpftmp.csproj`、`bin/`、`obj/`、`Logs/`、`TestResults/` 都是构建或运行产物，不要当源码修改。

## 构建

仓库根目录执行，优先复用已有还原结果：

```powershell
dotnet build "Ink Canvas.sln" -c Debug -p:Platform=x64 --no-restore
```

只改主应用时：

```powershell
dotnet build "Ink Canvas/InkCanvasForClass.csproj" -c Debug --no-restore
```

构建回归测试：

```powershell
dotnet build "tests/InkCanvas.Calibration.Tests/InkCanvas.Calibration.Tests.csproj" -c Release --no-restore
```

现有常见警告：

- `AnnouncementService.cs` 的 `CS0414`
- 测试项目中的 `SYSLIB0050`（`FormatterServices` 已过时）

不要把既有警告当成新引入的回归。若出现文件被占用，确认是否还有正在运行的旧 `InkCanvasForClass.exe` 或 helper 进程；不要未经用户要求强杀无关进程。

## 测试

构建后直接运行测试可执行文件：

```powershell
$env:INKCANVAS_GPU_INK_PRESENT = 'd3dimage'
& "tests/InkCanvas.Calibration.Tests/bin/Release/net10.0-windows10.0.19041.0/InkCanvas.Calibration.Tests.exe"
```

常用筛选参数：

| 参数 | 范围 |
| --- | --- |
| `--gpu-ink-only` | SM5.0、SM4.0、SM4.0 Typed Buffer 三套 GPU 墨迹路径 |
| `--gesture-only` | 画布手势、RawInput、触摸输入和提交历史 |
| `--roaming-only` | 白板漫游、滚轮导航、UInk 大缩放和预览结算 |
| `--uink-benchmark` | 真实 UInk 性能基准 |
| `--uink-memory` | 打开、清空、压缩后的工作集/私有内存审计 |
| `--motion-only` | 弹窗曲线、弹簧和工具栏运动数学 |
| `--cache-only` | Ink 资源缓存 |
| `--ppt-only` | PPT 桥接相关回归 |
| `--blank-one-stroke` | 单笔画漫游性能 |
| `--uink-selection` | UInk 选中墨迹变换性能 |

测试程序会在随机 `test-data/` 目录创建临时配置和日志，结束后删除。真实 UInk 测试优先使用环境变量 `INKCANVAS_UINK_SAMPLE`，未设置时尝试：

`C:\Users\Admin\Downloads\132600507_25454c3f.uink`

GPU 测试会主动覆盖三条路径，不只测试当前机器默认能力：

- Feature Level 11.x + SM5.0
- Feature Level 10.0 + SM4.0 StructuredBuffer
- Feature Level 10.0 + SM4.0 Typed Buffer

## HLSL 着色器

源码和字节码位于 `Ink Canvas/Ink/Gpu/Shaders/`：

- `GpuInkVertexShader.hlsl`
- `GpuInkPixelShader.hlsl`
- `GpuInkCommon.hlsli`
- 5 个已嵌入项目的 `.cso`

本机通常安装了 Windows SDK 的 `fxc.exe` 和 `dxc.exe`，但不一定在 PATH。优先使用最新 SDK 的 x64 工具，例如：

`C:\Program Files (x86)\Windows Kits\10\bin\10.0.26100.0\x64\fxc.exe`

编译目标是 `vs_5_0`、`vs_4_0`、`vs_4_0 /DUSE_TYPED_BUFFERS=1`、`ps_5_0`、`ps_4_0`。HLSL 文件头注释列出了完整命令和必须传入的 `VAL_*` 语义宏；不要省略 `/WX`。验证编译时先输出到 `%TEMP%`，确认哈希和预期后再决定是否更新仓库中的 `.cso`。

## 墨迹与 GPU 管线

核心文件：

| 文件 | 作用 |
| --- | --- |
| `Ink Canvas/Ink/Gpu/GpuInkCanvasHost.cs` | 挂载 D3D 引擎、同步 `InkCanvas.Strokes`、预览缓存和手势合成 |
| `Ink Canvas/Ink/Gpu/GpuInkD3D11Engine.cs` | 场景缓存、批量绘制、L2 离屏目标、D3DImage/WriteableBitmap 呈现 |
| `Ink Canvas/Ink/Gpu/GpuInkTypes.cs` | 常量缓冲、场景段、单笔画缓存结构 |
| `Ink Canvas/Ink/Gpu/D3D9ExInterop.cs` | D3D11 共享纹理到 D3D9Ex/D3DImage 的桥接 |
| `Ink Canvas/Ink/Gpu/GpuInkZoomDiagnostics.cs` | `[ZoomDiag]` 结构化诊断和限频 |
| `Ink Canvas/MainWindow_cs/MW_CanvasGestures.cs` | 延迟手势预览、模型提交、历史提交 |
| `Ink Canvas/MainWindow_cs/MW_TouchEvents.cs` | WPF 触摸/Manipulation 手势入口 |
| `Ink Canvas/MainWindow_cs/MW_RawInputStack.cs` | RawInput 触摸/书写/手势栈 |
| `Ink Canvas/MainWindow_cs/MW_Touchpad.cs` | 精确触控板和修饰键滚轮导航 |
| `Ink Canvas/MainWindow_cs/MW_BoardRoaming.cs` | 白板漫游、双指和鼠标平移缩放旋转 |
| `Ink Canvas/MainWindow_cs/MW_WinRTInk.cs` | WinRT 触摸手势路径 |

必须保持的关键约束：

1. `InkCanvas.Strokes` 是模型和高层 API 的唯一事实来源。GPU Host 只替换底层呈现路径，不能破坏命中测试、选择、历史、撤销和 UInk 读写。
2. 手势预览期间不要逐帧修改所有 `Stroke.StylusPoints`。预览只更新缓存位图或精确 GPU 预览矩阵，抬手时一次性提交模型和一条历史。
3. 一次手势中只能使用一种缓存图源。不要把“高清视口快照”和“整页预览位图”同时叠在一起，否则墨迹越出屏幕时会出现移动接缝、闪动和残影。
4. held preview 必须保留到精确 GPU 表面完成并可安全呈现，再一次性替换。不要在精确渲染前先清空预览。
5. 少量墨迹保持精确矢量 GPU 预览，不创建位图缓存；只有场景段数或笔画数达到密集阈值时才切换单图源位图预览。
6. 精确结算后必须丢弃旧的整页位图代次，并从当前精确输出刷新视口快照；后续需要整页位图时要从当前模型重新生成，不能继续放大最初的低分辨率缓存。
7. 精确渲染使用 LOD0；抽稀的预览 LOD 只在确实需要引擎预览时按需构建。
8. D3DImage 的 D3D11 写入、Event Query 和共享表面呈现必须按顺序完成。不要用短超时后直接展示尚未写完的表面。
9. D3D11 资源、shader resource view、staging texture 和共享表面都要成对释放；清空墨迹和历史后要释放 GPU 场景与离屏表面。
10. 滚轮导航映射固定为：普通滚轮上下平移，`Shift+滚轮` 左右平移，`Ctrl+滚轮` 围绕指针缩放，`Alt+滚轮` 围绕指针旋转。
11. 笔模式仍要服从手势菜单：多指书写和双指手势由当前手势配置决定，不能把两者互斥写死。
12. 后台设置、介质、背景样式在 UInk 保存/恢复后必须保持一致，不要只写 UI 状态而不写 UInk 模型。

## 输入、白板和 UI

- RawInput 在 Down 阶段做工具栏和弹层命中判定；一旦在画布起笔，后续 Move/Up 不应被工具栏区域截断。
- 被 UI 抑制的触点不计入活跃画布触点，不应误切 `CommittedInkLayer`。
- 双指手势期间，所有墨迹、图片、选中框和跟随工具栏必须使用同一坐标提交，抬手后不能回闪旧位置。
- 设置项、主题、OOBE 页面和新控件使用现有 HandyControls 与仓库内纯 WPF 结构，不要另起 UI 框架。
- 用户可见的新文案必须进入默认、`en-US`、`zh-ME` 资源，不要在 XAML 或 C# 中硬编码中文。

## 日志和排障

- 默认日志开启并按启动时间保存到程序目录的 `Logs/Log_<yyyy-MM-dd_HH-mm-ss>.txt`。
- 日志目录超过 5 MB 时会在定期检查中清理，复现问题后尽快读取最新文件。
- GPU/缩放统一前缀为 `[ZoomDiag]`，包含 `evt`、`t` 和 `phase`。
- 关键阶段：`board-wheel-input`、`gesture-deferred-update`、`host-preview-draw`、`host-settle-begin/end`、`engine-scene-build`、`engine-render`、`engine-present-wait`、`engine-capture`。
- 查找最新日志：

```powershell
Get-ChildItem "Ink Canvas/bin" -Recurse -Filter "Log_*.txt" |
  Sort-Object LastWriteTime -Descending |
  Select-Object -First 5 FullName, Length, LastWriteTime
```

相关环境变量：

- `INKCANVAS_GPU_INK_PRESENT=d3dimage|bitmap`
- `INKCANVAS_GPU_INK_TYPED_BUFFER=1`
- `INKCANVAS_GPU_INK_ALLOW_WARP=1`
- `INKCANVAS_UINK_SAMPLE=<uink 路径>`

## 工作方式

- 先读任务相关文件和现有测试，再修改；不要为了一个局部 bug 大范围重构。
- 搜索优先用 `rg` / `rg --files`。
- 手工修改使用 `apply_patch`，保留用户未提交的无关改动。
- 修复共享行为时补充或更新针对性回归测试，再跑相关专项；涉及共享墨迹/输入管线时跑完整 Calibration 测试。
- 验证通过后再提交；默认只提交，不推送。提交信息沿用仓库的 `fix(scope): ...`、`feat(scope): ...` 风格。
