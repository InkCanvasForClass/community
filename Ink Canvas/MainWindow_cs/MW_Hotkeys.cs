using Ink_Canvas.Helpers;
using System;
using System.Windows.Input;
namespace Ink_Canvas
{
    public partial class MainWindow : Ink_Canvas.Helpers.PerformanceTransparentWin
    {
        /// <summary>
        /// 根据设置和真实 PowerPoint 放映状态安装或卸载 PageUp/PageDown 低级键盘钩子。
        /// </summary>
        internal void RefreshPPTPageKeyHook()
        {
            if (_pptPageKeyHook == null) return;

            bool shouldInstall = Settings.Appearance.EnablePPTPageKeyHook &&
                                 IsInPPTPresentationMode &&
                                 PPTManager?.IsInSlideShow == true &&
                                 !IsExternalPresentationActive;

            if (shouldInstall)
                _pptPageKeyHook.Install();
            else
                _pptPageKeyHook.Uninstall();
        }

        /// <summary>
        /// 鼠标滚轮事件处理，用于PPT翻页
        /// 在批注/绘制模式下，若开启滚轮穿透，则把滚轮事件转发到下方窗口
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标滚轮事件参数</param>
        private void Window_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            // 视频展台特殊模式：滚轮用于缩放预览图。
            // 必须在这里拦截，因为 VideoPresenterSpecialModeContainer 在 Z 顺序最底层，
            // 鼠标事件被上层 inkCanvas 拦截，冒泡到 Window 后由这里转发到缩放处理器。
            if (_isVideoPresenterSpecialMode)
            {
                VideoPresenterSpecialMode_MouseWheel(sender, e);
                return;
            }

            // 白板滚轮由原生触控板入口处理；未命中画布的事件也不能穿透到底层应用。
            if (currentMode == 1)
            {
                e.Handled = true;
                return;
            }

            // 滚轮事件来源：
            //   - IsAnnotating=true（画笔/橡皮/选择工具）→ 绘制模式，应用穿透（issue #572）
            //   - IsAnnotating=false（鼠标模式）→ 保留原 PPT 翻页逻辑
            bool passthrough = IsAnnotating
                               && Settings.Appearance.PassThroughMouseWheelInDrawingMode;
            if (passthrough)
            {
                ForwardMouseWheelToUnderlyingWindow(e);
                e.Handled = true;
                return;
            }

            // PPT 放映：滚轮始终翻页（与工具模式无关，恢复旧行为）
            if (IsInPPTPresentationMode)
            {
                if (e.Delta >= 120) BtnPPTSlidesUp_Click(null, null);
                else if (e.Delta <= -120) BtnPPTSlidesDown_Click(null, null);
            }
        }

        #region 绘制模式滚轮异步转发
        private MouseWheelForwarder _mouseWheelForwarder;

