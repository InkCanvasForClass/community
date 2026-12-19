# PPT 模块回归测试

## 自动回归（不需要 PowerPoint 或 WPS）

在仓库根目录执行。`net6` 分支使用 Windows、.NET 10 SDK 和 **x64 .NET 6 Desktop Runtime**。测试不启动 ICC 主窗口、演示软件，不注册加载项；命名管道和测试目录均与正式应用隔离。

```powershell
dotnet test tests/InkCanvas.PPT.Tests/InkCanvas.PPT.Tests.csproj -c Debug -p:Platform=x64 --filter 'Category!=Office'
dotnet run --project tests/InkCanvas.Calibration.Tests/InkCanvas.Calibration.Tests.csproj -c Debug -p:Platform=x64 -- --ppt-only
```

| 边界 | 回归内容 |
| --- | --- |
| VSTO ↔ ICC 管道 | 两端 UTF-8 分帧兼容，分段读和连续帧，截断及长度上限；请求 ID 匹配、乱序响应、错误、超时、迟到响应和连接终止 |
| `IPPTLinkManager` | COM、ROT、Agent 未连接时的安全返回值；Agent 首次接入已在放映的文稿、事件和状态推送去重、断线清空/重连、翻页命令、视频区域数据 |
| 墨迹与预览 | WPF 墨迹按页写入/还原和清空，同名文稿标识隔离；PNG 缓存命中、版本/尺寸变化、取消、缺页和损坏修复，清理不删除墨迹或 `Position` |
| 界面与放映退出 | 四种方向的翻页栏、页码显示、预览当前页及展开/收拢；在独立的既有回归中验证 COM 放映结束使用托管快照，以及退出请求不阻塞调用线程 |

[PR Check](../../.github/workflows/prcheck.yml) 在 Windows 上单独运行上述两条命令一次，不安装 Office 或 VSTO，也不修改发布产物。

## Microsoft PowerPoint 实机冒烟

需要已完成首次启动并可正常编辑的桌面版 PowerPoint，以及独立的交互式 Windows 桌面。先正常关闭 PowerPoint、WPS 演示和 ICC；测试发现它们正在运行时会拒绝继续。测试只创建、保存及关闭自己的三页文稿，临时文件、墨迹和日志均位于测试输出下的独立目录。不要在执行过程中手动打开其他演示文稿。

```powershell
$env:ICC_PPT_OFFICE_SMOKE = '1'
try {
    dotnet test tests/InkCanvas.PPT.Tests/InkCanvas.PPT.Tests.csproj -c Debug -p:Platform=x64 --filter 'Category=Office' --blame-hang-timeout 120s --blame-hang-dump-type none
} finally {
    Remove-Item Env:ICC_PPT_OFFICE_SMOKE
}
```

检查 COM、ROT 启动放映、跳到指定页、上一页/下一页、结束放映，以及真实缩略图导出；使用真实演示文稿验证 `.icstk` 和 `Position` 的保存、恢复与已清空墨迹不复现。失败时测试会输出隔离目录内的最近日志。此测试不启动 ICC 主窗口，不验证 WPS，也不安装或启用 VSTO。

## 主窗口与真机兼容性验收

只使用测试文稿和独立的自动保存目录。建议创建两份**同名、不同目录**的五页 PPTX，各页放明显不同的标记；设置一页隐藏、一页带进入动画、一页有自动换片时间，并在不同页面插入本地视频和仅音频元素。WPS 使用可在其版本上正常放映的副本。先记录 Windows 版本、Office/WPS 版本和位数、ICC 构建、测试模式、DPI 与显示器布局；每项填 `通过/失败/未运行/不适用`，失败时附步骤和对应日志。

在 ICC 的「PPT 设置」启用联动，分别切换 **PPT COM 架构、ROT 架构、VSTO Agent 架构**。WPS 在 COM/ROT 下打开「WPS 支持」并独占测试（不同时运行 PowerPoint）；WPS 不加载 PowerPoint VSTO。Agent 需安装 VSTO Runtime、让 ICC 选用带加载项的构建，并在测试账户的 PowerPoint COM 加载项中确认 **ICC PowerPoint Agent** 已加载。不要关闭 Office 全局安全保护来运行测试。

