using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 在托管入口最早阶段抑制 Windows 加载器错误框。
    /// Win7 上 .NET 运行时探测 Microsoft.DiaSymReader.Native 时，新版本静态导入
    /// Win8 才有的 GetSystemTimePreciseAsFileTime；加载失败可由运行时自行降级，
    /// 但默认会先弹系统错误框。SEM_FAILCRITICALERRORS 让加载失败静默返回错误码。
    /// </summary>
    internal static class Windows7CompatibilityBootstrap
    {
        private const uint SemFailCriticalErrors = 0x0001;
        private static int _applied;

        [DllImport("kernel32.dll")]
        private static extern uint SetErrorMode(uint mode);

        public static void SuppressWindowsLoaderDialogs()
        {
            if (Interlocked.Exchange(ref _applied, 1) != 0) return;

            try
            {
                uint current = SetErrorMode(0);
                SetErrorMode(current | SemFailCriticalErrors);
            }
            catch
            {
                // 极端受限环境无法调用时保持系统默认行为，不阻断启动。
            }
        }
    }
}
