using Ink_Canvas.Helpers;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Ink_Canvas.UInk
{
    public static class UInkSaveService
    {
        internal static void SaveFull(UInkDocument doc, string mainPath,
            IReadOnlyList<(string entryPath, string sourceFile)> resources, Action<string> fault)
        {
            TrySaveFull(doc, Path.GetFullPath(mainPath), resources, false, fault);
        }

        public static void SaveFull(UInkDocument doc, string mainPath,
            IReadOnlyList<(string entryPath, string sourceFile)> resources)
        {
            TrySaveFull(doc, Path.GetFullPath(mainPath), resources, false);
        }

        internal static string NormalizeTarget(string path)
        {
            path = Path.GetFullPath(path);
            return Path.Combine(ResolveDirectory(Path.GetDirectoryName(path)), Path.GetFileName(path));
        }

        internal static string SaveSnapshot(UInkDocument doc, string path,
            IReadOnlyList<(string entryPath, string sourceFile)> resources, string sourcePath, Action<string> committed = null)
        {
            path = Path.GetFullPath(path);
            if (!string.Equals(sourcePath, NormalizeTarget(path), StringComparison.OrdinalIgnoreCase))
            {
                TrySaveFull(doc, path, resources, false, committed: committed);
                return path;
            }

            // TYPE-12 / COMPAT-3：外部打开的源文件一律保留，包括延迟解码后才发现降级的页。
            string stem = Path.Combine(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path));
            for (int i = 1; ; i++)
            {
                string candidate = stem + " (" + i + ")" + Path.GetExtension(path);
                if (TrySaveFull(doc, candidate, resources, true, committed: committed)) return candidate;
            }
        }

        private static bool TrySaveFull(UInkDocument doc, string mainPath,
            IReadOnlyList<(string entryPath, string sourceFile)> resources, bool newFileOnly, Action<string> fault = null,
            Action<string> committed = null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(mainPath));
            return WithTargetLock(mainPath, () =>
            {
                if (newFileOnly && (File.Exists(mainPath) || Directory.Exists(mainPath) ||
                    File.Exists(mainPath + ".extra") || Directory.Exists(mainPath + ".extra"))) return false;
                Commit(doc, mainPath, resources, fault);
                committed?.Invoke(mainPath);
                return true;
            });
        }

        // EXTRA-16：同一路径及目录别名共享跨进程事务边界。
        internal static T WithTargetLock<T>(string mainPath, Func<T> action)
        {
            string target = NormalizeTarget(mainPath);
            string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target.ToUpperInvariant())));
            using var gate = new Mutex(false, "ICC-UInk-" + key);
            try { gate.WaitOne(); }
            catch (AbandonedMutexException) { /* 前一进程退出，重新读取磁盘上的主文件。 */ }
            try { return action(); }
            finally { gate.ReleaseMutex(); }
        }

        internal static (FileStream Main, FileStream Extra, Exception ExtraError) OpenReadPair(string path)
        {
            // EXTRA-1/16：两次打开同属一个事务，解码在释放锁后通过原句柄进行。
            return WithTargetLock<(FileStream, FileStream, Exception)>(path, () =>
            {
                const FileShare sharing = FileShare.Read | FileShare.Delete;
                var main = new FileStream(path, FileMode.Open, FileAccess.Read, sharing);
                try { return (main, new FileStream(path + ".extra", FileMode.Open, FileAccess.Read, sharing), null); }
                catch (FileNotFoundException) { return (main, null, null); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    return (main, null, ex);
                }
                catch { main.Dispose(); throw; }
            });
        }

        private static string ResolveDirectory(string directory)
        {
            const uint openExisting = 3, backupSemantics = 0x02000000;
            using var handle = CreateFileW(directory, 0, FileShare.ReadWrite | FileShare.Delete,
                IntPtr.Zero, openExisting, backupSemantics, IntPtr.Zero);
            if (handle.IsInvalid) return directory;
            var buffer = new StringBuilder(260);
            uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
            if (length >= buffer.Capacity)
            {
                buffer.EnsureCapacity((int)length);
                length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
            }
            return length > 0 && length < buffer.Capacity ? buffer.ToString() : directory;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
            IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path,
            uint capacity, uint flags);

        private static void Commit(UInkDocument doc, string mainPath,
            IReadOnlyList<(string entryPath, string sourceFile)> resources, Action<string> fault)
        {
            string prefix = mainPath + "." + Guid.NewGuid().ToString("N");
            string work = prefix + ".work", tempMain = prefix + ".tmp", tempExtra = prefix + ".extra.tmp";
            string extra = mainPath + ".extra", extraBackup = prefix + ".extra.bak", mainBackup = prefix + ".main.bak";
            bool keepRecoveryFiles = false, hadExtra = File.Exists(extra), hadMain = File.Exists(mainPath);
            Directory.CreateDirectory(work);
            try
            {
                var union = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var rec in doc.Canvases) UInkReader.MaterializeContent(rec);
                var needed = Paths(doc);
                var oldPaths = new HashSet<string>(StringComparer.Ordinal);
                if (hadMain)
                {
                    var old = UInkReader.Read(mainPath);
                    if (old.Status == UInkReadStatus.Ok && old.SkippedBlocks == 0 && old.Version <= 11)
                        oldPaths = Paths(old.Document);
                    else if (hadExtra)
                        throw new InvalidDataException("旧主文件的资源引用无法完整确认");
                }
                if (resources != null)
                {
                    foreach (var (name, source) in resources)
                    {
                        string path = Safe(name);
                        if (!needed.Contains(path) && !oldPaths.Contains(path)) continue;
                        if (union.TryGetValue(path, out var existing))
                        {
                            if (!EqualBytes(existing, source)) throw Collision();
                        }
                        else union.Add(path, source);
                    }
                }
                if (hadExtra)
                {
                    using var previous = new UInkExtraArchive(extra);
                    // EXTRA-13/17：可复用包内现有资源；旧主引用的同名条目必须逐字节相同。
                    var extract = new HashSet<string>(oldPaths, StringComparer.Ordinal);
                    foreach (string path in needed)
                        if (!union.ContainsKey(path)) extract.Add(path);
                    int serial = 0;
                    foreach (string path in extract)
                    {
                        string file = Path.Combine(work, (++serial).ToString());
                        if (!previous.TryExtractEntry(path, file)) throw new InvalidDataException("无法读取旧资源 " + path);
                        if (union.TryGetValue(path, out var source) && !EqualBytes(file, source)) throw Collision();
                        union[path] = file;
                    }
                }
                if (!needed.IsSubsetOf(union.Keys) || !oldPaths.IsSubsetOf(union.Keys)) throw new InvalidDataException("缺少新主文件引用的资源");
                if (union.Count > 0)
                {
                    UInkExtraArchive.WriteArchive(tempExtra, union.Select(p => (p.Key, p.Value)).ToList());
                    fault?.Invoke("before-extra-verify");
                    using var check = new UInkExtraArchive(tempExtra);
                    if (check.EntryCount != union.Count) throw new InvalidDataException("资源包条目数量不符");
                    foreach (string name in union.Keys)
                        if (!check.VerifyEntry(name)) throw new InvalidDataException("临时资源包条目校验失败 " + name);
                }

                UInkWriter.WriteDocument(doc, tempMain);
                Verify(doc, tempMain);
                try
                {
                    if (union.Count > 0)
                    {
                        fault?.Invoke("before-extra-replace");
                        if (hadExtra) File.Replace(tempExtra, extra, extraBackup);
                        else File.Move(tempExtra, extra);
                        fault?.Invoke("after-extra-replace");
                    }
                    fault?.Invoke("before-main-replace");
                    if (hadMain) File.Replace(tempMain, mainPath, mainBackup);
                    else File.Move(tempMain, mainPath);
                    fault?.Invoke("after-main-replace");
                }
                catch (Exception original)
                {
                    try
                    {
                        Recover(mainPath, mainBackup, tempMain, hadMain, extra, extraBackup, tempExtra,
                            hadExtra, union.Count > 0, work, fault);
                    }
                    catch (Exception restore)
                    {
                        keepRecoveryFiles = true;
                        throw new IOException($"UInk 保存及恢复均失败，恢复文件前缀：{prefix}",
                            new AggregateException(original, restore));
                    }
                    throw;
                }
                LogHelper.WriteLogToFile($"[UInk] 两阶段提交完成: {mainPath}, 资源 {union.Count} 个", LogHelper.LogType.Info);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[UInk] 两阶段提交失败: {mainPath}, 原因: {ex.Message}", LogHelper.LogType.Error);
                throw;
            }
            finally
            {
                if (!keepRecoveryFiles)
                {
                    TryDelete(tempMain);
                    TryDelete(tempExtra);
                    TryDelete(mainBackup);
                    TryDelete(extraBackup);
                }
                try { Directory.Delete(work, true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    LogHelper.WriteLogToFile($"[UInk] 清理资源并集临时目录失败: {work}, 原因: {ex.Message}", LogHelper.LogType.Info);
                }
            }
        }

        private static void Recover(string main, string mainBackup, string tempMain, bool hadMain,
            string extra, string extraBackup, string tempExtra, bool hadExtra, bool writesExtra, string work, Action<string> fault)
        {
            // EXTRA-15/16：Windows 替换报错时旧目标可能已移到备份。先修复主文件，再决定能否撤回资源并集。
            bool mainExists = ExistsForRecovery(main), mainTempExists = ExistsForRecovery(tempMain);
            if (mainExists && !mainTempExists) return; // 新主已就位，资源并集必须保留。
            if (!mainExists && !hadMain)
            {
                // 首次保存没有旧主可还原，按原顺序补齐已验证的资源包与主文件。
                if (!mainTempExists) throw new IOException("找不到可恢复的临时主文件");
                if (writesExtra)
                {
                    if (ExistsForRecovery(tempExtra)) File.Move(tempExtra, extra, true);
                    if (!ExistsForRecovery(extra)) throw new IOException("找不到可恢复的资源包");
                }
                File.Move(tempMain, main);
                return;
            }
            if (!mainExists)
            {
                try
                {
                    if (!ExistsForRecovery(mainBackup)) throw new IOException("找不到旧主文件备份");
                    RestoreBackup(mainBackup, main, Path.Combine(work, "restore-main"));
                }
                catch (Exception restoreMain)
                {
                    // 旧主文件恢复失败时，已验证的临时主文件仍可与已经到位的资源并集配对。
                    try
                    {
                        if (mainTempExists && !ExistsForRecovery(main) &&
                            (!writesExtra || (ExistsForRecovery(extra) && !ExistsForRecovery(tempExtra))))
                            File.Move(tempMain, main);
                    }
                    catch (Exception installMain) { throw new AggregateException(restoreMain, installMain); }
                    throw;
                }
            }

            if (!writesExtra) return;
            if (ExistsForRecovery(extraBackup))
            {
                try
                {
                    fault?.Invoke("before-extra-restore");
                    RestoreBackup(extraBackup, extra, Path.Combine(work, "restore-extra"));
                }
                catch (Exception restoreExtra)
                {
                    // 旧包仍在备份路径且无法复制时，可用已验证的临时并集补全目标。
                    try
                    {
                        if (!ExistsForRecovery(extra) && ExistsForRecovery(tempExtra)) File.Move(tempExtra, extra);
                    }
                    catch (Exception installExtra) { throw new AggregateException(restoreExtra, installExtra); }
                    throw;
                }
            }
            else if (hadExtra && !ExistsForRecovery(extra))
            {
                if (!ExistsForRecovery(tempExtra)) throw new IOException("找不到可恢复的资源包");
                File.Move(tempExtra, extra);
            }
            // 原来没有资源包时，保留已提交的并集，以便旧主文件也能继续使用其中的资源。
        }

        private static bool ExistsForRecovery(string path)
        {
            try { return (File.GetAttributes(path) & FileAttributes.Directory) == 0; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        private static void RestoreBackup(string backup, string target, string staging)
        {
            // 恢复时先复制，直到两份文件均恢复后才清理备份。
            File.Copy(backup, staging);
            File.Move(staging, target, true);
        }

        private static HashSet<string> Paths(UInkDocument doc)
        {
            var paths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var rec in doc.Canvases)
                foreach (var block in rec.Blocks)
                    if (block is UInkMedia m) paths.Add(Safe(m.Path));
            return paths;
        }

        private static string Safe(string path) =>
            UInkExtraArchive.NormalizeEntryPath(path) ?? throw new InvalidDataException("非法资源路径");

        private static InvalidDataException Collision() => new("同一路径对应不同资源，应使用内容摘要路径");

        private static bool EqualBytes(string first, string second)
        {
            using var a = new BinaryReader(File.OpenRead(first));
            using var b = new BinaryReader(File.OpenRead(second));
            if (a.BaseStream.Length != b.BaseStream.Length) return false;
            while (a.BaseStream.Position < a.BaseStream.Length)
                if (!a.ReadBytes(81920).AsSpan().SequenceEqual(b.ReadBytes(81920))) return false;
            return true;
        }

        private static void Verify(UInkDocument doc, string path)
        {
            var check = UInkReader.Read(path);
            if (check.Status != UInkReadStatus.Ok || check.Diagnostics.Count != 0 ||
                check.Document.Canvases.Count != doc.Canvases.Count || check.Version != 11)
                throw new InvalidDataException("临时主文件解码校验失败：" + string.Join(", ", check.Diagnostics));
            var h = check.Document.Header;
            if ((h.DeviceNum, h.WorkspaceNum, h.PageNum) != UInkWriter.ComputeStats(doc))
                throw new InvalidDataException("Header 统计不符");
            int index = 0;
            foreach (var original in UInkWriter.Ordered(doc))
            {
                var actual = check.Document.Canvases[index++];
                if (actual.Blocks.Count != original.Blocks.Count ||
                    !string.Equals(original.Canvas.PageGuid, actual.Canvas.PageGuid, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Canvas 内容校验失败");
                for (int i = 0; i < actual.Blocks.Count; i++)
                    if (actual.Blocks[i].ContentId != (uint)i || actual.Blocks[i].GetType() != original.Blocks[i].GetType() ||
                        actual.Blocks[i].UndoId != original.Blocks[i].UndoId)
                        throw new InvalidDataException("内容块类型或编号不符");
            }
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogHelper.WriteLogToFile($"[UInk] 删除临时文件失败: {path}, 原因: {ex.Message}", LogHelper.LogType.Info);
            }
        }
    }
}
