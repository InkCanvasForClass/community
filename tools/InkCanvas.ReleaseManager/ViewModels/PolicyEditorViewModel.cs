using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Ink_Canvas.Helpers;
using InkCanvas.ReleaseManager.Localization;
using InkCanvas.ReleaseManager.Models;
using InkCanvas.ReleaseManager.Services;

namespace InkCanvas.ReleaseManager.ViewModels
{
    internal abstract class PolicyChildEditor : ObservableObject
    {
        public event EventHandler Changed;

        protected bool SetField<T>(
            ref T field,
            T value,
            string propertyName,
            params string[] dependentPropertyNames)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return false;
            field = value;
            OnPropertyChanged(propertyName);
            if (dependentPropertyNames != null)
            {
                foreach (string dependentPropertyName in dependentPropertyNames)
                    OnPropertyChanged(dependentPropertyName);
            }
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
    }

    internal sealed class PolicyStepEditor : PolicyChildEditor
    {
        private string _id;
        private string _minInclusive;
        private string _maxExclusive;
        private string _target;
        private string _severity;
        private string _reason;
        private string _targetRuntime;
        private string _deadlineText;

        internal PolicyStepEditor(
            string id,
            string minInclusive,
            string maxExclusive,
            string target,
            string severity,
            string reason,
            string targetRuntime,
            string deadlineText)
        {
            _id = id ?? string.Empty;
            _minInclusive = minInclusive ?? string.Empty;
            _maxExclusive = maxExclusive ?? string.Empty;
            _target = target ?? string.Empty;
            _severity = severity ?? "optional";
            _reason = reason ?? string.Empty;
            _targetRuntime = targetRuntime ?? string.Empty;
            _deadlineText = deadlineText ?? string.Empty;
        }

        public string Id
        {
            get => _id;
            set => SetField(ref _id, value ?? string.Empty, nameof(Id));
        }

        public string MinInclusive
        {
            get => _minInclusive;
            set => SetField(
                ref _minInclusive,
                value ?? string.Empty,
                nameof(MinInclusive),
                nameof(RangeDescription),
                nameof(HumanSummary));
        }

        public string MaxExclusive
        {
            get => _maxExclusive;
            set => SetField(
                ref _maxExclusive,
                value ?? string.Empty,
                nameof(MaxExclusive),
                nameof(RangeDescription),
                nameof(HumanSummary));
        }

        public string Target
        {
            get => _target;
            set => SetField(
                ref _target,
                value ?? string.Empty,
                nameof(Target),
                nameof(HumanSummary));
        }

        public string Severity
        {
            get => _severity;
            set => SetField(
                ref _severity,
                value ?? string.Empty,
                nameof(Severity),
                nameof(SeverityLabel),
                nameof(HumanSummary));
        }

        public string Reason
        {
            get => _reason;
            set => SetField(ref _reason, value ?? string.Empty, nameof(Reason));
        }

        public string TargetRuntime
        {
            get => _targetRuntime;
            set => SetField(
                ref _targetRuntime,
                value ?? string.Empty,
                nameof(TargetRuntime),
                nameof(HumanSummary));
        }

        public string DeadlineText
        {
            get => _deadlineText;
            set => SetField(
                ref _deadlineText,
                value ?? string.Empty,
                nameof(DeadlineText),
                nameof(HumanSummary));
        }

        public string RangeText =>
            "[" + (string.IsNullOrWhiteSpace(MinInclusive) ? "-∞" : MinInclusive) +
            ", " + (string.IsNullOrWhiteSpace(MaxExclusive) ? "+∞" : MaxExclusive) + ")";

        public string RangeDescription
        {
            get
            {
                string minimum = (MinInclusive ?? string.Empty).Trim();
                string maximum = (MaxExclusive ?? string.Empty).Trim();
                if (!string.IsNullOrWhiteSpace(minimum) && !string.IsNullOrWhiteSpace(maximum))
                    return Loc.Format("Policy_Range_Both", minimum, maximum);
                if (!string.IsNullOrWhiteSpace(minimum))
                    return Loc.Format("Policy_Range_MinOnly", minimum);
                if (!string.IsNullOrWhiteSpace(maximum))
                    return Loc.Format("Policy_Range_MaxOnly", maximum);
                return Loc.Get("Policy_Range_Any");
            }
        }

        public string SeverityLabel
        {
            get
            {
                string severity = (Severity ?? string.Empty).Trim();
                if (string.Equals(severity, "optional", StringComparison.OrdinalIgnoreCase))
                    return Loc.Get("Severity_Optional");
                if (string.Equals(severity, "recommended", StringComparison.OrdinalIgnoreCase))
                    return Loc.Get("Severity_Recommended");
                if (string.Equals(severity, "required", StringComparison.OrdinalIgnoreCase))
                    return Loc.Get("Severity_Required");
                if (string.Equals(severity, "critical", StringComparison.OrdinalIgnoreCase))
                    return Loc.Get("Severity_Critical");
                return string.IsNullOrWhiteSpace(severity)
                    ? Loc.Get("Policy_SeverityUnset")
                    : severity;
            }
        }

        public string HumanSummary
        {
            get
            {
                string target = string.IsNullOrWhiteSpace(Target)
                    ? Loc.Get("Policy_StepTargetMissing")
                    : Target.Trim();
                string summary = Loc.Format(
                    "Policy_StepSummary",
                    RangeDescription,
                    target,
                    SeverityLabel);
                if (!string.IsNullOrWhiteSpace(TargetRuntime))
                {
                    summary += " · " +
                               Loc.Format("Policy_StepRuntimeSuffix", TargetRuntime.Trim());
                }
                if (!string.IsNullOrWhiteSpace(DeadlineText))
                {
                    summary += " · " +
                               Loc.Format("Policy_StepDeadlineSuffix", DeadlineText.Trim());
                }
                return summary;
            }
        }
    }

