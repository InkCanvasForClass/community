using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Media;
using System.Xml.Linq;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// Loads the embedded toolbar SVG sprites and returns WPF geometry markup.
    /// The SVG files remain the visual source of truth; WPF only needs the
    /// geometric outline so the existing foreground/theme brushes keep working.
    /// </summary>
    internal static class ToolbarSvgIconLibrary
    {
        private const string OutlineResourceName = "InkCanvas.ToolbarIcons.Outline.svg";
        private const string SolidResourceName = "InkCanvas.ToolbarIcons.Solid.svg";
        private const double TargetSize = 24d;

        private static readonly Lazy<IReadOnlyDictionary<string, string>> OutlineIcons =
            new Lazy<IReadOnlyDictionary<string, string>>(() => LoadSprite(OutlineResourceName));

        private static readonly Lazy<IReadOnlyDictionary<string, string>> SolidIcons =
            new Lazy<IReadOnlyDictionary<string, string>>(() => LoadSprite(SolidResourceName));

        public static string GetIconPath(string iconName, bool solid)
        {
            if (string.IsNullOrWhiteSpace(iconName)) return string.Empty;

            var icons = solid ? SolidIcons.Value : OutlineIcons.Value;
            return icons.TryGetValue(iconName, out var path) ? path : string.Empty;
        }

        private static IReadOnlyDictionary<string, string> LoadSprite(string resourceName)
        {
            var icons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                using var stream = typeof(ToolbarSvgIconLibrary).Assembly
                    .GetManifestResourceStream(resourceName);
                if (stream == null)
                {
                    LogHelper.WriteLogToFile(
                        $"ToolbarSvgIconLibrary: 未找到嵌入 SVG 资源 [{resourceName}]",
                        LogHelper.LogType.Warning);
                    return icons;
                }

                var document = XDocument.Load(stream);
                var root = document.Root;
                if (root == null) return icons;

                var viewBox = ParseViewBox(root.Attribute("viewBox")?.Value);
                var scaleX = TargetSize / viewBox.Width;
                var scaleY = TargetSize / viewBox.Height;

                foreach (var symbol in root.Descendants()
                             .Where(element => string.Equals(
                                 element.Name.LocalName, "symbol", StringComparison.OrdinalIgnoreCase)))
                {
                    var id = symbol.Attribute("id")?.Value;
                    if (string.IsNullOrWhiteSpace(id)) continue;

                    var group = new GeometryGroup { FillRule = FillRule.Nonzero };
                    foreach (var pathElement in symbol.Descendants()
                                 .Where(element => string.Equals(
                                     element.Name.LocalName, "path", StringComparison.OrdinalIgnoreCase)))
                    {
                        var data = pathElement.Attribute("d")?.Value;
                        if (string.IsNullOrWhiteSpace(data)) continue;

                        var fillRule = pathElement.Attribute("fill-rule")?.Value;
                        var prefix = string.Equals(fillRule, "evenodd", StringComparison.OrdinalIgnoreCase)
                            ? "F0 "
                            : "F1 ";
                        group.Children.Add(Geometry.Parse(prefix + data));
                    }

                    if (group.Children.Count == 0) continue;

                    group.Transform = new ScaleTransform(scaleX, scaleY);
                    var geometry = CenterVertically(group.GetOutlinedPathGeometry());
                    var markup = geometry.ToString(CultureInfo.InvariantCulture);
                    if (!string.IsNullOrWhiteSpace(markup))
                        icons[id] = markup;
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"ToolbarSvgIconLibrary: 解析 SVG 资源 [{resourceName}] 失败: {ex.Message}",
                    LogHelper.LogType.Warning);
            }

            return icons;
        }

        private static PathGeometry CenterVertically(PathGeometry geometry)
        {
            if (geometry == null) return null;

            var bounds = geometry.Bounds;
            if (bounds.IsEmpty || bounds.Height <= 0) return geometry;

            var deltaY = TargetSize / 2d - (bounds.Top + bounds.Height / 2d);
            if (Math.Abs(deltaY) < 0.001) return geometry;

            var centered = new GeometryGroup { FillRule = geometry.FillRule };
            centered.Children.Add(geometry);
            centered.Transform = new TranslateTransform(0, deltaY);
            return centered.GetOutlinedPathGeometry();
        }

        private static (double X, double Y, double Width, double Height) ParseViewBox(string value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                var parts = value.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 4
                    && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                    && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                    && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var width)
                    && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var height)
                    && width > 0 && height > 0)
                {
                    return (x, y, width, height);
                }
            }

            return (0, 0, 256, 256);
        }
    }
}
