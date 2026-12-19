using iNKORE.UI.WPF.Modern.Controls;
using System.Windows.Controls;

namespace Ink_Canvas.Controls
{
    public partial class SelectionOptionsPopupContent : UserControl
    {
        public Button CloseButtonControl => Shell?.CloseButtonControl;
        public Button SelectAllButton => SelectAllStrokesButton;
        public ToggleSwitch TwoFingerTranslateToggle => ToggleSwitchSelectionTwoFingerTranslate;
        public ToggleSwitch TwoFingerZoomToggle => ToggleSwitchSelectionTwoFingerZoom;
        public ToggleSwitch TwoFingerRotationToggle => ToggleSwitchSelectionTwoFingerRotation;

        public SelectionOptionsPopupContent()
        {
            InitializeComponent();
            Shell.InnerContent = InnerContentHost.Content;
        }
    }
}
