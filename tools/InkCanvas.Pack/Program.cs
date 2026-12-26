using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace InkCanvas.Pack
{
    internal static class Program
    {
        private const string PrefixedAppDirectory = "app-";
        private const string LauncherFileName = "InkCanvasForClass.exe";
        private const string DataDirectoryName = "data";
        private const string UpdateDirectoryName = "Update";
        private const string BootstrapRelativePath = "runtimes/_icc_bootstrap";
        private const string RuntimeListFileName = "legacy-runtime-files.txt";
        private const string PackageVersionFileName = "package-version.txt";

        private static int Main(string[] args)
        {
            try
            {
                if (args.Length > 0 &&
                    string.Equals(args[0], "merge-manifests", StringComparison.OrdinalIgnoreCase))
                {
                    return MergeManifests(args.Skip(1).ToArray());
                }

                var options = ParseOptions(args);
                string source = Path.GetFullPath(RequireOption(options, "source"));
                string version = NormalizeVersion(RequireOption(options, "version"));
                if (!Directory.Exists(source))
                    throw new DirectoryNotFoundException($"Release source directory not found: {source}");

                string archiveLayout = options.TryGetValue("archive-layout", out string configuredLayout)
                    ? configuredLayout.Trim().ToLowerInvariant()
                    : "direct";
                if (archiveLayout != "direct" && archiveLayout != "legacy")
                    throw new ArgumentException("--archive-layout must be direct or legacy");

                string launcher = NormalizeRelative(
                    options.TryGetValue("launcher", out string configuredLauncher)
                        ? configuredLauncher
                        : LauncherFileName);
                string entryPoint = NormalizeRelative(
                    options.TryGetValue("entry-point", out string configuredEntryPoint)
                        ? configuredEntryPoint
                        : $"{PrefixedAppDirectory}{version}/{LauncherFileName}");

                string runtimeFilesContent = PrepareSource(source, version);
                if (options.ContainsKey("prepare-only"))
                {
                    Console.WriteLine($"Prepared direct layout metadata in: {source}");
                    return 0;
                }

                string archivePath = Path.GetFullPath(RequireOption(options, "archive"));
                string manifestPath = Path.GetFullPath(RequireOption(options, "manifest"));
                string branch = RequireOption(options, "branch");
                string architecture = RequireOption(options, "architecture");
                string runtime = RequireOption(options, "runtime");

                ValidateDirectSource(source, version, launcher, entryPoint);
                var archiveEntries = BuildArchiveEntryList(source, version, runtimeFilesContent, archiveLayout);
                CreateArchive(archivePath, archiveEntries);
                var offsets = ReadArchiveEntries(archivePath);

                var manifestFiles = new List<ManifestFile>();
                foreach (var archiveEntry in archiveEntries)
                {
                    string finalPath = MapFinalPath(archiveEntry.ArchivePath, version, archiveLayout);
                    if (finalPath == null) continue;
                    if (!offsets.TryGetValue(archiveEntry.ArchivePath, out var zipEntry))
                        throw new InvalidDataException($"Archive entry missing after compression: {archiveEntry.ArchivePath}");

                    manifestFiles.Add(new ManifestFile
                    {
                        Path = finalPath,
                        ArchivePath = archiveEntry.ArchivePath,
                        Size = archiveEntry.Data.Length,
                        Sha256 = ComputeSha256(archiveEntry.Data),
                        CompressedSize = zipEntry.CompressedSize,
                        CompressionMethod = zipEntry.CompressionMethod,
                        DataOffset = zipEntry.DataOffset,
                        Crc32 = zipEntry.Crc32
                    });
                }

                string packageSha256 = ComputeSha256(archivePath);
                var manifest = new
                {
                    schemaVersion = 1,
                    version,
                    branch,
                    architecture,
                    runtime,
                    packageName = Path.GetFileName(archivePath),
                    packageSha256,
                    entryPoint,
                    launcher,
                    files = manifestFiles
                };

                Directory.CreateDirectory(Path.GetDirectoryName(manifestPath) ?? ".");
                string json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });
                File.WriteAllText(manifestPath, json + Environment.NewLine, new UTF8Encoding(false));
                Console.WriteLine(
                    $"Packed {manifestFiles.Count} manifest files ({archiveEntries.Count} archive entries, {archiveLayout} layout): {archivePath}");
                Console.WriteLine($"Manifest: {manifestPath} (package SHA256 {packageSha256})");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.ToString());
                return 1;
            }
        }

        private static int MergeManifests(string[] args)
        {
            try
            {
                var options = ParseOptions(args);
                string sourceDirectory = Path.GetFullPath(RequireOption(options, "source"));
                string outputPath = Path.GetFullPath(RequireOption(options, "output"));
                string version = NormalizeVersion(RequireOption(options, "version"));
                if (!Directory.Exists(sourceDirectory))
                    throw new DirectoryNotFoundException($"Manifest source directory not found: {sourceDirectory}");

                var packages = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
                foreach (string manifestPath in Directory
                             .GetFiles(sourceDirectory, "*.json", SearchOption.AllDirectories)
                             .OrderBy(path => NormalizeRelative(Path.GetRelativePath(sourceDirectory, path)), StringComparer.OrdinalIgnoreCase))
                {
                    JsonNode parsed;
                    try
                    {
                        parsed = JsonNode.Parse(File.ReadAllText(manifestPath, Encoding.UTF8));
                    }
                    catch (JsonException ex)
                    {
                        throw new InvalidDataException($"Invalid manifest JSON: {manifestPath}", ex);
                    }

                    if (parsed is not JsonObject root)
                        throw new InvalidDataException($"Manifest root must be an object: {manifestPath}");

                    int schemaVersion = root["schemaVersion"]?.GetValue<int>() ?? 0;
                    if (schemaVersion == 1)
                    {
                        AddManifestPackage(root, version, packages);
                    }
                    else if (schemaVersion == 2)
                    {
                        if (root["packages"] is not JsonArray existingPackages)
                            throw new InvalidDataException($"Unified manifest has no packages array: {manifestPath}");
                        foreach (JsonNode packageNode in existingPackages)
                        {
                            if (packageNode is not JsonObject package)
                                throw new InvalidDataException($"Unified manifest contains a non-object package: {manifestPath}");
                            AddManifestPackage(package, version, packages);
                        }
                    }
                    else
                    {
                        throw new InvalidDataException($"Unsupported manifest schemaVersion {schemaVersion}: {manifestPath}");
                    }
                }

                if (packages.Count == 0)
                    throw new InvalidDataException($"No package manifests found in: {sourceDirectory}");

                var orderedPackages = packages.Values
                    .OrderBy(package => package["branch"]?.GetValue<string>() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(package => ArchitectureSortRank(package["architecture"]?.GetValue<string>()))
                    .ThenBy(package => package["runtime"]?.GetValue<string>() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(package => package["packageName"]?.GetValue<string>() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var packagesArray = new JsonArray();
                foreach (JsonObject package in orderedPackages)
                {
                    packagesArray.Add(JsonNode.Parse(package.ToJsonString()));
                }

                var unifiedManifest = new JsonObject
                {
                    ["schemaVersion"] = 2,
                    ["version"] = version,
                    ["packages"] = packagesArray
                };

                Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? ".");
                string json = unifiedManifest.ToJsonString(new JsonSerializerOptions
                {
                    WriteIndented = true
                });
                File.WriteAllText(outputPath, json + Environment.NewLine, new UTF8Encoding(false));
                Console.WriteLine($"Merged {orderedPackages.Count} packages into unified manifest: {outputPath}");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.ToString());
                return 1;
            }
        }

        private static void AddManifestPackage(
            JsonObject package,
            string expectedVersion,
            Dictionary<string, JsonObject> packages)
        {
            string packageVersion = package["version"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(packageVersion) &&
                !string.Equals(NormalizeVersion(packageVersion), expectedVersion, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Package manifest version {packageVersion} does not match unified version {expectedVersion}");
            }

            string branch = package["branch"]?.GetValue<string>()?.Trim();
            string architecture = package["architecture"]?.GetValue<string>()?.Trim().ToLowerInvariant();
            string runtime = package["runtime"]?.GetValue<string>()?.Trim().ToLowerInvariant();
            string packageName = package["packageName"]?.GetValue<string>()?.Trim();
            if (string.IsNullOrWhiteSpace(branch) ||
                string.IsNullOrWhiteSpace(architecture) ||
                string.IsNullOrWhiteSpace(runtime) ||
                string.IsNullOrWhiteSpace(packageName))
            {
                throw new InvalidDataException("Package manifest is missing branch/architecture/runtime/packageName");
            }

            if (package["files"] is not JsonArray files || files.Count == 0)
                throw new InvalidDataException($"Package manifest has no files: {packageName}");

            var normalizedPackage = (JsonObject)JsonNode.Parse(package.ToJsonString());
            normalizedPackage["schemaVersion"] = 1;
            normalizedPackage["version"] = expectedVersion;
            normalizedPackage["branch"] = branch;
            normalizedPackage["architecture"] = architecture;
            normalizedPackage["runtime"] = runtime;
            normalizedPackage["packageName"] = packageName;
            string key = $"{branch}\n{architecture}\n{runtime}\n{packageName}";
            packages[key] = normalizedPackage;
        }

        private static int ArchitectureSortRank(string architecture)
        {
            return (architecture ?? string.Empty).ToLowerInvariant() switch
            {
                "x64" => 0,
                "x86" => 1,
                "arm64" => 2,
                _ => 99
            };
        }

        private static string PrepareSource(string source, string version)
        {
            string appDirectory = Path.Combine(source, PrefixedAppDirectory + version);
            if (!Directory.Exists(appDirectory))
                throw new DirectoryNotFoundException($"Direct app directory not found: {appDirectory}");

            var relativeFiles = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string file in Directory.GetFiles(appDirectory, "*", SearchOption.AllDirectories))
            {
                string relative = NormalizeRelative(Path.GetRelativePath(appDirectory, file));
                if (!string.Equals(relative, LauncherFileName, StringComparison.OrdinalIgnoreCase))
                    relativeFiles.Add(relative);
            }

            string updateDirectory = Path.Combine(source, DataDirectoryName, UpdateDirectoryName);
            Directory.CreateDirectory(updateDirectory);
            File.WriteAllLines(
                Path.Combine(updateDirectory, RuntimeListFileName),
                relativeFiles,
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(updateDirectory, PackageVersionFileName),
                version,
                new UTF8Encoding(false));
            return string.Join("\n", relativeFiles) + (relativeFiles.Count > 0 ? "\n" : "");
        }

        private static void ValidateDirectSource(
            string source,
            string version,
            string launcher,
            string entryPoint)
        {
            string launcherPath = Path.Combine(source, launcher.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(launcherPath))
                throw new FileNotFoundException($"Launcher not found in release source: {launcherPath}");

            string expectedEntry = $"{PrefixedAppDirectory}{version}/{LauncherFileName}";
            if (!string.Equals(entryPoint, expectedEntry, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Entry point must be {expectedEntry}, got {entryPoint}");
            string entryPath = Path.Combine(source, entryPoint.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(entryPath))
                throw new FileNotFoundException($"App entry point not found in release source: {entryPath}");

            string bootstrapPath = Path.Combine(
                source,
                BootstrapRelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (Directory.Exists(bootstrapPath))
                throw new InvalidDataException(
                    "Release source must use the direct launcher + app-<version> layout; bootstrap belongs only inside legacy archive layout.");
        }

        private static List<ArchiveSourceEntry> BuildArchiveEntryList(
            string source,
            string version,
            string runtimeFilesContent,
            string archiveLayout)
        {
            var entries = new List<ArchiveSourceEntry>();
            foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories)
                         .OrderBy(path => NormalizeRelative(Path.GetRelativePath(source, path)), StringComparer.Ordinal))
            {
                string relative = NormalizeRelative(Path.GetRelativePath(source, file));
                string archivePath;
                if (archiveLayout == "direct")
                {
                    archivePath = relative;
                }
                else
                {
                    if (relative.StartsWith(DataDirectoryName + "/", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (relative.StartsWith(PrefixedAppDirectory + version + "/", StringComparison.OrdinalIgnoreCase))
                    {
                        archivePath = BootstrapRelativePath + "/" + relative;
                    }
                    else if (string.Equals(relative, LauncherFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        archivePath = LauncherFileName;
                    }
                    else
                    {
                        throw new InvalidDataException(
                            $"Direct source contains an unsupported root file for legacy layout: {relative}");
                    }
                }

                entries.Add(new ArchiveSourceEntry
                {
                    ArchivePath = archivePath,
                    Data = File.ReadAllBytes(file)
                });
            }

            if (archiveLayout == "legacy")
            {
                entries.Add(new ArchiveSourceEntry
                {
                    ArchivePath = BootstrapRelativePath + "/runtime-files.txt",
                    Data = new UTF8Encoding(false).GetBytes(runtimeFilesContent)
                });
            }

            return entries
                .OrderBy(entry => entry.ArchivePath, StringComparer.Ordinal)
                .ToList();
        }

        private static void CreateArchive(string archivePath, List<ArchiveSourceEntry> entries)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(archivePath) ?? ".");
            if (File.Exists(archivePath)) File.Delete(archivePath);
            using var archiveStream = new FileStream(
                archivePath,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None);
            using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Create);
            foreach (var sourceEntry in entries)
            {
                var entry = archive.CreateEntry(sourceEntry.ArchivePath, CompressionLevel.Optimal);
                entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using Stream output = entry.Open();
                output.Write(sourceEntry.Data, 0, sourceEntry.Data.Length);
            }
        }

        private static string MapFinalPath(string archivePath, string version, string archiveLayout)
        {
            if (string.Equals(archivePath, LauncherFileName, StringComparison.OrdinalIgnoreCase))
                return LauncherFileName;

            if (archiveLayout == "direct")
            {
                return archivePath.StartsWith(PrefixedAppDirectory + version + "/", StringComparison.OrdinalIgnoreCase)
                    ? archivePath
                    : null;
            }

            string prefix = BootstrapRelativePath + "/";
            if (!archivePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return null;
            string finalPath = archivePath.Substring(prefix.Length);
            if (string.Equals(finalPath, "runtime-files.txt", StringComparison.OrdinalIgnoreCase))
                return null;
            if (!finalPath.StartsWith(PrefixedAppDirectory + version + "/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    $"Bootstrap payload is not under app-{version}/: {archivePath}");
            return finalPath;
        }

        private static Dictionary<string, ArchiveEntryInfo> ReadArchiveEntries(string archivePath)
        {
            using var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

            if (stream.Length < 22) throw new InvalidDataException("ZIP file is too short");
            int searchLength = (int)Math.Min(stream.Length, 65557);
            stream.Position = stream.Length - searchLength;
            byte[] tail = reader.ReadBytes(searchLength);
            int eocdInTail = -1;
            for (int i = tail.Length - 22; i >= 0; i--)
            {
                if (tail[i] == 0x50 && tail[i + 1] == 0x4b &&
                    tail[i + 2] == 0x05 && tail[i + 3] == 0x06)
                {
                    eocdInTail = i;
                    break;
                }
            }
            if (eocdInTail < 0) throw new InvalidDataException("ZIP end-of-central-directory not found");

            long eocdOffset = stream.Length - searchLength + eocdInTail;
            stream.Position = eocdOffset + 10;
            uint entryCount = reader.ReadUInt16();
            uint centralSize = reader.ReadUInt32();
            uint centralOffset = reader.ReadUInt32();
            if (entryCount == ushort.MaxValue || centralOffset == uint.MaxValue || centralSize == uint.MaxValue)
                ReadZip64DirectoryInfo(stream, reader, eocdOffset, out entryCount, out centralOffset);

            stream.Position = centralOffset;
            var entries = new Dictionary<string, ArchiveEntryInfo>(StringComparer.Ordinal);
            for (uint i = 0; i < entryCount; i++)
            {
                if (reader.ReadUInt32() != 0x02014b50)
                    throw new InvalidDataException("Invalid ZIP central directory signature");

                byte[] fixedHeader = reader.ReadBytes(42);
                if (fixedHeader.Length != 42)
                    throw new EndOfStreamException("Unexpected end of ZIP central directory");

                ushort method = BitConverter.ToUInt16(fixedHeader, 6);
                uint crc = BitConverter.ToUInt32(fixedHeader, 12);
                uint compressedSize = BitConverter.ToUInt32(fixedHeader, 16);
                uint uncompressedSize = BitConverter.ToUInt32(fixedHeader, 20);
                ushort nameLength = BitConverter.ToUInt16(fixedHeader, 24);
                ushort extraLength = BitConverter.ToUInt16(fixedHeader, 26);
                ushort commentLength = BitConverter.ToUInt16(fixedHeader, 28);
                uint localHeaderOffset = BitConverter.ToUInt32(fixedHeader, 38);

                byte[] nameBytes = reader.ReadBytes(nameLength);
                byte[] extra = reader.ReadBytes(extraLength);
                if (commentLength > 0) reader.ReadBytes(commentLength);
                if (extraLength > 0 && (compressedSize == uint.MaxValue ||
                                        uncompressedSize == uint.MaxValue ||
                                        localHeaderOffset == uint.MaxValue))
                {
                    ReadZip64EntryValues(extra, ref uncompressedSize, ref compressedSize, ref localHeaderOffset);
                }

                string name = Encoding.UTF8.GetString(nameBytes).Replace('\\', '/');
                long savedPosition = stream.Position;
                stream.Position = localHeaderOffset;
                if (reader.ReadUInt32() != 0x04034b50)
                    throw new InvalidDataException($"Invalid local ZIP header: {name}");
                byte[] localHeader = reader.ReadBytes(26);
                if (localHeader.Length != 26)
                    throw new EndOfStreamException($"Unexpected end of local ZIP header: {name}");
                ushort localNameLength = BitConverter.ToUInt16(localHeader, 22);
                ushort localExtraLength = BitConverter.ToUInt16(localHeader, 24);
                long dataOffset = localHeaderOffset + 30L + localNameLength + localExtraLength;
                stream.Position = savedPosition;

                entries.Add(name, new ArchiveEntryInfo
                {
                    CompressionMethod = method,
                    Crc32 = crc,
                    CompressedSize = compressedSize,
                    DataOffset = dataOffset
                });
            }
            return entries;
        }

        private static void ReadZip64DirectoryInfo(
            Stream stream,
            BinaryReader reader,
            long eocdOffset,
            out uint entryCount,
            out uint centralOffset)
        {
            stream.Position = eocdOffset - 20;
            if (reader.ReadUInt32() != 0x07064b50)
                throw new InvalidDataException("Invalid ZIP64 locator");
            reader.ReadUInt32();
            ulong zip64EocdOffset = reader.ReadUInt64();
            reader.ReadUInt32();

            stream.Position = checked((long)zip64EocdOffset);
            if (reader.ReadUInt32() != 0x06064b50)
                throw new InvalidDataException("Invalid ZIP64 end-of-central-directory");
            reader.ReadUInt64();
            reader.ReadUInt16();
            reader.ReadUInt16();
            reader.ReadUInt32();
            reader.ReadUInt32();
            ulong count = reader.ReadUInt64();
            reader.ReadUInt64();
            ulong offset = reader.ReadUInt64();
            entryCount = checked((uint)count);
            centralOffset = checked((uint)offset);
        }

        private static void ReadZip64EntryValues(
            byte[] extra,
            ref uint uncompressedSize,
            ref uint compressedSize,
            ref uint localHeaderOffset)
        {
            int position = 0;
            while (position + 4 <= extra.Length)
            {
                ushort id = BitConverter.ToUInt16(extra, position);
                ushort size = BitConverter.ToUInt16(extra, position + 2);
                position += 4;
                if (position + size > extra.Length)
                    throw new InvalidDataException("Malformed ZIP extra field");
                if (id == 0x0001)
                {
                    int valuePosition = position;
                    if (uncompressedSize == uint.MaxValue)
                    {
                        uncompressedSize = checked((uint)BitConverter.ToUInt64(extra, valuePosition));
                        valuePosition += 8;
                    }
                    if (compressedSize == uint.MaxValue)
                    {
                        compressedSize = checked((uint)BitConverter.ToUInt64(extra, valuePosition));
                        valuePosition += 8;
                    }
                    if (localHeaderOffset == uint.MaxValue)
                        localHeaderOffset = checked((uint)BitConverter.ToUInt64(extra, valuePosition));
                    return;
                }
                position += size;
            }
            throw new InvalidDataException("ZIP64 extra field is missing required values");
        }

        private static Dictionary<string, string> ParseOptions(string[] args)
        {
            var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < args.Length; i++)
            {
                string key = args[i];
                if (!key.StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException($"Invalid argument: {key}");
                string name = key.Substring(2);
                if (string.Equals(name, "prepare-only", StringComparison.OrdinalIgnoreCase))
                {
                    options[name] = "true";
                    continue;
                }
                if (i + 1 >= args.Length)
                    throw new ArgumentException($"Missing value for argument: {key}");
                options[name] = args[++i];
            }
            return options;
        }

        private static string RequireOption(Dictionary<string, string> options, string key)
        {
            if (!options.TryGetValue(key, out string value) || string.IsNullOrWhiteSpace(value))
                throw new ArgumentException($"Missing required option --{key}");
            return value.Trim();
        }

        private static string NormalizeVersion(string version) => version.TrimStart('v', 'V');
        private static string NormalizeRelative(string path) => path.Replace('\\', '/').Trim('/');

        private static string ComputeSha256(byte[] data)
        {
            return Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        }

        private static string ComputeSha256(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }

        private sealed class ArchiveSourceEntry
        {
            public string ArchivePath { get; set; }
            public byte[] Data { get; set; }
        }

        private sealed class ArchiveEntryInfo
        {
            public ushort CompressionMethod { get; set; }
            public uint Crc32 { get; set; }
            public uint CompressedSize { get; set; }
            public long DataOffset { get; set; }
        }

        private sealed class ManifestFile
        {
            public string Path { get; set; }
            public string ArchivePath { get; set; }
            public long Size { get; set; }
            public string Sha256 { get; set; }
            public uint CompressedSize { get; set; }
            public ushort CompressionMethod { get; set; }
            public long DataOffset { get; set; }
            public uint Crc32 { get; set; }
        }
    }
}
