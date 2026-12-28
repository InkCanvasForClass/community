using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// Cross-process lock for update preparation and handoff. The lock file is
    /// released by Windows even when an updater process exits unexpectedly.
    /// </summary>
    internal sealed class UpdateInstallGate : IDisposable
    {
        private const string LockFileName = "update-install.lock";
        private FileStream _stream;

        private UpdateInstallGate(FileStream stream)
        {
            _stream = stream;
        }

        internal static UpdateInstallGate TryAcquire(string dataRoot, TimeSpan timeout)
        {
            if (string.IsNullOrWhiteSpace(dataRoot))
                return null;

            string lockPath;
            try
            {
                string updateDirectory = AppPaths.GetUpdateDirectory(dataRoot);
                Directory.CreateDirectory(updateDirectory);
                lockPath = Path.Combine(updateDirectory, LockFileName);
            }
            catch
            {
                return null;
            }

            var stopwatch = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    var stream = new FileStream(
                        lockPath,
                        FileMode.OpenOrCreate,
                        FileAccess.ReadWrite,
                        FileShare.None,
                        4096,
                        FileOptions.None);
                    try
                    {
                        stream.SetLength(0);
                        using var writer = new StreamWriter(
                            stream,
                            new UTF8Encoding(false),
                            4096,
                            leaveOpen: true);
                        writer.Write($"pid={Environment.ProcessId}\nstarted={DateTime.UtcNow:O}\n");
                    }
                    catch
                    {
                    }
                    return new UpdateInstallGate(stream);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    if (stopwatch.Elapsed >= timeout)
                        return null;
                    Thread.Sleep(100);
                }
                catch
                {
                    return null;
                }
            }
        }

        public void Dispose()
        {
            FileStream stream = Interlocked.Exchange(ref _stream, null);
            if (stream == null) return;
            try
            {
                stream.Dispose();
            }
            catch
            {
            }
        }
    }
}
