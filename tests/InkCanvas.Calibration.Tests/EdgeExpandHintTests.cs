using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using Canvas = System.Windows.Controls.Canvas;
using System.Windows.Media.Imaging;
using Ink_Canvas;

namespace InkCanvas.Calibration.Tests
{
    /// <summary>边缘扩展提示的内侧跟随、伴生按钮和反向平移几何回归。</summary>
    internal static class EdgeExpandHintTests
    {
        private const double CanvasWidth = 1000;
        private const double CanvasHeight = 700;

        public static void RunAll()
        {
            Run(nameof(AllDirectionsPlaceButtonInsideWritingPoint), AllDirectionsPlaceButtonInsideWritingPoint);
            Run(nameof(CompanionSitsImmediatelyInsideMainButton), CompanionSitsImmediatelyInsideMainButton);
            Run(nameof(FirstEntryLabelUsesInnerCompanionSlot), FirstEntryLabelUsesInnerCompanionSlot);
            Run(nameof(CompanionGroupRemainsInsideCanvas), CompanionGroupRemainsInsideCanvas);
            Run(nameof(OppositeDirectionsReverseEveryExpansion), OppositeDirectionsReverseEveryExpansion);
            Run(nameof(UninitializedWindowCanClearHintHistory), UninitializedWindowCanClearHintHistory);
            Run(nameof(ChevronIconsHaveNoArrowShaft), ChevronIconsHaveNoArrowShaft);
            Run(nameof(ChevronIconRendersVisiblePixels), ChevronIconRendersVisiblePixels);
            Run(nameof(BoardEntryExpandAndStepwiseReturnFlow), BoardEntryExpandAndStepwiseReturnFlow);
        }

        private static void AllDirectionsPlaceButtonInsideWritingPoint()
        {
            foreach (var sample in DirectionSamples())
            {
                var layout = Layout(sample.Anchor, sample.Direction, default, false);
                var button = layout.ButtonBounds;
                Check(Math.Abs(button.Width - 40) < 0.001 && Math.Abs(button.Height - 40) < 0.001,
                    sample.Direction + ": hint must use a 40px circular hit area");
                CheckInside(button, sample.Direction + ": main button escaped canvas");

                var buttonCenter = Center(button);
                var delta = buttonCenter - sample.Anchor;
                Check(Math.Abs(delta.Length - 56) < 0.01,
                    sample.Direction + ": center must be 56px inward from the latest input point");
                CheckDirection(delta, sample.Direction);
                Check(!layout.CompanionBounds.HasValue,
                    sample.Direction + ": ordinary hint must not show a companion");
            }
        }

        private static void CompanionSitsImmediatelyInsideMainButton()
        {
            foreach (var sample in DirectionSamples())
            {
                var layout = Layout(sample.Anchor, sample.Direction, new Size(40, 40), true);
                Check(layout.CompanionBounds.HasValue, sample.Direction + ": return button missing");
                var main = layout.ButtonBounds;
                var companion = layout.CompanionBounds.Value;
                Check(!main.IntersectsWith(companion), sample.Direction + ": return button overlaps main button");
                CheckInside(main, sample.Direction + ": main button escaped canvas");
                CheckInside(companion, sample.Direction + ": return button escaped canvas");

                var separation = Center(companion) - Center(main);
                bool isDiagonal = sample.Direction == MainWindow.EdgeExpandDirection.TopLeft
                    || sample.Direction == MainWindow.EdgeExpandDirection.TopRight
                    || sample.Direction == MainWindow.EdgeExpandDirection.BottomLeft
                    || sample.Direction == MainWindow.EdgeExpandDirection.BottomRight;
                double expectedDistance = isDiagonal ? 48 * Math.Sqrt(2) : 48;
                Check(Math.Abs(separation.Length - expectedDistance) < 0.01,
                    sample.Direction + ": companion must be adjacent with an 8px gap");
                CheckDirection(separation, sample.Direction);
                Check(layout.PopupBounds.Contains(main) && layout.PopupBounds.Contains(companion),
                    sample.Direction + ": popup does not contain the full button pair");
            }
        }

