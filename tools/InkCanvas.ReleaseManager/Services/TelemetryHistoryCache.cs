using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using InkCanvas.ReleaseManager.Models;

namespace InkCanvas.ReleaseManager.Services
{
    internal sealed class TelemetryHistoryManifest
    {
        public int CacheVersion { get; set; } = 1;
        public string SoftwareId { get; set; } = string.Empty;
        public string SnapshotId { get; set; } = string.Empty;
        public int PageSize { get; set; }
        public int PageCount { get; set; }
        public int ChainDepth { get; set; } = 1;
        public long TotalCount { get; set; }
        public DateTimeOffset FetchedAtUtc { get; set; }
    }

    internal sealed class TelemetryHistoryCacheEntry
    {
        public string Id { get; set; } = string.Empty;
        public string DataType { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string Environment { get; set; } = string.Empty;
        public string DeviceId { get; set; } = string.Empty;
        public string OperatingSystem { get; set; } = string.Empty;
        public string Channel { get; set; } = string.Empty;
        public string SnapshotId { get; set; } = string.Empty;
        public DateTimeOffset? Timestamp { get; set; }
        public string ContentPreview { get; set; } = string.Empty;
        public bool HasDetails { get; set; }
        public int Page { get; set; }
        public string PageFile { get; set; } = string.Empty;
    }

    internal sealed class TelemetryHistorySnapshot
    {
        public TelemetryHistoryManifest Manifest { get; set; }
        public List<TelemetryHistoryCacheEntry> Entries { get; set; } =
            new List<TelemetryHistoryCacheEntry>();
    }

    internal sealed class TelemetryHistorySyncProgress
    {
        public long Received { get; set; }
        public long EstimatedTotal { get; set; }
        public int CompletedPages { get; set; }
        public int TotalPages { get; set; }
    }

    internal sealed class TelemetryCachePageRow
    {
        public string Id { get; set; } = string.Empty;
        public string DataType { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string Environment { get; set; } = string.Empty;
        public string DeviceId { get; set; } = string.Empty;
        public string OperatingSystem { get; set; } = string.Empty;
        public string Channel { get; set; } = string.Empty;
        public DateTimeOffset? Timestamp { get; set; }
        public string Content { get; set; } = string.Empty;
    }

    internal sealed class TelemetryHistoryCache
    {
        private const int CacheVersion = 1;
        private const int PageSize = 100;
        private const int MaxConcurrency = 6;
        private const int ExtraTrailingPages = 3;
        private const int PreviewLength = 180;

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
        private readonly string _cacheRootOverride;

        internal TelemetryHistoryCache(string cacheRootOverride = null)
        {
            _cacheRootOverride = string.IsNullOrWhiteSpace(cacheRootOverride)
                ? null
                : cacheRootOverride;
        }

