using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace InkCanvas.Pack
{
    internal static class Program
    {
        private const string BootstrapRelativePath = "runtimes/_icc_bootstrap";
        private const string RuntimeListFileName = "runtime-files.txt";

        private static int Main(string[] args)
        {
            try
            {
                var options = ParseOptions(args);
                string source = RequireOption(options, "source");
                string archivePath = RequireOption(options, "archive");
                string manifestPath = RequireOption(options, "manifest");
                string version = NormalizeVersion(RequireOption(options, "version"));
                string branch = RequireOption(options, "branch");
                string architecture = RequireOption(options, "architecture");
                string runtime = RequireOption(options, "runtime");
                string launcher = NormalizeRelative(RequireOption(options, "launcher"));
                string entryPoint = NormalizeRelative(
                    RequireOption(options, "entry-point")
                    ?? $"app/{version}/InkCanvasForClass.exe");

                source = Path.GetFullPath(source);
                archivePath = Path.GetFullPath(archivePath);
                manifestPath = Path.GetFullPath(manifestPath);
                if (!Directory.Exists(source))
                    throw new DirectoryNotFoundException($"Release source directory not found: {source}");

                WriteRuntimeFileList(source);
                string[] sourceFiles = Directory.GetFiles(source, "*", SearchOption.AllDirectories)
                    .OrderBy(path => NormalizeRelative(Path.GetRelativePath(source, path)), StringComparer.Ordinal)
                    .ToArray();
                if (sourceFiles.Length == 0)
                    throw new InvalidOperationException("Release source directory is empty");

                Directory.CreateDirectory(Path.GetDirectoryName(archivePath) ?? ".");
                if (File.Exists(archivePath)) File.Delete(archivePath);
                using (var archiveStream = new FileStream(archivePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                using (var archive = new ZipArchive(archiveStream, ZipArchiveMode.Create))
                {
                    foreach (string file in sourceFiles)
                    {
                        string archiveName = NormalizeRelative(Path.GetRelativePath(source, file));
                        var entry = archive.CreateEntry(archiveName, CompressionLevel.Optimal);
                        entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                        using Stream input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                        using Stream output = entry.Open();
                        input.CopyTo(output);
                    }
                }

                var offsets = ReadArchiveEntries(archivePath);
                var manifestFiles = new List<ManifestFile>();
                foreach (string file in sourceFiles)
                {
                    string archiveName = NormalizeRelative(Path.GetRelativePath(source, file));
                    if (string.Equals(
                            archiveName,
                            BootstrapRelativePath + "/" + RuntimeListFileName,
                            StringComparison.OrdinalIgnoreCase))
                        continue;

                    string finalPath = MapFinalPath(archiveName, version, launcher);
                    if (!offsets.TryGetValue(archiveName, out var zipEntry))
                        throw new InvalidDataException($"Archive entry missing after compression: {archiveName}");

                    manifestFiles.Add(new ManifestFile
                    {
                        Path = finalPath,
                        ArchivePath = archiveName,
                        Size = new FileInfo(file).Length,
                        Sha256 = ComputeSha256(file),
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
                    $"Packed {manifestFiles.Count} files: {archivePath} ({new FileInfo(archivePath).Length} bytes)");
                Console.WriteLine($"Manifest: {manifestPath} (package SHA256 {packageSha256})");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.ToString());
                return 1;
            }
        }

        private static void WriteRuntimeFileList(string source)
        {
            string bootstrapRoot = Path.Combine(
                source,
                BootstrapRelativePath.Replace('/', Path.DirectorySeparatorChar));
            string appRoot = Path.Combine(bootstrapRoot, "app");
            if (!Directory.Exists(appRoot)) return;

            var relativeFiles = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string versionDirectory in Directory.GetDirectories(appRoot))
            {
                foreach (string file in Directory.GetFiles(versionDirectory, "*", SearchOption.AllDirectories))
                {
                    string relative = NormalizeRelative(Path.GetRelativePath(versionDirectory, file));
                    if (!string.Equals(relative, "InkCanvasForClass.exe", StringComparison.OrdinalIgnoreCase))
                        relativeFiles.Add(relative);
                }
            }

            File.WriteAllLines(
                Path.Combine(bootstrapRoot, RuntimeListFileName),
                relativeFiles,
                new UTF8Encoding(false));
        }

        private static string MapFinalPath(string archiveName, string version, string launcher)
        {
            if (string.Equals(archiveName, launcher, StringComparison.OrdinalIgnoreCase))
                return launcher;

            string prefix = BootstrapRelativePath + "/";
            if (!archiveName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    $"Release package contains a file outside the launcher/bootstrap layout: {archiveName}");

            string finalPath = archiveName.Substring(prefix.Length);
            string appPrefix = $"app/{version}/";
            if (!finalPath.StartsWith(appPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    $"Bootstrap payload is not under app/{version}/: {archiveName}");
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
            {
                ReadZip64DirectoryInfo(stream, reader, eocdOffset, out entryCount, out centralOffset);
            }

            stream.Position = centralOffset;
            var entries = new Dictionary<string, ArchiveEntryInfo>(StringComparer.Ordinal);
            for (uint i = 0; i < entryCount; i++)
            {
                if (reader.ReadUInt32() != 0x02014b50)
                    throw new InvalidDataException("Invalid ZIP central directory signature");

                byte[] fixedHeader = reader.ReadBytes(42);
                if (fixedHeader.Length != 42)
                    throw new EndOfStreamException("Unexpected end of ZIP central directory");

                ushort flags = BitConverter.ToUInt16(fixedHeader, 4);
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
                    ReadZip64EntryValues(
                        extra,
                        ref uncompressedSize,
                        ref compressedSize,
                        ref localHeaderOffset);
                }

                string name = Encoding.UTF8.GetString(nameBytes).Replace('\\', '/');
                if (name.EndsWith("/", StringComparison.Ordinal)) continue;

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
                    UncompressedSize = uncompressedSize,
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
            if (eocdOffset < 20)
                throw new InvalidDataException("Missing ZIP64 end-of-central-directory locator");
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
            if (count > int.MaxValue || offset > long.MaxValue)
                throw new InvalidDataException("ZIP64 values are out of supported range");
            entryCount = (uint)count;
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
                    {
                        localHeaderOffset = checked((uint)BitConverter.ToUInt64(extra, valuePosition));
                    }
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
                if (!key.StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
                    throw new ArgumentException($"Invalid argument: {key}");
                options[key.Substring(2)] = args[++i];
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

        private static string ComputeSha256(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }

        private sealed class ArchiveEntryInfo
        {
            public ushort CompressionMethod { get; set; }
            public uint Crc32 { get; set; }
            public uint CompressedSize { get; set; }
            public uint UncompressedSize { get; set; }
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
