using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using Ink_Canvas.Helpers;
using Xunit;

namespace InkCanvas.PPT.Tests
{
    public class InkStorageTests
    {
        [Fact]
        public Task ReturningToEachSlideRestoresOnlyItsOwnStrokes() => TestWorkspace.OnSta(() =>
        {
            using var workspace = new TestWorkspace();
            using var ink = new PPTInkManager();
            var page1 = Strokes(24, Colors.Red);
            ink.SaveCurrentSlideStrokes(1, page1);
            ink.SaveCurrentSlideStrokes(3, Strokes(96, Colors.Blue));
            page1.Clear();

            AssertStroke(ink.SwitchToSlide(3), 96, Colors.Blue);
            Assert.Empty(ink.SwitchToSlide(2));
            var restored = ink.SwitchToSlide(1);
            AssertStroke(restored, 24, Colors.Red);
            restored.Clear();
            AssertStroke(ink.LoadSlideStrokes(1), 24, Colors.Red);
        });

        [Fact]
        public Task ClearingASlideDoesNotEraseInkOnAnotherSlide() => TestWorkspace.OnSta(() =>
        {
            using var workspace = new TestWorkspace();
            using var ink = new PPTInkManager();
            ink.SaveCurrentSlideStrokes(1, Strokes(24, Colors.Red));
            ink.SaveCurrentSlideStrokes(2, Strokes(96, Colors.Blue));

            ink.ForceSaveSlideStrokes(1, new StrokeCollection());
            Assert.Empty(ink.LoadSlideStrokes(1));
            AssertStroke(ink.LoadSlideStrokes(2), 96, Colors.Blue);
        });

        [Fact]
        public void SavedDirectoryKeepsLegacyIdentityAndSeparatesSameNamedFiles()
        {
            using var workspace = new TestWorkspace();
            const string name = "Lesson.pptx";
            string first = PPTPresentationStorage.GetPresentationFolderPath(
                workspace.Root, name, 4, @"C:\Fixtures\First\Lesson.pptx");
            string other = PPTPresentationStorage.GetPresentationFolderPath(
                workspace.Root, name, 4, @"C:\Fixtures\Other\Lesson.pptx");

            Assert.Equal(Path.Combine(workspace.Root, "Auto Saved - Presentations", "Lesson.pptx_4_EFD112E3"), first);
            Assert.NotEqual(first, other);
        }

        [Theory]
        [InlineData("", 4, @"C:\Fixtures\Lesson.pptx", "presentationName")]
        [InlineData("Lesson.pptx", 0, @"C:\Fixtures\Lesson.pptx", "slideCount")]
        [InlineData("Lesson.pptx", 4, " ", "presentationPath")]
        public void IncompletePresentationCannotCreateAStorageIdentity(string name, int pages, string path, string parameter)
        {
            var error = Record.Exception(() => PPTPresentationStorage.CreatePresentationId(name, pages, path));
            Assert.Equal(parameter, Assert.IsAssignableFrom<ArgumentException>(error).ParamName);
        }

        internal static StrokeCollection Strokes(double y, Color color)
        {
            var points = new StylusPointCollection
            {
                new StylusPoint(24, y), new StylusPoint(48, y), new StylusPoint(72, y)
            };
            return new StrokeCollection { new Stroke(points, new DrawingAttributes { Color = color }) };
        }

        internal static void AssertStroke(StrokeCollection strokes, double y, Color color)
        {
            var stroke = Assert.Single(strokes);
            Assert.Equal(color, stroke.DrawingAttributes.Color);
            Assert.Equal(3, stroke.StylusPoints.Count);
            Assert.Equal(y, stroke.StylusPoints[0].Y, 2);
        }
    }
}
