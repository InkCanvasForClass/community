using System;
using System.Collections.Generic;
using System.Linq;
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
        private sealed class ChannelEvent
        {
            public DateTimeOffset Timestamp { get; set; }
            public long Sequence { get; set; }
            public string Channel { get; set; } = "unknown";
        }

        private sealed class LatestDeviceChannel
        {
            public DateTimeOffset Timestamp { get; set; }
            public long Sequence { get; set; }
            public string Channel { get; set; } = "unknown";
        }

        private readonly HashSet<string> _deviceIds =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, LatestDeviceChannel> _latestChannels =
            new Dictionary<string, LatestDeviceChannel>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<ChannelEvent>> _channelEvents =
            new Dictionary<string, List<ChannelEvent>>(StringComparer.OrdinalIgnoreCase);
        private long _recordSequence;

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
            string deviceId,
            DateTimeOffset? timestamp)
        {
            ReportCount++;
            string normalizedDeviceId = string.IsNullOrWhiteSpace(deviceId)
                ? string.Empty
                : deviceId.Trim();
            if (normalizedDeviceId.Length > 0)
            {
                _deviceIds.Add(normalizedDeviceId);
                DateTimeOffset recordTime = (timestamp ?? DateTimeOffset.MinValue)
                    .ToUniversalTime();
                long sequence = ++_recordSequence;
                if (IsKnownChannel(channel))
                {
                    if (!_channelEvents.TryGetValue(
                            normalizedDeviceId,
                            out List<ChannelEvent> events))
                    {
                        events = new List<ChannelEvent>();
                        _channelEvents[normalizedDeviceId] = events;
                    }
                    events.Add(new ChannelEvent
                    {
                        Timestamp = recordTime,
                        Sequence = sequence,
                        Channel = channel
                    });
                }
                if (!_latestChannels.TryGetValue(
                        normalizedDeviceId,
                        out LatestDeviceChannel latest) ||
                    recordTime > latest.Timestamp ||
                    (recordTime == latest.Timestamp && sequence > latest.Sequence))
                {
                    _latestChannels[normalizedDeviceId] = new LatestDeviceChannel
                    {
                        Timestamp = recordTime,
                        Sequence = sequence,
                        Channel = channel
                    };
                }
            }
            AddToGroup(Versions, version, deviceId);
            AddToGroup(Channels, channel, deviceId);
            AddToGroup(OperatingSystems, operatingSystem, deviceId);
        }

        internal int GetLatestChannelDeviceCount(string channel)
        {
            int count = 0;
            foreach (LatestDeviceChannel latest in _latestChannels.Values)
            {
                if (string.Equals(
                        latest.Channel,
                        channel,
                        StringComparison.OrdinalIgnoreCase))
                {
                    count++;
                }
            }
            return count;
        }

        internal TelemetryChannelSwitchSummary GetChannelSwitchSummary()
        {
            var transitions = new Dictionary<string, int>(
                StringComparer.OrdinalIgnoreCase);
            int switchers = 0;
            foreach (List<ChannelEvent> events in _channelEvents.Values)
            {
                var distinctChannels = new List<string>();
                foreach (ChannelEvent item in events
                             .OrderBy(item => item.Timestamp)
                             .ThenBy(item => item.Sequence))
                {
                    if (distinctChannels.Count == 0 ||
                        !string.Equals(
                            distinctChannels[distinctChannels.Count - 1],
                            item.Channel,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        distinctChannels.Add(item.Channel);
                    }
                }
                if (distinctChannels.Count < 2)
                    continue;
                switchers++;
                string key = distinctChannels[distinctChannels.Count - 2] +
                             ">" +
                             distinctChannels[distinctChannels.Count - 1];
                transitions.TryGetValue(key, out int count);
                transitions[key] = count + 1;
            }
            return new TelemetryChannelSwitchSummary
            {
                SwitcherCount = switchers,
                LatestTransitions = transitions
            };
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

        private static bool IsKnownChannel(string channel)
        {
            return channel == "stable" || channel == "beta" || channel == "preview";
        }
    }

    internal sealed class TelemetryChannelSwitchSummary
    {
        public int SwitcherCount { get; set; }
        public Dictionary<string, int> LatestTransitions { get; set; } =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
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
                    NormalizeDeviceId(record.DeviceId),
                    record.Timestamp);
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
