using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Ink_Canvas.Windows;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// Single placement policy for toolbar popups.
    ///
    /// Floating toolbars place menus on the side opposite their dock edge and keep the
    /// popup centered on the trigger button. Board toolbar and plugin menus use the same
    /// centered above/below candidates. The callback reads PlacementTarget at open time,
    /// so shared popups (for example roaming) work when their trigger changes between the
    /// floating toolbar and the board toolbar.
    /// </summary>
    internal static class ToolbarPopupPlacementHelper
    {
        private const double Gap = 8.0;

        private static readonly ConditionalWeakTable<Popup, object> ConfiguredPopups =
            new ConditionalWeakTable<Popup, object>();

        public static void Configure(Popup popup)
        {
            if (popup == null) return;
            if (ConfiguredPopups.TryGetValue(popup, out _)) return;

            ConfiguredPopups.Add(popup, new object());
            popup.Placement = PlacementMode.Custom;
            popup.CustomPopupPlacementCallback = (popupSize, targetSize, offset) =>
                CreatePlacements(popup.PlacementTarget as FrameworkElement, popupSize, targetSize);
        }

        internal static CustomPopupPlacement[] CreatePlacements(
            FrameworkElement target,
            Size popupSize,
            Size targetSize)
        {
            if (!IsFiniteSize(popupSize) || !IsFiniteSize(targetSize))
                return new[] { new CustomPopupPlacement(new Point(), PopupPrimaryAxis.Vertical) };

            if (IsFloatingToolbarTarget(target))
                return CreateFloatingToolbarPlacements(popupSize, targetSize);

            return CreateCenteredVerticalPlacements(popupSize, targetSize);
        }

        private static CustomPopupPlacement[] CreateFloatingToolbarPlacements(
            Size popupSize,
            Size targetSize)
        {
            var appearance = Ink_Canvas.MainWindow.Settings?.Appearance;
            bool verticalToolbar = appearance?.ToolbarPosition is ToolbarPosition.Top or ToolbarPosition.Bottom;

            if (verticalToolbar)
            {
                double y = (targetSize.Height - popupSize.Height) / 2.0;
                var left = new CustomPopupPlacement(
                    new Point(-popupSize.Width - Gap, y),
                    PopupPrimaryAxis.Horizontal);
                var right = new CustomPopupPlacement(
                    new Point(targetSize.Width + Gap, y),
                    PopupPrimaryAxis.Horizontal);

                return appearance?.VerticalToolbarDockEdge == VerticalToolbarDockEdge.Left
                    ? new[] { right, left }
                    : new[] { left, right };
            }

            double x = (targetSize.Width - popupSize.Width) / 2.0;
            var above = new CustomPopupPlacement(
                new Point(x, -popupSize.Height - Gap),
                PopupPrimaryAxis.Vertical);
            var below = new CustomPopupPlacement(
                new Point(x, targetSize.Height + Gap),
                PopupPrimaryAxis.Vertical);

            return appearance?.HorizontalToolbarDockEdge == HorizontalToolbarDockEdge.Top
                ? new[] { below, above }
                : new[] { above, below };
        }

        private static CustomPopupPlacement[] CreateCenteredVerticalPlacements(
            Size popupSize,
            Size targetSize)
        {
            double x = (targetSize.Width - popupSize.Width) / 2.0;
            return new[]
            {
                new CustomPopupPlacement(
                    new Point(x, -popupSize.Height - Gap),
                    PopupPrimaryAxis.Vertical),
                new CustomPopupPlacement(
                    new Point(x, targetSize.Height + Gap),
                    PopupPrimaryAxis.Vertical)
            };
        }

        private static bool IsFloatingToolbarTarget(FrameworkElement target)
        {
            if (target == null) return false;
            if (Window.GetWindow(target) is FloatingToolbarWindow) return true;

            DependencyObject current = target;
            while (current != null)
            {
                if (current is FloatingToolbarWindow) return true;
                if (current is FrameworkElement element &&
                    (string.Equals(element.Name, "StackPanelFloatingBarRoot", StringComparison.Ordinal) ||
                     string.Equals(element.Name, "ViewboxFloatingBar", StringComparison.Ordinal)))
                    return true;

                current = current is Visual || current is Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }

            return false;
        }

        private static bool IsFiniteSize(Size size)
            => double.IsFinite(size.Width) && double.IsFinite(size.Height)
               && size.Width >= 0 && size.Height >= 0;
    }
}
