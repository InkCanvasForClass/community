using Ink_Canvas.Helpers;
using Ink_Canvas.Models;
using Ink_Canvas.Properties;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace Ink_Canvas.Controls.Booth
{
    /// <summary>
    /// 展台照片导出窗口：勾选要导出的照片，选择目标文件夹，逐张写成 PNG 文件。
    /// 导出过程不修改展台内存中的照片与墨迹。
    /// </summary>
    public partial class BoothExportWindow : Window
    {
        /// <summary>列表项：一张照片 + 是否勾选导出。</summary>
        public sealed class ExportItem : INotifyPropertyChanged
        {
            private bool _isSelected = true;

            public CapturedImage Photo { get; }

            public ExportItem(CapturedImage photo)
            {
                Photo = photo;
            }

            public bool IsSelected
            {
                get => _isSelected;
                set
                {
                    if (_isSelected == value) return;
                    _isSelected = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
                }
            }

            public string Timestamp => Photo?.Timestamp ?? string.Empty;
            public BitmapSource Thumbnail => Photo?.Thumbnail;

            public event PropertyChangedEventHandler PropertyChanged;
        }

        private readonly ObservableCollection<ExportItem> _items = new ObservableCollection<ExportItem>();

        public BoothExportWindow(IEnumerable<CapturedImage> capturedPhotos)
        {
            InitializeComponent();
            ApplyWindowTheme();

            if (capturedPhotos != null)
            {
                foreach (var photo in capturedPhotos)
                {
                    if (photo == null) continue;

                    var item = new ExportItem(photo);
                    item.PropertyChanged += (_, args) =>
                    {
                        if (args.PropertyName == nameof(ExportItem.IsSelected))
                            UpdateSummary();
                    };
                    _items.Add(item);
                }
            }

            PhotoList.ItemsSource = _items;
            FolderTextBox.Text = GetDefaultExportFolder();

            TitleText.Text = L("Booth_ExportTitle", "导出展台照片");
            FolderLabel.Text = L("Booth_ExportFolder", "导出位置");
            BrowseButton.Content = L("Booth_ExportBrowse", "浏览…");
            SelectAllButton.Content = L("Booth_ExportSelectAll", "全选");
            SelectNoneButton.Content = L("Booth_ExportSelectNone", "全不选");
            StartExportButton.Content = L("Booth_ExportStart", "开始导出");
            CancelButton.Content = L("Booth_ExportCancel", "取消");

            if (_items.Count == 0)
            {
                EmptyHintText.Text = L("Booth_ExportEmpty", "还没有拍摄任何照片");
                EmptyHintText.Visibility = Visibility.Visible;
            }

            UpdateSummary();
        }

        /// <summary>让对话框跟随应用当前的浅色/深色主题，并同步 DWM 标题栏深浅色。</summary>
        private void ApplyWindowTheme()
        {
            try
            {
                var settings = Ink_Canvas.MainWindow.Settings;
                if (settings == null) return;

                ThemeHelper.ApplyTheme(this, settings);
                WindowBackdropHelper.Apply(this, settings);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"BoothExportWindow 应用主题失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        private void UpdateSummary()
        {
            var selected = _items.Count(i => i.IsSelected);
            SummaryText.Text = $"{selected} / {_items.Count}";
            StartExportButton.IsEnabled = selected > 0;
        }

        private void SelectAllButton_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _items) item.IsSelected = true;
        }

        private void SelectNoneButton_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _items) item.IsSelected = false;
        }

        private void BrowseButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = L("Booth_ExportFolder", "导出位置"),
                InitialDirectory = Directory.Exists(FolderTextBox.Text) ? FolderTextBox.Text : GetDefaultExportFolder(),
                Multiselect = false
            };

            if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
            {
                FolderTextBox.Text = dialog.FolderName;
            }
        }

        private void StartExportButton_Click(object sender, RoutedEventArgs e)
        {
            var selected = _items.Where(i => i.IsSelected && i.Photo != null).ToList();
            if (selected.Count == 0)
            {
                ShowStatus(L("Booth_ExportEmpty", "还没有拍摄任何照片"), isError: true);
                return;
            }

            var folder = (FolderTextBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(folder))
                folder = GetDefaultExportFolder();

            try
            {
                Directory.CreateDirectory(folder);
            }
            catch (Exception ex)
            {
                ShowStatus(L("Booth_ExportFailed", "导出失败") + ": " + ex.Message, isError: true);
                return;
            }

            var exported = 0;
            string lastError = null;

            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                foreach (var item in selected)
                {
                    try
                    {
                        var path = BuildUniqueFilePath(folder, item.Photo.Timestamp);
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(item.Photo.Image));
                        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                        {
                            encoder.Save(stream);
                        }
                        exported++;
                    }
                    catch (Exception ex)
                    {
                        lastError = ex.Message;
                    }
                }
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }

            if (exported == 0)
            {
                ShowStatus(L("Booth_ExportFailed", "导出失败") + (string.IsNullOrEmpty(lastError) ? string.Empty : ": " + lastError), isError: true);
                return;
            }

            if (exported < selected.Count)
            {
                // 部分失败：保留窗口让用户看到失败原因，不直接关闭
                ShowStatus(
                    string.Format(L("Booth_ExportDone", "已导出 {0} 张照片到：{1}"), exported, folder)
                    + " / " + L("Booth_ExportFailed", "导出失败")
                    + (string.IsNullOrEmpty(lastError) ? string.Empty : ": " + lastError),
                    isError: true);
                return;
            }

            ShowStatus(string.Format(L("Booth_ExportDone", "已导出 {0} 张照片到：{1}"), exported, folder), isError: false);
            DialogResult = true;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                DialogResult = false;
            }
        }

        private void ShowStatus(string text, bool isError)
        {
            StatusText.Text = text ?? string.Empty;
            StatusText.SetResourceReference(
                TextBlock.ForegroundProperty,
                isError ? "RedBrush" : "HistoryWindowTextSecondaryBrush");
        }

        /// <summary>按时间戳生成文件名；重名时追加序号，避免覆盖已有文件。</summary>
        private static string BuildUniqueFilePath(string folder, string timestamp)
        {
            var safeTimestamp = new string((timestamp ?? string.Empty).Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray()).Trim('_');
            if (string.IsNullOrWhiteSpace(safeTimestamp))
                safeTimestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");

            var baseName = "booth_" + safeTimestamp;
            var path = Path.Combine(folder, baseName + ".png");
            var index = 1;
            while (File.Exists(path))
            {
                path = Path.Combine(folder, baseName + "_" + index + ".png");
                index++;
            }
            return path;
        }

        private static string GetDefaultExportFolder()
        {
            try
            {
                var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                if (string.IsNullOrWhiteSpace(pictures))
                    pictures = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                return Path.Combine(pictures, "InkCanvasBooth");
            }
            catch
            {
                return Path.Combine(Path.GetTempPath(), "InkCanvasBooth");
            }
        }

        private static string L(string key, string fallback)
            => Strings.GetStringOrFallback(key, fallback);
    }
}
