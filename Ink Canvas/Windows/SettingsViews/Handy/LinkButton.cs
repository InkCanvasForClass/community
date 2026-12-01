using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace Ink_Canvas.Windows.SettingsViews.Handy
{
    /// <summary>
    /// 超链接按钮，替代 iNKORE 的 <c>ui:HyperlinkButton</c>：点击后用默认浏览器打开 <see cref="NavigateUri"/>。
    /// </summary>
    public class LinkButton : Button
    {
        public static readonly DependencyProperty NavigateUriProperty = DependencyProperty.Register(
            nameof(NavigateUri), typeof(string), typeof(LinkButton), new PropertyMetadata(null));

        public LinkButton()
        {
            Cursor = System.Windows.Input.Cursors.Hand;
            Padding = new Thickness(8, 4, 8, 4);
            Click += OnClick;
        }

        public string NavigateUri
        {
            get => (string)GetValue(NavigateUriProperty);
            set => SetValue(NavigateUriProperty, value);
        }

        private void OnClick(object sender, RoutedEventArgs e)
        {
            var uri = NavigateUri;
            if (string.IsNullOrWhiteSpace(uri)) return;
            try
            {
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
            }
            catch
            {
                // 打开失败时静默，避免设置窗口因链接错误崩溃。
            }
        }
    }
}
