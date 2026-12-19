using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Ink_Canvas.Helpers;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using Xunit;
using Xunit.Abstractions;
using Office = Microsoft.Office.Core;
using PowerPoint = Microsoft.Office.Interop.PowerPoint;

namespace InkCanvas.PPT.Tests
{
    public class PowerPointSmokeTests
    {
        private const int Pages = 3;
        private readonly ITestOutputHelper _output;

        public PowerPointSmokeTests(ITestOutputHelper output) => _output = output;

        [PowerPointFact]
        [Trait("Category", "Office")]
        public Task ComAndRotControlARealShowAndRestoreSavedInk() => TestWorkspace.OnSta(() =>
        {
            using var workspace = new TestWorkspace();
            SettingsManager.Settings.Advanced.IsLogEnabled = true;
            SettingsManager.Settings.Advanced.IsSaveLogByDate = false;
            SettingsManager.Settings.PowerPointSettings.EnablePPTThumbnailDiskCache = false;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                using var document = new TestPresentation(workspace.Root);
                VerifySavedInk(workspace.Root, document.Presentation);
                _output.WriteLine("Saved ink and playback position round-trip passed.");
                // PowerPoint may register its running object only after the editing window loses focus.
                document.Minimize();
                using (var com = new ComPPTLinkManager()) VerifyShow(com, document, "COM");
                _output.WriteLine("COM show, navigation and thumbnail export passed.");
                document.ActivateEditingWindow();
                using (var rot = new ROTPPTManager()) VerifyShow(rot, document, "ROT");
                _output.WriteLine("ROT show, navigation and thumbnail export passed.");
            }
            catch
            {
                string log = Path.Combine(workspace.Root, "Log.txt");
                if (File.Exists(log)) _output.WriteLine(string.Join(Environment.NewLine, File.ReadLines(log).TakeLast(30)));
                throw;
            }
            finally { app.Shutdown(); }
        });

        private static void VerifyShow(IPPTLinkManager link, TestPresentation document, string mode)
        {
            int ended = 0;
            link.SlideShowEnd += _ => Interlocked.Exchange(ref ended, 1);
            link.StartMonitoring();
            try
            {
                WaitFor(() => link.IsConnected && link.SlidesCount == Pages && document.Matches(link.GetPresentationPath()),
                    $"{mode}: did not link to the test document.",
                    () => $"Connected={link.IsConnected}, pages={link.SlidesCount}, path='{link.GetPresentationPath()}'.");
                document.VerifyOnlyTestPresentationIsOpen();
                Assert.True(link.TryStartSlideShow(), $"{mode}: could not start the show.");
                WaitForSlide(1);

                document.VerifyOnlyTestPresentationIsOpen();
                Assert.True(link.TryNavigateToSlide(3), $"{mode}: could not jump to slide 3.");
                WaitForSlide(3);
                Assert.True(link.TryNavigatePrevious(), $"{mode}: could not go to the previous slide.");
                WaitForSlide(2);
                Assert.True(link.TryNavigateNext(), $"{mode}: could not go to the next slide.");
                WaitForSlide(3);

                var thumbnails = link.ExportSlideThumbnails(160, 90);
                Assert.Equal(new[] { 1, 2, 3 }, thumbnails.Select(item => item.SlideNumber));
                foreach (var thumbnail in thumbnails)
                {
                    using var stream = new MemoryStream(thumbnail.PngBytes);
                    var png = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    Assert.Equal((160, 90), (png.PixelWidth, png.PixelHeight));
                }

                document.VerifyOnlyTestPresentationIsOpen();
                Assert.True(link.TryEndSlideShow(), $"{mode}: could not end the show.");
                WaitFor(() => Volatile.Read(ref ended) != 0 && !link.IsInSlideShow && document.ShowPosition == 0,
                    $"{mode}: show did not close or its end was not reported.");
                Assert.True(link.SlidesCount == Pages,
                    $"{mode}: ending the show should not discard the page count of the still-open document; reported {link.SlidesCount}.");
            }
            finally { link.StopMonitoring(isShutdown: true); }

            void WaitForSlide(int page) => WaitFor(
                () => link.IsInSlideShow && link.GetCurrentSlideNumber() == page && document.ShowPosition == page,
                $"{mode}: PowerPoint and ICC did not both reach slide {page}.");
        }

        private static void VerifySavedInk(string root, PowerPoint.Presentation presentation)
        {
            using var writer = new PPTInkManager { AutoSaveLocation = root };
            writer.InitializePresentation(presentation);
            writer.SaveCurrentSlideStrokes(1, InkStorageTests.Strokes(24, Colors.Red));
            writer.SaveCurrentSlideStrokes(3, InkStorageTests.Strokes(96, Colors.Blue));
            writer.SaveAllStrokesToFile(presentation, 3);

            using var reader = new PPTInkManager { AutoSaveLocation = root };
            reader.InitializePresentation(presentation);
            InkStorageTests.AssertStroke(reader.LoadSlideStrokes(1), 24, Colors.Red);
            Assert.Empty(reader.LoadSlideStrokes(2));
            InkStorageTests.AssertStroke(reader.LoadSlideStrokes(3), 96, Colors.Blue);
            var folder = PPTPresentationStorage.GetPresentationFolderPath(root, presentation.Name, Pages, presentation.FullName);
            Assert.Equal("3", File.ReadAllText(Path.Combine(folder, "Position")));

            reader.ForceSaveSlideStrokes(3, new StrokeCollection());
            reader.SaveAllStrokesToFile(presentation, 1);
            using var reopened = new PPTInkManager { AutoSaveLocation = root };
            reopened.InitializePresentation(presentation);
            InkStorageTests.AssertStroke(reopened.LoadSlideStrokes(1), 24, Colors.Red);
            Assert.Empty(reopened.LoadSlideStrokes(3));
            Assert.Equal("1", File.ReadAllText(Path.Combine(folder, "Position")));
        }

