using System;
using System.IO;
using System.Text.Json;
using InkCanvas.ReleaseManager.Models;

namespace InkCanvas.ReleaseManager.Services
{
    internal sealed class ReleaseManagerSettingsStore
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        internal string SettingsPath =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "InkCanvas",
                "ReleaseManager",
                "settings.json");

        internal ReleaseManagerSettings Load()
        {
            ReleaseManagerSettings settings = null;
            try
            {
                if (File.Exists(SettingsPath))
                {
                    settings = JsonSerializer.Deserialize<ReleaseManagerSettings>(
                        File.ReadAllText(SettingsPath),
                        JsonOptions);
                }
            }
            catch
            {
                settings = null;
            }

            settings ??= new ReleaseManagerSettings();
            Normalize(settings);

            string environmentClientId =
                Environment.GetEnvironmentVariable("INKCANVAS_GITHUB_CLIENT_ID");
            if (!string.IsNullOrWhiteSpace(environmentClientId))
            {
                settings.OAuthClientId = environmentClientId.Trim();
            }
            return settings;
        }

        internal void Save(ReleaseManagerSettings settings)
        {
            if (settings == null)
                return;
            Normalize(settings);
            string directory = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);
            string tempPath = SettingsPath + ".tmp";
            File.WriteAllText(
                tempPath,
                JsonSerializer.Serialize(settings, JsonOptions),
                new System.Text.UTF8Encoding(false));
            File.Move(tempPath, SettingsPath, overwrite: true);
        }

        internal static void Normalize(ReleaseManagerSettings settings)
        {
            settings.SourceRepository = NormalizeRepository(
                settings.SourceRepository,
                "InkCanvasForClass/community");
            settings.ReleaseRepository = NormalizeRepository(
                settings.ReleaseRepository,
                "InkCanvasForClass/community-release");
            settings.PolicyBranch = string.IsNullOrWhiteSpace(settings.PolicyBranch)
                ? "update-policy"
                : settings.PolicyBranch.Trim();
            settings.WorkflowFile = string.IsNullOrWhiteSpace(settings.WorkflowFile)
                ? "prerelease.yml"
                : settings.WorkflowFile.Trim();
            settings.LastPolicyPath = string.IsNullOrWhiteSpace(settings.LastPolicyPath)
                ? "preview/net10.json"
                : settings.LastPolicyPath.Trim();
            settings.OAuthClientId = string.IsNullOrWhiteSpace(settings.OAuthClientId)
                ? GitHubAuthService.DefaultClientId
                : settings.OAuthClientId.Trim();
            settings.DeveloperPlatformBaseUrl = string.IsNullOrWhiteSpace(settings.DeveloperPlatformBaseUrl)
                ? "https://dev-api.dy.ci/api"
                : settings.DeveloperPlatformBaseUrl.Trim().TrimEnd('/');
            settings.DeveloperPlatformSiteUrl = string.IsNullOrWhiteSpace(settings.DeveloperPlatformSiteUrl)
                ? "https://developer.dy.ci"
                : settings.DeveloperPlatformSiteUrl.Trim().TrimEnd('/');
            settings.DeveloperSoftwareId = string.IsNullOrWhiteSpace(settings.DeveloperSoftwareId)
                ? "7ee6a502"
                : settings.DeveloperSoftwareId.Trim();
            settings.DeveloperServiceName = string.IsNullOrWhiteSpace(settings.DeveloperServiceName)
                ? "ICC-CE"
                : settings.DeveloperServiceName.Trim();
            settings.AnnouncementToken = string.IsNullOrWhiteSpace(settings.AnnouncementToken)
                ? "092fb28012b3985e2b84341c0643eab0"
                : settings.AnnouncementToken.Trim();

            string environmentApi = Environment.GetEnvironmentVariable(
                "INKCANVAS_DEVELOPER_PLATFORM_API");
            if (!string.IsNullOrWhiteSpace(environmentApi))
                settings.DeveloperPlatformBaseUrl = environmentApi.Trim().TrimEnd('/');
            string environmentSoftware = Environment.GetEnvironmentVariable(
                "INKCANVAS_DEVELOPER_SOFTWARE_ID");
            if (!string.IsNullOrWhiteSpace(environmentSoftware))
                settings.DeveloperSoftwareId = environmentSoftware.Trim();
            string environmentAnnouncementToken = Environment.GetEnvironmentVariable(
                "INKCANVAS_ANNOUNCEMENT_TOKEN");
            if (!string.IsNullOrWhiteSpace(environmentAnnouncementToken))
                settings.AnnouncementToken = environmentAnnouncementToken.Trim();
        }

        private static string NormalizeRepository(string value, string fallback)
        {
            string[] parts = (value ?? string.Empty)
                .Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length == 2
                ? parts[0].Trim() + "/" + parts[1].Trim()
                : fallback;
        }
    }
}
