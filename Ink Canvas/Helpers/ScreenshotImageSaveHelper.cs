using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using OpenCvSharp;
using OpenCvSharp.Extensions;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 截图落盘统一入口：按设置选择格式（PNG/JPG/WEBP）、压缩方式与质量、缩放档位（像素倍率 <=1）。
    /// PNG 始终无损；JPG 始终有损；WEBP 可在有损（可调质量）与无损之间切换。
    /// 手动截图（存桌面）不走本类，保持原 PNG 原尺寸行为。
    /// </summary>
    internal static class ScreenshotImageSaveHelper
    {
        /// <summary>格式枚举值：0 = PNG（无损），1 = JPG（有损），2 = WEBP（有损/无损）。</summary>
        public const int FormatPng = 0;
        public const int FormatJpeg = 1;
        public const int FormatWebp = 2;

        /// <summary>缩放档位：0=100% 1=75% 2=50% 3=25%。</summary>
        private static readonly double[] ScaleSteps = { 1.0, 0.75, 0.5, 0.25 };

        /// <summary>libwebp 约定质量 &gt;100 时使用无损压缩。</summary>
        private const int WebpLosslessQuality = 101;

        /// <summary>
        /// 根据当前设置返回保存文件应使用的扩展名（小写，含点）。
        /// </summary>
        internal static string GetExtension()
        {
            return GetExtension(SettingsManager.Settings.Automation.ScreenshotSaveFormat);
        }

        internal static string GetExtension(int format)
        {
            return format switch
            {
                FormatJpeg => ".jpg",
                FormatWebp => ".webp",
                _ => ".png"
            };
        }

        /// <summary>
        /// 按设置把位图保存到 path（扩展名由调用方用 <see cref="GetExtension"/> 生成）。
        /// 调用方负责 Dispose bitmap。
        /// </summary>
        internal static void Save(Bitmap bitmap, string path)
        {
            if (bitmap == null) throw new ArgumentNullException(nameof(bitmap));

            var settings = SettingsManager.Settings.Automation;
            var scaled = ScaleImage(bitmap, settings.ScreenshotScaleMode);
            try
            {
                switch (settings.ScreenshotSaveFormat)
                {
                    case FormatJpeg:
                        SaveJpeg(scaled, path, settings.ScreenshotJpegQuality);
                        break;
                    case FormatWebp:
                        SaveWebp(scaled, path, settings.ScreenshotWebpLossless, settings.ScreenshotJpegQuality);
                        break;
                    default:
                        scaled.Save(path, ImageFormat.Png);
                        break;
                }
            }
            finally
            {
                if (!ReferenceEquals(scaled, bitmap)) scaled.Dispose();
            }
        }

        private static void SaveJpeg(Bitmap bitmap, string path, long quality)
        {
            // 质量钳制到 [0, 100]，与界面的 0~100 滑块一致
            quality = Math.Max(0, Math.Min(100, quality));
            var jpegEncoder = GetJpegEncoder();
            if (jpegEncoder == null)
            {
                // 系统找不到 JPEG 编码器（几乎不可能），退回默认参数
                bitmap.Save(path, ImageFormat.Jpeg);
                return;
            }

            using (var encoderParams = new EncoderParameters(1))
            using (var qualityParam = new EncoderParameter(Encoder.Quality, quality))
            {
                encoderParams.Param[0] = qualityParam;
                bitmap.Save(path, jpegEncoder, encoderParams);
            }
        }

        /// <summary>
        /// 使用 OpenCV（libwebp）编码 WebP。
        /// 质量参数 1~100 为有损；libwebp 约定 &gt;100 走无损，这里用 101。
        /// 截图本身不透明，先转为 BGR 再编码，避免多余的 alpha 通道。
        /// </summary>
        private static void SaveWebp(Bitmap bitmap, string path, bool lossless, long quality)
        {
            using var mat = BitmapConverter.ToMat(bitmap);
            Mat bgr = null;
            try
            {
                var source = mat;
                if (mat.Channels() == 4)
                {
                    bgr = new Mat();
                    Cv2.CvtColor(mat, bgr, ColorConversionCodes.BGRA2BGR);
                    source = bgr;
                }

                // libwebp 有损质量有效范围为 1~100，界面上的 0 按 1 处理
                var webpQuality = lossless
                    ? WebpLosslessQuality
                    : (int)Math.Max(1, Math.Min(100, quality));
                Cv2.ImEncode(".webp", source, out var encoded,
                    new ImageEncodingParam(ImwriteFlags.WebPQuality, webpQuality));
                if (encoded == null || encoded.Length == 0)
                    throw new InvalidOperationException("WebP 编码器返回了空数据");
                File.WriteAllBytes(path, encoded);
            }
            finally
            {
                bgr?.Dispose();
            }
        }

        private static ImageCodecInfo GetJpegEncoder()
        {
            return ImageCodecInfo.GetImageEncoders()
                .FirstOrDefault(codec => codec.FormatID == ImageFormat.Jpeg.Guid);
        }

        /// <summary>
        /// 按缩放档位缩小图像；1.0 档或目标尺寸 <=1px 时原样返回（不复制）。
        /// 使用高质量双三次插值，符合既有截图渲染的质量设置。
        /// </summary>
        private static Bitmap ScaleImage(Bitmap source, int scaleMode)
        {
            var factor = scaleMode >= 0 && scaleMode < ScaleSteps.Length
                ? ScaleSteps[scaleMode]
                : 1.0;
            if (factor >= 1.0) return source;

            int width = Math.Max(1, (int)Math.Round(source.Width * factor));
            int height = Math.Max(1, (int)Math.Round(source.Height * factor));
            if (width == source.Width && height == source.Height) return source;

            var dest = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(dest))
            {
                graphics.CompositingQuality = CompositingQuality.HighQuality;
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.SmoothingMode = SmoothingMode.HighQuality;
                graphics.CompositingMode = CompositingMode.SourceOver;
                graphics.DrawImage(source, 0, 0, width, height);
            }
            return dest;
        }
    }
}
