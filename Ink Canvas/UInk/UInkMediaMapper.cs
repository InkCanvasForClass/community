using System;
using System.Globalization;
using System.IO;
using Ink_Canvas.Controls;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Ink_Canvas.UInk
{
    internal static class UInkMediaMapper
    {
        internal const long MaxBitmapPixels = 64L * 1024 * 1024;
        internal const string NativeVideoLayoutKey = "icc:mediaControl/v1";

        internal static bool IsVideo(string mime) => mime?.StartsWith("video/", StringComparison.OrdinalIgnoreCase) == true;

        internal static bool IsSvg(string mime) => string.Equals(mime, "image/svg+xml", StringComparison.OrdinalIgnoreCase);

        internal static int FitFromStretch(Stretch stretch) => stretch switch
        {
            Stretch.Uniform => 1,
            Stretch.UniformToFill => 2,
            Stretch.None => 3,
            _ => 0
        };

        internal static Stretch StretchFromFit(int? fit) => fit switch
        {
            1 => Stretch.Uniform,
            2 => Stretch.UniformToFill,
            3 => Stretch.None,
            _ => Stretch.Fill
        };

        internal static UInkMedia Capture(UInkCapturedElement element, UInkCoordinateMap coordinates, string mime)
        {
            var e = element.Info;
            var matrix = element.LayoutMatrix ?? ElementMatrix(element);
            var units = element.LocalUnits ?? coordinates;
            var preview = element.VideoPreview;
            if (preview.HasValue) matrix.TranslatePrepend(preview.Value.X, preview.Value.Y);
            var box = units.MediaBoxFromDip(preview?.Width ?? e.Width, preview?.Height ?? e.Height);
            var wire = coordinates.MediaMatrixFromDip(matrix, units);
            if (!(box.Width > 0 && box.Height > 0) || !float.IsFinite((float)box.Width) ||
                !float.IsFinite((float)box.Height) || !Array.TrueForAll(wire, float.IsFinite))
                return null;

            float rate = (float)(e.MediaSpeedRatio ?? 1);
            return new UInkMedia
            {
                MimeType = mime, Width = (float)box.Width, Height = (float)box.Height,
                Transform = wire, Opacity = (float)Math.Clamp(element.Opacity, 0, 1),
                Fit = preview.HasValue ? 1 : element.IgnoreFit ? null : FitFromStretch(element.Stretch),
                // TYPE-4：公共框描述视频预览；私有数据只补还原原生控制栏所需的外框。
                Extra = preview is Rect view ? new()
                {
                    [NativeVideoLayoutKey] = FormattableString.Invariant(
                        $"{e.Width:R};{e.Height:R};{view.X:R};{view.Y:R};{view.Width:R};{view.Height:R};{(float)box.Width:R};{(float)box.Height:R}")
                } : null,
                PageCount = e.PdfPageCount > 0 ? (uint?)e.PdfPageCount.Value : null,
                PageIndex = e.PdfCurrentPage >= 0 ? (uint?)e.PdfCurrentPage.Value : null,
                Volume = (float)Math.Clamp(e.MediaVolume ?? 1, 0, 1),
                StartTime = Math.Max(0, e.MediaPositionSeconds ?? 0),
                PlaybackRate = float.IsFinite(rate) && rate > 0 ? rate : 1,
                Autoplay = element.Autoplay, Loop = element.Loop
            };
        }

        internal static Matrix ElementMatrix(UInkCapturedElement element, Size? renderSize = null)
        {
            var e = element.Info;
            double x = element.Origin.X * (renderSize?.Width ?? e.Width);
            double y = element.Origin.Y * (renderSize?.Height ?? e.Height);
            var matrix = Matrix.Identity;
            matrix.Translate(-x, -y);
            matrix.Append(element.Transform);
            matrix.Translate(x + e.Left, y + e.Top);
            return matrix;
        }

        internal static bool IsResourceFailure(Exception ex) =>
            ex is IOException or InvalidDataException or UnauthorizedAccessException or FormatException or NotSupportedException or
                ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException;

        internal static UInkCoordinateMap PageCoordinates(UInkCanvas canvas, double dpiX, double dpiY) =>
            new(dpiX, dpiY, canvas?.LayerIndex == 0 ? canvas.Viewport : null);

        internal static bool TryGetNativeVideoLayout(UInkMedia media, Size mappedPreview, out Size outer, out Point inset)
        {
            outer = default;
            inset = default;
            if (!IsVideo(media.MimeType) || media.Fit != 1 || media.Crop != null || media.Extra == null ||
                !media.Extra.TryGetValue(NativeVideoLayoutKey, out string raw) || raw == null || raw.Length > 240)
                return false;

            var fields = raw.Split(';');
            if (fields.Length != 8) return false;
            Span<double> values = stackalloc double[8];
            for (int i = 0; i < values.Length; i++)
                if (!double.TryParse(fields[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) ||
                    !double.IsFinite(values[i]))
                    return false;
            // 公共框或 fit 被其他软件改过时，遵循公共字段。公共仿射变换始终应用到原预览原点。
            if (media.Width != (float)values[6] || media.Height != (float)values[7] ||
                values[2] < 0 || values[3] < 0 || values[4] <= 0 || values[5] <= 0 ||
                values[0] + 1e-6 < values[2] + values[4] || values[1] + 1e-6 < values[3] + values[5])
                return false;

            double sx = mappedPreview.Width / values[4], sy = mappedPreview.Height / values[5];
            double width = values[0] * sx, height = values[1] * sy;
            if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return false;
            outer = new Size(width, height);
            inset = new Point(values[2] * sx, values[3] * sy);
            return true;
        }

        internal static void ApplyLayout(FrameworkElement element, UInkMedia media, UInkCoordinateMap coordinates)
        {
            var box = coordinates.MediaBoxToDip(media.Width ?? 800, media.Height ??
                (media.MimeType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) ? 168 : 520));
            var matrix = coordinates.MapMediaMatrix(media.Transform);
            if (element is CanvasMediaControl && TryGetNativeVideoLayout(media, box, out var outer, out var inset))
            {
                box = outer;
                matrix.TranslatePrepend(-inset.X, -inset.Y);
            }
            element.Width = box.Width;
            element.Height = box.Height;
            element.Opacity = Math.Clamp(media.Opacity ?? 1, 0, 1);
            element.RenderTransformOrigin = new Point(0, 0);
            element.RenderTransform = new MatrixTransform(matrix);
            InkCanvas.SetLeft(element, 0);
            InkCanvas.SetTop(element, 0);
        }

        internal static Rect FitBox(Size box, Size source, Stretch stretch)
        {
            if (stretch == Stretch.Fill) return new Rect(box);
            double x = box.Width / source.Width, y = box.Height / source.Height;
            double scale = stretch == Stretch.None ? 1 : stretch == Stretch.UniformToFill ? Math.Max(x, y) : Math.Min(x, y);
            double width = source.Width * scale, height = source.Height * scale;
            // WPF 默认 Stretch 对齐遇到溢出时靠左或靠上，其余方向居中。
            return new Rect(Math.Max(0, (box.Width - width) / 2), Math.Max(0, (box.Height - height) / 2), width, height);
        }

        internal static BitmapSource BakeBitmapRegion(BitmapSource bitmap, Rect region)
        {
            int x = (int)Math.Round(region.X), y = (int)Math.Round(region.Y);
            int width = (int)Math.Round(region.Width), height = (int)Math.Round(region.Height);
            if (width > 0 && height > 0 && x >= 0 && y >= 0 && x + width <= bitmap.PixelWidth && y + height <= bitmap.PixelHeight &&
                Math.Abs(region.X - x) < 1e-6 && Math.Abs(region.Y - y) < 1e-6 &&
                Math.Abs(region.Width - width) < 1e-6 && Math.Abs(region.Height - height) < 1e-6)
                return new CroppedBitmap(bitmap, new Int32Rect(x, y, width, height));

            // 小数像素边界不能四舍五入成整数裁剪；按可见区域重采样，输出不超过源位图尺寸。
            width = Math.Min(bitmap.PixelWidth, (int)Math.Ceiling(region.Width));
            height = Math.Min(bitmap.PixelHeight, (int)Math.Ceiling(region.Height));
            if ((long)width * height > MaxBitmapPixels) return null;
            double sx = width / region.Width, sy = height / region.Height;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
                dc.DrawImage(bitmap, new Rect(-region.X * sx, -region.Y * sy, bitmap.PixelWidth * sx, bitmap.PixelHeight * sy));
            var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            target.Render(visual);
            target.Freeze();
            return target;
        }

        internal static void EncodePng(BitmapSource bitmap, Stream output)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(output);
        }

        internal static BitmapSource DecodeBitmap(string path, long remainingPixels = long.MaxValue)
        {
            using var stream = File.OpenRead(path);
            return DecodeBitmap(stream, remainingPixels);
        }

        internal static BitmapSource DecodeBitmap(Stream stream, long remainingPixels)
        {
            var metadata = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if ((long)metadata.PixelWidth * metadata.PixelHeight > Math.Min(MaxBitmapPixels, remainingPixels))
                throw new InvalidDataException("UInk bitmap pixel budget exceeded.");
            var bitmap = new CachedBitmap(metadata, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            bitmap.Freeze();
            return bitmap;
        }
    }

    internal sealed class UInkMissingMedia : Border
    {
        internal UInkMissingMedia(string path)
        {
            BorderBrush = Brushes.Gray;
            BorderThickness = new Thickness(1);
            Background = Brushes.Transparent;
            ClipToBounds = true;
            // 路径取名字作为标签；对不安全路径只显示警示符号。
            string safe = UInkExtraArchive.NormalizeEntryPath(path);
            string name = safe == null ? "" : Path.GetFileName(safe);
            if (name.Length > 40) name = name.Substring(0, 37) + "…";
            Child = new TextBlock { Text = "⚠ " + name, Margin = new Thickness(4),
                TextTrimming = TextTrimming.CharacterEllipsis };
        }
    }

    internal sealed class UInkBitmapImage : Image
    {
        private BitmapSource _bitmap;
        internal string SourcePath => ReferenceEquals(Source, _bitmap) ? _sourcePath : null;
        internal UInkBitmapFileStamp? SourceStamp { get; private set; }
        private string _sourcePath;

        internal UInkBitmapImage(UInkMedia media) => Stretch = UInkMediaMapper.StretchFromFit(media.Fit);

        internal void SetBitmap(BitmapSource bitmap, string path, UInkBitmapFileStamp stamp)
        {
            _sourcePath = path;
            SourceStamp = stamp;
            Source = _bitmap = bitmap;
        }

        protected override void OnRender(DrawingContext context)
        {
            if (Source == null)
            {
                // 离页准备期间和解码失败后继续占用原图的布局与撤销槽。
                var pen = new Pen(Brushes.Gray, 1);
                context.DrawRectangle(Brushes.Transparent, pen, new Rect(RenderSize));
                context.DrawLine(pen, new Point(), new Point(RenderSize.Width, RenderSize.Height));
                return;
            }
            base.OnRender(context);
        }
    }
}
