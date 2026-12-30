using System.Windows;
using System.Windows.Controls;

namespace Ink_Canvas.Controls
{
    public partial class GesturePopupContent : UserControl
    {
        /// <summary>页签与多指书写状态互相驱动时防止递归。</summary>
        private bool _syncingTabs;

        // 从「双指手势」页切到「多指书写」页前记住的三项状态，切回来时恢复。
        private bool _hasSavedTwoFingerStates;
        private bool _savedTranslate;
        private bool _savedZoom;
        private bool _savedRotation;
        private bool _boothRoamingMode;
        private bool _rotationRowAvailable = true;

        /// <summary>多指书写状态载体（UI 上不显示，由页签选择驱动）。</summary>
        public SettingsSwitch MultiTouchToggle => ToggleSwitchEnableMultiTouchMode;

        public SettingsSwitch TwoFingerTranslateToggle => ToggleSwitchEnableTwoFingerTranslate;
        public SettingsSwitch TwoFingerZoomToggle => ToggleSwitchEnableTwoFingerZoom;
        public SettingsSwitch TwoFingerRotationToggle => ToggleSwitchEnableTwoFingerRotation;
        public FrameworkElement TwoFingerMoveRowControl => TwoFingerMoveRow;
        public FrameworkElement TwoFingerZoomRowControl => TwoFingerZoomRow;
        public FrameworkElement TwoFingerRotationRow => TwoFingerRotateRow;

        public Button CloseButtonControl => Shell?.CloseButtonControl;

        public void SetBoothRoamingMode(bool enabled)
        {
            _boothRoamingMode = enabled;
            UpdateOptionsEnabled();
        }

        public void SetRotationRowAvailable(bool available)
        {
            _rotationRowAvailable = available;
            UpdateOptionsEnabled();
        }

        public FrameworkElement TwoFingerGestureSimpleStackPanel { get; }

        public GesturePopupContent()
        {
            InitializeComponent();
            Shell.InnerContent = InnerContentHost.Content;
            TwoFingerGestureSimpleStackPanel = GestureOptionsPanel;

            Shell.TabBar.Tabs.Add(new PopupTabItem
            {
                Header = Properties.FloatingBarStrings.FloatingBar_Gesture_MultiTouchWriting
            });
            Shell.TabBar.Tabs.Add(new PopupTabItem
            {
                Header = Properties.FloatingBarStrings.FloatingBar_Gesture_TwoFinger
            });
            Shell.TabBar.SelectedIndexChanged += (_, index) => OnTabChanged(index);

            ToggleSwitchEnableMultiTouchMode.Toggled += MultiTouchToggle_Toggled;

            _syncingTabs = true;
            try
            {
                Shell.TabBar.SelectedIndex = ToggleSwitchEnableMultiTouchMode.IsOn ? 0 : 1;
            }
            finally
            {
                _syncingTabs = false;
            }
            UpdateOptionsEnabled();
        }

        /// <summary>页签切换即模式切换：多指书写页 = 开启多指书写，双指手势页 = 关闭。</summary>
        private void OnTabChanged(int index)
        {
            if (_syncingTabs) return;

            _syncingTabs = true;
            try
            {
                if (index == 0)
                {
                    if (!ToggleSwitchEnableMultiTouchMode.IsOn)
                    {
                        // 进入多指书写前记住当前双指手势选择（互斥逻辑会立即把它们关掉）。
                        _savedTranslate = ToggleSwitchEnableTwoFingerTranslate.IsOn;
                        _savedZoom = ToggleSwitchEnableTwoFingerZoom.IsOn;
                        _savedRotation = ToggleSwitchEnableTwoFingerRotation.IsOn;
                        _hasSavedTwoFingerStates = true;
                    }

                    ToggleSwitchEnableMultiTouchMode.IsOn = true;
                }
                else
                {
                    ToggleSwitchEnableMultiTouchMode.IsOn = false;

                    if (_hasSavedTwoFingerStates)
                    {
                        ToggleSwitchEnableTwoFingerTranslate.IsOn = _savedTranslate;
                        ToggleSwitchEnableTwoFingerZoom.IsOn = _savedZoom;
                        ToggleSwitchEnableTwoFingerRotation.IsOn = _savedRotation;
                        _hasSavedTwoFingerStates = false;
                    }
                }
            }
            finally
            {
                _syncingTabs = false;
            }

            UpdateOptionsEnabled();
        }

        /// <summary>外部（设置加载、模式切换回填）改变多指书写状态时，页签跟着切过去。</summary>
        private void MultiTouchToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_syncingTabs) return;

            _syncingTabs = true;
            try
            {
                Shell.TabBar.SelectedIndex = ToggleSwitchEnableMultiTouchMode.IsOn ? 0 : 1;
            }
            finally
            {
                _syncingTabs = false;
            }

            UpdateOptionsEnabled();
        }

        /// <summary>多指书写开启时，双指手势三项仍显示但置灰、不可操作。</summary>
        private void UpdateOptionsEnabled()
        {
            bool enabled = !ToggleSwitchEnableMultiTouchMode.IsOn && !_boothRoamingMode;

            TwoFingerMoveRow.Visibility = _boothRoamingMode ? Visibility.Collapsed : Visibility.Visible;
            SetRowEnabled(TwoFingerMoveRow, enabled);
            SetRowEnabled(TwoFingerZoomRow, enabled);
            SetRowEnabled(TwoFingerRotateRow, enabled && _rotationRowAvailable);
        }

        private static void SetRowEnabled(FrameworkElement row, bool enabled)
        {
            if (row == null) return;
            row.IsEnabled = enabled;
            row.Opacity = enabled ? 1.0 : 0.4;
        }
    }
}