    internal sealed class PolicyPackageEditor : PolicyChildEditor
    {
        private string _version;
        private string _releaseTag;
        private string _manifest;
        private string _manifestSha256;

        internal PolicyPackageEditor(
            string version,
            string releaseTag,
            string manifest,
            string manifestSha256)
        {
            _version = version ?? string.Empty;
            _releaseTag = releaseTag ?? string.Empty;
            _manifest = manifest ?? string.Empty;
            _manifestSha256 = manifestSha256 ?? string.Empty;
        }

        public string Version
        {
            get => _version;
            set => SetField(ref _version, value ?? string.Empty, nameof(Version));
        }

        public string ReleaseTag
        {
            get => _releaseTag;
            set => SetField(ref _releaseTag, value ?? string.Empty, nameof(ReleaseTag));
        }

        public string Manifest
        {
            get => _manifest;
            set => SetField(ref _manifest, value ?? string.Empty, nameof(Manifest));
        }

        public string ManifestSha256
        {
            get => _manifestSha256;
            set => SetField(ref _manifestSha256, value ?? string.Empty, nameof(ManifestSha256));
        }
    }

    internal sealed class RevokedVersionEditor : PolicyChildEditor
    {
        private string _version;

        internal RevokedVersionEditor(string version)
        {
            _version = version ?? string.Empty;
        }

        public string Version
        {
            get => _version;
            set => SetField(ref _version, value ?? string.Empty, nameof(Version));
        }
    }

    internal sealed class DeviceOverrideEditor : PolicyChildEditor
    {
        private string _deviceHash;
        private string _target;
        private string _severity;
        private string _reason;
        private string _targetRuntime;
        private string _deadlineText;
        private bool _allowDowngrade;

        internal DeviceOverrideEditor(
            string deviceHash,
            string target,
            string severity,
            string reason,
            string targetRuntime,
            string deadlineText,
            bool allowDowngrade)
        {
            _deviceHash = deviceHash ?? string.Empty;
            _target = target ?? string.Empty;
            _severity = severity ?? "optional";
            _reason = reason ?? string.Empty;
            _targetRuntime = targetRuntime ?? string.Empty;
            _deadlineText = deadlineText ?? string.Empty;
            _allowDowngrade = allowDowngrade;
        }

        public string DeviceHash
        {
            get => _deviceHash;
            set => SetField(ref _deviceHash, value ?? string.Empty, nameof(DeviceHash));
        }

        public string Target
        {
            get => _target;
            set => SetField(ref _target, value ?? string.Empty, nameof(Target));
        }

        public string Severity
        {
            get => _severity;
            set => SetField(ref _severity, value ?? string.Empty, nameof(Severity));
        }

        public string Reason
        {
            get => _reason;
            set => SetField(ref _reason, value ?? string.Empty, nameof(Reason));
        }

        public string TargetRuntime
        {
            get => _targetRuntime;
            set => SetField(ref _targetRuntime, value ?? string.Empty, nameof(TargetRuntime));
        }

        public string DeadlineText
        {
            get => _deadlineText;
            set => SetField(ref _deadlineText, value ?? string.Empty, nameof(DeadlineText));
        }

        public bool AllowDowngrade
        {
            get => _allowDowngrade;
            set => SetField(ref _allowDowngrade, value, nameof(AllowDowngrade));
        }
    }

    internal sealed class PolicyEditorViewModel : ObservableObject
    {
        private readonly PolicyFileDescriptor _descriptor;
        private PolicyFileSnapshot _snapshot;
        private bool _suppressRefresh;
        private string _originalNormalizedJson = string.Empty;
        private UpdatePolicyDocument _lastDocument;
        private string _revisionText;
        private string _issuedAtText;
        private string _expiresAtText;
        private string _latest;
        private string _rolloutPercentText;
        private string _minimumUpdaterVersionText;
        private string _validationError;
        private string _jsonPreview = string.Empty;
        private string _loadError;
        private bool _isDirty;
        private bool _isValid;
        private string _testCurrentVersion;
        private string _testDeviceId = string.Empty;
        private string _testNowText;
        private string _testDeviceHash = string.Empty;
        private string _simulationStatusLabel = string.Empty;
        private string _simulationTone = "neutral";
        private string _simulationTargetText = "—";
        private string _simulationSeverityText = "—";
        private string _simulationReasonText = string.Empty;
        private string _simulationPackageText = string.Empty;
        private string _simulationPolicyText = string.Empty;
        private bool _simulationIsMandatory;
        private bool _simulationIsBlocking;
        private string _simulationRouteSummaryText = string.Empty;

        internal PolicyEditorViewModel(
            PolicyFileDescriptor descriptor,
            PolicyFileSnapshot snapshot)
        {
            _descriptor = descriptor;
            _snapshot = snapshot;
            Steps = new ObservableCollection<PolicyStepEditor>();
            Packages = new ObservableCollection<PolicyPackageEditor>();
            RevokedVersions = new ObservableCollection<RevokedVersionEditor>();
            DeviceOverrides = new ObservableCollection<DeviceOverrideEditor>();
            SimulationRoute = new ObservableCollection<PolicySimulationHopViewModel>();
            _testCurrentVersion = descriptor.Track == "net6" ? "1.8.1.8" : "1.8.1.9";
            _testNowText = FormatUtc(DateTimeOffset.UtcNow);
            InitializeFromSnapshot();
        }

        public event EventHandler DocumentChanged;

