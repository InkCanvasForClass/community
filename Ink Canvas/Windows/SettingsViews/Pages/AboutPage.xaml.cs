using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using Ink_Canvas.Windows.FeedbackPages;
using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using SettingsPageBase = Ink_Canvas.Windows.SettingsViews.Handy.SettingsPage;

namespace Ink_Canvas.Windows.SettingsViews.Pages
{
    public class AvatarItem
    {
        public string AvatarPath { get; set; }
        public System.Windows.Media.ImageSource AvatarImage { get; set; }
        public string Name { get; set; }
        public string Role { get; set; }
    }

    public partial class AboutPage : SettingsPageBase
    {
        private DispatcherTimer _usageRefreshTimer;
        private long _savedTotalSeconds;
        private DateTime _sessionStartTime;
        private static int _usageRefreshDiagCount;

        public AboutPage()
        {
            InitializeComponent();
            Loaded += AboutPage_Loaded;
            Unloaded += AboutPage_Unloaded;
            InitializeAvatarData();
        }

        private static System.Windows.Media.ImageSource LoadDecodedAvatar(string resourcePath)
        {
            try
            {
                var uri = new Uri("pack://application:,,," + resourcePath, UriKind.Absolute);
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = uri;
                bmp.DecodePixelWidth = 128;
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        private void InitializeAvatarData()
        {
            var developers = new ObservableCollection<AvatarItem>
            {
                new AvatarItem { AvatarPath = "/Resources/DeveloperAvatars/CJKmkp.jpg", AvatarImage = LoadDecodedAvatar("/Resources/DeveloperAvatars/CJKmkp.jpg"), Name = "CJK_mkp", Role = LocalizationHelper.GetString("About_Dev_ICCCE") },
                new AvatarItem { AvatarPath = "/Resources/DeveloperAvatars/dubi906w.jpg", AvatarImage = LoadDecodedAvatar("/Resources/DeveloperAvatars/dubi906w.jpg"), Name = "Dubi906w", Role = LocalizationHelper.GetString("About_Dev_ICC") },
                new AvatarItem { AvatarPath = "/Resources/DeveloperAvatars/ChangSakura.png", AvatarImage = LoadDecodedAvatar("/Resources/DeveloperAvatars/ChangSakura.png"), Name = "ChangSakura", Role = LocalizationHelper.GetString("About_Dev_ICA") },
                new AvatarItem { AvatarPath = "/Resources/DeveloperAvatars/WXRIW.png", AvatarImage = LoadDecodedAvatar("/Resources/DeveloperAvatars/WXRIW.png"), Name = "WXRIW", Role = LocalizationHelper.GetString("About_Dev_InkCanvas") }
            };

            var contributors = new ObservableCollection<AvatarItem>
            {
                new AvatarItem { AvatarPath = "/Resources/DeveloperAvatars/RaspberryKan.jpg", AvatarImage = LoadDecodedAvatar("/Resources/DeveloperAvatars/RaspberryKan.jpg"), Name = "Raspberry Kan" },
                new AvatarItem { AvatarPath = "/Resources/DeveloperAvatars/kengwang.png", AvatarImage = LoadDecodedAvatar("/Resources/DeveloperAvatars/kengwang.png"), Name = "Kengwang" },
                new AvatarItem { AvatarPath = "/Resources/DeveloperAvatars/jiajiaxd.jpg", AvatarImage = LoadDecodedAvatar("/Resources/DeveloperAvatars/jiajiaxd.jpg"), Name = "Charles Jia" },
                new AvatarItem { AvatarPath = "/Resources/DeveloperAvatars/clover-yan.png", AvatarImage = LoadDecodedAvatar("/Resources/DeveloperAvatars/clover-yan.png"), Name = "clover_yan" },
                new AvatarItem { AvatarPath = "/Resources/DeveloperAvatars/NetheriteBowl.png", AvatarImage = LoadDecodedAvatar("/Resources/DeveloperAvatars/NetheriteBowl.png"), Name = "Netherite_Bowl" },
                new AvatarItem { AvatarPath = "/Resources/DeveloperAvatars/NotYoojun.png", AvatarImage = LoadDecodedAvatar("/Resources/DeveloperAvatars/NotYoojun.png"), Name = "Yoojun Zhou" },
                new AvatarItem { AvatarPath = "/Resources/DeveloperAvatars/yuwenhui2020.png", AvatarImage = LoadDecodedAvatar("/Resources/DeveloperAvatars/yuwenhui2020.png"), Name = "YuWenHui2020" },
                new AvatarItem { AvatarPath = "/Resources/DeveloperAvatars/STBBRD.png", AvatarImage = LoadDecodedAvatar("/Resources/DeveloperAvatars/STBBRD.png"), Name = "ZongziTEK" },
                new AvatarItem { AvatarPath = "/Resources/DeveloperAvatars/aaaaaaccd.jpg", AvatarImage = LoadDecodedAvatar("/Resources/DeveloperAvatars/aaaaaaccd.jpg"), Name = "Aesthed" },
                new AvatarItem { AvatarPath = "/Resources/DeveloperAvatars/wwei.png", AvatarImage = LoadDecodedAvatar("/Resources/DeveloperAvatars/wwei.png"), Name = "Wei" },
                new AvatarItem { AvatarPath = "/Resources/DeveloperAvatars/Alan-CRL.png", AvatarImage = LoadDecodedAvatar("/Resources/DeveloperAvatars/Alan-CRL.png"), Name = "Alan-CRL" },
                new AvatarItem { AvatarPath = "/Resources/DeveloperAvatars/PrefacedCorg.jpg", AvatarImage = LoadDecodedAvatar("/Resources/DeveloperAvatars/PrefacedCorg.jpg"), Name = "PrefacedCorg" },
                new AvatarItem { AvatarPath = "/Resources/DeveloperAvatars/PANDA-JSR.jpg", AvatarImage = LoadDecodedAvatar("/Resources/DeveloperAvatars/PANDA-JSR.jpg"), Name = "PANDA-JSR" },
                new AvatarItem { AvatarPath = "/Resources/DeveloperAvatars/Super-Yyt.png", AvatarImage = LoadDecodedAvatar("/Resources/DeveloperAvatars/Super-Yyt.png"), Name = "zhaishis(Super-Yyt)" },
                new AvatarItem { AvatarPath = "/Resources/DeveloperAvatars/CreeperAWA.png", AvatarImage = LoadDecodedAvatar("/Resources/DeveloperAvatars/CreeperAWA.png"), Name = "CreeperAWA" },
                new AvatarItem { AvatarPath = "/Resources/DeveloperAvatars/AstrZero.png", AvatarImage = LoadDecodedAvatar("/Resources/DeveloperAvatars/AstrZero.png"), Name = "AstrZero" }
            };

            DeveloperItemsControl.ItemsSource = developers;
            ContributorItemsControl.ItemsSource = contributors;
        }

        private void AboutPage_Loaded(object sender, RoutedEventArgs e)
        {
            LoadSettings();

            if (_usageRefreshTimer == null)
            {
                _usageRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _usageRefreshTimer.Tick += UsageRefreshTimer_Tick;
            }
            _usageRefreshTimer.Start();
        }

        private void AboutPage_Unloaded(object sender, RoutedEventArgs e)
        {
            if (_usageRefreshTimer != null)
            {
                _usageRefreshTimer.Stop();
                _usageRefreshTimer.Tick -= UsageRefreshTimer_Tick;
                _usageRefreshTimer = null;
            }
        }

        private void UsageRefreshTimer_Tick(object sender, EventArgs e)
        {
            try
            {
                long currentSessionSeconds = (long)(DateTime.Now - _sessionStartTime).TotalSeconds;
                TotalUsageTextBlock.Text = DeviceIdentifier.FormatDuration(_savedTotalSeconds + currentSessionSeconds);
            }
            catch (Exception ex)
            {
                // 计时器每次 Tick 都会走到这里，节流避免刷爆日志
                var n = System.Threading.Interlocked.Increment(ref _usageRefreshDiagCount);
                if (n == 1 || n % 100 == 0)
                {
                    LogHelper.WriteLogToFile(
                        $"[Settings] 关于页面刷新累计使用时长失败（累计 {n} 次）: {ex.Message}",
                        LogHelper.LogType.Info);
                }
            }
        }

        private void LoadSettings()
        {
            try
            {
                var version = Assembly.GetExecutingAssembly().GetName().Version;
                AppVersionTextBlock.Text = version.Major + "." + version.Minor + "." + version.Build + "." + version.Revision;
                var informationalVersion = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>();
                if (informationalVersion != null)
                {
                    string infoVersion = informationalVersion.InformationalVersion;
                    int lastDotIndex = infoVersion.LastIndexOf('.');
                    if (lastDotIndex >= 0 && lastDotIndex < infoVersion.Length - 7)
                    {
                        AppVersionTextBlock.Text += " (" + infoVersion.Substring(lastDotIndex + 1) + ")";
                    }
                }
                RefreshDeviceInfo();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"加载关于页面设置时出错: {ex.Message}");
            }
        }

        private void BtnReportIssue_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var feedbackWindow = new FeedbackWindow();
                feedbackWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"打开反馈窗口失败: {ex.Message}");
            }
        }

        private void RefreshDeviceInfo_Click(object sender, RoutedEventArgs e)
        {
            RefreshDeviceInfo();
        }

        private void RefreshDeviceInfo()
        {
            try
            {
                string deviceId = DeviceIdentifier.GetDeviceId();
                DeviceIdTextBlock.Text = deviceId;

                var usageFrequency = DeviceIdentifier.GetUsageFrequency();
                string frequencyText;
                switch (usageFrequency)
                {
                    case DeviceIdentifier.UsageFrequency.High:
                        frequencyText = AboutStrings.UsageFrequency_High;
                        break;
                    case DeviceIdentifier.UsageFrequency.Medium:
                        frequencyText = AboutStrings.UsageFrequency_Medium;
                        break;
                    case DeviceIdentifier.UsageFrequency.Low:
                        frequencyText = AboutStrings.UsageFrequency_Low;
                        break;
                    default:
                        frequencyText = AboutStrings.Unknown;
                        break;
                }
                UsageFrequencyTextBlock.Text = frequencyText;

                var updatePriority = DeviceIdentifier.GetUpdatePriority();
                string priorityText;
                switch (updatePriority)
                {
                    case DeviceIdentifier.UpdatePriority.High:
                        priorityText = AboutStrings.UpdatePriority_High;
                        break;
                    case DeviceIdentifier.UpdatePriority.Medium:
                        priorityText = AboutStrings.UpdatePriority_Medium;
                        break;
                    case DeviceIdentifier.UpdatePriority.Low:
                        priorityText = AboutStrings.UpdatePriority_Low;
                        break;
                    default:
                        priorityText = AboutStrings.Unknown;
                        break;
                }
                UpdatePriorityTextBlock.Text = priorityText;

                var (launchCount, totalSeconds, avgSessionSeconds, _) = DeviceIdentifier.GetUsageStats();
                _savedTotalSeconds = totalSeconds;
                _sessionStartTime = DateTime.Now;
                LaunchCountTextBlock.Text = launchCount.ToString();
                TotalUsageTextBlock.Text = DeviceIdentifier.FormatDuration(totalSeconds);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"刷新设备信息失败: {ex.Message}", LogHelper.LogType.Error);
                DeviceIdTextBlock.Text = AboutStrings.DeviceInfo_Failed;
                UsageFrequencyTextBlock.Text = AboutStrings.DeviceInfo_Failed;
                UpdatePriorityTextBlock.Text = AboutStrings.DeviceInfo_Failed;
                LaunchCountTextBlock.Text = AboutStrings.DeviceInfo_Failed;
                TotalUsageTextBlock.Text = AboutStrings.DeviceInfo_Failed;
            }
        }
    }
}