using System;
using System.Windows;
using System.Windows.Media;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        /// <summary>
        /// Keeps the Win32 transparent-window hit-test state synchronized with the visual
        /// annotation state.  This is intentionally callable after startup and after a
        /// deferred mode change because the HWND does not exist during construction.
        /// </summary>
        private void ApplyTransparentHitTestForCurrentMode(string reason)
        {
            if (!IsUsingWindowChromeRendering) return;

            var annotationVisible = GridTransparencyFakeBackground != null
                && GridTransparencyFakeBackground.Visibility == Visibility.Visible
                && GridTransparencyFakeBackground.Opacity > 0.01
                && GridTransparencyFakeBackground.Background != null
                && GridTransparencyFakeBackground.Background != Brushes.Transparent;

            try
            {
                Helpers.LogHelper.WriteLogToFile(
                    $"[诊断] 穿透判定 reason={reason} annotationVisible={annotationVisible} "
                    + $"tool={_currentToolMode} isAnnotating={IsAnnotating} "
                    + $"editing={inkCanvas?.EditingMode} "
                    + $"gridVis={GridTransparencyFakeBackground?.Visibility} "
                    + $"gridOp={GridTransparencyFakeBackground?.Opacity:F2} "
                    + $"gridBg={GridTransparencyFakeBackground?.Background}",
                    Helpers.LogHelper.LogType.Trace);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            // 只能用「逻辑工具模式 + 画布背景是否可见」判定是否在批注。
            // 不能用 inkCanvas.EditingMode == Ink：原生笔路径下鼠标模式里 EditingMode 仍然是 Ink，
            // 会把鼠标模式误判成批注中，导致 WindowChrome 模式永远不放开穿透。
            if (annotationVisible || IsAnnotating)
                SetTransparentNotHitThrough();
            else
                SetTransparentHitThrough();
        }
    }
}
