using Ink_Canvas.Helpers;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ink_Canvas
{
    /// <summary>
    /// 实时保存墨迹：使用软件内置白板工具（白板模式 / 屏幕画笔模式）书写时，
    /// 每次墨迹变化后延迟一小段时间，把当前所有页面一次性写入单个 UInk 文件。
    /// 连续书写只会触发一次写盘（停笔后），避免频繁 IO。
    /// </summary>
    public partial class MainWindow
    {
        // 停笔后多久写盘。连续落笔时计时器不断重置，因此实际是"空闲后保存"。
        private const int RealtimeInkSaveDelayMilliseconds = 1500;
        private const string RealtimeInkSaveFilePrefix = "RealtimeInk_";

        private DispatcherTimer _realtimeInkSaveTimer;
        private bool _realtimeInkSaveRunning;
        // true 表示当前所有页面墨迹已写入实时快照；初始没有变化时视为已保存。
        private bool _realtimeInkSaved = true;

        internal static string DefaultRealtimeInkSaveFolder =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Saves");

        /// <summary>一天的实时墨迹快照，供恢复窗口展示。</summary>
        internal sealed class RealtimeInkSnapshot
        {
            public string Path { get; set; }
            public string DateText { get; set; }
            public string ModeText { get; set; }
            public DateTime LastWriteTime { get; set; }
            public long SizeBytes { get; set; }
            public string SizeText => SizeBytes >= 1024 * 1024
                ? $"{SizeBytes / 1024.0 / 1024.0:F1} MB"
                : $"{Math.Max(1, SizeBytes / 1024)} KB";
        }

        /// <summary>列出所有可恢复的实时墨迹快照（按日期倒序）。</summary>
        internal static List<RealtimeInkSnapshot> GetAvailableRealtimeInkSnapshots()
        {
            var result = new List<RealtimeInkSnapshot>();
            try
            {
                var folder = GetRealtimeInkSaveFolder();
                if (!Directory.Exists(folder)) return result;

                foreach (var file in Directory.GetFiles(folder, RealtimeInkSaveFilePrefix + "*.uink"))
                {
                    if (!string.Equals(Path.GetExtension(file), ".uink", StringComparison.OrdinalIgnoreCase)) continue;

                    // 文件名格式：RealtimeInk_<模式>_<yyyy-MM-dd_HH-mm>.uink（精确到分钟）
                    var nameWithoutExt = Path.GetFileNameWithoutExtension(file);
                    var modeSeparator = nameWithoutExt.IndexOf('_', RealtimeInkSaveFilePrefix.Length);
                    if (modeSeparator < 0) continue;
                    var dateTimePart = nameWithoutExt.Substring(modeSeparator + 1);
                    if (!DateTime.TryParseExact(dateTimePart, "yyyy-MM-dd_HH-mm",
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out var date)) continue;

                    var modePart = nameWithoutExt.Substring(RealtimeInkSaveFilePrefix.Length,
                        modeSeparator - RealtimeInkSaveFilePrefix.Length);
                    var modeText = string.Equals(modePart, "Board", StringComparison.OrdinalIgnoreCase)
                        ? "白板"
                        : string.Equals(modePart, "Screen", StringComparison.OrdinalIgnoreCase)
                            ? "屏幕画笔"
                            : modePart;

                    var info = new FileInfo(file);
                    result.Add(new RealtimeInkSnapshot
                    {
                        Path = file,
                        DateText = date.ToString("yyyy-MM-dd HH:mm"),
                        ModeText = modeText,
                        LastWriteTime = info.LastWriteTime,
                        SizeBytes = info.Length
                    });
                }

                // 兼容早期单文件版本留下的快照
                var legacy = Path.Combine(folder, "RealtimeInk.uink");
                if (File.Exists(legacy))
                {
                    var info = new FileInfo(legacy);
                    result.Add(new RealtimeInkSnapshot
                    {
                        Path = legacy,
                        DateText = info.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                        ModeText = "旧版",
                        LastWriteTime = info.LastWriteTime,
                        SizeBytes = info.Length
                    });
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[RealtimeInkSave] 枚举可恢复快照失败: {ex.Message}", LogHelper.LogType.Warning);
            }
            return result.OrderByDescending(x => x.LastWriteTime).ToList();
        }

        /// <summary>墨迹发生变化：右上角状态点变红，表示尚未保存全部墨迹。</summary>
        internal void MarkRealtimeInkDirty()
        {
            if (!_realtimeInkSaved)
            {
                UpdateRealtimeInkStatusDot();
                return;
            }
            _realtimeInkSaved = false;
            UpdateRealtimeInkStatusDot();
        }

        /// <summary>保存成功后状态点变绿；保存失败保持红色。</summary>
        internal void SetRealtimeInkSavedState(bool saved)
        {
            if (_realtimeInkSaved == saved)
            {
                UpdateRealtimeInkStatusDot();
                return;
            }
            _realtimeInkSaved = saved;
            UpdateRealtimeInkStatusDot();
        }

        /// <summary>更新白板右上角状态点：绿=全部墨迹已保存，红=有未保存墨迹；仅在白板且功能开启时显示。</summary>
        private void UpdateRealtimeInkStatusDot()
        {
            if (RealtimeInkStatusDot == null) return;

            bool visible = currentMode == 1 && Settings?.Automation?.IsEnableRealtimeInkSave == true;
            RealtimeInkStatusDot.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!visible) return;

            RealtimeInkStatusDot.Fill = _realtimeInkSaved
                ? new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A))   // 绿：已保存
                : new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));  // 红：未保存
        }

        /// <summary>白板工具栏「恢复」按钮入口：弹出按日期时间恢复窗口。</summary>
        internal void ShowRealtimeInkRestoreDialog()
        {
            if (TryBlockFrozenPageMutation("恢复墨迹文件")) return;
            HideSubPanels();
            var window = new Windows.RealtimeInkRestoreWindow(this);
            window.ShowDialog();
        }

        /// <summary>从实时快照恢复到当前白板（当前墨迹会被替换）。</summary>
        internal void RestoreRealtimeInkSnapshot(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
            OpenUInkFile(path);
            // 恢复后当前画板与快照一致
            SetRealtimeInkSavedState(true);
        }

        /// <summary>当前实时保存文件名：按模式+日期时间（精确到分钟）区分，同一分钟覆盖更新，历史快照保留以供"恢复"选择。</summary>
        internal string GetCurrentRealtimeInkFileName()
        {
            var mode = currentMode == 1 ? "Board" : "Screen";
            return RealtimeInkSaveFilePrefix + mode + "_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm") + ".uink";
        }

        /// <summary>解析实时保存目录：为空/不可写时回退到应用目录下的 Saves。</summary>
        internal static string GetRealtimeInkSaveFolder()
        {
            var configured = Settings?.Automation?.RealtimeInkSaveFolder;
            if (string.IsNullOrWhiteSpace(configured)) return DefaultRealtimeInkSaveFolder;

            try
            {
                if (!Directory.Exists(configured)) Directory.CreateDirectory(configured);
                var probe = Path.Combine(configured, "write-test.tmp");
                File.WriteAllText(probe, string.Empty);
                File.Delete(probe);
                return configured;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[RealtimeInkSave] 保存目录不可用，回退默认目录: {configured} | {ex.Message}",
                    LogHelper.LogType.Warning);
                if (!Directory.Exists(DefaultRealtimeInkSaveFolder))
                    Directory.CreateDirectory(DefaultRealtimeInkSaveFolder);
                return DefaultRealtimeInkSaveFolder;
            }
        }

        /// <summary>0 = 桌面批注/屏幕画笔，1 = 白板；2 = PPT 放映批注不在功能范围内。</summary>
        private bool IsRealtimeInkSaveInScope =>
            !IsInPPTPresentationMode && (currentMode == 0 || currentMode == 1);

        /// <summary>墨迹发生变化时调用；重置延迟计时器，停笔后再写盘。</summary>
        internal void NotifyRealtimeInkChanged()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(NotifyRealtimeInkChanged));
                return;
            }

            if (Settings?.Automation?.IsEnableRealtimeInkSave != true) return;
            if (!IsRealtimeInkSaveInScope) return;

            MarkRealtimeInkDirty();
            EnsureRealtimeInkSaveTimer();
            _realtimeInkSaveTimer.Stop();
            _realtimeInkSaveTimer.Start();
        }

        /// <summary>设置页开关变化时调用：关闭时立即取消尚未执行的保存。</summary>
        internal void UpdateRealtimeInkSaveTimer()
        {
            if (_realtimeInkSaveTimer == null) return;
            if (Settings?.Automation?.IsEnableRealtimeInkSave != true || !IsRealtimeInkSaveInScope)
                _realtimeInkSaveTimer.Stop();
            UpdateRealtimeInkStatusDot();
        }

        private void EnsureRealtimeInkSaveTimer()
        {
            if (_realtimeInkSaveTimer != null) return;
            _realtimeInkSaveTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(RealtimeInkSaveDelayMilliseconds)
            };
            _realtimeInkSaveTimer.Tick += RealtimeInkSaveTimer_Tick;
        }

        private void RealtimeInkSaveTimer_Tick(object sender, EventArgs e)
        {
            _realtimeInkSaveTimer?.Stop();

            // 计时器触发时再次确认设置与模式，避免切换模式/关闭开关后仍写盘。
            if (Settings?.Automation?.IsEnableRealtimeInkSave != true) return;
            if (!IsRealtimeInkSaveInScope || _realtimeInkSaveRunning) return;

            WriteRealtimeInkSnapshot();
        }

        /// <summary>退出前把仍在延迟队列中的墨迹立即写盘，避免最后一段笔迹丢失。</summary>
        internal void FlushRealtimeInkSaveOnExit()
        {
            if (_realtimeInkSaveTimer == null || !_realtimeInkSaveTimer.IsEnabled) return;
            _realtimeInkSaveTimer.Stop();
            if (Settings?.Automation?.IsEnableRealtimeInkSave != true) return;
            if (!IsRealtimeInkSaveInScope) return;
            WriteRealtimeInkSnapshot();
        }

        private void WriteRealtimeInkSnapshot()
        {
            if (_realtimeInkSaveRunning) return;
            _realtimeInkSaveRunning = true;
            try
            {
                var path = Path.Combine(GetRealtimeInkSaveFolder(), GetCurrentRealtimeInkFileName());
                var saved = SaveCurrentStateToUInk(path, false, silent: true, directWrite: true);
                SetRealtimeInkSavedState(saved);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[RealtimeInkSave] 实时保存失败: {ex}", LogHelper.LogType.Error);
            }
            finally
            {
                _realtimeInkSaveRunning = false;
            }
        }
    }
}
