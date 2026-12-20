using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using global::Windows.Data.Pdf;
using global::Windows.Storage;
using global::Windows.Storage.Streams;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 使用 Windows.Data.Pdf（WinRT）将 PDF 页渲染为 WPF 可用的位图。
    /// </summary>
    internal static class PdfWinRtHelper
    {
        internal const int UInkMaxSide = 4096;
        internal const long UInkMaxPixels = 16_000_000;
        internal const int UInkMaxOutputBytes = 64 * 1024 * 1024;
        private static readonly AsyncLocal<bool> UInkRenderBudget = new();
        // PdfEmbeddedView 的翻页和初始化共用旧渲染入口；预算仅随 UInk 调用链生效。
        internal static async Task WithUInkRenderBudgetAsync(Func<Task> render)
        {
            bool previous = UInkRenderBudget.Value;
            UInkRenderBudget.Value = true;
            try { await render(); }
            finally { UInkRenderBudget.Value = previous; }
        }

        public static async Task<uint> GetPageCountAsync(string pdfPath)
        {
            if (string.IsNullOrWhiteSpace(pdfPath) || !File.Exists(pdfPath))
                return 0;

            var file = await StorageFile.GetFileFromPathAsync(pdfPath).AsTask();
            var doc = await PdfDocument.LoadFromFileAsync(file).AsTask();
            if (doc.IsPasswordProtected)
                return 0;
            return doc.PageCount;
        }

        public static async Task<BitmapSource> RenderPageToBitmapSourceAsync(string pdfPath, uint pageIndex, bool compressLargePictures = false)
        {
            if (UInkRenderBudget.Value)
                return await Task.Run(() => RenderUInkPageAsync(pdfPath, pageIndex));

            if (string.IsNullOrWhiteSpace(pdfPath) || !File.Exists(pdfPath))
                return null;

            var file = await StorageFile.GetFileFromPathAsync(pdfPath).AsTask();
            var doc = await PdfDocument.LoadFromFileAsync(file).AsTask();
            if (doc.IsPasswordProtected)
                return null;
            if (pageIndex >= doc.PageCount)
                return null;

            var page = doc.GetPage(pageIndex);
            try
            {
                using (var ras = new InMemoryRandomAccessStream())
                {
                    if (compressLargePictures && page.Size.Width > 0 && page.Size.Height > 0
                        && (page.Size.Width > 1920 || page.Size.Height > 1080))
                    {
                        double scale = Math.Min(1920.0 / page.Size.Width, 1080.0 / page.Size.Height);
                        var options = new PdfPageRenderOptions
                        {
                            DestinationWidth = Math.Max(1u, (uint)Math.Round(page.Size.Width * scale)),
                            DestinationHeight = Math.Max(1u, (uint)Math.Round(page.Size.Height * scale))
                        };
                        await page.RenderToStreamAsync(ras, options).AsTask();
                    }
                    else
                    {
                        await page.RenderToStreamAsync(ras).AsTask();
                    }
                    ras.Seek(0);

                    using (var ms = new MemoryStream())
                    {
                        using (var netStream = ras.AsStreamForRead())
                            netStream.CopyTo(ms);
                        ms.Position = 0;

                        return await Application.Current.Dispatcher.InvokeAsync(() =>
                        {
                            var decoder = BitmapDecoder.Create(
                                ms,
                                BitmapCreateOptions.PreservePixelFormat,
                                BitmapCacheOption.OnLoad);
                            var frame = decoder.Frames[0];
                            // 复制出独立像素缓冲区并冻结，避免保留 BitmapDecoder/MemoryStream 大缓冲区。
                            var wb = new WriteableBitmap(frame);
                            wb.Freeze();
                            return (BitmapSource)wb;
                        });
                    }
                }
            }
            finally
            {
                (page as IDisposable)?.Dispose();
            }
        }

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern uint GetDpiForSystem();

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

        private static double SystemDpiScale()
        {
            // 无 DPI 清单的测试进程也要读取实际系统 DPI；只在查询期间切换线程上下文。
            var previous = SetThreadDpiAwarenessContext(new IntPtr(-2)); // DPI_AWARENESS_CONTEXT_SYSTEM_AWARE
            try { return Math.Max(1, GetDpiForSystem() / 96d); }
            finally { if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }
        }

        internal static Size UInkRenderSize(double width, double height, double outputScale = 1)
        {
            if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
                throw new InvalidDataException("Invalid UInk PDF page size.");

            // EXTRA-7/8：限制 WinRT 光栅化的输出像素，先把上限换算为请求 DIP。
            double side = Math.Floor(UInkMaxSide / outputScale);
            double pixels = UInkMaxPixels / outputScale / outputScale;
            double scale = Math.Min(1, side / Math.Max(width, height));
            scale = Math.Min(scale, Math.Sqrt(pixels / width / height));
            double requestWidth = Math.Max(1, Math.Floor(width * scale));
            double requestHeight = Math.Max(1, Math.Floor(height * scale));
            double outputPixels = Math.Ceiling(requestWidth * outputScale) * Math.Ceiling(requestHeight * outputScale);
            if (outputPixels > UInkMaxPixels)
            {
                // 按向上取整的实际像素估计留余量，避免两个方向的取整合计越过面积预算。
                double correction = Math.Sqrt(UInkMaxPixels / outputPixels);
                requestWidth = Math.Max(1, Math.Floor(requestWidth * correction));
                requestHeight = Math.Max(1, Math.Floor(requestHeight * correction));
            }
            return new Size(requestWidth, requestHeight);
        }

        internal static async Task<uint> GetUInkPageCountAsync(string path)
        {
            var doc = await OpenUInkPdfAsync(path).ConfigureAwait(false);
            return doc.IsPasswordProtected ? 0 : doc.PageCount;
        }

        private static async Task<PdfDocument> OpenUInkPdfAsync(string path)
        {
            var getFile = StorageFile.GetFileFromPathAsync(path);
            StorageFile file;
            try { file = await getFile.AsTask().ConfigureAwait(false); }
            finally { getFile.Close(); }

            var load = PdfDocument.LoadFromFileAsync(file);
            try { return await load.AsTask().ConfigureAwait(false); }
            finally { load.Close(); }
        }

        private static async Task<BitmapSource> RenderUInkPageAsync(string path, uint index)
        {
            var doc = await OpenUInkPdfAsync(path).ConfigureAwait(false);
            if (doc.IsPasswordProtected || index >= doc.PageCount)
                throw new InvalidDataException("UInk PDF page is unavailable.");

            var page = doc.GetPage(index);
            using var pageLifetime = page as IDisposable;
            var pageSize = page.Size;
            var size = UInkRenderSize(pageSize.Width, pageSize.Height, SystemDpiScale());
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var options = new PdfPageRenderOptions
                {
                    DestinationWidth = (uint)size.Width,
                    DestinationHeight = (uint)size.Height,
                    BitmapEncoderId = global::Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId
                };
                using var output = new UInkPdfOutputStream(UInkMaxOutputBytes);
                using (var randomAccess = output.AsRandomAccessStream())
                {
                    var render = page.RenderToStreamAsync(randomAccess, options);
                    try { await render.AsTask().ConfigureAwait(false); }
                    finally { render.Close(); }

                    output.Position = 0;
                    var metadata = BitmapFrame.Create(output, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                    int width = metadata.PixelWidth, height = metadata.PixelHeight;
                    if (width <= 0 || height <= 0) break;
                    if (width <= UInkMaxSide && height <= UInkMaxSide && (long)width * height <= UInkMaxPixels)
                    {
                        var bitmap = new CachedBitmap(metadata, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                        bitmap.Freeze();
                        return bitmap;
                    }

                    // 某些环境的 WinRT 输出倍率高于系统 DPI 推算值，按实测倍率重试一次。
                    if (attempt == 0)
                    {
                        double observed = Math.Max(width / size.Width, height / size.Height);
                        size = UInkRenderSize(pageSize.Width, pageSize.Height, observed);
                    }
                }
            }
            throw new InvalidDataException("UInk PDF raster pixel budget exceeded.");
        }

        internal sealed class UInkPdfOutputStream : MemoryStream
        {
            private readonly int _limit;

            internal UInkPdfOutputStream(int limit) => _limit = limit;

            private void Check(long bytes)
            {
                if (bytes > _limit) throw new InvalidDataException("UInk PDF raster byte budget exceeded.");
            }

            public override int Capacity
            {
                get => base.Capacity;
                set { Check(value); base.Capacity = value; }
            }

            public override void SetLength(long value)
            {
                Check(value);
                Reserve(value);
                base.SetLength(value);
            }

            // MemoryStream 默认可能把容量翻倍到预算以外，先按预算约束容量增长。
            private void Reserve(long length)
            {
                if (length > Capacity) Capacity = (int)Math.Min(_limit, Math.Max(length, Math.Max(256L, Capacity * 2L)));
            }

            private void PrepareWrite(int count)
            {
                long end = Position + count;
                Check(end);
                Reserve(end);
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                PrepareWrite(count);
                base.Write(buffer, offset, count);
            }

            public override void Write(ReadOnlySpan<byte> buffer)
            {
                PrepareWrite(buffer.Length);
                base.Write(buffer);
            }

            public override void WriteByte(byte value)
            {
                PrepareWrite(1);
                base.WriteByte(value);
            }
        }
    }
}