        private void ForwardMouseWheelToUnderlyingWindow(MouseWheelEventArgs e)
        {
            _mouseWheelForwarder ??= new MouseWheelForwarder(Dispatcher,
                forwarded: () => _wordLecture?.NotifyScrolled());
            ushort keys = 0;
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) keys |= 0x0008;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) keys |= 0x0004;
            if (Mouse.LeftButton == MouseButtonState.Pressed) keys |= 0x0001;
            if (Mouse.RightButton == MouseButtonState.Pressed) keys |= 0x0002;
            if (Mouse.MiddleButton == MouseButtonState.Pressed) keys |= 0x0010;
            if (Mouse.XButton1 == MouseButtonState.Pressed) keys |= 0x0020;
            if (Mouse.XButton2 == MouseButtonState.Pressed) keys |= 0x0040;
            _mouseWheelForwarder.Forward(e.Delta, keys);
        }
        #endregion

        /// <summary>
        /// 键盘按键预览事件处理，用于PPT翻页
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">键盘事件参数</param>
        private void Main_Grid_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!e.IsRepeat && (e.Key == Key.LeftShift || e.Key == Key.RightShift))
            {
                RefreshLineShapeDrawingOnShiftToggle();
            }

            if (!IsInPPTPresentationMode || currentMode != 0) return;

            if (e.Key == Key.Down || e.Key == Key.PageDown || e.Key == Key.Right || e.Key == Key.N || e.Key == Key.Space)
            {
                BtnPPTSlidesDown_Click(null, null);
            }
            if (e.Key == Key.Up || e.Key == Key.PageUp || e.Key == Key.Left || e.Key == Key.P)
            {
                BtnPPTSlidesUp_Click(null, null);
            }
        }

        private void Main_Grid_PreviewKeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.LeftShift || e.Key == Key.RightShift)
            {
                RefreshLineShapeDrawingOnShiftToggle();
            }
        }


        /// <summary>
        /// 撤销操作热键处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">执行路由事件参数</param>
        private void HotKey_Undo(object sender, ExecutedRoutedEventArgs e)
        {
            try
            {
                SymbolIconUndo_MouseUp(lastBorderMouseDownObject, null);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        /// <summary>
        /// 重做操作热键处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">执行路由事件参数</param>
        private void HotKey_Redo(object sender, ExecutedRoutedEventArgs e)
        {
            try
            {
                SymbolIconRedo_MouseUp(lastBorderMouseDownObject, null);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        /// <summary>
        /// 清空画布热键处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">执行路由事件参数</param>
        private void HotKey_Clear(object sender, ExecutedRoutedEventArgs e)
        {
            SymbolIconDelete_MouseUp(lastBorderMouseDownObject, null);
        }


        /// <summary>
        /// 退出PPT放映热键处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">执行路由事件参数</param>
        internal async void KeyExit(object sender, ExecutedRoutedEventArgs e)
        {
            if (currentMode != 0)
            {
                ImageBlackboard_MouseUp(lastBorderMouseDownObject, null);
                return;
            }

            if (IsInPPTPresentationMode) await ExitPPTPresentation();
        }

        /// <summary>
        /// 切换到绘图工具热键处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">执行路由事件参数</param>
        private async void KeyChangeToDrawTool(object sender, ExecutedRoutedEventArgs e)
        {
            if (isFloatingBarFolded)
            {
                await UnFoldFloatingBarByUser();
            }
            PenIcon_Click(lastBorderMouseDownObject, null);
        }

        /// <summary>
        /// 退出绘图工具热键处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">执行路由事件参数</param>
        /// <remarks>
        /// 在白板模式下，alt+q 退出白板模式
        /// 在非白板模式下，alt+q 切换到鼠标模式
        /// </remarks>
        internal void KeyChangeToQuitDrawTool(object sender, ExecutedRoutedEventArgs e)
        {
            if (currentMode != 0)
            {
                // 在白板模式下，alt+q 退出白板模式
                ImageBlackboard_MouseUp(lastBorderMouseDownObject, null);
            }
            else
            {
                // 在非白板模式下，alt+q 切换到鼠标模式
                CursorIcon_Click(lastBorderMouseDownObject, null);
            }
        }

        /// <summary>
        /// 切换到选择工具热键处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">执行路由事件参数</param>
        /// <remarks>仅当画布控件面板可见时生效</remarks>
        private void KeyChangeToSelect(object sender, ExecutedRoutedEventArgs e)
        {
            if (!IsAnnotating)
            {
                PenIcon_Click(lastBorderMouseDownObject, null);
            }
            SymbolIconSelect_MouseUp(lastBorderMouseDownObject, null);
        }

        /// <summary>
        /// 切换到橡皮擦工具热键处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">执行路由事件参数</param>
        /// <remarks>仅当画布控件面板可见时生效，根据当前橡皮擦状态选择相应的橡皮擦模式</remarks>
        private async void KeyChangeToEraser(object sender, ExecutedRoutedEventArgs e)
        {
            if (isFloatingBarFolded)
            {
                await UnFoldFloatingBarByUser();
            }

            if (!IsAnnotating)
            {
                PenIcon_Click(lastBorderMouseDownObject, null);
            }

            if (Eraser_Icon.Background != null)
                EraserIconByStrokes_Click(lastBorderMouseDownObject, null);
            else
                EraserIcon_Click(lastBorderMouseDownObject, null);
        }

        /// <summary>
        /// 切换到白板模式热键处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">执行路由事件参数</param>
        private void KeyChangeToBoard(object sender, ExecutedRoutedEventArgs e)
        {
            ImageBlackboard_MouseUp(lastBorderMouseDownObject, null);
        }

        /// <summary>
        /// 屏幕截图热键处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">执行路由事件参数</param>
        private void KeyCapture(object sender, ExecutedRoutedEventArgs e)
        {
            SaveScreenShotToDesktop();
        }

        /// <summary>
        /// 绘制直线热键处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">执行路由事件参数</param>
        /// <remarks>仅当画布控件面板可见时生效</remarks>
        private void KeyDrawLine(object sender, ExecutedRoutedEventArgs e)
        {
            DrawLineFromHotkey();
        }

        internal async void DrawLineFromHotkey()
        {
            if (isFloatingBarFolded)
            {
                await UnFoldFloatingBarByUser();
            }

            if (!IsAnnotating)
            {
                PenIcon_Click(lastBorderMouseDownObject, null);
            }

            BtnDrawLine_Click(lastMouseDownSender, null);
        }

        internal async void SwitchToEraserFromHotkey()
        {
            if (isFloatingBarFolded)
            {
                await UnFoldFloatingBarByUser();
            }

            if (!IsAnnotating)
            {
                PenIcon_Click(lastBorderMouseDownObject, null);
            }

            EraserIcon_Click(lastBorderMouseDownObject, null);
        }

        internal async void SwitchToSelectFromHotkey()
        {
            if (isFloatingBarFolded)
            {
                await UnFoldFloatingBarByUser();
            }

            if (!IsAnnotating)
            {
                PenIcon_Click(lastBorderMouseDownObject, null);
            }

            SymbolIconSelect_MouseUp(lastBorderMouseDownObject, null);
        }

        /// <summary>
        /// 隐藏工具栏热键处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">执行路由事件参数</param>
        private void KeyHide(object sender, ExecutedRoutedEventArgs e)
        {
            SymbolIconEmoji_MouseUp(null, null);
        }
    }
}
