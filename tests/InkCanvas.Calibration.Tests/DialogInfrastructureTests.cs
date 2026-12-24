using Ink_Canvas.Helpers;
using Ink_Canvas.Windows;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace InkCanvas.Calibration.Tests
{
    internal static class DialogInfrastructureTests
    {
        public static void RunAll()
        {
            VerifyPlainLabelStyleOverride();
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
