using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InkCanvas.ReleaseManager.Localization;
using InkCanvas.ReleaseManager.Models;

namespace InkCanvas.ReleaseManager.Services
{
    internal sealed class WorkflowDispatchPlan
    {
        public string Branch { get; set; }
        public Dictionary<string, string> Inputs { get; set; } = new Dictionary<string, string>();
    }

    internal sealed class ReleaseLaunchService
    {
        private readonly GitHubApiClient _api;
        private readonly ReleaseManagerSettings _settings;

        internal ReleaseLaunchService(GitHubApiClient api, ReleaseManagerSettings settings)
        {
            _api = api;
            _settings = settings;
        }

        internal async Task<ReleaseLaunchContext> BuildContextAsync(
            CancellationToken cancellationToken = default)
        {
            Task<List<GitHubRelease>> releasesTask =
                _api.GetReleasesAsync(_settings.ReleaseRepository, 100, cancellationToken);
            Task<List<GitHubTag>> tagsTask =
                _api.GetTagsAsync(_settings.SourceRepository, 100, cancellationToken);
            Task<GitHubBranch> net10Task =
                _api.GetBranchAsync(_settings.SourceRepository, "net10", cancellationToken);
            Task<GitHubBranch> net6Task =
                _api.GetBranchAsync(_settings.SourceRepository, "net6", cancellationToken);
            await Task.WhenAll(releasesTask, tagsTask, net10Task, net6Task).ConfigureAwait(false);

            var context = new ReleaseLaunchContext
            {
                Releases = releasesTask.Result ?? new List<GitHubRelease>(),
                SourceTags = tagsTask.Result ?? new List<GitHubTag>(),
                Net10Branch = net10Task.Result,
                Net6Branch = net6Task.Result
            };
            context.SuggestedPreviewVersion = ReleaseVersionHelper.SuggestPreReleaseVersion(
                context.Releases,
                context.SourceTags,
                "preview");
            context.SuggestedBetaVersion = ReleaseVersionHelper.SuggestPreReleaseVersion(
                context.Releases,
                context.SourceTags,
                "beta");
            context.SuggestedStableVersion = ReleaseVersionHelper.SuggestStableVersion(
                context.Releases,
                context.SourceTags);
            return context;
        }

