using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;

namespace Ink_Canvas.Helpers
{
    class LogHelper
    {
        public static string LogFile = "Log.txt";
        private static string LogsFolder = "Logs";
        private static string AppStartTime = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        private static readonly long MaxLogsFolderSizeBytes = 5 * 1024 * 1024; // 5MB
        [ThreadStatic] private static bool _isWritingLog;
        private static readonly Channel<Action> Writes = Channel.CreateBounded<Action>(2048);
        private static readonly Task Writer = Task.Run(DrainAsync);
        private static int _dropped;
        private static DateTime _lastCleanupUtc;

        private static async Task DrainAsync()
        {
            await foreach (var write in Writes.Reader.ReadAllAsync())
            {
                _isWritingLog = true;
                try { write(); }
                catch (Exception ex) { Debug.WriteLine(ex); }
                finally { _isWritingLog = false; }
            }
        }

        internal static bool Flush(TimeSpan timeout)
        {
            // A disposed event must not be referenced by a late writer after timeout.
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            return Writes.Writer.TryWrite(() => completion.TrySetResult(true)) && completion.Task.Wait(timeout);
        }

        /// <summary>
        /// 启动阶段设为 true 可跳过昂贵的 StackTrace 采集，减少启动耗时。
        /// 启动完成后应设回 false。
        /// </summary>
        internal static volatile bool SuppressCallerInfo;

        /// <summary>
        /// 当前日志输出等级，低于该等级的日志会被过滤。默认 Trace（仅过滤最低级的 Info/Event 日志）。
        /// </summary>
        public static LogType LogLevel { get; set; } = LogType.Trace;

        public static void SetLogLevel(string level)
        {
            if (Enum.TryParse<LogType>(level, true, out var parsed)) LogLevel = parsed;
        }

        private static int Severity(LogType type) => type switch
        {
            LogType.Trace => 1,
            LogType.Warning => 2,
            LogType.Error => 3,
            _ => 0 // Info / Event 为最低等级
        };

        private static ConsoleColor? GetConsoleColor(LogType type) => type switch
        {
            LogType.Trace => ConsoleColor.Green,
            LogType.Warning => ConsoleColor.Yellow,
            LogType.Error => ConsoleColor.Red,
            _ => null // Info / Event 使用默认（无色）
        };

        public static void NewLog(string str)
        {
            WriteLogToFile(str);
        }

        public static void NewLog(Exception ex)
        {
            if (ex == null) return;
            var stackTrace = ex.StackTrace ?? "<no stack trace>";
            var msg = $"[Exception] Type: {ex.GetType().FullName}\nMessage: {ex.Message}\nStackTrace: {stackTrace}";
            if (ex.InnerException != null)
            {
                msg += $"\nInnerException: {ex.InnerException.GetType().FullName} - {ex.InnerException.Message}\n{ex.InnerException.StackTrace}";
            }
            WriteLogToFile(msg, LogType.Error);
        }

        /// <summary>
        /// 将一条日志消息记录到应用的日志文件中（可能是单一日志文件或按启动时间存档的文件），同时在日志条目中包含时间戳、线程 ID 和调用者信息，并遵循应用的日志设置。
        /// </summary>
        /// <param name="str">要记录的日志文本消息。</param>
        /// <param name="logType">日志的类型/等级，用于在日志条目中标识（例如 Info、Error、Warning 等）。</param>
        public static void WriteLogToFile(string str, LogType logType = LogType.Info,
            [CallerMemberName] string caller = "")
        {
            if (_isWritingLog || Severity(logType) < Severity(LogLevel)) return;
            if (MainWindow.Settings?.Advanced?.IsLogEnabled == false) return;
            var threadId = Environment.CurrentManagedThreadId;
            var timestamp = DateTime.Now;
            if (!Writes.Writer.TryWrite(() => WriteLogToFileCore(str, logType, timestamp, threadId, caller)))
                Interlocked.Increment(ref _dropped);
        }

