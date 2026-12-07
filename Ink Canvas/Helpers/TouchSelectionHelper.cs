using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 为独立 PopupRoot / 设置页里的 ComboBox、开关类控件补上「首下触摸即生效」。
    /// <para>
    /// 这些原生控件依赖 WPF 的触摸提升，在弹层（独立 HwndSource）或首次接触时经常只完成
    /// 窗口激活而不触发控件本身，表现为必须点两下。这里在 Preview 的触摸/笔阶段直接驱动
    /// 控件状态，并在同一轻点结束后的短时间内吞掉提升出来的鼠标事件，避免原生控件再响应一次。
    /// </para>
    /// </summary>
    internal static class TouchSelectionHelper
    {
        private const double TapToleranceDip = 12.0;
        /// <summary>触摸/笔处理完后吞掉提升鼠标事件的时长。</summary>
        private const long PromotedMouseSuppressMs = 600;
        /// <summary>同一根手指的 Touch/Stylus 两套 Down 事件的配对窗口。</summary>
        private const long CounterpartDownWindowMs = 250;

        private const int KindNone = 0;
        private const int KindTouch = 1;
        private const int KindStylus = 2;

        private static readonly DependencyProperty InitializedProperty = DependencyProperty.RegisterAttached(
            "TouchSelectionInitialized",
            typeof(bool),
            typeof(TouchSelectionHelper),
            new PropertyMetadata(false));

        private sealed class TapState
        {
            public int Kind;
            public int Id = -1;
            public Point DownPoint;
            public long LastDownTick;
            public long SuppressMouseUntil;
            public Action OnDown;
            public Action OnUp;
        }

        /// <summary>遍历逻辑/视觉树，给 ComboBox、开关类控件挂接触摸轻点支持（幂等）。</summary>
        public static void AddTouchSupportToAll(DependencyObject root)
        {
            if (root == null) return;

            var visited = new HashSet<DependencyObject>();
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (current == null || !visited.Add(current)) continue;

                switch (current)
                {
                    case ComboBox combo:
                        AttachComboBox(combo);
                        break;
                    case ComboBoxItem comboBoxItem:
                        AttachComboBoxItem(comboBoxItem);
                        break;
                    case iNKORE.UI.WPF.Modern.Controls.ToggleSwitch toggleSwitch:
                        AttachTap(toggleSwitch, null, () => toggleSwitch.IsOn = !toggleSwitch.IsOn);
                        break;
                    case Ink_Canvas.Windows.SettingsViews.Handy.Switch handySwitch:
                        AttachTap(handySwitch, null, () => handySwitch.IsOn = !handySwitch.IsOn);
                        break;
                    case CheckBox checkBox:
                        AttachTap(checkBox, null, () => checkBox.IsChecked = !(checkBox.IsChecked ?? false));
                        break;
                    case RadioButton radioButton:
                        AttachTap(radioButton, null, () => radioButton.IsChecked = true);
                        break;
                }

                if (current is Visual)
                {
                    int childCount = VisualTreeHelper.GetChildrenCount(current);
                    for (int i = 0; i < childCount; i++)
                        queue.Enqueue(VisualTreeHelper.GetChild(current, i));
                }

                foreach (var child in LogicalTreeHelper.GetChildren(current))
                {
                    if (child is DependencyObject childObject)
                        queue.Enqueue(childObject);
                }
            }
        }

        private static void AttachComboBox(ComboBox combo)
        {
            if (combo == null) return;
            if ((bool)combo.GetValue(InitializedProperty)) return;

            // ComboBox 原生就是按下展开/收起，放在 Down 阶段执行更接近鼠标行为。
            AttachTap(combo, () => combo.IsDropDownOpen = !combo.IsDropDownOpen, null);

            if (combo.IsLoaded) HookComboBoxDropDown(combo);
            else combo.Loaded += (_, _) => HookComboBoxDropDown(combo);
            combo.DropDownOpened += (_, _) => combo.Dispatcher.BeginInvoke(
                new Action(() => HookComboBoxDropDown(combo)), DispatcherPriority.Loaded);
        }

        /// <summary>
        /// 下拉层是 ComboBox 自己创建的独立 Popup，ComboBoxItem 不在页面视觉树里，
        /// 必须等下拉打开后再单独挂接，否则选项同样要点两下。
        /// </summary>
        private static void HookComboBoxDropDown(ComboBox combo)
        {
            if (combo?.Template == null) return;
            if (combo.Template.FindName("PART_Popup", combo) is not Popup popup) return;
            if ((bool)popup.GetValue(InitializedProperty)) return;
            popup.SetValue(InitializedProperty, true);

            popup.Opened += (_, _) =>
            {
                var dispatcher = popup.Dispatcher;
                if (dispatcher == null) return;
                dispatcher.BeginInvoke(new Action(() =>
                {
                    if (popup.Child != null) AddTouchSupportToAll(popup.Child);
                }), DispatcherPriority.Loaded);
            };
        }

        private static void AttachComboBoxItem(ComboBoxItem item)
        {
            AttachTap(item, null, () =>
            {
                if (ItemsControl.ItemsControlFromItemContainer(item) is ComboBox combo)
                {
                    int index = combo.ItemContainerGenerator.IndexFromContainer(item);
                    if (index >= 0) combo.SelectedIndex = index;
                    combo.IsDropDownOpen = false;
                }
                else if (ItemsControl.ItemsControlFromItemContainer(item) is ListBox listBox)
                {
                    listBox.SelectedItem = item;
                }
            });
        }

        /// <summary>
        /// 只处理触摸与笔：真实鼠标完全保持原生行为，不做任何拦截。
        /// </summary>
        private static void AttachTap(FrameworkElement element, Action onDown, Action onUp)
        {
            if (element == null) return;
            if ((bool)element.GetValue(InitializedProperty)) return;
            element.SetValue(InitializedProperty, true);

            var state = new TapState { OnDown = onDown, OnUp = onUp };

            element.PreviewStylusDown += (_, e) =>
            {
                if (!element.IsEnabled) return;
                Begin(element, state, KindStylus, e.StylusDevice?.Id ?? -1, e.GetPosition(element));
                if (state.Kind == KindStylus)
                {
                    try { element.CaptureStylus(); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                }
                e.Handled = true;
            };

            element.PreviewTouchDown += (_, e) =>
            {
                if (!element.IsEnabled) return;
                Begin(element, state, KindTouch, e.TouchDevice?.Id ?? -1, e.GetTouchPoint(element).Position);
                if (state.Kind == KindTouch && e.TouchDevice != null)
                {
                    try { element.CaptureTouch(e.TouchDevice); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                }
                e.Handled = true;
            };

            element.PreviewStylusUp += (_, e) =>
            {
                if (state.Kind == KindNone) return;
                if (state.Kind == KindStylus && state.Id >= 0
                    && e.StylusDevice != null && state.Id != e.StylusDevice.Id) return;
                Complete(element, state, e.GetPosition(element));
                e.Handled = true;
            };

            element.PreviewTouchUp += (_, e) =>
            {
                if (state.Kind == KindNone) return;
                if (state.Kind == KindTouch && state.Id >= 0
                    && e.TouchDevice != null && state.Id != e.TouchDevice.Id) return;
                Complete(element, state, e.GetTouchPoint(element).Position);
                e.Handled = true;
            };

            // 提升鼠标事件在冒泡的类处理器之前被隧道拦截，
            // 原生 ComboBox / ToggleButton 不会再对同一次轻点响应第二次。
            element.PreviewMouseDown += (_, e) => GuardPromotedMouse(state, e);
            element.PreviewMouseUp += (_, e) => GuardPromotedMouse(state, e);
            element.PreviewMouseLeftButtonDown += (_, e) => GuardPromotedMouse(state, e);
            element.PreviewMouseLeftButtonUp += (_, e) => GuardPromotedMouse(state, e);
        }

        private static void Begin(FrameworkElement element, TapState state, int kind, int id, Point point)
        {
            long now = Environment.TickCount64;

            if (state.Kind != KindNone)
            {
                // 同一根手指会先后提升出 Touch 与 Stylus 两套 Down：
                // 保留先到的会话，只续期鼠标抑制，不能当成第二次按下。
                if (kind != state.Kind && now - state.LastDownTick <= CounterpartDownWindowMs)
                {
                    state.SuppressMouseUntil = now + PromotedMouseSuppressMs;
                    return;
                }
                ReleaseCaptures(element, state);
            }

            state.Kind = kind;
            state.Id = id;
            state.DownPoint = point;
            state.LastDownTick = now;
            state.SuppressMouseUntil = now + PromotedMouseSuppressMs;
            state.OnDown?.Invoke();
        }

        private static void Complete(FrameworkElement element, TapState state, Point upPoint)
        {
            var downPoint = state.DownPoint;
            var onUp = state.OnUp;
            ReleaseCaptures(element, state);
            state.SuppressMouseUntil = Environment.TickCount64 + PromotedMouseSuppressMs;

            if (onUp != null && IsWithinTapBounds(element, downPoint, upPoint))
                onUp();
        }

        private static void ReleaseCaptures(FrameworkElement element, TapState state)
        {
            state.Kind = KindNone;
            state.Id = -1;

            try
            {
                if (element.IsStylusCaptured) element.ReleaseStylusCapture();
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            try
            {
                if (element.AreAnyTouchesCaptured) element.ReleaseAllTouchCaptures();
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        private static void GuardPromotedMouse(TapState state, MouseEventArgs e)
        {
            if (Environment.TickCount64 <= state.SuppressMouseUntil)
                e.Handled = true;
        }

        private static bool IsWithinTapBounds(UIElement element, Point downPoint, Point upPoint)
        {
            var size = element.RenderSize;
            if (size.Width > 0 && size.Height > 0)
            {
                var expanded = new Rect(
                    -TapToleranceDip,
                    -TapToleranceDip,
                    size.Width + TapToleranceDip * 2,
                    size.Height + TapToleranceDip * 2);
                return expanded.Contains(upPoint);
            }

            return (upPoint - downPoint).Length <= TapToleranceDip;
        }
    }
}
