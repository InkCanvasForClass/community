using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Ink_Canvas;
using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using static InkCanvas.FloatingBar.Tests.Frames;

namespace InkCanvas.FloatingBar.Tests
{
    internal sealed partial class Scenarios
    {
        private async Task SelectionDisplayCases()
        {
            foreach (var position in Enum.GetValues<ToolbarPosition>())
                await Case($"indicator display: tool clicks in {position} layout", () => SelectionToolClicks(position));

            foreach (var position in new[] { ToolbarPosition.Right, ToolbarPosition.Top })
            {
                await Case($"indicator display: PPT layout moves the selected tool in {position}", () => SelectionFollowsPptLayout(position));
                await Case($"indicator display: collapse hides and expansion restores the selected tool in {position}", () => SelectionAcrossHeadToggle(position));
                await Case($"indicator display: repeating a selection during travel in {position}", () => InterruptIndicatorDisplay(position, repeat: true));
                await Case($"indicator display: reversing from the current frame in {position}", () => InterruptIndicatorDisplay(position, repeat: false));
            }

            await Case("indicator display: annotation automation selects pen and cursor", SelectionFromAutomation);
            await Case("indicator display: conditional target hides and returns", SelectionWithConditionalTool);
            await Case("indicator display: layout removes and restores tool while changing orientation and scale", SelectionAcrossRebuild);
            foreach (bool thoroughly in new[] { false, true })
                await Case($"indicator display: fold and unfold (hide entire window: {thoroughly})", () => SelectionAcrossFold(thoroughly));
            await Case("indicator display: mini bar replaces and releases the full toolbar", SelectionAcrossMiniBar);
        }

        private void ClickToolbarTool(string id)
        {
            var tool = View(id);
            Check(CanHit(tool, Root), $"tool {id} cannot be clicked");
            MouseUp((FrameworkElement)tool.FindName("ButtonPanel"));
        }

        private async Task VerifySettledSelection(string tool)
        {
            await Until("selection layout is stable", () => Idle && _window.IndicatorBarFloatingBar.RenderTransform?.Value.IsIdentity != false);
            await Hold($"selection stays on {tool}", () => VerifySelection(tool));
        }

        private void VerifySelectionHidden()
        {
            Check(!_window.IndicatorBarFloatingBar.IsVisible && !_window.SelectionBGFloatingBar.IsVisible,
                $"hidden tool left a visible indicator: {Indicator}");
            Check(_window.IndicatorBarFloatingBar.RenderTransform?.Value.IsIdentity != false, "hidden indicator kept its motion transform");
        }

        private async Task SelectionToolClicks(ToolbarPosition position)
        {
            await Prepare(position, scale: 0.8);
            await VerifySettledSelection("cursor");
            _window.SetAnnotationModeFromAutomation(true);
            await Until("annotation tools arranged", () => Idle && View("eraser").IsVisible);
            Select("pen");
            await VerifySettledSelection("pen");

            foreach (var tool in new[] { "eraser", "eraserByStrokes", "select", "cursor" })
            {
                ClickToolbarTool(tool);
                await VerifySettledSelection(tool);
                Check(CanHit(View(tool), Root), $"highlight intercepts the selected tool {tool}");
            }
        }

        private async Task SelectionFromAutomation()
        {
            await Prepare();
            await VerifySettledSelection("cursor");
            foreach (bool annotation in new[] { true, false })
            {
                _window.SetAnnotationModeFromAutomation(annotation);
                Check(_window.IsAnnotating == annotation, "automation did not switch tools");
                await VerifySettledSelection(annotation ? "pen" : "cursor");
            }
        }

        private static ToolbarComponentEntry IndicatorTool(string id, ToolbarRuleset rules = null, bool separate = false)
            => new() { Id = "builtin." + id, HidingRuleset = rules ?? ToolbarRuleset.AlwaysShow(), ShowSeparateBorder = separate };

        private static void SaveIndicatorLayout(string name, params ToolbarComponentEntry[] tools)
            => ToolbarRegistry.SaveConfigFile(name, new ToolbarLayoutSettings { Components = tools.ToList() });

        private void SetIndicatorPptMode(bool enabled)
        {
            _window.IsInPPTPresentationMode = enabled;
            _window.UpdateToolbarComponentVisibility();
        }

        private async Task SelectionFollowsPptLayout(ToolbarPosition position)
        {
            const string layout = "indicator-spacing";
            SaveIndicatorLayout(layout, IndicatorTool("cursor"), IndicatorTool("exit", ToolbarRuleset.PPTOnly()),
                IndicatorTool("pen"), IndicatorTool("clear", ToolbarRuleset.PPTOnly(), separate: true));
            await Prepare(position, layout: layout);
            _window.SetAnnotationModeFromAutomation(true);
            Select("pen");
            await VerifySettledSelection("pen");

            foreach (bool ppt in new[] { true, false })
            {
                double before = Center(ButtonBounds("pen"));
                SetIndicatorPptMode(ppt);
                await Until("conditional siblings settled", () => Idle && View("exit").IsVisible == ppt);
                Check(Math.Abs(Center(ButtonBounds("pen")) - before) > 20, "PPT did not shift the selected tool");
                await VerifySettledSelection("pen");
            }
        }