        private static void WaitFor(Func<bool> condition, string failure, Func<string> details = null)
        {
            if (condition()) return;
            bool met = false;
            var elapsed = Stopwatch.StartNew();
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (_, _) =>
            {
                met = condition();
                if (met || elapsed.Elapsed >= TimeSpan.FromSeconds(20)) frame.Continue = false;
            };
            timer.Start();
            try { Dispatcher.PushFrame(frame); } // Allow Office callbacks on this STA while the monitor polls.
            finally { timer.Stop(); }
            if (!met) Assert.True(met, failure + " " + details?.Invoke());
        }

        private sealed class TestPresentation : IDisposable
        {
            private PowerPoint.Application _office;
            private PowerPoint.Presentations _documents;
            private readonly string _file;
            private bool _canQuit;
            public PowerPoint.Presentation Presentation { get; private set; }

            public TestPresentation(string root)
            {
                Assert.True(Environment.UserInteractive && !string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase),
                    "PowerPoint smoke requires an interactive Windows desktop outside CI.");
                EnsureNotRunning("POWERPNT");
                EnsureNotRunning("wpp");
                EnsureNotRunning("InkCanvasForClass");
                _file = Path.Combine(root, "ICC.PPT.Smoke.pptx");
                var type = Type.GetTypeFromProgID("PowerPoint.Application")
                    ?? throw new InvalidOperationException("Microsoft PowerPoint is not installed or its COM class is not registered.");
                try
                {
                    _office = (PowerPoint.Application)Activator.CreateInstance(type);
                    _documents = _office.Presentations;
                    Assert.Equal(0, _documents.Count);
                    _canQuit = true;
                    Presentation = _documents.Add(Office.MsoTriState.msoTrue);
                    var slides = Presentation.Slides;
                    try
                    {
                        for (int page = 1; page <= Pages; page++) Release(slides.Add(page, PowerPoint.PpSlideLayout.ppLayoutBlank));
                    }
                    finally { Release(slides); }
                    var settings = Presentation.SlideShowSettings;
                    try { settings.ShowType = PowerPoint.PpSlideShowType.ppShowTypeWindow; }
                    finally { Release(settings); }
                    Presentation.SaveAs(_file, PowerPoint.PpSaveAsFileType.ppSaveAsOpenXMLPresentation);
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            public int ShowPosition
            {
                get
                {
                    var windows = _office.SlideShowWindows;
                    PowerPoint.SlideShowWindow window = null;
                    PowerPoint.SlideShowView view = null;
                    try
                    {
                        if (windows.Count == 0) return 0;
                        window = windows[1];
                        view = window.View;
                        return view.CurrentShowPosition;
                    }
                    finally { Release(view); Release(window); Release(windows); }
                }
            }

            public bool Matches(string path) => string.Equals(path, _file, StringComparison.OrdinalIgnoreCase);

            public void Minimize() => _office.WindowState = PowerPoint.PpWindowState.ppWindowMinimized;

            public void ActivateEditingWindow()
            {
                _office.WindowState = PowerPoint.PpWindowState.ppWindowNormal;
                var windows = Presentation.Windows;
                PowerPoint.DocumentWindow window = null;
                try
                {
                    window = windows[1];
                    window.Activate();
                }
                finally { Release(window); Release(windows); }
            }

            public void VerifyOnlyTestPresentationIsOpen()
            {
                Assert.Equal(1, _documents.Count);
                Assert.True(Matches(Presentation.FullName), "The test presentation must not be replaced during the smoke test.");
            }

            public void Dispose()
            {
                try
                {
                    Presentation?.Close();
                    // Never quit an Office session containing another document.
                    if (_canQuit && _documents.Count == 0) _office.Quit();
                }
                finally { Release(Presentation); Release(_documents); Release(_office); }
            }

            private static void EnsureNotRunning(string name)
            {
                var processes = Process.GetProcessesByName(name);
                try { Assert.True(processes.Length == 0, $"Close {name} before explicitly running the Office smoke test."); }
                finally { foreach (var process in processes) process.Dispose(); }
            }

            private static void Release(object rcw)
            {
                if (rcw != null && Marshal.IsComObject(rcw)) Marshal.ReleaseComObject(rcw);
            }
        }
    }

    internal sealed class PowerPointFactAttribute : FactAttribute
    {
        public PowerPointFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("ICC_PPT_OFFICE_SMOKE") != "1")
                Skip = "Set ICC_PPT_OFFICE_SMOKE=1 in an isolated desktop session to run live PowerPoint tests.";
        }
    }
}