| 编号 | 环境 | 操作 | 预期 |
| --- | --- | --- | --- |
| PPT-01 | PowerPoint 三模式；WPS COM/ROT | 分别先开 ICC、先开演示软件；第二轮直接从第 3 页放映后再启动联动 | 正确进入批注/放映布局，页码从当前页开始，不必先翻页才能同步 |
| PPT-02 | 同上 | 用 ICC 上下页、长按翻页、触摸按钮；再用演示软件键盘翻页 | 页码同步，同一次输入不跳两页，首尾页无越界，墨迹未串页 |
| PPT-03 | PowerPoint COM/ROT | 开关「跳过动画」后分别在带逐步动画的页点击上一页/下一页 | 开启后直接翻至目标页，关闭后遵循演示软件的动画步骤 |
| PPT-04 | PowerPoint 三模式；WPS COM/ROT | 用 ICC 结束按钮、Esc、关闭测试文稿分别结束；重开并重复放映 | 响应不中断，导航条/快捷面板/时间胶囊适时隐藏，浮动栏恢复且不留旧页状态 |
| PPT-05 | PowerPoint 三模式；WPS COM/ROT | 放映前启用墨迹自动保存与上次页码提示；在两页画不同图形并清空其中一页，退出后重开；再放映同名副本 | 墨迹和上次页码仅在原文稿恢复；清空页不复现，副本不读取原笔迹 |
| PPT-06 | COM/ROT；PowerPoint Agent 对照 | 点击页码，切换原生与增强预览；预览中点选任意页，切换文稿，快速关闭再打开 | PowerPoint 原生网格可用时正常跳页；COM/ROT 增强预览使用正确的缩略图并随页码更新。WPS 用增强预览，不要求原生网格。Agent 不导出增强缩略图，应回退到 PowerPoint 原生导航 |
| PPT-07 | COM/ROT | 开启预览磁盘缓存，保存后重复打开同一文稿；修改并保存后再次打开 | 未修改的文稿可复用缓存；保存新版本后不显示旧预览；清理缓存不影响墨迹和 `Position` |
| PPT-08 | PowerPoint 三模式；WPS COM/ROT 兼容性 | 启用隐藏页/自动播放提示，分别选择保留与更改；只操作测试文稿 | 被检测到的设置有明确提示，取消不修改文稿；确认后隐藏页/定时行为与所选操作一致 |
| PPT-09 | PowerPoint 三模式 | 放映时关闭并重开测试文稿，重启演示软件；退出放映后切换联动架构再放映 | 断开时不保留旧文稿页码；新连接不重复触发已结束的会话；Agent 接入时确认新版加载项确实已加载 |
| PPT-10 | PowerPoint 智慧模式 | 对照视频页、音频页及普通图形；鼠标进出视频，操作播放/暂停，再返回空白区书写 | 仅目标视频区域让出输入，播放控件可用；离开后恢复批注，音频/图形不误判。再用副屏和不同 DPI 检查视频区域位置 |
| PPT-11 | 各受支持模式，触摸/双屏 | 在 100% 与至少一种缩放比例下检查四处导航条，试一次非主屏放映、收纳与退出 | 页面/位置与放映屏一致；点按不穿透控件，放映退出后浮动栏回到预期位置 |
| PPT-12 | 装载测试插件的 ICC | 通过 `IPowerPointService` 记录 `SlideshowStarted`、`SlideChanged`、`SlideshowEnded`；亦可验证内置放映触发器 | 每次生命周期正确通知，翻页携带当前页而非上一页；断开后查询不崩溃，Agent 的路径/缩略图能力不按 COM/ROT 的能力验收 |

独立构建命令与 VSTO 构建顺序见[编译规范](../../rules/build.md)。
