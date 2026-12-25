using Ink_Canvas.Helpers;
using Ink_Canvas.Windows;
using Newtonsoft.Json;
using System;
using System.IO;
using System.Linq;
using System.Windows;

namespace Ink_Canvas
{
    /// <summary>
    /// Interaction logic for RollCallHistoryWindow.xaml
    /// </summary>
    public partial class RollCallHistoryWindow : HandyChromeWindow
    {
        public RollCallHistoryWindow()
        {
            InitializeComponent();
            ApplyChromeAppearance(MainWindow.Settings);
            AnimationsHelper.ShowWithSlideFromBottomAndFade(this, 0.25);
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            LoadHistory();
        }

        private void LoadHistory()
        {
            try
            {
                string configsFolder = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Configs");
                string historyJsonPath = System.IO.Path.Combine(configsFolder, "RollCallHistory.json");

                if (!File.Exists(historyJsonPath))
                {
                    TextBoxHistory.Text = Properties.RandomStrings.Random_History_NoHistory;
                    return;
                }

                string jsonContent = File.ReadAllText(historyJsonPath);
                var historyData = JsonConvert.DeserializeObject<RollCallHistoryData>(jsonContent);

                if (historyData == null || historyData.History == null || historyData.History.Count == 0)
                {
                    TextBoxHistory.Text = Properties.RandomStrings.Random_History_NoHistory;
                    return;
                }

                // 计算每个名字的总累计抽选次数（用于统计信息）
                var nameCountDict = new System.Collections.Generic.Dictionary<string, int>();
                if (historyData.NameFrequency != null && historyData.NameFrequency.Count > 0)
                {
                    // 使用已保存的频率统计
                    foreach (var kvp in historyData.NameFrequency)
                    {
                        nameCountDict[kvp.Key] = kvp.Value;
                    }
                }
                else
                {
                    // 如果没有频率统计，从历史记录中计算
                    foreach (var name in historyData.History)
                    {
                        if (nameCountDict.ContainsKey(name))
                            nameCountDict[name]++;
                        else
                            nameCountDict[name] = 1;
                    }
                }

                // 计算历史记录中每条记录出现时的累计次数（按时间正序）
                var historyWithCount = new System.Collections.Generic.List<System.Tuple<string, int>>();
                var runningCount = new System.Collections.Generic.Dictionary<string, int>();
                foreach (var name in historyData.History)
                {
                    if (runningCount.ContainsKey(name))
                        runningCount[name]++;
                    else
                        runningCount[name] = 1;
                    historyWithCount.Add(new System.Tuple<string, int>(name, runningCount[name]));
                }

                // 按时间倒序显示（最新的在上方）
                historyWithCount.Reverse();

                // 显示历史记录，每行显示：名字 (累计X次)
                var historyLines = new System.Collections.Generic.List<string>();
                foreach (var item in historyWithCount)
                {
                    historyLines.Add($"{item.Item1} (最近累计{item.Item2}次)");
                }

                // 显示统计信息
                int totalCount = historyData.History.Count;
                string lastUpdate = historyData.LastUpdate.ToString("yyyy-MM-dd HH:mm:ss");

                // 计算累计统计信息
                var statsLines = new System.Collections.Generic.List<string>();
                statsLines.Add($"");
                statsLines.Add($"");
                statsLines.Add(Properties.RandomStrings.Random_History_StatsTitle);

                // 按累计次数降序排序显示
                var sortedStats = nameCountDict.OrderByDescending(kvp => kvp.Value).ToList();
                foreach (var kvp in sortedStats)
                {
                    statsLines.Add(string.Format(Properties.RandomStrings.Random_History_CountFormat, kvp.Key, kvp.Value));
                }

                statsLines.Add($"");
                statsLines.Add(string.Format(Properties.RandomStrings.Random_History_SummaryFormat, totalCount, lastUpdate));

                // 组合历史记录和统计信息
                TextBoxHistory.Text = string.Join(Environment.NewLine, historyLines) +
                                     Environment.NewLine +
                                     string.Join(Environment.NewLine, statsLines);
            }
            catch (Exception ex)
            {
                TextBoxHistory.Text = string.Format(Properties.RandomStrings.Random_History_LoadFailedFormat, ex.Message);
                LogHelper.WriteLogToFile($"加载点名历史记录失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        private void Button_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

    }
}

