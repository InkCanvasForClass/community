using Ink_Canvas.Helpers;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;

namespace InkCanvas.WinRTRecognition.Tests
{
    internal static class RecognitionChecks
    {
        private const ShapeRecognitionEngineMode Backend = ShapeRecognitionEngineMode.WinRT;
        private static readonly TimeSpan CaseTimeout = TimeSpan.FromSeconds(15);

        public static async Task EmptyAndDegenerateInputAsync()
        {
            var empty = new StrokeCollection();
            var shape = await RecognizeShapeAsync(empty);
            var text = await RecognizeTextAsync(empty);
            Require(!shape.IsSuccess && shape.StrokesToRemove.Count == 0, "An empty input produced a shape.");
            Require(!text.IsSuccess && text.Words.Count == 0, "An empty input produced text.");

            var dot = new StrokeCollection
            {
                new Stroke(new StylusPointCollection { new StylusPoint(50, 50) })
            };
            Require(!(await RecognizeShapeAsync(dot)).IsSuccess, "A single point produced a shape.");
        }

        public static async Task ShapeAccuracyAsync()
        {
            int total = 0, correct = 0, noResult = 0, controlMisses = 0;
            foreach (var sample in RecognitionSamples.Shapes())
            {
                long start = Stopwatch.GetTimestamp();
                var result = await RecognizeShapeAsync(sample.Strokes);
                ValidateShapeMapping(result, sample.Strokes);
                bool hit = result.IsSuccess && result.ShapeName == sample.Expected;
                total++;
                if (hit) correct++;
                if (!result.IsSuccess) noResult++;
                if (!hit && sample.IsControl) controlMisses++;
                string actual = result.IsSuccess ? result.ShapeName : "<none>";
                Console.WriteLine($"  {sample.Id}: {sample.Expected} -> {actual} ({Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms)");
            }

            Console.WriteLine($"Shape exact: {Rate(correct, total)}; wrong: {total - correct - noResult}; no result: {noResult}");
            Require(controlMisses == 0, $"{controlMisses} reference shape(s) did not match.");
        }

        public static async Task HandwritingAccuracyAsync(string label, IEnumerable<RecognitionSample> samples, int lcid)
        {
            var settings = SettingsManager.Settings.InkToShape;
            int previousLcid = settings.HandwritingLanguageOverrideLcid;
            settings.HandwritingLanguageOverrideLcid = lcid;
            try
            {
                int total = 0, top1 = 0, inCandidates = 0, noResult = 0, controlMisses = 0;
                foreach (var sample in samples)
                {
                    long start = Stopwatch.GetTimestamp();
                    var result = await RecognizeTextAsync(sample.Strokes);
                    ValidateTextMapping(result, sample.Strokes);
                    bool hit = result.IsSuccess && MatchesText(result.CombinedText, sample.Expected);
                    // A partial word candidate cannot match an entire sample split into multiple words.
                    bool candidateHit = hit || (result.Words.Count == 1 &&
                        result.Words[0].TextCandidates.Any(candidate => MatchesText(candidate, sample.Expected)));
                    total++;
                    if (hit) top1++;
                    if (candidateHit) inCandidates++;
                    if (string.IsNullOrWhiteSpace(result.CombinedText)) noResult++;
                    if (!candidateHit && sample.IsControl) controlMisses++;

                    string candidates = string.Join(" | ", result.Words.Select(word => $"[{string.Join(", ", word.TextCandidates)}]"));
                    Console.WriteLine($"  {sample.Id}: \"{sample.Expected}\" -> \"{result.CombinedText}\"; {candidates} ({Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms)");
                }

                Console.WriteLine($"Handwriting {label}: top-1 {Rate(top1, total)}; in candidates {Rate(inCandidates, total)}; no result: {noResult}");
                Require(controlMisses == 0, $"{controlMisses} reference handwriting sample(s) were absent from the results.");
            }
            finally
            {
                settings.HandwritingLanguageOverrideLcid = previousLcid;
            }
        }

