using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Ink_Canvas.Helpers
{
    class LogHelper
    {
        public static string LogFile = "Log.txt";
        private static string LogsFolder = "Logs";
        private static string AppStartTime = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        private static readonly long MaxLogsFolderSizeBytes = 5 * 1024 * 1024; // 5MB
        private static int _isWritingLog = 0;
        private static readonly object _logWriterLock = new object();
        private static StreamWriter _logWriter;
        private static string _logWriterPath;
        private static long _lastLogsFolderCheckTicks;
        private static bool _logWriteNeedsProtection;
        private const long LogsFolderCheckIntervalMs = 30_000;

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

        public static void NewLog(string str, [CallerMemberName] string callerMember = "", [CallerFilePath] string callerFile = "")
        {
            WriteLogToFile(str, LogType.Info, callerMember, callerFile);
        }

        public static void NewLog(Exception ex, [CallerMemberName] string callerMember = "", [CallerFilePath] string callerFile = "")
        {
            if (ex == null) return;
            var stackTrace = ex.StackTrace ?? "<no stack trace>";
            var msg = $"[Exception] Type: {ex.GetType().FullName}\nMessage: {ex.Message}\nStackTrace: {stackTrace}";
            if (ex.InnerException != null)
            {
                msg += $"\nInnerException: {ex.InnerException.GetType().FullName} - {ex.InnerException.Message}\n{ex.InnerException.StackTrace}";
            }
            WriteLogToFile(msg, LogType.Error, callerMember, callerFile);
        }

        /// <summary>
        /// 将一条日志消息记录到应用的日志文件中（可能是单一日志文件或按启动时间存档的文件），同时在日志条目中包含时间戳、线程 ID 和调用者信息，并遵循应用的日志设置。
        /// </summary>
        /// <param name="str">要记录的日志文本消息。</param>
        /// <param name="logType">日志的类型/等级，用于在日志条目中标识（例如 Info、Error、Warning 等）。</param>
        public static void WriteLogToFile(
            string str,
            LogType logType = LogType.Info,
            [CallerMemberName] string callerMember = "",
            [CallerFilePath] string callerFile = "")
        {
            if (Interlocked.CompareExchange(ref _isWritingLog, 1, 0) != 0)
            {
                System.Diagnostics.Debug.WriteLine($"[LogHelper] Recursive logging detected: {str}");
                return;
            }

            try
            {
                WriteLogToFileCore(str, logType, callerMember, callerFile);
            }
            finally
            {
                Interlocked.Exchange(ref _isWritingLog, 0);
            }
        }

        private static void WriteLogToFileCore(string str, LogType logType, string callerMember, string callerFile)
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

                    // 检查Logs文件夹大小，如果超过5MB则清空（节流到最多每30秒一次，避免每条日志都枚举目录）
                    long nowTicks = Environment.TickCount64;
                    if (nowTicks - _lastLogsFolderCheckTicks >= LogsFolderCheckIntervalMs)
                    {
                        _lastLogsFolderCheckTicks = nowTicks;
                        CheckAndCleanLogsFolder(logsPath);
                    }

                    // 使用软件启动时间作为日志文件名
                    file = Path.Combine(logsPath, $"Log_{AppStartTime}.txt");
                }
                else
                {
                    file = Path.Combine(App.RootPath, LogFile);
                }

                if (!Directory.Exists(App.RootPath))
                {
                    ProcessProtectionManager.WithWriteAccess(App.RootPath, () => Directory.CreateDirectory(App.RootPath));
                }

                var threadId = Thread.CurrentThread.ManagedThreadId;
                string callerInfo = "<startup>";
                if (!SuppressCallerInfo && (!string.IsNullOrEmpty(callerMember) || !string.IsNullOrEmpty(callerFile)))
                {
                    var className = string.IsNullOrEmpty(callerFile)
                        ? "<no class>"
                        : Path.GetFileNameWithoutExtension(callerFile);
                    callerInfo = $"{className}.{callerMember}";
                }
                string logLine = string.Format("{0} [T{1}] [{2}] [{3}] {4}", DateTime.Now.ToString("O"), threadId, strLogType, callerInfo, str);
                DebugConsoleManager.WriteLine(logLine, GetConsoleColor(logType));
                // 日志目录（Logs）在进程保护的排除列表中，正常情况下可以直接写。
                // 每条日志都走 WithWriteAccess 会抢写入门闩、释放并重建整条路径的目录锁，
                // 高频日志（拖动时每秒上百条 Trace）会把 UI 线程拖死，因此这里走快速路径，
                // 只有直接写失败时才回退到带写权限的慢路径。
                if (_logWriteNeedsProtection)
                {
                    ProcessProtectionManager.WithWriteAccess(file, () => AppendLogLine(file, logLine));
                }
                else
                {
                    try
                    {
                        AppendLogLine(file, logLine);
                    }
                    catch (Exception)
                    {
                        _logWriteNeedsProtection = true;
                        ProcessProtectionManager.WithWriteAccess(file, () => AppendLogLine(file, logLine));
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[LogHelper] WriteLogToFile failed: {ex.Message}");
            }
        }

        /// <summary>
        /// 追加一行日志到文件。复用同一个 StreamWriter，避免每条日志都开关文件句柄
        /// （高频日志下反复开关句柄会让文件系统与实时防护成为 UI 线程瓶颈）。
        /// </summary>
        private static void AppendLogLine(string file, string line)
        {
            lock (_logWriterLock)
            {
                if (_logWriter == null || !string.Equals(_logWriterPath, file, StringComparison.OrdinalIgnoreCase))
                {
                    CloseLogWriterNoLock();
                    var directory = Path.GetDirectoryName(file);
                    if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }
                    var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    _logWriter = new StreamWriter(stream) { AutoFlush = true };
                    _logWriterPath = file;
                }
                _logWriter.WriteLine(line);
            }
        }

        /// <summary>关闭当前日志文件句柄（删除日志文件前调用，避免句柄占用）。</summary>
        internal static void CloseLogWriter()
        {
            lock (_logWriterLock)
            {
                CloseLogWriterNoLock();
            }
        }

        private static void CloseLogWriterNoLock()
        {
            try
            {
                _logWriter?.Dispose();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[LogHelper] CloseLogWriter failed: {ex.Message}");
            }
            _logWriter = null;
            _logWriterPath = null;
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
                    CloseLogWriter();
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
                    ProcessProtectionManager.WithWriteAccess(logFile, () => AppendLogLine(logFile, $"{DateTime.Now:O} [Cleanup] {cleanupMessage}"));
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
