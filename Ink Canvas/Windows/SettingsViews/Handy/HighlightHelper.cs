using System;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Ink_Canvas.Helpers;

namespace Ink_Canvas.Windows.SettingsViews.Handy
{
    /// <summary>
    /// 设置项高亮：在目标元素上闪两次橙色边框（无 AdornerLayer 时退化为发光效果）。
    /// 从旧壳的 FlashHighlight 移植，去掉 iNKORE 依赖。
    /// </summary>
    internal static class HighlightHelper
    {
        internal static void Flash(FrameworkElement target)
        {
            if (target == null) return;

            try
            {
                target.BringIntoView();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Settings/Handy] 高亮前滚动失败: {ex.Message}", LogHelper.LogType.Info);
            }

            target.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    var layer = AdornerLayer.GetAdornerLayer(target);
                    if (layer == null)
                    {
                        FlashWithEffect(target);
                        return;
                    }

                    var adorner = new HighlightAdorner(target);
                    layer.Add(adorner);

                    var count = 0;
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                    timer.Tick += (s, e) =>
                    {
                        try
                        {
                            count++;
                            if (count == 1 || count == 3)
                            {
                                adorner.Visibility = Visibility.Hidden;
                            }
                            else if (count == 2)
                            {
                                adorner.Visibility = Visibility.Visible;
                            }
                            else if (count >= 4)
                            {
                                timer.Stop();
                                layer.Remove(adorner);
                            }
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile($"[Settings/Handy] 高亮闪烁失败: {ex.Message}", LogHelper.LogType.Info);
                        }
                    };
                    timer.Start();
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[Settings/Handy] 挂载高亮装饰器失败: {ex.Message}", LogHelper.LogType.Info);
                }
            }), DispatcherPriority.Background);
        }

        private static void FlashWithEffect(FrameworkElement target)
        {
            try
            {
                var originalEffect = target.Effect;
                DropShadowEffect MakeGlow() => new DropShadowEffect
                {
                    Color = Colors.OrangeRed,
                    BlurRadius = 30,
                    ShadowDepth = 0,
                    Opacity = 1
                };

                target.Effect = MakeGlow();
                var count = 0;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                timer.Tick += (s, e) =>
                {
                    count++;
                    if (count == 1 || count == 3)
                    {
                        target.Effect = originalEffect;
                    }
                    else if (count == 2)
                    {
                        target.Effect = MakeGlow();
                    }
                    else
                    {
                        timer.Stop();
                        target.Effect = originalEffect;
                    }
                };
                timer.Start();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Settings/Handy] 高亮效果退路失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        private sealed class HighlightAdorner : Adorner
        {
            private readonly Pen _pen;
            private readonly Brush _fill;

            internal HighlightAdorner(UIElement adornedElement) : base(adornedElement)
            {
                _pen = new Pen(new SolidColorBrush(Color.FromRgb(255, 140, 0)), 3);
                _pen.Freeze();
                _fill = new SolidColorBrush(Color.FromArgb(40, 255, 140, 0));
                _fill.Freeze();
                IsHitTestVisible = false;
            }

            protected override void OnRender(DrawingContext drawingContext)
            {
                var rect = new Rect(new Point(0, 0), AdornedElement.RenderSize);
                drawingContext.DrawRectangle(_fill, _pen, rect);
            }
        }
    }
}