        private static void WriteLogToFileCore(string str, LogType logType, DateTime timestamp, int threadId, string caller)
        {
            if (MainWindow.Settings != null && MainWindow.Settings.Advanced != null && !MainWindow.Settings.Advanced.IsLogEnabled) return;

            if (Severity(logType) < Severity(LogLevel)) return;

            string strLogType = logType.ToString();
            try
            {
                string file;

                // 检查是否启用了日期保存功能
                if (MainWindow.Settings != null && MainWindow.Settings.Advanced != null && MainWindow.Settings.Advanced.IsSaveLogByDate)
                {
                    // 确保Logs文件夹存在
                    string logsPath = Path.Combine(App.RootPath, LogsFolder);
                    if (!Directory.Exists(logsPath))
                    {
                        Directory.CreateDirectory(logsPath);
                    }

                    // 检查Logs文件夹大小，如果超过5MB则清空
                    if (DateTime.UtcNow - _lastCleanupUtc > TimeSpan.FromMinutes(1))
                    {
                        CheckAndCleanLogsFolder(logsPath);
                        _lastCleanupUtc = DateTime.UtcNow;
                    }

                    // 使用软件启动时间作为日志文件名
                    file = Path.Combine(logsPath, $"Log_{AppStartTime}.txt");
                }
                else
                {
                    file = App.RootPath + LogFile;
                }

                if (!Directory.Exists(App.RootPath))
                {
                    ProcessProtectionManager.WithWriteAccess(App.RootPath, () => Directory.CreateDirectory(App.RootPath));
                }

                string callerInfo = SuppressCallerInfo ? "<startup>" : caller;
                var dropped = Interlocked.Exchange(ref _dropped, 0);
                if (dropped > 0) str = $"[Log queue overflow: {dropped} entries] {str}";
                string logLine = string.Format("{0} [T{1}] [{2}] [{3}] {4}", timestamp.ToString("O"), threadId, strLogType, callerInfo, str);
                DebugConsoleManager.WriteLine(logLine, GetConsoleColor(logType));
                ProcessProtectionManager.WithWriteAccess(file, () =>
                {
                    using (StreamWriter sw = new StreamWriter(file, true))
                    {
                        sw.WriteLine(logLine);
                    }
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[LogHelper] WriteLogToFile failed: {ex.Message}");
            }
        }

        /// <summary>
        /// 检查指定日志文件夹的总大小，并在超过 MaxLogsFolderSizeBytes 时删除该文件夹下的所有文件并记录清理日志。
        /// </summary>
        /// <param name="logsPath">要检查和清理的日志文件夹路径。</param>
        /// <remarks>
        /// - 如果目录不存在则直接返回。 
        /// - 当总大小超过 MaxLogsFolderSizeBytes 时，会尝试删除目录下的每个文件（单个删除失败将被忽略）。 
        /// - 清理完成后会向该目录下的 Log_{AppStartTime}.txt 写入一条带有时间戳和 [Cleanup] 标签的记录。 
        /// - 方法内部捕获并忽略所有异常以避免影响调用者流程。
        /// </remarks>
        private static void CheckAndCleanLogsFolder(string logsPath)
        {
            try
            {
                long totalSize = 0;
                DirectoryInfo dirInfo = new DirectoryInfo(logsPath);

                // 如果目录不存在，直接返回
                if (!dirInfo.Exists) return;

                // 计算文件夹大小
                foreach (FileInfo file in dirInfo.GetFiles())
                {
                    totalSize += file.Length;
                }

                // 如果超过5MB，清空文件夹
                if (totalSize > MaxLogsFolderSizeBytes)
                {
                    foreach (FileInfo file in dirInfo.GetFiles())
                    {
                        try
                        {
                            file.Delete();
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"[LogHelper] Delete log file failed: {ex.Message}");
                        }
                    }

                    // 记录清理操作
                    string cleanupMessage = $"Logs folder exceeded size limit ({totalSize / 1024.0 / 1024.0:F2} MB > {MaxLogsFolderSizeBytes / 1024.0 / 1024.0:F2} MB). Folder cleaned.";
                    var logFile = Path.Combine(logsPath, $"Log_{AppStartTime}.txt");
                    ProcessProtectionManager.WithWriteAccess(logFile, () =>
                    {
                        using (StreamWriter sw = new StreamWriter(logFile, true))
                        {
                            sw.WriteLine($"{DateTime.Now:O} [Cleanup] {cleanupMessage}");
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[LogHelper] CheckAndCleanLogsFolder failed: {ex.Message}");
            }
        }

        internal static void WriteLogToFile(string v, object warning)
        {
            WriteLogToFile($"[Warning] {v}", LogType.Warning);
        }

        public enum LogType
        {
            Info,
            Trace,
            Error,
            Event,
            Warning
        }
    }
}
