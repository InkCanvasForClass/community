using Ink_Canvas;
using Ink_Canvas.Helpers;
using Ink_Canvas.UInk;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using Newtonsoft.Json;
using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.Serialization;
using WpfInkCanvas = System.Windows.Controls.InkCanvas;
using System.Windows.Ink;
using System.Windows.Input;

namespace InkCanvas.Calibration.Tests.UInk
{
    internal static class UInkDefaultSaveTests
    {
        internal static void Register(UInkSuite suite)
        {
            suite.Test(nameof(MigrateUInkDefaultOnce), MigrateUInkDefaultOnce);
            suite.Test(nameof(StrokeSaveFormatPriority), StrokeSaveFormatPriority);
            suite.Test(nameof(ManualTimedAndScreenshotSaveFormats), ManualTimedAndScreenshotSaveFormats);
            suite.Test(nameof(DeleteExpiredUInkPairs), DeleteExpiredUInkPairs);
            suite.Test(nameof(RetainRecentAndActiveUInkMedia), RetainRecentAndActiveUInkMedia);
            suite.Test(nameof(RecognizeUInkCommandLinePath), RecognizeUInkCommandLinePath);
        }

        private static void MigrateUInkDefaultOnce(UInkChecks c)
        {
            var original = SettingsManager.Settings;
            try
            {
                SettingsManager.Settings = new Settings();
                c.That(SettingsManager.Settings.Automation.IsSaveStrokesAsUInK, "fresh settings use UInk");
                c.That(SettingsManager.Settings.UInkDefaultMigrated, "fresh settings already have the marker");
                c.That(!SettingsManager.MigrateUInkDefaultSaveFormat(), "fresh settings need no migration");

                foreach (var (automation, expected) in new[]
                {
                    ("{}", true),
                    ("{\"isSaveStrokesAsUInK\":false}", true),
                    ("{\"isSaveStrokesAsUInK\":true}", true),
                    ("{\"isSaveStrokesAsXML\":true}", false),
                    ("{\"isSaveStrokesAsXML\":true,\"isSaveStrokesAsUInK\":false}", false),
                    ("{\"isSaveFullPageStrokes\":true}", false),
                    ("{\"isSaveFullPageStrokes\":true,\"isSaveStrokesAsUInK\":false}", false),
                    ("{\"isSaveStrokesAsXML\":true,\"isSaveStrokesAsUInK\":true}", true)
                })
                {
                    var settings = JsonConvert.DeserializeObject<Settings>("{\"automation\":" + automation + "}");
                    SettingsManager.Settings = settings;
                    bool xml = settings.Automation.IsSaveStrokesAsXML;
                    bool fullPage = settings.Automation.IsSaveFullPageStrokes;
                    c.That(SettingsManager.MigrateUInkDefaultSaveFormat(), automation + " migrates");
                    c.Equal(expected, settings.Automation.IsSaveStrokesAsUInK, automation);
                    c.Equal(xml, settings.Automation.IsSaveStrokesAsXML, "preserve XML preference");
                    c.Equal(fullPage, settings.Automation.IsSaveFullPageStrokes, "preserve full-page preference");
                    // 迁移后关闭 UInk 并序列化，再加载应继续保留关闭选择。
                    settings.Automation.IsSaveStrokesAsUInK = false;
                    SettingsManager.Settings = JsonConvert.DeserializeObject<Settings>(JsonConvert.SerializeObject(settings));
                    c.That(SettingsManager.Settings.UInkDefaultMigrated, "persisted migration marker");
                    c.That(!SettingsManager.MigrateUInkDefaultSaveFormat(), "marker prevents a second migration");
                    c.That(!SettingsManager.Settings.Automation.IsSaveStrokesAsUInK, "preserve opt-out after migration");
                }
            }
            finally { SettingsManager.Settings = original; }
        }

        private static void StrokeSaveFormatPriority(UInkChecks c)
        {
            foreach (var (uink, xml, image, expected) in new[]
            {
                (true, true, true, MainWindow.StrokeSaveFormat.UInk),
                (false, true, true, MainWindow.StrokeSaveFormat.Xml),
                (false, false, true, MainWindow.StrokeSaveFormat.FullPage),
                (false, false, false, MainWindow.StrokeSaveFormat.Icstk)
            })
            {
                var settings = new Automation
                {
                    IsSaveStrokesAsUInK = uink, IsSaveStrokesAsXML = xml, IsSaveFullPageStrokes = image
                };
                c.Equal(expected, MainWindow.ResolveStrokeSaveFormat(settings), "save format priority");
            }
        }