        public static async Task DenseShapeAsync()
        {
            var input = RecognitionSamples.Circle(segments: 16_384);
            var result = await RecognizeShapeAsync(input);
            ValidateShapeMapping(result, input);
            Console.WriteLine($"  1 stroke, {input[0].StylusPoints.Count:N0} points: Circle -> {result.ShapeName}");
            Require(result.IsSuccess && result.ShapeName == "Circle", "The dense circle was not recognized.");
        }

        public static async Task HandwritingBatchAsync()
        {
            const int rows = 8, columns = 4;
            var input = new StrokeCollection();
            for (int row = 0; row < rows; row++)
            for (int col = 0; col < columns; col++)
            {
                var digits = RecognitionSamples.DigitInk("123", offsetX: 16 + col * 125, offsetY: 16 + row * 75);
                input.Add(digits);
            }

            var result = await RecognizeTextAsync(input);
            int mapped = ValidateTextMapping(result, input);
            string expected = string.Concat(Enumerable.Repeat("123", rows * columns));
            Console.WriteLine($"  {input.Count} strokes, {input.Sum(stroke => stroke.StylusPoints.Count):N0} points: " +
                $"{result.Words.Count} words; {mapped}/{input.Count} strokes mapped; exact page text: {MatchesText(result.CombinedText, expected)}");
            Require(result.IsSuccess && !string.IsNullOrWhiteSpace(result.CombinedText), "The handwriting batch produced no text.");
        }

        public static Task<InkShapeRecognitionResult> RecognizeShapeAsync(StrokeCollection strokes) =>
            InkRecognitionManager.Instance.RecognizeShapeAsync(strokes, Backend).WaitAsync(CaseTimeout);

        public static Task<HandwritingRecognitionResult> RecognizeTextAsync(StrokeCollection strokes) =>
            InkRecognitionManager.Instance.RecognizeHandwritingAsync(strokes, Backend).WaitAsync(CaseTimeout);

        public static void ValidateShapeMapping(InkShapeRecognitionResult result, StrokeCollection source)
        {
            if (!result.IsSuccess) return;

            Require(result.StrokesToRemove.Count > 0 && result.StrokesToRemove.All(source.Contains),
                "A recognized shape did not map to its input strokes.");
            Require(IsFinite(result.Centroid) && result.HotPoints.Count >= 3 && result.HotPoints.All(IsFinite) &&
                double.IsFinite(result.ShapeWidth) && result.ShapeWidth > 0 &&
                double.IsFinite(result.ShapeHeight) && result.ShapeHeight > 0,
                "A recognized shape had invalid geometry.");
        }

        public static int ValidateTextMapping(HandwritingRecognitionResult result, StrokeCollection source)
        {
            var mapped = new HashSet<Stroke>(ReferenceEqualityComparer.Instance);
            foreach (var word in result.Words)
            {
                Require(word.Strokes.Count > 0 && word.Strokes.All(source.Contains),
                    "A recognized word did not map to its input strokes.");
                var bounds = word.BoundingRectangle;
                Require(!bounds.IsEmpty && IsFinite(bounds.TopLeft) && IsFinite(bounds.BottomRight) &&
                    bounds.Width > 0 && bounds.Height > 0,
                    "A recognized word had invalid bounds.");
                mapped.UnionWith(word.Strokes);
            }
            return mapped.Count;
        }

        public static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static bool IsFinite(Point point) => double.IsFinite(point.X) && double.IsFinite(point.Y);

        private static bool MatchesText(string actual, string expected) =>
            string.Equals(actual.Normalize(NormalizationForm.FormKC).Trim(), expected, StringComparison.Ordinal);

        private static string Rate(int hits, int total) => $"{hits}/{total} ({(double)hits / total:P1})";
    }
}