        public string Channel => _descriptor.Channel;
        public string Track => _descriptor.Track;
        public string FilePath => _descriptor.Path;
        public bool IsSupported => _descriptor.IsSupported;
        public string RemoteSha => _snapshot?.Sha ?? string.Empty;
        public string RemoteShaShort => string.IsNullOrWhiteSpace(RemoteSha)
            ? "—"
            : RemoteSha.Substring(0, Math.Min(8, RemoteSha.Length));
        public bool Exists => _snapshot != null && !string.IsNullOrWhiteSpace(_snapshot.Json);
        public bool CanEdit => IsSupported && Exists && string.IsNullOrWhiteSpace(LoadError);
        public bool CanCommit => CanEdit && IsDirty && IsValid;
        public string LoadError => _loadError;
        public string SchemaVersionText => "1";

        public string RevisionText
        {
            get => _revisionText;
            set => SetPolicyField(ref _revisionText, value, nameof(RevisionText));
        }

        public string IssuedAtText
        {
            get => _issuedAtText;
            set => SetPolicyField(ref _issuedAtText, value, nameof(IssuedAtText));
        }

        public string ExpiresAtText
        {
            get => _expiresAtText;
            set => SetPolicyField(ref _expiresAtText, value, nameof(ExpiresAtText));
        }

        public string Latest
        {
            get => _latest;
            set => SetPolicyField(ref _latest, value, nameof(Latest));
        }

        public string RolloutPercentText
        {
            get => _rolloutPercentText;
            set => SetPolicyField(ref _rolloutPercentText, value, nameof(RolloutPercentText));
        }

        public string MinimumUpdaterVersionText
        {
            get => _minimumUpdaterVersionText;
            set => SetPolicyField(
                ref _minimumUpdaterVersionText,
                value,
                nameof(MinimumUpdaterVersionText));
        }

        public ObservableCollection<PolicyStepEditor> Steps { get; }
        public ObservableCollection<PolicyPackageEditor> Packages { get; }
        public ObservableCollection<RevokedVersionEditor> RevokedVersions { get; }
        public ObservableCollection<DeviceOverrideEditor> DeviceOverrides { get; }
        public ObservableCollection<PolicySimulationHopViewModel> SimulationRoute { get; }

        public bool IsDirty
        {
            get => _isDirty;
            private set
            {
                if (SetProperty(ref _isDirty, value))
                {
                    OnPropertyChanged(nameof(CanCommit));
                    OnPropertyChanged(nameof(DirtyLabel));
                }
            }
        }

        public bool IsValid
        {
            get => _isValid;
            private set
            {
                if (SetProperty(ref _isValid, value))
                {
                    OnPropertyChanged(nameof(CanCommit));
                    OnPropertyChanged(nameof(ValidationSummary));
                }
            }
        }

        public string ValidationError
        {
            get => _validationError;
            private set
            {
                if (SetProperty(ref _validationError, value))
                {
                    OnPropertyChanged(nameof(ValidationSummary));
                }
            }
        }

        public string ValidationSummary =>
            IsValid
                ? Loc.Get("Policy_ValidationPassed")
                : Loc.Format("Policy_ValidationFailed", ValidationError ?? Loc.Get("Policy_ValidationUnknown"));

        public string DirtyLabel =>
            IsDirty ? Loc.Get("Policy_UnsavedChanges") : Loc.Get("Policy_InSync");

        public string JsonPreview
        {
            get => _jsonPreview;
            private set => SetProperty(ref _jsonPreview, value);
        }

        public string TestCurrentVersion
        {
            get => _testCurrentVersion;
            set
            {
                if (SetProperty(ref _testCurrentVersion, value ?? string.Empty))
                    EvaluateDecision();
            }
        }

        public string TestDeviceId
        {
            get => _testDeviceId;
            set
            {
                if (SetProperty(ref _testDeviceId, value ?? string.Empty))
                {
                    TestDeviceHash = string.IsNullOrWhiteSpace(_testDeviceId)
                        ? string.Empty
                        : UpdatePolicyEngine.HashDeviceId(_testDeviceId);
                    EvaluateDecision();
                }
            }
        }

        public string TestNowText
        {
            get => _testNowText;
            set
            {
                if (SetProperty(ref _testNowText, value ?? string.Empty))
                    EvaluateDecision();
            }
        }

        public string TestDeviceHash
        {
            get => _testDeviceHash;
            private set => SetProperty(ref _testDeviceHash, value ?? string.Empty);
        }

        public string SimulationStatusLabel
        {
            get => _simulationStatusLabel;
            private set => SetProperty(ref _simulationStatusLabel, value ?? string.Empty);
        }

        public string SimulationTone
        {
            get => _simulationTone;
            private set => SetProperty(ref _simulationTone, value ?? "neutral");
        }

        public string SimulationTargetText
        {
            get => _simulationTargetText;
            private set => SetProperty(ref _simulationTargetText, value ?? "—");
        }

        public string SimulationSeverityText
        {
            get => _simulationSeverityText;
            private set => SetProperty(ref _simulationSeverityText, value ?? "—");
        }

        public string SimulationReasonText
        {
            get => _simulationReasonText;
            private set => SetProperty(ref _simulationReasonText, value ?? string.Empty);
        }

        public string SimulationPackageText
        {
            get => _simulationPackageText;
            private set => SetProperty(ref _simulationPackageText, value ?? string.Empty);
        }

        public string SimulationPolicyText
        {
            get => _simulationPolicyText;
            private set => SetProperty(ref _simulationPolicyText, value ?? string.Empty);
        }

        public bool SimulationIsMandatory
        {
            get => _simulationIsMandatory;
            private set => SetProperty(ref _simulationIsMandatory, value);
        }

        public bool SimulationIsBlocking
        {
            get => _simulationIsBlocking;
            private set => SetProperty(ref _simulationIsBlocking, value);
        }

