using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Ink_Canvas.Helpers
{
    internal sealed class InstallationPathCheckResult
    {
        public string RootPath { get; init; }
        public bool IsKnownTransferPath { get; init; }
        public string MatchedTransferPathSegment { get; init; }
        public ControlledFolderAccessState ControlledFolderAccess { get; init; }
        public bool IsUnderCfaProtectedKnownFolder { get; init; }
        public string MatchedProtectedFolder { get; init; }
        public bool? AclAllowsWrite { get; init; }
        public bool WriteProbeSucceeded { get; init; }
        public bool IsReparsePointPath { get; init; }
        public bool IsNetworkPath { get; init; }
        public string CheckError { get; init; }

        public bool NeedsStartupAcknowledgement =>
            IsKnownTransferPath
            || (ControlledFolderAccess == ControlledFolderAccessState.Enabled
                && IsUnderCfaProtectedKnownFolder
                && !WriteProbeSucceeded);

        public bool HasWarning =>
            NeedsStartupAcknowledgement
            || AclAllowsWrite == false
            || !WriteProbeSucceeded
            || IsReparsePointPath
            || IsNetworkPath
            || ControlledFolderAccess is ControlledFolderAccessState.Enabled
                or ControlledFolderAccessState.AuditOnly;

        public string Describe()
        {
            return $"root={RootPath} "
                + $"knownTransfer={IsKnownTransferPath}({MatchedTransferPathSegment ?? "-"}) "
                + $"cfa={ControlledFolderAccess} "
                + $"protectedKnownFolder={IsUnderCfaProtectedKnownFolder}({MatchedProtectedFolder ?? "-"}) "
                + $"aclWrite={FormatNullable(AclAllowsWrite)} "
                + $"probeWrite={WriteProbeSucceeded} "
                + $"reparse={IsReparsePointPath} "
                + $"network={IsNetworkPath}"
                + (string.IsNullOrWhiteSpace(CheckError) ? "" : $" error={CheckError}");
        }

        private static string FormatNullable(bool? value)
            => value.HasValue ? (value.Value ? "allow" : "deny") : "unknown";
    }

    internal enum ControlledFolderAccessState
    {
        Disabled,
        Enabled,
        AuditOnly,
        Unknown
    }

    internal static class InstallationPathGuard
    {
        private static readonly string[] KnownTransferPathSegments =
        {
            "FileRecv",
            "TencentFiles",
            "Tencent Files",
            "WeChatFiles",
            "WeChat Files",
            "xwechat_files"
        };

        internal static InstallationPathCheckResult Check(string rootPath)
        {
            string normalizedRoot;
            try
            {
                normalizedRoot = Path.GetFullPath(rootPath)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                normalizedRoot = rootPath ?? "";
            }

            string matchedTransferSegment = FindKnownTransferSegment(normalizedRoot);
            var cfaState = ReadControlledFolderAccessState();
            string matchedProtectedFolder = FindProtectedKnownFolder(normalizedRoot);

            bool? aclAllowsWrite = null;
            bool writeProbeSucceeded = false;
            bool isReparse = false;
            bool isNetwork = false;
            string error = null;

            try
            {
                var directory = new DirectoryInfo(normalizedRoot);
                isNetwork = IsNetworkPath(normalizedRoot);
                isReparse = ContainsReparsePoint(directory);
                aclAllowsWrite = AclAllowsDirectoryWrite(directory);
                writeProbeSucceeded = TryWriteProbe(normalizedRoot);
            }
            catch (Exception ex)
            {
                error = $"{ex.GetType().Name}: {ex.Message}";
            }

            return new InstallationPathCheckResult
            {
                RootPath = normalizedRoot,
                IsKnownTransferPath = matchedTransferSegment != null,
                MatchedTransferPathSegment = matchedTransferSegment,
                ControlledFolderAccess = cfaState,
                IsUnderCfaProtectedKnownFolder = matchedProtectedFolder != null,
                MatchedProtectedFolder = matchedProtectedFolder,
                AclAllowsWrite = aclAllowsWrite,
                WriteProbeSucceeded = writeProbeSucceeded,
                IsReparsePointPath = isReparse,
                IsNetworkPath = isNetwork,
                CheckError = error
            };
        }

        internal static string FindKnownTransferSegment(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;

            string[] segments = path
                .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
                .Split(new[] { Path.DirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);

            foreach (string segment in segments)
            {
                foreach (string candidate in KnownTransferPathSegments)
                {
                    if (string.Equals(segment, candidate, StringComparison.OrdinalIgnoreCase))
                        return segment;
                }
            }

            return null;
        }

        private static ControlledFolderAccessState ReadControlledFolderAccessState()
        {
            const string policyPath =
                @"SOFTWARE\Policies\Microsoft\Windows Defender\Windows Defender Exploit Guard\Controlled Folder Access";
            const string settingsPath =
                @"SOFTWARE\Microsoft\Windows Defender\Windows Defender Exploit Guard\Controlled Folder Access";

            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                int? value = ReadDword(baseKey, policyPath, "EnableControlledFolderAccess")
                    ?? ReadDword(baseKey, settingsPath, "EnableControlledFolderAccess");

                return value switch
                {
                    0 => ControlledFolderAccessState.Disabled,
                    1 => ControlledFolderAccessState.Enabled,
                    2 => ControlledFolderAccessState.AuditOnly,
                    _ => ControlledFolderAccessState.Unknown
                };
            }
            catch
            {
                return ControlledFolderAccessState.Unknown;
            }
        }

        private static int? ReadDword(RegistryKey baseKey, string path, string name)
        {
            try
            {
                using var key = baseKey.OpenSubKey(path);
                return key?.GetValue(name) is int value ? value : null;
            }
            catch
            {
                return null;
            }
        }

        private static string FindProtectedKnownFolder(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;

            var folders = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
                Environment.GetFolderPath(Environment.SpecialFolder.Favorites)
            };

            foreach (string folder in folders.Where(folder => !string.IsNullOrWhiteSpace(folder)))
            {
                string fullFolder = Path.GetFullPath(folder)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (path.Equals(fullFolder, StringComparison.OrdinalIgnoreCase)
                    || path.StartsWith(fullFolder + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return fullFolder;
                }
            }

            return null;
        }

        private static bool? AclAllowsDirectoryWrite(DirectoryInfo directory)
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
                var sids = new HashSet<SecurityIdentifier>();
                if (identity.User != null) sids.Add(identity.User);
                if (identity.Groups != null)
                {
                    foreach (IdentityReference group in identity.Groups)
                    {
                        if (group is SecurityIdentifier sid) sids.Add(sid);
                    }
                }

                DirectorySecurity security = directory.GetAccessControl();
                bool allowed = false;
                bool denied = false;
                foreach (FileSystemAccessRule rule in security.GetAccessRules(
                    includeExplicit: true, includeInherited: true,
                    targetType: typeof(SecurityIdentifier)))
                {
                    if (!sids.Contains((SecurityIdentifier)rule.IdentityReference)
                        || !IncludesDirectoryWrite(rule.FileSystemRights))
                    {
                        continue;
                    }

                    if (rule.AccessControlType == AccessControlType.Deny)
                        denied = true;
                    else if (rule.AccessControlType == AccessControlType.Allow)
                        allowed = true;
                }

                if (denied) return false;
                if (allowed) return true;
                return null;
            }
            catch
            {
                return null;
            }
        }

        private static bool IncludesDirectoryWrite(FileSystemRights rights)
        {
            const FileSystemRights writeBits =
                FileSystemRights.WriteData
                | FileSystemRights.AppendData
                | FileSystemRights.WriteExtendedAttributes
                | FileSystemRights.DeleteSubdirectoriesAndFiles;

            return (rights & writeBits) != 0
                || rights.HasFlag(FileSystemRights.FullControl)
                || rights.HasFlag(FileSystemRights.Modify);
        }

        private static bool TryWriteProbe(string directoryPath)
        {
            string probePath = Path.Combine(directoryPath,
                $".icc-write-probe-{Guid.NewGuid():N}.tmp");
            try
            {
                using (new FileStream(probePath, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 1, FileOptions.DeleteOnClose))
                {
                }

                return true;
            }
            catch
            {
                try
                {
                    if (File.Exists(probePath)) File.Delete(probePath);
                }
                catch
                {
                }

                return false;
            }
        }

        private static bool IsNetworkPath(string path)
        {
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return true;

            try
            {
                string root = Path.GetPathRoot(path);
                return !string.IsNullOrWhiteSpace(root)
                    && new DriveInfo(root).DriveType == DriveType.Network;
            }
            catch
            {
                return false;
            }
        }

        private static bool ContainsReparsePoint(DirectoryInfo directory)
        {
            try
            {
                for (DirectoryInfo current = directory;
                     current != null;
                     current = current.Parent)
                {
                    if ((current.Attributes & FileAttributes.ReparsePoint) != 0)
                        return true;
                }
            }
            catch
            {
            }

            return false;
        }
    }
}
