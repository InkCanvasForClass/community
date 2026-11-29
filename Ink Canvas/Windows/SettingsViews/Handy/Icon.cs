using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ink_Canvas.Windows.SettingsViews.Handy
{
    /// <summary>
    /// Segoe Fluent Icons 字形显示控件，替代 iNKORE 的 <c>ui:FontIcon</c>。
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

        public static readonly DependencyProperty GlyphSourceProperty = DependencyProperty.Register(nameof(GlyphSource), typeof(object), typeof(Icon), new PropertyMetadata(null, OnGlyphSourceChanged));

        /// <summary>任意对象形式的图标数据（如 iNKORE FontIconData），自动反射取出 Glyph 字形。</summary>
        public object GlyphSource
        {
            get => GetValue(GlyphSourceProperty);
            set => SetValue(GlyphSourceProperty, value);
        }

        private static void OnGlyphSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not Icon icon) return;
            var value = e.NewValue;
            if (value == null)
            {
                icon.Glyph = null;
                return;
            }
            if (value is string s)
            {
                icon.Glyph = s;
                return;
            }
            var prop = value.GetType().GetProperty("Glyph");
            icon.Glyph = prop?.GetValue(value) as string;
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
