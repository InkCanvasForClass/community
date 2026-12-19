# WinRT Ink 书写与窗口穿透测试

此独立 WPF 程序使用 ICC-CE 的真实 WinRT `InkPresenter`、DirectComposition 原生覆盖层、指针门控和转发器。它不启动 ICC-CE，也不读写 ICC-CE 的用户配置。需要 Windows 10 2004（19041）或更新版本及 .NET 10 SDK。

在仓库根目录执行：

```powershell
dotnet run --project tests/InkCanvas.WinRTInk.Tests/InkCanvas.WinRTInk.Tests.csproj -c Debug -p:Platform=x64
```

## 交互检查

默认显示一个独立、不会抢焦点的浮动栏探针窗口，位于墨迹覆盖层上方。要测试「鼠标进入 WinRT 墨迹后，触摸能否点击浮动栏」，先把鼠标从顶部模式栏移进书写区，不按键，用手指点「浮动栏探针」；再用鼠标写一笔、抬起，保持指针在书写区，用手指再点一次。每次都应只有「浮动栏点击」加一；接着应还能正常书写。

| 操作 | 预期结果 |
| --- | --- |
| 在「书写 + 局部穿透」模式，用鼠标在左侧连写三笔 | 落笔时出现湿墨；抬笔后墨迹保留并与落点对齐；干墨笔画数增加三，按钮点击数不变。 |
| 仍在书写模式，点按左侧按钮，再点按右侧按钮 | 左侧按钮被覆盖，点击数不变；右侧按钮实际收到一次点击，右侧不出墨。 |
| **鼠标先在左侧写一笔 → 用手指点右侧按钮 → 再写一笔** | 右侧按钮点击数增加一，后续笔画仍能正常书写并转成干墨。对触笔重复此序列。 |
| 选择「整区穿透」，分别点两个按钮 | 覆盖层保持启用，但不出墨；两个按钮的实际点击数各增加一。已有干墨保留。 |
| 选择「隐藏覆盖层（对照）」，点两个按钮 | 均可原生点击，干墨和转发尝试数都不变。 |
| 移动、缩放、最小化后恢复窗口，再回到书写模式 | 恢复后的覆盖区与 WPF 区域对齐；如果设备有不同 DPI 的屏幕，可拖到另一屏重复检查。 |

底层和浮动栏点击数都来自实际的 WPF `Click` 事件。系统直接把输入交给目标窗口时，转发尝试数可以不变；转发计数增加不等于目标收到点击。原生墨迹覆盖层、底层 WPF 窗口和浮动栏探针各有独立的 HWND，同属测试进程 UI 线程。这不验证跨进程应用穿透，也不替代正式浮动栏和真实触屏设备的验收。

测试日志位于测试程序输出目录下的 `TestData/Logs/`。

## 桌面回归测试

在交互式 Windows 桌面，从仓库根目录运行：

```powershell
dotnet build tests/InkCanvas.WinRTInk.Tests/InkCanvas.WinRTInk.Tests.csproj -c Debug -p:Platform=x64
powershell.exe -NoProfile -File .\tests\InkCanvas.WinRTInk.Tests\Test-FloatingBarPassthrough.ps1
```

脚本只在测试窗口处于前台且落点属于测试进程时发送合成鼠标和触摸输入。运行期间请勿操作鼠标或切换窗口。脚本验证鼠标仅移入画布、写完一笔后点浮动栏、点完继续书写，以及覆盖层的局部和整区穿透；以真实收到的点击数和干墨数判定是否通过，不以发送过转发消息判定。

## 自动冒烟测试

```powershell
dotnet run --project tests/InkCanvas.WinRTInk.Tests/InkCanvas.WinRTInk.Tests.csproj -c Debug -p:Platform=x64 -- --smoke
```

冒烟测试创建实际窗口与系统 InkPresenter，检查覆盖层位置、三种模式下的原生命中结果或 DWM 隐藏状态、浮动栏本体及透明边缘的命中，以及关闭后两个原生句柄都被销毁。不移动鼠标、不注入任何输入；实际书写和按钮点击请在交互窗口中检查。
