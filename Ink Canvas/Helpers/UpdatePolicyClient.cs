using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Ink_Canvas.Helpers
{
    internal sealed class UpdatePolicySourceResult
    {
        public string Source { get; set; }
        public UpdatePolicyDocument Policy { get; set; }
        public string Error { get; set; }
    }

    internal sealed class UpdatePolicyCandidate
    {
        public UpdatePolicyDocument Policy { get; set; }
        public string Source { get; set; }
        public bool UsedCache { get; set; }
    }

    internal sealed class UpdatePolicyFetchResult
    {
        public UpdatePolicyDocument Policy { get; set; }
        public UpdatePolicyDecision Decision { get; set; }
        public string Source { get; set; }
        public bool UsedCache { get; set; }
        public string Error { get; set; }
        public List<string> AttemptErrors { get; set; } = new List<string>();
    }

    internal static class UpdatePolicyClient
    {
        private static readonly HttpClient Client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(8)
        };

        internal static List<KeyValuePair<string, string>> BuildSourceUrls(
            UpdateChannel channel,
            string track)
        {
            string channelToken = UpdatePolicyEngine.GetChannelToken(channel);
            string normalizedTrack = (track ?? string.Empty).Trim().ToLowerInvariant();
            string relative = channelToken + "/" + normalizedTrack + ".json";
            return new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>(
                    "GitHub",
                    "https://github.com/InkCanvasForClass/community-release/raw/refs/heads/update-policy/" + relative),
                new KeyValuePair<string, string>(
                    "GitHubRaw",
                    "https://raw.githubusercontent.com/InkCanvasForClass/community-release/update-policy/" + relative),
                new KeyValuePair<string, string>(
                    "gh-proxy",
                    "https://gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community-release/update-policy/" + relative),
                new KeyValuePair<string, string>(
                    "CNB",
                    "https://cnb.cool/InkCanvasForClass/community-release/-/git/raw/update-policy/" + relative)
            };
        }

        internal static async Task<UpdatePolicyFetchResult> FetchAndEvaluateAsync(
            UpdateChannel channel,
            string track,
            string currentVersion,
            string deviceId,
            CancellationToken cancellationToken = default)
        {
            string channelToken = UpdatePolicyEngine.GetChannelToken(channel);
            string normalizedTrack = (track ?? string.Empty).Trim().ToLowerInvariant();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            UpdatePolicyDocument cached = TryReadCache(channelToken, normalizedTrack, out string cacheError);
            List<KeyValuePair<string, string>> sources = BuildSourceUrls(channel, normalizedTrack);
            Task<UpdatePolicySourceResult>[] tasks = sources
                .Select(source => FetchOneAsync(
                    source.Key,
                    source.Value,
                    channelToken,
                    normalizedTrack,
                    cancellationToken))
                .ToArray();
            UpdatePolicySourceResult[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
            UpdatePolicyCandidate selected = SelectPreferredPolicy(results, cached, now);
            var output = new UpdatePolicyFetchResult
            {
                Policy = selected?.Policy,
                Source = selected?.Source,
                UsedCache = selected?.UsedCache ?? false,
                AttemptErrors = results
                    .Where(r => !string.IsNullOrWhiteSpace(r.Error))
                    .Select(r => r.Source + ": " + r.Error)
                    .ToList()
            };
            if (!string.IsNullOrWhiteSpace(cacheError))
                output.AttemptErrors.Add("Cache: " + cacheError);

            if (selected == null || selected.Policy == null)
            {
                output.Error = "No valid update policy is available.";
                output.Decision = new UpdatePolicyDecision
                {
                    Status = UpdatePolicyDecisionStatus.InvalidPolicy,
                    Error = output.Error
                };
                return output;
            }

            output.Decision = UpdatePolicyEngine.Evaluate(
                selected.Policy,
                currentVersion,
                channel,
                normalizedTrack,
                deviceId,
                now,
                channelToken);
            if (!selected.UsedCache)
                TryWriteCache(selected.Policy, channelToken, normalizedTrack);
            return output;
        }

        internal static UpdatePolicyCandidate SelectPreferredPolicy(
            IEnumerable<UpdatePolicySourceResult> remoteResults,
            UpdatePolicyDocument cached,
            DateTimeOffset utcNow)
        {
            UpdatePolicySourceResult bestRemote = (remoteResults ?? Enumerable.Empty<UpdatePolicySourceResult>())
                .Where(r => r?.Policy != null &&
                            UpdatePolicyEngine.IsWithinValidityWindow(r.Policy, utcNow))
                .OrderByDescending(r => r.Policy.Revision)
                .FirstOrDefault();
            bool cacheFresh = cached != null &&
                              UpdatePolicyEngine.IsWithinValidityWindow(cached, utcNow);

            if (cacheFresh &&
                (bestRemote == null || cached.Revision > bestRemote.Policy.Revision))
            {
                return new UpdatePolicyCandidate
                {
                    Policy = cached,
                    Source = "cache",
                    UsedCache = true
                };
            }
            if (bestRemote != null)
            {
                return new UpdatePolicyCandidate
                {
                    Policy = bestRemote.Policy,
                    Source = bestRemote.Source,
                    UsedCache = false
                };
            }
            return null;
        }

        internal static string GetCachePath(string channelToken, string track)
        {
            string root = string.IsNullOrWhiteSpace(App.RootPath)
                ? AppContext.BaseDirectory
                : App.RootPath;
            return Path.Combine(
                root,
                "Configs",
                "UpdatePolicy",
                channelToken.ToLowerInvariant() + "-" + track.ToLowerInvariant() + ".json");
        }

        internal static async Task<bool> VerifyReleaseManifestAsync(
            string version,
            UpdatePolicyPackage package,
            CancellationToken cancellationToken = default)
        {
            if (package == null ||
                string.IsNullOrWhiteSpace(package.ReleaseTag) ||
                string.IsNullOrWhiteSpace(package.Manifest) ||
                !IsSha256(package.ManifestSha256))
            {
                return false;
            }
            string releaseTag = Uri.EscapeDataString(package.ReleaseTag);
            string[] urls =
            {
                "https://github.com/InkCanvasForClass/community-release/releases/download/" +
                releaseTag + "/" +
                Uri.EscapeDataString(package.Manifest),
                "https://gh-proxy.org/https://github.com/InkCanvasForClass/community-release/releases/download/" +
                releaseTag + "/" +
                Uri.EscapeDataString(package.Manifest),
                "https://cnb.cool/InkCanvasForClass/community-release/-/releases/download/" +
                releaseTag + "/" +
                Uri.EscapeDataString(package.Manifest)
            };
            Task<bool>[] tasks = urls.Select(url =>
                VerifyRemoteBytesAsync(url, package.ManifestSha256, cancellationToken)).ToArray();
            bool[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
            return results.Any(value => value);
        }

        internal static string ComputeSha256Hex(byte[] data)
        {
            if (data == null) return null;
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data);
                var builder = new StringBuilder(hash.Length * 2);
                foreach (byte value in hash)
                    builder.Append(value.ToString("x2"));
                return builder.ToString();
            }
        }

        private static async Task<UpdatePolicySourceResult> FetchOneAsync(
            string source,
            string url,
            string expectedChannel,
            string expectedTrack,
            CancellationToken cancellationToken)
        {
            try
            {
                using (HttpResponseMessage response = await Client.GetAsync(url, cancellationToken).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        return new UpdatePolicySourceResult
                        {
                            Source = source,
                            Error = "HTTP " + (int)response.StatusCode
                        };
                    }
                    if (response.Content.Headers.ContentLength.HasValue &&
                        response.Content.Headers.ContentLength.Value > UpdatePolicyEngine.MaximumPolicyBytes)
                    {
                        return new UpdatePolicySourceResult
                        {
                            Source = source,
                            Error = "policy exceeds the maximum size"
                        };
                    }
                    string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!UpdatePolicyEngine.TryParseAndValidate(
                        json,
                        expectedChannel,
                        expectedTrack,
                        out UpdatePolicyDocument policy,
                        out string validationError))
                    {
                        return new UpdatePolicySourceResult
                        {
                            Source = source,
                            Error = validationError
                        };
                    }
                    return new UpdatePolicySourceResult
                    {
                        Source = source,
                        Policy = policy
                    };
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new UpdatePolicySourceResult
                {
                    Source = source,
                    Error = ex.Message
                };
            }
        }

        private static UpdatePolicyDocument TryReadCache(
            string expectedChannel,
            string expectedTrack,
            out string error)
        {
            error = null;
            try
            {
                string path = GetCachePath(expectedChannel, expectedTrack);
                if (!File.Exists(path))
                    return null;
                string json = File.ReadAllText(path, Encoding.UTF8);
                if (!UpdatePolicyEngine.TryParseAndValidate(
                    json,
                    expectedChannel,
                    expectedTrack,
                    out UpdatePolicyDocument policy,
                    out error))
                {
                    return null;
                }
                return policy;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        private static async Task<bool> VerifyRemoteBytesAsync(
            string url,
            string expectedSha256,
            CancellationToken cancellationToken)
        {
            try
            {
                using (HttpResponseMessage response =
                    await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                        .ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode) return false;
                    if (response.Content.Headers.ContentLength.HasValue &&
                        response.Content.Headers.ContentLength.Value > 16 * 1024 * 1024)
                    {
                        return false;
                    }
                    byte[] bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    if (bytes.Length > 16 * 1024 * 1024) return false;
                    return string.Equals(
                        ComputeSha256Hex(bytes),
                        expectedSha256,
                        StringComparison.OrdinalIgnoreCase);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsSha256(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length != 64) return false;
            foreach (char c in value)
            {
                bool valid = (c >= '0' && c <= '9') ||
                             (c >= 'a' && c <= 'f') ||
                             (c >= 'A' && c <= 'F');
                if (!valid) return false;
            }
            return true;
        }

        private static void TryWriteCache(
            UpdatePolicyDocument policy,
            string channelToken,
            string track)
        {
            try
            {
                string path = GetCachePath(channelToken, track);
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(directory))
                    Directory.CreateDirectory(directory);
                string tempPath = path + ".tmp";
                File.WriteAllText(
                    tempPath,
                    JsonConvert.SerializeObject(policy, Formatting.None),
                    Encoding.UTF8);
                if (File.Exists(path))
                    File.Replace(tempPath, path, null);
                else
                    File.Move(tempPath, path);
            }
            catch
            {
                // A cache write failure must not turn a valid policy into an update failure.
            }
        }
    }
}
