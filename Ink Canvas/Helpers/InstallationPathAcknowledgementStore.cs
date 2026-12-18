using System;
using System.IO;

namespace Ink_Canvas.Helpers
{
    internal static class InstallationPathAcknowledgementStore
    {
        private const string AppFolderName = "InkCanvasForClass";
        private const string FileName = "StartupPathAcknowledgements.txt";

        internal static bool IsAcknowledged(string path)
            => IsAcknowledged(path, GetStoragePath());

        internal static void Acknowledge(string path)
            => Acknowledge(path, GetStoragePath());

        internal static string GetStoragePath()
        {
            string baseDirectory = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(baseDirectory, AppFolderName, FileName);
        }

        internal static bool IsAcknowledged(string path, string storagePath)
        {
            string normalized = NormalizePath(path);
            if (normalized.Length == 0 || string.IsNullOrWhiteSpace(storagePath)
                || !File.Exists(storagePath))
            {
                return false;
            }

            try
            {
                foreach (string line in File.ReadLines(storagePath))
                {
                    if (string.Equals(NormalizePath(line), normalized,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch
            {
            }

            return false;
        }

        internal static void Acknowledge(string path, string storagePath)
        {
            string normalized = NormalizePath(path);
            if (normalized.Length == 0 || string.IsNullOrWhiteSpace(storagePath)
                || IsAcknowledged(normalized, storagePath))
            {
                return;
            }

            try
            {
                string directory = Path.GetDirectoryName(storagePath);
                if (!string.IsNullOrWhiteSpace(directory))
                    Directory.CreateDirectory(directory);
                File.AppendAllLines(storagePath, new[] { normalized });
            }
            catch
            {
            }
        }

        private static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";

            try
            {
                return Path.GetFullPath(path.Trim())
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return path.Trim()
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
        }
    }
}
