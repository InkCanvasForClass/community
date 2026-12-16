using GongSolutions.Wpf.DragDrop;
using Ink_Canvas.Controls.Toolbar;
using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Ink_Canvas.Windows.SettingsViews.Pages
{
    public enum ToolbarMenuScope
    {
        FloatingBar = 0,
        Board = 1
    }

    /// <summary>
    /// “更多”组件的菜单编排面板。浮动工具栏与白板共用同一套交互，只切换配置文件和作用范围。
    /// </summary>
    public partial class ToolbarMenuEditor : UserControl, IDropTarget
    {
        private const int MaxMenuItems = 9;
        private bool _suppressSave;
        private bool _isLoaded;
        private ToolbarMenuScope _menuScope = ToolbarMenuScope.FloatingBar;

        public ObservableCollection<string> AddedItems { get; } = new ObservableCollection<string>();

        public ToolbarMenuScope MenuScope
        {
            get => _menuScope;
            set
            {
                if (_menuScope == value) return;
                _menuScope = value;
                if (IsLoaded) LoadSettings();
            }
        }

        public ToolbarMenuEditor()
        {
            InitializeComponent();
            AddedList.ItemsSource = AddedItems;
            GongSolutions.Wpf.DragDrop.DragDrop.SetDropHandler(AddedList, this);
            GongSolutions.Wpf.DragDrop.DragDrop.SetIsDragSource(LibraryList, true);
            Loaded += (_, __) =>
            {
                if (_isLoaded) return;
                LoadSettings();
                _isLoaded = true;
            };
        }

        private void LoadSettings()
        {
            DescriptionText.Text = MenuScope == ToolbarMenuScope.FloatingBar
                ? NavStrings.Menu_ToolbarDesc
                : NavStrings.Menu_BoardDesc;

            var layout = MenuScope == ToolbarMenuScope.FloatingBar
                ? ToolsMenuRegistry.LoadFloatingBarConfig()
                : ToolsMenuRegistry.LoadBoardConfig();
            var items = MenuScope == ToolbarMenuScope.FloatingBar
                ? layout.FloatingBarItems
                : layout.BoardItems;

            _suppressSave = true;
            AddedItems.Clear();
            foreach (var id in items ?? new List<string>())
                AddedItems.Add(id);
            _suppressSave = false;
            RefreshLibraryList();
            UpdateCustomSettingsPanel();
            UpdateRemoveButtons();
        }

        private void SaveSettings()
        {
            if (_suppressSave || !_isLoaded) return;

            if (MenuScope == ToolbarMenuScope.FloatingBar)
            {
                var layout = ToolsMenuRegistry.LoadFloatingBarConfig();
                layout.FloatingBarItems = AddedItems.ToList();
                ToolsMenuRegistry.SaveFloatingBarConfig(layout);
            }
            else
            {
                var layout = ToolsMenuRegistry.LoadBoardConfig();
                layout.BoardItems = AddedItems.ToList();
                ToolsMenuRegistry.SaveBoardConfig(layout);
            }
        }

        private void RefreshLibraryList()
        {
            var available = ToolsMenuRegistry.AllItems
                .Where(item => !AddedItems.Contains(item.Id))
                .ToList();
            LibraryList.ItemsSource = available;
            var atLimit = AddedItems.Count >= MaxMenuItems;
            LibraryList.IsEnabled = !atLimit;
            LibraryLimitHint.Visibility = atLimit ? Visibility.Visible : Visibility.Collapsed;
        }

        private void AddLibraryItem_Click(object sender, RoutedEventArgs e)
        {
            if (AddedItems.Count >= MaxMenuItems) return;
            if (sender is FrameworkElement { DataContext: ToolsMenuItemInfo item })
            {
                AddedItems.Add(item.Id);
                RefreshLibraryList();
                SaveSettings();
            }
        }

        private void RemoveItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: string id })
            {
                AddedItems.Remove(id);
                RefreshLibraryList();
                UpdateCustomSettingsPanel();
                SaveSettings();
            }
        }

        private void AddedList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateRemoveButtons();
            UpdateCustomSettingsPanel();
        }

        private void LibraryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            SettingsListItemHelper.UpdateButtonVisibility(LibraryList, "BtnAddItem");
        }

        private void ListViewItem_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is Control control)
            {
                control.ApplyTemplate();
                if (control.Template.FindName("PressedBackground", control) is FrameworkElement indicator)
                    indicator.Width = 3;
            }
        }

        private void UpdateRemoveButtons()
            => SettingsListItemHelper.UpdateRemoveButtonVisibility(AddedList, "BtnRemoveItem");

        private void UpdateCustomSettingsPanel()
        {
            CustomSettingsHost.Content = null;
            CustomSettingsBorder.Visibility = Visibility.Collapsed;

            var selectedId = AddedList.SelectedItem as string;
            if (string.IsNullOrEmpty(selectedId)) return;

            var item = ToolsMenuRegistry.FindItem(selectedId);
            if (item?.CustomSettingsPanelFactory == null) return;

            CustomSettingsHost.Content = item.CustomSettingsPanelFactory();
            CustomSettingsBorder.Visibility = Visibility.Visible;
        }

        private void ButtonReset_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBoxHelper.Show(
                    this,
                    NavStrings.Menu_ResetConfirmMsg,
                    NavStrings.Menu_ResetConfirmTitle,
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }

            var layout = MenuScope == ToolbarMenuScope.FloatingBar
                ? ToolsMenuRegistry.CreateDefaultFloatingBarLayout()
                : ToolsMenuRegistry.CreateDefaultBoardLayout();
            var items = MenuScope == ToolbarMenuScope.FloatingBar
                ? layout.FloatingBarItems
                : layout.BoardItems;

            _suppressSave = true;
            AddedItems.Clear();
            foreach (var id in items)
                AddedItems.Add(id);
            _suppressSave = false;

            RefreshLibraryList();
            UpdateCustomSettingsPanel();
            UpdateRemoveButtons();
            SaveSettings();

            var mainWindow = Application.Current?.Windows.OfType<MainWindow>().FirstOrDefault();
            mainWindow?.ShowNotification(NavStrings.Menu_ResetDone);
        }

        void IDropTarget.DragOver(IDropInfo dropInfo)
        {
            if (dropInfo.Data is ToolsMenuItemInfo)
            {
                if (AddedItems.Count >= MaxMenuItems)
                {
                    dropInfo.Effects = DragDropEffects.None;
                    return;
                }

                dropInfo.DropTargetAdorner = DropTargetAdorners.Insert;
                dropInfo.Effects = DragDropEffects.Copy;
            }
            else if (dropInfo.Data is string)
            {
                dropInfo.DropTargetAdorner = DropTargetAdorners.Insert;
                dropInfo.Effects = DragDropEffects.Move;
            }
        }

        void IDropTarget.Drop(IDropInfo dropInfo)
        {
            if (dropInfo.Data is ToolsMenuItemInfo item)
            {
                if (AddedItems.Count >= MaxMenuItems || AddedItems.Contains(item.Id)) return;
                var insertIndex = dropInfo.UnfilteredInsertIndex;
                if (insertIndex < 0 || insertIndex > AddedItems.Count)
                    insertIndex = AddedItems.Count;
                AddedItems.Insert(insertIndex, item.Id);
                RefreshLibraryList();
                SaveSettings();
            }
            else if (dropInfo.Data is string id)
            {
                var oldIndex = AddedItems.IndexOf(id);
                if (oldIndex < 0) return;
                var newIndex = dropInfo.UnfilteredInsertIndex;
                if (oldIndex < newIndex) newIndex--;
                newIndex = Math.Max(0, Math.Min(newIndex, AddedItems.Count - 1));
                if (oldIndex != newIndex)
                    AddedItems.Move(oldIndex, newIndex);
                SaveSettings();
            }
        }
    }

    public class ToolsMenuIdToNameConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is string id
                ? ToolsMenuRegistry.FindItem(id)?.DisplayName ?? id
                : value ?? string.Empty;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }

    public class ToolsMenuIdToPathDataConverter : IdToPathDataConverterBase
    {
        protected override string ConvertIdToGeometryString(string id)
            => ToolsMenuRegistry.FindItem(id)?.IconGeometry;
    }
}
