using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using Ink_Canvas.Windows;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Ink_Canvas
{
    /// <summary>
    /// ManageNameRostersWindow.xaml 的交互逻辑 — 管理随机点名的"选择方案"（学生档案）
    /// </summary>
    public partial class ManageNameRostersWindow : UserControl
    {
        public ObservableCollection<RosterDisplayItem> Rosters { get; set; }

        public ManageNameRostersWindow()
        {
            InitializeComponent();
            ReloadRosters();
            RostersListView.ItemsSource = Rosters;
        }

        private void ReloadRosters()
        {
            var settings = SettingsManager.Settings?.RandSettings;
            Rosters = new ObservableCollection<RosterDisplayItem>();
            if (settings?.NameRosters == null) return;

            string selectedGuid = settings.SelectedNameRosterGuid ?? "";
            foreach (var r in settings.NameRosters)
            {
                Rosters.Add(new RosterDisplayItem(r, string.Equals(r.Guid, selectedGuid, StringComparison.OrdinalIgnoreCase)));
            }
        }

        /// <summary>
        /// 根据 Settings 中的方案列表刷新 UI（增删改后由本控件或外部对话框调用）。
        /// </summary>
        public void RefreshList()
        {
            var settings = SettingsManager.Settings?.RandSettings;
            if (settings?.NameRosters == null) { Rosters.Clear(); return; }

            string selectedGuid = settings.SelectedNameRosterGuid ?? "";
            for (int i = 0; i < settings.NameRosters.Count || i < Rosters.Count; i++)
            {
                if (i < settings.NameRosters.Count && i < Rosters.Count)
                {
                    Rosters[i].UpdateFrom(settings.NameRosters[i],
                        string.Equals(settings.NameRosters[i].Guid, selectedGuid, StringComparison.OrdinalIgnoreCase));
                }
                else if (i < settings.NameRosters.Count)
                {
                    Rosters.Add(new RosterDisplayItem(settings.NameRosters[i],
                        string.Equals(settings.NameRosters[i].Guid, selectedGuid, StringComparison.OrdinalIgnoreCase)));
                }
                else
                {
                    Rosters.RemoveAt(Rosters.Count - 1);
                    i--;
                }
            }
        }

        /// <summary>
        /// 编辑指定方案的名单：临时把该方案写入 Names.txt，打开名单编辑窗口，关闭后写回方案；
        /// 若编辑的不是当前选中方案，则恢复原先的当前名单文件。
        /// </summary>
        private void EditButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button) || !(button.Tag is RosterDisplayItem item)) return;

            var settings = SettingsManager.Settings?.RandSettings;
            var roster = settings?.NameRosters?.FirstOrDefault(r =>
                !string.IsNullOrEmpty(r.Guid) && string.Equals(r.Guid, item.Guid, StringComparison.OrdinalIgnoreCase));
            if (roster == null) return;

            string selectedGuid = settings.SelectedNameRosterGuid ?? "";
            bool isCurrent = string.Equals(selectedGuid, item.Guid, StringComparison.OrdinalIgnoreCase);
            var (prevNames, prevReplace) = NameRosterManager.ReadCurrentFiles();

            try
            {
                // 让 NamesInputWindow 加载到该方案内容
                NameRosterManager.ApplyRoster(roster);

                var namesInputWindow = new NamesInputWindow
                {
                    Owner = Window.GetWindow(this)
                };
                namesInputWindow.ShowDialog();

                // 将编辑结果（无论是否改动）同步回该方案
                NameRosterManager.SaveCurrentFilesToRoster(item.Guid);

                if (!isCurrent)
                {
                    // 恢复原先生效的名单，避免“编辑非当前方案”副作用改掉当前点名列表
                    if (!string.IsNullOrEmpty(selectedGuid))
                    {
                        var selected = settings.NameRosters?.FirstOrDefault(r =>
                            !string.IsNullOrEmpty(r.Guid) &&
                            string.Equals(r.Guid, selectedGuid, StringComparison.OrdinalIgnoreCase));
                        if (selected != null)
                            NameRosterManager.ApplyRoster(selected);
                        else
                            NameRosterManager.WriteCurrentFiles(prevNames, prevReplace);
                    }
                    else
                    {
                        NameRosterManager.WriteCurrentFiles(prevNames, prevReplace);
                    }
                }

                RefreshList();
            }
            catch (Exception ex)
            {
                // 尽量恢复原先文件
                try
                {
                    if (!isCurrent)
                        NameRosterManager.WriteCurrentFiles(prevNames, prevReplace);
                }
                catch (Exception restoreEx) /* ignore restore errors */
                {
                    LogHelper.WriteLogToFile(
                        $"[Random] 随机点名档案操作失败后回写原名册文件失败: {restoreEx.Message}",
                        LogHelper.LogType.Info);
                }

                MessageBoxHelper.Show(Window.GetWindow(this),
                    string.Format(RandomStrings.Random_Roster_OperationFailedFormat, ex.Message),
                    RandomStrings.Random_Error, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void RenameButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button) || !(button.Tag is RosterDisplayItem item)) return;

            Window owner = Window.GetWindow(this);
            string newName = await PromptRosterNameAsync(
                owner,
                RandomStrings.Random_Roster_RenameTitle,
                RandomStrings.Random_Roster_RenamePrompt,
                item.Name);

            if (newName == null) return;

            if (string.IsNullOrEmpty(newName))
            {
                MessageBoxHelper.Show(owner, RandomStrings.Random_Roster_EmptyName,
                    RandomStrings.Random_Roster_RenameTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (string.Equals(newName, item.Name, StringComparison.Ordinal))
            {
                RefreshList();
                return;
            }

            var settings = SettingsManager.Settings?.RandSettings;
            if (settings?.NameRosters != null &&
                settings.NameRosters.Any(r => !string.Equals(r.Guid, item.Guid, StringComparison.OrdinalIgnoreCase)
                                              && string.Equals(r.Name, newName, StringComparison.Ordinal)))
            {
                MessageBoxHelper.Show(owner,
                    string.Format(RandomStrings.Random_Roster_DuplicateNameFormat, newName),
                    RandomStrings.Random_Roster_RenameTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                NameRosterManager.RenameRoster(item.Guid, newName);
                RefreshList();
            }
            catch (Exception ex)
            {
                MessageBoxHelper.Show(owner,
                    string.Format(RandomStrings.Random_Roster_OperationFailedFormat, ex.Message),
                    RandomStrings.Random_Error, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void DeleteButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button) || !(button.Tag is RosterDisplayItem item)) return;

            if (MessageBoxHelper.Show(Window.GetWindow(this),
                    string.Format(RandomStrings.Random_Roster_DeleteConfirmFormat, item.Name),
                    RandomStrings.Random_Roster_DeleteConfirmTitle,
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            try
            {
                NameRosterManager.DeleteRoster(item.Guid);
                RefreshList();
            }
            catch (Exception ex)
            {
                MessageBoxHelper.Show(Window.GetWindow(this),
                    string.Format(RandomStrings.Random_Roster_DeleteFailedFormat, ex.Message),
                    RandomStrings.Random_Error, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void ButtonAddRoster_Click(object sender, RoutedEventArgs e)
        {
            Window owner = Window.GetWindow(this);
            string guid = await AddNewRosterDialogAsync(owner);
            if (string.IsNullOrEmpty(guid)) return;

            try
            {
                NameRosterManager.SelectAndApply(guid);
            }
            catch (Exception ex)
            {
                MessageBoxHelper.Show(owner,
                    string.Format(RandomStrings.Random_Roster_OperationFailedFormat, ex.Message),
                    RandomStrings.Random_Error, MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            RefreshList();
        }

        /// <summary>
        /// 新建方案。调用方（设置页/点名窗口）通过此方法弹出名称输入框。
        /// 返回新方案的 Guid，用户取消则返回 null。
        /// </summary>
        public static async Task<string> AddNewRosterDialogAsync(Window owner)
        {
            string name = await PromptRosterNameAsync(
                owner,
                RandomStrings.Random_Roster_AddTitle,
                RandomStrings.Random_Roster_AddPrompt,
                "");

            if (name == null) return null;

            if (string.IsNullOrEmpty(name))
            {
                MessageBoxHelper.Show(owner, RandomStrings.Random_Roster_EmptyName,
                    RandomStrings.Random_Roster_AddTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }

            var settings = SettingsManager.Settings?.RandSettings;
            if (settings?.NameRosters != null &&
                settings.NameRosters.Any(r => string.Equals(r.Name, name, StringComparison.Ordinal)))
            {
                MessageBoxHelper.Show(owner,
                    string.Format(RandomStrings.Random_Roster_DuplicateNameFormat, name),
                    RandomStrings.Random_Roster_AddTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }

            return NameRosterManager.AddRoster(name);
        }

        /// <summary>
        /// 使用独立的 HandyControls 输入窗口获取方案名称。
        /// 返回 trim 后的名称；用户取消返回 null。
        /// </summary>
        public static Task<string> PromptRosterNameAsync(
            Window owner, string title, string prompt, string defaultValue)
        {
            var dialog = new RosterNamePromptWindow(title, prompt, defaultValue);
            if (owner != null)
            {
                dialog.Owner = owner;
                dialog.Topmost = owner.Topmost;
            }

            bool accepted = dialog.ShowDialog() == true;
            return Task.FromResult(accepted ? dialog.ResultName : null);
        }
    }

    /// <summary>
    /// ListView 展示行：把 NameRoster 的内容与"是否当前"状态合并展示。
    /// </summary>
    public class RosterDisplayItem : DependencyObject
    {
        public string Guid { get; private set; }

        public string Name
        {
            get { return (string)GetValue(NameProperty); }
            set { SetValue(NameProperty, value); }
        }
        public static readonly DependencyProperty NameProperty =
            DependencyProperty.Register(nameof(Name), typeof(string), typeof(RosterDisplayItem), new PropertyMetadata(""));

        public string PeopleCountText
        {
            get { return (string)GetValue(PeopleCountTextProperty); }
            set { SetValue(PeopleCountTextProperty, value); }
        }
        public static readonly DependencyProperty PeopleCountTextProperty =
            DependencyProperty.Register(nameof(PeopleCountText), typeof(string), typeof(RosterDisplayItem), new PropertyMetadata(""));

        public RosterDisplayItem(NameRoster roster, bool isCurrent)
        {
            UpdateFrom(roster, isCurrent);
        }

        public void UpdateFrom(NameRoster roster, bool isCurrent)
        {
            Guid = roster?.Guid ?? "";
            Name = roster?.Name ?? "";
            int count = CountNames(roster?.NamesContent);
            string prefix = isCurrent ? "✓ " : "";
            PeopleCountText = prefix + count;
        }

        private static int CountNames(string namesContent)
        {
            if (string.IsNullOrEmpty(namesContent)) return 0;
            return namesContent.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                                .Count(s => !string.IsNullOrWhiteSpace(s));
        }
    }
}