        internal static string ValidateRequest(
            ReleaseLaunchRequest request,
            ReleaseLaunchContext context)
        {
            if (request == null)
                return "Release request is empty.";

            switch (request.Route)
            {
                case ReleaseRoute.PreviewTag:
                    if (!ReleaseVersionHelper.ValidatePreviewTagVersion(
                            request.Version,
                            "preview",
                            out string previewError))
                    {
                        return previewError;
                    }
                    if (ReleaseVersionHelper.IsAliasTag(request.Version))
                        return "Preview tag must not contain a runtime alias suffix.";
                    break;

                case ReleaseRoute.BetaTag:
                    if (!ReleaseVersionHelper.ValidatePreviewTagVersion(
                            request.Version,
                            "beta",
                            out string betaError))
                    {
                        return betaError;
                    }
                    if (ReleaseVersionHelper.IsAliasTag(request.Version))
                        return "Beta tag must not contain a runtime alias suffix.";
                    break;

                case ReleaseRoute.StableNet10:
                case ReleaseRoute.StableNet6:
                case ReleaseRoute.JointStableDraft:
                case ReleaseRoute.JointStablePublishTag:
                    if (!ReleaseVersionHelper.ValidateStableVersion(
                            request.Version,
                            out string stableError))
                    {
                        return stableError;
                    }
                    break;
            }

            if (UsesTagRoute(request.Route))
            {
                string effectiveSha = request.RefSha;
                if (string.IsNullOrWhiteSpace(effectiveSha))
                {
                    GitHubBranch branch = request.Route == ReleaseRoute.StableNet6
                        ? context?.Net6Branch
                        : context?.Net10Branch;
                    effectiveSha = branch?.Commit?.Sha;
                }
                if (string.IsNullOrWhiteSpace(effectiveSha) ||
                    effectiveSha.Length < 7)
                {
                    return "A target commit SHA is required for tag-based releases.";
                }
            }

            if (request.Route == ReleaseRoute.StableNet10 ||
                request.Route == ReleaseRoute.StableNet6 ||
                request.Route == ReleaseRoute.JointStableDraft)
            {
                if (!string.Equals(request.Severity, "optional", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(request.Severity, "recommended", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(request.Severity, "required", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(request.Severity, "critical", StringComparison.OrdinalIgnoreCase))
                {
                    return "Policy severity is invalid.";
                }
            }

            return null;
        }

        internal static bool UsesTagRoute(ReleaseRoute route)
        {
            return route == ReleaseRoute.PreviewTag ||
                   route == ReleaseRoute.BetaTag ||
                   route == ReleaseRoute.JointStablePublishTag;
        }

        internal static WorkflowDispatchPlan BuildWorkflowPlan(ReleaseLaunchRequest request)
        {
            request.Version = (request.Version ?? string.Empty).Trim().TrimStart('v', 'V');
            if (request.Route == ReleaseRoute.StableNet10)
            {
                return new WorkflowDispatchPlan
                {
                    Branch = "net10",
                    Inputs = new Dictionary<string, string>
                    {
                        ["version_type"] = "build",
                        ["release_channel"] = "stable",
                        ["release_scope"] = "net10-only",
                        ["draft"] = request.Draft ? "true" : "false",
                        ["release_version"] = request.Version,
                        ["policy_severity"] = request.Severity ?? "optional"
                    }
                };
            }
            if (request.Route == ReleaseRoute.StableNet6)
            {
                return new WorkflowDispatchPlan
                {
                    Branch = "net6",
                    Inputs = new Dictionary<string, string>
                    {
                        ["version_type"] = "build",
                        ["release_scope"] = "net6-only",
                        ["draft"] = request.Draft ? "true" : "false",
                        ["release_version"] = request.Version,
                        ["mirror_version"] = string.Empty
                    }
                };
            }
            if (request.Route == ReleaseRoute.JointStableDraft)
            {
                return new WorkflowDispatchPlan
                {
                    Branch = "net6",
                    Inputs = new Dictionary<string, string>
                    {
                        ["version_type"] = "build",
                        ["release_scope"] = "both",
                        ["draft"] = "true",
                        ["release_version"] = request.Version,
                        ["mirror_version"] = string.Empty
                    }
                };
            }
            return null;
        }

        internal async Task<string> PreflightAsync(
            ReleaseLaunchRequest request,
            ReleaseLaunchContext context,
            CancellationToken cancellationToken = default)
        {
            string validation = ValidateRequest(request, context);
            if (!string.IsNullOrWhiteSpace(validation))
                return validation;

            request.Version = request.Version.Trim().TrimStart('v', 'V');
            GitHubGitRef existingSourceTag = await _api.GetTagRefAsync(
                    _settings.SourceRepository,
                    request.Version,
                    cancellationToken)
                .ConfigureAwait(false);
            GitHubRelease existingRelease = await _api.GetReleaseByTagAsync(
                    _settings.ReleaseRepository,
                    request.Version,
                    cancellationToken)
                .ConfigureAwait(false);

            if (UsesTagRoute(request.Route))
            {
                if (existingSourceTag != null)
                {
                    return "Source tag " + request.Version +
                           " already exists. Published tags are immutable; choose a new version or sequence.";
                }
                if (existingRelease != null)
                {
                    return "Release " + request.Version +
                           " already exists in the release repository. Choose a new version or sequence.";
                }
            }

            if (request.Route == ReleaseRoute.JointStablePublishTag)
            {
                if (existingRelease == null || !existingRelease.Draft)
                {
                    return "Joint stable publishing requires an existing Net6 draft Release with the same version.";
                }
                if (existingRelease.Body == null ||
                    existingRelease.Body.IndexOf(
                        "icc-release-scope: both",
                        StringComparison.OrdinalIgnoreCase) < 0)
                {
                    return "The existing draft was not staged with release_scope=both.";
                }
                bool hasNet6Archive = existingRelease.Assets.Any(asset =>
                    asset.Name.StartsWith(
                        "InkCanvasForClass.CE." + request.Version,
                        StringComparison.OrdinalIgnoreCase) &&
                    asset.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                    asset.Name.IndexOf("-net10", StringComparison.OrdinalIgnoreCase) < 0);
                if (!hasNet6Archive)
                    return "The Net6 draft does not contain a Net6 archive yet.";
            }
            else if (!UsesTagRoute(request.Route) && existingRelease != null && !existingRelease.Draft)
            {
                return "Release " + request.Version + " is already published. Workflow dispatch is only valid for a new version or an existing draft.";
            }

            return null;
        }

        internal async Task<ReleaseActionResult> ExecuteAsync(
            ReleaseLaunchRequest request,
            ReleaseLaunchContext context,
            CancellationToken cancellationToken = default)
        {
            string preflightError = await PreflightAsync(request, context, cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(preflightError))
                throw new InvalidOperationException(preflightError);

            if (UsesTagRoute(request.Route))
            {
                GitHubBranch branch = request.Route == ReleaseRoute.StableNet6
                    ? context.Net6Branch
                    : context.Net10Branch;
                string sha = string.IsNullOrWhiteSpace(request.RefSha)
                    ? branch?.Commit?.Sha
                    : request.RefSha.Trim();
                request.RefSha = sha;
                await _api.CreateTagAsync(
                        _settings.SourceRepository,
                        request.Version,
                        sha,
                        cancellationToken)
                    .ConfigureAwait(false);
                string tagUrl = "https://github.com/" + _settings.SourceRepository +
                                "/releases/tag/" + Uri.EscapeDataString(request.Version);
                return new ReleaseActionResult
                {
                    Summary = Loc.Format("ReleaseAction_TagCreated", request.Version),
                    Url = tagUrl
                };
            }

            WorkflowDispatchPlan plan = BuildWorkflowPlan(request);
            await _api.DispatchWorkflowAsync(
                    _settings.SourceRepository,
                    _settings.WorkflowFile,
                    plan.Branch,
                    plan.Inputs,
                    cancellationToken)
                .ConfigureAwait(false);
            string actionsUrl = "https://github.com/" + _settings.SourceRepository +
                                "/actions/workflows/" + Uri.EscapeDataString(_settings.WorkflowFile);
            return new ReleaseActionResult
            {
                Summary = Loc.Format("ReleaseAction_WorkflowDispatched", plan.Branch),
                Url = actionsUrl
            };
        }
    }
}
