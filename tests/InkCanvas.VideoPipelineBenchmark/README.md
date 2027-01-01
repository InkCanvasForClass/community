# InkCanvas Video Pipeline Benchmark

独立控制台基准，用于比较 `DirectShow` 采集、`D3D11` 上传、颜色转换和
`DirectComposition/HWND` 呈现路径。它不依赖主程序或 WPF，可拷贝到其他机器单独运行。

## 运行

在 `InkCanvas.VideoPipelineBenchmark.exe` 所在目录执行：

```powershell
.\InkCanvas.VideoPipelineBenchmark.exe
```

无参数时默认运行完整套件，并遍历全部 DirectShow 视频设备。也可只指定一枚摄像头：

```powershell
.\InkCanvas.VideoPipelineBenchmark.exe --camera "USB Video Device"
```

完整套件只选中一枚摄像头时，后面的 D3D11 合成呈现矩阵会自动采用这枚
摄像头枚举出的**最高分辨率档位，以及该分辨率下的最高帧率**作为目标。
例如 `ZHC Camera ZT` 的 `3264×2448` 会按驱动暴露的帧间隔范围识别到
`15 fps`，呈现矩阵随后直接跑 `3264×2448@15`，不再固定跑 4K60。

测展台摄像头（远程、镜头被遮挡时也建议带上 `--manual-exposure`）：

```powershell
.\InkCanvas.VideoPipelineBenchmark.exe --mode full --camera "ZHC Camera ZT" --manual-exposure
```

只查看显卡、硬件 MJPEG 和摄像头能力：

```powershell
.\InkCanvas.VideoPipelineBenchmark.exe --mode probe
```

仍想显式指定 4K60 或其他目标时，传入 `--width/--height/--fps`：

```powershell
.\InkCanvas.VideoPipelineBenchmark.exe --mode full --camera "Iriun Webcam" --width 3840 --height 2160 --fps 60 --seconds 2
```

只穷举摄像头各模式，不跑后面的合成 GPU 矩阵：

```powershell
.\InkCanvas.VideoPipelineBenchmark.exe --mode full --camera-only
```

摄像头被遮挡、镜头全黑或远程无人值守时，自动曝光可能把帧率压到 5 fps 左右。
可强制最短手动曝光后再测，程序会在每个模式结束后恢复摄像头原曝光：

```powershell
.\InkCanvas.VideoPipelineBenchmark.exe --mode full --camera-only --manual-exposure
```

完整套件的呈现矩阵默认使用 `core` 变体组合；需要把全部 11 个
`Map/UpdateSubresource`、直传/环形/后台线程、SM4/VideoProcessor 组合都跑一遍：

```powershell
.\InkCanvas.VideoPipelineBenchmark.exe --mode full --camera "ZHC Camera ZT" --variant all --manual-exposure
```

## 输出

结果同时打印到控制台，并写入 exe 旁边的
`benchmark-results\VideoPipeline_<机器名>_<时间>.txt`。请回传该文本文件。

完整套件包含：

1. `D3D11` 适配器、Feature Level、解码 profile 和 VideoProcessor 能力；
2. Media Foundation 硬件 MJPEG 解码 MFT、`D3D11Aware` 及实际
   `MFT_MESSAGE_SET_D3D_MANAGER` 握手结果；
3. 所有 DirectShow 摄像头格式枚举（含上下翻转标记）；
   同时读取 `VideoStreamConfigCaps.MinFrameInterval/MaxFrameInterval`
   的范围端点，避免驱动只把高帧率放在连续范围里时漏掉 15/30/60 fps 档位；
4. 真实采集回调矩阵：`SampleCB` 无拷贝、`SampleCB` 环形拷贝、
   `BufferCB` 内部拷贝 + 环形拷贝，统计帧率、间隔抖动、回调和带宽；
   完整套件会对每枚摄像头枚举出的每个“像素格式 + 分辨率 + 帧率”
   组合实际启动采集，再对该摄像头负载最重的模式做拷贝对比；
5. 合成呈现矩阵：BGRA 双拷贝、BGRA 单次上传、YUY2 SM4 直绘、
   环形缓冲、后台线程、`UpdateSubresource`、`VideoProcessorBlt`。
   仅选一枚摄像头时自动采用其最高分辨率档位及对应最高帧率（如
   `3264×2448@15`）；多摄像头或未指定时的默认值为 4K60，可显式覆盖；
6. Win8+ 分别测试 DComp 与 HWND，Win7 自动只测 HWND，并额外强制
   Feature Level 10.0 复测老 Intel/ATI 路径。

运行前请关闭 OBS、DroidCam 等可能占用摄像头的程序。
