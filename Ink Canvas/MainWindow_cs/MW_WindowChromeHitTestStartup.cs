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

        /// <summary>
        /// 根据当前逻辑工具同步完整的输入路由，而不仅是 Win32 穿透样式。
        /// 视频展台、白板等模式退出后恢复桌面鼠标时，批注背景和 InkCanvas 命中状态
        /// 可能仍是旧值；这里复用鼠标工具按钮的标准收尾，避免只恢复工具文字却留下
        /// “窗口仍不可穿透，必须再点一次鼠标按钮”的状态。
        /// </summary>
        internal void ApplyAnnotationInputRouting()
        {
            if (inkCanvas == null) return;

            if (GridTransparencyFakeBackground != null &&
                (GridTransparencyFakeBackground.Opacity < 0.99
                 || GridTransparencyFakeBackground.Background == null
                 || GridTransparencyFakeBackground.Background == Brushes.Transparent))
            {
                GridTransparencyFakeBackground.Opacity = 1;
                GridTransparencyFakeBackground.Background = new SolidColorBrush(StringToColor("#01FFFFFF"));
            }

            if (GridBackgroundCoverHolder != null
                && GridBackgroundCoverHolder.Visibility != Visibility.Visible)
            {
                GridBackgroundCoverHolder.Visibility = Visibility.Visible;
            }

            if (inkCanvas.Visibility != Visibility.Visible)
                inkCanvas.Visibility = Visibility.Visible;
            if (!inkCanvas.IsHitTestVisible)
                inkCanvas.IsHitTestVisible = true;

            SetTransparentNotHitThrough();
        }

        private void ApplyInputRoutingForCurrentTool(string reason)
        {
            if (IsExternalAnnotationActive)
            {
                ApplyPresentationAnnotationRouting();
                return;
            }

            if (_presentationElementSelection)
                return;

            if (_isVideoPresenterSpecialMode)
            {
                SetTransparentNotHitThrough();
                return;
            }

            if (currentMode == 0 && inkCanvas != null)
            {
                if (string.Equals(_currentToolMode, "cursor", StringComparison.OrdinalIgnoreCase))
                {
                    ApplyCursorInputRouting();
                    return;
                }

                ApplyAnnotationInputRouting();
            }
            else if (IsTransparentHitThrough)
            {
                SetTransparentNotHitThrough();
            }

            ApplyTransparentHitTestForCurrentMode(reason);
        }
    }
}
