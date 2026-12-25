using System.Collections.Generic;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ink_Canvas.Controls
{
    public partial class BackgroundPalettePopupContent : UserControl
    {
        private RadioButton[] _presetButtons;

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
        public Border SolidPatternPreview => BackgroundSolidPatternPreview;
        public Border DotsPatternPreview => BackgroundDotsPatternPreview;
        public Border GridPatternPreview => BackgroundGridPatternPreview;
        public IReadOnlyList<RadioButton> PresetButtons => _presetButtons ??= new[]
        {
            BackgroundGreenPresetBtn,
            BackgroundNavyPresetBtn,
            BackgroundBlackPresetBtn,
            BackgroundWhitePresetBtn,
            BackgroundLightGrayPresetBtn,
            BackgroundIvoryPresetBtn
        };
        public Button CloseButtonControl => Shell?.CloseButtonControl;

        public void SetBackgroundPattern(int pattern)
        {
            pattern = BackgroundPatternVisual.NormalizePattern(pattern);
            BackgroundSolidPatternBtn.IsChecked = pattern == 0;
            BackgroundDotsPatternBtn.IsChecked = pattern == 1;
            BackgroundGridPatternBtn.IsChecked = pattern == 2;
        }

        public void SetPreviewAppearance(Color color, int activePattern)
        {
            BackgroundColorPreview.Background =
                BackgroundPatternVisual.CreateBrush(color, activePattern);
            BackgroundSolidPatternPreview.Background =
                BackgroundPatternVisual.CreateBrush(color, 0);
            BackgroundDotsPatternPreview.Background =
                BackgroundPatternVisual.CreateBrush(color, 1);
            BackgroundGridPatternPreview.Background =
                BackgroundPatternVisual.CreateBrush(color, 2);
            SetBackgroundPattern(activePattern);

            uint rgb = BackgroundPatternVisual.RgbFromColor(color);
            foreach (var button in PresetButtons)
            {
                button.IsChecked = button.Tag is string tag
                    && BackgroundPatternVisual.TryParseHexRgb(tag, out var preset)
                    && BackgroundPatternVisual.RgbFromColor(preset) == rgb;
            }
        }

        public BackgroundPalettePopupContent()
        {
            InitializeComponent();
            Shell.InnerContent = InnerContentHost.Content;
            SetPreviewAppearance(Colors.White, 0);
        }
    }
}
