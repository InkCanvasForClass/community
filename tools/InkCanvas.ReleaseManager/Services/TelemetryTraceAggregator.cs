using System;
using System.Collections.Generic;
using InkCanvas.ReleaseManager.Models;

namespace InkCanvas.ReleaseManager.Services
{
    internal sealed class TelemetryDeviceGroup
    {
        private readonly HashSet<string> _deviceIds =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public long ReportCount { get; private set; }
        public int UniqueDeviceCount => _deviceIds.Count;
        public IReadOnlyCollection<string> DeviceIds => _deviceIds;

        internal void Add(string deviceId)
        {
            ReportCount++;
            if (!string.IsNullOrWhiteSpace(deviceId))
                _deviceIds.Add(deviceId.Trim());
        }
    }

    internal sealed class TelemetryTraceAggregate
    {
        private readonly HashSet<string> _deviceIds =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public long ReportCount { get; internal set; }
        public int UniqueDeviceCount => _deviceIds.Count;
        public Dictionary<string, TelemetryDeviceGroup> Versions { get; } =
            new Dictionary<string, TelemetryDeviceGroup>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, TelemetryDeviceGroup> Channels { get; } =
            new Dictionary<string, TelemetryDeviceGroup>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, TelemetryDeviceGroup> OperatingSystems { get; } =
            new Dictionary<string, TelemetryDeviceGroup>(StringComparer.OrdinalIgnoreCase);

        internal void Add(
            string version,
            string channel,
            string operatingSystem,
            string deviceId)
        {
            ReportCount++;
            if (!string.IsNullOrWhiteSpace(deviceId))
                _deviceIds.Add(deviceId.Trim());
            AddToGroup(Versions, version, deviceId);
            AddToGroup(Channels, channel, deviceId);
            AddToGroup(OperatingSystems, operatingSystem, deviceId);
        }

        private static void AddToGroup(
            IDictionary<string, TelemetryDeviceGroup> groups,
            string key,
            string deviceId)
        {
            if (!groups.TryGetValue(key, out TelemetryDeviceGroup group))
            {
                group = new TelemetryDeviceGroup();
                groups[key] = group;
            }
            group.Add(deviceId);
        }
    }

    internal static class TelemetryTraceAggregator
    {
        internal static TelemetryTraceAggregate Aggregate(
            IEnumerable<DeveloperTelemetryTraceRecord> records)
        {
            var aggregate = new TelemetryTraceAggregate();
            foreach (DeveloperTelemetryTraceRecord record in
                     records ?? Array.Empty<DeveloperTelemetryTraceRecord>())
            {
                if (record == null)
                    continue;
                string version = NormalizeVersion(record.Version);
                aggregate.Add(
                    version,
                    NormalizeChannel(record.Channel, record.Version),
                    NormalizeOperatingSystem(record.OperatingSystem),
                    NormalizeDeviceId(record.DeviceId));
            }
            return aggregate;
        }

        internal static string NormalizeVersion(string version)
        {
            string value = (version ?? string.Empty).Trim().TrimStart('v', 'V');
            return string.IsNullOrWhiteSpace(value) ? "unknown" : value;
        }

        internal static string NormalizeChannel(string channel, string version = null)
        {
            string value = (channel ?? string.Empty).Trim().ToLowerInvariant();
            if (value == "release" || value == "stable")
                return "stable";
            if (value == "beta")
                return "beta";
            if (value == "preview")
                return "preview";

            string normalizedVersion =
                (version ?? string.Empty).Trim().ToLowerInvariant();
            if (normalizedVersion.Contains("-beta", StringComparison.Ordinal))
                return "beta";
            if (normalizedVersion.Contains("-preview", StringComparison.Ordinal))
                return "preview";
            return "unknown";
        }

        internal static string NormalizeOperatingSystem(string operatingSystem)
        {
            string value = (operatingSystem ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(value))
                return "unknown";

            string compact = value.Replace(" ", string.Empty).ToLowerInvariant();
            return compact switch
            {
                "windows11" => "Windows 11",
                "windows10" => "Windows 10",
                "windows8" or "windows8.1" => "Windows 8",
                "windows7" => "Windows 7",
                _ => value
            };
        }

        private static string NormalizeDeviceId(string deviceId)
        {
            return string.IsNullOrWhiteSpace(deviceId) ? string.Empty : deviceId.Trim();
        }
    }
}
