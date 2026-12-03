using System;
using System.Runtime.InteropServices;

namespace Ink_Canvas.Helpers
{
    public static class DwmCompositionHelper
    {
        private const string LibraryName = "dwmapi.dll";

        // 正确签名是 HRESULT DwmIsCompositionEnabled(BOOL *pfEnabled)。
        // ExactSpelling 会直接按方法名找导出符号，方法名带 Core 时必须显式写 EntryPoint，
        // 否则永远 EntryPointNotFound → 判定为「DWM 不可用」→ 主窗口被迫走
        // AllowsTransparency 的软件合成路径，全屏下每帧重绘整窗，墨迹越多帧率越低。
        [DllImport(LibraryName, EntryPoint = "DwmIsCompositionEnabled", ExactSpelling = true)]
        private static extern int DwmIsCompositionEnabledCore(out bool enabled);

        public static bool IsCompositionEnabled()
        {
            try
            {
                return DwmIsCompositionEnabledCore(out bool enabled) == 0 && enabled;
            }
            catch (DllNotFoundException)
            {
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
            catch
            {
                return false;
            }
        }
    }
}