        private static void FirstEntryLabelUsesInnerCompanionSlot()
        {
            var left = Layout(new Point(20, 300), MainWindow.EdgeExpandDirection.Left, new Size(90, 32), true);
            Check(left.CompanionBounds.HasValue, "first-entry label missing");
            Check(Math.Abs(left.CompanionBounds.Value.Left - left.ButtonBounds.Right - 8) < 0.01,
                "left-edge label must sit immediately inside the main button");

            var right = Layout(new Point(980, 300), MainWindow.EdgeExpandDirection.Right, new Size(90, 32), true);
            Check(Math.Abs(right.ButtonBounds.Left - right.CompanionBounds.Value.Right - 8) < 0.01,
                "right-edge label must sit immediately inside the main button");

            var top = Layout(new Point(500, 20), MainWindow.EdgeExpandDirection.Top, new Size(90, 32), true);
            Check(Math.Abs(top.CompanionBounds.Value.Top - top.ButtonBounds.Bottom - 8) < 0.01,
                "top-edge label must sit immediately inside the main button");

            var bottom = Layout(new Point(500, 680), MainWindow.EdgeExpandDirection.Bottom, new Size(90, 32), true);
            Check(Math.Abs(bottom.ButtonBounds.Top - bottom.CompanionBounds.Value.Bottom - 8) < 0.01,
                "bottom-edge label must sit immediately inside the main button");
        }

        private static void CompanionGroupRemainsInsideCanvas()
        {
            foreach (var sample in DirectionSamples())
            {
                var layout = Layout(sample.Anchor, sample.Direction, new Size(100, 34), true);
                CheckInside(layout.PopupBounds, sample.Direction + ": clamped group escaped canvas");
                Check(layout.PopupBounds.Contains(layout.ButtonBounds),
                    sample.Direction + ": clamped popup lost main button");
                Check(layout.PopupBounds.Contains(layout.CompanionBounds.Value),
                    sample.Direction + ": clamped popup lost companion");
            }
        }

        private static void OppositeDirectionsReverseEveryExpansion()
        {
            foreach (var sample in DirectionSamples())
            {
                var opposite = MainWindow.GetOppositeEdgeExpandDirection(sample.Direction);
                Check(MainWindow.GetOppositeEdgeExpandDirection(opposite) == sample.Direction,
                    sample.Direction + ": opposite direction is not reversible");
                var delta = MainWindow.DirectionToDelta(sample.Direction, 220);
                var reverse = MainWindow.DirectionToDelta(opposite, 220);
                Check(Math.Abs(delta.dx + reverse.dx) < 0.001 && Math.Abs(delta.dy + reverse.dy) < 0.001,
                    sample.Direction + ": return arrow does not reverse the expansion delta");
            }
        }

        private static void UninitializedWindowCanClearHintHistory()
        {
            // 与现有漫游/UInk 测试的 FormatterServices 宿主一致：字段初始化器不会运行。
            var window = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
            window.HideEdgeExpandHint(clearExpansionHistory: true);
        }

        private static void ChevronIconsHaveNoArrowShaft()
        {
            foreach (var sample in DirectionSamples())
            {
                var icon = MainWindow.BuildEdgeExpandHintChevron(sample.Direction);
                int lineSegments = 0;
                foreach (var figure in ((PathGeometry)icon.Data).Figures)
                    foreach (var segment in figure.Segments)
                        if (segment is LineSegment) lineSegments++;
                Check(lineSegments == 2, sample.Direction + ": icon must be a two-segment chevron without a shaft");
                Check(icon.RenderTransform is RotateTransform,
                    sample.Direction + ": directional icon must use rotation for consistent chevron shape");
                var angle = ((RotateTransform)icon.RenderTransform).Angle;
                var opposite = MainWindow.BuildEdgeExpandHintChevron(
                    MainWindow.GetOppositeEdgeExpandDirection(sample.Direction));
                double oppositeAngle = ((RotateTransform)opposite.RenderTransform).Angle;
                double separation = ((angle - oppositeAngle) % 360 + 360) % 360;
                Check(Math.Abs(separation - 180) < 0.001, sample.Direction + ": return chevron must point 180 degrees opposite");
            }
        }

