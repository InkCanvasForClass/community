using Ink_Canvas.Helpers;
using Ink_Canvas.Windows;
using Ink_Canvas.Windows.SettingsViews.Pages;
using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace InkCanvas.Calibration.Tests
{
    internal static class DialogInfrastructureTests
    {
        public static void RunAll()
        {
            VerifyPlainLabelStyleOverride();
            VerifyHandyControlLayoutOverrides();
            VerifyPromptWindowConstruction();
            VerifyNonBlockingAutoClose();
            VerifySynchronousDialog();
            Console.WriteLine("PASS DialogInfrastructure");
        }

        private static void VerifyPlainLabelStyleOverride()
        {
            var app = Application.Current;
            var overrideDictionary = new ResourceDictionary
            {
                Source = new Uri(
                    "/InkCanvasForClass;component/Resources/HandyControlOverrides.xaml",
                    UriKind.Relative)
            };
            app.Resources.MergedDictionaries.Add(overrideDictionary);
            try
            {
                var style = app.TryFindResource(typeof(Label)) as Style;
                Check(style != null, "App-level Label override style was not found.");

                var label = new Label
                {
                    Content = "Label probe",
                    Style = style
                };
                label.Measure(new Size(200, 100));
                label.Arrange(new Rect(0, 0, 200, 100));
                label.ApplyTemplate();

                Check(label.BorderThickness == default,
                    "Plain Label override must not draw a border.");
                Check(label.Padding == default,
                    "Plain Label override must not add label-box padding.");
                Check(double.IsNaN(label.Height),
                    "Plain Label override must not force a fixed control height.");
                Check(VisualTreeHelper.GetChildrenCount(label) == 1 &&
                      VisualTreeHelper.GetChild(label, 0) is Border border &&
                      border.BorderThickness == default,
                    "Plain Label template still renders a HandyControls label border.");
            }
            finally
            {
                app.Resources.MergedDictionaries.Remove(overrideDictionary);
            }
        }

        private static void VerifyHandyControlLayoutOverrides()
        {
            var app = Application.Current;
            var overrideDictionary = new ResourceDictionary
            {
                Source = new Uri(
                    "/InkCanvasForClass;component/Resources/HandyControlOverrides.xaml",
                    UriKind.Relative)
            };
            app.Resources.MergedDictionaries.Add(overrideDictionary);
            var hadConverter = app.Resources.Contains("BooleanToVisibilityConverter");
            var previousConverter = hadConverter ? app.Resources["BooleanToVisibilityConverter"] : null;
            app.Resources["BooleanToVisibilityConverter"] = new BooleanToVisibilityConverter();
            try
            {
                var button = new Button
                {
                    Content = new Border { Width = 80, Height = 50 }
                };
                button.Measure(new Size(300, 300));
                Check(button.DesiredSize.Height >= 50,
                    "HandyControls Button override still fixes height and clips tall content.");
                Check(button.HorizontalAlignment == HorizontalAlignment.Stretch &&
                      button.VerticalAlignment == VerticalAlignment.Stretch,
                    "HandyControls Button override still centers buttons instead of preserving WPF stretch alignment.");

                var explicitHeightButton = new Button
                {
                    Content = "Tiny",
                    Height = 13
                };
                explicitHeightButton.Measure(new Size(100, 100));
                Check(Math.Abs(explicitHeightButton.Height - 13) < 0.01 &&
                      explicitHeightButton.DesiredSize.Height <= 13.01,
                    "Button layout override added a minimum height that breaks explicitly sized controls.");

                var toggle = new ToggleButton
                {
                    Content = new Border { Width = 80, Height = 44 }
                };
                toggle.Measure(new Size(300, 300));
                Check(toggle.DesiredSize.Height >= 44,
                    "HandyControls ToggleButton override still fixes height and clips tall content.");

                var repeat = new RepeatButton
                {
                    Content = new Border { Width = 80, Height = 40 }
                };
                repeat.Measure(new Size(300, 300));
                Check(repeat.DesiredSize.Height >= 40,
                    "HandyControls RepeatButton override still fixes height and clips tall content.");

                var radio = new RadioButton { Content = "Radio" };
                Check(radio.HorizontalAlignment == HorizontalAlignment.Stretch &&
                      radio.VerticalAlignment == VerticalAlignment.Stretch,
                    "HandyControls RadioButton override did not restore stretch alignment.");

                var menuItem = new MenuItem
                {
                    Header = new Border { Width = 180, Height = 18 },
                    Icon = new Border { Width = 28, Height = 28 }
                };
                menuItem.Measure(new Size(1000, 1000));
                Check(menuItem.DesiredSize.Width < 240,
                    "HandyControls MenuItem override still forces a 240px minimum width.");
                menuItem.Arrange(new Rect(0, 0, menuItem.DesiredSize.Width, menuItem.DesiredSize.Height));
                menuItem.ApplyTemplate();
                var iconPresenter = menuItem.Template.FindName("Icon", menuItem) as ContentPresenter;
                var headerPresenter = menuItem.Template.FindName("HeaderHost", menuItem) as ContentPresenter;
                Check(iconPresenter != null && iconPresenter.ActualWidth >= 28 && iconPresenter.ActualHeight >= 28,
                    "HandyControls MenuItem template still clamps menu icons to 16x16.");
                Check(headerPresenter != null && headerPresenter.ActualWidth >= 180,
                    "HandyControls MenuItem template still clips wide rich headers.");

                var converter = app.TryFindResource("BooleanToVisibilityConverter") as BooleanToVisibilityConverter;
                Check(converter != null,
                    "App-level BooleanToVisibilityConverter resource was not found.");
                Check((Visibility)converter.Convert(true, typeof(Visibility), null, CultureInfo.InvariantCulture) == Visibility.Visible &&
                      (Visibility)converter.Convert(false, typeof(Visibility), null, CultureInfo.InvariantCulture) == Visibility.Collapsed,
                    "App-level BooleanToVisibilityConverter returned an unexpected value.");

                _ = new WindowPage();
                _ = new UpdatePage();
                _ = new PowerPointPage();
                _ = new InkRecognitionPage();
            }
            finally
            {
                if (hadConverter)
                    app.Resources["BooleanToVisibilityConverter"] = previousConverter;
                else
                    app.Resources.Remove("BooleanToVisibilityConverter");
                app.Resources.MergedDictionaries.Remove(overrideDictionary);
            }
        }

        private static void VerifyPromptWindowConstruction()
        {
            var prompt = new RosterNamePromptWindow("Title", "Prompt", "Default");
            Check(prompt.Content != null, "Roster prompt content was not built.");
            Check(prompt.FindName("NameBox") is System.Windows.Controls.TextBox,
                "Roster prompt input box is missing.");
        }

        private static void VerifyNonBlockingAutoClose()
        {
            bool callbackInvoked = false;
            var box = MessageBoxHelper.ShowAtNonBlocking(
                null,
                100,
                100,
                "Smoke test",
                "Dialog",
                MessageBoxButton.OK,
                MessageBoxImage.Information,
                onClosed: _ => callbackInvoked = true,
                autoCloseSeconds: 0.08,
                showActivated: false);

            Check(box != null, "Non-blocking message window was not created.");

            var frame = new DispatcherFrame();
            var timeout = new DispatcherTimer(DispatcherPriority.Background, Dispatcher.CurrentDispatcher)
            {
                Interval = TimeSpan.FromSeconds(2)
            };
            timeout.Tick += (_, _) =>
            {
                timeout.Stop();
                frame.Continue = false;
            };
            timeout.Start();
            Dispatcher.PushFrame(frame);
            timeout.Stop();

            Check(!box.IsVisible, "Non-blocking message window did not auto-close.");
            Check(box.Result == MessageBoxResult.None,
                "Auto-closed message window should report MessageBoxResult.None.");
            Check(callbackInvoked, "Non-blocking message close callback was not invoked.");
        }

        private static void VerifySynchronousDialog()
        {
            bool closedByTimer = false;
            var timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher.CurrentDispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };
            timer.Tick += (_, _) =>
            {
                var box = Application.Current.Windows.OfType<AppMessageBoxWindow>().FirstOrDefault();
                if (box == null) return;
                timer.Stop();
                closedByTimer = true;
                box.CloseWithResult(MessageBoxResult.OK);
            };
            timer.Start();

            var result = MessageBoxHelper.Show(
                "Modal smoke test",
                "Dialog",
                MessageBoxButton.OK,
                MessageBoxImage.Question);
            timer.Stop();

            Check(closedByTimer, "Synchronous message window was not observed by the test timer.");
            Check(result == MessageBoxResult.OK,
                "Synchronous message window did not return the clicked result.");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
