using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace InkCanvas.FloatingBar.Tests
{
    internal static class Frames
    {
        internal static readonly TimeSpan Deadline = TimeSpan.FromSeconds(8);

        // Rendering 可能对同一帧通知多次。超时只用于报错，绝不拿延时当作动画完成。
        internal static async Task Until(string label, Func<bool> condition,
            DispatcherPriority priority = DispatcherPriority.Input)
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            TimeSpan? last = null;
            var dispatcher = Dispatcher.CurrentDispatcher;
            var count = 0;
            bool queued = false;
            void Sample(object sender, EventArgs e)
            {
                var time = ((RenderingEventArgs)e).RenderingTime;
                if (done.Task.IsCompleted || queued || time == last) return;
                last = time;
                queued = true;
                // 动画可能在 Rendering 回调里使布局失效；等 WPF 排完这一帧再读位置。
                _ = dispatcher.InvokeAsync(() =>
                {
                    queued = false;
                    if (done.Task.IsCompleted) return;
                    count++;
                    try { if (condition()) done.TrySetResult(true); }
                    catch (Exception ex) { done.TrySetException(ex); }
                }, priority);
            }

            CompositionTarget.Rendering += Sample;
            try { await done.Task.WaitAsync(Deadline); }
            catch (TimeoutException) { throw new TimeoutException($"{label}: timed out after {count} render frames"); }
            finally
            {
                done.TrySetCanceled();
                CompositionTarget.Rendering -= Sample;
            }
        }

        internal static async Task<List<T>> Record<T>(string name, Func<Task> trigger, Func<T> sample, Func<bool> idle)
        {
            var frames = new List<T> { sample() };
            var dispatcher = Dispatcher.CurrentDispatcher;
            TimeSpan? lastCapture = null;
            bool captureQueued = false;
            bool active = true;
            void CaptureRenderFrame(object sender, EventArgs e)
            {
                var time = ((RenderingEventArgs)e).RenderingTime;
                if (!active || captureQueued || time == lastCapture) return;
                lastCapture = time;
                captureQueued = true;
                // 高频刚体 HWND 弹簧在 Render 优先级连续推进时可能延后 Input 回调，
                // 额外在 Render 队尾采样一帧以确保记录完整中间轨迹，同时保留 Until 的 Input 稳定性。
                _ = dispatcher.InvokeAsync(() =>
                {
                    captureQueued = false;
                    if (!active) return;
                    try { frames.Add(sample()); }
                    catch { /* 采样留给主循环抛错 */ }
                }, DispatcherPriority.Render);
            }

            CompositionTarget.Rendering += CaptureRenderFrame;
            try
            {
                var action = trigger();
                int settled = 0;
                await Until(name, () =>
                {
                    frames.Add(sample());
                    if (action.IsFaulted || action.IsCanceled) return true;
                    settled = action.IsCompleted && idle() ? settled + 1 : 0;
                    return settled >= 3;
                });
                await action;
            }
            finally
            {
                active = false;
                CompositionTarget.Rendering -= CaptureRenderFrame;
            }
            return frames;
        }

        internal static async Task Hold(string label, Action verify)
        {
            int count = 0;
            await Until(label, () => { verify(); return ++count == 4; });
        }

        internal static void Travel(IEnumerable<double> samples, double start, double end, bool animated, string label, double tolerance = 0.05)
        {
            var values = samples.ToArray();
            Check(values.All(double.IsFinite), label + ": non-finite frame");
            Check(Math.Abs(end - start) > tolerance * 2, $"{label}: no distinct endpoints ({start:F2} -> {end:F2})");
            var middle = values.Where(v => v > Math.Min(start, end) + tolerance && v < Math.Max(start, end) - tolerance).Distinct().Count();
            bool overshot = values.Any(v => v < Math.Min(start, end) - tolerance || v > Math.Max(start, end) + tolerance);
            bool animatedTravel = middle >= 2 || (middle >= 1 && overshot);
            bool ok = animated ? animatedTravel : values.All(v => Math.Abs(v - start) <= tolerance || Math.Abs(v - end) <= tolerance);
            Check(ok, $"{label}: expected {(animated ? "travel" : "instant movement")}, {start:F2} -> {end:F2}, " +
                $"{middle} distinct intermediate values (overshot={overshot}) in {values.Length} samples, range {values.Min():F2}..{values.Max():F2} " +
                $"[{string.Join(", ", values.Take(16).Select(v => v.ToString("F1")))}]");
        }

        internal static void EndpointChange(IEnumerable<double> samples, double start, double end,
            string label, double tolerance = 0.05)
        {
            var values = samples.ToArray();
            Check(values.All(double.IsFinite), label + ": non-finite frame");
            Check(Math.Abs(end - start) > tolerance * 2,
                $"{label}: no distinct endpoints ({start:F2} -> {end:F2})");
            Check(Math.Abs(values[0] - start) <= tolerance && Math.Abs(values[^1] - end) <= tolerance,
                $"{label}: expected endpoints {start:F2} -> {end:F2}, got {values[0]:F2} -> {values[^1]:F2}");
        }

        internal static void Near(double expected, double actual, string label, double tolerance = 0.01)
            => Check(double.IsFinite(actual) && Math.Abs(expected - actual) <= tolerance, $"{label}: expected {expected:F3} ±{tolerance}, got {actual:F3}");

        internal static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        internal static Rect Bounds(FrameworkElement child, Visual ancestor)
            => child.TransformToAncestor(ancestor).TransformBounds(new Rect(child.RenderSize));

        internal static Rect OwnerBounds(FrameworkElement child, FrameworkElement owner)
        {
            var childOrigin = child.PointToScreen(new Point(0, 0));
            var childEnd = child.PointToScreen(new Point(child.RenderSize.Width, child.RenderSize.Height));
            var ownerOrigin = owner.PointToScreen(new Point(0, 0));
            var dpi = VisualTreeHelper.GetDpi(owner);
            return new Rect(
                (childOrigin.X - ownerOrigin.X) / dpi.DpiScaleX,
                (childOrigin.Y - ownerOrigin.Y) / dpi.DpiScaleY,
                Math.Max(0, (childEnd.X - childOrigin.X) / dpi.DpiScaleX),
                Math.Max(0, (childEnd.Y - childOrigin.Y) / dpi.DpiScaleY));
        }

        internal static bool CanHit(FrameworkElement child, FrameworkElement root)
        {
            if (!child.IsVisible || !child.IsHitTestVisible) return false;
            var rect = Rect.Intersect(Bounds(child, root), new Rect(root.RenderSize));
            if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0) return false;
            // 有些控件的可点击区域并不占满布局槽（如贴边把手的 80 DIP 槽）。
            var fractions = new[] { 0.1, 0.5, 0.9 };
            foreach (var x in fractions)
                foreach (var y in fractions)
                {
                    var hit = root.InputHitTest(new Point(rect.X + rect.Width * x, rect.Y + rect.Height * y)) as DependencyObject;
                    if (hit != null && (hit == child || child.IsAncestorOf(hit))) return true;
                }
            return false;
        }
    }
}
