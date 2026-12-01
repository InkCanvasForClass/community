using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Ink_Canvas;
using static InkCanvas.FloatingBar.Tests.Frames;

namespace InkCanvas.FloatingBar.Tests
{
    internal sealed partial class Scenarios
    {
        private async Task WindowCases()
        {
            foreach (ToolbarPosition position in Enum.GetValues<ToolbarPosition>())
                foreach (int preset in new[] { 0, 1, 2 })
                    await Case($"fold and unfold / {position} / preset {preset}", () => FoldRoundTrip(position, preset, true));
            await Case("animations disabled: fold and unfold", () => FoldRoundTrip(ToolbarPosition.Right, 1, false));
            await Case("instant startup fold and folded placement veto", async () =>
            {
                await Prepare();
                var trace = await Record("instant fold", () => _window.FoldFloatingBar(null, instant: true), () => Bar.Y, () => Idle);
                Travel(trace, trace.First(), trace.Last(), false, "instant fold", 1);
                _window.ShowFloatingBar(FloatingBarPlacement.DesktopExpanded);
                _window.ShowFloatingBar(FloatingBarPlacement.PptExpanded);
                await Hold("folded placement veto", () => Folded());
            });
            foreach (bool lastFold in new[] { false, true })
                await Case($"interrupted fold: last request = {(lastFold ? "fold" : "unfold")}", async () =>
                {
                    await Prepare();
                    double start = Bar.Y;
                    var pending = _window.FoldFloatingBar(_window);
                    await Until("fold in flight", () => !pending.IsCompleted && Bar.Y > start + 2);
                    await _window.UnFoldFloatingBar(_window);
                    if (lastFold) await _window.FoldFloatingBar(_window);
                    await pending.WaitAsync(Deadline);
                    await Until("last request settled", () => Idle);
                    await Hold("last request retained", () => { if (lastFold) Folded(); else Expanded(); });
                });
            await Case("thorough hide and restore window", async () =>
            {
                await Prepare();
                MainWindow.Settings.Automation.ThoroughlyHideWhenFolded = true;
                await _window.FoldFloatingBar(null).WaitAsync(Deadline);
                Check(!_window.IsVisible && !_window.FloatingToolbarWindowInstance.IsVisible, "both windows must be hidden");
                await _window.UnFoldFloatingBar(_window).WaitAsync(Deadline);
                await Until("restore windows", () => Idle && _window.IsVisible && _window.FloatingToolbarWindowInstance.IsVisible);
                await Hold("restored", Expanded);
            });
        }

        private void Folded()
        {
            Check(_window.isFloatingBarFolded && !Bar.IntersectsWith(Viewport), $"folded bar {Bar} inside viewport {Viewport}");
            Check(_window.LeftSidePanel.IsVisible && _window.RightSidePanel.IsVisible, "both handles must remain visible");
            Near(-10, _window.LeftSidePanel.Margin.Left, "left peek");
            Near(-10, _window.RightSidePanel.Margin.Right, "right peek");
            Check(CanHit(_window.LeftSidePanel, _window) && CanHit(_window.RightSidePanel, _window), "both peek handles must be clickable");
        }

        private void Expanded()
        {
            Check(!_window.isFloatingBarFolded && _window.ViewboxFloatingBar.IsVisible && Bar.IntersectsWith(Viewport), $"expanded bar {Bar} outside viewport {Viewport}");
            Check(CanHit(_window.BorderFloatingBarMoveControls, Root), "expanded handle cannot be clicked");
            Check(!_window.LeftSidePanel.IsVisible && !_window.RightSidePanel.IsVisible && !_window.LeftUnFoldButtonQuickPanel.IsVisible &&
                !_window.RightUnFoldButtonQuickPanel.IsVisible, "side handles and quick panels must be hidden after unfolding");
        }

        private async Task FoldRoundTrip(ToolbarPosition position, int preset, bool animate)
        {
            await Prepare(position, animate, preset);
            bool vertical = position == ToolbarPosition.Top || position == ToolbarPosition.Bottom;
            double Coordinate() => vertical ? Bar.X : Bar.Y;
            var home = Bar;
            // 侧栏在收起时 Collapsed，实际宽度不可靠；用布局边距加上渲染偏移读两侧距边的视觉距离。
            (double bar, double left, double right) State() => (Coordinate(), VisualEdge(_window.LeftSidePanel, false),
                VisualEdge(_window.RightSidePanel, true));
            foreach (bool fold in new[] { true, false })
            {
                var frames = await Record(fold ? "fold" : "unfold", () => fold ? _window.FoldFloatingBar(_window) : _window.UnFoldFloatingBar(_window), State, () => Idle);
                var from = frames.First();
                var to = frames.Last();
                Travel(frames.Select(f => f.bar), from.bar, to.bar, animate, "bar", 1);
                Travel(frames.Select(f => f.left), from.left, fold ? -10 : -50, animate, "left handle");
                Travel(frames.Select(f => f.right), from.right, fold ? -10 : -50, animate, "right handle");
                await Hold("geometry after completion", () =>
                {
                    if (fold) Folded(); else { Expanded(); Near(home.X, Bar.X, "home X", 1); Near(home.Y, Bar.Y, "home Y", 1); }
                    foreach (var part in new FrameworkElement[] { _window.ViewboxFloatingBar, _window.LeftSidePanel, _window.RightSidePanel })
                        Check(part.RenderTransform.Value.IsIdentity, $"{part.Name}: residual translation {part.RenderTransform.Value}");
                });
            }
        }
    }
}
