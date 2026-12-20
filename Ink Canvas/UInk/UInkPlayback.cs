using System;
using System.Windows;
using System.Windows.Controls;
using Ink_Canvas.Controls;

namespace Ink_Canvas.UInk
{
    internal static class UInkPlayback
    {
        internal static void Configure(CanvasMediaControl control, string path, UInkMedia media,
            Action ready, Action<Exception> failed)
        {
            var player = control.MediaPlayer;
            var source = new Uri(path, UriKind.Absolute);
            bool unavailable = false;
            // MEDIA-10/11：等媒体打开后才读时长、定位及应用自动播放。
            player.MediaOpened += (_, _) =>
            {
                if (!control.IsLoaded || unavailable || player.Source == null) return;
                try
                {
                    double speed = media.PlaybackRate > 0 && float.IsFinite(media.PlaybackRate) ? media.PlaybackRate : 1;
                    // 控件的下拉列表只收录常用倍率，清除预设选择后可使用其自定义倍率值。
                    if (control.FindName("SpeedComboBox") is ComboBox speeds) speeds.SelectedIndex = -1;
                    control.SetPlaybackRate(speed);
                    try { player.SpeedRatio = speed; }
                    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException) { }
                    control.SetVolumeLevel(Math.Clamp(media.Volume, 0, 1));
                    var position = StartPosition(media.StartTime, player.NaturalDuration);
                    control.SetPlaybackPosition(position);
                    ready();
                    if (media.Autoplay && (!player.NaturalDuration.HasTimeSpan || position < player.NaturalDuration.TimeSpan))
                        Play(control);
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException)
                {
                    // 平台可能拒绝起播，文档和控件仍可用。
                }
            };
            if (media.Loop)
            {
                player.MediaEnded += (_, _) =>
                {
                    if (control.IsLoaded && !unavailable && player.Source != null)
                    {
                        control.SetPlaybackPosition(TimeSpan.Zero);
                        Play(control);
                    }
                };
            }
            player.MediaFailed += (_, args) =>
            {
                if (unavailable || player.Source == null) return;
                unavailable = true;
                failed(args.ErrorException);
            };

            control.Loaded += (_, _) =>
            {
                if (unavailable) return;
                // 白板翻页会关闭播放器。重新挂回同一历史元素时打开同一份缓存资源。
                if (player.Source == null) player.Source = source;
                control.PausePlayback();
            };
            control.Unloaded += (_, _) =>
            {
                control.PausePlayback();
                player.Close();
                player.Source = null;
            };
        }

        internal static TimeSpan StartPosition(double seconds, Duration duration)
        {
            if (!double.IsFinite(seconds) || seconds <= 0) return TimeSpan.Zero;
            if (duration.HasTimeSpan && seconds >= duration.TimeSpan.TotalSeconds) return duration.TimeSpan;
            if (seconds >= TimeSpan.MaxValue.TotalSeconds) return TimeSpan.MaxValue;
            return TimeSpan.FromSeconds(seconds);
        }

        private static void Play(CanvasMediaControl control)
        {
            // 经控件自己的播放入口同步按钮和进度状态。
            if (control.FindName("PlayPauseButton") is Button button)
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
    }
}