        internal async Task<TelemetryHistorySnapshot> LoadLatestAsync(
            string softwareId,
            CancellationToken cancellationToken = default)
        {
            string root = GetRoot(softwareId);
            string manifestPath = Path.Combine(root, "manifest.json");
            if (!File.Exists(manifestPath))
                return null;
            try
            {
                string manifestJson = await File.ReadAllTextAsync(
                        manifestPath,
                        cancellationToken)
                    .ConfigureAwait(false);
                TelemetryHistoryManifest manifest =
                    JsonSerializer.Deserialize<TelemetryHistoryManifest>(
                        manifestJson,
                        JsonOptions);
                if (manifest == null ||
                    manifest.CacheVersion != CacheVersion ||
                    string.IsNullOrWhiteSpace(manifest.SnapshotId))
                {
                    return null;
                }
                string snapshotDirectory = GetSnapshotDirectory(
                    softwareId,
                    manifest.SnapshotId);
                string indexPath = Path.Combine(snapshotDirectory, "index.jsonl.gz");
                if (!File.Exists(indexPath))
                    return null;
                var entries = new List<TelemetryHistoryCacheEntry>(
                    (int)Math.Min(int.MaxValue, manifest.TotalCount));
                await using FileStream stream = new FileStream(
                    indexPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    64 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                await using var gzip = new GZipStream(
                    stream,
                    CompressionMode.Decompress);
                using var reader = new StreamReader(gzip, Encoding.UTF8);
                while (true)
                {
                    string line = await reader.ReadLineAsync(cancellationToken)
                        .ConfigureAwait(false);
                    if (line == null)
                        break;
                    if (string.IsNullOrWhiteSpace(line))
                        continue;
                    TelemetryHistoryCacheEntry entry =
                        JsonSerializer.Deserialize<TelemetryHistoryCacheEntry>(
                            line,
                            JsonOptions);
                    if (entry != null)
                    {
                        if (string.IsNullOrWhiteSpace(entry.SnapshotId))
                            entry.SnapshotId = manifest.SnapshotId;
                        entries.Add(entry);
                    }
                }
                if (entries.Count == 0)
                    return null;
                entries.Sort(CompareEntriesByTimeDescending);
                return new TelemetryHistorySnapshot
                {
                    Manifest = manifest,
                    Entries = entries
                };
            }
            catch
            {
                return null;
            }
        }

        internal string LoadPageContent(
            string softwareId,
            string snapshotId,
            int page,
            string pageFile,
            string id)
        {
            string relativePath = !string.IsNullOrWhiteSpace(pageFile)
                ? pageFile
                : Path.Combine("pages", "page-" + page.ToString("D6") + ".jsonl.gz");
            string pagePath = Path.Combine(
                GetSnapshotDirectory(softwareId, snapshotId),
                relativePath);
            if (!File.Exists(pagePath) || string.IsNullOrWhiteSpace(id))
                return string.Empty;
            try
            {
                using FileStream stream = File.OpenRead(pagePath);
                using var gzip = new GZipStream(stream, CompressionMode.Decompress);
                using var reader = new StreamReader(gzip, Encoding.UTF8);
                while (true)
                {
                    string line = reader.ReadLine();
                    if (line == null)
                        break;
                    if (string.IsNullOrWhiteSpace(line))
                        continue;
                    TelemetryCachePageRow row =
                        JsonSerializer.Deserialize<TelemetryCachePageRow>(
                            line,
                            JsonOptions);
                    if (row != null &&
                        string.Equals(row.Id, id, StringComparison.OrdinalIgnoreCase))
                    {
                        return row.Content ?? string.Empty;
                    }
                }
            }
            catch
            {
                // A missing or corrupted cache entry should not break the UI.
            }
            return string.Empty;
        }

        internal async Task<TelemetryHistorySnapshot> SyncAsync(
            DeveloperPlatformClient client,
            string softwareId,
            IProgress<TelemetryHistorySyncProgress> progress,
            CancellationToken cancellationToken = default)
        {
            string root = GetRoot(softwareId);
            string snapshotsRoot = Path.Combine(root, "snapshots");
            Directory.CreateDirectory(snapshotsRoot);
            string snapshotId = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff");
            string tempDirectory = Path.Combine(snapshotsRoot, snapshotId + ".tmp");
            string snapshotDirectory = GetSnapshotDirectory(softwareId, snapshotId);
            string pagesDirectory = Path.Combine(tempDirectory, "pages");
            Directory.CreateDirectory(pagesDirectory);

            try
            {
                var entries = new ConcurrentDictionary<string, TelemetryHistoryCacheEntry>(
                    StringComparer.OrdinalIgnoreCase);
                long received = 0;
                int completedPages = 0;
                int totalPages = 1;
                long estimatedTotal = 0;

                async Task ProcessPageAsync(
                    int page,
                    DeveloperTelemetryDataBatch batch)
                {
                    var rows = new List<TelemetryCachePageRow>(
                        batch?.Items?.Count ?? 0);
                    if (batch?.Items != null)
                    {
                        foreach (DeveloperTelemetryDataRow item in batch.Items)
                        {
                            rows.Add(ToPageRow(item));
                        }
                    }
                    if (rows.Count > 0)
                    {
                        string pagePath = Path.Combine(
                            pagesDirectory,
                            "page-" + page.ToString("D6") + ".jsonl.gz");
                        await WriteGzipLinesAsync(
                                pagePath,
                                rows,
                                cancellationToken)
                            .ConfigureAwait(false);
                    }
                    for (int index = 0; index < rows.Count; index++)
                    {
                        TelemetryCachePageRow row = rows[index];
                        string key = string.IsNullOrWhiteSpace(row.Id)
                            ? "page:" + page + ":" + index
                            : row.Id;
                        string preview = BuildPreview(
                            row.Content,
                            out bool hasDetails);
                        entries.TryAdd(key, new TelemetryHistoryCacheEntry
                        {
                            Id = row.Id,
                            DataType = row.DataType,
                            Version = row.Version,
                            Environment = row.Environment,
                            DeviceId = row.DeviceId,
                            OperatingSystem = row.OperatingSystem,
                            Channel = row.Channel,
                            SnapshotId = snapshotId,
                            Timestamp = row.Timestamp,
                            ContentPreview = preview,
                            HasDetails = hasDetails,
                            Page = page,
                            PageFile = Path.Combine(
                                "pages",
                                "page-" + page.ToString("D6") + ".jsonl.gz")
                        });
                    }

                    long currentReceived = Interlocked.Add(ref received, rows.Count);
                    int currentCompleted = Interlocked.Increment(ref completedPages);
                    progress?.Report(new TelemetryHistorySyncProgress
                    {
                        Received = currentReceived,
                        EstimatedTotal = Math.Max(Interlocked.Read(ref estimatedTotal), currentReceived),
                        CompletedPages = currentCompleted,
                        TotalPages = Volatile.Read(ref totalPages)
                    });
                }

                DeveloperTelemetryDataBatch first = await client.GetRecentTelemetryBatchAsync(
                        softwareId,
                        limit: PageSize,
                        startPage: 1,
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                Interlocked.Exchange(ref estimatedTotal, first.TotalCount);
                totalPages = Math.Max(
                    1,
                    (int)Math.Ceiling(first.TotalCount / (double)PageSize));
                Volatile.Write(ref totalPages, totalPages);
                await ProcessPageAsync(1, first).ConfigureAwait(false);

                if (first.TotalCount > PageSize)
                {
                    using var gate = new SemaphoreSlim(MaxConcurrency);
                    IEnumerable<Task> pageTasks = Enumerable
                        .Range(2, Math.Max(0, totalPages - 1))
                        .Select(async page =>
                        {
                            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                            try
                            {
                                DeveloperTelemetryDataBatch batch =
                                    await client.GetRecentTelemetryBatchAsync(
                                            softwareId,
                                            limit: PageSize,
                                            startPage: page,
                                            cancellationToken: cancellationToken)
                                        .ConfigureAwait(false);
                                await ProcessPageAsync(page, batch).ConfigureAwait(false);
                            }
                            finally
                            {
                                gate.Release();
                            }
                        });
                    await Task.WhenAll(pageTasks).ConfigureAwait(false);
                }

                int lastPage = totalPages;
                for (int extra = 1; extra <= ExtraTrailingPages; extra++)
                {
                    int page = totalPages + extra;
                    DeveloperTelemetryDataBatch batch;
                    try
                    {
                        batch = await client.GetRecentTelemetryBatchAsync(
                                softwareId,
                                limit: PageSize,
                                startPage: page,
                                cancellationToken: cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (DeveloperPlatformException ex) when (
                        !ex.IsAuthenticationFailure)
                    {
                        // The API returns 404 for a page beyond the current tail.
                        break;
                    }
                    if (batch.Items == null || batch.Items.Count == 0)
                        break;
                    await ProcessPageAsync(page, batch).ConfigureAwait(false);
                    lastPage = page;
                }

                List<TelemetryHistoryCacheEntry> orderedEntries = entries.Values
                    .OrderByDescending(entry => entry.Timestamp ?? DateTimeOffset.MinValue)
                    .ThenByDescending(entry => entry.Id, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                string indexTempPath = Path.Combine(
                    tempDirectory,
                    "index.jsonl.gz.tmp");
                await WriteGzipLinesAsync(
                        indexTempPath,
                        orderedEntries,
                        cancellationToken)
                    .ConfigureAwait(false);
                File.Move(
                    indexTempPath,
                    Path.Combine(tempDirectory, "index.jsonl.gz"),
                    overwrite: true);

                TelemetryHistoryManifest manifest = new TelemetryHistoryManifest
                {
                    CacheVersion = CacheVersion,
                    SoftwareId = softwareId,
                    SnapshotId = snapshotId,
                    PageSize = PageSize,
                    PageCount = lastPage,
                    ChainDepth = 1,
                    TotalCount = orderedEntries.Count,
                    FetchedAtUtc = DateTimeOffset.UtcNow
                };
                string manifestJson = JsonSerializer.Serialize(manifest, JsonOptions);
                string snapshotManifestPath = Path.Combine(tempDirectory, "manifest.json");
                await File.WriteAllTextAsync(
                        snapshotManifestPath,
                        manifestJson,
                        cancellationToken)
                    .ConfigureAwait(false);

                Directory.Move(tempDirectory, snapshotDirectory);
                string currentManifestPath = Path.Combine(root, "manifest.json");
                string currentManifestTempPath = currentManifestPath + ".tmp";
                await File.WriteAllTextAsync(
                        currentManifestTempPath,
                        manifestJson,
                        cancellationToken)
                    .ConfigureAwait(false);
                File.Move(currentManifestTempPath, currentManifestPath, overwrite: true);

                foreach (string directory in Directory.GetDirectories(snapshotsRoot))
                {
                    if (string.Equals(
                            Path.GetFullPath(directory),
                            Path.GetFullPath(snapshotDirectory),
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    try
                    {
                        Directory.Delete(directory, recursive: true);
                    }
                    catch
                    {
                        // Old snapshots are best-effort cleanup.
                    }
                }

                return new TelemetryHistorySnapshot
                {
                    Manifest = manifest,
                    Entries = orderedEntries
                };
            }
            catch
            {
                try
                {
                    if (Directory.Exists(tempDirectory))
                        Directory.Delete(tempDirectory, recursive: true);
                }
                catch
                {
                    // Preserve the original failure.
                }
                throw;
            }
        }

        internal async Task<TelemetryHistorySnapshot> UpdateLatestAsync(
            DeveloperPlatformClient client,
            string softwareId,
            IProgress<TelemetryHistorySyncProgress> progress,
            CancellationToken cancellationToken = default)
        {
            TelemetryHistorySnapshot current =
                await LoadLatestAsync(softwareId, cancellationToken)
                    .ConfigureAwait(false);
            if (current == null || current.Manifest.ChainDepth >= 8)
                return await SyncAsync(client, softwareId, progress, cancellationToken)
                    .ConfigureAwait(false);

            string root = GetRoot(softwareId);
            string snapshotsRoot = Path.Combine(root, "snapshots");
            string snapshotId = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff");
            string tempDirectory = Path.Combine(snapshotsRoot, snapshotId + ".tmp");
            string snapshotDirectory = GetSnapshotDirectory(softwareId, snapshotId);
            string pagesDirectory = Path.Combine(tempDirectory, "pages");
            Directory.CreateDirectory(pagesDirectory);

            try
            {
                var knownIds = new HashSet<string>(
                    current.Entries
                        .Select(entry => entry.Id)
                        .Where(id => !string.IsNullOrWhiteSpace(id)),
                    StringComparer.OrdinalIgnoreCase);
                var newEntries = new List<TelemetryHistoryCacheEntry>();
                int page = 1;
                int deltaPages = 0;
                while (page <= 1000)
                {
                    DeveloperTelemetryDataBatch batch =
                        await client.GetRecentTelemetryBatchAsync(
                                softwareId,
                                limit: PageSize,
                                startPage: page,
                                cancellationToken: cancellationToken)
                            .ConfigureAwait(false);
                    if (batch.Items == null || batch.Items.Count == 0)
                        break;

                    var pageRows = new List<TelemetryCachePageRow>();
                    bool encounteredDuplicate = false;
                    foreach (DeveloperTelemetryDataRow item in batch.Items)
                    {
                        string id = item.Id ?? string.Empty;
                        if (!string.IsNullOrWhiteSpace(id) && knownIds.Contains(id))
                        {
                            encounteredDuplicate = true;
                            break;
                        }
                        if (!string.IsNullOrWhiteSpace(id))
                            knownIds.Add(id);
                        TelemetryCachePageRow row = ToPageRow(item);
                        pageRows.Add(row);
                        string preview = BuildPreview(row.Content, out bool hasDetails);
                        newEntries.Add(new TelemetryHistoryCacheEntry
                        {
                            Id = row.Id,
                            DataType = row.DataType,
                            Version = row.Version,
                            Environment = row.Environment,
                            DeviceId = row.DeviceId,
                            OperatingSystem = row.OperatingSystem,
                            Channel = row.Channel,
                            SnapshotId = snapshotId,
                            Timestamp = row.Timestamp,
                            ContentPreview = preview,
                            HasDetails = hasDetails,
                            Page = page,
                            PageFile = Path.Combine(
                                "pages",
                                "delta-" + page.ToString("D6") + ".jsonl.gz")
                        });
                    }

                    if (pageRows.Count > 0)
                    {
                        deltaPages++;
                        string pagePath = Path.Combine(
                            pagesDirectory,
                            "delta-" + page.ToString("D6") + ".jsonl.gz");
                        await WriteGzipLinesAsync(
                                pagePath,
                                pageRows,
                                cancellationToken)
                            .ConfigureAwait(false);
                    }
                    progress?.Report(new TelemetryHistorySyncProgress
                    {
                        Received = newEntries.Count,
                        EstimatedTotal = newEntries.Count,
                        CompletedPages = deltaPages,
                        TotalPages = Math.Max(1, deltaPages)
                    });

                    if (encounteredDuplicate || batch.Items.Count < PageSize)
                        break;
                    page++;
                }

                if (newEntries.Count == 0)
                {
                    if (Directory.Exists(tempDirectory))
                        Directory.Delete(tempDirectory, recursive: true);
                    return current;
                }

                var mergedEntries = new List<TelemetryHistoryCacheEntry>(
                    current.Entries.Count + newEntries.Count);
                mergedEntries.AddRange(current.Entries);
                mergedEntries.AddRange(newEntries);
                mergedEntries.Sort(CompareEntriesByTimeDescending);

                string indexTempPath = Path.Combine(
                    tempDirectory,
                    "index.jsonl.gz.tmp");
                await WriteGzipLinesAsync(
                        indexTempPath,
                        mergedEntries,
                        cancellationToken)
                    .ConfigureAwait(false);
                File.Move(
                    indexTempPath,
                    Path.Combine(tempDirectory, "index.jsonl.gz"),
                    overwrite: true);

                TelemetryHistoryManifest manifest = new TelemetryHistoryManifest
                {
                    CacheVersion = CacheVersion,
                    SoftwareId = softwareId,
                    SnapshotId = snapshotId,
                    PageSize = PageSize,
                    PageCount = current.Manifest.PageCount + deltaPages,
                    ChainDepth = current.Manifest.ChainDepth + 1,
                    TotalCount = mergedEntries.Count,
                    FetchedAtUtc = DateTimeOffset.UtcNow
                };
                string manifestJson = JsonSerializer.Serialize(manifest, JsonOptions);
                await File.WriteAllTextAsync(
                        Path.Combine(tempDirectory, "manifest.json"),
                        manifestJson,
                        cancellationToken)
                    .ConfigureAwait(false);
                Directory.Move(tempDirectory, snapshotDirectory);

                string currentManifestPath = Path.Combine(root, "manifest.json");
                string currentManifestTempPath = currentManifestPath + ".tmp";
                await File.WriteAllTextAsync(
                        currentManifestTempPath,
                        manifestJson,
                        cancellationToken)
                    .ConfigureAwait(false);
                File.Move(currentManifestTempPath, currentManifestPath, overwrite: true);
                return new TelemetryHistorySnapshot
                {
                    Manifest = manifest,
                    Entries = mergedEntries
                };
            }
            catch
            {
                try
                {
                    if (Directory.Exists(tempDirectory))
                        Directory.Delete(tempDirectory, recursive: true);
                }
                catch
                {
                    // Preserve the original failure.
                }
                throw;
            }
        }

        internal static int CompareEntriesByTimeDescending(
            TelemetryHistoryCacheEntry left,
            TelemetryHistoryCacheEntry right)
        {
            int time = Nullable.Compare(right?.Timestamp, left?.Timestamp);
            if (time != 0)
                return time;
            return StringComparer.OrdinalIgnoreCase.Compare(
                right?.Id,
                left?.Id);
        }

        private static TelemetryCachePageRow ToPageRow(DeveloperTelemetryDataRow row)
        {
            return new TelemetryCachePageRow
            {
                Id = row?.Id ?? string.Empty,
                DataType = row?.DataType ?? string.Empty,
                Version = row?.Version ?? string.Empty,
                Environment = row?.Environment ?? string.Empty,
                DeviceId = row?.DeviceId ?? string.Empty,
                OperatingSystem = row?.OperatingSystem ?? string.Empty,
                Channel = row?.Channel ?? string.Empty,
                Timestamp = row?.Timestamp,
                Content = row?.Content ?? string.Empty
            };
        }

        private static async Task WriteGzipLinesAsync<T>(
            string path,
            IEnumerable<T> items,
            CancellationToken cancellationToken)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);
            await using FileStream stream = new FileStream(
                path,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var gzip = new GZipStream(
                stream,
                CompressionLevel.Fastest,
                leaveOpen: false);
            await using var writer = new StreamWriter(
                gzip,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            foreach (T item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string line = JsonSerializer.Serialize(item, JsonOptions);
                await writer.WriteLineAsync(line.AsMemory(), cancellationToken)
                    .ConfigureAwait(false);
            }
            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        private static string BuildPreview(string content, out bool hasDetails)
        {
            string value = (content ?? string.Empty).Trim();
            if (value.Length == 0)
            {
                hasDetails = false;
                return string.Empty;
            }
            var builder = new StringBuilder(value.Length);
            bool pendingSpace = false;
            foreach (char character in value)
            {
                if (char.IsWhiteSpace(character))
                {
                    pendingSpace = builder.Length > 0;
                    continue;
                }
                if (pendingSpace)
                {
                    builder.Append(' ');
                    pendingSpace = false;
                }
                builder.Append(character);
            }
            string compact = builder.ToString();
            hasDetails = compact.Length > PreviewLength;
            return hasDetails
                ? compact.Substring(0, PreviewLength - 1) + "…"
                : compact;
        }

        private string GetRoot(string softwareId)
        {
            string safeId = string.Join(
                "_",
                (softwareId ?? "unknown").Split(
                    Path.GetInvalidFileNameChars(),
                    StringSplitOptions.RemoveEmptyEntries));
            if (string.IsNullOrWhiteSpace(safeId))
                safeId = "unknown";
            return _cacheRootOverride != null
                ? Path.Combine(_cacheRootOverride, safeId)
                : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "InkCanvas",
                    "ReleaseManager",
                    "TelemetryCache",
                    safeId);
        }

        private string GetSnapshotDirectory(string softwareId, string snapshotId)
        {
            return Path.Combine(GetRoot(softwareId), "snapshots", snapshotId);
        }
    }
}