        public string SimulationRouteSummaryText
        {
            get => _simulationRouteSummaryText;
            private set => SetProperty(ref _simulationRouteSummaryText, value ?? string.Empty);
        }

        internal UpdatePolicyDocument BuiltDocument => _lastDocument;
        internal PolicyFileSnapshot Snapshot => _snapshot;

        internal void Reload()
        {
            InitializeFromSnapshot();
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(CanCommit));
        }

        internal bool TryBuildCommitJson(out string json, out string error)
        {
            json = null;
            if (!CanEdit)
            {
                error = LoadError ?? Loc.Get("Policy_Error_ReadOnly");
                return false;
            }
            UpdatePolicyDocument document = BuildDocument(out error);
            if (!string.IsNullOrWhiteSpace(error))
                return false;
            json = PolicyJson.Serialize(document);
            return true;
        }

        internal void MarkCommitted(string sha, string json)
        {
            if (_snapshot == null)
                _snapshot = new PolicyFileSnapshot { Descriptor = _descriptor };
            _snapshot.Sha = sha ?? _snapshot.Sha;
            _snapshot.Json = json;
            _snapshot.LoadedAt = DateTimeOffset.Now;
            _originalNormalizedJson = json;
            JsonPreview = json;
            IsDirty = false;
            OnPropertyChanged(nameof(RemoteSha));
            OnPropertyChanged(nameof(RemoteShaShort));
            OnPropertyChanged(nameof(CanEdit));
        }

        internal void AddStep()
        {
            if (!CanEdit)
                return;
            var editor = new PolicyStepEditor(
                NextStepId("step"),
                Latest ?? string.Empty,
                string.Empty,
                Latest ?? string.Empty,
                "optional",
                string.Empty,
                Track,
                string.Empty);
            Attach(editor);
            Steps.Add(editor);
            RefreshDerived();
        }

        internal void DuplicateStep(PolicyStepEditor source)
        {
            if (!CanEdit || source == null)
                return;
            var editor = new PolicyStepEditor(
                NextStepId((string.IsNullOrWhiteSpace(source.Id) ? "step" : source.Id) + "-copy"),
                source.MinInclusive,
                source.MaxExclusive,
                source.Target,
                source.Severity,
                source.Reason,
                source.TargetRuntime,
                source.DeadlineText);
            Attach(editor);
            int index = Steps.IndexOf(source);
            Steps.Insert(index >= 0 ? index + 1 : Steps.Count, editor);
            RefreshDerived();
        }

        internal void RemoveStep(PolicyStepEditor step)
        {
            if (!CanEdit || step == null)
                return;
            Detach(step);
            Steps.Remove(step);
            RefreshDerived();
        }

        internal void AddPackage()
        {
            if (!CanEdit)
                return;
            string latest = (Latest ?? string.Empty).Trim();
            var editor = new PolicyPackageEditor(
                latest,
                latest,
                string.IsNullOrWhiteSpace(latest)
                    ? string.Empty
                    : "InkCanvasForClass.CE." + latest + ".manifest.json",
                string.Empty);
            Attach(editor);
            Packages.Add(editor);
            RefreshDerived();
        }

        internal void RemovePackage(PolicyPackageEditor package)
        {
            if (!CanEdit || package == null)
                return;
            Detach(package);
            Packages.Remove(package);
            RefreshDerived();
        }

        internal void ApplyPackageImport(PackageImportSelection selection)
        {
            if (!CanEdit || selection == null)
                return;
            PolicyPackageEditor target = Packages.FirstOrDefault(editor =>
                string.Equals(
                    (editor.Version ?? string.Empty).Trim(),
                    (selection.Version ?? string.Empty).Trim(),
                    StringComparison.OrdinalIgnoreCase));
            bool added = false;
            if (target == null)
            {
                target = new PolicyPackageEditor(
                    selection.Version,
                    selection.ReleaseTag,
                    selection.Manifest,
                    selection.ManifestSha256);
                Attach(target);
                added = true;
            }

            _suppressRefresh = true;
            target.Version = selection.Version;
            target.ReleaseTag = selection.ReleaseTag;
            target.Manifest = selection.Manifest;
            target.ManifestSha256 = selection.ManifestSha256;
            _suppressRefresh = false;
            if (added)
                Packages.Add(target);
            RefreshDerived();
        }

        internal void AddRevokedVersion()
        {
            if (!CanEdit)
                return;
            var editor = new RevokedVersionEditor(Latest ?? string.Empty);
            Attach(editor);
            RevokedVersions.Add(editor);
            RefreshDerived();
        }

        internal void RemoveRevokedVersion(RevokedVersionEditor editor)
        {
            if (!CanEdit || editor == null)
                return;
            Detach(editor);
            RevokedVersions.Remove(editor);
            RefreshDerived();
        }

        internal void AddDeviceOverride()
        {
            if (!CanEdit)
                return;
            var editor = new DeviceOverrideEditor(
                TestDeviceHash,
                Latest ?? string.Empty,
                "optional",
                string.Empty,
                Track,
                string.Empty,
                false);
            Attach(editor);
            DeviceOverrides.Add(editor);
            RefreshDerived();
        }

        internal void AddDeviceOverrideFromSimulator()
        {
            if (string.IsNullOrWhiteSpace(TestDeviceHash))
                return;
            AddDeviceOverride();
            DeviceOverrides.LastOrDefault()?.DeviceHash = TestDeviceHash;
        }

        internal void RemoveDeviceOverride(DeviceOverrideEditor editor)
        {
            if (!CanEdit || editor == null)
                return;
            Detach(editor);
            DeviceOverrides.Remove(editor);
            RefreshDerived();
        }

