using System.Windows;
using System.Windows.Controls;

namespace Ink_Canvas.Controls
{
    public partial class PopupTitleBar : UserControl
    {
        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
            nameof(Title), typeof(string), typeof(PopupTitleBar),
            new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty TitleHintProperty = DependencyProperty.Register(
            nameof(TitleHint), typeof(string), typeof(PopupTitleBar),
            new PropertyMetadata(string.Empty));

        public string Title
        {
            get => (string)GetValue(TitleProperty);
            set => SetValue(TitleProperty, value);
        }

        public string TitleHint
        {
            get => (string)GetValue(TitleHintProperty);
            set => SetValue(TitleHintProperty, value);
        }

        public Button CloseButtonControl => CloseButton;

        public PopupTitleBar()
        {
            InitializeComponent();
            TapClickHelper.DisableStylusGestures(this);
            TapClickHelper.DisableStylusGestures(CloseButton);
        }
    }
}
