using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Ink_Canvas.Helpers;
using Ink_Canvas.UInk;

namespace InkCanvas.Calibration.Tests.UInk
{
    internal static class UInkTransactionTests
    {
        internal static int Run()
        {
            var suite = new UInkSuite("file transaction");
            suite.Test(nameof(ReadPinsCommittedPair), c => InDirectory(d => ReadPinsCommittedPair(c, d)));
            suite.Test(nameof(UploadReadsCommittedPair), c => InDirectory(d => UploadReadsCommittedPair(c, d)));
            suite.Test("OldAndNewResourceUnion", c => InDirectory(d => OldAndNewResourceUnion(c, d)));
            suite.Test("CollisionAndUnreadableOriginal", c => InDirectory(d => CollisionAndUnreadableOriginal(c, d)));
            suite.Test("MainReplaceRollback", c => InDirectory(d => MainReplaceRollback(c, d)));
            suite.Test("ExtraReplacedBeforeMainFailure", c => InDirectory(d => ExtraReplacedBeforeMainFailure(c, d)));
            suite.Test("ExtraMovedToBackupBeforeFailure", c => InDirectory(d => ExtraMovedToBackupBeforeFailure(c, d)));
            suite.Test("MainMovedToBackupBeforeFailure", c => InDirectory(d => MainMovedToBackupBeforeFailure(c, d)));
            suite.Test("RestoreFailureKeepsBackups", c => InDirectory(d => RestoreFailureKeepsBackups(c, d)));
            suite.Test("CompletedMainKeepsUnion", c => InDirectory(d => CompletedMainKeepsUnion(c, d)));
            suite.Test("FirstSaveFailurePublishesVerifiedPair", c => InDirectory(d => FirstSaveFailurePublishesVerifiedPair(c, d)));
            suite.Test("AliasedDirectorySerializesSaves", c => InDirectory(d => AliasedDirectorySerializesSaves(c, d)));
            suite.Test("CorruptTempEntryRefusesCommit", c => InDirectory(d => CorruptTempEntryRefusesCommit(c, d)));
            suite.Test("ContentHashRejectsChangedSource", c => InDirectory(d => ContentHashRejectsChangedSource(c, d)));
            suite.Test("DuplicateAndUnsafeArchiveEntries", c => InDirectory(d => DuplicateAndUnsafeArchiveEntries(c, d)));
            suite.Test("DeclaredAndActualEntrySize", c => InDirectory(d => DeclaredAndActualEntrySize(c, d)));
            suite.Test("CentralDirectoryPreflight", c => InDirectory(d => CentralDirectoryPreflight(c, d)));
            suite.Test("VerifiedMediaRestoreCache", c => InDirectory(d => VerifiedMediaRestoreCache(c, d)));
            suite.Test("CanonicalOrderAndUndo", CanonicalOrderAndUndo);
            suite.Test("StableFourLevelCanvasOrder", StableFourLevelCanvasOrder);
            suite.Test("StreamRejectsSharedClearGroup", StreamRejectsSharedClearGroup);
            suite.Test("PublicFieldEncoding", PublicFieldEncoding);
            return suite.Finish();
        }

