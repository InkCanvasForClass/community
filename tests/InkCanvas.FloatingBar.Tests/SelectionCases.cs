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
        private async Task SelectionCases()
        {
            foreach (var position in Enum.GetValues<ToolbarPosition>())
            {
                await Case($"{position}: tool selection stretches the indicator and moves button content", () => SelectionRoundTrip(position));
                await Case($"{position}: clicking the lasso tool animates its selection indicator", () => SelectLasso(position));
            }
            await Case("tool selection interrupted by a newer selection", InterruptSelection);
            await Case("tool selection indicator still animates with expansion animations disabled", SelectionWithoutExpansionMotion);
        }

        private Rect Indicator => Bounds(_window.IndicatorBarFloatingBar, _window.GridFloatingBarContainer);
        private Rect ButtonBounds(string id) => Bounds(View(id), _window.GridFloatingBarContainer);
        private FrameworkElement ButtonContent(string id) => (FrameworkElement)View(id).FindName("ButtonContent");
        private double SelectedOffset(string id) => Vertical ? ButtonContent(id).RenderTransform.Value.OffsetX : ButtonContent(id).RenderTransform.Value.OffsetY;
        private void Select(string id) => _window.HideSubPanels(id);

        private bool AtSelection(string id) => _window.IndicatorBarFloatingBar.IsVisible &&
            _window.IndicatorBarFloatingBar.RenderTransform?.Value.IsIdentity != false &&
            !_window.IsSelectionIndicatorTracking &&
            Math.Abs(Center(Indicator) - Center(ButtonBounds(id))) < 1.1;

        private void VerifySelection(string id)
        {
            Check(AtSelection(id), $"indicator did not settle on {id}: bar={Indicator}, button={ButtonBounds(id)}");
            var indicator = Indicator;
            var button = ButtonBounds(id);
            Near(16, Span(indicator), "resting indicator extent", 1);
            Near(3, Vertical ? indicator.Width : indicator.Height, "resting indicator thickness", 1);
            Near(1, _window.IndicatorBarFloatingBar.Opacity, "indicator opacity");
            Check(_window.SelectionBGFloatingBar.IsVisible, "selected background is hidden");
            var background = Bounds(_window.SelectionBGFloatingBar, _window.GridFloatingBarContainer);
            Near(Center(button), Center(background), "selected background is on requested button", 1);
            Check(Vertical ? indicator.Left >= background.Right - 1 && indicator.Right <= button.Right + 1
                           : indicator.Top >= background.Bottom - 1 && indicator.Bottom <= button.Bottom + 1,
                $"indicator is not beside the selected tool on the short axis: bar={indicator}, background={background}, button={button}");
            Check(!_window.SelectionBGFloatingBar.IsHitTestVisible && !_window.IndicatorBarFloatingBar.IsHitTestVisible,
                "selection visuals must not intercept button input");
        }

        private async Task SelectionRoundTrip(ToolbarPosition position)
        {
            await Prepare(position);
            Select("cursor");
            await Until("initial selection", () => AtSelection("cursor") && SelectedOffset("cursor") == 0);
            double unselected = Vertical ? -2 : 2;
            foreach (var pair in new[] { (from: "cursor", to: "pen"), (from: "pen", to: "cursor") })
            {
                var trace = await Record("select tool", () => Do(() => Select(pair.to)), () =>
                    (indicator: Indicator, tracking: _window.IsSelectionIndicatorTracking,
                     backgroundOpacity: _window.SelectionBGFloatingBar?.Opacity ?? 0,
                     backgroundScale: _window.SelectionBGFloatingBar?.RenderTransform.Value.M11 ?? 1,
                     oldOffset: SelectedOffset(pair.from), newOffset: SelectedOffset(pair.to)),
                    () => AtSelection(pair.to) && SelectedOffset(pair.to) == 0 && SelectedOffset(pair.from) == unselected);
                Check(trace.Any(frame => frame.tracking), "per-button indicator animation never ran");
                Check(trace.Any(frame => frame.backgroundOpacity > 0.01 && frame.backgroundOpacity < 0.99),
                    "selection background opacity did not animate");
                Check(trace.Any(frame => frame.backgroundScale > 0.9 && frame.backgroundScale < 0.999),
                    "selection background scale did not animate");
                Travel(trace.Select(frame => frame.oldOffset), 0, unselected, true, "previous button content settles back");
                Travel(trace.Select(frame => frame.newOffset), unselected, 0, true, "new button content lifts");
                await Hold("selection landed", () =>
                {
                    VerifySelection(pair.to);
                    Near(0, SelectedOffset(pair.to), "selected icon extent settled");
                    Near(unselected, SelectedOffset(pair.from), "deselected icon extent settled");
                });
            }
        }

        private async Task InterruptSelection()
        {
            await Prepare();
            Select("cursor");
            await Until("cursor selected", () => AtSelection("cursor") && SelectedOffset("cursor") == 0);
            Select("pen");
            await Until("indicator entering pen", () => _window.IsSelectionIndicatorTracking);
            Select("cursor");
            await Until("final cursor selection", () => AtSelection("cursor") && SelectedOffset("cursor") == 0 && SelectedOffset("pen") == 2);
            await Hold("old selection never overwrites new one", () => VerifySelection("cursor"));
        }

        private async Task SelectLasso(ToolbarPosition position)
        {
            await Prepare(position, scale: 0.8);
            _window.SetAnnotationModeFromAutomation(true);
            await Until("annotation tools available", () => Idle && View("select").IsVisible);
            Select("pen");
            await Until("pen selected", () => AtSelection("pen") && SelectedOffset("pen") == 0);

            var button = View("select");
            Check(CanHit(button, Root), "lasso tool cannot be clicked");
            var trace = await Record("pick the lasso tool", () => Do(() => MouseUp((FrameworkElement)button.FindName("ButtonPanel"))),
                () => _window.IsSelectionIndicatorTracking, () => Idle && AtSelection("select") && SelectedOffset("select") == 0);
            Check(trace.Any(tracking => tracking), "lasso indicator did not animate");
            await Hold("lasso indicator settled", () =>
            {
                Check(_window.GetCurrentSelectedMode() == "select", "click did not select the lasso tool");
                VerifySelection("select");
                Check(CanHit(button, Root), "selected indicator blocks lasso input");
            });
        }

        private async Task SelectionWithoutExpansionMotion()
        {
            await Prepare(animated: false);
            await Until("cursor selected", () => AtSelection("cursor"));
            var trace = await Record("switch tools with expansion animations disabled", () => Do(() => Select("pen")),
                () => _window.IsSelectionIndicatorTracking, () => AtSelection("pen"));
            Check(trace.Any(tracking => tracking), "expansion setting incorrectly suppressed the selected-tool indicator animation");
            await Hold("indicator settled with expansion animations disabled", () => VerifySelection("pen"));
        }
    }
}
