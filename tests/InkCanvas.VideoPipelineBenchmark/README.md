# InkCanvas Video Pipeline Benchmark

独立控制台基准，用于比较 `DirectShow` 采集、`D3D11` 上传、颜色转换和
`DirectComposition/HWND` 呈现路径。它不依赖主程序或 WPF，可拷贝到其他机器单独运行。

## 运行

在 `InkCanvas.VideoPipelineBenchmark.exe` 所在目录执行：

```powershell
.\InkCanvas.VideoPipelineBenchmark.exe
```

无参数时默认运行完整套件，并遍历所有非虚拟摄像头。也可只指定一枚摄像头：

```powershell
.\InkCanvas.VideoPipelineBenchmark.exe --camera "USB Video Device"
```

只查看显卡、硬件 MJPEG 和摄像头能力：

```powershell
.\InkCanvas.VideoPipelineBenchmark.exe --mode probe
```

指定 4K60 目标运行：

```powershell
.\InkCanvas.VideoPipelineBenchmark.exe --mode full --camera "Iriun Webcam" --width 3840 --height 2160 --fps 60 --seconds 2
```

## 输出

结果同时打印到控制台，并写入 exe 旁边的
`benchmark-results\VideoPipeline_<机器名>_<时间>.txt`。请回传该文本文件。

完整套件包含：

1. `D3D11` 适配器、Feature Level、解码 profile 和 VideoProcessor 能力；
2. Media Foundation 硬件 MJPEG 解码 MFT、`D3D11Aware` 及实际
   `MFT_MESSAGE_SET_D3D_MANAGER` 握手结果；
3. 所有 DirectShow 摄像头格式枚举（含上下翻转标记）；
4. 真实采集回调矩阵：`SampleCB` 无拷贝、`SampleCB` 环形拷贝、
   `BufferCB` 内部拷贝 + 环形拷贝，统计帧率、间隔抖动、回调和带宽；
5. 合成 4K60 呈现矩阵：BGRA 双拷贝、BGRA 单次上传、YUY2 SM4 直绘、
   环形缓冲、后台线程、`UpdateSubresource`、`VideoProcessorBlt`；
6. Win8+ 分别测试 DComp 与 HWND，Win7 自动只测 HWND，并额外强制
   Feature Level 10.0 复测老 Intel/ATI 路径。

运行前请关闭 OBS、DroidCam 等可能占用摄像头的程序。