        private async Task SelectionWithConditionalTool()
        {
            const string layout = "indicator-conditional-tool";
            SaveIndicatorLayout(layout, IndicatorTool("cursor"), IndicatorTool("pen", ToolbarRuleset.PPTOnly()), IndicatorTool("tools"));
            await Prepare(layout: layout);
            SetIndicatorPptMode(true);
            _window.SetAnnotationModeFromAutomation(true);
            await Until("PPT pen available", () => Idle && View("pen").IsVisible);
            Select("pen");
            await VerifySettledSelection("pen");

            SetIndicatorPptMode(false);
            await Until("PPT pen hidden", () => Idle && !View("pen").IsVisible);
            await Hold("no indicator at a removed slot", VerifySelectionHidden);
            SetIndicatorPptMode(true);
            await Until("PPT pen returned", () => Idle && View("pen").IsVisible);
            await VerifySettledSelection("pen");
        }

        private async Task SelectionAcrossRebuild()
        {
            const string layout = "indicator-without-lasso";
            SaveIndicatorLayout(layout, IndicatorTool("cursor"), IndicatorTool("pen"));
            await Prepare();
            _window.SetAnnotationModeFromAutomation(true);
            await Until("lasso available", () => Idle && View("select").IsVisible);
            Select("pen");
            await VerifySettledSelection("pen");
            ClickToolbarTool("select");
            await Until("indicator moving to lasso", () => Span(Indicator) > 30);

            MainWindow.Settings.ToolbarConfigName = layout;
            _window.RebuildToolbar();
            await Until("toolbar rebuilt without lasso", () => Idle && _window.ToolbarHost.FindView("builtin.select") == null);
            await Hold("no detached tool highlight", VerifySelectionHidden);

            MainWindow.Settings.ToolbarConfigName = "default";
            var appearance = MainWindow.Settings.Appearance;
            appearance.ToolbarPosition = ToolbarPosition.Bottom;
            appearance.CompactFloatingBar = true;
            appearance.ViewboxFloatingBarScaleTransformValue = 0.9;
            _window.RebuildToolbar();
            await Until("vertical compact layout", () => Idle && Vertical && View("select").IsVisible);
            Check(_window.ViewboxFloatingBarScaleTransform.ScaleX < 0.9, "compact scale was not applied");
            await VerifySettledSelection("select");
        }

        private async Task SelectionAcrossHeadToggle(ToolbarPosition position)
        {
            await Prepare(position, scale: 0.8);
            _window.SetAnnotationModeFromAutomation(true);
            await Until("lasso available", () => Idle && View("select").IsVisible);
            Select("pen");
            await VerifySettledSelection("pen");
            ClickToolbarTool("select");
            await Until("indicator moving to lasso", () => Span(Indicator) > 30);
            ToggleHead();
            await Until("head-only layout", () => Idle && !View("select").IsVisible);
            await Hold("head shows no orphan indicator", VerifySelectionHidden);
            ToggleHead();
            await Until("tool bar expanded", () => Idle && View("select").IsVisible);
            await VerifySettledSelection("select");
        }

        private async Task SelectionAcrossFold(bool thoroughly)
        {
            await Prepare();
            MainWindow.Settings.Automation.ThoroughlyHideWhenFolded = thoroughly;
            _window.SetAnnotationModeFromAutomation(true);
            Select("pen");
            await VerifySettledSelection("pen");
            await _window.FoldFloatingBar(null).WaitAsync(Deadline);
            Check(_window.isFloatingBarFolded, "bar was not folded");
            await Hold("folded indicator is not on screen", () =>
                Check(!_window.IndicatorBarFloatingBar.IsVisible ||
                    !Bounds(_window.IndicatorBarFloatingBar, Root).IntersectsWith(Viewport), "folded indicator remains on screen"));
            await _window.UnFoldFloatingBar(_window).WaitAsync(Deadline);
            Check(_window.GetCurrentSelectedMode() == "cursor", "fold/unfold did not return to cursor");
            await VerifySettledSelection("cursor");
        }

        private async Task SelectionAcrossMiniBar()
        {
            await Prepare();
            await VerifySettledSelection("cursor");
            MainWindow.Settings.Appearance.EnableIdleMiniBar = true;
            _window.ApplyIdleMiniBarEnabled(true);
            await Until("mini bar replaced full toolbar", () => _window.IdleMiniBar.IsVisible && !_window.ViewboxFloatingBar.IsVisible);
            await Hold("no indicator in mini bar mode", VerifySelectionHidden);

            _window.SetAnnotationModeFromAutomation(true);
            await Until("full toolbar restored", () => Idle && _window.ViewboxFloatingBar.IsVisible && !_window.IdleMiniBar.IsVisible);
            await VerifySettledSelection("pen");
            _window.SetAnnotationModeFromAutomation(false);
            await Until("mini bar returned", () => _window.IdleMiniBar.IsVisible && !_window.ViewboxFloatingBar.IsVisible);
            await Hold("mini bar hides selection again", VerifySelectionHidden);

            MainWindow.Settings.Appearance.EnableIdleMiniBar = false;
            _window.ApplyIdleMiniBarEnabled(false);
            await VerifySettledSelection("cursor");
        }

        private async Task InterruptIndicatorDisplay(ToolbarPosition position, bool repeat)
        {
            await Prepare(position);
            await VerifySettledSelection("cursor");
            Select("pen");
            await Until("indicator visibly stretched", () => Span(Indicator) > 44);
            var before = Indicator;
            var tool = repeat ? "pen" : "cursor";
            var trace = await Record("replace indicator request", () => Do(() => Select(tool)), () => Indicator, () => AtSelection(tool));
            var first = trace[1];
            Near(Axis(before), Axis(first), "indicator leading edge is continuous", 12);
            Near(Axis(before) + Span(before), Axis(first) + Span(first), "indicator trailing edge is continuous", 12);
            await Hold("last indicator request remains selected", () => VerifySelection(tool));
        }
    }
}
