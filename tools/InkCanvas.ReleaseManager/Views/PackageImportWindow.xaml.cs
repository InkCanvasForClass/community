using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using InkCanvas.ReleaseManager.Localization;
using InkCanvas.ReleaseManager.Models;
using InkCanvas.ReleaseManager.Services;
using InkCanvas.ReleaseManager.ViewModels;

namespace InkCanvas.ReleaseManager.Views
{
    public partial class PackageImportWindow : Window
    {
        private readonly GitHubApiClient _api;
        private CancellationTokenSource _hashCancellation;

        internal PackageImportWindow(
            GitHubApiClient api,
            IEnumerable<ReleaseRowViewModel> releases)
        {
            InitializeComponent();
            _api = api;
            List<ReleaseRowViewModel> options = (releases ?? Enumerable.Empty<ReleaseRowViewModel>())
                .Where(release => release.ManifestAsset != null)
                .ToList();
            ReleaseCombo.ItemsSource = options;
            ReleaseCombo.SelectedIndex = options.Count > 0 ? 0 : -1;
            Closed += (_, _) => CancelHash();
            if (options.Count == 0)
            {
                ErrorText.Text = Loc.Get("PackageImport_NoReleases");
                ErrorText.Visibility = Visibility.Visible;
            }
        }

        internal PackageImportSelection Selection { get; private set; }

        private async void ReleaseCombo_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            if (!(ReleaseCombo.SelectedItem is ReleaseRowViewModel release))
            {
                AddButton.IsEnabled = false;
                return;
            }

            VersionBox.Text = release.Version;
            ReleaseTagBox.Text = release.TagName;
            ManifestBox.Text = release.ManifestAsset.Name;
            ShaBox.Text = string.Empty;
            AddButton.IsEnabled = false;
            ErrorText.Visibility = Visibility.Collapsed;
            CancelHash();
            _hashCancellation = new CancellationTokenSource();
            CancellationToken token = _hashCancellation.Token;
            try
            {
                string hash = ExtractDigest(release.ManifestAsset.Digest);
                if (string.IsNullOrWhiteSpace(hash))
                {
                    HashStatusText.Text = Loc.Get("PackageImport_Downloading");
                    byte[] bytes = await _api.DownloadBytesAsync(
                        release.ManifestAsset.DownloadUrl,
                        32 * 1024 * 1024,
                        token);
                    hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                }
                token.ThrowIfCancellationRequested();
                ShaBox.Text = hash;
                HashStatusText.Text = Loc.Get("PackageImport_HashReady");
                AddButton.IsEnabled = true;
            }
            catch (OperationCanceledException)
            {
                // A newer release selection replaced this calculation.
            }
            catch (Exception ex)
            {
                HashStatusText.Text = Loc.Get("PackageImport_HashFailed");
                ErrorText.Text = ex.Message;
                ErrorText.Visibility = Visibility.Visible;
            }
        }

        private void AddButton_Click(object sender, RoutedEventArgs e)
        {
            string version = (VersionBox.Text ?? string.Empty).Trim();
            string tag = (ReleaseTagBox.Text ?? string.Empty).Trim();
            string manifest = (ManifestBox.Text ?? string.Empty).Trim();
            string sha = (ShaBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(version) ||
                string.IsNullOrWhiteSpace(tag) ||
                string.IsNullOrWhiteSpace(manifest) ||
                sha.Length != 64 ||
                sha.Any(character => !Uri.IsHexDigit(character)))
            {
                ErrorText.Text = Loc.Get("PackageImport_ErrorInvalid");
                ErrorText.Visibility = Visibility.Visible;
                return;
            }

            Selection = new PackageImportSelection
            {
                Version = version,
                ReleaseTag = tag,
                Manifest = manifest,
                ManifestSha256 = sha.ToLowerInvariant()
            };
            DialogResult = true;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            CancelHash();
            DialogResult = false;
        }

        private void CancelHash()
        {
            try
            {
                _hashCancellation?.Cancel();
                _hashCancellation?.Dispose();
            }
            catch
            {
                // Ignore cancellation cleanup failures.
            }
            _hashCancellation = null;
        }

        private static string ExtractDigest(string digest)
        {
            if (string.IsNullOrWhiteSpace(digest))
                return null;
            string value = digest.Trim();
            const string prefix = "sha256:";
            if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return null;
            string hash = value.Substring(prefix.Length).ToLowerInvariant();
            return hash.Length == 64 && hash.All(Uri.IsHexDigit) ? hash : null;
        }
    }
}