        private static void ManualTimedAndScreenshotSaveFormats(UInkChecks c)
        {
            var original = MainWindow.Settings;
            var directory = NewTestDirectory();
            try
            {
                MainWindow.Settings = new Settings();
                var automation = MainWindow.Settings.Automation;
                automation.AutoSavedStrokesLocation = directory;
                automation.IsUseCustomSaveFileName = true;
                automation.IsAutoSaveStrokesAtScreenshot = true;
                var window = (MainWindow)FormatterServices.GetUninitializedObject(typeof(MainWindow));
                const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
                var canvas = new Ink_Canvas.Controls.HighlighterInkCanvas();
                var queue = new UInkSaveQueue();
                var type = typeof(MainWindow);
                type.GetField("inkCanvas", fields).SetValue(window, canvas);
                type.GetField("timeMachine", fields).SetValue(window, new TimeMachine());
                type.GetField("_uinkSaves", fields).SetValue(window, queue);
                type.GetField("_uinkSessions", fields).SetValue(window, new MainWindow.UInkSession[3]);
                type.GetField("_uinkWorkspaceIds", fields).SetValue(window, new string[3]);
                canvas.Strokes.Add(new Stroke(new StylusPointCollection { new StylusPoint(10, 20) }));

                automation.CustomSaveFileNameTemplate = "manual";
                window.SaveInkCanvasStrokes(false, true);
                automation.CustomSaveFileNameTemplate = "gesture";
                type.GetField("_canvasGestureOwnsTouchInput", fields).SetValue(window, true);
                type.GetMethod("AutoSaveStrokesTimer_Tick", fields).Invoke(window, new object[] { null, EventArgs.Empty });
                c.That((bool)type.GetField("_canvasGestureOwnsTouchInput", fields).GetValue(window),
                    "timer leaves active gesture intact");
                type.GetField("_canvasGestureOwnsTouchInput", fields).SetValue(window, false);
                automation.CustomSaveFileNameTemplate = "timer";
                type.GetMethod("AutoSaveStrokesTimer_Tick", fields).Invoke(window, new object[] { null, EventArgs.Empty });
                automation.CustomSaveFileNameTemplate = "companion";
                window.CaptureScreenshotCompanion(out var strokes, out var path);
                c.That(strokes == null && path == null, "UInk companion bypasses legacy ISF queue");
                var captured = canvas.Strokes.Clone();
                canvas.Strokes.Clear(); // 模拟截图入队后立即清屏／切页。
                if (!queue.DrainAsync().Wait(TimeSpan.FromSeconds(20)))
                {
                    c.That(false, "save queue did not drain");
                    return;
                }

                c.That(Directory.GetFiles(directory, "gesture.uink", SearchOption.AllDirectories).Length == 0,
                    "no timed capture while input is active");
                CheckSnapshot("User Saved - Annotation Strokes", "manual.uink");
                CheckSnapshot("Auto Saved - Annotation Strokes", "timer.uink");
                CheckSnapshot("Auto Saved - BlackBoard Strokes", "companion.uink");

                canvas.Strokes.Add(captured);
                automation.IsSaveStrokesAsUInK = false;
                foreach (var (xml, wholePage) in new[] { (false, false), (true, false), (false, true) })
                {
                    automation.IsSaveStrokesAsXML = xml;
                    automation.IsSaveFullPageStrokes = wholePage;
                    window.CaptureScreenshotCompanion(out strokes, out path);
                    c.Equal(".icstk", Path.GetExtension(path), "legacy screenshot companion format");
                    c.Equal(1, strokes?.Count ?? 0, "legacy screenshot companion has live ink");
                }

                void CheckSnapshot(string folder, string name)
                {
                    string file = Path.Combine(directory, folder, name);
                    c.That(File.Exists(file), name + " exists");
                    if (!File.Exists(file)) return;
                    var document = UInkReader.Read(file).Document;
                    c.Equal(1, document?.Canvases[0].Blocks.Count ?? 0, name + " preserves pre-clear ink");
                }
            }
            finally
            {
                MainWindow.Settings = original;
                Directory.Delete(directory, recursive: true);
            }
        }

