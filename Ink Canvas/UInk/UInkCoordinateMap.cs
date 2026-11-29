using System;
using System.Windows;
using System.Windows.Media;

namespace Ink_Canvas.UInk
{
    public sealed class UInkCoordinateMap
    {
        public static readonly UInkCoordinateMap Identity = new(1, 1);
        private readonly double dpiX, dpiY, lengthScale, x, y, scale;

        public UInkCoordinateMap(double dpiScaleX, double dpiScaleY, UInkViewport viewport = null)
        {
            if (!double.IsFinite(dpiScaleX) || dpiScaleX <= 0) throw new ArgumentOutOfRangeException(nameof(dpiScaleX));
            if (!double.IsFinite(dpiScaleY) || dpiScaleY <= 0) throw new ArgumentOutOfRangeException(nameof(dpiScaleY));
            dpiX = dpiScaleX;
            dpiY = dpiScaleY;
            scale = 1;
            // CANVAS-22：视口三个分量一起回退，不能只采用部分有效字段。
            if (viewport != null && float.IsFinite(viewport.X) && float.IsFinite(viewport.Y) &&
                float.IsFinite(viewport.Scale) && viewport.Scale > 0)
            {
                x = viewport.X;
                y = viewport.Y;
                scale = viewport.Scale;
            }
            lengthScale = scale / (Math.Sqrt(dpiX) * Math.Sqrt(dpiY));
        }

        public Point ToDip(double px, double py) => new((px - x) * scale / dpiX, (py - y) * scale / dpiY);
        public Point FromDip(double dx, double dy) => new(dx * dpiX / scale + x, dy * dpiY / scale + y);
        public double LengthToDip(double length) => length * lengthScale;
        public double LengthFromDip(double length) => length / lengthScale;

        internal Matrix ShapeMatrix(bool export)
        {
            // 直接取比例，避免从两个带大视口偏移的绝对坐标相减丢失精度。
            return export ? new Matrix(dpiX / scale, 0, 0, dpiY / scale, x, y) :
                new Matrix(scale / dpiX, 0, 0, scale / dpiY, -x * scale / dpiX, -y * scale / dpiY);
        }

        // 框在局部坐标中，viewport 的缩放由矩阵承担。
        internal Size MediaBoxToDip(double width, double height) => new(width / dpiX, height / dpiY);
        internal Size MediaBoxFromDip(double width, double height) => new(width * dpiX, height * dpiY);

        internal float[] MediaMatrixFromDip(Matrix matrix, UInkCoordinateMap localUnits = null)
        {
            // MEDIA-2 / DEV-1：WPF 行向量，局部像素 → DIP → WPF 矩阵 → 设备像素。
            localUnits ??= this;
            return new[] { (float)(matrix.M11 * dpiX / localUnits.dpiX), (float)(matrix.M12 * dpiY / localUnits.dpiX),
                (float)(matrix.M21 * dpiX / localUnits.dpiY), (float)(matrix.M22 * dpiY / localUnits.dpiY),
                (float)(matrix.OffsetX * dpiX), (float)(matrix.OffsetY * dpiY) };
        }

        public Matrix MapMediaMatrix(float[] matrix)
        {
            // WPF 行向量：局部 DIP → 像素 → Media → viewport → 目标 DIP。
            var m = matrix ?? UInkMedia.IdentityMatrix();
            var origin = ToDip(m[4], m[5]);
            return new Matrix(m[0] * scale, m[1] * scale * dpiX / dpiY,
                m[2] * scale * dpiY / dpiX, m[3] * scale, origin.X, origin.Y);
        }
    }
}