        private void InitializeFromSnapshot()
        {
            _suppressRefresh = true;
            ClearChildren();
            _loadError = null;
            DateTimeOffset now = DateTimeOffset.UtcNow;
            SetDefaultFields(now);

            if (_snapshot == null || string.IsNullOrWhiteSpace(_snapshot.Json))
            {
                _loadError = Loc.Get("Policy_Error_Missing");
                _originalNormalizedJson = string.Empty;
                JsonPreview = string.Empty;
                _lastDocument = null;
                _suppressRefresh = false;
                IsDirty = false;
                IsValid = false;
                ValidationError = _loadError;
                EvaluateDecision();
                return;
            }

            try
            {
                UpdatePolicyDocument document = PolicyJson.Deserialize(_snapshot.Json);
                if (document == null)
                    throw new InvalidOperationException("Document is null.");

                RevisionText = document.Revision.ToString(CultureInfo.InvariantCulture);
                IssuedAtText = FormatUtc(document.IssuedAt);
                ExpiresAtText = FormatUtc(document.ExpiresAt);
                Latest = document.Latest ?? string.Empty;
                RolloutPercentText = document.RolloutPercent.HasValue
                    ? document.RolloutPercent.Value.ToString(CultureInfo.InvariantCulture)
                    : string.Empty;
                MinimumUpdaterVersionText = document.MinimumUpdaterVersion ?? string.Empty;

                foreach (UpdatePolicyStep step in document.Steps ?? new List<UpdatePolicyStep>())
                {
                    var editor = new PolicyStepEditor(
                        step?.Id,
                        step?.From?.MinInclusive,
                        step?.From?.MaxExclusive,
                        step?.Target,
                        step?.Severity,
                        step?.Reason,
                        step?.TargetRuntime,
                        step?.Deadline.HasValue == true
                            ? FormatUtc(step.Deadline.Value)
                            : string.Empty);
                    Attach(editor);
                    Steps.Add(editor);
                }

                foreach (KeyValuePair<string, UpdatePolicyPackage> pair in
                         document.Packages ?? new Dictionary<string, UpdatePolicyPackage>())
                {
                    var editor = new PolicyPackageEditor(
                        pair.Key,
                        pair.Value?.ReleaseTag,
                        pair.Value?.Manifest,
                        pair.Value?.ManifestSha256);
                    Attach(editor);
                    Packages.Add(editor);
                }

                foreach (string version in document.RevokedVersions ?? new List<string>())
                {
                    var editor = new RevokedVersionEditor(version);
                    Attach(editor);
                    RevokedVersions.Add(editor);
                }

                foreach (KeyValuePair<string, UpdatePolicyDeviceOverride> pair in
                         document.DeviceOverrides ?? new Dictionary<string, UpdatePolicyDeviceOverride>())
                {
                    var editor = new DeviceOverrideEditor(
                        pair.Key,
                        pair.Value?.Target,
                        pair.Value?.Severity,
                        pair.Value?.Reason,
                        pair.Value?.TargetRuntime,
                        pair.Value?.Deadline.HasValue == true
                            ? FormatUtc(pair.Value.Deadline.Value)
                            : string.Empty,
                        pair.Value?.AllowDowngrade ?? false);
                    Attach(editor);
                    DeviceOverrides.Add(editor);
                }

                _originalNormalizedJson = PolicyJson.Serialize(document);
                JsonPreview = _originalNormalizedJson;
                _lastDocument = document;
            }
            catch (Exception ex)
            {
                _loadError = Loc.Format("Policy_Error_Json", ex.Message);
                _originalNormalizedJson = _snapshot.Json ?? string.Empty;
                JsonPreview = _originalNormalizedJson;
                _lastDocument = null;
            }

            _suppressRefresh = false;
            RefreshDerived();
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(RemoteSha));
            OnPropertyChanged(nameof(RemoteShaShort));
        }

        private void ClearChildren()
        {
            foreach (PolicyStepEditor step in Steps)
                Detach(step);
            Steps.Clear();
            foreach (PolicyPackageEditor package in Packages)
                Detach(package);
            Packages.Clear();
            foreach (RevokedVersionEditor revoked in RevokedVersions)
                Detach(revoked);
            RevokedVersions.Clear();
            foreach (DeviceOverrideEditor device in DeviceOverrides)
                Detach(device);
            DeviceOverrides.Clear();
        }

        private void SetDefaultFields(DateTimeOffset now)
        {
            _revisionText = "1";
            _issuedAtText = FormatUtc(now);
            _expiresAtText = FormatUtc(now.AddDays(180));
            _latest = Track == "net6" ? "1.8.1.8" : "1.8.1.9";
            _rolloutPercentText = "100";
            _minimumUpdaterVersionText = "1.8.1.8";
            _testCurrentVersion = Track == "net6" ? "1.8.1.8" : "1.8.1.9";
            OnPropertyChanged(nameof(RevisionText));
            OnPropertyChanged(nameof(IssuedAtText));
            OnPropertyChanged(nameof(ExpiresAtText));
            OnPropertyChanged(nameof(Latest));
            OnPropertyChanged(nameof(RolloutPercentText));
            OnPropertyChanged(nameof(MinimumUpdaterVersionText));
            OnPropertyChanged(nameof(TestCurrentVersion));
        }

        private void Attach(PolicyChildEditor editor)
        {
            editor.Changed += OnChildChanged;
        }

        private void Detach(PolicyChildEditor editor)
        {
            editor.Changed -= OnChildChanged;
        }

        private void OnChildChanged(object sender, EventArgs e)
        {
            if (!_suppressRefresh)
                RefreshDerived();
        }

        private void SetPolicyField<T>(ref T field, T value, string propertyName)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return;
            field = value;
            OnPropertyChanged(propertyName);
            if (!_suppressRefresh)
                RefreshDerived();
        }

        private void RefreshDerived()
        {
            if (_suppressRefresh)
                return;

            if (!string.IsNullOrWhiteSpace(LoadError))
            {
                IsValid = false;
                ValidationError = LoadError;
                IsDirty = false;
                EvaluateDecision();
                return;
            }

            UpdatePolicyDocument document = BuildDocument(out string error);
            _lastDocument = document;
            string json = PolicyJson.Serialize(document);
            JsonPreview = json;
            IsDirty = !string.Equals(json, _originalNormalizedJson, StringComparison.Ordinal);
            IsValid = string.IsNullOrWhiteSpace(error);
            ValidationError = error;
            OnPropertyChanged(nameof(CanCommit));
            EvaluateDecision();
            DocumentChanged?.Invoke(this, EventArgs.Empty);
        }

        private UpdatePolicyDocument BuildDocument(out string error)
        {
            string firstError = null;
            void Fail(string message)
            {
                if (string.IsNullOrWhiteSpace(firstError))
                    firstError = message;
            }

            if (!long.TryParse(
                    (RevisionText ?? string.Empty).Trim(),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out long revision))
            {
                revision = 0;
                Fail(Loc.Get("Policy_Error_Revision"));
            }

            if (!TryParseUtc(IssuedAtText, out DateTimeOffset issuedAt))
            {
                issuedAt = default;
                Fail(Loc.Get("Policy_Error_IssuedAt"));
            }
            if (!TryParseUtc(ExpiresAtText, out DateTimeOffset expiresAt))
            {
                expiresAt = default;
                Fail(Loc.Get("Policy_Error_ExpiresAt"));
            }

            int? rolloutPercent = null;
            if (!string.IsNullOrWhiteSpace(RolloutPercentText))
            {
                if (!int.TryParse(
                        RolloutPercentText.Trim(),
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out int parsedRollout))
                {
                    Fail(Loc.Get("Policy_Error_Rollout"));
                }
                else
                {
                    rolloutPercent = parsedRollout;
                }
            }

            var document = new UpdatePolicyDocument
            {
                SchemaVersion = 1,
                Channel = Channel,
                Track = Track,
                Revision = revision,
                IssuedAt = issuedAt,
                ExpiresAt = expiresAt,
                Latest = (Latest ?? string.Empty).Trim(),
                RolloutPercent = rolloutPercent,
                MinimumUpdaterVersion = string.IsNullOrWhiteSpace(MinimumUpdaterVersionText)
                    ? null
                    : MinimumUpdaterVersionText.Trim(),
                Steps = new List<UpdatePolicyStep>(),
                RevokedVersions = new List<string>(),
                Packages = new Dictionary<string, UpdatePolicyPackage>(
                    StringComparer.OrdinalIgnoreCase),
                DeviceOverrides = new Dictionary<string, UpdatePolicyDeviceOverride>(
                    StringComparer.OrdinalIgnoreCase)
            };

            foreach (PolicyStepEditor editor in Steps)
            {
                DateTimeOffset? deadline = null;
                if (!string.IsNullOrWhiteSpace(editor.DeadlineText))
                {
                    if (TryParseUtc(editor.DeadlineText, out DateTimeOffset parsedDeadline))
                        deadline = parsedDeadline;
                    else
                        Fail(Loc.Format("Policy_Error_StepDeadline", editor.Id));
                }

                document.Steps.Add(new UpdatePolicyStep
                {
                    Id = (editor.Id ?? string.Empty).Trim(),
                    From = new UpdatePolicyVersionRange
                    {
                        MinInclusive = string.IsNullOrWhiteSpace(editor.MinInclusive)
                            ? null
                            : editor.MinInclusive.Trim(),
                        MaxExclusive = string.IsNullOrWhiteSpace(editor.MaxExclusive)
                            ? null
                            : editor.MaxExclusive.Trim()
                    },
                    Target = (editor.Target ?? string.Empty).Trim(),
                    Severity = (editor.Severity ?? string.Empty).Trim(),
                    Reason = string.IsNullOrWhiteSpace(editor.Reason)
                        ? null
                        : editor.Reason.Trim(),
                    TargetRuntime = string.IsNullOrWhiteSpace(editor.TargetRuntime)
                        ? null
                        : editor.TargetRuntime.Trim(),
                    Deadline = deadline
                });
            }

            foreach (RevokedVersionEditor editor in RevokedVersions)
            {
                if (!string.IsNullOrWhiteSpace(editor.Version))
                    document.RevokedVersions.Add(editor.Version.Trim());
            }

            foreach (PolicyPackageEditor editor in Packages)
            {
                string version = (editor.Version ?? string.Empty).Trim();
                if (document.Packages.ContainsKey(version))
                {
                    Fail(Loc.Format("Policy_Error_DuplicatePackage", version));
                    continue;
                }
                document.Packages[version] = new UpdatePolicyPackage
                {
                    ReleaseTag = (editor.ReleaseTag ?? string.Empty).Trim(),
                    Manifest = (editor.Manifest ?? string.Empty).Trim(),
                    ManifestSha256 = (editor.ManifestSha256 ?? string.Empty).Trim()
                };
            }

            foreach (DeviceOverrideEditor editor in DeviceOverrides)
            {
                string hash = (editor.DeviceHash ?? string.Empty).Trim();
                if (document.DeviceOverrides.ContainsKey(hash))
                {
                    Fail(Loc.Format("Policy_Error_DuplicateDevice", hash));
                    continue;
                }

                DateTimeOffset? deadline = null;
                if (!string.IsNullOrWhiteSpace(editor.DeadlineText))
                {
                    if (TryParseUtc(editor.DeadlineText, out DateTimeOffset parsedDeadline))
                        deadline = parsedDeadline;
                    else
                        Fail(Loc.Format("Policy_Error_DeviceDeadline", hash));
                }

                document.DeviceOverrides[hash] = new UpdatePolicyDeviceOverride
                {
                    Target = (editor.Target ?? string.Empty).Trim(),
                    Severity = (editor.Severity ?? string.Empty).Trim(),
                    Reason = string.IsNullOrWhiteSpace(editor.Reason)
                        ? null
                        : editor.Reason.Trim(),
                    TargetRuntime = string.IsNullOrWhiteSpace(editor.TargetRuntime)
                        ? null
                        : editor.TargetRuntime.Trim(),
                    Deadline = deadline,
                    AllowDowngrade = editor.AllowDowngrade
                };
            }

            bool engineValid = UpdatePolicyEngine.ValidateDocument(
                document,
                Channel,
                Track,
                out string engineError);
            error = firstError ?? (engineValid ? null : engineError);
            return document;
        }

        private void EvaluateDecision()
        {
            if (!IsValid || _lastDocument == null)
            {
                ResetSimulationRoute(string.Empty);
                SetSimulation(
                    Loc.Get("Decision_InvalidPolicy"),
                    "danger",
                    "—",
                    "—",
                    ValidationError ?? LoadError ?? Loc.Get("Decision_NoPolicy"),
                    string.Empty,
                    string.Empty,
                    false,
                    false);
                return;
            }

            if (!ReleaseVersionHelper.TryParseVersion(TestCurrentVersion, out _))
            {
                ResetSimulationRoute(string.Empty);
                SetSimulation(
                    Loc.Get("Decision_InvalidVersion"),
                    "danger",
                    "—",
                    "—",
                    Loc.Get("Policy_Error_TestVersion"),
                    string.Empty,
                    string.Empty,
                    false,
                    false);
                return;
            }

            DateTimeOffset now;
            if (string.IsNullOrWhiteSpace(TestNowText))
                now = DateTimeOffset.UtcNow;
            else if (!TryParseUtc(TestNowText, out now))
            {
                ResetSimulationRoute(string.Empty);
                SetSimulation(
                    Loc.Get("Decision_InvalidTime"),
                    "danger",
                    "—",
                    "—",
                    Loc.Get("Policy_Error_TestTime"),
                    string.Empty,
                    string.Empty,
                    false,
                    false);
                return;
            }

            UpdateChannel channel = Channel == "preview"
                ? UpdateChannel.Preview
                : Channel == "beta"
                    ? UpdateChannel.Beta
                    : UpdateChannel.Release;
            UpdateSimulationPlan plan = UpdateMigrationSimulator.Simulate(
                _lastDocument,
                TestCurrentVersion.Trim(),
                channel,
                Track,
                TestDeviceId,
                now,
                Channel);
            ApplySimulationPlan(plan);
        }

        private void ApplySimulationPlan(UpdateSimulationPlan plan)
        {
            ResetSimulationRoute(string.Empty);
            var routeVersions = new List<string> { plan.StartVersion };
            foreach (UpdateSimulationHop hop in plan.Hops)
            {
                routeVersions.Add(hop.ToVersion);
                string badge;
                string tone;
                string detail;
                if (hop.IsLegacyBridge)
                {
                    badge = Loc.Get("Policy_SimLegacyBridge");
                    tone = "warning";
                    detail = Loc.Format(
                        "Policy_SimLegacyBridgeDetail",
                        plan.RuntimeTrack,
                        hop.ToVersion);
                }
                else
                {
                    badge = SeverityDisplay(hop.Severity);
                    tone = SeverityTone(hop.Severity);
                    detail = hop.Reason ?? string.Empty;
                }
                SimulationRoute.Add(new PolicySimulationHopViewModel(
                    hop.FromVersion,
                    hop.ToVersion,
                    badge,
                    tone,
                    detail));
            }

            string summary = string.Join(" \u2192 ", routeVersions);
            if (plan.TrackMismatch)
            {
                summary += " \u00b7 " + Loc.Format(
                    "Decision_TrackMismatchSummary",
                    plan.RuntimeTrack,
                    Track);
            }
            else if (plan.TerminalDecision != null)
            {
                summary += " \u00b7 " + DecisionStatusText(plan.TerminalDecision.Status);
            }
            else if (plan.RequiresLegacyBridge)
            {
                summary += " \u00b7 " + Loc.Get("Policy_SimLegacyBridge");
            }
            SimulationRouteSummaryText = summary;

            if (plan.TrackMismatch)
            {
                if (plan.RequiresLegacyBridge)
                {
                    SetSimulation(
                        Loc.Get("Decision_LegacyBridgeRequired"),
                        "warning",
                        plan.BridgeVersion,
                        Loc.Get("Policy_SimLegacyBridge"),
                        Loc.Format(
                            "Decision_LegacyBridgeMismatchReason",
                            plan.StartVersion,
                            plan.RuntimeTrack,
                            plan.BridgeVersion,
                            Track),
                        Loc.Get("Decision_LegacyBridgePackage"),
                        Loc.Get("Decision_LegacyBeforePolicy"),
                        true,
                        false);
                }
                else
                {
                    SetSimulation(
                        Loc.Get("Decision_RuntimeMismatch"),
                        "warning",
                        "—",
                        "—",
                        Loc.Format(
                            "Decision_RuntimeMismatchReason",
                            plan.StartVersion,
                            plan.RuntimeTrack,
                            Track),
                        string.Empty,
                        Loc.Format("Decision_Revision", _lastDocument?.Revision ?? 0),
                        false,
                        false);
                }
                return;
            }

            if (plan.RequiresLegacyBridge)
            {
                SetSimulation(
                    Loc.Get("Decision_LegacyBridgeRequired"),
                    "warning",
                    plan.BridgeVersion,
                    Loc.Get("Policy_SimLegacyBridge"),
                    Loc.Format(
                        "Decision_LegacyBridgeReason",
                        plan.StartVersion,
                        plan.RuntimeTrack,
                        plan.BridgeVersion),
                    Loc.Get("Decision_LegacyBridgePackage"),
                    Loc.Get("Decision_LegacyBeforePolicy"),
                    true,
                    false);
                return;
            }

            UpdatePolicyDecision decision =
                plan.FirstPolicyDecision ?? plan.TerminalDecision;
            if (decision == null)
            {
                SetSimulation(
                    Loc.Get("Decision_InvalidPolicy"),
                    "danger",
                    "—",
                    "—",
                    Loc.Get("Decision_NoPolicy"),
                    string.Empty,
                    string.Empty,
                    false,
                    false);
                return;
            }
            ApplyDecisionSimulation(decision);
        }

        private void ApplyDecisionSimulation(UpdatePolicyDecision decision)
        {
            string status = DecisionStatusText(decision.Status);

            string tone;
            if (decision.Status == UpdatePolicyDecisionStatus.UpToDate)
                tone = "success";
            else if (decision.Status == UpdatePolicyDecisionStatus.UpdateAvailable)
            {
                tone = SeverityTone(decision.Severity);
            }
            else if (decision.Status == UpdatePolicyDecisionStatus.NotInRollout ||
                     decision.Status == UpdatePolicyDecisionStatus.NoMatchingStep)
                tone = "warning";
            else
                tone = "danger";

            string target = decision.HasUpdate ? decision.Version : "—";
            string severity = decision.HasUpdate
                ? SeverityDisplay(decision.Severity)
                : "—";
            string reason = decision.Status == UpdatePolicyDecisionStatus.UpToDate
                ? Loc.Get("Decision_NoActionNeeded")
                : decision.Reason ?? decision.Error ?? string.Empty;
            string package = decision.Package == null
                ? Loc.Get("Decision_NoPackage")
                : Loc.Format(
                    "Decision_PackageSummary",
                    decision.Package.ReleaseTag,
                    decision.Package.Manifest);
            string revision = Loc.Format("Decision_Revision", decision.PolicyRevision);

            SetSimulation(
                status,
                tone,
                target,
                severity,
                reason,
                package,
                revision,
                decision.IsMandatory,
                decision.IsBlocking);
        }

        private static string DecisionStatusText(UpdatePolicyDecisionStatus status)
        {
            return status switch
            {
                UpdatePolicyDecisionStatus.UpToDate => Loc.Get("Decision_UpToDate"),
                UpdatePolicyDecisionStatus.UpdateAvailable => Loc.Get("Decision_UpdateAvailable"),
                UpdatePolicyDecisionStatus.NotInRollout => Loc.Get("Decision_NotInRollout"),
                UpdatePolicyDecisionStatus.NoMatchingStep => Loc.Get("Decision_NoMatchingStep"),
                UpdatePolicyDecisionStatus.RevokedWithoutRoute => Loc.Get("Decision_Revoked"),
                UpdatePolicyDecisionStatus.UpdaterTooOld => Loc.Get("Decision_UpdaterTooOld"),
                UpdatePolicyDecisionStatus.Expired => Loc.Get("Decision_Expired"),
                _ => Loc.Get("Decision_InvalidPolicy")
            };
        }

        private void ResetSimulationRoute(string summary)
        {
            SimulationRoute.Clear();
            SimulationRouteSummaryText = summary ?? string.Empty;
        }

        private void SetSimulation(
            string status,
            string tone,
            string target,
            string severity,
            string reason,
            string package,
            string revision,
            bool mandatory,
            bool blocking)
        {
            SimulationStatusLabel = status;
            SimulationTone = tone;
            SimulationTargetText = target;
            SimulationSeverityText = severity;
            SimulationReasonText = reason;
            SimulationPackageText = package;
            SimulationPolicyText = revision;
            SimulationIsMandatory = mandatory;
            SimulationIsBlocking = blocking;
        }

        private string NextStepId(string prefix)
        {
            string candidate = prefix;
            int suffix = 2;
            while (Steps.Any(step =>
                       string.Equals(step.Id, candidate, StringComparison.OrdinalIgnoreCase)))
            {
                candidate = prefix + "-" + suffix.ToString(CultureInfo.InvariantCulture);
                suffix++;
            }
            return candidate;
        }

        private static string SeverityDisplay(UpdatePolicySeverity severity)
        {
            string key = severity switch
            {
                UpdatePolicySeverity.Recommended => "Severity_Recommended",
                UpdatePolicySeverity.Required => "Severity_Required",
                UpdatePolicySeverity.Critical => "Severity_Critical",
                _ => "Severity_Optional"
            };
            return Loc.Get(key);
        }

        private static string SeverityTone(UpdatePolicySeverity severity)
        {
            return severity switch
            {
                UpdatePolicySeverity.Critical => "danger",
                UpdatePolicySeverity.Required => "warning",
                UpdatePolicySeverity.Recommended => "accent",
                _ => "info"
            };
        }

        private static bool TryParseUtc(string text, out DateTimeOffset value)
        {
            value = default;
            if (string.IsNullOrWhiteSpace(text))
                return false;
            if (!DateTimeOffset.TryParse(
                    text.Trim(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal,
                    out DateTimeOffset parsed))
            {
                return false;
            }
            value = parsed.ToUniversalTime();
            return true;
        }

        private static string FormatUtc(DateTimeOffset value)
        {
            return value.ToUniversalTime().ToString(
                "yyyy-MM-dd'T'HH:mm:ss'Z'",
                CultureInfo.InvariantCulture);
        }
    }
}
