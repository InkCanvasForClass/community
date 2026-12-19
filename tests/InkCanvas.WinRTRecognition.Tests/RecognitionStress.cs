using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace InkCanvas.WinRTRecognition.Tests
{
    internal enum RecognitionStressWorkload
    {
        Shape,
        Handwriting,
        Mixed
    }

    internal static class RecognitionStress
    {
        public const int DefaultIterations = 1_000;
        public const int MaxIterations = 5_000;

        private const int WarmupIterations = 24;
        private const long MiB = 1024 * 1024;
        private const long MaxSampledPrivateGrowth = 256 * MiB;
        private const long MaxRetainedPrivateGrowth = 64 * MiB;
        private const long MaxRetainedManagedGrowth = 16 * MiB;

        public static Task RunAsync(int iterations, RecognitionStressWorkload workload)
        {
            int shapeCount = workload != RecognitionStressWorkload.Handwriting ? iterations : 0;
            int handwritingCount = workload != RecognitionStressWorkload.Shape ? iterations : 0;
            return MeasureAsync(workload.ToString(), iterations, _ => RecognizeOnceAsync(workload),
                $"{shapeCount} shapes, {handwritingCount} handwriting batches");
        }

        public static async Task MeasureAsync(string label, int iterations, Func<int, Task> runRound, string completed)
        {
            using var process = Process.GetCurrentProcess();
            Console.WriteLine($"  Workload: {label}; PID: {process.Id}; rounds: {iterations}");
            for (int i = 0; i < WarmupIterations; i++)
                await runRound(i);

            var baseline = await ReadAfterCollectionAsync(process);
            Console.WriteLine($"  After {WarmupIterations} warmup rounds: {baseline}");
            long sampledPeakPrivate = baseline.PrivateBytes;
            double totalMilliseconds = 0, maxMilliseconds = 0;
            int checkpoint = Math.Max(1, iterations / 4);
            for (int i = 1; i <= iterations; i++)
            {
                long start = Stopwatch.GetTimestamp();
                try
                {
                    await runRound(i - 1);
                }
                catch (InvalidOperationException ex)
                {
                    throw new InvalidOperationException($"Stress round {i}/{iterations}: {ex.Message}", ex);
                }

                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                totalMilliseconds += elapsed;
                maxMilliseconds = Math.Max(maxMilliseconds, elapsed);

                bool report = i % checkpoint == 0 || i == iterations;
                if (report || i % 25 == 0)
                {
                    var current = MemorySample.Read(process);
                    sampledPeakPrivate = Math.Max(sampledPeakPrivate, current.PrivateBytes);
                    if (report) Console.WriteLine($"  Round {i}/{iterations}: {current}");
                    RecognitionChecks.Require(current.PrivateBytes - baseline.PrivateBytes <= MaxSampledPrivateGrowth,
                        $"Stress stopped at round {i}: private bytes grew by {ToMiB(current.PrivateBytes - baseline.PrivateBytes):F1} MiB.");
                }
            }

            var final = await ReadAfterCollectionAsync(process);
            long privateGrowth = final.PrivateBytes - baseline.PrivateBytes;
            long managedGrowth = final.ManagedBytes - baseline.ManagedBytes;
            long committedGrowth = final.GcCommittedBytes - baseline.GcCommittedBytes;
            Console.WriteLine($"  After final collection: {final}");
            Console.WriteLine($"  Retained delta: private {FormatDelta(privateGrowth)}; managed {FormatDelta(managedGrowth)}; GC committed {FormatDelta(committedGrowth)}");
            Console.WriteLine($"  Sampled peak private: {ToMiB(sampledPeakPrivate):F2} MiB; " +
                $"process peak commit: {ToMiB(process.PeakPagedMemorySize64):F2} MiB; peak working set: {ToMiB(process.PeakWorkingSet64):F2} MiB");
            Console.WriteLine($"  Completed: {completed}; mean/max round: {totalMilliseconds / iterations:F1}/{maxMilliseconds:F1} ms");
            RecognitionChecks.Require(privateGrowth <= MaxRetainedPrivateGrowth,
                "Retained private bytes grew by more than 64 MiB after warmup.");
            RecognitionChecks.Require(managedGrowth <= MaxRetainedManagedGrowth,
                "Retained managed memory grew by more than 16 MiB after warmup.");
        }

        private static async Task RecognizeOnceAsync(RecognitionStressWorkload workload)
        {
            if (workload != RecognitionStressWorkload.Handwriting)
            {
                var circle = RecognitionSamples.Circle();
                var shape = await RecognitionChecks.RecognizeShapeAsync(circle);
                RecognitionChecks.Require(shape.IsSuccess && shape.ShapeName == "Circle", $"Expected Circle, got '{shape.ShapeName}'.");
                RecognitionChecks.ValidateShapeMapping(shape, circle);
            }

            if (workload != RecognitionStressWorkload.Shape)
            {
                var digits = RecognitionSamples.DigitInk("123");
                var text = await RecognitionChecks.RecognizeTextAsync(digits);
                RecognitionChecks.Require(text.IsSuccess && !string.IsNullOrWhiteSpace(text.CombinedText),
                    "Repeated handwriting recognition produced no text.");
                RecognitionChecks.ValidateTextMapping(text, digits);
            }
        }

        private static async Task<MemorySample> ReadAfterCollectionAsync(Process process)
        {
            // WinRT finalizers can need the STA to keep pumping while cleanup runs.
            await Task.Run(() =>
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }).WaitAsync(TimeSpan.FromSeconds(15));
            return MemorySample.Read(process);
        }

        private static double ToMiB(long bytes) => (double)bytes / MiB;

        private static string FormatDelta(long bytes) => $"{ToMiB(bytes):+0.00;-0.00;0.00} MiB";

        private readonly record struct MemorySample(long PrivateBytes, long ManagedBytes, long GcCommittedBytes, long WorkingSetBytes)
        {
            public static MemorySample Read(Process process)
            {
                process.Refresh();
                return new MemorySample(process.PrivateMemorySize64, GC.GetTotalMemory(false),
                    GC.GetGCMemoryInfo().TotalCommittedBytes, process.WorkingSet64);
            }

            public override string ToString() =>
                $"private {ToMiB(PrivateBytes):F2} MiB; managed {ToMiB(ManagedBytes):F2} MiB; " +
                $"GC committed {ToMiB(GcCommittedBytes):F2} MiB; working set {ToMiB(WorkingSetBytes):F2} MiB";
        }
    }
}
