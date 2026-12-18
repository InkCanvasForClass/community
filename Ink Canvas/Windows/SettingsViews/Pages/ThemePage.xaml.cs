using System.Windows.Controls;
using SettingsPageBase = Ink_Canvas.Windows.SettingsViews.Handy.SettingsPage;

namespace Ink_Canvas.Windows.SettingsViews.Pages
{
    public partial class ThemePage : SettingsPageBase
    {
        public ThemePage()
        {
            InitializeComponent();
        }

        public void SelectSection(string sectionKey)
        {
            ThemeTabControl.SelectedIndex =
                string.Equals(sectionKey, "market", System.StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            if (ThemeTabControl.SelectedIndex == 0)
                EmbeddedThemePage.RefreshThemes();
        }

        public void RefreshEmbeddedThemes()
        {
            EmbeddedThemePage.RefreshThemes();
        }

        private void ThemeTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, ThemeTabControl)) return;
            if (ThemeTabControl.SelectedIndex == 0 && EmbeddedThemePage != null)
                EmbeddedThemePage.RefreshThemes();
        }
    }
}
