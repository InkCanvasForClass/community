using System;
using System.Collections.Generic;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace InkCanvas.Calibration.Tests.UInk
{
    internal static class UInkRoundtripTests
    {
        private static readonly Color PenColor = Color.FromArgb(255, 17, 113, 221);

        public static int Run()
        {
            var suite = new UInkSuite("roundtrip");
            suite.Test("ConstantPressurePen", ConstantPressurePen);
            suite.Test("VaryingPressurePen", VaryingPressurePen);
            suite.Test("IgnorePressurePen", IgnorePressurePen);
            suite.Test("RectangleHighlighter", RectangleHighlighter);
            suite.Test("SemitransparentPen", SemitransparentPen);
            suite.Test("DevicePixelsAt150Percent", DevicePixelsAt150Percent);
            suite.Test("ExactHeaderAndCanvasNumbering", ExactHeaderAndCanvasNumbering);
            UInkShapeToolTests.Register(suite);
            UInkMappingTests.Register(suite);
            UInkPptTests.Register(suite);
            UInkCaptureTests.Register(suite);
            UInkMediaTests.Register(suite);
            UInkDefaultSaveTests.Register(suite);
            return suite.Finish();
        }

        private static void ConstantPressurePen(UInkChecks c) =>
            CheckStroke(c, MakeStroke(PenColor, new[] { 0.6f, 0.6f, 0.6f }), 1);

        private static void VaryingPressurePen(UInkChecks c) =>
            CheckStroke(c, MakeStroke(PenColor, new[] { 0f, 0.15f, 0.5f, 0.85f, 1f }), 1);

        private static void IgnorePressurePen(UInkChecks c) =>
            CheckStroke(c, MakeStroke(PenColor, new[] { 0f, 0.5f, 1f }, ignorePressure: true), 1);

        private static void RectangleHighlighter(UInkChecks c) =>
            CheckStroke(c, MakeStroke(Color.FromArgb(128, 254, 228, 17), new[] { 0.3f, 0.5f, 0.8f }, highlighter: true), 1);

        private static void SemitransparentPen(UInkChecks c) =>
            CheckStroke(c, MakeStroke(Color.FromArgb(73, 79, 25, 202), new[] { 0.5f, 0.5f, 0.5f }), 1);

        private static void DevicePixelsAt150Percent(UInkChecks c) =>
            CheckStroke(c, MakeStroke(PenColor, new[] { 0f, 0.5f, 1f }), 1.5);

        private static void ExactHeaderAndCanvasNumbering(UInkChecks c)
        {
            var pen = MakeStroke(PenColor, new[] { 0.5f, 0.5f });
            var first = new StrokeCollection { pen, pen.Clone() };
            var second = new StrokeCollection { pen.Clone(), pen.Clone(), pen.Clone() };
            var (pages, bytes) = UInkTestApi.SavePagesAndReload(new[] { first, second }, 1);
            c.Equal(2, pages.Count, "reloaded page count");
            if (pages.Count > 0) c.Equal(2, pages[0].Count, "first reloaded page stroke count");
            if (pages.Count > 1) c.Equal(3, pages[1].Count, "second reloaded page stroke count");

            var blocks = UInkWireInspection.Read(bytes, c);
            var contentCounts = new List<uint>();
            uint? lastUndo = null;
            foreach (var block in blocks)
            {
                if (block.Type == 2)
                {
                    contentCounts.Add(0);
                    lastUndo = null;
                }
                else if (block.Type == 3)
                {
                    bool hasCanvas = contentCounts.Count > 0;
                    c.That(hasCanvas, "Ink appears before any Canvas");
                    if (!hasCanvas) continue;
                    uint expectedContent = contentCounts[^1];
                    c.Equal<uint?>(expectedContent, block.ContentId, "Canvas contentId");
                    contentCounts[^1] = expectedContent + 1;
                    if (!lastUndo.HasValue) c.Equal<uint?>(0, block.UndoId, "first Canvas undoId");
                    else
                    {
                        c.That(block.UndoId >= lastUndo, "undoId decreased or is missing");
                        // D7：没有历史的独立笔画各成一组。
                        c.That(block.UndoId > lastUndo, "independent input strokes share an undo group");
                    }
                    lastUndo = block.UndoId;
                }
                else c.Equal<ushort?>(1, block.Type, "unexpected output block type");
            }

            c.Equal(2, contentCounts.Count, "wire Canvas count");
            if (contentCounts.Count > 0) c.Equal(2u, contentCounts[0], "first wire Canvas content count");
            if (contentCounts.Count > 1) c.Equal(3u, contentCounts[1], "second wire Canvas content count");
        }

        private static Stroke MakeStroke(Color color, float[] pressure, bool ignorePressure = false, bool highlighter = false)
        {
            var points = new StylusPointCollection(pressure.Length);
            for (int i = 0; i < pressure.Length; i++)
                points.Add(new StylusPoint(-12.25 + 13.75 * i, 23.5 - 4.25 * i, pressure[i]));

            return new Stroke(points, new DrawingAttributes
            {
                Width = highlighter ? 3 : 12,
                Height = highlighter ? 24 : 12,
                StylusTip = highlighter ? StylusTip.Rectangle : StylusTip.Ellipse,
                IsHighlighter = highlighter,
                IgnorePressure = ignorePressure,
                FitToCurve = false,
                Color = color,
            });
        }

        private static void CheckStroke(UInkChecks c, Stroke source, double dpiScale)
        {
            var (reloaded, bytes) = UInkTestApi.SaveStrokesAndReload(new StrokeCollection { source }, dpiScale);
            c.Equal(1, reloaded.Count, "reloaded stroke count");
            if (reloaded.Count > 0) CheckWpf(c, source, reloaded[0]);

            var blocks = UInkWireInspection.Read(bytes, c);
            var inks = blocks.FindAll(block => block.Type == 3);
            c.Equal(1, inks.Count, "wire Ink block count");
            if (inks.Count > 0) CheckWire(c, source, dpiScale, inks[0]);
        }

        private static void CheckWpf(UInkChecks c, Stroke source, Stroke reloaded)
        {
            var expectedColor = source.DrawingAttributes.Color;
            var actualColor = reloaded.DrawingAttributes.Color;
            c.Equal(expectedColor.R, actualColor.R, "reloaded R");
            c.Equal(expectedColor.G, actualColor.G, "reloaded G");
            c.Equal(expectedColor.B, actualColor.B, "reloaded B");
            c.Equal(expectedColor.A, actualColor.A, "reloaded alpha");
            c.Equal(source.DrawingAttributes.StylusTip, reloaded.DrawingAttributes.StylusTip, "reloaded nib shape");
            if (source.DrawingAttributes.StylusTip == StylusTip.Rectangle)
                c.Near(Aspect(source), Aspect(reloaded), "reloaded nib aspect", 1e-4);

            c.Equal(source.StylusPoints.Count, reloaded.StylusPoints.Count, "reloaded point count");
            for (int i = 0; i < Math.Min(source.StylusPoints.Count, reloaded.StylusPoints.Count); i++)
            {
                c.Near(source.StylusPoints[i].X, reloaded.StylusPoints[i].X, $"reloaded point {i} X");
                c.Near(source.StylusPoints[i].Y, reloaded.StylusPoints[i].Y, $"reloaded point {i} Y");
                double expected = VisibleWidth(source, i);
                c.Near(expected, VisibleWidth(reloaded, i), $"reloaded point {i} visible width", expected * 1e-3);
            }
        }

        private static void CheckWire(UInkChecks c, Stroke source, double dpiScale, UInkWireBlock ink)
        {
            var da = source.DrawingAttributes;
            uint rgb = (uint)((da.Color.R << 16) | (da.Color.G << 8) | da.Color.B);
            c.Equal<uint?>(rgb, ink.Color, "wire RGB");
            c.Equal<int?>(da.IsHighlighter ? 2 : 1, ink.InkType, "wire inkType");
            // 传统 WPF 荧光的有效透明度是 0.5；公开 alpha 可有一个字节的舍入误差。
            c.Near(da.IsHighlighter ? 0.5 : da.Color.A / 255.0, ink.Opacity, "wire opacity", 0.5 / 255 + 1e-6);
            if (da.StylusTip == StylusTip.Rectangle)
            {
                c.Equal<int?>(1, ink.NibShape, "wire nib shape");
                c.Near(Aspect(source), ink.NibAspect, "wire nib aspect");
            }

            c.Equal(source.StylusPoints.Count, ink.Points?.Length ?? 0, "wire point count");
            if (ink.Points == null) return;
            double? x = 0, y = 0;
            for (int i = 0; i < Math.Min(source.StylusPoints.Count, ink.Points.Length); i++)
            {
                x += ink.Points[i].X;
                y += ink.Points[i].Y;
                c.Near(source.StylusPoints[i].X * dpiScale, x, $"wire point {i} X in Device px");
                c.Near(source.StylusPoints[i].Y * dpiScale, y, $"wire point {i} Y in Device px");
                double expected = VisibleWidth(source, i) * dpiScale;
                c.Near(expected, ink.Points[i].Width, $"wire point {i} width in Device px", expected * 1e-3);
            }
        }

        private static double VisibleWidth(Stroke stroke, int i)
        {
            // D4：圆笔尖取直径，矩形取高度；WPF 的压力比例不等于 PressureFactor 本身。
            var da = stroke.DrawingAttributes;
            double q = da.IgnorePressure ? 1 : 0.25 + 1.5 * stroke.StylusPoints[i].PressureFactor;
            double tip = da.StylusTip == StylusTip.Rectangle ? da.Height : da.Width;
            return q * tip;
        }

        private static double Aspect(Stroke stroke) =>
            stroke.DrawingAttributes.Width / stroke.DrawingAttributes.Height;
    }
}
