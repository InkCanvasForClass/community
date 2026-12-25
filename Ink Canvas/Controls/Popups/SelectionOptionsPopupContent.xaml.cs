using System.Windows.Controls;

namespace Ink_Canvas.Controls
{
    public partial class SelectionOptionsPopupContent : UserControl
    {
        public Button CloseButtonControl => Shell?.CloseButtonControl;
        public Button SelectAllButton => SelectAllStrokesButton;
        public RadioButton LassoModeButton => LassoSelectionModeButton;
        public RadioButton RectangleModeButton => RectangleSelectionModeButton;
        public SettingsSwitch TwoFingerZoomToggle => ToggleSwitchSelectionTwoFingerZoom;
        public SettingsSwitch TwoFingerRotationToggle => ToggleSwitchSelectionTwoFingerRotation;

        public SelectionOptionsPopupContent()
        {
            InitializeComponent();
            Shell.InnerContent = InnerContentHost.Content;
        }
    }
}
