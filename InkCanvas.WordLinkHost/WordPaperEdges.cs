using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using InkCanvasWordLink;

namespace InkCanvasWordLinkHost;

internal static class WordPaperEdges
{
    private const double PixelTolerance = 3;
    private static readonly string[] PagePrefixes = { "Page ", "页面 ", "頁面 " };

    // Word's character rectangle can begin in a virtual caret column. Only a visible,
    // unclipped paper edge can independently establish the origin on that axis.
    internal static void Refine(IntPtr handle, WordFrame frame, double scale)
    {
        if (frame.Pages.Count == 0 || frame.PageCount is < 1 or > 128) return;
        try
        {
            var document = AutomationElement.FromHandle(handle);
            if (document?.Current.ControlType != ControlType.Document) return;
            var view = document.Current.BoundingRectangle;
            var native = frame.Viewport;
            if (view.IsEmpty || !Near(view.Left, native.X) || !Near(view.Top, native.Y)
                || !Near(view.Right, native.X + native.Width) || !Near(view.Bottom, native.Y + native.Height)) return;

            var request = new CacheRequest();
            request.Add(AutomationElement.NameProperty);
            request.Add(AutomationElement.BoundingRectangleProperty);
            AutomationElementCollection pages;
            using (request.Activate()) pages = document.FindAll(TreeScope.Children, Condition.TrueCondition);
            if (pages.Count != frame.PageCount) return;
            foreach (var page in frame.Pages)
            {
                if (page.Number < 1 || page.Number > pages.Count) continue;
                var node = pages[page.Number - 1];
                if (!IsPageName(node.Cached.Name, page.Number)) continue;
                var visible = node.Cached.BoundingRectangle;
                if (visible.IsEmpty || visible.Width <= 0 || visible.Height <= 0 || !view.IntersectsWith(visible)) continue;
                double width = page.WidthPoints * scale, height = page.HeightPoints * scale;
                var x = ResolveAxis(visible.Left, visible.Right, view.Left, view.Right, width);
                var y = ResolveAxis(visible.Top, visible.Bottom, view.Top, view.Bottom, height);
                if (x.HasValue) { page.Bounds.X = x.Value; page.Bounds.Width = width; }
                if (y.HasValue) { page.Bounds.Y = y.Value; page.Bounds.Height = height; }
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException)
        {
            // Optional measurement: the text anchors remain available when the view closes or repaginates.
        }
    }

    internal static double? ResolveAxis(double start, double end, double viewStart, double viewEnd, double length)
    {
        if (length <= 0 || !double.IsFinite(length)) return null;
        double? origin = start > viewStart + PixelTolerance ? start
            : end < viewEnd - PixelTolerance ? end - length
            : Near(end - start, length) ? start : null;
        return origin.HasValue && MatchesClip(origin.Value, length, start, end, viewStart, viewEnd) ? origin : null;
    }

    private static bool MatchesClip(double origin, double length, double start, double end, double viewStart, double viewEnd)
        => Near(Math.Max(origin, viewStart), start) && Near(Math.Min(origin + length, viewEnd), end);

    private static bool Near(double a, double b) => Math.Abs(a - b) <= PixelTolerance;

    internal static bool IsPageName(string name, int number)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var label = name.AsSpan().Trim();
        if (label[0] == '第' && label[^1] is '页' or '頁')
            return int.TryParse(label[1..^1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int page) && page == number;
        foreach (string prefix in PagePrefixes)
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return int.TryParse(name.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int parsed)
                    && parsed == number;
        return false;
    }
}
