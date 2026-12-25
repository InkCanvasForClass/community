using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// Application-level message dialog service. It selects a sensible owner window and
    /// displays the native HandyControls window implemented by <see cref="AppMessageBoxWindow"/>.
    /// </summary>
    public static class MessageBoxHelper
    {
        public static Window GetDefaultOwner(DependencyObject context = null)
        {
            if (context != null)
            {
                try
                {
                    var window = Window.GetWindow(context);
                    if (window != null && window.IsLoaded && window.IsVisible)
                    {
                        return window;
                    }
                }
                catch
                {
                    // Fall back to the active window lookup below.
                }
            }

            var app = Application.Current;
            if (app == null) return null;

            try
            {
                var activeWindow = app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible);
                if (activeWindow != null) return activeWindow;

                var settingsWindow = app.Windows.OfType<Window>()
                    .FirstOrDefault(w => w is Ink_Canvas.SettingsHost.ISettingsPageHost && w.IsVisible);
                if (settingsWindow != null) return settingsWindow;

                if (app.MainWindow != null && app.MainWindow.IsVisible) return app.MainWindow;

                return app.Windows.OfType<Window>().LastOrDefault(w => w.IsVisible);
            }
            catch
            {
                return app.MainWindow;
            }
        }

        public static MessageBoxResult Show(
            string messageBoxText,
            string caption = "",
            MessageBoxButton button = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.None,
            MessageBoxResult defaultResult = MessageBoxResult.None)
        {
            return Show(null as DependencyObject, messageBoxText, caption, button, icon, defaultResult);
        }

        public static MessageBoxResult Show(
            DependencyObject context,
            string messageBoxText,
            string caption = "",
            MessageBoxButton button = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.None,
            MessageBoxResult defaultResult = MessageBoxResult.None)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                return dispatcher.Invoke(
                    () => Show(context, messageBoxText, caption, button, icon, defaultResult));
            }

            var owner = GetDefaultOwner(context);
            var box = new AppMessageBoxWindow(
                owner,
                messageBoxText,
                caption,
                button,
                icon,
                defaultResult);
            box.ShowDialog();
            return box.Result;
        }

        public static MessageBoxResult Show(
            Window owner,
            string messageBoxText,
            string caption = "",
            MessageBoxButton button = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.None,
            MessageBoxResult defaultResult = MessageBoxResult.None)
        {
            return Show(owner as DependencyObject, messageBoxText, caption, button, icon, defaultResult);
        }

        public static Task<MessageBoxResult> ShowAsync(
            string messageBoxText,
            string caption = "",
            MessageBoxButton button = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.None,
            MessageBoxResult defaultResult = MessageBoxResult.None)
        {
            return ShowAsync(null as DependencyObject, messageBoxText, caption, button, icon, defaultResult);
        }

        public static Task<MessageBoxResult> ShowAsync(
            DependencyObject context,
            string messageBoxText,
            string caption = "",
            MessageBoxButton button = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.None,
            MessageBoxResult defaultResult = MessageBoxResult.None)
        {
            return RunOnDispatcherAsync(
                () => Show(context, messageBoxText, caption, button, icon, defaultResult));
        }

        public static Task<MessageBoxResult> ShowAsync(
            Window owner,
            string messageBoxText,
            string caption = "",
            MessageBoxButton button = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.None,
            MessageBoxResult defaultResult = MessageBoxResult.None)
        {
            return ShowAsync(owner as DependencyObject, messageBoxText, caption, button, icon, defaultResult);
        }

        /// <summary>
        /// Converts a point on a visual into screen coordinates expressed in WPF device-independent units.
        /// </summary>
        public static Point TranslateToScreen(Visual visual, Point point)
        {
            try
            {
                var source = PresentationSource.FromVisual(visual);
                if (source?.CompositionTarget == null) return new Point(double.NaN, double.NaN);
                var fromDevice = source.CompositionTarget.TransformToDevice;
                var screenPx = visual.PointToScreen(point);
                return new Point(screenPx.X / fromDevice.M11, screenPx.Y / fromDevice.M22);
            }
            catch
            {
                return new Point(double.NaN, double.NaN);
            }
        }

        internal static MessageBoxResult ShowAt(
            DependencyObject context,
            double screenX,
            double screenY,
            string messageBoxText,
            string caption = "",
            MessageBoxButton button = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.None,
            Action<AppMessageBoxWindow> configure = null)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                return dispatcher.Invoke(
                    () => ShowAt(context, screenX, screenY, messageBoxText, caption, button, icon, configure));
            }

            var owner = GetDefaultOwner(context);
            var box = CreatePositionedMessageBox(
                owner,
                screenX,
                screenY,
                messageBoxText,
                caption,
                button,
                icon,
                showActivated: true);
            configure?.Invoke(box);
            box.ShowDialog();
            return box.Result;
        }

        internal static Task<MessageBoxResult> ShowAtAsync(
            DependencyObject context,
            double screenX,
            double screenY,
            string messageBoxText,
            string caption = "",
            MessageBoxButton button = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.None,
            Action<AppMessageBoxWindow> configure = null)
        {
            var tcs = new TaskCompletionSource<MessageBoxResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            ShowAtNonBlocking(
                context,
                screenX,
                screenY,
                messageBoxText,
                caption,
                button,
                icon,
                onClosed: result => tcs.TrySetResult(result),
                autoCloseSeconds: null,
                showActivated: true,
                configure: configure);
            return tcs.Task;
        }

        internal static AppMessageBoxWindow ShowAtNonBlocking(
            DependencyObject context,
            double screenX,
            double screenY,
            string messageBoxText,
            string caption = "",
            MessageBoxButton button = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.None,
            Action<MessageBoxResult> onClosed = null,
            double? autoCloseSeconds = null,
            bool showActivated = false,
            Action<AppMessageBoxWindow> configure = null)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                return dispatcher.Invoke(
                    () => ShowAtNonBlocking(
                        context,
                        screenX,
                        screenY,
                        messageBoxText,
                        caption,
                        button,
                        icon,
                        onClosed,
                        autoCloseSeconds,
                        showActivated,
                        configure));
            }

            var owner = GetDefaultOwner(context);
            var box = CreatePositionedMessageBox(
                owner,
                screenX,
                screenY,
                messageBoxText,
                caption,
                button,
                icon,
                showActivated);
            configure?.Invoke(box);

            var completed = false;
            DispatcherTimer autoCloseTimer = null;
            if (autoCloseSeconds.HasValue && autoCloseSeconds.Value > 0)
            {
                autoCloseTimer = new DispatcherTimer(
                    DispatcherPriority.Normal,
                    dispatcher ?? Dispatcher.CurrentDispatcher)
                {
                    Interval = TimeSpan.FromSeconds(autoCloseSeconds.Value)
                };
                autoCloseTimer.Tick += (_, __) =>
                {
                    try
                    {
                        box.CloseWithResult(MessageBoxResult.None);
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile(
                            $"[UI] 自动关闭消息框失败: {ex.Message}",
                            LogHelper.LogType.Info);
                    }
                };
                autoCloseTimer.Start();
            }

            void Complete()
            {
                if (completed) return;
                completed = true;
                autoCloseTimer?.Stop();
                onClosed?.Invoke(box.Result);
            }

            box.Closed += (_, __) => Complete();

            try
            {
                box.Show();
            }
            catch
            {
                Complete();
                throw;
            }

            return box;
        }

        private static AppMessageBoxWindow CreatePositionedMessageBox(
            Window owner,
            double screenX,
            double screenY,
            string messageBoxText,
            string caption,
            MessageBoxButton button,
            MessageBoxImage icon,
            bool showActivated)
        {
            var box = new AppMessageBoxWindow(
                owner,
                messageBoxText,
                caption,
                button,
                icon,
                MessageBoxResult.None)
            {
                ShowActivated = showActivated,
                Topmost = owner != null && owner.Topmost,
                WindowStartupLocation = IsFinite(screenX) && IsFinite(screenY)
                    ? WindowStartupLocation.Manual
                    : owner != null
                        ? WindowStartupLocation.CenterOwner
                        : WindowStartupLocation.CenterScreen
            };

            if (IsFinite(screenX) && IsFinite(screenY))
            {
                box.Left = screenX;
                box.Top = screenY;
            }

            return box;
        }

        private static Task<T> RunOnDispatcherAsync<T>(Func<T> action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null)
            {
                return Task.FromResult(action());
            }

            if (!dispatcher.CheckAccess())
            {
                return dispatcher.InvokeAsync(action).Task;
            }

            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            dispatcher.BeginInvoke(
                new Action(() =>
                {
                    try
                    {
                        tcs.TrySetResult(action());
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                    }
                }),
                DispatcherPriority.Normal);
            return tcs.Task;
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
