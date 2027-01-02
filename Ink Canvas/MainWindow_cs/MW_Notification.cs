using Ink_Canvas.Helpers;
using Ink_Canvas.Models;
using Ink_Canvas.Properties;
using Ink_Canvas.Windows;
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Ink_Canvas
{
    public partial class MainWindow : Ink_Canvas.Helpers.PerformanceTransparentWin
    {
        private int lastNotificationShowTime;
        private int notificationShowTime = 2500;
        private bool _startupUnreadNotificationShown;
        private DynamicNotificationAnchor _dynamicNotificationAnchor =
            DynamicNotificationAnchor.TopCenter;

        private enum DynamicNotificationAnchor
        {
            TopCenter,
            TopLeft,
            TopRight,
            FloatingBarAbove
        }

        public static void ShowNewMessage(string notice, bool isShowImmediately = true)
        {
            NotificationCenterService.EnqueueText(notice, NotificationMessageLevel.Normal, 3);
        }

        public void ShowNotification(string notice, bool isShowImmediately = true)
        {
            NotificationCenterService.EnqueueText(notice, NotificationMessageLevel.Normal, Math.Max(1, notificationShowTime / 1000));
        }

        public void ShowPPTModePromptNotification()
        {
            if (Settings?.PowerPointSettings?.ShowPPTModePrompt != true) return;

            NotificationCenterService.Enqueue(new NotificationMessage
            {
                Id = "ppt-mode-prompt-" + Guid.NewGuid().ToString("N"),
                Type = NotificationMessageType.Reminder,
                Level = NotificationMessageLevel.Normal,
                Title = PPTStrings.PPT_ModePrompt_Title,
                Summary = PPTStrings.PPT_ModePrompt_Message,
                Icon = "Info",
                DisplaySeconds = 4,
                Priority = 20,
                Source = "ppt-mode-prompt",
                ProviderId = "local"
            });
        }

        private void InitializeNotificationProviders()
        {
            if (DynamicNotification != null)
            {
                DynamicNotification.Closed -= DynamicNotification_Closed;
                DynamicNotification.Closed += DynamicNotification_Closed;
            }

            NotificationCenterService.NotificationRequested -= NotificationCenterService_NotificationRequested;
            NotificationCenterService.NotificationRequested += NotificationCenterService_NotificationRequested;

            if (_announcementService == null && Settings?.Notification?.IsAnnouncementEnabled == true)
            {
                _announcementService = new AnnouncementService(Settings);

                AnnouncementService.UnreadCountChanged -= OnAnnouncementUnreadCountChanged;
                AnnouncementService.UnreadCountChanged += OnAnnouncementUnreadCountChanged;

                Dispatcher.BeginInvoke(new Action(async () =>
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(3), _notificationProviderCancellation.Token);
                        await _announcementService.StartAsync(_notificationProviderCancellation.Token);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"公告通知提供商启动失败: {ex.Message}", LogHelper.LogType.Warning);
                    }
                }), DispatcherPriority.ContextIdle);
            }

            LogHelper.WriteLogToFile(
                $"[Notification] 通知提供商已初始化: 公告已启用={Settings?.Notification?.IsAnnouncementEnabled == true}, 公告服务实例={_announcementService != null}",
                LogHelper.LogType.Info);
        }

        /// <summary>
        /// 拆除通知控件上挂的插件 Action 回调。插件热重载时由 <see cref="Ink_Canvas.Plugins.PluginManager"/>
        /// 调用：当前显示的通知若来自该插件，<c>currentMessage.Action</c> 直接指向插件 ALC，
        /// 留着会阻止热重载时被回收。
        /// </summary>
        internal void DetachPluginNotificationAction(string pluginId)
        {
            if (string.IsNullOrEmpty(pluginId)) return;
            try
            {
                DynamicNotification?.DetachPluginActionIfMatches(pluginId);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"摘除插件通知 Action 失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        private void NotificationCenterService_NotificationRequested(NotificationMessage message)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (IsNotificationSuppressedByDictationDoNotDisturb())
                    {
                        NotificationCenterService.NotifyCurrentClosed();
                        return;
                    }

                    if (Settings?.Notification?.IsWindowsToastEnabled == true)
                    {
                        WindowsNotificationHelper.ShowToast(message);
                    }

                    if (Settings?.Notification?.IsDynamicNotificationEnabled == true && DynamicNotification != null)
                    {
                        DynamicNotification.RefreshTheme(IsCurrentThemeDark());
                        ApplyDynamicNotificationPlacement(message);
                        DynamicNotification.Show(message);
                    }
                    else
                    {
                        ShowLegacyNotification(message.Title, message.DisplaySeconds);
                    }
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"灵动通知显示失败: {ex.Message}", LogHelper.LogType.Error);
                    NotificationCenterService.NotifyCurrentClosed();
                }
            }));
        }

        private bool IsNotificationSuppressedByDictationDoNotDisturb()
        {
            var notification = Settings?.Notification;
            if (notification?.IsDictationDoNotDisturbEnabled != true) return false;

            if (notification.IsDictationDoNotDisturbInPPTEnabled && IsInPPTPresentationMode)
            {
                return true;
            }

            return notification.IsDictationDoNotDisturbInWhiteboardEnabled && currentMode == 1;
        }

        private void DynamicNotification_Closed(object sender, EventArgs e)
        {
            NotificationCenterService.NotifyCurrentClosed();
        }

        private void ApplyDynamicNotificationPlacement(NotificationMessage message = null)
        {
            if (DynamicNotification == null) return;

            var anchor = DynamicNotificationAnchor.TopCenter;

            if (message?.Source == "ppt-mode-prompt")
            {
                anchor = DynamicNotificationAnchor.FloatingBarAbove;
            }
            else
            {
                switch (Settings?.Notification?.Placement)
                {
                    case "TopLeft":
                        anchor = DynamicNotificationAnchor.TopLeft;
                        break;
                    case "TopRight":
                        anchor = DynamicNotificationAnchor.TopRight;
                        break;
                    case "FloatingBarAbove":
                        anchor = DynamicNotificationAnchor.FloatingBarAbove;
                        break;
                }
            }

            _dynamicNotificationAnchor =
                anchor == DynamicNotificationAnchor.FloatingBarAbove
                && !CanPlaceDynamicNotificationAboveFloatingBar()
                    ? DynamicNotificationAnchor.TopCenter
                    : anchor;
            SyncDynamicNotificationHostPlacement();
        }

        private bool CanPlaceDynamicNotificationAboveFloatingBar()
        {
            // 收纳或收纳动画期间浮动栏已移出可用区域且白板未开启，保留默认的顶部居中位置，避免通知跟随到屏幕外。
            if (ViewboxFloatingBar == null ||
                (ViewboxFloatingBar.Visibility != Visibility.Visible
                 && BlackboardCenterSide.Visibility != Visibility.Visible) ||
                (isFloatingBarFolded && BlackboardCenterSide.Visibility != Visibility.Visible) ||
                (isFloatingBarChangingHideMode && BlackboardCenterSide.Visibility != Visibility.Visible) ||
                (BlackboardCenterSide.ActualWidth < 1 && isFloatingBarFolded) ||
                (BlackboardCenterSide.ActualHeight < 1 && isFloatingBarFolded))
            {
                return false;
            }
            return true;
        }

        private void SyncDynamicNotificationHostPlacement()
        {
            if (DynamicNotification == null || _dynamicNotificationHostWindow == null)
                return;

            double width = _dynamicNotificationHostWindow.ActualWidth > 1
                ? _dynamicNotificationHostWindow.ActualWidth
                : (DynamicNotification.Width > 0 ? DynamicNotification.Width : 460);
            double height = _dynamicNotificationHostWindow.ActualHeight > 1
                ? _dynamicNotificationHostWindow.ActualHeight
                : (DynamicNotification.ActualHeight > 1
                    ? DynamicNotification.ActualHeight
                    : (DynamicNotification.DesiredSize.Height > 1
                        ? DynamicNotification.DesiredSize.Height
                        : 72));

            double left;
            double top = 0;

            if (_dynamicNotificationAnchor == DynamicNotificationAnchor.FloatingBarAbove)
            {
                if (TryComputeDynamicNotificationFloatingBarBounds(width, height, out left, out top))
                {
                    _dynamicNotificationHostWindow.SetOwnerRelativePosition(left, top);
                    return;
                }
                _dynamicNotificationAnchor = DynamicNotificationAnchor.TopCenter;
            }

            switch (_dynamicNotificationAnchor)
            {
                case DynamicNotificationAnchor.TopLeft:
                    left = 16;
                    break;
                case DynamicNotificationAnchor.TopRight:
                    left = ActualWidth - width - 16;
                    break;
                default:
                    left = (ActualWidth - width) / 2;
                    break;
            }

            left = Math.Clamp(left, 0, Math.Max(0, ActualWidth - width));
            top = Math.Clamp(top, 0, Math.Max(0, ActualHeight - height));
            _dynamicNotificationHostWindow.SetOwnerRelativePosition(left, top);
        }

        private bool TryComputeDynamicNotificationFloatingBarBounds(
            double notificationWidth,
            double notificationHeight,
            out double left,
            out double top)
        {
            left = 0;
            top = 0;
            try
            {
                if (BlackboardCenterSide.Visibility == Visibility.Visible)
                {
                    //进白板了
                    var topLeft = BlackboardCenterSide.TranslatePoint(new Point(0, 0), this);
                    var bottomRight = BlackboardCenterSide.TranslatePoint(
                        new Point(BlackboardCenterSide.ActualWidth, BlackboardCenterSide.ActualHeight), this);
                    left = (topLeft.X + bottomRight.X) / 2 - notificationWidth / 2;
                    top = topLeft.Y - notificationHeight - 12;
                    left = Math.Max(12, Math.Min(ActualWidth - notificationWidth - 12, left));
                    top = Math.Max(12, top);
                    return true;
                }

                var position = GetFloatingBarBoundsInMainWindow().TopLeft;
                // 浮动栏的 ActualWidth 不包含 LayoutTransform 缩放，使用视觉宽度定位通知。
                double floatingBarWidth = GetFloatingBarScaledWidth();
                left = position.X + floatingBarWidth / 2 - notificationWidth / 2;
                top = position.Y - notificationHeight - 12;

                left = Math.Max(12, Math.Min(ActualWidth - notificationWidth - 12, left));
                top = Math.Max(12, top);
                return true;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Notification] 计算通知悬浮栏位置失败: {ex.Message}", LogHelper.LogType.Info);
                return false;
            }
        }
        private void OnAnnouncementUnreadCountChanged()
        {
            if (_startupUnreadNotificationShown) return;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_startupUnreadNotificationShown) return;
                ShowStartupUnreadNotification();
            }));
        }

        private void ShowStartupUnreadNotification()
        {
            try
            {
                if (_startupUnreadNotificationShown) return;
                _startupUnreadNotificationShown = true;

                var count = AnnouncementService.GetUnreadCount(Settings);
                if (count <= 0) return;

                NotificationCenterService.Enqueue(new NotificationMessage
                {
                    Id = "startup-unread-announcements",
                    Type = NotificationMessageType.Reminder,
                    Level = NotificationMessageLevel.Normal,
                    Title = AnnouncementStrings.StartupUnreadTitle,
                    Summary = string.Format(AnnouncementStrings.StartupUnreadSummary, count),
                    ActionText = AnnouncementStrings.StartupUnreadAction,
                    Icon = "Info",
                    DisplaySeconds = 8,
                    Priority = 50,
                    Source = "startup-unread",
                    ProviderId = "announcement",
                    Action = () =>
                    {
                        try
                        {
                            var window = new AnnouncementCenterWindow { Owner = this };
                            window.Show();
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile($"打开公告中心失败: {ex.Message}", LogHelper.LogType.Warning);
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"启动未读公告通知失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        private void ShowLegacyNotification(string notice, int displaySeconds)
        {
            try
            {
                if (TextBlockNotice == null || GridNotifications == null)
                {
                    NotificationCenterService.NotifyCurrentClosed();
                    return;
                }

                lastNotificationShowTime = Environment.TickCount;
                notificationShowTime = Math.Max(1, displaySeconds) * 1000;
                TextBlockNotice.Text = notice;
                AnimationsHelper.ShowWithSlideFromBottomAndFade(GridNotifications);

                new Thread(() =>
                {
                    Thread.Sleep(notificationShowTime + 300);
                    if (Environment.TickCount - lastNotificationShowTime >= notificationShowTime)
                    {
                        Application.Current.Dispatcher.Invoke(() =>
                        {
                            AnimationsHelper.HideWithSlideAndFade(GridNotifications);
                            NotificationCenterService.NotifyCurrentClosed();
                        });
                    }
                }).Start();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"ShowNotification 异常: {ex.Message}", LogHelper.LogType.Error);
                NotificationCenterService.NotifyCurrentClosed();
            }
        }
    }
}
