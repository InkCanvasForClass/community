using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ink_Canvas.Windows.SettingsViews.Handy
{
    /// <summary>
    /// Segoe Fluent Icons 字形显示控件。
    /// 只依赖系统字体，无第三方依赖；字形常量见 <see cref="SettingsIcons"/>。
    /// </summary>
    public class Icon : TextBlock
    {
        public const string IconFontFamily = "Segoe Fluent Icons, Segoe MDL2 Assets";

        public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
            nameof(Glyph), typeof(string), typeof(Icon), new PropertyMetadata(null, OnGlyphChanged));

        public Icon()
        {
            FontFamily = new FontFamily(IconFontFamily);
            FontSize = 16;
            VerticalAlignment = VerticalAlignment.Center;
            TextWrapping = TextWrapping.NoWrap;
        }

        public string Glyph
        {
            get => (string)GetValue(GlyphProperty);
            set => SetValue(GlyphProperty, value);
        }

        private static void OnGlyphChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((Icon)d).SetCurrentValue(TextProperty, e.NewValue as string);
        }
    }
}
