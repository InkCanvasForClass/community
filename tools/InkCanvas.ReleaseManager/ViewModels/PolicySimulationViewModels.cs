namespace InkCanvas.ReleaseManager.ViewModels
{
    internal sealed class PolicySimulationHopViewModel
    {
        internal PolicySimulationHopViewModel(
            string fromVersion,
            string toVersion,
            string badgeText,
            string tone,
            string detailText)
        {
            FromVersion = fromVersion ?? string.Empty;
            ToVersion = toVersion ?? string.Empty;
            BadgeText = badgeText ?? string.Empty;
            Tone = tone ?? "neutral";
            DetailText = detailText ?? string.Empty;
        }

        public string FromVersion { get; }
        public string ToVersion { get; }
        public string BadgeText { get; }
        public string Tone { get; }
        public string DetailText { get; }
        public string TransitionText => FromVersion + " \u2192 " + ToVersion;
    }
}