        private static void InDirectory(Action<string> test)
        {
            string dir = Path.Combine(Path.GetTempPath(), "ICC-UInk-files-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try { test(dir); }
            finally { Directory.Delete(dir, true); }
        }

        private static UInkDocument Document(string path)
        {
            var doc = new UInkDocument { Header = new UInkHeader { Guid = UInkTestEncoder.HeaderGuid } };
            var rec = new UInkCanvasRecord { Canvas = new UInkCanvas { PageGuid = UInkTestEncoder.PageGuid(0), PageNumber = 1 } };
            if (path != null) rec.Blocks.Add(new UInkMedia { ContentId = 99, Path = path, MimeType = "audio/wav" });
            doc.Canvases.Add(rec);
            return doc;
        }

        private static (string path, string source) Resource(string dir, string name)
        {
            string source = Path.Combine(dir, name);
            File.WriteAllText(source, "RIFF0000WAVE" + name);
            return (UInkExtraArchive.ContentHashPath(source, ".WAV"), source);
        }

        private static void ReadPinsCommittedPair(UInkChecks c, string dir)
        {
            var old = Resource(dir, "old");
            var next = Resource(dir, "new");
            string path = Path.Combine(dir, "paired.uink");
            UInkSaveService.SaveFull(Document(old.path), path, new[] { old });
            using var started = new ManualResetEventSlim();
            var reading = UInkSaveService.WithTargetLock(path, () =>
            {
                var pending = Task.Run(() =>
                {
                    started.Set();
                    return UInkSaveService.OpenReadPair(path);
                });
                if (!started.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("paired read did not start");
                c.That(!pending.Wait(TimeSpan.FromMilliseconds(500)), "paired read waits for the target lock");
                UInkSaveService.SaveFull(Document(next.path), path, new[] { next });
                return pending;
            });
            if (!reading.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("paired read stayed blocked");
            var pair = reading.Result;
            using var main = pair.Main;
            using var extra = pair.Extra;
            c.That(extra != null && pair.ExtraError == null, "committed extra was opened");

            // 再次替换两个路径后才解码，验证锁外消费的确是刚才固定的两个句柄。
            UInkSaveService.SaveFull(Document(null), path, Array.Empty<(string, string)>());
            var media = (UInkMedia)UInkReader.Read(main, null).Document.Canvases.Single().Blocks.Single();
            c.Equal(next.path, media.Path, "main handle pins the newly committed generation");
            using var archive = new UInkExtraArchive(extra);
            c.That(archive.Contains(old.path), "archive handle pins the preceding union before the next replacement");
            string extracted = Path.Combine(dir, "extracted");
            c.That(archive.TryExtractEntry(media.Path, extracted), "paired archive serves the pinned main");
            c.That(File.ReadAllBytes(extracted).SequenceEqual(File.ReadAllBytes(next.source)), "resource bytes match");
        }

        private sealed class SnapshotProvider : IUploadProvider
        {
            internal readonly TaskCompletionSource<bool> Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly List<(string Path, byte[] Bytes)> Received = new();
            public string Name => "snapshot test";
            public bool IsEnabled => true;

            public async Task<bool> UploadAsync(string filePath, CancellationToken token = default)
            {
                await Release.Task.ConfigureAwait(false);
                Received.Add((filePath, File.ReadAllBytes(filePath)));
                return true;
            }
        }

        private static void UploadReadsCommittedPair(UInkChecks c, string dir)
        {
            string main = Path.Combine(dir, "file.uink");
            var a = Resource(dir, "first");
            var b = Resource(dir, "second");
            var provider = new SnapshotProvider();
            var uploads = new List<Task>();
            var expected = new List<byte[]>();
            void Queue(string path)
            {
                expected.Add(File.ReadAllBytes(path + ".extra"));
                expected.Add(File.ReadAllBytes(path));
                uploads.Add(UploadHelper.UploadUInkSnapshotAsync(path, new[] { provider }, 0));
            }

            try
            {
                UInkSaveService.SaveSnapshot(Document(a.path), main, new[] { a }, null, Queue);
                UInkSaveService.SaveSnapshot(Document(b.path), main, new[] { b }, null, Queue);
            }
            finally { provider.Release.TrySetResult(true); }
            c.That(Task.WhenAll(uploads).Wait(TimeSpan.FromSeconds(10)), "snapshot transfers complete");
            c.Equal(4, provider.Received.Count, "both pairs uploaded");
            for (int i = 0; i < 4; i++)
            {
                var received = provider.Received[i];
                c.Equal(i % 2 == 0 ? "file.uink.extra" : "file.uink", Path.GetFileName(received.Path), "publish extra first");
                c.That(expected[i].SequenceEqual(received.Bytes), "uploaded bytes belong to the committed generation");
                c.That(!Directory.Exists(Path.GetDirectoryName(received.Path)), "completed snapshot directory removed");
            }
        }

        private static void OldAndNewResourceUnion(UInkChecks c, string dir)
        {
            var a = Resource(dir, "first");
            var b = Resource(dir, "second");
            c.That(a.path != b.path && a.path.EndsWith(".wav", StringComparison.Ordinal), "hash paths");
            c.Equal(a.path, UInkExtraArchive.ContentHashPath(File.ReadAllBytes(a.source), "wav"), "file and bytes");
            string main = Path.Combine(dir, "file.uink");
            UInkSaveService.SaveFull(Document(a.path), main, new[] { a });
            UInkSaveService.SaveFull(Document(b.path), main, new[] { b });
            using var zip = new UInkExtraArchive(main + ".extra");
            c.Equal(2, zip.EntryCount, "union count");
            foreach (var item in new[] { a, b })
            {
                string copy = Path.Combine(dir, "copy");
                c.That(zip.TryExtractEntry(item.path, copy), "referenced entry");
                c.That(File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes(item.source)), "resource bytes");
            }
            var result = UInkReader.Read(main);
            c.Equal(0, result.Diagnostics.Count, "main verifies");
            var media = (UInkMedia)result.Document.Canvases.Single().Blocks.Single();
            c.Equal(b.path, media.Path, "new main");
            c.Equal(0u, media.ContentId, "renumbering");
        }

        private static void CollisionAndUnreadableOriginal(UInkChecks c, string dir)
        {
            var a = Resource(dir, "first");
            var b = Resource(dir, "second");
            string main = Path.Combine(dir, "file.uink");
            UInkSaveService.SaveFull(Document(a.path), main, new[] { a });
            byte[] original = File.ReadAllBytes(main), extra = File.ReadAllBytes(main + ".extra");
            try { UInkSaveService.SaveFull(Document(a.path), main, new[] { (a.path, b.source) }); c.That(false, "collision accepted"); }
            catch (InvalidDataException) { }
            c.That(File.ReadAllBytes(main).SequenceEqual(original) && File.ReadAllBytes(main + ".extra").SequenceEqual(extra), "originals after collision");
            File.WriteAllBytes(main, new byte[] { 0xc1 });
            try { UInkSaveService.SaveFull(Document(b.path), main, new[] { b }); c.That(false, "unreadable old main accepted"); }
            catch (InvalidDataException) { }
            c.That(File.ReadAllBytes(main).SequenceEqual(new byte[] { 0xc1 }) && File.ReadAllBytes(main + ".extra").SequenceEqual(extra),
                "originals after unreadable main");
            // Windows 通配符 "file.uink.*" 也会匹配 "file.uink" 本身，需同时排除主文件。
            var residue = Directory.EnumerateFileSystemEntries(dir, "file.uink.*").Except(new[] { main, main + ".extra" }).Select(Path.GetFileName).ToArray();
            c.That(residue.Length == 0, "no temp residue: " + string.Join(", ", residue));
        }

        private static void MainReplaceRollback(UInkChecks c, string dir)
        {
            var a = Resource(dir, "old");
            var b = Resource(dir, "new");
            string main = Path.Combine(dir, "file.uink");
            UInkSaveService.SaveFull(Document(a.path), main, new[] { a });
            byte[] old = File.ReadAllBytes(main), extra = File.ReadAllBytes(main + ".extra");
            // Windows 允许读取旧主文件，但该句柄不共享删除，最后一步原子替换应失败。
            using (File.Open(main, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try { UInkSaveService.SaveFull(Document(b.path), main, new[] { b }); c.That(false, "locked replace succeeded"); }
                catch (IOException) { }
            }
            c.That(File.ReadAllBytes(main).SequenceEqual(old) && File.ReadAllBytes(main + ".extra").SequenceEqual(extra),
                "rolled back both files");
        }

        private static void ExtraReplacedBeforeMainFailure(UInkChecks c, string dir) =>
            CheckReplaceFault(c, dir, "after-extra-replace");

        private static void ExtraMovedToBackupBeforeFailure(UInkChecks c, string dir) =>
            CheckReplaceFault(c, dir, "before-extra-replace", moveToBackup: ".extra");

        private static void MainMovedToBackupBeforeFailure(UInkChecks c, string dir) =>
            CheckReplaceFault(c, dir, "before-main-replace", moveToBackup: ".main");

        private static void RestoreFailureKeepsBackups(UInkChecks c, string dir) =>
            CheckReplaceFault(c, dir, "before-main-replace", moveToBackup: ".main", failRestore: true);

        private static void CompletedMainKeepsUnion(UInkChecks c, string dir) =>
            CheckReplaceFault(c, dir, "after-main-replace", mainCommitted: true);

        private static void CheckReplaceFault(UInkChecks c, string dir, string failStep, string moveToBackup = null,
            bool failRestore = false, bool mainCommitted = false)
        {
            var oldResource = Resource(dir, "old");
            var newResource = Resource(dir, "new");
            string main = Path.Combine(dir, "file.uink");
            string extra = main + ".extra";
            UInkSaveService.SaveFull(Document(oldResource.path), main, new[] { oldResource });
            byte[] oldMain = File.ReadAllBytes(main), oldExtra = File.ReadAllBytes(extra);
            var original = new IOException("simulated replace error");
            var restore = new IOException("simulated restore error");
            Action<string> fault = step =>
            {
                if (failRestore && step == "before-extra-restore") throw restore;
                if (step != failStep) return;
                if (mainCommitted) c.Equal(2, Directory.GetFiles(dir, "*.bak").Length, "both real replacements made backups");
                if (moveToBackup != null)
                {
                    // 模拟 ReplaceFileW 1177：旧文件已移动，新文件仍以临时名称存在。
                    string suffix = moveToBackup == ".main" ? ".tmp" : ".extra.tmp";
                    string temp = Directory.EnumerateFiles(dir, "file.uink.*.tmp")
                        .Single(p => p.EndsWith(suffix, StringComparison.Ordinal) &&
                            (moveToBackup != ".main" || !p.EndsWith(".extra.tmp", StringComparison.Ordinal)));
                    string backup = temp.Substring(0, temp.Length - suffix.Length) + moveToBackup + ".bak";
                    File.Move(moveToBackup == ".main" ? main : extra, backup);
                }
                throw original;
            };
            try
            {
                UInkSaveService.SaveFull(Document(newResource.path), main, new[] { newResource }, fault);
                c.That(false, "fault was not surfaced");
            }
            catch (IOException ex)
            {
                if (failRestore)
                    c.That(ex.InnerException is AggregateException errors &&
                        errors.InnerExceptions.SequenceEqual(new[] { original, restore }), "both exceptions are retained");
                else c.That(ReferenceEquals(original, ex), "original error is propagated");
            }

            c.That(File.Exists(main), "main target exists");
            if (!mainCommitted) c.That(File.ReadAllBytes(main).SequenceEqual(oldMain), "old main restored");
            if (!failRestore && !mainCommitted) c.That(File.ReadAllBytes(extra).SequenceEqual(oldExtra), "old extra restored");
            var media = (UInkMedia)UInkReader.Read(main).Document.Canvases.Single().Blocks.Single();
            c.Equal(mainCommitted ? newResource.path : oldResource.path, media.Path, "installed main resource reference");
            using var archive = new UInkExtraArchive(extra);
            c.That(archive.Contains(oldResource.path), "archive can serve old main");
            if (failRestore || mainCommitted) c.That(archive.Contains(newResource.path), "compatible union preserved");
            var backups = Directory.GetFiles(dir, "*.bak");
            c.Equal(failRestore ? 2 : 0, backups.Length, "backup cleanup or retention");
            if (failRestore)
            {
                c.That(File.ReadAllBytes(backups.Single(p => p.EndsWith(".main.bak", StringComparison.Ordinal))).SequenceEqual(oldMain),
                    "main backup retains original bytes");
                c.That(File.ReadAllBytes(backups.Single(p => p.EndsWith(".extra.bak", StringComparison.Ordinal))).SequenceEqual(oldExtra),
                    "extra backup retains original bytes");
            }
        }

        private static void AliasedDirectorySerializesSaves(UInkChecks c, string dir)
        {
            string target = Directory.CreateDirectory(Path.Combine(dir, "target")).FullName;
            string alias = Path.Combine(dir, "alias");
            try { Directory.CreateSymbolicLink(alias, target); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PlatformNotSupportedException)
            {
                try { CreateDirectoryJunction(dir); }
                catch (Exception junctionError) when (junctionError is Win32Exception || junctionError is IOException ||
                    junctionError is InvalidOperationException || junctionError is NotSupportedException ||
                    junctionError is UnauthorizedAccessException || junctionError is TimeoutException)
                {
                    c.SkipReason = "Directory symlink unavailable: " + ex.Message +
                        " | Directory junction unavailable: " + junctionError.Message;
                    return;
                }
            }

            try
            {
                var a = Resource(dir, "first");
                var b = Resource(dir, "second");
                string main = Path.Combine(target, "file.uink");
                string aliasMain = Path.Combine(alias, "file.uink");
                using var firstAtCommit = new ManualResetEventSlim();
                using var secondStarted = new ManualResetEventSlim();
                using var secondAtCommit = new ManualResetEventSlim();
                using var releaseFirst = new ManualResetEventSlim();
                int commitCount = 0;
                Action<string> fault = step =>
                {
                    if (step != "after-extra-replace") return;
                    if (Interlocked.Increment(ref commitCount) == 1)
                    {
                        firstAtCommit.Set();
                        if (!releaseFirst.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("release first save");
                    }
                    else secondAtCommit.Set();
                };
                Task first = null, second = null;
                try
                {
                    first = Task.Run(() => UInkSaveService.SaveFull(Document(a.path), main, new[] { a }, fault));
                    if (!firstAtCommit.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("first save did not reach main commit");
                    second = Task.Run(() =>
                    {
                        secondStarted.Set();
                        UInkSaveService.SaveFull(Document(b.path), aliasMain, new[] { b }, fault);
                    });
                    if (!secondStarted.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("second save did not start");
                    c.That(!secondAtCommit.Wait(TimeSpan.FromSeconds(1)), "alias save must wait for direct path save");
                }
                finally
                {
                    releaseFirst.Set();
                    if (!Task.WaitAll(new[] { first, second }.Where(task => task != null).ToArray(), TimeSpan.FromSeconds(15)))
                        throw new TimeoutException("concurrent saves did not complete");
                }
                c.That(secondAtCommit.IsSet, "alias save reached commit");
                using var archive = new UInkExtraArchive(main + ".extra");
                c.That(archive.Contains(a.path) && archive.Contains(b.path), "second save merges with first committed main");
                var media = (UInkMedia)UInkReader.Read(main).Document.Canvases.Single().Blocks.Single();
                c.Equal(b.path, media.Path, "second save wins");
            }
            finally { Directory.Delete(alias); }
        }

        private static void CreateDirectoryJunction(string dir)
        {
            // 普通用户可创建 junction；在测试目录内使用固定名称，避免 cmd 解析绝对路径中的特殊字符。
            using var process = Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c mklink /J \"alias\" \"target\"")
            {
                WorkingDirectory = dir,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (process == null) throw new IOException("Could not start mklink");
            if (!process.WaitForExit(10_000))
            {
                process.Kill();
                throw new TimeoutException("mklink exceeded 10 seconds");
            }
            if (process.ExitCode != 0 || !Directory.Exists(Path.Combine(dir, "alias")))
                throw new IOException("mklink did not create the junction, exit code " + process.ExitCode);
        }

        private static void CorruptTempEntryRefusesCommit(UInkChecks c, string dir)
        {
            var old = Resource(dir, "original");
            var next = Resource(dir, "replacement");
            string main = Path.Combine(dir, "file.uink");
            UInkSaveService.SaveFull(Document(old.path), main, new[] { old });
            byte[] originalMain = File.ReadAllBytes(main), originalExtra = File.ReadAllBytes(main + ".extra");
            foreach (bool validCrc in new[] { false, true })
            {
                var entry = (path: validCrc ? next.path : "media/legacy.wav", source: next.source);
                void Corrupt(string step)
                {
                    if (step != "before-extra-verify") return;
                    string temp = Directory.EnumerateFiles(dir, "*.extra.tmp").Single();
                    if (validCrc)
                    {
                        // 合法 ZIP 中同名异内容仅能由 SHA-256 检出。
                        using var zip = ZipFile.Open(temp, ZipArchiveMode.Update);
                        zip.GetEntry(entry.path).Delete();
                        using var output = zip.CreateEntry(entry.path).Open();
                        output.WriteByte(0);
                    }
                    else
                    {
                        byte[] bytes = File.ReadAllBytes(temp);
                        int offset = bytes.AsSpan().IndexOf(File.ReadAllBytes(next.source).AsSpan());
                        if (offset < 0) throw new InvalidOperationException("missing stored payload");
                        bytes[offset] ^= 1;
                        File.WriteAllBytes(temp, bytes);
                    }
                }
                try
                {
                    UInkSaveService.SaveFull(Document(entry.path), main, new[] { entry }, Corrupt);
                    c.That(false, "corrupted temp archive committed");
                }
                catch (InvalidDataException) { }
                c.That(originalMain.SequenceEqual(File.ReadAllBytes(main)) &&
                    originalExtra.SequenceEqual(File.ReadAllBytes(main + ".extra")), "original generation preserved");
            }
        }

        private static void ContentHashRejectsChangedSource(UInkChecks c, string dir)
        {
            var oldResource = Resource(dir, "old");
            var newResource = Resource(dir, "new");
            string main = Path.Combine(dir, "file.uink");
            UInkSaveService.SaveFull(Document(oldResource.path), main, new[] { oldResource });
            byte[] oldMain = File.ReadAllBytes(main), oldExtra = File.ReadAllBytes(main + ".extra");
            File.WriteAllText(newResource.source, "RIFF0000WAVEchanged after hashing");
            try
            {
                UInkSaveService.SaveFull(Document(newResource.path), main, new[] { newResource });
                c.That(false, "wrong digest accepted");
            }
            catch (InvalidDataException ex) { c.That(ex.Message.Contains("SHA-256"), "digest-specific validation error"); }
            c.That(File.ReadAllBytes(main).SequenceEqual(oldMain) && File.ReadAllBytes(main + ".extra").SequenceEqual(oldExtra),
                "hash mismatch detected before either commit");
        }

        private static void DuplicateAndUnsafeArchiveEntries(UInkChecks c, string dir)
        {
            foreach (string path in new[] { "/abs", "d:rel", "https://host/r", "urn:item", "a\\b", "a//b", "a/.", "../a", "a\nb" })
                c.That(UInkExtraArchive.NormalizeEntryPath(path) == null, "reject " + path);
            string file = Path.Combine(dir, "entries.zip");
            using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
                foreach (string name in new[] { "é.wav", "e\u0301.wav", "../outside", "valid" })
                {
                    using var s = zip.CreateEntry(name).Open();
                    s.WriteByte(1);
                }
            using var archive = new UInkExtraArchive(file);
            string destination = Path.Combine(dir, "extracted");
            c.That(!archive.TryExtractEntry("é.wav", destination) && !File.Exists(destination), "NFC collisions unavailable");
            c.That(archive.TryExtractEntry("valid", destination), "bad entry isolated");
            byte[] png = { 137, 80, 78, 71, 13, 10, 26, 10 };
            c.That(UInkExtraArchive.IsMimeConsistent("image/png", png) && !UInkExtraArchive.IsMimeConsistent("image/jpeg", png), "signature mismatch");
        }

        private static void DeclaredAndActualEntrySize(UInkChecks c, string dir)
        {
            string file = Path.Combine(dir, "sizes.zip");
            using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
                foreach (string name in new[] { "bad", "good" })
                {
                    using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                    stream.Write(new byte[] { 1, 2, 3 });
                }
            // 保留三字节的真实内容，仅改第一个中央目录项的声明长度。
            byte[] bytes = File.ReadAllBytes(file);
            int header = bytes.AsSpan().IndexOf(new byte[] { 0x50, 0x4b, 1, 2 });
            foreach (uint declared in new[] { 2u, 4u, (uint)UInkExtraArchive.MaxSingleEntryBytes + 1 })
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(header + 24), declared);
                File.WriteAllBytes(file, bytes);
                using var zip = new UInkExtraArchive(file);
                c.Equal(declared <= UInkExtraArchive.MaxSingleEntryBytes, zip.Contains("bad"), "declared entry budget");
                string dest = Path.Combine(dir, "result");
                File.WriteAllText(dest, "previous");
                c.That(!zip.TryExtractEntry("bad", dest), "invalid size rejected");
                c.Equal("previous", File.ReadAllText(dest), "failed copy preserves destination");
                c.That(zip.TryExtractEntry("good", dest), "other entry survives");
            }

            // 实际内容和声明长度都跨过提取缓冲区，低报的长度仍在预算内。
            const uint declaredLargeSize = 81921;
            var large = new byte[163843];
            for (int i = 0; i < large.Length; i++) large[i] = (byte)(i & 0xff);
            string largeFile = Path.Combine(dir, "large-size.zip");
            using (var zip = ZipFile.Open(largeFile, ZipArchiveMode.Create))
            using (var stream = zip.CreateEntry("large", CompressionLevel.Optimal).Open())
                stream.Write(large);

            string largeDest = Path.Combine(dir, "large-result");
            using (var zip = new UInkExtraArchive(largeFile))
            {
                c.That(zip.TryExtractEntry("large", largeDest), "valid multi-buffer entry extracted");
                c.That(File.Exists(largeDest) && File.ReadAllBytes(largeDest).SequenceEqual(large), "valid multi-buffer content preserved");
            }

            byte[] largeZip = File.ReadAllBytes(largeFile);
            // 此测试生成普通单条目 ZIP，EOCD 无注释，中央目录偏移在末尾倒数 6 字节处。
            int largeDirectory = BinaryPrimitives.ReadInt32LittleEndian(largeZip.AsSpan(largeZip.Length - 6));
            BinaryPrimitives.WriteUInt32LittleEndian(largeZip.AsSpan(largeDirectory + 24), declaredLargeSize);
            File.WriteAllBytes(largeFile, largeZip);
            File.WriteAllText(largeDest, "previous");
            using var truncated = new UInkExtraArchive(largeFile);
            c.That(truncated.Contains("large"), "underdeclared entry is within metadata budget");
            c.That(!truncated.TryExtractEntry("large", largeDest), "large size mismatch rejected");
            c.Equal("previous", File.ReadAllText(largeDest), "large failed copy preserves destination");
        }

        private static void CentralDirectoryPreflight(UInkChecks c, string dir)
        {
            string file = Path.Combine(dir, "directory.zip");
            void Reject(byte[] bytes, string message)
            {
                File.WriteAllBytes(file, bytes);
                try { using var ignored = new UInkExtraArchive(file); c.That(false, "invalid central directory accepted"); }
                catch (InvalidDataException ex) { c.Equal(message, ex.Message, "preflight rejection"); }
            }

            const string limit = "EXTRA-7：中央目录条目数或大小超限";
            var end = new byte[22];
            BinaryPrimitives.WriteUInt32LittleEndian(end, 0x06054b50);
            BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(8), (ushort)(UInkExtraArchive.MaxEntries + 1));
            BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(10), (ushort)(UInkExtraArchive.MaxEntries + 1));
            Reject(end, limit);
            end.AsSpan(8, 4).Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(12), UInkExtraArchive.MaxCentralDirectoryBytes + 1);
            Reject(end, limit);

            // 用空 ZIP64 验证合法目录，同时覆盖 ZIP64 的条目数与目录大小字段。
            var zip64 = new byte[56 + 20 + 22];
            BinaryPrimitives.WriteUInt32LittleEndian(zip64, 0x06064b50);
            BinaryPrimitives.WriteUInt64LittleEndian(zip64.AsSpan(4), 44);
            BinaryPrimitives.WriteUInt16LittleEndian(zip64.AsSpan(12), 45);
            BinaryPrimitives.WriteUInt16LittleEndian(zip64.AsSpan(14), 45);
            BinaryPrimitives.WriteUInt32LittleEndian(zip64.AsSpan(56), 0x07064b50);
            BinaryPrimitives.WriteUInt32LittleEndian(zip64.AsSpan(72), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(zip64.AsSpan(76), 0x06054b50);
            zip64.AsSpan(84, 12).Fill(0xff);
            File.WriteAllBytes(file, zip64);
            using (var archive = new UInkExtraArchive(file)) c.Equal(0, archive.EntryCount, "valid empty ZIP64");
            BinaryPrimitives.WriteUInt64LittleEndian(zip64.AsSpan(24), UInkExtraArchive.MaxEntries + 1);
            BinaryPrimitives.WriteUInt64LittleEndian(zip64.AsSpan(32), UInkExtraArchive.MaxEntries + 1);
            Reject(zip64, limit);
            zip64.AsSpan(24, 16).Clear();
            BinaryPrimitives.WriteUInt64LittleEndian(zip64.AsSpan(40), UInkExtraArchive.MaxCentralDirectoryBytes + 1);
            Reject(zip64, limit);

            File.Delete(file);
            using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
                foreach (string name in new[] { "a", "b" })
                {
                    using var stream = zip.CreateEntry(name).Open();
                    stream.WriteByte(1);
                }
            byte[] undercount = File.ReadAllBytes(file);
            BinaryPrimitives.WriteUInt16LittleEndian(undercount.AsSpan(undercount.Length - 14), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(undercount.AsSpan(undercount.Length - 12), 1);
            Reject(undercount, "EXTRA-7：ZIP 中央目录无效");
        }

        private static void VerifiedMediaRestoreCache(UInkChecks c, string dir)
        {
            byte[] png = { 137, 80, 78, 71, 13, 10, 26, 10, 1 };
            byte[] secondPng = { 137, 80, 78, 71, 13, 10, 26, 10, 2 };
            string source = Path.Combine(dir, "first"), second = Path.Combine(dir, "second");
            File.WriteAllBytes(source, png);
            File.WriteAllBytes(second, secondPng);
            string file = Path.Combine(dir, "media.zip");
            UInkExtraArchive.WriteArchive(file, new[] { ("é/logo.png", source), ("other/logo.png", second) });
            string extract = Directory.CreateDirectory(Path.Combine(dir, "extract")).FullName;
            string cache = Directory.CreateDirectory(Path.Combine(dir, "cache")).FullName;
            string expected = Path.Combine(cache, Path.GetFileName(UInkExtraArchive.ContentHashPath(png, "png")));
            File.WriteAllText(expected, "stale bytes even under the expected cache name");
            using var archive = new UInkExtraArchive(file);
            var restore = new UInkMediaRestoreCache(archive, extract, cache);
            c.That(restore.GetVerifiedPath("é/logo.png", "image/jpeg") == null, "MIME mismatch");
            string cached = restore.GetVerifiedPath("é/logo.png", "image/png");
            c.Equal(expected, cached, "SHA-256 and canonical extension");
            c.Equal(cached, restore.GetVerifiedPath("é/logo.png", "IMAGE/PNG"), "normalized repeat reference");
            c.Equal(1, Directory.GetFiles(extract).Length, "entry extracted once, including the failed sniff");
            c.That(File.ReadAllBytes(cached).SequenceEqual(png), "decoder path holds the bytes that were sniffed");
            string distinct = restore.GetVerifiedPath("other/logo.png", "image/png");
            c.That(cached != distinct && File.ReadAllBytes(distinct).SequenceEqual(secondPng), "same basename, distinct bytes");
        }

        private static void StableFourLevelCanvasOrder(UInkChecks c)
        {
            var doc = Document(null);
            string[] ws = { UInkTestEncoder.HeaderGuid, UInkTestEncoder.WorkspaceGuid };
            string[] dev = { UInkTestEncoder.PageGuid(11), UInkTestEncoder.PageGuid(10) };
            doc.HeaderExtension = new UInkHeaderExtension
            {
                Workspaces = ws.Select(g => new UInkWorkspace { Guid = g }).ToList(),
                Devices = dev.Select(g => new UInkDevice { Guid = g, DisplayX = 0, DisplayY = 0, DisplayWidth = 100, DisplayHeight = 100 }).ToList()
            };
            UInkCanvasRecord Record(uint id, int workspace, uint page, int device, uint layer) => new()
            {
                Canvas = new UInkCanvas { PageGuid = UInkTestEncoder.PageGuid(id), WorkspaceGuid = ws[workspace],
                    PageIndex = page, PageNumber = page + 1, DeviceGuid = dev[device], LayerIndex = layer, LayerNumber = layer }
            };
            // 每对倒序的相邻排序键分别改变一层；ID 9 先于 ID 1 验证同键稳定性。
            doc.Canvases = new() { Record(4, 1, 0, 0, 0), Record(3, 0, 1, 0, 0), Record(2, 0, 0, 1, 0),
                Record(5, 0, 0, 0, 1), Record(9, 0, 0, 0, 0), Record(1, 0, 0, 0, 0) };
            using var stream = new MemoryStream();
            UInkWriter.Save(doc, stream);
            var read = UInkReader.Read(stream.ToArray());
            c.Equal(0, read.Diagnostics.Count, "valid sorted stream");
            var ids = read.Document.Canvases.Select(rec => rec.Canvas.PageGuid);
            c.That(ids.SequenceEqual(new uint[] { 9, 1, 5, 2, 3, 4 }.Select(UInkTestEncoder.PageGuid)), "four-level SAVE-3 stable order");
        }

        private static void StreamRejectsSharedClearGroup(UInkChecks c)
        {
            foreach (bool clearFirst in new[] { true, false })
            {
                var doc = Document(null);
                var clear = new UInkClear();
                var ink = new UInkInk { Points = new[] { new UInkPoint(1, 1, 1) } };
                var blocks = doc.Canvases.Single().Blocks;
                blocks.Add(clearFirst ? clear : ink);
                blocks.Add(clearFirst ? ink : clear);
                using var stream = new MemoryStream();
                try { UInkWriter.Save(doc, stream); c.That(false, "direct stream wrote shared Clear group"); }
                catch (InvalidDataException ex) { c.That(ex.Message.Contains("CLEAR-4"), "Clear group validation"); }
                c.Equal(0L, stream.Length, "invalid groups rejected before writing");
            }
        }

        private static void PublicFieldEncoding(UInkChecks c)
        {
            var doc = Document(null);
            var rec = doc.Canvases.Single();
            var color = new UInkColor { Fallback = 0x123456 };
            rec.Canvas.Background = new UInkBackground { Color = color, Pattern = 2 };
            rec.Canvas.PageState = 1; rec.Canvas.PageKind = 1; rec.Canvas.Binding = 1;
            var ink = new UInkInk
            {
                Color = color, InkType = 3, Nib = new UInkNib { Shape = 1, Aspect = 0.5f, Orientation = 1 },
                Points = new[] { new UInkPoint(2, 3, 5), new UInkPoint(-1, 4, 2) },
                StyleAnchors = new List<(int, UInkColor, float)> { (1, color, 0.25f) }
            };
            rec.Blocks.Add(ink);
            rec.Blocks.Add(new UInkInk { Points = ink.Points, Cap = 2 });
            rec.Blocks.Add(new UInkShape
            {
                UndoId = 1, ShapeType = 2,
                Geometry = new UInkRectGeometry { Width = 8, Height = 6, CornerRadiusX = 3, CornerRadiusY = 2 },
                Stroke = new UInkStroke { Width = 2, Color = color, LineCap = 1, LineJoin = 2 },
                Object = new UInkShapeObject { Id = UInkTestEncoder.HeaderGuid, Revision = ulong.MaxValue,
                    PartCount = 2, Preset = "fixture", Transform = new float[] { 1, 0, 0, 1, 5, 6 } }
            });
            rec.Blocks.Add(new UInkShape { UndoId = 1, ShapeType = 5, Geometry = new UInkCircleGeometry { Radius = 4 },
                Fill = new UInkFill { Color = color }, Object = new UInkShapeObject { Ref = UInkTestEncoder.HeaderGuid, PartIndex = 1 } });
            rec.Blocks.Add(new UInkMedia { UndoId = 2, Path = "media/a", MimeType = "image/png", Width = 20, Height = 30,
                Transform = new float[] { 0, 1, -1, 0, 4, 3 }, Crop = new UInkCrop { X = 1, Y = 2, Width = 3, Height = 4 }, Fit = 2 });
            rec.Blocks.Add(new UInkClear { UndoId = 3, Extra = new() { ["icc:test"] = "ok" } });
            using var ms = new MemoryStream();
            UInkWriter.Save(doc, ms);
            var bytes = ms.ToArray();
            UInkWireInspection.Read(bytes, c);
            var read = UInkReader.Read(bytes);
            c.Equal(0, read.Diagnostics.Count, "public fields encoded without fallback");
            var record = read.Document.Canvases.Single();
            var canvas = record.Canvas;
            c.That(canvas.PageState == 1 && canvas.Binding == 1 && canvas.PageKind == 1 &&
                canvas.Background.Pattern == 2 && canvas.Background.Color.Fallback == color.Fallback, "Canvas metadata");
            var blocks = record.Blocks;
            var a = (UInkInk)blocks[0];
            c.That(a.Nib.Shape == 1 && a.Nib.Aspect == 0.5f && a.Nib.Orientation == 1, "nib");
            c.That(a.StyleAnchors.Single().Index == 1 && a.StyleAnchors[0].Opacity == 0.25f, "style anchor");
            c.Equal<int?>(2, ((UInkInk)blocks[1]).Cap, "cap");
            var sh = (UInkShape)blocks[2];
            c.That(sh.Object.PartCount == 2 && sh.Object.Revision == ulong.MaxValue && sh.Object.Preset == "fixture", "object head");
            c.Floats(new float[] { 1, 0, 0, 1, 5, 6 }, sh.Object.Transform, "object transform");
            var part = ((UInkShape)blocks[3]).Object;
            c.That(part.Ref == sh.Object.Id && part.PartIndex == 1, "object part");
            c.That(sh.Stroke.LineCap == 1 && sh.Stroke.LineJoin == 2 &&
                sh.Geometry is UInkRectGeometry { CornerRadiusX: 3, CornerRadiusY: 2 }, "rectangle and stroke");
            var media = (UInkMedia)blocks[4];
            c.That(media.Fit == 2 && media.Crop.X == 1 && media.Crop.Y == 2 && media.Crop.Width == 3 && media.Crop.Height == 4, "crop");
            c.Equal("ok", ((UInkClear)blocks[5]).Extra["icc:test"], "Clear extra");
        }

        private static void FirstSaveFailurePublishesVerifiedPair(UInkChecks c, string dir)
        {
            var resource = Resource(dir, "resource");
            string main = Path.Combine(dir, "first.uink");
            var original = new IOException("simulated first main install failure");
            Action<string> fault = step =>
            {
                if (step == "after-extra-replace") throw original;
            };
            try
            {
                UInkSaveService.SaveFull(Document(resource.path), main, new[] { resource }, fault);
                c.That(false, "fault was not surfaced");
            }
            catch (IOException ex) { c.That(ReferenceEquals(original, ex), "first-save fault is propagated"); }

            var media = (UInkMedia)UInkReader.Read(main).Document.Canvases.Single().Blocks.Single();
            using var archive = new UInkExtraArchive(main + ".extra");
            c.That(media.Path == resource.path && archive.Contains(media.Path), "first save recovers a verified pair");
        }

        private static void CanonicalOrderAndUndo(UInkChecks c)
        {
            var doc = Document(null);
            var later = doc.Canvases[0];
            later.Canvas.PageIndex = 1;
            later.Blocks.Add(new UInkClear { ContentId = 8 });
            var earlier = Document(null).Canvases[0];
            earlier.Canvas.PageGuid = UInkTestEncoder.PageGuid(1);
            doc.Canvases.Add(earlier);
            using var ms = new MemoryStream();
            UInkWriter.Save(doc, ms);
            var result = UInkReader.Read(ms.ToArray());
            c.Equal(0, result.Diagnostics.Count, "canonical stream");
            c.Equal(2u, result.Document.Header.PageNum, "distinct pages");
            c.Equal(1u, result.Document.Header.DeviceNum, "implicit device");
            c.Equal(1u, result.Document.Header.WorkspaceNum, "implicit workspace");
            c.Equal(earlier.Canvas.PageGuid, result.Document.Canvases[0].Canvas.PageGuid, "SAVE-3 order");
            c.Equal(0u, result.Document.Canvases[1].Blocks.Single().ContentId, "renumber Clear");
            later.Blocks.Add(new UInkClear { UndoId = 3 });
            later.Blocks.Add(new UInkClear { UndoId = 2 });
            try { UInkWriter.Save(doc, ms); c.That(false, "decreasing undo accepted"); }
            catch (InvalidDataException) { }
        }
    }
}
