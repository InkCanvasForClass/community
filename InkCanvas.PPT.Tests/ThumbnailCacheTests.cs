using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ink_Canvas.Helpers;
using Xunit;

namespace InkCanvas.PPT.Tests
{
    public class ThumbnailCacheTests
    {
        private const string PresentationName = "课件.pptx";
        private const int Width = 4;
        private const int Height = 3;

        [Fact]
        public Task CompleteCacheReturnsOriginalPngsInSlideOrder() => TestWorkspace.OnSta(() =>
        {
            using var workspace = new TestWorkspace();
            string presentation = CreatePresentationFile(workspace.Root);
            var first = Thumbnail(1, 40);
            var second = Thumbnail(2, 80);
            Save(presentation, second, first);

            Assert.True(Load(presentation, out var thumbnails));
            Assert.Equal(new[] { 1, 2 }, thumbnails.Select(item => item.SlideNumber));
            Assert.Equal(first.PngBytes, thumbnails[0].PngBytes);
            Assert.Equal(second.PngBytes, thumbnails[1].PngBytes);
        });

        [Fact]
        public Task DifferentFileSizeOrPresentationRevisionDoesNotReuseOldThumbnails() => TestWorkspace.OnSta(() =>
        {
            using var workspace = new TestWorkspace();
            string presentation = CreatePresentationFile(workspace.Root);
            string other = CreatePresentationFile(Path.Combine(workspace.Root, "other"));
            Save(presentation, Thumbnail(1, 40), Thumbnail(2, 80));
            Assert.True(Load(presentation, out _));

            Assert.False(Load(other, out _));
            Assert.False(PPTThumbnailDiskCache.TryLoad(presentation, PresentationName, Width * 2, Height * 2, 2, default, out _));
            File.AppendAllText(presentation, "new revision");
            Assert.False(Load(presentation, out _));
        });

        [Fact]
        public Task DuplicatePagesCannotReplaceACompleteCache() => TestWorkspace.OnSta(() =>
        {
            using var workspace = new TestWorkspace();
            string presentation = CreatePresentationFile(workspace.Root);
            var first = Thumbnail(1, 40);
            var second = Thumbnail(2, 80);
            Save(presentation, first, second);

            Save(presentation, Thumbnail(1, 120), Thumbnail(1, 160));

            Assert.True(Load(presentation, out var thumbnails));
            Assert.Equal(first.PngBytes, thumbnails[0].PngBytes);
            Assert.Equal(second.PngBytes, thumbnails[1].PngBytes);
            Assert.Empty(Directory.GetDirectories(workspace.Root, ".tmp-*", SearchOption.AllDirectories));
        });

        [Theory]
        [InlineData("missing")]
        [InlineData("signature only")]
        [InlineData("wrong dimensions")]
        public Task InvalidSlideIsACacheMissAndCanBeReplaced(string fault) => TestWorkspace.OnSta(() =>
        {
            using var workspace = new TestWorkspace();
            string presentation = CreatePresentationFile(workspace.Root);
            var first = Thumbnail(1, 40);
            var second = Thumbnail(2, 80);
            Save(presentation, first, second);
            string cachedPage = Assert.Single(Directory.GetFiles(workspace.Root, "0002.png", SearchOption.AllDirectories));
            switch (fault)
            {
                case "missing":
                    File.Delete(cachedPage);
                    break;
                case "signature only":
                    File.WriteAllBytes(cachedPage, second.PngBytes.Take(8).ToArray());
                    break;
                case "wrong dimensions":
                    File.WriteAllBytes(cachedPage, Thumbnail(2, 80, Width * 2).PngBytes);
                    break;
            }

            Assert.False(Load(presentation, out var invalid));
            Assert.Null(invalid);
            Save(presentation, first, second);
            Assert.True(Load(presentation, out var repaired));
            Assert.Equal(second.PngBytes, repaired[1].PngBytes);
        });

        [Fact]
        public Task CanceledReadDoesNotPublishPagesOrInvalidateCompleteCache() => TestWorkspace.OnSta(() =>
        {
            using var workspace = new TestWorkspace();
            string presentation = CreatePresentationFile(workspace.Root);
            Save(presentation, Thumbnail(1, 40), Thumbnail(2, 80));
            List<PPTSlideThumbnail> canceled = null;
            Assert.Throws<OperationCanceledException>(() =>
                PPTThumbnailDiskCache.TryLoad(presentation, PresentationName, Width, Height, 2, new CancellationToken(true), out canceled));
            Assert.Null(canceled);
            Assert.True(Load(presentation, out _));
        });

        [Fact]
        public Task CleaningAnExpiredCachePreservesInkAndPlaybackPosition() => TestWorkspace.OnSta(() =>
        {
            using var workspace = new TestWorkspace();
            string presentation = CreatePresentationFile(workspace.Root);
            Save(presentation, Thumbnail(1, 40), Thumbnail(2, 80));
            string expired = Path.GetDirectoryName(Assert.Single(Directory.GetFiles(workspace.Root, "0002.png", SearchOption.AllDirectories)));
            Directory.SetLastWriteTimeUtc(expired, DateTime.UtcNow.AddDays(-40));
            string savedFolder = PPTPresentationStorage.GetPresentationFolderPath(workspace.Root, PresentationName, 2, presentation);
            string position = Path.Combine(savedFolder, "Position");
            string pageInk = Path.Combine(savedFolder, "0002.icstk");
            File.WriteAllText(position, "2");
            using (var file = File.Create(pageInk))
                InkStorageTests.Strokes(24, Colors.Red).Save(file);

            string another = CreatePresentationFile(Path.Combine(workspace.Root, "another"));
            Save(another, Thumbnail(1, 120), Thumbnail(2, 160));

            Assert.False(Load(presentation, out _));
            Assert.True(Load(another, out _));
            Assert.Equal("2", File.ReadAllText(position));
            using var savedInk = File.OpenRead(pageInk);
            InkStorageTests.AssertStroke(new System.Windows.Ink.StrokeCollection(savedInk), 24, Colors.Red);
        });

        private static string CreatePresentationFile(string root)
        {
            Directory.CreateDirectory(root);
            string file = Path.Combine(root, PresentationName);
            // The cache only uses the saved document's path and revision; it doesn't parse its contents.
            File.WriteAllText(file, "revision one");
            return file;
        }

        private static PPTSlideThumbnail Thumbnail(int page, byte value, int width = Width)
        {
            byte[] pixels = Enumerable.Repeat(value, width * Height).ToArray();
            var source = BitmapSource.Create(width, Height, 96, 96, PixelFormats.Gray8, null, pixels, width);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return new PPTSlideThumbnail { SlideNumber = page, PngBytes = stream.ToArray() };
        }

        private static bool Load(string presentation, out List<PPTSlideThumbnail> thumbnails) =>
            PPTThumbnailDiskCache.TryLoad(presentation, PresentationName, Width, Height, 2, default, out thumbnails);

        private static void Save(string presentation, params PPTSlideThumbnail[] thumbnails) =>
            PPTThumbnailDiskCache.Save(presentation, PresentationName, Width, Height, 2, thumbnails);
    }
}
