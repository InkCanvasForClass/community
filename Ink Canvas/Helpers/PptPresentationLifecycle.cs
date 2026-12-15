using System;

namespace Ink_Canvas.Helpers
{
    internal enum PptPresentationKind
    {
        None,
        PowerPoint,
        External
    }

    internal enum PptPresentationPhase
    {
        Idle,
        Starting,
        Active,
        Ending
    }

    internal readonly struct PptPresentationSessionToken : IEquatable<PptPresentationSessionToken>
    {
        public PptPresentationSessionToken(long generation, PptPresentationKind kind)
        {
            Generation = generation;
            Kind = kind;
        }

        public long Generation { get; }
        public PptPresentationKind Kind { get; }
        public bool IsValid => Generation > 0 && Kind != PptPresentationKind.None;

        public bool Equals(PptPresentationSessionToken other) =>
            Generation == other.Generation && Kind == other.Kind;

        public override bool Equals(object obj) =>
            obj is PptPresentationSessionToken other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Generation, Kind);
    }

    internal readonly struct PptPendingPresentationBegin
    {
        public PptPendingPresentationBegin(
            PptPresentationKind kind,
            string presentationKey,
            object payload)
        {
            Kind = kind;
            PresentationKey = presentationKey;
            Payload = payload;
        }

        public PptPresentationKind Kind { get; }
        public string PresentationKey { get; }
        public object Payload { get; }
    }

    /// <summary>
    /// Serializes presentation lifecycle decisions independent of Office, WPF, or window state.
    /// Office adapters may emit duplicate begin/end events; only one session transition wins.
    /// </summary>
    internal sealed class PptPresentationLifecycle
    {
        private readonly object _gate = new();
        private PptPendingPresentationBegin? _pendingBegin;

        public PptPresentationPhase Phase { get; private set; } = PptPresentationPhase.Idle;
        public PptPresentationKind Kind { get; private set; } = PptPresentationKind.None;
        public long Generation { get; private set; }
        public string PresentationKey { get; private set; }

        public bool TryBegin(
            PptPresentationKind kind,
            string presentationKey,
            object payload,
            out PptPresentationSessionToken token)
        {
            lock (_gate)
            {
                token = default;
                if (kind == PptPresentationKind.None) return false;

                if (Phase == PptPresentationPhase.Ending)
                {
                    // PowerPoint can publish the next begin before the previous end callback drains.
                    // External sources own their descriptor lifetime and are rejected while ending.
                    if (kind == PptPresentationKind.PowerPoint &&
                        !string.IsNullOrEmpty(presentationKey) &&
                        !string.Equals(presentationKey, PresentationKey, StringComparison.OrdinalIgnoreCase))
                    {
                        _pendingBegin = new PptPendingPresentationBegin(
                            kind,
                            presentationKey,
                            payload);
                    }
                    return false;
                }

                if (Phase != PptPresentationPhase.Idle) return false;

                Generation++;
                Kind = kind;
                PresentationKey = presentationKey;
                Phase = PptPresentationPhase.Starting;
                _pendingBegin = null;
                token = new PptPresentationSessionToken(Generation, kind);
                return true;
            }
        }

        public bool TryActivate(PptPresentationSessionToken token)
        {
            lock (_gate)
            {
                if (Phase != PptPresentationPhase.Starting || !IsCurrentCore(token)) return false;
                Phase = PptPresentationPhase.Active;
                return true;
            }
        }

        public bool TryEnd(out PptPresentationSessionToken token)
        {
            lock (_gate)
            {
                token = default;
                if (Phase == PptPresentationPhase.Idle || Phase == PptPresentationPhase.Ending)
                    return false;

                token = new PptPresentationSessionToken(Generation, Kind);
                Phase = PptPresentationPhase.Ending;
                return true;
            }
        }

        public bool IsCurrent(PptPresentationSessionToken token)
        {
            lock (_gate) return IsCurrentCore(token);
        }

        public bool TryCompleteEnd(
            PptPresentationSessionToken token,
            out PptPendingPresentationBegin? pendingBegin)
        {
            lock (_gate)
            {
                pendingBegin = null;
                if (Phase != PptPresentationPhase.Ending || !IsCurrentCore(token))
                    return false;

                pendingBegin = _pendingBegin;
                _pendingBegin = null;
                Phase = PptPresentationPhase.Idle;
                Kind = PptPresentationKind.None;
                PresentationKey = null;
                return true;
            }
        }

        public bool AbortStart(PptPresentationSessionToken token)
        {
            lock (_gate)
            {
                if (!IsCurrentCore(token) || Phase != PptPresentationPhase.Starting)
                    return false;

                Phase = PptPresentationPhase.Idle;
                Kind = PptPresentationKind.None;
                PresentationKey = null;
                return true;
            }
        }

        public void Reset()
        {
            lock (_gate)
            {
                Phase = PptPresentationPhase.Idle;
                Kind = PptPresentationKind.None;
                PresentationKey = null;
                _pendingBegin = null;
            }
        }

        private bool IsCurrentCore(PptPresentationSessionToken token) =>
            token.IsValid && token.Generation == Generation && token.Kind == Kind;
    }
}
