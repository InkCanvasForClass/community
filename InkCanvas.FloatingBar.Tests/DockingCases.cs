using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using Ink_Canvas;
using static InkCanvas.FloatingBar.Tests.Frames;

namespace InkCanvas.FloatingBar.Tests
{
    internal sealed partial class Scenarios
    {
        private async Task DockingCases()
        {
            await Case("drag release near default position snaps back to center", SnapAfterDrag);
            foreach (var orientation in new[] { ToolbarPosition.Right, ToolbarPosition.Bottom })
                await Case($"{orientation}: edge flip and unfold preserve the dragged head", () => FlipAtEdge(orientation));
            await Case("disabling animation during placement applies the new position immediately", DisablePlacementMotion);
            foreach (bool right in new[] { false, true })
                await Case($"{(right ? "right" : "left")} thin handle hover storyboard and terminal opacity", () => HandleHover(right));
        }

        private async Task SnapAfterDrag()
        {
            await Prepare();
            var home = Head.TopLeft;
            var grab = Head.TopLeft + new Vector(12, 12);
            var release = grab + new Vector(65, -35);
            _window.BeginFloatingBarDrag(grab);
            _window.DragFloatingBarTo(release);
            _window.FloatingToolbarWindowInstance.UpdateLayout();
            Near(home.X + 65, Head.X, "drag tracks pointer X", 1);
            Near(home.Y - 35, Head.Y, "drag tracks pointer Y", 1);
            var samples = await Record("snap to center", () => Do(() => _window.EndFloatingBarDrag(release)), () => Head.Y, () => Idle);
            Travel(samples, home.Y - 35, home.Y, true, "center snap", 1);
            await Hold("snapped position", () =>
            {
                AtPoint(home, Head.TopLeft, "head at default");
                Check(!_window.GridForFloatingBarDraging.IsVisible, "drag cover still intercepts input");
                Check(_window.ViewboxFloatingBar.RenderTransform.Value.IsIdentity, "snap left a transform");
            });
        }

        private async Task FlipAtEdge(ToolbarPosition position)
        {
            await Prepare(position);
            var grab = Head.TopLeft + new Vector(12, 12);
            // Move near the far edge, so the content can only fit on the other side of the dragged head.
            var headAnchor = Vertical
                ? new Point(Head.X, Viewport.Height - Head.Height - 12)
                : new Point(Viewport.Width - Head.Width - 12, Head.Y);
            var release = headAnchor + new Vector(12, 12);
            _window.BeginFloatingBarDrag(grab);
            _window.DragFloatingBarTo(release);
            _window.EndFloatingBarDrag(release);
            var expected = Vertical ? headAnchor.Y : headAnchor.X;
            await Until("flipped after drag", () => Idle && Math.Abs(Axis(Head) - expected) < 2);
            void VerifyAnchor()
            {
                Near(expected, Axis(Head), "head kept its drag anchor", 2);
                Check(Axis(Bar) >= -1 && Axis(Bar) + Span(Bar) <= Span(Viewport) + 1, "content pushed outside screen");
                Check(CanHit(_window.BorderFloatingBarMoveControls, Root), "flipped head no longer accepts input");
            }
            await Hold("head flipped to far edge", () =>
            {
                VerifyAnchor();
                Check(Axis(Head) - Axis(Bar) > 35, "content stayed on the side with no space");
            });
            var drift = new System.Collections.Generic.List<(bool show, double distance)>();
            foreach (bool show in new[] { false, true })
            {
                var samples = await Record("toggle anchored toolbar", () => Do(ToggleHead), () => (head: Axis(Head), extent: Span(Bar)), () => Idle);
                Travel(samples.Select(s => s.extent), samples[0].extent, samples[^1].extent, true, "anchored capsule extent", 1);
                drift.Add((show, samples.Max(s => Math.Abs(s.head - expected))));
                await Hold("anchored toolbar final state", () =>
                {
                    VerifyAnchor();
                    Check(View("pen").IsVisible == show, "toolbar visibility did not settle");
                });
            }
            foreach (var sample in drift)
                Near(0, sample.distance, sample.show ? "expansion moves anchored head" : "collapse moves anchored head", 3);
        }

        private async Task DisablePlacementMotion()
        {
            await Prepare();
            _window.pointDesktop = new Point(100, 100);
            _window.ShowFloatingBar(FloatingBarPlacement.DesktopExpanded);
            await Until("bar moving", () => !_window.ViewboxFloatingBar.RenderTransform.Value.IsIdentity);
            MainWindow.Settings.Appearance.DisableToolbarAnimation = true;
            var target = new Point(180, 170);
            _window.pointDesktop = target;
            _window.ShowFloatingBar(FloatingBarPlacement.DesktopExpanded);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            await Hold("direct placement after interrupt", () =>
            {
                AtPoint(target, Head.TopLeft, "new placement");
                Check(Idle && _window.ViewboxFloatingBar.RenderTransform.Value.IsIdentity, "previous placement motion survived");
            });
        }

        private async Task HandleHover(bool right)
        {
            await Prepare();
            var settings = MainWindow.Settings.Appearance;
            var original = settings.UnFoldButtonImageType;
            var side = right ? _window.RightSidePanel : _window.LeftSidePanel;
            try
            {
                settings.UnFoldButtonImageType = 2;
                side.ApplySettings();
                await _window.FoldFloatingBar(null, instant: true).WaitAsync(Deadline);
                var stripe = (FrameworkElement)((Border)side.FindName("InnerStripe")).Child;
                var trigger = stripe.Style.Triggers.OfType<DataTrigger>().Single();
                var enter = trigger.EnterActions.OfType<BeginStoryboard>().Single().Storyboard;
                var leave = trigger.ExitActions.OfType<BeginStoryboard>().Single().Storyboard;
                // Drive the shipped timelines on the real stripe; no movement of the user's OS mouse.
                foreach (var transition in new[] { (timeline: enter, from: 0.4, to: 0.85), (timeline: leave, from: 0.85, to: 0.4) })
                {
                    var samples = await Record("animate thin handle", () => Do(() => transition.timeline.Begin(stripe)),
                        () => stripe.Opacity, () => Math.Abs(stripe.Opacity - transition.to) <= 1e-6);
                    Travel(samples, transition.from, transition.to, true, "hover opacity", 0.01);
                    await Hold("final hover opacity", () => Near(transition.to, stripe.Opacity, "final opacity"));
                }
            }
            finally { settings.UnFoldButtonImageType = original; side.ApplySettings(); }
        }
    }
}
