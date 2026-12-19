using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shell;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 用 WindowChrome 玻璃框承载已有圆角内容的窗口，避免为了圆角启用
    /// AllowsTransparency（整窗走 UpdateLayeredWindow 的低性能分层路径）。
    /// 内容根节点继续使用自身 Border.CornerRadius，圆角处由 DWM 露出下层窗口。
    /// </summary>
    internal static class RoundedWindowChrome
    {
        public static void Apply(Window window)
        {
            if (window == null) throw new ArgumentNullException(nameof(window));

            if (!DwmCompositionHelper.IsCompositionEnabled())
            {
                window.AllowsTransparency = true;
                return;
            }

            WindowChrome.SetWindowChrome(window, new WindowChrome
            {
                GlassFrameThickness = WindowChrome.GlassFrameCompleteThickness,
                CaptionHeight = 0,
                CornerRadius = new CornerRadius(0),
                ResizeBorderThickness = new Thickness(0)
            });

            var root = new FrameworkElementFactory(typeof(Border));
            root.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));

            var decorator = new FrameworkElementFactory(typeof(AdornerDecorator));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(UIElement.ClipToBoundsProperty, true);
            decorator.AppendChild(presenter);
            root.AppendChild(decorator);

            window.Template = new ControlTemplate
            {
                TargetType = typeof(Window),
                VisualTree = root
            };
            window.Background = Brushes.Transparent;
        }
    }
}
