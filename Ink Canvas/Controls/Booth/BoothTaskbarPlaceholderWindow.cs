using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ink_Canvas.Controls.Booth
{
    /// <summary>
    /// 视频展台的独立任务栏占位窗口。
    /// 主窗口不进入最小化状态；退出白板后由这个窗口在任务栏保留「视频展台」入口，
    /// 点击任务栏还原时通知 MainWindow 重新打开带照片和墨迹的展台。
    /// </summary>
    internal sealed class BoothTaskbarPlaceholderWindow : Window
    {
        private readonly Action _onRestore;
        private readonly Action _onCloseRequested;
        private bool _allowClose;
        private bool _closed;
        private bool _restoreNotified;
        private bool _shown;

        public BoothTaskbarPlaceholderWindow(string title, Action onRestore, Action onCloseRequested)
        {
            _onRestore = onRestore;
            _onCloseRequested = onCloseRequested;

            Title = title;
            Width = 480;
            Height = 300;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = true;
            ShowActivated = false;
            WindowStartupLocation = WindowStartupLocation.Manual;

            var workArea = SystemParameters.WorkArea;
            Left = workArea.Left + Math.Max(40, (workArea.Width - Width) / 2);
            Top = workArea.Top + Math.Max(40, (workArea.Height - Height) / 2);

            Content = new Border
            {
                Background = SystemColors.WindowBrush,
                Child = new TextBlock
                {
                    Text = title,
                    FontSize = 32,
                    FontWeight = FontWeights.SemiBold,
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = SystemColors.WindowTextBrush
                }
            };

            try
            {
                Icon = Application.Current?.MainWindow?.Icon;
            }
            catch
            {
                // 没有可用图标时使用系统默认图标
            }

            StateChanged += Placeholder_StateChanged;
            Activated += Placeholder_Activated;
            Closing += Placeholder_Closing;
        }

        /// <summary>以最小化状态显示，任务栏立即出现「视频展台」窗口按钮。</summary>
        public void ShowAsPlaceholder()
        {
            WindowState = WindowState.Minimized;
            Show();
            _shown = true;
        }

        /// <summary>关闭占位窗口；不会触发“还原展台”或“关闭展台”回调。</summary>
        public void ClosePlaceholder()
        {
            if (_closed) return;
            _closed = true;
            _allowClose = true;
            Close();
        }

        private void Placeholder_StateChanged(object sender, EventArgs e) => TryBeginRestore();

        // 某些任务栏设置只激活窗口、不触发 StateChanged，这里兜底。
        private void Placeholder_Activated(object sender, EventArgs e) => TryBeginRestore();

        private void TryBeginRestore()
        {
            // 仍处于最小化时忽略：那可能只是占位窗口首次显示时的激活，不是用户点了任务栏。
            if (!_shown || _restoreNotified) return;
            if (WindowState == WindowState.Minimized) return;

            BeginRestore();
        }

        private void BeginRestore()
        {
            _restoreNotified = true;
            Hide();

            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                ClosePlaceholder();
                _onRestore?.Invoke();
            }));
        }

        private void Placeholder_Closing(object sender, CancelEventArgs e)
        {
            if (_allowClose) return;

            // 应用正在退出时放行，避免占位窗口取消关闭流程。
            if (Application.Current?.Dispatcher?.HasShutdownStarted == true)
            {
                _allowClose = true;
                _closed = true;
                return;
            }

            // 从任务栏预览的关闭按钮关闭占位窗口，等价于彻底退出展台。
            e.Cancel = true;
            if (_restoreNotified) return;

            _restoreNotified = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => _onCloseRequested?.Invoke()));
        }
    }
}
