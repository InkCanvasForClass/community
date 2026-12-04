using Ink_Canvas;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Globalization;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.UI.Input.Inking;

namespace InkCanvas.WinRTRecognition.Tests
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.WriteLine($"Windows {Environment.OSVersion.Version} | {RuntimeInformation.ProcessArchitecture} | {CultureInfo.CurrentUICulture.Name}");
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            {
                Console.Error.WriteLine("Windows 10 build 19041 or later is required.");
                return 2;
            }

            if (!TryParseOptions(args, out int iterations, out RecognitionStressWorkload? stressOnly,
                out RecognitionStressWorkload? correctionOnly))
            {
                Console.Error.WriteLine($"Usage: [--stress-only shape|handwriting|mixed | --correction-only [shape|handwriting|mixed]] [--stress-iterations 1-{RecognitionStress.MaxIterations}]");
                return 2;
            }

            // Keep WinRT continuations on the same STA, without starting the ICC-CE app.
            var dispatcher = Dispatcher.CurrentDispatcher;
            var run = dispatcher.InvokeAsync(() => RunAsync(iterations, stressOnly, correctionOnly)).Task.Unwrap();
            _ = run.ContinueWith(_ => dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal), TaskScheduler.Default);
            Dispatcher.Run();
            return run.GetAwaiter().GetResult();
        }

        private static bool TryParseOptions(string[] args, out int iterations, out RecognitionStressWorkload? stressOnly,
            out RecognitionStressWorkload? correctionOnly)
        {
            iterations = RecognitionStress.DefaultIterations;
            stressOnly = null;
            correctionOnly = null;

            bool iterationsSpecified = false;
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--stress-iterations" when !iterationsSpecified:
                        if (++i >= args.Length ||
                            !int.TryParse(args[i], NumberStyles.None, CultureInfo.InvariantCulture, out iterations) ||
                            iterations < 1 || iterations > RecognitionStress.MaxIterations)
                            return false;
                        iterationsSpecified = true;
                        break;
                    case "--stress-only" when stressOnly == null:
                        if (++i >= args.Length || (stressOnly = ParseWorkload(args[i])) == null) return false;
                        break;
                    case "--correction-only" when correctionOnly == null:
                        correctionOnly = RecognitionStressWorkload.Mixed;
                        if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) &&
                            (correctionOnly = ParseWorkload(args[++i])) == null)
                            return false;
                        break;
                    default:
                        return false;
                }
            }

            if (correctionOnly.HasValue && !iterationsSpecified) iterations = OffCanvasCorrectionChecks.DefaultIterations;
            return !correctionOnly.HasValue || !stressOnly.HasValue;
        }

        private static RecognitionStressWorkload? ParseWorkload(string value) => value switch
        {
            "shape" => RecognitionStressWorkload.Shape,
            "handwriting" => RecognitionStressWorkload.Handwriting,
            "mixed" => RecognitionStressWorkload.Mixed,
            _ => null
        };

        private static async Task<int> RunAsync(int iterations, RecognitionStressWorkload? stressOnly,
            RecognitionStressWorkload? correctionOnly)
        {
            var settings = new Settings();
            settings.Advanced.IsLogEnabled = false;
            SettingsManager.Settings = settings;

            int passed = 0, failed = 0, skipped = 0, outOfMemory = 0;
            bool stop = false;
            void CountOutOfMemory(object sender, FirstChanceExceptionEventArgs args)
            {
                // Observe E_OUTOFMEMORY even when a production recognition helper catches it.
                if (args.Exception is OutOfMemoryException || args.Exception.HResult == unchecked((int)0x8007000E))
                    Interlocked.Increment(ref outOfMemory);
            }

            AppDomain.CurrentDomain.FirstChanceException += CountOutOfMemory;
            try
            {
                string[] names = Array.Empty<string>();
                string unavailable = "No Windows handwriting recognizer is installed.";
                if (stressOnly != RecognitionStressWorkload.Shape && correctionOnly != RecognitionStressWorkload.Shape)
                {
                    try
                    {
                        names = new InkRecognizerContainer().GetRecognizers()?.Select(recognizer => recognizer.Name).ToArray()
                            ?? Array.Empty<string>();
                        Console.WriteLine($"Handwriting recognizers: {(names.Length == 0 ? "<none>" : string.Join("; ", names))}");
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        unavailable = "Handwriting recognizer discovery failed.";
                        Console.Error.WriteLine($"FAIL RecognizerDiscovery: {ex}");
                    }
                }

                bool hasHandwriting = names.Length > 0;
                if (correctionOnly is { } correctionWorkload)
                {
                    if (correctionWorkload != RecognitionStressWorkload.Handwriting)
                        await RunCheckAsync("OffCanvasShapeCorrection", () => OffCanvasCorrectionChecks.ShapesAsync(iterations));
                    if (correctionWorkload != RecognitionStressWorkload.Shape)
                        await RunCheckAsync("OffCanvasHandwritingCorrection", () => OffCanvasCorrectionChecks.HandwritingAsync(iterations),
                            hasHandwriting ? null : unavailable);
                }
                else if (stressOnly is { } workload)
                {
                    await RunCheckAsync("RepeatedRecognition", () => RecognitionStress.RunAsync(iterations, workload),
                        workload == RecognitionStressWorkload.Shape || hasHandwriting ? null : unavailable);
                }
                else
                {
                    bool hasSimplifiedChinese = names.Any(name => name.Contains("简体", StringComparison.Ordinal) ||
                        name.Contains("簡體", StringComparison.Ordinal) || name.Contains("Simplified", StringComparison.OrdinalIgnoreCase));
                    await RunCheckAsync("EmptyAndDegenerateInput", RecognitionChecks.EmptyAndDegenerateInputAsync);
                    await RunCheckAsync("ShapeAccuracy", RecognitionChecks.ShapeAccuracyAsync);
                    await RunCheckAsync("DigitAccuracy", () => RecognitionChecks.HandwritingAccuracyAsync("digits",
                        RecognitionSamples.Digits(), lcid: 0), hasHandwriting ? null : unavailable);
                    await RunCheckAsync("SimplifiedChineseAccuracy", () => RecognitionChecks.HandwritingAccuracyAsync("zh-CN",
                        RecognitionSamples.SimplifiedChinese(), lcid: 0x0804), hasSimplifiedChinese ? null :
                        hasHandwriting ? "The Simplified Chinese handwriting recognizer is not installed." : unavailable);
                    await RunCheckAsync("RepeatedRecognition", () => RecognitionStress.RunAsync(iterations,
                        hasHandwriting ? RecognitionStressWorkload.Mixed : RecognitionStressWorkload.Shape));
                    await RunCheckAsync("DenseShape", RecognitionChecks.DenseShapeAsync);
                    await RunCheckAsync("HandwritingBatch", RecognitionChecks.HandwritingBatchAsync, hasHandwriting ? null : unavailable);
                }
            }
            finally
            {
                AppDomain.CurrentDomain.FirstChanceException -= CountOutOfMemory;
            }

            Console.WriteLine($"Out-of-memory notifications: {outOfMemory}");
            Console.WriteLine($"WinRT recognition: {passed} passed, {failed} failed, {skipped} skipped");
            if (failed != 0 || outOfMemory != 0) return 1;
            return (stressOnly.HasValue || correctionOnly.HasValue) && skipped != 0 ? 2 : 0;

            async Task RunCheckAsync(string name, Func<Task> check, string skipReason = null)
            {
                if (stop || skipReason != null)
                {
                    skipped++;
                    Console.WriteLine($"SKIP {name}: {(stop ? "Previous check timed out or ran out of memory." : skipReason)}");
                    return;
                }

                Console.WriteLine($"RUN  {name}");
                try
                {
                    await check();
                    passed++;
                    Console.WriteLine($"PASS {name}");
                }
                catch (Exception ex)
                {
                    failed++;
                    Console.Error.WriteLine($"FAIL {name}: {ex}");
                    // A timed-out WinRT call may still be running; do not start a new one.
                    stop = ex is TimeoutException or OutOfMemoryException;
                }
            }
        }
    }
}
