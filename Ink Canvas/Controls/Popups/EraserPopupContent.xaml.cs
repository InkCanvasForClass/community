using Ink_Canvas.Properties;
using System;
using System.Windows;
using System.Windows.Controls;

namespace Ink_Canvas.Controls
{
    public partial class EraserPopupContent : UserControl
    {
        public static readonly DependencyProperty IsBoardModeProperty = DependencyProperty.Register(
            nameof(IsBoardMode), typeof(bool), typeof(EraserPopupContent),
            new PropertyMetadata(false, OnIsBoardModeChanged));

        private static void OnIsBoardModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var control = (EraserPopupContent)d;
            control.ClearInkAndHistoryButton.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed;
        }

        public bool IsBoardMode
        {
            get => (bool)GetValue(IsBoardModeProperty);
            set => SetValue(IsBoardModeProperty, value);
        }

        public ComboBox EraserSizeComboBox => ComboBoxEraserSize;
        public TabControl EraserTypeTab => EraserTypeTabControl;
        public PopupTabTitleBar TabBar => Shell?.TabBar;
        public bool IntegratedMode { get; private set; }
        public event EventHandler<int> ToolTabSelectionChanged;

        public int SelectedToolIndex
        {
            get => Shell?.SelectedTabIndex ?? 0;
            set
            {
                if (Shell == null) return;
                Shell.SelectedTabIndex = value;
            }
        }

        public Button ClearInkBtn => ClearInkButton;
        public Button ClearInkAndHistoryBtn => ClearInkAndHistoryButton;

        public Button CloseButtonControl => Shell?.CloseButtonControl;

        public EraserPopupContent()
        {
            InitializeComponent();
            Shell.InnerContent = InnerContentHost.Content;
            Shell.TabBar.SelectedIndexChanged += (_, index) =>
            {
                UpdateAreaSettingsVisibility();
                if (!_suppressToolTabEvent)
                    ToolTabSelectionChanged?.Invoke(this, index);
            };
            ConfigureToolTabs(integrated: false, selectedIndex: 0);
        }

        private bool _suppressToolTabEvent;

        public void ConfigureToolTabs(bool integrated, int selectedIndex)
        {
            _suppressToolTabEvent = true;
            IntegratedMode = integrated;
            Shell.TabBar.Tabs.Clear();
            Shell.TabBar.Tabs.Add(new PopupTabItem
            {
                Header = FloatingBarStrings.FloatingBar_AreaEraser
            });
            if (integrated)
            {
                Shell.TabBar.Tabs.Add(new PopupTabItem
                {
                    Header = FloatingBarStrings.Board_StrokeEraser
                });
            }

            Shell.SelectedTabIndex = integrated ? Math.Clamp(selectedIndex, 0, 1) : 0;
            UpdateAreaSettingsVisibility();
            _suppressToolTabEvent = false;
        }

        private void UpdateAreaSettingsVisibility()
        {
            if (_AreaSettingsPanel != null)
            {
                _AreaSettingsPanel.Visibility = Shell.SelectedTabIndex == 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }
    }
}
