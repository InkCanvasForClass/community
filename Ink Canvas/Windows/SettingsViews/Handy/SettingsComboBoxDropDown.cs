using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Ink_Canvas.Windows.SettingsViews.Handy
{
    /// <summary>
    /// 给 hc:ComboBox 的下拉层做“磨砂玻璃”效果：不模糊整页，
    /// 只在下拉打开时把下拉区域背后的页面内容截下来、做高斯模糊后垫在下拉内容下面。
    /// WPF 的 Popup 是独立的 layered 窗口，DWM 亚克力在这种窗口上不生效，
    /// 所以用“截图 + 模糊”复刻同样的观感；关闭下拉时恢复模板原来的子元素。
    /// 注意：WPF ComboBox 的 DropDownOpened/DropDownClosed 是普通 CLR 事件，
    /// 没有对应的 RoutedEvent，所以只能在页面加载后逐个 ComboBox 订阅。
    /// </summary>
    internal static class SettingsComboBoxDropDown
    {
        private const double BlurRadius = 18;
        private const int BlurPadding = 24;

        private static readonly ConditionalWeakTable<ComboBox, object> AttachedCombos =
            new ConditionalWeakTable<ComboBox, object>();

        private static readonly ConditionalWeakTable<ComboBox, DropDownFrost> Frosts =
            new ConditionalWeakTable<ComboBox, DropDownFrost>();

        private static readonly object AttachMarker = new object();

        private sealed class DropDownFrost
        {
            public Border Border;
            public Grid Host;
            public UIElement OriginalChild;
            public Brush OriginalBackground;
            public bool HadLocalBackground;
        }

        public static void Attach(SettingsPage page)
        {
            if (page == null) return;

            page.Loaded += OnPageLoaded;
            page.Unloaded += OnPageUnloaded;
        }

        private static void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is SettingsPage page)
            {
                AttachCombos(page);
            }
        }

        private static void OnPageUnloaded(object sender, RoutedEventArgs e)
        {
            if (sender is SettingsPage page)
            {
                DetachCombos(page);
            }
        }

        private static void AttachCombos(DependencyObject root)
        {
            if (root == null) return;

            if (root is ComboBox combo)
            {
                AttachCombo(combo);
            }

            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                AttachCombos(VisualTreeHelper.GetChild(root, i));
            }
        }

        private static void DetachCombos(DependencyObject root)
        {
            if (root == null) return;

            if (root is ComboBox combo)
            {
                RemoveFrost(combo);
            }

            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                DetachCombos(VisualTreeHelper.GetChild(root, i));
            }
        }

        private static void AttachCombo(ComboBox combo)
        {
            if (combo == null) return;
            if (!AttachedCombos.TryAdd(combo, AttachMarker)) return;

            combo.DropDownOpened += Combo_DropDownOpened;
            combo.DropDownClosed += Combo_DropDownClosed;
        }

        private static void Combo_DropDownOpened(object sender, EventArgs e)
        {
            if (sender is not ComboBox combo) return;
            ScheduleApplyFrost(combo, 0);
        }

        private static void Combo_DropDownClosed(object sender, EventArgs e)
        {
            RemoveFrost(sender as ComboBox);
        }

        private static void ScheduleApplyFrost(ComboBox combo, int attempt)
        {
            combo.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!combo.IsDropDownOpen) return;

                if (!ApplyFrost(combo) && attempt < 4)
                {
                    ScheduleApplyFrost(combo, attempt + 1);
                }
            }), DispatcherPriority.Background);
        }

        private static bool ApplyFrost(ComboBox combo)
        {
            var page = FindPage(combo);
            var border = FindDropDownBorder(combo);
            var popup = FindPopup(combo);
            var popupChild = popup?.Child as FrameworkElement;

            if (page == null || border == null || popupChild == null) return false;
            if (!popupChild.IsLoaded || popupChild.ActualWidth < 1 || popupChild.ActualHeight < 1) return false;

            RemoveFrost(combo);

            var width = border.ActualWidth > 1 ? border.ActualWidth : popupChild.ActualWidth;
            var height = border.ActualHeight > 1 ? border.ActualHeight : popupChild.ActualHeight;
            if (width < 1 || height < 1) return false;

            try
            {
                var snapshot = CaptureBlurredBackdrop(page, popupChild, width, height);
                if (snapshot == null) return false;

                var frost = new DropDownFrost
                {
                    Border = border,
                    OriginalChild = border.Child,
                    OriginalBackground = border.Background,
                    HadLocalBackground = border.ReadLocalValue(Border.BackgroundProperty) != DependencyProperty.UnsetValue
                };

                var image = new Image
                {
                    Source = snapshot,
                    Stretch = Stretch.Fill,
                    Width = width + BlurPadding * 2,
                    Height = height + BlurPadding * 2,
                    IsHitTestVisible = false
                };
                image.Effect = new BlurEffect
                {
                    Radius = BlurRadius,
                    KernelType = KernelType.Gaussian,
                    RenderingBias = RenderingBias.Performance
                };

                var canvas = new System.Windows.Controls.Canvas { IsHitTestVisible = false };
                System.Windows.Controls.Canvas.SetLeft(image, -BlurPadding);
                System.Windows.Controls.Canvas.SetTop(image, -BlurPadding);
                canvas.Children.Add(image);

                var host = new Grid { ClipToBounds = true };
                border.Child = null;
                if (frost.OriginalChild != null)
                {
                    host.Children.Add(frost.OriginalChild);
                }

                host.Children.Insert(0, canvas);
                border.Child = host;
                border.Background = Brushes.Transparent;
                frost.Host = host;

                Frosts.Add(combo, frost);
                return true;
            }
            catch (Exception)
            {
                RemoveFrost(combo);
                return false;
            }
        }

        private static ImageSource CaptureBlurredBackdrop(SettingsPage page, FrameworkElement anchor, double width, double height)
        {
            if (page.ActualWidth < 1 || page.ActualHeight < 1) return null;

            var dpi = VisualTreeHelper.GetDpi(page);

            // PointToScreen 返回物理像素，而下面的绘制坐标是 DIP，非 100% 缩放时必须换算，
            // 否则弹出的模糊层会整体偏移（缩放越大偏得越多）。
            var pagePoint = page.PointToScreen(new Point(0, 0));
            var popupPoint = anchor.PointToScreen(new Point(0, 0));
            var offsetX = (popupPoint.X - pagePoint.X) / dpi.DpiScaleX;
            var offsetY = (popupPoint.Y - pagePoint.Y) / dpi.DpiScaleY;
            var paddedWidth = width + BlurPadding * 2;
            var paddedHeight = height + BlurPadding * 2;

            var pageBitmap = new RenderTargetBitmap(
                Math.Max(1, (int)Math.Ceiling(page.ActualWidth * dpi.DpiScaleX)),
                Math.Max(1, (int)Math.Ceiling(page.ActualHeight * dpi.DpiScaleY)),
                96 * dpi.DpiScaleX,
                96 * dpi.DpiScaleY,
                PixelFormats.Pbgra32);
            pageBitmap.Render(page);

            var baseColor = SettingsSurfaceResources.CurrentIsDark
                ? Color.FromRgb(0x1C, 0x1C, 0x1C)
                : Color.FromRgb(0xFA, 0xFA, 0xFA);

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(baseColor), null, new Rect(0, 0, paddedWidth, paddedHeight));
                dc.DrawImage(pageBitmap, new Rect(BlurPadding - offsetX, BlurPadding - offsetY, page.ActualWidth, page.ActualHeight));
            }

            var result = new RenderTargetBitmap(
                Math.Max(1, (int)Math.Ceiling(paddedWidth * dpi.DpiScaleX)),
                Math.Max(1, (int)Math.Ceiling(paddedHeight * dpi.DpiScaleY)),
                96 * dpi.DpiScaleX,
                96 * dpi.DpiScaleY,
                PixelFormats.Pbgra32);
            result.Render(visual);
            result.Freeze();
            return result;
        }

        private static void RemoveFrost(ComboBox combo)
        {
            if (combo == null) return;
            if (!Frosts.TryGetValue(combo, out var frost)) return;

            Frosts.Remove(combo);

            if (frost.Border == null) return;

            try
            {
                // 恢复时原内容还挂在 host Grid 里，必须先断开逻辑父子关系，
                // 否则 Border.Child 赋值会抛“元素已经是另一个元素的逻辑子元素”。
                if (frost.Host != null && frost.OriginalChild != null &&
                    frost.Host.Children.Contains(frost.OriginalChild))
                {
                    frost.Host.Children.Remove(frost.OriginalChild);
                }

                frost.Border.Child = null;
                frost.Border.Child = frost.OriginalChild;

                if (frost.HadLocalBackground)
                {
                    frost.Border.Background = frost.OriginalBackground;
                }
                else
                {
                    frost.Border.ClearValue(Border.BackgroundProperty);
                }
            }
            catch (Exception)
            {
                // 下拉关闭时不能因为恢复失败把整个应用带崩，尽力还原即可。
                try
                {
                    frost.Border.Child = frost.OriginalChild;
                }
                catch (Exception)
                {
                }
            }
        }

        private static SettingsPage FindPage(DependencyObject node)
        {
            while (node != null)
            {
                if (node is SettingsPage page) return page;

                node = node is Visual || node is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(node)
                    : LogicalTreeHelper.GetParent(node);
            }

            return null;
        }

        private static Popup FindPopup(ComboBox combo)
        {
            var template = combo?.Template;
            return template?.FindName("PART_Popup", combo) as Popup;
        }

        /// <summary>从 hc:ComboBox 模板里取下拉边框（模板中的名字固定为 dropDownBorder）。</summary>
        private static Border FindDropDownBorder(ComboBox combo)
        {
            var template = combo?.Template;
            if (template == null) return null;

            if (template.FindName("dropDownBorder", combo) is Border namedBorder)
            {
                return namedBorder;
            }

            if (template.FindName("PART_Popup", combo) is Popup popup)
            {
                return popup.Child as Border;
            }

            return null;
        }
    }
}
