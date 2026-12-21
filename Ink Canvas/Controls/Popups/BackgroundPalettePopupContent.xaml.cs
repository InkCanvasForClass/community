using System.Windows.Controls;

namespace Ink_Canvas.Controls
{
    public partial class BackgroundPalettePopupContent : UserControl
    {
        public Slider RSlider => BackgroundRSlider;
        public Slider GSlider => BackgroundGSlider;
        public Slider BSlider => BackgroundBSlider;
        public TextBlock RValue => BackgroundRValue;
        public TextBlock GValue => BackgroundGValue;
        public TextBlock BValue => BackgroundBValue;
        public Border ColorPreview => BackgroundColorPreview;
        public Button ApplyBtn => ApplyBackgroundColorBtn;
        public Border WhiteboardBtn => WhiteboardModeBtn;
        public Border BlackboardBtn => BlackboardModeBtn;
        public Border DarkModeBtnControl => DarkModeBtn;
        public RadioButton SolidPatternBtn => BackgroundSolidPatternBtn;
        public RadioButton DotsPatternBtn => BackgroundDotsPatternBtn;
        public RadioButton GridPatternBtn => BackgroundGridPatternBtn;
        public Button CloseButtonControl => Shell?.CloseButtonControl;

        public void SetBackgroundPattern(int pattern)
        {
            pattern = pattern == 1 ? 1 : pattern == 2 ? 2 : 0;
            BackgroundSolidPatternBtn.IsChecked = pattern == 0;
            BackgroundDotsPatternBtn.IsChecked = pattern == 1;
            BackgroundGridPatternBtn.IsChecked = pattern == 2;
        }

        public BackgroundPalettePopupContent()
        {
            InitializeComponent();
            Shell.InnerContent = InnerContentHost.Content;
        }
    }
}
