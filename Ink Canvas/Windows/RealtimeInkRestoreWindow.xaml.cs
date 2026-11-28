using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;

namespace Ink_Canvas.Windows
{
    /// <summary>
    /// 按日期 + 分钟恢复实时保存的白板墨迹：先用日期下拉框缩小范围，
    /// 再从该日期的快照列表中选择具体时间点恢复到当前画板。
    /// </summary>
    public partial class RealtimeInkRestoreWindow : Window
    {
        private readonly MainWindow _mainWindow;
        private List<MainWindow.RealtimeInkSnapshot> _allSnapshots = new List<MainWindow.RealtimeInkSnapshot>();

        public RealtimeInkRestoreWindow(MainWindow mainWindow)
        {
            InitializeComponent();
            _mainWindow = mainWindow;
            Owner = mainWindow;
            Topmost = mainWindow.Topmost;
            LoadSnapshots();
        }

        private static string DateKeyOf(MainWindow.RealtimeInkSnapshot snapshot)
            => snapshot.DateText != null && snapshot.DateText.Length >= 10
                ? snapshot.DateText.Substring(0, 10)
                : snapshot.DateText ?? string.Empty;

        private void LoadSnapshots()
        {
            _allSnapshots = MainWindow.GetAvailableRealtimeInkSnapshots();
            var dates = _allSnapshots.Select(DateKeyOf)
                .Where(d => !string.IsNullOrEmpty(d))
                .Distinct()
                .OrderByDescending(d => d)
                .ToList();

            DateComboBox.ItemsSource = dates;
            if (dates.Count > 0)
                DateComboBox.SelectedIndex = 0; // 默认最新日期，触发筛选
            else
                FilterSnapshots();
        }

        private void DateComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
            => FilterSnapshots();

        private void FilterSnapshots()
        {
            var selectedDate = DateComboBox.SelectedItem as string;
            var list = string.IsNullOrEmpty(selectedDate)
                ? _allSnapshots
                : _allSnapshots.Where(s => string.Equals(DateKeyOf(s), selectedDate, System.StringComparison.Ordinal)).ToList();

            SnapshotListView.ItemsSource = list;
            EmptyTextBlock.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void RestoreButton_Click(object sender, RoutedEventArgs e)
        {
            if (SnapshotListView.SelectedItem is not MainWindow.RealtimeInkSnapshot snapshot) return;
            if (string.IsNullOrWhiteSpace(snapshot.Path) || !File.Exists(snapshot.Path))
            {
                MessageBoxHelper.Show(this,
                    MainWindowStrings.Main_RestoreInk_Empty,
                    MainWindowStrings.Main_RestoreInk_Title,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var answer = MessageBoxHelper.Show(this,
                MainWindowStrings.Main_RestoreInk_Confirm,
                MainWindowStrings.Main_RestoreInk_ConfirmTitle,
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;

            _mainWindow.RestoreRealtimeInkSnapshot(snapshot.Path);
            DialogResult = true;
            Close();
        }
    }
}
