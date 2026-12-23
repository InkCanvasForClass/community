using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Windows;
using System.Windows.Threading;

namespace Ink_Canvas.Windows
{
    public partial class RosterNamePromptWindow : HandyChromeWindow
    {
        public string ResultName { get; private set; }

        public RosterNamePromptWindow(string title, string prompt, string defaultValue)
        {
            InitializeComponent();
            Title = title ?? string.Empty;
            PromptText.Text = prompt ?? string.Empty;
            NameBox.Text = defaultValue ?? string.Empty;
            ApplyChromeAppearance(SettingsManager.Settings);
            Loaded += OnLoaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            Dispatcher.BeginInvoke(
                new Action(() =>
                {
                    NameBox.Focus();
                    NameBox.SelectAll();
                }),
                DispatcherPriority.Input);
        }

        private void OkButton_Click(object sender, RoutedEventArgs e)
        {
            string name = (NameBox.Text ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                MessageBoxHelper.Show(
                    this,
                    RandomStrings.Random_Roster_EmptyName,
                    Title,
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                NameBox.Focus();
                NameBox.SelectAll();
                return;
            }

            ResultName = name;
            DialogResult = true;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
