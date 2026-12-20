using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 用独立进程 InkCanvas.LiquidGlassMagHost 抓取"某窗口正下方"的桌面像素。
    ///
    /// 为什么走独立进程：WPF 主进程的 DirectComposition 树会干扰同进程创建的放大镜
    /// 控件的合成，导致 PrintWindow 读回纯黑（同进程 STA 线程方案也无效，实测）。
    /// 独立进程拥有自己的 DComp 上下文，DWM 能正常合成放大镜内容并回传像素。
    ///
    /// 协议（与 InkCanvas.LiquidGlassMagHost 对齐）：
    ///   请求：long excludeHwnd (8) + int left,top,w,h (16) = 24 字节
    ///   响应：int status(4) + int w(4) + int h(4) + int stride(4) + int bytesLen(4)
    ///         + byte[bytesLen] BGRA
    /// status: 0=OK, 1=失败, 2=永久不可用
    /// </summary>
    internal static class LiquidGlassMagnifier
    {
        private const string HostExeName = "InkCanvas.LiquidGlassMagHost.exe";
        private const string HostExe86Name = "InkCanvas.LiquidGlassMagHost.exe"; // 单一名称，路径区分 x86/x64
        private const int RequestBytes = 24;
        private const int ResponseHeaderBytes = 20;

        private static readonly object Sync = new object();
        private static readonly object CaptureSync = new object();
        private static bool _available = true;
        private static Process _host;
        private static Stream _stdin;
        private static Stream _stdout;
        private static int _hostPid;
        private static readonly byte[] _requestBuffer = new byte[RequestBytes];
        private static readonly byte[] _headerBuffer = new byte[ResponseHeaderBytes];
        private static byte[] _pixelBuffer;

        // 抓屏失败会反复走 MarkHostDead（在每次 CaptureRegion 失败时触发），
        // 子进程句柄异常若每次都记会瞬间写爆 5MB 日志上限，故做节流记录。
        private static int _diagExceptionCount;

        private static void LogCallbackException(string what, Exception ex)
        {
            var n = System.Threading.Interlocked.Increment(ref _diagExceptionCount);
            if (n == 1 || n % 100 == 0)
                LogHelper.WriteLogToFile($"[LiquidGlass] {what} 异常（累计 {n} 次）: {ex.Message}", LogHelper.LogType.Info);
        }

        internal static bool IsAvailable
        {
            get { lock (Sync) return _available; }
        }

        /// <summary>
        /// 抓取源矩形（桌面坐标，物理像素）下、排除 excludeHwnd 后的画面。
        /// 必须在 UI 线程调用。失败返回 null（调用方走 Hide/Show 回退）。
        /// </summary>
        internal static BitmapSource CaptureRegion(IntPtr excludeHwnd, int left, int top, int width, int height)
        {
            if (width <= 0 || height <= 0) return null;
            if (excludeHwnd == IntPtr.Zero) return null;

            lock (Sync)
            {
                if (!_available) return null;
            }

            try
            {
                if (!EnsureHost()) return null;

                lock (CaptureSync)
                {
                    BitConverter.GetBytes(excludeHwnd.ToInt64()).CopyTo(_requestBuffer, 0);
                    BitConverter.GetBytes(left).CopyTo(_requestBuffer, 8);
                    BitConverter.GetBytes(top).CopyTo(_requestBuffer, 12);
                    BitConverter.GetBytes(width).CopyTo(_requestBuffer, 16);
                    BitConverter.GetBytes(height).CopyTo(_requestBuffer, 20);

                    Stream stdin, stdout;
                    lock (Sync)
                    {
                        if (!_available || _stdin == null || _stdout == null) return null;
                        stdin = _stdin;
                        stdout = _stdout;
                    }

                    try
                    {
                        stdin.Write(_requestBuffer, 0, RequestBytes);
                        stdin.Flush();
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"液态玻璃放大镜写入请求失败: {ex.Message}",
                            LogHelper.LogType.Warning);
                        MarkHostDead();
                        return null;
                    }

                    int got = ReadExact(stdout, _headerBuffer, ResponseHeaderBytes);
                    if (got < ResponseHeaderBytes)
                    {
                        // EOF（got=0）或读截断：通常意味着子进程已退出。
                        Process procRef;
                        lock (Sync) { procRef = _host; }
                        bool exited = procRef?.HasExited ?? true;
                        int exitCode = (exited && procRef != null) ? procRef.ExitCode : -1;
                        LogHelper.WriteLogToFile(
                            $"液态玻璃放大镜读取响应头失败: got={got} 子进程已退出={exited} ExitCode={exitCode}",
                            LogHelper.LogType.Warning);
                        MarkHostDead();
                        return null;
                    }

                    int status = BitConverter.ToInt32(_headerBuffer, 0);
                    int outW = BitConverter.ToInt32(_headerBuffer, 4);
                    int outH = BitConverter.ToInt32(_headerBuffer, 8);
                    int outStride = BitConverter.ToInt32(_headerBuffer, 12);
                    int bytesLen = BitConverter.ToInt32(_headerBuffer, 16);

                    if (status != 0 || bytesLen <= 0 || outW <= 0 || outH <= 0)
                    {
                        if (status == 2)
                        {
                            // 子进程报告 Magnification 永久不可用
                            lock (Sync) { _available = false; }
                            LogHelper.WriteLogToFile("液态玻璃放大镜子进程报告永久不可用，回退到 Hide/Show 抓屏",
                                LogHelper.LogType.Warning);
                        }
                        else
                        {
                            LogHelper.WriteLogToFile(
                                $"液态玻璃放大镜抓取失败: status={status} bytes={bytesLen} 源=({left},{top},{width}x{height})",
                                LogHelper.LogType.Warning);
                        }
                        return null;
                    }

                    if (_pixelBuffer == null || _pixelBuffer.Length < bytesLen)
                        _pixelBuffer = new byte[bytesLen];
                    got = ReadExact(stdout, _pixelBuffer, bytesLen);
                    if (got < bytesLen)
                    {
                        LogHelper.WriteLogToFile($"液态玻璃放大镜读取像素失败: got={got} expected={bytesLen}",
                            LogHelper.LogType.Warning);
                        MarkHostDead();
                        return null;
                    }

                    // BGRA 字节 → BitmapSource（Create 会同步拷贝像素，之后复用 _pixelBuffer 安全）
                    var bitmap = BitmapSource.Create(
                        outW, outH, 96, 96,
                        PixelFormats.Bgr32, null,
                        _pixelBuffer, outStride);
                    bitmap.Freeze();
                    return bitmap;
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"液态玻璃放大镜异常: {ex.Message}", LogHelper.LogType.Warning);
                return null;
            }
        }

        internal static void Shutdown()
        {
            Process host;
            Stream stdin, stdout;
            lock (Sync)
            {
                host = _host;
                stdin = _stdin;
                stdout = _stdout;
                _host = null;
                _stdin = null;
                _stdout = null;
                _pixelBuffer = null;
            }
            DisposeStreams(stdin, stdout);
            if (host == null) return;
            try
            {
                if (!host.HasExited)
                {
                    try { host.StandardInput.Close(); } catch (Exception ex) { LogHelper.WriteLogToFile($"[LiquidGlass] 关闭放大镜子进程标准输入失败: {ex.Message}", LogHelper.LogType.Info); }
                    try { host.Kill(); } catch (Exception ex) { LogHelper.WriteLogToFile($"[LiquidGlass] 强制结束放大镜子进程失败: {ex.Message}", LogHelper.LogType.Info); }
                    host.WaitForExit(1000);
                }
            }
            catch (Exception ex)
            {
                /* 退出期 */
                LogHelper.WriteLogToFile($"[LiquidGlass] 关闭放大镜子进程（标准输入/结束/等待退出）失败: {ex.Message}", LogHelper.LogType.Info);
            }
            try { host.Dispose(); } catch (Exception ex) { LogHelper.WriteLogToFile($"[LiquidGlass] 释放放大镜子进程对象失败: {ex.Message}", LogHelper.LogType.Info); }
            LogHelper.WriteLogToFile("[LiquidGlass] 放大镜辅助进程已关闭", LogHelper.LogType.Info);
        }

        private static bool EnsureHost()
        {
            Process staleHost = null;
            Stream staleIn = null, staleOut = null;
            lock (Sync)
            {
                if (!_available) return false;
                if (_host != null && !_host.HasExited && _stdin != null && _stdout != null)
                    return true;
                staleHost = _host;
                staleIn = _stdin;
                staleOut = _stdout;
                _host = null;
                _stdin = null;
                _stdout = null;
            }
            DisposeStreams(staleIn, staleOut);
            try { staleHost?.Dispose(); } catch { }

            // 找到子进程 exe：与主 exe 同目录
            string hostPath = LocateHostExe();
            if (hostPath == null)
            {
                LogHelper.WriteLogToFile(
                    "液态玻璃放大镜子进程未找到：" + HostExeName + "，回退到 Hide/Show 抓屏",
                    LogHelper.LogType.Warning);
                lock (Sync) { _available = false; }
                return false;
            }

            var psi = new ProcessStartInfo
            {
                FileName = hostPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            Process proc;
            try
            {
                proc = Process.Start(psi);
                if (proc != null)
                {
                    // 把子进程 stderr 异步转发到主进程日志，崩溃信息不会丢
                    proc.ErrorDataReceived += (s, e) =>
                    {
                        if (e.Data != null)
                            LogHelper.WriteLogToFile($"[MagHost] {e.Data}", LogHelper.LogType.Warning);
                    };
                    proc.BeginErrorReadLine();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"液态玻璃放大镜子进程启动失败: {ex.Message}", LogHelper.LogType.Warning);
                lock (Sync) { _available = false; }
                return false;
            }

            lock (Sync)
            {
                if (!_available)
                {
                    try { proc.Kill(); } catch (Exception ex) { LogHelper.WriteLogToFile($"[LiquidGlass] 启动后判定放大镜已不可用，结束刚拉起的子进程失败: {ex.Message}", LogHelper.LogType.Info); }
                    try { proc.Dispose(); } catch { }
                    return false;
                }
                _host = proc;
                _stdin = proc.StandardInput.BaseStream;
                _stdout = proc.StandardOutput.BaseStream;
                _hostPid = proc.Id;
            }
            LogHelper.WriteLogToFile($"[LiquidGlass] 放大镜辅助进程已启动: pid={proc.Id}", LogHelper.LogType.Info);
            return true;
        }

        private static string LocateHostExe()
        {
            string mainExe;
            using (var current = Process.GetCurrentProcess())
            {
                mainExe = current.MainModule.FileName;
            }
            string dir = Path.GetDirectoryName(mainExe);
            string direct = Path.Combine(dir, HostExeName);
            if (File.Exists(direct)) return direct;

            // 备用：向上找一级（开发期 obj 输出可能不在同一目录）
            string parent = Path.GetDirectoryName(dir);
            if (parent != null)
            {
                string p = Path.Combine(parent, HostExeName);
                if (File.Exists(p)) return p;
            }
            return null;
        }

        private static int ReadExact(Stream s, byte[] buf, int n)
        {
            int total = 0;
            while (total < n)
            {
                int r;
                try { r = s.Read(buf, total, n - total); }
                catch { return total; }
                if (r == 0) return total;
                total += r;
            }
            return total;
        }

        private static void DisposeStreams(Stream stdin, Stream stdout)
        {
            try { stdin?.Dispose(); } catch { }
            try { stdout?.Dispose(); } catch { }
        }

        private static void MarkHostDead()
        {
            Process host;
            Stream stdin, stdout;
            lock (Sync)
            {
                host = _host;
                stdin = _stdin;
                stdout = _stdout;
                _host = null;
                _stdin = null;
                _stdout = null;
            }
            if (host != null)
                LogHelper.WriteLogToFile("[LiquidGlass] 放大镜辅助进程已失效，标记为不可用", LogHelper.LogType.Warning);
            DisposeStreams(stdin, stdout);
            if (host != null)
            {
                try { host.Kill(); }
                catch (Exception ex) { LogCallbackException("标记失效时结束放大镜子进程", ex); }
                try { host.Dispose(); } catch { }
            }
        }
    }
}