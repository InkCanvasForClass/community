using Ink_Canvas.Helpers;
using Ink_Canvas.Windows;
using System;
using System.ComponentModel;
using System.IO;
using System.Windows;
using MessageBox = HandyControl.Controls.MessageBox;

namespace Ink_Canvas
{
    /// <summary>
    /// Interaction logic for NamesInputWindow.xaml
    /// </summary>
    public partial class NamesInputWindow : HandyChromeWindow
    {
        public NamesInputWindow()
        {
            InitializeComponent();
            ApplyChromeAppearance(MainWindow.Settings);
            AnimationsHelper.ShowWithSlideFromBottomAndFade(this, 0.25);
        }

        string originText = "";

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            if (File.Exists(Path.Combine(App.RootPath, "Names.txt")))
            {
                TextBoxNames.Text = File.ReadAllText(Path.Combine(App.RootPath, "Names.txt"));
                originText = TextBoxNames.Text;
            }
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            if (originText != TextBoxNames.Text)
            {
                var result = MessageBox.Show(Properties.RandomStrings.Random_NamesInput_SaveConfirm, Properties.RandomStrings.Random_NamesInput_Title, MessageBoxButton.YesNo);
                if (result == MessageBoxResult.Yes)
                {
                    var path = Path.Combine(App.RootPath, "Names.txt");
                    ProcessProtectionManager.WithWriteAccess(path, () =>
                    {
                        File.WriteAllText(path, TextBoxNames.Text);
                    });
                }
            }
        }

        private void Button_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

    }
}
