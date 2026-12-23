using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Ink_Canvas.Controls.Toolbar
{
    internal static class ToolbarGlyphVisual
    {
        private const string GlyphElementTag = "ToolbarGlyphVisual";
        private static readonly FontFamily GlyphFontFamily =
            new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        public static TextBlock Create(string glyph, double size, Thickness margin)
        {
            var element = new TextBlock
            {
                Text = glyph,
                FontFamily = GlyphFontFamily,
                FontSize = size,
                Width = size,
                Height = size,
                LineHeight = size,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = margin,
                Tag = GlyphElementTag,
                SnapsToDevicePixels = true
            };

            element.SetBinding(
                TextBlock.ForegroundProperty,
                new Binding(nameof(Control.Foreground))
                {
                    RelativeSource = new RelativeSource(
                        RelativeSourceMode.FindAncestor,
                        typeof(Control),
                        1)
                });
            return element;
        }

        public static bool IsGlyphElement(DependencyObject element)
        {
            return element is TextBlock textBlock
                   && string.Equals(textBlock.Tag as string, GlyphElementTag, StringComparison.Ordinal);
        }
    }
}
