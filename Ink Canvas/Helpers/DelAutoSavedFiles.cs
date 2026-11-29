using System;
using System.IO;
using System.Threading;
using Ink_Canvas.UInk;

namespace Ink_Canvas.Helpers
{
    internal class DelAutoSavedFiles
    {
        public static void DeleteFilesOlder(string directoryPath, int daysThreshold)
        {
            string[] extensionsToDel = { ".icstk", ".png", ".jpg", ".jpeg", ".webp" };
            if (Directory.Exists(directoryPath))
            {
                directoryPath = Path.GetFullPath(directoryPath);
                string cacheDirectory = Path.Combine(directoryPath, UInkMediaRestoreCache.CacheDirectoryName);
                DateTime creationCutoff = DateTime.Now.AddDays(-daysThreshold);
                if (Directory.Exists(cacheDirectory))
                    WithUInkMediaCacheGate(() => DeleteExpiredUInkMedia(cacheDirectory, DateTime.UtcNow.AddDays(-daysThreshold)));
                // 获取目录中的所有子目录
                string[] subDirectories = Directory.GetDirectories(directoryPath, "*", SearchOption.AllDirectories);
                foreach (string subDirectory in subDirectories)
                {
                    if (string.Equals(subDirectory, cacheDirectory, StringComparison.OrdinalIgnoreCase) ||
                        subDirectory.StartsWith(cacheDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        continue;
                    try
                    {
                        // 获取子目录下的所有文件
                        string[] files = Directory.GetFiles(subDirectory);
                        foreach (string filePath in files)
                        {
                            // 获取文件的创建日期
                            DateTime creationDate = File.GetCreationTime(filePath);
                            // 获取文件的扩展名
                            string fileExtension = Path.GetExtension(filePath);
                            // 如果文件的创建日期早于指定天数且是要删除的扩展名，则删除文件
                            if (creationDate < creationCutoff)
                            {
                                if (fileExtension.Equals(".uink", StringComparison.OrdinalIgnoreCase))
                                {
                                    UInkSaveService.WithTargetLock(filePath, () => DeleteUInkPair(filePath, creationCutoff));
                                }
                                else if (Array.Exists(extensionsToDel, ext => ext.Equals(fileExtension, StringComparison.OrdinalIgnoreCase))
                                    || Path.GetFileName(filePath).Equals("Position", StringComparison.OrdinalIgnoreCase))
                                {
                                    File.Delete(filePath);
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile("DelAutoSavedFiles | 处理文件时出错: " + ex, LogHelper.LogType.Error);
                    }
                }

                try
                { // 递归删除空文件夹
                    DeleteEmptyFolders(directoryPath, cacheDirectory);
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile("DelAutoSavedFiles | 处理文件时出错: " + ex, LogHelper.LogType.Error);
                }
            }
        }

        private static bool DeleteUInkPair(string path, DateTime cutoff)
        {
            try
            {
                // EXTRA-1/16：先取得两个文件的句柄，再先删主文件，避免留下缺资源包的主文件。
                using var main = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Delete);
                if (File.GetCreationTime(path) >= cutoff) return false;
                using var extra = OpenExtraForDeletion(path + ".extra");
                File.Delete(path);
                if (extra != null) File.Delete(path + ".extra");
                return true;
            }
            catch (IOException) { } // 任一文件正在使用，留待下次清理。
            catch (UnauthorizedAccessException ex)
            {
                LogHelper.WriteLogToFile("DelAutoSavedFiles | 清理 UInk 快照失败: " + ex, LogHelper.LogType.Warning);
            }
            return false;
        }

        private static FileStream OpenExtraForDeletion(string path)
        {
            try { return File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Delete); }
            catch (FileNotFoundException) { return null; }
        }

        internal static FileStream OpenUInkMediaCacheLease(string cacheDirectory, bool exclusive) =>
            File.Open(Path.Combine(cacheDirectory, ".retention.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, exclusive ? FileShare.None : FileShare.ReadWrite);

        internal static void WithUInkMediaCacheGate(Action action)
        {
            // 跨进程串行化启动清理与首次打开，避免把清理期间的共享冲突当成缺资源。
            using var gate = new Mutex(false, "ICC-UInk-MediaRetention");
            try { gate.WaitOne(); }
            catch (AbandonedMutexException) { }
            try { action(); }
            finally { gate.ReleaseMutex(); }
        }

        private static void DeleteExpiredUInkMedia(string cacheDirectory, DateTime cutoff)
        {
            if (!Directory.Exists(cacheDirectory)) return;
            try
            {
                if ((File.GetAttributes(cacheDirectory) & FileAttributes.ReparsePoint) != 0) return;
                // 控件和离页历史可能只保留路径。任一 ICC 实例持有缓存租约时跳过整个缓存。
                using var lease = OpenUInkMediaCacheLease(cacheDirectory, exclusive: true);
                foreach (string path in Directory.EnumerateFiles(cacheDirectory))
                {
                    if (string.Equals(path, lease.Name, StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                            File.GetLastAccessTimeUtc(path) >= cutoff) continue;
                        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Delete);
                        File.Delete(path);
                    }
                    catch (IOException) { } // 文件被占用或已由其他程序移除。
                    catch (UnauthorizedAccessException ex)
                    {
                        LogHelper.WriteLogToFile("DelAutoSavedFiles | 清理 UInk 缓存文件失败: " + ex, LogHelper.LogType.Warning);
                    }
                }
            }
            catch (IOException) { } // 缓存正在使用。
            catch (UnauthorizedAccessException ex)
            {
                LogHelper.WriteLogToFile("DelAutoSavedFiles | 清理 UInk 缓存目录失败: " + ex, LogHelper.LogType.Warning);
            }
        }

        private static void DeleteEmptyFolders(string directoryPath, string cacheDirectory)
        {
            foreach (string dir in Directory.GetDirectories(directoryPath))
            {
                if (string.Equals(dir, cacheDirectory, StringComparison.OrdinalIgnoreCase)) continue;
                DeleteEmptyFolders(dir, cacheDirectory);
                if (Directory.GetFiles(dir).Length == 0 && Directory.GetDirectories(dir).Length == 0)
                {
                    Directory.Delete(dir, false);
                }
            }
        }
    }
}