        private static void DeleteExpiredUInkPairs(UInkChecks c)
        {
            string root = NewTestDirectory();
            try
            {
                string folder = Directory.CreateDirectory(Path.Combine(root, "Auto Saved - BlackBoard Strokes")).FullName;
                string expired = CreateFile(folder, "old.UINK", oldCreation: true);
                string expiredExtra = CreateFile(folder, "old.UINK.extra");
                string standalone = CreateFile(folder, "ink-only.uink", oldCreation: true);
                string recent = CreateFile(folder, "recent.uink");
                string recentExtra = CreateFile(folder, "recent.uink.extra", oldCreation: true);
                string held = CreateFile(folder, "held.uink", oldCreation: true);
                string heldExtra = CreateFile(folder, "held.uink.extra", oldCreation: true);

                using (File.OpenRead(heldExtra))
                {
                    string renewing = CreateFile(folder, "renewing.uink", oldCreation: true);
                    string renewingExtra = CreateFile(folder, "renewing.uink.extra");
                    using var started = new ManualResetEventSlim();
                    Task cleanup = null;
                    UInkSaveService.WithTargetLock(renewing, () =>
                    {
                        cleanup = Task.Run(() =>
                        {
                            started.Set();
                            DelAutoSavedFiles.DeleteFilesOlder(root, 7);
                        });
                        c.That(started.Wait(TimeSpan.FromSeconds(5)), "cleanup started");
                        c.That(!cleanup.Wait(500) && File.Exists(renewing), "cleanup waits for target lock");
                        File.SetCreationTime(renewing, DateTime.Now);
                        return true;
                    });
                    c.That(cleanup.Wait(TimeSpan.FromSeconds(5)), "cleanup resumed");
                    c.That(File.Exists(renewing) && File.Exists(renewingExtra), "renewed pair survives");
                    c.That(File.Exists(held) && File.Exists(heldExtra), "an open sidecar protects the pair");
                }
                c.That(!File.Exists(expired) && !File.Exists(expiredExtra), "expired main removes its newer sidecar");
                c.That(!File.Exists(standalone), "expired main can have no sidecar");
                c.That(File.Exists(recent) && File.Exists(recentExtra), "recent main protects its older sidecar");

                DelAutoSavedFiles.DeleteFilesOlder(root, 7);
                c.That(!File.Exists(held) && !File.Exists(heldExtra), "expired pair removed after closing");
            }
            finally { Directory.Delete(root, recursive: true); }
        }

        private static void RetainRecentAndActiveUInkMedia(UInkChecks c)
        {
            string root = NewTestDirectory();
            try
            {
                string cache = Directory.CreateDirectory(Path.Combine(root, UInkMediaRestoreCache.CacheDirectoryName)).FullName;
                string recent = CreateFile(cache, "recent.png", oldCreation: true);
                string expired = CreateFile(cache, "expired.mp4");
                string held = CreateFile(cache, "held.pdf", oldCreation: true);
                File.SetLastAccessTimeUtc(recent, DateTime.UtcNow);
                File.SetLastAccessTimeUtc(expired, DateTime.UtcNow.AddDays(-30));
                File.SetLastAccessTimeUtc(held, DateTime.UtcNow.AddDays(-30));

                using (DelAutoSavedFiles.OpenUInkMediaCacheLease(cache, exclusive: false))
                {
                    DelAutoSavedFiles.DeleteFilesOlder(root, 7);
                    c.That(File.Exists(expired), "a live cache lease protects path-only users");
                    c.That(File.Exists(recent), "legacy creation-time sweep skips the cache");
                }
                using (File.OpenRead(held))
                {
                    DelAutoSavedFiles.DeleteFilesOlder(root, 7);
                    c.That(File.Exists(held), "retention skips an open cache file");
                }
                c.That(File.Exists(recent), "old creation time does not remove recently accessed media");
                c.That(!File.Exists(expired), "expired video removed by access time");

                // 打开文件可能刷新访问时间，关闭后重新构造过期条件。
                File.SetLastAccessTimeUtc(held, DateTime.UtcNow.AddDays(-30));
                DelAutoSavedFiles.DeleteFilesOlder(root, 7);
                c.That(!File.Exists(held), "unused expired PDF removed");
            }
            finally { Directory.Delete(root, recursive: true); }
        }

        private static void RecognizeUInkCommandLinePath(UInkChecks c)
        {
            string root = NewTestDirectory();
            try
            {
                string uink = CreateFile(root, "saved.UINK");
                string sidecar = CreateFile(root, "saved.UINK.extra");
                string legacy = CreateFile(root, "saved.icstk");
                c.Equal(uink, FileAssociationManager.GetIcstkFileFromArgs(new[] { sidecar, uink, legacy }), "select UInk main file");
                c.Equal(legacy, FileAssociationManager.GetIcstkFileFromArgs(new[] { Path.Combine(root, "missing.uink"), legacy }),
                    "skip missing UInk and accept legacy ink");
                c.That(FileAssociationManager.GetIcstkFileFromArgs(new[] { sidecar }) == null, "resource bundle is not an open target");
            }
            finally { Directory.Delete(root, recursive: true); }
        }

        private static string NewTestDirectory() =>
            Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;

        private static string CreateFile(string folder, string name, bool oldCreation = false)
        {
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, name);
            if (oldCreation) File.SetCreationTimeUtc(path, DateTime.UtcNow.AddDays(-30));
            return path;
        }
    }
}
