using Ink_Canvas.Controls.Booth;
using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Ink;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        // 已通过「返回白板」保留展台会话（照片），用于退出白板时创建任务栏占位窗口
        private bool _boothReturnedToWhiteboard;
        // 展台任务栏占位窗口；主窗口不最小化，只由占位窗口提供「视频展台」任务栏入口
        private BoothTaskbarPlaceholderWindow _boothTaskbarPlaceholder;

        /// <summary>
        /// 展台模式下「视频展台」组件应显示的文案：
        /// 未进入展台=视频展台；从白板工具栏的视频展台组件进入=返回白板；其余入口=最小化。
        /// </summary>
        public string GetVideoBoothToolbarLabel()
        {
            if (!IsVideoBoothActive)
                return Strings.GetStringOrFallback("Board_VideoBooth", "视频展台");

            return _boothOpenedFromWhiteboardToolbar
                ? Strings.GetStringOrFallback("Booth_BackToWhiteboard", "返回白板")
                : Strings.GetStringOrFallback("Booth_Minimize", "最小化");
        }

        /// <summary>
        /// 视频展台组件的点击：未进入展台则按入口来源进入；已进入展台时，
        /// 白板入口进入的返回白板（保留照片与墨迹），其他入口进入的最小化到任务栏占位窗口。
        /// </summary>
        public void HandleVideoBoothToolbarClick(bool openedFromWhiteboardToolbar = true)
        {
            if (!IsVideoBoothActive)
            {
                // 白板工具栏入口显示「返回白板」；浮动工具栏、URL 等非白板入口显示「最小化」。
                ToggleVideoBoothCore(openedFromWhiteboardToolbar);
                return;
            }

            if (_boothOpenedFromWhiteboardToolbar)
                ReturnVideoBoothToWhiteboard();
            else
                MinimizeVideoBooth();
        }

        /// <summary>
        /// 返回白板：退出展台画面并把白板墨迹还原，但保留本次展台拍摄的照片与每张照片的墨迹，
        /// 下次进入展台后可继续查看和批注。
        /// </summary>
        private void ReturnVideoBoothToWhiteboard()
        {
            if (!IsVideoBoothActive) return;

            try
            {
                // 退出展台时 ExitVideoPresenterSpecialMode 会把白板墨迹还原；照片保持在 _capturedPhotos 中
                ExitVideoPresenterSpecialMode();
                CloseVideoPresenterSidebarAndReleaseResources();
                _boothReturnedToWhiteboard = true;
                LogHelper.WriteLogToFile(
                    $"[BoothTaskbar] 返回白板并保留展台会话: photos={_capturedPhotos.Count}, currentMode={currentMode}",
                    LogHelper.LogType.Info);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"ReturnVideoBoothToWhiteboard 失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 最小化展台：临时退出展台并退出白板回到桌面，用「视频展台」任务栏占位窗口保留入口。
        /// 照片与墨迹仍保存在展台会话中，点击占位窗口会重新进入展台并恢复上次查看的页面。
        /// </summary>
        private void MinimizeVideoBooth()
        {
            if (!IsVideoBoothActive) return;

            try
            {
                // 先创建占位窗口：创建失败时展台还没被退出，可以直接留在展台里。
                CloseBoothTaskbarPlaceholder();
                if (!ShowBoothTaskbarPlaceholder(
                        RestoreBoothFromTaskbarPlaceholder,
                        ExitVideoBoothAndClear,
                        "最小化"))
                {
                    return;
                }

                // 临时退出展台：保存当前照片页/直播页的墨迹与缩放状态，照片列表保留。
                ExitVideoPresenterSpecialMode(exitingToDesktop: currentMode == 1);
                CloseVideoPresenterSidebarAndReleaseResources();

                // 退出白板回到桌面；主窗口保持可见，不再隐藏主窗口或最小化主窗口。
                if (currentMode == 1)
                    ExitWhiteboardFromBooth();

                LogHelper.WriteLogToFile(
                    $"[BoothTaskbar] 最小化展台：已临时退出展台和白板，保留会话: photos={_capturedPhotos.Count}, currentMode={currentMode}",
                    LogHelper.LogType.Info);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"MinimizeVideoBooth 失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 彻底退出展台：结束展台画面、释放摄像头资源、清空本次拍摄的照片与全部展台墨迹。
        /// 白板工具栏进入的展台退出后仍留在白板；URL、插件等直接打开的展台退出后回到桌面。
        /// </summary>
        public void ExitVideoBoothAndClear()
        {
            // 白板工具栏入口只退出展台，白板保留；其余入口连白板一起退出，回到桌面。
            ExitVideoBoothAndClear(exitWhiteboard: !_boothOpenedFromWhiteboardToolbar);
        }

        /// <param name="exitWhiteboard">退出展台后是否一并退出白板回到桌面；白板自身正在退出时传 false，避免重入。</param>
        private void ExitVideoBoothAndClear(bool exitWhiteboard, bool exitingToDesktop = false)
        {
            try
            {
                LogHelper.WriteLogToFile(
                    $"[Booth] 退出展台: exitWhiteboard={exitWhiteboard}, exitingToDesktop={exitingToDesktop}, fromWhiteboardToolbar={_boothOpenedFromWhiteboardToolbar}, " +
                    $"photos={_capturedPhotos.Count}, currentMode={currentMode}",
                    LogHelper.LogType.Info);
                CloseBoothTaskbarPlaceholder();
                _boothReturnedToWhiteboard = false;

                ExitVideoPresenterSpecialMode(exitingToDesktop: exitingToDesktop || (exitWhiteboard && currentMode == 1));
                CloseVideoPresenterSidebarAndReleaseResources();
                ClearBoothSessionData();

                // 白板自身正在退出时不重复调用，避免重入 SwitchBackground。
                // 白板工具栏入口传 false，退出展台后仍停在白板。
                if (exitWhiteboard && currentMode == 1)
                    ExitWhiteboardFromBooth();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"ExitVideoBoothAndClear 失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 清空展台会话数据：照片列表、每张照片上的墨迹、直播页墨迹快照以及页码/缩放状态。
        /// 用于「退出展台」时真正释放照片占用的内存。
        /// </summary>
        private void ClearBoothSessionData()
        {
            try
            {
                foreach (var photo in _capturedPhotos)
                {
                    try
                    {
                        photo?.Strokes?.Clear();
                    }
                    catch
                    {
                        // 单张照片清理失败不影响其余照片
                    }
                }
                _capturedPhotos.Clear();

                _liveStrokesSnapshot = new StrokeCollection();
                _boothLastViewedPhotoIndex = -1;
                _boothLiveScale = 1.0;
                _boothLiveTranslateX = 0;
                _boothLiveTranslateY = 0;
                _boothPreviewScale = 1.0;
                _boothPreviewTranslateX = 0;
                _boothPreviewTranslateY = 0;

                UpdateBoothPageInfoDisplay();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"ClearBoothSessionData 失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>打开展台照片导出窗口；没有照片时提示用户先拍照。</summary>
        public void OpenBoothExportDialog()
        {
            if (!IsVideoBoothActive) return;

            if (_capturedPhotos.Count == 0)
            {
                MessageBox.Show(
                    this,
                    Strings.GetStringOrFallback("Booth_ExportEmpty", "还没有拍摄任何照片"),
                    Strings.GetStringOrFallback("Booth_ExportTitle", "导出展台照片"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var dialog = new BoothExportWindow(_capturedPhotos.ToList()) { Owner = this };
            dialog.ShowDialog();
        }

        /// <summary>
        /// 白板退出但展台会话需要保留时，创建任务栏占位窗口；主窗口保持桌面状态。
        /// </summary>
        private void ShowRetainedBoothTaskbarPlaceholder()
        {
            if (currentMode != 0 || IsVideoBoothActive)
            {
                LogHelper.WriteLogToFile(
                    $"[BoothTaskbar] 跳过占位窗口：currentMode={currentMode}, boothActive={IsVideoBoothActive}",
                    LogHelper.LogType.Info);
                return;
            }

            ShowBoothTaskbarPlaceholder(
                RestoreBoothFromTaskbarPlaceholder,
                ExitVideoBoothAndClear,
                "返回白板");
        }

        /// <summary>
        /// 创建最小化的「视频展台」任务栏占位窗口。主窗口不进入 WindowState.Minimized。
        /// 返回 false 表示创建失败，调用方应取消本次最小化。
        /// </summary>
        private bool ShowBoothTaskbarPlaceholder(Action onRestore, Action onCloseRequested, string reason)
        {
            if (_boothTaskbarPlaceholder != null)
            {
                LogHelper.WriteLogToFile(
                    $"[BoothTaskbar] 占位窗口已存在，忽略本次创建: reason={reason}",
                    LogHelper.LogType.Info);
                return true;
            }

            try
            {
                var title = Strings.GetStringOrFallback("Booth_Title", "视频展台");
                _boothTaskbarPlaceholder = new BoothTaskbarPlaceholderWindow(
                    title,
                    onRestore,
                    onCloseRequested);
                _boothTaskbarPlaceholder.ShowAsPlaceholder();

                LogHelper.WriteLogToFile(
                    $"[BoothTaskbar] 已创建任务栏占位窗口: reason={reason}, title={title}, photos={_capturedPhotos.Count}",
                    LogHelper.LogType.Info);
                return true;
            }
            catch (Exception ex)
            {
                CloseBoothTaskbarPlaceholder();
                LogHelper.WriteLogToFile($"ShowBoothTaskbarPlaceholder 失败: {ex}", LogHelper.LogType.Error);
                return false;
            }
        }

        /// <summary>任务栏占位窗口被还原：关闭占位窗口并重新打开带照片和墨迹的展台。</summary>
        private void RestoreBoothFromTaskbarPlaceholder()
        {
            // 占位窗口在还原回调前会自己关闭，这里先解除引用，避免重复关闭。
            _boothTaskbarPlaceholder = null;

            try
            {
                if (!IsVisible) Show();
                Activate();

                LogHelper.WriteLogToFile(
                    $"[BoothTaskbar] 从任务栏占位窗口恢复展台: photos={_capturedPhotos.Count}",
                    LogHelper.LogType.Info);

                ToggleVideoBoothCore(openedFromWhiteboardToolbar: false);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"RestoreBoothFromTaskbarPlaceholder 失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>关闭展台任务栏占位窗口，不影响主窗口。</summary>
        private void CloseBoothTaskbarPlaceholder()
        {
            var placeholder = _boothTaskbarPlaceholder;
            _boothTaskbarPlaceholder = null;
            if (placeholder == null) return;

            try
            {
                placeholder.ClosePlaceholder();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"CloseBoothTaskbarPlaceholder 失败: {ex}", LogHelper.LogType.Warning);
            }
        }
    }
}
