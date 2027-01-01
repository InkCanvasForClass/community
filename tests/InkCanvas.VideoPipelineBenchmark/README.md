# InkCanvas Video Pipeline Benchmark

独立控制台基准，用于比较 `DirectShow` 采集、`D3D11` 上传、颜色转换和
`DirectComposition/HWND` 呈现路径。它不依赖主程序或 WPF，可拷贝到其他机器单独运行。

## 运行

直接双击 `InkCanvas.VideoPipelineBenchmark.exe` 即可，不需要任何启动参数。

默认启动就是完整全量套件：

1. `D3D11` 适配器、Feature Level、解码 profile 和 VideoProcessor 能力；
2. Media Foundation 硬件 MJPEG 解码 MFT、`D3D11Aware` 及实际
   `MFT_MESSAGE_SET_D3D_MANAGER` 握手结果；
3. 遍历全部 DirectShow 视频设备，枚举每枚摄像头的全部
   “像素格式 + 分辨率 + 帧率”，同时读取
   `VideoStreamConfigCaps.MinFrameInterval/MaxFrameInterval` 范围端点；
4. 对每枚摄像头的每一档实际启动采集，默认强制使用最短手动曝光
   （每档结束自动恢复摄像头原曝光）；每枚摄像头负载最重的档位额外测
   `SampleCB` 环形拷贝和 `BufferCB` 拷贝；
5. 采集统计同时给出：
   - `delivered`：从 `IMediaControl.Run()` 开始计算的总帧率，包含启动延迟；
   - `startup`：建图到第一帧到达的启动耗时；
   - `steady`：第一帧到最后一帧之间的稳态帧率；
   - 帧间隔 `p50/p95/p99`、回调耗时、拷贝带宽和丢帧 discontinuity；
6. 合成 GPU 呈现矩阵默认跑全部 11 种变体：
   `BGRX/YUY2`、`MapDynamic/UpdateSubresource`、直传/环形/后台线程、
   `SM4/VideoProcessor`；每种变体分别测 DComp、HWND 和 Feature Level 10.0 HWND；
7. 合成矩阵自动测试多个目标：
   - `3840×2160@60` 基线；
   - 每枚摄像头枚举出的最高分辨率档位及该分辨率下的最高帧率
     （例如 `ZHC Camera ZT` 的 `3264×2448@15`）；
   - 超过自动 4K 目标上限（单边大于 4096 或像素数大于 4K）的档位会跳过
     合成矩阵并在报告里标注，但该摄像头的所有采集模式仍会实际测试。

结果同时打印到控制台，并写入 exe 旁边的
`benchmark-results\VideoPipeline_<机器名>_<时间>.txt`。

## 可选参数

正常测试不需要传任何参数。以下参数只用于临时缩小范围或排查：

```powershell
# 只测指定摄像头（仍然跑该摄像头的全部模式和 GPU 矩阵）
.\InkCanvas.VideoPipelineBenchmark.exe --camera "ZHC Camera ZT"

# 只做能力探测
.\InkCanvas.VideoPipelineBenchmark.exe --mode probe

# 只跑摄像头采集，不跑后面的 GPU 矩阵
.\InkCanvas.VideoPipelineBenchmark.exe --mode full --camera-only

# 改回自动曝光（默认强制最短手动曝光）
.\InkCanvas.VideoPipelineBenchmark.exe --auto-exposure

# 显式指定单一 GPU 呈现目标，替代默认的 4K60 + 各摄像头最高档位
.\InkCanvas.VideoPipelineBenchmark.exe --mode full --width 3840 --height 2160 --fps 60

# 只跑 core 变体组合，缩短运行时间
.\InkCanvas.VideoPipelineBenchmark.exe --variant core
```

运行前请关闭可能占用摄像头的 OBS、DroidCam 等程序。若某枚虚拟摄像头
（如 OBS Virtual Camera）当时没有推流，它仍会被枚举和测试，但只会收到 0 到 1 帧，
报告中可直接忽略该设备。
