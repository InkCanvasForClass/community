using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ink_Canvas.Windows.SettingsViews.Handy
{
    /// <summary>
    /// hc:ComboBox 的下拉层（Popup 里的 dropDownBorder）绑定的是页面级半透明 RegionBrush，
    /// 叠在内容上几乎看不清。这里在下拉打开时把弹层底色换成不透明度更高的同色刷子，
    /// 关闭后清掉本地值、恢复模板原来的 DynamicResource 绑定；不截屏、不做模糊。
    /// WPF ComboBox 的 DropDownOpened/DropDownClosed 是普通 CLR 事件，
    /// 没有对应的 RoutedEvent，所以只能在页面加载后逐个 ComboBox 订阅。
    /// </summary>
    internal static class SettingsComboBoxDropDown
    {
        private const string DropDownBrushKey = "SettingsComboBoxDropDownBrush";

        private static readonly ConditionalWeakTable<ComboBox, object> AttachedCombos =
            new ConditionalWeakTable<ComboBox, object>();

        private static readonly object AttachMarker = new object();

        public static void Attach(SettingsPage page)
        {
            if (page == null) return;

            page.Loaded += OnPageLoaded;
            page.Unloaded += OnPageUnloaded;

            // 折叠卡片/未选中 Tab 里的 ComboBox 在页面 Loaded 时还没生成，
            // 下拉打开前一定先有输入事件，因此按需附加，避免漏挂导致弹层背景透明。
            page.PreviewMouseDown += OnPagePreviewInput;
            page.PreviewTouchDown += OnPagePreviewInput;
            page.PreviewStylusDown += OnPagePreviewInput;
            page.PreviewKeyDown += OnPagePreviewKeyDown;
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
                page.Loaded -= OnPageLoaded;
                page.Unloaded -= OnPageUnloaded;
                page.PreviewMouseDown -= OnPagePreviewInput;
                page.PreviewTouchDown -= OnPagePreviewInput;
                page.PreviewStylusDown -= OnPagePreviewInput;
                page.PreviewKeyDown -= OnPagePreviewKeyDown;
                DetachCombos(page);
            }
        }

        private static void OnPagePreviewInput(object sender, InputEventArgs e)
        {
            AttachComboFromSource(e.OriginalSource as DependencyObject);
        }

        private static void OnPagePreviewKeyDown(object sender, KeyEventArgs e)
        {
            // 键盘展开（Alt+↓ / F4）时焦点控件不一定是 ComboBox，需要向上找。
            if (e.Key != Key.F4 &&
                !(e.Key == Key.Down && (Keyboard.Modifiers & ModifierKeys.Alt) != 0))
            {
                return;
            }

            AttachComboFromSource(Keyboard.FocusedElement as DependencyObject);
        }

        private static void AttachComboFromSource(DependencyObject node)
        {
            while (node != null)
            {
                if (node is ComboBox combo)
                {
                    AttachCombo(combo);
                    return;
                }

                node = GetParent(node);
            }
        }

        private static DependencyObject GetParent(DependencyObject node)
        {
            if (node is Visual || node is System.Windows.Media.Media3D.Visual3D)
            {
                return VisualTreeHelper.GetParent(node);
            }

            if (node is FrameworkContentElement contentElement)
            {
                return contentElement.Parent;
            }

            return LogicalTreeHelper.GetParent(node);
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
                ResetBorder(combo);
                combo.DropDownOpened -= Combo_DropDownOpened;
                combo.DropDownClosed -= Combo_DropDownClosed;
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

            // 与工具栏弹层里的 ComboBox 保持一致：关掉系统长按/Flicks 反馈，
            // 避免触摸屏上首下点击被手势识别拖延或吞掉。
            Ink_Canvas.Controls.TapClickHelper.DisableStylusGestures(combo);

            combo.DropDownOpened += Combo_DropDownOpened;
            combo.DropDownClosed += Combo_DropDownClosed;
        }

        private static void Combo_DropDownOpened(object sender, EventArgs e)
        {
            if (sender is not ComboBox combo) return;

            // 下拉层宿主在独立 Popup 窗口里，首次触摸时再禁用系统手势已经偏晚，
            // 这里按工具栏弹层的做法在打开时就把 Popup 与 PopupRoot 配好。
            if (combo.Template?.FindName("PART_Popup", combo) is System.Windows.Controls.Primitives.Popup popup)
            {
                Ink_Canvas.Controls.TapClickHelper.ConfigurePopupForTouch(popup);
            }

            // 弹层在 DropDownOpened 之后才完成布局，延后一帧再改底色。
            combo.Dispatcher.BeginInvoke(new Action(() => ApplyBorder(combo)), DispatcherPriority.Background);
        }

        private static void Combo_DropDownClosed(object sender, EventArgs e)
        {
            if (sender is ComboBox combo)
            {
                ResetBorder(combo);
            }
        }

        private static void ApplyBorder(ComboBox combo)
        {
            var border = FindDropDownBorder(combo);
            if (border == null) return;

            var page = FindPage(combo);
            var brush = page?.TryFindResource(DropDownBrushKey) as Brush;
            if (brush == null)
            {
                var dark = SettingsSurfaceResources.CurrentIsDark;
                brush = new SolidColorBrush(dark
                    ? Color.FromArgb(0xC8, 0x1C, 0x1C, 0x1C)
                    : Color.FromArgb(0xD4, 0xFA, 0xFA, 0xFA));
                brush.Freeze();
            }

            border.Background = brush;
        }

        private static void ResetBorder(ComboBox combo)
        {
            var border = FindDropDownBorder(combo);
            border?.ClearValue(Border.BackgroundProperty);
        }

        private static Border FindDropDownBorder(ComboBox combo)
        {
            if (combo?.Template == null) return null;

            if (combo.Template.FindName("dropDownBorder", combo) is Border border)
            {
                return border;
            }

            var popup = combo.Template.FindName("PART_Popup", combo) as System.Windows.Controls.Primitives.Popup;
            return popup?.Child as Border;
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
    }
}
