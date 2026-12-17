using GongSolutions.Wpf.DragDrop;
using Ink_Canvas.Controls.Toolbar;
using Ink_Canvas.Controls.Toolbar.BoardToolbar;
using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using MessageBox = System.Windows.MessageBox;
using SettingsPageBase = Ink_Canvas.Windows.SettingsViews.Handy.SettingsPage;

namespace Ink_Canvas.Windows.SettingsViews.Pages
{
    public partial class BoardToolbarPage : SettingsPageBase
    {
        private void ListViewItem_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Control control)
            {
                control.ApplyTemplate();
                if (control.Template.FindName("PressedBackground", control) is FrameworkElement indicator)
                {
                    indicator.Width = 3;
                }
            }
        }

        private static readonly string LogTag = "BoardToolbarPage";
        private bool _isLoaded;
        private bool _suppressConfigChange;
        private bool _suppressSave;
        private bool _isVideoBoothScope;
        private readonly ObservableCollection<IBoardToolbarItem> _availableItems = new();
        private readonly ICollectionView _availableItemsView;

        private BoardToolbarLayoutSettings _currentLayout;
        private string _currentAreaId = "center";

        /// <summary>
        /// true 时编辑视频展台专用工具栏配置；false 时编辑白板工具栏配置。
        /// </summary>
        public bool IsVideoBoothScope
        {
            get => _isVideoBoothScope;
            set
            {
                if (_isVideoBoothScope == value) return;
                _isVideoBoothScope = value;
                UpdateScopeConverters();
                RefreshAvailableItems();
                if (_isLoaded)
                    LoadSettings();
                else
                    RefreshGroupsDisplay();
            }
        }

        public ObservableCollection<BoardToolbarGroupEntry> AreaGroups { get; } = new();
        public BoardGroupChildrenDropHandler GroupDropHandler { get; }
        public BoardGroupListDropHandler GroupListDropHandler { get; }

        public ICollectionView AvailableItems => _availableItemsView;

        public static readonly DependencyProperty SelectedEntryProperty =
            DependencyProperty.Register(nameof(SelectedEntry), typeof(BoardToolbarComponentEntry), typeof(BoardToolbarPage),
                new PropertyMetadata(null, OnSelectedEntryChanged));

        public BoardToolbarComponentEntry SelectedEntry
        {
            get => (BoardToolbarComponentEntry)GetValue(SelectedEntryProperty);
            set => SetValue(SelectedEntryProperty, value);
        }

        private static void OnSelectedEntryChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var page = (BoardToolbarPage)d;
            page.UpdatePropertiesPanel();
        }

        public static readonly DependencyProperty SettingsTabIndexProperty =
            DependencyProperty.Register(nameof(SettingsTabIndex), typeof(int), typeof(BoardToolbarPage),
                new PropertyMetadata(0));

        public int SettingsTabIndex
        {
            get => (int)GetValue(SettingsTabIndexProperty);
            set => SetValue(SettingsTabIndexProperty, value);
        }

        public BoardToolbarPage()
        {
            _availableItemsView = new ListCollectionView(_availableItems);
            _availableItemsView.GroupDescriptions.Add(
                new PropertyGroupDescription(nameof(IBoardToolbarItem.Category)));
            GroupDropHandler = new BoardGroupChildrenDropHandler(this);
            GroupListDropHandler = new BoardGroupListDropHandler(this);
            InitializeComponent();
            DataContext = this;
            UpdateScopeConverters();
            RefreshAvailableItems();
            Loaded += OnPageLoaded;
        }

        private void RefreshAvailableItems()
        {
            _availableItems.Clear();
            foreach (var item in BoardToolbarRegistry.GetAvailableItems(IsVideoBoothScope))
                _availableItems.Add(item);
        }

        public void SelectMoreMenuTab()
        {
            if (SettingsTabControl == null || MoreMenuTab == null) return;
            SettingsTabControl.SelectedItem = MoreMenuTab;
        }

        private void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            try
            {
                LogHelper.WriteLogToFile($"{LogTag}: OnPageLoaded 开始", LogHelper.LogType.Info);
                UpdateScopeConverters();
                RefreshAvailableItems();
                ApplyScopePresentation();
                LoadSettings();
                RadioAreaCenter.IsChecked = true;
                _currentAreaId = "center";
                RefreshAreaPanel();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"{LogTag}: OnPageLoaded 异常: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}", LogHelper.LogType.Error);
            }
            _isLoaded = true;
        }

        #region Config file management

        private string ActiveConfigName
        {
            get
            {
                var name = IsVideoBoothScope
                    ? SettingsManager.Settings?.VideoBoothToolbarConfigName
                    : SettingsManager.Settings?.BoardToolbarConfigName;
                return string.IsNullOrWhiteSpace(name) ? "default" : name;
            }
            set
            {
                if (SettingsManager.Settings == null) return;
                if (IsVideoBoothScope)
                    SettingsManager.Settings.VideoBoothToolbarConfigName = value;
                else
                    SettingsManager.Settings.BoardToolbarConfigName = value;
            }
        }

        private BoardToolbarLayoutSettings CreateDefaultLayout()
        {
            return IsVideoBoothScope
                ? BoardToolbarLayoutSettings.CreateDefaultVideoBooth()
                : BoardToolbarLayoutSettings.CreateDefault();
        }

        private void ApplyScopePresentation()
        {
            if (BoardMenuEditorScrollViewer != null)
                BoardMenuEditorScrollViewer.Visibility = IsVideoBoothScope ? Visibility.Collapsed : Visibility.Visible;
            if (EmbeddedVideoBoothMenuPage != null)
                EmbeddedVideoBoothMenuPage.Visibility = IsVideoBoothScope ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateScopeConverters()
        {
            var videoBooth = IsVideoBoothScope;
            if (Resources["IdToNameConverter"] is BoardIdToDisplayNameConverter displayNameConverter)
                displayNameConverter.VideoBooth = videoBooth;
            if (Resources["IdToIconKeyConverter"] is BoardIdToIconKeyConverter iconKeyConverter)
                iconKeyConverter.VideoBooth = videoBooth;
            if (Resources["IdToIconVisibilityConverter"] is BoardIdToIconVisibilityConverter iconVisibilityConverter)
                iconVisibilityConverter.VideoBooth = videoBooth;
            if (Resources["IdToPathDataConverter"] is BoardIdToPathDataConverter pathDataConverter)
                pathDataConverter.VideoBooth = videoBooth;
        }

        private void RefreshConfigFileList()
        {
            _suppressConfigChange = true;
            ComboBoxConfigFile.Items.Clear();
            var files = BoardToolbarRegistry.ListConfigFiles(IsVideoBoothScope);
            foreach (var name in files)
                ComboBoxConfigFile.Items.Add(name);

            var activeName = ActiveConfigName;
            var idx = files.IndexOf(activeName);
            ComboBoxConfigFile.SelectedIndex = idx >= 0 ? idx : 0;
            _suppressConfigChange = false;
        }

        private void ComboBoxConfigFile_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressConfigChange || !_isLoaded) return;
            var name = ComboBoxConfigFile.SelectedItem as string;
            if (string.IsNullOrEmpty(name)) return;

            ActiveConfigName = name;
            SettingsManager.SaveSettingsToFile();
            LoadSettings();
            RebuildMainWindowBoardToolbar();
        }

        private void ButtonNewConfig_Click(object sender, RoutedEventArgs e)
        {
            var existing = BoardToolbarRegistry.ListConfigFiles(IsVideoBoothScope);
            var name = GenerateUniqueConfigName(existing, "Config");

            BoardToolbarRegistry.SaveConfigFile(name, CreateDefaultLayout(), IsVideoBoothScope);
            ActiveConfigName = name;
            SettingsManager.SaveSettingsToFile();
            RefreshConfigFileList();
            LoadSettings();
            RebuildMainWindowBoardToolbar();
        }

        private void ButtonDuplicateConfig_Click(object sender, RoutedEventArgs e)
        {
            var currentName = ComboBoxConfigFile.SelectedItem as string;
            if (string.IsNullOrEmpty(currentName)) return;

            var existing = BoardToolbarRegistry.ListConfigFiles(IsVideoBoothScope);
            var name = GenerateUniqueConfigName(existing, currentName + "_copy");

            var layout = BoardToolbarRegistry.LoadConfigFile(currentName, IsVideoBoothScope) ?? CreateDefaultLayout();
            BoardToolbarRegistry.SaveConfigFile(name, layout, IsVideoBoothScope);
            ActiveConfigName = name;
            SettingsManager.SaveSettingsToFile();
            RefreshConfigFileList();
            LoadSettings();
            RebuildMainWindowBoardToolbar();
        }

        private static string GenerateUniqueConfigName(IReadOnlyList<string> existing, string baseName)
        {
            if (!existing.Contains(baseName, StringComparer.OrdinalIgnoreCase))
                return baseName;
            for (int i = 2; ; i++)
            {
                var candidate = $"{baseName}{i}";
                if (!existing.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                    return candidate;
            }
        }

        private void ButtonDeleteConfig_Click(object sender, RoutedEventArgs e)
        {
            var name = ComboBoxConfigFile.SelectedItem as string;
            if (string.IsNullOrEmpty(name)) return;

            var files = BoardToolbarRegistry.ListConfigFiles(IsVideoBoothScope);
            if (files.Count <= 1)
            {
                MessageBoxHelper.Show(this, FloatingBarStrings.ToolbarPage_AtLeastOneConfig, FloatingBarStrings.ToolbarPage_Hint, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (MessageBoxHelper.Show(this, $"{FloatingBarStrings.ToolbarPage_ConfirmDeleteConfig} \"{name}\"?", FloatingBarStrings.ToolbarPage_ConfirmDelete,
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            BoardToolbarRegistry.DeleteConfigFile(name, IsVideoBoothScope);
            if (ActiveConfigName == name)
            {
                ActiveConfigName = "default";
                SettingsManager.SaveSettingsToFile();
            }
            RefreshConfigFileList();
            LoadSettings();
            RebuildMainWindowBoardToolbar();
        }

        private void ButtonRefreshConfig_Click(object sender, RoutedEventArgs e)
        {
            RefreshConfigFileList();
            LoadSettings();
            RebuildMainWindowBoardToolbar();
        }

        private void ButtonOpenConfigFolder_Click(object sender, RoutedEventArgs e)
        {
            var dir = BoardToolbarRegistry.GetConfigDirectory(IsVideoBoothScope);
            if (!System.IO.Directory.Exists(dir))
                System.IO.Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }

        #endregion

        #region Settings load/save

        private void LoadSettings()
        {
            LogHelper.WriteLogToFile($"{LogTag}: LoadSettings 开始", LogHelper.LogType.Info);
            SelectedEntry = null;
            AreaGroups.Clear();

            RefreshConfigFileList();

            _currentLayout = BoardToolbarRegistry.LoadActiveConfig(IsVideoBoothScope);
            RefreshAreaPanel();

            LogHelper.WriteLogToFile($"{LogTag}: LoadSettings 完成 Areas={_currentLayout?.Areas?.Count ?? 0}", LogHelper.LogType.Info);
        }

        internal void SaveSettings()
        {
            if (!_isLoaded || _suppressSave) return;
            try
            {
                SyncAreaBack();
                var configName = ActiveConfigName;
                BoardToolbarRegistry.SaveConfigFile(configName, _currentLayout, IsVideoBoothScope);
                LogHelper.WriteLogToFile($"{LogTag}: 配置已保存到 [{configName}]", LogHelper.LogType.Info);
                RebuildMainWindowBoardToolbar();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"{LogTag}: SaveSettings 异常: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}", LogHelper.LogType.Error);
            }
        }

        private void SyncAreaBack()
        {
            if (_currentLayout == null) return;
            var area = _currentLayout.Areas.FirstOrDefault(a =>
                string.Equals(a.Id, _currentAreaId, StringComparison.OrdinalIgnoreCase));
            if (area == null) return;

            area.Groups = new List<BoardToolbarGroupEntry>(AreaGroups.Select(g =>
            {
                var ng = new BoardToolbarGroupEntry { Id = g.Id };
                ng.Components = new List<BoardToolbarComponentEntry>(g.Components.Select(CloneEntry));
                return ng;
            }));
        }

        private static BoardToolbarComponentEntry CloneEntry(BoardToolbarComponentEntry source)
        {
            var clone = new BoardToolbarComponentEntry
            {
                Id = source.Id,
                HidingRuleset = source.HidingRuleset?.Clone()
            };
            if (source.Settings != null && source.Settings.Count > 0)
                clone.Settings = new Dictionary<string, object>(source.Settings);
            return clone;
        }

        private void RebuildMainWindowBoardToolbar()
        {
            Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    var mainWindow = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
                    mainWindow?.RebuildBoardToolbar();
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"{LogTag}: RebuildBoardToolbar 异常: {ex.Message}", LogHelper.LogType.Error);
                }
            }));
        }

        #endregion

        #region Area management

        private void AreaRadioButton_Changed(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SyncAreaBack();

            if (RadioAreaLeft.IsChecked == true) _currentAreaId = "left";
            else if (RadioAreaCenter.IsChecked == true) _currentAreaId = "center";
            else if (RadioAreaRight.IsChecked == true) _currentAreaId = "right";

            RefreshAreaPanel();
        }

        private void RefreshAreaPanel()
        {
            AreaGroups.Clear();
            SelectedEntry = null;

            var area = _currentLayout?.Areas?.FirstOrDefault(a =>
                string.Equals(a.Id, _currentAreaId, StringComparison.OrdinalIgnoreCase));
            if (area == null) return;

            foreach (var group in area.Groups)
            {
                var ng = new BoardToolbarGroupEntry { Id = group.Id };
                ng.Components = new List<BoardToolbarComponentEntry>(group.Components.Select(CloneEntry));
                AreaGroups.Add(ng);
            }

            AreaGroupsControl.ItemsSource = AreaGroups;
        }

        internal void RefreshGroupsDisplay()
        {
            AreaGroupsControl.ItemsSource = null;
            AreaGroupsControl.ItemsSource = AreaGroups;
        }

        private BoardToolbarAreaEntry FindOrCreateArea(string areaId)
        {
            var area = _currentLayout?.Areas?.FirstOrDefault(a =>
                string.Equals(a.Id, areaId, StringComparison.OrdinalIgnoreCase));
            if (area == null && _currentLayout != null)
            {
                area = new BoardToolbarAreaEntry { Id = areaId };
                _currentLayout.Areas.Add(area);
            }
            return area;
        }

        #endregion

        #region Item management

        private void RemoveGroupChildItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is BoardToolbarComponentEntry entry)
            {
                foreach (var group in AreaGroups)
                {
                    if (group.Components.Remove(entry))
                    {
                        if (SelectedEntry == entry) SelectedEntry = null;
                        RefreshGroupsDisplay();
                        SaveSettings();
                        return;
                    }
                }
            }
        }

        private void GroupChildList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is ListView listView)
            {
                SettingsListItemHelper.UpdateRemoveButtonVisibility(listView, "BtnRemoveGroupChild");
            }
        }

        private void LibraryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is ItemsControl itemsControl)
                SettingsListItemHelper.UpdateButtonVisibility(itemsControl, "BtnAddItem");
        }

        private void AddLibraryItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is IBoardToolbarItem item)
            {
                if (AreaGroups.Count == 0)
                {
                    var group = new BoardToolbarGroupEntry { Id = "default" };
                    AreaGroups.Add(group);
                }
                var entry = new BoardToolbarComponentEntry
                {
                    Id = item.Id
                };
                AreaGroups.Last().Components.Add(entry);
                SelectedEntry = entry;
                RefreshGroupsDisplay();
                SaveSettings();
            }
        }

        private void ButtonAddRuleGroup_Click(object sender, RoutedEventArgs e)
        {
            var group = new BoardToolbarGroupEntry { Id = $"group-{Guid.NewGuid():N}" };
            AreaGroups.Add(group);
            SaveSettings();
        }

        private void RemoveGroup_Click(object sender, RoutedEventArgs e)
        {
            var group = (sender as FrameworkElement)?.DataContext as BoardToolbarGroupEntry;
            if (group == null) return;
            AreaGroups.Remove(group);
            SaveSettings();
        }

        private void InsertGroupBelow_Click(object sender, RoutedEventArgs e)
        {
            var group = (sender as FrameworkElement)?.DataContext as BoardToolbarGroupEntry;
            if (group == null) return;

            var newGroup = new BoardToolbarGroupEntry { Id = $"group-{Guid.NewGuid():N}" };
            var index = AreaGroups.IndexOf(group);
            AreaGroups.Insert(index + 1, newGroup);
            SaveSettings();
        }

        private void MoveGroupUp_Click(object sender, RoutedEventArgs e)
        {
            var group = (sender as FrameworkElement)?.DataContext as BoardToolbarGroupEntry;
            if (group == null) return;
            var index = AreaGroups.IndexOf(group);
            if (index <= 0) return;
            AreaGroups.Move(index, index - 1);
            SaveSettings();
        }

        private void MoveGroupDown_Click(object sender, RoutedEventArgs e)
        {
            var group = (sender as FrameworkElement)?.DataContext as BoardToolbarGroupEntry;
            if (group == null) return;
            var index = AreaGroups.IndexOf(group);
            if (index < 0 || index >= AreaGroups.Count - 1) return;
            AreaGroups.Move(index, index + 1);
            SaveSettings();
        }

        #endregion

        #region Properties panel

        private void UpdatePropertiesPanel()
        {
            var entry = SelectedEntry;
            if (entry == null) return;
            _suppressSave = true;

            // 组件自定义设置面板（动态生成，如截图组件的全局设置）
            PanelPluginCustomSettings.Children.Clear();
            PanelPluginCustomSettings.Visibility = Visibility.Collapsed;
            var builtinItem = BoardToolbarRegistry.FindItem(entry.Id, IsVideoBoothScope);
            var toolGroupPanel = ToolGroupSettingsPanelBuilder.Build(
                entry.Id,
                entry.GetSettingString,
                entry.SetSetting,
                SaveSettings);
            if (toolGroupPanel != null)
            {
                PanelPluginCustomSettings.Visibility = Visibility.Visible;
                PanelPluginCustomSettings.Children.Add(toolGroupPanel);
            }
            else if (builtinItem?.CustomSettingsPanelFactory != null)
            {
                PanelPluginCustomSettings.Visibility = Visibility.Visible;
                PanelPluginCustomSettings.Children.Add(builtinItem.CustomSettingsPanelFactory());
            }

            TextBoxFixedWidth.Text = entry.GetSettingDouble("fixedWidth")?.ToString() ?? "";
            TextBoxFixedHeight.Text = entry.GetSettingDouble("fixedHeight")?.ToString() ?? "";
            TextBoxMinWidth.Text = entry.GetSettingDouble("minWidth")?.ToString() ?? "";
            TextBoxMinHeight.Text = entry.GetSettingDouble("minHeight")?.ToString() ?? "";
            TextBoxFontSize.Text = entry.GetSettingDouble("fontSize")?.ToString() ?? "";
            TextBoxOpacity.Text = entry.GetSettingDouble("opacity")?.ToString() ?? "";
            TextBoxMarginLeft.Text = entry.GetSettingDouble("marginLeft")?.ToString() ?? "";
            TextBoxMarginTop.Text = entry.GetSettingDouble("marginTop")?.ToString() ?? "";
            TextBoxMarginRight.Text = entry.GetSettingDouble("marginRight")?.ToString() ?? "";
            TextBoxMarginBottom.Text = entry.GetSettingDouble("marginBottom")?.ToString() ?? "";
            UpdateRulesetEditor(entry);

            _suppressSave = false;
        }

        private void ComponentSetting_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isLoaded || SelectedEntry == null || _suppressSave) return;
            WriteComponentSettingsFromUI(SelectedEntry);
            SaveSettings();
        }

        private void WriteComponentSettingsFromUI(BoardToolbarComponentEntry entry)
        {
            WriteDoubleIfNotEmpty(entry, "fixedWidth", TextBoxFixedWidth.Text);
            WriteDoubleIfNotEmpty(entry, "fixedHeight", TextBoxFixedHeight.Text);
            WriteDoubleIfNotEmpty(entry, "minWidth", TextBoxMinWidth.Text);
            WriteDoubleIfNotEmpty(entry, "minHeight", TextBoxMinHeight.Text);
            WriteDoubleIfNotEmpty(entry, "fontSize", TextBoxFontSize.Text);
            WriteDoubleIfNotEmpty(entry, "opacity", TextBoxOpacity.Text);
            WriteDoubleIfNotEmpty(entry, "marginLeft", TextBoxMarginLeft.Text);
            WriteDoubleIfNotEmpty(entry, "marginTop", TextBoxMarginTop.Text);
            WriteDoubleIfNotEmpty(entry, "marginRight", TextBoxMarginRight.Text);
            WriteDoubleIfNotEmpty(entry, "marginBottom", TextBoxMarginBottom.Text);
        }

        private static void WriteDoubleIfNotEmpty(BoardToolbarComponentEntry entry, string key, string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                entry.Settings?.Remove(key);
                return;
            }
            if (double.TryParse(text, out var val))
                entry.SetSetting(key, val);
        }

        private void ButtonResetComponentSettings_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedEntry == null) return;
            SelectedEntry.Settings?.Clear();
            UpdatePropertiesPanel();
            SaveSettings();
        }

        private void UpdateRulesetEditor(BoardToolbarComponentEntry entry)
        {
            var ruleset = entry.HidingRuleset ?? ToolbarRuleset.AlwaysShow();
            ComboBoxRulesetMode.SelectedIndex = (int)ruleset.Mode;
            CheckBoxRulesetReversed.IsChecked = ruleset.IsReversed;
            UpdateBoardRulesetStateIndicator(ruleset);
            ItemsControlGroups.ItemsSource = null;
            ItemsControlGroups.ItemsSource = ruleset.Groups;
        }

        private void UpdateBoardRulesetStateIndicator(ToolbarRuleset ruleset)
        {
            if (ruleset == null)
            {
                EllipseRulesetState.Fill = Brushes.DarkGray;
                return;
            }

            var mainWindow = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
            ToolbarRegistry.EvaluateRuleset(ruleset, BoardToolbarRegistry.BuildRuleContext(mainWindow));
            EllipseRulesetState.Fill = ruleset.State switch
            {
                2 => Brushes.Green,
                1 => Brushes.IndianRed,
                _ => Brushes.DarkGray
            };
        }

        private void EnsureRulesetOwned()
        {
            if (SelectedEntry == null) return;
            if (SelectedEntry.HidingRuleset == null)
                SelectedEntry.HidingRuleset = ToolbarRuleset.AlwaysShow();
        }

        private void RefreshRulesetGroups()
        {
            var groups = SelectedEntry?.HidingRuleset?.Groups;
            ItemsControlGroups.ItemsSource = null;
            ItemsControlGroups.ItemsSource = groups;
        }

        private void ComboBoxRulesetMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded || SelectedEntry == null || _suppressSave) return;
            EnsureRulesetOwned();
            SelectedEntry.HidingRuleset.Mode = (ToolbarLogicalMode)ComboBoxRulesetMode.SelectedIndex;
            SaveSettings();
        }

        private void CheckBoxRulesetReversed_Changed(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded || SelectedEntry == null || _suppressSave) return;
            EnsureRulesetOwned();
            SelectedEntry.HidingRuleset.IsReversed = CheckBoxRulesetReversed.IsChecked == true;
            SaveSettings();
        }

        private void ButtonAddGroup_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedEntry == null) return;
            EnsureRulesetOwned();
            SelectedEntry.HidingRuleset.Groups.Add(new ToolbarRuleGroup
            {
                Rules = new List<ToolbarRule> { new ToolbarRule() }
            });
            RefreshRulesetGroups();
            SaveSettings();
        }

        private void ComboBoxGroupMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded || _suppressSave) return;
            if (sender is FrameworkElement fe && fe.Tag is ToolbarRuleGroup group)
            {
                group.Mode = (ToolbarLogicalMode)((ComboBox)sender).SelectedIndex;
                SaveSettings();
            }
        }

        private void CheckBoxGroupReversed_Changed(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded || _suppressSave) return;
            SaveSettings();
        }

        private void CheckBoxGroupEnabled_Changed(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded || _suppressSave) return;
            SaveSettings();
        }

        private void ButtonAddRule_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is ToolbarRuleGroup group)
            {
                EnsureRulesetOwned();
                group.Rules.Add(new ToolbarRule());
                RefreshRulesetGroups();
                SaveSettings();
            }
        }

        private void ButtonDuplicateGroup_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is ToolbarRuleGroup group)
            {
                EnsureRulesetOwned();
                SelectedEntry.HidingRuleset.Groups.Add(group.Clone());
                RefreshRulesetGroups();
                SaveSettings();
            }
        }

        private void ButtonDeleteGroup_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is ToolbarRuleGroup group)
            {
                EnsureRulesetOwned();
                SelectedEntry.HidingRuleset.Groups.Remove(group);
                RefreshRulesetGroups();
                SaveSettings();
            }
        }

        private void ButtonDeleteRule_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is ToolbarRule rule)
            {
                EnsureRulesetOwned();
                foreach (var group in SelectedEntry.HidingRuleset.Groups)
                {
                    if (group.Rules.Remove(rule)) break;
                }
                RefreshRulesetGroups();
                SaveSettings();
            }
        }

        private void CheckBoxRuleReversed_Changed(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded || _suppressSave) return;
            SaveSettings();
        }

        private void ComboBoxRuleCondition_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded || _suppressSave) return;
            SaveSettings();
        }

        private void ButtonReset_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var configName = ActiveConfigName;
                BoardToolbarRegistry.SaveConfigFile(configName, CreateDefaultLayout(), IsVideoBoothScope);
                SettingsManager.SaveSettingsToFile();
                RebuildMainWindowBoardToolbar();
                LoadSettings();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"{LogTag}: ButtonReset 异常: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}", LogHelper.LogType.Error);
            }
        }

        #endregion
    }

    public class BoardGroupChildrenDropHandler : IDropTarget
    {
        private readonly BoardToolbarPage _page;

        public BoardGroupChildrenDropHandler(BoardToolbarPage page)
        {
            _page = page;
        }

        public void DragOver(IDropInfo dropInfo)
        {
            if (dropInfo.Data is IBoardToolbarItem)
            {
                dropInfo.DropTargetAdorner = DropTargetAdorners.Insert;
                dropInfo.Effects = DragDropEffects.Copy;
            }
            else if (dropInfo.Data is BoardToolbarComponentEntry)
            {
                dropInfo.DropTargetAdorner = DropTargetAdorners.Insert;
                dropInfo.Effects = DragDropEffects.Move;
            }
        }

        public void Drop(IDropInfo dropInfo)
        {
            var group = (dropInfo.VisualTarget as FrameworkElement)?.DataContext as BoardToolbarGroupEntry;
            if (group == null) return;

            if (dropInfo.Data is IBoardToolbarItem item)
            {
                var entry = new BoardToolbarComponentEntry
                {
                    Id = item.Id
                };
                var insertIndex = dropInfo.UnfilteredInsertIndex;
                if (insertIndex < 0 || insertIndex > group.Components.Count)
                    insertIndex = group.Components.Count;
                group.Components.Insert(insertIndex, entry);
                _page.SelectedEntry = entry;
                _page.RefreshGroupsDisplay();
                _page.SaveSettings();
            }
            else if (dropInfo.Data is BoardToolbarComponentEntry vm)
            {
                var oldIndex = group.Components.IndexOf(vm);
                if (oldIndex == -1) return;

                var newIndex = dropInfo.UnfilteredInsertIndex;
                if (oldIndex < newIndex) newIndex--;
                newIndex = Math.Max(0, Math.Min(newIndex, group.Components.Count - 1));

                if (oldIndex != newIndex)
                {
                    group.Components.RemoveAt(oldIndex);
                    group.Components.Insert(newIndex, vm);
                }
                _page.RefreshGroupsDisplay();
                _page.SaveSettings();
            }
        }
    }

    public class BoardGroupListDropHandler : IDropTarget
    {
        private readonly BoardToolbarPage _page;

        public BoardGroupListDropHandler(BoardToolbarPage page)
        {
            _page = page;
        }

        public void DragOver(IDropInfo dropInfo)
        {
            if (dropInfo.Data is BoardToolbarGroupEntry)
            {
                dropInfo.DropTargetAdorner = DropTargetAdorners.Insert;
                dropInfo.Effects = DragDropEffects.Move;
            }
        }

        public void Drop(IDropInfo dropInfo)
        {
            if (!(dropInfo.Data is BoardToolbarGroupEntry group)) return;

            var oldIndex = _page.AreaGroups.IndexOf(group);
            if (oldIndex == -1) return;

            var newIndex = dropInfo.UnfilteredInsertIndex;
            if (oldIndex < newIndex) newIndex--;
            newIndex = Math.Max(0, Math.Min(newIndex, _page.AreaGroups.Count - 1));

            if (oldIndex != newIndex)
            {
                _page.AreaGroups.Move(oldIndex, newIndex);
                _page.SaveSettings();
            }
        }
    }

    #region Converters

    public class BoardIdToDisplayNameConverter : IValueConverter
    {
        public bool VideoBooth { get; set; }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is string id)
            {
                var item = BoardToolbarRegistry.FindItem(id, VideoBooth);
                return item?.DisplayName ?? id;
            }
            return value ?? "";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }

    public class BoardIdToIconKeyConverter : IValueConverter
    {
        public bool VideoBooth { get; set; }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is string id)
            {
                var settingsGlyph = GetStableSettingsGlyph(id);
                if (!string.IsNullOrEmpty(settingsGlyph))
                    return settingsGlyph;

                var item = BoardToolbarRegistry.FindItem(id, VideoBooth);
                var key = item?.IconKey;
                if (key == null) return null;
                return key.Value.GetType().GetProperty("Glyph")?.GetValue(key.Value) as string;
            }
            return null;
        }

        internal static string GetStableSettingsGlyph(string id)
        {
            return (id ?? string.Empty).ToLowerInvariant() switch
            {
                "board.videobooth" => Ink_Canvas.Windows.SettingsViews.Handy.SettingsIcons.Video,
                "board.boothcapture" => Ink_Canvas.Windows.SettingsViews.Handy.SettingsIcons.Camera,
                "board.boothrotate" => Ink_Canvas.Windows.SettingsViews.Handy.SettingsIcons.Rotate,
                "board.boothcorrection" => Ink_Canvas.Windows.SettingsViews.Handy.SettingsIcons.Crop,
                "board.boothscan" => Ink_Canvas.Windows.SettingsViews.Handy.SettingsIcons.Document,
                "board.boothimport" => Ink_Canvas.Windows.SettingsViews.Handy.SettingsIcons.Upload,
                "board.boothexport" => Ink_Canvas.Windows.SettingsViews.Handy.SettingsIcons.Download,
                "board.boothmenu" => Ink_Canvas.Windows.SettingsViews.Handy.SettingsIcons.More,
                "board.boothexpand" => Ink_Canvas.Windows.SettingsViews.Handy.SettingsIcons.Layout,
                _ => null
            };
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }

    public class BoardIdToIconVisibilityConverter : IValueConverter
    {
        public bool VideoBooth { get; set; }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is string id)
            {
                var item = BoardToolbarRegistry.FindItem(id, VideoBooth);
                var mode = parameter?.ToString();
                if (mode == "fontIcon")
                {
                    return !string.IsNullOrEmpty(BoardIdToIconKeyConverter.GetStableSettingsGlyph(id)) || item?.IconKey != null
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                }

                if (!string.IsNullOrEmpty(BoardIdToIconKeyConverter.GetStableSettingsGlyph(id)))
                    return Visibility.Collapsed;
                return !string.IsNullOrEmpty(item?.IconGeometry) ? Visibility.Visible : Visibility.Collapsed;
            }
            return Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }

    public class BoardAreaNameConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value?.ToString()?.ToLower() switch
            {
                "left" => FloatingBarStrings.BoardToolbarPage_LeftArea,
                "center" => FloatingBarStrings.BoardToolbarPage_CenterArea,
                "right" => FloatingBarStrings.BoardToolbarPage_RightArea,
                _ => value?.ToString()
            };
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }

    public class BoardGroupNameConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value?.ToString()?.ToLower() switch
            {
                "navigation" => FloatingBarStrings.BoardToolbarPage_GroupNavigation,
                "videobooth" => FloatingBarStrings.BoardToolbarPage_GroupVideoBooth,
                "gesture" => FloatingBarStrings.BoardToolbarPage_GroupGesture,
                "tools" => FloatingBarStrings.BoardToolbarPage_GroupTools,
                "system" => FloatingBarStrings.BoardToolbarPage_GroupSystem,
                "addpage" => FloatingBarStrings.BoardToolbarPage_GroupAddPage,
                _ => value?.ToString()
            };
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }

    public class BoardPositionNameConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value?.ToString()?.ToLower() switch
            {
                "first" => "[首]",
                "last" => "[末]",
                "single" => "[独立]",
                _ => ""
            };
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }

    #endregion

    /// <summary>
    /// 将白板工具栏组件 Id 直接转换为 Path 可用的 Geometry 对象。
    /// </summary>
    public class BoardIdToPathDataConverter : IdToPathDataConverterBase
    {
        public bool VideoBooth { get; set; }

        protected override string ConvertIdToGeometryString(string id)
        {
            var item = BoardToolbarRegistry.FindItem(id, VideoBooth);
            return item?.IconGeometry;
        }
    }
}
