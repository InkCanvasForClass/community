using System;
using System.Linq;
using System.Windows;
using InkCanvas.ReleaseManager.Services;
using InkCanvas.ReleaseManager.ViewModels;

namespace InkCanvas.ReleaseManager
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            bool demoMode = e.Args.Any(argument =>
                string.Equals(argument, "--demo", StringComparison.OrdinalIgnoreCase));
            var viewModel = new MainViewModel(
                new GitHubApiClient(),
                new GitHubAuthService(),
                new CredentialStore(),
                new ReleaseManagerSettingsStore(),
                demoMode);
            var window = new MainWindow(viewModel);
            MainWindow = window;
            window.Show();
        }
    }
}