        private static void ChevronIconRendersVisiblePixels()
        {
            var icon = MainWindow.BuildEdgeExpandHintChevron(MainWindow.EdgeExpandDirection.Right);
            var button = new System.Windows.Controls.Button
            {
                Width = 40,
                Height = 40,
                Background = Brushes.Black,
                Foreground = Brushes.White,
                Content = icon
            };
            icon.Stroke = Brushes.White; // 排除测试宿主未加载主题画刷资源的干扰
            button.Measure(new Size(40, 40));
            button.Arrange(new Rect(0, 0, 40, 40));
            button.UpdateLayout();
            var bitmap = new RenderTargetBitmap(40, 40, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(button);
            byte[] pixels = new byte[40 * 40 * 4];
            bitmap.CopyPixels(pixels, 40 * 4, 0);
            int brightInterior = 0;
            for (int y = 6; y < 34; y++)
                for (int x = 6; x < 34; x++)
                {
                    int offset = (y * 40 + x) * 4;
                    if (pixels[offset] > 180 && pixels[offset + 1] > 180 && pixels[offset + 2] > 180)
                        brightInterior++;
                }
            Check(brightInterior > 15, $"Chevron rendered too few bright pixels ({brightInterior})");
        }

        private static void BoardEntryExpandAndStepwiseReturnFlow()
        {
            var previousSettings = Ink_Canvas.Windows.SettingsViews.Helpers.SettingsManager.Settings;
            try
            {
                Ink_Canvas.Windows.SettingsViews.Helpers.SettingsManager.Settings = new Ink_Canvas.Settings();
                Ink_Canvas.Windows.SettingsViews.Helpers.SettingsManager.Settings.Canvas.IsEnableEdgeExpandHint = true;
                Ink_Canvas.Windows.SettingsViews.Helpers.SettingsManager.Settings.Canvas.IsEnableEdgeExpandHintWhiteboardOnly = true;
                Ink_Canvas.Windows.SettingsViews.Helpers.SettingsManager.Settings.Canvas.EdgeExpandAutoHideMs = 0;
                Ink_Canvas.Windows.SettingsViews.Helpers.SettingsManager.Settings.Canvas.EdgeExpandTranslateStep = 100;

                var window = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
                var canvas = new System.Windows.Controls.InkCanvas
                {
                    Width = CanvasWidth, Height = CanvasHeight, EditingMode = InkCanvasEditingMode.Ink
                };
                canvas.Measure(new Size(CanvasWidth, CanvasHeight));
                canvas.Arrange(new Rect(0, 0, CanvasWidth, CanvasHeight));
                SetField(window, "inkCanvas", canvas);
                SetField(window, "_currentToolMode", "pen");
                SetField(window, "frozenPages", new bool[101]);
                SetField(window, "pageLastUserInkMutationUtc", new DateTime[101]);
                SetField(window, "_currentWhiteboardIndex", 1);
                SetField(window, "StrokeInitialHistory", new Dictionary<Stroke, StylusPointCollection>());
                SetField(window, "timeMachine", new Ink_Canvas.Helpers.TimeMachine());
                window.currentMode = 1;

                window.EdgeExpandHintPopup = new Popup();
                window.EdgeExpandHintSurface = new Canvas();
                window.EdgeExpandHintLabel = new Border
                {
                    Child = new TextBlock { Text = "扩展画布" },
                    Visibility = Visibility.Collapsed
                };
                window.EdgeExpandHintButton = new Button
                {
                    Width = 40, Height = 40, Foreground = Brushes.White,
                    Background = new SolidColorBrush(Color.FromRgb(24, 26, 30)),
                    Content = "…"
                };
                window.EdgeExpandReturnButton = new Button
                {
                    Width = 40, Height = 40, Foreground = Brushes.White,
                    Background = new SolidColorBrush(Color.FromRgb(24, 26, 30)),
                    Content = "…"
                };
                window.EdgeExpandHintSurface.Children.Add(window.EdgeExpandHintLabel);
                window.EdgeExpandHintSurface.Children.Add(window.EdgeExpandHintButton);
                window.EdgeExpandHintSurface.Children.Add(window.EdgeExpandReturnButton);

                var stroke = new Stroke(new StylusPointCollection { new StylusPoint(20, 300), new StylusPoint(30, 310) });
                canvas.Strokes.Add(stroke);
                Field<Dictionary<Stroke, StylusPointCollection>>(window, "StrokeInitialHistory")[stroke] =
                    stroke.StylusPoints.Clone();
                double startX = stroke.StylusPoints[0].X;

                window.ResetEdgeExpandHintForBoardEntry();
                Invoke(window, "ShowEdgeExpandHint", new Point(20, 300), MainWindow.EdgeExpandDirection.Left);
                Check(window.EdgeExpandHintPopup.IsOpen, "hint popup did not open");
                Check(window.EdgeExpandHintLabel.Visibility == Visibility.Visible,
                    "first trigger after entering whiteboard must show intro label");
                Check(window.EdgeExpandReturnButton.Visibility == Visibility.Collapsed,
                    "return button must not appear before any expansion");

                // 首次提示仍在同一次触发会话内跟手移动时，说明文字不能被 8px 重排立刻隐藏。
                Invoke(window, "ShowEdgeExpandHint", new Point(24, 308), MainWindow.EdgeExpandDirection.Left);
                Check(window.EdgeExpandHintLabel.Visibility == Visibility.Visible,
                    "intro label must remain visible throughout the first hint session");

                window.HideEdgeExpandHint();
                Invoke(window, "ShowEdgeExpandHint", new Point(24, 308), MainWindow.EdgeExpandDirection.Left);
                Check(window.EdgeExpandHintLabel.Visibility == Visibility.Collapsed,
                    "later trigger in same board entry must not show intro label again");
                window.ResetEdgeExpandHintForBoardEntry();
                Invoke(window, "ShowEdgeExpandHint", new Point(20, 300), MainWindow.EdgeExpandDirection.Left);

                // 第一次扩展：说明收起、主按钮保留、内侧紧邻出现返回按钮。
                Invoke(window, "EdgeExpandHintButton_Click", window.EdgeExpandHintButton, new RoutedEventArgs());
                Check(Math.Abs(stroke.StylusPoints[0].X - (startX + 100)) < 0.01,
                    "first expansion did not shift stroke by configured step");
                Check(window.EdgeExpandHintPopup.IsOpen
                    && window.EdgeExpandHintButton.Visibility == Visibility.Visible,
                    "main button must remain after expansion");
                Check(window.EdgeExpandHintLabel.Visibility == Visibility.Collapsed
                    && window.EdgeExpandReturnButton.Visibility == Visibility.Visible,
                    "after expansion only the return button should accompany the main button");
                double mainLeft = Canvas.GetLeft(window.EdgeExpandHintButton);
                double returnLeft = Canvas.GetLeft(window.EdgeExpandReturnButton);
                Check(Math.Abs(returnLeft - (mainLeft + 48)) < 0.01,
                    $"return button is not adjacent inside main button: main={mainLeft}, return={returnLeft}");

                // 检查真实 Stroke 绑定后的图标像素可见（覆盖此前 DynamicResource 丢失问题）。
                Check(window.EdgeExpandHintButton.Content is System.Windows.Shapes.Path, "main button content must be a chevron Path");
                var surface = window.EdgeExpandHintSurface;
                surface.Background = Brushes.Black;
                double surfaceW = Math.Max(40, surface.Width);
                double surfaceH = Math.Max(40, surface.Height);
                surface.Measure(new Size(surfaceW, surfaceH));
                surface.Arrange(new Rect(0, 0, surfaceW, surfaceH));
                surface.UpdateLayout();
                int pixelW = (int)Math.Ceiling(surfaceW);
                int pixelH = (int)Math.Ceiling(surfaceH);
                var bitmap = new RenderTargetBitmap(pixelW, pixelH, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(surface);
                byte[] pixels = new byte[pixelW * pixelH * 4];
                bitmap.CopyPixels(pixels, pixelW * 4, 0);
                int centerX = (int)(mainLeft + 20);
                int centerY = (int)(Canvas.GetTop(window.EdgeExpandHintButton) + 20);
                int brightPixels = 0;
                for (int y = Math.Max(0, centerY - 8); y < Math.Min(pixelH, centerY + 9); y++)
                    for (int x = Math.Max(0, centerX - 8); x < Math.Min(pixelW, centerX + 9); x++)
                    {
                        int offset = (y * pixelW + x) * 4;
                        if (pixels[offset] > 180 && pixels[offset + 1] > 180 && pixels[offset + 2] > 180)
                            brightPixels++;
                    }
                Check(brightPixels > 10, $"bound chevron on button rendered too few bright pixels ({brightPixels})");

                // 连续第二次扩展后再连续返回两次，逐次精确逆转。
                Invoke(window, "EdgeExpandHintButton_Click", window.EdgeExpandHintButton, new RoutedEventArgs());
                Check(Math.Abs(stroke.StylusPoints[0].X - (startX + 200)) < 0.01,
                    "second expansion must accumulate on current content");
                Check(window.EdgeExpandReturnButton.Visibility == Visibility.Visible,
                    "return button must remain after two expansions");

                Invoke(window, "EdgeExpandReturnButton_Click", window.EdgeExpandReturnButton, new RoutedEventArgs());
                Check(Math.Abs(stroke.StylusPoints[0].X - (startX + 100)) < 0.01,
                    "first return must undo only the latest expansion");
                Check(window.EdgeExpandReturnButton.Visibility == Visibility.Visible,
                    "one expansion still remains so return must stay visible");

                Invoke(window, "EdgeExpandReturnButton_Click", window.EdgeExpandReturnButton, new RoutedEventArgs());
                Check(Math.Abs(stroke.StylusPoints[0].X - startX) < 0.01,
                    "second return must restore original stroke position");
                Check(window.EdgeExpandReturnButton.Visibility == Visibility.Collapsed
                    && window.EdgeExpandHintButton.Visibility == Visibility.Visible
                    && window.EdgeExpandHintPopup.IsOpen,
                    "after all returns, return hides and main button remains");

                // 验证按钮 Foreground 通过 Binding 驱动 Stroke，且同一图标实例被复用。
                Invoke(window, "ShowEdgeExpandHint", new Point(20, 300), MainWindow.EdgeExpandDirection.Right);
                var iconBefore = window.EdgeExpandHintButton.Content;
                Invoke(window, "ShowEdgeExpandHint", new Point(20, 300), MainWindow.EdgeExpandDirection.Bottom);
                Check(ReferenceEquals(iconBefore, window.EdgeExpandHintButton.Content),
                    "direction changes must reuse the chevron instance");
                Check(iconBefore is System.Windows.Shapes.Path boundIcon
                    && System.Windows.Data.BindingOperations.GetBindingExpression(
                        boundIcon, System.Windows.Shapes.Shape.StrokeProperty) != null,
                    "chevron Stroke must bind directly to button Foreground");
                window.HideEdgeExpandHint(clearExpansionHistory: true);
            }
            finally
            {
                Ink_Canvas.Windows.SettingsViews.Helpers.SettingsManager.Settings = previousSettings;
            }
        }

        private static void SetField(object target, string name, object value)
        {
            typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.SetValue(target, value);
        }

        private static T Field<T>(object target, string name) => (T)SetGetField(target, name);

        private static object SetGetField(object target, string name)
            => typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(target);

        private static void Invoke(object target, string name, params object[] args)
        {
            try
            {
                typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Invoke(target, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            }
        }

        private static (MainWindow.EdgeExpandDirection Direction, Point Anchor)[] DirectionSamples()
        {
            return new[]
            {
                (MainWindow.EdgeExpandDirection.Left, new Point(20, 300)),
                (MainWindow.EdgeExpandDirection.Right, new Point(980, 300)),
                (MainWindow.EdgeExpandDirection.Top, new Point(500, 20)),
                (MainWindow.EdgeExpandDirection.Bottom, new Point(500, 680)),
                (MainWindow.EdgeExpandDirection.TopLeft, new Point(20, 20)),
                (MainWindow.EdgeExpandDirection.TopRight, new Point(980, 20)),
                (MainWindow.EdgeExpandDirection.BottomLeft, new Point(20, 680)),
                (MainWindow.EdgeExpandDirection.BottomRight, new Point(980, 680))
            };
        }

        private static MainWindow.EdgeExpandHintLayout Layout(
            Point anchor, MainWindow.EdgeExpandDirection direction, Size companion, bool hasCompanion)
            => MainWindow.ComputeEdgeExpandHintLayout(
                anchor, direction, CanvasWidth, CanvasHeight, companion, hasCompanion);

        private static Point Center(Rect rect) => new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);

        private static void CheckDirection(Vector delta, MainWindow.EdgeExpandDirection direction)
        {
            bool correct = direction switch
            {
                MainWindow.EdgeExpandDirection.Left => delta.X > 0 && Math.Abs(delta.Y) < 0.01,
                MainWindow.EdgeExpandDirection.Right => delta.X < 0 && Math.Abs(delta.Y) < 0.01,
                MainWindow.EdgeExpandDirection.Top => delta.Y > 0 && Math.Abs(delta.X) < 0.01,
                MainWindow.EdgeExpandDirection.Bottom => delta.Y < 0 && Math.Abs(delta.X) < 0.01,
                MainWindow.EdgeExpandDirection.TopLeft => delta.X > 0 && delta.Y > 0,
                MainWindow.EdgeExpandDirection.TopRight => delta.X < 0 && delta.Y > 0,
                MainWindow.EdgeExpandDirection.BottomLeft => delta.X > 0 && delta.Y < 0,
                MainWindow.EdgeExpandDirection.BottomRight => delta.X < 0 && delta.Y < 0,
                _ => false
            };
            Check(correct, direction + ": control was not placed toward the canvas interior");
        }

        private static void CheckInside(Rect rect, string message)
        {
            Check(rect.Left >= 5.99 && rect.Top >= 5.99
                && rect.Right <= CanvasWidth - 5.99 && rect.Bottom <= CanvasHeight - 5.99,
                $"{message}: {rect}");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void Run(string name, Action test)
        {
            test();
            Console.WriteLine("  PASS " + name);
        }
    }
}
